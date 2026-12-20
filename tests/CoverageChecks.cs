// Compile beside src/*.cs with the SOLIDWORKS interop references. No COM
// connection is created. Coordinates below follow the model convention (m).
using System;
using System.Linq;
using SwDesk;
using Piece=SwDesk.Coverage.Piece;
using Rim=SwDesk.Coverage.Rim;
using Opening=SwDesk.Coverage.Opening;

internal static class CoverageChecks
{
    static readonly P X=new P(1,0),Y=new P(0,1),Z=new P(0,0,1);
    const double R=.005, T=.002;
    static int checks;
    static void Require(bool value,string test)
    {
        if(!value)throw new InvalidOperationException(test);
        checks++;
    }

    static P Cross(P u,P v)
    {
        return new P(u.Y*v.Z-u.Z*v.Y,u.Z*v.X-u.X*v.Z,u.X*v.Y-u.Y*v.X);
    }
    static Piece[] Slot(P p,P unit,P normal,double span)
    {
        P q=p+unit*span, across=Cross(normal,unit)*R;
        var a=new Piece{C=p,A=p+across,B=p-across,Middle=p-unit*R,Radius=R,Sweep=Math.PI};
        var b=new Piece{C=q,A=q-across,B=q+across,Middle=q+unit*R,Radius=R,Sweep=Math.PI};
        return new[]{a,new Piece{A=b.B,B=a.A},b,new Piece{A=a.B,B=b.A}};
    }
    static void RotatedSlots()
    {
        var random=new Random(2402);
        for(int i=0;i<180;++i)
        {
            P n=new P(random.NextDouble()-.5,random.NextDouble()-.5,random.NextDouble()-.5).Unit;
            P u=Cross(n,Math.Abs(n.X)<.9?X:Z).Unit;
            P p=new P(.05,.075,-.03);
            Piece[] rim=Slot(p,u,n,.030);
            Rim f=Coverage.Shape(n,rim);
            Require(f!=null&&f.Slot,"rotated slot");
            Require(Math.Abs(f.Length-.040)<1e-10&&Math.Abs(f.Width-.010)<1e-10,"width and overall length");
            Require(Math.Abs(SlotNotes.Straight(f.Width,f.Length)-.030)<1e-10,"tangent length equals arc spacing");
            var other=Slot(p-n*T,u,n*(-1),.030).Reverse().ToArray();
            Rim g=Coverage.Shape(n*(-1),other);
            Require(f.Opposite(g,T),"opposite skin, opposite edge order");
            Require(f.OppositeAtAnyDepth(g),"machined part slot, unknown stock thickness");
            Require(f.At(n*(-T))==g.At(new P()),"through lookup");
            Require(!f.Opposite(g,T*.8),"incorrect thickness");
            g.Normal=n;
            Require(!f.Opposite(g,T),"same facing cannot be a paired exit");
            Require(!f.OppositeAtAnyDepth(g),"coaxial step cannot be a paired exit");
            rim[2].Middle=rim[2].C-u*R;
            Require(Coverage.Shape(n,rim)==null,"concave arc is not a straight slot");
            rim[2].Middle=rim[2].C+u*R;
            rim[1].A=rim[2].A;
            Require(Coverage.Shape(n,rim)==null,"crossed, nonparallel side");
        }
    }

    static void Rings()
    {
        var disk=new Piece{C=Y*-.043,Radius=.004,Sweep=2*Math.PI};
        var round=Coverage.Shape(Z,new[]{disk});
        Require(round!=null&&!round.Slot&&Math.Abs(round.Width-.008)<1e-10,"ordinary circle");
        Require(Coverage.Shape(Z,new[]{new Piece{C=disk.C,Radius=.004,Sweep=Math.PI/2}})==null,"ordinary radius");
        var first=new Piece{C=disk.C,Radius=.004,Sweep=Math.PI};
        var last=new Piece{C=disk.C,Radius=.004,Sweep=Math.PI};
        Require(Coverage.Shape(Z,new[]{first,last})!=null,"one rim split by a seam");
        last.C=last.C+X*.01;
        Require(Coverage.Shape(Z,new[]{first,last})==null,"separate semicircles");
        Require(Coverage.Shape(Z,Slot(new P(),X,Z,.030).Take(3).ToArray())==null,"open notch");
        var wrong=Slot(new P(),X,Z,.030);
        wrong[2].Radius+=.0004;
        Require(Coverage.Shape(Z,wrong)==null,"unequal end radii");
        var blind=Coverage.Shape(Z*(-1),new[]{new Piece{C=disk.C-Z*.001,Radius=.004,Sweep=2*Math.PI}});
        Require(!round.Opposite(blind,T),"blind floor");
        var other=new Piece{C=disk.C+Z*.05,Radius=.004,Sweep=2*Math.PI};
        Require(disk.Identity!=other.Identity,"same projection on another flange");
    }

    static void Location()
    {
        var basePoint=new P(.130,.145);
        for(int i=0;i<180;i++)
        {
            double rad=i*Math.PI/180;
            P v=new P(Math.Cos(rad),Math.Sin(rad))*.015;
            P n=new P(-Math.Sin(rad),Math.Cos(rad))*.005;
            P left=basePoint-v,right=basePoint+v;
            int along=Coverage.CentralAxis(left,right,.010,right,left);
            int across=Coverage.CentralAxis(left,right,.010,basePoint+n,basePoint-n);
            Require(along==1&&across==2&&(along|across)==3,"two perpendicular axes");
            Require(Coverage.CentralAxis(left,right,.010,right+n,right-n)==0,"cross at end arc is not a slot centre");
            Require(Coverage.CentralAxis(left,right,.010,basePoint+n+v*.1,basePoint-n-v*.1)==0,"oblique cross");
            Require(Coverage.CentralAxis(left,right,.010,basePoint+n*2,basePoint-n*2)==0,"wrong wall pair");
            foreach(bool x in new[]{true,false})
            {
                double correct=basePoint.At(x);
                Require(Coverage.AtCenter(basePoint+v,basePoint-v,x,.011,correct),"midpoint reference");
                if(Math.Abs(v.At(x))>1e-6)
                    Require(!Coverage.AtCenter(basePoint+v,basePoint-v,x,correct+v.At(x),.011),"arc end rejected");
            }
        }
        var c=new Coverage.Chain();
        var full=new[]{.01,.04,.07,.10};
        Require(c.Step(.01,.04,3,full),"complete pitch");
        Require(c.Located().Count==0,"pitch without datum");
        c.Anchor(.04);
        Require(c.Located().Count==4,"datum propagates over full row");
        var sparse=new Coverage.Chain();
        sparse.Anchor(.01);
        Require(!sparse.Step(.01,.04,3,new[]{.01,.04,.10,.13}),"missing centre in row");
        Require(sparse.Located().Count==1,"no phantom location");
        Require(!sparse.Step(.01,.04,Int32.MaxValue,full),"malformed quantity bounded");
        Require(Coverage.Count("4×")==4&&Coverage.Count(" 3 -")==3&&Coverage.Count("")==1,"group prefixes");
        Require(SlotNotes.Same(" 2-10.00 × 40.00 ","2-10×40"),"SW trailing zeros");
        var feature=new Opening{Front=Coverage.Shape(Z,Slot(new P(),X,Z,.030))};
        Require(Coverage.Missing(feature).Contains("真形视图"),"hidden opening");
        feature.Seen=feature.Marked=feature.Oriented=feature.Sized=true;
        Require(Coverage.Missing(feature).Contains("几何中心"),"missing slot location");
        feature.X=feature.Y=true;
        Require(Coverage.Missing(feature)=="","complete opening");
    }

    static Opening VisibleSlot()
    {
        return new Opening{Front=Coverage.Shape(Z,Slot(new P(),X,Z,.030)),FirstX=X,
            Seen=true,Marked=true,Oriented=true,Sized=true};
    }

    static void ModelAxes()
    {
        var slot=VisibleSlot();
        slot.Locate(X);
        slot.Locate(X*(-1));
        Require(slot.X&&!slot.Y&&Coverage.Missing(slot).Contains("竖直"),"mirrored duplicate is one model direction");
        slot.Locate(Z);
        Require(!slot.Y,"the plate normal is not a second slot location");
        slot.Locate((X+Y).Unit);
        Require(!slot.Y,"two oblique dimensions do not establish orthogonal coverage");
        slot.Locate(Y);
        Require(Coverage.Missing(slot)=="","true shape X and Y complete the slot");
        for(int i=1;i<=90;i++)
        {
            double angle=i*Math.PI/180;
            P u=new P(Math.Cos(angle),Math.Sin(angle)),v=Cross(Z,u);
            var same=VisibleSlot();
            // Sheet X in the first view and sheet Y after a quarter turn
            // represent the same physical axis, even with a reversed sign.
            same.Locate(u);same.Locate(u*(-1));
            Require(Coverage.Missing(same)!="","rotated duplicate cannot fill a missing axis");
            same.Locate(v);
            Require(Coverage.Missing(same)=="","independent orthogonal pair in rotated views");
        }
        var stacked=new Coverage.Chain();
        var row=new[]{.01,.04,.07,.10};
        stacked.Anchor(.01,10);
        Require(stacked.Step(.01,.04,3,row,10,10),"contiguous array on a single plane");
        var seen=stacked.Located();
        Require(seen.Count==4&&seen.Contains(Coverage.Chain.Node(.07,10)),"same plane pitch propagates");
        Require(!seen.Contains(Coverage.Chain.Node(.01,11))&&!seen.Contains(Coverage.Chain.Node(.07,11)),
            "coincident stations on a second level stay independent");
        Require(!stacked.Step(.01,.04,3,row,10,11),"no extrapolated pitch across two flanges");
        Require(stacked.Step(.04,.085,1,row,10,11)&&stacked.Located().Contains(Coverage.Chain.Node(.085,11)),
            "explicit dimension connecting two levels is accepted");
        Require(stacked.Located().Count==5,"cross-level measurement covers only the actual destination");
        var report=new Report{VerifiedOpenings=9};
        Coverage.Check(null,null,report);
        Require(report.VerifiedOpenings==-1,"unknown coverage clears a stale result");
    }

    static void NativeSlotCenters()
    {
        // S13 and S15: the symbol origin reported by the group is (0,0,0),
        // while its annotation grip is near an end. It is the member's true
        // centre in sheet coordinates which matters.
        double[] origin={.149858,.197082};
        P center=new P(origin);
        double[] matrix={1,0,0,0,1,0,0,0,1,origin[0],origin[1],.001,1};
        foreach(double offset in new[]{.0325,.00185})
        {
            P left=center-X*offset,right=center+X*offset;
            Require(SlotCenter.NativeCenter(left,right,new[]{0.0,0.0,0.0},matrix,origin,1),"true native slot centre");
            Require(!SlotCenter.NativeCenter(left,right,new[]{offset,0.0,0.0},matrix,origin,1),"horizontal slot end sharing Y");
            Require(!SlotCenter.NativeCenter(center-Y*offset,center+Y*offset,new[]{0.0,-offset,0.0},matrix,origin,1),
                "vertical slot end sharing X");
            Require(!SlotCenter.NativeCenter(left,right,new[]{.001,0.0,0.0},matrix,origin,1),"nearby unrelated mark");
            Require(!SlotCenter.NativeCenter(left,right,null,matrix,origin,1),"no native member coordinate");
        }
        double[] turn={0,1,0,-1,0,0,0,0,1,.060,.090,0,.5};
        double[] grouped={.024,-.012};
        P groupedCenter=center+new P(.012,-.006);
        Require(SlotCenter.NativeCenter(groupedCenter-X*.01,groupedCenter+X*.01,grouped,turn,origin,.5),
            "SW grouped relative XY uses view position and scale");
        double[] model={.024,-.012,.003};
        P mapped=new P(model).Map(turn);
        Require(SlotCenter.NativeCenter(mapped-X*.01,mapped+X*.01,model,turn,origin,.5),
            "model XYZ centre uses the complete rotated transform");
        Require(!SlotCenter.NativeCenter(mapped-X*.01,mapped+X*.01,grouped,turn,origin,.5),
            "two view-local ordinates are not a model point");
        Require(!SlotCenter.NativeCenter(center-X*.01,center+X*.01,new[]{0.0,0.0,0.0},
            matrix,new[]{origin[0]+.01,origin[1]},1),"contradictory centre and endpoint evidence");
    }
    public static int Main()
    {
        Rings(); RotatedSlots(); Location(); ModelAxes(); NativeSlotCenters();
        Console.WriteLine("Coverage checks: {0} assertions passed.",checks);
        return 0;
    }
}
