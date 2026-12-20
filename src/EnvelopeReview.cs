using System;
using System.Linq;
using System.Runtime.InteropServices;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;
using View=SolidWorks.Interop.sldworks.View;

namespace SwDesk
{
    // This audit does not use Maker's success flags. Reconstruct the six support
    // planes once from the active solid. All stations below are in model metres.
    internal static class EnvelopeReview
    {
        const double E=.0000005, DirE=.000005;
        const int Linear=(int)swDimensionType_e.swLinearDimension;
        const int H=(int)swDimensionType_e.swHorLinearDimension;
        const int V=(int)swDimensionType_e.swVertLinearDimension;
        static readonly string[] Names={"水平","竖直","纵深"};
        static bool Near(double a,double b){return Math.Abs(a-b)<E;}
        static bool Same(P a,P b){return (a-b).Norm<E;}
        static bool Parallel(P a,P b){return (a-b).Norm<DirE||(a+b).Norm<DirE;}
        static bool Finite(double n){return !double.IsNaN(n)&&!double.IsInfinity(n);}
        static bool Point(object raw,out P p){
            double[] a=Sw.Nums(raw);
            p=a.Length<3?new P():new P(a);
            return a.Length>=3&&Finite(p.Norm);
        }

        internal sealed class Extent
        {
            internal P Axis;
            internal double Min,Max;
            internal bool Verified;
            internal double Length {get{return Max-Min;}}
            internal bool Valid {get{return Finite(Min)&&Finite(Max)&&Length>E;}}
            internal bool Fits(double value){return Valid&&Maker.Match(value,Length);}
        }
        static double Support(Body2 body,P axis){
            double x,y,z;
            return body.GetExtremePoint(axis.X,axis.Y,axis.Z,out x,out y,out z)?
                axis.Dot(new P(x,y,z)):double.NaN;
        }
        internal static P[] Basis(double[] m){
            if(m==null||m.Length<13||!Finite(m[12])||!(Math.Abs(m[12])>1e-12))return null;
            P[] axes=Enumerable.Range(0,3).Select(i=>new P(m[i],m[i+3],m[i+6]).Unit).ToArray();
            if(axes.Any(u=>!(u.Norm>.99))||axes.Any(u=>axes.Count(v=>Math.Abs(u.Dot(v))>DirE)!=1))return null;
            return axes;
        }
        // A projected view can swap and reverse axes. Do not take even one
        // coincident axis from an oblique, auxiliary or axonometric projection.
        internal static int[] Align(Extent[] model,P[] view){
            if(view==null||view.Length!=3)return null;
            int[] ids=view.Select(u=>Array.FindIndex(model,d=>Parallel(d.Axis,u))).ToArray();
            return ids.Contains(-1)||ids.Distinct().Count()!=3?null:ids;
        }

        // A vertex is a zero-length pair. For an arc we additionally require
        // the actual trimmed edge at the support point and a MAX end condition.
        internal sealed class Anchor
        {
            internal P A,B,Center,Normal;
            internal double Radius;
            internal Func<P,bool> OnArc;
            internal bool At(P axis,double plane,int sign){
                if(OnArc==null)return Near(A.Dot(axis),plane)&&Near(B.Dot(axis),plane);
                if(!(Radius>E)||Math.Abs(Normal.Dot(axis))>DirE)return false;
                P tangent=Center+axis*(sign*Radius);
                return Near(tangent.Dot(axis),plane)&&OnArc(tangent);
            }
            internal static Anchor Read(object entity,Dimension dim,int end,P normal){
                var v=entity as Vertex;
                P a,b;
                if(v!=null)return Point(v.GetPoint(),out a)?new Anchor{A=a,B=a}:null;
                var edge=entity as Edge;
                if(edge==null)return null;
                var c=edge.GetCurve() as Curve;
                if(c==null)return null;
                if(c.IsLine()){
                    var p=edge.GetCurveParams3();
                    if(p==null||!Point(p.StartPoint,out a)||!Point(p.EndPoint,out b)||Same(a,b)||
                        Parallel((b-a).Unit,normal))return null;
                    return new Anchor{A=a,B=b};
                }
                if(!c.IsCircle()||dim.GetArcEndCondition(end)!=(int)swArcEndCondition_e.swArcEndConditionMax)return null;
                double[] circle=Sw.Nums(c.CircleParams);
                if(circle.Length<7)return null;
                P n=new P(circle[3],circle[4],circle[5]).Unit;
                if(!Parallel(normal,n))return null;
                return new Anchor{Center=new P(circle),Radius=circle[6],Normal=n,OnArc=delegate(P target){
                    P hit;
                    return Point(edge.GetClosestPointOn(target.X,target.Y,target.Z),out hit)&&Same(hit,target);
                }};
            }
        }
        internal static bool Covers(Extent d,double value,Anchor a,Anchor b){
            if(!d.Fits(value)||a==null)return false;
            if(b==null){
                // A single dimensioned straight edge can establish both ends.
                if(a.OnArc!=null)return false;
                double x=a.A.Dot(d.Axis),y=a.B.Dot(d.Axis);
                return Near(Math.Min(x,y),d.Min)&&Near(Math.Max(x,y),d.Max);
            }
            return a.At(d.Axis,d.Min,-1)&&b.At(d.Axis,d.Max,1)||
                   a.At(d.Axis,d.Max,1)&&b.At(d.Axis,d.Min,-1);
        }
        internal static bool Live(int type,double value,int visible,bool dangling,bool overridden,bool shown){
            return (type==Linear||type==H||type==V)&&Finite(value)&&Math.Abs(value)>E&&
                visible==(int)swAnnotationVisibilityState_e.swAnnotationVisible&&!dangling&&!overridden&&shown;
        }
        // A linear dimension typically reopens as type 2, even when created
        // with AddHorizontalDimension2. Resolve the axis from its arrow tips.
        // -1 means no direction evidence, -2 means inconsistent evidence.
        internal static int Direction(int type,P? arrowDelta){
            int explicitAxis=type==H?0:type==V?1:-1;
            if(!arrowDelta.HasValue)return explicitAxis;
            P delta=arrowDelta.Value;
            bool x=Math.Abs(delta.X)>E,y=Math.Abs(delta.Y)>E;
            if(x==y||!Finite(delta.X)||!Finite(delta.Y))return -2;
            int id=x?0:1;
            return explicitAxis>=0&&explicitAxis!=id?-2:id;
        }
        static P? Arrows(Annotation ann){
            var data=ann.GetDisplayData() as DisplayData;
            if(data==null||data.GetArrowHeadCount()!=2)return null;
            double[] a=Sw.Nums(data.GetArrowHeadAtIndex2(0)),b=Sw.Nums(data.GetArrowHeadAtIndex2(1));
            if(a.Length<2||b.Length<2)return null;
            return new P(b)-new P(a);
        }

        // For t=, the actual cut edge must join two opposite material skins.
        // A same-width air gap has reversed normals; merely seeing two parallel
        // edges in projection is insufficient on a folded part.
        internal static bool GaugePair(Anchor a,Anchor b,P axis,double t,Func<P,P,bool> joined,
            Func<bool,P,bool> outward){
            if(a==null||b==null||a.OnArc!=null||b.OnArc!=null||!(t>E))return false;
            double gap=(b.A-a.A).Dot(axis);
            if(!Maker.Match(gap,t)||!Near((a.A-a.B).Dot(axis),0)||!Near((b.A-b.B).Dot(axis),0))return false;
            P u=gap>0?axis:axis*(-1);
            foreach(P p in new[]{a.A,a.B})foreach(P q in new[]{b.A,b.B})
                if(Same(p+u*t,q)&&joined(p,q))return outward(true,u*(-1))&&outward(false,u);
            return false;
        }
        static bool Skin(object entity,P normal){
            var v=entity as Vertex;
            object faces=v==null?((Edge)entity).GetTwoAdjacentFaces2():v.GetAdjacentFaces();
            foreach(Face2 face in Sw.Items(faces).OfType<Face2>()){
                P n;
                // Face2.Normal is a zero vector on nonplanar faces.
                if(Point(face.Normal,out n)&&(n.Unit-normal).Norm<DirE)return true;
            }
            return false;
        }
        static bool Joined(object entity,P start,P end){
            var edge=entity as Edge;
            var vertices=edge==null?new[]{entity}:new[]{edge.GetStartVertex(),edge.GetEndVertex()};
            foreach(Vertex v in vertices.OfType<Vertex>()){
                P p;
                if(!Point(v.GetPoint(),out p)||!Same(start,p))continue;
                foreach(Edge e in Sw.Items(v.GetEdges()).OfType<Edge>()){
                    Curve c=e.GetCurve() as Curve;
                    if(c==null||!c.IsLine())continue;
                    var span=e.GetCurveParams3();
                    P a,b;
                    if(span!=null&&Point(span.StartPoint,out a)&&Point(span.EndPoint,out b)&&
                        (Same(start,a)&&Same(end,b)||Same(start,b)&&Same(end,a)))return true;
                }
            }
            return false;
        }
        internal static bool SkinPair(Edge a,Edge b,P axis,P viewNormal,double t){
            try{
                if(a==null||b==null)return false;
                return GaugePair(Anchor.Read(a,null,1,viewNormal),Anchor.Read(b,null,2,viewNormal),axis,t,
                    (p,q)=>Joined(a,p,q),(first,dir)=>Skin(first?a:b,dir));
            }catch(COMException){return false;}
        }
        internal static bool GaugeLabel(string prefix){
            return Sw.Eq((prefix??"").Replace(" ","").Replace("　","").Trim(),"t=");
        }
        // Without arrows, a pair of opposite corners on a square could support
        // both directions. Test the actual local distances first, including the
        // case in which just one of those distances is an overall dimension.
        internal static bool Possible(Anchor a,Anchor b,P axis,double value){
            if(a==null)return false;
            if(b==null)return a.OnArc==null&&Maker.Match((a.B-a.A).Dot(axis),value);
            if(a.OnArc==null&&!Near((a.B-a.A).Dot(axis),0)||
               b.OnArc==null&&!Near((b.B-b.A).Dot(axis),0))return false;
            double av=(a.OnArc==null?a.A:a.Center).Dot(axis),bv=(b.OnArc==null?b.A:b.Center).Dot(axis);
            return Maker.Match(Math.Abs(av-bv)+a.Radius+b.Radius,value);
        }
        internal static int Resolve(int direction,bool x,bool y){
            if(direction==-1)return x==y?-1:x?0:1;
            return direction==0&&x?0:direction==1&&y?1:-1;
        }

        internal sealed class Scan
        {
            internal Extent[] Dims;
            internal Report Report;
            internal ModelDoc2 Drawing;
            internal bool Sheet,GaugeVerified;
            internal double Thickness;
            internal int Shared=-1;
            internal void Start(){
                Report.VerifiedEnvelope=0;
                Report.ExpectedEnvelope=Sheet?4:3;
            }
            internal void Credit(int id,bool gauge,bool spans){
                if(gauge){
                    GaugeVerified=true;
                    // Credit a shared axis only after the t= witnesses themselves
                    // have been verified at both support planes.
                    if(spans){Shared=id;Report.ExpectedEnvelope=3;}
                }
                if(spans)Dims[id].Verified=true;
            }
            internal void Read(DisplayDimension dd,string view,int[] order){
                int type=dd.Type2;
                if(type!=Linear&&type!=H&&type!=V)return;
                var dim=dd.GetDimension2(0);
                if(dim==null)return;
                double value=Math.Abs(dim.SystemValue);
                bool x=Dims[order[0]].Fits(value),y=Dims[order[1]].Fits(value);
                bool gauge=Sheet&&GaugeLabel(dd.GetText(1));
                if(!x&&!y&&!gauge)return;
                var ann=dd.GetAnnotation() as Annotation;
                if(ann==null||!Live(type,value,ann.Visible,ann.IsDangling(),dd.GetOverride(),dd.ShowDimensionValue))return;
                string layer=ann.Layer;
                if(!string.IsNullOrEmpty(layer)){
                    var mgr=Drawing.GetLayerManager() as LayerMgr;
                    var info=mgr==null?null:mgr.GetLayer(layer) as Layer;
                    if(info==null||!info.Visible||!info.Printable)return;
                }
                if(gauge&&(!Maker.Match(value,Thickness)||!(Thickness>E))){
                    Report.Flag(view+" 的 t= 尺寸与模型板厚不符或无法读取板厚。",view,dd.GetNameForSelection());return;
                }
                object[] links=Sw.Items(ann.GetAttachedEntities3());
                if(links.Length<1||links.Length>2||ann.GetAttachedEntityCount3()!=links.Length)return;
                P normal=Dims[order[2]].Axis;
                Anchor a=Anchor.Read(links[0],dim,1,normal),b=links.Length==2?Anchor.Read(links[1],dim,2,normal):null;
                if(a==null||links.Length==2&&b==null)return;
                P? delta=Arrows(ann);
                int direction=Direction(type,delta);
                if(direction==-1){
                    direction=Resolve(-1,Possible(a,b,Dims[order[0]].Axis,value),Possible(a,b,Dims[order[1]].Axis,value));
                    if(direction<0)return;
                }
                bool[] hits=new bool[2];
                for(int j=0;j<2;j++){
                    if(direction!=-1&&direction!=j)continue;
                    var d=Dims[order[j]];
                    if(gauge){
                        hits[j]=GaugePair(a,b,d.Axis,Thickness,(p,q)=>Joined(links[0],p,q),
                            (first,n)=>Skin(links[first?0:1],n));
                    }else hits[j]=Covers(d,value,a,b);
                }
                int pick=Resolve(direction,hits[0],hits[1]);
#if DEV
                Report.Say("外形候选 "+dd.GetNameForSelection()+" · "+Sw.F(value*1000)+" mm · 箭头 "+
                    (delta.HasValue?delta.Value.ToString():"无")+" · "+(gauge?"板厚 ":"")+(pick<0?"未确认":Names[order[pick]]));
#endif
                if(pick<0){
                    if(gauge)Report.Flag(view+" 的 t= 尺寸未核实两侧板面及连接厚度边。",view,dd.GetNameForSelection());
                    return;
                }
                int id=order[pick];
                Credit(id,gauge,!gauge||Covers(Dims[id],value,a,b));
            }
            internal void Finish(string main){
                int n=0;
                for(int i=0;i<3;i++){
                    var d=Dims[i];
                    if(!d.Valid)Report.Flag("外形"+Names[i]+"方向未能读取实体两端极值。",main,"");
                    else if(!d.Verified)Report.Flag("外形"+Names[i]+" "+Sw.F(d.Length*1000)+" mm 未核实可见尺寸及其两端极值关联。",main,"");
                    else n++;
                }
                if(Sheet&&!GaugeVerified)Report.Flag(Thickness>E?"未核实板厚 t="+PartFeatures.GaugeText(Thickness*1000)+" mm 与双侧板面及连接边的关联。":"未读到原生板厚，无法复核 t= 关联。",main,"");
                if(Shared<0&&GaugeVerified)n++;
                Report.VerifiedEnvelope=n;
                Report.Say("外形"+(Sheet?"与板厚":"")+"复核 · 已核实 "+n+"/"+Report.ExpectedEnvelope+
                    (Shared>=0?" 项，平板厚度与"+Names[Shared]+"外形共用。":" 项。"));
            }
        }

        static bool Ortho(View v){
            int t=v.Type;
            return (t==(int)swDrawingViewTypes_e.swDrawingNamedView||t==(int)swDrawingViewTypes_e.swDrawingStandardView||
                t==(int)swDrawingViewTypes_e.swDrawingProjectedView||t==(int)swDrawingViewTypes_e.swDrawingRelativeView)
                &&v.GetVisible()&&!v.IsFlatPatternView();
        }
        static P[] Axes(View view){
            var transform=view.ModelToViewTransform;
            return transform==null?null:Basis(Sw.Nums(transform.ArrayData));
        }
        internal static void Check(ModelDoc2 reference,ModelDoc2 drawing,Report r){
            r.VerifiedEnvelope=-1;r.ExpectedEnvelope=0;
            try{
                if(reference==null||drawing==null||drawing.GetType()!=3){
                    r.Warn("无法取得对应工程图和引用模型，未复核外形。");return;
                }
                if(reference.GetType()!=1)return;
                object[] solids=Sw.Items(((PartDoc)reference).GetBodies2(0,false));
                if(solids.Length>1)return;
                var body=solids.OfType<Body2>().FirstOrDefault();
                if(body==null||!body.Visible){r.Warn("外形复核未取得可见的单实体。");return;}
                bool sheet=body.IsSheetMetal();
                if(sheet&&reference.GetBendState()==(int)swSMBendState_e.swSMBendStateFlattened){
                    r.Warn("当前零件已展开，无法核实成形外形及板厚。");return;
                }
                string path=reference.GetPathName(),cfg=Sw.Config(reference);
                if(string.IsNullOrEmpty(path)||string.IsNullOrEmpty(cfg)||
                   !string.IsNullOrEmpty(r.Reference)&&!Sw.Eq(path,r.Reference)||
                   !string.IsNullOrEmpty(r.Configuration)&&!Sw.Eq(cfg,r.Configuration)){
                    r.Warn("当前模型或配置与图纸不一致，未复核外形。");return;
                }
                var views=Sw.Views(drawing).Where(Ortho).ToArray();
                string first=((Sheet)((DrawingDoc)drawing).GetCurrentSheet()).CustomPropertyView;
                var primary=views.FirstOrDefault(v=>Sw.Eq(v.Name,first))??views.FirstOrDefault();
                if(primary==null||!Sw.Eq(path,Sw.ModelPath(primary))||!Sw.Eq(cfg,Sw.ModelConfig(primary))){
                    r.Warn("外形复核未找到引用当前模型及配置的可见主视图。");return;
                }
                P[] basis=Axes(primary);
                if(basis==null){r.Warn("主视图变换无效，无法核实三向外形。");return;}
                var scan=new Scan{Report=r,Drawing=drawing,Sheet=sheet,Thickness=sheet&&r.Info!=null?r.Info.Thickness.GetValueOrDefault()*.001:0,
                    Dims=basis.Select(u=>new Extent{Axis=u,Min=-Support(body,u*(-1)),Max=Support(body,u)}).ToArray()};
                scan.Start();
                foreach(View view in views){
                    var order=Align(scan.Dims,view==primary?basis:Axes(view));
                    if(order==null||!Sw.Eq(path,Sw.ModelPath(view))||!Sw.Eq(cfg,Sw.ModelConfig(view)))continue;
                    string name=view.Name;
                    foreach(DisplayDimension dd in Audit.Dims(view)){
                        try{scan.Read(dd,name,order);}
                        catch(COMException){r.Flag(name+" 外形尺寸的关联数据未完整返回。",name,"");}
                    }
                }
                scan.Finish(primary.Name);
            }catch(COMException){r.Warn("SW 未返回完整的实体、视图或外形尺寸信息，请人工复核。");}
        }
    }
}
