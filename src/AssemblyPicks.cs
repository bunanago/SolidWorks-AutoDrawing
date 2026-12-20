using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using SolidWorks.Interop.sldworks;
using Path=System.IO.Path;
using Button=System.Windows.Forms.Button;
using Label=System.Windows.Forms.Label;

namespace SwDesk
{
    public sealed partial class Workbench
    {
        // The list owns file/configuration identifiers only. Rebuild the occurrence
        // paths from the live assembly before starting a batch.
        readonly Panel pickPanel=new Panel();
        readonly Label pickCaption=Ink.Label("点选清单",9,true,Ink.Navy);
        readonly ListView pickList=new ListView{
            CheckBoxes=true,View=System.Windows.Forms.View.Details,FullRowSelect=true,ShowItemToolTips=true,
            HideSelection=false,MultiSelect=false,BorderStyle=BorderStyle.FixedSingle,HeaderStyle=ColumnHeaderStyle.None,
            ForeColor=Ink.Text,Font=Ink.Face(9)
        };
        readonly Label pickHint=Ink.Label("在装配体中点选零件，自动加入清单",8.6f,true,Ink.Navy);
        readonly Dictionary<string,ListViewItem> picked=new Dictionary<string,ListViewItem>(StringComparer.OrdinalIgnoreCase);
        HashSet<string> previousPicks=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string pickScope="",previewKey="";
        bool tracking;
        const int PickHeight=180;
        Button printPicked,clearPicked,assemblyDrawing;
        DAssemblyDocEvents_Event selectionEvents;
        bool pickPending;
        // Only queue UI work in the SW notification. Reading or unfolding a body
        // inside a selection callback can re-enter SOLIDWORKS during a command.
        int PickChanged(){
            if(closed||busy||tracking||pickPending||!IsHandleCreated||!Visible||
               (activePage!=0&&activePage!=8))return 0;
            pickPending=true;
            try{BeginInvoke(new Action(()=>{pickPending=false;Track();}));}
            catch(InvalidOperationException){pickPending=false;}
            return 0;
        }
        void WatchPicks(ModelDoc2 doc){
            if(!embedded)return;
            if(selectionEvents!=null){
                try{selectionEvents.UserSelectionPostNotify-=PickChanged;}
                catch(COMException){}catch(InvalidComObjectException){}
                selectionEvents=null;
            }
            if(doc==null)return;
            try{
                var events=doc as DAssemblyDocEvents_Event;
                if(events!=null){events.UserSelectionPostNotify+=PickChanged;selectionEvents=events;}
            }catch(COMException){}catch(InvalidCastException){}
        }

        void BuildPickPanel(Stack page){
            pickList.Columns.Add("零件与配置");
            printPicked=Ink.Button("生成勾选零件图",()=>Job(PrintPicks),true);
            assemblyDrawing=Ink.Button("出总图",Generate);
            clearPicked=Ink.Button("清空",ClearPicks);
            var actions=new Panel();
            actions.Controls.AddRange(new System.Windows.Forms.Control[]{run,printPicked,assemblyDrawing});
            actions.Resize+=delegate{
                int w=actions.ClientSize.Width;
                int split=Math.Max(U(90),w-U(76));
                run.SetBounds(0,0,w,actions.Height);
                printPicked.SetBounds(0,0,split,actions.Height);
                assemblyDrawing.SetBounds(split+U(6),0,Math.Max(U(40),w-split-U(6)),actions.Height);
            };
            page.Row(48,actions,8);
            pickPanel.Visible=false;
            pickPanel.Controls.AddRange(new System.Windows.Forms.Control[]{pickHint,pickList,pickCaption,clearPicked});
            pickPanel.Resize+=delegate{
                int w=pickPanel.ClientSize.Width;
                pickHint.SetBounds(0,0,w,U(23));
                pickCaption.SetBounds(0,U(26),w-U(62),U(27));
                clearPicked.SetBounds(w-U(56),U(26),U(56),U(27));
                pickList.SetBounds(0,U(59),w,U(111));
                pickList.Columns[0].Width=Math.Max(U(120),w-U(23));
            };
            pickList.ItemChecked+=delegate{CountPicks();};
            pickList.KeyDown+=(s,e)=>{
                if(e.KeyCode!=Keys.Delete||busy)return;
                foreach(ListViewItem row in pickList.SelectedItems.Cast<ListViewItem>().ToArray()){
                    picked.Remove(row.Name);row.Remove();
                }
                CountPicks();e.Handled=true;
            };
            tips.SetToolTip(printPicked,"只出勾选项，按已保存的零件版本后台生成");
            tips.SetToolTip(clearPicked,"清空清单，保留 SW 当前选择");
            page.Tail(pickPanel,saveHint,modeHint);
            CountPicks();
        }
        void ClearPicks(){
            picked.Clear();pickList.Items.Clear();CountPicks();
        }
        void CountPicks(){
            int n=pickList.CheckedItems.Count;
            bool hasRows=pickList.Items.Count>0;
            run.Visible=!hasRows;
            printPicked.Visible=assemblyDrawing.Visible=hasRows;
            printPicked.Text="出勾选零件图 ("+n+")";
            pickCaption.Text="点选清单   "+n+" / "+pickList.Items.Count;
            printPicked.Enabled=n>0;
            clearPicked.Enabled=pickList.Items.Count>0;
        }
        static string AssemblyId(ModelDoc2 d){
            string path=d.GetPathName();
            return ExcelBom.Key(String.IsNullOrEmpty(path)?"@"+d.GetTitle():path,Sw.Config(d));
        }
        void SetPickScope(ModelDoc2 d){
            string next=d==null?"":AssemblyId(d);
            if(Sw.Eq(next,pickScope))return;
            WatchPicks(d);
            pickScope=next;previousPicks.Clear();previewKey="";
            ClearPicks();
            pickHint.Text="在装配体中点选零件，自动加入清单";
            pickPanel.Visible=d!=null;
            pages[0].TailHeight(d==null?0:PickHeight);
        }
        void AddPick(string id,string path,string conf){
            if(picked.ContainsKey(id))return;
            string label=Path.GetFileNameWithoutExtension(path)+"  ["+conf+"]";
            var row=new ListViewItem(label){Name=id,Tag=label,Checked=true,ToolTipText=path+"\r\n"+conf};
            picked.Add(id,row);pickList.Items.Add(row);
            row.EnsureVisible();CountPicks();
        }
        bool TrackPicks(ModelDoc2 hostDoc,string revision,bool refreshNow){
            var sel=(SelectionMgr)hostDoc.SelectionManager;
            int count=sel.GetSelectedObjectCount2(-1);
            var current=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            Component2 latest=null;
            // SW keeps the selection in click order. Multiple faces or occurrences
            // of the same file/configuration count only once in the drawing list.
            for(int i=1;i<=count;i++){
                var c=Batch.SelectionOwner(sel,i);
                if(c==null)continue;
                string path=c.GetPathName(),config=c.ReferencedConfiguration;
                if(Sw.Eq(Path.GetExtension(path),".sldasm"))continue;
                latest=c;
                if(c.IsVirtual||!Batch.AddSelection(current,path,config))continue;
                string id=ExcelBom.Key(Batch.Absolute(path),config);
                if(!previousPicks.Contains(id))AddPick(id,path,config);
            }
            previousPicks=current;
            if(latest==null){
                if(previewKey!=""){modelKey="?";previewKey="";}
                pickHint.Text="点选零件加入清单 · 仅出已保存版本";
                return false;
            }
            string conf=latest.ReferencedConfiguration;
            var model=Properties.Resolved(latest.GetSuppression2())?latest.GetModelDoc2() as ModelDoc2:null;
            string title=latest.Name2;
            string fingerprint=revision+"|"+title+"|"+conf+"|"+latest.GetPathName()+"|"+
                (model==null?"unresolved":model.GetUpdateStamp()+"|"+model.GetSaveFlag());
            if(!refreshNow&&fingerprint==previewKey)return true;
            previewKey=fingerprint;
            info.Display(title,null);
            pickHint.Text="点选零件加入清单 · 仅出已保存版本";
            if(model==null||model.GetType()!=1||latest.IsSpeedPak){
                info.Descriptor.Text="请在明细页解析轻化组件";
                return true;
            }
            if(hostDoc.GetActiveSketch2()!=null||model.GetActiveSketch2()!=null){
                info.Descriptor.Text="退出草图编辑后读取物性";
                return true;
            }
            try{
                Properties.DrawingNumberField=prefs.NumberField;
                var values=ExcelBom.ReadDocument(sw,model,conf,Properties.NoMessage,false);
                if(sw.ActiveDoc!=hostDoc||!Sw.Eq(conf,values.Configuration))return true;
                info.Display(Properties.DisplayName(model.GetPathName(),title),values);
                tips.SetToolTip(info.Source,title+"\r\n"+model.GetPathName());
                if(values.Category=="钣金件"&&values.Length.HasValue&&values.Width.HasValue&&values.Height.HasValue)
                    pickHint.Text="成形外形  "+Metrics.Quantity(values.Length)+" × "+Metrics.Quantity(values.Width)+" × "+Metrics.Quantity(values.Height)+" mm";
                if(latest.IsVirtual)pickHint.Text="虚拟零件需先另存为独立零件";
                if(model.GetSaveFlag())info.Descriptor.Text+="   ·   未保存";
                tips.SetToolTip(pickHint,pickHint.Text);
            }catch(Exception ex){
                if(!(ex is InvalidOperationException||ex is COMException||ex is IOException))throw;
                info.Descriptor.Text="无法读取物性 · 点击重试";
                SetStatus(ex.Message,true);
            }
            return true;
        }

        internal static BatchItem[] MatchPicks(IEnumerable<BatchItem> available,IEnumerable<string> keys){
            var lookup=available.ToDictionary(x=>x.Key,StringComparer.OrdinalIgnoreCase);
            return keys.Distinct(StringComparer.OrdinalIgnoreCase).Where(lookup.ContainsKey).Select(k=>lookup[k]).ToArray();
        }
        void PrintPicks(){
            var doc=Current();
            Sw.Require(doc.GetType()==2&&Sw.Eq(pickScope,AssemblyId(doc)),"装配体或配置已变，请重新点选。");
            var rows=pickList.CheckedItems.Cast<ListViewItem>().ToArray();
            Sw.Require(rows.Length>0,"请先勾选需要出图的零件。");
            var options=ReadDraft();
            Properties.DrawingNumberField=options.NumberField;
            SetStatus("正在核对所选零件…");
            var keys=rows.Select(r=>r.Name).ToArray();
            var queue=MatchPicks(Batch.ListSelected(doc,keys),keys);
            var valid=new HashSet<string>(queue.Select(p=>p.Key),StringComparer.OrdinalIgnoreCase);
            int done=0;string problem="";
            foreach(var row in rows){
                row.Text=(string)row.Tag;
                if(valid.Contains(row.Name))continue;
                row.Text="已跳过 · "+row.Text;
                problem="请检查是否为标准件、未解析或已移除";
                row.ToolTipText=problem;
            }
            if(queue.Length>0)Batch.Generate(sw,doc,queue,options,
                s=>{if(!closed)SetStatus(s);},
                (item,report,error)=>{
                    if(closed)return;
                    var row=picked[item.Key];
                    bool ok=report!=null&&String.IsNullOrEmpty(error);
                    if(ok){done++;row.Checked=false;}
                    else problem=error;
                    row.Text=(ok?"已出 · ":"失败 · ")+(string)row.Tag;
                    row.ToolTipText=ok?report.FilePath:error;
                    row.EnsureVisible();pickList.Update();
                },()=>closed);
            if(closed)return;
            CountPicks();modelKey="?";
            SetStatus("已出 "+done+"/"+rows.Length+" 张"+(done==rows.Length?" · 在历史中打开":" · "+problem),done!=rows.Length);
        }
    }
}
