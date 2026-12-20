using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using SolidWorks.Interop.sldworks;

namespace SwDesk
{
    // Feature references live only for this drawing command. The geometry comes from
    // the visible component of the target view and is measured again by SOLIDWORKS.
    internal sealed class Details
    {
        readonly Maker m;
        readonly Settings rules;
        readonly bool assembly;
        readonly double thickness;
        const double eps=1e-7;
        internal Details(Maker maker,Settings settings,bool asm) {
            m=maker;rules=settings;assembly=asm;thickness=(m.R.Info.Thickness??0)*.001;
        }
        internal static long Key(double x){return (long)Math.Round(x*1e7);}
        static string Pos(P pt){return Key(pt.X)+"|"+Key(pt.Y);}
        static string Quantity(int count){return count<=1?"":count+"×";}
        void Flag(Profile p,string msg){m.R.Flag(p.Name+" · "+msg,p.Name,"");}
        internal static bool Uniform(double[] a) {
            return a.Length>2&&a[1]-a[0]>eps&&a.Skip(2).Select((v,i)=>Math.Abs((v-a[i+1])-(a[1]-a[0]))).All(v=>v<eps);
        }
        internal static bool PitchRow(P[] row,bool x) {
            return Uniform(row.Select(c=>c.At(x)).ToArray())&&
                row.All(c=>Key(c.At(!x))==Key(row[0].At(!x))&&Key(c.Z)==Key(row[0].Z));
        }
        internal sealed class Hole {
            public Seg Circle;
            public string Feature,Wizard="",Thread="";
            public double Depth;
            public bool Through,ThreadThrough;
            public string Group{get{return Circle.ComponentName+"|"+Key(Circle.C.Z)+"|"+Key(Circle.R)+"|"+Feature+"|"+Wizard+"|"+Through+"|"+Key(Depth);}}
        }
        List<Hole> Circles(Profile p) {
            var all=new List<Hole>();
            var outside=new List<Seg>();
            foreach(Seg arc in p.Edges.Where(e=>e.Full)){
                try{
                    Bore topology=Bore.Read(arc);
                    string kind=topology.Feature;double depth=topology.Depth;
                    bool inside=topology.Entry,cylinder=topology.Cylinder;
#if DEV
                    if(all.Count==0)m.R.Say("圆 "+p.Name+" "+arc.C+" 内环="+inside+" 圆柱="+cylinder+" "+kind+" 深="+Sw.F(depth*1000));
#endif
                    if(!inside) {
                        if(!assembly&&thickness==0&&cylinder)outside.Add(arc);
                        continue;
                    }
                    if(!cylinder){Flag(p,"圆口存在锥面或特殊轮廓，请核对沉孔和加工属性。");continue;}
                    if(all.Any(v=>v.Circle.C.D2(arc.C)<eps&&Math.Abs(v.Circle.R-arc.R)<eps))continue;
                    if(all.Any(v=>v.Circle.C.D2(arc.C)<eps)){Flag(p,"有同心多级孔，请核对各阶深度、锥角和孔标注。");}
                    all.Add(new Hole{Circle=arc,Feature=kind,Wizard=topology.Wizard,Thread=topology.Thread,ThreadThrough=topology.ThreadThrough,Depth=depth,Through=topology.Through});
                }catch(COMException){Flag(p,"圆边缺少可验证的邻接面。");}
            }
            foreach(var outer in outside)if(!all.Any(h=>h.Circle.C.D2(outer.C)<eps&&Math.Abs(h.Circle.R-outer.R)<eps))
                OutsideDiameter(p,outer);
            return all;
        }
        static bool Reaches(Seg e,P pt){return Math.Min((pt-e.A).Norm,(pt-e.B).Norm)<eps;}
        internal static bool Joins(Seg e,P a,P b){return (e.A-a).Norm<eps&&(e.B-b).Norm<eps||(e.A-b).Norm<eps&&(e.B-a).Norm<eps;}
        internal sealed class Slot {
            public Seg First,Last,Wall1,Wall2;
            public P Axis{get{return (Last.C-First.C).Unit;}}
            public double Length{get{return First.C.D2(Last.C)+2*First.R;}}
            public P Center{get{return (First.C+Last.C)*.5;}}
            public string KeyShape{get{return First.ComponentName+"|"+Key(Length)+"|"+Key(First.R)+"|"+Pos(Axis);}}
        }
        internal static List<Slot> Slots(Profile p){
            return Slots(p.Edges);
        }
        internal static List<Slot> Slots(List<Seg> edges){
            var arcs=edges.Where(e=>e.Semi).ToList();
            var lines=edges.Where(e=>e.Line).ToList();
            var used=new HashSet<Seg>();var slots=new List<Slot>();
            foreach(var a in arcs){
                if(used.Contains(a))continue;
                foreach(var b in arcs.Where(x=>x!=a&&!used.Contains(x)&&x.Comp==a.Comp&&Math.Abs(x.C.Z-a.C.Z)<eps&&Math.Abs(x.R-a.R)<eps)){
                    if(a.C.D2(b.C)<eps)continue;
                    P u=(b.C-a.C).Unit;
                    if(Math.Abs(u.Dot(a.A-a.C))>eps)continue;
                    Seg one=lines.FirstOrDefault(x=>x.Comp==a.Comp&&(Joins(x,a.A,b.A)||Joins(x,a.A,b.B)));
                    Seg two=lines.FirstOrDefault(x=>x.Comp==a.Comp&&(Joins(x,a.B,b.A)||Joins(x,a.B,b.B)));
                    if(one==null||two==null||one==two)continue;
                    bool reverse=Math.Abs(u.X)>1e-6?u.X<0:u.Y<0;
                    slots.Add(new Slot{First=reverse?b:a, Last=reverse?a:b,Wall1=one,Wall2=two});
                    used.Add(a);used.Add(b);break;
                }
            }
            return slots;
        }
        void OutsideDiameter(Profile p,Seg c) {
            string key="outer"+p.Name+Key(c.R);
            if(!m.Witnessed.Add(key))return;
            if(!Diameter(p,c,""))Flag(p,"外圆直径未能关联。");
        }
        internal bool Diameter(Profile p,Seg c,string count) {
            P pt=Leaders.Place(m,p,c,.006+.002*(count.Length+Sw.F(2*c.R/p.S*1000).Length),false,new P());
            var d=m.Make(p,c.Link,null,6,pt,2*c.R/p.S,false,count);
            return d!=null;
        }
        internal bool Row(Profile p,List<Station> points,bool x,bool high,bool allowPitch) {
            double baseAt=x?p.Physical.L:p.Physical.B;
            var order=points.Where(c=>c.C.At(x)>baseAt+eps).OrderBy(c=>c.C.At(x)).GroupBy(c=>Key(c.C.At(x)))
                .Select(g=>g.OrderBy(station=>station.C.At(!x)*(high?-1:1)).First()).ToArray();
            if(order.Length==0)return false;
            double[] a=order.Select(e=>e.C.At(x)).ToArray();
            bool uniform=allowPitch&&Uniform(a);
            // Equal station spacing is used only on a real, complete row. A sparse pattern
            // never creates unobserved holes or a product count from rows times columns.
            if(uniform){
                var full=points.GroupBy(c=>new {Line=Key(c.C.At(!x)),Plane=Key(c.C.Z)})
                    .Where(g=>g.Select(c=>Key(c.C.At(x))).Distinct().Count()==a.Length)
                    .OrderBy(g=>g.First().C.At(!x)*(high?-1:1)).FirstOrDefault();
                if(full==null)uniform=false;
                else {
                    order=full.OrderBy(c=>c.C.At(x)).GroupBy(c=>Key(c.C.At(x))).Select(g=>g.First()).ToArray();
                    a=order.Select(e=>e.C.At(x)).ToArray();
                    uniform=PitchRow(order.Select(q=>q.C).ToArray(),x);
                }
            }
            var paperPoints=order.Select(pt=>pt.C).ToArray();
            var sides=m.R.Features!=null&&m.R.Features.Dense?Leaders.Balanced(paperPoints,x,high,uniform):
                Leaders.Sides(paperPoints,x,high,uniform);
            bool ok=true;
            int last=uniform?2:order.Length;
            for(int i=0;i<last;i++){
                bool chained=i==1&&(uniform||order.Length==2);
                bool side=sides[i];
                if(side!=high)order[i]=points.Where(c=>Key(c.C.At(x))==Key(a[i]))
                    .OrderBy(c=>c.C.At(!x)*(side?-1:1)).First();
                double dimensionLine=m.Lane(p,x,side);
                double lane=dimensionLine+(side?.0015:-.0015);
                var origin=chained?order[0].Refs:p.At(x,baseAt,order[i].C.At(!x));
                if(!m.Between(p,origin,order[i].Refs,x,chained?a[0]:baseAt,a[i],side,0,
                    chained&&uniform?Quantity(order.Length-1):"")){ok=false;continue;}
                ReserveRow(x,order[i].C,chained?order[0]:null,baseAt,dimensionLine,lane);
                // An extra driven reference across the actual first and last centres.
                // Never substitute a calculated number into the drawing text.
                if(chained&&uniform&&!ReferenceSpan(p,order,x,side))
                    Flag(p,"等距孔槽的首末中心距未能作为参考尺寸关联。");
            }
            return ok;
        }
        void ReserveRow(bool x,P end,Station start,double baseline,double line,double lane){
            Leaders.Occupied(m,Leaders.Span(x,start==null?baseline:start.C.At(x),end.At(x),line));
            m.Extensions.Add(new Leaders.Stroke(end,x?new P(end.X,lane):new P(lane,end.Y)));
            if(start==null)return;
            P a=start.C;
            m.Extensions.Add(new Leaders.Stroke(a,x?new P(a.X,lane):new P(lane,a.Y)));
        }
        bool ReferenceSpan(Profile p,Station[] order,bool x,bool side){
            var first=order[0];var last=order[order.Length-1];
            double line=m.Lane(p,x,side);
            if(!m.Between(p,first.Refs,last.Refs,x,first.C.At(x),last.C.At(x),side))return false;
            var span=m.Latest;
            try{
                span.ShowParenthesis=true;
                if(span.ShowParenthesis){
                    ReserveRow(x,last.C,first,0,line,line+(side?.0015:-.0015));
                    m.R.Say(p.Name+" · 首末中心距参考 ("+Sw.F(Math.Abs(span.GetDimension2(0).SystemValue)*1000)+") mm");
                    return true;
                }
            }catch(COMException){}
            m.Remove(span);
            return false;
        }
        void Holes(Profile p,List<Hole> holes){
            if(holes.Count==0)return;
            m.R.Holes+=holes.Count;
            if(!assembly){
                // One native callout describes all stages of a coaxial wizard hole.
                holes=holes.GroupBy(h=>h.Wizard.Length>0?h.Wizard+"|"+Pos(h.Circle.C):"plain")
                    .SelectMany(g=>g.Key=="plain"?g.AsEnumerable():g.OrderByDescending(h=>h.Circle.R).Take(1)).ToList();
            }
            var circles=holes.Select(h=>h.Circle).ToList();
            var xs=circles.Select(c=>Key(c.C.X)).Distinct().Count();
            var ys=circles.Select(c=>Key(c.C.Y)).Distinct().Count();
            var groups=holes.GroupBy(h=>h.Group).ToList();
            bool scattered=holes.Count>=rules.HoleTableThreshold&&(xs+ys>=Math.Max(12,holes.Count*.75)||groups.Count>8);
            if(scattered) {
                if(!assembly&&holes.All(h=>h.Through&&!Bore.Special(h.Feature))&&HoleTables.TryInsert(m,p,circles,m.Page.Application))return;
                Flag(p,"孔多且分散，孔表未核实，保留尺寸并检查空间。");
            }
            // Locate first so the diameter text can avoid the actual witness lines.
            foreach(bool x in new[]{true,false}){
                // An open-ended notch below these holes needs its own baseline.
                bool lowerMouth=x&&p.Edges.Any(s=>s.Semi&&s.C.Y<p.Physical.Y
                    &&Math.Abs(s.A.Y-s.B.Y)<eps&&s.C.Y-s.R>p.Physical.B
                    &&p.Edges.Count(e=>e.Flat(true)&&e.Middle.Y<s.C.Y&&
                        (Reaches(e,s.A)||Reaches(e,s.B)))>=2);
                if(!Row(p,circles.Select(c=>new Station(c.C,c.Link)).ToList(),x,!x||lowerMouth,groups.Count==1))Flag(p,"孔中心的"+(x?"水平":"竖直")+"位置未能全部关联。");
            }
            foreach(var group in groups) {
                var h=group.OrderByDescending(e=>e.Circle.C.X+.6*e.Circle.C.Y).First();
                var c=h.Circle;
                bool advanced=Bore.Special(h.Feature);
                string size=group.Count()+" × Ø"+Sw.F(2*c.R/p.S*1000);
                if(!assembly&&h.Wizard.Length>0){
                    if(HoleDetail.Insert(m,p,c,h.Thread,h.Through&&h.ThreadThrough,group.Count()))continue;
                    if(h.Thread.Length>0)throw new InvalidOperationException("螺纹孔标注无法关联，未将底孔误作通孔。");
                }
                if(!Diameter(p,c,Quantity(group.Count())))Flag(p,size+" 直径尺寸创建失败。");
                else m.R.Say(p.Name+" · "+size+" mm");
                if(advanced)Flag(p,size+" 来自孔特征，请核对孔向导规格、螺纹、孔深与沉头要求。");
                if(!h.Through){
                    string extent=h.Depth>eps?"。圆柱壁长 "+Sw.F(h.Depth*1000)+" mm，须区分孔底和钻尖深度":"";
                    Flag(p,size+" 未核实完整贯穿，需补剖视或深度"+extent+"。");
                }else if(thickness>0&&Math.Abs(thickness-h.Depth)>eps)Flag(p,size+" 孔深未证实等于板厚，请检查盲孔或台阶。");
                else if(!assembly)m.R.Say(p.Name+" · "+size+" 已核实两侧相通，圆柱壁长 "+Sw.F(h.Depth*1000)+" mm");
            }
            m.R.Say(p.Name+" · 识别 "+holes.Count+" 个独立孔中心，"+xs+" 列、"+ys+" 行，按实有孔数标注。");
        }
        void SlotSize(Profile p,Slot a,int count) {
            string prefix=Quantity(count);
            P u=a.Axis,n=new P(-u.Y,u.X);
            double signed=n.Dot(a.Center-new P(p.Physical.X,p.Physical.Y))<-.000001?-1:1;
            if(Math.Abs(u.X)>.99999)signed=1;
            double len=a.Length;
            bool aligned=Math.Abs(u.X)>.999999||Math.Abs(u.Y)>.999999;
            int kind=aligned?(Math.Abs(u.X)>.99?11:12):2;
            P sizePos=a.Center+n*(signed*(a.First.R+.010));
            DisplayDimension extent=m.Make(p,a.First.Link,a.Last.Link,kind,sizePos,len/p.S,true);
            if(extent==null)Flag(p,"腰孔实际总长无法可靠关联。");
            P where=a.Last.C+u*(a.Last.R+.008)-n*(a.Last.R+.006);
            int across=kind==11?12:kind==12?11:2;
            DisplayDimension width=m.Make(p,a.Wall1.Link,a.Wall2.Link,across,where,2*a.First.R/p.S);
            if(width==null)Flag(p,"腰孔宽度 "+Sw.F(2*a.First.R/p.S*1000)+" mm 无法可靠关联。");
            if(width!=null&&extent!=null){
                P target=Leaders.Place(m,p,a.Last,.023,true,a.Axis);
                if(!SlotNotes.Create(m,p,a,count,width,extent,target))Flag(p,"腰孔组合规格或引线未核实，请检查关联。");
            }
            if(!aligned) {
                bool success=false;
                foreach(var baseLine in p.Edges.Where(e=>e.Flat(false)&&e.Len>.01).OrderBy(l=>Math.Abs(l.A.Y-a.Center.Y))){
                    var side=a.Wall1;
                    P corner=side.A+u*((baseLine.A.Y-side.A.Y)/u.Y);
                    double sign=(a.Center-corner).Dot(u)>0?1:-1;
                    double d=Math.Max(.016,(a.Center-corner).Norm*.66);
                    P angle=corner+(u+new P(1,0)).Unit*(sign*d);
                    if(angle.X<m.Page.Bounds.L||angle.X>m.Page.Bounds.R||angle.Y<m.Page.Bounds.B||angle.Y>m.Page.Bounds.T)continue;
                    if(m.Make(p,side.Link,baseLine.Link,3,angle,Math.Acos(Math.Abs(u.X)),false,prefix)!=null){success=true;break;}
                }
                if(!success)Flag(p,"斜槽角度未能与基准边关联，请补槽方向。");
            }
            
        }
        void LocateSlots(Profile p,List<Slot> slots,bool mixed){
            if(slots.Count==0)return;
            m.R.Slots+=slots.Count;
            var marks=Marks(p);
            var points=slots.Select(s=>SlotCenter.Resolve(m,p,s,marks)).ToList();
            bool sharedX=points.Select(q=>Key(q.C.X)).Distinct().Count()==1;
            bool sharedY=points.Select(q=>Key(q.C.Y)).Distinct().Count()==1;
            foreach(bool x in new[]{true,false}){
                bool ok;
                if(points.Count==2&&!sharedX&&!sharedY){
                    double origin=x?p.Physical.L:p.Physical.B;
                    ok=true;
                    foreach(var q in points.OrderBy(a=>a.C.At(x))){
                        bool high=mixed?Leaders.SlotSide(x,true):!x&&q.C.X>=p.Physical.X;
                        ok&=m.Between(p,p.At(x,origin,q.C.At(!x)),q.Refs,x,origin,q.C.At(x),high);
                    }
                }else ok=Row(p,points,x,Leaders.SlotSide(x,mixed),slots.All(s=>s.KeyShape==slots[0].KeyShape));
                if(!ok)Flag(p,"腰孔几何中心的"+(x?"水平":"竖直")+"位置未能关联，需补注。");
            }
            foreach(var q in points)m.R.Say("腰孔中心距左下基准 X "+Sw.F((q.C.X-p.Physical.L)*1000/p.S)+"，Y "+Sw.F((q.C.Y-p.Physical.B)*1000/p.S)+" mm");
        }
        internal static List<CenterMark> Marks(Profile p){
            var all=new List<CenterMark>();
            try{
                for(CenterMark c=p.V.GetFirstCenterMark();c!=null&&all.Count<5000&&!all.Contains(c);c=c.GetNext())all.Add(c);
            }catch(COMException){}
            if(all.Count==0)all.AddRange(Sw.Items(p.V.GetCenterMarks()).OfType<CenterMark>());
            if(all.Count==0)foreach(var a in Sw.Items(p.V.GetAnnotations()).OfType<Annotation>()){
                if(a.GetType()!=(int)SolidWorks.Interop.swconst.swAnnotationType_e.swCenterMarkSym)continue;
                var mark=a.GetSpecificAnnotation() as CenterMark;
                if(mark!=null&&!all.Contains(mark))all.Add(mark);
            }
            return all;
        }
        void MarkSlots(Profile p,List<Slot> slots){
            if(slots.Count==0)return;
            #if DEV
            var list=Marks(p);
            foreach(var mark in list){
                try{m.R.Say("槽中心符号 "+mark.GroupCount+" 标注坐标="+new P(Sw.Nums(mark.GetAnnotation().GetPosition()))+" 0="+string.Join(",",Sw.Nums(mark.GetPosition(0)).Select(t=>Sw.F(t*1000))));}
                catch(Exception){m.R.Say("槽中心符号坐标待确认。");}
            }
            foreach(var slot in slots)m.R.Say("槽端 "+slot.First.C+" 中点 "+slot.Center);
#endif
        }
        internal void Apply(){
            foreach(var p in m.Profiles){
                if(!p.Measured)continue;
                var holes=Circles(p);var slots=Slots(p);
                if(holes.Count>0||slots.Count>0){
                    m.Draw.ActivateView(p.Name);
                    m.D.ClearSelection2(true);
                    try {
                        // Some GB templates already add grouped symbols even though the
                        // legacy GetCenterMarkCount returns zero for the view.
                        if(Marks(p).Count==0)p.V.AutoInsertCenterMarks2(5,0,true,true,true,.0025,.0025,true,true,0);
                    }catch(COMException){Flag(p,"自动中心符号线未完成，请核对中心线。");}
                    MarkSlots(p,slots);
                    LocateSlots(p,slots,holes.Count>0);
                    Holes(p,holes);
                    foreach(var group in slots.GroupBy(s=>s.KeyShape))
                        SlotSize(p,group.OrderBy(z=>z.Center.X).ThenBy(z=>z.Center.Y).First(),group.Count());
                }
                if(!assembly){
                    if(thickness>0)HexOpenings.Apply(m,p);
                    Openings.Apply(m,p);
                    Contours.Apply(m,p,thickness);
                }
            }
        }
    }
}
