using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;
using Path = System.IO.Path;

namespace SwDesk
{
    // The picker holds strings and occurrence paths only. It must not keep document or
    // component COM objects alive across rebuilds, configuration changes or user edits.
    public sealed class BatchItem
    {
        public string Path { get; internal set; }
        public string Name { get; internal set; }
        public string FileName { get { return System.IO.Path.GetFileName(Path); } }
        public string PropertyName { get; internal set; }
        public string Number { get; internal set; }
        public string Category { get; internal set; }
        public string Configuration { get; internal set; }
        public int Quantity { get { return Sources.Count; } }
        public string Key { get { return ExcelBom.Key(Path, Configuration); } }
        internal string AssemblyKey;
        internal readonly List<BatchLink[]> Sources = new List<BatchLink[]>();
        internal BatchItem() { }
        public override string ToString() { return Name + " [" + Configuration + "] × " + Quantity; }
    }

    internal sealed class BatchLink
    {
        internal string Name, Path, Configuration;
        internal string Key { get { return ExcelBom.Key(Path, Configuration); } }
    }

    internal sealed class BatchStop : InvalidOperationException
    {
        internal BatchStop(string reason, Exception cause = null) : base(reason, cause) { }
    }

    public static class Batch
    {
        private static readonly StringComparer Same = StringComparer.OrdinalIgnoreCase;
        private static readonly string[] KindFields = { "零件类别", "零件分类", "类别", "分类", "加工类型",
            "零件类型", "加工方式", "Category", "Part Type" };

        internal static string Absolute(string path)
        {
            if (String.IsNullOrWhiteSpace(path) ||
                !(path.StartsWith(@"\\", StringComparison.Ordinal) || (path.Length >= 3 && Char.IsLetter(path[0])
                && path[1] == ':' && (path[2] == '\\' || path[2] == '/'))))
                throw new InvalidOperationException("SW 未提供完整的已保存模型路径。");
            return Path.GetFullPath(path);
        }

        private static Configuration Root(ModelDoc2 assembly, out string key)
        {
            Sw.Require(assembly != null && assembly.GetType() == (int)swDocumentTypes_e.swDocASSEMBLY,
                "批量出图需要已打开的装配体。");
            Sw.Require(!assembly.IsOpenedViewOnly() && assembly.GetActiveSketch2() == null &&
                ((AssemblyDoc)assembly).IGetEditTarget2() == assembly, "请退出装配体内的编辑命令，并打开完整装配体。");
            Configuration conf = assembly.ConfigurationManager.ActiveConfiguration;
            Sw.Require(conf != null && !conf.IsSpeedPak() && !String.IsNullOrWhiteSpace(conf.Name),
                "请先在 SW 中选择完整的装配体配置。");
            string parent = assembly.GetPathName();
            key = ExcelBom.Key(String.IsNullOrWhiteSpace(parent) ? "@" + assembly.GetTitle() : Absolute(parent), conf.Name);
            return conf;
        }

        private static void CheckRoot(ModelDoc2 assembly, string expected)
        {
            try
            {
                string key;
                Root(assembly, out key);
                Sw.Require(Same.Equals(key, expected), "装配体或活动配置已改变。");
            }
            catch (Exception ex) { throw new BatchStop("装配体状态已变，已停止批量出图。请重新读取清单。" + ex.Message, ex); }
        }

        internal static bool Eligible(int state, bool envelope, bool excluded, bool virtualPart, bool speedPak)
        {
            if (state == (int)swComponentSuppressionState_e.swComponentSuppressed || envelope || excluded) return false;
            Sw.Require(Properties.Resolved(state), "轻量、未解析或内部标识不符，请在 SW 中检查组件。");
            Sw.Require(!speedPak && !virtualPart, "暂不处理 SpeedPak 或虚拟组件。");
            return true;
        }

        // Check every ancestor as well as the leaf. A part inside an excluded
        // subassembly must not re-enter the queue through a flat component list.
        private static BatchLink Inspect(Component2 component, out ModelDoc2 model)
        {
            model = null;
            int state = component.GetSuppression2();
            if (state == (int)swComponentSuppressionState_e.swComponentSuppressed || component.IsEnvelope()) return null;
            Array values = component.GetExcludeFromBOM2((int)swInConfigurationOpts_e.swThisConfiguration, null) as Array;
            Sw.Require(values != null && values.Length == 1, "无法核实 BOM 排除状态。");
            bool excluded = Convert.ToBoolean(values.GetValue(values.GetLowerBound(0)), CultureInfo.InvariantCulture);
            if (!Eligible(state, false, excluded, component.IsVirtual, component.IsSpeedPak)) return null;
            BatchLink link = new BatchLink { Name = component.Name2, Path = Absolute(component.GetPathName()),
                Configuration = component.ReferencedConfiguration };
            Sw.Require(!String.IsNullOrWhiteSpace(link.Name) && !String.IsNullOrWhiteSpace(link.Configuration),
                "组件实例名或引用配置为空。");
            model = component.GetModelDoc2() as ModelDoc2;
            Sw.Require(model != null && !model.IsOpenedViewOnly() && Same.Equals(link.Path, Absolute(model.GetPathName())),
                "SW 未加载完整的引用文档，或引用路径不符。");
            bool sub = model.GetType() == (int)swDocumentTypes_e.swDocASSEMBLY;
            Sw.Require((sub || model.GetType() == (int)swDocumentTypes_e.swDocPART) &&
                Same.Equals(Path.GetExtension(link.Path), sub ? ".SLDASM" : ".SLDPRT"), "组件不是原生已保存零件或装配体。");
            Configuration target = model.GetConfigurationByName(link.Configuration) as Configuration;
            Sw.Require(target != null && !target.IsSpeedPak() && Same.Equals(target.Name, link.Configuration),
                "引用配置不存在或被简化。");
            return link;
        }

        internal static string CachedText(string raw, string value, bool resolved)
        {
            string text = (resolved ? value : raw) ?? "";
            text = text.Trim();
            // A link printed literally is neither a part number nor a classification.
            if (text.StartsWith("$PRP", StringComparison.OrdinalIgnoreCase) ||
                text.StartsWith("\"SW-", StringComparison.OrdinalIgnoreCase) ||
                (!resolved && text.StartsWith("=", StringComparison.Ordinal))) return "";
            return text;
        }

        // Get6(true) does not activate inactive configurations while populating the picker.
        private static Func<string, string, string> Cached(ModelDoc2 model, string conf)
        {
            var managers = new Dictionary<string, CustomPropertyManager>();
            var names = new Dictionary<string, HashSet<string>>();
            foreach (string scope in new[] { conf, "" })
            {
                var mgr = model.Extension.get_CustomPropertyManager(scope);
                Sw.Require(mgr != null, "无法读取自定义属性。");
                managers.Add(scope, mgr);
                names.Add(scope, new HashSet<string>(Sw.Items(mgr.GetNames()).OfType<string>(), Same));
            }
            return (scope, field) => {
                if (!names[scope].Contains(field)) return null;
                string raw, value;
                bool resolved, linked;
                int rc = managers[scope].Get6(field, true, out raw, out value, out resolved, out linked);
                if (rc == (int)swCustomInfoGetResult_e.swCustomInfoGetResult_NotPresent) return null;
                return CachedText(raw, value, resolved);
            };
        }

        internal static BatchItem Describe(BatchLink link, string root, Func<string,string,string> get,
            bool assembly, bool toolbox, bool sheet, bool weldment, string numberField)
        {
            string conf = link.Configuration;
            string file = Properties.DisplayName(link.Path, link.Name);
            string attribute = Properties.Lookup(get, conf, Properties.NameFields);
            string name = attribute;
            if (name.Length == 0) name = file;
            string hint = Properties.Lookup(get, conf, KindFields);
            string category = Properties.Classify(hint, name, assembly, toolbox, sheet, weldment, false);
            if (category == "待分类" && name != file)
                category = Properties.Classify(hint, file, assembly, toolbox, sheet, weldment, false);
            if (toolbox || category == "标准件" || (!assembly && weldment)) return null;
            return new BatchItem { Path = link.Path, Configuration = conf, AssemblyKey = root, Name = name,PropertyName=attribute,
                Number = Properties.Lookup(get, conf, Properties.NumberNames(numberField)), Category = category };
        }

        private static BatchItem Describe(ModelDoc2 doc, BatchLink link, string parent)
        {
            bool sub = doc.GetType() == (int)swDocumentTypes_e.swDocASSEMBLY;
            bool current = Same.Equals(Sw.Config(doc), link.Configuration);
            bool toolbox = !sub && doc.Extension.ToolboxPartType > (int)swToolBoxPartType_e.swNotAToolboxPart;
            bool weld = !sub && current && ((PartDoc)doc).IsWeldment();
            bool sheet = !sub && current && !toolbox && !weld &&
                Sw.Items(((PartDoc)doc).GetBodies2((int)swBodyType_e.swSolidBody, false)).OfType<Body2>().Any(b => b.IsSheetMetal());
            return Describe(link, parent, Cached(doc, link.Configuration), sub, toolbox, sheet, weld, Properties.DrawingNumberField);
        }

        private static void Walk(Component2 parent, string root, BatchLink[] prefix,
            Dictionary<string,BatchItem> cache, Action<string> warn,HashSet<string> requested)
        {
            foreach (Component2 component in Sw.Items(parent.GetChildren()).OfType<Component2>())
            {
                string name = "组件";
                try
                {
                    name = component.Name2;
                    if(requested!=null){
                        string file=component.GetPathName();
                        if(Same.Equals(Path.GetExtension(file),".SLDPRT")&&
                           !requested.Contains(ExcelBom.Key(Absolute(file),component.ReferencedConfiguration)))continue;
                    }
                    ModelDoc2 model;
                    var link = Inspect(component, out model);
                    if (link == null) continue;
                    BatchItem item;
                    if (!cache.TryGetValue(link.Key, out item))
                    {
                        item = Describe(model, link, root);
                        cache.Add(link.Key, item);
                    }
                    if (item == null) continue;
                    var chain = prefix.Concat(new[] { link }).ToArray();
                    if (model.GetType() == (int)swDocumentTypes_e.swDocASSEMBLY)
                    {
                        Sw.Require(!prefix.Any(n => Same.Equals(n.Key, link.Key)), "检测到循环装配引用。");
                        Walk(component, root, chain, cache, warn,requested);
                    }
                    else item.Sources.Add(chain);
                }
                catch (Exception ex) { warn(name + " 已跳过，" + ex.Message); }
            }
        }

        internal static bool AddSelection(HashSet<string> keys,string path,string config)
        {
            if(string.IsNullOrWhiteSpace(path)||string.IsNullOrWhiteSpace(config)||
                !Same.Equals(Path.GetExtension(path),".sldprt"))return false;
            return keys.Add(ExcelBom.Key(Absolute(path),config));
        }

        internal static Component2 SelectionOwner(SelectionMgr mgr,int i)
        {
            return mgr.GetSelectedObject6(i,-1) as Component2 ??
                   mgr.GetSelectedObjectsComponent4(i,-1) as Component2;
        }
        internal static HashSet<string> SelectedParts(ModelDoc2 assembly)
        {
            var keys=new HashSet<string>(Same);
            var mgr=assembly.SelectionManager as SelectionMgr;
            if(mgr==null)return keys;
            int count=mgr.GetSelectedObjectCount2(-1);
            for(int i=1;i<=count;i++){
                try{
                    var component=SelectionOwner(mgr,i);
                    if(component!=null&&!component.IsVirtual)
                        AddSelection(keys,component.GetPathName(),component.ReferencedConfiguration);
                }catch(COMException){}catch(InvalidOperationException){}catch(ArgumentException){}
            }
            return keys;
        }

        public static List<BatchItem> List(ModelDoc2 assembly, Action<string> warn)
        {
            return ListCore(assembly,warn,null);
        }
        internal static List<BatchItem> ListSelected(ModelDoc2 assembly,IEnumerable<string> keys)
        {
            return ListCore(assembly,null,new HashSet<string>(keys,Same));
        }
        static List<BatchItem> ListCore(ModelDoc2 assembly, Action<string> warn,HashSet<string> requested)
        {
            string key;
            Component2 root = Root(assembly, out key).GetRootComponent3(false);
            Sw.Require(root != null, "无法读取当前装配体结构。");
            var cache = new Dictionary<string,BatchItem>(Same);
            Walk(root, key, new BatchLink[0], cache, warn ?? Properties.NoMessage,requested);
            CheckRoot(assembly, key);
            return cache.Values.Where(i => i != null && i.Quantity > 0)
                .OrderBy(i => Array.IndexOf(Properties.Categories, i.Category)).ThenBy(i => i.Number, Same)
                .ThenBy(i => i.Name, Same).ThenBy(i => i.Path, Same).ThenBy(i => i.Configuration, Same).ToList();
        }

        // Try the selected occurrence again in the live tree. No stale COM pointers
        // and no fallback that opens a path from the UI or an external file list.
        private static ModelDoc2 Resolve(ModelDoc2 assembly, BatchItem item)
        {
            string reason = "组件已被压缩、排除或移除。";
            foreach (var chain in item.Sources)
            {
                try
                {
                    Component2 c = null;
                    ModelDoc2 model = null;
                    foreach (BatchLink saved in chain)
                    {
                        c = c == null ? ((AssemblyDoc)assembly).GetComponentByName(saved.Name) :
                            Sw.Items(c.GetChildren()).OfType<Component2>().FirstOrDefault(p => Same.Equals(p.Name2, saved.Name));
                        if (c == null) { model = null; break; }
                        BatchLink live = Inspect(c, out model);
                        if (live == null) break;
                        Sw.Require(Same.Equals(live.Key, saved.Key) && Same.Equals(live.Name, saved.Name),
                            "装配体引用或引用配置已改变。");
                        if (Describe(model, live, item.AssemblyKey) == null) { model = null; break; }
                    }
                    if (model != null && model.GetType() == (int)swDocumentTypes_e.swDocPART &&
                        Same.Equals(chain.Last().Key, item.Key)) return model;
                }
                catch (Exception ex) { reason = ex.Message; }
            }
            throw new InvalidOperationException(reason + " 请重新读取装配体。");
        }

        internal static void CheckSwitch(string current, string wanted, bool visible, bool dirty, bool editing,
            int selections, bool rebuild)
        {
            Sw.Require(!String.IsNullOrWhiteSpace(current) && !String.IsNullOrWhiteSpace(wanted), "无法核实零件配置。");
            Sw.Require(!editing, "零件正在编辑草图。");
            if (Same.Equals(current, wanted)) return;
            Sw.Require(!visible && !dirty && selections == 0 && !rebuild,
                "引用配置与当前配置不同。已显示、待保存、待重建或有选择的文档不会被自动切换，请在 SW 中核对。");
        }

        internal static List<BatchItem> Queue(IEnumerable<BatchItem> selected, string root)
        {
            if (selected == null) throw new ArgumentNullException("selected");
            var seen = new HashSet<string>(Same);
            var queue = new List<BatchItem>();
            foreach (BatchItem item in selected)
            {
                Sw.Require(item != null && item.Quantity > 0 && Same.Equals(item.AssemblyKey, root) &&
                    Same.Equals(item.Path, Absolute(item.Path)) && Same.Equals(Path.GetExtension(item.Path), ".sldprt")
                    && !String.IsNullOrWhiteSpace(item.Configuration) && item.Category != "标准件",
                    "所选零件不属于当前装配体配置，请重新读取清单。");
                if (seen.Add(item.Key)) queue.Add(item);
            }
            Sw.Require(queue.Count != 0, "请至少选择一个零件。");
            return queue;
        }

        // An add-in's progress callback may pump the Windows message loop. A new
        // drawing touched by the operator must remain open, even after verification.
        internal sealed class Monitor
        {
            internal SldWorks App;
            internal HashSet<ModelDoc2> Existing;
            internal Action<string> Log;
            internal string ExpectedPath;
            internal ModelDoc2 Last;
            internal int Stamp;
            internal bool Interrupted, SaveFlag;

            internal void Say(string message)
            {
                try
                {
                    var current = App.ActiveDoc as ModelDoc2;
                    if (current != null && !Existing.Contains(current) && current.GetType() == 3 &&
                        Same.Equals(current.GetPathName(), ExpectedPath))
                    {
                        int stamp = current.GetUpdateStamp();
                        bool dirty = current.GetSaveFlag();
                        if (current == Last && (stamp != Stamp || dirty != SaveFlag)) Interrupted = true;
                        Last = current; Stamp = stamp; SaveFlag = dirty;
                    }
                    else Last = null;
                }
                catch (COMException) { Interrupted = true; Last = null; }
                Log(message);
                try
                {
                    if (Last != null && (App.ActiveDoc != Last || Last.GetUpdateStamp() != Stamp ||
                        Last.GetSaveFlag() != SaveFlag)) Interrupted = true;
                }
                catch (COMException) { Interrupted = true; }
            }
        }

        internal static bool CanClose(bool active, bool changed, bool dirty, bool verified, bool observed)
        {
            // SW 2022 often sets the save flag during ForceRebuild3 immediately after
            // reopening. A matching update stamp on the freshly audited drawing
            // distinguishes this from an edit made during a callback.
            return active && !changed && (!dirty || (verified && observed));
        }

        private static void CheckDrawing(SldWorks app, BatchItem item, Report r, Monitor monitor, bool verified)
        {
            ModelDoc2 drawing = r.Drawing;
            Sw.Require(drawing != null && drawing.GetType() == (int)swDocumentTypes_e.swDocDRAWING &&
                !monitor.Existing.Contains(drawing) && Same.Equals(Path.GetExtension(r.FilePath), ".SLDDRW") &&
                Same.Equals(Absolute(drawing.GetPathName()), monitor.ExpectedPath) &&
                Same.Equals(Absolute(r.FilePath), monitor.ExpectedPath) && File.Exists(r.FilePath) &&
                Same.Equals(Absolute(r.Reference), item.Path) && Same.Equals(r.Configuration, item.Configuration),
                "保存后未能确认新图纸及其引用，已保留文档供检查。");
            var views = Sw.Views(drawing);
            Sw.Require(views.Length > 0 && views.All(v => Same.Equals(Absolute(Sw.ModelPath(v)), item.Path) &&
                Same.Equals(Sw.ModelConfig(v), item.Configuration) && !v.IsFlatPatternView()),
                "视图引用、配置或成形状态不符，图纸保留在 SW 中供检查。");
            // Only the new, verified document belongs to this invocation. Retain any
            // subsequently edited or inactive document instead of discarding changes.
            bool dirty = drawing.GetSaveFlag();
            bool observed = monitor.Last == drawing && monitor.Stamp == drawing.GetUpdateStamp() && monitor.SaveFlag == dirty;
            bool changed = monitor.Interrupted || (monitor.Last == drawing && !observed);
            if (!CanClose(app.ActiveDoc == drawing, changed, dirty, verified, observed))
            {
                r.Warn("新图纸状态已变化，保留在 SW 中供检查。");
                return;
            }
            // Drawings are often titled "P01 - 图纸1" even when the file is P01.SLDDRW.
            // Closing by the base file name can leave the drawing open.
            string title = drawing.GetTitle();
            if (String.IsNullOrWhiteSpace(title)) throw new BatchStop("未取得新图窗口标题，已暂停批量任务。");
            app.CloseDoc(title);
            if (!Sw.Items(app.GetDocuments()).OfType<ModelDoc2>().Any(d =>
                d.GetType() == (int)swDocumentTypes_e.swDocDRAWING && Same.Equals(d.GetPathName(),r.FilePath))) r.Drawing = null;
            else r.Warn("新图仍在 SW 中打开，已暂停批量任务。");
        }

        private static void GenerateOne(SldWorks host, DrawingWorker session, ModelDoc2 assembly, ModelDoc2 previous, BatchItem item,
            Settings options, Action<string> log, Action<Report> generated)
        {
            CheckRoot(assembly,item.AssemblyKey);
            var original=Resolve(assembly,item);
            string originalConfig=Sw.Config(original);
            bool visible=original.Visible,dirty=original.GetSaveFlag();
            if(original.GetActiveSketch2()!=null)throw new InvalidOperationException("该零件正在编辑草图。");
            if(!File.Exists(item.Path))throw new InvalidOperationException("找不到已保存的零件版本。");
            string version=ReviewFiles.Stamp(item.Path);
            if(dirty)log(item.FileName+" · 按磁盘已保存版本出图，保留未保存编辑。");
            if(host.ActiveDoc!=previous)throw new BatchStop("前台已切换，批量任务已停止。");
            string stem=Path.GetFileNameWithoutExtension(item.Path);
            if(Sw.Items(original.GetConfigurationNames()).Length>1)stem+="_"+item.Configuration;
            string folder=String.IsNullOrWhiteSpace(options.OutputFolder)?Path.GetDirectoryName(item.Path):options.OutputFolder;
            string expected=Path.GetFullPath(Sw.NextFile(folder,stem,".SLDDRW"));
            Sw.Require(!Sw.Items(host.GetDocuments()).OfType<ModelDoc2>().Any(x=>x.GetType()==3&&
                Same.Equals(Path.GetFileName(x.GetPathName()),Path.GetFileName(expected))),"前台已打开同名工程图。");
            try{
                var report=session.Print(new DrawingWorker.Work{Source=item.Path,Config=item.Configuration,Options=options,
                    Output=expected,Stamp=version,Dirty=dirty});
                Sw.Require(version==ReviewFiles.Stamp(item.Path),"原件版本变化，工程图需重出。");
                generated(report);
            }finally{
                if(host.ActiveDoc!=previous||original.Visible!=visible||original.GetSaveFlag()!=dirty||
                   !Same.Equals(Sw.Config(original),originalConfig)||!Same.Equals(item.Path,original.GetPathName()))
                    throw new BatchStop("前台窗口或零件状态已变化，已暂停。未保存原件。");
            }
            CheckRoot(assembly,item.AssemblyKey);
        }
        internal static DrawingWorker.Answer PrintOne(SldWorks app,DrawingWorker.Work request,Action<string> log){
            var item=new BatchItem{Path=request.Source,Configuration=request.Config};
            Sw.Require(Same.Equals(Path.GetExtension(item.Path),".SLDPRT")&&request.Stamp==ReviewFiles.Stamp(item.Path)&&
                !File.Exists(request.Output),"所选零件已经变化或输出文件已存在。");
            int e=0,w=0;
            var part=app.OpenDoc6(item.Path,1,3,item.Configuration,ref e,ref w);
            Sw.Require(part!=null&&e==0&&part.IsOpenedReadOnly()&&Same.Equals(part.GetPathName(),item.Path),"后台只读打开失败，代码 "+e);
            if(!Same.Equals(Sw.Config(part),item.Configuration))Sw.Require(part.ShowConfiguration2(item.Configuration),"引用配置不可用。");
            Sw.Require(Same.Equals(Sw.Config(part),item.Configuration)&&!((PartDoc)part).IsWeldment(),"配置或零件类型不符。");
            var monitor=new Monitor{App=app,Existing=new HashSet<ModelDoc2>(Sw.Items(app.GetDocuments()).OfType<ModelDoc2>()),
                ExpectedPath=request.Output,Log=log};
            var report=Engine.Generate(app,part,request.Options,monitor.Say);
            CheckDrawing(app,item,report,monitor,true);
            Sw.Require(report.Drawing==null&&ReviewFiles.Stamp(item.Path)==request.Stamp,"未完成工程图重开与关闭验证。");
            if(request.Dirty){report.Warn("本图基于已保存的零件版本，不包含前台尚未保存的修改。");ReviewFiles.Remember(report);}
            return new DrawingWorker.Answer{Source=report.Reference,Config=report.Configuration,File=report.FilePath,Views=report.Views,Dimensions=report.VisibleDimensions};
        }

        internal static void Run(List<BatchItem> queue, Action<BatchItem,Action<Report>> generate,
            Action<string> log, Action<BatchItem,Report,string> result, Func<bool> stop)
        {
            for (int i = 0; i < queue.Count; ++i)
            {
                if (stop != null && stop()) { log("已停止批量出图，未处理 " + (queue.Count-i) + " 项。"); break; }
                BatchItem item = queue[i];
                log("批量出图 " + (i+1) + "/" + queue.Count + "  " + item);
                Report report = null;
                string error = "";
                try { generate(item, r => report = r); }
                catch (Exception ex)
                {
                    error = ex.Message;
                    log(item.Name + " [" + item.Configuration + "] 出图失败，" + error);
                    if (ex is BatchStop) throw;
                }
                finally
                {
                    if (report != null) report.Progress = null;
                    if (result != null) result(item, report, error);
                }
            }
        }

        public static void Generate(SldWorks app, ModelDoc2 assembly, IEnumerable<BatchItem> selected,
            Settings options, Action<string> log, Action<BatchItem,Report,string> result, Func<bool> stop)
        {
            if (app == null) throw new ArgumentNullException("app");
            if (options == null) throw new ArgumentNullException("options");
            string root;
            Root(assembly, out root);
            var queue = Queue(selected, root);
            var previous = app.ActiveDoc as ModelDoc2;
            Sw.Require(previous != null && previous.GetActiveSketch2() == null &&
                (previous.GetType() != 2 || ((AssemblyDoc)previous).IGetEditTarget2() == previous),
                "请先结束当前 SW 编辑命令。");
            var settings = options.Clone();
            settings.UseReference = false;
            settings.VerifyOpen=true;
            if (!String.IsNullOrWhiteSpace(settings.OutputFolder))
                settings.OutputFolder = Path.GetFullPath(settings.OutputFolder);
            log = log ?? Properties.NoMessage;
            string field = Properties.DrawingNumberField;
            try
            {
                Properties.DrawingNumberField = settings.NumberField;
                int hostPid=app.GetProcessID();
                using(var session=new DrawingWorker(app,log))
                Run(queue, (item, save) => {
                    try { GenerateOne(app, session, assembly, previous, item, settings, log, save); }
                    finally { Capacity.CollectBatchWrappers(hostPid); }
                }, log, result, () => {
                    if (stop != null && stop()) return true;
                    string reason = Capacity.Reason();
                    if (reason == null) return false;
                    log(reason);
                    return true;
                });
            }
            finally { Properties.DrawingNumberField = field; }
        }
    }
}
