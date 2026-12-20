using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Threading.Tasks;
using System.Text.RegularExpressions;
using System.Windows.Forms;
using SolidWorks.Interop.sldworks;
using Application=System.Windows.Forms.Application;
using Path=System.IO.Path;
namespace SwDesk
{
    internal sealed class ReviewGroup
    {
        internal const string Header="批量审图摘要";
        internal const string Instruction="逐条审查下方编号图页。本机已从工程图和模型测得计数、关联覆盖及图面冲突类别，未提供原图、原始尺寸或技术要求。依据每页附带的制图资料，核对缺失加工约束、遮挡、尺寸组织、边界、孔槽与折弯约定。不得假装看过图面或编造尺寸、条文、出处。每个编号只返回一项中文建议，使用 review 数组，每个字符串严格写成 编号|动作|依据和建议。编号必须是输入的 P 加数字。可返回 NONE 或按 HLMWDB 顺序组合。H 隐藏相切边，L 移开冲突文字，M 按模型补折弯及优先主视图，W 恢复被覆盖真值，D 删除同实体重复尺寸，B 清除空材料和模板占位。严格限定在对应页的可用动作内，若未见证据用 NONE。建议中引用输入中的依据代号并具体写明优先检查项，最多一百二十字。不要指定坐标、修改尺寸值、给出代码、网址或放行生产。";
        internal sealed class Item{
            internal BatchReviewResult File;internal PageReport Page;internal string Id,Text;
        }
        internal readonly List<Item> Items=new List<Item>();
        internal string Text {get{return Header+"\n"+String.Join("\n",Items.Select(t=>t.Text));}}
        internal static string Code(LayoutAction a){
            return a==0?"NONE":new string("HLMWDB".Where((ch,i)=>((int)a&(1<<i))!=0).ToArray());
        }
        internal static LayoutAction Parse(string s){
            if(s=="NONE")return LayoutAction.None;
            int flags=0;
            foreach(char c in s){int ix="HLMWDB".IndexOf(c);if(ix<0)throw new InvalidDataException("未知审图动作。");flags|=1<<ix;}
            if(s!=Code((LayoutAction)flags))throw new InvalidDataException("在线动作不在约定范围内。");
            return (LayoutAction)flags;
        }
        internal static List<ReviewGroup> Groups(IEnumerable<BatchReviewResult> files){
            var list=new List<ReviewGroup>();int n=0;ReviewGroup group=null;
            foreach(var file in files.Where(f=>f.Checked))foreach(var page in file.Pages){
                string id="P"+(++n);
                string line=id+" "+page.Brief+" 可用动作 "+Code(page.Allowed)+"\n依据 "+page.Facts;
                if(line.Length>2400)throw new InvalidDataException("单页检查项过多，请改用本机报告。");
                if(group==null||group.Items.Count>=4||group.Text.Length+line.Length+1>2480){
                    group=new ReviewGroup();list.Add(group);
                }
                group.Items.Add(new Item{File=file,Page=page,Id=id,Text=line});
            }
            return list;
        }
        internal void Accept(string[] lines,string service){
            if(lines==null||lines.Length!=Items.Count)throw new InvalidDataException("在线返回的图页数量不一致，保留本机结果。");
            var approved=new Dictionary<Item,Tuple<LayoutAction,string>>();
            foreach(var line in lines){
                string[] parts=(line??"").Split('|');
                if(parts.Length!=3||String.IsNullOrWhiteSpace(parts[2])||parts[2].Length>165||
                    Regex.IsMatch(parts[2],@"[\p{Cc}<>]|://|已审签|允许生产|可直接投产"))throw new InvalidDataException("在线建议格式不符。");
                var item=Items.SingleOrDefault(t=>t.Id==parts[0].Trim());
                if(item==null||approved.ContainsKey(item))throw new InvalidDataException("图页编号缺少、重复或错配。");
                var op=Parse(parts[1].Trim());
                if((op&item.Page.Allowed)!=op)throw new InvalidDataException("在线建议超出了本机已核实的操作范围。");
                approved.Add(item,Tuple.Create(op,parts[2].Trim()));
            }
            foreach(var pair in approved){
                var item=pair.Key;var file=item.File;
                item.Page.Approved=pair.Value.Item1;
                item.Page.Answered=true;
                file.Suggested|=pair.Value.Item1;
                file.Received=file.Pages.All(p=>p.Answered);
                file.EvidenceText+=service+" · "+item.Page.Name+" · "+ReviewFiles.ActionText(pair.Value.Item1)+"\r\n"+pair.Value.Item2+"\r\n";
            }
        }
    }
    public sealed partial class Workbench
    {
#if !OFFLINE_EDITION
        async Task AssistMany(BatchReviewResult[] records,bool codex,bool fix,Action<string> status){
            RuleAssistant.RequireOnline();
            var groups=ReviewGroup.Groups(records);
            if(groups.Count==0)return;
            string key=null;
            string service=codex?"Codex":"API";
            foreach(var g in groups)RuleAssistant.ValidateText(g.Text);
            if(codex){status("检查本机 Codex…");await Task.Run(()=>CodexBridge.Describe());}
            else{
                if(String.IsNullOrEmpty(sessionKey)&&String.IsNullOrWhiteSpace(RuleAssistant.EnvironmentKey))ApiSettings();
                if(String.IsNullOrEmpty(sessionKey)&&String.IsNullOrWhiteSpace(RuleAssistant.EnvironmentKey))
                    throw new InvalidOperationException("未提供 API 密钥，已保留本机检查。");
                key=RuleAssistant.ValidKey(sessionKey??RuleAssistant.EnvironmentKey);
            }
            // The explicit online mode applies only to this workbench session.
            // Non-drawing text still uses the separate send preview.
            if(closed)return;
            for(int i=0;i<groups.Count;i++){
                if(closed)break;
                var g=groups[i];
                foreach(var row in g.Items)Sw.Require(ReviewFiles.Current(row.File),"工程图或引用模型已更新，终止后续请求。");
                status(service+" 辅助审图 "+(i+1)+" / "+groups.Count);
                string usage="";
                var answer=await Task.Run(()=>RuleAssistant.Ask(g.Text,true,codex,key,out usage));
                if(closed)return;
                foreach(var row in g.Items)Sw.Require(ReviewFiles.Current(row.File),"等待期间图纸或模型有改变，本组建议未应用。");
                g.Accept(answer,service);
                if(!String.IsNullOrWhiteSpace(usage))Log(usage);
            }
        }
#endif
        async Task<BatchReviewResult[]> RunReviews(string[] paths,int channel,bool repair,Action<string> status){
            Sw.Require(!busy&&!closed,"请等待当前出图任务结束。");
            Sw.Require(channel>=0&&channel<=2,"审图方式无效。");
            var files=paths.Where(s=>!String.IsNullOrWhiteSpace(s)).Select(Path.GetFullPath).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            Sw.Require(files.Length>0,"请勾选图纸。");
            var app=Attach();string checks=prefs.ManualChecks;
            var records=new List<BatchReviewResult>();
            busy=true;
            try{
                for(int i=0;i<files.Length&&!closed;i++){
                    status("读取图纸 "+(i+1)+" / "+files.Length+"   "+Path.GetFileName(files[i]));
                    await Task.Yield();
                    if(closed)break;
                    var b=ReviewFiles.Read(app,files[i],checks);
                    b.Index=i+1;b.Store();records.Add(b);
                }
                var all=records.ToArray();
                if(channel!=0&&!closed){
                    try{
#if !OFFLINE_EDITION
                        await AssistMany(all,channel==2,repair,status);
#else
                        throw new InvalidOperationException("本机已锁定为离线模式。");
#endif
                    }catch(Exception e){
                        foreach(var b in all.Where(x=>x.Checked&&!x.Received))b.Note("在线复核未完成。"+e.Message);
                    }
                    foreach(var b in all.Where(x=>x.Checked)){
                        if(b.EvidenceText.Length>0)b.Details="【辅助意见 · 仍需人工审签】\r\n"+b.EvidenceText+"\r\n"+b.Details;
                        b.Status=(b.Received?"AI 已返回 · ":"仅本机 · ")+b.Status;b.Store();
                    }
                }
                if(repair){
                    foreach(var b in all.Where(s=>s.Checked)){
                        if(closed)break;
                        if(b.Allowed==0)continue;
                        status("修正并重新验证 "+b.Index+" / "+files.Length);
                        await Task.Yield();
                        if(closed)break;
                        try{ReviewFiles.Revise(app,b,checks,channel==0||!b.Received?b.Allowed:b.Suggested|(b.Allowed&(LayoutAction.Bend|LayoutAction.Wrong|LayoutAction.Duplicate|LayoutAction.Blank)));}
                        catch(Exception e){b.FailedCopy=true;b.Problem=e.Message;b.Note("未完成修订，请以原图为准。"+e.Message);b.Status="修订待复核";}
                        b.Store();
                    }
                }
                return all;
            }finally{busy=false;modelKey="?";}
        }
    }
}