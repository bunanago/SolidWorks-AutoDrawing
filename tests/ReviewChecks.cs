using System;
using System.Linq;
using System.IO;
using SwDesk;
static class ReviewChecks{
    static int n;
    static void Ok(bool v,string what){n++;if(!v)throw new Exception(what);}
    static void Reject(Action a){bool bad=false;try{a();}catch(InvalidDataException){bad=true;}Ok(bad,"invalid response");}
    static BatchReviewResult One(int n,LayoutAction allowed){
        var b=new BatchReviewResult{Index=n,Ready=true,Path=@"D:\client\secret.SLDDRW"};
        b.Pages.Add(new PageReport{Name="secret",Kind="钣金",Brief="钣金 视图4",Facts=new String('板',455),Allowed=allowed});
        return b;
    }
    public static void Main(){
        string a=ReviewFiles.LocalDimensionId("D1@草图3@A.SLDDRW","A.SLDDRW");
        Ok(a==ReviewFiles.LocalDimensionId("D1@草图3@A_复核副本.SLDDRW","A_复核副本.SLDDRW"),"copy name only");
        Ok(a!=ReviewFiles.LocalDimensionId("D1@草图4@A.SLDDRW","A.SLDDRW"),"wrong sketch");
        Ok(a!=ReviewFiles.LocalDimensionId("D1@草图3@B.SLDDRW","A.SLDDRW"),"different reference");
        string source=@"D:\A\Bracket.SLDPRT";
        Ok(Engine.SameSource(source.ToLower(),"A",1,source,"A",false),"same");
        Ok(!Engine.SameSource(@"D:\B\Bracket.SLDPRT","A",1,source,"A",false),"wrong folder");
        Ok(!Engine.SameSource(source,"B",1,source,"A",false),"wrong config");
        Ok(!Engine.SameSource(source,"A",2,source,"A",false),"wrong type");
        Ok(!Engine.SameSource(source,"",1,source,"",false),"blank config");
        Ok(Engine.SameSource("abc","A",2,"abc","A",true),"assembly");
        var array=Enumerable.Range(1,27).Select(i=>One(i,LayoutAction.Place)).ToArray();
        var groups=ReviewGroup.Groups(array);
        Ok(groups.Count==7,"chunks");
        foreach(var g in groups){
            Ok(g.Text.Length<=2480&&!g.Text.Contains("secret"),"privacy");
            Ok(g.Items.Count<=4&&g.Text.StartsWith(ReviewGroup.Header),"batch");
            RuleAssistant.ValidateText(g.Text);
            Ok(RuleAssistant.Payload(g.Text,true).Contains("逐条审查"),"schema");
            bool rev;
            Ok(CodexBridge.Approved(RuleAssistant.CodexPrompt(g.Text,true),new System.Web.Script.Serialization.JavaScriptSerializer().Serialize(RuleAssistant.Schema(true)),out rev)&&rev,"CLI");
        }
        var first=groups[0];string[] good=first.Items.Select(x=>x.Id+"|L|按图面规则复核尺寸界线").ToArray();
        Reject(()=>first.Accept(good.Take(3).ToArray(),"API"));
        Reject(()=>first.Accept(good.Select(s=>s.Replace("|L|","|H|")).ToArray(),"API"));
        Reject(()=>first.Accept(good.Select(s=>s.Replace("|L|","|DELETE|")).ToArray(),"API"));
        Reject(()=>first.Accept(good.Select(s=>s.Replace("P4|","P1|")).ToArray(),"API"));
        Reject(()=>first.Accept(good.Select(s=>s.Replace("P4|","P9|")).ToArray(),"API"));
        Reject(()=>first.Accept(good.Select(s=>s.Replace("P4|","P4|bad|")).ToArray(),"API"));
        Ok(!array.Any(x=>x.Received||x.Suggested!=LayoutAction.None),"atomic");
        first.Accept(good.Reverse().ToArray(),"API");
        Ok(array.Take(4).All(r=>r.Received&&r.Suggested==LayoutAction.Place),"approved");
        Ok(!array.Skip(4).Any(r=>r.Received),"other chunks");
        var both=One(1,LayoutAction.Place);both.Pages.Add(One(2,LayoutAction.Place).Pages[0]);
        var pair=ReviewGroup.Groups(new[]{both}).Single();
        pair.Accept(new[]{"P2|L|移字","P1|NONE|复核"},"Codex");
        Ok(both.Received&&both.Pages[0].Approved==LayoutAction.None&&both.Pages[1].Approved==LayoutAction.Place,"per page");
        var r1=new Report{Reference=source,FilePath="secret",Configuration="secret"};
        r1.Warn("公司复核 · secret 显示切边");r1.Warn("secret 超出边界");
        Ok(ReviewFiles.Eligible(r1)==LayoutAction.None,"no manual");
        r1.Flag("secret 的文字可能被穿过。","view","RD22");
        Ok(ReviewFiles.Eligible(r1)==LayoutAction.Place,"visible candidate");
        r1.Warn("工程图中仍有显示切边的视图。");
        Ok(ReviewFiles.Eligible(r1)==(LayoutAction.Place|LayoutAction.Hide),"tangents");
        Ok(!ReviewFiles.Brief(r1).Contains("secret"),"private");
        var mock=new[]{new P(.01,.015),new P(.02,.055),new P(.03,.012),new P(.04,.037),new P(.05,.01),new P(.06,.09),new P(.07,.03),new P(.08,.08)};
        var flags=Leaders.Balanced(mock,true,false,false);
        Ok(flags.Count(x=>x)==4&&flags[1]&&flags[5]&&!flags[4],"balanced placement");
        Ok(Leaders.Balanced(mock,true,true,true).All(x=>x),"keep pitch row");
        foreach(var mm in new[]{2d,5d,10d,20d,100d})Ok(Contours.RadiusReach(mm*.001)>=.015&&Contours.RadiusReach(mm*.001)<=.029,"radius reach");
        var token=PaperClearance.Printed("文字",new[]{.010,.02},Math.PI/2,.003);
        var ink=PaperClearance.Ink(token);
        Ok(ink.R<=.010&&ink.B>.020&&ink.H>ink.W,"rotated label");
        Ok(new Settings().OutputFolder=="","native output");
        Console.WriteLine("Review checks passed: "+n);
    }
}