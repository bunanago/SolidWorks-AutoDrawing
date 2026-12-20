// Geometry only. The tests do not start or connect to SOLIDWORKS.
using System;
using System.Collections.Generic;
using SwDesk;
using N=SwDesk.EdgeNotches;

internal static class NotchChecks
{
    static int checks;
    static readonly P X=new P(1,0),Y=new P(0,1),Z=new P(0,0,1);
    static readonly double[] Identity={1,0,0,0,1,0,0,0,1,0,0,0,1};
    static void Require(bool ok,string name){if(!ok)throw new InvalidOperationException(name);checks++;}
    static Seg Arc(P c,P chord,P n,double r){
        return new Seg{A=c-chord*r,B=c+chord*r,C=c,Axis=n,Sweep=Math.PI,Circle=true,Front=true,R=r};
    }
    static Seg Line(P a,P b,P normal){return new Seg{A=a,B=b,Line=true,Axis=normal};}
    static void C03(bool upper)
    {
        const double t=.003,r=.020;
        P inward=Z*(upper?1:-1);
        P c=Y*t+Z*(upper?0:.15);
        var a=Arc(c,X,Y,r);var b=Arc(c-Y*t,X*(-1),Y*(-1),r);
        var left=Line(b.B,a.A,inward*(-1));var right=Line(a.B,b.A,inward*(-1));
        P tipA=c+inward*r,tipB=tipA-Y*t;
        var shape=N.Shape(a,b,left,right,tipA,tipB,t);
        Require(shape!=null,"C03 semicircular cut");
        Require(N.Shape(a,b,left,right,c-inward*r,b.C-inward*r,t)==null,"convex outward tongue");
        Require(N.Shape(a,b,left,right,tipA,tipB,t*2)==null,"blind relief");
        Require(N.Shape(a,b,left,right,tipA,tipB+Y*.001,t)==null,"mismatched through wall");
        left.Axis=X;
        Require(N.Shape(a,b,left,right,tipA,tipB,t)==null,"inconsistent return");
        left.Axis=inward*(-1);
        b.Sweep=Math.PI*.5;Require(N.Shape(a,b,left,right,tipA,tipB,t)==null,"bend");
        b.Sweep=Math.PI*2;Require(N.Shape(a,b,left,right,tipA,tipB,t)==null,"circle");b.Sweep=Math.PI;

        double[] m={1,0,0,0,0,1,0,-1,0,.14101,.243082,-.0196,.4};
        var arc=Arc(c.Map(m),X,Z,r*m[12]);
        var rim=Line(arc.A,(c-X*.086).Map(m),Z);
        var far=Line(arc.B,(c+X*.086).Map(m),Z);
        P end=c-X*.09+Y*(.080-t)+inward*.001;
        P start=end+inward*(upper?.06585437:.04999307);
        var outer=Line(start.Map(m),end.Map(m),Z);
        var inner=Line((start+X*t).Map(m),(end+X*t).Map(m),Z);
        var ear=Line(new P(-.120,.098,.06685437).Map(m),new P(-.120,.098,.09900693).Map(m),Z);
        var edges=new List<Seg>{arc,rim,far,ear,inner,outer};
        var q=N.Project(shape,arc,edges,m,t);
        Require(q!=null&&q.Datum==outer&&q.High==upper&&q.X,"main wall, not thin ear or inner flange");
        Require(Maker.Match(q.Distance/m[12],.090),"X90");
        Require(N.Verify(q,5,r,new[]{a},m)==N.Proof.Radius,"linked radius");
        Require(N.Verify(q,5,r,new[]{b},m)==N.Proof.None,"other skin");
        var datum=Line(start,end,Y);
        Require(N.Verify(q,2,.09,new[]{a,datum},m)==N.Proof.Center,"real centre");
        Require(N.Verify(q,12,.09,new[]{a,datum},m)==N.Proof.None,"wrong dimension axis");
        Require(N.Verify(q,2,.11,new[]{a,datum},m)==N.Proof.None,"arc extremum");
        Require(N.Verify(q,2,.09,new[]{b,datum},m)==N.Proof.None,"wrong arc");
        Require(N.Verify(q,2,.09,new[]{a},m)==N.Proof.None,"lost datum");
        shape.Ambiguous=true;Require(N.Project(shape,arc,edges,m,t)==null&&shape.Missing.Contains("凹凸"),"ambiguous half");
        shape.Ambiguous=false;
        edges.Remove(inner);
        Require(N.Project(shape,arc,edges,m,t).Datum==null,"no thickness pair");
        edges.Remove(far);
        Require(N.Project(shape,arc,edges,m,t)==null,"missing rim");
        Require(shape.Missing.Contains("真形"),"missing view");
        shape.Seen=true;shape.Radius=true;
        Require(shape.Missing.Contains("定位"),"deleted centre");
        shape.Located=true;shape.Radius=false;
        Require(shape.Missing.Contains("半径"),"deleted radius");
        shape.Radius=true;Require(shape.Missing=="","both verified");
    }
    static Seg Quarter(P c,P first,P second,double r){
        var s=Arc(c,X,Z,r);s.A=c+first*r;s.B=c+second*r;s.Sweep=Math.PI/2;return s;
    }
    static void G04(P x,P y)
    {
        // G04 has an unrelated full circle with exactly the width of the
        // open cut, and six different external quarter rounds of radius r.
        const double t=.0034163,r=.00635;
        P c=y*(-.03175);
        var a=Arc(c,x*(-1),Z,r);var b=Arc(c-Z*t,x,Z*(-1),r);
        var left=Line(a.B,b.A,x);var right=Line(b.B,a.A,x*(-1));
        P tip=c+y*r;
        var cut=N.Shape(a,b,left,right,tip,tip-Z*t,t);
        Require(cut!=null&&cut.Slot,"G04 external U");
        left.Axis=x*(-1);right.Axis=x;
        Require(N.Shape(a,b,left,right,tip,tip-Z*t,t)==null,"rounded projecting lug");
        var low=Line(a.B,a.B-y*.0127,Z);var high=Line(a.A-y*.0127,a.A,Z);
        var turnA=Quarter(x*(-.0127)-y*.04445,x,y*(-1),r);
        var turnB=Quarter(x*.0127-y*.04445,y*(-1),x*(-1),r);
        var opening=Line(x*(-.0254)-y*.0508,x*(-.0127)-y*.0508,Z);
        var far=Line(x*.0254-y*.0508,x*.0127-y*.0508,Z);
        var outer=Quarter(x*(-.0254)-y*.04445,y*(-1),x*(-1),r);
        var datum=Line(x*(-.03175)+y*.04445,x*(-.03175)-y*.04445,Z);
        var hole=Arc(y*.034925,x,Z,r);
        hole.Sweep=2*Math.PI;hole.A=hole.B;
        var edges=new List<Seg>{a,hole,low,high,turnA,turnB,opening,far,outer,datum};
        var q=N.Project(cut,a,edges,Identity,t);
        Require(q!=null&&q.Datum==datum&&q.Mouth==opening,"tangent lip and side");
        Require(Maker.Match(q.Depth,.0254)&&Maker.Match(q.Distance,.03175),"G04 centre and depth");
        Require(N.Verify(q,2,.0127,new[]{low,high},Identity)==N.Proof.Width,"width from walls");
        Require(N.Verify(q,2,.03175,new[]{a,datum},Identity)==N.Proof.Center,"centre on actual U");
        Require(N.Verify(q,2,.0254,new[]{opening,a},Identity)==N.Proof.Depth,"deepest point");
        Require(N.Verify(q,2,.01905,new[]{opening,a},Identity)==N.Proof.None,"centre depth rejected");
        Require(N.Verify(q,6,.0127,new[]{hole},Identity)==N.Proof.None,"same size hole diameter");
        Require(N.Verify(q,2,.03175,new[]{hole,datum},Identity)==N.Proof.None,"same station hole");
        Require(N.Verify(q,5,r,new[]{turnA},Identity)==N.Proof.None,"same size fillet");
        Require(N.Verify(q,2,.0127,new[]{low,datum},Identity)==N.Proof.None,"unrelated line");
        cut.Seen=true;
        cut.Observe(N.Verify(q,2,.0127,new[]{low,high},Identity));
        cut.Observe(N.Verify(q,2,.0254,new[]{opening,a},Identity));
        cut.Observe(N.Verify(q,2,.03175,new[]{hole,datum},Identity));
        Require(cut.Missing.Contains("定位"),"same size hole must not locate U on reopen");
        cut.Observe(N.Verify(q,2,.03175,new[]{a,datum},Identity));
        Require(cut.Missing=="","U verified");
        cut.Depth=false;Require(cut.Missing.Contains("纵深"),"deleted depth");
        cut.Width=false;Require(cut.Missing.Contains("宽度"),"deleted width");
        cut.Located=false;Require(cut.Missing.Contains("定位"),"deleted centre");
        edges.Remove(turnB);Require(N.Project(cut,a,edges,Identity,t)==null,"missing return");
        edges.Remove(turnA);edges.Remove(opening);edges.Remove(far);
        edges.Add(Arc(c-y*.0127,x,Z,r));
        Require(N.Project(cut,a,edges,Identity,t)==null,"closed straight slot cannot be an open U");
    }
    static void Main()
    {
        Require(N.BendOwner("OneBend")&&N.BendOwner("SketchBend")&&N.BendOwner("Hem"),"exclude bend relief and hem");
        Require(!N.BendOwner("ICE")&&!N.BendOwner("MirrorSolid"),"cut-extrude and mirrored cuts");
        C03(true);C03(false);
        G04(X,Y);G04(Y,X);G04(X,Y*(-1));G04(Y,X*(-1));
        Console.WriteLine("Edge notch checks passed: "+checks);
    }
}
