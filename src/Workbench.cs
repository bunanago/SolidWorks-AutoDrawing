using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using SolidWorks.Interop.sldworks;
using Path=System.IO.Path;
using MessageBox=System.Windows.Forms.MessageBox;
using Application=System.Windows.Forms.Application;
using Control=System.Windows.Forms.Control;
using Label=System.Windows.Forms.Label;
using Button=System.Windows.Forms.Button;
using Timer=System.Windows.Forms.Timer;

namespace SwDesk
{
    public sealed partial class Workbench : UserControl
    {
        readonly float scale;
        readonly Header header;
        readonly Panel host,nav;
        readonly Button[] tabs=new Button[5];
        readonly Stack[] pages=new Stack[9];
        static readonly int[] NavigationOrder={0,1,3,4,2};
        readonly Timer watcher;
        readonly Label status;
        readonly ToolTip tips=new ToolTip{AutoPopDelay=15000};
        readonly Metrics info=new Metrics();
        readonly ComboBox paper=Ink.Combo(RuleBook.Papers),front=Ink.Combo(RuleBook.Fronts);
        readonly ComboBox templates=Ink.Combo("自动识别 GB 模板");
        readonly List<string> templateFiles=new List<string>();
        readonly Label destination=Ink.Label("与模型同目录",8.6f,false,Ink.Dim);
        readonly TextBox timeline=Ink.Input(true);
        readonly TextBox detailBox=Ink.Input(true);
        readonly Label checkTitle=Ink.Label("等待生成或复查",10.5f,true);
        readonly Label checkSummary=Ink.Label("读取当前 SW 工程图",8.7f,false,Ink.Dim);
        readonly Button run,refresh;
        readonly ListBox issues;
        readonly bool embedded;
        Report last;
        Settings prefs=new Settings();
        readonly Label saveHint=Ink.Label("保存到模型所在文件夹",8.6f,false,Ink.Dim),modeHint=Ink.Label("本机出图",8.6f,false,Ink.Dim);
        string modelKey="",lastVersion="";
        int activePage;
        bool busy,loading,closed;
        SldWorks sw;
        public bool Busy {get{return busy;}}
        int U(int n){return (int)Math.Round(n*scale);}
        internal Workbench(SldWorks app,bool inside) {
            scale=1;
            using(var g=CreateGraphics()){scale=Math.Max(1,g.DpiX/96f);}
            embedded=inside;
            sw=app;Font=Ink.Face(9);BackColor=Ink.Paper;
            AutoScaleMode=AutoScaleMode.None;
            SuspendLayout();
            header=new Header{Connected=app!=null,Offline=RuleAssistant.OfflineOnly,Year=app==null?0:Compatibility.Check(app)};
            if(app!=null)tips.SetToolTip(header,Compatibility.Summary(app));
            nav=new Panel{BackColor=Color.White};host=new Panel();
            status=Ink.Label("就绪",8.5f,false,Ink.Dim);status.BackColor=Color.White;status.Padding=new Padding(U(10),0,U(9),0);
            Controls.AddRange(new Control[]{header,nav,host,status});
            string[] labels={"出图","历史","设置","明细","材料"};
            for(int i=0;i<tabs.Length;i++){
                int id=i==4?8:i;
                tabs[i]=Ink.Button(labels[i],()=>Go(id));
                tabs[i].FlatAppearance.BorderSize=0;
                tabs[i].Font=Ink.Face(9.4f,true);
                nav.Controls.Add(tabs[i]);
                pages[i]=new Stack(scale){Visible=false};host.Controls.Add(pages[i]);
            }
            for(int i=tabs.Length;i<pages.Length;i++){pages[i]=new Stack(scale){Visible=false};host.Controls.Add(pages[i]);}
            run=Ink.Button("一键出图",Generate,true);
            refresh=Ink.Button("读取当前模型",()=>Job(()=>InspectCurrent(true)));
            issues=new ListBox{Font=Ink.Face(8.8f),BorderStyle=BorderStyle.FixedSingle,ForeColor=Ink.Text,IntegralHeight=false,HorizontalScrollbar=true};
            BuildHome(pages[0]);BuildHistory(pages[1]);BuildRules(pages[2]);BuildBom(pages[3]);BuildMaterials(pages[8]);
            foreach(var page in pages)page.Finish();
            string problem=null;
            try{prefs=RuleBook.Load();}catch(Exception ex){problem="读取本机规则失败 · "+ex.Message;}
            LoadControls();Go(0);
            Resize+=delegate{Arrange();};ResumeLayout(false);
            watcher=new Timer{Interval=1600};
            watcher.Tick+=delegate{Track();};
            if(sw!=null){modelKey="?";watcher.Start();Track();}
            else run.Text="连接 SOLIDWORKS";
            if(problem!=null)SetStatus(problem,true);
            Arrange();
        }
        internal void AllowClose(Action close){
            var button=new Button{Text="×",Width=U(31),Height=U(32),BackColor=Ink.Navy,ForeColor=Color.White,TabStop=false,
                FlatStyle=FlatStyle.Flat,Cursor=Cursors.Hand,Font=Ink.Face(15),AccessibleName="关闭出图工作台"};
            button.FlatAppearance.BorderSize=0;button.FlatAppearance.MouseOverBackColor=Ink.Blue;
            button.Click+=delegate{if(!busy&&!closed)BeginInvoke(close);};
            header.Controls.Add(button);header.CloseSize=U(33);
            Action place=()=>button.Location=new Point(header.Width-U(34),Math.Max(0,(header.Height-button.Height)/2));
            header.Resize+=delegate{place();};place();
            header.Invalidate();
            tips.SetToolTip(button,"关闭本次工作台，保留 SW 和所有已打开的文档");
        }
        internal void Diagnostic(string message){
            SetStatus(message,true);
            timeline.AppendText(message+System.Environment.NewLine);
        }
        internal void ActivatePane(){
            if(!closed&&!busy)Track();
        }
        protected override void Dispose(bool disposing){
            closed=true;
            if(disposing){
                if(watcher!=null){watcher.Stop();watcher.Dispose();}
                WatchPicks(null);
                tips.Dispose();timeline.Dispose();detailBox.Dispose();checkTitle.Dispose();checkSummary.Dispose();issues.Dispose();
            }
#if !OFFLINE_EDITION
            sessionKey=null;
#endif
            sw=null;last=null;base.Dispose(disposing);
        }
        void Arrange(){
            int w=ClientSize.Width,h=ClientSize.Height;if(w<80||h<100)return;
            header.SetBounds(0,0,w,U(46));nav.SetBounds(0,U(46),w,U(40));
            for(int i=0;i<tabs.Length;i++)tabs[NavigationOrder[i]].SetBounds(w*i/tabs.Length,0,w*(i+1)/tabs.Length-w*i/tabs.Length,U(40));
            host.SetBounds(0,U(86),w,Math.Max(U(60),h-U(119)));
            status.SetBounds(0,h-U(33),w,U(33));
            pages[activePage].Reflow();
        }
        void Go(int index) {
            activePage=index;
            for(int i=0;i<pages.Length;i++){
                pages[i].Visible=index==i;if(i>=tabs.Length)continue;bool on=(index==8?4:index>3?2:index)==i;tabs[i].BackColor=on?Ink.Light:Color.White;tabs[i].ForeColor=on?Ink.Blue:Ink.Dim;
            }
            pages[index].BringToFront();pages[index].Reflow();if(index==1)ReloadHistory();
            if(index==8)EnterMaterials();
            if(index==0&&watcher!=null&&sw!=null)Track();
        }
        void SetStatus(string text,bool warning=false) {
            status.Text=text;status.ForeColor=warning?Ink.Orange:Ink.Dim;tips.SetToolTip(status,text);status.Update();
        }
        void Log(string msg){
            if(closed)return;
            if(!msg.StartsWith("待核"))SetStatus(msg.StartsWith("图纸已生成")?"保存完成":busy?"正在出图…":"就绪");
        }
        void Error(Exception ex) {
            string t=ex is COMException?"SOLIDWORKS 暂未完成操作。请退出编辑命令、关闭弹窗后重试。\r\n"+ex.Message:ex.Message;
            SetStatus(t,true);timeline.AppendText("操作中止  "+t+"\r\n");
            MessageBox.Show(this,t,"出图工作台",MessageBoxButtons.OK,MessageBoxIcon.Warning);
        }
        internal void Job(Action act) {
            if(busy||closed)return;
            busy=true;UseWaitCursor=true;host.Enabled=false;nav.Enabled=false;
            try{act();}
            catch(Exception ex){Error(ex);}
            finally{busy=false;if(!closed){UseWaitCursor=false;host.Enabled=true;nav.Enabled=true;}}
        }
        static string VersionKey(ModelDoc2 model){
            if(model==null)return "";
            return model.GetPathName()+"|"+model.GetTitle()+"|"+model.GetType()+"|"+
                (model.GetType()==3?"":Sw.Config(model))+"|"+model.GetUpdateStamp();
        }
        void Track(){
            if(busy||closed||sw==null||!Visible||tracking)return;
            tracking=true;
            try{
                var d=sw.ActiveDoc as ModelDoc2;
                string key=VersionKey(d);
                bool assembly=d!=null&&d.GetType()==2;
                int interval=assembly&&(activePage==0||activePage==8)?230:1600;
                if(watcher.Interval!=interval)watcher.Interval=interval;
                SetPickScope(assembly?d:null);
                if(assembly&&activePage==0){
                    run.Text="一键出总图";
                    if(TrackPicks(d,key,false)){modelKey=key;return;}
                }
                // Selecting another component does not change the assembly update stamp.
                if(activePage==8)MaterialTarget(d);
                if(key==modelKey)return;
                modelKey=key;
                if(d==null){info.Display("等待打开模型",null);run.Text="一键出图";return;}
                int type=d.GetType();
                run.Text=type==3?"重新出图":type==2?"一键出总图":"一键出图";
                if(last!=null&&last.Info!=null&&type==3&&key==lastVersion&&Sw.Eq(last.FilePath,d.GetPathName())){
                    info.Display(Path.GetFileName(last.Reference),last.Info);return;
                }
                info.Display(d.GetTitle(),null);
                // A user can open a saved part drawing without first opening the
                // source. Read the resolved model only for the matching configuration.
                var source=type==3?Model(d):d;
                if(source.GetType()==1){
                    if(source.GetActiveSketch2()!=null){info.Descriptor.Text="结束草图编辑后可读取物性";modelKey="?";return;}
                    InspectCurrent(false);
                }else if(source.GetType()==2)
                    info.Descriptor.Text="装配体   ·   "+Sw.Config(source)+"   ·   点击读取物性";
            }catch(COMException ex){
                if(ex.ErrorCode==unchecked((int)0x80010108)||ex.ErrorCode==unchecked((int)0x800706BA)){
                    if(!embedded){sw=null;header.Connected=false;header.Invalidate();run.Text="重新连接 SOLIDWORKS";}
                }
            }catch(Exception ex){SetStatus(ex.Message,true);}
            finally{tracking=false;}
        }
        SldWorks Attach(){
            if(sw!=null)return sw;
            Sw.Require(!embedded,"SW 连接失效，请重新加载插件。");
            sw=Desktop.Connect(true);
            Sw.Require(sw!=null,"未找到可用的 SOLIDWORKS，请在同一用户会话内启动 SW 后重试。");
            header.Year=Compatibility.Check(sw);header.Connected=true;header.Invalidate();
            tips.SetToolTip(header,Compatibility.Summary(sw));LoadControls();watcher.Start();modelKey="?";
            return sw;
        }
        ModelDoc2 Current(){
            var d=Attach().ActiveDoc as ModelDoc2;
            Sw.Require(d!=null,"请先在 SW 打开已保存的零件、装配体或工程图。");
            return d;
        }
        internal static ModelDoc2 Model(ModelDoc2 active){
            if(active.GetType()!=3)return active;
            var v=Sw.Views(active).FirstOrDefault();
            var source=v==null?null:v.ReferencedDocument;
            Sw.Require(source!=null&&Sw.Eq(Sw.Config(source),Sw.ModelConfig(v)),"工程图没有已解析且配置一致的模型。请打开对应零件或装配体。");
            return source;
        }
        void InspectCurrent(bool manual){
            var active=Current();var m=Model(active);Properties.DrawingNumberField=prefs.NumberField;
            if(active.GetType()==2&&activePage==0){
                SetPickScope(active);
                if(TrackPicks(active,VersionKey(active),true))return;
            }
            var notes=new List<string>();
            var v=Properties.Read(m,prefs.UseReference&&m==active,notes.Add);
            if(manual&&active==m&&m.GetType()==1&&!v.FlatLength.HasValue)ExcelBom.MeasureBlank(sw,m,v,notes.Add);
            info.Display(m.GetTitle(),v);tips.SetToolTip(info.Source,m.GetPathName());
            if(manual){
                if(notes.Count>0)foreach(string note in notes)Log(note);
                else SetStatus("已读取当前配置 · 长宽高以毫米显示");
                run.Text=active.GetType()==3?"重新出图":active.GetType()==2?"一键出总图":"一键出图";
            }
        }
        void BuildHome(Stack panel){
            panel.Row(197,info,14);
            BuildPickPanel(panel);
            run.Font=Ink.Face(12f,true);
            modeHint.ForeColor=Ink.Green;
            saveHint.Cursor=Cursors.Hand;saveHint.Click+=delegate{Go(7);};
            modeHint.Cursor=Cursors.Hand;modeHint.Click+=delegate{Go(2);};
            tips.SetToolTip(run,"从当前模型出图，已存在同名文件时自动另存");
            tips.SetToolTip(info,"单击刷新。手选一个平面和面内直边可指定测量方向。");
            foreach(Control c in info.Controls){c.Cursor=Cursors.Hand;c.Click+=delegate{Job(()=>InspectCurrent(true));};}
        }
        void DrawingOptions(Stack panel){
            panel.Caption("工程图模板");
            panel.Pair(29,templates,Ink.Button("浏览",()=>Job(PickTemplate)),.76f);
            panel.Pair(22,Ink.Label("自动模板图幅",8.7f,true,Ink.Dim),Ink.Label("主视方向",8.7f,true,Ink.Dim),.5f,1);
            panel.Pair(29,paper,front);
            panel.Caption("保存位置");
            panel.Pair(32,destination,Ink.Button("更改",()=>Job(PickFolder)),.76f);
            panel.Row(32,Ink.Button("恢复与模型同目录",()=>Job(()=>{prefs.OutputFolder="";ShowFolder();SaveRules(false);})));
            templates.SelectedIndexChanged+=delegate{
                if(loading)return;
                int i=templates.SelectedIndex;
                prefs.Template=i>0&&i<templateFiles.Count?templateFiles[i]:"";
                paper.Enabled=i==0;
                tips.SetToolTip(templates,i>0?prefs.Template:"优先匹配 SW 的 GB 工程图模板");
            };
            paper.SelectedIndexChanged+=delegate{if(!loading&&paper.SelectedItem!=null)prefs.DefaultSheet=(string)paper.SelectedItem;};
            front.SelectedIndexChanged+=delegate{if(!loading&&front.SelectedItem!=null)prefs.MainDirection=(string)front.SelectedItem;};
        }
        void PickTemplate(){
            using(var dlg=new OpenFileDialog{Filter="SW 工程图模板 (*.drwdot)|*.drwdot",Title="选择工程图模板"}){
                if(dlg.ShowDialog(this)!=DialogResult.OK)return;
                prefs.Template=dlg.FileName;LoadControls();
            }
        }
        void PickFolder(){
            using(var dialog=new FolderBrowserDialog{Description="保存新工程图和装配体导出结果的位置",SelectedPath=prefs.OutputFolder}){
                if(dialog.ShowDialog(this)!=DialogResult.OK)return;
                prefs.OutputFolder=dialog.SelectedPath;ShowFolder();
            }
        }
        void ShowFolder(){
            destination.Text=string.IsNullOrWhiteSpace(prefs.OutputFolder)?"与模型同目录":prefs.OutputFolder;
            tips.SetToolTip(destination,destination.Text);saveHint.Text=prefs.OutputFolder==""?"保存到模型所在文件夹":"保存到  "+destination.Text;tips.SetToolTip(saveHint,destination.Text);
        }
        void LoadControls(){
            loading=true;
            try {
                var list=new List<string>{""};
                if(sw!=null)try{list.AddRange(Sw.Templates(sw));}catch(COMException){}
                if(!string.IsNullOrEmpty(prefs.Template)&&!list.Any(v=>Sw.Eq(v,prefs.Template)))list.Add(prefs.Template);
                templateFiles.Clear();templateFiles.AddRange(list);
                templates.Items.Clear();templates.Items.Add("自动识别 GB 模板");
                foreach(string path in list.Skip(1))templates.Items.Add(Path.GetFileName(path));
                templates.SelectedIndex=Math.Max(0,list.FindIndex(s=>Sw.Eq(s,prefs.Template)));
                front.SelectedItem=prefs.MainDirection;paper.SelectedItem=prefs.DefaultSheet;paper.Enabled=templates.SelectedIndex==0;
                ShowFolder();LoadRuleFields();
            }finally{loading=false;}
        }
        void BeginReport(){
            last=null;SetStatus("正在出图…");host.Update();
        }
        void Finish(Report r){
            ReviewFiles.Remember(r);last=r;lastVersion=VersionKey(r.Drawing);
            info.Display(Path.GetFileName(r.Reference),r.Info);modelKey="?";
            SetStatus("已保存  "+Path.GetFileName(r.FilePath));Go(0);
        }
        async void Generate(){
            if(busy||closed)return;
            if(sw==null){Job(()=>{Attach();InspectCurrent(true);});return;}
            string output=null;
            int channel=Channel;
            Job(()=>{
                var d=Model(Current());
                SaveRules(false);BeginReport();
                var result=Engine.Generate(sw,d,prefs,Log);
                Finish(result);output=result.FilePath;
            });
            if(channel>0&&!closed&&!String.IsNullOrWhiteSpace(output))await AutoProcess(new[]{output},channel,true);
        }
        void Review(){
            var d=Current();Sw.Require(d.GetType()==3,"请在 SW 打开需要复核的工程图。");
            BeginReport();
            var r=Audit.Recheck(sw,d,Log);
            foreach(var item in prefs.ManualChecks.Split(new[]{'\r','\n'},StringSplitOptions.RemoveEmptyEntries))r.Warn("公司复核 · "+item);
            Finish(r);
        }
        ModelDoc2 Open(string path){
            Sw.Require(!string.IsNullOrEmpty(path),"当前没有可打开的文件。");
            var doc=Attach().GetOpenDocumentByName(path) as ModelDoc2;
            int error=0,warning=0;
            if(doc==null){
                int type=Sw.Eq(Path.GetExtension(path),".sldasm")?2:Sw.Eq(Path.GetExtension(path),".slddrw")?3:1;
                doc=sw.OpenDoc6(path,type,1|(type==3?16:type==2?64:0),"",ref error,ref warning);
            }
            Sw.Require(doc!=null&&Sw.Eq(path,doc.GetPathName()),"未能激活所需文件，SW 代码 "+error+"。");
            Sw.Activate(sw,doc);return doc;
        }
        void OpenResult(){Sw.Require(last!=null,"尚未生成工程图。");Open(last.FilePath);}
        void OpenReference(){Sw.Require(last!=null,"请先生成或复查一张工程图。");Open(last.Reference);Go(0);}
        void FindIssue(){
            var f=issues.SelectedItem as Finding;Sw.Require(f!=null&&last!=null,"请先选择一项待核问题。");
            var d=string.IsNullOrEmpty(last.FilePath)?Current():Open(last.FilePath);
            if(!Audit.Locate(d,f))SetStatus("此项为整图检查，请查看问题说明。",true);
        }
    }
}
