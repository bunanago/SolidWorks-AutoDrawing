// Offline tests for the SW 2020 acceptance document manifest. No COM activation.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using SwDesk;
using Occurrence = SwDesk.SpecimenPlan.Occurrence;

internal static class SpecimenChecks
{
    private const string Folder = @"D:\工程验收\机架 样件 #1\SW2020_验收_ab12ef34";
    private const string Token = "ab12ef34";
    private static int checks;
    private static void Assert(bool value, string label)
    {
        if (!value) throw new Exception("Specimen test failed: " + label);
        ++checks;
    }
    private static void Deny(Action action, string label)
    {
        try { action(); }
        catch (InvalidOperationException) { ++checks; return; }
        throw new Exception("Accepted incorrect specimen: " + label);
    }
    private static void Save(SpecimenPlan plan, string id, string config)
    {
        plan.Record(id, plan.FileFor(id), config, config);
    }
    private static Occurrence Child(SpecimenPlan plan, string id, int instance)
    {
        string file = plan.FileFor(id), config = "默认 " + id;
        return new Occurrence { Name = id + "_" + Token + "-" + instance, Reference = file, LoadedPath = file,
            Configuration = config, LoadedConfiguration = config };
    }
    private static List<Occurrence> Valid(SpecimenPlan p)
    {
        if (p.Number == -3) return new List<Occurrence> { Child(p,"P04",1), Child(p,"P03",1) };
        var members = new List<Occurrence> { Child(p,"P01",1), Child(p,"P02",1), Child(p,"P01",2) };
        if (p.Number == -2) members.Add(Child(p,"P02",2));
        return members;
    }
    private static SpecimenPlan Assembly(int n)
    {
        var plan = new SpecimenPlan(Folder,n,Token);
        var children = n == -3 ? new[] {"P03","P04"} : new[] {"P01","P02"};
        string root = "A0" + (-n);
        Assert(plan.Root == root && plan.FileFor(root) == Path.Combine(Folder, root+".SLDASM"), "main name " + root);
        Assert(plan.Stems.Count() == 3 && plan.Stems.Contains(root), "only actual sources checked");
        foreach (string id in children)
        {
            Assert(plan.FileFor(id) == Path.Combine(Folder,id+"_"+Token+".SLDPRT"), "randomized child " + id);
            Save(plan,id,"默认 " + id);
        }
        Save(plan,root,"默认");
        plan.CheckRoot(plan.FileFor(root), "默认");
        var members = Valid(plan);
        plan.CheckOccurrences(members, members.Count);
        Assert(members.Count == (n == -1 ? 3 : n == -2 ? 4 : 2), "correct occurrence count");
        return plan;
    }
    private static void RejectChanges(SpecimenPlan p)
    {
        var good = Valid(p);
        Action<Action<Occurrence>,string> change = (mutate,label) => {
            var rows = Valid(p); mutate(rows[0]); Deny(() => p.CheckOccurrences(rows,rows.Count),label);
        };
        change(x => x.Reference = Path.Combine(@"D:\公司目录",Path.GetFileName(x.Reference)), "foreign reference");
        change(x => x.LoadedPath = Path.Combine(@"D:\公司目录",Path.GetFileName(x.Reference)), "foreign loaded part");
        change(x => x.Reference = x.Reference.Replace(Token,"abcdabcd"), "different run");
        change(x => x.Reference = p.FileFor(p.Root), "assembly masquerading as part");
        change(x => x.Configuration = "未使用", "substituted referenced configuration");
        change(x => x.LoadedConfiguration = "未使用", "different active configuration");
        change(x => x.Configuration = "", "unknown reference configuration");
        change(x => x.LoadedConfiguration = "", "unknown document configuration");
        change(x => x.Name = good[1].Name, "same occurrence repeated");
        change(x => x.Name = "", "missing instance identity");
        Deny(() => p.CheckOccurrences(good,good.Count-1),"nested component");
        var fewer = good.Skip(1).ToArray();
        Deny(() => p.CheckOccurrences(fewer,fewer.Length),"missing part");
        var more = good.Concat(new[] { good[0] }).ToArray();
        Deny(() => p.CheckOccurrences(more,more.Length),"additional part");
        var wrongCounts = Valid(p);
        wrongCounts[0] = Valid(p)[1]; wrongCounts[0].Name += "-extra";
        Deny(() => p.CheckOccurrences(wrongCounts,good.Count),"excess of one part compensates for missing part");
        Deny(() => p.CheckRoot(p.FileFor(p.Root),"另一个配置"),"changed assembly configuration");
        Deny(() => p.CheckRoot(@"D:\旧目录\"+p.Root+".SLDASM","默认"),"different assembly");
        Deny(() => p.Record(p.Root,p.FileFor(p.Root),"默认","默认"),"duplicate save record");
    }
    private static void Availability()
    {
        var tried = new List<string>();
        int removed = 0;
        Assert(Fixtures.TryMaterial(db => { tried.Add(db); return true; }, () => ++removed)
            && tried.SequenceEqual(new[] {"solidworks materials.sldmat"}) && removed == 0, "preferred material database");
        tried.Clear();
        Assert(Fixtures.TryMaterial(db => {
            tried.Add(db); if (db.Length > 0) throw new COMException("unavailable"); return true;
        }, () => ++removed) && tried.Count == 2 && tried.Last() == "" && removed == 0, "fallback to default database");
        Assert(!Fixtures.TryMaterial(db => false, () => ++removed) && removed == 1, "template material cleared if lookup fails");
        Assert(!Fixtures.TryMaterial(db => { throw new COMException(); }, () => { throw new COMException(); }),
            "database access failure never certifies a weight or blocks geometry");
        var plan = Assembly(-1);
        var part = new PartInfo { Material = "AISI 1020", Kg = 1.2, Area = .04, Number = "P01" };
        var sibling = new PartInfo { Material = "AISI 1020", Kg = 2.4 };
        var total = new PartInfo { Material = "AISI 1020", Kg = 4.8 };
        plan.ClearUnverified(part,"P01");
        Assert(part.Kg == 1.2 && !plan.HasMissingMaterial, "verified values retained");
        plan.MissingMaterial("P01");
        plan.ClearUnverified(part,"P01");
        plan.ClearUnverified(sibling,"P02");
        plan.ClearUnverified(total,"A01");
        Assert(plan.HasMissingMaterial && plan.MissingNumbers == "P01", "explicit material warning");
        Assert(part.Kg == null && part.Material == "" && part.Area == .04 && part.Number == "P01", "blank weight only");
        Assert(total.Kg == null && total.Material == "", "unverified assembly mass never shown");
        Assert(sibling.Kg == 2.4 && sibling.Material == "AISI 1020", "verified sibling preserved");
    }
    public static void Main()
    {
        foreach (int n in new[] { -1,-2,-3 }) RejectChanges(Assembly(n));
        foreach (int n in new[] { 1,8,13,14,15,16,17 })
        {
            var p = new SpecimenPlan(Folder,n,Token);
            string expected = "S" + n.ToString("00");
            Assert(p.FileFor(expected) == Path.Combine(Folder,expected+".SLDPRT") && p.Stems.Single()==expected, "sheet filename");
            Deny(() => p.CheckRoot(p.FileFor(expected),"默认"), "not yet saved");
            Deny(() => p.Record(expected,p.FileFor(expected),"默认","变化"), "configuration changed on save");
            Save(p,expected,"默认");
            p.CheckRoot(p.FileFor(expected),"默认");
            p.MissingMaterial(expected);
            var info = new PartInfo { Kg = 7 };
            p.ClearUnverified(info,expected);
            Assert(info.Kg == null,"blank sheet weight when steel missing");
        }
        Deny(() => new SpecimenPlan(Folder,-4,Token),"unknown assembly");
        Deny(() => new SpecimenPlan(Folder,18,Token),"unknown sheet");
        Deny(() => new SpecimenPlan(Folder,-1,"..\\other"),"invalid filename suffix");
        Deny(() => new SpecimenPlan(@"D:\"+new string('a',238),-1,Token),"too long for SW");
        Availability();
        Console.WriteLine("Specimen checks passed: " + checks);
    }
}
