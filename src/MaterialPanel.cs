using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows.Forms;
using System.Xml;
using SolidWorks.Interop.sldworks;
using Button=System.Windows.Forms.Button;
using Label=System.Windows.Forms.Label;
using Path=System.IO.Path;
using Environment=System.Environment;

namespace SwDesk
{
    internal sealed class MaterialItem
    {
        internal string Name,Category,Database;
        internal string Library {get{return Path.GetFileNameWithoutExtension(Database);}}
        public override string ToString(){return Name+"   ·   "+Category+"   ·   "+Library;}
        internal string Key {get{return Convert.ToBase64String(Encoding.UTF8.GetBytes(Database+"\n"+Name));}}
    }

    internal static class NativeMaterials
    {
        internal static List<MaterialItem> Read(string path)
        {
            Sw.Require(Path.GetExtension(path).Equals(".sldmat",StringComparison.OrdinalIgnoreCase),"材料库格式应为 .sldmat。");
            var result=new List<MaterialItem>();
            var settings=new XmlReaderSettings{DtdProcessing=DtdProcessing.Prohibit,XmlResolver=null,
                IgnoreComments=true,IgnoreWhitespace=true,MaxCharactersInDocument=64L*1024*1024};
            using(var stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite))
            using(var reader=XmlReader.Create(stream,settings)){
                string category="";int level=-1;
                while(reader.Read()){
                    if(reader.NodeType==XmlNodeType.EndElement&&reader.Depth==level){category="";level=-1;}
                    if(reader.NodeType!=XmlNodeType.Element)continue;
                    if(reader.LocalName=="classification"&&!reader.IsEmptyElement){
                        category=reader.GetAttribute("name")??"";level=reader.Depth;
                    }
                    if(reader.LocalName!="material"||level<0||reader.Depth!=level+1)continue;
                    string name=reader.GetAttribute("name");
                    if(String.IsNullOrWhiteSpace(name))continue;
                    result.Add(new MaterialItem{Name=name,Category=category,Database=path});
                }
            }
            return result;
        }

        internal static List<MaterialItem> Load(SldWorks app,Action<string> warn)
        {
            var result=new List<MaterialItem>();
            foreach(string file in Sw.Items(app.GetMaterialDatabases()).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase)){
                try{
                    var entries=Read(file);
                    // SW assigns by name, without a category discriminator.
                    foreach(var group in entries.GroupBy(x=>x.Name,StringComparer.OrdinalIgnoreCase)){
                        if(group.Count()==1)result.Add(group.First());
                        else if(warn!=null)warn(Path.GetFileName(file)+" 内存在同名材料，已跳过 "+group.Key);
                    }
                }catch(Exception e){
                    if(!(e is IOException||e is UnauthorizedAccessException||e is XmlException||e is InvalidOperationException||e is ArgumentException))throw;
                    if(warn!=null)warn("未读取 "+Path.GetFileName(file)+" · "+e.Message);
                }
            }
            return result;
        }
        static string Actual(ModelDoc2 model,string config,out string database)
        {
            string key=model.GetConfigurationCount()==1?"":config;
            return ((PartDoc)model).GetMaterialPropertyName2(key,out database)??"";
        }
        // Read the selection again at click time. The document active in a separate
        // part window can be on a different configuration from this occurrence.
        static string Target(ModelDoc2 host,out ModelDoc2 part,out string config,out string title)
        {
            part=null;config=title="";
            if(host==null)return "请打开零件或装配体";
            if(host.GetType()==1){
                part=host;config=Sw.Config(host);title=host.GetTitle();
            }else if(host.GetType()==2){
                var assembly=(AssemblyDoc)host;
                var edit=assembly.IGetEditTarget2();
                var sel=host.SelectionManager as SelectionMgr;
                int count=sel==null?0:sel.GetSelectedObjectCount2(-1);
                Component2 chosen=edit!=null&&edit!=host?assembly.GetEditTargetComponent():null;
                for(int i=1;i<=count;i++){
                    var owner=Batch.SelectionOwner(sel,i);
                    if(owner==null)return "请选择零件或它的面、边";
                    if(chosen!=null && chosen!=owner)return "一次请选择一个零件";
                    chosen=owner;
                }
                if(chosen==null)return "请在装配体中选择零件或它的面";
                if(!Properties.Resolved(chosen.GetSuppression2())||chosen.IsSpeedPak)
                    return "请先在 SW 中将该零件设为还原状态";
                part=chosen.GetModelDoc2() as ModelDoc2;
                if(part==null||part.GetType()!=1)return "请选中具体零件，不能选整个子装配体";
                if(edit!=null&&edit!=host&&edit!=part)return "请先退出其他组件的编辑";
                config=chosen.ReferencedConfiguration;
                title=chosen.Name2;
            }else return "请打开零件或装配体";
            if(String.IsNullOrWhiteSpace(config)||part.GetConfigurationByName(config)==null)
                return "无法确认该零件的配置";
            return null;
        }
        internal static string Current(ModelDoc2 host)
        {
            ModelDoc2 part;string config,title,database;
            string error=Target(host,out part,out config,out title);
            if(error!=null)return error;
            string name=Actual(part,config,out database);
            return title+" ["+config+"]\r\n"+(String.IsNullOrWhiteSpace(name)?"未设置零件材料":name);
        }
        internal static bool MatchDatabase(string path,string actual)
        {
            if(String.IsNullOrWhiteSpace(actual))return false;
            if(Path.IsPathRooted(actual))return Sw.Eq(Path.GetFullPath(path),Path.GetFullPath(actual));
            return Sw.Eq(Path.GetFileName(path),actual)||Sw.Eq(Path.GetFileNameWithoutExtension(path),actual);
        }
        internal static string Apply(SldWorks app,MaterialItem item)
        {
            Sw.Require(item!=null&&!String.IsNullOrWhiteSpace(item.Name)&&!String.IsNullOrWhiteSpace(item.Database),"请从材料库选择材料。");
            Sw.Require(File.Exists(item.Database),"材料库已不可用，请刷新列表。");
            var host=app.ActiveDoc as ModelDoc2;
            ModelDoc2 model;string config,title,db;
            string error=Target(host,out model,out config,out title);
            Sw.Require(error==null,error);
            Sw.Require(!model.IsOpenedReadOnly()&&!model.IsOpenedViewOnly()&&!host.IsOpenedViewOnly(),"该零件只读或仅供查看。");
            Sw.Require(host.GetActiveSketch2()==null&&model.GetActiveSketch2()==null,"请先结束草图编辑。");
            string before=Actual(model,config,out db);
            if(Sw.Eq(before,item.Name)&&MatchDatabase(item.Database,db))return before;
            Sw.Require(app.ActiveDoc==host,"当前文档已切换，请重新选择。");
            ((PartDoc)model).SetMaterialPropertyName2(config,item.Database,item.Name);
            string read=Actual(model,config,out db);
            Sw.Require(Sw.Eq(read,item.Name)&&MatchDatabase(item.Database,db),
                "材料回读不一致，请核对 "+title+" ["+config+"]。实读 "+read+" · "+db+"，未保存零件。");
            host.GraphicsRedraw2();
            return read;
        }
    }

    public sealed partial class Workbench
    {
        readonly Button[] materialQuick=new Button[3],materialPin=new Button[3];
        readonly string[] materialKeys=new string[3];
        readonly Label materialState=Ink.Label("",9,true,Ink.Navy);
        readonly Label materialCount=Ink.Label("",8.5f,false,Ink.Dim);
        readonly TextBox materialSearch=Ink.Input();
        readonly ListBox materialList=new ListBox{IntegralHeight=false,BorderStyle=BorderStyle.FixedSingle,
            HorizontalScrollbar=true,Font=Ink.Face(9),ForeColor=Ink.Text};
        List<MaterialItem> materials=new List<MaterialItem>();
        Button applyMaterial;
        static string MaterialPath {get{return Path.Combine(RuleBook.Home,"materials.txt");}}
        MaterialItem Favorite(int i){return materials.FirstOrDefault(x=>x.Key==materialKeys[i]);}
        void ShowMaterialPins()
        {
            for(int i=0;i<3;i++){
                var item=Favorite(i);
                var button=materialQuick[i];
                button.Enabled=item!=null;
                button.Text=item==null?"常用 "+(i+1):item.Name;
                tips.SetToolTip(button,item==null?"从下方列表选中材料后设置":item.ToString());
            }
        }
        void PinMaterial(int i)
        {
            var item=materialList.SelectedItem as MaterialItem;
            if(item==null)return;
            string[] changed=(string[])materialKeys.Clone();
            changed[i]=item.Key;
            Directory.CreateDirectory(RuleBook.Home);
            File.WriteAllLines(MaterialPath,changed,Encoding.UTF8);
            changed.CopyTo(materialKeys,0);ShowMaterialPins();
            SetStatus("常用 "+(i+1)+" 已设置 · "+item.Name);
        }
        void MaterialTarget(ModelDoc2 doc)
        {
            string text=NativeMaterials.Current(doc);
            if(materialState.Text==text)return;
            materialState.Text=text;
            tips.SetToolTip(materialState,text);
        }
        void UseMaterial(MaterialItem item)
        {
            string name=NativeMaterials.Apply(Attach(),item);
            modelKey="?";previewKey="";MaterialTarget(sw.ActiveDoc as ModelDoc2);
            if(((ModelDoc2)sw.ActiveDoc).GetType()==1)InspectCurrent(false);
            SetStatus("已应用 "+name+" · 零件未自动保存");
        }
        void ChooseMaterial()
        {
            var item=materialList.SelectedItem as MaterialItem;
            applyMaterial.Enabled=item!=null;
            foreach(Button button in materialPin)button.Enabled=item!=null;
            tips.SetToolTip(materialList,item==null?"":item.ToString());
        }
        void FilterMaterials()
        {
            string query=materialSearch.Text.Trim();
            materialList.BeginUpdate();
            try{
                materialList.Items.Clear();
                foreach(var item in materials)
                    if(query.Length==0||item.ToString().IndexOf(query,StringComparison.OrdinalIgnoreCase)>=0)materialList.Items.Add(item);
            }finally{materialList.EndUpdate();}
            materialCount.Text=materialList.Items.Count+" 项   ·   材料名称 / 类别 / 材料库";
            ChooseMaterial();
        }
        void ReloadMaterials()
        {
            var app=Attach();
            var errors=new List<string>();
            materials=NativeMaterials.Load(app,errors.Add);
            ShowMaterialPins();FilterMaterials();MaterialTarget(app.ActiveDoc as ModelDoc2);
            if(errors.Count>0)SetStatus(errors[0],true);
            else if(materials.Count==0)SetStatus("未找到材料，请检查 SW 材料库文件位置。",true);
            else SetStatus("已读取 "+materials.Select(v=>v.Database).Distinct().Count()+" 个 SW 材料库");
        }
        void EnterMaterials()
        {
            if(sw==null){materialState.Text="连接 SW 后点击刷新";return;}
            Job(()=>{if(materials.Count==0)ReloadMaterials();else MaterialTarget(sw.ActiveDoc as ModelDoc2);});
        }
        Panel MaterialRow(Button[] buttons)
        {
            var row=new Panel();
            row.Controls.AddRange(buttons);
            row.Resize+=delegate{
                int gap=U(5),w=Math.Max(3,row.Width-2*gap);
                for(int i=0;i<3;i++)buttons[i].SetBounds(w*i/3+i*gap,0,w*(i+1)/3-w*i/3,row.Height);
            };
            return row;
        }
        void BuildMaterials(Stack page)
        {
            for(int i=0;i<3;i++){
                int index=i;
                materialQuick[i]=Ink.Button("",()=>Job(()=>UseMaterial(Favorite(index))));
                materialQuick[i].AutoEllipsis=true;
                materialPin[i]=Ink.Button("常用 "+(i+1),()=>Job(()=>PinMaterial(index)));
                materialPin[i].AccessibleName="设为常用 "+(i+1);
            }
            applyMaterial=Ink.Button("应用到当前配置",()=>Job(()=>UseMaterial(materialList.SelectedItem as MaterialItem)),true);
            page.Caption("常用材料   ·   点击直接应用");
            page.Row(40,MaterialRow(materialQuick),4);
            page.Row(42,materialState,2);
            page.Detail("装配体中选一个零件或面。同一零件的同配置实例共用材料，请自行保存。",40);
            page.Caption("本机材料库   ·   搜索名称或类别");
            page.Pair(29,materialSearch,Ink.Button("刷新",()=>Job(ReloadMaterials)),.74f,2);
            page.Row(21,materialCount,3);
            page.Row(172,materialList);
            page.Row(41,applyMaterial);
            page.Caption("将所选材料设为");
            page.Row(33,MaterialRow(materialPin));
            materialSearch.AccessibleName="搜索材料名称或类别";
            materialSearch.TextChanged+=delegate{FilterMaterials();};
            materialList.SelectedIndexChanged+=delegate{ChooseMaterial();};
            try{
                if(File.Exists(MaterialPath))File.ReadAllLines(MaterialPath,Encoding.UTF8).Take(3).ToArray().CopyTo(materialKeys,0);
            }catch(IOException){materialState.Text="常用材料暂时无法读取";}
            catch(UnauthorizedAccessException){materialState.Text="无权读取常用材料设置";}
            FilterMaterials();ShowMaterialPins();
        }
    }
}
