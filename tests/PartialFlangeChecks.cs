// Offline geometry tests. Build with src/*.cs and /main:PartialFlangeChecks.
using System;
using System.Collections.Generic;
using SwDesk;
using V = SwDesk.Bends.V;
using Fold = SwDesk.Bends.Fold;
using Skin = SwDesk.Bends.Skin;
using Contact = SwDesk.Bends.Contact;
using Wing = SwDesk.Bends.Wing;
using Line = SwDesk.Bends.Line;

internal static class PartialFlangeChecks
{
    static readonly V X = new V(1,0), Y = new V(0,1), Z = new V(0,0,1);
    static int checks;
    static void Must(bool value,string label)
    {
        if (!value) throw new InvalidOperationException(label);
        checks++;
    }
    static void Near(double a, double b, string label) { Must(Math.Abs(a-b)<1e-9,label); }
    static Line Segment(V a,V b) { return new Line { A=a,B=b }; }

    static void Sample(V outwards, V height, V axis, V origin, double lo, double hi)
    {
        double t = .003, radius = .004;
        V center = origin.Without(axis) + outwards * .091 + height * .094;
        double offset = origin.Dot(axis);
        var s = new Skin { Centre=center, Axis=axis, Radius=radius };
        s.Sides.Add(new Contact { Radial=height, Low=lo+offset, High=hi+offset });
        s.Sides.Add(new Contact { Radial=outwards*-1, Low=lo+offset, High=hi+offset });
        var fold = new Fold { Outer=s, Angle=Math.PI/2 };
        fold.Ray[0]=outwards; fold.Ray[1]=height*-1;
        V tip=origin+outwards*.120+height*.098;
        V bend=origin+outwards*.091+height*.098;
        V top=origin+outwards*.087+height*.094;
        V shelf=origin+outwards*.087+height*.080;
        var edges = new List<Line> {
            Segment(tip+axis*lo,bend+axis*lo), Segment(bend+axis*hi,tip+axis*hi),
            Segment(tip+axis*hi,tip+axis*lo), Segment(bend+axis*lo,bend+axis*hi) };
        var wall = new List<Line> {
            Segment(top+axis*lo,shelf+axis*lo), Segment(shelf+axis*hi,top+axis*hi),
            Segment(shelf+axis*.001,shelf+axis*lo), Segment(shelf+axis*hi,shelf+axis*.149) };
        var outer = new List<Line> {
            Segment(origin+outwards*.086,origin+outwards*.02),
            Segment(origin+outwards*.02+axis*.150,origin+outwards*.086+axis*.150) };
        var inner = outer.ConvertAll(l=>Segment(l.B+height*t,l.A+height*t));
        Wing w = Bends.PartialContour(fold,0,edges,wall);
        Must(w!=null,"rectangular tab with steps");
        Must(Bends.WingDatum(w,outer,inner,t),"opposed skins bound the true mounting face");
        Near(w.Low-w.Datum,lo,"datum remains independent of side edge relief");
        Near(w.High-w.Low,hi-lo,"width of rectangular lip");
        Near(w.Shelf-w.Base,.080,"height to shoulder from outside skin");
        Must(w.Origins.Count==2 && w.Origins.Contains(outer[0]) && w.Origins.Contains(inner[0]),
             "only the two actual leading edges are valid origins");
        Must(!Bends.WingDatum(w,outer,inner,t+.001),"wrong gauge");
        inner[0].A+=axis*.001;
        Must(!Bends.WingDatum(w,outer,inner,t),"slanting edge is not a datum");
        inner[0].A-=axis*.001;
        inner[0].B+=outwards*.001;
        Must(!Bends.WingDatum(w,outer,inner,t),"unrelated co-level edge");
        Line first=wall[0], last=wall[3];
        wall.RemoveAt(3);
        Must(Bends.PartialContour(fold,0,edges,wall)==null,"one shoulder only");
        wall.Add(last);
        wall[0]=Segment(first.A+axis*.001,first.B);
        Must(Bends.PartialContour(fold,0,edges,wall)==null,"unconnected step");
        wall[0]=first;
        wall[1].A+=height*.001; wall[3].A+=height*.001; wall[3].B+=height*.001;
        Must(Bends.PartialContour(fold,0,edges,wall)==null,"unequal shoulder heights");
        wall[1].A-=height*.001; wall[3].A-=height*.001; wall[3].B-=height*.001;
        edges[2].A-=axis*.001;
        Must(Bends.PartialContour(fold,0,edges,wall)==null,"lip cropped short");
        edges[2].A+=axis*.001;
        s.Sides[0].Low+=.0001;
        Must(Bends.PartialContour(fold,0,edges,wall)==null,"two contacts have different limits");
        s.Sides[0].Low-=.0001;
        fold.Angle+=.01;
        Must(Bends.PartialContour(fold,0,edges,wall)==null,"non-square flange");
    }

    public static int Main()
    {
        Must(Bends.WingOrder(.009,.017,.025,0,.0396,-.0012,.0612,-.0064,.0664),
             "two nested spans leave an inner lane for the short chain");
        Must(!Bends.WingOrder(.009,.017,.025,-.003,.0396,-.0012,.0612,-.0064,.0664),
             "do not reorder a chain outside the middle envelope");
        Must(!Bends.WingOrder(.009,.017,.029,0,.0396,-.0012,.0612,-.0064,.0664),
             "do not displace manually staggered lanes");
        Must(!Bends.WingOrder(.009,.017,.025,0,.0396,-.0012,.0612,-.0012,.0664),
             "touching spans are not a strict nest");
        Sample(X,Y,Z,new V(),.036,.114);
        Sample(X*-1,Y,Z,new V(),.06685437,.09900693);
        Sample(Y,X,Z*-1,new V(.159,.052,-.145),.024,.080);
        Sample(X,Z*-1,Y,new V(-.504,.145,.009),.040,.123);
        Sample((X+Y).Unit(),(X-Y).Unit(),Z,new V(.184,.129,.250),.047,.105);
        Console.WriteLine("Partial edge flange geometry: {0} assertions passed.",checks);
        return 0;
    }
}
