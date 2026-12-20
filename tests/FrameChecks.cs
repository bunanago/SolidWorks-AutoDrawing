using System;
using System.Collections.Generic;
using System.Linq;
using SwDesk;
using Member = SwDesk.FrameRules.Member;
using Measure = SwDesk.FrameRules.Measure;

internal static class FrameChecks
{
    private static int count;
    private static void Check(bool condition, string name)
    {
        if (!condition) throw new Exception("Frame check failed: " + name);
        ++count;
    }

    private static Member Stock(string key, double left, double front, double bottom, double right, double back, double top)
    {
        Member m = new Member(key);
        m.Lo[0] = left*.001; m.Lo[1] = front*.001; m.Lo[2] = bottom*.001;
        m.Hi[0] = right*.001; m.Hi[1] = back*.001; m.Hi[2] = top*.001;
        return m;
    }

    private static void Value(IEnumerable<Measure> plan, int axis, bool reference, double expected)
    {
        Check(plan.Count(item => item.Axis == axis && item.Reference == reference &&
            Math.Abs(1000*item.Value - expected) < .00001) == 1, "unique axis/length " + axis + " " + expected);
    }

    private static void Assemblies()
    {
        int isolated;
        var portal = new[] {
            Stock("left",0,0,0,40,360,40), Stock("right",480,0,0,520,360,40), Stock("top",0,360,0,520,400,40)
        };
        List<Measure> a = FrameRules.Plan(portal, out isolated);
        Check(isolated == 0 && a.Count == 1, "A01 flush edges do not need offsets");
        Value(a,0,true,440);
        Check(a[0].First == "left" && a[0].Second == "right", "different occurrences");
        var rectangle = new[] {
            Stock("left",0,40,0,40,400,40), Stock("right",480,40,0,520,400,40),
            Stock("top",0,400,0,520,440,40), Stock("bottom",0,0,0,520,40,40)
        };
        a = FrameRules.Plan(rectangle, out isolated);
        Check(isolated == 0 && a.Count == 2, "A02 two references without repeated overall dimensions");
        Value(a,0,true,440);
        Value(a,1,true,360);
        var basePlate = Stock("base",0,0,0,140,80,8);
        var web = Stock("web",20,37,8,120,43,58);
        a = FrameRules.Plan(new[] { basePlate, web }, out isolated);
        Check(isolated == 0 && a.Count == 2, "A03 two independent locations");
        Value(a,0,false,20);
        Value(a,1,false,37);
        Check(a.All(d => d.ContactAxis == 2 && Math.Abs(d.Contact - .008) < 1e-8),
            "A03 pair uses the mounting surface, no Z offset");
        var rev = FrameRules.Plan(new[] { web, basePlate }, out isolated);
        Check(a.Select(d => d.Id).SequenceEqual(rev.Select(d => d.Id)), "independent of enumeration order");
        var otherWeb = Stock("other",20,40,8,120,46,58);
        a = FrameRules.Plan(new[] { basePlate,otherWeb },out isolated);
        Value(a,1,false,34);
        Check(a.First(d => d.Axis == 1).First == "other", "nearest high datum on asymmetric web");
        var flushWeb = Stock("flush",0,0,8,100,6,58);
        Check(FrameRules.Plan(new[] {basePlate,flushWeb},out isolated).Count == 0 && isolated == 0,
            "flush on two sides");
        var post1 = Stock("front",20,10,8,120,16,58);
        var post2 = Stock("rear",20,64,8,120,70,58);
        a = FrameRules.Plan(new[] {basePlate,post1,post2},out isolated);
        Check(a.Count == 3 && a.Count(d => d.Axis == 0) == 1, "shared plane located once, distinct stations retained");
        var shared = a.Single(d => d.Axis == 0);
        Check(shared.Second == "front" && shared.Alternatives.Count == 1 &&
            shared.Alternatives[0].Second == "rear" && shared.Alternatives[0].Id == shared.Id,
            "occluded post can fall back to aligned visible pair");
        Check(a.Where(d => d.Axis == 1).All(d => d.Alternatives.Count == 0),
            "equal values cannot substitute for other stations");
        Check(a.Count(d => d.Axis == 1 && Math.Abs(d.Value-.010) < 1e-8) == 2,
            "same value does not merge distinct endpoints");
        var cube = Stock("cube",0,0,0,100,100,100);
        var cap = Stock("cap",20,20,100,80,80,120);
        a = FrameRules.Plan(new[] {cube,cap},out isolated);
        Check(a.Count == 2 && a[0].Id != a[1].Id, "equal dimensions on two axes retained");
    }

    private static void Exclusions()
    {
        int isolated;
        var a = Stock("a",0,0,0,100,100,100);
        foreach (var b in new[] {
            Stock("air",10,10,100.1,90,90,110),
            Stock("overlap",10,10,99,90,90,110),
            Stock("line",100,20,100,110,90,110),
            Stock("point",100,100,100,110,110,110),
            Stock("apart",170,0,0,200,100,100)
        })
            Check(FrameRules.Plan(new[] {a,b},out isolated).Count == 0 && isolated == 2, "unsupported " + b.Name);
        Check(FrameRules.Plan(new[] {a, new Member("incomplete")},out isolated).Count == 0, "incomplete projection");
        Check(!FrameRules.Joins(.02,.025,.0251,.035,.025,1e-6), "gap in visible edges");
        Check(!FrameRules.Joins(.02,.028,.025,.035,.025,1e-6), "overlap at screen contact");
        Check(FrameRules.Joins(.025,.02,.035,.025,.025,1e-6), "inverted edge direction");
    }

    private static void ViewCoordinates()
    {
        var member = new Member("web");
        Check(member.Include(0,true,.075,.215,.095,.195,1), "front view X");
        Check(member.Include(0,false,.31,.38,.32,.37,.5), "mirrored scaled X");
        Check(member.Include(1,false,.12,.152,.1348,.1372,.4), "mirrored Y");
        Check(!member.Complete, "needs third axis");
        Check(member.Include(2,true,.35,.408,.358,.408,1), "third axis");
        Check(member.Complete && Math.Abs(member.Lo[1]-.037) < 1e-9, "shared 3D origin");
        Check(!member.Include(1,true,.10,.18,.135,.141,1), "reject mismatched component placement");
        Check(!member.Include(1,true,.10,.18,.135,.141,0), "reject invalid scale");
        Check(!member.Include(1,true,.10,double.NaN,.137,.143,1), "reject missing far surface");
        Check(!member.Include(0,false,double.NegativeInfinity,.215,.095,.195,1), "reject unbounded origin");
        Check(!member.Include(0,true,.10,.18,.09,.141,1), "reject edge outside assembly");
    }

    public static void Main()
    {
        Assemblies();
        Exclusions();
        ViewCoordinates();
        Console.WriteLine("Frame location checks passed: " + count);
    }
}
