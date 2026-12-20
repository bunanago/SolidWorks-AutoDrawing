using System;
using System.IO;
using System.Linq;
using System.Drawing;
using System.Collections.Generic;
using System.Threading.Tasks;
using System.Windows.Forms;
namespace SwDesk {
public sealed partial class Workbench {
    readonly ComboBox channelBox=Ink.Combo("本机出图");
    readonly Label channelNote=Ink.Label("",8.4f,false,Ink.Dim);
    readonly ListView history=new ListView{Name="HistoryList",View=View.Details,CheckBoxes=true,HideSelection=false,FullRowSelect=true,MultiSelect=false,BorderStyle=BorderStyle.FixedSingle,HeaderStyle=ColumnHeaderStyle.None,Font=Ink.Face(9),ForeColor=Ink.Text,ShowItemToolTips=true};
    readonly List<string> added=new List<string>();
    readonly Button processHistory=Ink.Button("自动修正",()=>{},true);
    readonly Label revisionState=Ink.Label("双击打开图纸 · 修正后另存",8.8f,false,Ink.Dim);
    void ProgressText(string text,bool warn=false){
        revisionState.Text=text;revisionState.ForeColor=warn?Ink.Orange:Ink.Blue;
        tips.SetToolTip(revisionState,text);revisionState.Update();SetStatus(text,warn);
    }
    int Channel {get{return RuleAssistant.OfflineOnly?0:channelBox.SelectedIndex==1?2:channelBox.SelectedIndex==2?1:0;}}
    void ShowMode(){
        channelNote.Text=Channel==0?"模型和工程图留在本机。":"仅发送匿名统计与规则依据。每次自动修正使用"+(Channel==2?" Codex 额度。":"计费 API。");
        modeHint.Text=Channel==0?"本机出图":Channel==2?"Codex 自动修正  ·  使用额度":"API 自动修正  ·  按量计费";
        processHistory.Text=Channel==0?"自动修正所选图":Channel==2?"Codex 自动修正":"API 自动修正";
        tips.SetToolTip(processHistory,channelNote.Text);
    }
    void ReloadHistory(){
        string warning;
        var list=DrawingHistory.Read(out warning);
        var keep=new HashSet<string>(history.CheckedItems.Cast<ListViewItem>().Select(x=>(string)x.Tag),StringComparer.OrdinalIgnoreCase);
        history.BeginUpdate();
        try{
            history.Items.Clear();
            var all=added.Concat(list.Select(v=>v.Path)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            foreach(var path in all){
                string label=Path.GetFileNameWithoutExtension(path);
                if(all.Count(x=>String.Equals(Path.GetFileName(x),Path.GetFileName(path),StringComparison.OrdinalIgnoreCase))>1)label+="  ·  "+Path.GetFileName(Path.GetDirectoryName(path));
                var item=new ListViewItem(label){Tag=path,ToolTipText=path,Checked=keep.Contains(path)};
                history.Items.Add(item);
            }
        }finally{history.EndUpdate();}
        if(!String.IsNullOrWhiteSpace(warning))SetStatus("历史暂不可用",true);
    }
    void BuildHistory(Stack p){
        history.Columns.Add("工程图",200);
        history.SizeChanged+=delegate{history.Columns[0].Width=Math.Max(120,history.ClientSize.Width-21);};
        history.DoubleClick+=delegate{if(history.SelectedItems.Count==1)Job(()=>Open((string)history.SelectedItems[0].Tag));};
        p.Pair(33,Ink.Button("添加图纸",()=>Job(()=>{
            using(var pick=new OpenFileDialog{Filter="工程图|*.SLDDRW",Multiselect=true}){
                if(pick.ShowDialog(this)!=DialogResult.OK)return;
                added.InsertRange(0,pick.FileNames);ReloadHistory();
                foreach(ListViewItem row in history.Items)if(pick.FileNames.Contains((string)row.Tag,StringComparer.OrdinalIgnoreCase))row.Checked=true;
            }
        })),Ink.Button("全选 / 取消",()=>{
            bool on=history.CheckedItems.Count!=history.Items.Count;
            foreach(ListViewItem row in history.Items)row.Checked=on;
        }));
        p.Row(265,history);
        processHistory.Click+=async delegate{
            var files=history.CheckedItems.Cast<ListViewItem>().Select(x=>(string)x.Tag).ToArray();
            if(files.Length==0){ProgressText("先勾选工程图",true);return;}
            await AutoProcess(files,Channel,false);
        };
        p.Row(42,processHistory);p.Row(48,revisionState);
    }
    async Task AutoProcess(string[] files,int channel,bool show){
        if(busy||closed)return;
        host.Enabled=false;nav.Enabled=false;UseWaitCursor=true;
        processHistory.Text="处理中  0 / "+files.Length;processHistory.Update();ProgressText("正在读取图纸…");
        try{
            var results=await RunReviews(files,channel,true,msg=>{processHistory.Text=msg.Split(new[]{"   "},StringSplitOptions.None)[0];processHistory.Update();ProgressText(msg);});
            if(closed)return;
            int saved=results.Count(v=>v.VerifiedCopy);
            bool failed=results.Any(v=>!v.Checked||channel!=0&&!v.Received||v.FailedCopy);
            if(show&&saved==1){
                var current=sw.ActiveDoc as SolidWorks.Interop.sldworks.ModelDoc2;
                if(current!=null&&Sw.Eq(current.GetPathName(),files[0])&&!current.GetSaveFlag())Open(results[0].Copy);
            }
            if(!show)ReloadHistory();
            var ok=results.Where(x=>x.VerifiedCopy).ToList();
            string outcome=saved>0?"已修正 "+saved+"/"+files.Length+" 张":"未发现可自动修改项";
            var parts=new List<string>();
            foreach(var p in new[]{new{key="补标",n=ok.Sum(x=>x.Added)},new{key="移位",n=ok.Sum(x=>x.Moved)},new{key="纠错",n=ok.Sum(x=>x.Fixed)},new{key="去重",n=ok.Sum(x=>x.Removed)}})
                if(p.n>0)parts.Add(p.key+p.n);
            if(parts.Count>0)outcome+=" · "+String.Join(" ",parts);
            if(saved==0&&results.Any(x=>x.FailedCopy||!x.Checked))outcome=results.Select(x=>x.Problem).FirstOrDefault(x=>!String.IsNullOrEmpty(x))??"未完成验证，保留原图";
            if(channel!=0&&results.Any(x=>x.Checked&&!x.Received))outcome+=" · 仅本机处理";
            ProgressText(outcome,failed);
        }catch(Exception ex){if(!closed)ProgressText("未完成 · "+ex.Message,true);}
        finally{if(!closed){host.Enabled=true;nav.Enabled=true;UseWaitCursor=false;ShowMode();}}
    }
}
}