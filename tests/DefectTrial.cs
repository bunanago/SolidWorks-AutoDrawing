using System;
using System.Linq;
using System.IO;
using System.Globalization;
using System.Text.RegularExpressions;
using System.Runtime.InteropServices;
using SolidWorks.Interop.sldworks;
using SwDesk;
using Path=System.IO.Path;
using View=SolidWorks.Interop.sldworks.View;

// Negative tests on a single read-only, locally generated acceptance drawing.
// Deliberately do not save edits. Reopen the clean drawing separately for each test.
internal static class DefectTrial
{
    static string trace;
    static void Log(string line){
        Console.WriteLine(line);
        File.AppendAllText(trace,line+System.Environment.NewLine);
    }
    static Annotation Target(ModelDoc2 doc,string what){
        var views=Sw.Views(doc);
        if(what=="slot"){
            return views.SelectMany(v=>Sw.Items(v.GetNotes()).OfType<Note>())
                .Where(n=>(n.PropertyLinkedText??"").Contains("\"×\""))
                .Select(n=>(Annotation)n.GetAnnotation()).Single();
        }
        if(what=="balloon"){
            return views.Concat(new[]{(View)((DrawingDoc)doc).GetFirstView()})
                .SelectMany(v=>Sw.Items(v.GetNotes()).OfType<Note>())
                .Where(n=>n.IsBomBalloon()).Select(n=>(Annotation)n.GetAnnotation()).First();
        }
        var dims=views.SelectMany(v=>Sw.Items(v.GetDisplayDimensions()).OfType<DisplayDimension>())
            .Where(d=>((Annotation)d.GetAnnotation()).Visible!=3).ToList();
        int kind=what=="diameter"?6:what=="angle"?3:2;
        double wanted=kind==2?double.Parse(what,CultureInfo.InvariantCulture):0;
        Log("VISIBLE "+string.Join(" ",dims.Select(d=>d.Type2+"="+Sw.F(d.GetDimension2(0).SystemValue*1000))));
        return dims.Where(d=>(d.Type2==kind||kind==2&&(d.Type2==11||d.Type2==12))&&(kind!=2||Math.Abs(Math.Abs(d.GetDimension2(0).SystemValue)*1000-wanted)<.001))
            .Select(d=>(Annotation)d.GetAnnotation()).Single();
    }
    static string Latest(string id){
        string root=Path.GetFullPath("runs");
        Sw.Require(Regex.IsMatch(id,@"\A[SA]\d\d\z"),"Only acceptance drawings");
        var files=Directory.GetDirectories(root,"SW2022_验收_*").Where(dir=>Regex.IsMatch(Path.GetFileName(dir),@"^SW2022_验收_\d{8}_\d{6}_[a-fA-F0-9]{8}$"))
            .Select(dir=>Path.Combine(dir,id+".SLDDRW")).Where(File.Exists).OrderByDescending(File.GetLastWriteTimeUtc);
        return files.First();
    }
    [STAThread]static int Main(string[] args){
        if(!Directory.Exists("runs")||!File.Exists("tests\\DefectTrial.cs")||args.Length<2)return 2;
        trace=Path.GetFullPath("runs\\defect_"+DateTime.Now.ToString("yyyyMMdd_HHmmss_fff")+".txt");
        if(!SwConnection.HasSession())return 3;
        var sw=Desktop.Connect(true);
        Sw.Require(sw.GetProcessID()==int.Parse(args[0])&&sw.GetDocumentCount()==0&&sw.ActiveDoc==null,"Use only an empty test process");
        int errors=0;
        foreach(string test in args.Skip(1)){
            string[] values=test.Split(':');
            string path=Latest(values[0]);
            int e=0,w=0;
            Sw.Require(sw.GetDocumentCount()==0&&sw.ActiveDoc==null,"Stop if a document is already open.");
            ModelDoc2 doc=null;
            var time=File.GetLastWriteTimeUtc(path);
            try{
                doc=sw.OpenDoc6(path,3,1|2|16,"",ref e,ref w);
                Sw.Require(doc!=null&&Sw.Eq(doc.GetPathName(),path)&&doc.IsOpenedReadOnly(),"Read-only test not available "+e);
                Sw.Activate(sw,doc);
                if(values[0].StartsWith("A"))AssemblyResolver.Resolve(sw,doc,Log);
                var baseline=Audit.Recheck(sw,doc,null);
                Sw.Require(baseline.Issues.Count==0,"Baseline "+string.Join(" ",baseline.Issues.Select(x=>x.Message)));
                if(values[1]!="clean"){
                    Sw.Require(sw.ActiveDoc==doc&&doc.IsOpenedReadOnly(),"Lost read-only test document.");
                    doc.ClearSelection2(true);
                    if(values[1]=="tangent"){
                        var view=Sw.Views(doc).First();
                        int mode=(int)SolidWorks.Interop.swconst.swDisplayTangentEdges_e.swTangentEdgesVisible;
                        view.SetDisplayTangentEdges2(mode);
                        Sw.Require(view.GetDisplayTangentEdges2()==mode,"Could not expose tangent lines");
                    }else if(values[1]=="override"){
                        var disp=Sw.Views(doc).SelectMany(v=>Sw.Items(v.GetDisplayDimensions()).OfType<DisplayDimension>())
                            .First(d=>((Annotation)d.GetAnnotation()).Visible!=3 && d.Type2==2&&!d.GetOverride());
                        Sw.Require(disp.SetOverride(true,disp.GetDimension2(0).SystemValue+.004)&&disp.GetOverride(),"Override failed");
                    }else{
                        var a=Target(doc,values[1]);
                        Sw.Require(a!=null&&a.Select3(false,null)&&((SelectionMgr)doc.SelectionManager).GetSelectedObjectCount2(-1)==1,"Cannot select target");
                        Sw.Require(sw.ActiveDoc==doc&&doc.IsOpenedReadOnly()&&doc.Extension.DeleteSelection2(0),"Test modification unavailable.");
                    }
                    doc.ClearSelection2(true);doc.ForceRebuild3(false);
                    var after=Audit.Recheck(sw,doc,null);
                    var issues=string.Join(" / ",after.Issues.Select(x=>x.Message));
                    Log(test+"   "+after.VerifiedOpenings+"/"+(after.Holes+after.Slots)+"   "+issues);
                    Sw.Require(after.Issues.Count>0&&issues.Contains(values[2]),"Missing specific warning "+values[2]);
                    if(values.Length>=4)Sw.Require(after.VerifiedOpenings==int.Parse(values[3]),"Wrong coverage count");
                }
                Log("PASS "+test);
            }catch(Exception ex){errors++;Log("FAIL "+test+" "+ex.Message);}
            finally{
                if(doc!=null&&Sw.Eq(doc.GetPathName(),path))sw.CloseDoc(doc.GetTitle());
            }
            Sw.Require(File.GetLastWriteTimeUtc(path)==time&&sw.GetDocumentCount()==0&&sw.ActiveDoc==null,"File was changed or unsuccessful cleanup");
        }
        Log("END failures="+errors+" docs="+sw.GetDocumentCount());
        return errors==0?0:1;
    }
}
