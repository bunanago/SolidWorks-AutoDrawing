using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;

namespace SwDesk
{
    /// <summary>Lengths and thickness in mm, mass in kg, surface in m². Axes in model space.</summary>
    public class PartInfo
    {
        public string Number = "", NumberKey = "", Name = "", Material = "", Category = "待分类", Configuration = "";
        public double? FlatLength, FlatWidth;
        public double? Length, Width, Height, Kg, Area, Thickness;
        public double[] XAxis, YAxis, ZAxis;
    }

    public static class Properties
    {
        public static string DrawingNumberField { get; set; }

        static Properties() { DrawingNumberField = "图号"; }

        internal static readonly string[] Categories = { "钣金件", "机加工件", "机架", "标准件", "待分类" };
        internal static readonly string[] NameFields = { "名称", "零件名称", "图样名称", "品名", "零件名", "Description", "描述" };
        internal static readonly Action<string> NoMessage = delegate { };
        private static readonly double[] X = { 1, 0, 0 }, Y = { 0, 1, 0 }, Z = { 0, 0, 1 };

        internal static bool Finite(double n) { return !double.IsNaN(n) && !double.IsInfinity(n); }

        internal static string[] NumberNames(string requested)
        {
            string[] fields = (requested ?? "").Split(new char[] { ';', '；', ',', '，', '|' },
                StringSplitOptions.RemoveEmptyEntries).Select(s => s.Trim()).Where(s => s.Length != 0)
                .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            if (fields.Length == 0 || (fields.Length == 1 && fields[0] == "图号"))
                return new string[] { "图号", "代号", "图样代号", "图纸编号", "图纸号", "零件图号", "Drawing Number", "Drawing No.", "DrawingNo" };
            return fields;
        }

        internal static string PropertyText(string value)
        {
            string text=(value??"").Trim();
            string token=text.Trim('"','\'','“','”','‘','’','＂',' ','\t');
            if(token=="图样名称"||token=="图样代号"||token.Length==0||
                token.StartsWith("$PRP",StringComparison.OrdinalIgnoreCase)||
                token.StartsWith("SW-",StringComparison.OrdinalIgnoreCase)&&token.Contains("@"))return "";
            return text;
        }

        internal static string MaterialText(string value)
        {
            string text=PropertyText(value);
            string token=Regex.Replace(text,@"[<>《》“”＂""'\s]+","");
            return Regex.IsMatch(token,@"^(?:材料|材质|未指定(?:材料|材质)?|未设置|未定义|未分配|无|无材料|默认材料|材料未指定|材质未指定|material(?:notspecified)?|notspecified|unspecified|none|notassigned|nomaterial|n/a|-)$",RegexOptions.IgnoreCase)?"":text;
        }

        internal static string PreferMaterial(string physical,string custom)
        {
            string actual=MaterialText(physical);
            return actual.Length>0?actual:MaterialText(custom);
        }

        // A property explicitly present but blank in a configuration shadows the document value.
        internal static string Lookup(Func<string, string, string> get, string config, params string[] aliases)
        {
            string ignored;
            return Lookup(get, config, out ignored, aliases);
        }

        internal static string Lookup(Func<string, string, string> get, string config, out string matched, params string[] aliases)
        {
            matched = "";
            foreach (string scope in new string[] { config, "" })
                foreach (string key in aliases)
                {
                    string value = get(scope, key);
                    if (value==null)continue;
                    string clean=PropertyText(value);
                    if(clean.Length==0&&value.Trim().Length>0)continue;
                    matched=key;return clean;
                }
            return "";
        }

        private sealed class Fields
        {
            private readonly string config;
            private readonly Action<string> warn;
            private readonly Dictionary<string, CustomPropertyManager> scopes = new Dictionary<string, CustomPropertyManager>();
            private readonly Dictionary<string, HashSet<string>> keys = new Dictionary<string, HashSet<string>>();

            public Fields(ModelDoc2 model, string conf, Action<string> warning)
            {
                config = conf;
                warn = warning;
                foreach (string name in new string[] { config, "" })
                {
                    CustomPropertyManager props = model.Extension.get_CustomPropertyManager(name);
                    if (props == null) throw new InvalidOperationException("无法访问 SW 自定义属性。");
                    scopes[name] = props;
                    Array names = props.GetNames() as Array;
                    keys[name] = names == null ? new HashSet<string>() :
                        new HashSet<string>(names.Cast<string>(), StringComparer.OrdinalIgnoreCase);
                }
            }

            private string Get(string scope, string key)
            {
                if (!keys[scope].Contains(key)) return null;
                string raw, value;
                bool resolved, linked;
                int status = scopes[scope].Get6(key, false, out raw, out value, out resolved, out linked);
                if (status == (int)swCustomInfoGetResult_e.swCustomInfoGetResult_NotPresent) return null;
                if (status != (int)swCustomInfoGetResult_e.swCustomInfoGetResult_ResolvedValue ||
                    !resolved || (!String.IsNullOrEmpty(value) && value.TrimStart().StartsWith("$PRP", StringComparison.OrdinalIgnoreCase)))
                {
                    warn("属性“" + key + "”未能求值，已留空。");
                    return "";
                }
                return value ?? "";
            }

            public string Read(params string[] keysToRead) { return Lookup(Get, config, keysToRead); }
            public string Number(out string key)
            {
                string value = Lookup(Get, config, out key, NumberNames(DrawingNumberField));
                if (key.Length != 0)
                {
                    string alias = key;
                    key = keys[config].Concat(keys[""]).First(n => String.Equals(n, alias, StringComparison.OrdinalIgnoreCase));
                }
                return value;
            }
        }

        internal static string DisplayName(string path, string title)
        {
            string text = String.IsNullOrWhiteSpace(path) ? (title ?? "").TrimEnd('*', ' ') :
                Path.GetFileName(path);
            return Regex.Replace(text, @"\.(sldprt|sldasm)$", "", RegexOptions.IgnoreCase).Trim();
        }

        internal static string Classify(string hint, string name, bool assembly, bool toolbox,
            bool sheet, bool weldment, bool machined)
        {
            string h = (hint ?? "").Trim().ToLowerInvariant();
            if (Regex.IsMatch(h, "^(标准件|标准|紧固件|标准件类|standard|standard part|toolbox|fastener)$")) return "标准件";
            if (Regex.IsMatch(h, "^(机架类?|机架件|焊件|焊接件|焊接机架|架体|焊接框架|frame|weldment)$")) return "机架";
            if (!assembly && Regex.IsMatch(h, "^(钣金件?|钣金类|钣金图|sheet[ _-]?metal)$")) return "钣金件";
            if (!assembly && Regex.IsMatch(h, "^(机加工件?|机加件?|加工件|机械加工件?|machined( part)?|cnc)$")) return "机加工件";
            if (toolbox) return "标准件";
            if (weldment) return "机架";
            if (sheet) return "钣金件";
            string n = (name ?? "").Trim();
            if (Regex.IsMatch(n, @"(?:机架|机架总成|焊接架|焊接框架|焊接机架|焊接机架总成|(?:^|[\s_-])frame)(?:[-_ ]*\d+)?$", RegexOptions.IgnoreCase)
                || (assembly && Regex.IsMatch(n, @"(?:机架|框架)(?:装配体|组件|焊合|焊接|总成)?(?:[-_ ]*\d+)?$"))) return "机架";
            if (Regex.IsMatch(n, @"^(?:GB(?:/T|[-_ ]?T)?|DIN|ISO|ANSI)[ _.-]*\d", RegexOptions.IgnoreCase)
                || Regex.IsMatch(n, @"^(螺钉|螺母|螺栓|平垫圈|弹簧垫圈|内六角圆柱头螺钉|六角头螺栓)(?:$|[-_ ×xM\d])", RegexOptions.IgnoreCase))
                return "标准件";
            return !assembly && machined ? "机加工件" : "待分类";
        }

        // An IComponent2 transform already relates its part to the root assembly.
        // Rows [0..8] are the images of the three part unit axes. [9..11] are translation in metres.
        internal sealed class Placement
        {
            internal static readonly Placement Identity = new Placement(new double[] { 1,0,0, 0,1,0, 0,0,1, 0,0,0, 1 });
            private readonly double[] m;

            internal Placement(double[] matrix)
            {
                if (matrix == null || matrix.Length < 13 || !matrix.Take(13).All(Finite) || Math.Abs(matrix[12]) < 1e-12)
                    throw new InvalidOperationException("无法确定组件在装配体中的位置。");
                m = matrix;
            }

            internal static Placement From(Component2 component)
            {
                MathTransform transform = component.Transform2;
                return new Placement(transform == null ? null : transform.ArrayData as double[]);
            }

            internal double[] Direction(double[] v)
            {
                return new double[] {
                    (m[0]*v[0] + m[3]*v[1] + m[6]*v[2]) * m[12],
                    (m[1]*v[0] + m[4]*v[1] + m[7]*v[2]) * m[12],
                    (m[2]*v[0] + m[5]*v[1] + m[8]*v[2]) * m[12] };
            }

            // The supporting plane normal transforms by the transpose, not by the point transform.
            internal double[] LocalNormal(double[] v)
            {
                return new double[] {
                    (m[0]*v[0] + m[1]*v[1] + m[2]*v[2]) * m[12],
                    (m[3]*v[0] + m[4]*v[1] + m[5]*v[2]) * m[12],
                    (m[6]*v[0] + m[7]*v[1] + m[8]*v[2]) * m[12] };
            }

            internal double Offset(double[] v) { return m[9]*v[0] + m[10]*v[1] + m[11]*v[2]; }
        }

        private sealed class Solid
        {
            public Body2 Body;
            public Placement At;

            public double Support(double[] direction)
            {
                double[] n = At.LocalNormal(direction);
                double x, y, z;
                if (!Body.GetExtremePoint(n[0], n[1], n[2], out x, out y, out z))
                    throw new InvalidOperationException("SW 未返回实体极值点。");
                return n[0]*x + n[1]*y + n[2]*z + At.Offset(direction);
            }
        }

        private static double Dot(double[] a, double[] b) { return a[0]*b[0] + a[1]*b[1] + a[2]*b[2]; }
        private static double[] Cross(double[] a, double[] b)
        {
            return new double[] { a[1]*b[2]-a[2]*b[1], a[2]*b[0]-a[0]*b[2], a[0]*b[1]-a[1]*b[0] };
        }
        private static double[] Negate(double[] a) { return new double[] { -a[0], -a[1], -a[2] }; }
        private static double[] Unit(double[] v)
        {
            if (v == null || v.Length < 3) return null;
            double len = Math.Sqrt(Dot(v, v));
            return len < 1e-12 || !Finite(len) ? null : new double[] { v[0]/len, v[1]/len, v[2]/len };
        }
        private static double[] Canonical(double[] v)
        {
            int i = (Math.Abs(v[1]) > Math.Abs(v[0])) ? 1 : 0;
            if (Math.Abs(v[2]) > Math.Abs(v[i])) i = 2;
            return v[i] < 0 ? Negate(v) : v;
        }
        private static double[] InPlane(double[] v, double[] z)
        {
            return Unit(Cross(z, Cross(v, z)));
        }
        private static double Span(double[] v, Func<double[], double> support)
        {
            double mm = (support(v) + support(Negate(v))) * 1000.0;
            if (!Finite(mm) || mm <= 0) throw new InvalidOperationException("外形尺寸无效，已留空。");
            return mm;
        }

        internal static void SetDimensions(PartInfo result, double[] normal, double[] horizontal,
            bool lockHorizontal, Func<double[], double> support)
        {
            double[] z = Unit(normal) ?? Z;
            double[] x = horizontal == null ? null : InPlane(horizontal, z);
            if (x == null) x = InPlane(Math.Abs(z[0]) < 0.9 ? X : Y, z);
            x = Canonical(x);
            double[] y = Unit(Cross(z, x));
            double length = Span(x, support), width = Span(y, support), height = Span(z, support);
            if (!lockHorizontal && width > length + 1e-7)
            {
                double tmp = length; length = width; width = tmp;
                x = Canonical(y); y = Unit(Cross(z, x));
            }
            result.XAxis = x; result.YAxis = y; result.ZAxis = (double[])z.Clone();
            result.Length = length; result.Width = width; result.Height = height;
        }

        private static double[] EdgeVector(Edge edge, Placement at)
        {
            Curve curve = edge.GetCurve() as Curve;
            if (curve == null || !curve.IsLine()) return null;
            Vertex first = edge.GetStartVertex() as Vertex, last = edge.GetEndVertex() as Vertex;
            if (first == null || last == null) return null;
            double[] a = (double[])first.GetPoint(), b = (double[])last.GetPoint();
            return at.Direction(new double[] { b[0]-a[0], b[1]-a[1], b[2]-a[2] });
        }

        private static double[] OuterDirection(Face2 face, Placement at)
        {
            double[] longest = null;
            object[] loops = face.GetLoops() as object[];
            if (loops == null) return null;
            foreach (Loop2 loop in loops)
            {
                if (!loop.IsOuter()) continue;
                foreach (Edge edge in (loop.GetEdges() as object[]) ?? new object[0])
                {
                    double[] v = EdgeVector(edge, at);
                    if (v != null && (longest == null || Dot(v, v) > Dot(longest, longest))) longest = v;
                }
            }
            return Unit(longest);
        }

        private static void Dimensions(PartInfo info, List<Solid> solids, SelectionMgr selection,
            bool isAssembly, Action<string> warn)
        {
            Face2 plane = null;
            Placement place = Placement.Identity;
            double[] z = null, x = null;
            if (selection != null)
            {
                int count = selection.GetSelectedObjectCount2(-1);
                for (int i = 1; i <= count && (z == null || x == null); ++i)
                {
                    object item = selection.GetSelectedObject6(i, -1);
                    Component2 owner = isAssembly ? selection.GetSelectedObjectsComponent4(i, -1) as Component2 : null;
                    Placement selectedAt = owner == null ? Placement.Identity : Placement.From(owner);
                    Face2 f = item as Face2;
                    if (f != null && z == null)
                    {
                        double[] n = Unit(f.Normal as double[]);
                        if (n != null) { z = Unit(selectedAt.Direction(n)); plane = f; place = selectedAt; }
                        else warn("指定面不是平面，将查找其他平面。");
                    }
                    Edge edge = item as Edge;
                    if (edge != null && x == null)
                    {
                        x = Unit(EdgeVector(edge, selectedAt));
                        if (x == null) warn("指定边不是直边，将查找其他直边。");
                    }
                }
            }
            if (z != null && x != null && Math.Abs(Dot(z, x)) > 1e-7)
            {
                x = null;
                warn("指定的直边不平行于主平面，已改用面内方向。");
            }
            if (z == null)
            {
                double largest = 0;
                foreach (Solid solid in solids)
                    foreach (Face2 face in (solid.Body.GetFaces() as object[]) ?? new object[0])
                    {
                        double[] n = Unit(face.Normal as double[]);
                        if (n == null) continue;
                        n = Unit(solid.At.Direction(n));
                        if (n == null || (x != null && Math.Abs(Dot(x, n)) > 1e-7)) continue;
                        double area = face.GetArea();
                        if (area <= largest) continue;
                        largest = area; z = Canonical(n); plane = face; place = solid.At;
                    }
            }
            if (z == null)
            {
                z = x == null ? Z : InPlane(Math.Abs(x[2]) < 0.9 ? Z : Y, x);
                warn("未识别适用的主平面，按模型坐标辅助定向，请核对外形。");
            }
            bool lockHorizontal = x != null;
            if (x == null && plane != null) x = OuterDirection(plane, place);
            SetDimensions(info, z, x, lockHorizontal, v => solids.Max(s => s.Support(v)));
        }

        private static string PhysicalMaterial(PartDoc part, string conf)
        {
            try
            {
                string db;
                return MaterialText(part.GetMaterialPropertyName2(conf, out db));
            }
            catch (COMException) { return ""; }
        }

        private static string BodyMaterial(Body2 body, string conf, string fallback)
        {
            try
            {
                string db;
                string name = body.GetMaterialPropertyName(conf, out db);
                return PreferMaterial(name,fallback);
            }
            catch (COMException) { return fallback; }
        }

        internal static double? CheckedMass(double kg, double density, bool assigned, bool overridden, Action<string> warn)
        {
            if (!Finite(kg) || kg <= 0) { warn("SW 未返回有效质量，重量已留空。"); return null; }
            if (overridden) { warn("模型设置了质量覆写，采用 SW 覆写值，请核对。"); return kg; }
            if (!assigned || !Finite(density) || density <= 0)
            {
                warn("未确认所有实体的物理材质和密度，重量已留空。");
                return null;
            }
            return kg;
        }

        private static void ReadMass(ModelDoc2 model, PartInfo info, bool assigned, Action<string> warn)
        {
            SelectionMgr selection = (SelectionMgr)model.SelectionManager;
            bool suspended = selection.GetSelectedObjectCount2(-1) > 0;
            if (suspended) selection.SuspendSelectionList();
            try
            {
                if (selection.GetSelectedObjectCount2(-1) != 0)
                    throw new InvalidOperationException("无法隔离当前选择，已跳过质量属性。");
                MassProperty2 mass = model.Extension.CreateMassProperty2() as MassProperty2;
                if (mass == null) throw new InvalidOperationException("SW 无法创建质量属性。");
                mass.UseSystemUnits = true;
                mass.IncludeHiddenBodiesOrComponents = true;
                mass.AccuracyLevel = (int)swMassPropertyAccuracyLevel_e.swMassPropertyAccuracyLevel_Higher;
                if (!mass.Recalculate()) throw new InvalidOperationException("SW 质量属性计算失败。");
                double area = mass.SurfaceArea;
                if (Finite(area) && area > 0) info.Area = area;
                else warn("未获得有效表面积，已留空。");
                MassPropertyOverrideOptions options = mass.GetOverrideOptions() as MassPropertyOverrideOptions;
                bool manual = options != null && options.OverrideMass;
                info.Kg = CheckedMass(mass.Mass, manual ? 0 : mass.Density, assigned, manual, warn);
            }
            finally
            {
                if (suspended) selection.ResumeSelectionList2(false);
            }
        }

        static double CutValue(CustomPropertyManager manager,string[] names, double units){
            foreach(string key in names){
                string raw,text;bool ok,linked;
                if(manager.Get6(key,false,out raw,out text,out ok,out linked)!=(int)swCustomInfoGetResult_e.swCustomInfoGetResult_ResolvedValue||!ok)continue;
                var m=Regex.Match((text??"").Trim(),@"^(\d+(?:[.,]\d+)?)\s*(mm|毫米|cm|m|in|英寸)?$",RegexOptions.IgnoreCase);
                if(!m.Success)continue;
                double value;
                if(!double.TryParse(m.Groups[1].Value.Replace(',','.'),System.Globalization.NumberStyles.Float,System.Globalization.CultureInfo.InvariantCulture,out value))continue;
                switch(m.Groups[2].Value.ToLowerInvariant()){
                    case "mm":case "毫米":return value;
                    case "in":case "英寸":return value*25.4;
                    case "cm":return value*10;
                    case "m":return value*1000;
                }
                return value*units;
            }
            return 0;
        }
        static void ReadBlank(ModelDoc2 model,PartInfo info){
            if(!info.Thickness.HasValue)return;
            var unit=(UserUnit)model.GetUserUnit((int)swUserUnitsType_e.swLengthUnit);
            double scale=1000.0/unit.GetConversionFactor();
            for(var f=model.FirstFeature() as Feature;f!=null;f=f.GetNextFeature() as Feature){
                if(f.GetTypeName2()!="SolidBodyFolder")continue;
                for(var sub=f.GetFirstSubFeature() as Feature;sub!=null;sub=sub.GetNextSubFeature() as Feature){
                    if(sub.GetTypeName2()!="CutListFolder")continue;
                    var folder=sub.GetSpecificFeature2() as BodyFolder;
                    if(folder==null||folder.GetBodyCount()!=1)continue;
                    var props=sub.CustomPropertyManager;
                    double t=CutValue(props,new[]{"钣金厚度","Sheet Metal Thickness","Sheet Metal Thickness (mm)"},scale);
                    if(!(t>0&&Math.Abs(t-info.Thickness.Value)<.02))continue;
                    double x=CutValue(props,new[]{"边界框长度","Bounding Box Length","包围盒长度"},scale),
                           y=CutValue(props,new[]{"边界框宽度","Bounding Box Width","包围盒宽度"},scale);
                    if(x>0&&y>0&&Finite(x)&&Finite(y)){info.FlatLength=Math.Max(x,y);info.FlatWidth=Math.Min(x,y);return;}
                }
            }
        }
        private static void PartFeatures(ModelDoc2 model, PartInfo info, bool sheet, out bool machined, Action<string> warn)
        {
            machined = false;
            List<double> gauges = new List<double>();
            for (Feature f = model.FirstFeature() as Feature; f != null; f = f.GetNextFeature() as Feature)
            {
                string kind = f.GetTypeName2();
                if (kind == "SheetMetal")
                {
                    if (f.IsSuppressed()) continue;
                    SheetMetalFeatureData data = f.GetDefinition() as SheetMetalFeatureData;
                    if (data == null) continue;
                    double mm = data.Thickness * 1000.0;
                    if (Finite(mm) && mm > 0) gauges.Add(mm);
                }
                else if (!sheet && !machined && (kind == "Boss" || kind == "BossThin" || kind == "Cut"
                    || kind == "CutThin" || kind == "Extrusion" || kind == "HoleWzd" || kind == "Revolution"
                    || kind == "RevCut" || kind == "Revolve" || kind == "HoleSeries"))
                    machined = !f.IsSuppressed();
            }
            if (!sheet) return;
            if (gauges.Count == 0) warn("未读取到原生钣金板厚，已留空。");
            else if (gauges.Max() - gauges.Min() > 1e-6) warn("不同钣金实体的板厚不一致，未填写统一厚度。");
            else info.Thickness = gauges[0];
        }

        private static bool AssemblyBodies(AssemblyDoc assembly, List<Solid> solids)
        {
            bool assigned = true;
            foreach (Component2 c in (assembly.GetComponents(false) as object[]) ?? new object[0])
            {
                int state = c.GetSuppression2();
                if (state == (int)swComponentSuppressionState_e.swComponentSuppressed || c.IsEnvelope()) continue;
                if (!Resolved(state) || c.IsSpeedPak)
                    throw new InvalidOperationException("装配体含轻量、简化或未解析组件，不能保证物性完整。请完全解析后重试。");
                ModelDoc2 sub = c.GetModelDoc2() as ModelDoc2;
                if (sub == null) throw new InvalidOperationException("存在无法读取的装配组件，已跳过装配物性。");
                if (sub.GetType() == (int)swDocumentTypes_e.swDocASSEMBLY) continue;
                PartDoc part = sub as PartDoc;
                if (part == null) throw new InvalidOperationException("组件类型不支持计算外形。");
                string conf = c.ReferencedConfiguration;
                string material = PhysicalMaterial(part, conf);
                object bodyInfo;
                object[] bodies = c.GetBodies3((int)swBodyType_e.swSolidBody, out bodyInfo) as object[];
                if (bodies == null || bodies.Length == 0)
                    throw new InvalidOperationException("装配体含无实体的组件，未填写整体物性。");
                Placement at = Placement.From(c);
                foreach (Body2 body in bodies)
                {
                    solids.Add(new Solid { Body = body, At = at });
                    if (BodyMaterial(body, conf, material).Length == 0) assigned = false;
                }
            }
            return assigned;
        }

        internal static bool Resolved(int state)
        {
            return state == (int)swComponentSuppressionState_e.swComponentFullyResolved ||
                state == (int)swComponentSuppressionState_e.swComponentResolved;
        }

        public static PartInfo Read(ModelDoc2 model, bool useSelection, Action<string> warn)
        {
            return ReadCurrent(model, useSelection, false, warn ?? NoMessage);
        }

        internal static PartInfo ReadCurrent(ModelDoc2 model, bool useSelection, bool forBom, Action<string> warn, string identity=null)
        {
            if (model == null) throw new ArgumentNullException("model");
            int docType = model.GetType();
            bool assembly = docType == (int)swDocumentTypes_e.swDocASSEMBLY;
            if (!assembly && docType != (int)swDocumentTypes_e.swDocPART)
                throw new ArgumentException("仅支持零件或装配体。", "model");
            Configuration current = model.ConfigurationManager.ActiveConfiguration;
            if (current == null || String.IsNullOrEmpty(current.Name)) throw new InvalidOperationException("无法读取活动配置。");
            PartInfo result = new PartInfo { Configuration = current.Name };
            string fileName = DisplayName(identity??model.GetPathName(), model.GetTitle());
            Fields props = new Fields(model, result.Configuration, warn);
            result.Number = props.Number(out result.NumberKey);
            result.Name = props.Read(NameFields);
            if (result.Name.Length == 0) result.Name = fileName;
            string material = assembly ? "" : PhysicalMaterial((PartDoc)model,result.Configuration);
            result.Material = PreferMaterial(material,props.Read("材料", "材质", "Material"));
            string hint = props.Read("零件类别", "零件分类", "类别", "分类", "加工类型", "零件类型", "加工方式", "Category", "Part Type");
            bool toolbox = !assembly && model.Extension.ToolboxPartType > (int)swToolBoxPartType_e.swNotAToolboxPart;
            result.Category = Classify(hint, result.Name, assembly, toolbox, false, false, false);
            if (result.Category == "待分类" && result.Name != fileName)
                result.Category = Classify(hint, fileName, assembly, toolbox, false, false, false);
            if (forBom && (result.Category == "标准件" || (assembly && result.Category != "机架"))) return result;
            if (current.IsSpeedPak())
            {
                warn("SpeedPak 配置不含完整实体，未读取物性。");
                return result;
            }
            List<Solid> solids = new List<Solid>();
            bool assigned = true;
            if (assembly)
            {
                try { assigned = AssemblyBodies((AssemblyDoc)model, solids); }
                catch (InvalidOperationException ex) { warn(ex.Message); return result; }
                catch (COMException ex) { warn("读取装配体实体失败，" + ex.Message); return result; }
            }
            else
            {
                PartDoc part = (PartDoc)model;
                bool sheet = false, machined;
                HashSet<string> materials = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (Body2 body in (part.GetBodies2((int)swBodyType_e.swSolidBody, false) as object[]) ?? new object[0])
                {
                    solids.Add(new Solid { Body = body, At = Placement.Identity });
                    sheet |= body.IsSheetMetal();
                    string name = BodyMaterial(body, result.Configuration, material);
                    if (name.Length == 0) assigned = false; else materials.Add(name);
                }
                result.Material = materials.Count > 1 ? "多种材料" : PreferMaterial(materials.FirstOrDefault(),result.Material);
                try { PartFeatures(model, result, sheet, out machined, warn); }
                catch (COMException ex) { machined = false; warn("读取零件特征失败，" + ex.Message); }
                string kind = Classify(hint, result.Name, false, toolbox, sheet, part.IsWeldment(), machined);
                if (kind != "待分类") result.Category = kind;
            }
            if (solids.Count == 0) { warn("配置内没有可计算的实体。"); return result; }
            try { Dimensions(result, solids, useSelection ? (SelectionMgr)model.SelectionManager : null, assembly, warn); }
            catch (COMException ex) { warn("无法计算外形尺寸，" + ex.Message); }
            catch (InvalidOperationException ex) { warn(ex.Message); }
            if(!assembly&&result.Category=="钣金件"&&solids.Count==1){
                try{
                    if(model.GetBendState()==(int)swSMBendState_e.swSMBendStateFlattened&&result.Length.HasValue&&result.Width.HasValue){
                        result.FlatLength=Math.Max(result.Length.Value,result.Width.Value);result.FlatWidth=Math.Min(result.Length.Value,result.Width.Value);
                    }else ReadBlank(model,result);
                }catch(COMException){ }
                
            }
            try { ReadMass(model, result, assigned, warn); }
            catch (COMException ex) { warn("无法读取完整质量属性，" + ex.Message); }
            catch (InvalidOperationException ex) { warn(ex.Message); }
            if (!String.Equals(result.Configuration, model.ConfigurationManager.ActiveConfiguration.Name, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("读取期间配置变更，已丢弃本次结果。");
            return result;
        }
    }
}
