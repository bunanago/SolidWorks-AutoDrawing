using System;
using System.Runtime.InteropServices;
using System.Diagnostics;
using System.ComponentModel;
using System.Text;
using System.IO;
namespace SwDesk {
 internal sealed class PrintingDesktop:IDisposable {
    [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)] struct Startup {
       internal uint cb;internal string reserved,desktop,title;
       internal uint x,y,w,h,cols,rows,fill,flags;
       internal ushort show,pad;
       internal IntPtr data,input,output,error;
    }
    [StructLayout(LayoutKind.Sequential)] struct Info {internal IntPtr process,thread;internal int pid,tid;}
    [DllImport("user32.dll",CharSet=CharSet.Unicode,SetLastError=true)]static extern IntPtr CreateDesktop(string name,IntPtr device,IntPtr mode,uint flags,uint access,IntPtr attrs);
    [DllImport("user32.dll",SetLastError=true)]static extern bool CloseDesktop(IntPtr desktop);
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]static extern bool CreateProcess(string exe,StringBuilder args,IntPtr sa,IntPtr ta,bool inherit,uint flags,IntPtr environment,string dir,ref Startup si,out Info pi);
    [DllImport("kernel32.dll")]static extern bool CloseHandle(IntPtr handle);
    [DllImport("user32.dll")]static extern uint GetWindowThreadProcessId(IntPtr window,out uint id);
    [DllImport("user32.dll")]static extern IntPtr GetThreadDesktop(uint thread);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)]static extern bool GetUserObjectInformation(IntPtr handle,int what,StringBuilder text,int length,out int size);
    readonly string name="SwDeskPrint_"+Guid.NewGuid().ToString("N");
    IntPtr desktop;int child;
    internal string Name{get{return name;}}
    internal Process Start(string exe,string args){
        desktop=CreateDesktop(name,IntPtr.Zero,IntPtr.Zero,0,0x000F01FF,IntPtr.Zero);
        if(desktop==IntPtr.Zero)throw new Win32Exception(Marshal.GetLastWin32Error());
        var si=new Startup{cb=(uint)Marshal.SizeOf(typeof(Startup)),desktop=name};
        Info pi;
        if(!CreateProcess(exe,new StringBuilder("\""+exe+"\" "+args),IntPtr.Zero,IntPtr.Zero,false,0,IntPtr.Zero,Path.GetDirectoryName(exe),ref si,out pi))throw new Win32Exception(Marshal.GetLastWin32Error());
        try{child=pi.pid;return Process.GetProcessById(child);}finally{CloseHandle(pi.thread);CloseHandle(pi.process);}
    }
    [DllImport("kernel32.dll")]static extern uint GetCurrentThreadId();
    internal static string CurrentName(){
        var text=new StringBuilder(256);int needed;
        return GetUserObjectInformation(GetThreadDesktop(GetCurrentThreadId()),2,text,512,out needed)?text.ToString():"";
    }
    internal bool Contains(IntPtr hwnd){
        uint id;uint thread=GetWindowThreadProcessId(hwnd,out id);
        if(thread==0||child!=id)return false;
        var text=new StringBuilder(256);int needed;
        return GetUserObjectInformation(GetThreadDesktop(thread),2,text,512,out needed)&&text.ToString()==name;
    }
    public void Dispose(){if(desktop!=IntPtr.Zero){CloseDesktop(desktop);desktop=IntPtr.Zero;}}
 }
}