using System;
using System.Text;
using System.Linq;
using System.IO;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using SolidWorks.Interop.sldworks;
using Path=System.IO.Path;
using View=SolidWorks.Interop.sldworks.View;
namespace SwDesk
{
    [Flags] internal enum LayoutAction {None=0,Hide=1,Place=2,Bend=4,Wrong=8,Duplicate=16,Blank=32}
    internal sealed class BatchReviewResult {
        internal string Path="",Status="",Details="",Copy="";
        internal readonly List<PageReport> Pages=new List<PageReport>();
        internal bool Ready,Dirty;
        internal int Index,Added,Moved,Fixed,Removed,Blanked;
        internal string Problem="";
        internal string Stamp;
        internal readonly Dictionary<string,string> Sources=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        internal string EvidenceText="";
        internal LayoutAction Suggested;
        internal bool Received,VerifiedCopy,FailedCopy;
        internal bool Checked {get{return Ready&&Pages.Count>0;}}
        internal LayoutAction Allowed {get{return Pages.Aggregate(LayoutAction.None,(v,p)=>v|p.Allowed);}}
        internal int Count {get{return Pages.Sum(p=>p.Count);}}
        internal void Note(string text){Details=(Details??"").TrimEnd()+"\r\n\r\n"+text;}
        internal void Store(){DrawingHistory.Save(Path,Status,Details);}
    }
    internal sealed class PageReport {
        internal string Name,Signature,Content,Kind,Brief,Facts;
        internal int Count;
        internal string FinalSignature;
        internal LayoutAction Allowed,Approved;
        internal bool Answered;
    }
    internal static class ReviewFiles
    {
        internal static string Body(Report r){
            string overview=r.Views+" 个视图   "+r.VisibleDimensions+" 项可见尺寸   "+r.Issues.Count(i=>!i.Advisory)+" 项待核\r\n";
            string findings=String.Join("\r\n",r.Issues.Select((i,n)=>(n+1)+". "+i.Message));
            return overview+ReviewDigest.LocalSummary(r)+(findings.Length>0?"\r\n\r\n"+findings:"")+
                "\r\n\r\n【本机审图依据】\r\n"+ReviewEvidence.Local(r);
        }
        internal static void Remember(Report r){
            if(r==null||String.IsNullOrWhiteSpace(r.FilePath))return;
            try{
                int n=r.Issues.Count(q=>!q.Advisory);
                DrawingHistory.Save(r.FilePath,n>0?n+" 项待核":"待人工审签",Body(r));
            }catch(Exception ex){System.Diagnostics.Debug.WriteLine(ex.GetType().Name);}
        }
        internal static string Stamp(string path){
            var f=new FileInfo(path);return f.Exists?f.Length+"|"+f.LastWriteTimeUtc.Ticks:"";
        }
        internal static bool Current(BatchReviewResult b){
            try{return b.Checked&&!String.IsNullOrEmpty(b.Stamp)&&b.Stamp==Stamp(b.Path)&&
                b.Sources.All(p=>p.Value.Length>0&&Stamp(p.Key)==p.Value);}
            catch(Exception){return false;}
        }
        internal static LayoutAction Eligible(Report r){
            LayoutAction flags=LayoutAction.None;
            foreach(var i in r.Issues.Where(q=>!q.Advisory)){
                string s=i.Message??"";
                if(s.StartsWith("公司复核",StringComparison.Ordinal))continue;
                if(s.Contains("显示切边")||s.Contains("切边可见"))flags|=LayoutAction.Hide;
                if(!String.IsNullOrEmpty(i.AnnotationName)&&(s.Contains("重叠")||s.Contains("穿过")||s.Contains("进入 ")||
                    s.Contains("超出")||s.Contains("越界")||s.Contains("图框内边")))flags|=LayoutAction.Place;
            }
            if(r.VerifiedBends>=0&&r.VerifiedBends<r.ExpectedBends||MoveCount(r)>0)flags|=LayoutAction.Bend;
            if(r.Drawing!=null){
                int[] edits=DimensionRepair.Scan(r.Drawing);
                if(edits[0]>0)flags|=LayoutAction.Wrong;
                if(edits[1]>0)flags|=LayoutAction.Duplicate;
                if(Fields.Clean(r.Drawing,r.Info,false)>0)flags|=LayoutAction.Blank;
            }
            return flags;
        }
        static int MoveCount(Report r){return r.Issues.Count(i=>i.Message.StartsWith("折边可移至主视图"));}
        internal static string ActionText(LayoutAction a){
            var names=new[]{"隐藏切边","文字避让","补标及调整折边","恢复关联值","去重","清除模板占位"};
            return a==0?"只给建议":String.Join("、",names.Where((x,i)=>((int)a&(1<<i))!=0));
        }
        internal static string Kind(Report r){return r.IsAssembly?"装配":r.Info!=null&&r.Info.Thickness.HasValue?"钣金":"零件";}
        internal static string Brief(Report r){
            var topics=r.Issues.Where(i=>!i.Advisory).GroupBy(i=>ReviewDigest.Topic(i.Message))
                .Select(g=>g.Key+"×"+g.Count());
            return Kind(r)+" 视图"+r.Views+" 尺寸"+r.VisibleDimensions+" 直径"+r.DiameterCount+" 板厚注"+r.GaugeCount+
                " 参考"+r.ReferenceCount+" 表"+r.Tables+" 气泡"+r.Balloons+
                (r.VerifiedOpenings>=0?" 孔槽核实"+r.VerifiedOpenings+"/"+(r.Holes+r.Slots):"")+
                (r.VerifiedBends>=0?" 折弯核实"+r.VerifiedBends+"/"+r.ExpectedBends:"")+
                (r.VerifiedEnvelope>=0?" 外形核实"+r.VerifiedEnvelope+"/"+r.ExpectedEnvelope:"")+
                " 待核"+r.Issues.Count(i=>!i.Advisory)+" "+String.Join(" ",topics);
        }
        internal static string LocalDimensionId(string id,string drawingName){
            string suffix="@"+drawingName;
            if(!String.IsNullOrWhiteSpace(drawingName)&&id.EndsWith(suffix,StringComparison.OrdinalIgnoreCase))
                return id.Substring(0,id.Length-suffix.Length)+"@<current>";
            return id;
        }
        static string ModelLinks(ModelDoc2 d){return String.Join("\n",Sw.Views(d).Select(v=>v.Name+"|"+Sw.ModelPath(v)+"|"+Sw.ModelConfig(v)+"|"+v.Type));}
        internal static string Signature(ModelDoc2 drawing,Report r){
            string file=Path.GetFileName(drawing.GetPathName());
            var info=new List<string>{r.VisibleDimensions+"|"+r.Dimensions+"|"+r.Views+"|"+r.Balloons+"|"+r.Tables+"|"+r.SlotNotes};
            foreach(var v in Sw.Views(drawing)){
                info.Add(v.Name+"|"+Sw.ModelPath(v)+"|"+Sw.ModelConfig(v)+"|"+v.Type);
                foreach(var d in Audit.Dims(v)){
                    var dim=d.GetDimension2(0);var a=d.GetAnnotation() as Annotation;
                    string id=LocalDimensionId(d.GetNameForSelection(),file);
                    if(dim==null||a==null||a.IsDangling())info.Add("断开|"+id);
                    else info.Add(id+"|"+d.Type2+"|"+Math.Round(dim.SystemValue,9).ToString("R",System.Globalization.CultureInfo.InvariantCulture)+
                        "|"+d.GetOverride()+"|"+d.ShowDimensionValue+"|"+a.Visible+"|"+d.GetText(1)+"|"+d.GetText(2)+"|"+a.GetAttachedEntityCount3());
                }
            }
            return String.Join("\n",info.OrderBy(x=>x,StringComparer.Ordinal));
        }
        static void Visit(SldWorks sw,string path,bool writable,Action<ModelDoc2,bool> inspect){
            Sw.Require(!String.IsNullOrWhiteSpace(path)&&File.Exists(path)&&Sw.Eq(Path.GetExtension(path),".SLDDRW"),"找不到对应的 SW 工程图。");
            var before=sw.ActiveDoc as ModelDoc2;
            var doc=sw.GetOpenDocumentByName(path) as ModelDoc2;
            bool ours=false;
            try{
                if(writable)Sw.Require(doc==null,"新副本已被打开，未修改。");
                if(doc==null){
                    int e=0,w=0;
                    doc=sw.OpenDoc6(path,3,writable?17:19,"",ref e,ref w);
                    ours=doc!=null&&Sw.Eq(path,doc.GetPathName());
                    Sw.Require(ours&&e==0,"SW 未能按完整路径打开工程图，代码 "+e+"。可能有同名文件。");
                    if(!writable)Sw.Require(doc.IsOpenedReadOnly(),"无法确认只读打开，停止检查该文件。");
                }
                Sw.Require(doc!=null&&doc.GetType()==3&&Sw.Eq(path,doc.GetPathName())&&!doc.IsOpenedViewOnly(),"工程图路径不一致或只提供预览。");
                if(writable)Sw.Require(!doc.IsOpenedReadOnly(),"新副本不可写。");
                Sw.Activate(sw,doc);inspect(doc,ours);
            }finally{
                try{
                    if(ours&&doc!=null&&Sw.Eq(doc.GetPathName(),path))
                        sw.CloseDoc(doc.GetTitle());
                }finally{
                    if(before!=null)try{Sw.Activate(sw,before);}catch(COMException){}catch(InvalidOperationException){}
                }
            }
        }
        internal static void EachPage(ModelDoc2 doc,Action<string> task){
            var dw=(DrawingDoc)doc;var first=((Sheet)dw.GetCurrentSheet()).GetName();
            var names=Sw.Items(dw.GetSheetNames()).OfType<string>().ToArray();
            Sw.Require(names.Length>0,"无法读取图页。");
            try{
                foreach(string name in names){
                    if(!Sw.Eq(((Sheet)dw.GetCurrentSheet()).GetName(),name))
                        Sw.Require(dw.ActivateSheet(name),"无法激活图页 "+name);
                    Sw.Require(Sw.Eq(((Sheet)dw.GetCurrentSheet()).GetName(),name),"未能核实当前图页。");
                    task(name);
                }
            }finally{
                if(!Sw.Eq(((Sheet)dw.GetCurrentSheet()).GetName(),first))
                    Sw.Require(dw.ActivateSheet(first),"无法恢复原图页。");
            }
        }
        static Report Inspect(SldWorks sw,ModelDoc2 doc,string checks){
            var r=Audit.Recheck(sw,doc,null);
            foreach(string line in (checks??"").Split(new[]{'\r','\n'},StringSplitOptions.RemoveEmptyEntries))r.Warn("公司复核 · "+line);
            return r;
        }
        internal static BatchReviewResult Read(SldWorks sw,string path,string checks){
            var b=new BatchReviewResult{Path=path};
            try{
                b.Stamp=Stamp(path);
                Visit(sw,path,false,(doc,ours)=>{
                    b.Dirty=!ours&&doc.GetSaveFlag();
                    EachPage(doc,name=>{
                        var r=Inspect(sw,doc,checks);
                        foreach(View v in Sw.Views(doc)){
                            string key=Sw.ModelPath(v);
                            if(!String.IsNullOrWhiteSpace(key)&&!b.Sources.ContainsKey(key))b.Sources[key]=Stamp(key);
                            var model=v.ReferencedDocument;
                            if(model!=null&&model.GetSaveFlag())b.Dirty=true;
                        }
                        b.Pages.Add(new PageReport{Name=name,Kind=Kind(r),Count=r.Issues.Count,Content=Body(r),Brief=Brief(r),
                            Signature=Signature(doc,r),Facts=ReviewEvidence.Facts(r),Allowed=Eligible(r)});
                    });
                });
                b.Ready=true;
                b.Status=b.Pages.Count+" 页 · "+(b.Count>0?b.Count+" 项待核":"待审签");
                b.Details=String.Join("\r\n\r\n",b.Pages.Select((p,i)=>"第 "+(i+1)+" 页  "+p.Name+"\r\n"+p.Content));
                if(b.Dirty||!Current(b))b.Note("工程图或模型有未保存的改变或版本无法确认，不执行自动修订。");
            }catch(Exception e){
                b.Ready=false;b.Status="未完成";
                b.Details=e.Message+"\r\n未把未完成的检查计为通过。";
            }
            return b;
        }
        internal static void Revise(SldWorks sw,BatchReviewResult b,string checks,LayoutAction proposal,string folder=null){
            var allowed=b.Allowed&proposal;
            if(allowed==LayoutAction.None){b.Note("没有符合自动修订条件的项目，保留原图。");return;}
            Sw.Require(!b.Dirty&&Current(b),"源文件版本无法确认或已变化，未修订。");
            string copy=Sw.NextFile(folder??Path.GetDirectoryName(b.Path),Path.GetFileNameWithoutExtension(b.Path)+"_修正",".SLDDRW");
            Sw.Require(copy.Length<=255&&!File.Exists(copy),"副本路径不可用。");
            Visit(sw,b.Path,false,(d,ours)=>{
                Sw.Require((ours||!d.GetSaveFlag())&&Current(b),"当前原图存在修改，先复查再修订。");
                Sw.Require(!File.Exists(copy)&&sw.GetOpenDocumentByName(copy)==null,"该副本已经存在。");
                int errors=0,warnings=0;
                bool saved=d.Extension.SaveAs(copy,0,3,null,ref errors,ref warnings);
                Sw.Require(saved&&errors==0&&File.Exists(copy)&&Sw.Eq(d.GetPathName(),b.Path),"SW 无法创建独立副本，原图未被修订。代码 "+errors);
                b.Copy=copy;
            });
            bool changed=false;
            var observations=new List<string>();
            Visit(sw,copy,true,(d,ours)=>{
                Sw.Require(ours&&Current(b),"已停止，原图或模型发生改变。");
                EachPage(d,name=>{
                    var prior=b.Pages.Single(p=>p.Name==name);
                    var r=Inspect(sw,d,checks);
                                        Sw.Require(Signature(d,r)==prior.Signature,"新副本的关联或尺寸读数不一致，不保存修改。");
                    LayoutAction use=allowed&Eligible(r)&prior.Allowed;
                    if(b.Received)use&=prior.Approved|LayoutAction.Bend|LayoutAction.Wrong|LayoutAction.Duplicate|LayoutAction.Blank;
                    if(use==LayoutAction.None)return;
                    var targets=Sw.Views(d);
                    string models=ModelLinks(d);
                    int[] edits=DimensionRepair.Apply(d,(use&LayoutAction.Wrong)!=0,(use&LayoutAction.Duplicate)!=0);
                    int blanks=(use&LayoutAction.Blank)!=0?Fields.Clean(d,r.Info,true):0;
                    bool bends=(use&LayoutAction.Bend)!=0&&r.Info!=null&&r.Info.Thickness.HasValue;
                    if(bends){
                        var part=targets[0].ReferencedDocument;
                        Sw.Require(part!=null&&part.GetType()==1&&targets.All(v=>Sw.Eq(Sw.ModelPath(v),part.GetPathName())&&Sw.Eq(Sw.ModelConfig(v),Sw.Config(part))),"视图引用不一致，未改动。");
                        using(var session=new SwSession(sw)) Bends.Apply(part,d,targets,r.Info.Thickness.Value,observations.Add,observations.Add);
                    }
                    d.EditRebuild3();
                    var mid=Inspect(sw,d,checks);
                    var sig=Signature(d,mid);
                    bool layout=(use&(LayoutAction.Hide|LayoutAction.Place))!=0&&DrawingFix.Apply(d,mid,(use&LayoutAction.Hide)!=0,(use&LayoutAction.Place)!=0,observations.Add);
                    var next=layout?Inspect(sw,d,checks):mid;
                    int add=next.VisibleDimensions-r.VisibleDimensions+edits[1],move=MoveCount(r)-MoveCount(next);
                    Sw.Require(ModelLinks(d)==models&&next.SlotNotes==r.SlotNotes&&next.Tables==r.Tables&&next.Balloons==r.Balloons&&
                        next.VerifiedEnvelope>=r.VerifiedEnvelope&&next.VerifiedOpenings>=r.VerifiedOpenings&&
                        next.VerifiedBends>=r.VerifiedBends&&next.ExpectedBends==r.ExpectedBends&&
                        add>=0&&add<=next.VerifiedBends-r.VerifiedBends&&move>=0&&
                        Signature(d,next)==sig&&next.Issues.Count(i=>!i.Message.StartsWith("首版"))<=r.Issues.Count,
                        "修订后关联、覆盖或图面检查未通过，已停止保存。");
                    if(!(layout||add>0||move>0||edits.Sum()>0||blanks>0))return;
                    if((add!=0||edits[1]!=0)&&r.Issues.All(i=>!i.Message.StartsWith("首版")))Record.Process(d,next,true);
                    b.Added+=add;b.Moved+=move;b.Fixed+=edits[0];b.Removed+=edits[1];b.Blanked+=blanks;
                    prior.FinalSignature=Signature(d,next);
                    changed=true;
                });
                if(!changed)return;
                Sw.Require(Current(b)&&Sw.Eq(d.GetPathName(),copy),"检查期间模型或工程图改变，未保存。");
                int e=0,w=0;Sw.Require(d.Save3(1,ref e,ref w)&&e==0,"副本保存失败，代码 "+e);
            });
            var check=Read(sw,copy,checks);
            bool retained=check.Checked&&check.Pages.Count==b.Pages.Count&&check.Pages.All(p=>b.Pages.Any(q=>p.Name==q.Name&&p.Signature==(q.FinalSignature??q.Signature)&&p.Count<=q.Count));
            b.Note("副本  "+copy+"\r\n"+String.Join("\r\n",observations.Take(24)));
            if(changed&&retained&&(check.Count<b.Count||b.Fixed+b.Removed+b.Blanked+b.Added+b.Moved>0)&&Current(b)){
                b.VerifiedCopy=true;b.Status="副本待签 · "+check.Count+" 项待核";
                b.Note("新副本已重开复查。待核项 "+b.Count+" → "+check.Count+"，原图保持不变。");
            }else{
                b.FailedCopy=true;b.Note(changed?"未能证明修订有改善，副本须人工检查，请继续以原图为准。":"没有找到可验证的更好位置，副本保持原样。");
                check.Status="副本待人工复查";
            }
            check.Note("来自 "+b.Path+"。副本须独立审签。");if(folder==null)check.Store();
        }
    }
}