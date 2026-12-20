using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;
using View=SolidWorks.Interop.sldworks.View;

namespace SwDesk
{
    public static class Audit
    {
        internal static IEnumerable<DisplayDimension> Dims(View v) {
            return Sw.Items(v.GetDisplayDimensions()).OfType<DisplayDimension>();
        }
        // In a portable session SW normally redraws after individual COM calls.
        // Keep the inspection together, without changing any drawing preferences.
        public static Report Recheck(SldWorks app,ModelDoc2 drawing,Action<string> progress) {
            if(app==null)return Recheck(drawing,progress);
            bool own;
            using(var p=System.Diagnostics.Process.GetCurrentProcess())own=p.Id!=app.GetProcessID()&&!app.CommandInProgress;
            try{
                if(own)app.CommandInProgress=true;
                return Recheck(drawing,progress);
            }finally{if(own)app.CommandInProgress=false;}
        }
        public static Report Recheck(ModelDoc2 drawing, Action<string> progress) {
            Sw.Require(drawing!=null&&drawing.GetType()==3,"请在 SW 里打开要核对的工程图。");
            var r=new Report{Drawing=drawing,FilePath=drawing.GetPathName(),Progress=progress};
            var v=Sw.Views(drawing).FirstOrDefault();Sw.Require(v!=null,"当前页没有模型视图。");
            r.Reference=Sw.ModelPath(v);r.Configuration=Sw.ModelConfig(v);
            if(Page.Tangents(drawing,false)>0)r.Warn("工程图中仍有显示切边的视图。");
            var reference=v.ReferencedDocument;
            Check(drawing,r,reference!=null&&reference.GetType()==2,true);
            Record.Process(drawing,r,false);
            if(reference!=null&&Sw.Eq(Sw.Config(reference),r.Configuration)){
                r.Info=Properties.Read(reference,false,r.Warn);
                Fields.Recheck(drawing,r.Info,r);
                if(reference.GetType()==1){
                    r.Features=PartFeatures.Read(reference,r);
                    r.Features.Review(r);
                }
                if(reference.GetType()==1&&r.Info.Thickness.HasValue)
                    Bends.Review(reference,drawing,Sw.Views(drawing),r.Info.Thickness.Value,r.Say,r.Warn,r.CountBends);
                if(reference.GetType()==1&&r.Info.Thickness.HasValue)PartialFlanges.Check(reference,drawing,r);
                if(reference.GetType()==1)EnvelopeReview.Check(reference,drawing,r);
                Coverage.Check(reference,drawing,r);
                if(reference.GetSaveFlag())r.Warn("引用模型有未保存的改动，请确认当前版本。");
            }else r.Warn("引用配置未在 SW 激活，未复核物性。");
            r.Say("复查完成 · "+r.VisibleDimensions+" 项可见尺寸 · "+r.Issues.Count+" 项待核");
            return r;
        }
        public static bool Locate(ModelDoc2 drawing,Finding finding){
            if(finding==null||drawing==null||drawing.GetType()!=3||string.IsNullOrEmpty(finding.ViewName))return false;
            drawing.ClearSelection2(true);
            foreach(View view in Sw.Views(drawing).Where(v=>v.Name==finding.ViewName)){
                if(!String.IsNullOrEmpty(finding.AnnotationName)){
                    foreach(DisplayDimension d in Dims(view))
                        if(d.GetNameForSelection()==finding.AnnotationName&&((Annotation)d.GetAnnotation()).Select3(false,null))
                            {drawing.ViewZoomToSelection();return true;}
                }
                if(drawing.Extension.SelectByID2(view.Name,"DRAWINGVIEW",0,0,0,false,0,null,0)){
                    drawing.ViewZoomToSelection();return true;
                }
            }
            return false;
        }
        public static void Check(ModelDoc2 drawing,Report r,bool needsBom,bool strict,bool inspectPaper=true) {
            var doc=(DrawingDoc)drawing;
            Sheet sheet=(Sheet)doc.GetCurrentSheet();
            double w=0,h=0;sheet.GetSize(ref w,ref h);
            View[] views=Sw.Views(drawing);
            r.Views=views.Length;r.Dimensions=0;r.Tables=0;r.Balloons=0;
            r.IsAssembly=Sw.Eq(System.IO.Path.GetExtension(r.Reference),".sldasm");
            var labels=new List<LabelBox>();
            var paper=inspectPaper?new PaperClearance(r,w,h):null;
            var now=new Dictionary<string,Witness>();
            var seenTables=new HashSet<TableAnnotation>();
            var sheetView=(View)doc.GetFirstView();
            foreach(View v in views.Concat(new[]{sheetView})){
                foreach(TableAnnotation t in Sw.Items(v.GetTableAnnotations()).OfType<TableAnnotation>())
                    if(seenTables.Add(t))r.Tables++;
                foreach(Annotation a in Sw.Items(v.GetAnnotations()).OfType<Annotation>()){
                    Note n=a.GetSpecificAnnotation() as Note;
                    if(n!=null&&n.IsBomBalloon())r.Balloons++;
                }
                if(v.Type==1)continue;
                string name=v.Name;
                ViewScale.Verify(v,r);
                if(paper!=null){
                    try{paper.SlotNotes(v,name);paper.Outlines(v,name);}
                    catch(COMException){r.Flag(name+" · 无法核对引线间隙，请检查打印效果。",name,"");}
                }
                if(!Sw.Eq(Sw.ModelPath(v),r.Reference)||!Sw.Eq(Sw.ModelConfig(v),r.Configuration)||string.IsNullOrEmpty(r.Reference))
                    r.Flag(name+" 模型路径或配置不一致。",name,"");
                if(v.IsFlatPatternView())r.Flag(name+" 为展开状态，请改为成形配置。",name,"");
                Box b=new Box(v);
                if(!b.Inside(new Box(0,0,w,h)))r.Flag(name+" 超出图纸范围。",name,"");
                foreach(View other in views.TakeWhile(x=>x!=v))if(b.Grow(-.003).Overlaps(new Box(other).Grow(-.003)))
                    r.Flag(name+" 与 "+other.Name+" 的视图范围重叠。",name,"");
                foreach(DisplayDimension d in Dims(v)){
                    string key=d.GetNameForSelection();
                    try{
                        var ann=(Annotation)d.GetAnnotation();
                        if(ann==null)continue;
                        r.Dimensions++;
                        var dim=d.GetDimension2(0);
                        if(dim==null||ann.IsDangling()){r.Flag(key+" 尺寸悬空。",name,key);continue;}
                        if(d.GetOverride()||!d.ShowDimensionValue&&!HoleDetail.Linked(d))r.Flag(key+" 尺寸值被替换或隐藏。",name,key);
                        var entities=Sw.Items(ann.GetAttachedEntities3());
                        int count=ann.GetAttachedEntityCount3();
                        var types=Sw.Items(ann.GetAttachedEntityTypes()).Select(Convert.ToInt32).ToArray();
#if DEV
                        if(types.Length==0)r.Say(key+" · 类型序列为空，关联项 "+entities.Length+" / "+count+" · "+string.Join(" ",entities.Select(x=>x==null?"null":x is Edge?"边":x is Vertex?"点":"其他")));
#endif
                        if(types.Length==0&&entities.Length>0)types=entities.Select(x=>x is Edge?1:x is Vertex?3:x is Face2?2:x==null?0:-1).ToArray();
                        if(types.Length==0||types.Any(t=>t==0))r.Flag(key+" 无法核实关联实体。",name,key);
                        var pt=Sw.Nums(ann.GetPosition());
                        if(pt.Length<2||pt[0]<.004||pt[1]<.004||pt[0]>w-.004||pt[1]>h-.004)r.Flag(key+" 标注超出图纸。",name,key);
                        if(double.IsNaN(dim.SystemValue)||double.IsInfinity(dim.SystemValue))r.Flag(key+" 读数无效。",name,key);
                        var sig=new Witness{Value=dim.SystemValue,View=name,Type=d.Type2,Link=string.Join(",",types),Prefix=d.GetText(1),Suffix=d.GetText(2),Visible=ann.Visible!=3,Reference=d.ShowParenthesis};
                        string id=name+"|"+key.Split('@')[0]+"|"+key.Split('@').Skip(1).FirstOrDefault();
                        if(now.ContainsKey(id))r.Flag(key+" 标注标识重复，无法独立跟踪。",name,key);else now.Add(id,sig);
                        var text=ann.Visible==3?null:LabelBox.Read(d,name,paper);
                        if(text!=null)labels.Add(text);
                    }catch(COMException){r.Flag(key+" 接口未返回完整的标注信息。",name,key);}
                }
            }
            if(strict&&r.Views==0)r.Warn("未生成任何模型视图。");
            if(strict&&r.Dimensions==0)r.Warn("当前页无可核实的关联尺寸。");
            if(r.Snapshot!=null){
                foreach(var pair in r.Snapshot){
                    Witness value;
                    if(!now.TryGetValue(pair.Key,out value))r.Flag("重开后缺少标注 "+pair.Key,pair.Value.View,"");
                    else if(!pair.Value.Same(value))r.Flag("重开后标注的值、类型、可见性、参考括号或关联发生变化 "+pair.Key,pair.Value.View,"");
                }
            }else r.Snapshot=now;
            foreach(var pair in LabelBox.Conflicts(labels))
                r.Flag(pair.Item1.Key+" 与 "+pair.Item2.Key+" 文字可能重叠。",pair.Item1.View,pair.Item1.Key);
            if(paper!=null)paper.Check();
            SlotNotes.Check(drawing,r,false);
            HoleTables.Audit(drawing,r);
            if(needsBom){
                NativeTables.Audit(drawing,r.Say,r.Warn,r.CountRows);
                if(r.Tables==0||r.Balloons==0)r.Warn("未核实原生明细表或数字气泡，请补齐后再审签。");
            }
        }
    }
    internal class Witness
    {
        public double Value;
        public string Link,Prefix,Suffix,View;
        public int Type;
        public bool Visible,Reference;
        internal bool Same(Witness other){
            return Math.Abs(Value-other.Value)<1e-8&&other.Type==Type&&Link==other.Link&&Prefix==other.Prefix&&Suffix==other.Suffix
                &&Visible==other.Visible&&Reference==other.Reference;
        }
    }
    internal class LabelBox {
        internal Box Bounds;
        internal string Key,View;
        internal static LabelBox Read(DisplayDimension d,string view,PaperClearance paper) {
            var ann=(Annotation)d.GetAnnotation();var data=ann.GetDisplayData() as DisplayData;
            if(paper!=null)paper.Read(data,view,d.GetNameForSelection(),false);
            if(data==null||data.GetTextCount()==0)return null;
            double[] xy=Sw.Nums(data.GetTextPositionAtIndex(0));if(xy.Length<2)return null;
            double height=data.GetTextHeightAtIndex(0),angle=data.GetTextAngleAtIndex(0);
            if(height<=0||height>.03)return null;
            string s=(data.GetTextAtIndex(0)??"").Trim();
            double width=height*s.Sum(c=>c>255?1.0:c=='.'?.25:.55);
            P dir=new P(Math.Cos(angle),Math.Sin(angle)),span=new P(-dir.Y,dir.X);
            P mid=new P(xy)+dir*(width*.5);double dx=.5*(Math.Abs(dir.X)*width+Math.Abs(span.X)*height),dy=.5*(Math.Abs(dir.Y)*width+Math.Abs(span.Y)*height);
            return new LabelBox{Bounds=new Box(mid.X-dx,mid.Y-dy,mid.X+dx,mid.Y+dy),Key=d.GetNameForSelection(),View=view};
        }
        internal static IEnumerable<Tuple<LabelBox,LabelBox>> Conflicts(List<LabelBox> all) {
            for(int i=0;i<all.Count;i++)for(int j=i+1;j<all.Count;j++)
                if(all[i].Bounds.Grow(.0004).Overlaps(all[j].Bounds.Grow(.0004)))yield return Tuple.Create(all[i],all[j]);
        }
    }
}