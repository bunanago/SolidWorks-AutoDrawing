using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;
using View = SolidWorks.Interop.sldworks.View;

namespace SwDesk
{
    /// <summary>SW 2022 原生明细表及序号。所有坐标均为工程图纸空间的米。</summary>
    public static class NativeTables
    {
        private const int Bom = (int)swTableAnnotationType_e.swTableAnnotation_BillOfMaterials;
        private const int Cut = (int)swTableAnnotationType_e.swTableAnnotation_WeldmentCutList;
        private const int TopLevel = (int)swBomType_e.swBomType_TopLevelOnly;
        private const int TopRight = (int)swBOMConfigurationAnchorType_e.swBOMConfigurationAnchor_TopRight;
        private const int Circle = (int)swBalloonStyle_e.swBS_Circular;
        private const int ItemNumber = (int)swBalloonTextContent_e.swBalloonTextItemNumber;
        // 读回的 INote 枚举与写入 BalloonOptions 的枚举不同，项目号分别为 2 和 1。
        private const int ItemTextStyle = (int)swDetailingNoteTextContent_e.swDetailingNoteTextItemNumber;
        private const int KeepOrder = (int)swBalloonItemNumbersOrder_e.swBalloonItemNumbers_DoNotChangeItemNumbers;
        private static readonly StringComparer CI = StringComparer.OrdinalIgnoreCase;
        // 保存前的再次审核可能仍命中同一 SW 圆心缓存。仅保留坐标，弱引用不延长工程图寿命。
        private static readonly ConditionalWeakTable<ModelDoc2, Dictionary<string, double[]>> Moves =
            new ConditionalWeakTable<ModelDoc2, Dictionary<string, double[]>>();

        public static void Insert(SldWorks app, ModelDoc2 source, ModelDoc2 drawing, View[] views,
            bool weldment, double tableRight, double tableTop, double areaWidth, double areaHeight,
            string tableTemplate, Action<string> log, Action<string> warn)
        {
            Report report = new Report(log, warn);
            try
            {
                if (app == null || source == null || drawing == null || !(drawing is DrawingDoc)
                    || views == null || views.Length == 0 || views[0] == null)
                {
                    report.Warn("未获得完整的工程图、主视图或源模型，未插入明细表。");
                    return;
                }
                if ((weldment && !(source is PartDoc)) || (!weldment && !(source is AssemblyDoc)))
                {
                    report.Warn("模型类型与所需明细表不匹配，未插入明细表。");
                    return;
                }
                ModelDoc2 active = app.IActiveDoc2;
                if (!Object.ReferenceEquals(active, drawing) && (active == null || !(active is DrawingDoc)
                    || !Eq(active.GetTitle(), drawing.GetTitle()) || !Eq(active.GetPathName(), drawing.GetPathName())))
                {
                    report.Warn("请在目标工程图处于活动状态时插入明细表。");
                    return;
                }
                Box area = new Box(tableRight - areaWidth, tableTop - areaHeight, tableRight, tableTop);
                DrawingDoc doc = (DrawingDoc)drawing;
                Box sheet = SheetBox((Sheet)doc.GetCurrentSheet());
                if (!area.Valid || !sheet.Contains(area, 0.0001))
                {
                    report.Warn("预留明细表区域无效或超出图纸边界。");
                    return;
                }
                List<View> allViews = SheetViews(doc);
                if (Tables(allViews).Count > 0 || Balloons(allViews).Count > 0)
                {
                    report.Warn("本页已有明细表、切割清单或序号气泡，已保留原内容，跳过自动插入。");
                    return;
                }
                View main = views[0];
                string config = main.ReferencedConfiguration;
                if (!SameSource(main, source) || String.IsNullOrWhiteSpace(config))
                {
                    report.Warn("无法核实主视图引用的源模型及配置，未插表。");
                    return;
                }
                List<View> targets = views.Where(v => v != null && SameSource(v, source)
                    && Eq(v.ReferencedConfiguration, config) && allViews.Any(x => Eq(x.GetName2(), v.GetName2()))).ToList();
                if (!targets.Contains(main))
                {
                    report.Warn("主视图不在当前图纸页。");
                    return;
                }
                if (targets.Count != views.Length) report.Warn("跳过了与主视图的模型、配置或图纸页不匹配的视图。");
                string template = ResolveTemplate(app, weldment, tableTemplate);
                if (String.IsNullOrEmpty(template))
                {
                    report.Warn("未找到可用的" + (weldment ? "切割清单模板 .sldwldtbt" : "材料明细表模板 .sldbomtbt")
                        + "，请检查指定文件或 SW 文件位置。");
                    return;
                }
                string tableConfig = weldment ? WeldConfiguration(source, config) : config;
                if (String.IsNullOrEmpty(tableConfig))
                {
                    report.Warn("未找到与视图配置唯一对应的焊接状态配置。请在 SW 检查焊件派生配置及切割清单。");
                    return;
                }
                report.Log((weldment ? "焊件切割清单" : "顶层 BOM") + "，配置 " + tableConfig + "，模板 " + Path.GetFileName(template));
                drawing.ClearSelection2(true);
                try
                {
                    TableAnnotation table = InsertTable(main, weldment, tableConfig, template, area, report);
                    if (table == null)
                    {
                        report.Warn(weldment ? CutListHelp : "SW 未建立原生顶层 BOM，请检查模板及装配体轻化、压缩与引用状态。");
                        return;
                    }
                    drawing.EditRebuild3();
                    string tableName = FeatureName(table);
                    if (String.IsNullOrWhiteSpace(tableName) || !ValidateConfig(table, tableConfig, report))
                    {
                        report.Warn("未能确认明细表特征名或配置，已停止自动标序号。");
                        return;
                    }
                    if (!weldment && String.IsNullOrWhiteSpace(tableTemplate))
                    {
                        FormatDefaultBom(table, drawing, area, report);
                        drawing.EditRebuild3();
                    }
                    PositionTable(table, area, drawing, String.IsNullOrWhiteSpace(tableTemplate), report);
                    List<View> linked = new List<View>();
                    foreach (View view in targets)
                    {
                        if (!Linked(view, tableName))
                            Read(() => view.SetKeepLinkedToBOM(true, tableName), false);
                        if (Linked(view, tableName)) linked.Add(view);
                        else report.Warn("视图 " + view.GetName2() + " 未能链接到明细表 " + tableName + "。");
                    }
                    drawing.EditRebuild3();
                    Catalog catalog = ReadCatalog(table, source, config, report);
                    if (catalog.Rows.Count == 0 || linked.Count == 0)
                    {
                        report.Warn(weldment ? CutListHelp : "无有效明细行或没有视图链接到表格，未创建气泡。");
                        return;
                    }
                    // 仅选中一个视图，防止 AutoBalloon5 对整张图的相同组件重复标号。
                    linked.Reverse();
                    AutoBalloons(drawing, doc, linked[0], catalog, report);
                    drawing.EditRebuild3();
                    CompleteBalloons(drawing, doc, linked, catalog, report);
                    drawing.EditRebuild3();
                    List<Balloon> notes = Balloons(allViews);
                    Arrange(notes, allViews, sheet, area, TableBounds(table), report);
                    var moved = Moves.GetOrCreateValue(drawing);
                    foreach (Balloon n in notes)
                        if (n.BeforeMove != null) moved[n.Key] = n.BeforeMove;
                    drawing.EditRebuild3();
                    drawing.GraphicsRedraw2();
                    CheckPage(allViews, sheet, area, table, source, config, report, moved);
                }
                finally { drawing.ClearSelection2(true); }
            }
            catch (Exception e) { report.Warn("明细表或序号未能处理完毕，" + Explain(e)); }
        }

        /// <summary>重开后仅查询原生对象，不改表格、视图、选择集或源模型。</summary>
        public static void Audit(ModelDoc2 drawing, Action<string> log, Action<string> warn, Action<int,int> numberedRows=null)
        {
            Report report = new Report(log, warn){NumberedRows=numberedRows};
            try
            {
                DrawingDoc doc = drawing as DrawingDoc;
                if (doc == null) { report.Warn("无法在非工程图中核对明细表。"); return; }
                List<View> views = SheetViews(doc);
                List<TableAnnotation> tables = Tables(views);
                View first = views.FirstOrDefault(v => Read(() => v.ReferencedDocument, null) != null);
                ModelDoc2 source = first == null ? null : first.ReferencedDocument;
                if (tables.Count == 0)
                {
                    if (source is AssemblyDoc || (source is PartDoc && ((PartDoc)source).IsWeldment()
                        && Items(((PartDoc)source).GetBodies2((int)swBodyType_e.swSolidBody, false)).Count() > 1)
                        || Balloons(views).Count > 0)
                        report.Warn("当前页重开后没有找到原生明细表或切割清单，无法确认序号。");
                    return;
                }
                if (tables.Count != 1)
                {
                    report.Warn("当前页有多张或拆分的原生明细表，无法按单张明细表核对气泡。");
                    return;
                }
                string name = FeatureName(tables[0]);
                View linked = views.FirstOrDefault(v => Linked(v, name) && Read(() => v.ReferencedDocument, null) != null);
                if (linked == null) report.Warn("重开后未找到链接到该表的模型视图。");
                else { first = linked; source = linked.ReferencedDocument; }
                if (source == null)
                {
                    report.Warn("未解析到明细表对应的模型，无法核对引用。");
                    return;
                }
                Dictionary<string, double[]> moved = null;
                if (String.IsNullOrEmpty(drawing.GetPathName())) Moves.TryGetValue(drawing, out moved);
                CheckPage(views, SheetBox((Sheet)doc.GetCurrentSheet()), new Box(), tables[0],
                    source, first.ReferencedConfiguration, report, moved);
            }
            catch (Exception e) { report.Warn("重开后未能完成明细表核对，" + Explain(e)); }
        }

        private const string CutListHelp = "切割清单未就绪，请在 SW 源焊件中核对焊接状态、更新切割清单并保存后重试。工具不会修改源焊件。";

        private sealed class Report
        {
            internal Action<int,int> NumberedRows;
            private readonly Action<string> log, warn;
            private readonly HashSet<string> messages = new HashSet<string>();
            internal Report(Action<string> logger, Action<string> warning)
            {
                log = logger ?? delegate { };
                warn = warning ?? log;
            }
            internal void Log(string s) { log(s); }
            internal void Warn(string s) { if (messages.Add(s)) warn(s); }
        }

        private static string Explain(Exception e)
        {
            return e.Message + " (0x" + e.HResult.ToString("X8", CultureInfo.InvariantCulture) + ")";
        }
        // 某些可选接口在视图类型或实体不适用时会返回 COM 错误。关键读数另有显式校验。
        private static T Read<T>(Func<T> get, T missing)
        {
            try { return get(); }
            catch (COMException) { return missing; }
            catch (InvalidCastException) { return missing; }
            catch (InvalidComObjectException) { return missing; }
            catch (ArgumentException) { return missing; }
        }

        private static string Clean(string s) { return (s ?? "").Trim(); }
        private static bool Eq(string a, string b) { return CI.Equals(Clean(a), Clean(b)); }
        private static IEnumerable<object> Items(object data)
        {
            Array a = data as Array;
            if (a != null) foreach (object item in a) if (item != null) yield return item;
        }

        private static bool SameSource(View v, ModelDoc2 source)
        {
            ModelDoc2 model = Read(() => v.ReferencedDocument, null);
            return model != null && (Object.ReferenceEquals(model, source)
                || (!String.IsNullOrEmpty(source.GetPathName()) && Eq(source.GetPathName(), model.GetPathName())));
        }

        private static string ResolveTemplate(SldWorks app, bool weld, string requested)
        {
            string ext = weld ? ".sldwldtbt" : ".sldbomtbt";
            string file = Clean(requested).Trim('"');
            List<string> dirs = new List<string>();
            if (file.Length > 0)
            {
                if (!Eq(Path.GetExtension(file), ext)) return null;
                if (File.Exists(file)) return Path.GetFullPath(file);
                if (Path.IsPathRooted(file) || file != Path.GetFileName(file)) return null;
            }
            int pref = (int)(weld ? swUserPreferenceStringValue_e.swFileLocationsWeldmentCutListTemplates
                                  : swUserPreferenceStringValue_e.swFileLocationsBOMTemplates);
            string paths = Read(() => app.GetUserPreferenceStringValue(pref), "") ?? "";
            foreach (string path in paths.Split(new[] { ';', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
            {
                string dir = System.Environment.ExpandEnvironmentVariables(path.Trim().Trim('"'));
                if (Directory.Exists(dir)) dirs.Add(dir);
            }
            string root = Clean(app.GetExecutablePath()).Trim('"');
            if (Eq(Path.GetExtension(root), ".exe")) root = Path.GetDirectoryName(root);
            if (!String.IsNullOrEmpty(root))
            {
                string lang = Read(() => app.GetCurrentLanguage(), "");
                foreach (string folder in new[] { "chinese-simplified", lang, "english" })
                    if (!String.IsNullOrEmpty(folder)) dirs.Add(Path.Combine(root, "lang", folder));
            }
            string[] names = file.Length > 0 ? new[] { file } : weld
                ? new[] { "gb-weldtable.sldwldtbt", "cut list.sldwldtbt", "weldtable-standard.sldwldtbt" }
                : new[] { "gb-bom-material.sldbomtbt", "bom-standard.sldbomtbt", "bom-material.sldbomtbt" };
            foreach (string name in names)
                foreach (string dir in dirs.Distinct(CI))
                {
                    string candidate = Path.Combine(dir, name);
                    if (File.Exists(candidate)) return candidate;
                }
            return null;
        }

        // 不依赖本地化名称，不借用其他产品配置的焊接状态。
        private static string WeldConfiguration(ModelDoc2 source, string config)
        {
            Configuration c = source.GetConfigurationByName(config) as Configuration;
            if (c == null) return null;
            int welded = (int)swConfigurationType_e.swConfiguration_AsWelded;
            if (c.Type == welded) return c.Name;
            Configuration[] children = Items(c.GetChildren()).OfType<Configuration>().Where(k => k.Type == welded).ToArray();
            if (children.Length == 1) return children[0].Name;
            if (children.Length > 1) return null;
            // 无自动派生配置的焊件只允许使用当前视图本身，随后读取实际表格配置确认。
            if (c.Type == (int)swConfigurationType_e.swConfiguration_Standard && ((PartDoc)source).IsWeldment()
                && source.GetConfigurationCount() == 1) return c.Name;
            return null;
        }

        private static List<View> SheetViews(DrawingDoc drawing)
        {
            List<View> result = new List<View>();
            for (View v = drawing.GetFirstView() as View; v != null; v = v.GetNextView() as View)
                result.Add(v);
            return result;
        }

        private static List<TableAnnotation> Tables(IEnumerable<View> views)
        {
            List<TableAnnotation> result = new List<TableAnnotation>();
            foreach (View v in views)
            {
                foreach (TableAnnotation t in Items(v.GetTableAnnotations()).OfType<TableAnnotation>())
                    if ((t.Type == Bom || t.Type == Cut) && !result.Contains(t)) result.Add(t);
            }
            return result;
        }

        private static string FeatureName(TableAnnotation t)
        {
            return t.Type == Cut
                ? ((WeldmentCutListAnnotation)t).WeldmentCutListFeature.GetFeature().Name
                : ((BomTableAnnotation)t).BomFeature.GetFeature().Name;
        }
        private static bool Linked(View v, string name)
        {
            return !String.IsNullOrWhiteSpace(name) && Read(() => v.GetKeepLinkedToBOM()
                && Eq(v.GetKeepLinkedToBOMName(), name), false);
        }

        private static string[] VisibleConfigurations(BomFeature feature)
        {
            object flags = null;
            return Items(feature.GetConfigurations(true, ref flags)).OfType<string>().ToArray();
        }

        private static TableAnnotation InsertTable(View main, bool weld, string config, string template, Box area, Report report)
        {
            if (weld)
                return main.InsertWeldmentTable(false, area.Right, area.Top, TopRight, config, template) as TableAnnotation;
            // SW 要求顶层 BOM 的 Configuration 传空。改配置只作用于刚创建的 BOM。
            BomTableAnnotation bom = main.InsertBomTable4(false, area.Right, area.Top, TopRight, TopLevel,
                "", template, false, (int)swNumberingType_e.swNumberingType_None, false);
            if (bom == null) return null;
            BomFeature f = bom.BomFeature;
            string[] visible = VisibleConfigurations(f);
            if (visible.Length != 1 || !Eq(visible[0], config))
            {
                object visibility = null;
                string[] names = Items(f.GetConfigurations(false, ref visibility)).OfType<string>().ToArray();
                bool[] enabled = names.Select(n => Eq(n, config)).ToArray();
                if (enabled.Count(b => b) != 1 || !f.SetConfigurations(false, enabled, names))
                    report.Warn("SW 未能将新建顶层 BOM 限定到视图配置，请核对配置列。");
            }
            return (TableAnnotation)bom;
        }

        private static bool ValidateConfig(TableAnnotation table, string expected, Report report)
        {
            if (table.Type == Cut)
            {
                string actual = ((WeldmentCutListAnnotation)table).WeldmentCutListFeature.Configuration;
                if (String.IsNullOrEmpty(expected) || !Eq(actual, expected))
                {
                    report.Warn("切割清单配置与焊接状态不符，实际 " + Clean(actual) + "，预期 " + Clean(expected) + "。");
                    return false;
                }
            }
            else
            {
                BomFeature feature = ((BomTableAnnotation)table).BomFeature;
                string[] visible = VisibleConfigurations(feature);
                if (feature.TableType != TopLevel || visible.Length != 1 || !Eq(visible[0], expected))
                {
                    report.Warn("顶层 BOM 配置不匹配，实际 " + String.Join("、", visible) + "，预期 " + Clean(expected) + "。");
                    return false;
                }
            }
            return true;
        }

        private sealed class Row
        {
            internal int Quantity;
            internal string Folder;
        }

        private sealed class Catalog
        {
            internal bool Weld;
            internal string RootName;
            internal readonly Dictionary<string, Row> Rows = new Dictionary<string, Row>(CI);
            internal readonly Dictionary<string, string> Components = new Dictionary<string, string>(CI);
            internal readonly Dictionary<string, string> Bodies = new Dictionary<string, string>(CI);
            internal readonly Dictionary<string, int> Groups = new Dictionary<string, int>(CI);

            internal string ItemForComponent(Component2 c)
            {
                return c == null ? null : ItemForName(Components, c.Name2, RootName);
            }

            internal string FolderForBody(Body2 body)
            {
                string name;
                return body != null && Bodies.TryGetValue(Clean(body.Name), out name) ? name : null;
            }
        }

        // GetVisibleComponents 在绘图上下文中会带上“总装名-视图序号/”前缀。
        // 先检查完整实例路径，仅剥离已确认的总装前缀。切勿用末尾零件名猜测所属子装配。
        internal static string ItemForName(IDictionary<string, string> components, string name, string root)
        {
            name = Clean(name);
            string id;
            if (components.TryGetValue(name, out id)) return id;
            int first = name.IndexOf('/');
            if (first > 0 && !String.IsNullOrEmpty(root))
            {
                string prefix = name.Substring(0, first);
                if (Eq(prefix, root) || (prefix.StartsWith(root + "-", StringComparison.OrdinalIgnoreCase)
                    && NumericId(prefix.Substring(root.Length + 1)))) name = name.Substring(first + 1);
            }
            while (name.Length > 0)
            {
                if (components.TryGetValue(name, out id)) return id;
                int split = name.LastIndexOf('/');
                if (split < 0) break;
                name = name.Substring(0, split);
            }
            return null;
        }

        private static int NativeColumn(TableAnnotation table, int index)
        {
            int type = Read(() => table.GetColumnType2(index, false), -1);
            if (type > 0) return type;
            return Read(() =>
            {
                object data;
                int status;
                return table.GetColumnType3(index, false, out data, out status);
            }, -1);
        }

        private static string PropertyColumn(TableAnnotation t, ModelDoc2 drawing, int col, HashSet<string> known,
            bool requireEveryRow, params string[] names)
        {
            // 直接验证 SW 的解析结果。切换列属性只改新建表，无需打开组件或切换组件配置。
            int nr = t.RowCount, header = t.GetHeaderCount(), style = t.GetHeaderStyle();
            foreach (string name in names)
            {
                if (!known.Contains(name)) continue;
                int status = Read(() => t.SetColumnType3(col,
                    (int)swTableColumnTypes_e.swBomTableColumnType_CustomProperty, false, name), -1);
                if (status != (int)swColumnTypeStatus_e.swColumnTypeStatus_Success) continue;
                drawing.EditRebuild3();
                bool any = false, full = true;
                for (int i = 0; i < nr; i++)
                {
                    if (!DataRow(i, nr, header, style)) continue;
                    string cell = Cell(t, i, col);
                    bool valid = PropertyValue(cell).Length > 0;
                    any |= valid;
                    full &= valid;
                }
                if (any && (!requireEveryRow || full)) return name;
            }
            return "";
        }

        private static string[] DataCells(TableAnnotation t, int col)
        {
            int rows = t.RowCount, header = t.GetHeaderCount(), style = t.GetHeaderStyle();
            return Enumerable.Range(0, rows).Where(i => DataRow(i, rows, header, style))
                .Select(i => Cell(t, i, col)).ToArray();
        }

        internal static string PropertyValue(string raw)
        {
            string value = Clean(raw);
            if (value.Length == 0 || value == "-" || value == "*" || value.StartsWith("$PRP", StringComparison.OrdinalIgnoreCase)
                || value == "#VALUE!" || value == "#ERROR!") return "";
            switch (value.Trim('“', '”', '「', '」', '＂', '"').Trim())
            {
                case "图样代号": case "图样名称": case "材料标记": case "材料名称": return "";
                default: return value;
            }
        }

        internal static string[] CombineNumbers(string[] direct, string[] alias)
        {
            if (direct.Length != alias.Length) return null;
            return direct.Select((number, i) => PropertyValue(number).Length == 0 ? PropertyValue(alias[i]) : number).ToArray();
        }

        private static bool NeedSeparateCode(TableAnnotation t, ModelDoc2 drawing, HashSet<string> props, int codeCol, Report report)
        {
            // 新表的单重列先用来核对代号原生取值。不向任何一行写入静态文字。
            const int spare = 5;
            if (PropertyColumn(t, drawing, spare, props, false, "代号") != "代号") return false;
            string[] primary = DataCells(t, codeCol);
            string[] expected = CombineNumbers(primary, DataCells(t, spare));
            if (expected == null) { report.Warn("图号与代号的行数不符，已保留两列。"); return true; }
            if (primary.SequenceEqual(expected)) return false;
            const int equation = (int)swTableColumnTypes_e.swBomTableColumnType_Equation;
            // SW 在列标题与属性重名时可能将属性解释为自引用，先临时区分两者。
            t.SetColumnTitle2(codeCol, "图纸编号", false);
            t.SetColumnTitle2(spare, "引用代号", false);
            const string expression = "IF(`图号`<>\"\";`图号`;`代号`)";
            string property = expression.Replace('`', '\'');
            var statuses = new List<string>();
            foreach (string formula in new[] { expression, property, "{}" + expression, "{}" + property,
                "=" + expression, "=" + property })
            {
                int status = Read(() => t.SetColumnType3(codeCol, equation, false, formula), -1);
                if (status != 0) { statuses.Add(status.ToString()); continue; }
                drawing.EditRebuild3();
                int actualType = NativeColumn(t, codeCol);
                string[] actual = DataCells(t, codeCol);
                statuses.Add(actualType + "/" + expected.Zip(actual, (x, y) => x == y).Count(match => match));
                if (actualType == equation && expected.SequenceEqual(actual))
                {
                    report.Log("图号与代号已用原生 BOM 公式合并，逐行比对通过。");
                    return false;
                }
            }
            if (PropertyColumn(t, drawing, codeCol, props, false, "图号") != "图号"
                || !primary.SequenceEqual(DataCells(t, codeCol))) report.Warn("SW 未能还原图号列，请校验自定义属性。");
            report.Log("当前表格不能无损合并图号与代号，保留两个原生属性列。公式状态 " + String.Join("、", statuses) + "。");
            return true;
        }

        private static void FormatDefaultBom(TableAnnotation table, ModelDoc2 drawing, Box area, Report report)
        {
            // 仅修改自动选择模板创建的这一个新表。保留 SW 计算的数量列，永不写数据行文本。
            const int part = (int)swTableColumnTypes_e.swBomTableColumnType_PartNumber;
            const int item = (int)swTableColumnTypes_e.swBomTableColumnType_ItemNumber;
            const int qty = (int)swTableColumnTypes_e.swBomTableColumnType_Quantity;
            int[] types = Enumerable.Range(0, table.ColumnCount).Select(j => NativeColumn(table, j)).ToArray();
            bool gb = types.Length == 8 && types[0] == item && types[3] == qty;
            if (!gb && (!types.Contains(part) || !types.Contains(item) || !types.Contains(qty)))
            {
                report.Warn("自动模板的明细列结构不同于 SW 标准模板，已保留原结构，请核对名称、数量和重量。");
                return;
            }
            int nameCol = Array.IndexOf(types, part);
            string code = "", name = "";
            bool separate = false;
            if (gb)
            {
                HashSet<string> properties = new HashSet<string>(Items(Read(
                    () => ((BomTableAnnotation)table).GetAllCustomProperties(), null)).OfType<string>(), CI);
                if (nameCol < 0) nameCol = 2;
                int codeCol = nameCol == 2 ? 1 : 2;
                name = PropertyColumn(table, drawing, nameCol, properties, true, "名称", "零部件名称", "零件名称");
                if (name.Length == 0)
                {
                    if (NativeColumn(table, nameCol) != part && table.SetColumnType3(nameCol, part, false, false) != 0)
                        report.Warn("未能把名称列设置为模型零部件号，请检查组件属性。");
                    if (NativeColumn(table, nameCol) == part)
                        ((BomTableAnnotation)table).SetColumnUseTitleAsPartNumber(nameCol, false);
                }
                string[] numbers = Properties.NumberNames(Properties.DrawingNumberField);
                code = PropertyColumn(table, drawing, codeCol, properties, false, numbers);
                if (code == "图号" && numbers.Contains("代号", CI) && properties.Contains("代号"))
                    separate = NeedSeparateCode(table, drawing, properties, codeCol, report);
                if (code.Length > 0 && DataCells(table, codeCol).Any(cell => PropertyValue(cell).Length == 0)
                    && numbers.Any(key => !Eq(key,code) && !(code == "图号" && key == "代号") && properties.Contains(key)))
                    report.Warn("部分组件的图号列为空，表中还存在其他图号字段。请逐行核对公司属性及引用配置。");
                PropertyColumn(table, drawing, 4, properties, false, "材料", "材质", "Material", "SW-Material");
                // GB 的单重和总重列缺少密度时会显示 0.00。精简版不显示重量，不回写源件。
                for (int j = types.Length - 1; j >= 0; j--)
                {
                    if (j == 0 || j == 3 || j == 4 || j == nameCol || (j == codeCol && code.Length > 0) || (j == 5 && separate)) continue;
                    if (!table.DeleteColumn2(j, false))
                    {
                        report.Warn("SW 未能移除自动模板的非必要列，请复核明细表。");
                        return;
                    }
                }
                if (code.Length == 0) nameCol = 1;
            }
            double width = Math.Min(0.180, area.Width);
            for (int j = 0; j < table.ColumnCount; j++)
            {
                int kind = NativeColumn(table, j);
                bool named = kind == part || (gb && j == nameCol);
                bool numbered = gb && code.Length > 0 && j == (nameCol == 1 ? 2 : 1);
                string label = kind == item ? "序号" : kind == qty ? "数量" : named ? "零部件名称"
                    : numbered && kind == (int)swTableColumnTypes_e.swBomTableColumnType_Equation ? "图纸编号" : numbered ? code
                    : separate && j == 5 ? "代号" : gb ? "材料" : null;
                if (label == null) continue;
                if (!table.SetColumnTitle2(j, label, false) && !Eq(table.GetColumnTitle2(j, false), label))
                    report.Warn("未能设置明细表列名“" + label + "”。");
                if (gb && table.ColumnCount == (separate ? 6 : code.Length > 0 ? 5 : 4) && width > 0.08)
                {
                    double ratio = code.Length == 0 ? (kind == item || kind == qty ? 0.105 : named ? 0.53 : 0.26)
                        : (kind == item || kind == qty ? 0.09 : numbered ? 0.23 : named ? 0.35 : 0.24);
                    if (separate) ratio = kind == item || kind == qty ? 0.08 : named ? 0.28 : j == 4 ? 0.2 : 0.18;
                    table.SetColumnWidth(j, width * ratio, (int)swTableRowColSizeChangeBehavior_e.swTableRowColChange_TableSizeCanChange);
                }
            }
        }

        internal static bool DataRow(int i, int count, int header, int style)
        {
            if (i < 0 || i >= count) return false;
            if (style == (int)swTableHeaderPosition_e.swTableHeader_Top) return i >= header;
            if (style == (int)swTableHeaderPosition_e.swTableHeader_Bottom) return i < count - header;
            return true;
        }

        internal static int Quantity(string value)
        {
            decimal q;
            string text = Clean(value);
            if ((!Decimal.TryParse(text, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out q)
                && !Decimal.TryParse(text, NumberStyles.AllowDecimalPoint, CultureInfo.CurrentCulture, out q))
                || q <= 0 || q > Int32.MaxValue || q != Decimal.Truncate(q)) return -1;
            return (int)q;
        }

        private static string Cell(TableAnnotation table, int row, int col)
        {
            if (col < 0) return "";
            return Clean(Read(() => table.get_DisplayedText2(row, col, false), ""));
        }

        private static Catalog ReadCatalog(TableAnnotation table, ModelDoc2 source, string config, Report report)
        {
            Catalog c = new Catalog { Weld = table.Type == Cut, RootName = Path.GetFileNameWithoutExtension(source.GetPathName()) };
            int itemCol = -1, quantityCol = -1, nameCol = -1, partCol = -1;
            List<int> weightCols = new List<int>();
            List<int> propertyCols = new List<int>();
            int nr = table.RowCount, nc = table.ColumnCount;
            int header = table.GetHeaderCount(), style = table.GetHeaderStyle();
            for (int j = 0; j < nc; j++)
            {
                int kind = NativeColumn(table, j);
                if (kind == (int)swTableColumnTypes_e.swBomTableColumnType_ItemNumber ||
                    kind == (int)swTableColumnTypes_e.swWeldTableColumnType_ItemNumber) itemCol = j;
                if (kind == (int)swTableColumnTypes_e.swBomTableColumnType_Quantity ||
                    kind == (int)swTableColumnTypes_e.swWeldTableColumnType_Quantity) quantityCol = j;
                if (kind == (int)swTableColumnTypes_e.swWeldTableColumnType_CutListName) nameCol = j;
                if (kind == (int)swTableColumnTypes_e.swBomTableColumnType_PartNumber) partCol = j;
                string title = Clean(Read(() => table.GetColumnTitle2(j, false), "")).ToUpperInvariant().Replace(" ", "");
                if (title == "图号" || title == "代号" || title == "图纸编号" || title == "材料" || title.Contains("名称"))
                    propertyCols.Add(j);
                if (title.Contains("名称") || title == "NAME" || title.Contains("零部件名")) partCol = j;
                if (title.Contains("单重") || title.Contains("总重") || title.Contains("重量") ||
                    title.Contains("质量") || title.Contains("MASS") || title.Contains("WEIGHT")) weightCols.Add(j);
            }
            if (itemCol < 0) report.Warn("明细表中未识别到原生项目序号列。请检查模板。");
            if (quantityCol < 0) report.Warn("明细表中未识别到原生数量列。请检查模板。");
            if (!c.Weld && partCol < 0) report.Warn("未识别到零部件名称列，请检查明细表模板。");
            if (table.TotalRowCount > nr) report.Warn("明细表存在隐藏行，需另行核对隐藏项。");
            if (c.Weld)
            {
                ReadCutGroups(source, c, report);
                if (itemCol < 0) return c;
            }
            BomTableAnnotation bom = c.Weld ? null : (BomTableAnnotation)table;
            for (int i = 0; i < nr; i++)
            {
                if (!DataRow(i, nr, header, style)) continue;
                string value = Cell(table, i, itemCol);
                string id = value;
                int q = Quantity(Cell(table, i, quantityCol));
                if (!c.Weld)
                {
                    foreach (int col in propertyCols)
                    {
                        string shown = Cell(table, i, col);
                        if (shown.Length > 0 && PropertyValue(shown).Length == 0)
                            report.Warn("明细表序号 " + id + " 的“" + table.GetColumnTitle2(col, false) + "”显示模板占位符，请核对组件属性。");
                    }
                    if (partCol >= 0 && Cell(table, i, partCol).Length == 0)
                        report.Warn("明细表第 " + (i + 1) + " 行的零部件名称为空，请检查模板列来源。");
                    foreach (int col in weightCols)
                    {
                        double mass;
                        if (double.TryParse(Cell(table, i, col), NumberStyles.Float, CultureInfo.InvariantCulture, out mass) && mass <= 0)
                            report.Warn("明细表含零值或负值重量，请确认材质密度及模板精度，不能以此为有效重量。");
                    }
                    string nativeId, part;
                    int actual = bom.GetComponentsCount2(i, config, out nativeId, out part);
                    nativeId = Clean(nativeId);
                    if (nativeId.Length > 0) id = nativeId;
                    if (itemCol >= 0 && !Eq(value, nativeId))
                        report.Warn("BOM 第 " + (i + 1) + " 行的显示序号与原生组件序号不一致。");
                    if (actual <= 0) report.Warn("BOM 第 " + (i + 1) + " 行未解析到组件。请还原轻化组件并检查排除项。");
                    if (q > 0 && actual != q) report.Warn("序号 " + id + " 的显示数量与原生组件数不一致，请核对单位与数量覆盖。");
                    Component2[] members = Items(bom.GetComponents2(i, config)).OfType<Component2>().ToArray();
                    if (members.Length != actual) report.Warn("BOM 序号 " + id + " 的组件引用未全部解析。");
                    foreach (Component2 comp in members)
                    {
                        string key = Clean(comp.Name2);
                        if (key.Length == 0 || c.Components.ContainsKey(key))
                            report.Warn("BOM 序号 " + id + " 存在无名组件或重复实例引用。");
                        else c.Components.Add(key, id);
                    }
                }
                if (!ItemValid(id)) { report.Warn("明细表第 " + (i + 1) + " 行缺失有效的原生序号。"); continue; }
                if (q < 1) report.Warn("序号 " + id + " 无法按正整数核对件数，请检查原生数量列和用量单位。");
                if (c.Rows.ContainsKey(id)) { report.Warn("明细表序号重复，" + id + "。"); continue; }
                string folder = Cell(table, i, nameCol);
                if (folder.Length > 0 && !c.Groups.ContainsKey(folder))
                    report.Warn("序号 " + id + " 的切割清单项目名称与源件组名未能匹配。");
                c.Rows.Add(id, new Row { Quantity = q, Folder = folder });
            }
            if (c.Weld)
            {
                if (c.Rows.Count == 0 || c.Rows.Count != c.Groups.Count ||
                    !c.Rows.Values.Select(x => x.Quantity).OrderBy(x => x).SequenceEqual(c.Groups.Values.OrderBy(x => x)))
                {
                    report.Warn("切割清单行数或件数与当前源件可读分组不符。" + CutListHelp);
                }
            }
            else
            {
                CheckAssembly(source, config, c, report);
                if (c.Rows.Count == 0) report.Warn("顶层 BOM 没有可核对的明细行。");
            }
            return c;
        }

        private static void CheckAssembly(ModelDoc2 source, string config, Catalog c, Report report)
        {
            Configuration cfg = source.GetConfigurationByName(config) as Configuration;
            Component2 root = cfg == null ? null : cfg.GetRootComponent3(false);
            if (root == null)
            {
                report.Warn("装配体目标配置未解析，不能独立核对 BOM 组件。请在 SW 还原轻化组件。");
                return;
            }
            int expected = 0, missing = 0;
            foreach (Component2 child in Items(root.GetChildren()).OfType<Component2>())
            {
                if (child.IsSuppressed()) continue;
                object excluded = Read(() => child.GetExcludeFromBOM2((int)swInConfigurationOpts_e.swSpecifyConfiguration,
                    new[] { config }), null);
                bool? skip = Items(excluded).Cast<bool?>().FirstOrDefault();
                if (!skip.HasValue && Eq(source.ConfigurationManager.ActiveConfiguration.Name, config))
                    skip = Read(() => (bool?)child.ExcludeFromBOM, null);
                if (skip == true) continue;
                if (!skip.HasValue) report.Warn("不能确认部分组件的 BOM 排除设置。");
                expected++;
                string key = Clean(child.Name2);
                if (!c.Components.ContainsKey(key) && !c.Components.Keys.Any(x => x.StartsWith(key + "/", StringComparison.OrdinalIgnoreCase)))
                    missing++;
            }
            if (missing > 0) report.Warn("BOM 仍有 " + missing + " 个顶层组件未匹配到表行，请核查配置、轻化、提升或排除设置。");
            if (expected == 0 && c.Rows.Count > 0) report.Warn("未读到可独立比对的顶层组件，请还原轻化组件后复核。");
        }

        private static void ReadCutGroups(ModelDoc2 source, Catalog c, Report report)
        {
            // Read-only. UpdateCutList / ShowConfiguration2 都会改变模型会话状态。
            HashSet<string> seen = new HashSet<string>(CI);
            foreach (Feature f in CutFolders(source))
            {
                string group = Clean(f.Name);
                if (!seen.Add(group)) continue;
                BodyFolder folder = f.GetSpecificFeature2() as BodyFolder;
                if (folder == null || folder.GetBodyCount() == 0) continue;
                if (Read(() => f.ExcludeFromCutList, false)) continue;
                int n = folder.GetBodyCount();
                c.Groups[group] = n;
                Body2[] bodies = Items(folder.GetBodies()).OfType<Body2>().ToArray();
                if (bodies.Length != n) report.Warn("切割清单中有未完全解析的实体组。");
                foreach (Body2 body in bodies)
                {
                    string name = Clean(body.Name);
                    if (name.Length == 0 || c.Bodies.ContainsKey(name))
                        report.Warn("切割清单存在未命名实体或重复的实体归属。");
                    else c.Bodies.Add(name, group);
                }
            }
            if (c.Groups.Count == 0) report.Warn(CutListHelp);
        }

        private static IEnumerable<Feature> CutFolders(ModelDoc2 source)
        {
            for (Feature f = source.FirstFeature() as Feature; f != null; f = f.GetNextFeature() as Feature)
            {
                string type = f.GetTypeName2();
                if (type == "CutListFolder") yield return f;
                if (type != "SolidBodyFolder" && type != "SubWeldFolder") continue;
                foreach (Feature sub in CutChildren(f, 0)) yield return sub;
            }
        }

        private static IEnumerable<Feature> CutChildren(Feature f, int depth)
        {
            if (depth > 32) yield break;
            for (Feature sub = f.GetFirstSubFeature() as Feature; sub != null; sub = sub.GetNextSubFeature() as Feature)
            {
                string type = sub.GetTypeName2();
                if (type == "CutListFolder") yield return sub;
                if (type == "SubWeldFolder" || type == "SubAtomFolder" || type == "SolidBodyFolder")
                    foreach (Feature nested in CutChildren(sub, depth + 1)) yield return nested;
            }
        }

        private static bool ItemValid(string id)
        {
            return !String.IsNullOrWhiteSpace(id) && id != "0" && id.IndexOfAny(new[] { '*', '?', '#', '<', '>' }) == -1;
        }

        private sealed class Balloon
        {
            internal View View;
            internal Note Note;
            internal string Id;
            internal Annotation Annotation;
            internal double X, Y, Radius, AX, AY;
            internal bool HasCircle, HasArrow;
            internal double[] BeforeMove;
            internal string Key { get { return View.GetName2() + "\n" + Id; } }

            internal bool Geometry()
            {
                double[] d = Read(() => Note.GetBalloonInfo() as double[], null);
                HasCircle = d != null && d.Length >= 7 && Good(d[0]) && Good(d[1]) && d[6] > 0 && d[6] < 0.1;
                if (!HasCircle) return false;
                X = d[0]; Y = d[1]; Radius = d[6];
                // 在同一次 SW 命令内 GetBalloonInfo 可能仍缓存原圆心。
                // 按文字原点实测位移修正，绝不假定请求的目标坐标已被接受。
                if (BeforeMove != null)
                {
                    double[] now = Read(() => Annotation.GetPosition() as double[], null);
                    CorrectStaleCenter(BeforeMove, now, ref X, ref Y);
                }
                double[] p = Read(() => Note.GetAttachPos() as double[], null);
                HasArrow = p != null && p.Length >= 2 && Good(p[0]) && Good(p[1]) && (p[0] != 0 || p[1] != 0);
                if (HasArrow) { AX = p[0]; AY = p[1]; }
                return true;
            }
        }

        internal static void CorrectStaleCenter(double[] before, double[] now, ref double x, ref double y)
        {
            if (before == null || before.Length < 4 || now == null || now.Length < 2
                || !Good(now[0]) || !Good(now[1])) return;
            if (Math.Abs(before[0] - x) + Math.Abs(before[1] - y) > 0.000001) return;
            x += now[0] - before[2]; y += now[1] - before[3];
        }

        private static List<Balloon> Balloons(IEnumerable<View> views)
        {
            List<Balloon> result = new List<Balloon>();
            HashSet<Note> seen = new HashSet<Note>();
            foreach (View view in views)
            {
                foreach (Note note in Items(view.GetNotes()).OfType<Note>())
                {
                    if (!seen.Add(note) || !note.IsBomBalloon()) continue;
                    result.Add(new Balloon { View = view, Note = note, Annotation = note.GetAnnotation() as Annotation,
                        Id = Clean(note.GetBomBalloonText(true)) });
                }
            }
            return result;
        }

        private static Component2 ComponentOf(object o)
        {
            if (o is Component2) return (Component2)o;
            DrawingComponent component = o as DrawingComponent;
            if (component != null) return component.Component;
            if (o is SilhouetteEdge) o = ((SilhouetteEdge)o).GetFace();
            Entity entity = o as Entity;
            return entity == null ? null : Read(() => entity.GetComponent() as Component2, null);
        }

        private static Body2 BodyOf(object o)
        {
            if (o is Body2) return (Body2)o;
            if (o is SilhouetteEdge) o = ((SilhouetteEdge)o).GetFace();
            if (o is Face2) return ((Face2)o).GetBody() as Body2;
            if (o is Vertex) o = Items(((Vertex)o).GetEdges()).OfType<Edge>().FirstOrDefault();
            if (o is Edge) return ((Edge)o).GetBody();
            return null;
        }

        private static void AutoBalloons(ModelDoc2 drawing, DrawingDoc doc, View view, Catalog c, Report report)
        {
            try
            {
                string name = view.GetName2();
                drawing.ClearSelection2(true);
                doc.ActivateView(name);
                if (!drawing.Extension.SelectByID2(name, "DRAWINGVIEW", 0, 0, 0, false, 0, null, 0))
                {
                    report.Log("SW 未能选中自动标注视图，将按可见边补标。");
                    return;
                }
                SelectionMgr sm = drawing.ISelectionManager;
                View selected = sm.GetSelectedObject6(1, -1) as View;
                if (selected == null || !Eq(selected.GetName2(), name) || sm.GetSelectedObjectCount2(-1) != 1)
                {
                    report.Log("未能确认唯一目标视图，将按可见边补标。");
                    return;
                }
                AutoBalloonOptions opt = doc.CreateAutoBalloonOptions();
                opt.Layout = (int)swBalloonLayoutType_e.swDetailingBalloonLayout_Square;
                opt.IgnoreMultiple = true;
                opt.ReverseDirection = false;
                opt.LeaderAttachmentToFaces = false;
                opt.Style = Circle;
                opt.Size = BalloonSize(c);
                opt.UpperTextContent = ItemNumber;
                opt.ItemOrder = KeepOrder;
                opt.ItemNumberStart = 1;
                opt.ItemNumberIncrement = 1;
                opt.InsertMagneticLine = false;
                opt.EditBalloons = false;
                object created = doc.AutoBalloon5(opt);
                report.Log("自动标注视图 " + name + "，SW 返回 " + Items(created).Count() + " 个气泡。");
            }
            catch (COMException e) { report.Log("SW 自动气泡未完成，将按实际可见边补标，" + Explain(e)); }
            finally { drawing.ClearSelection2(true); }
        }

        private static int BalloonSize(Catalog c)
        {
            return c.Rows.Keys.Any(x => x.Length > 2) ? (int)swBalloonFit_e.swBF_3Chars : (int)swBalloonFit_e.swBF_2Chars;
        }

        private static void CompleteBalloons(ModelDoc2 drawing, DrawingDoc doc, List<View> views, Catalog c, Report report)
        {
            HashSet<string> used = new HashSet<string>(CI);
            HashSet<string> bodies = new HashSet<string>(CI);
            foreach (Balloon b in Balloons(views))
            {
                if (!c.Rows.ContainsKey(b.Id) || !used.Add(b.Id))
                {
                    // 进入 Insert 前确认过该页没有任何旧气泡，只允许删除本次新生成的单个气泡。
                    if (!DeleteCreated(drawing, b.Note)) report.Warn("SW 自动生成无效或重复的气泡 " + b.Id + "，未能清除。");
                    continue;
                }
                if (c.Weld && b.Annotation != null)
                    foreach (object attach in Items(b.Annotation.GetAttachedEntities3()))
                    {
                        string group = c.FolderForBody(BodyOf(attach));
                        if (group != null) bodies.Add(group);
                    }
            }
            if (used.Count == c.Rows.Count) return;
            int added = 0;
            foreach (View view in views)
            {
                if (used.Count == c.Rows.Count) break;
                doc.ActivateView(view.GetName2());
                List<Component2> visible = Items(view.GetVisibleComponents()).OfType<Component2>().ToList();
                if (visible.Count == 0 && c.Weld && view.RootDrawingComponent != null)
                    visible.Add(view.RootDrawingComponent.Component);
                foreach (Component2 comp in visible)
                {
                    if (used.Count == c.Rows.Count) break;
                    string expected = c.Weld ? null : c.ItemForComponent(comp);
                    if (!c.Weld && (expected == null || used.Contains(expected))) continue;
                    object raw = Read(() => view.GetVisibleEntities2(comp, (int)swViewEntityType_e.swViewEntityType_Edge), null);
                    // 优先长边，避开重合短边和小圆角。同一组实体只保留有限备选边。
                    var candidates = new Dictionary<string, List<Edge>>(CI);
                    foreach (Edge edge in Items(raw).OfType<Edge>())
                    {
                        string key = c.Weld ? Read(() => c.FolderForBody(edge.GetBody()), null) : expected;
                        if (String.IsNullOrEmpty(key) || (c.Weld && bodies.Contains(key))) continue;
                        List<Edge> edges;
                        if (!candidates.TryGetValue(key, out edges)) candidates[key] = edges = new List<Edge>();
                        if (edges.Count < 64) edges.Add(edge);
                        if (!c.Weld && edges.Count >= 64) break;
                    }
                    foreach (var group in candidates)
                    {
                        if (used.Count == c.Rows.Count) break;
                        foreach (Edge edge in group.Value.OrderByDescending(EdgeSpan).Take(3))
                        {
                            Note note = InsertBalloon(drawing, view, edge, c);
                            if (note == null) continue;
                            string actual = Clean(note.GetBomBalloonText(true));
                            if (!note.IsBomBalloon() || !c.Rows.ContainsKey(actual) || used.Contains(actual)
                                || (!c.Weld && !Eq(actual, expected)))
                            {
                                if (!DeleteCreated(drawing, note))
                                {
                                    report.Warn("新增气泡与所选实体的项目号不一致，未能移除，已停止补标。");
                                    return;
                                }
                                continue;
                            }
                            used.Add(actual);
                            if (c.Weld) bodies.Add(group.Key);
                            added++;
                            break;
                        }
                    }
                }
            }
            if (added > 0) report.Log("通过可见实体边补充了 " + added + " 个原生气泡。");
        }

        private static double EdgeSpan(Edge edge)
        {
            return Read(() =>
            {
                CurveParamData p = edge.GetCurveParams3();
                if (p == null) return 0.0;
                double[] x = p.StartPoint as double[], y = p.EndPoint as double[];
                if (x == null || y == null || x.Length < 3 || y.Length < 3) return 0.0;
                return Sq(x[0] - y[0]) + Sq(x[1] - y[1]) + Sq(x[2] - y[2]);
            }, 0.0);
        }

        private static Note InsertBalloon(ModelDoc2 drawing, View view, Edge edge, Catalog c)
        {
            drawing.ClearSelection2(true);
            try
            {
                if (!view.SelectEntity(edge, false)) return null;
                SelectionMgr sm = drawing.ISelectionManager;
                if (sm.GetSelectedObjectCount2(-1) != 1 || sm.GetSelectedObjectType3(1, -1) != (int)swSelectType_e.swSelEDGES)
                    return null;
                View attachment = sm.GetSelectedObjectsDrawingView2(1, -1);
                if (attachment == null || !Eq(attachment.GetName2(), view.GetName2())) return null;
                BalloonOptions opt = drawing.Extension.CreateBalloonOptions();
                opt.Style = Circle;
                opt.Size = BalloonSize(c);
                opt.UpperTextContent = ItemNumber;
                opt.ItemOrder = KeepOrder;
                opt.ItemNumberStart = 1;
                opt.ItemNumberIncrement = 1;
                opt.ShowQuantity = false;
                return drawing.Extension.InsertBOMBalloon2(opt);
            }
            catch (COMException) { return null; }
            finally { drawing.ClearSelection2(true); }
        }

        private static bool DeleteCreated(ModelDoc2 drawing, Note note)
        {
            drawing.ClearSelection2(true);
            try
            {
                Annotation a = note.GetAnnotation() as Annotation;
                if (a == null || !a.Select3(false, null)) return false;
                SelectionMgr sm = drawing.ISelectionManager;
                if (sm.GetSelectedObjectCount2(-1) != 1 || sm.GetSelectedObjectType3(1, -1) != (int)swSelectType_e.swSelNOTES)
                    return false;
                object obj = sm.GetSelectedObject6(1, -1);
                if (!Object.ReferenceEquals(obj, note) && !Object.ReferenceEquals(obj, a)) return false;
                return drawing.Extension.DeleteSelection2(0);
            }
            catch (COMException) { return false; }
            finally { drawing.ClearSelection2(true); }
        }

        // 坐标均使用图纸左下角为原点，正 Y 向上。
        internal struct Box
        {
            internal readonly double Left, Bottom, Right, Top;
            internal Box(double l, double b, double r, double t) { Left = l; Bottom = b; Right = r; Top = t; }
            internal double Width { get { return Right - Left; } }
            internal double Height { get { return Top - Bottom; } }
            internal bool Valid { get { return Width > 0 && Height > 0 && Good(Width) && Good(Height); } }
            internal bool Contains(Box b, double tol)
            {
                return Valid && b.Valid && b.Left >= Left - tol && b.Bottom >= Bottom - tol
                    && b.Right <= Right + tol && b.Top <= Top + tol;
            }
            internal bool Overlaps(Box b, double pad)
            {
                return Valid && b.Valid && Left < b.Right + pad && Right > b.Left - pad
                    && Bottom < b.Top + pad && Top > b.Bottom - pad;
            }
            internal static Box CircleBounds(double x, double y, double r) { return new Box(x - r, y - r, x + r, y + r); }
            internal bool Crosses(double x1, double y1, double x2, double y2)
            {
                if (!Valid) return false;
                double lo = 0, hi = 1;
                return ClipAxis(x1, x2 - x1, Left, Right, ref lo, ref hi) &&
                    ClipAxis(y1, y2 - y1, Bottom, Top, ref lo, ref hi);
            }
            private static bool ClipAxis(double start, double d, double min, double max, ref double lo, ref double hi)
            {
                if (Math.Abs(d) < 1e-12) return start >= min && start <= max;
                double a = (min - start) / d, b = (max - start) / d;
                lo = Math.Max(lo, Math.Min(a, b)); hi = Math.Min(hi, Math.Max(a, b));
                return lo <= hi;
            }
        }

        private static bool Good(double value) { return !Double.IsNaN(value) && !Double.IsInfinity(value); }
        private static double Sq(double d) { return d * d; }
        private static string Mm(double metres) { return (metres * 1000).ToString("0.#", CultureInfo.InvariantCulture); }

        private static Box SheetBox(Sheet sheet)
        {
            double w = 0, h = 0;
            sheet.GetSize(ref w, ref h);
            return new Box(0, 0, w, h);
        }

        private static Box Outline(View v)
        {
            if (v.Type == (int)swDrawingViewTypes_e.swDrawingSheet) return new Box();
            double[] p = Read(() => v.GetOutline() as double[], null);
            return p != null && p.Length >= 4 ? new Box(p[0], p[1], p[2], p[3]) : new Box();
        }

        internal static Box TableAt(double x, double y, double width, double height, int anchor)
        {
            if (anchor == (int)swBOMConfigurationAnchorType_e.swBOMConfigurationAnchor_TopRight ||
                anchor == (int)swBOMConfigurationAnchorType_e.swBOMConfigurationAnchor_BottomRight) x -= width;
            if (anchor == (int)swBOMConfigurationAnchorType_e.swBOMConfigurationAnchor_TopLeft ||
                anchor == (int)swBOMConfigurationAnchorType_e.swBOMConfigurationAnchor_TopRight) y -= height;
            return new Box(x, y, x + width, y + height);
        }

        private static Box TableBounds(TableAnnotation table)
        {
            double[] p = table.GetAnnotation().GetPosition() as double[];
            if (p == null || p.Length < 2) return new Box();
            double w = 0, h = 0;
            int nc = table.ColumnCount, nr = table.RowCount;
            for (int j = 0; j < nc; j++) w += table.GetColumnWidth(j);
            for (int i = 0; i < nr; i++) h += table.GetRowHeight(i);
            return TableAt(p[0], p[1], w, h, table.AnchorType);
        }

        // Size the reservation before placing views. The general 47% cap
        // can leave a small step at a GB title block even when it fits easily.
        internal static double ReservedWidth(double available, double titleWidth, bool autoGb)
        {
            if (!Good(available) || available <= 0) return 0;
            double width = Math.Min(.180, available * .47);
            if (autoGb && titleWidth > width && titleWidth * 2 <= available)
                width = Math.Min(.180, titleWidth);
            return width;
        }

        internal static double[] FitColumns(double[] original, double[] minimum, double available)
        {
            double[] fitted = (double[])original.Clone();
            double excess = original.Sum() - available;
            if (excess <= 0 || available <= 0) return fitted;
            double reserve = 0;
            for (int i = 0; i < original.Length; i++) reserve += Math.Max(0, original[i] - minimum[i]);
            if (reserve <= 0) return fitted;
            double ratio = Math.Min(1, excess / reserve);
            for (int i = 0; i < original.Length; i++)
                fitted[i] -= Math.Max(0, original[i] - minimum[i]) * ratio;
            return fitted;
        }

        private static void PositionTable(TableAnnotation table, Box area, ModelDoc2 drawing, bool allowResize, Report report)
        {
            Box original = TableBounds(table);
            if (!original.Valid) { report.Warn("无法量取原生明细表范围。"); return; }
            if (allowResize && original.Width > area.Width + 0.0001)
            {
                int count = table.ColumnCount;
                double[] widths = new double[count], min = new double[count];
                for (int i = 0; i < count; i++)
                {
                    widths[i] = table.GetColumnWidth(i);
                    int kind = NativeColumn(table, i);
                    bool number = kind == (int)swTableColumnTypes_e.swBomTableColumnType_ItemNumber ||
                        kind == (int)swTableColumnTypes_e.swBomTableColumnType_Quantity ||
                        kind == (int)swTableColumnTypes_e.swWeldTableColumnType_ItemNumber ||
                        kind == (int)swTableColumnTypes_e.swWeldTableColumnType_Quantity;
                    min[i] = Read(() => table.GetLockColumnWidth(i), true) ? widths[i] : number ? 0.011 : 0.018;
                }
                double[] actual = FitColumns(widths, min, area.Width - 0.0004);
                for (int i = 0; i < count; i++)
                    if (actual[i] < widths[i] - 0.00001)
                        table.SetColumnWidth(i, actual[i], (int)swTableRowColSizeChangeBehavior_e.swTableRowColChange_TableSizeCanChange);
                drawing.EditRebuild3();
            }
            Box bounds = TableBounds(table);
            if (!bounds.Valid) { report.Warn("调整后未能读取表格范围。"); return; }
            Annotation a = table.GetAnnotation();
            double[] p = a.GetPosition() as double[];
            if (p == null || p.Length < 2) { report.Warn("无法核对表格锚点。"); return; }
            double dx = area.Right - bounds.Right, dy = area.Bottom - bounds.Bottom;
            if (Math.Abs(dx) > 0.00005 || Math.Abs(dy) > 0.00005)
                if (table.Anchored || !a.SetPosition2(p[0] + dx, p[1] + dy, 0))
                    report.Warn("原生表格的锚定位置无法调整。");
        }

        private static void Arrange(List<Balloon> notes, List<View> views, Box sheet, Box area, Box table, Report report)
        {
            Dictionary<View, Box> shapes = new Dictionary<View, Box>();
            foreach (View v in views)
            {
                Box b = Outline(v);
                if (b.Valid) shapes[v] = b;
            }
            List<Balloon> placed = new List<Balloon>();
            List<Box> blocked = new List<Box> { area, table };
            // 标题栏通常位于右下角，使用已知预留区底沿及图纸边距作保守避让。
            blocked.Add(new Box(Math.Max(0, area.Right - 0.180), 0, sheet.Width, area.Bottom));
            double margin = Math.Max(0.008, sheet.Right - area.Right);
            Box inside = new Box(0.027, margin, area.Right, sheet.Height - margin);
            foreach (Balloon n in notes)
            {
                Box own;
                if (n.Annotation == null || !n.Geometry() || !shapes.TryGetValue(n.View, out own)) continue;
                double best = Double.MaxValue, tx = n.X, ty = n.Y;
                Action<double, double> consider = (x, y) =>
                {
                    Box circle = Box.CircleBounds(x, y, n.Radius);
                    if (!inside.Contains(circle, 0) || blocked.Any(b => b.Overlaps(circle, 0.002))) return;
                    foreach (var pair in shapes)
                    {
                        if (pair.Value.Overlaps(circle, 0.002)) return;
                        if (n.HasArrow && !Object.ReferenceEquals(pair.Key, n.View)
                            && pair.Value.Crosses(n.AX, n.AY, x, y)) return;
                    }
                    double score = n.HasArrow ? Sq(x - n.AX) + Sq(y - n.AY) : 0;
                    score += 0.3 * (Sq(x - n.X) + Sq(y - n.Y));
                    if (n.HasArrow)
                    {
                        if (blocked.Any(b => b.Crosses(n.AX, n.AY, x, y))) return;
                        foreach (Balloon other in placed)
                        {
                            if (other.HasArrow && circle.Crosses(other.AX, other.AY, other.X, other.Y)) return;
                            if (other.HasArrow && Cross(n.AX, n.AY, x, y, other.AX, other.AY, other.X, other.Y))
                                score += 0.05;
                        }
                    }
                    if (score < best) { best = score; tx = x; ty = y; }
                };
                consider(n.X, n.Y);
                // 优先保留 SW 原布局；贴在视图内或挤进其他区域时再绕视图四边寻位。
                if (best == Double.MaxValue || best >= 0.05)
                {
                    for (int layer = 0; layer < 3; layer++)
                    {
                        double gap = n.Radius + 0.004 + layer * (2 * n.Radius + 0.004);
                        for (int i = 0; i <= 24; i++)
                        {
                            double x = own.Left + own.Width * i / 24, y = own.Bottom + own.Height * i / 24;
                            consider(x, own.Bottom - gap); consider(x, own.Top + gap);
                            consider(own.Left - gap, y); consider(own.Right + gap, y);
                        }
                    }
                }
                if (best == Double.MaxValue) report.Warn("序号 " + n.Id + " 附近没有足够空白位置，请核对排版。");
                else if (Math.Abs(tx - n.X) + Math.Abs(ty - n.Y) > 0.0001)
                {
                    // GetPosition 对注解返回文字框原点，按气泡中心差值平移，不能直接写中心坐标。
                    double[] p = n.Annotation.GetPosition() as double[];
                    if (p == null || p.Length < 2 || !n.Annotation.SetPosition2(p[0] + tx - n.X, p[1] + ty - n.Y, 0))
                        report.Warn("无法移动序号 " + n.Id + "，请检查锁定和引线。");
                    else n.BeforeMove = new[] { n.X, n.Y, p[0], p[1] };
                    n.Geometry();
                }
                blocked.Add(Box.CircleBounds(n.X, n.Y, n.Radius));
                placed.Add(n);
            }
        }

        internal static bool Cross(double x1, double y1, double x2, double y2, double x3, double y3, double x4, double y4)
        {
            double p = (x2 - x1) * (y3 - y1) - (y2 - y1) * (x3 - x1);
            double q = (x2 - x1) * (y4 - y1) - (y2 - y1) * (x4 - x1);
            double r = (x4 - x3) * (y1 - y3) - (y4 - y3) * (x1 - x3);
            double s = (x4 - x3) * (y2 - y3) - (y4 - y3) * (x2 - x3);
            return p * q < -1e-19 && r * s < -1e-19;
        }

        private static void CheckPage(List<View> views, Box sheet, Box reserved, TableAnnotation table,
            ModelDoc2 source, string config, Report report, Dictionary<string, double[]> moved)
        {
            bool weld = table.Type == Cut;
            if ((weld && !(source is PartDoc)) || (!weld && !(source is AssemblyDoc)))
            {
                report.Warn("明细表类型不符合链接模型，无法复核序号。");
                return;
            }
            string name = FeatureName(table);
            if (!ValidateConfig(table, weld ? WeldConfiguration(source, config) : config, report)) return;
            if (!weld)
            {
                string model = Clean(((BomTableAnnotation)table).BomFeature.GetReferencedModelName());
                if (Path.IsPathRooted(model) && !Eq(model, source.GetPathName()))
                    report.Warn("BOM 引用路径与工程图主模型不符。");
            }
            Box rect = TableBounds(table);
            if (!rect.Valid || !sheet.Contains(rect, 0.0002)) report.Warn("明细表位置未解析或超出图纸。");
            if (reserved.Valid && !reserved.Contains(rect, 0.0003))
                report.Warn("明细表超出预留区域，实际 " + Mm(rect.Width) + " × " + Mm(rect.Height)
                    + " mm，预留 " + Mm(reserved.Width) + " × " + Mm(reserved.Height) + " mm。请加大图幅或调整表格模板。");
            if (table.GetAnnotation().Visible == (int)swAnnotationVisibilityState_e.swAnnotationHidden)
                report.Warn("明细表被隐藏，无法作为交付图。");
            var outlines = new Dictionary<View, Box>();
            foreach (View v in views)
            {
                Box shape = Outline(v);
                if (!shape.Valid) continue;
                outlines[v] = shape;
                if (shape.Overlaps(rect, 0)) report.Warn("明细表遮挡了视图 " + v.GetName2() + "。");
                if (Linked(v, name) && (!SameSource(v, source) || !Eq(v.ReferencedConfiguration, config)))
                    report.Warn("链接到明细表的视图 " + v.GetName2() + " 与主模型或配置不符。");
            }
            Catalog c = ReadCatalog(table, source, config, report);
            List<Balloon> notes = Balloons(views);
            HashSet<string> verified = new HashSet<string>(CI);
            HashSet<string> seen = new HashSet<string>(CI);
            Dictionary<string, string> mapped = new Dictionary<string, string>(CI);
            List<Balloon> placed = new List<Balloon>();
            foreach (Balloon n in notes)
            {
                string id = n.Id;
                Row row;
                if (!c.Rows.TryGetValue(id, out row))
                {
                    report.Warn("气泡“" + id + "”没有对应的原生明细表项目。");
                    continue;
                }
                if (!seen.Add(id)) report.Warn("序号 " + id + " 有重复气泡，应按项目合并。");
                if (!Linked(n.View, name))
                {
                    report.Warn("序号 " + id + " 所在视图未关联当前表格。");
                    continue;
                }
                int style = n.Note.GetBomBalloonTextStyle(true), shape = n.Note.GetBalloonStyle();
                if (style != ItemTextStyle || shape != Circle
                    || !NumericId(id))
                {
                    report.Warn("序号 " + id + " 的气泡样式未通过检查，内容类型 " + style + "，形状 " + shape + "。");
                    continue;
                }
                if (n.Annotation == null || n.Annotation.IsDangling() || n.Annotation.GetLeaderCount() == 0 ||
                    n.Annotation.Visible == (int)swAnnotationVisibilityState_e.swAnnotationHidden)
                {
                    report.Warn("序号 " + id + " 的引线缺失、悬空或气泡隐藏。");
                    continue;
                }
                bool valid = true;
                object[] attached = Items(n.Annotation.GetAttachedEntities3()).ToArray();
                if (attached.Length == 0 || attached.Length != n.Annotation.GetAttachedEntityCount3()) valid = false;
                foreach (object target in attached)
                {
                    if (!weld)
                    {
                        Component2 component = Read(() => ComponentOf(target), null);
                        string item = Read(() => c.ItemForComponent(component), null);
                        if (!Eq(item, id)) report.Log("引线核对 " + id + "，组件引用 " + (component == null ? "不可用" : "存在")
                            + "，命中表行 " + (item ?? "无") + "，附着对象数 " + attached.Length + "。");
                        if (!Eq(item, id)) valid = false;
                    }
                    else
                    {
                        string folder = Read(() => c.FolderForBody(BodyOf(target)), null);
                        string previous;
                        if (folder == null || (row.Folder.Length > 0 && !Eq(row.Folder, folder))
                            || c.Groups[folder] != row.Quantity || (mapped.TryGetValue(folder, out previous) && !Eq(previous, id)))
                            valid = false;
                        else mapped[folder] = id;
                    }
                }
                if (!valid) report.Warn("序号 " + id + " 的引线实体与对应表行不符或未能核实。");
                else verified.Add(id);
                if (moved != null) moved.TryGetValue(n.Key, out n.BeforeMove);
                if (!n.Geometry())
                {
                    report.Warn("无法读取序号 " + id + " 的圆形轮廓，请检查版面。");
                    continue;
                }
                Box box = Box.CircleBounds(n.X, n.Y, n.Radius);
                if (!sheet.Contains(box, 0)) report.Warn("序号 " + id + " 超出纸张。");
                if (box.Overlaps(rect, 0) || (n.HasArrow && rect.Crosses(n.AX, n.AY, n.X, n.Y)))
                    report.Warn("序号 " + id + " 或引线与明细表重叠。");
                foreach (var pair in outlines)
                {
                    Box bounds = pair.Value;
                    if (!bounds.Overlaps(box, 0)) continue;
                    report.Log("气泡 " + id + " 中心 (" + Mm(n.X) + ", " + Mm(n.Y) + ") mm，半径 " + Mm(n.Radius)
                        + " mm，" + pair.Key.GetName2() + " 包围框 (" + Mm(bounds.Left) + ", " + Mm(bounds.Bottom)
                        + ") - (" + Mm(bounds.Right) + ", " + Mm(bounds.Top) + ") mm。");
                    report.Warn("序号 " + id + " 进入视图包围框，请核对是否遮挡轮廓。");
                }
                foreach (Balloon other in placed)
                {
                    if (Sq(other.X - n.X) + Sq(other.Y - n.Y) < Sq(other.Radius + n.Radius))
                        report.Warn("序号 " + id + " 与 " + other.Id + " 的气泡重叠。");
                    if (other.HasArrow && n.HasArrow && Cross(n.AX, n.AY, n.X, n.Y, other.AX, other.AY, other.X, other.Y))
                        report.Warn("序号 " + id + " 与 " + other.Id + " 的引线可能交叉。");
                }
                placed.Add(n);
            }
            string[] missing = c.Rows.Keys.Where(id => !seen.Contains(id)).ToArray();
            if(report.NumberedRows!=null)report.NumberedRows(c.Rows.Count,c.Rows.Count-missing.Length);
            if (missing.Length != 0)
                report.Warn("未找到气泡的项目 " + String.Join("、", missing) + "。请检查隐藏、轻化、遮挡或排除设置。");
            if (weld && c.Groups.Keys.Any(k => !mapped.ContainsKey(k))) report.Warn("部分切割组未能与气泡逐项对应。" + CutListHelp);
            report.Log((weld ? "焊件切割清单" : "顶层 BOM") + "《" + name + "》共 " + c.Rows.Count
                + " 个项目，" + notes.Count + " 个原生气泡，核实引线归属 " + verified.Count
                + " 项。表格大小 " + Mm(rect.Width) + " × " + Mm(rect.Height) + " mm。");
        }

        internal static bool NumericId(string id)
        {
            int number;
            return Int32.TryParse(id, NumberStyles.None, CultureInfo.InvariantCulture, out number) && number > 0;
        }
    }
}
