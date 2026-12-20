using System;
using System.IO;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;
using View = SolidWorks.Interop.sldworks.View;
using Path = System.IO.Path;

namespace SwDesk
{
    public sealed class Settings
    {
        public string Template="", OutputFolder="", AssemblyTable="", WeldTable="", NumberField="图号";
        public string ManualChecks="";
        public string MainDirection="自动", DefaultSheet="自动", RuleTitle="国标 · 成形图";
        public int HoleTableThreshold=20;
        public bool ShowIso=true, IncludeTable=true, DimensionDetails=true, VerifyOpen=true;
        public bool UseReference=true;
        public double TitleWidth=180, TitleHeight=58, DimGap=8;
        public Settings Clone(){return (Settings) MemberwiseClone();}
    }

    public sealed class Finding
    {
        public string Message, ViewName, AnnotationName;
        internal bool Advisory;
        public override string ToString(){return Message;}
    }

    public sealed class Report
    {
        public ModelDoc2 Drawing;
        internal Dictionary<string,Witness> Snapshot;
        internal PartFeatures Features;
        public string FilePath="", Reference="", Configuration="";
        public PartInfo Info;
        public List<Finding> Issues=new List<Finding>();
        public List<string> Log=new List<string>();
        public int Dimensions, VisibleDimensions, SlotNotes, Views, Tables, Balloons, Holes, Slots, Notches;
        public int VerifiedOpenings=-1;
        internal int AngleCount,DiameterCount,ReferenceCount,GaugeCount;
        internal bool IsAssembly;
        internal int VerifiedEnvelope=-1,ExpectedEnvelope;
        internal int BendCount=-1,NonSquare,VerifiedBends=-1,ExpectedBends=-1,BomRows=-1,NumberedRows=-1;
        internal void CountBends(int total,int oblique,int verified,int expected){
            BendCount=total;NonSquare=oblique;VerifiedBends=verified;ExpectedBends=expected;
        }
        internal void CountRows(int total,int numbered){BomRows=total;NumberedRows=numbered;}
        public Action<string> Progress;
        public void Say(string text){Log.Add(text);if(Progress!=null)Progress(text);}
        public void Warn(string text){Flag(text,"","");}
        public void Flag(string text,string view,string name){
            if(Issues.Exists(x=>x.Message==text && x.ViewName==view && x.AnnotationName==name))return;
            Issues.Add(new Finding{Message=text,ViewName=view??"",AnnotationName=name??""});Say("待核  "+text);
        }
    }

    public static class Sw
    {
        public static object[] Items(object a) { return a is Array ? ((Array)a).Cast<object>().ToArray() : new object[0]; }
        public static double[] Nums(object a){return a as double[] ?? Items(a).Select(Convert.ToDouble).ToArray();}
        public static string F(double n){return n.ToString("0.###",CultureInfo.InvariantCulture);}
        public static string Config(ModelDoc2 m){return m.ConfigurationManager.ActiveConfiguration.Name;}
        public static bool Eq(string a,string b){return string.Equals(a,b,StringComparison.OrdinalIgnoreCase);}
        public static View[] Views(ModelDoc2 draw) {
            Sheet sheet=(Sheet)((DrawingDoc)draw).GetCurrentSheet();
            return Items(sheet.GetViews()).OfType<View>().Where(v=>v.Type!=1).ToArray();
        }
        public static View Parent(View v) {
            for(int n=0;n<16;n++){View p=v.GetBaseView() as View; if(p==null||p.Type==1||p.Name==v.Name)return v;v=p;}return v;
        }
        public static string ModelPath(View v) {
            var doc=v.ReferencedDocument??Parent(v).ReferencedDocument;
            return doc==null ? Parent(v).GetReferencedModelName()??"" : doc.GetPathName();
        }
        public static string ModelConfig(View v){
            string c=v.ReferencedConfiguration;
            return string.IsNullOrEmpty(c)?Parent(v).ReferencedConfiguration:c;
        }
        public static void Require(bool ok,string message){if(!ok)throw new InvalidOperationException(message);}
        public static string SafeName(string s) {
            return new string(s.Select(c=>Array.IndexOf(Path.GetInvalidFileNameChars(),c)>=0?'_':c).ToArray()).Trim().TrimEnd('.');
        }
        public static string NextFile(string folder,string stem,string ext) {
            Require(Directory.Exists(folder),"所选保存目录不存在或无访问权限。");
            string plain=Path.Combine(folder,SafeName(stem));
            string path=plain+ext;
            for(int i=2;File.Exists(path)||Directory.Exists(path);i++)path=plain+"_"+i+ext;
            return path;
        }
        public static string[] Folders(SldWorks sw,swUserPreferenceStringValue_e key) {
            return (sw.GetUserPreferenceStringValue((int)key)??"").Split(new char[]{';','\r','\n'},StringSplitOptions.RemoveEmptyEntries).Select(x=>x.Trim().Trim('"')).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        }
        public static string[] Templates(SldWorks sw) {
            var items=new List<string>();
            string def=sw.GetUserPreferenceStringValue((int)swUserPreferenceStringValue_e.swDefaultTemplateDrawing);
            if(File.Exists(def))items.Add(def);
            var standard=Path.Combine(System.Environment.GetFolderPath(System.Environment.SpecialFolder.CommonApplicationData),
                "SOLIDWORKS","SOLIDWORKS "+Compatibility.Year(sw.RevisionNumber()),"templates");
            var paths=Folders(sw,swUserPreferenceStringValue_e.swFileLocationsDocumentTemplates)
                .Concat(new[]{standard}).Distinct(StringComparer.OrdinalIgnoreCase);
            foreach(string dir in paths)try{
                if(!Directory.Exists(dir))continue;
                items.AddRange(Directory.GetFiles(dir,"*.drwdot"));
                foreach(string child in Directory.GetDirectories(dir))try{items.AddRange(Directory.GetFiles(child,"*.drwdot"));}catch(UnauthorizedAccessException){}catch(IOException){}
            }catch(IOException){}catch(UnauthorizedAccessException){}
            return items.Where(x=>!Path.GetFileName(x).StartsWith("~")).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        }
        internal static string Template(SldWorks sw,Settings o,bool frame,double span) {
            if(!string.IsNullOrWhiteSpace(o.Template)){
                Require(Eq(Path.GetExtension(o.Template),".drwdot")&&File.Exists(o.Template),"指定的工程图模板不可用。请重新选择 .drwdot。");return o.Template;
            }
            var all=Templates(sw);Require(all.Length>0,"未找到 SW 工程图模板。请指定 .drwdot 文件。");
            string preferred=o.DefaultSheet!="自动"?o.DefaultSheet:(frame?(span<.32?"A3":"A2"):span<=.060?"A4":span>1.25?"A2":"A3");
            string match=all.FirstOrDefault(x=>Eq(Path.GetFileNameWithoutExtension(x),"gb_"+preferred))??all.FirstOrDefault(x=>Path.GetFileNameWithoutExtension(x).IndexOf(preferred,StringComparison.OrdinalIgnoreCase)>=0);
            if(match==null&&o.DefaultSheet!="自动")throw new InvalidOperationException("未找到指定图幅模板 "+preferred);
            return match??all[0];
        }
        public static bool Save(ModelDoc2 doc,string path,Report r) {
            Require(!File.Exists(path),"同名文件已存在，已停止保存。");
            int err=0,warn=0;
            bool ok=doc.Extension.SaveAs(path,0,(int)swSaveAsOptions_e.swSaveAsOptions_Silent,null,ref err,ref warn);
            Require(ok&&err==0&&File.Exists(path),"SW 保存失败，错误码 "+err+"。请检查受控目录与写入权限。");
            if(warn!=0)r.Warn("SW 保存警告 "+warn+"，请核查文档及引用。");return ok;
        }
        public static void Activate(SldWorks sw,ModelDoc2 doc) {
            if(sw.ActiveDoc==doc)return;
            int err=0;
            var name=doc.GetPathName();
            if(sw.ActivateDoc3(string.IsNullOrEmpty(name)?doc.GetTitle():name,false,0,ref err)==null)
                sw.ActivateDoc3(doc.GetTitle(),false,0,ref err);
            Require(sw.ActiveDoc==doc,"无法激活指定文档，请关闭编辑命令后重试。");
        }
    }

    internal sealed class SwSession : IDisposable
    {
        readonly SldWorks sw; readonly bool prompted, scale, inProgress;
        public SwSession(SldWorks app) {
            sw=app;
            prompted=sw.GetUserPreferenceToggle((int)swUserPreferenceToggle_e.swInputDimValOnCreate);
            scale=sw.GetUserPreferenceToggle((int)swUserPreferenceToggle_e.swAutomaticScaling3ViewDrawings);
            inProgress=sw.CommandInProgress;
            try{
                sw.CommandInProgress=true;
                if(prompted)sw.SetUserPreferenceToggle((int)swUserPreferenceToggle_e.swInputDimValOnCreate,false);
                if(scale)sw.SetUserPreferenceToggle((int)swUserPreferenceToggle_e.swAutomaticScaling3ViewDrawings,false);
            }catch{Dispose();throw;}
        }
        public void Dispose(){
            try{if(prompted)sw.SetUserPreferenceToggle((int)swUserPreferenceToggle_e.swInputDimValOnCreate,true);}
            finally {try{if(scale)sw.SetUserPreferenceToggle((int)swUserPreferenceToggle_e.swAutomaticScaling3ViewDrawings,true);}
            finally{sw.CommandInProgress=inProgress;}}
        }
    }

    public static class Engine
    {
        // SW can release and reload an otherwise identical source document
        // when the last drawing referring to it is closed. Never retain an
        // invalid RCW or silently substitute a same-named part in another folder.
        internal static bool SameSource(string path,string config,int type,string expected,string active,bool assembly) {
            return !String.IsNullOrWhiteSpace(expected)&&!String.IsNullOrWhiteSpace(active)
                &&type==(assembly?2:1)&&Sw.Eq(path,expected)&&Sw.Eq(config,active);
        }
        static ModelDoc2 LiveSource(SldWorks app,ModelDoc2 source,ModelDoc2 drawing,Report r,bool assembly,bool dirty){
            try{
                if(SameSource(source.GetPathName(),Sw.Config(source),source.GetType(),r.Reference,r.Configuration,assembly))return source;
            }catch(COMException){}catch(InvalidComObjectException){}
            Sw.Require(!dirty,"原模型当前连接发生变化且存在未保存的修改。请返回源文件核对版本，重新出图。");
            ModelDoc2 candidate=app.GetOpenDocumentByName(r.Reference) as ModelDoc2;
            if(candidate==null)candidate=Sw.Views(drawing).Select(v=>v.ReferencedDocument).FirstOrDefault(x=>x!=null);
            Sw.Require(candidate!=null&&SameSource(candidate.GetPathName(),Sw.Config(candidate),candidate.GetType(),
                r.Reference,r.Configuration,assembly),"未能重新确认原模型的完整路径与活动配置。图纸已保存，请重新打开正确配置后复查。");
            r.Say("重开核对 · SW 已重新载入模型，路径、类型和活动配置一致。");
            return candidate;
        }
        public static Report Generate(SldWorks app, ModelDoc2 source, Settings settings,Action<string> progress) {
            var o=settings.Clone();RuleBook.Validate(o);
            string low=Capacity.Reason();
            if(low!=null)throw new InvalidOperationException(low);
            var r=new Report{Progress=progress};
            r.Say(Compatibility.Summary(app));
            Sw.Require(source!=null&&(source.GetType()==1||source.GetType()==2),"请先打开已保存的零件或装配体。");
            r.Reference=source.GetPathName();r.Configuration=Sw.Config(source);
            Sw.Require(!string.IsNullOrEmpty(r.Reference),"新建模型请先在 SW 保存，以便建立持久引用。");
            Sw.Require(source.GetActiveSketch2()==null,"请先退出草图编辑。");
            Sw.Activate(app,source);
            bool dirty=source.GetSaveFlag(),assembly=source.GetType()==2;
            bool weld=!assembly&&((PartDoc)source).IsWeldment();
            int bodies=assembly?0:Sw.Items(((PartDoc)source).GetBodies2(0,false)).Length;
            Sw.Require(assembly||bodies>0,"未找到可用的实体。");
            bool frame=assembly||weld;
            if(dirty)r.Warn("源模型有未保存更改，请确认版本后重查。工作台不会自动保存源模型。");
            if(!weld&&!assembly&&bodies>1)r.Warn("当前为普通多实体零件，需复核各实体加工信息。");
            string folder=string.IsNullOrWhiteSpace(o.OutputFolder)?Path.GetDirectoryName(r.Reference):o.OutputFolder;
            string name=Path.GetFileNameWithoutExtension(r.Reference);
            if(Sw.Items(source.GetConfigurationNames()).Length>1)name+="_"+r.Configuration;
            string output=Sw.NextFile(folder,name,".SLDDRW");
            Sw.Require(Path.GetFullPath(output).Length<=255,"工程图完整路径超过 255 个字符，请选择较短的输出目录。");
            Properties.DrawingNumberField=o.NumberField;
            r.Say((assembly?"装配体总图":weld?"焊接机架":"零件成形图")+" · "+r.Configuration);
            using(var session=new SwSession(app)) {
                r.Info=Properties.Read(source,o.UseReference,r.Warn);
                if(!assembly&&Sw.Items(((PartDoc)source).GetBodies2(0,false)).OfType<Body2>().Any(b=>b.IsSheetMetal())&&IsFlat(source))
                    throw new InvalidOperationException("当前是展开状态，请在 SW 选择成形配置后出图。");
                source.ClearSelection2(true);
                double[] box=assembly?Sw.Nums(((AssemblyDoc)source).GetBox(0)):Sw.Nums(((PartDoc)source).GetPartBox(true));
                if(box.Length<6)throw new InvalidOperationException("无法读取模型范围，请解析组件后重试。");
                double span=Enumerable.Range(0,3).Max(i=>box[i+3]-box[i]);
                Sw.Require(span>0,"模型外形为空，请检查配置及组件解析状态。");
                if(!frame&&o.DimensionDetails){
                    r.Features=PartFeatures.Read(source,r);
                    r.Features.Review(r);
                    if(o.DefaultSheet=="自动"&&string.IsNullOrWhiteSpace(o.Template)){
                        var hint=r.Features.Paper(span);
                        if(hint!=""&&Sw.Templates(app).Any(t=>Sw.Eq(Path.GetFileNameWithoutExtension(t),"gb_"+hint)))o.DefaultSheet=hint;
                    }
                }
                string tmpl=Sw.Template(app,o,frame,span);
                r.Say("模板 "+Path.GetFileName(tmpl));
                var d=app.NewDocument(tmpl,0,0,0) as ModelDoc2;
                Sw.Require(d!=null&&d.GetType()==3,"SW 无法用该模板建立工程图。");
                r.Drawing=d;
                try{
                    bool modelSketches=source.GetUserPreferenceToggle((int)swUserPreferenceToggle_e.swDisplaySketches);
                    var page=new Page(app,source,d,o,r,frame,box);
                    page.Build();
                    PartFeatures.Sketches(d,r);
                    if(source.GetUserPreferenceToggle((int)swUserPreferenceToggle_e.swDisplaySketches)!=modelSketches)
                        throw new InvalidOperationException("源模型草图显示状态改变，请核对文档设置。");
                    r.Say("已设置全部新视图切边不可见。");
                    if(frame&&o.IncludeTable){
                        NativeTables.Insert(app,source,d,page.All.ToArray(),weld,page.TableRight,page.TableTop,page.TableWidth,page.TableHeight,weld?o.WeldTable:o.AssemblyTable,r.Say,r.Warn);
                        d.EditRebuild3();
                    }
                    Dimensioning.Apply(source,d,page,r,o,frame);
                    PartFeatures.ExactDisplay(d,r);
                    Fields.Fill(d,r.Info,r);
                    d.ClearSelection2(true);d.ForceRebuild3(false);d.ViewZoomtofit2();
                    Sw.Require(Page.Tangents(d,true)==0,"存在未切换为切边不可见的视图，已停止自动保存。");
                    Audit.Check(d,r,frame&&o.IncludeTable,true,true);
                    // Only on this newly created drawing. A move must preserve geometry,
                    // arrow positions, readings and attachment, and reduce collisions.
                    if((ReviewFiles.Eligible(r)&LayoutAction.Place)!=0){
                        var before=new Report{Drawing=d,Reference=r.Reference,Configuration=r.Configuration};
                        Audit.Check(d,before,frame&&o.IncludeTable,true,true);
                        if(DrawingFix.Fresh(d,before,r.Say)){
                            r.Issues.RemoveAll(x=>before.Issues.Any(y=>y.AnnotationName==x.AnnotationName&&y.Message==x.Message));
                            Audit.Check(d,r,frame&&o.IncludeTable,true,true);
                        }
                    }
                    Record.Process(d,r,true);
                    Sw.Require(Sw.Eq(Sw.Config(source),r.Configuration),"源模型配置已改变，停止保存。");
                    Sw.Require(!File.Exists(output)&&app.GetOpenDocumentByName(output)==null,"目标图纸已经打开或存在，请换一个保存目录。");
                    Sw.Save(d,output,r);
                    r.FilePath=output;
                    if(o.VerifyOpen){
                        int countD=r.Dimensions,countV=r.Views;
                        Sw.Require(app.ActiveDoc==d&&Sw.Eq(output,d.GetPathName()),"图纸已保存，当前窗口已切换。请回到新工程图进行复核。");
                        app.CloseDoc(d.GetTitle());r.Drawing=null;
                        Sw.Require(app.GetOpenDocumentByName(output)==null,"新工程图未能关闭，请在 SW 中检查，尚未执行重开复核。");
                        int err=0,warnings=0;
                        d=app.OpenDoc6(output,3,1|16,"",ref err,ref warnings);
                        Sw.Require(d!=null,"已保存，但无法重开工程图，错误码 "+err+"。文件 "+output);
                        Sw.Require(d.GetType()==3&&Sw.Eq(d.GetPathName(),output),"重开的工程图路径与本次输出不一致，已停止复查。");
                        r.Drawing=d;Sw.Activate(app,d);
                        source=LiveSource(app,source,d,r,assembly,dirty);
                        if(d.IsOpenedReadOnly()||d.IsOpenedViewOnly())r.Warn("重开后图纸处于只读或仅查看模式。请核对目标目录权限和文档锁定状态。");
                        if(err!=0||warnings!=0)r.Warn("重开工程图时 SW 报告代码 "+err+" / "+warnings);
                        Audit.Check(d,r,frame&&o.IncludeTable,true);
                        Record.Process(d,r,false);
                        if(Page.Tangents(d,false)>0)r.Warn("重开后部分视图切边可见。");else r.Say("重开核对 · 全部视图切边不可见。");
                        if(r.Views!=countV||r.Dimensions!=countD)r.Warn("重开后视图数或尺寸数变化，请复核。");
                        if(!frame&&o.DimensionDetails&&r.Info.Thickness.HasValue)
                            Bends.Review(source,d,Sw.Views(d),r.Info.Thickness.Value,r.Say,r.Warn,r.CountBends);
                    }
                    Fields.Recheck(d,r.Info,r);
                    if(!frame&&o.DimensionDetails){
                        if(r.Info.Thickness.HasValue)PartialFlanges.Check(source,d,r);
                        EnvelopeReview.Check(source,d,r);
                        Coverage.Check(source,d,r);
                    }
                    d.ViewZoomtofit2();d.GraphicsRedraw2();
                    if(!dirty&&source.GetSaveFlag())r.Warn("SW 将源模型标记为已改变。程序未保存源模型，请检查重建状态。");
                    foreach(var item in o.ManualChecks.Split(new[]{'\r','\n'},StringSplitOptions.RemoveEmptyEntries))r.Warn("公司复核 · "+item);
                    r.Say("图纸已生成  "+r.Views+" 视图 · "+r.VisibleDimensions+" 可见尺寸 · "+r.SlotNotes+" 腰孔规格 · "+r.Issues.Count+" 项待核");
                    ReviewFiles.Remember(r);
                    return r;
                }finally{if(r.Drawing!=null)try{r.Drawing.ClearSelection2(true);}catch(COMException){}}
            }
        }
        static bool IsFlat(ModelDoc2 model) {
            for(Feature f=(Feature)model.FirstFeature();f!=null;f=(Feature)f.GetNextFeature())
                if(f.GetTypeName2()=="FlatPattern"&&Sw.Items(f.IsSuppressed2(1,null)).Any(x=>!(bool)x))return true;
            return false;
        }
    }
}