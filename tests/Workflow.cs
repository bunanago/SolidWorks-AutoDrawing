using SolidWorks.Interop.sldworks;
using SwDesk;
using System;
using System.Linq;
using System.IO;
using System.Runtime.InteropServices;
using System.Collections.Generic;
using Path=System.IO.Path;
using View=SolidWorks.Interop.sldworks.View;
internal class Workflow{
    static SldWorks sw;
    static string folder,root;
    static int failures;
    static void Log(string str){Console.WriteLine(str);File.AppendAllText(Path.Combine(folder,"test.log"),str+System.Environment.NewLine);}
    static void Reopen(string path){
        int err=0,w=0;
        var active=sw.GetOpenDocumentByName(path) as ModelDoc2;
        var d=active??sw.OpenDoc6(path,3,1|2|16,"",ref err,ref w);
        Sw.Require(d!=null&&Sw.Eq(d.GetPathName(),path),"Drawing failed "+err);
        Sw.Activate(sw,d);
        try{
            d.ForceRebuild3(false);d.ViewZoomtofit2();d.GraphicsRedraw2();
            Report report=Audit.Recheck(sw,d,Log);
            if(report.Issues.Count>0)failures++;
            string file=Sw.NextFile(folder,Path.GetFileNameWithoutExtension(path),".pdf");
            ExportPdfData data=(ExportPdfData)sw.GetExportFileData(1);
            data.ViewPdfAfterSaving=false;data.SetSheets(1,null);
            int e=0,warn=0;
            bool ok=d.Extension.SaveAs(file,0,1,data,ref e,ref warn);
            Log("PDF "+file+" ok="+ok+" "+e+"/"+warn);
            if(e!=0||!ok)failures++;
            Log("Reopen verified.");
        }finally{if(active==null)sw.CloseDoc(d.GetTitle());}
    }
    static void TestBatch(string path){
        var existing=sw.GetOpenDocumentByName(path) as ModelDoc2;
        int e=0,w=0;
        var a=existing??sw.OpenDoc6(path,2,1|2|64,"",ref e,ref w);
        Sw.Require(a!=null&&Sw.Eq(a.GetPathName(),path),"Assembly open "+e);
        try{
            Sw.Activate(sw,a);
            var list=Batch.List(a,Log);
            foreach(var row in list)Log("ITEM "+row.Number+" "+row.Name+" "+row.Configuration+" "+row.Quantity+" "+row.Category);
            Sw.Require(list.Count==2,"Expected 2 unique components");
            var o=new Settings{OutputFolder=folder};
            int count=0;
            Batch.Generate(sw,a,list,o,Log,(i,r,msg)=>{
                Log("BATCH "+i.Name+" => "+(r==null?"FAIL":r.FilePath)+" "+msg);
                if(r!=null&&File.Exists(r.FilePath))count++;
            },()=>false);
            Sw.Require(count==list.Count,"Missing component output");
            Sw.Require(sw.ActiveDoc==a,"Root assembly not restored");
            ExcelBom.Export(sw,a,Sw.NextFile(folder,Path.GetFileNameWithoutExtension(path),".xlsx"),Log,Log);
        }finally{if(existing==null)sw.CloseDoc(a.GetTitle());}
    }
    [STAThread]static int Main(string[] args){
        try{
            root=Path.GetFullPath("runs");
            folder=Path.Combine(root,"flow_"+DateTime.Now.ToString("yyyyMMdd_HHmmss_fff"));
            Directory.CreateDirectory(folder);Log(folder);
            sw=Desktop.Connect(SwConnection.HasSession());
            Sw.Require(sw!=null,"请先打开 SOLIDWORKS。");
            Log(Compatibility.Summary(sw)+" PID="+sw.GetProcessID()+" docs="+sw.GetDocumentCount());
            foreach(string arg in args)Sw.Require(Path.GetFullPath(arg).StartsWith(root+"\\",StringComparison.OrdinalIgnoreCase)&&File.Exists(arg),"Generated specimens only");
            var drawings=args.Where(t=>t.ToLowerInvariant().EndsWith(".slddrw")).Select(Path.GetFullPath).ToArray();
            foreach(var path in drawings){
                try{Reopen(path);}
                catch(Exception ex){Log("ERROR "+ex);failures++;}
            }
            if(drawings.Length>0){
                try{
                    ExampleResult data=Examples.Study(sw,drawings,new Settings(),Log);
                    Log("LEARN "+data.Summary);
                    if(data.Pages<drawings.Length)failures++;
                }catch(Exception ex){Log("LEARN ERROR "+ex);failures++;}
            }
            foreach(var path in args.Where(a=>a.EndsWith(".SLDASM",StringComparison.OrdinalIgnoreCase))){
                try{TestBatch(Path.GetFullPath(path));}catch(Exception ex){Log("BATCH ERROR "+ex);failures++;}
            }
            Log("RESULT "+failures+" remaining docs="+sw.GetDocumentCount());return failures;
        }catch(Exception ex){Console.Error.WriteLine(ex);return 1;}
    }
}
