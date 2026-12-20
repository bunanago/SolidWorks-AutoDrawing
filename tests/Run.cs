using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Linq;
using System.IO;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;
using SwDesk;
using Path=System.IO.Path;
using View=SolidWorks.Interop.sldworks.View;

class DeskTest
{
    static SldWorks sw;
    static string root=Path.GetFullPath("runs");
    static string samples;
    static string output;
    static void Say(string str){Console.WriteLine(str);Console.Out.Flush();if(output!=null)File.AppendAllText(Path.Combine(output,"test.log"),str+System.Environment.NewLine);}
    static void Pdf(ModelDoc2 d,string fn) {
        int e=0,w=0;
        var data=(ExportPdfData)sw.GetExportFileData(1);data.ViewPdfAfterSaving=false; data.SetSheets(1,null);
        Sw.Require(d.Extension.SaveAs(fn,0,1,data,ref e,ref w)&&e==0&&File.Exists(fn),"PDF export failed "+e);
        Say("PDF "+fn);
    }
    static void Describe(ModelDoc2 doc){
        foreach(View v in Sw.Views(doc)){
            Say(v.Name+" "+v.Type+" "+v.GetOrientationName()+" "+v.ReferencedConfiguration+" scale "+v.ScaleDecimal+" bounds "+string.Join(" ",Sw.Nums(v.GetOutline()).Select(Sw.F))+" transform "+string.Join(" ",Sw.Nums(v.ModelToViewTransform.ArrayData).Select(Sw.F)));
            foreach(DisplayDimension dim in Sw.Items(v.GetDisplayDimensions()).OfType<DisplayDimension>()){
                var a=(Annotation)dim.GetAnnotation();
                if(System.Environment.GetEnvironmentVariable("SWDESK_DIAG")=="1") {
                    var disp=(DisplayData)a.GetDisplayData();
                    foreach(MathPoint pt in Sw.Items(dim.GetDimension2(0).ReferencePoints).OfType<MathPoint>())
                        Say("    REF "+string.Join(",", Sw.Nums(pt.ArrayData).Select(z=>Sw.F(z*1000))));
                    if(disp!=null)for(int i=0;i<disp.GetTextCount();i++)Say("    TXT "+disp.GetTextAtIndex(i)+" "+disp.GetTextHeightAtIndex(i)+" "+disp.GetTextAngleAtIndex(i)+" "+string.Join(",",Sw.Nums(disp.GetTextPositionAtIndex(i)).Select(z=>Sw.F(z*1000))));
                }
                Say("  dimension "+dim.Type2+" "+dim.GetDimension2(0).SystemValue+" "+dim.GetNameForSelection()+" "+string.Join(" ",Sw.Nums(a.GetPosition()).Select(Sw.F))+" attached "+string.Join(",",Sw.Items(a.GetAttachedEntityTypes())));
            }
        }
    }
    static void SlotTrial(ModelDoc2 src,ModelDoc2 d) {
        string file=Path.GetFileNameWithoutExtension(src.GetPathName());
        Sw.Require(src.GetPathName().StartsWith(root+"\\fixtures_",StringComparison.OrdinalIgnoreCase)&&(file=="S13"||file=="S15"),"Mutation restricted to S13/S15 fixtures.");
        var width=(Dimension)src.Parameter("SlotWidth@SlotProfile");var pitch=(Dimension)src.Parameter("SlotPitch@SlotProfile");
        double w=width.SystemValue,c=pitch.SystemValue;
        foreach(var v in new[]{new[]{.012,.060},new[]{w,c}}){
            Sw.Activate(sw,src);
            width.SystemValue=v[0];pitch.SystemValue=v[1];
            src.ForceRebuild3(false);
            Sw.Activate(sw,d);d.ForceRebuild3(false);
            string[] shown=Sw.Views(d).SelectMany(u=>Sw.Items(u.GetNotes()).OfType<Note>()).Where(n=>n.PropertyLinkedText.Contains("×")).Select(n=>System.Text.RegularExpressions.Regex.Replace(n.GetText(),@"\s","")).ToArray();
            string goal=Sw.F(v[0]*1000)+"×"+Sw.F((v[0]+v[1])*1000);
            double[] values=Sw.Views(d).SelectMany(u=>Sw.Items(u.GetDisplayDimensions()).OfType<DisplayDimension>())
                .Where(z=>((Annotation)z.GetAnnotation()).Visible!=3&&!z.GetOverride()&& !((Annotation)z.GetAnnotation()).IsDangling())
                .Select(z=>z.GetDimension2(0).SystemValue*1000).ToArray();
            Say("MUTATE "+file+" "+goal+" => "+string.Join(",",shown)+" visible="+string.Join(",",values.Select(Sw.F)));
            Sw.Require(values.Any(z=>Math.Abs(z-90)<1e-5)&&values.Any(z=>Math.Abs(z-50)<1e-5)&&!values.Any(z=>Math.Abs(z-(90-v[1]*500))<1e-5),"Position is not the linked centre of the slot.");
            Sw.Require(shown.Any(t=>System.Text.RegularExpressions.Regex.Replace(t.Replace(',','.'),@"\d+\.\d+",x=>x.Value.TrimEnd('0').TrimEnd('.'))==goal),"Slot dimensions did not follow source geometry.");
        }
    }
    [STAThread] static int Main(string[] args) {
        try{
            if(!Directory.Exists(root))Directory.CreateDirectory(root);
            output=Path.Combine(root,DateTime.Now.ToString("yyyyMMdd_HHmmss_fff"));
            Directory.CreateDirectory(output);
            Say("TEST "+output);
            sw=Desktop.Connect(SwConnection.HasSession());
            Sw.Require(sw!=null,"请先打开 SOLIDWORKS。");
            samples=Path.Combine(System.Environment.GetFolderPath(System.Environment.SpecialFolder.CommonDocuments),@"SOLIDWORKS","SOLIDWORKS "+Compatibility.Check(sw),"samples");
            Say(Compatibility.Summary(sw)+" PID="+sw.GetProcessID()+" docs="+sw.GetDocumentCount());
            var opts=new Settings{OutputFolder=output,DimensionDetails=!args.Contains("--plain"),IncludeTable=!args.Contains("--no-table"),VerifyOpen=!args.Contains("--quick")};
            foreach(string s in args) {
                if(s.StartsWith("--size="))opts.DefaultSheet=s.Substring(7);
                if(s.StartsWith("--front="))opts.MainDirection=s.Substring(8);
                if(s.StartsWith("--table="))opts.AssemblyTable=s.Substring(8);
            }
            int failures=0;
            foreach(string s in args.Where(x=>!x.StartsWith("--"))){
                string path=Path.GetFullPath(Path.Combine(samples,@"tutorial\api",s));
                Sw.Require((path.StartsWith(samples+"\\",StringComparison.OrdinalIgnoreCase)||path.StartsWith(root+"\\",StringComparison.OrdinalIgnoreCase))&&File.Exists(path),"Public samples or runs only: "+path);
                int t=path.ToLowerInvariant().EndsWith(".sldasm")?2:1,err=0,warn=0;
                var existing=sw.GetOpenDocumentByName(path) as ModelDoc2;
                if(existing!=null&&!Sw.Eq(existing.GetPathName(),path))throw new Exception("A different document with the same file name is open.");
                if(existing!=null&&args.Contains("--mutate"))Say("SKIP MUTATION: already open "+s);
                var m=existing??sw.OpenDoc6(path,t,3|64,"",ref err,ref warn);
                if(m==null){Say("Failed opening "+s+" "+err);failures++;continue;}
                try{
                    Sw.Activate(sw,m);Say("Opened "+s+" "+err+"/"+warn);
                    if(t==2&&args.Contains("--excel"))ExcelBom.Export(sw,m,Sw.NextFile(output,Path.GetFileNameWithoutExtension(s),".xlsx"),Say,Say);
                    if(args.Contains("--bom-only"))continue;
                    var r=Engine.Generate(sw,m,opts,Say);Say(r.FilePath);
                    Describe(r.Drawing);
                    if(args.Contains("--mutate")&&existing==null&&path.StartsWith(root+"\\fixtures_",StringComparison.OrdinalIgnoreCase)&&new[]{"S13","S15"}.Contains(Path.GetFileNameWithoutExtension(path))){
                        try{SlotTrial(m,r.Drawing);}
                        catch{sw.CloseDoc(r.Drawing.GetTitle());throw;}
                    }
                    try{
                        if(!args.Contains("--no-pdf"))Pdf(r.Drawing,Path.ChangeExtension(r.FilePath,"pdf"));
                    }finally{
                        if(!args.Contains("--keep")&&Sw.Eq(r.Drawing.GetPathName(),r.FilePath)&&r.FilePath.StartsWith(output+"\\",StringComparison.OrdinalIgnoreCase))
                            sw.CloseDoc(r.Drawing.GetTitle());
                    }
                }catch(Exception ex){Say("ERROR "+ex);failures++;}
                finally {if(existing==null&&!args.Contains("--keep"))sw.CloseDoc(m.GetTitle());}
            }
            Say("END failures="+failures+" docs="+sw.GetDocumentCount());
            return failures;
        }catch(Exception ex){Say("ERROR "+ex);return 1;}
    }
}
