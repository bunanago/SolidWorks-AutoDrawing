using System;
using System.Linq;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using SolidWorks.Interop.sldworks;
using View=SolidWorks.Interop.sldworks.View;
using Piece=SwDesk.Coverage.Piece;

namespace SwDesk
{
    // Independent of projected segments. Verify both openings, all four physical
    // side walls and four associated dimensions, also after a later model edit.
    internal sealed class RectangularReview
    {
        const double E=.0000005;
        internal P Normal;
        internal Piece[] Edges;
        P Origin { get {return Edges.Aggregate(new P(),(c,e)=>c+e.A+e.B)*.125;} }
        string Name {get{return "矩形口中心 ("+Sw.F(Origin.X*1000)+", "+Sw.F(Origin.Y*1000)+", "+Sw.F(Origin.Z*1000)+") mm";}}
        static bool Same(P a,P b){return (a-b).Norm<E;}
        static bool Parallel(P a,P b){return Math.Abs(Math.Abs(a.Unit.Dot(b.Unit))-1)<1e-9;}
        internal static bool Rectangle(Piece[] edges){
            if(edges==null||edges.Length!=4||edges.Any(e=>e==null||e.Arc||(e.A-e.B).Norm<E))return false;
            var first=edges[0];P u=(first.B-first.A).Unit;
            var wings=edges.Skip(1).Where(e=>Math.Abs(u.Dot((e.B-e.A).Unit))<1e-6).ToArray();
            if(wings.Length!=2)return false;
            var next=wings.FirstOrDefault(e=>Same(e.A,first.A)||Same(e.B,first.A));
            if(next==null)return false;
            P step=Same(next.A,first.A)?next.B-next.A:next.A-next.B;
            return wings.Any(e=>e.Joins(first.B,first.B+step))&&edges.Any(e=>e.Joins(first.A+step,first.B+step));
        }
        internal bool Opposite(RectangularReview other,double thickness){
            if(other==null||(Normal+other.Normal).Norm>1e-5)return false;
            double depth=(Origin-other.Origin).Dot(Normal);
            if(depth<=E||thickness>E&&Math.Abs(depth-thickness)>E)return false;
            P shift=Normal*(-depth);
            return Edges.All(line=>other.Edges.Any(e=>e.Joins(line.A+shift,line.B+shift)));
        }
        bool SharedWalls(RectangularReview other){
            P shift=other.Origin-Origin;
            foreach(var line in Edges){
                var exit=other.Edges.FirstOrDefault(e=>e.Joins(line.A+shift,line.B+shift));
                if(exit==null)return false;
                bool connected=false;
                foreach(var f in Sw.Items(line.Edge.GetTwoAdjacentFaces2()).OfType<Face2>()){
                    var s=f.GetSurface() as Surface;
                    if(s==null||!s.IsPlane())continue;
                    var normal=Sw.Nums(f.Normal);
                    if(normal.Length<3||Math.Abs(new P(normal).Dot(Normal))>1e-6)continue;
                    if(Sw.Items(f.GetEdges()).OfType<Edge>().Contains(exit.Edge)){connected=true;break;}
                }
                if(!connected)return false;
            }
            return true;
        }
        static bool Endpoints(object obj,out P a,out P b){
            a=b=new P();
            if(obj is Vertex){
                var c=Sw.Nums(((Vertex)obj).GetPoint());
                if(c.Length<3)return false;
                a=b=new P(c);return true;
            }
            var edge=obj as Edge;
            if(edge==null)return false;
            var curve=edge.GetCurve() as Curve;
            if(curve==null||!curve.IsLine())return false;
            var parms=edge.GetCurveParams3();
            if(parms==null)return false;
            a=new P(Sw.Nums(parms.StartPoint));b=new P(Sw.Nums(parms.EndPoint));return true;
        }
        bool OnRim(P a,P b){
            return Edges.Any(e=>e.Joins(a,b)||Same(a,b)&&(Same(a,e.A)||Same(a,e.B)));
        }
        static double Limit(Body2 body,P axis){
            double x,y,z;
            return body.GetExtremePoint(axis.X,axis.Y,axis.Z,out x,out y,out z)?new P(x,y,z).Dot(axis):double.NaN;
        }
        bool Confirm(Body2 body,View view,P axis){
            var stations=Edges.SelectMany(e=>new[]{e.A.Dot(axis),e.B.Dot(axis)}).ToArray();
            double min=stations.Min(),max=stations.Max();
            double lo=-Limit(body,axis*(-1)),hi=Limit(body,axis);
            bool size=false,origin=false;
            foreach(var dim in Audit.Dims(view)){
                if(dim.Type2!=2||dim.GetOverride()||!dim.ShowDimensionValue)continue;
                var ann=dim.GetAnnotation() as Annotation;
                if(ann==null||ann.Visible==3||ann.IsDangling())continue;
                var refs=Sw.Items(ann.GetAttachedEntities3());
                if(refs.Length!=2)continue;
                P a,b,c,d;
                if(!Endpoints(refs[0],out a,out b)||!Endpoints(refs[1],out c,out d))continue;
                double start=a.Dot(axis),end=c.Dot(axis);
                if(Math.Abs(start-b.Dot(axis))>E||Math.Abs(end-d.Dot(axis))>E||
                    !Maker.Match(dim.GetDimension2(0).SystemValue,end-start))continue;
                bool rim1=OnRim(a,b),rim2=OnRim(c,d);
                if(rim1&&rim2&&Maker.Match(max-min,end-start))size=true;
                if(rim1!=rim2){
                    double side=rim1?end:start;
                    if(Math.Abs(side-lo)<E||Math.Abs(side-hi)<E)origin=true;
                }
                if(size&&origin)return true;
            }
            return false;
        }
        bool Complete(Body2 body,ModelDoc2 drawing){
            foreach(View v in Sw.Views(drawing)){
                var a=Sw.Nums(v.ModelToViewTransform.ArrayData);if(a.Length<13)continue;
                if(!Parallel(new P(a[2],a[5],a[8]),Normal))continue;
                var x=new P(a[0],a[3],a[6]).Unit;
                var y=new P(a[1],a[4],a[7]).Unit;
                if(!Edges.All(e=>Parallel(e.A-e.B,x)||Parallel(e.A-e.B,y)))continue;
                if(Confirm(body,v,x)&&Confirm(body,v,y))return true;
            }
            return false;
        }
        internal static void Check(List<RectangularReview> shapes,double t,Body2 body,ModelDoc2 drawing,Report report){
            var used=new HashSet<RectangularReview>();
            foreach(var front in shapes){
                if(!used.Add(front))continue;
                try{
                    var exits=shapes.Where(s=>!used.Contains(s)&&front.Opposite(s,t)&&front.SharedWalls(s)).Take(2).ToList();
                    if(exits.Count!=1){report.Warn(front.Name+" 未核实两侧开口与四面贯穿，需核实凹槽深度和基准。");continue;}
                    var back=exits[0];used.Add(back);
                    if(!front.Complete(body,drawing)&&!back.Complete(body,drawing))
                        report.Warn(front.Name+" 未核实宽、高和两个方向的基准定位。");
                    else report.Say(front.Name+" · 已核实两侧开口、四面贯穿及两向尺寸和定位。");
                }catch(COMException){report.Warn(front.Name+" 关联实体读取失败，请核对深度和定位。");}
            }
        }
    }
}
