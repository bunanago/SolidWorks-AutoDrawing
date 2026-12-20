using System;
using System.Linq;
using System.IO;
using System.Drawing;
using System.Collections.Generic;
using System.Windows.Forms;
using System.Text;
using SolidWorks.Interop.sldworks;
using Path=System.IO.Path;
using Label=System.Windows.Forms.Label;
using Control=System.Windows.Forms.Control;
using Button=System.Windows.Forms.Button;
using Application=System.Windows.Forms.Application;
using SelectionMode=System.Windows.Forms.SelectionMode;
using MessageBox=System.Windows.Forms.MessageBox;

namespace SwDesk
{
    public sealed partial class Workbench
    {
        readonly TextBox numberField=Ink.Input(),checks=Ink.Input(true),language=Ink.Input(true);
        readonly TextBox bomLog=Ink.Input(true);
        readonly CheckBox isoBox=Toggle("等轴测图"),tableBox=Toggle("整架明细表"),basisBox=Toggle("允许手选测量基准");
        readonly NumericUpDown threshold=Numeric(16,300),spacing=Numeric(6,14);
        readonly Label ruleName=Ink.Label("国标 · 成形图",10,true);
        readonly Label tableName=Ink.Label("",8.7f,false,Ink.Dim);
        static NumericUpDown Numeric(int min,int max) {return new NumericUpDown{Minimum=min,Maximum=max,Font=Ink.Face(9),BorderStyle=BorderStyle.FixedSingle,TextAlign=HorizontalAlignment.Center};}
        static CheckBox Toggle(string label) {
            return new CheckBox{Text=label,Font=Ink.Face(8.9f),ForeColor=Ink.Text,AutoSize=false,UseMnemonic=false};
        }
        void BuildRules(Stack p){
            p.Caption("出图方式");
            if(!RuleAssistant.OfflineOnly){
                channelBox.Items.AddRange(new object[]{"Codex 自动修正","API 自动修正"});
                channelBox.SelectedIndexChanged+=delegate{ShowMode();};
                p.Row(30,channelBox);
                p.Row(38,channelNote);
            }
            ShowMode();
            p.Row(38,Ink.Button("模板与保存位置",()=>Go(7)));
            var filePage=pages[7];filePage.Row(32,Ink.Button("‹  返回设置",()=>Go(2)));
            DrawingOptions(filePage);
            filePage.Row(40,Ink.Button("保存并返回",()=>Job(()=>{SaveRules(false);Go(0);SetStatus("已保存设置");}),true));
            
            p.Space(1);
            p.Pair(33,Ink.Button("标注偏好",()=>Go(4)),Ink.Button("学习与资料",()=>Go(5)));
#if !OFFLINE_EDITION
            if(!RuleAssistant.OfflineOnly){var api=Ink.Button("API 设置",()=>Job(ApiSettings));var codex=Ink.Button("检测 Codex",ProbeCodex);p.Pair(33,api,codex);}
#endif
            p.Space(10);p.Row(42,Ink.Button("完成",()=>Go(0),true));
            var a=pages[4];
            a.Row(32,Ink.Button("‹  返回设置",()=>Go(2)));
            a.Row(27,ruleName);
            a.Pair(30,isoBox,tableBox,.45f,0);a.Row(28,basisBox,1);
            a.Pair(24,Ink.Label("尺寸间距 mm",8.7f,true),Ink.Label("孔表门槛",8.7f,true),.5f,1);
            spacing.DecimalPlaces=1;spacing.Increment=.5M;a.Pair(29,spacing,threshold);
            a.Caption("图号属性");a.Row(29,numberField);
            a.Pair(35,Ink.Button("保存",()=>Job(()=>{SaveRules(true);Go(2);}),true),Ink.Button("恢复默认",()=>Job(Reset)));
            a.Row(33,refresh);
            var b=pages[5];b.Row(32,Ink.Button("‹  返回设置",()=>Go(2)));
            b.Row(38,Ink.Button("从合格图学习",()=>Job(Learn),true));
            b.Pair(34,Ink.Button("导入规则",()=>Job(Import)),Ink.Button("导出规则",()=>Job(SaveCopy)));
            b.Row(34,Ink.Button("编辑公司规则",()=>Go(6)));
            b.Row(34,Ink.Button("内置制图资料",()=>Job(Knowledge)));
            var c=pages[6];c.Row(32,Ink.Button("‹  返回学习与资料",()=>Go(5)));
            c.Caption("规则文字");c.Row(78,language);
            c.Row(34,Ink.Button("本机整理",()=>Job(Offline)));
#if !OFFLINE_EDITION
            if(!RuleAssistant.OfflineOnly)c.Pair(34,Ink.Button("API 整理",()=>Online(false,false)),Ink.Button("Codex 整理",()=>Online(false,true)));
#endif
            c.Caption("公司要求");c.Row(72,checks);
            c.Row(36,Ink.Button("保存",()=>Job(()=>{SaveRules(true);Go(5);}),true));
        }
        void BuildBom(Stack p){
            p.Row(44,Ink.Button("导出分类 Excel",()=>Job(Export),true));
            p.Row(36,Ink.Button("批量出零件图",()=>Job(BatchDialog)));
            p.Space(8);p.Caption("装配体明细表");p.Row(27,tableName);
            p.Pair(35,Ink.Button("选择模板",()=>Job(TableTemplate)),Ink.Button("自动匹配",()=>Job(()=>{prefs.AssemblyTable="";SaveRules(true);LoadRuleFields();})));
            p.Row(35,Ink.Button("解析轻化组件",()=>Job(ResolveAssembly)));
            bomLog.ReadOnly=true;bomLog.Visible=false;bomLog.TextChanged+=delegate{bomLog.Visible=bomLog.TextLength>0;};p.Row(110,bomLog);
        }
        void LoadRuleFields(){
            ruleName.Text=prefs.RuleTitle;isoBox.Checked=prefs.ShowIso;tableBox.Checked=prefs.IncludeTable;
            basisBox.Checked=prefs.UseReference;spacing.Value=(decimal)prefs.DimGap;threshold.Value=prefs.HoleTableThreshold;
            numberField.Text=prefs.NumberField;checks.Text=prefs.ManualChecks;
            tableName.Text=prefs.AssemblyTable==""?"自动匹配 SW 材料明细表":Path.GetFileName(prefs.AssemblyTable);
            tips.SetToolTip(tableName,prefs.AssemblyTable);
        }
        Settings ReadDraft(){
            var o=prefs.Clone();o.ShowIso=isoBox.Checked;o.IncludeTable=tableBox.Checked;o.UseReference=basisBox.Checked;
            o.DimGap=(double)spacing.Value;o.HoleTableThreshold=(int)threshold.Value;o.NumberField=numberField.Text.Trim();
            o.ManualChecks=checks.Text.Trim();RuleBook.Validate(o);return o;
        }
        void SaveRules(bool notify){
            var o=ReadDraft();RuleBook.Save(o);prefs=o;Properties.DrawingNumberField=o.NumberField;
            if(notify)SetStatus("规则已保存到本机。");
        }
        void Accept(Settings candidate,string title,string evidence) {
            RuleBook.Validate(candidate);
            using(var d=Dialog(title,490,510)){
                var text=Ink.Input(true);text.ReadOnly=true;text.BackColor=Color.White;
                text.Text=evidence+"\r\n\r\n准备应用的规则\r\n"+RuleBook.Summary(candidate);
                text.SetBounds(U(17),U(15),d.ClientSize.Width-U(34),d.ClientSize.Height-U(88));text.Anchor=AnchorStyles.Left|AnchorStyles.Right|AnchorStyles.Bottom|AnchorStyles.Top;
                var ok=Ink.Button("应用并保存",()=>{d.DialogResult=DialogResult.OK;},true);
                var cancel=Ink.Button("保留原规则",()=>{d.DialogResult=DialogResult.Cancel;});
                cancel.SetBounds(U(17),d.ClientSize.Height-U(56),U(130),U(38));
                ok.SetBounds(d.ClientSize.Width-U(167),d.ClientSize.Height-U(56),U(150),U(38));
                ok.Anchor=AnchorStyles.Right|AnchorStyles.Bottom;cancel.Anchor=AnchorStyles.Left|AnchorStyles.Bottom;
                d.Controls.AddRange(new Control[]{text,cancel,ok});d.CancelButton=cancel;
                if(d.ShowDialog(this)!=DialogResult.OK)return;
            }
            RuleBook.Save(candidate);prefs=candidate;Properties.DrawingNumberField=prefs.NumberField;LoadControls();
            SetStatus("新规则已启用。");
        }
        void Reset(){Accept(new Settings(),"恢复默认规则","将恢复自动模板、输出位置、视图布局及分类明细表偏好。");}
        void Import(){
            using(var dlg=new OpenFileDialog{Filter="工作台制图规则 (*.json)|*.json",Title="导入公司规则"}){
                if(dlg.ShowDialog(this)!=DialogResult.OK)return;
                Accept(RuleBook.Read(dlg.FileName,ReadDraft(),false),"预览公司规则","导入时保留本机模板与输出路径。");
            }
        }
        void SaveCopy(){
            using(var d=new SaveFileDialog{Filter="JSON 规则 (*.json)|*.json",FileName="制图规则.json",OverwritePrompt=true}){
                if(d.ShowDialog(this)!=DialogResult.OK)return;
                File.WriteAllText(d.FileName,RuleBook.Serialize(ReadDraft(),false),new UTF8Encoding(false));SetStatus("规则已导出，不含本机文件路径。");
            }
        }
        void Learn(){
            using(var d=new OpenFileDialog{Multiselect=true,Filter="已审签工程图 (*.slddrw)|*.slddrw",Title="在本机 SW 只读分析合格图"}){
                if(d.ShowDialog(this)!=DialogResult.OK)return;
                var result=Examples.Study(Attach(),d.FileNames,ReadDraft(),Log);
                Accept(result.Candidate,"应用出图习惯",result.Summary);
            }
        }
        void Offline(){
            var o=RuleBook.Interpret(language.Text,ReadDraft());
            Accept(o,"离线规则建议","请核对解析结果。自动规则以外的要求保留在复核清单。");
        }
        Form Dialog(string title,int width,int height){
            var form=new Form{Text=title,StartPosition=FormStartPosition.CenterScreen,MinimizeBox=false,ShowIcon=false,
                Font=Ink.Face(9),BackColor=Ink.Paper,AutoScaleMode=AutoScaleMode.None};
            int free=Screen.FromControl(this).WorkingArea.Height-U(90);
            form.ClientSize=new Size(U(width),Math.Min(free,U(height)));
            form.MinimumSize=new Size(U(360),U(305));
            return form;
        }
        void Knowledge(){
            using(var d=Dialog("内置制图依据与操作说明 · 本机检索",720,640)){
                var index=BuiltInKnowledge.Load();
                var files=index.Keys.ToArray();
                Sw.Require(files.Length>0,"未找到内置的制图知识，请重新解压完整工作台。");
                var menu=Ink.Combo(files.Select(Path.GetFileNameWithoutExtension).ToArray());menu.Dock=DockStyle.Top;
                var content=Ink.Input(true);content.Font=Ink.Face(10);content.ReadOnly=true;content.Dock=DockStyle.Fill;content.BackColor=Color.White;
                var articles=files.Select(f=>index[f].Replace("\r","").Replace("\n","\r\n")).ToArray();
                var strip=new Panel{Height=U(36),Dock=DockStyle.Top,Padding=new Padding(0,U(6),0,0)};
                var search=Ink.Input();search.Dock=DockStyle.Fill;search.MaxLength=64;
                var label=Ink.Label("检索全部资料",9,true,Ink.Dim);label.Width=U(100);label.Dock=DockStyle.Left;
                var clear=Ink.Button("清空",()=>search.Clear());clear.Width=U(65);clear.Dock=DockStyle.Right;
                strip.Controls.Add(search);strip.Controls.Add(clear);strip.Controls.Add(label);
                Action choose=()=>{
                    string query=search.Text.Trim();
                    menu.Enabled=query.Length==0;
                    if(query.Length==0)content.Text=articles[Math.Max(0,menu.SelectedIndex)];
                    else{
                        var result=new StringBuilder();
                        int hits=0;
                        for(int k=0;k<files.Length;k++){
                            var lines=articles[k].Split('\n').Where(s=>s.IndexOf(query,StringComparison.OrdinalIgnoreCase)>=0).ToArray();
                            if(lines.Length==0)continue;
                            hits+=lines.Length;
                            result.AppendLine("【"+Path.GetFileNameWithoutExtension(files[k])+"】");
                            foreach(var line in lines)result.AppendLine(line.Trim());
                            result.AppendLine();
                        }
                        content.Text=hits==0?"未找到相关条目。可试试“腰孔”“折弯”“压铆”或“孔表”。":
                            "命中 "+hits+" 行。清空关键词可返回章节。\r\n\r\n"+result;
                    }
                    content.Select(0,0);content.ScrollToCaret();
                };
                menu.SelectedIndexChanged+=delegate{choose();};search.TextChanged+=delegate{choose();};choose();
                d.KeyPreview=true;d.KeyDown+=delegate(object sender,KeyEventArgs e){
                    if(e.Control&&e.KeyCode==Keys.F){search.Focus();search.SelectAll();e.SuppressKeyPress=true;}
                };
                d.Padding=new Padding(U(15));d.Controls.Add(content);d.Controls.Add(strip);d.Controls.Add(menu);d.ShowDialog(this);
            }
        }
        void TableTemplate(){
            using(var d=new OpenFileDialog{Filter="材料明细表 (*.sldbomtbt)|*.sldbomtbt"}){
                if(d.ShowDialog(this)!=DialogResult.OK)return;
                prefs.AssemblyTable=d.FileName;SaveRules(true);LoadRuleFields();
            }
        }
        void BomLine(string text){bomLog.AppendText(text+"\r\n");SetStatus(text);bomLog.Update();}
        void ResolveAssembly(){
            var active=Current();bomLog.Clear();
            AssemblyResolver.Resolve(sw,active,BomLine);
            modelKey="?";
            InspectCurrent(true);
        }
        ModelDoc2 AssemblySource(){
            var current=Current();var source=Model(current);
            Sw.Require(source.GetType()==2,"请在 SW 打开装配体或其总图。");return source;
        }
        void Export(){
            var source=AssemblySource();
            SaveRules(false);
            string path=source.GetPathName();
            string dir=ExcelBom.DefaultFolder(prefs.OutputFolder,path);
            string name=Sw.SafeName(ExcelBom.DefaultName(path,source.GetTitle()));
            using(var dialog=new SaveFileDialog{Filter="Excel 工作簿 (*.xlsx)|*.xlsx",InitialDirectory=dir,FileName=Path.GetFileName(Sw.NextFile(dir,name,".xlsx")),OverwritePrompt=false,RestoreDirectory=true}){
                if(dialog.ShowDialog(this)!=DialogResult.OK)return;
                Sw.Require(!File.Exists(dialog.FileName),"为避免覆盖已有记录，请换用新文件名。");
                Go(3);bomLog.Clear();
                ExcelBom.Export(sw,source,dialog.FileName,BomLine,t=>BomLine("待核  "+t));
                BomLine("已保存  "+dialog.FileName);
            }
        }
        void BatchDialog() {
            var source=AssemblySource();
            var selected=Batch.SelectedParts(source);
            SaveRules(false);Go(3);bomLog.Clear();BomLine("核对组件与配置…");
            var parts=Batch.List(source,t=>BomLine("待核  "+t));
            Sw.Require(parts.Count>0,"没有可批量出图的已解析非标准零件。请检查配置和载入状态。");
            using(var form=Dialog("批量生成零件图",850,560)){
                form.MinimumSize=new Size(U(566),U(350));
                int matched=parts.Count(p=>selected.Contains(p.Key));
                var head=Ink.Label("已去重 "+parts.Count+" 项   ·   SW 预选匹配 "+matched+" 项\r\n后台按已保存版本出图，未保存的修改不包含在内。Ctrl / Shift 多选后点击「勾选高亮项」。",9,true);
                var rows=new ListView{View=System.Windows.Forms.View.Details,FullRowSelect=true,CheckBoxes=true,MultiSelect=true,HideSelection=false,
                    BorderStyle=BorderStyle.FixedSingle,BackColor=Color.White,ForeColor=Ink.Text,Font=Ink.Face(9),ShowItemToolTips=true};
                foreach(string column in new[]{"文件名","属性名称","图号","配置","数量","结果"})rows.Columns.Add(column);
                var results=new Dictionary<BatchItem,string>();
                var byId=new Dictionary<BatchItem,ListViewItem>();
                foreach(var item in parts){
                    var row=new ListViewItem(new[]{item.FileName,item.PropertyName,item.Number,item.Configuration,item.Quantity.ToString(),"待处理"}){Checked=selected.Contains(item.Key),Tag=item,ToolTipText=item.Path};
                    rows.Items.Add(row);byId.Add(item,row);
                }
                bool running=false,stop=false;
                bool bulk=false;
                Button start=null;
                Action count=()=>{if(!running&&!bulk){start.Text="生成已勾选 ("+rows.CheckedItems.Count+")";start.Enabled=rows.CheckedItems.Count>0;}};
                Action<bool,bool> mark=(highlighted,check)=>{
                    if(running)return;
                    bulk=true;rows.BeginUpdate();
                    try{foreach(ListViewItem row in rows.Items)if(!highlighted||row.Selected)row.Checked=check;}
                    finally{rows.EndUpdate();bulk=false;count();}
                };
                var toggle=Ink.Button("全选 / 取消",()=>mark(false,rows.CheckedItems.Count!=rows.Items.Count));
                var markRows=Ink.Button("勾选高亮项",()=>mark(true,true));
                var unmark=Ink.Button("取消高亮勾选",()=>mark(true,false));
                var done=Ink.Button("关闭",()=>{if(!running)form.Close();});
                start=Ink.Button("生成选中项",()=>{
                    if(running){stop=true;start.Text="完成本件后停止";return;}
                    var selection=rows.CheckedItems.Cast<ListViewItem>().Select(r=>(BatchItem)r.Tag).ToArray();
                    if(selection.Length==0)return;
                    running=true;stop=false;markRows.Enabled=unmark.Enabled=toggle.Enabled=done.Enabled=rows.Enabled=false;start.Text="停止后续出图";
                    try{
                        if(sw.ActiveDoc!=source)Sw.Activate(sw,source);
                        Batch.Generate(sw,source,selection,prefs,t=>{head.Text=t;head.Update();},
                        (item,report,err)=>{
                            var row=byId[item];string note=err;
                            if(report!=null){
                                results[item]=report.FilePath;
                                row.SubItems[5].Text=!string.IsNullOrWhiteSpace(err)?"核验失败":"已出图";
                                note=report.FilePath+(String.IsNullOrEmpty(err)?"":"\r\n"+err);
                            }else row.SubItems[5].Text="未生成";
                            row.ToolTipText=item.Path+"\r\n"+note;BomLine(item.FileName+"   "+row.SubItems[5].Text+"\r\n"+note);
                            row.EnsureVisible();form.Update();
                        },()=>{Application.DoEvents();return stop;});
                        head.Text="已生成 "+results.Count+" 张。双击结果行可打开图纸，详细记录见明细页。";
                    }catch(Exception ex){MessageBox.Show(form,ex.Message,"批量出图");}
                    finally{running=false;markRows.Enabled=unmark.Enabled=toggle.Enabled=done.Enabled=rows.Enabled=true;count();}
                },true);
                rows.ItemChecked+=delegate{count();};
                form.Shown+=delegate{count();var first=rows.CheckedItems.Cast<ListViewItem>().FirstOrDefault();if(first!=null)first.EnsureVisible();};
                rows.DoubleClick+=delegate{
                    if(running||rows.SelectedItems.Count==0)return;
                    string output;if(results.TryGetValue((BatchItem)rows.SelectedItems[0].Tag,out output))try{Open(output);}catch(Exception ex){MessageBox.Show(form,ex.Message);}
                };
                form.FormClosing+=(s,e)=>{if(running){e.Cancel=true;stop=true;}};
                Action arrange=()=>{
                    int width=form.ClientSize.Width-U(30),height=form.ClientSize.Height;
                    head.SetBounds(U(15),U(10),width,U(45));rows.SetBounds(U(15),U(63),width,height-U(135));
                    float[] frac={.29f,.19f,.16f,.15f,.08f,.13f};
                    for(int i=0;i<6;i++)rows.Columns[i].Width=(int)((width-U(24))*frac[i]);
                    int y=height-U(55),h=U(38);
                    toggle.SetBounds(U(15),y,U(88),h);markRows.SetBounds(U(109),y,U(92),h);unmark.SetBounds(U(207),y,U(100),h);
                    done.SetBounds(width-U(202),y,U(65),h);start.SetBounds(width-U(131),y,U(146),h);
                };
                form.Controls.AddRange(new Control[]{head,rows,toggle,markRows,unmark,done,start});form.Resize+=delegate{arrange();};arrange();form.ShowDialog(this);
            }
        }
    }
}