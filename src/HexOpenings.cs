using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;
using View = SolidWorks.Interop.sldworks.View;

namespace SwDesk
{
    // All solid topology uses model metres. Only after both rims and the six
    // intervening planar walls have been checked is the opening projected.
    internal static class HexOpenings
    {
        const double E = 0.0000001;
        const string Label = "正六边形 ";
        static bool Same(P a,P b) { return (a-b).Norm<E; }
        static bool Real(double n) { return !double.IsNaN(n)&&!double.IsInfinity(n); }
        static string Mm(double m) { return Sw.F(m*1000); }
        static string Point(P p) { return "("+Mm(p.X)+", "+Mm(p.Y)+", "+Mm(p.Z)+") mm"; }

        internal sealed class Line
        {
            internal Edge Edge;
            internal P A,B;
            internal P Mid {get{return (A+B)*.5;}}
            internal P Unit {get{return (B-A).Unit;}}
            internal bool Joins(P a,P b){return Same(A,a)&&Same(B,b)||Same(A,b)&&Same(B,a);}
            internal bool Is(Line l){return l!=null&&Joins(l.A,l.B);}
        }
        internal sealed class Rim
        {
            internal Line[] Sides;
            internal P Normal,Center;
            internal double Width;
            internal Face2 Face;
            internal bool Owns(Line l){return Sides.Any(e=>e.Is(l));}
            internal bool Corner(P p){return Sides.Count(e=>Same(e.A,p)||Same(e.B,p))==2;}
        }
        // A count of six or equal sides alone also accepts many irregular shapes.
        // On one plane six distinct vertices on a common circumscribed circle,
        // each joined twice by one-radius chords, form the regular hexagon.
        internal static Rim Identify(Line[] sides,P normal)
        {
            if(sides==null||sides.Length!=6||sides.Any(e=>e==null)||!(normal.Norm>.99))return null;
            P center=sides.Aggregate(new P(),(sum,s)=>sum+s.A+s.B)*(1.0/12);
            double radius=(sides[0].A-center).Norm;
            if(!(radius>10*E)||!Real(radius))return null;
            normal=normal.Unit;
            var vertices=new List<P>();
            foreach(var edge in sides){
                if(!(Math.Abs((edge.A-edge.B).Norm-radius)<E)||sides.Count(e=>edge.Is(e))!=1)return null;
                foreach(var v in new[]{edge.A,edge.B}){
                    if(!(Math.Abs((v-center).Norm-radius)<E)||!(Math.Abs((v-center).Dot(normal))<E))return null;
                    if(!vertices.Any(p=>Same(p,v)))vertices.Add(v);
                }
            }
            var rim=new Rim{Sides=sides,Center=center,Normal=normal,Width=radius*Math.Sqrt(3)};
            if(vertices.Count!=6||vertices.Any(v=>!rim.Corner(v)))return null;
            foreach(var edge in sides){
                var far=sides.Where(e=>e.Joins(center*2-edge.A,center*2-edge.B)).ToArray();
                if(far.Length!=1||Math.Abs((far[0].Mid-edge.Mid).Norm-rim.Width)>=E)return null;
            }
            return rim;
        }
        static Line Read(Edge e)
        {
            if(e==null)return null;
            var c=e.GetCurve() as Curve;if(c==null||!c.IsLine())return null;
            var ends=e.GetCurveParams3();if(ends==null)return null;
            var a=Sw.Nums(ends.StartPoint);var b=Sw.Nums(ends.EndPoint);
            if(a.Length<3||b.Length<3)return null;
            var line=new Line{A=new P(a),B=new P(b),Edge=e};
            return (line.B-line.A).Norm>E?line:null;
        }
        static Rim ReadRing(Loop2 loop,P normal)
        {
            if(loop==null||loop.IsOuter()||loop.GetEdgeCount()!=6)return null;
            return Identify(Sw.Items(loop.GetEdges()).OfType<Edge>().Select(Read).ToArray(),normal);
        }
        // Coverage calls this only on an inner loop of a plane. Even an unmatched
        // hexagonal recess is reported by Check, never silently counted as through.
        internal static bool Handles(Loop2 loop,P normal) {return ReadRing(loop,normal)!=null;}
        internal static bool Opposite(Rim front,Rim back,double gauge)
        {
            if(front==null||back==null||(front.Normal+back.Normal).Norm>1e-6||!Real(gauge)||gauge<0)return false;
            P shift=back.Center-front.Center;
            double depth=-shift.Dot(front.Normal);
            if(!(depth>E)||gauge>0&&Math.Abs(depth-gauge)>E||!Same(shift,front.Normal*(-depth)))return false;
            return front.Sides.All(line=>back.Sides.Any(end=>end.Joins(line.A+shift,line.B+shift)));
        }
        internal static bool Wall(Line edge,P shift,P inward,P normal,Line[] boundary)
        {
            if(boundary==null||boundary.Length!=4||boundary.Any(e=>e==null)||
                !(normal.Unit.Dot(inward.Unit)>1-1e-9))return false;
            return boundary.Any(e=>e.Is(edge))&&boundary.Any(e=>e.Joins(edge.A+shift,edge.B+shift))
                &&boundary.Any(e=>e.Joins(edge.A,edge.A+shift))&&boundary.Any(e=>e.Joins(edge.B,edge.B+shift));
        }
        static bool SharedWalls(Rim front,Rim back)
        {
            // Two opposing blind pockets, tapers, split walls and interrupted
            // bores must not be joined merely because their silhouettes agree.
            foreach(var edge in front.Sides){
                int hits=0;
                foreach(Face2 face in Sw.Items(edge.Edge.GetTwoAdjacentFaces2()).OfType<Face2>()){
                    var surface=face.GetSurface() as Surface;
                    if(surface==null||!surface.IsPlane()||face.GetLoopCount()!=1)continue;
                    var n=Sw.Nums(face.Normal);
                    if(n.Length<3||Math.Abs(new P(n).Dot(front.Normal))>1e-6)continue;
                    if(Wall(edge,back.Center-front.Center,front.Center-edge.Mid,new P(n),
                        Sw.Items(face.GetEdges()).OfType<Edge>().Select(Read).ToArray()))hits++;
                }
                if(hits!=1)return false;
            }
            return true;
        }
        sealed class Hole {internal Rim Front,Back;}
        static List<Hole> Inventory(Body2 body,double thickness,Report report)
        {
            var rims=new List<Rim>();
            foreach(Face2 f in Sw.Items(body.GetFaces()).OfType<Face2>()){
                if(f.GetLoopCount()<2)continue;
                var s=f.GetSurface() as Surface;if(s==null||!s.IsPlane())continue;
                var n=Sw.Nums(f.Normal);if(n.Length<3)continue;
                foreach(Loop2 loop in Sw.Items(f.GetLoops()).OfType<Loop2>()){
                    Rim rim=ReadRing(loop,new P(n));if(rim==null)continue;
                    rim.Face=f;rims.Add(rim);
                }
            }
            var holes=new List<Hole>();
            var used=new HashSet<Rim>();
            foreach(var rim in rims){
                if(!used.Add(rim))continue;
                var exits=rims.Where(e=>!used.Contains(e)&&Opposite(rim,e,thickness)&&SharedWalls(rim,e)).Take(2).ToList();
                if(exits.Count!=1){
                    if(report!=null)report.Warn("正六边形内环，中心 "+Point(rim.Center)+"，对边 "+Mm(rim.Width)+
                        " mm。未核实两端及六面贯穿，请确认是否为凹槽、台阶或局部开口。");
                    continue;
                }
                used.Add(exits[0]);holes.Add(new Hole{Front=rim,Back=exits[0]});
            }
            return holes;
        }
        static Line[] Outside(Rim rim)
        {
            return Sw.Items(rim.Face.GetLoops()).OfType<Loop2>().Where(l=>l.IsOuter())
                .SelectMany(l=>Sw.Items(l.GetEdges()).OfType<Edge>()).Select(Read).Where(l=>l!=null).ToArray();
        }
        static bool Projection(ModelDoc2 source,Report report,out Body2 body,out double gauge)
        {
            body=null;gauge=0;
            if(source==null||source.GetType()!=1)return false;
            var part=(PartDoc)source;if(part.IsWeldment())return false;
            if(!String.IsNullOrEmpty(report.Configuration)&&!Sw.Eq(report.Configuration,Sw.Config(source)))return false;
            var all=Sw.Items(part.GetBodies2(0,false)).OfType<Body2>().ToArray();
            if(all.Length!=1)return false;
            body=all[0];
            if(body.IsSheetMetal()){
                if(source.GetBendState()==(int)swSMBendState_e.swSMBendStateFlattened)return false;
                gauge=report.Info==null?0:(report.Info.Thickness??0)*.001;
                if(!(gauge>E)||!Real(gauge))return false;
            }
            return true;
        }
        static Seg Projected(Profile p,Line edge)
        {
            P a=p.Map(edge.A),b=p.Map(edge.B);
            double eps=p.S*E;
            return p.Edges.FirstOrDefault(e=>e.Line&&
                ((e.A-a).Norm<eps&&(e.B-b).Norm<eps||(e.A-b).Norm<eps&&(e.B-a).Norm<eps));
        }

        // X and Y are both tied to one real model vertex. There is no fixed
        // drawing-sketch point at the computed centre. The two datum edges must
        // be on the SAME face as the opening, at its two outer support planes.
        internal sealed class Placement
        {
            internal Seg DatumX,DatumY;
            internal bool Right,Top;
            internal P Vertex;
        }
        internal static Placement Locate(Seg[] sides,Seg[] outer,P center,Box bounds,double scale)
        {
            var xs=outer.Where(e=>e.Flat(true)&&Math.Abs(e.A.Z-center.Z)<scale*E&&Math.Abs(e.B.Z-center.Z)<scale*E&&
                Math.Min(Math.Abs(e.A.X-bounds.L),Math.Abs(e.A.X-bounds.R))<scale*E).ToArray();
            var ys=outer.Where(e=>e.Flat(false)&&Math.Abs(e.A.Z-center.Z)<scale*E&&Math.Abs(e.B.Z-center.Z)<scale*E&&
                Math.Min(Math.Abs(e.A.Y-bounds.B),Math.Abs(e.A.Y-bounds.T))<scale*E).ToArray();
            Placement best=null;double score=double.MaxValue;
            foreach(var x in xs)foreach(var y in ys){
                P d=new P(x.A.X,y.A.Y,center.Z);
                bool right=d.X>center.X,top=d.Y>center.Y;
                P aim=new P(right?1:-1,top?1:-1);
                P v=sides.SelectMany(s=>new[]{s.A,s.B}).OrderByDescending(q=>(q-center).Dot(aim)).ThenBy(q=>q.X).First();
                if((d.X-v.X)*aim.X<=E*scale||(d.Y-v.Y)*aim.Y<=E*scale)continue;
                double gap=Math.Min(x.A.D2(d),x.B.D2(d))+Math.Min(y.A.D2(d),y.B.D2(d));
                double cost=gap*2+Math.Abs(center.X-d.X)+Math.Abs(center.Y-d.Y);
                if(cost>=score)continue;
                score=cost;
                best=new Placement{DatumX=x,DatumY=y,Right=right,Top=top,Vertex=v};
            }
            return best;
        }
        static Ref RealVertex(Profile p,Seg[] sides,P target)
        {
            foreach(var edge in sides.Where(e=>e.A.D2(target)<E*p.S||e.B.D2(target)<E*p.S))
                foreach(Vertex v in new[]{edge.Edge.GetStartVertex(),edge.Edge.GetEndVertex()}.OfType<Vertex>()){
                    var position=Sw.Nums(v.GetPoint());
                    if(position.Length>=3&&(p.Map(new P(position))-target).Norm<E*p.S)return new Ref(v,target);
                }
            return null;
        }
        static bool Room(Maker m,Profile p,P t,double w=.009,double h=.004)
        {
            var box=new Box(t.X-w,t.Y-h,t.X+w,t.Y+h);
            return box.Inside(m.Page.Bounds)&&!box.Overlaps(m.Page.Title)&&
                !m.Profiles.Any(other=>other!=p&&box.Overlaps(other.Outline))&&
                !m.LeaderSpaces.Any(b=>b.Overlaps(box));
        }
        static bool Coordinate(Maker m,Profile p,Placement plan,Ref vertex,bool x)
        {
            if(vertex==null)return false;
            Seg datum=x?plan.DatumX:plan.DatumY;
            bool high=x?plan.Top:plan.Right,fromPositive=x?plan.Right:plan.Top;
            double a=datum.Middle.At(x),b=vertex.Pos.At(x),span=Math.Abs(a-b);
            double mid=(a+b)*.5;
            // When both spans are short, put each number past the common
            // corner towards the interior. They cannot land on top of one another.
            if(span<.014)mid=b+(fromPositive?-.010:.010);
            double lane=m.Lane(p,x,high);
            P at=x?new P(mid,lane):new P(lane,mid);
            if(!Room(m,p,at,x?.008:.003,x?.003:.008))return false;
            var dim=m.Make(p,datum.Link,vertex,x?11:12,at,span/p.S);
            if(dim==null)return false;
            m.Taken(p,x,high);return true;
        }
        internal sealed class AnglePlan {internal Seg Side,Base;internal P At;internal double Angle,Cost;}
        internal static IEnumerable<AnglePlan> Directions(Seg[] sides,Placement loc,P center)
        {
            var plans=new List<AnglePlan>();
            foreach(Seg datum in new[]{loc.DatumX,loc.DatumY})foreach(Seg side in sides){
                bool x=datum==loc.DatumX;
                P u=(side.B-side.A).Unit,v=(datum.B-datum.A).Unit;
                double angle=Math.Acos(Math.Min(1,Math.Abs(u.Dot(v))));
                if(angle<Math.PI/8||angle>Math.PI*3/8)continue;
                P joint=side.A+u*((datum.A.At(x)-side.A.At(x))/u.At(x));
                if(u.Dot(v)<0)v=v*(-1);
                double radius=Math.Max(.016/angle,Math.Max(joint.D2(side.A),joint.D2(side.B))+.010);
                foreach(int sign in new[]{1,-1}){
                    P dir=(u+v).Unit*sign;
                    if(dir.X*(loc.Right?1:-1)>0||dir.Y*(loc.Top?1:-1)>0)continue;
                    P at=joint+dir*radius;
                    if(at.D2(center)<center.D2(side.A)+.008)continue;
                    // Prefer extending the upper edge away from the two
                    // coordinate dimensions, in the clear field of the view.
                    double cost=radius+Math.Abs(angle-Math.PI/4)*.006+(x?0:.008);
                    if((side.Middle-center).Dot(dir)<0)cost+=.060;
                    plans.Add(new AnglePlan{Side=side,Base=datum,At=at,Angle=angle,Cost=cost});
                }
            }
            return plans.OrderBy(a=>a.Cost);
        }
        internal sealed class WidthPlan
        {
            internal Seg First,Second;
            internal P At,From,To;
            internal double Cost,HalfX,HalfY;
            internal bool Inside;
        }
        static P Paper(P p){return new P(p.X,p.Y);}
        static double Distance(P point,P a,P b)
        {
            P u=Paper(b-a);
            double t=u.Dot(u)<1e-18?0:Math.Max(0,Math.Min(1,(point-a).Dot(u)/u.Dot(u)));
            return (a+u*t).D2(point);
        }
        static double Cross(P a,P b){return a.X*b.Y-a.Y*b.X;}
        static double Clearance(P a,P b,Seg edge)
        {
            if(edge.Circle&&edge.Front)return Distance(edge.C,a,b)-edge.R;
            P c=edge.A,d=edge.B;
            if(Cross(b-a,c-a)*Cross(b-a,d-a)<0&&Cross(d-c,a-c)*Cross(d-c,b-c)<0)return 0;
            return Math.Min(Math.Min(Distance(c,a,b),Distance(d,a,b)),Math.Min(Distance(a,c,d),Distance(b,c,d)));
        }
        // A hexagon has three valid pairs of parallel sides. Try short extensions
        // on both ends of each pair, with the text on either end. Clear local
        // space wins over an extension across the entire part or a nearby view.
        internal static IEnumerable<WidthPlan> WidthOptions(Seg[] sides,P center,double width,Box area,
            Placement loc,IEnumerable<Seg> geometry,P? angle)
        {
            var options=new List<WidthPlan>();
            var lines=geometry.Where(e=>!sides.Contains(e)&&(e.Line||e.Circle)).ToList();
            lines.Add(new Seg{Line=true,A=loc.Vertex,B=new P(loc.Vertex.X,loc.Top?area.T+.009:area.B-.009)});
            lines.Add(new Seg{Line=true,A=loc.Vertex,B=new P(loc.Right?area.R+.009:area.L-.009,loc.Vertex.Y)});
            for(int i=0;i<sides.Length;i++){
                Seg first=sides[i];
                var second=sides.Skip(i+1).FirstOrDefault(s=>(s.Middle+first.Middle-center*2).Norm<Math.Max(E,width*1e-5));
                if(second==null)continue;
                P axis=Paper(second.Middle-first.Middle).Unit;
                foreach(int sign in new[]{1,-1})foreach(double gap in new[]{.008,.010,.006,.013,.016}){
                    P along=Paper(first.B-first.A).Unit*sign;
                    P a=first.Middle+along*(first.Len*.5),b=second.Middle+along*(second.Len*.5);
                    P start=a+along*gap,end=b+along*gap;
                    foreach(int side in width<.033?new[]{1,-1}:new[]{0}){
                        P at=(start+end)*.5+axis*((width*.5+.015)*side);
                        double dx=Math.Abs(axis.X)*.0115+Math.Abs(axis.Y)*.004;
                        double dy=Math.Abs(axis.Y)*.0115+Math.Abs(axis.X)*.004;
                        var label=new Box(at.X-dx,at.Y-dy,at.X+dx,at.Y+dy);
                        if(angle.HasValue&&label.Grow(.006).Overlaps(new Box(angle.Value.X-.004,angle.Value.Y-.002,angle.Value.X+.004,angle.Value.Y+.002)))continue;
                        P t1=at-axis*.0115,t2=at+axis*.0115;
                        P barStart=side<0?t1:start,barEnd=side>0?t2:end;
                        if(angle.HasValue&&Distance(angle.Value,barStart,barEnd)<.008)continue;
                        bool inside=label.Inside(area.Grow(-.0008))&&new[]{start,end}.All(q=>q.X>area.L+.002&&q.X<area.R-.002&&q.Y>area.B+.002&&q.Y<area.T-.002);
                        int crossings=0;bool reject=false;
                        foreach(var e in lines){
                            if(Clearance(t1,t2,e)<.004){reject=true;break;}
                            if(Clearance(start,end,e)<.00065||
                                Clearance(a+along*.001,start+along*.001,e)<.0001||
                                Clearance(b+along*.001,end+along*.001,e)<.0001)crossings++;
                        }
                        if(reject)continue;
                        // Prefer a shallow reading angle, away from existing
                        // coordinate lanes. Lengths and clearances are on paper.
                        double cost=crossings*.10+(inside?0:.06)+Math.Abs(gap-.008)+.008*Math.Abs(axis.Y)+
                            .002*((at-center).Unit.Dot(new P(loc.Right?1:-1,loc.Top?1:-1)));
                        options.Add(new WidthPlan{First=first,Second=second,At=at,From=start,To=end,Cost=cost,
                            Inside=inside,HalfX=dx,HalfY=dy});
                    }
                }
            }
            return options.OrderBy(q=>q.Cost);
        }
        static bool Width(Maker m,Profile p,Rim rim,Seg[] sides,Placement plan,P? angle)
        {
            var layouts=WidthOptions(sides,p.Map(rim.Center),rim.Width*p.S,p.Physical,plan,p.Edges,angle);
            var tried=new HashSet<Seg>();
            foreach(var q in layouts){
                if(!Room(m,p,q.At,q.HalfX,q.HalfY)||!Room(m,p,q.From,.003,.003)||!Room(m,p,q.To,.003,.003)||
                    !tried.Add(q.First))continue;
                if(m.Make(p,q.First.Link,q.Second.Link,2,q.At,rim.Width,false,Label)==null)continue;
                m.LeaderSpaces.Add(new Box(q.At.X-q.HalfX,q.At.Y-q.HalfY,q.At.X+q.HalfX,q.At.Y+q.HalfY));
                return true;
            }
            return false;
        }
        static void Place(Maker m,Profile p,Rim rim,Seg[] sides)
        {
            P center=p.Map(rim.Center);
            Seg[] outer=Outside(rim).Select(line=>Projected(p,line)).Where(e=>e!=null).ToArray();
            var loc=Locate(sides,outer,center,p.Physical,p.S);
            if(loc==null){m.R.Flag(p.Name+" 正六边形通孔未找到同面可用的两向外边基准，需复核定位。",p.Name,"");return;}
            Ref pt=RealVertex(p,sides,loc.Vertex);
            bool x=Coordinate(m,p,loc,pt,true),y=Coordinate(m,p,loc,pt,false);
            var plans=Directions(sides,loc,center).Where(a=>Room(m,p,a.At)).ToArray();
            bool size=Width(m,p,rim,sides,loc,plans.Length==0?(P?)null:plans[0].At);
            bool angle=false;
            foreach(var a in plans){
                if(!Room(m,p,a.At))continue;
                if(m.Make(p,a.Side.Link,a.Base.Link,3,a.At,a.Angle)==null)continue;
                angle=true;break;
            }
            m.R.Say(p.Name+" · 正六边形通孔对边 "+Mm(rim.Width)+" mm，同一顶点距"+(loc.Right?"右":"左")+
                "边 "+Mm(Math.Abs(loc.DatumX.A.X-loc.Vertex.X)/p.S)+"，距"+(loc.Top?"上":"下")+
                "边 "+Mm(Math.Abs(loc.DatumY.A.Y-loc.Vertex.Y)/p.S)+" mm。");
            if(!x||!y||!size||!angle)m.R.Flag(p.Name+" 正六边形通孔未建立"+(!x?" 水平定位":"")+(!y?" 竖直定位":"")+
                (!size?" 对边宽":"")+(!angle?" 方向角":"")+"，请按本机复核结果补注。",p.Name,"");
        }
        internal static void Apply(Maker maker,Profile p)
        {
            if(!p.Measured||!(p.S>0)||p.Edges.Count(e=>e.Line&&!e.Flat(true)&&!e.Flat(false)&&Math.Abs(e.A.Z-e.B.Z)<E*p.S)<4)return;
            try{
                var doc=p.V.ReferencedDocument??Sw.Parent(p.V).ReferencedDocument;
                Body2 body;double gauge;if(!Projection(doc,maker.R,out body,out gauge))return;
                foreach(var hole in Inventory(body,gauge,null)){
                    foreach(var rim in new[]{hole.Front,hole.Back}){
                        if(rim.Normal.Dot(p.Normal)<1-1e-10)continue;
                        var sides=rim.Sides.Select(e=>Projected(p,e)).ToArray();
                        if(sides.Any(e=>e==null))continue;
                        string id="hex|"+Point((hole.Front.Center+hole.Back.Center)*.5)+"|"+Mm(rim.Width);
                        if(maker.Witnessed.Add(id))Place(maker,p,rim,sides);
                        break;
                    }
                }
            }catch(COMException){maker.R.Flag(p.Name+" 正六边形孔口或实体引用读取失败，请核对。",p.Name,"");}
        }

        // Rebuild the evidence from the current solid and attached model entities.
        // A similar value, a free sketch point, or dimensions at different corners
        // are not evidence that the two coordinates locate this opening.
        internal sealed class Proof
        {
            internal bool Size,Direction;
            internal readonly List<P> X=new List<P>(),Y=new List<P>();
            internal bool Located {get{return X.Any(a=>Y.Any(b=>Same(a,b)));}}
            internal bool Complete {get{return Size&&Direction&&Located;}}
            internal int Score {get{return (Size?1:0)+(Direction?1:0)+(Located?2:X.Count+Y.Count>0?1:0);}}
            internal string Missing()
            {
                var fields=new List<string>();
                if(!Size)fields.Add("对边宽");
                if(!Direction)fields.Add("相对基准的方向角");
                if(X.Count==0)fields.Add("水平定位");
                if(Y.Count==0)fields.Add("竖直定位");
                if(X.Count>0&&Y.Count>0&&!Located)fields.Add("两向定位是否指向同一顶点");
                return String.Join("、",fields);
            }
            internal void Add(Rim rim,Line[] outer,P x,P y,Line a,Line b,int type,double value)
            {
                if(a==null||b==null||!Real(value)||Math.Abs(value)<E)return;
                bool linear=type==2||type==11||type==12;
                bool first=rim.Owns(a),second=rim.Owns(b);
                if(first&&second){
                    if(linear&&Same(a.Mid+b.Mid,rim.Center*2)&&Maker.Match(value,rim.Width))Size=true;
                    return;
                }
                if(outer.Any(e=>e.Is(a))){Line swap=a;a=b;b=swap;}
                if(!outer.Any(e=>e.Is(b)))return;
                bool acrossX=Math.Abs(b.Unit.Dot(x))<1e-6,acrossY=Math.Abs(b.Unit.Dot(y))<1e-6;
                if(acrossX==acrossY)return;
                if(type==3&&rim.Owns(a)){
                    double acute=Math.Acos(Math.Min(1,Math.Abs(a.Unit.Dot(b.Unit))));
                    if(acute>1e-5&&acute<Math.PI/2-1e-5&&
                        (Maker.Match(value,acute)||Maker.Match(value,Math.PI-acute)))Direction=true;
                    return;
                }
                if(!linear||!Same(a.A,a.B)||!rim.Corner(a.A))return;
                if(acrossX&&type!=12&&Maker.Match(value,(a.A-b.A).Dot(x)))X.Add(a.A);
                if(acrossY&&type!=11&&Maker.Match(value,(a.A-b.A).Dot(y)))Y.Add(a.A);
            }
        }
        static Line Reference(object item)
        {
            var v=item as Vertex;
            if(v==null)return Read(item as Edge);
            var a=Sw.Nums(v.GetPoint());
            return a.Length>=3?new Line{A=new P(a),B=new P(a)}:null;
        }
        internal static double Slope(Rim rim,P x,P y)
        {
            // Equivalent rotations differ by 60 degrees. Report the signed
            // inclination of the side closest to horizontal in this view.
            P u=rim.Sides[0].Unit;
            double a=Math.Atan2(u.Dot(y),u.Dot(x))*180/Math.PI;
            return a-60*Math.Floor((a+30)/60);
        }
        static void Inspect(Hole hole,View[] views,Report report)
        {
            string description="正六边形通孔 · 对边 "+Mm(hole.Front.Width)+" mm，模型中心 "+
                Point((hole.Front.Center+hole.Back.Center)*.5);
            Proof best=null;string name="",slope="";
            foreach(View v in views){
                var m=Sw.Nums(v.ModelToViewTransform.ArrayData);if(m.Length<13)continue;
                P x=new P(m[0],m[3],m[6]).Unit,y=new P(m[1],m[4],m[7]).Unit,n=new P(m[2],m[5],m[8]).Unit;
                var rim=new[]{hole.Front,hole.Back}.FirstOrDefault(h=>h.Normal.Dot(n)>1-1e-10);
                if(rim==null)continue;
                var seen=Sw.Items(v.GetVisibleEntities2(v.RootDrawingComponent.Component,1))
                    .OfType<Edge>().Select(Read).Where(e=>e!=null).ToArray();
                if(!rim.Sides.All(side=>seen.Any(e=>side.Is(e))))continue;
                var outer=Outside(rim).Where(line=>seen.Any(e=>line.Is(e))).ToArray();
                var proof=new Proof();
                foreach(var dim in Audit.Dims(v)){
                    int type=dim.Type2;
                    if(type!=2&&type!=3&&type!=11&&type!=12)continue;
                    if(dim.GetOverride()||!dim.ShowDimensionValue)continue;
                    var a=dim.GetAnnotation() as Annotation;
                    if(a==null||a.Visible!=(int)swAnnotationVisibilityState_e.swAnnotationVisible||a.IsDangling())continue;
                    var refs=Sw.Items(a.GetAttachedEntities3());
                    if(refs.Length!=2)continue;
                    var d=dim.GetDimension2(0);if(d==null)continue;
                    proof.Add(rim,outer,x,y,Reference(refs[0]),Reference(refs[1]),type,d.SystemValue);
                }
                if(best!=null&&proof.Score<=best.Score)continue;
                best=proof;name=v.Name;
                slope="，近水平边倾角 "+Sw.F(Slope(rim,x,y))+"°（向右为零，逆时针为正）";
                if(best.Complete)break;
            }
            if(best==null)report.Warn(description+"，未找到六条边完整可见的真形视图，请补视图并核对对边宽、方向和两向定位。");
            else if(!best.Complete)report.Flag(name+" "+description+slope+"，未核实"+best.Missing()+"。",name,"");
            else report.Say(name+" "+description+slope+"，已核实六面贯穿、对边宽、方向角及同一顶点的两向定位。");
        }
        internal static void Check(ModelDoc2 source,ModelDoc2 drawing,Report r)
        {
            if(r==null||drawing==null||drawing.GetType()!=3)return;
            try{
                Body2 body;double gauge;if(!Projection(source,r,out body,out gauge))return;
                var holes=Inventory(body,gauge,r);
                if(holes.Count==0)return;
                string path=source.GetPathName(),config=Sw.Config(source);
                var views=Sw.Views(drawing).Where(v=>!String.IsNullOrEmpty(path)&&Sw.Eq(path,Sw.ModelPath(v))&&
                    Sw.Eq(config,Sw.ModelConfig(v))).ToArray();
                foreach(var hole in holes)Inspect(hole,views,r);
            }catch(COMException){r.Warn("正六边形孔口的几何或尺寸引用无法完整核验，请检查贯穿、对边宽、方向和定位。");}
        }
    }
}
