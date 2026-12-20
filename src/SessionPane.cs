using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using SolidWorks.Interop.sldworks;
using Timer=System.Windows.Forms.Timer;

namespace SwDesk
{
    // DisplayWindowFromHandlex64 creates the parent. The returned child can retain
    // its original 150x150 size in SW 2022 until the task pane is manually resized.
    internal static class PaneLayout
    {
        [DllImport("user32.dll")] static extern IntPtr GetParent(IntPtr window);
        [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr window,out int pid);
        [StructLayout(LayoutKind.Sequential)] struct Rect {internal int l,t,r,b;}
        [DllImport("user32.dll")] static extern bool GetClientRect(IntPtr window,out Rect rect);
        internal static bool Fit(Workbench panel,int swPid) {
            if(panel==null||panel.IsDisposed||!panel.IsHandleCreated)return false;
            IntPtr parent=GetParent(panel.Handle);
            if(parent==IntPtr.Zero)return false;
            int pid;
            if(GetWindowThreadProcessId(parent,out pid)==0||pid!=swPid)return false;
            Rect box;
            if(!GetClientRect(parent,out box))return false;
            var available=Rectangle.FromLTRB(box.l,box.t,box.r,box.b);
            if(available.Width>=90&&available.Height>=100&&panel.Bounds!=available)
                panel.Bounds=available;
            return true;
        }
    }

    // No COM registration or system changes. The standard ISwAddin entry point
    // uses the very same control when it is installed by an administrator.
    internal sealed class SessionPane:ApplicationContext
    {
        readonly Timer watch=new Timer{Interval=275};
        readonly int pid;
        TaskpaneView tab;
        Workbench panel;
        bool done;
        int misses;
        internal SessionPane(SldWorks app) {
            pid=app.GetProcessID();
            try{
                tab=Desktop.CreateTab(app);
                panel=Addin.NewPanel(app,tab);
                panel.AllowClose(delegate{if(!panel.Busy)ExitThread();});
                Sw.Require(tab.ShowView()&&PaneLayout.Fit(panel,pid),"无法在本机 SW 显示任务窗格。");
                watch.Tick+=delegate{
                    if(done||panel==null||panel.Busy)return;
                    if(PaneLayout.Fit(panel,pid)){misses=0;return;}
                    if(++misses>=4)ExitThread();
                };
                watch.Start();
            }catch{Release();throw;}
        }
        internal Workbench Content {get{return panel;}}
        internal void Activate(){
            if(!done&&tab!=null&&panel!=null&&!panel.Busy)try{tab.ShowView();}catch(COMException){}
        }
        void Release(){
            if(done)return;done=true;watch.Stop();watch.Dispose();
            if(tab!=null){try{tab.DeleteView();}catch(Exception){}tab=null;}
            if(panel!=null){panel.Dispose();panel=null;}
        }
        protected override void ExitThreadCore(){Release();base.ExitThreadCore();}
        protected override void Dispose(bool disposing){if(disposing)Release();base.Dispose(disposing);}
    }
}
