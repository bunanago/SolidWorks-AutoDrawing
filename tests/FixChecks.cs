// Offline guards for native drawing-copy changes. No COM session is required.
using System;
using System.Collections.Generic;
using System.Linq;
using SwDesk;

internal static class FixChecks
{
    static int count;
    const string Key="RD1@工程图视图1";
    static void Must(bool ok,string label)
    {
        if (!ok) throw new InvalidOperationException(label);
        count++;
    }
    static Finding Entry(string text)
    {
        return new Finding { Message=Key+" "+text,ViewName="工程图视图1",AnnotationName=Key };
    }
    static Report Example(bool warning)
    {
        var r=new Report { Views=3,Dimensions=2,VisibleDimensions=2,Reference="sample.SLDPRT",Configuration="折弯" };
        r.Snapshot=new Dictionary<string,Witness> {
            { "first",new Witness { Type=2,Value=.0358,Visible=true,Link="3,3",Reference=false,Prefix="",Suffix="" } },
            { "other",new Witness { Type=2,Value=.08,Visible=true,Link="1,1",Reference=true,Prefix="",Suffix="" } }
        };
        if (warning) r.Issues.Add(Entry("的文字可能被模型轮廓穿过。请调整标注位置后检查打印效果。"));
        r.Warn("材料需要复核。");
        return r;
    }
    static void Eligibility()
    {
        foreach (string text in new[]{"标注超出图纸。","的文字接近或超出常用 GB 图框内边，请核对可打印区域。",
            "与 RD2@工程图视图1 文字可能重叠。","的文字进入 工程图视图3 的投影范围。",
            "的文字可能被RD5@工程图视图1穿过。请调整标注位置后检查打印效果。"})
            Must(DrawingFix.Eligible(Entry(text)),"real warning");
        foreach (string text in new[]{"尺寸悬空。","尺寸值被替换或隐藏。","无法核实关联实体。","与 视图1 的视图范围重叠。",
            "公司复核 · 标注超出图纸。","读数无效。"})
            Must(!DrawingFix.Eligible(Entry(text)),"unrelated warning");
        Finding f=Entry("标注超出图纸。");
        f.Advisory=true;
        Must(!DrawingFix.Eligible(f),"advice is not a local finding");
        f.Advisory=false; f.ViewName="";
        Must(!DrawingFix.Eligible(f),"missing view");
        f.ViewName="v"; f.AnnotationName="RD2";
        Must(!DrawingFix.Eligible(f),"wrong item");
        f.AnnotationName="";
        Must(!DrawingFix.Eligible(f),"missing identifier");
    }
    static void CheckReports()
    {
        Report before=Example(true);
        Finding target=before.Issues[0];
        Must(DrawingFix.Safe(before,Example(false),target),"one target removed");
        Must(DrawingFix.Safe(before,Example(true),null),"unchanged paper after hiding tangents");
        Must(!DrawingFix.Safe(before,Example(true),target),"no improvement");
        var edits=new Action<Report>[] {
            r=>r.Views--,r=>r.VisibleDimensions--,r=>r.Dimensions++,r=>r.Tables++,r=>r.Balloons++,
            r=>r.SlotNotes++,r=>r.GaugeCount++,r=>r.ReferenceCount++,r=>r.DiameterCount++,r=>r.AngleCount++,
            r=>r.Configuration="展开",r=>r.Reference="other",r=>r.Snapshot.Remove("first"),
            r=>r.Snapshot["first"].Type=3,r=>r.Snapshot["other"].Value+=.000001,
            r=>r.Snapshot["first"].Visible=false,r=>r.Snapshot["other"].Reference=false,
            r=>r.Snapshot["first"].Prefix="t=",r=>r.Snapshot["other"].Link="1,3",
            r=>r.Snapshot["first"].Suffix=" mm",r=>r.Issues[0].Message="新增错误。",
            r=>r.Issues.Add(Entry("与 RD2 文字可能重叠。"))
        };
        foreach (var edit in edits)
        {
            var changed=Example(false);
            edit(changed);
            Must(!DrawingFix.Safe(before,changed,target),"reject collateral change");
        }
    }
    static void Placement()
    {
        P zero=new P();
        Box ink=new Box(-.004,-.002,.004,.002);
        foreach(P axis in new[]{new P(1,0),new P(0,1),new P(-1,0),new P(0,-1),new P(.6,.8)})
        {
            var choices=DrawingFix.Moves(axis*.040,zero,axis*.080,ink).ToList();
            Must(choices.Count>=4,"long linear arrows");
            foreach(P p in choices)
            {
                Must(Math.Abs(p.Dot(new P(-axis.Y,axis.X)))<1e-12,"stay on original line");
                Must(Math.Abs(p.Dot(axis))<.040,"do not cross extension");
                Box moved=DrawingFix.Shift(ink,p);
                Must(Math.Abs(moved.W-ink.W)<1e-12 && Math.Abs(moved.H-ink.H)<1e-12,"translation only");
            }
            Must(!DrawingFix.Moves(axis*.001,zero,axis*.002,ink).Any(),"do not squeeze a short callout");
            Must(DrawingFix.Moves(axis*-.01,zero,axis*.004,ink).All(p=>p.Dot(axis)<.01),"keep text before");
            Must(DrawingFix.Moves(axis*.014,zero,axis*.004,ink).All(p=>p.Dot(axis)>-.01),"keep text after");
        }
        Must(!DrawingFix.Moves(zero,zero,zero,ink).Any(),"coincident arrowheads");
        double[] a={.2,.05,0,1,0,0,.003,.001,1,0,0,1};
        Must(DrawingFix.SameArrow(a,(double[])a.Clone()),"fixed arrows");
        for(int i=0;i<a.Length;i++)
        {
            var b=(double[])a.Clone(); b[i]+=.00001;
            Must(!DrawingFix.SameArrow(a,b),"arrow geometry and style cannot change");
        }
        Must(!DrawingFix.SameArrow(a,new double[3]),"incomplete direction");
        a[0]=Double.NaN;
        Must(!DrawingFix.SameArrow(a,a),"non-finite arrow");
    }

    public static int Main()
    {
        Eligibility(); CheckReports(); Placement();
        Console.WriteLine("Drawing fixes: {0} assertions passed.",count);
        return 0;
    }
}
