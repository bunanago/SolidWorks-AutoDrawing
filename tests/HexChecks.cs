using System;
using System.Collections.Generic;
using System.Linq;
using SwDesk;
using H=SwDesk.HexOpenings;
using Line=SwDesk.HexOpenings.Line;

// Numeric fixtures only. No SOLIDWORKS session, model file or COM object.
internal static class HexChecks
{
    static int count;
    static void Test(bool good,string name)
    {
        if(!good)throw new Exception(name);
        count++;
    }
    static bool Near(double a,double b,double tol=1e-7){return Math.Abs(a-b)<tol;}
    static Line L(P a,P b){return new Line{A=a,B=b};}
    static Line Reverse(Line a){return L(a.B,a.A);}
    static Line Move(Line a,P shift){return L(a.A+shift,a.B+shift);}
    static Seg Segment(P a,P b){return new Seg{Line=true,A=a,B=b};}
    static Line[] Edges(P[] vertices)
    {
        return Enumerable.Range(0,vertices.Length).Select(i=>L(vertices[i],vertices[(i+1)%vertices.Length])).ToArray();
    }
    static readonly P U=new P(1,0),V=new P(0,1),N=new P(0,0,1);
    static Line[] Regular(P center,P x,P y,double rotation,double radius)
    {
        return Edges(Enumerable.Range(0,6).Select(i=>rotation+i*Math.PI/3)
            .Select(a=>center+x*(Math.Cos(a)*radius)+y*(Math.Sin(a)*radius)).ToArray());
    }
    static void RejectBadLoops()
    {
        var sides=Regular(new P(),U,V,.22,.01);
        Test(H.Identify(null,N)==null,"null");
        Test(H.Identify(sides.Take(5).ToArray(),N)==null,"five");
        Test(H.Identify(sides.Concat(new[]{sides[0]}).ToArray(),N)==null,"seven");
        Test(H.Identify(sides,U)==null,"wrong plane");
        Test(H.Identify(sides,new P())==null,"unknown normal");
        Test(H.Identify(sides,new P(double.NaN,0))==null,"nonfinite");
        var bad=sides.ToArray();bad[0]=null;
        Test(H.Identify(bad,N)==null,"nonlinear edge");
        bad[0]=Reverse(sides[1]);Test(H.Identify(bad,N)==null,"duplicate");
        bad[0]=L(sides[0].A,sides[0].A);Test(H.Identify(bad,N)==null,"collapsed");
        bad[0]=L(sides[0].A,sides[0].B+U*.00001);Test(H.Identify(bad,N)==null,"gap");
        bad[0]=L(sides[0].A,new P(double.NaN,1));Test(H.Identify(bad,N)==null,"invalid vertex");
        var verts=sides.Select(e=>e.A).ToArray();
        var skew=verts.Select(p=>new P(p.X+p.Y*.002,p.Y)).ToArray();
        Test(H.Identify(Edges(skew),N)==null,"skew");
        Test(H.Identify(Regular(new P(),U,V*1.2,.1,.01),N)==null,"elongated");
        verts[2]+=N*.000001;Test(H.Identify(Edges(verts),N)==null,"warp");
        var star=new[]{0,2,4,1,3,5}.Select(i=>sides[i].A).ToArray();
        Test(H.Identify(Edges(star),N)==null,"crossed loop");
    }
    static void Through()
    {
        P center=new P(.124,-.037,.12),x=new P(.6,.8),y=N,n=new P(.8,-.6);
        var sides=Regular(center,x,y,.92,.028);
        P shift=n*(-.003);
        var front=H.Identify(sides,n);
        var back=H.Identify(sides.Reverse().Select(e=>Reverse(Move(e,shift))).ToArray(),n*(-1));
        Test(front!=null&&back!=null,"inclined face");
        Test(H.Opposite(front,back,.003)&&H.Opposite(back,front,.003),"opposite");
        Test(H.Opposite(front,back,0),"machined depth");
        Test(!H.Opposite(front,front,.003),"same face");
        Test(!H.Opposite(front,back,.004),"wrong gauge");
        Test(!H.Opposite(front,back,double.NaN),"invalid gauge");
        Test(!H.Opposite(front,H.Identify(sides.Select(e=>Move(e,shift+x*.0005)).ToArray(),n*(-1)),0),"offset");
        Test(!H.Opposite(front,H.Identify(sides.Select(e=>Move(e,shift*(-1))).ToArray(),n*(-1)),0),"wrong depth");
        Test(!H.Opposite(front,H.Identify(Regular(center+shift,x,y,.92,.029),n*(-1)),0),"taper");
        Test(!H.Opposite(front,H.Identify(Regular(center+shift,x,y,.94,.028),n*(-1)),0),"twist");
        foreach(Line edge in sides){
            var inner=(center-edge.Mid).Unit;
            var wall=new[]{Reverse(Move(edge,shift)),L(edge.A+shift,edge.A),edge,L(edge.B,edge.B+shift)};
            Test(H.Wall(edge,shift,inner,inner,wall),"continuous wall");
            Test(!H.Wall(edge,shift,inner,inner*(-1),wall),"external boss");
            Test(!H.Wall(edge,shift,inner,n,wall),"floor");
            Test(!H.Wall(edge,shift,inner,inner,wall.Take(3).ToArray()),"interrupt");
            wall[0]=Move(edge,shift*.5);
            Test(!H.Wall(edge,shift,inner,inner,wall),"two blind pockets");
        }
    }
    static void References()
    {
        var sides=Regular(new P(),U,V,.31,.02);
        var rim=H.Identify(sides,N);
        var x=L(new P(.05,-.08),new P(.05,.10));
        var y=L(new P(-.12,-.08),x.A);
        var outer=new[]{x,y};
        var good=new H.Proof();
        var p=sides[0].A;
        var corner=L(p,p);
        double a=Math.Acos(Math.Abs(sides[0].Unit.Dot(x.Unit)));
        double dx=x.A.X-p.X,dy=p.Y-y.A.Y;
        Test(!good.Complete&&good.Score==0,"no dimensions");
        good.Add(rim,outer,U,V,sides[0],sides[1],2,rim.Width);
        good.Add(rim,outer,U,V,sides[0],sides[3],2,rim.Width+.0003);
        good.Add(rim,outer,U,V,sides[0],sides[3],3,rim.Width);
        Test(!good.Size,"width tied to wrong references");
        good.Add(rim,outer,U,V,sides[0],Reverse(sides[3]),2,rim.Width);
        Test(good.Size&&!good.Complete,"real width");
        good.Add(rim,outer,U,V,x,sides[0],3,a+.1);
        good.Add(rim,outer,U,V,Move(x,U*.001),sides[0],3,a);
        Test(!good.Direction,"wrong angle or datum");
        good.Add(rim,outer,U,V,x,sides[0],3,a);
        Test(good.Direction&&good.Score==2,"actual angle");
        good.Add(rim,outer,U,V,corner,Move(x,N*.003),2,dx);
        good.Add(rim,outer,U,V,corner,x,12,dx);
        good.Add(rim,outer,U,V,L(rim.Center,rim.Center),x,2,.05);
        Test(good.X.Count==0,"wrong skin or free centre");
        good.Add(rim,outer,U,V,corner,x,2,dx);
        good.Add(rim,outer,U,V,y,L(sides[3].A,sides[3].A),2,sides[3].A.Y-y.A.Y);
        Test(!good.Located&&good.Missing().Contains("同一顶点"),"mismatched corners");
        good.Add(rim,outer,U,V,y,corner,2,dy);
        Test(good.Complete&&good.Score==4&&good.Missing()=="","verified");
    }
    static void PublicPart()
    {
        // Six independent model vertices from the installed SMGussetAPI sample.
        double[] ys={-15.9591,-.17792,21.49692,27.39059,11.60941,-10.06543};
        double[] zs={227.57971,243.4964,237.78784,216.1626,200.24591,205.95447};
        var sides=Edges(Enumerable.Range(0,6).Select(i=>new P(-.05684039,ys[i]*.001,zs[i]*.001)).ToArray());
        var rim=H.Identify(sides,U*(-1));
        Test(rim!=null,"C04 regular");
        Test(Near(rim.Width,.03882215),"C04 across flats");
        Test(Near(rim.Center.Y,.005715745)&&Near(rim.Center.Z,.221871155),"C04 centre");
        Test(Near(H.Slope(rim,V,N*(-1)),14.75506,.0001),"C04 slope");
        foreach(double scale in new[]{.2,.25,.4,.5,1}){
            double[] m={0,0,-1,1,0,0,0,-1,0,.308844,.250297,-.001563,scale,0,0,0};
            P center=rim.Center.Map(m);
            var visible=sides.Select(line=>Segment(line.A.Map(m),line.B.Map(m))).ToArray();
            var area=new Box(m[9]-.08773932*scale,m[10]-.25753922*scale,m[9]+.04527064*scale,m[10]);
            P corner=new P(area.R,area.B,center.Z);
            var outer=new[]{Segment(corner,new P(area.R,area.T,center.Z)),
                Segment(corner,new P(m[9]-.02673932*scale,area.B,center.Z)),
                Segment(new P(area.R,area.T,center.Z),new P(m[9]-.02673932*scale,area.T,center.Z))};
            var loc=H.Locate(visible,outer,center,area,scale);
            Test(loc!=null&&loc.Right&&!loc.Top,"C04 flange datum");
            Test(Near((area.R-loc.Vertex.X)/scale,.02377372),"C04 vertex X");
            Test(Near((loc.Vertex.Y-area.B)/scale,.01975138),"C04 vertex Y");
            var angle=H.Directions(visible,loc,center).FirstOrDefault();
            Test(angle!=null&&Near(angle.Angle*180/Math.PI,44.75506,.0002),"C04 angle");
            Test(angle.At.Y>center.Y&&angle.At.X<area.R,"C04 clear wedge");
            var layouts=H.WidthOptions(visible,center,rim.Width*scale,area,loc,outer,angle.At).ToArray();
            Test(layouts.Length>0&&layouts.All(q=>Near(q.From.D2(q.To),rim.Width*scale)),"C04 parallel witnesses");
            Test(H.Locate(visible,outer.Skip(1).ToArray(),center,area,scale)==null,"no outer X datum");
            outer[0].A+=N*.001;
            Test(H.Locate(visible,outer,center,area,scale)==null,"reject different skin");
        }
        // Same sample after automatic view selection changed to a landscape
        // orientation. Exercise rotations and reflections of the real contour.
        foreach(int rotate in new[]{0,1,2,3})foreach(int mirror in new[]{1,-1}){
            Func<P,P> map=q=>{
                double x=(.12876961-q.Z)*.5*mirror,y=(q.Y+.02123434)*.5;
                for(int k=0;k<rotate;k++){double temp=x;x=-y;y=temp;}
                return new P(.18+x,.18+y);
            };
            var visible=sides.Select(l=>Segment(map(l.A),map(l.B))).ToArray();
            double w=rotate%2==0?.064384805:.03325249,h=rotate%2==0?.03325249:.064384805;
            var area=new Box(.18-w,.18-h,.18+w,.18+h);
            P a=map(new P(0,.04527064,.25753922)),b=map(new P(0,.04527064,0));
            P c=map(new P(0,-.02673932,.25753922)),d=map(new P(0,-.02673932,0));
            var border=new[]{Segment(a,b),Segment(b,d),Segment(c,a)};
            var seam=Segment(map(new P(0,-.03373932,.25753922)),map(new P(0,-.03373932,0)));
            var center=map(rim.Center);
            var plan=H.Locate(visible,border,center,area,.5);
            var angle=H.Directions(visible,plan,center).First();
            var choice=H.WidthOptions(visible,center,rim.Width*.5,area,plan,
                visible.Concat(border).Concat(new[]{seam}),angle.At).FirstOrDefault();
            Test(choice!=null&&choice.Inside,"C04 internal position");
            Test(choice.From.D2(center)<.030&&choice.To.D2(center)<.030,"C04 short projection");
            Test(choice.At.Y+choice.HalfY<area.T&&choice.At.Y-choice.HalfY>area.B,"C04 clear top and bottom");
            Test(choice.At.X+choice.HalfX<area.R&&choice.At.X-choice.HalfX>area.L,"C04 clear sides");
        }
    }
    static void Rotations()
    {
        var random=new Random(806);
        for(int i=0;i<120;i++){
            double radius=.001+random.NextDouble()*.08;
            var center=new P(random.NextDouble(),-random.NextDouble(),random.NextDouble());
            double rotation=(i-60)*Math.PI/180;
            var sides=Regular(center,U,V,rotation,radius).OrderBy(s=>random.Next()).Select((s,j)=>j%2==0?s:Reverse(s)).ToArray();
            var rim=H.Identify(sides,N);
            Test(rim!=null&&Near(rim.Width,radius*Math.Sqrt(3)),"unordered reversed");
            Test(Math.Abs(H.Slope(rim,U,V))<=30.00001,"canonical angle");
            Test((center-rim.Center).Norm<1e-10,"centre");
        }
    }
    public static int Main()
    {
        RejectBadLoops();Through();References();PublicPart();Rotations();
        Console.WriteLine("Hex checks passed: "+count);
        return 0;
    }
}
