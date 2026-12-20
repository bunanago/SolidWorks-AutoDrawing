using System;
using System.Linq;
using System.Drawing;
using System.IO;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swpublished;
using Path=System.IO.Path;
using Application=System.Windows.Forms.Application;
using MessageBox=System.Windows.Forms.MessageBox;

[assembly:ComVisible(false)]
[assembly:System.Runtime.CompilerServices.InternalsVisibleTo("Checks")]
[assembly:System.Runtime.CompilerServices.InternalsVisibleTo("PaneTrial")]
[assembly:System.Reflection.AssemblyVersion("1.0.0.0")]
[assembly:System.Reflection.AssemblyFileVersion("1.2.3.0")]
[assembly:System.Reflection.AssemblyTitle("SW 自动出图工作台")]

namespace SwDesk
{
    public static class Desktop
    {
        public static SldWorks Connect(bool launch) {
            SldWorks attached=SwConnection.Existing();
            if(attached!=null){Compatibility.Check(attached);return attached;}
            if(!launch)return null;
            return SwConnection.ConnectOrStart();
        }
        public static Form Window(SldWorks app){
            var panel=new Workbench(app,false){Dock=DockStyle.Fill};
            float scale=1;
            using(var g=panel.CreateGraphics())scale=g.DpiX/96f;
            var form=new Form{
                Text="自动出图工作台   ·   SOLIDWORKS",
                Icon=System.Drawing.Icon.ExtractAssociatedIcon(Application.ExecutablePath),
                AutoScaleMode=AutoScaleMode.None,
                StartPosition=FormStartPosition.CenterScreen,
                ClientSize=new Size((int)(416*scale),Math.Min((int)(786*scale),Screen.PrimaryScreen.WorkingArea.Height-85)),
                MinimumSize=new Size((int)(300*scale),(int)(400*scale))};
            form.Controls.Add(panel);
            form.FormClosing+=(s,e)=>{if(panel.Busy)e.Cancel=true;};
            form.Shown+=delegate{panel.ActivatePane();};
            form.Activated+=delegate{panel.ActivatePane();};
            return form;
        }
        public static void Run(bool standalone){
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            bool first,editionFirst;
            const string conflict="已打开另一种版本的出图工作台。请先关闭现有工作台或卸载当前已加载的工作台插件，再启动所选版本。";
            string edition=RuleAssistant.OfflineOnly?"Offline":"Online";
            using(var signal=new System.Threading.EventWaitHandle(false,System.Threading.EventResetMode.AutoReset,
                    @"Local\SwDesk.1.F242C2C0-2A32-48F7-8484-6049AF6B6359",out first))
            using(var marker=new System.Threading.EventWaitHandle(false,System.Threading.EventResetMode.AutoReset,
                    @"Local\SwDesk.1.F242C2C0-2A32-48F7-8484-6049AF6B6359."+edition,out editionFirst)){
                if(!first){
                    if(editionFirst)MessageBox.Show(conflict,"工作台版本不同",MessageBoxButtons.OK,MessageBoxIcon.Information);
                    else signal.Set();
                    return;
                }
                SldWorks app=null;
                string diagnostic=null;
                try{app=Connect(SwConnection.HasSession());}catch(Exception e){diagnostic=e.Message;}
                using(var wake=new Timer{Interval=400}){
                    if(app!=null){
                        try {
                            var installed=app.GetAddInObject("SwDesk.DrawingWorkbench") as IWorkbenchApi;
                            if(installed!=null){
                                if(installed.Offline()!=RuleAssistant.OfflineOnly){
                                    MessageBox.Show(conflict,"工作台版本不同",MessageBoxButtons.OK,MessageBoxIcon.Information);return;
                                }
                                if(installed.Show())return;
                            }
                        }catch(COMException){}catch(InvalidCastException){}
                    }
                    if(app!=null&&!standalone){
                        SessionPane pane=null;
                        try{pane=new SessionPane(app);}catch(Exception e){diagnostic="已切换至独立版。"+e.Message;}
                        if(pane!=null)using(pane){
                            wake.Tick+=delegate{if(signal.WaitOne(0))pane.Activate();};wake.Start();
                            Application.Run(pane);return;
                        }
                    }
                    using(var form=Window(app)){
                        if(!string.IsNullOrEmpty(diagnostic))
                            ((Workbench)form.Controls[0]).Diagnostic(diagnostic);
                        wake.Tick+=delegate{
                            if(!signal.WaitOne(0))return;
                            if(form.WindowState==FormWindowState.Minimized)form.WindowState=FormWindowState.Normal;
                            form.Activate();
                        };wake.Start();
                        Application.Run(form);
                    }
                }
            }
        }
        public static string[] Icons(string folder,bool create){
            int[] sizes={20,32,40,64,96,128};
            string[] files=sizes.Select(n=>Path.Combine(folder,"panel_"+n+".png")).ToArray();
            if(!create)return files;
            Directory.CreateDirectory(folder);
            for(int i=0;i<files.Length;i++){
                int n=sizes[i];
                using(var pix=new Bitmap(n,n,System.Drawing.Imaging.PixelFormat.Format24bppRgb))
                using(var g=Graphics.FromImage(pix)){
                    g.Clear(Color.White);
                    Ink.Logo(g,0,0,n,Ink.Blue,Ink.Green);
                    pix.Save(files[i],System.Drawing.Imaging.ImageFormat.Png);
                }
            }
            using(var bmp=new Bitmap(16,18,System.Drawing.Imaging.PixelFormat.Format24bppRgb))
            using(var g=Graphics.FromImage(bmp)){
                g.Clear(Color.White);Ink.Logo(g,0,1,16,Ink.Blue,Ink.Green);
                bmp.Save(Path.Combine(folder,"panel.bmp"),System.Drawing.Imaging.ImageFormat.Bmp);
            }
            WriteIcon(Path.Combine(folder,"workbench.ico"));
            return files;
        }
        static void WriteIcon(string path){
            // Multi-resolution, uncompressed 32-bit DIBs for the .NET Framework compiler.
            var sizes=new[]{16,24,32,48,64,128};
            using(var w=new BinaryWriter(File.Create(path))){
                w.Write((ushort)0);w.Write((ushort)1);w.Write((ushort)sizes.Length);
                int offset=6+16*sizes.Length;
                foreach(int n in sizes){
                    int size=40+4*n*n+4*((n+31)/32)*n;
                    w.Write((byte)n);w.Write((byte)n);w.Write((ushort)0);
                    w.Write((ushort)1);w.Write((ushort)32);w.Write(size);w.Write(offset);offset+=size;
                }
                foreach(int n in sizes)using(var b=new Bitmap(n,n)){
                    using(var g=Graphics.FromImage(b)){
                        g.Clear(Ink.Navy);
                        Ink.Logo(g,0,0,n,Color.White,Color.FromArgb(104,230,201));
                    }
                    w.Write(40);w.Write(n);w.Write(n*2);w.Write((ushort)1);w.Write((ushort)32);
                    w.Write(0);w.Write(4*n*n);w.Write(new byte[16]);
                    for(int y=n-1;y>=0;y--)for(int x=0;x<n;x++)w.Write(b.GetPixel(x,y).ToArgb());
                    w.Write(new byte[4*((n+31)/32)*n]);
                }
            }
        }
        internal static TaskpaneView CreateTab(SldWorks app){
            var folder=Path.Combine(Path.GetDirectoryName(typeof(Addin).Assembly.Location),"assets");
            var paths=Icons(folder,false);
            TaskpaneView result=null;
            if(paths.All(File.Exists))try{result=app.CreateTaskpaneView3(paths,"自动出图工作台");}catch(COMException){}
            if(result==null){
                string bmp=Path.Combine(folder,"panel.bmp");
                result=app.CreateTaskpaneView2(File.Exists(bmp)?bmp:"","自动出图工作台");
            }
            Sw.Require(result!=null,"任务窗格创建失败。");
            return result;
        }
    }

    [ComVisible(true),Guid("C6EB731D-3E2C-404F-82DD-CFDCC4E17308"),InterfaceType(ComInterfaceType.InterfaceIsIDispatch)]
    public interface IWorkbenchApi{
        [DispId(1)] string Version();
        [DispId(2)] bool Show();
        [DispId(3)] string InspectActive();
        [DispId(4)] bool Offline();
    }

    [ComVisible(true),Guid(Addin.ID),ProgId("SwDesk.DrawingWorkbench"),ClassInterface(ClassInterfaceType.None)]
    [ComDefaultInterface(typeof(IWorkbenchApi))]
    public sealed class Addin:ISwAddin,IWorkbenchApi
    {
        public const string ID="F242C2C0-2A32-48F7-8484-6049AF6B6359";
        TaskpaneView view;
        SldWorks app;
        Workbench panel;
        Timer layout;
        public string Version(){return typeof(Addin).Assembly.GetName().Version.ToString();}
        public bool Show(){return view!=null&&view.ShowView();}
        public bool Offline(){return RuleAssistant.OfflineOnly;}
        public string InspectActive(){
            if(app==null||panel==null||panel.Busy)return "BUSY";
            var doc=app.ActiveDoc as ModelDoc2;
            if(doc==null)return "EMPTY";
            if(doc.GetType()!=3)return doc.GetType()==2?"ASSEMBLY":"PART";
            var r=Audit.Recheck(doc,null);
            return r.Views+"|"+r.Dimensions+"|"+r.Issues.Count;
        }
        internal static Workbench NewPanel(SldWorks app,TaskpaneView target) {
            var item=new Workbench(app,true);
            try{
                item.CreateControl();
                Sw.Require(target.DisplayWindowFromHandlex64(item.Handle.ToInt64()),"无法把工作台嵌入 SW 任务窗格。");
                item.Visible=true;
                return item;
            }catch{item.Dispose();throw;}
        }
        public bool ConnectToSW(object ThisSW,int cookie){
            try{
                app=(SldWorks)ThisSW;
                Compatibility.Check(app);
                if(!app.SetAddinCallbackInfo2(0,this,cookie))throw new InvalidOperationException("SW 未接受插件回调。");
                if(System.Environment.GetEnvironmentVariable("SWDESK_DRAWING_WORKER")=="1"){
                    // The dedicated desktop does not need a task pane.
                    return true;
                }
                view=Desktop.CreateTab(app);
                panel=NewPanel(app,view);
                int pid=app.GetProcessID();
                layout=new Timer{Interval=400};
                int showAttempts=0;bool displayed=false;
                layout.Tick+=delegate{
                    if(panel==null||panel.Busy)return;
                    if(!displayed&&showAttempts++<8&&view!=null){
                        try{displayed=view.ShowView();}catch(COMException){}
                    }
                    PaneLayout.Fit(panel,pid);
                };layout.Start();
                return true;
            }catch(Exception ex){
                DisconnectFromSW();
                try{
                    Directory.CreateDirectory(RuleBook.Home);
                    File.WriteAllText(Path.Combine(RuleBook.Home,"plugin-startup.txt"),
                        DateTime.Now.ToString("s",CultureInfo.InvariantCulture)+" "+ex.GetType().Name+" "+ex.Message);
                }catch(Exception){}
                return false;
            }
        }
        public bool DisconnectFromSW(){
            if(panel!=null&&panel.Busy)return false;
            if(layout!=null){layout.Stop();layout.Dispose();layout=null;}
            if(view!=null){try{view.DeleteView();}catch(COMException){}view=null;}
            if(panel!=null){try{panel.Dispose();}catch(Exception){}panel=null;}
            app=null;return true;
        }
    }
}
