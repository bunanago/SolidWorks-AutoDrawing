// Offline test runner. Compile alongside src/Properties.cs and src/ExcelBom.cs using the same SW interop references.
// Pass a new .xlsx path to retain the synthetic workbook for an independent Excel reader.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading;
using System.Xml.Linq;
using SwDesk;

internal static class PropChecks
{
    private static int assertions;
    private static void Check(bool ok, string what)
    {
        if (!ok) throw new Exception("FAIL " + what);
        ++assertions;
    }

    private static void Near(double? value, double expected, string what)
    {
        Check(value.HasValue && Math.Abs(value.Value - expected) < 1e-7, what);
    }

    private static double Dot(double[] a, double[] b)
    {
        return a[0]*b[0]+a[1]*b[1]+a[2]*b[2];
    }

    private static void Geometry()
    {
        double t = Math.PI / 5.25, s = Math.Sin(t), c = Math.Cos(t);
        double[] ex = { c, s, 0 }, ey = { -s, c, 0 }, ez = { 0, 0, 1 };
        var at = new Properties.Placement(new double[] { c,s,0, -s,c,0, 0,0,1, -2,5,0.33, 1 });
        Func<double[],double> support = v => {
            double[] n = at.LocalNormal(v);
            return at.Offset(v) + Math.Abs(n[0]) * 0.080 + Math.Abs(n[1]) * 0.025 + Math.Abs(n[2]) * 0.001;
        };
        PartInfo info = new PartInfo();
        Properties.SetDimensions(info, ez, ey, false, support);
        Near(info.Length, 160, "rotated length in mm");
        Near(info.Width, 50, "rotated width in mm");
        Near(info.Height, 2, "rotated thickness in mm");
        Near(Dot(info.XAxis, ex), 1, "right handed X");
        Near(Dot(info.YAxis, ey), 1, "right handed Y");
        Near(Dot(info.XAxis, info.YAxis), 0, "orthogonal");
        Properties.SetDimensions(info, ez, ey, true, support);
        Near(info.Length, 50, "selected horizontal beats descending sort");
        Near(info.Width, 160, "selected horizontal, vertical width");
        var at2 = new Properties.Placement(new double[] { c,s,0, -s,c,0, 0,0,1, -2+0.3*c,5+0.3*s,0.33, 1 });
        Properties.SetDimensions(info, ez, ex, false, v => support(v) + Math.Max(0, at2.Offset(v)-at.Offset(v)));
        Near(info.Length, 460, "assembly union with offset second occurrence");
        Near(info.Width, 50, "union width");
        double[] arbitrary = { 2.53, -7.11, 0.448 };
        Near(Dot(at.Direction(arbitrary), ex), arbitrary[0], "root transform basis");
        bool invalid = false;
        try { Properties.SetDimensions(new PartInfo(), ez, ex, false, v => Double.NaN); }
        catch (InvalidOperationException) { invalid = true; }
        Check(invalid, "never convert failed extremes to zero");
    }

    private static void Metadata()
    {
        string key;
        var data = new Dictionary<string,string> { { "A/代号", "001-A" }, { "/图号", "001" } };
        Func<string,string,string> read = (scope, name) => {
            string str;
            return data.TryGetValue(scope+"/"+name, out str) ? str : null;
        };
        Check(Properties.Lookup(read, "A", out key, Properties.NumberNames("图号")) == "001-A" && key == "代号",
            "configuration alias before document default");
        Check(Properties.Lookup(read, "B", out key, Properties.NumberNames("")) == "001" && key == "图号", "document fallback");
        Check(Properties.Lookup(read, "A", out key, Properties.NumberNames("自定义图号")) == "" && key == "", "no accidental number");
        data["A/图号"] = "";
        Check(Properties.Lookup(read, "A", out key, Properties.NumberNames("图号")) == "" && key == "图号",
            "explicit blank shadows other aliases");
        Check(Properties.NumberNames("图纸编号；物料号；物料号").Length == 2, "aliases are deduplicated");
        foreach(var value in new[]{"图样名称","“图样代号”","\"图样名称\"","'图样代号'","＂图样名称＂"})
            Check(Properties.PropertyText(value)=="","placeholder "+value);
        Check(Properties.PropertyText("图样名称牌")=="图样名称牌","literal containing token");
        foreach(var value in new[]{"材料 <未指定>","<未指定>","Material <not specified>","未指定材料","无材料","\"材料\""})
            Check(Properties.MaterialText(value)=="","no material "+value);
        Check(Properties.PreferMaterial("Q235","SUS 304")=="Q235","physical before property");
        Check(Properties.PreferMaterial("<未指定>","SUS 304")=="SUS 304","custom material fallback");
        Check(Properties.PreferMaterial("","")=="","no material stays blank");
        Check(ExcelBom.DefaultName(null,"装配体3.SLDASM *")=="装配体3_BOM","unwritten assembly title");
        Check(ExcelBom.DefaultName("","")=="装配体_BOM","untitled");
        Check(Directory.Exists(ExcelBom.DefaultFolder(null,"")),"unsaved assembly default directory");
        Check(ExcelBom.DefaultFolder("",Path.Combine(Path.GetTempPath(),"x.SLDASM")).TrimEnd('\\')==Path.GetTempPath().TrimEnd('\\'),"saved assembly directory");
        Check(Properties.Classify("", "机架连接板", false, false, true, false, false) == "钣金件", "sheet metal wins over substring");
        Check(Properties.Classify("", "GB/T 5782-2000", false, false, false, false, true) == "标准件", "standard name");
        Check(Properties.Classify("机加工件", "机架", false, false, false, true, false) == "机加工件", "company property wins");
        Check(Properties.Classify("", "A01-机架总成", true, false, false, false, false) == "机架", "frame detection");
        Check(Properties.Classify("", "普通组件", true, false, false, false, false) == "待分类", "normal assembly");
        Check(Properties.Classify("", "x", false, true, false, false, false) == "标准件", "toolbox");
        Check(Properties.Classify("", "x", false, false, false, false, true) == "机加工件", "machined feature");
        Check(Properties.Classify("", "x", false, false, false, false, false) == "待分类", "unknown stays unclassified");
        List<string> messages = new List<string>();
        Check(Properties.CheckedMass(0.123, 1000, false, false, messages.Add) == null, "no material, no implied density");
        Check(Properties.CheckedMass(0.123, 0, true, false, messages.Add) == null, "no default zero density");
        Near(Properties.CheckedMass(0.123, 0, false, true, messages.Add), 0.123, "explicit override");
        Near(Properties.CheckedMass(2.345, 7800, true, false, messages.Add), 2.345, "kg unchanged");
        Check(messages.Count == 3, "density and override diagnostics");
    }

    private static void Configurations()
    {
        string active = "first";
        Func<string,bool> activate = n => { active = n; return true; };
        string value = ExcelBom.WithConfiguration("second", () => active, activate, () => active);
        Check(value == "second" && active == "first", "restore after success");
        bool failed = false;
        try { ExcelBom.WithConfiguration<string>("second", () => active, activate, () => { throw new InvalidOperationException("read"); }); }
        catch (InvalidOperationException) { failed = true; }
        Check(failed && active == "first", "restore after failure");
        failed = false;
        try { ExcelBom.WithConfiguration("missing", () => active, n => true, () => active); }
        catch (InvalidOperationException) { failed = true; }
        Check(failed && active == "first", "reject mismatched state even when API reports success");
        failed = false;
        try { ExcelBom.WithConfiguration("second", () => active, n => n == "second" && activate(n), () => active); }
        catch (InvalidOperationException ex) { failed = ex.Message.Contains("无法恢复"); }
        Check(failed, "rollback failure aborts export");
    }

    private static ExcelBom.Item Node(string id, string conf, string name, string category, string number)
    {
        return new ExcelBom.Item {
            Name = name, Config = conf, Key = ExcelBom.Key(id, conf),
            Read = () => new PartInfo {
                Name = name, Category = category, Number = number, Configuration = conf,
                Length = 164.25, Width = 60, Height = 12, Material = "SUS 304 & 试验", Kg = 0.21658, Area = 0.025316
            }
        };
    }

    private static List<ExcelBom.Row> Grouping()
    {
        int reads = 0;
        var sheet = Node("p", "A", "折弯板", "钣金件", "000123");
        var reader = sheet.Read;
        sheet.Read = () => { ++reads; return reader(); };
        var alternate = Node("p", "B", "折弯板", "钣金件", "000123");
        var frame = Node("frame", "D", "测试机架", "机架", "");
        frame.IsAssembly = true;
        frame.Children.Add(sheet);
        var sub = Node("sub", "D", "普通组件", "待分类", "");
        sub.IsAssembly = true;
        sub.Children.Add(sheet); sub.Children.Add(sheet); sub.Children.Add(alternate);
        var standard = Node("bolt", "D", "螺栓", "标准件", "");
        var machined = Node("mach", "D", "+钻孔件", "机加工件", "=1+2");
        var unavailable = new ExcelBom.Item { Name = "未解析件", Config = "D", Key = ExcelBom.Key("pending", "D"), Problem = "未完全解析" };
        var deliberatelyWrong = Node("wrong", "D", "配置异常", "机加工件", "不应出现在表中");
        deliberatelyWrong.Config = "其他";
        List<string> warnings = new List<string>();
        var rows = ExcelBom.Aggregate(new List<ExcelBom.Item> {
            sub, sub, frame, frame, standard, machined, unavailable, deliberatelyWrong
        }, warnings.Add);
        Check(rows.Count == 7, "unique rows");
        Check(rows[0].Count == 4 && rows[0].Label == "折弯板 [A]", "nested count, no frame child counted");
        Check(rows[1].Count == 2 && rows[1].Label == "折弯板 [B]", "separate referenced configuration");
        Check(rows[2].Info.Category == "机加工件" && rows[3].Count == 2 && rows[3].Info.Category == "机架", "sorted groups");
        Check(rows[4].Info.Category == "标准件", "standards grouped");
        Check(rows.Skip(5).All(r => r.Info.Number == "" && !r.Info.Length.HasValue), "unavailable and mismatch leave cells empty");
        Check(warnings.Count == 2, "two diagnostics for unresolved and mismatched configuration");
        Check(reads == 1, "read geometry once per document/configuration");
        return rows;
    }

    private static void Workbook(string path, List<ExcelBom.Row> rows)
    {
        rows[0].Info.FlatLength=232.75;
        rows[0].Info.FlatWidth=78.5;
        rows[0].Info.Thickness=1.25;
        rows[2].Info.FlatLength=999;
        rows[2].Info.FlatWidth=888;
        rows[2].Info.Thickness=777;
        Check(ExcelBom.Titles(rows.Take(2).ToList()).Skip(5).Take(3).SequenceEqual(
            new[]{"展开长 (mm)","展开宽 (mm)","板厚 (mm)"}),"sheet only headings");
        Check(ExcelBom.Titles(rows.Skip(2).ToList()).Skip(5).Take(3).SequenceEqual(
            new[]{"长 (mm)","宽 (mm)","高 (mm)"}),"ordinary headings unchanged");
        ExcelBom.WriteWorkbook(path, rows);
        byte[] before = File.ReadAllBytes(path);
        bool refused = false;
        try { ExcelBom.WriteWorkbook(path, rows); } catch (IOException) { refused = true; }
        Check(refused && before.SequenceEqual(File.ReadAllBytes(path)), "no overwrite");
        using (ZipArchive archive = ZipFile.OpenRead(path))
        {
            Check(archive.Entries.Count == 6, "minimal workbook package");
            foreach (var entry in archive.Entries)
                using (var stream = entry.Open()) Check(XDocument.Load(stream).Root != null, "well-formed " + entry.FullName);
            XNamespace s = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
            XDocument sheet;
            using (var stream = archive.GetEntry("xl/worksheets/sheet1.xml").Open()) sheet = XDocument.Load(stream);
            var cells = sheet.Descendants(s+"c").ToDictionary(c => (string)c.Attribute("r"));
            Check(cells.Count == 80 && cells["J1"].Value == "表面积 (m²)", "ten columns");
            Check(!sheet.Descendants(s+"f").Any(), "no formula elements");
            Check(cells["B2"].Value == "000123" && cells["B2"].Attribute("t").Value == "inlineStr", "text preserves leading zero");
            Check(cells["B4"].Value == "=1+2" && cells["B4"].Attribute("t").Value == "inlineStr", "formula-like text stays text");
            Check(cells["D2"].Value == "SUS 304 & 试验", "XML escaping");
            Check(cells["F1"].Value=="长 / 展开长 (mm)"&&cells["G1"].Value=="宽 / 展开宽 (mm)"&&cells["H1"].Value=="高 / 板厚 (mm)","mixed headings");
            Check(cells["E2"].Value == "4" && cells["I2"].Value == "0.21658" && cells["J2"].Value=="0.025316", "invariant numeric units");
            Check(cells["F2"].Value=="232.75"&&cells["G2"].Value=="78.5"&&cells["H2"].Value=="1.25","unfolded length width and thickness");
            Check(cells["F3"].Value==""&&cells["G3"].Value==""&&cells["H3"].Value=="","missing unfolded values do not use folded envelope");
            Check(cells["F4"].Value=="164.25"&&cells["G4"].Value=="60"&&cells["H4"].Value=="12","machined part uses conventional extents");
            Check(cells["F6"].Value == "" && cells["J6"].Value == "", "standard measures empty");
            Check(cells["B5"].Value == "", "no inferred drawing number");
            Check(sheet.Descendants(s+"autoFilter").Single().Attribute("ref").Value == "A1:J8", "filter range");
        }
    }

    public static void Main(string[] args)
    {
        Thread.CurrentThread.CurrentCulture = CultureInfo.GetCultureInfo("de-DE");
        var probe=new PartInfo{Category="钣金件",Thickness=3};
        Check(ExcelBom.NeedsFlat(probe),"missing blank");
        Check(!ExcelBom.AcceptFlat(probe,100,60,71),"formed envelope rejected");
        Check(!ExcelBom.AcceptFlat(probe,100,double.NaN,3),"invalid size rejected");
        Check(ExcelBom.AcceptFlat(probe,59.04,116.04,3.0000001)&&probe.FlatLength==116.04&&probe.FlatWidth==59.04,"verified unfolded extents");
        Check(!ExcelBom.NeedsFlat(probe),"existing data skips work document");
        Check(!ExcelBom.NeedsFlat(new PartInfo{Category="机加工件",Thickness=3}),"do not unfold machined parts");
        Geometry();
        Metadata();
        Configurations();
        var rows = Grouping();
        string path = args.Length > 0 ? args[0] : Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "PropCheck-" + Guid.NewGuid().ToString("N") + ".xlsx");
        Workbook(path, rows);
        if (args.Length == 0) File.Delete(path);
        Console.WriteLine("Property and BOM checks passed: " + assertions);
    }
}