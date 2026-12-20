using System;
using System.Linq;
using System.Text.RegularExpressions;
using SolidWorks.Interop.sldworks;
using View=SolidWorks.Interop.sldworks.View;

namespace SwDesk
{
    // A slot is specified by width x overall length. The end-to-end measurement
    // uses the native maximum arc conditions. Both values remain driven.
    internal static class SlotNotes
    {
        internal static double Straight(double width,double length){return length-width;}
        internal static string Caption(double width,double length,int count) {
            return (count>1?count+"-":"")+Sw.F(width)+"×"+Sw.F(length);
        }
        static string Link(DisplayDimension d){return "\""+d.GetNameForSelection()+"\"";}
        internal static string Normalize(string shown){
            string text=Regex.Replace(shown??"",@"\s+","").Replace(',','.');
            return Regex.Replace(text,@"\d+\.\d+",x=>x.Value.TrimEnd('0').TrimEnd('.'));
        }
        internal static bool Same(string shown,string expected) {
            return Normalize(shown)==Normalize(expected);
        }
        static void Hide(DisplayDimension d,bool hide){
            var a=(Annotation)d.GetAnnotation();
            a.Visible=hide?3:1;
            Sw.Require(!hide||a.Visible==3,"无法隐藏腰孔辅助尺寸，停止保存。");
        }
        internal static string Readout(double w,double length,int n){
            return "腰孔 "+Caption(w,length,n)+" · 端圆半径 "+Sw.F(w/2)+"，直边与圆心距 "+Sw.F(Straight(w,length))+"，总长 "+Sw.F(length)+" mm";
        }
        internal static bool Create(Maker m,Profile p,Details.Slot s,int n,DisplayDimension width,DisplayDimension length,P target) {
            double w=Math.Abs(width.GetDimension2(0).SystemValue)*1000;
            double l=Math.Abs(length.GetDimension2(0).SystemValue)*1000;
            if(Math.Abs(w-Math.Round(w,2))>1e-6)width.SetPrecision3(3,-1,-1,-1);
            if(Math.Abs(l-Math.Round(l,2))>1e-6)length.SetPrecision3(3,-1,-1,-1);
            string prefix=n>1?n+"-":"";
            string label=prefix+Link(width)+"×"+Link(length);
            m.D.ClearSelection2(true);
            P ray=(target-s.Last.C); ray.Z=0;
            P anchor=s.Last.C+ray.Unit*s.Last.R;
            if(!m.Draw.ActivateView(p.Name)||!m.Select(p,new Ref(s.Last.Edge,anchor),false,0))return false;
            var note=m.D.InsertNote(label) as Note;
            m.D.ClearSelection2(true);if(note==null)return false;
            var a=(Annotation)note.GetAnnotation();
            a.SetLeader3(2,0,true,false,false,false);
            a.SetPosition2(target.X,target.Y,0);
            a.SetLeaderAttachmentPointAtIndex(0,anchor.X,anchor.Y,0);
            string expected=Caption(w,l,n);
            if(!Same(note.GetText(),expected))note.PropertyLinkedText=label;
            Hide(width,true);Hide(length,true);
            m.D.EditRebuild3();
            var entities=Sw.Items(a.GetAttachedEntities3());
            int count=a.GetAttachedEntityCount3();
#if DEV
            m.R.Say("组合注释 "+note.PropertyLinkedText+" => "+note.GetText()+" 目标="+expected+" 附着="+count+" "+entities.Length);
#endif
            if(!Same(note.GetText(),expected)||count==0||a.IsDangling()){
                m.D.ClearSelection2(true);
                if(!a.Select3(false,null)||((SelectionMgr)m.D.SelectionManager).GetSelectedObjectCount2(-1)!=1||!m.D.Extension.DeleteSelection2(0))
                    throw new InvalidOperationException("无法撤销未核实的腰孔引线，请检查新图。");
                Hide(width,false);Hide(length,false);
                return false;
            }
            m.R.Say(Readout(w,l,n));
            return true;
        }
        static readonly Regex Label=new Regex(@"^(?:(\d+)-)?""([^""]+@[^""]+)""×""([^""]+@[^""]+)""$");
        internal static void Check(ModelDoc2 drawing,Report r,bool refresh){
            var views=Sw.Views(drawing);
            var dims=views.SelectMany(v=>Audit.Dims(v)).GroupBy(d=>d.GetNameForSelection()).Where(g=>g.Count()==1).ToDictionary(g=>g.Key,g=>g.First());
            foreach(var v in views.Concat(new[]{(View)((DrawingDoc)drawing).GetFirstView()})){
                foreach(var note in Sw.Items(v.GetNotes()).OfType<Note>()){
                    var match=Label.Match((note.PropertyLinkedText??"").Trim());
                    if(!match.Success)continue;
                    int count=1;
                    if(match.Groups[1].Success&&!int.TryParse(match.Groups[1].Value,out count))continue;
                    DisplayDimension width,length;
                    if(!dims.TryGetValue(match.Groups[2].Value,out width)||!dims.TryGetValue(match.Groups[3].Value,out length)){
                        r.Flag("组合腰孔注释的宽或长缺少引用。",v.Name,"");continue;
                    }
                    double w=Math.Abs(width.GetDimension2(0).SystemValue)*1000,l=Math.Abs(length.GetDimension2(0).SystemValue)*1000;
                    Annotation a=(Annotation)note.GetAnnotation();
                    if(!Same(note.GetText(),Caption(w,l,count))||a.IsDangling()||a.GetAttachedEntityCount3()==0||!(l>w&&w>0))
                        r.Flag("腰孔规格或引线与模型不符，应为 "+Caption(w,l,count)+"。",v.Name,"");
                    if(((Annotation)width.GetAnnotation()).Visible!=3||((Annotation)length.GetAnnotation()).Visible!=3)
                        r.Flag("已有腰孔组合规格，辅助宽、长尺寸应隐藏。",v.Name,"");
                    if(!r.Log.Contains(Readout(w,l,count)))r.Say(Readout(w,l,count));
                }
            }
        }
    }
}
