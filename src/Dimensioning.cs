using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;
using View=SolidWorks.Interop.sldworks.View;

namespace SwDesk
{
    internal class Maker
    {
        internal ModelDoc2 D;
        internal DrawingDoc Draw;
        internal Report R;
        internal Page Page;
        internal readonly List<Profile> Profiles=new List<Profile>();
        internal double Gap;
        internal DisplayDimension Latest;
        internal readonly List<Box> LeaderSpaces=new List<Box>();
        internal readonly List<Leaders.Stroke> Extensions=new List<Leaders.Stroke>();
        readonly Dictionary<DisplayDimension,P> boundsDims=new Dictionary<DisplayDimension,P>();
        internal HashSet<string> Witnessed=new HashSet<string>();
        internal Dictionary<string,int> Used=new Dictionary<string,int>();
        internal Maker(ModelDoc2 source,ModelDoc2 doc,Page page,Report r,Settings o) {
            D=doc;Draw=(DrawingDoc)doc;R=r;Page=page;Gap=Math.Min(.014,Math.Max(.006,o.DimGap*.001));
            foreach(var v in page.Orthos){
                var pr=new Profile(source,v,r);Profiles.Add(pr);
                r.Say(pr.Name+" · 可见线及圆弧 "+pr.Edges.Count+" · 投影 "+Sw.F(pr.Physical.W/pr.S*1000)+" × "+Sw.F(pr.Physical.H/pr.S*1000)+" mm");
            }
        }
        public bool Select(Profile p,Ref point,bool append,int method) {
            if(point==null||point.Obj==null)return false;
            if(point.Obj is SketchPoint)return ((SketchPoint)point.Obj).Select4(append,null);
            if(point.Obj is CenterMark)return ((CenterMark)point.Obj).Select(append,null);
            if(method==0) {
                var sd=((SelectionMgr)D.SelectionManager).CreateSelectData();sd.View=p.V;sd.X=point.Pos.X;sd.Y=point.Pos.Y;sd.Z=0;
                return ((Entity)point.Obj).Select4(append,sd);
            }
            return p.V.SelectEntity(point.Obj,append);
        }
        public void Remove(DisplayDimension dim) {
            D.ClearSelection2(true);
            var a=(Annotation)dim.GetAnnotation();
            if(!a.Select3(false,null)||((SelectionMgr)D.SelectionManager).GetSelectedObjectCount2(-1)!=1||!D.Extension.DeleteSelection2(0))
                throw new InvalidOperationException("无法撤销未通过核验的新标注，已停止保存，请检查当前新图。");
        }
        public static bool Match(double actual,double expected){
            return !double.IsNaN(actual)&&Math.Abs(Math.Abs(actual)-Math.Abs(expected))<Math.Max(1e-7,Math.Abs(expected)*1e-7);
        }
        internal DisplayDimension Make(Profile p,Ref a,Ref b,int kind,P text,double expected,
            bool outerArcs=false,string prefix="",string suffix="") {
            if(a==null||expected<=1e-8||(b!=null&&a.Obj==b.Obj))return null;
            if(!Draw.ActivateView(p.Name))return null;
            for(int method=0;method<2;method++){
                DisplayDimension dd=null;
                try{
                    D.ClearSelection2(true);
                    if(!Select(p,a,false,method))continue;
                    if(b!=null&&!Select(p,b,true,method))continue;
                    var sel=(SelectionMgr)D.SelectionManager;
                    if(sel.GetSelectedObjectCount2(-1)!=(b==null?1:2))continue;
                    object raw;
                    if(kind==11)raw=D.AddHorizontalDimension2(text.X,text.Y,0);
                    else if(kind==12)raw=D.AddVerticalDimension2(text.X,text.Y,0);
                    else if(kind==6)raw=method==0?D.AddDiameterDimension2(text.X,text.Y,0):D.AddDimension2(text.X,text.Y,0);
                    else if(kind==5)raw=D.AddRadialDimension2(text.X,text.Y,0);
                    else if(kind==2&&method==1)raw=D.AddDimension2(text.X,text.Y,0);
                    else {
                        int err=0;raw=D.Extension.AddSpecificDimension(text.X,text.Y,0,kind,ref err);
                    }
                    dd=raw as DisplayDimension;
                    if(dd==null)continue;
                    var dim=dd.GetDimension2(0);
                    if(outerArcs||a.ExtremeArc||(b!=null&&b.ExtremeArc)) {
                        int max=(int)swArcEndCondition_e.swArcEndConditionMax;
                        if(outerArcs||a.ExtremeArc)dim.SetArcEndCondition(1,max);if(outerArcs||(b!=null&&b.ExtremeArc))dim.SetArcEndCondition(2,max);
                    }
                    if(kind==3&&!Match(dim.SystemValue,expected)&&Match(Math.PI-Math.Abs(dim.SystemValue),expected))dd.SupplementaryAngle();
                    if((kind==3||kind==5||kind==6)&&dd.Type2!=kind||!Match(dim.SystemValue,expected)||dd.GetOverride()||((Annotation)dd.GetAnnotation()).IsDangling()){
                        Remove(dd);dd=null;continue;
                    }
                    if(kind==3)dd.SetBrokenLeader2(false,(int)swDisplayDimensionLeaderText_e.swBrokenLeaderHorizontalText);
                    if(prefix!="")dd.SetText(1,prefix+(dd.GetText(1)??""));
                    if(suffix!="")dd.SetText(2,(dd.GetText(2)??"")+suffix);
                    Latest=dd;return dd;
                }catch(COMException){if(dd!=null)Remove(dd);}
                finally{D.ClearSelection2(true);}
            }
            return null;
        }
        internal double Lane(Profile p,bool horizontal,bool positive,int level=0){
            string key=p.Name+(horizontal?"X":"Y")+(positive?"+":"-");int used;
            Used.TryGetValue(key,out used);
            int i=Math.Max(level,used);
            double edge=horizontal?(positive?p.Physical.T:p.Physical.B):(positive?p.Physical.R:p.Physical.L);
            double gap=.009+Gap*i;
            return edge+(positive?gap:-gap);
        }
        internal static int NextLane(int occupied,int requested){return Math.Max(occupied,requested)+1;}
        internal void Taken(Profile p,bool horizontal,bool positive,int level=0){
            string key=p.Name+(horizontal?"X":"Y")+(positive?"+":"-");
            int n;Used.TryGetValue(key,out n);Used[key]=NextLane(n,level);
        }
        internal bool Between(Profile p,List<Ref> first,List<Ref> second,bool horizontal,double from,double to,bool high,int level=0,string prefix="",bool fitShort=false,bool towardPositive=false){
            if(Math.Abs(from-to)<1e-7)return false;
            double pos=Lane(p,horizontal,high,level);
            double mid=(from+to)/2;
            double need=fitShort?Math.Min(.010,.0024+.00165*Sw.F(Math.Abs(to-from)*1000/p.S).Length):.010;
            if(Math.Abs(from-to)<need) {
                bool plus=towardPositive||mid>(horizontal?p.Physical.X:p.Physical.Y);
                mid=plus?Math.Max(from,to)+.009:Math.Min(from,to)-.009;
                if(horizontal&&mid>Page.Bounds.R-.006)mid=Math.Min(from,to)-.009;
                if(!horizontal&&mid>Page.Bounds.T-.006)mid=Math.Min(from,to)-.009;
            }
            P pt=horizontal?new P(mid,pos):new P(pos,mid);
            foreach(Ref a in first.Take(3))foreach(Ref b in second.Take(3)){
                var dim=Make(p,a,b,horizontal?11:12,pt,Math.Abs(from-to)/p.S,false,prefix);
                if(dim==null)continue;
                Taken(p,horizontal,high,level);return true;
            }
            return false;
        }
        internal bool Range(Profile p,bool horizontal,bool high,int level=0){
            var b=p.Physical;double from=horizontal?b.L:b.B,to=horizontal?b.R:b.T;
            double pos=Lane(p,horizontal,high,level);
            return Between(p,p.At(horizontal,from,pos),p.At(horizontal,to,pos),horizontal,from,to,high,level);
        }
        internal bool Location(Profile p,Ref pt,P centre,bool horizontal,double origin,bool high,string prefix=""){
            double val=centre.At(horizontal);
            if(Math.Abs(val-origin)<1e-7)return true;
            return Between(p,p.At(horizontal,origin,centre.At(!horizontal)),new List<Ref>{pt},horizontal,origin,val,high,0,prefix);
        }
        internal bool IsEnvelope(DisplayDimension d){return boundsDims.ContainsKey(d);}
        internal void Overall(){
            var primary=Profiles.First();
            var directions=new[]{primary.XDir,primary.YDir,primary.Normal};
            for(int i=0;i<3;i++){
                var u=directions[i];bool ok=false;
                foreach(Profile p in Profiles.OrderBy(v=>i<2?(v==primary?0:1):(v==Profiles.Last()?0:1))){
                    bool horizontal=Math.Abs(p.XDir.Dot(u))>.99999;
                    if(!horizontal&&Math.Abs(p.YDir.Dot(u))<.99999)continue;
                    if(!p.Measured)continue;
                    if(R.Info.Thickness.HasValue&&Match((horizontal?p.Physical.W:p.Physical.H)/p.S,R.Info.Thickness.Value/1000)){ok=true;break;}
                    bool high=horizontal?(p.Physical.Y>Page.ViewSpace.Y):(p.Physical.X>Page.ViewSpace.X);
                    if(horizontal&&p.Edges.Any(e=>e.Circle&&e.Front&&!e.Full&&(Math.Abs(e.C.X-e.R-p.Physical.L)<1e-7||Math.Abs(e.C.X+e.R-p.Physical.R)<1e-7))) high=false;
                    if(Range(p,horizontal,high,1)){boundsDims[Latest]=u;ok=true;break;}
                }
                if(!ok)R.Flag("外形"+new[]{"水平","竖直","纵深"}[i]+"尺寸无法可靠关联，需复核。",primary.Name,"");
            }
        }
        internal void MarkDerived(ModelDoc2 source,double thicknessMm) {
            var axes=new List<P>();
            foreach(var p in Profiles.Where(p=>p.Edges.Any(e=>e.Front&&e.Circle&&!e.Full)))axes.Add(p.Normal);
            if(axes.Count==0)return;
            foreach(var dim in boundsDims) {
                P v=dim.Value;
                if(!axes.Any(a=>Math.Abs(a.Dot(v))<1e-6))continue;
                if(Bends.IsDerivedEnvelope(source,thicknessMm,new[]{v.X,v.Y,v.Z})){
                    dim.Key.ShowParenthesis=true;
                    R.Say("折弯外形 "+Sw.F(Math.Abs(dim.Key.GetDimension2(0).SystemValue)*1000)+" mm 标为参考。");
                }
            }
        }
        internal static int StockPrecision(double mm){
            // Keep native metric stock designations (e.g. 0.029 in = 0.7366 mm).
            // Don't manufacture extra decimals from floating-point geometry noise.
            if(!(mm>0)||double.IsInfinity(mm))return 0;
            for(int n=0;n<=6;n++)if(Math.Abs(mm-Math.Round(mm,n))<=1e-7)return n;
            return 6;
        }
        internal void SheetThickness(double thicknessMm) {
            double t=thicknessMm*.001;
            if(t<=0)return;
            // Two parallel skin edges in the same face-on section. Short thickness end edge
            // must connect the pair, so equal-spacing notches cannot masquerade as sheet thickness.
            var choices=new List<Tuple<double,Profile,Seg,Seg,Seg,bool,bool>>();
            foreach(Profile p in Profiles){
                var lines=p.Edges.Where(s=>s.Line&&s.Len>1e-7).ToArray();
                foreach(Seg s in lines.Where(s=>Match(s.Len/p.S,t)&&Math.Abs(s.A.Z-s.B.Z)<1e-7)
                    .OrderByDescending(e=>e.Middle.X-p.Physical.X+e.Middle.Y-p.Physical.Y)){
                    bool h=s.Flat(false);if(!h&&!s.Flat(true))continue;
                    var u=lines.FirstOrDefault(e=>e.Flat(h)&&e.Len>1.5*s.Len&&Math.Min(e.A.D2(s.A),e.B.D2(s.A))<1e-7);
                    var v=lines.FirstOrDefault(e=>e.Flat(h)&&e.Len>1.5*s.Len&&Math.Min(e.A.D2(s.B),e.B.D2(s.B))<1e-7);
                    if(u==null||v==null)continue;
                    bool hi=s.Middle.At(!h)>(h?p.Physical.Y:p.Physical.X);
                    // Pick an open edge of the true bend profile, preferably on a
                    // side without any other dimensions. Never cross a long outside arrow.
                    double layer=Math.Abs(Lane(p,h,hi)-s.Middle.At(!h));
                    double side=Math.Abs(s.Middle.At(!h)-(h?(hi?p.Physical.T:p.Physical.B):(hi?p.Physical.R:p.Physical.L)));
                    bool section=p.Edges.Any(e=>e.Front&&e.Circle&&!e.Full&&!e.Semi);
                    double score=side*900+layer*280+(section?0:8)+(p==Profiles[0]?3:0);
                    if(Used.ContainsKey(p.Name+(h?"X":"Y")+(hi?"+":"-")))score+=32;
                    if(p.Edges.Any(e=>e.Full||e.Semi))score+=4;
                    choices.Add(Tuple.Create(score,p,s,u,v,h,hi));
                }
            }
            foreach(var item in choices.OrderBy(c=>c.Item1)){
                var p=item.Item2;var s=item.Item3;bool h=item.Item6;
                if(!Between(p,new List<Ref>{item.Item4.Link},new List<Ref>{item.Item5.Link},h,
                    s.A.At(h),s.B.At(h),item.Item7,0,"t="))continue;
                int digits=StockPrecision(thicknessMm);
                if(digits>2)Latest.SetPrecision3(digits,-1,-1,-1);
                R.Say(p.Name+" · 板厚 t="+thicknessMm.ToString("0.######",System.Globalization.CultureInfo.InvariantCulture)+" mm");
                return;
            }
            // Hiding tangent edges can remove the short connecting edge from a
            // rounded blank's projection. Use only actual opposite skin edges
            // sharing a thickness edge in 3-D, and only on a full-thickness view.
            foreach(var p in Profiles.Where(z=>z.Measured))foreach(bool h in new[]{true,false}){
                double from=h?p.Physical.L:p.Physical.B,to=h?p.Physical.R:p.Physical.T;
                if(!Match((to-from)/p.S,t))continue;
                var skins=p.Edges.Where(e=>e.Flat(h)&&e.Len>t*p.S).ToArray();
                foreach(var low in skins.Where(e=>Math.Abs(e.A.At(h)-from)<1e-7).OrderByDescending(e=>e.Len))
                foreach(var high in skins.Where(e=>Math.Abs(e.A.At(h)-to)<1e-7).OrderByDescending(e=>e.Len)){
                    if(!EnvelopeReview.SkinPair(low.Edge,high.Edge,h?p.XDir:p.YDir,p.Normal,t))continue;
                    if(!Between(p,new List<Ref>{low.Link},new List<Ref>{high.Link},h,from,to,
                        low.Middle.At(!h)>=(h?p.Physical.Y:p.Physical.X),0,"t="))continue;
                    R.Say(p.Name+" · 由真实板面关联板厚 t="+PartFeatures.GaugeText(thicknessMm)+" mm");
                    return;
                }
            }
            R.Warn("板厚 "+PartFeatures.GaugeText(thicknessMm)+" mm 未找到可关联的双侧板面。");
        }
    }
    internal static class Dimensioning
    {
        public static void Apply(ModelDoc2 source,ModelDoc2 drawing,Page page,Report r,Settings o,bool frame) {
            var m=new Maker(source,drawing,page,r,o);
            try{
                if(o.DimensionDetails)new Details(m,o,frame).Apply();
                if(frame&&o.DimensionDetails)FrameDimensions.Apply(m,source);
                if(!frame&&o.DimensionDetails&&r.Info.Thickness.HasValue)FourFlats.Apply(m,source,r.Info.Thickness.Value*.001);
                m.Overall();
                if(!frame&&o.DimensionDetails) {
                    if(r.Info.Thickness.HasValue){
                        m.SheetThickness(r.Info.Thickness.Value);
                        int previous=r.Issues.Count;
                        Bends.Apply(source,drawing,page.Orthos.ToArray(),r.Info.Thickness.Value,r.Say,r.Warn);
                        if(previous==r.Issues.Count)m.MarkDerived(source,r.Info.Thickness.Value);
                        PartialFlanges.Apply(m,source);
                        drawing.EditRebuild3();
                        HoleDetail.Unique(m);
                    }
                }
            }finally{drawing.ClearSelection2(true);((DrawingDoc)drawing).ActivateView("");}
        }
    }
}