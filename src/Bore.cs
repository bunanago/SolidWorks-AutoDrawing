using System;
using System.Linq;
using SolidWorks.Interop.sldworks;

namespace SwDesk
{
    // A blind floor also contains a circular edge. Its boundary is an OUTER
    // loop. A counterbore shoulder can be an inner loop facing the wrong way.
    internal sealed class Bore
    {
        const double E=1e-7;
        internal bool Entry,Cylinder,Through;
        internal string Feature="";
        internal double Depth;
        internal bool ThreadThrough;
        internal string Wizard="",Thread="";
        internal static bool Special(string name) {
            return !String.IsNullOrEmpty(name)&&(name.IndexOf("Hole",StringComparison.OrdinalIgnoreCase)>=0||
                name.IndexOf("Thread",StringComparison.OrdinalIgnoreCase)>=0||
                name.IndexOf("Tap",StringComparison.OrdinalIgnoreCase)>=0);
        }
        internal static bool InnerPlane(Edge edge,out P normal) {
            normal=new P();
            foreach(var co in Sw.Items(edge.GetCoEdges()).OfType<CoEdge>()){
                var loop=co.GetLoop() as Loop2;
                if(loop==null||loop.IsOuter())continue;
                var face=loop.GetFace() as Face2;
                if(face==null)continue;
                var n=Sw.Nums(face.Normal);
                if(n.Length<3||new P(n).Norm<.99)continue;
                var surface=face.GetSurface() as Surface;
                if(surface!=null&&surface.IsPlane()){normal=new P(n).Unit;return true;}
            }
            return false;
        }
        internal static bool Exit(P front,P back,P delta,double radius,double endRadius,double sweep){
            double length=-delta.Dot(front);
            return front.Norm>.99&&length>E&&radius>E&&Math.Abs(endRadius-radius)<1e-8&&
                Math.Abs(Math.Abs(sweep)-Math.PI*2)<1e-4&&(front+back).Norm<1e-5&&
                (delta+front*length).Norm<E;
        }
        internal static Bore Read(Seg ring) {
            var found=new Bore();
            if(!ring.Full||ring.Edge==null||ring.R<=0)return found;
            P normal;
            found.Entry=InnerPlane(ring.Edge,out normal);
            var cp=Sw.Nums(((Curve)ring.Edge.GetCurve()).CircleParams);
            if(cp.Length<7)return found;
            foreach(var wall in Sw.Items(ring.Edge.GetTwoAdjacentFaces2()).OfType<Face2>()){
                var surface=wall.GetSurface() as Surface;
                if(surface==null||!surface.IsCylinder())continue;
                found.Cylinder=true;
                var feat=wall.GetFeature() as Feature;
                found.Feature=feat==null?"":feat.GetTypeName2()??"";
                if(found.Feature=="HoleWzd"){
                    found.Wizard=feat.Name??"";
                    try{
                        var spec=feat.GetDefinition() as WizardHoleFeatureData2;
                        if(spec!=null&&spec.ThreadDiameter>0){
                            found.Thread=spec.FastenerSize??"";
                            found.ThreadThrough=spec.ThreadEndCondition==1||spec.ThreadEndCondition==9;
                        }
                    }catch(System.Runtime.InteropServices.COMException){}
                }
                if(!found.Entry)continue;
                foreach(var other in Sw.Items(wall.GetEdges()).OfType<Edge>()){
                    var curve=other.GetCurve() as Curve;
                    if(curve==null||!curve.IsCircle())continue;
                    var q=Sw.Nums(curve.CircleParams);
                    if(q.Length<7||Math.Abs(q[6]-cp[6])>1e-8)continue;
                    P delta=new P(q)-new P(cp);
                    double distance=-delta.Dot(normal);
                    if(distance<=E||(delta+normal*distance).Norm>E)continue;
                    var param=other.GetCurveParams3();
                    if(param==null||Math.Abs(Math.Abs(param.UMaxValue-param.UMinValue)-2*Math.PI)>1e-4)continue;
                    // A depth is descriptive evidence for review, never a static annotation.
                    found.Depth=distance;
                    P back;
                    if(!InnerPlane(other,out back))continue;
                    if(!Exit(normal,back,delta,cp[6],q[6],param.UMaxValue-param.UMinValue))continue;
                    found.Through=true;
                    return found;
                }
            }
            return found;
        }
    }
}