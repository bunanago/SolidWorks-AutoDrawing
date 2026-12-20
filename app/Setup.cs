using System;
using System.Reflection;
using System.Security.Principal;
using System.Windows.Forms;
using Microsoft.Win32;
using SwDesk;
using Application=System.Windows.Forms.Application;
using MessageBox=System.Windows.Forms.MessageBox;
class Setup
{
    const string GuidKey="{"+Addin.ID+"}";
    const string Alias="SwDesk.DrawingWorkbench";
    const string AddinPath=@"SOFTWARE\SolidWorks\Addins\"+GuidKey;
    const string Startup=@"SOFTWARE\SolidWorks\AddInsStartup\"+GuidKey;
    const string Cmd=@"SOFTWARE\Classes\CLSID\"+GuidKey;
    const string Ident=@"SOFTWARE\Classes\"+Alias;
    static readonly Assembly library=typeof(Addin).Assembly;
    static readonly string FileName=library.Location;
    static readonly string Version=library.GetName().Version.ToString();
    static readonly string UriName=library.CodeBase;
    static readonly bool Admin=new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator);
    static string previous;
    // An upgrade may transfer only our own coherent set of registered entries.
    static void Upgrade(){
        string pf=System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),"SwDesk")+System.IO.Path.DirectorySeparatorChar;
        if(!Admin||!FileName.StartsWith(pf,StringComparison.OrdinalIgnoreCase))throw new InvalidOperationException("安装目录或权限不正确。");
        using(var cls=Registry.LocalMachine.OpenSubKey(Cmd))
        using(var prog=Registry.LocalMachine.OpenSubKey(Ident))
        using(var add=Registry.LocalMachine.OpenSubKey(AddinPath)){
            if(cls!=null&&prog!=null&&add!=null){
                string owner=cls.GetValue("SwDeskOwner") as string;
                if(!String.IsNullOrWhiteSpace(owner)&&Sw.Eq(prog.GetValue("SwDeskOwner") as string,owner)
                   &&Sw.Eq(add.GetValue("SwDeskOwner") as string,owner)&&Sw.Eq(cls.GetValue("") as string,typeof(Addin).FullName)
                   &&Sw.Eq(prog.GetValue("") as string,typeof(Addin).FullName)&&Sw.Eq(add.GetValue("Title") as string,"出图工作台"))previous=owner;
            }
        }
        Register(false);
    }
    static void Guard(RegistryKey h,string key){
        using(var k=h.OpenSubKey(key)){
            if(k==null)return;
            if(!String.IsNullOrEmpty(previous)&&Sw.Eq(k.GetValue("SwDeskOwner") as string,previous))return;
            if(!Sw.Eq(k.GetValue("SwDeskOwner") as string,FileName))
                throw new InvalidOperationException("已有另一位置的工作台或同标识插件。请使用原位置的安装程序核实后再操作。");
        }
    }
    static void Create(RegistryKey h,string path,Action<RegistryKey> body) {
        Guard(h,path);
        using(var k=h.CreateSubKey(path)){
            k.SetValue("SwDeskOwner",FileName);
            body(k);
        }
    }
    static void Entry(RegistryKey i) {
        i.SetValue("Class",typeof(Addin).FullName);i.SetValue("Assembly",library.FullName);
        i.SetValue("RuntimeVersion",library.ImageRuntimeVersion);i.SetValue("CodeBase",UriName);
    }
    static void Register(bool automatic){
        if(!Admin)throw new InvalidOperationException("注册到 SW 插件列表需要管理员权限。请由管理员右键启动插件管理。日常免安装使用可直接运行出图工作台。");
        RegistryKey h=Registry.LocalMachine;
        if(FileName.StartsWith(@"\\",StringComparison.Ordinal))throw new InvalidOperationException("请先解压到本机受信任目录。");
        foreach(var name in new[]{Cmd,Ident,AddinPath})Guard(h,name);
        if(automatic)Guard(Registry.CurrentUser,Startup);
        Create(h,Cmd,k=>{
            k.SetValue("",typeof(Addin).FullName);
            using(var info=k.CreateSubKey("InprocServer32")){
                info.SetValue("","mscoree.dll");info.SetValue("ThreadingModel","Both");Entry(info);
                using(var version=info.CreateSubKey(Version))Entry(version);
            }
            using(var prog=k.CreateSubKey("ProgId"))prog.SetValue("",Alias);
            using(var cat=k.CreateSubKey(@"Implemented Categories\{62C8FE65-4EBB-45E7-B440-6E39B2CDBF29}")){}
        });
        Create(h,Ident,k=>{
            k.SetValue("",typeof(Addin).FullName);
            using(var id=k.CreateSubKey("CLSID"))id.SetValue("",GuidKey);
        });
        Create(h,AddinPath,k=>{
            k.SetValue("",0,RegistryValueKind.DWord);k.SetValue("Title","出图工作台");
            k.SetValue("Description","成形零件图、焊接装配图、尺寸复核与 Excel 明细表");
        });
        if(automatic)Create(Registry.CurrentUser,Startup,k=>k.SetValue("",1,RegistryValueKind.DWord));
    }
    static bool OwnStartup(){
        using(var entry=Registry.CurrentUser.OpenSubKey(Startup))
            return entry!=null&&Sw.Eq(entry.GetValue("SwDeskOwner") as string,FileName);
    }
    static void Unreg(){
        bool automatic=OwnStartup();
        RegistryKey h=Registry.LocalMachine;
        if(!Admin)throw new InvalidOperationException("全机安装需以管理员身份移除。");
        foreach(var name in new[]{Cmd,Ident,AddinPath})Guard(h,name);
        if(automatic)Guard(Registry.CurrentUser,Startup);
        foreach(var name in new[]{Cmd,Ident,AddinPath})h.DeleteSubKeyTree(name,false);
        if(automatic)Registry.CurrentUser.DeleteSubKeyTree(Startup,false);
    }
    static void Guided(){
        Application.EnableVisualStyles();Application.SetCompatibleTextRenderingDefault(false);
        using(var window=CreateDialog())Application.Run(window);
    }
    internal static Form CreateDialog(){
        var window=new Form{Text="出图工作台 · 插件管理",StartPosition=FormStartPosition.CenterScreen,MaximizeBox=false,FormBorderStyle=FormBorderStyle.FixedDialog};
        window.Icon=System.Drawing.Icon.ExtractAssociatedIcon(Application.ExecutablePath);
        window.Font=new System.Drawing.Font("Microsoft YaHei UI",9);
        window.AutoScaleMode=AutoScaleMode.Font;
        window.ClientSize=new System.Drawing.Size(474,310);
        var info=new Label{Text="免安装使用可直接运行“出图工作台”。本页用于将插件登记在本机 SOLIDWORKS 的插件列表中。请将完整程序放在本机受信任的固定目录，注册后不要移动。",Left=21,Top=17,Width=433,Height=69};
        var startup=new CheckBox{Text="当前安装账号下次启动 SW 时自动加载插件",Checked=true,Left=21,Top=87,Width=435,Height=29};
        var status=new Label{Left=21,Top=188,Width=431,Height=52,Text=Admin?"已具备管理员权限。":"注册与移除需要管理员权限，免安装使用无需注册。"};
        var location=new TextBox{Text=FileName,ReadOnly=true,Multiline=true,Left=21,Top=242,Width=432,Height=48,ScrollBars=ScrollBars.Vertical};
        window.Controls.AddRange(new Control[]{info,startup,status,location});
        var add=new Button{Left=21,Top=130,Width=224,Height=41,Text="注册到 SW 插件列表",Enabled=Admin};
        var remove=new Button{Left=254,Top=130,Width=199,Height=41,Text="移除此位置的插件",Enabled=Admin};
        window.Controls.Add(add);window.Controls.Add(remove);
        add.Click+=delegate{
            try{
                Register(startup.Checked);
                status.Text=startup.Checked?"已登记自动加载。打开 SW，在“工具 → 插件”确认出图工作台的“启动”列已勾选。":"已注册。需要自动加载时，在 SW 的“工具 → 插件”中勾选出图工作台的“启动”列。";
            }catch(Exception ex){MessageBox.Show(window,ex.Message,"出图工作台");}
        };
        remove.Click+=delegate{
            if(MessageBox.Show(window,"确认移除此位置的插件注册项？保留所有图纸和本机规则。","移除插件",MessageBoxButtons.YesNo,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return;
            try{
                Unreg();
                status.Text="已移除本目录的注册项。已加载插件将在退出 SW 后卸载。";
            }catch(Exception ex){MessageBox.Show(window,ex.Message,"出图工作台");}
        };
        return window;
    }
    [STAThread] static int Main(string[] args){
        if(args.Length==1&&args[0]=="--install-native"){try{Upgrade();return 0;}catch(Exception){return 22;}}
        try{Guided();return 0;}
        catch(Exception ex){MessageBox.Show(ex.Message,"出图工作台");return 1;}
    }
}