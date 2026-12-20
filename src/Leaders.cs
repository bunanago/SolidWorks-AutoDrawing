using System;
using System.Collections.Generic;
using System.Linq;

namespace SwDesk
{
    internal static class Leaders
    {
        // Strokes are represented in paper coordinates. Two adjacent stations
        // closer than a printed character can be dimensioned on opposite sides,
        // retaining their common datum and their actual model associations.
        internal struct Stroke{
            internal P A,B;
            internal Stroke(P a,P b){A=a;B=b;}
        }
        // In a mixed view keep slot centrelines clear of chained round-hole pitches.
        // Change only the side of the paper, never the chosen origin or measured points.
        internal static bool SlotSide(bool x,bool hasCircles){return hasCircles?x:!x;}
        internal static Stroke Span(bool horizontal,double a,double b,double lane){
            return horizontal?new Stroke(new P(a,lane),new P(b,lane)):new Stroke(new P(lane,a),new P(lane,b));
        }
        // Split crowded stacks by distance to the two free sides. Keep a single
        // physical datum. The order within each half remains short-to-long.
        internal static bool[] Balanced(P[] order,bool x,bool high,bool pitch){
            if(pitch||order.Length<6)return Sides(order,x,high,pitch);
            int n=order.Length;
            var indices=Enumerable.Range(0,n).OrderByDescending(i=>order[i].At(!x)).ThenBy(i=>i).ToArray();
            var result=new bool[n];
            for(int i=0;i<n;i++)result[indices[i]]=i<(n+(high?1:0))/2;
            for(int i=1;i<n;i++){
                if(order[i].At(x)-order[i-1].At(x)<.0022)result[i]=!result[i-1];
            }
            return result;
        }
        internal static bool[] Sides(P[] order,bool x,bool high,bool pitch){
            bool[] result=Enumerable.Repeat(high,order.Length).ToArray();
            if(pitch||order.Length<3)return result;
            for(int i=1;i<order.Length;i++){
                if(Math.Abs(order[i].At(x)-order[i-1].At(x))>=.0022)continue;
                if(i>1&&Math.Abs(order[i-1].At(x)-order[i-2].At(x))<.0022){result[i]=!result[i-1];continue;}
                bool firstLarger=order[i-1].At(!x)>order[i].At(!x);
                result[i-1]=firstLarger;result[i]=!firstLarger;
            }
            return result;
        }
        internal static Stroke WithArrows(Stroke nominal){
            // SW may place both arrows outside a short dimension (typically 6.35 mm
            // line tails). Before a redraw reserve space for the entire arrow, too.
            double length=nominal.A.D2(nominal.B);
            if(length<=1e-9||length>.026)return nominal;
            P tail=(nominal.B-nominal.A)*(.0075/length);
            return new Stroke(nominal.A-tail,nominal.B+tail);
        }
        internal static void Occupied(Maker m,Stroke nominal){
            m.Extensions.Add(WithArrows(nominal));
            if(m.Latest==null||nominal.A.D2(nominal.B)>.026)return;
            try{
                var annotation=m.Latest.GetAnnotation() as SolidWorks.Interop.sldworks.Annotation;
                var display=annotation==null?null:annotation.GetDisplayData() as SolidWorks.Interop.sldworks.DisplayData;
                if(display==null)return;
                int count=display.GetLineCount();
                for(int j=0;j<count;j++){
                    P a,b;
                    if(PaperClearance.Endpoints(Sw.Nums(display.GetLineAtIndex3(j)),out a,out b))
                        m.Extensions.Add(new Stroke(a,b));
                }
            }catch(System.Runtime.InteropServices.COMException){ /* nominal arrow clearance retained */ }
        }
        internal static double Separation(P a,P b,Stroke other){
            P c=other.A,d=other.B,u=b-a,v=d-c,w=c-a;
            double cross=u.X*v.Y-u.Y*v.X;
            if(Math.Abs(cross)>1e-14){
                double along=(w.X*v.Y-w.Y*v.X)/cross;
                double across=(w.X*u.Y-w.Y*u.X)/cross;
                if(along>=0&&along<=1&&across>=0&&across<=1)return 0;
            }
            return Math.Min(Math.Min(Distance(a,c,d),Distance(b,c,d)),Math.Min(Distance(c,a,b),Distance(d,a,b)));
        }
        internal static double Distance(P q,P a,P b){
            double x=b.X-a.X,y=b.Y-a.Y,len=x*x+y*y;
            if(len<1e-14)return q.D2(a);
            double f=Math.Max(0,Math.Min(1,((q.X-a.X)*x+(q.Y-a.Y)*y)/len));
            return q.D2(a+(b-a)*f);
        }
        internal static double Clearance(P q,Seg other) {
            return other.Line?Distance(q,other.A,other.B):
                other.Front?Math.Abs(q.D2(other.C)-other.R):Distance(q,other.A,other.B);
        }
        static bool Contains(Box b,P pt){return b.L<pt.X&&b.R>pt.X&&b.B<pt.Y&&b.T>pt.Y;}
        internal static P Place(Maker m,Profile p,Seg arc,double width,bool note,P along) {
            double sx=arc.C.X>=p.Physical.X?1:-1,sy=arc.C.Y>=p.Physical.Y?1:-1;
            P best=arc.C+new P(.020*sx,.016*sy);
            double score=double.PositiveInfinity;var b=p.Physical;
            Box reserved=new Box(best.X-width/2,best.Y-.004,best.X+width/2,best.Y+.004);
            var nearby=p.Edges.Where(s=>s!=arc&&(s.Line||s.Front)&&Clearance(arc.C,s)<.055+arc.R).ToArray();
            var things=m.Profiles.Where(z=>z!=p).Select(z=>z.Physical.Grow(.006)).ToList();
            if(m.Page.Iso!=null)things.Add(new Box(m.Page.Iso));
            things.Add(m.Page.Title.Grow(.003));
            // Estimate occupied strokes in paper millimetres, including extension lines
            // near overall dimensions. The final annotation is also read back by Audit.
            var offsets=note?new[]{.018,.023,.014,.030,.034,.040,.047,.054,.063}:
                new[]{.018,.023,.014,.030,.034};
            foreach(double x in new[]{sx,-sx})foreach(double y in new[]{sy,-sy})
            foreach(double angle in (note?new[]{35,48,25,59,68,76,18}:new[]{35,48,25,59}))foreach(double offset in offsets) {
                double theta=angle*Math.PI/180;
                P u=new P(x*Math.Cos(theta),y*Math.Sin(theta));
                if(note&&u.Dot(along)<.12)continue;
                P point=arc.C+u*(arc.R+offset);
                P text=note?point+new P(width/2,-.003):point+new P(-u.Y,u.X)*(.0025*x);
                double half=width*.5;
                P baseline=note?new P(1,0):u;
                double dx=Math.Abs(baseline.X)*half+.0028,dy=Math.Abs(baseline.Y)*half+.0028;
                Box candidate=new Box(text.X-dx,text.Y-dy,text.X+dx,text.Y+dy);
                double cost=(offset-.014)*170+(x!=sx?1:0)+(y!=sy?.65:0)+Math.Abs(angle-35)/45;
                if(!candidate.Inside(m.Page.Bounds)||things.Any(q=>q.Overlaps(candidate)))cost+=500;
                if(m.LeaderSpaces.Any(q=>q.Overlaps(candidate)))cost+=250;
                foreach(var stroke in m.Extensions){
                    double clear=Separation(text-baseline*half,text+baseline*half,stroke);
                    if(clear<.0035)cost+=115+(.0035-clear)*12000;
                    if(note){
                        // InsertNote anchors the start of its text, preceded by a
                        // horizontal shoulder. Check both legs, including that shoulder.
                        P elbow=point+new P(-.00635,-.003);
                        if(Separation(arc.C+u*arc.R,elbow,stroke)<.0012)cost+=42;
                        if(Separation(elbow,text-baseline*half,stroke)<.0012)cost+=55;
                    }else if(Separation(arc.C+u*arc.R,point,stroke)<.0012)cost+=7;
                }
                double least=.012;
                foreach(var edge in nearby){
                    if(edge.Line)least=Math.Min(least,Separation(text-baseline*half,text+baseline*half,new Stroke(edge.A,edge.B)));
                    else for(int k=-2;k<=2;k++)least=Math.Min(least,Clearance(text+baseline*(half*k/2),edge));
                    if(least<.001)break;
                }
                if(least<.004)cost+=60+Math.Max(0,.004-least)*10000;
                cost-=Math.Min(.008,least)*160;
                if(!Contains(b,text)){
                    // Outer dimension extension lines are at the four envelope stations.
                    foreach(double coord in new[]{b.L,b.R})if(candidate.L<coord&&candidate.R>coord)cost+=45;
                    foreach(double coord in new[]{b.B,b.T})if(candidate.B<coord&&candidate.T>coord)cost+=45;
                    if(text.Y>b.T&&candidate.B<b.T+.019&&candidate.T>b.T+.014&&text.X>b.L&&text.X<b.R)cost+=35;
                    if(text.X>b.R&&candidate.L<b.R+.019&&candidate.R>b.R+.007&&text.Y>b.B&&text.Y<b.T)cost+=35;
                }
                if(cost<score){score=cost;best=point;reserved=candidate;}
            }
            m.LeaderSpaces.Add(reserved);
            return best;
        }
    }
}
