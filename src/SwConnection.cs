using System;
using System.Diagnostics;
using System.Linq;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using SolidWorks.Interop.sldworks;
namespace SwDesk
{
    public static class SwConnection
    {
        [DllImport("ole32.dll",PreserveSig=true)]
        static extern int CreateBindCtx(int reserved,out IBindCtx context);
        // Prefer SW's process-specific registration. It is present even if the generic
        // SldWorks.Application moniker has not been registered by the launcher.
        static int[] Sessions(){
            int session;
            using(var current=Process.GetCurrentProcess())session=current.SessionId;
            return Process.GetProcessesByName("SLDWORKS").Select(p=>{
                using(p)try{
                    if(p.SessionId!=session||p.HandleCount==0||p.HasExited)return 0;
                    return p.Id;
                }catch(InvalidOperationException){return 0;}
                catch(Win32Exception e){
                    if(e.NativeErrorCode==5)
                        throw new InvalidOperationException("无法核实 SW 进程权限，请用相同用户和权限启动 SW 与工作台。",e);
                    if(e.NativeErrorCode==87)return 0; // exited between enumeration and query
                    throw;
                }
            }).Where(v=>v>0).ToArray();
        }
        public static bool HasSession(){return Sessions().Length>0;}
        internal static int SingleTarget(int[] ids){
            if(ids.Length>1)throw new InvalidOperationException("检测到多个 SW 会话，无法确定当前模型。请只保留所需会话或从目标会话内使用工作台插件。");
            return ids.Length==0?0:ids[0];
        }
        public static SldWorks ConnectOrStart(){
            int[] ids=Sessions();
            int pid=SingleTarget(ids);
            string prog="SldWorks.Application";
            if(pid>0){
                int release;
                using(var process=Process.GetProcessById(pid)){
                    if(process.MainWindowHandle==IntPtr.Zero)throw new InvalidOperationException("SW 正在启动。请等待原窗口加载完成后连接。");
                    release=process.MainModule.FileVersionInfo.FileMajorPart;
                }
                Compatibility.Year(release.ToString());
                prog+="."+release;
            }
            var type=Type.GetTypeFromProgID(prog);
            if(type==null)throw new InvalidOperationException("未找到已登记的 SOLIDWORKS。请先正常启动需要的 SW 版本。");
            if(SingleTarget(Sessions())!=pid)
                throw new InvalidOperationException("SW 会话已切换，请重新连接。");
            var sw=(SldWorks)Activator.CreateInstance(type);
            if(pid>0&&sw.GetProcessID()!=pid)
                throw new InvalidOperationException("连接到的 SW 进程与原窗口不一致，未读写任何模型。请在 SW 中直接使用插件，或以相同权限连接。");
            if(pid==0){sw.Visible=true;sw.UserControl=true;}
            Compatibility.Check(sw);
            return sw;
        }
        public static SldWorks Existing(){
            int pid=SingleTarget(Sessions());
            if(pid==0)return null;
            try{
                var generic=Marshal.GetActiveObject("SldWorks.Application") as SldWorks;
                if(generic!=null&&generic.GetProcessID()==pid)return generic;
            }catch(COMException){}
            return ByProcess(pid);
        }
        internal static SldWorks ByProcess(int pid){
            if(pid<=0)return null;
            IBindCtx ctx=null;IRunningObjectTable rot=null;IEnumMoniker cursor=null;
            try{
                if(CreateBindCtx(0,out ctx)<0||ctx==null)return null;
                ctx.GetRunningObjectTable(out rot);rot.EnumRunning(out cursor);
                IMoniker[] items=new IMoniker[1];
                while(cursor.Next(1,items,IntPtr.Zero)==0){
                    var entry=items[0];
                    try{
                        string name;entry.GetDisplayName(ctx,null,out name);
                        if(string.IsNullOrEmpty(name)||!String.Equals("SolidWorks_PID_"+pid,name.TrimStart('!'),StringComparison.OrdinalIgnoreCase))continue;
                        object obj;if(rot.GetObject(entry,out obj)!=0)continue;
                        var app=obj as SldWorks;
                        if(app!=null&&app.GetProcessID()==pid)return app;
                    }catch(COMException){}catch(UnauthorizedAccessException){}
                    finally{Release(entry);}
                }
            }catch(COMException){}
            finally{Release(cursor);Release(rot);Release(ctx);}
            return null;
        }
        static void Release(object rcw){if(rcw!=null&&Marshal.IsComObject(rcw))Marshal.ReleaseComObject(rcw);}
    }
}