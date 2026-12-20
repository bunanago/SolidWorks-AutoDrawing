using System;
using System.Linq;
using System.IO;
using System.Globalization;
using System.Runtime.InteropServices;
using SolidWorks.Interop.sldworks;
using SwDesk;
using Path=System.IO.Path;
using View=SolidWorks.Interop.sldworks.View;
class Acceptance{
    static string output=Path.GetFullPath("runs");
    static string trace;
    static void Log(string v){ Console.WriteLine(v);Console.Out.Flush();File.AppendAllText(trace,v+System.Environment.NewLine); }
    static void Export(ModelDoc2 d,SldWorks sw,string path){
        var data=(ExportPdfData)sw.GetExportFileData(1);data.ViewPdfAfterSaving=false;data.SetSheets(1,null);
        int e=0,w=0;
        Sw.Require(d.Extension.SaveAs(path,0,1,data,ref e,ref w)&&e==0&&File.Exists(path),"SW PDF "+e);
        Log("PDF "+path);
    }
    [STAThread]static int Main(string[] args){
        if(!Directory.Exists(output)||!File.Exists("build.ps1"))return 2;
        trace=Path.Combine(output,"accept_"+DateTime.Now.ToString("yyyyMMdd_HHmmss_fff")+".txt");
        try{
            if(!args.Contains("--launch")&&!SwConnection.HasSession())return 3;
            var sw=Desktop.Connect(true);
            Log("CHECK "+Compatibility.Summary(sw)+" PID="+sw.GetProcessID()+" docs="+sw.GetDocumentCount());
            if(args.Contains("--launch"))return 0;
            int failures=0;
            foreach(int number in args.Where(a=>!a.StartsWith("--")).Select(a=>int.Parse(a,CultureInfo.InvariantCulture))){
                Sw.Require(sw.GetDocumentCount()==0,"Existing document, stop test");
                Report r=null;
                try{
                    r=LocalAcceptance.Generate(sw,number,output,new Settings(),Log);
                    var d=r.Drawing;
                    Sw.Require(d!=null&&Sw.Eq(r.FilePath,d.GetPathName())&&r.FilePath.StartsWith(output+"\\SW",StringComparison.OrdinalIgnoreCase),"Unexpected file");
                    Log("DATA "+number+" "+r.Info.Length+" x "+r.Info.Width+" x "+r.Info.Height+" mass="+r.Info.Kg+" area="+r.Info.Area+" warnings="+r.Issues.Count);
                    if(r.Issues.Count>0)failures++;
                    if(!args.Contains("--no-pdf"))Export(d,sw,Path.ChangeExtension(r.FilePath,"pdf"));
                    if(args.Contains("--check")){
                        var a=Audit.Recheck(sw,d,Log);
                        if(a.Issues.Count>0)failures++;
                    }
                }catch(Exception ex){Log("TEST ERROR "+ex);failures++;}
                finally{
                    if(r!=null&&r.Drawing!=null&&Sw.Eq(r.Drawing.GetPathName(),r.FilePath)&&r.FilePath.StartsWith(output+"\\SW",StringComparison.OrdinalIgnoreCase))
                        sw.CloseDoc(r.Drawing.GetTitle());
                }
                Log("END "+number+" failures="+failures+" docs="+sw.GetDocumentCount());
            }
            return failures;
        }catch(Exception ex){Log("STOP "+ex.Message);return 1;}
    }
}
