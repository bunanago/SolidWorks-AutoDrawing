// Original, synthetic local acceptance parts. Only new documents are changed.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;
using Path = System.IO.Path;
using Environment = System.Environment;

namespace SwDesk
{
internal static partial class Fixtures
{
    private static SldWorks sw;
    private static string folder, partTemplate, assemblyTemplate;
#if !FIXTURE_TEST
    private static SpecimenPlan acceptance;
#endif
    private const double mm = 0.001;
    private const string Steel = "AISI 1020";
    private static readonly List<ModelDoc2> own = new List<ModelDoc2>();
    private static readonly double[] AlongX = { 0,1,0, 0,0,1, 1,0,0 };
    private static readonly double[] AlongY = { 0,0,1, 1,0,0, 0,1,0 };
    private static readonly double[] AlongZ = { 1,0,0, 0,1,0, 0,0,1 };
    private static readonly double[] Web = { 1,0,0, 0,0,1, 0,-1,0 };

    private static void Log(string line) {
#if FIXTURE_TEST
        Console.WriteLine(line); Console.Out.Flush();
#endif
    }
    private static void Require(bool success, string message)
    {
        if (!success) throw new InvalidOperationException(message);
    }

    private static string Template(bool assembly)
    {
        string file = assembly ? "gb_assembly.asmdot" : "gb_part.prtdot";
        string standard = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            "SOLIDWORKS", "SOLIDWORKS " + Compatibility.Year(sw.RevisionNumber()).ToString(CultureInfo.InvariantCulture), "templates", file);
        if (File.Exists(standard)) return standard;
        int pref = (int)(assembly ? swUserPreferenceStringValue_e.swDefaultTemplateAssembly : swUserPreferenceStringValue_e.swDefaultTemplatePart);
        string path = sw.GetUserPreferenceStringValue(pref);
        Require(!String.IsNullOrWhiteSpace(path) && File.Exists(path), "缺少适用的本机零件或装配体模板。");
        return path;
    }

    private static ModelDoc2 New(bool assembly)
    {
        ModelDoc2 m = sw.NewDocument(assembly ? assemblyTemplate : partTemplate, 0, 0, 0) as ModelDoc2;
        Require(m != null, "SW 无法新建样件。");
        own.Add(m);
        Require(m.GetPathName().Length == 0 && m.GetType() == (assembly ? 2 : 1), "模板未生成预期的空白文档。");
        return m;
    }

    private static void Close(ModelDoc2 m)
    {
        if (m == null || !own.Contains(m)) return;
        // A hidden component is unloaded by SW with its final assembly.
        // Its COM object has then disconnected and must not be queried again.
        var active=(sw.GetDocuments() as object[]) ?? new object[0];
        if(!active.Any(x=>Object.ReferenceEquals(x,m))){own.Remove(m);return;}
        string title = m.GetTitle();
        Require(!String.IsNullOrEmpty(title), "无法确认新建文档的标题。");
        sw.CloseDoc(title);
        own.Remove(m);
    }

    private static void Property(ModelDoc2 model, string key, string value)
    {
        CustomPropertyManager properties = model.Extension.get_CustomPropertyManager("");
        int rc = properties.Add3(key, (int)swCustomInfoType_e.swCustomInfoText, value,
            (int)swCustomPropertyAddOption_e.swCustomPropertyDeleteAndAdd);
        Require(rc == (int)swCustomInfoAddResult_e.swCustomInfoAddResult_AddedOrChanged, "写入样件属性失败 " + key + " " + rc);
    }

    internal static bool TryMaterial(Func<string,bool> assignAndVerify, Action clearTemplateMaterial)
    {
        foreach (string database in new[] { "solidworks materials.sldmat", "" })
        {
            try { if (assignAndVerify(database)) return true; }
            catch (COMException) { }
        }
        // A template may assign its own material. Do not report it as AISI 1020
        // when the requested database is unavailable. Only new samples reach here.
        try { clearTemplateMaterial(); }
        catch (COMException) { }
        return false;
    }

    private static bool SetSteel(ModelDoc2 doc)
    {
        PartDoc part = (PartDoc)doc;
        string conf = doc.ConfigurationManager.ActiveConfiguration.Name;
        bool single = doc.GetConfigurationCount() == 1;
        return TryMaterial(database => {
            string actual;
            part.SetMaterialPropertyName2(conf, database, Steel);
            return part.GetMaterialPropertyName2(conf, out actual) == Steel ||
                (single && part.GetMaterialPropertyName2("", out actual) == Steel);
        }, () => part.SetMaterialPropertyName2(conf, "", ""));
    }

    private static void Attributes(ModelDoc2 doc, string number, string name, string kind, bool alias)
    {
        Property(doc, alias ? "代号" : "图号", number);
        Property(doc, "名称", name);
        Property(doc, "类别", kind);
        bool part = doc.GetType() == (int)swDocumentTypes_e.swDocPART;
        bool known = !part || SetSteel(doc);
#if FIXTURE_TEST
        Require(known, "无法从 SW 本机材料库指定 " + Steel);
#else
        if (part && !known) acceptance.MissingMaterial(number);
        if (!part) known = !acceptance.HasMissingMaterial;
#endif
        Property(doc, "材料", known ? Steel : "");
    }

    private static string Save(ModelDoc2 model, string stem)
    {
#if FIXTURE_TEST
        string file = Path.Combine(folder, stem + (model.GetType() == 1 ? ".SLDPRT" : ".SLDASM"));
#else
        string file = acceptance.FileFor(stem);
        string configuration = model.ConfigurationManager.ActiveConfiguration.Name;
#endif
        Require(!File.Exists(file) && !Directory.Exists(file), "目标样件已经存在。");
        model.ClearSelection2(true);
        Require(model.EditRebuild3(), "新样件重建失败 " + stem);
        model.ViewZoomtofit2();
        int error = 0, warnings = 0;
        bool ok = model.Extension.SaveAs(file, 0, (int)swSaveAsOptions_e.swSaveAsOptions_Silent,
            null, ref error, ref warnings);
        Require(ok && error == 0 && File.Exists(file), "SW 保存失败 " + stem + " SW " + error);
#if !FIXTURE_TEST
        acceptance.Record(stem, model.GetPathName(), configuration, model.ConfigurationManager.ActiveConfiguration.Name);
#endif
        Log("SAVED " + file + " warnings=" + warnings);
        return file;
    }

    private static Feature FrontSketch(ModelDoc2 doc, Action<SketchManager> draw)
    {
        Feature f = doc.FirstFeature() as Feature;
        while (f != null && f.GetTypeName2() != "RefPlane") f = f.GetNextFeature() as Feature;
        Require(f != null && f.Select2(false, 0), "无法选择第一个基准面。");
        SketchManager manager = doc.SketchManager;
        manager.InsertSketch(true);
        Sketch active = manager.ActiveSketch;
        Require(active != null, "无法建立前视草图。");
        bool old = manager.AddToDB;
        try { manager.AddToDB = true; draw(manager); }
        finally { manager.AddToDB = old; }
        Feature sk = (Feature)active;
        manager.InsertSketch(true);
        doc.ClearSelection2(true);
        Require(sk.Select2(false, 0), "无法选择新草图。");
        return sk;
    }

    private static void Rectangle(SketchManager sk, double w, double h)
    {
        Require(sk.CreateCornerRectangle(-w*mm/2, -h*mm/2, 0, w*mm/2, h*mm/2, 0) != null, "无法生成矩形轮廓。");
    }

    private static void Hole(SketchManager sk, double x, double y, double diameter)
    {
        Require(sk.CreateCircleByRadius(x*mm,y*mm,0,diameter*mm/2) != null, "无法生成圆孔。");
    }

    private static Body2 SingleSolid(ModelDoc2 doc)
    {
        object[] bodies = ((PartDoc)doc).GetBodies2((int)swBodyType_e.swSolidBody, false) as object[];
        Require(bodies != null && bodies.Length == 1, "样件必须只有一个实体。");
        return (Body2)bodies[0];
    }

    private static double Extreme(Body2 body, int axis, int sign)
    {
        double x, y, z;
        Require(body.GetExtremePoint(axis == 0 ? sign : 0, axis == 1 ? sign : 0,
            axis == 2 ? sign : 0, out x, out y, out z), "不能核对样件极值。");
        return (axis == 0 ? x : axis == 1 ? y : z) / mm;
    }

    private static void CheckPart(ModelDoc2 doc, double width, double height, double depth, double volume)
    {
        Body2 body = SingleSolid(doc);
        double[] size = { width, height, depth };
        for (int i = 0; i < 3; ++i)
            foreach (int sign in new int[] { -1, 1 })
                Require(Math.Abs(Extreme(body, i, sign) - sign * size[i] / 2) < 0.001,
                    "拉伸尺寸或位置超差，轴 " + i + " 实测 " + Extreme(body, i, sign));
        double[] values = (double[])body.GetMassProperties(7900);
        Require(Math.Abs(values[3] * 1e9 - volume) < 0.01, "截面轮廓体积不符。");
    }

    private static string Stock(string id, string name, double x, double y, double depth, double profileArea,
        Action<SketchManager> details, bool alias)
    {
        Log("PART " + id);
        ModelDoc2 doc = New(false);
        FrontSketch(doc, sk => { Rectangle(sk, x, y); details(sk); });
        Feature extrude = doc.FeatureManager.FeatureExtrusion3(true, false, false,
            (int)swEndConditions_e.swEndCondMidPlane, 0, depth * mm, 0, false, false, false, false, 0, 0,
            false, false, false, false, true, true, true, (int)swStartConditions_e.swStartSketchPlane, 0, false);
        Require(extrude != null, "拉伸失败 " + id);
        doc.ClearSelection2(true);
        CheckPart(doc, x, y, depth, profileArea * depth);
        Attributes(doc, id, name, "机加工件", alias);
        string path = Save(doc, id);
        doc.Visible=false;
        return path;
    }

    private static void Place(ModelDoc2 model, string part, double[] orientation, double x, double y, double z)
    {
        if(sw.GetOpenDocumentByName(part)==null){
            int errors=0,warnings=0;
            var component=sw.OpenDoc6(part,1,1|64,"",ref errors,ref warnings);
            Require(component!=null&&String.Equals(component.GetPathName(),part,StringComparison.OrdinalIgnoreCase),"无法载入自建装配样件。");
            own.Add(component);
            component.Visible=false;
            if(sw.ActiveDoc!=model)sw.ActivateDoc3(model.GetTitle(),false,0,ref errors);
        }
        AssemblyDoc assy = (AssemblyDoc)model;
        Component2 c = assy.AddComponent5(part, (int)swAddComponentConfigOptions_e.swAddComponentConfigOptions_CurrentSelectedConfig,
            "", false, "", x * mm, y * mm, z * mm);
        Require(c != null, "无法插入已载入的样件 " + part);
#if !FIXTURE_TEST
        Require(String.Equals(c.GetPathName(), part, StringComparison.OrdinalIgnoreCase), "插入的组件与样件路径不符。");
        acceptance.CheckReference(c.GetPathName(), c.ReferencedConfiguration);
#endif
        if (c.IsFixed())
        {
            Require(c.Select4(false, null, false), "无法选择首个零件。");
            assy.UnfixComponent();
        }
        double[] coordinates = orientation.Concat(new double[] { x*mm, y*mm, z*mm, 1, 0, 0, 0 }).ToArray();
        MathTransform where = (MathTransform)((MathUtility)sw.GetMathUtility()).CreateTransform(coordinates);
        c.Transform2 = where;
        Require(c.Select4(false, null, false), "无法选择新组件。");
        assy.FixComponent();
        model.ClearSelection2(true);
        double[] actual = (double[])c.Transform2.ArrayData;
        Require(c.IsFixed() && Enumerable.Range(0, 13).All(i => Math.Abs(actual[i] - coordinates[i]) < 1e-8),
            "组件位姿或固定状态不符 " + c.Name2);
    }

    private static void Assembly(string number, string label, int expected, Action<ModelDoc2> place)
    {
        Log("ASSEMBLY " + number);
        ModelDoc2 doc = New(true);
        place(doc);
        Require(((object[])((AssemblyDoc)doc).GetComponents(true)).Length == expected, "组件数量不一致。");
        Attributes(doc, number, label, "机架", number == "A02");
        Save(doc, number);
        Close(doc);
    }

    private static void Assemblies(int only=0)
    {
        if(only!=3){
        string leg = Stock("P01", "方管立柱", 40, 40, 360, 40*40-34*34, sk => Rectangle(sk,34,34), false);
        string rail = Stock("P02", "方管横梁", 40, 40, 520, 40*40-34*34, sk => Rectangle(sk,34,34), true);
        if(only!=2)Assembly("A01","三件门形机架",3, doc => {
            Place(doc,leg,AlongY,-240,-20,0);
            Place(doc,leg,AlongY,240,-20,0);
            Place(doc,rail,AlongX,0,180,0);
        });
        if(only!=1)Assembly("A02","四件矩形机架",4, doc => {
            Place(doc,leg,AlongY,-240,0,0);
            Place(doc,leg,AlongY,240,0,0);
            Place(doc,rail,AlongX,0,200,0);
            Place(doc,rail,AlongX,0,-200,0);
        });
        }
        if(only!=0&&only!=3)return;
        string basePlate = Stock("P03", "底板", 140, 80, 8, 140*80-4*Math.PI*25, sk => {
            foreach (double x in new double[] { -55, 55 })
                foreach (double y in new double[] { -25,25 }) Hole(sk,x,y,10);
        }, false);
        string web = Stock("P04", "立板", 100, 50, 6, 100*50-2*Math.PI*16,
            sk => { Hole(sk,-32,0,8); Hole(sk,32,0,8); }, false);
        Assembly("A03","两件焊接支座",2, doc => {
            Place(doc,basePlate,AlongZ,0,0,0);
            Place(doc,web,Web,0,0,29);
        });
    }

    private static void Polyline(SketchManager sk, params double[] points)
    {
        for (int i = 0; i < points.Length - 2; i += 2)
            Require(sk.CreateLine(points[i]*mm,points[i+1]*mm,0,points[i+2]*mm,points[i+3]*mm,0) != null,
                "创建折线失败。");
    }

    // The parameter length always includes both semicircles.
    private static void Slot(SketchManager sk, double x, double y, double width, double length, double angle)
    {
        double r = width/2, d = (length-width)/2, c = Math.Cos(angle), s = Math.Sin(angle);
        double ax = x-d*c, ay = y-d*s, bx = x+d*c, by = y+d*s, nx = -s*r, ny = c*r;
        Polyline(sk,ax+nx,ay+ny,bx+nx,by+ny);
        Require(sk.CreateArc(bx*mm,by*mm,0,(bx+nx)*mm,(by+ny)*mm,0,(bx-nx)*mm,(by-ny)*mm,0,-1) != null,
            "创建槽右端圆弧失败。");
        Polyline(sk,bx-nx,by-ny,ax-nx,ay-ny);
        Require(sk.CreateArc(ax*mm,ay*mm,0,(ax-nx)*mm,(ay-ny)*mm,0,(ax+nx)*mm,(ay+ny)*mm,0,-1) != null,
            "创建槽左端圆弧失败。");
    }

    // A native slot retains tangency and equal radii as its two driving dimensions change.
    // Overall length is the sum of width and center-to-center pitch.
    private static void EditableSlot(SketchManager sk, double width, double pitch)
    {
        Rectangle(sk, 180, 100);
        ModelDoc2 doc = sk.Document;
        doc.ClearSelection2(true);
        SketchSlot slot = sk.CreateSketchSlot((int)swSketchSlotCreationType_e.swSketchSlotCreationType_line,
            (int)swSketchSlotLengthType_e.swSketchSlotLengthType_CenterCenter, width*mm,
            -pitch*mm/2, 0, 0, pitch*mm/2, 0, 0, 0, 0, 0, 1, true);
        Require(slot != null, "无法生成原生直槽口。");
        Log(String.Format(CultureInfo.InvariantCulture, "SLOT width={0:F5} pitch={1:F5}", slot.Width/mm, slot.Length/mm));
        SketchPoint middle = slot.GetCenterPointHandle();
        Require(middle != null && Math.Abs(middle.X) < 1e-8 && Math.Abs(middle.Y) < 1e-8, "槽中心未对准板中心。");
        bool anchored = ((object[])middle.GetRelations() ?? new object[0]).Cast<SketchRelation>()
            .Any(r => r.GetRelationType() == (int)swConstraintType_e.swConstraintType_FIXED ||
                      r.GetRelationType() == (int)swConstraintType_e.swConstraintType_COINCIDENT);
        if (!anchored)
        {
            Require(middle.Select4(false, null), "无法选择槽中点。");
            doc.SketchAddConstraints("sgFIXED");
        }
        doc.ClearSelection2(true);
    }

    private static void NameSlotDimensions(Feature profile, double slotWidth, double slotPitch)
    {
        profile.Name = "SlotProfile";
        bool width = false, pitch = false;
        for (DisplayDimension dd = profile.GetFirstDisplayDimension() as DisplayDimension; dd != null;
            dd = profile.GetNextDisplayDimension(dd) as DisplayDimension)
        {
            Dimension dim = dd.GetDimension2(0);
            if (dim == null) continue;
            double value = dim.SystemValue/mm;
            Log(String.Format(CultureInfo.InvariantCulture, "SKETCH DIM {0} {1:F5} state={2}",
                dim.FullName, value, dim.DrivenState));
            if (dim.DrivenState == (int)swDimensionDrivenState_e.swDimensionDriven) continue;
            if (Math.Abs(value-slotWidth) < 0.001 && !width) { dim.Name = "SlotWidth"; width = true; }
            if (Math.Abs(value-slotPitch) < 0.001 && !pitch) { dim.Name = "SlotPitch"; pitch = true; }
        }
        Require(width && pitch, "原生直槽口缺少宽度或圆心距驱动尺寸。");
    }

    private static void SetSlotDimension(ModelDoc2 doc, string name, double value)
    {
        string full = name + "@SlotProfile";
        Dimension dim = doc.Parameter(full) as Dimension;
        Require(dim != null, "无法找到槽尺寸 " + full);
        int status = dim.SetSystemValue3(value * mm, (int)swSetValueInConfiguration_e.swSetValue_InThisConfiguration, null);
        Require(status == (int)swSetValueReturnStatus_e.swSetValue_Successful, "无法驱动 " + full + " SW " + status);
    }

    private static Body2 TestSlotDimensions(ModelDoc2 doc, double width, double pitch)
    {
        SetSlotDimension(doc, "SlotWidth", width);
        SetSlotDimension(doc, "SlotPitch", pitch);
        Require(doc.EditRebuild3(), "修改槽尺寸后重建失败。");
        Body2 body = SingleSolid(doc);
        int seen = 0;
        foreach (Face2 f in (object[])body.GetFaces())
        {
            Surface surface = f.GetSurface() as Surface;
            if (surface == null || !surface.IsCylinder()) continue;
            double[] p = (double[])surface.CylinderParams;
            Log(String.Format(CultureInfo.InvariantCulture, "SLOT END x={0:F5} y={1:F5} diameter={2:F5}",
                p[0]/mm, p[1]/mm, 2*p[6]/mm));
            Require(Math.Abs(Math.Abs(p[0])/mm - pitch/2) < 0.001 && Math.Abs(p[1]/mm) < 0.001 &&
                Math.Abs(2*p[6]/mm - width) < 0.001, "改动驱动尺寸后槽的位置或直径不符。");
            seen |= p[0] < 0 ? 1 : 2;
        }
        double volume = (180*100 - width*pitch - Math.PI*width*width/4)*2;
        Require(seen == 3 && body.IsSheetMetal() &&
            Math.Abs(((double[])body.GetMassProperties(7900))[3]*1e9-volume) < 0.1, "改动驱动尺寸后槽轮廓错误。");
        Log(String.Format(CultureInfo.InvariantCulture,
            "SLOT CHECK SlotWidth@SlotProfile={0} SlotPitch@SlotProfile={1} overall={2}", width, pitch, width+pitch));
        return body;
    }

    // S14 inspection coordinates in mm from the lower left, ascending by Y.
    private static readonly int[,] ScatterCenters = {
        {228,14}, {144,18}, {79,21}, {193,23}, {15,32}, {44,37}, {105,46}, {157,54},
        {235,60}, {182,79}, {133,81}, {87,82}, {232,91}, {23,92}, {159,106}, {51,107},
        {194,113}, {103,116}, {34,131}, {145,139}, {84,141}, {227,144}
    };

    private static void CheckScatteredHoles(Body2 body)
    {
        var matched = new HashSet<int>();
        foreach (Face2 face in (object[])body.GetFaces())
        {
            Surface surface = face.GetSurface() as Surface;
            if (surface == null || !surface.IsCylinder()) continue;
            double[] p = (double[])surface.CylinderParams;
            double x = p[0]/mm + 125, y = p[1]/mm + 80;
            Require(Math.Abs(2*p[6]/mm - 6) < 0.001 && Math.Abs(Math.Abs(p[5])-1) < 1e-7, "S14 孔径或轴线方向错误。");
            int k = 0;
            while (k < ScatterCenters.GetLength(0) &&
                (Math.Abs(x-ScatterCenters[k,0]) > 0.001 || Math.Abs(y-ScatterCenters[k,1]) > 0.001)) ++k;
            Require(k < ScatterCenters.GetLength(0), "S14 孔心位置错误。");
            matched.Add(k);
        }
        Require(matched.Count == 22 && ScatterCenters.GetLength(0) == 22, "S14 实体孔数不符。");
        Log("S14 CHECK 22 distinct through holes, diameter=6 mm, all centers verified");
    }

    private static Body2 BaseFlange(ModelDoc2 model, double depth, bool reverse)
    {
        FeatureManager manager = model.FeatureManager;
        // SW 2022's Insert Sheet Metal Base Flange example uses 1 for one direction, even
        // though the two blind end-condition arguments immediately before it are zero.
        Feature created = manager.InsertSheetMetalBaseFlange2(2*mm, reverse, 2*mm, depth*mm, 10*mm, false,
            (int)swEndConditions_e.swEndCondBlind, 0, 1, null, false,
            (int)swSheetMetalReliefTypes_e.swSheetMetalReliefTear, 0.1*mm, 0.1*mm, 0.5, true, false, true, true);
        Require(created != null, "无法建立原生钣金基体法兰。");
        model.ClearSelection2(true);
        Require(model.EditRebuild3(), "钣金基体法兰重建失败。");
        Body2 body = SingleSolid(model);
        Require(body.IsSheetMetal(), "不是 SW 原生钣金实体。");
        return body;
    }

    // A cut made on a real face of a newly created sample. Sketch axes depend on the
    // selected face and the installed template. Convert from model coordinates first.
    private static void MountCut(ModelDoc2 doc, bool upright, bool channel)
    {
        Body2 body=SingleSolid(doc);
        double z=Extreme(body,2,-1);
        var face=((object[])body.GetFaces()).OfType<Face2>().Where(f=>{
            var n=f.Normal as double[];
            return n!=null && n.Length==3 && (upright?n[0]>.999999:n[1]<-.999999);
        }).OrderByDescending(f=>f.GetArea()).FirstOrDefault();
        doc.ClearSelection2(true);
        Require(face!=null && ((Entity)face).Select4(false,null),"无法选择支架孔槽基准面。");
        var manager=doc.SketchManager;
        manager.InsertSketch(true);
        var sketch=manager.ActiveSketch;
        Require(sketch!=null,"未能在折弯件平面建立草图。");
        var m=(double[])sketch.ModelToSketchTransform.ArrayData;
        Func<double,double,double[]> local=(across,along)=>{
            double x=upright?100:across,y=upright?across:0;
            double[] q=new double[3];
            for(int i=0;i<3;i++)q[i]=(x*m[i]+y*m[i+3]+(z+along)*m[i+6])*m[12]+m[i+9]/mm;
            Require(Math.Abs(q[2])<.0001,"支架孔槽点不在选定面。");
            return q;
        };
        bool old=manager.AddToDB;
        try{
            manager.AddToDB=true;
            if(upright || channel){
                foreach(int x in channel?new[]{20,100}:new[]{20})
                    foreach(int h in channel?new[]{20,130}:new[]{20,120}){
                        var c=local(x,h);Hole(manager,c[0],c[1],8);
                    }
            }
            if(!upright){
                foreach(int h in channel?new[]{75}:new[]{35,105}){
                    var a=local(channel?60:50,h);
                    var b=local(channel?61:51,h);
                    Slot(manager,a[0],a[1],10,channel?40:35,Math.Atan2(b[1]-a[1],b[0]-a[0]));
                }
            }
        }finally{manager.AddToDB=old;}
        manager.InsertSketch(true);
        doc.ClearSelection2(true);
        Require(((Feature)sketch).Select2(false,0),"无法选取支架孔槽草图。");
        Feature cut=doc.FeatureManager.FeatureCut4(true,false,false,
            (int)swEndConditions_e.swEndCondThroughAll,0,10*mm,10*mm,false,false,false,false,0,0,
            false,false,false,false,true,true,true,false,false,false,(int)swStartConditions_e.swStartSketchPlane,0,false,false);
        Require(cut!=null,"无法创建折弯支架法向切除。");
        doc.ClearSelection2(true);
        Require(SingleSolid(doc).IsSheetMetal(),"支架切除后钣金状态异常。");
    }

    private static void Sheet(string id, string name, double depth, double volume, int bends,
        Action<SketchManager> draw, double slotWidth = 0, double slotPitch = 0)
    {
        // For an open contour, keep the original polyline on the outside of the first bend.
        // SW can reverse the thickening side when the selected sketch plane changes.
        for (int attempt = 0; attempt < 2; ++attempt)
        {
            ModelDoc2 model = New(false);
            try
            {
                Feature profile = FrontSketch(model, draw);
                if (slotWidth > 0)
                {
                    NameSlotDimensions(profile, slotWidth, slotPitch);
                    Require(profile.Select2(false, 0), "无法重新选择槽草图。");
                }
                Body2 body = BaseFlange(model, depth, attempt == 1);
                if (slotWidth > 0)
                {
                    TestSlotDimensions(model, 12, 60);
                    body = TestSlotDimensions(model, slotWidth, slotPitch);
                }
                if (id == "S14") CheckScatteredHoles(body);
                if ((id=="S16"||id=="S17") && Math.Abs(Extreme(body,1,-1))<=.001) {
                    MountCut(model,false,id=="S17");
                    if(id=="S16")MountCut(model,true,false);
                    body=SingleSolid(model);
                }
                double[] measures = (double[])body.GetMassProperties(7900);
                double[] spans = Enumerable.Range(0, 3).Select(axis => Extreme(body, axis, 1)-Extreme(body, axis, -1)).ToArray();
                Log(String.Format(CultureInfo.InvariantCulture, "CHECK {0} x={1:F5} y={2:F5} z={3:F5} ymin={4:F5} volume={5:F5} expected={6:F5}",
                    id, spans[0], spans[1], spans[2], Extreme(body, 1, -1), measures[3]*1e9, volume));
                if (bends > 0 && Math.Abs(Extreme(body, 1, -1)) > 0.001 && attempt == 0) continue;
                if (bends > 0)
                {
                    Require(Math.Abs(Extreme(body, 1, -1)) <= 0.001, "折弯厚度方向与预设不同。");
                    int inner = 0;
                    foreach (Face2 f in (object[])body.GetFaces())
                    {
                        Surface surface = f.GetSurface() as Surface;
                        if (surface != null && surface.IsCylinder() &&
                            Math.Abs(((double[])surface.CylinderParams)[6] - 2*mm) < 1e-8) ++inner;
                    }
                    Require(inner == bends, "内折弯圆柱面个数不符。");
                }
                Require(Math.Abs(spans[2] - (bends == 0 ? 2 : depth)) < 0.001, "厚度或拉伸宽度不符。");
                Require(Math.Abs(measures[3] * 1e9 - volume) < 0.1, "钣金轮廓体积与独立解析值不一致。");
                Attributes(model, id, name, "钣金件", id == "S05");
                Save(model, id);
                return;
            }
            finally { Close(model); }
        }
        throw new InvalidOperationException("无法确认钣金厚度方向。");
    }

    private static void MakeSheet(int index)
    {
        const double pi = Math.PI;
        string id = "S" + index.ToString("00", CultureInfo.InvariantCulture);
        Log("SHEET " + id);
        switch (index)
        {
            case 1:
                Sheet(id,"四孔安装板",100,2*(160*90-64*pi),0,sk => {
                    Rectangle(sk,160,90);
                    foreach (int x in new int[] { -60,60 }) foreach (int y in new int[] { -30,30 }) Hole(sk,x,y,8);
                });
                break;
            case 2:
                Sheet(id,"双孔径安装板",100,2*(160*90-145*pi),0,sk => {
                    Rectangle(sk,160,90);
                    foreach (int x in new int[] { -55,55 }) foreach (int y in new int[] { -28,28 }) Hole(sk,x,y,8);
                    Hole(sk,0,0,18);
                });
                break;
            case 3:
                Sheet(id,"双长圆槽板",100,2*(170*100-2*(300+25*pi)),0,sk => {
                    Rectangle(sk,170,100);
                    Slot(sk,-40,0,10,40,0); Slot(sk,40,0,10,40,0);
                });
                break;
            case 4:
                Sheet(id,"斜槽与竖槽板",100,2*(180*100-220-256-41*pi),0,sk => {
                    Rectangle(sk,180,100);
                    Slot(sk,-35,0,10,32,pi/6); Slot(sk,40,10,8,40,pi/2);
                });
                break;
            case 5:
                Sheet(id,"边缘缺口板",100,2*(180*100-30*18-25*pi),0,sk => {
                    Polyline(sk,-90,-50,90,-50,90,50,0,50,0,32,-30,32,-30,50,-90,50,-90,-50);
                    Hole(sk,50,0,10);
                });
                break;
            case 6:
                Sheet(id,"中心跳孔板",100,2*(160*100-14*9*pi),0,sk => {
                    Rectangle(sk,160,100);
                    for (int i = -2; i <= 2; ++i) for (int j = -1; j <= 1; ++j)
                        if (i != 0 || j != 0) Hole(sk,30*i,35*j,6);
                });
                break;
            case 7:
                Sheet(id,"二十四孔板",100,2*(210*120-24*9*pi),0,sk => {
                    Rectangle(sk,210,120);
                    for (int i = 0; i < 6; ++i) for (int j = 0; j < 4; ++j) Hole(sk,-87.5+35*i,-45+30*j,6);
                });
                break;
            case 8:
                Sheet(id,"L形支架",140,2*140*(140-8+3*pi/2),1,sk => Polyline(sk,0,0,100,0,100,40));
                break;
            case 9:
                Sheet(id,"不等腿U形座",150,2*150*(205-16+3*pi),2,sk => Polyline(sk,0,35,0,0,120,0,120,50));
                break;
            case 10:
                Sheet(id,"Z形支架",130,2*130*(140-12+3*pi),2,sk => Polyline(sk,0,0,65,0,65,32,108,32));
                break;
            case 11:
            case 12:
                double turn = index == 11 ? 3*pi/4 : pi/4;
                double middle = 140 - 8*Math.Tan(turn/2) + 3*turn;
                Sheet(id,index == 11 ? "内夹角45度" : "内夹角135度",140,2*140*middle,1,
                    sk => Polyline(sk,0,0,100,0,100+40*Math.Cos(turn),40*Math.Sin(turn)));
                break;
            case 13:
            case 15:
                double width = index == 13 ? 10 : 6.5, pitch = index == 13 ? 65 : 3.7;
                Sheet(id,index == 13 ? "单腰孔板" : "短腰孔板",100,2*(180*100-width*pitch-pi*width*width/4),0,
                    sk => EditableSlot(sk,width,pitch), width, pitch);
                break;
            case 14:
                Sheet(id,"分散二十二孔板",100,2*(250*160-22*9*pi),0,sk => {
                    Rectangle(sk,250,160);
                    for (int i = 0; i < ScatterCenters.GetLength(0); ++i)
                        Hole(sk,ScatterCenters[i,0]-125,ScatterCenters[i,1]-80,6);
                });
                break;
            case 16:
                Sheet(id,"孔槽L形支架",140,2*(140*(140-8+3*pi/2)-2*(250+25*pi)-32*pi),1,
                    sk => Polyline(sk,0,0,100,0,100,40));
                break;
            case 17:
                Sheet(id,"孔槽U形罩",150,2*(150*(205-16+3*pi)-300-25*pi-64*pi),2,
                    sk => Polyline(sk,0,35,0,0,120,0,120,50));
                break;
            default: throw new ArgumentOutOfRangeException("index");
        }
    }

}
}
