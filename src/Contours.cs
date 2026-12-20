using System;
using System.Linq;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using SolidWorks.Interop.sldworks;
namespace SwDesk
{
    internal static class Contours
    {
        const double eps=1e-7;
        internal class Recess {
            internal Seg Floor,Left,Right,Rim,Other;
            internal bool X,Positive;
            internal double Start,End,Deep,Outside;
        }
        static bool Near(P a,P b){return (a-b).Norm<eps;}
        static bool Touch(Seg s,P t){return Near(s.A,t)||Near(s.B,t);}
        static P Far(Seg s,P t){return Near(s.A,t)?s.B:s.A;}
        // Recognise only a continuous coplanar path from rim through two side walls
        // and the floor. Both outside neighbours must run away from the opening.
        internal static List<Recess> Find(List<Seg> edges,Box box) {
            var lines=edges.Where(s=>s.Line&&s.Len>eps&&Math.Abs(s.A.Z-s.B.Z)<eps).ToList();
            var answer=new List<Recess>();var seen=new HashSet<string>();
            foreach(var floor in lines) {
                bool x=floor.Flat(false);
                if(!x&&!floor.Flat(true))continue;
                var lo=floor.A.At(x)<floor.B.At(x)?floor.A:floor.B;
                var hi=floor.A.At(x)<floor.B.At(x)?floor.B:floor.A;
                double level=lo.At(!x);
                if(level<=(x?box.B:box.L)+eps||level>=(x?box.T:box.R)-eps)continue;
                var walls=lines.Where(l=>l.Flat(x)&&l.Comp==floor.Comp).ToList();
                foreach(var a in walls.Where(l=>Touch(l,lo)))foreach(var b in walls.Where(l=>Touch(l,hi))) {
                    P p=Far(a,lo),q=Far(b,hi);double outer=p.At(!x);
                    if(Math.Abs(outer-q.At(!x))>eps||Math.Abs(level-outer)<eps)continue;
                    bool positive=outer>level;
                    if(Math.Abs(outer-(x?(positive?box.T:box.B):(positive?box.R:box.L)))>eps)continue;
                    Seg rim=lines.FirstOrDefault(l=>l.Comp==floor.Comp&&l.Flat(!x)&&Touch(l,p)&&Far(l,p).At(x)<p.At(x)-eps);
                    Seg other=lines.FirstOrDefault(l=>l.Comp==floor.Comp&&l.Flat(!x)&&Touch(l,q)&&Far(l,q).At(x)>q.At(x)+eps);
                    if(rim==null||other==null)continue;
                    string id=x+"|"+Details.Key(p.At(x))+"|"+Details.Key(q.At(x))+"|"+Details.Key(outer);
                    if(!seen.Add(id))continue;
                    answer.Add(new Recess{X=x,Positive=positive,Start=lo.At(x),End=hi.At(x),Deep=level,Outside=outer,Left=a,Right=b,Floor=floor,Rim=rim,Other=other});
                }
            }
            return answer;
        }
        static List<Ref> One(Seg e){return new List<Ref>{e.Link};}
        internal static void Apply(Maker m,Profile p,double thickness) {
            var cuts=Find(p.Edges,p.Physical);
            foreach(var side in cuts.GroupBy(c=>new{c.X,c.Positive})){
                var row=side.OrderBy(c=>c.Start).ToArray();
                bool x=row[0].X,positive=row[0].Positive;
                double origin=x?p.Physical.L:p.Physical.B;
                var prior=new List<Recess>();
                foreach(var n in row) {
                    bool ok=true;
                    double w=(n.End-n.Start)/p.S,depth=Math.Abs(n.Outside-n.Deep)/p.S;
                    if(thickness>0&&(w<thickness*.75||depth<thickness*.75)){
                        m.R.Flag(p.Name+" 有细小开口，需确认是切口还是工艺避让。",p.Name,"");continue;
                    }
                    int same=row.Count(c=>Math.Abs((c.End-c.Start)/p.S-w)<eps);
                    if(!prior.Any(c=>Math.Abs((c.End-c.Start)/p.S-w)<eps)){
                        ok&=m.Between(p,One(n.Left),One(n.Right),x,n.Start,n.End,positive,0,same>1?same+"×":"");
                    }
                    if(!prior.Any(c=>Math.Abs(c.Deep-n.Deep)<eps)){
                        bool right=(n.Start+n.End)*.5>(x?p.Physical.X:p.Physical.Y);
                        int sameDepth=row.Count(c=>Math.Abs(c.Deep-n.Deep)<eps);
                        ok&=m.Between(p,One(n.Floor),One(right?n.Other:n.Rim),!x,n.Deep,n.Outside,right,0,sameDepth>1?sameDepth+"×":"");
                    }
                    bool equal=row.Length>2&&Details.Uniform(row.Select(z=>z.Start).ToArray());
                    if(prior.Count==0||!equal)ok&=m.Between(p,p.At(x,origin,n.Outside),One(n.Left),x,origin,n.Start,positive);
                    else if(prior.Count==1)ok&=m.Between(p,One(prior[0].Left),One(n.Left),x,prior[0].Start,n.Start,positive,0,(row.Length-1)+"×");
                    prior.Add(n);m.R.Notches++;
                    if(!ok)m.R.Flag(p.Name+" 缺口宽、深或位置未能可靠关联。",p.Name,"");
                    else m.R.Say(p.Name+" · 缺口宽 "+Sw.F(w*1000)+" 深 "+Sw.F(depth*1000)+"，基准距 "+Sw.F((n.Start-origin)/p.S*1000)+" mm");
                }
            }
            EdgeNotches.Apply(m,p,thickness);
            Radii(m,p,thickness);
        }
        static bool ArcOnSkin(Seg arc,double thickness){
            bool cyl=false,plane=false;
            foreach(Face2 f in Sw.Items(arc.Edge.GetTwoAdjacentFaces2()).OfType<Face2>()){
                var surf=f.GetSurface() as Surface;if(surf==null)continue;
                if(surf.IsPlane())plane=true;
                if(!surf.IsCylinder())continue;
                // A bend is never treated as a corner radius, even if its two sides
                // happen to form a true 90 degree arc in a side elevation.
                if(thickness>0&&Bends.IsBendFace(f,thickness*1000))return false;
                if(thickness>0){
                    double d=0;
                    foreach(var e in Sw.Items(f.GetEdges()).OfType<Edge>()){
                        var c=e.GetCurve() as Curve;if(c==null||!c.IsLine())continue;
                        var param=e.GetCurveParams3();if(param==null)continue;
                        d=Math.Max(d,(new P(Sw.Nums(param.EndPoint))-new P(Sw.Nums(param.StartPoint))).Norm);
                    }
                    if(!Maker.Match(d,thickness))return false;
                }
                cyl=true;
            }
            return cyl&&plane;
        }
        // On a quarter arc the arrow must lie on the actual sweep. Rank the
        // repeated arcs together so that two nearby sizes need not share one leader.
        internal static double RadiusReach(double width){
            return Math.Max(.015,Math.Min(.029,width*.72+.009));
        }
        static Seg RadiusSite(Maker m,Profile p,Seg[] arcs,out P at){
            double width=.006+.0019*((arcs.Length>1?arcs.Length.ToString().Length+1:0)+
                Sw.F(arcs[0].R*1000/p.S).Length);
            double best=double.PositiveInfinity;
            var box=p.Physical;
            Seg chosen=arcs[0];at=chosen.C;
            var others=m.Profiles.Where(q=>q!=p).Select(q=>q.Outline.Grow(.003)).ToList();
            if(m.Page.Iso!=null)others.Add(new Box(m.Page.Iso));
            others.Add(m.Page.Title.Grow(.002));
            Box keep=new Box();
            foreach(var e in arcs.OrderByDescending(z=>z.C.X+z.C.Y)){
                var middle=((e.A+e.B)*.5-e.C).Unit;
                P normal=new P(-middle.Y,middle.X);
                foreach(var a in new[]{0d,.32,-.32,.5,-.5})
                foreach(var extra in new[]{0d,.007,.014}){
                    var u=middle*Math.Cos(a)+normal*Math.Sin(a);
                    var v=new P(-u.Y,u.X);
                    double run=RadiusReach(width)+extra;
                    P q=e.C+u*(e.R+run),t=q+v*(u.X<0?-.002:.002);
                    double dx=.0025+Math.Abs(u.X)*width*.58,dy=.0025+Math.Abs(u.Y)*width*.58;
                    Box ink=new Box(t.X-dx,t.Y-dy,t.X+dx,t.Y+dy);
                    double penalty=extra*180+Math.Abs(a)*2;
                    if(!ink.Inside(m.Page.Bounds)||others.Any(o=>o.Overlaps(ink)))penalty+=1000;
                    if(m.LeaderSpaces.Any(o=>o.Overlaps(ink)))penalty+=380;
                    P tail=t-u*(width*.5),tip=t+u*(width*.5);
                    foreach(var line in m.Extensions){
                        if(Leaders.Separation(tail,tip,line)<.0035)penalty+=50;
                        if(Leaders.Separation(e.C+u*e.R,q,line)<.001)penalty+=4;
                    }
                    foreach(var s in p.Edges){
                        if(s==e)continue;
                        if(s.Line&&Leaders.Separation(tail,tip,new Leaders.Stroke(s.A,s.B))<.003)penalty+=50;
                        else if(s.Front&&s.Circle&&Leaders.Clearance(t,s)<width*.5)penalty+=30;
                    }
                    if(ink.R>box.R&&ink.L<box.R+.002||ink.L<box.L&&ink.R>box.L-.002)penalty+=70;
                    if(ink.T>box.T&&ink.B<box.T+.002||ink.B<box.B&&ink.T>box.B-.002)penalty+=70;
                    if(ink.Overlaps(box))penalty+=6;
                    if(penalty<best){best=penalty;chosen=e;at=q;keep=ink.Grow(.002);}
                }
            }
            m.LeaderSpaces.Add(keep);
            return chosen;
        }
        static void Radii(Maker m,Profile p,double thickness){
            var design=new List<Seg>();
            foreach(Seg e in p.Edges.Where(z=>z.Front&&z.Circle&&Math.Abs(z.Sweep-Math.PI/2)<1e-5)){
                try{
                    if(!p.Edges.Any(l=>l.Line&&Touch(l,e.A))||!p.Edges.Any(l=>l.Line&&Touch(l,e.B)))continue;
                    if(!ArcOnSkin(e,thickness))continue;
                    design.Add(e);
                }catch(COMException){m.R.Flag(p.Name+" 局部圆角无法辨别特征来源，未自动标 R。",p.Name,"");}
            }
            foreach(var group in design.GroupBy(e=>Details.Key(e.R))){
                P at;
                Seg e=RadiusSite(m,p,group.ToArray(),out at);
                if(m.Make(p,e.Link,null,5,at,e.R/p.S,false,group.Count()>1?group.Count()+"×":"")==null)
                    m.R.Flag(p.Name+" 非折弯设计圆角需补注。",p.Name,"");
                else m.R.Say("外形设计圆角 "+group.Count()+" 处，R"+Sw.F(e.R/p.S*1000));
            }
        }
    }
}
