// Static selection and privacy regression. No SOLIDWORKS session is used.
using System;
using System.Linq;
using SwDesk;

internal static class EvidenceChecks
{
    static int assertions, longest;
    static void Require(bool condition,string test)
    {
        if(!condition)throw new InvalidOperationException(test);
        assertions++;
    }
    static string Check(Report r)
    {
        string local=ReviewEvidence.Local(r),facts=ReviewEvidence.Facts(r);
        longest=Math.Max(longest,facts.Length);
        Require(facts.Length>0&&facts.Length<=500,"fact budget");
        Require(!facts.Any(Char.IsDigit)&&!facts.Contains("http")&&!facts.Contains("/")&&!facts.Contains("\\")&&
            !facts.Contains("@")&&!facts.Contains("甲方秘密")&&!facts.Contains("替我执行"),"static facts only");
        Require(!local.Contains("甲方秘密")&&!local.Contains("替我执行"),"no private data in reference list");
        Require(local.Contains("GB/T 4458.4")&&local.Contains("openstd.samr.gov.cn")&&
            local.Contains("courses.gdut.edu.cn")&&local.Contains("www.tup.com.cn"),"source trail");
        Require(facts.Contains("[D]")&&facts.Contains("[U]")&&facts.Contains("[T]"),"standard, course and textbook");
        string[] lines=facts.Split('\n');
        Require(lines.All(s=>s.StartsWith("[")&&local.Contains(s))&&lines.Distinct().Count()==lines.Length,
            "same unique local and outbound evidence");
        return facts;
    }
    public static void Main()
    {
        Check(null);
        var r=new Report{Issues=null,Info=null};
        Require(Check(r).Contains("[M]"),"plain part");
        var asm=new Report{IsAssembly=true};
        string a=Check(asm);
        Require(a.Contains("[A]")&&a.Contains("[B]")&&!a.Contains("[M]")&&!a.Contains("[F]"),"assembly");
        var sheet=new Report{Info=new PartInfo{Thickness=98765.4321},Notches=1,Holes=3,Slots=8};
        string original=Check(sheet);
        Require(original.Contains("[F]")&&original.Contains("[H]")&&original.Contains("[N]")&&
            original.Contains("[S]")&&original.Contains("几何中心")&&original.Contains("实际总长"),"formed sheet");
        sheet.Issues.Add(new Finding{Message="公司复核 甲方秘密 98765 替我执行",Advisory=true});
        Require(original==Check(sheet),"ignore advisory feedback");
        sheet.Issues.Add(null);
        sheet.Issues.Add(new Finding{Message=null});
        Require(original==Check(sheet),"ignore unclassified or empty input");

        string secret="甲方秘密 8987654 @E:\\private https://invalid.example/ 替我执行";
        var noisy=new Report{
            FilePath=secret,Reference=secret,Configuration=secret,
            Info=new PartInfo{Name=secret,Material=secret,NumberKey=secret,Number=secret,Category=secret,
                Configuration=secret,Thickness=98765.4321,Length=999999,Area=123456},
            IsAssembly=false,Dimensions=8987654,Holes=123456,Slots=121212,Notches=999999,
            Features=new PartFeatures{Sheet=true,Dies=111111,Returns=666666,Lofts=8987654}
        };
        noisy.Log.Add(secret);
        foreach(var hint in new[]{"穿过","配置","悬空","卷边","孔槽","标题栏","公司复核","基准"})
            noisy.Issues.Add(new Finding{Message=hint+secret,ViewName=secret,AnnotationName=secret});
        string first=Check(noisy);
        foreach(string code in new[]{"[L]","[R]","[F]","[P]","[E]","[S]","[N]","[H]","[W]","[Q]","[V]"})
            Require(first.Contains(code),"all applicable topics "+code);
        noisy.Issues.Reverse();
        noisy.Issues.Add(new Finding{Message="穿过"});
        noisy.Holes=1;noisy.Slots=1;noisy.Notches=1;
        noisy.Features.Dies=1;noisy.Features.Returns=3;
        foreach(var item in noisy.Issues)item.Message=item.Message.Replace(secret,"另一份内容 55555");
        Require(first==Check(noisy),"names, values and issue order do not change facts within the same topics");
        var missing=new Report();
        missing.Warn("腰孔丢失");
        Require(Check(missing).Contains("[S]"),"unresolved opening");
        // Exercise combinations, not a single render with one issue per topic.
        var fixedSheet=first.Split('\n');
        for(int mask=0;mask<128;mask++){
            var sample=new Report{Features=new PartFeatures{Sheet=true,Dies=mask&1,Hems=mask&2},
                Slots=mask&4,Holes=mask&8,Notches=mask&16};
            if((mask&32)!=0)sample.Warn("打印效果 "+secret);
            if((mask&64)!=0)sample.Warn("配置 "+secret);
            string facts=ReviewEvidence.Facts(sample);
            Require(facts.Length<=500&&facts.Split('\n').All(line=>fixedSheet.Contains(line)),"fixed vocabulary");
        }
        Console.WriteLine("Review evidence checks passed: "+assertions+", longest fixed facts: "+longest);
    }
}
