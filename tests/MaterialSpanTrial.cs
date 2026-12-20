// Standalone SW integration test. Only operates on new fixtures in a private SW session.
using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Diagnostics;
using System.Runtime.InteropServices;
using SolidWorks.Interop.sldworks;
using Path=System.IO.Path;
namespace SwDesk {
public sealed partial class Workbench {
    internal void TestPicks(ModelDoc2 assembly,Component2 first,Component2 second,string folder){
        watcher.Stop();
        prefs=new Settings{OutputFolder=folder};LoadControls();
        assembly.ClearSelection2(true);Track();
        Sw.Require(first.Select4(false,null,false),"first click");Track();
        Console.WriteLine("first card "+info.Source.Text+" / "+info.Extents.Text+" / "+info.Thickness.Text+" / "+pickHint.Text);
        Sw.Require(pickList.Items.Count==1&&info.Extents.Text=="180 × 110 × 2","first card");
        Sw.Require(second.Select4(false,null,false),"second click");Track();
        Sw.Require(pickList.Items.Count==2&&pickList.CheckedItems.Count==2&&info.Source.Text.StartsWith("P04"),"two clicks");
        Sw.Require(first.Select4(true,null,false),"ctrl click");Track();
        Sw.Require(picked.Count==2&&info.Source.Text.StartsWith("P03"),"dedupe");
        pickList.Items[1].Checked=false;
        Sw.Require(pickList.CheckedItems.Count==1&&printPicked.Text.Contains("(1)"),"uncheck");
        using(var b=new System.Drawing.Bitmap(Width,Height)){
            DrawToBitmap(b,ClientRectangle);
            b.Save(Path.Combine(folder,"picks.png"),System.Drawing.Imaging.ImageFormat.Png);
        }
        var doc=(ModelDoc2)first.GetModelDoc2();
        bool dirty=doc.GetSaveFlag();
        if(System.Environment.GetEnvironmentVariable("SWDESK_TEST_PRINT")=="1"){
            PrintPicks();
            Console.WriteLine("print "+status.Text+" / "+pickList.Items[0].ToolTipText);
            Sw.Require(Directory.GetFiles(folder,"*.SLDDRW").Length==1&&
                File.Exists(Path.ChangeExtension(first.GetPathName(),".SLDDRW")),"exactly one checked part");
            Sw.Require(sw.ActiveDoc==assembly&&doc.GetSaveFlag()==dirty&&!doc.Visible,"foreground unchanged");
        }
        ClearPicks();Track();
        Sw.Require(pickList.Items.Count==0&&!printPicked.Enabled,"clear persists");
        Console.WriteLine("PASS selected dimensions, repeated clicks, uncheck, clear");
    }
}
internal static partial class Fixtures {
    static string Plate(string name,bool vertical){
        var doc=New(false);
        FrontSketch(doc,sk=>{
            Rectangle(sk,180,110);
            foreach(int i in new[]{-30,0,30})
                Slot(sk,vertical?0:i,vertical?i:0,10,20,vertical?Math.PI/2:0);
        });
        BaseFlange(doc,100,false);
        string path=acceptance.FileFor(name);
        int e=0,w=0;
        Require(doc.Extension.SaveAs(path,0,1,null,ref e,ref w)&&e==0,"save part");
        acceptance.Record(name,path,Sw.Config(doc),Sw.Config(doc));
        Close(doc);
        return path;
    }
    static void ValidateMaterial(string first,string second){
        var host=New(true);
        Place(host,first,AlongZ,0,0,0);
        Place(host,second,AlongZ,0,0,60);
        var parts=Sw.Items(((AssemblyDoc)host).GetComponents(true)).OfType<Component2>().ToArray();
        var c=parts.Single(i=>Sw.Eq(i.GetPathName(),first));
        var other=parts.Single(i=>Sw.Eq(i.GetPathName(),second));
        var target=(ModelDoc2)c.GetModelDoc2();
        var untouched=(ModelDoc2)other.GetModelDoc2();
        string old=NativeMaterials.Current(untouched);
        var files=NativeMaterials.Load(sw,Console.WriteLine);
        var plastic=files.First(m=>m.Name.StartsWith("ABS"));
        var steel=files.First(m=>m.Name=="AISI 1020");
        host.ClearSelection2(true);
        bool blocked=false;
        try{NativeMaterials.Apply(sw,steel);}catch(InvalidOperationException){blocked=true;}
        Require(blocked,"empty selection");
        var stamp=File.GetLastWriteTimeUtc(first);
        var body=Sw.Items(c.GetBodies2(0)).OfType<Body2>().First();
        var face=Sw.Items(body.GetFaces()).OfType<Face2>().OrderByDescending(f=>f.GetArea()).First();
        Require(((Entity)face).Select4(false,null),"select face");
        Console.WriteLine("face selection "+NativeMaterials.Current(host));
        Require(NativeMaterials.Apply(sw,plastic)==plastic.Name,"face material");
        Require(NativeMaterials.Current(target).Contains(plastic.Name)&&NativeMaterials.Current(untouched)==old,"component only");
        Require(sw.ActiveDoc==host&&!target.Visible&&File.GetLastWriteTimeUtc(first)==stamp,"preserve active doc and disk");
        Console.WriteLine("PASS face "+NativeMaterials.Current(target)+" saveflag="+target.GetSaveFlag());
        host.ClearSelection2(true);
        Require(c.Select4(false,null,false)&&other.Select4(true,null,false),"multiple selection");
        blocked=false;
        try{NativeMaterials.Apply(sw,steel);}catch(InvalidOperationException){blocked=true;}
        Require(blocked&&NativeMaterials.Current(target).Contains(plastic.Name)&&NativeMaterials.Current(untouched)==old,"mixed rejected");
        host.ClearSelection2(true);
        Require(c.Select4(false,null,false)&&NativeMaterials.Apply(sw,steel)==steel.Name,"component material");
        Require(NativeMaterials.Current(target).Contains(steel.Name)&&NativeMaterials.Current(untouched)==old&&sw.ActiveDoc==host,"component isolated");
        Console.WriteLine("PASS tree selection, empty + mixed selection rejected, other part unchanged");
        host.ClearSelection2(true);
        using(var f=new System.Windows.Forms.Form{ShowInTaskbar=false,ClientSize=new System.Drawing.Size(286,720)}){
            var panel=new Workbench(sw,true){Dock=System.Windows.Forms.DockStyle.Fill};
            f.Controls.Add(panel);f.Show();System.Windows.Forms.Application.DoEvents();
            panel.TestPicks(host,c,other,folder);
        }
        Close(host);
    }
    static void ValidateDrawing(string file){
        int e=0,w=0;
        var part=sw.OpenDoc6(file,1,3,"",ref e,ref w);
        Require(part!=null&&Sw.Eq(part.GetPathName(),file),"open slot sample");
        var r=Engine.Generate(sw,part,new Settings{OutputFolder=folder,UseReference=false,VerifyOpen=true},Console.WriteLine);
        var d=r.Drawing;
        Require(d!=null&&d.GetType()==3&&Sw.Eq(d.GetPathName(),r.FilePath),"reopened drawing");
        var pdf=(ExportPdfData)sw.GetExportFileData(1);pdf.ViewPdfAfterSaving=false;pdf.SetSheets(1,null);
        Require(d.Extension.SaveAs(Path.ChangeExtension(r.FilePath,".pdf"),0,1,pdf,ref e,ref w)&&e==0,"export pdf");
        int pitches=0,spans=0;
        foreach(var dd in Sw.Views(d).SelectMany(v=>Audit.Dims(v))){
            var ann=(Annotation)dd.GetAnnotation();
            if(ann.Visible==3)continue;
            double n=Math.Abs(dd.GetDimension2(0).SystemValue)*1000;
            Console.WriteLine("visible "+dd.GetText(1)+Sw.F(n)+" parenthesis="+dd.ShowParenthesis+" links="+ann.GetAttachedEntityCount3());
            Require(!dd.GetOverride()&&!ann.IsDangling(),"dangling or override");
            if(Math.Abs(n-30)<.0001&&dd.GetText(1)=="2×")pitches++;
            if(Math.Abs(n-60)<.0001&&dd.ShowParenthesis&&ann.GetAttachedEntityCount3()==2)spans++;
        }
        Require(pitches==1&&spans==1&&r.SlotNotes==1,"expected pitch, reference span and one size");
        Console.WriteLine("PASS native pitch+span "+file);
        sw.CloseDoc(d.GetTitle());
        if(sw.GetOpenDocumentByName(file)!=null)sw.CloseDoc(part.GetTitle());
    }
    [STAThread]static int Main(string[] args){
        if(args.Length==1){
            using(var desktop=new PrintingDesktop())
            using(var helper=desktop.Start(Process.GetCurrentProcess().MainModule.FileName,"--child \""+args[0]+"\"")){
                var processHandle=helper.Handle;
                helper.WaitForExit();return helper.ExitCode;
            }
        }
        if(args.Length!=2||args[0]!="--child"||!PrintingDesktop.CurrentName().StartsWith("SwDeskPrint_"))return 2;
        folder=Path.GetFullPath(Path.Combine("..","..","runs","MaterialSpan_"+DateTime.Now.ToString("yyyyMMdd_HHmmss_fff")));
        Directory.CreateDirectory(folder);
        Console.SetOut(new StreamWriter(Path.Combine(folder,"test.log")){AutoFlush=true});
        var si=new ProcessStartInfo(args[1],"/r"){UseShellExecute=false,CreateNoWindow=true,WorkingDirectory=Path.GetDirectoryName(args[1])};
        si.EnvironmentVariables["SWDESK_DRAWING_WORKER"]="1";
        using(var child=Process.Start(si)){
            Console.WriteLine("SW PID "+child.Id);
            bool ownSession=false;
            try{
                for(int i=0;i<280&&!child.HasExited;i++){
                    Thread.Sleep(250);
                    try{
                        sw=SwConnection.ByProcess(child.Id);
                        if(sw!=null&&sw.GetProcessID()==child.Id&&sw.StartupProcessCompleted){ownSession=true;break;}
                    }catch(COMException){}
                }
                Require(ownSession&&sw.GetDocumentCount()==0,"private empty SW session");
                Console.WriteLine(sw.RevisionNumber());
                partTemplate=Template(false);assemblyTemplate=Template(true);
                acceptance=new SpecimenPlan(folder,-3,"01230123");
                string a=Plate("P03",false),b=Plate("P04",true);
                int errors=0;
                try{ValidateMaterial(a,b);}catch(Exception ex){errors++;Console.WriteLine(ex);}
                if(System.Environment.GetEnvironmentVariable("SWDESK_TEST_MATERIAL_ONLY")!="1")
                    foreach(string file in new[]{a,b})try{ValidateDrawing(file);}catch(Exception ex){errors++;Console.WriteLine(ex);}
                Console.WriteLine("FAILURES="+errors);
                return errors;
            }catch(Exception ex){Console.WriteLine(ex);return 5;}
            finally{
                try{if(ownSession&&!child.HasExited&&sw.GetProcessID()==child.Id){
                    foreach(var doc in Sw.Items(sw.GetDocuments()).OfType<ModelDoc2>().OrderByDescending(x=>x.GetType()).ToArray()){
                        try{sw.CloseDoc(doc.GetTitle());}catch(COMException){}
                    }
                    sw.ExitApp();
                }}catch(Exception ex){Console.WriteLine("cleanup: "+ex.Message);}
                if(!child.WaitForExit(12000)&&!child.HasExited)child.Kill();
            }
        }
    }
}
}
