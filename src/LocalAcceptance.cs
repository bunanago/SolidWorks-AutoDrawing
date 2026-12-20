using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Collections.Generic;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;
using Path=System.IO.Path;
using View=SolidWorks.Interop.sldworks.View;
namespace SwDesk
{
    // This run's expected identity comes from creation, never from a reopened file.
    // Only child filenames receive a suffix. Drawing numbers remain P01, P02, etc.
    internal sealed class SpecimenPlan
    {
        internal sealed class Occurrence
        {
            internal string Name, Reference, Configuration, LoadedPath, LoadedConfiguration;
            internal ModelDoc2 Model;
        }

        internal readonly string DirectoryName, Root;
        internal readonly int Number;
        readonly Dictionary<string,string> files = new Dictionary<string,string>();
        readonly Dictionary<string,string> saved = new Dictionary<string,string>();
        readonly Dictionary<string,int> quantities = new Dictionary<string,int>();
        readonly HashSet<string> unknown = new HashSet<string>();
        internal bool HasMissingMaterial { get { return unknown.Count != 0; } }
        internal string MissingNumbers { get { return String.Join("、", unknown.OrderBy(x => x)); } }
        internal IEnumerable<string> Stems { get { return files.Values.Select(f => Path.GetFileNameWithoutExtension(f)); } }

        internal SpecimenPlan(string directory, int number, string suffix)
        {
            Sw.Require(number >= -3 && number <= 17 && number != 0, "请选择一个有效的验收样件。");
            Sw.Require(!String.IsNullOrWhiteSpace(suffix) && suffix.Length == 8 && suffix.All(Uri.IsHexDigit),
                "验收样件标识无效。");
            DirectoryName = Path.GetFullPath(directory);
            Number = number;
            Root = (number < 0 ? "A" : "S") + Math.Abs(number).ToString("00", CultureInfo.InvariantCulture);
            files.Add(Root, Path.Combine(DirectoryName, Root + (number < 0 ? ".SLDASM" : ".SLDPRT")));
            if (number == -3) { quantities.Add("P03", 1); quantities.Add("P04", 1); }
            else if (number < 0) { quantities.Add("P01", 2); quantities.Add("P02", number == -2 ? 2 : 1); }
            foreach (string id in quantities.Keys) files.Add(id, Path.Combine(DirectoryName, id + "_" + suffix + ".SLDPRT"));
            Sw.Require(files.Values.All(f => f.Length <= 255), "验收路径过长，请选择较短的本机目录。");
        }
        internal string FileFor(string id) { return files[id]; }
        internal void Record(string id, string path, string before, string after)
        {
            Sw.Require(files.ContainsKey(id) && Sw.Eq(files[id], path) && !saved.ContainsKey(id) &&
                !String.IsNullOrWhiteSpace(before) && Sw.Eq(before, after), "样件保存路径或配置已改变，停止验收。");
            saved.Add(id, before);
        }
        internal void CheckRoot(string path, string configuration)
        {
            Sw.Require(saved.Count == files.Count && Sw.Eq(files[Root], path) && Sw.Eq(saved[Root], configuration),
                "样件主文件路径或活动配置与创建时不符，停止验收。");
        }
        internal string CheckReference(string path, string configuration)
        {
            string id = quantities.Keys.FirstOrDefault(k => Sw.Eq(files[k], path));
            Sw.Require(id != null && saved.ContainsKey(id) && Sw.Eq(saved[id], configuration),
                "组件不属于本次验收目录，或引用配置与创建时不符。已停止导出及出图。");
            return id;
        }
        internal void CheckOccurrences(IList<Occurrence> parts, int topLevel)
        {
            Sw.Require(parts.Count == quantities.Values.Sum() && topLevel == parts.Count,
                "样件组件数量或装配层级不符，停止验收。");
            var remaining = new Dictionary<string,int>(quantities);
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (Occurrence part in parts)
            {
                string id = CheckReference(part.Reference, part.Configuration);
                --remaining[id];
                Sw.Require(!String.IsNullOrWhiteSpace(part.Name) && names.Add(part.Name) &&
                    Sw.Eq(files[id], part.LoadedPath) && Sw.Eq(saved[id], part.LoadedConfiguration) &&
                    remaining[id] >= 0, "实际载入的组件、配置或实例数量不符，停止验收。");
            }
            Sw.Require(remaining.Values.All(n => n == 0), "验收样件有缺件，停止验收。");
        }
        internal void MissingMaterial(string id)
        {
            Sw.Require(files.ContainsKey(id), "未知的验收零件。");
            unknown.Add(id);
        }
        internal void ClearUnverified(PartInfo info, string id)
        {
            if (info != null && (unknown.Contains(id) || (id == Root && HasMissingMaterial)))
            {
                info.Material = "";
                info.Kg = null;
            }
        }
    }

    internal static partial class Fixtures
    {
        internal static string Create(SldWorks app,SpecimenPlan plan){
            int number=plan.Number;
            string dir=plan.DirectoryName;
            bool assembly=number<0;
            Require((assembly&&number>=-3)||(number>=1&&number<=17),"选择一个验收样件。");
            Require(Directory.Exists(dir)&&!Directory.EnumerateFileSystemEntries(dir).Any(),"样件需要新建的空目录。");
            Require(sw==null&&own.Count==0,"上一次验收尚未结束。");
            try {
                sw=app;
                acceptance=plan;
                folder=Path.GetFullPath(dir);
                var names=plan.Stems.ToArray();
                foreach(var doc in Sw.Items(app.GetDocuments()).OfType<ModelDoc2>()){
                    var title=doc.GetTitle().TrimEnd(' ','*');
                    if(doc.GetType()==3)title=title.Split(new[]{" - "},StringSplitOptions.None)[0];
                    Require(!names.Any(n=>Sw.Eq(n,Path.GetFileNameWithoutExtension(title))||
                        Sw.Eq(n,Path.GetFileNameWithoutExtension(doc.GetPathName()))),"当前有同名文档，请先保管好并关闭同名样件，或改选其他样件。");
                }
                partTemplate=Template(false);
                if(assembly){assemblyTemplate=Template(true);Assemblies(-number);}
                else MakeSheet(number);
                return plan.FileFor(plan.Root);
            }finally{
                var fail=new List<string>();
                foreach(var doc in own.ToArray().Reverse())try{Close(doc);}catch(Exception x){fail.Add(x.Message);}
                own.Clear();sw=null;folder=null;partTemplate=null;assemblyTemplate=null;acceptance=null;
                if(fail.Count!=0)throw new InvalidOperationException("样件窗口未完全关闭，请在 SW 中检查。"+fail[0]);
            }
        }
    }

    public static class LocalAcceptance
    {
        internal static readonly int[] Ids={13,15,3,4,5,6,7,14,8,9,10,11,12,-1,-2,-3,1,2,16,17};
        internal static readonly string[] Labels={
            "腰孔 10 × 75","腰孔 6.5 × 10.2","双腰孔板","斜向及竖向槽","缺口和圆孔","缺一孔阵列",
            "24 孔规则阵列","22 孔分散孔表","直角 L 支架","不等边 U 形座","Z 形支架","内角 45°","内角 135°",
            "三件门形机架","四件矩形机架","两件焊接支座","四孔安装板","双孔径安装板","孔槽 L 形支架","孔槽 U 形罩"};
        public static string EnvironmentCheck(SldWorks app){
            var templates=Sw.Templates(app);
            string[] gb=templates.Where(t=>Path.GetFileName(t).StartsWith("gb_",StringComparison.OrdinalIgnoreCase)).ToArray();
            return Compatibility.Summary(app)+"\r\n已识别 "+templates.Length+" 个工程图模板，其中 GB 模板 "+gb.Length+" 个。";
        }
        private static List<SpecimenPlan.Occurrence> VerifyLoaded(ModelDoc2 model,SpecimenPlan plan)
        {
            Sw.Require(model.GetType()==(plan.Number<0?2:1) && !model.IsOpenedViewOnly(),
                "验收文档类型或打开方式不符。");
            plan.CheckRoot(model.GetPathName(),Sw.Config(model));
            var parts=new List<SpecimenPlan.Occurrence>();
            if(plan.Number>=0)return parts;
            var assembly=(AssemblyDoc)model;
            int topLevel=Sw.Items(assembly.GetComponents(true)).Length;
            foreach(Component2 c in Sw.Items(assembly.GetComponents(false))){
                string path=c.GetPathName(), configuration=c.ReferencedConfiguration;
                plan.CheckReference(path,configuration);
                Sw.Require(Properties.Resolved(c.GetSuppression2()) && !c.IsVirtual && !c.IsEnvelope() && !c.IsSpeedPak,
                    "验收组件未完整解析，已停止导出及出图。");
                var excluded=Sw.Items(c.GetExcludeFromBOM2((int)swInConfigurationOpts_e.swThisConfiguration,null));
                Sw.Require(excluded.Length==1 && excluded[0]!=null && !Convert.ToBoolean(excluded[0],CultureInfo.InvariantCulture),
                    "验收组件的 BOM 排除状态不符。");
                var part=c.GetModelDoc2() as ModelDoc2;
                Sw.Require(part!=null && part.GetType()==1 && !part.IsOpenedViewOnly(),"验收组件不是已完整载入的零件。");
                parts.Add(new SpecimenPlan.Occurrence{Name=c.Name2,Reference=path,Configuration=configuration,
                    LoadedPath=part.GetPathName(),LoadedConfiguration=Sw.Config(part),Model=part});
            }
            plan.CheckOccurrences(parts,topLevel);
            return parts;
        }

        private static void ExportSampleBom(SldWorks app,ModelDoc2 assembly,SpecimenPlan plan,
            List<SpecimenPlan.Occurrence> parts,string path,Action<string> log)
        {
            if(!plan.HasMissingMaterial){ExcelBom.Export(app,assembly,path,log,log);return;}
            // A company template can provide a mass override even without a material.
            // Do not let the override populate the unverified sample's weight column.
            var nodes=new List<ExcelBom.Item>();
            foreach(var occurrence in parts){
                string id=plan.CheckReference(occurrence.LoadedPath,occurrence.LoadedConfiguration);
                nodes.Add(new ExcelBom.Item{
                    Key=ExcelBom.Key(occurrence.LoadedPath,occurrence.LoadedConfiguration),
                    Name=id, Config=occurrence.LoadedConfiguration, Read=()=>{
                        var info=Properties.ReadCurrent(occurrence.Model,false,true,log);
                        plan.ClearUnverified(info,id);
                        return info;
                    }
                });
            }
            var rows=ExcelBom.Aggregate(nodes,log);
            ExcelBom.WriteWorkbook(path,rows);
            log("已导出验收 BOM，未确认材料的零件不填写材料及单重。");
        }

        public static Report Generate(SldWorks app,int number,string parent,Settings preferences,Action<string> progress){
            int index=Array.IndexOf(Ids,number);
            Sw.Require(index>=0,"请选择一个本地样件。");
            Sw.Require(Directory.Exists(parent),"请选择可写的本机验收目录。");
            int year=Compatibility.Check(app);
            string suffix=Guid.NewGuid().ToString("N").Substring(0,8);
            string name="SW"+year+"_验收_"+DateTime.Now.ToString("yyyyMMdd_HHmmss",CultureInfo.InvariantCulture)+"_"+suffix;
            var dir=Path.Combine(Path.GetFullPath(parent),name);
            var plan=new SpecimenPlan(dir,number,suffix);
            Sw.Require(!Directory.Exists(dir)&&!File.Exists(dir),"请选择其他样件位置。");
            Directory.CreateDirectory(dir);
            var lines=new List<string>();
            Action<string> log=msg=>{lines.Add(msg);if(progress!=null)progress(msg);};
            var settings=new Settings{OutputFolder=dir,Template=preferences.Template,AssemblyTable=preferences.AssemblyTable};
            ModelDoc2 model=null;
            var before=app.ActiveDoc as ModelDoc2;
            bool made=false;
            try{
                log(EnvironmentCheck(app));
                log("本机样件 · "+Labels[index]+" · 只使用新建样件。");
                string path;
                using(var session=new SwSession(app))path=Fixtures.Create(app,plan);
                int err=0,warn=0;
                Sw.Require(File.Exists(path)&&app.GetOpenDocumentByName(path)==null,"请核对新建样件是否已保存并关闭。");
                model=app.OpenDoc6(path,number<0?2:1,1|64,"",ref err,ref warn);
                Sw.Require(model!=null&&err==0&&Sw.Eq(model.GetPathName(),path),"打开本机样件失败，SW 代码 "+err+"。");
                if(warn!=0)log("SW 重开样件警告 "+warn+"。");
                Sw.Require((warn&(int)swFileLoadWarning_e.swFileLoadWarning_IdMismatch)==0,
                    "SW 报告组件内部标识不匹配，已停止导出及出图。");
                Sw.Activate(app,model);
                var parts=VerifyLoaded(model,plan);
                if(number<0){
                    log("已核实本次验收目录内的 "+parts.Count+" 个组件实例、引用路径和配置。");
                    ExportSampleBom(app,model,plan,parts,Path.ChangeExtension(path,"xlsx"),log);
                    VerifyLoaded(model,plan);
                }
                var r=Engine.Generate(app,model,settings,log);
                if(plan.HasMissingMaterial){
                    plan.ClearUnverified(r.Info,plan.Root);
                    r.Warn(plan.MissingNumbers+" 未能从本机材料库确认 AISI 1020，样件物性中的重量已留空，请复核材料和模板质量栏。");
                }
                Check(r,number);
                log("验收结果 · "+r.VisibleDimensions+" 个可见尺寸，"+r.Issues.Count+" 项待核，生产使用前仍需人工审签。");
                log("文件 "+r.FilePath);
                made=true;
                return r;
            }catch(Exception ex){
                log("验收未完成 · "+ex.Message);
                throw;
            }finally{
                // Never close the user's own documents or a modified part. In SW a
                // drawing may retain its source invisibly as a native reference.
                try{
                    if(model!=null&&!model.GetSaveFlag()&&Sw.Eq(Path.GetDirectoryName(model.GetPathName()),dir)&&model.Visible)
                        app.CloseDoc(model.GetTitle());
                    if(!made&&before!=null)Sw.Activate(app,before);
                }catch(COMException){}
                try{File.WriteAllLines(Path.Combine(dir,"验收记录.txt"),lines,Encoding.UTF8);}
                catch(Exception){if(progress!=null)progress("验收记录未写入，请检查保存目录权限。");}
            }
        }
        internal static void Check(Report r,int number){
            var views=Sw.Views(r.Drawing);
            if(views.Length<3||views.Any(v=>v.IsFlatPatternView()||!Sw.Eq(Sw.ModelPath(v),r.Reference)||!Sw.Eq(Sw.ModelConfig(v),r.Configuration)))
                r.Warn("验收样件视图、成形状态或模型关联异常。");
            if(Page.Tangents(r.Drawing,false)>0)r.Warn("验收样件仍有视图显示切边。");
            var dims=views.SelectMany(v=>Audit.Dims(v)).Where(d=>((Annotation)d.GetAnnotation()).Visible!=3).ToArray();
            var values=dims.Where(d=>!d.GetOverride()&&!((Annotation)d.GetAnnotation()).IsDangling()&&d.Type2==2)
                .Select(d=>Math.Abs(d.GetDimension2(0).SystemValue)*1000).ToArray();
            var angles=dims.Where(d=>d.Type2==3).Select(d=>Math.Abs(d.GetDimension2(0).SystemValue)*180/Math.PI).ToArray();
            Action<double> required=val=>{if(!values.Any(v=>Math.Abs(v-val)<.0001))r.Warn("验收尺寸 "+Sw.F(val)+" mm 未核实。");};
            if(number==13||number==15){
                double w=number==13?10:6.5,len=number==13?75:10.2;
                var target=SlotNotes.Caption(w,len,1);
                foreach(double value in new[]{180.0,100,2,90,50})required(value);
                if(values.Length!=5||values.Any(v=>Math.Abs(v-(90-(len-w)/2))<.0001))
                    r.Warn("验收腰孔须按中心定位，核对是否多标了端圆心。");
                if(r.SlotNotes!=1||!views.SelectMany(v=>Sw.Items(v.GetNotes()).OfType<Note>())
                    .Any(n=>SlotNotes.Same(n.GetText(),target)))r.Warn("腰孔引线应显示 "+target+"。");
                r.Say("验收基准 · "+target+"，中心 X 90、Y 50 mm。");
            }
            if(number==1||number==2){
                if(r.Holes!=(number==1?4:5)||r.VerifiedOpenings!=r.Holes||r.Tables!=0||
                    r.DiameterCount!=(number==1?1:2))r.Warn("安装板圆孔直径、数量或中心定位未全部核实。");
            }
            if(number==16||number==17){
                int holes=number==16?2:4,slots=number==16?2:1;
                if(r.Holes!=holes||r.Slots!=slots||r.VerifiedOpenings!=holes+slots||r.Tables!=0||
                    r.BendCount!=(number==16?1:2)||r.NonSquare!=0||r.SlotNotes!=1||r.DiameterCount!=1)
                    r.Warn("孔槽折弯件需同时核对两向定位、规格、孔数、各折弯及板厚。");
                var target=SlotNotes.Caption(10,number==16?35:40,slots);
                if(!views.SelectMany(v=>Sw.Items(v.GetNotes()).OfType<Note>()).Any(n=>SlotNotes.Same(n.GetText(),target)))
                    r.Warn("孔槽折弯件规格应为 "+target+"。");
                if(dims.Any(d=>d.Type2==5)||angles.Any())r.Warn("直角孔槽件不应标折弯半径和 90°。");
                r.Say("验收基准 · "+target+"，"+holes+" 个 Ø8 圆通孔。");
            }
            if(number>=8&&number<=12){
                if(dims.Any(d=>d.Type2==5))r.Warn("验收样件不应标折弯半径。");
                if(number<=10&&angles.Any())r.Warn("验收样件不应逐个标 90°。");
                if(number>=11&&(angles.Length!=1||Math.Abs(angles[0]-(number==11?45:135))>.001))
                    r.Warn("未核实唯一的成形内夹角。");
            }
            if(number==14&&r.Tables!=1)r.Warn("22 个分散孔应核实一张原生孔表。");
            if((number==6||number==7)&&r.Tables!=0)r.Warn("阵列样件应优先使用尺寸标注。");
            if(number<0){
                if(r.Tables!=1||r.Balloons!=2)r.Warn("验收机架应具有一张材料明细表和两种物料的数字气泡。");
                foreach(double val in number==-3?new[]{140.0,80,58}:new[]{520.0,number==-1?400:440,40})required(val);
            }
        }
    }
}
