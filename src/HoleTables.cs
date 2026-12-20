using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;
using View = SolidWorks.Interop.sldworks.View;

namespace SwDesk
{
    /// <summary>仅处理分散、可逐孔核对的圆通孔。所有孔位必须由 SW 原生关联计算。</summary>
    internal static class HoleTables
    {
        const int HoleChart = (int)swTableAnnotationType_e.swTableAnnotation_HoleChart;
        const int Anchor = (int)swBOMConfigurationAnchorType_e.swBOMConfigurationAnchor_TopRight;
        const int XYOrder = (int)swHoleTableTagOrder_e.swHoleTableTagOrder_XY;
        const int Letters = (int)swHoleTableTagStyle_e.swHoleTable_AlphaNumericTags;
        const int Numbers = (int)swHoleTableTagStyle_e.swHoleTable_NumericTags;
        const double MetreTolerance = 0.0000005;
        // 只记录本轮成功生成的视图、表名和孔数，重开后必须独立读取几何和表格。
        sealed class Record { internal string View, Name; internal int Count; }
        static readonly ConditionalWeakTable<Report, Record> Created = new ConditionalWeakTable<Report, Record>();

        static void Need(bool ok, string reason)
        {
            if (!ok) throw new InvalidOperationException(reason);
        }

        // 建视图前只估算所需空白。每个平面独立统计，防止同一个通孔的两端被重复计算。
        // 圆边是否可用由 TryInsert 在实际视图上再次按实体和原生孔表确认。
        internal static double Reserve(ModelDoc2 model, int threshold)
        {
            var part = model as PartDoc;
            if (part == null || threshold <= 0) return 0;
            try
            {
                var bodies = Sw.Items(part.GetBodies2((int)swBodyType_e.swSolidBody,false)).OfType<Body2>().ToArray();
                if (bodies.Length != 1 || bodies[0].GetFaceCount() < threshold) return 0;
                foreach (var face in Sw.Items(bodies[0].GetFaces()).OfType<Face2>())
                {
                    if (face.GetLoopCount() <= threshold) continue;
                    var normal = Sw.Nums(face.Normal);
                    if (normal.Length < 3) continue;
                    int k = Array.FindIndex(normal,v => Math.Abs(v) > .99999);
                    if (k < 0 || k > 2) continue;
                    var holes = new List<P>();
                    foreach (var loop in Sw.Items(face.GetLoops()).OfType<Loop2>())
                    {
                        if (loop.IsOuter() || loop.GetEdgeCount() != 1) continue;
                        var edge = Sw.Items(loop.GetEdges()).OfType<Edge>().FirstOrDefault();
                        var curve = edge == null ? null : edge.GetCurve() as Curve;
                        if (curve == null || !curve.IsCircle()) continue;
                        var c = Sw.Nums(curve.CircleParams);
                        if (c.Length >= 7 && Math.Abs(c[k + 3]) > .99999)
                            holes.Add(new P(c[(k + 1) % 3],c[(k + 2) % 3],c[6]));
                    }
                    if (Scattered(holes,threshold)) return .105;
                }
            }
            catch (COMException) { }
            return 0;
        }

        internal static bool Scattered(List<P> holes, int threshold)
        {
            if (threshold <= 0 || holes.Count < threshold) return false;
            int x = holes.Select(c => Math.Round(c.X,7)).Distinct().Count();
            int y = holes.Select(c => Math.Round(c.Y,7)).Distinct().Count();
            return x + y >= Math.Max(12,holes.Count * .75) || holes.Select(c => Math.Round(c.Z,7)).Distinct().Count() > 8;
        }

        static string Template(SldWorks app)
        {
            var dirs = new List<string>();
            try { dirs.AddRange(Sw.Folders(app,swUserPreferenceStringValue_e.swFileLocationsHoleTableTemplates)); }
            catch (COMException) { }
            string root = (app.GetExecutablePath() ?? "").Trim('"');
            if (Sw.Eq(Path.GetExtension(root),".exe")) root = Path.GetDirectoryName(root);
            if (!String.IsNullOrEmpty(root))
                foreach (string local in new[] { "chinese-simplified", app.GetCurrentLanguage(), "english" })
                    if (!String.IsNullOrEmpty(local)) dirs.Add(Path.Combine(root,"lang",local));
            foreach (string dir in dirs.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                if (!Directory.Exists(dir)) continue;
                foreach (string tags in new[] { "letters", "numbers" })
                {
                    string file = Path.Combine(dir,"standard hole table--" + tags + ".sldholtbt");
                    if (File.Exists(file)) return file;
                }
            }
            return null;
        }

        static List<TableAnnotation> Tables(DrawingDoc doc)
        {
            var tables = new List<TableAnnotation>();
            for (View v = doc.GetFirstView() as View; v != null; v = v.GetNextView() as View)
                foreach (var t in Sw.Items(v.GetTableAnnotations()).OfType<TableAnnotation>())
                    if (!tables.Contains(t)) tables.Add(t);
            return tables;
        }

        static HoleTable Hole(TableAnnotation t) { return ((HoleTableAnnotation)t).HoleTable; }
        static string Name(TableAnnotation t) { return Hole(t).GetFeature().Name; }

        static bool Through(Seg ring)
        {
            var hole=Bore.Read(ring);
            return hole.Through&&!Bore.Special(hole.Feature);
        }

        static Ref Corner(Profile p)
        {
            var target = new P(p.Physical.L,p.Physical.B);
            var points = new List<Ref>();
            foreach (Seg edge in p.Edges.Where(e => e.Line && Math.Min(e.A.D2(target),e.B.D2(target)) < 1e-6))
            {
                foreach (var v in new[] { edge.Edge.GetStartVertex(), edge.Edge.GetEndVertex() }.OfType<Vertex>())
                {
                    var a = Sw.Nums(v.GetPoint());
                    if (a.Length < 3) continue;
                    P actual = new P(a).Map(p.M);
                    if (actual.D2(target) < 1e-7) points.Add(new Ref(v,actual));
                }
            }
            return points.OrderByDescending(v => v.Pos.Z).FirstOrDefault();
        }

        static bool Select(ModelDoc2 drawing, Profile p, Ref point, int mark, int index, int kind, int method)
        {
            var sm = drawing.ISelectionManager;
            if (method == 0)
            {
                SelectData data = sm.CreateSelectData();
                data.View = p.V; data.Mark = mark; data.X = point.Pos.X; data.Y = point.Pos.Y; data.Z = 0;
                if (!((Entity)point.Obj).Select4(index > 1,data)) return false;
            }
            else
            {
                if (!p.V.SelectEntity(point.Obj,index > 1)) return false;
                if (!sm.SetSelectedObjectMark(index,mark,(int)swSelectionMarkAction_e.swSelectionMarkSet)) return false;
            }
            if (sm.GetSelectedObjectCount2(-1) != index || sm.GetSelectedObjectMark(index) != mark ||
                sm.GetSelectedObjectType3(index,-1) != kind) return false;
            View owner = sm.GetSelectedObjectsDrawingView2(index,-1);
            return owner != null && Sw.Eq(owner.Name,p.Name);
        }

        static bool SelectAll(Maker m, Profile p, Ref datum, List<Seg> holes)
        {
            for (int method = 0; method < 2; method++)
            {
                m.D.ClearSelection2(true);
                try
                {
                    // InsertHoleTable3 文档约定基准顶点为 1，孔边为 2。
                    // 坐标轴使用视图默认正向，生成后以实际引线和逐孔坐标复核。
                    if (!Select(m.D,p,datum,1,1,(int)swSelectType_e.swSelVERTICES,method)) continue;
                    int count = 1;
                    bool complete = true;
                    foreach (var s in holes)
                        if (!Select(m.D,p,s.Link,2,++count,(int)swSelectType_e.swSelEDGES,method)) { complete = false; break; }
                    SelectionMgr sm = m.D.ISelectionManager;
                    if (complete && sm.GetSelectedObjectCount2(1) == 1 && sm.GetSelectedObjectCount2(2) == holes.Count &&
                        sm.GetSelectedObjectCount2(-1) == holes.Count + 1) return true;
                }
                catch (COMException) { }
            }
            return false;
        }

        static Box Extent(TableAnnotation t)
        {
            var pt = Sw.Nums(t.GetAnnotation().GetPosition());
            Need(pt.Length >= 2, "无法获得原生表格位置");
            double w = Enumerable.Range(0,t.ColumnCount).Sum(i => t.GetColumnWidth(i));
            double h = Enumerable.Range(0,t.RowCount).Sum(i => t.GetRowHeight(i));
            var b = NativeTables.TableAt(pt[0],pt[1],w,h,t.AnchorType);
            Need(b.Valid,"原生表格范围无效");
            return new Box(b.Left,b.Bottom,b.Right,b.Top);
        }

        internal static Box? Space(Box limits, List<Box> avoid, double width, double height)
        {
            if (!(width > 0 && height > 0) || width > limits.W || height > limits.H) return null;
            var x = new List<double> { limits.R - width, limits.L };
            var y = new List<double> { limits.T - height,limits.B };
            foreach (Box b in avoid)
            {
                x.Add(b.L - width); x.Add(b.R);
                y.Add(b.B - height); y.Add(b.T);
            }
            foreach (double left in x.Distinct().OrderByDescending(a => a))
            foreach (double bottom in y.Distinct().OrderByDescending(a => a))
            {
                var b = new Box(left,bottom,left + width,bottom + height);
                if (b.Inside(limits.Grow(1e-8)) && !avoid.Any(q => q.Overlaps(b.Grow(-1e-8)))) return b;
            }
            return null;
        }

        static void FormatNewTable(Maker m, TableAnnotation t)
        {
            // SW 2022 的原生孔表若保留模板逐格格式，PDF 可能丢失图框、箭头和整张孔表。
            // 让每格继承本工程图的格式。列的类型、原生孔径和坐标不改写。
            FormatColumns(t);
            int failed = 0;
            try
            {
                int rows = t.RowCount, cols = t.ColumnCount;
                for (int i=0;i<rows;i++)
                for (int j=0;j<cols;j++)
                {
                    try
                    {
                        if (!t.GetCellUseDocTextFormat(i,j) && !t.SetCellTextFormat(i,j,true,null)) failed++;
                    }
                    catch (COMException) { failed++; }
                }
                m.D.EditRebuild3();
            }
            catch (COMException) { failed++; }
            if (failed != 0) m.R.Warn("部分孔表单元格未继承工程图格式，请检查 PDF 的孔径、尺寸箭头与图框。");
        }

        static void FormatColumns(TableAnnotation t)
        {
            // 只更改标准模板新孔表的标题和列宽。标签、位置和孔径始终从 SW 孔表原生列取得。
            var titles = new Dictionary<int,string> {
                { (int)swTableColumnTypes_e.swHoleTableColumnType_Tag, "孔号" },
                { (int)swTableColumnTypes_e.swHoleTableColumnType_XLocation, "X 坐标" },
                { (int)swTableColumnTypes_e.swHoleTableColumnType_YLocation, "Y 坐标" },
                { (int)swTableColumnTypes_e.swHoleTableColumnType_Size, "孔径" }
            };
            var text = t.GetTextFormat();
            double h = text == null ? 0 : text.CharHeight;
            for (int j = 0; j < t.ColumnCount; j++)
            {
                int kind = t.GetColumnType2(j,false);
                string title;
                if (!titles.TryGetValue(kind,out title)) continue;
                t.SetColumnTitle2(j,title,false);
                if (h <= 0 || h > .006 || t.GetLockColumnWidth(j)) continue;
                double minimum = title == "孔号" ? .015 : title == "孔径" ? .029 : .023;
                double widest = 0;
                for (int i = 0; i < t.RowCount; i++)
                    widest = Math.Max(widest,Cell(t,i,j).Sum(ch => ch > 127 ? 1.1 : .72) * h + .004);
                double desired = Math.Max(widest,minimum);
                if (desired < t.GetColumnWidth(j))
                    t.SetColumnWidth(j,desired,(int)swTableRowColSizeChangeBehavior_e.swTableRowColChange_TableSizeCanChange);
            }
        }

        static void Place(Maker m, TableAnnotation table, List<TableAnnotation> previous)
        {
            var avoid = new List<Box> { m.Page.Title.Grow(.002) };
            foreach (var v in Sw.Views(m.D))
            {
                avoid.Add(new Box(v).Grow(Math.Max(.009,m.Gap + .003)));
                foreach (DisplayDimension d in Sw.Items(v.GetDisplayDimensions()).OfType<DisplayDimension>())
                {
                    var point = Sw.Nums(((Annotation)d.GetAnnotation()).GetPosition());
                    if (point.Length >= 2)
                        avoid.Add(new Box(point[0]-.012,point[1]-.005,point[0]+.012,point[1]+.005));
                }
            }
            avoid.AddRange(previous.Select(t => Extent(t).Grow(.004)));
            var b = Extent(table);
            var target = Space(m.Page.Bounds,avoid,b.W,b.H);
            if (!target.HasValue)
            {
                int behavior = (int)swTableRowColSizeChangeBehavior_e.swTableRowColChange_TableSizeCanChange;
                var text = table.GetTextFormat();
                double h = text == null ? 0 : text.CharHeight;
                if (h > 0 && h < .006)
                    for (int i = 0; i < table.RowCount; i++)
                        if (table.GetRowHeight(i) > Math.Max(.0065,h + .003) && !table.GetLockRowHeight(i))
                            table.SetRowHeight(i,Math.Max(.0065,h + .003),behavior);
                m.D.EditRebuild3();
                b = Extent(table);
                target = Space(m.Page.Bounds,avoid,b.W,b.H);
            }
            Need(target.HasValue,"图幅没有足够的连续空白区放置 " + Sw.F(b.W * 1000) + " × " + Sw.F(b.H * 1000) + " mm 孔表");
            var a = table.GetAnnotation();
            var xy = Sw.Nums(a.GetPosition());
            Need(!table.Anchored && a.SetPosition2(xy[0] + target.Value.L - b.L,xy[1] + target.Value.B - b.B,0),
                "孔表位置被锁定");
            m.D.EditRebuild3();
            b = Extent(table);
            Need(b.Inside(m.Page.Bounds.Grow(.0001)) && !avoid.Any(q => q.Overlaps(b.Grow(-.0001))),
                "孔表移位后超出图框或压到视图");
        }

        static readonly Regex Number = new Regex(@"^\s*([+\-]?(?:\d+(?:[.,]\d*)?|[.,]\d+))\s*(?:mm|毫米)?\s*$",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        static readonly Regex Diameter = new Regex(@"^\s*(?:<MOD-DIAM>|[ΦφØø⌀∅]|DIA\.?)?\s*([+]?(?:\d+(?:[.,]\d*)?|[.,]\d+))\s*(?:mm|毫米)?\s*(?:<HOLE-THRU>|<HOLE-THRUALL>|THRU(?:\s*ALL)?|完全贯穿|贯穿(?:全部)?|通孔|通)?\s*$",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        internal static bool ReadValue(string text, bool size, out double mm)
        {
            mm = 0;
            Match match = (size ? Diameter : Number).Match((text ?? "").Replace('−','-'));
            return match.Success && Double.TryParse(match.Groups[1].Value.Replace(',','.'),NumberStyles.AllowDecimalPoint |
                NumberStyles.AllowLeadingSign,CultureInfo.InvariantCulture,out mm) &&
                !Double.IsNaN(mm) && !Double.IsInfinity(mm) && (!size || mm > 0);
        }

        static string Cell(TableAnnotation t, int row, int col)
        {
            return (t.get_DisplayedText2(row,col,false) ?? "").Trim();
        }

        static int Find(TableAnnotation t, swTableColumnTypes_e column)
        {
            var cols = Enumerable.Range(0,t.ColumnCount).Where(j => t.GetColumnType2(j,false) == (int)column).ToArray();
            Need(cols.Length == 1, "孔表中缺少唯一的原生列 " + column);
            return cols[0];
        }

        internal static bool Axis(double[] axes, out P symbol)
        {
            symbol = new P();
            if (axes == null || axes.Length < 8 || axes.Any(q => Double.IsInfinity(q) || Double.IsNaN(q))) return false;
            // IDatumOrigin.GetAxisPoints2 返回 X 引线起点/箭头、Y 引线起点/箭头的图纸坐标。
            if (Math.Abs(axes[3]-axes[1]) > 1e-6 || Math.Abs(axes[6]-axes[4]) > 1e-6 ||
                axes[2] <= axes[0] + 1e-7 || axes[7] <= axes[5] + 1e-7) return false;
            symbol = new P(axes[4],axes[1]);
            return true;
        }

        internal static P InferredOrigin(List<Seg> circles, List<P> data, double scale)
        {
            Need(scale > 0 && circles.Count > 0 && circles.Count == data.Count,"模型孔与孔表数量或比例异常");
            return new P(circles.Average(h => h.C.X)-scale*data.Average(v => v.X),
                circles.Average(h => h.C.Y)-scale*data.Average(v => v.Y));
        }

        internal static bool MatchOne(List<Seg> remaining, P zero, double scale, P record)
        {
            // 坐标均值相同也可能漏孔或对错行。每条记录只能匹配并移除一个真实圆边。
            var matches = remaining.Where(s => Math.Abs((s.C.X-zero.X)/scale-record.X) <= MetreTolerance &&
                Math.Abs((s.C.Y-zero.Y)/scale-record.Y) <= MetreTolerance &&
                Math.Abs(2*s.R/scale-record.Z) <= MetreTolerance).Take(2).ToArray();
            return matches.Length == 1 && remaining.Remove(matches[0]);
        }

        static P VerifyOrigin(HoleTable hole, Profile p, Ref datum, P inferred, Report report)
        {
            Need(datum != null && datum.Obj is Vertex,"视图左下角没有可复核的真实基准顶点");
            var origin = hole.DatumOrigin;
            Need(origin != null && origin.Table != null && Sw.Eq(origin.Table.GetFeature().Name,hole.GetFeature().Name),
                "原生基准未关联当前孔表");
            Annotation a = origin.GetAnnotation();
            Need(a != null && !a.IsDangling() && a.Visible != (int)swAnnotationVisibilityState_e.swAnnotationHidden,
                "孔表基准缺失、隐藏或悬空");
            double[] axes = Sw.Nums(origin.GetAxisPoints2());
            P symbol;
            // 轴线符号可以拖到轮廓外，交点只表示图面位置，不作为孔坐标零点。
            Need(Axis(axes,out symbol),"孔表基准轴方向无法核实 " + String.Join("/",axes.Select(x => Sw.F(x * 1000))));
            var attached = Sw.Items(a.GetAttachedEntities3());
            int count = a.GetAttachedEntityCount3();
            var types = Sw.Items(a.GetAttachedEntityTypes()).Select(Convert.ToInt32).ToArray();
            var vertices = attached.OfType<Vertex>().Select(v => new P(Sw.Nums(v.GetPoint())).Map(p.M)).ToArray();
            report.Say(p.Name + " · 孔表基准顶点 " + datum.Pos + "，全表 XY 反算 " + inferred +
                "，符号交点 " + symbol + "，原生附着 " + count + " / " + attached.Length +
                "，类型 [" + String.Join(",",types) + "]，顶点 [" + String.Join(" / ",vertices.Select(v => v.ToString())) + "]。");
            Need(Math.Abs(inferred.X-datum.Pos.X)/p.S <= MetreTolerance &&
                Math.Abs(inferred.Y-datum.Pos.Y)/p.S <= MetreTolerance,"孔表的 XY 坐标整体偏离预选基准顶点");
            // SW 文档说明 GetAttachedEntities3 对不支持的原点可返回 null。悬空状态已独立检查。
            // 只要 API 返回了具体顶点，就必须与所选点一致。每行仍以视图中真实的顶点复核。
            Need(count == attached.Length && vertices.All(pt => pt.D2(datum.Pos) < 1e-7),
                "孔表的关联实体数量或关联顶点与模型基准不符");
            Need(!types.Contains((int)swSelectType_e.swSelVERTICES) || vertices.Length > 0,"SW 声明的基准顶点无法解析");
            return datum.Pos;
        }

        static void Verify(TableAnnotation t, Profile p, List<Seg> holes, Ref datum, Report report)
        {
            Need(t != null && t.Type == HoleChart && !String.IsNullOrEmpty(Name(t)),"未创建原生孔表特征");
            Need(t.GetAnnotation().Visible != (int)swAnnotationVisibilityState_e.swAnnotationHidden,"孔表已隐藏");
            var hole = Hole(t);
            Need(hole.HoleTagsVisible && !hole.CombineTags && !hole.CombineSameSize,"孔标记已合并或不可见");
            Need(hole.GetTableAnnotationCount() == 1 && t.TotalRowCount == t.RowCount,"孔表被拆分或存在隐藏行");
            int nr = t.RowCount, header = t.GetHeaderCount(), style = t.GetHeaderStyle();
            int[] rows = Enumerable.Range(0,nr).Where(i => NativeTables.DataRow(i,nr,header,style)).ToArray();
            report.Say(p.Name + " · 原生孔表数据 " + rows.Length + " 行，表头 " + header +
                " 行，原生列 [" + String.Join(",",Enumerable.Range(0,t.ColumnCount).Select(j => t.GetColumnType2(j,false))) +
                "]，首行 [" + (rows.Length == 0 ? "" : String.Join(" / ",Enumerable.Range(0,t.ColumnCount).Select(j => Cell(t,rows[0],j)))) + "]。");
            Need(holes.Count > 0 && rows.Length == holes.Count,"孔表数据行 " + rows.Length + " 与实有圆孔 " + holes.Count + " 不一致");
            int xc = Find(t,swTableColumnTypes_e.swHoleTableColumnType_XLocation);
            int yc = Find(t,swTableColumnTypes_e.swHoleTableColumnType_YLocation);
            int tc = Find(t,swTableColumnTypes_e.swHoleTableColumnType_Tag);
            int dc = Find(t,swTableColumnTypes_e.swHoleTableColumnType_Size);
            var remaining = new List<Seg>(holes);
            var values = new Dictionary<string,P>(StringComparer.OrdinalIgnoreCase);
            var tags = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var native = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (int i in rows)
            {
                string tag = Cell(t,i,tc);
                Need(tag.Length > 0 && tag != "*" && tag != "-" && tags.Add(tag),"孔表序号缺失或重复 " + tag);
                string sx = Cell(t,i,xc), sy = Cell(t,i,yc), sd = Cell(t,i,dc);
                double x,y,d;
                Need(ReadValue(sx,false,out x),"孔 " + tag + " 的 X 坐标无法解析 " + sx);
                Need(ReadValue(sy,false,out y),"孔 " + tag + " 的 Y 坐标无法解析 " + sy);
                Need(ReadValue(sd,true,out d),"孔 " + tag + " 的孔径或加工特征无法核对 " + sd);
                values.Add(tag,new P(x*.001,y*.001,d*.001));
            }
            // 先按所有孔的坐标均值反算零点，行排序不影响此值。只有真实选中顶点可以充当零点。
            var inferred = InferredOrigin(holes,values.Values.ToList(),p.S);
            var zero = VerifyOrigin(hole,p,datum,inferred,report);
            foreach (var entry in values)
            {
                P v = entry.Value;
                Need(MatchOne(remaining,zero,p.S,v),"孔 " + entry.Key + " 的坐标 (" + v + ") 与直径 " + Sw.F(1000*v.Z) +
                    " 未唯一对应模型圆边");
            }
            // SW 版本与模板可能按数据行或含标题的表行索引返回标签。只接受集合逐一对应。
            for (int i = 0; i < nr && !native.SetEquals(tags); i++)
            {
                string assigned;
                try { assigned = (hole.get_HoleTag(i) ?? "").Trim(); }
                catch (COMException) { if (rows.Contains(i)) throw; continue; }
                if (assigned.Length > 0 && tags.Contains(assigned)) native.Add(assigned);
            }
            Need(native.SetEquals(tags) && remaining.Count == 0,"SW 孔标签与孔表行对应 " + native.Count + " / " +
                tags.Count + "，请核对 " + String.Join("、",tags.Except(native).Take(3)));
        }

        static void Remove(Maker m, TableAnnotation made, int oldOrigins, Profile p)
        {
            // 调用前已确认本页无孔表。只撤销已识别的本次新表，禁止删除源模型、已有注解或其他表。
            m.D.ClearSelection2(true);
            var all = Tables(m.Draw).Where(t => t.Type == HoleChart).ToArray();
            if (all.Length == 0 && made == null && p.V.GetDatumOriginCount() == oldOrigins) return;
            const string stop = "不能安全撤销本次未通过核验的孔表，已停止保存，请检查新工程图。";
            Need(all.Length == 1 && (made == null || Sw.Eq(Name(made),Name(all[0]))),stop);
            var table = all[0];
            SelectionMgr sm = m.D.ISelectionManager;
            var feature = Hole(table).GetFeature();
            bool selected = feature.Select2(false,0) && sm.GetSelectedObjectCount2(-1) == 1 &&
                sm.GetSelectedObjectType3(1,-1) == (int)swSelectType_e.swSelHOLETABLEFEATS;
            if (!selected)
            {
                m.D.ClearSelection2(true);
                selected = table.GetAnnotation().Select3(false,null) && sm.GetSelectedObjectCount2(-1) == 1 &&
                    sm.GetSelectedObjectType3(1,-1) == (int)swSelectType_e.swSelANNOTATIONTABLES;
            }
            Need(selected && m.D.Extension.DeleteSelection2(0),stop);
            m.D.ClearSelection2(true);
            m.D.EditRebuild3();
            Need(!Tables(m.Draw).Any(t => t.Type == HoleChart) && p.V.GetDatumOriginCount() == oldOrigins,stop);
        }

        internal static bool TryInsert(Maker m, Profile p, List<Seg> circles, SldWorks app)
        {
            if (m == null || p == null || app == null || circles == null || circles.Count == 0) return false;
            bool attempted = false;
            int oldOrigins = 0;
            TableAnnotation made = null;
            try
            {
                Need(p.V.ReferencedDocument is PartDoc && p.S > 0 && p.Measured,"仅支持已核对范围的零件正投影视图");
                Need(m.D.LengthUnit == (int)swLengthUnit_e.swMM,"孔表校验需要毫米制图纸");
                Need(Object.ReferenceEquals(app.IActiveDoc2,m.D),"目标工程图不是活动文档");
                var previous = Tables(m.Draw);
                Need(!previous.Any(t => t.Type == HoleChart),"当前页已有孔表，保留原表");
                string template = Template(app);
                Need(template != null,"SW 文件位置和安装目录中未找到标准 .sldholtbt 孔表模板");
                var datum = Corner(p);
                Need(datum != null,"左下角没有可关联的真实顶点");
                var holes = new List<Seg>();
                foreach (var ring in circles)
                {
                    Need(ring != null && Through(ring),"存在盲孔、孔向导或无法核实两端开口的孔");
                    Need(!holes.Any(other => other.C.D2(ring.C)/p.S < 1e-6),"存在同心多级孔或重复圆边");
                    holes.Add(ring);
                }
                oldOrigins = p.V.GetDatumOriginCount();
                Need(m.Draw.ActivateView(p.Name) && SelectAll(m,p,datum,holes),"无法逐个预选基准和目标圆边");
                bool numeric = template.EndsWith("--numbers.sldholtbt",StringComparison.OrdinalIgnoreCase);
                m.R.Say(p.Name + " · 预选基准 " + datum.Pos + " 和 " + holes.Count + " 条圆边，模板 " + Path.GetFileName(template));
                attempted = true;
                made = p.V.InsertHoleTable3(false,m.Page.Bounds.R,m.Page.Bounds.T,Anchor,numeric ? "1" : "A",
                    template,XYOrder,numeric ? Numbers : Letters,null) as TableAnnotation;
                Need(made != null,"SW 未返回原生孔表");
                m.D.ClearSelection2(true);
                var hole = Hole(made);
                hole.CombineSameSize = false;
                hole.CombineTags = false;
                hole.HoleTagsVisible = true;
                hole.SetHoleLocationPrecision(false,3);
                m.D.EditRebuild3();
                FormatNewTable(m,made);
                m.D.EditRebuild3();
                Place(m,made,previous);
                Verify(made,p,holes,datum,m.R);
                var record = new Record { Name=Name(made), View=p.Name, Count=holes.Count };
                Created.Remove(m.R);
                Created.Add(m.R,record);
                m.R.Say(p.Name + " · 原生孔表 " + record.Name + " 的 " + holes.Count + " 个孔位、孔径和序号已核对。");
                return true;
            }
            catch (Exception e)
            {
                if (attempted) Remove(m,made,oldOrigins,p);
                m.R.Say(p.Name + " · 孔表未采用，" + e.Message + "。继续标注尺寸。");
                return false;
            }
            finally { m.D.ClearSelection2(true); }
        }

        internal static void Audit(ModelDoc2 drawing, Report r)
        {
            string viewName = "";
            try
            {
                Record expected;
                Created.TryGetValue(r,out expected);
                var tables = Tables((DrawingDoc)drawing).Where(t => t.Type == HoleChart).ToArray();
                if (expected != null)
                    Need(tables.Length == 1 && Sw.Eq(Name(tables[0]),expected.Name),"本次建立的孔表丢失或名称不符");
                if (tables.Length == 0) return;
                View[] views = Sw.Views(drawing);
                foreach (var table in tables)
                {
                    string name = Name(table);
                    var owners = views.Where(view => Sw.Items(view.GetDatumOrigins()).OfType<DatumOrigin>()
                        .Any(o => o.Table != null && Sw.Eq(o.Table.GetFeature().Name,name))).ToArray();
                    Need(owners.Length == 1,"无法唯一确认孔表 " + name + " 的所属视图");
                    var v = owners[0]; viewName = v.Name;
                    Need(expected == null || Sw.Eq(expected.View,viewName),"孔表关联到了其他视图");
                    Need(drawing.LengthUnit == (int)swLengthUnit_e.swMM && v.ReferencedDocument is PartDoc,
                        "孔表并非毫米制单件孔表");
                    var p = new Profile(v.ReferencedDocument,v,r);
                    Need(p.Measured && p.S > 0,"未能核实孔表视图范围");
                    var seen = new List<Seg>();
                    foreach (var s in p.Edges.Where(q => q.Full && Through(q)))
                        if (!seen.Any(other => other.C.D2(s.C) < 1e-7 && Math.Abs(other.R-s.R) < 1e-7)) seen.Add(s);
                    Need(expected == null || expected.Count == seen.Count,"孔表原始孔数与重建后几何不符");
                    Verify(table,p,seen,Corner(p),r);
                    var b = Extent(table);
                    double w=0,h=0;
                    ((Sheet)((DrawingDoc)drawing).GetCurrentSheet()).GetSize(ref w,ref h);
                    Need(b.Inside(new Box(0,0,w,h)) && !views.Any(q => new Box(q).Overlaps(b)),"孔表已越界或与视图重叠");
                    r.Say(viewName + " · 已核实原生孔表 " + name + " 与 " + seen.Count + " 个模型圆孔。");
                }
            }
            catch (Exception e) { r.Flag("原生孔表核对未通过，" + e.Message + "。",viewName,""); }
        }
    }
}
