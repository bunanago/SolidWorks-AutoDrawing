using System;
using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Diagnostics;
using System.Threading;
using System.Runtime.InteropServices;
using System.Web.Script.Serialization;
using System.Linq;
using SolidWorks.Interop.sldworks;
using Path=System.IO.Path;
namespace SwDesk {
    // One local IPC channel and one isolated desktop per queue. No part data is serialized.
    internal sealed class DrawingWorker : IDisposable {
        readonly SldWorks host;readonly Action<string> log;
        PrintingDesktop desktop;Process helper;
        NamedPipeServerStream pipe;StreamReader reader;StreamWriter writer;
        readonly JavaScriptSerializer json=new JavaScriptSerializer();
        [DllImport("kernel32.dll")]static extern bool GetNamedPipeClientProcessId(IntPtr h,out uint id);
        public DrawingWorker(SldWorks app,Action<string> progress){host=app;log=progress;}
        internal static bool Owns(int hostId,int processId,int swId){return hostId>0&&processId>0&&processId!=hostId&&processId==swId;}
        internal sealed class Work {
            public string Source,Config,Output,Stamp;
            public Settings Options;
            public bool Dirty;
        }
        internal sealed class Answer {
            public string File,Source,Config,Error,Message;
            public int Views,Dimensions;
        }
        void Wait(IAsyncResult task,int seconds){
            var clock=Stopwatch.StartNew();
            while(!task.IsCompleted){
                if(helper.HasExited||clock.Elapsed.TotalSeconds>seconds)throw new BatchStop("后台会话超时或已退出，未操作前台原件。");
                System.Windows.Forms.Application.DoEvents();Thread.Sleep(45);
            }
        }
        void Start(){
            string folder=Path.GetDirectoryName(typeof(DrawingWorker).Assembly.Location);
            string exe=new[]{"SwDesk.Start.exe","出图工作台.exe"}.Select(f=>Path.Combine(folder,f)).FirstOrDefault(File.Exists);
            if(exe==null)throw new BatchStop("未找到配套后台出图程序。");
            desktop=new PrintingDesktop();
            pipe=new NamedPipeServerStream(desktop.Name,PipeDirection.InOut,1,PipeTransmissionMode.Byte,PipeOptions.Asynchronous);
            log("正在准备后台出图…");
            var open=pipe.BeginWaitForConnection(null,null);
            helper=desktop.Start(exe,"--print "+host.GetProcessID());
            Wait(open,30);pipe.EndWaitForConnection(open);
            uint id;
            if(!GetNamedPipeClientProcessId(pipe.SafePipeHandle.DangerousGetHandle(),out id)||id!=helper.Id)
                throw new BatchStop("后台程序身份不一致。");
            writer=new StreamWriter(pipe,new UTF8Encoding(false)){AutoFlush=true};reader=new StreamReader(pipe);
        }
        internal Report Print(Work request){
            try{
                if(pipe==null)Start();
                if(writer==null)throw new BatchStop("后台出图程序未启动。");
                writer.WriteLine(json.Serialize(request));
                while(true){
                    var pending=reader.ReadLineAsync();Wait(pending,180);string line=pending.Result;
                    if(line==null)throw new BatchStop("后台 SW 已退出。");
                    var result=json.Deserialize<Answer>(line);
                    if(result.Message!=null){log(result.Message);continue;}
                    if(result.Error!=null)throw new InvalidOperationException(result.Error);
                    if(!Sw.Eq(result.File,request.Output)||!Sw.Eq(result.Source,request.Source)||!Sw.Eq(result.Config,request.Config)||
                       !File.Exists(result.File)||result.Views<1)throw new BatchStop("输出路径或关联验证失败。");
                    return new Report{FilePath=result.File,Reference=result.Source,Configuration=result.Config,Views=result.Views,VisibleDimensions=result.Dimensions};
                }
            }catch(IOException e){throw new BatchStop("后台通信中断。"+e.Message,e);}
        }
        public void Dispose(){
            try{if(writer!=null)writer.WriteLine("END");}catch(IOException){}
            if(pipe!=null)pipe.Dispose();
            if(helper!=null){helper.WaitForExit(3500);helper.Dispose();}
            if(desktop!=null)desktop.Dispose();
        }
        internal static int Serve(int hostId){
            string name=PrintingDesktop.CurrentName();
            Guid token;
            if(!name.StartsWith("SwDeskPrint_")||!Guid.TryParseExact(name.Substring(12),"N",out token))return 3;
            using(var channel=new NamedPipeClientStream(".",name,PipeDirection.InOut)){
                channel.Connect(15000);
                var input=new StreamReader(channel);
                var output=new StreamWriter(channel,new UTF8Encoding(false)){AutoFlush=true};
                var codec=new JavaScriptSerializer();
                Action<string> say=text=>output.WriteLine(codec.Serialize(new Answer{Message=text}));
                Process child=null;SldWorks sw=null;bool owned=false;
                try{
                    string task;
                    while((task=input.ReadLine())!=null&&task!="END"){
                        var data=codec.Deserialize<Work>(task);
                        if(child==null){
                            string exe;
                            using(var host=Process.GetProcessById(hostId))exe=host.MainModule.FileName;
                            if(!Sw.Eq(Path.GetFileName(exe),"SLDWORKS.exe"))return 4;
                            var si=new ProcessStartInfo(exe,"/r"){UseShellExecute=false,WorkingDirectory=Path.GetDirectoryName(exe)};
                            si.EnvironmentVariables["SWDESK_DRAWING_WORKER"]="1";
                            child=Process.Start(si);
                            bool ready=false;
                            for(int i=0;i<420&&!child.HasExited;i++){
                                Thread.Sleep(190);
                                if(i%26==0)say("启动后台 SW · "+(i/5)+" 秒");
                                try{
                                    sw=SwConnection.ByProcess(child.Id);
                                    if(sw==null||!Owns(hostId,child.Id,sw.GetProcessID()))continue;
                                    owned=true;if(!sw.StartupProcessCompleted)continue;
                                    if(sw.GetDocumentCount()!=0)return 5;
                                    ready=true;break;
                                }catch(COMException){}
                            }
                            if(!ready)return 6;
                        }
                        Answer answer;
                        try{answer=Batch.PrintOne(sw,data,say);}
                        catch(Exception e){answer=new Answer{Error=e.Message};}
                        finally{
                            try{
                                foreach(var d in Sw.Items(sw.GetDocuments()).OfType<ModelDoc2>().OrderByDescending(d=>d.GetType()).ToList()){
                                    try{if(d.GetType()==3||d.IsOpenedReadOnly())sw.CloseDoc(d.GetTitle());}catch(COMException){}
                                }
                            }catch(COMException){}
                        }
                        output.WriteLine(codec.Serialize(answer));
                    }
                    return 0;
                }finally{
                    if(child!=null){
                        try{if(owned&&sw!=null&&!child.HasExited&&Owns(hostId,child.Id,sw.GetProcessID()))sw.ExitApp();}catch(COMException){}
                        try{if(!child.WaitForExit(8000)&&child.Id!=hostId)child.Kill();}catch(Exception){}
                        child.Dispose();
                    }
                }
            }
        }
    }
    public static class BatchEntry{
        public static int Serve(int pid){try{return DrawingWorker.Serve(pid);}catch(Exception){return 7;}}
    }
}