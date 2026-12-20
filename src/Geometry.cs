using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using SolidWorks.Interop.sldworks;
using View=SolidWorks.Interop.sldworks.View;
namespace SwDesk
{
    // Units of all view geometry are metres in *sheet* space. Local body values are never
    // compared with these until the component, view and scale transformations are composed.
    internal struct P
    {
        public double X,Y,Z;
        public P(double x,double y,double z=0){X=x;Y=y;Z=z;}
        public P(double[] a){X=a[0];Y=a[1];Z=a.Length>2?a[2]:0;}
        public static P operator +(P a,P b){return new P(a.X+b.X,a.Y+b.Y,a.Z+b.Z);}
        public static P operator -(P a,P b){return new P(a.X-b.X,a.Y-b.Y,a.Z-b.Z);}
        public static P operator *(P a,double k){return new P(a.X*k,a.Y*k,a.Z*k);}
        public double Dot(P b){return X*b.X+Y*b.Y+Z*b.Z;}
        public double D2(P b){return Math.Sqrt(Math.Pow(X-b.X,2)+Math.Pow(Y-b.Y,2));}
        public double At(bool x){return x?X:Y;}
        public double Norm{get{return Math.Sqrt(Dot(this));}}
        public P Unit{get{double n=Norm;return n<1e-16?new P():this*(1/n);}}
        public P Map(double[] m,bool vector=false) {
            if(m==null||m.Length<13)return this;
            P p=new P(X*m[0]+Y*m[3]+Z*m[6],X*m[1]+Y*m[4]+Z*m[7],X*m[2]+Y*m[5]+Z*m[8]);
            return vector?p:p*m[12]+new P(m[9],m[10],m[11]);
        }
        public override string ToString(){return Sw.F(X*1000)+","+Sw.F(Y*1000);}
    }

    internal class Ref
    {
        public object Obj;
        public bool ExtremeArc;
        public P Pos;
        public Ref(object x,P pos){Obj=x;Pos=pos;}
    }
    internal class Seg
    {
        public Edge Edge;
        public Component2 Comp;
        public string ComponentName;
        public P A,B,C,Axis;
        public double R,Sweep;
        public bool Line, Circle,Front;
        public double Len{get{return A.D2(B);}}
        public bool Flat(bool x){return Line&&Len>1e-7&&Math.Abs(A.At(x)-B.At(x))<1e-7;}
        public bool Full{get{return Circle&&Front&&Sweep>2*Math.PI-1e-4;}}
        public bool Semi{get{return Circle&&Front&&Math.Abs(Sweep-Math.PI)<1e-4;}}
        public P Middle{get{return (A+B)*.5;}}
        public Ref Link{get{return new Ref(Edge,Line?Middle:A);}}
        public Ref End(bool start){object v=start?Edge.GetStartVertex():Edge.GetEndVertex();return v==null?null:new Ref(v,start?A:B);}
        public string FeatureType(){
            var faces=Sw.Items(Edge.GetTwoAdjacentFaces2()).OfType<Face2>();
            return string.Join("/",faces.Select(f=>f.GetFeature() as Feature).Where(f=>f!=null).Select(f=>f.GetTypeName2()).Distinct());
        }
    }

    internal class Profile
    {
        public readonly View V;
        public readonly double S;
        public readonly string Name;
        public readonly double[] M;
        public readonly Dictionary<string,Box> ComponentBounds=new Dictionary<string,Box>(StringComparer.OrdinalIgnoreCase);
        public readonly List<Seg> Edges=new List<Seg>();
        public Box Outline,Physical;
        public bool Measured;
        public P XDir,YDir,Normal;
        readonly Dictionary<string,double[]> transforms=new Dictionary<string,double[]>(StringComparer.OrdinalIgnoreCase);
        public Profile(ModelDoc2 source,View v,Report r){
            V=v;Name=v.Name;S=v.ScaleDecimal;M=Sw.Nums(v.ModelToViewTransform.ArrayData);Outline=new Box(v);
            XDir=new P(M[0],M[3],M[6]).Unit;YDir=new P(M[1],M[4],M[7]).Unit;Normal=new P(M[2],M[5],M[8]).Unit;
            bool asm=source.GetType()==2;
            var comps=asm?Sw.Items(v.GetVisibleComponents()).OfType<Component2>().ToArray():new Component2[]{v.RootDrawingComponent.Component};
            var actual=asm?Sw.Items(((AssemblyDoc)source).GetComponents(false)).OfType<Component2>().ToArray():new Component2[0];
            var byName=actual.GroupBy(u=>u.Name2,StringComparer.OrdinalIgnoreCase).Where(g=>g.Count()==1).ToDictionary(g=>g.Key,g=>g.First(),StringComparer.OrdinalIgnoreCase);
            int failed=0;
            foreach(Component2 c in comps){
                if(c==null&&asm)continue;
                Component2 found=null;
                if(asm&&!byName.TryGetValue(c.Name2,out found)){
                    var same=byName.Where(z=>c.Name2.EndsWith("/"+z.Key,StringComparison.OrdinalIgnoreCase)||z.Key.EndsWith("/"+c.Name2,StringComparison.OrdinalIgnoreCase)).Select(z=>z.Value).Distinct().ToArray();
                    if(same.Length==1)found=same[0];
                }
                if(asm&&found==null){r.Flag(Name+" 无法确认组件 "+c.Name2+" 的放置矩阵，跳过该实例标注。",Name,"");continue;}
                var t=asm?GetTransform(found):null;
                if(asm&&t==null){r.Flag(Name+" 组件 "+c.Name2+" 的放置矩阵为空。",Name,"");continue;}
#if DEV
                if(asm&&comps.Length<6)r.Say("参考系 "+c.Name2+" / "+(found!=null?"ok":"?")+" "+(t==null?"none":string.Join(",",t.Select(Sw.F))));
#endif
                var data=Sw.Items(v.GetVisibleEntities2(c,1));
                foreach(Edge e in data.OfType<Edge>()){
                    try{
                        Curve curve=(Curve)e.GetCurve(); if(curve==null)continue;
                        bool line=curve.IsLine(),arc=curve.IsCircle();if(!line&&!arc)continue;
                        CurveParamData cp=e.GetCurveParams3(); if(cp==null)continue;
                        var a=new P(Sw.Nums(cp.StartPoint)).Map(t).Map(M);
                        var b=new P(Sw.Nums(cp.EndPoint)).Map(t).Map(M);
                        var g=new Seg{Edge=e,A=a,B=b,Line=line,Circle=arc,Comp=c,ComponentName=asm?found.Name2:""};
                        if(arc){
                            double[] p=Sw.Nums(curve.CircleParams);
                            if(p.Length<7)continue;
                            g.C=new P(p).Map(t).Map(M);
                            g.Axis=new P(p[3],p[4],p[5]).Map(t,true).Map(M,true);
                            g.Front=Math.Abs(g.Axis.Z)>.999999;
                            g.R=p[6]*S;
                            g.Sweep=Math.Abs(cp.UMaxValue-cp.UMinValue);
                        }
                        if((line&&g.Len<1e-9)||g.R<0)continue;
                        Edges.Add(g);
                    }catch(COMException){failed++;}
                }
            }
            if(failed>0)r.Flag(Name+" 有 "+failed+" 条边无法解析。",Name,"");
            if(Edges.Count>0){
                double l=Edges.Min(e=>Math.Min(e.A.X,e.B.X)),b=Edges.Min(e=>Math.Min(e.A.Y,e.B.Y));
                double rt=Edges.Max(e=>Math.Max(e.A.X,e.B.X)),top=Edges.Max(e=>Math.Max(e.A.Y,e.B.Y));
                Physical=new Box(l,b,rt,top);
            }else {Physical=Outline;r.Flag(Name+" 未取得可见边，请检查模型解析状态。",Name,"");}
            if(!asm) {
                var bodies=Sw.Items(((PartDoc)source).GetBodies2(0,true)).OfType<Body2>().ToArray();
                var m=Exact(bodies);
                if(m.HasValue){Measured=true;Physical=m.Value;}
            }else {
                Box? real=AssemblyBox(actual);
                if(real.HasValue){Physical=real.Value;Measured=true;return;}
                r.Flag(Name+" 装配体含未解析或不可核验组件，无法确认外形范围。",Name,"");
                if(Edges.Count==0)return;
                // For a round outline a visible circle can define an extremum even though it has no endpoints.
                foreach(Seg edge in Edges.Where(x=>x.Full)){
                    Physical.L=Math.Min(Physical.L,edge.C.X-edge.R);Physical.R=Math.Max(Physical.R,edge.C.X+edge.R);
                    Physical.B=Math.Min(Physical.B,edge.C.Y-edge.R);Physical.T=Math.Max(Physical.T,edge.C.Y+edge.R);
                }
            }
        }
        Box? AssemblyBox(Component2[] components){
            double[] extent=Enumerable.Repeat(double.NegativeInfinity,4).ToArray();
            int count=0;
            foreach(Component2 c in components){
                if(c.IsSuppressed()||c.IsEnvelope())continue;
                var doc=c.GetModelDoc2() as ModelDoc2;if(doc==null)return null;
                if(doc.GetType()!=1)continue;
                double[] t=GetTransform(c);if(t==null)return null;
                var loc=new Properties.Placement(t);
                object info;var bodies=Sw.Items(c.GetBodies3(0,out info)).OfType<Body2>().ToArray();
                if(bodies.Length==0)return null;
                count+=bodies.Length;
                double[] local=Enumerable.Repeat(double.NegativeInfinity,4).ToArray();
                int i=0;
                foreach(P dir in new[]{XDir*(-1),YDir*(-1),XDir,YDir}){
                    double[] normal=new[]{dir.X,dir.Y,dir.Z},axis=loc.LocalNormal(normal);double offset=loc.Offset(normal);
                    foreach(Body2 body in bodies){
                        double x,y,z;if(!body.GetExtremePoint(axis[0],axis[1],axis[2],out x,out y,out z))return null;
                        local[i]=Math.Max(local[i],axis[0]*x+axis[1]*y+axis[2]*z+offset);
                        extent[i]=Math.Max(extent[i],local[i]);
                    }
                    i++;
                }
                ComponentBounds[c.Name2]=new Box(M[9]-S*local[0],M[10]-S*local[1],M[9]+S*local[2],M[10]+S*local[3]);
            }
            if(count==0)return null;
            return new Box(M[9]-S*extent[0],M[10]-S*extent[1],M[9]+S*extent[2],M[10]+S*extent[3]);
        }
        double[] GetTransform(Component2 c){
            string name=c.Name2;
            double[] a;
            if(!transforms.TryGetValue(name,out a)){
                var tf=c.Transform2;
                a=tf==null?null:Sw.Nums(tf.ArrayData);
                transforms[name]=a;
            }
            return a;
        }
        public P Map(P p){return p.Map(M);}
        Box? Exact(Body2[] bodies){
            if(bodies.Length==0)return null;
            double[] limits=new double[4];int i=0;
            foreach(P dir in new[]{XDir*(-1),YDir*(-1),XDir,YDir}){
                double ext=double.NegativeInfinity;
                foreach(Body2 bd in bodies) {
                    double x=0,y=0,z=0;
                    if(!bd.GetExtremePoint(dir.X,dir.Y,dir.Z,out x,out y,out z))return null;
                    ext=Math.Max(ext,new P(x,y,z).Dot(dir));
                }
                limits[i]=ext*(i<2?-S:S)+M[9+i%2];i++;
            }
            return new Box(limits[0],limits[1],limits[2],limits[3]);
        }
        public List<Ref> At(bool x,double u,double near) {
            double eps=Math.Max(1e-8,S*1e-6);
            var list=new List<Ref>();
            var lines=Edges.Where(e=>e.Flat(x)&&Math.Abs(e.A.At(x)-u)<eps).OrderBy(e=>Math.Abs(e.Middle.At(!x)-near)-e.Len*.25);
            foreach(var e in lines.Take(5))list.Add(e.Link);
            foreach(var e in Edges.Where(e=>!e.Full&&(Math.Abs(e.A.At(x)-u)<eps||Math.Abs(e.B.At(x)-u)<eps))
                .OrderBy(e=>Math.Min(Math.Abs(e.A.At(!x)-near),Math.Abs(e.B.At(!x)-near))).Take(12)){
                if(Math.Abs(e.A.At(x)-u)<eps){Ref a=e.End(true);if(a!=null)list.Add(a);}
                if(Math.Abs(e.B.At(x)-u)<eps){Ref b=e.End(false);if(b!=null)list.Add(b);}
                if(list.Count>=7)break;
            }
            foreach(var e in Edges.Where(e=>e.Circle&&e.Front&&Math.Abs(Math.Abs(e.C.At(x)-u)-e.R)<eps))
            {
                // Confirm the arc end condition by measuring the resulting driven dimension.
                // SW rejects a tangent extremum outside a trimmed arc.
                var item=e.Link; item.ExtremeArc=true;list.Add(item);
            }
            return list;
        }
    }
}
