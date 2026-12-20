#if !OFFLINE_EDITION
using System;
using System.Drawing;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using SolidWorks.Interop.sldworks;
using Control=System.Windows.Forms.Control;
using MessageBox=System.Windows.Forms.MessageBox;

namespace SwDesk
{
    public sealed partial class Workbench
    {
        // The secret lives only in this instance. It never enters the saved preferences or the log.
        string sessionKey;
        string ApiSource(){
            return !string.IsNullOrEmpty(sessionKey)?"本次会话密钥":
                string.IsNullOrWhiteSpace(RuleAssistant.EnvironmentKey)?"尚未设置密钥":"环境变量 OPENAI_API_KEY";
        }
        Form KeyDialog(){
            var dialog=Dialog("API 设置  ·  当前工作台",500,400);
            var title=Ink.Label("OpenAI Responses API",13,true);
            var desc=Ink.Label("当前来源   "+ApiSource()+"\r\n"+
                "使用已领取赠额并绑定的组织下的项目密钥。赠额用完后可能继续扣付费余额。工作台无法查询或区分赠额和付费余额。",9.4f);
            var input=Ink.Input();
            input.Name="ProjectKey";input.MaxLength=1024;input.UseSystemPasswordChar=true;
            var help=Ink.Label("仅在本次工作台运行期间使用。关闭后清除。未设置会话密钥时将读取环境变量。设置密钥不会发起请求。\r\n\r\n不要把密钥写入聊天、图纸或公司规则。",9,false,Ink.Dim);
            var no=Ink.Button("取消",()=>{dialog.DialogResult=DialogResult.Cancel;});
            var clear=Ink.Button("清除会话密钥",()=>{sessionKey=null;dialog.DialogResult=DialogResult.No;});
            clear.Enabled=!string.IsNullOrEmpty(sessionKey);
            var yes=Ink.Button("本次使用",()=>{
                try{
                    sessionKey=RuleAssistant.ValidKey(input.Text);
                    dialog.DialogResult=DialogResult.OK;
                }catch(InvalidOperationException ex){MessageBox.Show(dialog,ex.Message,"请检查项目密钥",MessageBoxButtons.OK,MessageBoxIcon.Warning);}
            },true);
            var panel=new Panel{AutoScroll=true};
            panel.Controls.AddRange(new Control[]{title,desc,input,help});
            dialog.Controls.AddRange(new Control[]{panel,no,clear,yes});
            dialog.CancelButton=no;
            Action arrange=()=>{
                int w=dialog.ClientSize.Width,h=dialog.ClientSize.Height;
                panel.SetBounds(0,0,w,h-U(64));int area=w-U(58);
                title.SetBounds(U(20),U(10),area,U(36));
                desc.SetBounds(U(20),U(46),area,U(102));
                input.SetBounds(U(20),U(160),area,U(30));
                help.SetBounds(U(20),U(192),area,U(121));
                no.SetBounds(U(17),h-U(53),U(70),U(36));
                clear.SetBounds(U(96),h-U(53),U(119),U(36));
                yes.SetBounds(w-U(128),h-U(53),U(109),U(36));
            };
            dialog.FormClosing+=delegate{input.Clear();};
            dialog.Resize+=delegate{arrange();};arrange();return dialog;
        }
        void ApiSettings(){
            RuleAssistant.RequireOnline();
            using(var d=KeyDialog()){
                var result=d.ShowDialog(this);
                if(result==DialogResult.OK||result==DialogResult.No)SetStatus("API  ·  "+ApiSource());
            }
        }
        void OnlineState(bool on,string message){
            busy=on;if(closed)return;
            host.Enabled=nav.Enabled=!on;
            if(!string.IsNullOrEmpty(message))SetStatus(message);
        }
        async void ProbeCodex(){
            if(busy||closed)return;
            try{
                RuleAssistant.RequireOnline();
                OnlineState(true,"正在检测本机 Codex 登录方式…");
                string result=await Task.Run(()=>CodexBridge.Describe());
                if(!closed){
                    SetStatus(result);
                    MessageBox.Show(this,result+"\r\n\r\n仅检查本机程序及登录方式。未提交模型任务。","Codex 检测",MessageBoxButtons.OK,MessageBoxIcon.Information);
                }
            }catch(Exception ex){if(!closed)Error(ex);}
            finally{OnlineState(false,null);}
        }
        Form SendDialog(string text,bool review,bool codex,string channel){
            return BatchSendDialog(text,review,codex,channel,false,false);
        }
        Form BatchSendDialog(string text,bool review,bool codex,string channel,bool batch,bool repair){
            var d=Dialog("确认本次发送  ·  "+(codex?"Codex":"OpenAI API"),551,588);
            var title=Ink.Label(batch?"批量审图  /  匿名统计和内置依据":review?"复核建议  /  匿名统计和依据":"整理规则  /  仅提供下方文字",12,true);
            var desc=Ink.Label(channel+"\r\n"+(codex?
                "使用本机 Codex 的 ChatGPT 登录和用量。仅在允许使用 Codex 的电脑上继续。":
                "将调用 Responses API。请先核对赠额和绑定组织。赠额用完可继续扣费，本程序无法限制仅用赠额。"),9.2f,false,Ink.Text);
            var preview=Ink.Input(true);preview.ReadOnly=true;preview.BackColor=Color.White;
            preview.Text=text;preview.Select(0,0);
            var detail=Ink.Label((batch&&repair?"不附图纸。仅在新副本处理已核实的切边与文字冲突，保留原图。":review?"不附图纸或模型。建议不会修改尺寸，也不能替代审签。":"请核对是否含公司机密。整理结果须经你预览确认才能保存。")+
                "\r\n内容将随固定任务说明提交云端。失败时不自动切换或重试。",9.2f,false,Ink.Orange);
            var cancel=Ink.Button("取消",()=>{d.DialogResult=DialogResult.Cancel;});
            var ok=Ink.Button("确认并发送一次",()=>{d.DialogResult=DialogResult.OK;},true);
            d.Controls.AddRange(new Control[]{title,desc,preview,detail,cancel,ok});
            d.CancelButton=cancel;d.ActiveControl=cancel;
            Action arrange=()=>{
                int w=d.ClientSize.Width-U(36),h=d.ClientSize.Height;
                title.SetBounds(U(18),U(10),w,U(32));desc.SetBounds(U(18),U(43),w,U(93));
                preview.SetBounds(U(18),U(144),w,Math.Max(U(40),h-U(286)));
                detail.SetBounds(U(18),h-U(139),w,U(78));
                cancel.SetBounds(U(18),h-U(55),U(110),U(38));
                ok.SetBounds(w-U(132),h-U(55),U(150),U(38));
            };
            d.MinimumSize=new Size(U(460),U(415));d.Resize+=delegate{arrange();};arrange();return d;
        }
        static string ReviewVersion(ModelDoc2 drawing){
            if(drawing==null||drawing.GetType()!=3)return "";
            var sheet=(Sheet)((DrawingDoc)drawing).GetCurrentSheet();
            var views=Sw.Views(drawing);
            return VersionKey(drawing)+"|"+sheet.GetName()+"|"+
                string.Join("|",views.Select(v=>v.Name+"|"+Sw.ModelConfig(v)+"|"+VersionKey(v.ReferencedDocument)));
        }
        bool Fresh(Report local,string stamp){
            var current=Current();
            return ReviewDigest.IsFresh(stamp,object.ReferenceEquals(current,local.Drawing),ReviewVersion(current));
        }
        Report LocalCheck(){
            var model=Current();Sw.Require(model.GetType()==3,"请打开要复核的工程图。");
            var prior=last!=null&&last.Drawing==model&&lastVersion==VersionKey(model)?last:null;
            Review();
            if(prior!=null){
                foreach(var issue in prior.Issues.Where(i=>!i.Advisory&&!i.Message.StartsWith("公司复核",StringComparison.Ordinal)))
                    last.Flag(issue.Message,issue.ViewName,issue.AnnotationName);
                Finish(last);
            }
            return last;
        }
        async void Online(bool review,bool codex){
            if(busy||closed)return;
            try{
                RuleAssistant.RequireOnline();
                OnlineState(true,review?"正在执行本机复查…":"正在核对输入规则…");
                var local=review?LocalCheck():null;
                var before=review?null:ReadDraft();
                string text=review?ReviewDigest.Make(local)+"\n内置依据 "+ReviewEvidence.Facts(local):language.Text.Trim();
                RuleAssistant.ValidateText(text);
                string key=null,channel;
                string stamp=review?ReviewVersion(local.Drawing):"";
                if(codex){
                    SetStatus("正在检测本机 Codex…");
                    channel=(await Task.Run(()=>CodexBridge.Describe())).Split('\r','\n')[0]+"    ·    ChatGPT 登录";
                    if(closed)return;
                }else{
                    RuleAssistant.Payload(text,review);
                    if(string.IsNullOrEmpty(sessionKey)&&string.IsNullOrWhiteSpace(RuleAssistant.EnvironmentKey))ApiSettings();
                    if(string.IsNullOrEmpty(sessionKey)&&string.IsNullOrWhiteSpace(RuleAssistant.EnvironmentKey)){
                        SetStatus("未设置密钥，未发送。",true);return;
                    }
                    key=RuleAssistant.ValidKey(sessionKey??RuleAssistant.EnvironmentKey);
                    channel="模型 "+RuleAssistant.Model+"    ·    "+ApiSource();
                }
                using(var d=SendDialog(text,review,codex,channel)){
                    if(d.ShowDialog(this)!=DialogResult.OK){SetStatus("已取消，未提交在线请求。");return;}
                }
                if(review&&!Fresh(local,stamp))
                    throw new InvalidOperationException("当前图纸或引用模型已经变化，未发送。请重新复查。");
                SetStatus(codex?"等待 Codex 建议…":"等待 API 建议…");
                string usage="";
                var suggestions=await Task.Run(()=>RuleAssistant.Ask(text,review,codex,key,out usage));
                if(closed)return;
                if(!string.IsNullOrEmpty(usage))Log(usage);
                if(review){
                    if(!Fresh(local,stamp))
                        throw new InvalidOperationException("等待期间图纸或引用模型已改变，本次建议已丢弃。请重新复查。");
                    ReviewDigest.Append(local,codex,suggestions);
                    Finish(local);
                }else{
                    if(suggestions.Length==0){SetStatus("没有可用的新规则，保留原设置。");return;}
                    var candidate=RuleBook.FromAssistant(suggestions,before);
                    Accept(candidate,"在线整理建议","请核对原文和建议，尤其是未识别的条款。\r\n"+text+
                        "\r\n\r\n整理结果\r\n"+string.Join("\r\n",suggestions));
                }
            }catch(Exception ex){if(!closed)Error(ex);}
            finally{OnlineState(false,null);}
        }
    }
}
#endif