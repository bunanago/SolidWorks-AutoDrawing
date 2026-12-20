// Compile together with src/*.cs. This executable uses only numeric geometry.
using System;
using System.Linq;
using SwDesk;
using Audit=SwDesk.EnvelopeReview;
using Anchor=SwDesk.EnvelopeReview.Anchor;
using Extent=SwDesk.EnvelopeReview.Extent;

internal static class EnvelopeChecks
{
    static int count;
    static readonly P X=new P(1,0),Y=new P(0,1),Z=new P(0,0,1);
    static void Check(bool ok,string message){
        if(!ok)throw new InvalidOperationException(message);
        count++;
    }
    static Extent Range(P u,double a,double b){return new Extent{Axis=u,Min=a,Max=b};}
    static Anchor Vertex(P p){return new Anchor{A=p,B=p};}
    static Anchor Line(P a,P b){return new Anchor{A=a,B=b};}
    static void Orientation(){
        // A right view of a square tube with a reversed, half-scale projection.
        double[] m={0,0,1,0,1,0,-1,0,0,.154,.229,0,.5};
        var u=Audit.Basis(m);
        Check(u!=null&&u[0].Dot(Z)==-1&&u[1].Dot(Y)==1&&u[2].Dot(X)==1,"primary basis");
        var d=new[]{Range(u[0],-.18,.18),Range(u[1],-.02,.02),Range(u[2],-.02,.02)};
        Check(Audit.Align(d,new[]{X,Y,Z}).SequenceEqual(new[]{2,1,0}),"side view axes");
        Check(Audit.Align(d,new[]{Z*(-1),X*(-1),Y}).SequenceEqual(new[]{0,2,1}),"reversed depth");
        Check(Audit.Align(d,new[]{X,(Y+Z).Unit,(Z-Y).Unit})==null,"oblique with common X");
        Check(Audit.Align(d,new[]{X,X,Z})==null,"duplicate directions");
        Check(Audit.Basis(new double[13])==null&&Audit.Basis(new double[1])==null,"invalid matrix");
        m[0]=.05;
        Check(Audit.Basis(m)==null,"skew matrix");
        m[0]=0;m[12]=double.PositiveInfinity;
        Check(Audit.Basis(m)==null,"invalid scale");
        Check(Audit.Direction(2,new P(-.04,0))==0&&Audit.Direction(2,new P(0,-.04))==1,"linear direction");
        Check(Audit.Direction(2,new P(.04,.04))==-2&&Audit.Direction(2,new P())==-2,"oblique or collapsed");
        Check(Audit.Direction(11,new P(0,.04))==-2&&Audit.Direction(12,new P(.04,0))==-2,"conflicting type");
        Check(Audit.Direction(11,null)==0&&Audit.Direction(12,null)==1&&Audit.Direction(2,null)==-1,"missing arrow tips");
        Check(Audit.Resolve(-1,true,true)<0&&Audit.Resolve(0,true,true)==0&&Audit.Resolve(1,true,true)==1,"one dimension cannot credit two axes");
    }
    static void Extrema(){
        var d=Range(X,-.02,.02);
        Anchor left=Line(new P(-.02,-.02),new P(-.02,.02)),right=Line(new P(.02,-.02),new P(.02,.02));
        Check(Audit.Covers(d,.04,right,left)&&Audit.Covers(d,-.04,left,right),"unordered true limits");
        Check(!Audit.Covers(Range(Y,-.02,.02),.04,left,right),"same value on another axis");
        Check(!Audit.Covers(d,.04,left,left)&&!Audit.Covers(d,.04,left,Vertex(new P(.019,0))),"wrong entities");
        Check(!Audit.Covers(d,.04,Line(new P(-.02,.02),new P(-.015,-.02)),right),"only one endpoint on limit");
        Check(!Audit.Covers(d,.040003,left,right)&&!Audit.Covers(d,double.NaN,left,right),"incorrect system value");
        Check(!Audit.Covers(Range(X,.02,-.02),.04,left,right)&&!Audit.Covers(Range(X,double.NaN,.02),.04,left,right),"invalid support planes");
        Check(Audit.Covers(d,.04,Line(new P(-.02,.006),new P(.02,.006)),null),"single spanning edge");
        Anchor a=Vertex(new P(-.02,-.02)),b=Vertex(new P(.02,.02));
        Check(Audit.Covers(d,.04,a,b)&&Audit.Covers(d,.04,a,right),"vertex and line");
        Check(Audit.Possible(a,b,X,.04)&&Audit.Possible(a,b,Y,.04),"diagonal corners need arrows");
        Check(Audit.Possible(left,right,X,.04)&&!Audit.Possible(left,right,Y,.04),"unique opposite lines");
        var arc=new Anchor{Center=new P(-.01,0),Radius=.01,Normal=Z,OnArc=p=>p.X<-.019999};
        Check(Audit.Covers(d,.04,arc,right),"tangent maximum on a trimmed round end");
        arc.OnArc=p=>false;
        Check(!Audit.Covers(d,.04,arc,right),"tangent outside trim");
        arc.OnArc=p=>true;arc.Normal=X;
        Check(!Audit.Covers(d,.04,arc,right),"side projection of an arc");
        Check(!Audit.Covers(d,.04,Vertex(new P(-.01,0)),right),"arc center in place of tangent");
        // A skew bend may terminate at a single vertex. Never substitute the
        // nominal flange length for the support-plane separation.
        var random=new Random(6753);
        for(int k=0;k<80;k++){
            double phi=random.NextDouble()*Math.PI*2;
            P axis=new P(Math.Cos(phi),Math.Sin(phi)),across=new P(-axis.Y,axis.X);
            P p=axis*(-.024)+across*.01,q=axis*.061+across*.045;
            var edge=Line(p,p+across*.04);
            Check(Audit.Covers(Range(axis,-.024,.061),.085,edge,Vertex(q)),"rotated reference envelope");
            Check(!Audit.Covers(Range(axis,-.024,.061),.085,edge,Vertex(q-axis*.00005)),"bend endpoint off support");
        }
    }
    static void Thickness(){
        const double t=.002;
        var a=Line(new P(),X*.1);var b=Line(Z*t,Z*t+X*.1);
        Func<P,P,bool> join=(p,q)=>p.X==0&&q.X==0;
        Func<bool,P,bool> face=(first,n)=>n.Z==(first?-1:1);
        Check(Audit.GaugePair(a,b,Z,t,join,face)&&Audit.GaugePair(a,b,Z*(-1),t,join,face),"two skins connected by thickness edge");
        Check(!Audit.GaugePair(a,b,Y,t,join,face)&&!Audit.GaugePair(a,b,Z,t*2,join,face),"wrong axis or gauge");
        Check(!Audit.GaugePair(a,b,Z,t,(p,q)=>false,face),"no cut edge");
        Check(!Audit.GaugePair(a,b,Z,t,join,(first,n)=>face(!first,n)),"equal width air gap");
        Check(!Audit.GaugePair(a,Line(b.A+Y*.03,b.B+Y*.03),Z,t,join,face),"different depths project to same place");
        Check(!Audit.GaugePair(a,null,Z,t,join,face),"single unverified side");
        Check(Audit.GaugeLabel(" t= ")&&Audit.GaugeLabel("T =")&&!Audit.GaugeLabel("2×")&&!Audit.GaugeLabel("t=2"),"linked thickness label");
    }
    static Audit.Scan NewScan(bool sheet){
        var s=new Audit.Scan{Dims=new[]{Range(X,0,.1),Range(Y,0,.1),Range(Z,0,sheet?.002:.02)},
            Report=new Report(),Sheet=sheet,Thickness=.002};
        s.Start();s.Credit(0,false,true);s.Credit(1,false,true);return s;
    }
    static void Results(){
        var report=new Report{VerifiedEnvelope=3,ExpectedEnvelope=3};
        Audit.Check(null,null,report);
        Check(report.VerifiedEnvelope<0&&report.ExpectedEnvelope==0&&report.Issues.Count==1,"no stale pass on missing reference");
        var s=NewScan(true);
        s.Credit(2,true,true);s.Finish("主视");
        Check(s.Report.VerifiedEnvelope==3&&s.Report.ExpectedEnvelope==3&&s.Report.Issues.Count==0,"shared flat t=");
        s=NewScan(true);s.Dims[2].Max=.04;
        s.Credit(0,true,false);s.Credit(2,false,true);s.Finish("主视");
        Check(s.Report.VerifiedEnvelope==4&&s.Report.ExpectedEnvelope==4&&s.Report.Issues.Count==0,"folded part");
        s=NewScan(true);s.Credit(0,true,false);s.Finish("主视");
        Check(s.Report.VerifiedEnvelope==3&&s.Report.ExpectedEnvelope==4&&s.Report.Issues.Count==1,"same value not shared by geometry");
        s=NewScan(true);s.Credit(2,false,true);s.Finish("主视");
        Check(s.Report.VerifiedEnvelope==3&&s.Report.ExpectedEnvelope==4&&s.Report.Issues.Any(f=>f.Message.Contains("板厚")),"missing t=");
        s=NewScan(false);s.Credit(2,false,true);s.Finish("主视");
        Check(s.Report.VerifiedEnvelope==3&&s.Report.ExpectedEnvelope==3&&s.Report.Issues.Count==0,"machined");
        s=NewScan(false);s.Credit(0,false,true);s.Finish("主视");
        Check(s.Report.VerifiedEnvelope==2&&s.Report.Issues.Any(f=>f.Message.Contains("纵深")),"duplicate does not repair missing axis");
        foreach(int type in new[]{2,11,12})Check(Audit.Live(type,.01,1,false,false,true),"native linear");
        foreach(int type in new[]{0,1,3,4,5,6,10})Check(!Audit.Live(type,.01,1,false,false,true),"other dimension types");
        foreach(int visibility in new[]{0,2,3})Check(!Audit.Live(2,.01,visibility,false,false,true),"unconfirmed visibility");
        Check(!Audit.Live(2,.01,1,true,false,true)&&!Audit.Live(2,.01,1,false,true,true)&&
            !Audit.Live(2,.01,1,false,false,false)&&!Audit.Live(2,double.PositiveInfinity,1,false,false,true),"non-live values");
    }
    static void Main(){
        Orientation();Extrema();Thickness();Results();
        Console.WriteLine("EnvelopeChecks OK ("+count+")");
    }
}
