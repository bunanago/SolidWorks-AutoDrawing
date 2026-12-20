using System;
using System.Linq;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;
using View=SolidWorks.Interop.sldworks.View;
using Piece=SwDesk.Coverage.Piece;

namespace SwDesk
{
    // Four equal chords cut from one mother circle, not a rectangular slot.
    internal static class FourFlats
    {
        const double E=1e-7;
        internal sealed class Ring{
            internal P C,N;
            internal double R,W;
            internal Piece[] Edges;
            internal bool Own(Piece p){return p!=null&&Edges.Any(z=>z.Arc==p.Arc&&z.Joins(p.A,p.B)&&
                (!p.Arc||(p.C-C).Norm<E&&Math.Abs(p.Radius-R)<E));}
        }
        internal static Ring Shape(Piece[] edges,P normal){
            if(edges==null||edges.Length!=8||edges.Any(e=>e==null)||normal.Norm<.99)return null;
            var arcs=edges.Where(e=>e.Arc).ToArray();var flats=edges.Where(e=>!e.Arc).ToArray();
            if(arcs.Length!=4)return null;
            P c=arcs[0].C;double r=arcs[0].Radius;
            if(!(r>E)||arcs.Any(a=>(a.C-c).Norm>E||Math.Abs(a.Radius-r)>E||!(a.Sweep>1e-5&&a.Sweep<Math.PI/2)))return null;
            var offsets=flats.Select(e=>(e.A+e.B)*.5-c).ToArray();
            double h=offsets[0].Norm;
            if(!(h>r/Math.Sqrt(2)+E&&h<r-E))return null;
            double sweep=Math.PI*.5-2*Math.Acos(h/r);
            if(arcs.Any(a=>Math.Abs(a.Sweep-sweep)>1e-6))return null;
            foreach(P u in offsets)
                if(Math.Abs(u.Norm-h)>E||offsets.Count(v=>(u+v).Norm<E)!=1||offsets.Count(v=>Math.Abs(u.Unit.Dot(v.Unit))<1e-6)!=2)return null;
            foreach(var e in edges){
                if((e.A-e.B).Norm<E)return null;
                foreach(var end in new[]{e.A,e.B}){
                    if(Math.Abs((end-c).Dot(normal))>E||Math.Abs((end-c).Norm-r)>E)return null;
                    if(arcs.Count(k=>(k.A-end).Norm<E||(k.B-end).Norm<E)!=1||
                       flats.Count(k=>(k.A-end).Norm<E||(k.B-end).Norm<E)!=1)return null;
                }
            }
            return new Ring{Edges=edges,C=c,N=normal.Unit,R=r,W=h*2};
        }
        static Ring Read(Loop2 loop,P n){
            if(loop.IsOuter()||loop.GetEdgeCount()!=8)return null;
            return Shape(Sw.Items(loop.GetEdges()).OfType<Edge>().Select(e=>Coverage.ReadPiece(e,n)).ToArray(),n);
        }
        internal static bool Handles(Loop2 loop,P n){return Read(loop,n)!=null;}
        internal static bool Opposite(Ring a,Ring b,double t){
            if(a==null||b==null||!(t>E)||(a.N+b.N).Norm>1e-6||Math.Abs(a.R-b.R)>E)return false;
            P d=a.N*(-t);
            if((a.C+d-b.C).Norm>E)return false;
            return a.Edges.All(e=>b.Edges.Count(g=>g.Arc==e.Arc&&g.Joins(e.A+d,e.B+d))==1);
        }
        static bool Connected(Ring a,Ring b){
            P offset=b.C-a.C;
            foreach(var e in a.Edges){
                bool ok=false;
                foreach(var f in Sw.Items(e.Edge.GetTwoAdjacentFaces2()).OfType<Face2>()){
                    var surf=(Surface)f.GetSurface();
                    if(e.Arc?!surf.IsCylinder():!surf.IsPlane())continue;
                    var sides=Sw.Items(f.GetEdges()).OfType<Edge>().Select(x=>Coverage.ReadPiece(x,a.N)).ToArray();
                    if(sides.Length==4&&sides.All(s=>s!=null)&&sides.Any(x=>x.Joins(e.A,e.B))&&
                       sides.Any(x=>x.Joins(e.A+offset,e.B+offset))&&
                       sides.Any(x=>!x.Arc&&x.Joins(e.A,e.A+offset))&&sides.Any(x=>!x.Arc&&x.Joins(e.B,e.B+offset)))ok=true;
                }
                if(!ok)return false;
            }
            return true;
        }
        static List<Ring[]> Inventory(Body2 body,double t,Report log){
            var all=new List<Ring>();
            foreach(Face2 f in Sw.Items(body.GetFaces()).OfType<Face2>()){
                if(!((Surface)f.GetSurface()).IsPlane())continue;
                foreach(var loop in Sw.Items(f.GetLoops()).OfType<Loop2>()){
                    if(loop.GetEdgeCount()!=8||loop.IsOuter())continue;
                    var r=Read(loop,new P(Sw.Nums(f.Normal)));if(r!=null)all.Add(r);
                }
            }
            var result=new List<Ring[]>();
            while(all.Count>0){
                var a=all[0];all.RemoveAt(0);
                var choices=all.Where(b=>Opposite(a,b,t)&&Connected(a,b)).ToArray();
                if(choices.Length!=1){if(log!=null)log.Warn("四削边圆形内环未证实全厚贯通，请查台阶、深度和轮廓。");continue;}
                all.Remove(choices[0]);result.Add(new[]{a,choices[0]});
            }
            return result;
        }
        static Seg[] Project(Profile p,Ring ring){
            var segs=new List<Seg>();
            foreach(var e in ring.Edges){
                P a=p.Map(e.A),b=p.Map(e.B);
                var x=p.Edges.FirstOrDefault(s=>s.Circle==e.Arc&&Details.Joins(s,a,b));
                if(x==null||x.Line&&!(x.Flat(true)||x.Flat(false)))return null;
                segs.Add(x);
            }
            return segs.ToArray();
        }
        internal static P? Spot(Box space,Box[] occupied){
            var scores=new List<P>();
            for(double x=space.L+.049;x<space.R-.048;x+=.006)
            for(double y=space.B+.052;y<space.T-.065;y+=.006){
                var b=new Box(x-.046,y-.052,x+.048,y+.065);
                if(!occupied.Any(o=>o.Overlaps(b)))scores.Add(new P(x,y));
            }
            if(scores.Count==0)return null;
            P goal=new P(space.X,space.Y+.025);
            return scores.OrderBy(p=>p.D2(goal)).First();
        }
        static Profile Enlarge(Maker m,ModelDoc2 source,Profile p,Ring ring,P target){
            P center=p.Map(ring.C);
            var tf=Sw.Nums(((Sketch)p.V.GetSketch()).ModelToSketchTransform.ArrayData);
            if(tf.Length<13)return null;
            P local=new P(center.X,center.Y).Map(tf);
            m.D.ClearSelection2(true);
            if(!m.Draw.ActivateView(p.Name))return null;
            var sm=m.D.SketchManager;bool prior=sm.AddToDB;
            SketchSegment circle=null;View detail=null;
            try{
                try{sm.AddToDB=true;circle=sm.CreateCircleByRadius(local.X,local.Y,0,ring.R+.011);}
                finally{sm.AddToDB=prior;}
                if(circle==null||!circle.Select4(false,null))return null;
                detail=m.Draw.CreateDetailViewAt4(target.X,target.Y,0,(int)swDetViewStyle_e.swDetViewSTANDARD,1,1,"A",
                    (int)swDetCircleShowType_e.swDetCircleCIRCLE,true,false,false,5) as View;
                if(detail==null)return null;
                m.D.ClearSelection2(true);m.Draw.ActivateView("");m.D.EditRebuild3();m.D.GraphicsRedraw2();
                detail.GetOutline();m.D.EditRebuild3();var b=new Box(detail);
                Sw.Require(Sw.Eq(Sw.ModelPath(detail),m.R.Reference)&&Sw.Eq(Sw.ModelConfig(detail),m.R.Configuration),
                   "局部视图引用不一致，停止自动保存。");
                var q=new Profile(source,detail,m.R);
                if(Math.Abs(q.S-1)>1e-6||q.Map(ring.C).D2(target)>.003||!b.Inside(m.Page.Bounds)||
                   m.Page.All.Any(v=>new Box(v).Overlaps(b)))return null;
                m.Page.All.Add(detail);return q;
            }finally{
                if(detail==null&&circle!=null){
                    m.D.ClearSelection2(true);
                    if(!circle.Select4(false,null)||!m.D.Extension.DeleteSelection2(0))throw new InvalidOperationException("局部放大圆创建失败，需手动检查当前新图。");
                }
                m.D.ClearSelection2(true);m.Draw.ActivateView("");
            }
        }
        internal static void Apply(Maker m,ModelDoc2 source,double t){
            if(!m.Profiles.Any(p=>p.Edges.Where(e=>e.Front&&e.Circle&&e.Sweep<Math.PI/2-1e-6)
                .GroupBy(e=>new {X=Details.Key(e.C.X),Y=Details.Key(e.C.Y),R=Details.Key(e.R)}).Any(g=>g.Count()>=4)))return;
            var bodies=Sw.Items(((PartDoc)source).GetBodies2(0,false)).OfType<Body2>().ToArray();
            if(bodies.Length!=1||!bodies[0].IsSheetMetal())return;
            try{
                var features=Inventory(bodies[0],t,null);
                if(features.Count!=1)return;
                var pair=features[0];
                foreach(var p in m.Profiles.Where(z=>z.Measured)){
                    var rim=pair.FirstOrDefault(a=>p.Normal.Dot(a.N)>1-1e-8);
                    if(rim==null)continue;
                    var segs=Project(p,rim);if(segs==null)continue;
                    var c=p.Map(rim.C);var arc=segs.First(x=>x.Circle);
                    bool anchored=m.Location(p,arc.Link,c,true,p.Physical.L,false);
                    anchored&=m.Location(p,arc.Link,c,false,p.Physical.B,false);
                    if(!anchored)m.R.Warn("四削边孔的母圆圆心定位未完整关联。");
                    if(rim.R<.006||rim.R>.018||m.Page.All.Count>4||p.S>.5)return;
                    var blocks=m.Page.All.Select(v=>new Box(v).Grow(.011)).Concat(new[]{m.Page.Title}).Concat(m.LeaderSpaces).ToArray();
                    P? place=Spot(m.Page.ViewSpace,blocks);if(!place.HasValue)return;
                    var q=Enlarge(m,source,p,rim,place.Value);
                    if(q==null){m.R.Warn("未能验证四削边孔局部视图，请人工补图。");return;}
                    var edges=Project(q,rim);if(edges==null)return;
                    P center=q.Map(rim.C);
                    double reach=rim.R+.020;
                    foreach(bool x in new[]{true,false}){
                        var sides=edges.Where(e=>e.Flat(x)).OrderBy(e=>e.Middle.At(x)).ToArray();
                        if(sides.Length!=2)continue;
                        m.Make(q,sides[0].Link,sides[1].Link,x?11:12,x?new P(center.X,center.Y-reach):new P(center.X-reach,center.Y),rim.W);
                    }
                    var corner=edges.Where(e=>e.Circle).OrderByDescending(e=>e.Middle.X+e.Middle.Y).First();
                    m.Make(q,corner.Link,null,6,center+new P(.029,.029),2*rim.R);
                    m.R.Say("四削边孔 · 已创建原生 1:1 局部视图，复核两向对边、母圆和中心位置。");
                    return;
                }
            }catch(COMException){m.R.Warn("四削边孔实体投影不完整，请补局部放大和中心定位。");}
        }
        internal static void Check(Body2 body,double t,ModelDoc2 drawing,Report r){
            foreach(var pair in Inventory(body,t,r)){
                bool locX=false,locY=false,width=false,height=false,diameter=false;
                foreach(var view in Sw.Views(drawing)){
                    var mat=Sw.Nums(view.ModelToViewTransform.ArrayData);if(mat.Length<13)continue;
                    P n=new P(mat[2],mat[5],mat[8]).Unit,x=new P(mat[0],mat[3],mat[6]).Unit,y=new P(mat[1],mat[4],mat[7]).Unit;
                    var rim=pair.FirstOrDefault(a=>n.Dot(a.N)>1-1e-8);if(rim==null)continue;
                    if(rim.Edges.Where(e=>!e.Arc).Any(e=>Math.Min(Math.Abs((e.A-e.B).Dot(x)),Math.Abs((e.A-e.B).Dot(y)))>E))continue;
                    foreach(var d in Audit.Dims(view)){
                        var ann=d.GetAnnotation() as Annotation;
                        if(ann==null||ann.Visible==3||ann.IsDangling()||d.GetOverride()||!d.ShowDimensionValue)continue;
                        var attached=Sw.Items(ann.GetAttachedEntities3());
                        var links=attached.OfType<Edge>().Select(e=>Coverage.ReadPiece(e,n)).Where(e=>e!=null).ToArray();
                        var owned=links.Where(rim.Own).ToArray();
                        if(owned.Length==0)continue;
                        double value=Math.Abs(d.GetDimension2(0).SystemValue);
                        if(d.Type2==6&&owned[0].Arc&&Maker.Match(value,2*rim.R)){diameter=true;continue;}
                        if(d.Type2!=2&&d.Type2!=11&&d.Type2!=12)continue;
                        if(owned.Length==2&&owned.All(e=>!e.Arc)&&Maker.Match(value,rim.W)){
                            var u=owned[0].A-owned[0].B;
                            if(Math.Abs(u.Dot(x))<E)width=true;
                            if(Math.Abs(u.Dot(y))<E)height=true;
                        }
                        if(owned.Length!=1||!owned[0].Arc)continue;
                        var refs=links.Where(e=>!e.Arc).Select(e=>e.A).Concat(attached.OfType<Vertex>().Select(v=>new P(Sw.Nums(v.GetPoint()))));
                        foreach(var point in refs){
                            P v=point-rim.C;
                            if(Maker.Match(v.Dot(x),value)&&!Maker.Match(v.Dot(y),value))locX=true;
                            if(Maker.Match(v.Dot(y),value)&&!Maker.Match(v.Dot(x),value))locY=true;
                        }
                    }
                }
                var missing=new List<string>();
                if(!locX)missing.Add("中心 X");if(!locY)missing.Add("中心 Y");if(!diameter)missing.Add("母圆直径");
                if(!width)missing.Add("水平对边");if(!height)missing.Add("竖向对边");
                string key="四削边通孔 · 母圆 Ø"+Sw.F(pair[0].R*2000)+"，对边 "+Sw.F(pair[0].W*1000)+" mm";
                if(missing.Count>0)r.Warn(key+"。请补正视局部图并核实"+String.Join("、",missing)+"。");
                else r.Say(key+"，中心及规格关联核实 5/5。");
            }
        }
    }
}
