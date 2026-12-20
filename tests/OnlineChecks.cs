using System;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Web.Script.Serialization;
using SwDesk;

// All responses are in-memory samples. No service, file, account, or real key required.
internal static class OnlineChecks
{
    static int n;
    static void Assert(bool condition,string message){if(!condition)throw new Exception(message);n++;}
    static void Reject(Action action,string message){
        try{action();}catch(Exception){n++;return;}
        throw new Exception("Expected rejection: "+message);
    }
    static readonly JavaScriptSerializer Json=new JavaScriptSerializer();
    static string Sample(string status,string output,string contentType="output_text"){
        return Json.Serialize(new {status=status,usage=new {total_tokens=384},output=new object[]{
            new {type="reasoning"},new {type="message",content=new[]{new {type=contentType,text=output}}}}});
    }
    static void Main(){
        Environment.SetEnvironmentVariable("SWDESK_OFFLINE","1");
        Environment.SetEnvironmentVariable("SWDESK_OPENAI_MODEL",null);
        Environment.SetEnvironmentVariable("OPENAI_API_KEY",null);
        string dummy="sk-proj-"+new string('x',27);
        string usage;
        Assert(RuleAssistant.OfflineOnly,"Locked");
        foreach(bool review in new[]{false,true})foreach(bool codex in new[]{false,true})
            Reject(()=>RuleAssistant.Ask("图幅 A3",review,codex,dummy,out usage),"Locked route");
        Reject(()=>RuleAssistant.ValidKey("sk-admin-"+new string('X',55)),"Admin key");
        Reject(()=>RuleAssistant.ValidKey("ABC123"),"Short key");
        Reject(()=>RuleAssistant.ValidKey(dummy+"\nmore"),"Newline");
        Assert(RuleAssistant.ValidKey("  "+dummy+" ")==dummy,"Trim project key");
        foreach(var text in new[]{""," ",@"D:\test",@"/foo/part.sldprt","P1.SLDASM","personal.slddrw","HTTPs://private","foo.sldbomtbt",
            @"\\network\company",dummy,"Bearer content","a\u202Etxt","text\u0003value",new string('x',2501)}){
            Reject(()=>RuleAssistant.Payload(text),"API input blocked "+text.Length);
            Reject(()=>RuleAssistant.CodexPrompt(text,false),"CLI input blocked "+text.Length);
        }
        Assert(ReviewDigest.Topic("D1@草图3@S17.SLDDRW文字可能被轮廓穿过。")=="图面与间距","Paper defects have a fixed anonymous label");
        var company="秘密名称X-137";
        var report=new Report{
            Configuration=company,Reference=@"F:\secret\工程\ST001.SLDPRT",FilePath="物料A6500.SLDDRW",Views=4,VisibleDimensions=8,
            Tables=0,Balloons=0,Holes=3,Slots=2,SlotNotes=1,VerifiedOpenings=4,VerifiedEnvelope=2,ExpectedEnvelope=3,
            Info=new PartInfo{Number="KR9-125",Material="company-material-CR76",Name=company,Length=123.455,Thickness=3.457,Area=0.312345,Kg=1.234567},
        };
        report.Say("绝密日志ST110");report.Flag("悬空 "+company,"myview92","D1@X899");
        report.Warn("公司复核 · "+company+" 额外槽位 64.156");
        report.Warn("折弯 "+dummy);
        report.CountBends(3,1,6,7);
        var written=ReviewDigest.Make(report);
        Assert(written.Contains("非直角折弯数  1")&&written.Contains("可判定项数  7"),"Bend measurements");
        Assert(ReviewDigest.LocalSummary(report).Contains("外形及板厚 2/3")&&ReviewDigest.LocalSummary(report).Contains("折弯外边及内角 6/7"),"Local coverage");
        Assert(written.Contains("钣金成形图")&&written.Contains("4    识别的孔槽合计  5")&&written.Contains("已核实外形及板厚项数  2"),"Digest structure");
        Assert(written.Contains("企业人工复核")&&written.Contains("悬空、隐藏或替换")&&written.Contains("成形边与角度"),"Local categories");
        foreach(var value in new[]{company,"secret","ST001","A6500","KR9-125","company-material","123.455","3.457","312345","1.234567","ST110","myview","X899","64.156",dummy}){
            Assert(!written.Contains(value),"Digest leaked");
            Assert(!RuleAssistant.Payload(written,true).Contains(value),"API leaked");
            Assert(!RuleAssistant.CodexPrompt(written,true).Contains(value),"CLI leaked");
        }
        var api=Json.DeserializeObject(RuleAssistant.Payload(written,true)) as System.Collections.Generic.Dictionary<string,object>;
        Assert((string)api["input"]==written&&!(bool)api["store"]&&((object[])api["tools"]).Length==0,"API data and tool isolation");
        Assert((int)api["max_output_tokens"]==1400,"Cap");
        Assert(!api.ContainsKey("previous_response_id")&&!api.ContainsKey("conversation"),"Stateless");
        Environment.SetEnvironmentVariable("SWDESK_OPENAI_MODEL","custom-codex");
        Reject(()=>RuleAssistant.Payload(written,true),"Do not send API keys to Codex");
        Environment.SetEnvironmentVariable("SWDESK_OPENAI_MODEL",null);
        string ok=Json.Serialize(new {review=new[]{"请核对槽宽、中心定位和引线数量。"}});
        string[] feedback=RuleAssistant.ApiResult(Sample("completed",ok),true,out usage);
        Assert(usage.Contains("384")&&feedback.Length==1,"Token usage + suggestion");
        var hostProtocol=ServicePointManager.SecurityProtocol;
        var hostCallback=ServicePointManager.ServerCertificateValidationCallback;
        var demo=Encoding.UTF8.GetBytes(RuleAssistant.Payload("图幅 A3",false));
        using(var handler=RuleAssistant.Transport())
        using(var req=RuleAssistant.Request(demo)){
            Assert(!handler.AllowAutoRedirect&&!handler.UseCookies&&!handler.UseDefaultCredentials,"No redirects, cookies or user credentials");
            Assert(!handler.ServerCertificateCustomValidationCallback(req,null,null,System.Net.Security.SslPolicyErrors.RemoteCertificateNameMismatch),"Reject incorrect host certificate");
            Assert(req.Method==HttpMethod.Post&&req.RequestUri.AbsoluteUri=="https://api.openai.com/v1/responses","Responses only");
            Assert(req.Headers.ConnectionClose==true&&req.Headers.Authorization==null,"No credentials in preview");
            Assert(req.Content.Headers.ContentLength==demo.Length&&req.Content.Headers.ContentType.CharSet=="utf-8","UTF8 and content length");
            Assert(req.Content.ReadAsByteArrayAsync().GetAwaiter().GetResult().SequenceEqual(demo),"No data added to request");
        }
        Assert(ServicePointManager.SecurityProtocol==hostProtocol&&ServicePointManager.ServerCertificateValidationCallback==hostCallback,"Host policy unchanged");
        using(var result=new HttpResponseMessage(HttpStatusCode.OK){Content=new StringContent(Sample("completed",ok),Encoding.UTF8,"application/json")}){
            Assert(RuleAssistant.HttpResult(result,true,out usage).SequenceEqual(feedback)&&usage.Contains("384"),"UTF8 response with usage");
        }
        foreach(int code in new[]{302,401,403,408,429,500,504}){
            using(var failure=new HttpResponseMessage((HttpStatusCode)code){Content=new StringContent(Json.Serialize(new {error=new{code=code==429?"insufficient_quota":"bad",message=dummy}}))}){
                try{RuleAssistant.HttpResult(failure,true,out usage);throw new Exception("HTTP error accepted");}
                catch(InvalidOperationException ex){
                    Assert(ex.Message.Contains(code.ToString())&&!ex.Message.Contains(dummy)&&ex.Message.Contains("未自动重试"),"HTTP error "+code);
                    if(code==429)Assert(ex.Message.Contains("余额不足"),"credit exhaustion");
                }
            }
        }
        Assert(RuleAssistant.ParseResult(ok,true).SequenceEqual(feedback),"Codex and API use common parser");
        ReviewDigest.Append(report,false,feedback);
        ReviewDigest.Append(report,true,feedback);
        Assert(report.Issues.Count==5&&report.Issues[0].ViewName=="myview92"&&report.Issues[3].Message.StartsWith("API")&&report.Issues[4].Message.StartsWith("Codex"),"advice append only");
        Assert(ReviewDigest.Make(report)==written,"No automatic online feedback");
        report.IsAssembly=true;report.CountRows(5,4);
        var assembly=ReviewDigest.Make(report);
        Assert(assembly.Contains("装配体总图")&&!assembly.Contains("实体圆通孔数")&&!assembly.Contains("非直角折弯数"),"Assembly scope");
        Assert(assembly.Contains("有对应序号的明细行数  4")&&ReviewDigest.LocalSummary(report).Contains("明细行对应序号 4/5"),"Native table coverage");
        Assert(ReviewDigest.IsFresh("v1",true,"v1"),"unchanged");
        Assert(!ReviewDigest.IsFresh("v1",false,"v1")&&!ReviewDigest.IsFresh("v1",true,"v2")&&!ReviewDigest.IsFresh("",true,""),"changed or replaced");
        Reject(()=>RuleAssistant.ApiResult(Sample("incomplete",ok),true,out usage),"Incomplete");
        Reject(()=>RuleAssistant.ApiResult(Sample("completed",ok,"refusal"),true,out usage),"Refusal");
        foreach(var text in new[]{"可以投产","验收合格","已审签","允许生产","https://private","a\n设置","<cmd>",dummy,"foo.SLDDRW",new string('a',181)})
            Reject(()=>RuleAssistant.ParseResult(Json.Serialize(new {review=new[]{text}}),true),"Unsafe or long suggestion");
        foreach(string bad in new[]{"not-json","","{\"review\":0}","{\"review\":[0]}","{\"view\":[]}","{\"review\":[],\"rules\":[]}","{\"review\":[],\"__type\":\"anything\"}","{\"review\":[\"1\",\"2\",\"3\",\"4\",\"5\",\"6\",\"7\"]}"})
            Reject(()=>RuleAssistant.ParseResult(bad,true),"Malformed");
        Assert(RuleAssistant.ParseResult("{\"review\":[]}",true).Length==0,"No suggestion");
        string rules=Json.Serialize(new {rules=new[]{"图幅 A3。","隐藏轴测图","尺寸线间距 9.5","显示切边","关闭审签"},review=new[]{"焊后去毛刺，图幅 A1；孔表门槛 78。"}});
        var plain=RuleAssistant.ApiResult(Sample("completed",rules),false,out usage);
        var original=new Settings{ManualChecks="原有项目"};
        var next=RuleBook.FromAssistant(plain,original);
        Assert(next.DefaultSheet=="A3"&&!next.ShowIso&&next.DimGap==9.5&&next.HoleTableThreshold==20,"review cannot become an instruction");
        Assert(next.ManualChecks.Contains("原有项目")&&next.ManualChecks.Contains("显示切边")&&next.ManualChecks.Contains("焊后去毛刺，图幅 A1；孔表门槛 78。"),"preserve manual checklist");
        Assert(original.DefaultSheet=="自动"&&original.ShowIso,"No implicit application");
        Reject(()=>RuleAssistant.ParseResult("{\"rules\":[\"图幅 A2，图幅 A1\"],\"review\":[]}",false),"Multi-action line");
        Reject(()=>RuleBook.FromAssistant(new[]{"尺寸线间距 90"},original),"Range validation");
        foreach(var code in new[]{"credit_balance_exhausted","insufficient_quota","organization_usage_limit_exceeded","organization_spend_limit_exceeded","project_spend_limit_exceeded","api_key_spend_limit_exceeded","rate_limit_exceeded","unknown"}){
            var hint=RuleAssistant.ApiErrorHint("429",Json.Serialize(new {error=new{code=code,message=dummy}}));
            Assert(!hint.Contains(dummy),"No raw error re-exposure");
            Assert(hint.Contains(code=="rate_limit_exceeded"?"速率":code.Contains("limit")?"上限":code=="unknown"?"组织":"不足"),"Specific error "+code);
        }
        Assert(RuleAssistant.ApiErrorHint("401","bad").Contains("权限"),"unauthorized");
        Console.WriteLine("Online controls (offline simulated) OK "+n);
    }
}
