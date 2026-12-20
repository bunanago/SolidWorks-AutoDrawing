// Offline tests. No COM activation, document loading, or input/output files.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.Remoting.Messaging;
using System.Runtime.Remoting.Proxies;
using SwDesk;
using SolidWorks.Interop.swconst;
using SolidWorks.Interop.sldworks;

internal static class BatchChecks
{
    private const string Owner = "Frame/A";
    private static int checks;
    private static void Check(bool pass, string label)
    {
        if (!pass) throw new Exception("Batch check failed: " + label);
        ++checks;
    }

    private static void Reject(Action action, string label)
    {
        try { action(); }
        catch (InvalidOperationException) { Check(true, label); return; }
        Check(false, label);
    }

    private static BatchItem Item(string file, string config, int quantity)
    {
        BatchLink link = new BatchLink { Path = file, Name = "part-1", Configuration = config };
        var item = Batch.Describe(link, Owner, (scope, key) => null, false, false, false, false, "图号");
        for (int i = 0; i < quantity; ++i) item.Sources.Add(new [] { link });
        return item;
    }

    private static void Eligibility()
    {
        int suppressed = (int)swComponentSuppressionState_e.swComponentSuppressed;
        int resolved = (int)swComponentSuppressionState_e.swComponentResolved;
        int full = (int)swComponentSuppressionState_e.swComponentFullyResolved;
        int light = (int)swComponentSuppressionState_e.swComponentLightweight;
        int bad = (int)swComponentSuppressionState_e.swComponentInternalIdMismatch;
        Check(Batch.Eligible(resolved, false, false, false, false), "resolved");
        Check(Batch.Eligible(full, false, false, false, false), "fully resolved");
        Check(!Batch.Eligible(suppressed, false, false, true, false), "suppressed part");
        Check(!Batch.Eligible(resolved, true, false, false, false), "envelope");
        Check(!Batch.Eligible(full, false, true, false, false), "BOM exclusion");
        Reject(() => Batch.Eligible(light, false, false, false, false), "lightweight part");
        Reject(() => Batch.Eligible(bad, false, false, false, false), "internal mismatch");
        Reject(() => Batch.Eligible(resolved, false, false, true, false), "virtual part");
        Reject(() => Batch.Eligible(resolved, false, false, false, true), "SpeedPak");
    }

    private static void Metadata()
    {
        BatchLink p = new BatchLink { Path = @"C:\Parts\P01.SLDPRT", Name = "P01-2", Configuration = "Tall" };
        var fields = new Dictionary<string,string> { { "Tall/代号", "0001" }, { "/图号", "global" },
            { "/类别", "机加工件" }, { "/名称", "方管立柱" } };
        Func<string,string,string> read = (scope, key) => {
            string value; return fields.TryGetValue(scope + "/" + key, out value) ? value : null;
        };
        Func<BatchItem> item = () => Batch.Describe(p, Owner, read, false, false, false, false, "图号");
        Check(item().Number == "0001", "configuration alias first");
        Check(item().Name == "方管立柱" && item().Category == "机加工件", "classification and name");
        fields["Tall/代号"] = "";
        Check(item().Number == "", "explicit blank stays blank");
        fields["Tall/项目代号"] = "015";
        Check(Batch.Describe(p, Owner, read, false, false, false, false, "项目代号").Number == "015", "custom key");
        Check(Batch.Describe(p, Owner, read, false, true, false, false, "图号") == null, "Toolbox excluded");
        Check(Batch.Describe(p, Owner, read, false, false, false, true, "图号") == null, "weldment excluded");
        fields["Tall/类别"] = "标准件";
        Check(item() == null, "standard part excluded");
        Check(Batch.Describe(p, Owner, read, true, false, false, false, "图号") == null, "standard assembly excluded");
        fields["Tall/类别"] = "机架";
        Check(Batch.Describe(p, Owner, read, true, false, false, false, "图号") != null, "frame children eligible");
        fields.Clear();
        Check(item().Name == "P01", "file stem fallback");
        var keys=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        Check(Batch.AddSelection(keys,@"C:\Parts\p01.sldprt","Tall")&&keys.Contains(item().Key),"exact path configuration");
        Check(!Batch.AddSelection(keys,p.Path,"TALL")&&keys.Count==1,"repeated occurrence");
        Check(!keys.Contains(ExcelBom.Key(p.Path,"Short"))&&!keys.Contains(ExcelBom.Key(@"D:\Parts\P01.SLDPRT","Tall")),"no stem or other configuration");
        Check(!Batch.AddSelection(keys,@"C:\A.SLDASM","Tall")&&!Batch.AddSelection(keys,p.Path,""),"skip assemblies and unknown configurations");
        fields["/名称"]="“图样名称”";fields["/代号"]="\"图样代号\"";
        Check(item().Number==""&&item().Name=="P01"&&item().FileName=="P01.SLDPRT"&&item().PropertyName=="","clean template defaults");
        fields["/图样名称"]="上盖";fields["/图样代号"]="M010";
        Check(item().Name=="上盖"&&item().PropertyName=="上盖"&&item().Number=="M010","real fields after placeholders");
        fields.Clear();
        Check(Batch.Describe(p, Owner, read, false, false, true, false, "图号").Category == "钣金件", "native sheet metal");
        p.Path = @"C:\Parts\DIN 912.SLDPRT";
        fields["/名称"] = "内六角";
        Check(item() == null, "filename standard despite nonstandard display name");
        Check(Batch.CachedText("001", "old", false) == "001", "literal cached text");
        Check(Batch.CachedText("=OLD", "actual", true) == "actual", "evaluated text");
        Check(Batch.CachedText("$PRP:\"图号\"", "stale", false) == "", "unevaluated property");
    }

    private static void Selection()
    {
        Check(Batch.Absolute(@"D:\one\..\two\P01.SLDPRT") == @"D:\two\P01.SLDPRT", "normalize full path");
        Check(Batch.Absolute(@"\\files\drawings\item.SLDPRT") == @"\\files\drawings\item.SLDPRT", "UNC path");
        Reject(() => Batch.Absolute("P01.SLDPRT"), "relative path");
        Reject(() => Batch.Absolute(@"D:P01.SLDPRT"), "drive-relative path");
        var a = Item(@"D:\one\P01.SLDPRT", "Short", 2);
        var b = Item(@"d:\ONE\p01.sldprt", "SHORT", 2);
        var c = Item(@"D:\one\P01.SLDPRT", "Tall", 1);
        var d = Item(@"D:\two\P01.SLDPRT", "Short", 1);
        var queue = Batch.Queue(new[] { a, a, b, c, d }, Owner);
        Check(Workbench.MatchPicks(new[]{a,c,d},new[]{c.Key,b.Key,a.Key}).SequenceEqual(new[]{c,a}),"Print checked rows in pick order, same files and configurations once");
        Check(Workbench.MatchPicks(new[]{a,c},new[]{d.Key}).Length==0,"Never substitute another part with the same filename");
        Check(Workbench.MatchPicks(new[]{a,c,d},new string[0]).Length==0,"Never print unchecked rows");
        Check(queue.SequenceEqual(new[] {a,c,d}), "deduplicate by full path plus config");
        Check(queue[0].Quantity == 2 && queue.Count == 3, "quantity is not copies");
        Reject(() => Batch.Queue(new BatchItem[0], Owner), "empty selection");
        Reject(() => Batch.Queue(new[] { a }, "Frame/B"), "stale root configuration");
        Reject(() => Batch.Queue(new[] { Item(@"D:\one\item.SLDASM", "A", 1) }, Owner), "no assembly output");
        Reject(() => Batch.Queue(new[] { Item(@"D:\one\item.SLDPRT", "A", 0) }, Owner), "no occurrence");
        Reject(() => Batch.Queue(new[] { Item(@"D:\one\item.SLDPRT", "", 1) }, Owner), "no active configuration");
    }

    private static void State()
    {
        Batch.CheckSwitch("A", "a", true, true, false, 1, true);
        Batch.CheckSwitch("A", "B", false, false, false, 0, false);
        Reject(() => Batch.CheckSwitch("A", "B", true, false, false, 0, false), "visible user document");
        Reject(() => Batch.CheckSwitch("A", "B", false, true, false, 0, false), "dirty part");
        Reject(() => Batch.CheckSwitch("A", "A", false, false, true, 0, false), "editing active sketch");
        Reject(() => Batch.CheckSwitch("A", "B", false, false, false, 1, false), "existing selection");
        Reject(() => Batch.CheckSwitch("A", "B", false, false, false, 0, true), "pending rebuild");
        Reject(() => Batch.CheckSwitch("", "B", false, false, false, 0, false), "unknown initial configuration");
        Check(Batch.CanClose(true,false,false,false,false), "new saved drawing without a change flag");
        Check(Batch.CanClose(true,false,true,true,true), "reopen and rebuild flag without operator interaction");
        Check(!Batch.CanClose(true,true,true,true,true), "operator edited during progress");
        Check(!Batch.CanClose(false,false,false,true,true), "drawing no longer active");
        Check(!Batch.CanClose(true,false,true,false,true), "flagged drawing was not reopened");
        Check(!Batch.CanClose(true,false,true,true,false), "stamp mismatch after verification");
        string active = "Default";
        var switches = new List<string>();
        Func<string,bool> change = config => { active = config; switches.Add(active); return true; };
        Reject(() => ExcelBom.WithConfiguration<bool>("Tall", () => active, change, () => {
            Check(active == "Tall", "temporary configuration active");
            throw new InvalidOperationException("simulated generation failure");
        }), "engine failure");
        Check(active == "Default" && switches.SequenceEqual(new[] { "Tall", "Default" }), "restore after failure");
        switches.Clear();
        Check(ExcelBom.WithConfiguration("Default", () => active, change, () => true) &&
            switches.Count == 0, "unchanged configuration is never switched");
    }

    private static void Execution()
    {
        var a = Item(@"D:\one\P01.SLDPRT", "A", 3);
        var b = Item(@"D:\one\P02.SLDPRT", "A", 1);
        var c = Item(@"D:\one\P03.SLDPRT", "A", 1);
        var queue = Batch.Queue(new [] {a,b,c}, Owner);
        var attempted = new List<BatchItem>();
        var reports = new List<Report>();
        var errors = new List<string>();
        Action<BatchItem,Report,string> callback = (it,r,e) => { attempted.Add(it); reports.Add(r); errors.Add(e); };
        Action<string> log = _ => { };
        Batch.Run(queue, (i,publish) => {
            if (i == a) throw new InvalidOperationException("unavailable");
            publish(new Report { FilePath = i.Name, Progress = log });
            if (i == b) throw new InvalidOperationException("verification");
        }, log, callback, null);
        Check(attempted.SequenceEqual(queue), "continue after individual errors");
        Check(reports[0] == null && errors[0] == "unavailable", "error before generation");
        Check(reports[1].FilePath == b.Name && errors[1] == "verification", "retained failed verification report");
        Check(reports[2].Progress == null && errors[2] == "", "success and release progress handler");
        attempted.Clear();
        Batch.Run(queue, (i,publish) => publish(new Report()), log, callback, () => attempted.Count > 0);
        Check(attempted.SequenceEqual(new[] {a}), "stop between parts");
        attempted.Clear();
        Batch.Run(queue, (i,publish) => publish(new Report()), log, callback, () => true);
        Check(attempted.Count == 0, "cancel before first item");
        Reject(() => Batch.Run(queue, (i,publish) => { throw new BatchStop("restore failed"); },
            log, callback, null), "fatal restoration error");
        Check(attempted.SequenceEqual(new[] {a}) && errors.Last() == "restore failed", "stop and report once on fatal error");
    }

    // Managed, in-memory stand-ins implement the imported interfaces. Unsupported
    // methods throw, including opening, saving or closing a document.
    private interface AssemblyStandIn : ModelDoc2, AssemblyDoc { }
    private interface PartStandIn : ModelDoc2, PartDoc { }
    private sealed class DoubleProxy : RealProxy
    {
        private readonly Func<string,object[],object> call;
        private DoubleProxy(Type type, Func<string,object[],object> invoke) : base(type) { call = invoke; }
        public static T Create<T>(Func<string,object[],object> invoke) where T : class
        {
            return (T)new DoubleProxy(typeof(T), invoke).GetTransparentProxy();
        }
        public override IMessage Invoke(IMessage message)
        {
            var m = (IMethodCallMessage)message;
            var args = m.Args;
            try
            {
                object value;
                if (m.MethodName == "GetHashCode") value = GetHashCode();
                else if (m.MethodName == "Equals") value = Object.ReferenceEquals(GetTransparentProxy(), args[0]);
                else value = call(m.MethodName, args);
                return new ReturnMessage(value, args, args.Length, m.LogicalCallContext, m);
            }
            catch (Exception ex) { return new ReturnMessage(ex, m); }
        }
    }

    private sealed class Sample
    {
        internal readonly string File;
        internal readonly ModelDoc2 Doc;
        internal readonly Dictionary<string,string> Fields = new Dictionary<string,string>();
        internal readonly List<Sample> Children = new List<Sample>();
        internal Component2 Link;
        internal string Name, Reference = "Default", Active = "Default";
        internal bool Omit, Visible, Dirty;
        internal int Selection, Suspended;
        internal int State = (int)swComponentSuppressionState_e.swComponentFullyResolved;
        internal readonly List<string> Changes = new List<string>();
        internal Sample(string name, string file)
        {
            Name = name;
            File = @"D:\Fixtures\" + file;
            Link = DoubleProxy.Create<Component2>(Component);
            Doc = file.EndsWith(".SLDASM") ? (ModelDoc2)DoubleProxy.Create<AssemblyStandIn>(Document) :
                (ModelDoc2)DoubleProxy.Create<PartStandIn>(Document);
        }
        private object Component(string method, object[] args)
        {
            switch (method)
            {
                case "get_Name2": return Name;
                case "GetSuppression2": return State;
                case "GetChildren": return Children.Select(c => (object)c.Link).ToArray();
                case "GetPathName": return File;
                case "get_ReferencedConfiguration": return Reference;
                case "GetModelDoc2": return Doc;
                case "GetExcludeFromBOM2": return new [] { Omit };
                case "get_IsSpeedPak": case "get_IsVirtual": case "IsEnvelope": return false;
            }
            throw new InvalidOperationException("Unexpected component method " + method);
        }
        private Configuration Config(string config)
        {
            return DoubleProxy.Create<Configuration>((method, args) => {
                switch (method)
                {
                    case "get_Name": return config;
                    case "GetRootComponent3": return Link;
                    case "IsSpeedPak": case "get_NeedsRebuild": return false;
                }
                throw new InvalidOperationException("Unexpected configuration method " + method);
            });
        }
        private object Extension(string method, object[] args)
        {
            if (method == "get_ToolboxPartType") return 0;
            if (method == "get_CustomPropertyManager")
            {
                string scope = (string)args[0];
                return DoubleProxy.Create<CustomPropertyManager>((action, a) => {
                    if (action == "GetNames") return scope == "" ? Fields.Keys.ToArray() : new string[0];
                    if (action == "Get6" && (bool)a[1])
                    {
                        a[2] = a[3] = Fields[(string)a[0]];
                        a[4] = true; a[5] = false;
                        return (int)swCustomInfoGetResult_e.swCustomInfoGetResult_ResolvedValue;
                    }
                    throw new InvalidOperationException("Unexpected property action " + action);
                });
            }
            throw new InvalidOperationException("Unexpected extension method " + method);
        }
        private object Document(string method, object[] args)
        {
            switch (method)
            {
                case "GetType": return File.EndsWith(".SLDASM") ? 2 : 1;
                case "get_ConfigurationManager":
                    return DoubleProxy.Create<ConfigurationManager>((action, a) => Config(Active));
                case "GetConfigurationByName": return Config((string)args[0]);
                case "GetConfigurationNames": return new[] { "Default", "Tall" };
                case "GetPathName": return File;
                case "GetTitle": return System.IO.Path.GetFileName(File);
                case "get_Extension": return DoubleProxy.Create<ModelDocExtension>(Extension);
                case "IsOpenedViewOnly": case "IsWeldment": return false;
                case "GetActiveSketch2": case "GetBodies2": return null;
                case "IGetEditTarget2": return Doc;
                case "GetComponentByName":
                    return Children.Where(c => c.Name == (string)args[0]).Select(c => c.Link).FirstOrDefault();
                case "get_Visible": return Visible;
                case "set_Visible": Visible = (bool)args[0]; return null;
                case "GetSaveFlag": return Dirty;
                case "get_SelectionManager": return DoubleProxy.Create<SelectionMgr>((action, a) => {
                    if (action == "GetSelectedObjectCount2") return Selection;
                    if (action == "SuspendSelectionList") { Suspended = Selection; Selection = 0; return Suspended; }
                    if (action == "ResumeSelectionList2") { Selection = Suspended; Suspended = 0; return null; }
                    throw new InvalidOperationException("Unexpected selection action " + action);
                });
                case "ShowConfiguration2": Changes.Add(Active = (string)args[0]); return true;
            }
            throw new InvalidOperationException("Unexpected document method " + method);
        }
    }

    private static void Tree()
    {
        var tree = new Sample("Frame", "A01.SLDASM") { Visible = true };
        var left = new Sample("P01-1", "P01.SLDPRT");
        left.Fields["代号"] = "001";
        left.Fields["名称"] = "立柱";
        left.Fields["类别"] = "机加工件";
        var right = new Sample("P01-2", "P01.SLDPRT");
        var rail = new Sample("P02-1", "P02.SLDPRT") { Reference = "Tall" };
        var sub = new Sample("sub-1", "Sub.SLDASM");
        sub.Children.Add(new Sample("sub-1/P01-1", "P01.SLDPRT"));
        var excluded = new Sample("sub-2", "Sub.SLDASM") { Omit = true };
        excluded.Children.Add(new Sample("sub-2/P01-1", "P01.SLDPRT"));
        var standard = new Sample("sub-3", "Standard.SLDASM");
        standard.Fields["类别"] = "标准件";
        standard.Children.Add(new Sample("sub-3/P01-1", "P01.SLDPRT"));
        var suppressed = new Sample("P02-2", "P02.SLDPRT") { State = (int)swComponentSuppressionState_e.swComponentSuppressed };
        tree.Children.AddRange(new[] { left, right, rail, sub, excluded, standard, suppressed });
        var warnings = new List<string>();
        List<BatchItem> items = Batch.List(tree.Doc, warnings.Add);
        Check(warnings.Count == 0, "synthetic tree warnings: " + String.Join("|", warnings));
        Check(items.Count == 2, "nested assembly contains two eligible parts");
        var leg = items.Single(i => i.Name == "立柱");
        Check(leg.Number == "001" && leg.Quantity == 3 && leg.Category == "机加工件", "nested quantity excludes ineligible branches");
        Check(items.Single(i => i.Name == "P02").Configuration == "Tall" && rail.Changes.Count == 0, "listing never switches configuration");

        // Mock paths are unavailable on disk. Background work must never activate or edit the host.
        Check(DrawingWorker.Owns(10,20,20)&&!DrawingWorker.Owns(10,10,10)&&
            !DrawingWorker.Owns(10,20,30)&&!DrawingWorker.Owns(10,0,0),"worker identity");
        var documents = new[] { tree, right, rail };
        ModelDoc2 active = tree.Doc;
        var calls = new List<string>();
        var app = DoubleProxy.Create<SldWorks>((method,a) => {
            calls.Add(method);
            if (method == "RevisionNumber") return typeof(SldWorks).Assembly.GetName().Version.ToString();
            if (method == "GetProcessID") return System.Diagnostics.Process.GetCurrentProcess().Id;
            if (method == "get_ActiveDoc") return active;
            if (method == "GetDocuments") return documents.Select(d => (object)d.Doc).ToArray();
            if (method == "ActivateDoc3")
            {
                a[3] = 0;
                return active = documents.Single(d => d.File == (string)a[0]).Doc;
            }
            throw new InvalidOperationException("Unexpected application call " + method);
        });
        var errors = new List<string>();
        var settings = new Settings { OutputFolder = System.IO.Path.GetTempPath(), NumberField = "代号" };
        string original = Properties.DrawingNumberField;
        Action<BatchItem> run = item => Batch.Generate(app, tree.Doc, new[] { item }, settings, null,
            (i,r,e) => errors.Add(e), null);
        BatchItem beam = items.Single(i => i.Name == "P02");
        rail.Visible = true;
        run(beam);
        Check(errors.Last().Contains("已保存的零件版本") && rail.Visible && rail.Changes.Count == 0,
            "visible part configuration left alone");
        rail.Visible = false;
        rail.Dirty = true;
        run(beam);
        Check(errors.Last().Contains("已保存的零件版本") && rail.Changes.Count == 0, "dirty hidden document left alone");
        rail.Dirty = false;
        run(beam);
        Check(errors.Last().Contains("已保存的零件版本"), "controlled engine failure: " + errors.Last());
        Check(rail.Changes.Count == 0 && !rail.Visible && active == tree.Doc,
            "engine failure restores hidden source and original configuration");
        Check(settings.UseReference && Properties.DrawingNumberField == original, "options and global field restored");
        rail.Reference = "Default";
        run(beam);
        Check(errors.Last().Contains("引用配置已改变") && rail.Changes.Count == 0, "stale selection after reference change");
        left.Omit = true;
        right.Visible = true;
        right.Selection = 2;
        run(leg);
        Check(errors.Last().Contains("已保存的零件版本"), "fallback to another live occurrence: " + errors.Last());
        Check(right.Visible && right.Selection == 2 && right.Suspended == 0 && active == tree.Doc,
            "existing window, selection and active assembly restored");
        right.Omit = true;
        sub.Omit = true;
        run(leg);
        Check(errors.Last().Contains("压缩、排除或移除"), "recheck exclusion on all instance paths");
        Check(!calls.Any(method => method.StartsWith("Activate") || method.StartsWith("Open") || method.StartsWith("Close") || method.StartsWith("Save")),
            "no file operation on user models");
    }

    private static void DrawingSafety()
    {
        const string expected = @"D:\Drawings\P01.SLDDRW";
        string path = expected;
        int stamp = 12, reads = 0;
        bool dirty = false;
        var drawing = DoubleProxy.Create<ModelDoc2>((method,a) => {
            if (method == "GetType") return 3;
            if (method == "GetPathName") return path;
            if (method == "GetUpdateStamp") { ++reads; return stamp; }
            if (method == "GetSaveFlag") return dirty;
            throw new InvalidOperationException("Unexpected drawing call " + method);
        });
        var app = DoubleProxy.Create<SldWorks>((method,a) => {
            if (method == "get_ActiveDoc") return drawing;
            throw new InvalidOperationException("Unexpected application call " + method);
        });
        var guard = new Batch.Monitor { App = app, ExpectedPath = expected,
            Existing = new HashSet<ModelDoc2> { drawing }, Log = message => {} };
        guard.Say("existing drawing");
        Check(reads == 0 && guard.Last == null, "do not sample original drawings");
        guard.Existing.Clear();
        path = @"D:\Other\P01.SLDDRW";
        guard.Say("another folder");
        Check(reads == 0 && guard.Last == null, "do not sample same filename elsewhere");
        path = expected;
        guard.Say("verified");
        Check(reads == 2 && guard.Last == drawing && !guard.Interrupted, "only sample expected new drawing");
        guard.Log = message => dirty = true;
        guard.Say("operator edits text");
        Check(guard.Interrupted, "save flag transition despite unchanged geometry stamp");
        guard.Interrupted = false;
        guard.Log = message => ++stamp;
        guard.Say("operator changes geometry");
        Check(guard.Interrupted, "update stamp transition prevents auto-close");
    }

    public static void Main()
    {
        try
        {
            Eligibility();
            Metadata();
            Selection();
            State();
            Execution();
            Tree();
            DrawingSafety();
            Console.WriteLine("Batch checks passed: " + checks);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("Batch check " + (checks + 1) + ": " + ex.GetType().Name + " " + ex.Message);
            System.Environment.ExitCode = 1;
        }
    }
}
