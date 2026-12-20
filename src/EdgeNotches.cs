using System;
using System.Linq;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;
using View = SolidWorks.Interop.sldworks.View;

namespace SwDesk
{
    // Semicircular cut-outs and open U slots in a straight sheet edge.
    // Both skins must belong to outer loops on the formed solid.
    internal static class EdgeNotches
    {
        const double E=1e-7, Angle=1e-5;
        static bool Near(P a,P b){return (a-b).Norm<E;}
        static bool Pair(P a,P b,P u,P v){return Near(a,u)&&Near(b,v)||Near(a,v)&&Near(b,u);}
        static string Mm(double x){return Sw.F(1000*x);}

        internal sealed class Cut
        {
            internal Seg Front,Back;  // real edges in model coordinates
            internal P Inward;
            internal bool Slot,Seen,Radius,Located,Width,Depth,Ambiguous;
            internal string ViewName="";
            internal P Center {get{return (Front.C+Back.C)*.5;}}
            internal string Id {get{return "edge-half:"+Details.Key(Center.X)+","+Details.Key(Center.Y)+","+Details.Key(Center.Z)+"/"+Details.Key(Front.R);}}
            internal string Description {get{return (Slot?"开边 U 槽宽 "+Mm(Front.R*2):"半圆开边缺口 R"+Mm(Front.R))+
                "，圆弧中心 ("+Mm(Center.X)+", "+Mm(Center.Y)+", "+Mm(Center.Z)+") mm";}}
            internal string Missing {
                get {
                    if(Ambiguous)return "无法确认半圆弧方向，请核查凹凸及开口形状";
                    if(!Seen)return Slot?"未核实开边 U 槽真形、两侧直壁及开口基准":"缺少可见的真形半圆及两端共线直边";
                    if(Slot){
                        var missing=new List<string>();
                        if(!Width)missing.Add("两直壁间宽度");
                        if(!Located)missing.Add("圆心沿开口直边的定位");
                        if(!Depth)missing.Add("开口至槽底的纵深");
                        return missing.Count==0?"":"未核实"+String.Join("、",missing);
                    }
                    if(!Radius&&!Located)return "未核实关联半径和圆心定位";
                    if(!Radius)return "未核实关联半径";
                    return Located?"":"未核实圆心沿开口直边的定位";
                }
            }
            internal void Observe(Proof proof)
            {
                if(proof==Proof.Radius)Radius=true;
                if(proof==Proof.Center)Located=true;
                if(proof==Proof.Width)Width=true;
                if(proof==Proof.Depth)Depth=true;
            }
        }

        // For each of the four edges of the cylindrical wall, Axis denotes
        // the outward normal of the neighbouring planar face (not a curve
        // parameter direction). At a plain half-round the two short edges
        // share an end-face normal. At a U they face each other across the cut.
        static bool Spans(Seg line,P origin,P delta){return Pair(line.A,line.B,origin,origin+delta);}
        internal static Cut Shape(Seg a,Seg b,Seg l,Seg r,P tipA,P tipB,double t)
        {
            if(!(t>E)||a==null||b==null||l==null||r==null||!a.Semi||!b.Semi||!l.Line||!r.Line||
                a.R<=E||Math.Abs(a.R-b.R)>E||Math.Abs(a.Axis.Norm-1)>Angle||Math.Abs(l.Axis.Norm-1)>Angle||
                (a.Axis+b.Axis).Norm>Angle||Math.Abs(a.Axis.Dot(l.Axis))>Angle)return null;
            P delta=a.Axis*(-t),chord=(a.B-a.A).Unit;
            if(!Near(a.C+delta,b.C)||!Pair(a.A+delta,a.B+delta,b.A,b.B)||
                !Near(a.Middle,a.C)||Math.Abs((a.A-a.B).Norm-2*a.R)>E||
                Math.Abs(chord.Dot(a.Axis))>Angle)return null;
            if(Spans(r,a.A,delta)){Seg swap=r;r=l;l=swap;}
            if(!Spans(l,a.A,delta)||!Spans(r,a.B,delta))return null;
            bool slot=(l.Axis-chord).Norm<Angle&&(r.Axis+chord).Norm<Angle;
            if(!slot&&((l.Axis-r.Axis).Norm>Angle||Math.Abs(chord.Dot(l.Axis))>Angle))return null;
            P inside=slot?(tipA-a.C).Unit:l.Axis*(-1);
            if(Math.Abs(inside.Dot(chord))>Angle||Math.Abs(inside.Dot(a.Axis))>Angle)return null;
            // A convex tongue has exactly the same centre, chord and radius.
            // Its trimmed arc is *away* from material, on the other half.
            if(!Near(a.C+inside*a.R,tipA)||!Near(b.C+inside*b.R,tipB))return null;
            return new Cut{Front=a,Back=b,Inward=inside,Slot=slot};
        }

        static Seg Read(Edge e)
        {
            Curve c=e.GetCurve() as Curve;
            if(c==null)return null;
            bool circle=c.IsCircle();
            if(!circle&&!c.IsLine())return null;
            var cp=e.GetCurveParams3();
            if(cp==null)return null;
            double[] first=Sw.Nums(cp.StartPoint),last=Sw.Nums(cp.EndPoint);
            if(first.Length<3||last.Length<3)return null;
            var piece=new Seg{Edge=e,A=new P(first),B=new P(last),Line=!circle,Circle=circle};
            if(!circle)return piece;
            double[] values=Sw.Nums(c.CircleParams);
            if(values.Length<7)return null;
            piece.C=new P(values);piece.R=values[6];piece.Front=true;
            piece.Sweep=Math.Abs(cp.UMaxValue-cp.UMinValue);
            return piece;
        }
        static bool Plane(Seg s)
        {
            foreach(CoEdge co in Sw.Items(s.Edge.GetCoEdges()).OfType<CoEdge>()){
                var loop=co.GetLoop() as Loop2;
                if(loop==null||!loop.IsOuter())continue;
                var f=loop.GetFace() as Face2;
                var surface=f==null?null:f.GetSurface() as Surface;
                if(surface==null||!surface.IsPlane())continue;
                var normal=Sw.Nums(f.Normal);
                if(normal.Length<3)continue;
                s.Axis=new P(normal).Unit;return true;
            }
            return false;
        }
        static P Tip(Seg s,P inside)
        {
            P q=s.C+inside*s.R;
            double[] point=Sw.Nums(s.Edge.GetClosestPointOn(q.X,q.Y,q.Z));
            return point.Length<3?s.A:new P(point);
        }
        static Cut Identify(Face2 wall,double t)
        {
            if(wall.GetEdgeCount()!=4)return null;
            var pieces=new List<Seg>();
            foreach(Edge e in Sw.Items(wall.GetEdges()).OfType<Edge>()){
                Seg s=Read(e);
                if(s==null||s.Circle&&!s.Semi||s.Line&&Math.Abs((s.A-s.B).Norm-t)>E)return null;
                pieces.Add(s);
            }
            var arcs=pieces.Where(s=>s.Semi).ToArray();
            var lips=pieces.Where(s=>s.Line).ToArray();
            if(arcs.Length!=2||lips.Length!=2||!pieces.All(Plane))return null;
            // A bend relief can also have a half-round end. Do not let a
            // bend-owned relief substitute for a machined open notch.
            Feature owner=wall.GetFeature() as Feature;
            if(owner!=null&&BendOwner(owner.GetTypeName2()))return null;
            P inward=lips[0].Axis*(-1);
            if((lips[0].Axis+lips[1].Axis).Norm<Angle){
                P n=arcs[0].Axis,d=(arcs[0].B-arcs[0].A).Unit;
                inward=new P(n.Y*d.Z-n.Z*d.Y,n.Z*d.X-n.X*d.Z,n.X*d.Y-n.Y*d.X).Unit;
                if(!Near(Tip(arcs[0],inward),arcs[0].C+inward*arcs[0].R))inward=inward*(-1);
            }
            var cut=Shape(arcs[0],arcs[1],lips[0],lips[1],Tip(arcs[0],inward),Tip(arcs[1],inward),t);
            if(cut==null||Bends.IsBendFace(wall,t*1000))return null;
            // Fail closed if a provider gives points on the untrimmed circle.
            // For a genuine half-round only ONE of the two tips is on the edge.
            cut.Ambiguous=arcs.Any(a=>Near(Tip(a,inward*(-1)),a.C-inward*a.R));
            return cut;
        }
        internal static bool BendOwner(string kind)
        {
            return Sw.Eq(kind,"OneBend")||Sw.Eq(kind,"SketchBend")||Sw.Eq(kind,"Hem");
        }
        static bool Cylinder(Face2 face)
        {
            Surface s=face.GetSurface() as Surface;return s!=null&&s.IsCylinder();
        }

        internal sealed class Projection
        {
            internal Cut Cut;
            internal Seg Arc,Datum,Left,Right,Mouth;
            internal P Inside;
            internal bool X;
            internal bool High {get{return Inside.At(!X)<0;}}
            internal double Distance {get{return Math.Abs(Arc.C.At(X)-Datum.Middle.At(X));}}
            internal double Depth {get{return (Arc.C-Mouth.Middle).Dot(Inside)+Arc.R;}}
        }
        static bool SameInView(Seg real,Seg seen,double[] m)
        {
            return real!=null&&seen!=null&&real.Line==seen.Line&&
                Pair(real.A.Map(m),real.B.Map(m),seen.A,seen.B)&&
                (real.Line||real.Semi&&seen.Semi&&Near(real.C.Map(m),seen.C)&&Math.Abs(real.R*m[12]-seen.R)<E);
        }
        static Seg Rim(IEnumerable<Seg> lines,P end,bool x,int sign)
        {
            return lines.FirstOrDefault(l=>l.Flat(!x)&&Math.Abs(l.A.Z-l.B.Z)<E&&
                (Near(l.A,end)&&sign*(l.B.At(x)-end.At(x))>E||Near(l.B,end)&&sign*(l.A.At(x)-end.At(x))>E));
        }
        static P Other(Seg s,P at){return Near(s.A,at)?s.B:s.A;}
        static bool Turn(IEnumerable<Seg> edges,P at,P travel,P depart,out P end)
        {
            // Quarter-circle tangent at both ends, on this skin. Merely
            // matching the nominal R would also pick all four outer corners.
            foreach(var s in edges.Where(e=>e.Circle&&e.Front&&Math.Abs(e.Sweep-Math.PI/2)<Angle)){
                if(!Near(s.C,at+depart*s.R)||!Pair(s.A,s.B,at,s.C+travel*s.R))continue;
                end=s.C+travel*s.R;return true;
            }
            end=at;return false;
        }
        static Seg Mouth(IList<Seg> edges,P corner,P inside,bool x,int sign,out P far)
        {
            P outwards=x?new P(sign,0):new P(0,sign);
            var line=Rim(edges,corner,x,sign);
            if(line==null&&Turn(edges,corner,inside*(-1),outwards,out corner))
                line=Rim(edges,corner,x,sign);
            far=line==null?corner:Other(line,corner);
            return line;
        }

        // For a formed panel use the end of the actual lip, then look at the
        // adjacent long side. Prefer its skin edge, or the OUTSIDE of a proven
        // thickness pair on the folded wall. A remote ear is never a fallback.
        internal static Seg Datum(IEnumerable<Seg> lines,P lip,P inside,bool x,double gauge)
        {
            double limit=gauge*3;
            var nearby=lines.Where(l=>l.Flat(x)&&Math.Abs(l.A.Z-l.B.Z)<E&&l.Len>=2*gauge-E&&
                Math.Abs(l.Middle.At(x)-lip.At(x))<=limit+E&&
                Math.Min(Math.Abs(l.A.At(!x)-lip.At(!x)),Math.Abs(l.B.At(!x)-lip.At(!x)))<=limit+E&&
                (l.Middle-lip).Dot(inside)>E).ToList();
            var straight=nearby.FirstOrDefault(l=>Near(l.A,lip)||Near(l.B,lip));
            if(straight!=null)return straight;
            P corner;
            if(Turn(lines,lip,x?new P(-1,0):new P(0,-1),inside,out corner)){
                Seg side=Rim(lines,corner,!x,inside.At(!x)>0?1:-1);
                if(side!=null&&side.Len>=2*gauge-E)return side;
            }
            P step=x?new P(gauge,0):new P(0,gauge);
            var pairs=nearby.Where(l=>l.Middle.At(x)<lip.At(x)-E&&
                nearby.Any(v=>v!=l&&Pair(l.A+step,l.B+step,v.A,v.B))).ToList();
            if(pairs.Count==0||pairs.Any(l=>Math.Abs(l.Middle.At(x)-pairs[0].Middle.At(x))>E))return null;
            return pairs.OrderByDescending(l=>l.Len).First();
        }

        internal static Projection Project(Cut cut,Seg arc,IList<Seg> edges,double[] m,double t)
        {
            if(cut.Ambiguous||!arc.Semi||Math.Abs(cut.Front.Axis.Map(m,true).Z)<1-1e-10||
                !(SameInView(cut.Front,arc,m)||SameInView(cut.Back,arc,m)))return null;
            P inside=cut.Inward.Map(m,true).Unit;
            bool x=Math.Abs(inside.X)<Angle;
            if(Math.Abs(inside.Z)>Angle||!x&&Math.Abs(inside.Y)>Angle)return null;
            P lo=arc.A.At(x)<arc.B.At(x)?arc.A:arc.B,hi=Near(arc.A,lo)?arc.B:arc.A;
            if(cut.Slot){
                int outward=inside.At(!x)>0?-1:1;
                Seg low=Rim(edges,lo,!x,outward),high=Rim(edges,hi,!x,outward);
                if(low==null||high==null||Math.Abs(low.Len-high.Len)>E)return null;
                P a,b;
                var lower=Mouth(edges,Other(low,lo),inside,x,-1,out a);
                var upper=Mouth(edges,Other(high,hi),inside,x,1,out b);
                if(lower==null||upper==null||Math.Abs(a.At(!x)-b.At(!x))>E)return null;
                return new Projection{Cut=cut,Arc=arc,Inside=inside,X=x,Datum=Datum(edges,a,inside,x,t*m[12]),
                    Left=low,Right=high,Mouth=lower};
            }
            var left=Rim(edges,lo,x,-1);
            if(left==null||Rim(edges,hi,x,1)==null)return null;
            P start=Near(left.A,lo)?left.B:left.A;
            var datum=Datum(edges,start,inside,x,t*m[12]);
            return new Projection{Cut=cut,Arc=arc,Inside=inside,X=x,Datum=datum};
        }

        internal enum Proof { None, Radius, Center, Width, Depth }
        internal static Proof Verify(Projection q,int type,double value,Seg[] attached,double[] matrix)
        {
            if(q==null||attached==null)return Proof.None;
            bool across=type==2||type==(q.X?11:12);
            if(q.Cut.Slot&&across&&attached.Length==2&&Maker.Match(value,2*q.Cut.Front.R)&&
                attached.Any(e=>SameInView(e,q.Left,matrix))&&attached.Any(e=>SameInView(e,q.Right,matrix)))return Proof.Width;
            if(!attached.Any(e=>SameInView(e,q.Arc,matrix)))return Proof.None;
            if(!q.Cut.Slot&&type==5&&attached.Length==1&&Maker.Match(value,q.Cut.Front.R))return Proof.Radius;
            if(q.Cut.Slot&&attached.Length==2&&(type==2||type==(q.X?12:11))&&
                attached.Any(e=>SameInView(e,q.Mouth,matrix))&&Maker.Match(value,q.Depth/matrix[12]))return Proof.Depth;
            if(q.Datum!=null&&attached.Length==2&&across&&
                attached.Any(e=>SameInView(e,q.Datum,matrix))&&Maker.Match(value,q.Distance/matrix[12]))return Proof.Center;
            return Proof.None;
        }
        // Cache only plain model geometry within this view. Re-reading all
        // attached entities once for every cut makes large sheets very slow.
        sealed class Witness
        {
            internal int Type;
            internal bool Extreme;
            internal double Value;
            internal Seg[] Edges;
            internal Proof Proves(Projection q,double[] matrix)
            {
                var proof=Verify(q,Type,Value,Edges,matrix);
                return proof==Proof.Center&&Extreme?Proof.None:proof;
            }
        }
        static Witness Inspect(DisplayDimension d)
        {
            int kind=d.Type2;
            if(kind!=2&&kind!=5&&kind!=11&&kind!=12)return null;
            var a=d.GetAnnotation() as Annotation;
            if(a==null||a.Visible==3||a.IsDangling()||d.GetOverride()||!d.ShowDimensionValue||d.ShowParenthesis)return null;
            var sources=Sw.Items(a.GetAttachedEntities3());
            if(sources.Length==0||sources.Length>2||sources.Any(s=>!(s is Edge)))return null;
            var edges=sources.Cast<Edge>().Select(Read).ToArray();
            if(edges.Any(e=>e==null||!e.Line&&!e.Semi))return null;
            var dim=d.GetDimension2(0);
            bool extreme=kind!=5&&edges.Any(e=>e.Semi)&&(dim.GetArcEndCondition(1)>1||dim.GetArcEndCondition(2)>1);
            return new Witness{Type=kind,Value=dim.SystemValue,Edges=edges,Extreme=extreme};
        }
        static bool Keep(Maker m,Profile p,Projection q,DisplayDimension d,Proof expected)
        {
            if(d==null)return false;
            bool valid=false;
            try{
                Witness witness=Inspect(d);
                valid=witness!=null&&witness.Proves(q,p.M)==expected;
                return valid;
            }finally{
                if(!valid){m.Remove(d);m.Latest=null;}
            }
        }

        static P? Arrow(Maker m,Profile p,Projection q)
        {
            // Aim into the actual half of the circle, on the side away from
            // the datum extension. Keep text off the opposite lip and holes.
            P side=q.X?new P(1,0):new P(0,1);
            foreach(double offset in new[]{.014,.010,.019})foreach(double angle in new[]{40,60,28})
            foreach(int sign in new[]{1,-1}){
                double rad=angle*Math.PI/180;
                P ray=q.Inside*Math.Cos(rad)+side*(sign*Math.Sin(rad));
                P at=q.Arc.C+ray*(q.Arc.R+offset);
                Box text=new Box(at.X-.006,at.Y-.006,at.X+.006,at.Y+.006);
                if(!text.Inside(m.Page.Bounds)||text.Overlaps(m.Page.Title)||m.LeaderSpaces.Any(b=>b.Overlaps(text))||
                    m.Profiles.Any(pr=>pr!=p&&pr.Physical.Overlaps(text))||m.Extensions.Any(l=>Leaders.Distance(at,l.A,l.B)<.006)||
                    p.Edges.Any(s=>s!=q.Arc&&Leaders.Clearance(at,s)<.006))continue;
                m.LeaderSpaces.Add(text);return at;
            }
            return null;
        }
        static void Slot(Maker m,Profile p,Projection q,Ref end)
        {
            // Use the actual parallel sides for width and the farthest point
            // of the closed end for depth. Do not create a redundant R=width/2.
            bool x=q.X;
            double low=q.Left.Middle.At(x),high=q.Right.Middle.At(x);
            bool internalLine=q.Left.Len>=.010&&high-low>=.006;
            double pos=internalLine?q.Left.Middle.At(!x):m.Lane(p,x,q.High);
            double middle=(low+high)*.5;
            if(high-low<.024||internalLine)middle=high+.010;
            P text=x?new P(middle,pos):new P(pos,middle);
            var size=m.Make(p,q.Left.Link,q.Right.Link,x?11:12,text,q.Cut.Front.R*2);
            if(Keep(m,p,q,size,Proof.Width)){
                q.Cut.Width=true;
                if(!internalLine)m.Taken(p,x,q.High);
                Leaders.Occupied(m,Leaders.Span(x,low,high,pos));
            }
            double lane=m.Lane(p,!x,false);
            double from=q.Mouth.Middle.At(!x),to=(q.Arc.C+q.Inside*q.Arc.R).At(!x);
            middle=(from+to)*.5;
            text=x?new P(lane,middle):new P(middle,lane);
            end.ExtremeArc=true;
            DisplayDimension depth=m.Make(p,q.Mouth.Link,end,x?12:11,text,q.Depth/p.S);
            if(depth==null)depth=m.Make(p,end,q.Mouth.Link,x?12:11,text,q.Depth/p.S);
            if(Keep(m,p,q,depth,Proof.Depth)){
                q.Cut.Depth=true;
                m.Taken(p,!x,false);
                Leaders.Occupied(m,Leaders.Span(!x,from,to,lane));
            }
        }
        static void Create(Maker m,Profile p,Projection q)
        {
            Cut cut=q.Cut;
            if(!m.Witnessed.Add(cut.Id))return;
            m.R.Notches++;cut.ViewName=p.Name;cut.Seen=true;
            var arc=new Ref(q.Arc.Edge,q.Arc.C+q.Inside*q.Arc.R);
            if(q.Datum!=null){
                double a=q.Datum.Middle.At(q.X),b=q.Arc.C.At(q.X),lane=m.Lane(p,q.X,q.High);
                P text=q.X?new P((a+b)*.5,lane):new P(lane,(a+b)*.5);
                var d=m.Make(p,q.Datum.Link,arc,q.X?11:12,text,q.Distance/p.S);
                if(Keep(m,p,q,d,Proof.Center)){
                    cut.Located=true;
                    m.Taken(p,q.X,q.High);
                    Leaders.Occupied(m,Leaders.Span(q.X,a,b,lane));
                }
            }
            if(cut.Slot)Slot(m,p,q,arc);
            else{
                P? target=Arrow(m,p,q);
                if(target.HasValue)cut.Radius=Keep(m,p,q,m.Make(p,arc,null,5,target.Value,cut.Front.R),Proof.Radius);
            }
            if(cut.Missing!="")m.R.Flag(p.Name+" · "+cut.Description+" · "+cut.Missing+"。",p.Name,"");
            else m.R.Say(p.Name+" · "+cut.Description+"，圆心基准距 "+Mm(q.Distance/p.S)+
                (cut.Slot?"，纵深 "+Mm(q.Depth/p.S):"")+" mm。");
        }
        internal static void Apply(Maker m,Profile p,double t)
        {
            if(!(t>E))return;
            foreach(Seg arc in p.Edges.Where(e=>e.Semi)){
                try{
                    var wall=Sw.Items(arc.Edge.GetTwoAdjacentFaces2()).OfType<Face2>().FirstOrDefault(Cylinder);
                    if(wall==null)continue;
                    Cut cut=Identify(wall,t);
                    if(cut==null)continue;
                    var q=Project(cut,arc,p.Edges,p.M,t);
                    if(q!=null)Create(m,p,q);
                }catch(COMException){m.R.Flag(p.Name+" · 未能核实半圆开边轮廓与真实尺寸关联。",p.Name,"");}
            }
        }

        // Rebuild the inventory from the current solid, not the annotations
        // or the generation log. A hidden or deleted dimension contributes no
        // proof, even if an unrelated hole has the identical nominal diameter.
        internal static void Check(ModelDoc2 source,ModelDoc2 drawing,Report r)
        {
            if(source==null||drawing==null||r==null||source.GetType()!=1||drawing.GetType()!=3)return;
            try{
                double t=r.Info==null?0:(r.Info.Thickness??0)*.001;
                if(!(t>E)||source.GetBendState()==(int)swSMBendState_e.swSMBendStateFlattened)return;
                string config=Sw.Config(source),path=source.GetPathName();
                if(!string.IsNullOrEmpty(r.Configuration)&&!Sw.Eq(config,r.Configuration))return;
                var bodies=Sw.Items(((PartDoc)source).GetBodies2(0,false)).OfType<Body2>().ToArray();
                if(bodies.Length!=1||!bodies[0].IsSheetMetal())return;
                var cuts=new List<Cut>();
                foreach(Face2 wall in Sw.Items(bodies[0].GetFaces()).OfType<Face2>().Where(Cylinder)){
                    Cut cut=Identify(wall,t);if(cut!=null)cuts.Add(cut);
                }
                if(cuts.Count==0)return;
                r.Notches=Math.Max(r.Notches,cuts.Count);
                foreach(View v in Sw.Views(drawing)){
                    if(v.IsFlatPatternView()||!Sw.Eq(config,Sw.ModelConfig(v))||!Sw.Eq(path,Sw.ModelPath(v)))continue;
                    double[] matrix=Sw.Nums(v.ModelToViewTransform.ArrayData);
                    if(matrix.Length<13||!cuts.Any(c=>Math.Abs(c.Front.Axis.Map(matrix,true).Z)>1-1e-10))continue;
                    var p=new Profile(source,v,r);
                    var dims=new List<Witness>();
                    foreach(DisplayDimension dim in Audit.Dims(v)){
                        try{
                            var witness=Inspect(dim);
                            if(witness!=null)dims.Add(witness);
                        }catch(COMException){r.Flag(p.Name+" · 有尺寸关联不可读，请核查开边缺口。",p.Name,"");}
                    }
                    foreach(Cut cut in cuts)foreach(Seg arc in p.Edges.Where(s=>s.Semi)){
                        Projection q=Project(cut,arc,p.Edges,p.M,t);
                        if(q==null)continue;
                        cut.ViewName=p.Name;cut.Seen=true;
                        foreach(var dim in dims)cut.Observe(dim.Proves(q,p.M));
                    }
                }
                foreach(Cut cut in cuts.Where(c=>c.Missing!=""))
                    r.Flag(cut.ViewName+" · "+cut.Description+" · "+cut.Missing+"。",cut.ViewName,"");
                r.Say("开边缺口复核 · 半圆 "+cuts.Count(c=>!c.Slot)+" 处、U 槽 "+cuts.Count(c=>c.Slot)+
                    " 处，关联标注核实 "+cuts.Count(c=>c.Missing=="")+"/"+cuts.Count+"。");
            }catch(COMException ex){r.Warn("开边缺口复核 · 未完成实体或视图关联检查，需手工核查。"+ex.Message);}
            catch(InvalidCastException){r.Warn("开边缺口复核 · 未能识别特征拓扑，请核对加工缺口。");}
        }
    }
}
