using System;
using System.Linq;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using SolidWorks.Interop.sldworks;
using View=SolidWorks.Interop.sldworks.View;

namespace SwDesk
{
    // Check final drawing display data, independently of the layout proposals.
    // Distances are in metres on paper. Z is a view depth, not paper clearance.
    internal sealed class PaperClearance
    {
        internal sealed class Token
        {
            internal P Origin,Along;
            internal double Width,Height;
            internal string Owner,View,Key;
        }
        sealed class Stroke
        {
            internal string Owner,Source;
            internal P A,B;
        }
        readonly List<Token> text=new List<Token>();
        readonly List<Stroke> lines=new List<Stroke>();
        readonly Dictionary<string,Box> projections=new Dictionary<string,Box>();
        readonly Box inner;
        readonly double framePad;
        readonly Report report;
        internal PaperClearance(Report value,double width=0,double height=0){
            report=value;
            framePad=Math.Min(width,height)>.32?.010:.005;
            inner=new Box(.025,framePad,width-framePad,height-framePad);
        }
        internal static Box Ink(Token item){
            P axis=item.Along,normal=new P(-axis.Y,axis.X);
            P centre=item.Origin+axis*(item.Width*.5)+normal*(item.Height*.53);
            double dx=Math.Abs(axis.X)*item.Width*.47+Math.Abs(normal.X)*item.Height*.39;
            double dy=Math.Abs(axis.Y)*item.Width*.47+Math.Abs(normal.Y)*item.Height*.39;
            return new Box(centre.X-dx,centre.Y-dy,centre.X+dx,centre.Y+dy);
        }
        static bool Real(double v){return !double.IsNaN(v)&&!double.IsInfinity(v);}
        internal static Token Printed(string raw,double[] at,double angle,double height){
            if(string.IsNullOrWhiteSpace(raw)||raw.Length>180||at==null||at.Length<2||
                !Real(at[0])||!Real(at[1])||!Real(angle)||!(height>.0003&&height<.03))return null;
            P u=new P(Math.Cos(angle),Math.Sin(angle));
            // GB templates include padding spaces in the origin of each run.
            double indent=(raw.Length-raw.TrimStart().Length)*.435;
            string visible=raw.Trim();
            double units=visible.StartsWith("<")&&visible.EndsWith(">")?.80:
                visible.Sum(c=>c=='.'||c==','?.22:c=='×'||c=='Ø'?.79:c>255?.9:.435);
            return new Token{Origin=new P(at[0],at[1])+u*(indent*height),Along=u,
                Width=Math.Max(.26,units)*height,Height=height};
        }
        static bool Clip(double start,double delta,double min,double max,ref double lower,ref double upper){
            if(Math.Abs(delta)<1e-12)return start>=min&&start<=max;
            double a=(min-start)/delta,b=(max-start)/delta;
            lower=Math.Max(lower,Math.Min(a,b));upper=Math.Min(upper,Math.Max(a,b));
            return upper>lower;
        }
        internal static bool Crosses(Token t,P a,P b){
            if(t==null)return false;
            double h=t.Height,w=t.Width;
            P axis=t.Along,normal=new P(-axis.Y,axis.X);
            P start=a-t.Origin,v=b-a;
            double low=0,high=1;
            double margin=Math.Min(w*.14,h*.11);
            // Trim glyph borders so touching an empty margin or underline is not a collision.
            return Clip(start.Dot(axis),v.Dot(axis),margin,w-margin,ref low,ref high)
                &&Clip(start.Dot(normal),v.Dot(normal),h*.22,h*.86,ref low,ref high)
                &&(high-low)*a.D2(b)>h*.16;
        }
        internal static bool Endpoints(double[] data,out P a,out P b){
            a=b=new P();
            if(data==null||data.Length!=10||!Real(data[4])||!Real(data[5])||!Real(data[7])||!Real(data[8]))return false;
            a=new P(data[4],data[5]);b=new P(data[7],data[8]);
            return a.D2(b)>1e-6;
        }
        internal void Read(DisplayData d,string view,string key,bool slot){
            if(d==null)return;
            string owner=view+"|"+key;
            try{
                int count=d.GetTextCount();
                for(int i=0;i<count;i++){
                    if(d.GetTextRefPositionAtIndex(i)!=1||d.GetTextInvertAtIndex(i)!=0)continue;
                    var t=Printed(d.GetTextAtIndex(i),Sw.Nums(d.GetTextPositionAtIndex(i)),d.GetTextAngleAtIndex(i),d.GetTextHeightAtIndex(i));
                    if(t==null)continue;
                    t.Owner=owner;t.Key=slot?"":key;t.View=view;text.Add(t);
                }
                int lineCount=d.GetLineCount();
                for(int i=0;i<lineCount;i++){
                    P a,b;
                    if(Endpoints(Sw.Nums(d.GetLineAtIndex3(i)),out a,out b))
                        lines.Add(new Stroke{Owner=owner,Source=slot?"腰孔引线":key,A=a,B=b});
                }
            }catch(COMException){
                report.Flag(view+" · 纸面线段未能完整读取，请检查标注清晰度。",view,slot?"":key);
            }
        }
        internal void SlotNotes(View v,string name){
            int number=0;
            foreach(var note in Sw.Items(v.GetNotes()).OfType<Note>()){
                if(!(note.PropertyLinkedText??"").Contains("\"×\""))continue;
                var ann=note.GetAnnotation() as Annotation;
                if(ann!=null&&ann.Visible!=3)Read(ann.GetDisplayData() as DisplayData,name,"#slot"+(++number),true);
            }
        }
        // Read outlines from every dimensioned projection. Include neighbouring
        // projections, even if a view itself has no dimensions or slot notes.
        internal void Outlines(View view,string name){
            if(report.IsAssembly)return;
            try{
                var outer=new Box(view);
                // The selection frame includes a size-dependent padding on all four sides.
                double gap=Math.Min(Math.Min(outer.W,outer.H)*.48,Math.Max(.003,(inner.H+2*framePad)*.02));
                projections[name]=outer.Grow(-gap);
                // Endpoints in a cropped detail can lie outside the circular boundary.
                // Check the clipped view using its outline and actual annotations.
                if(view.Type==(int)SolidWorks.Interop.swconst.swDrawingViewTypes_e.swDrawingDetailView)return;
                var drawingPart=view.RootDrawingComponent;
                var transform=view.ModelToViewTransform;
                if(drawingPart==null||transform==null)return;
                var matrix=Sw.Nums(transform.ArrayData);
                if(matrix.Length<13)return;
                foreach(var edge in Sw.Items(view.GetVisibleEntities2(drawingPart.Component,1)).OfType<Edge>()){
                    var curve=edge.GetCurve() as Curve;
                    if(curve==null||!curve.IsLine())continue;
                    var span=edge.GetCurveParams3();if(span==null)continue;
                    var a=Sw.Nums(span.StartPoint);var b=Sw.Nums(span.EndPoint);
                    if(a.Length<3||b.Length<3)continue;
                    lines.Add(new Stroke{Owner="",Source="模型轮廓",A=new P(a).Map(matrix),B=new P(b).Map(matrix)});
                }
            }catch(COMException){report.Flag(name+" · 未能完整核对标注与轮廓的间隙。",name,"");}
        }
        internal void Check(){
            var found=new HashSet<string>();
            foreach(var item in text){
                if(found.Contains(item.Owner))continue;
                string who=item.Key==""?item.View+" 腰孔规格":item.Key;
                Box ink=Ink(item);
                if(inner.W>0&&inner.H>0&&!ink.Inside(inner.Grow(-.0007))){
                    report.Flag(who+" 的文字接近或超出常用 GB 图框内边，请核对可打印区域。",item.View,item.Key);
                    found.Add(item.Owner);continue;
                }
                var other=projections.FirstOrDefault(p=>p.Key!=item.View&&p.Value.Overlaps(ink));
                if(other.Key!=null){
                    report.Flag(who+" 的文字进入 "+other.Key+" 的投影范围。",item.View,item.Key);
                    found.Add(item.Owner);continue;
                }
                foreach(var line in lines){
                    if(item.Owner==line.Owner||!Crosses(item,line.A,line.B))continue;
                    report.Flag(who+" 的文字可能被"+line.Source+"穿过。请调整标注位置后检查打印效果。",item.View,item.Key);
                    found.Add(item.Owner);break;
                }
            }
        }
    }
}
