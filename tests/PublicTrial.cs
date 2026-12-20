using System;
using System.Linq;
using System.Collections.Generic;
using System.IO;
using System.Globalization;
using System.Runtime.InteropServices;
using SolidWorks.Interop.sldworks;
using SwDesk;
using Path=System.IO.Path;
using View=SolidWorks.Interop.sldworks.View;

// A closed list of public tutorial models. No user-selected or company paths.
// A clean, already running host is required. Never write the input part.
internal static class PublicTrial{
    static string output;
    static readonly Dictionary<string,string> Samples = new Dictionary<string,string>{
        {"C01",@"costing\sheet_metal_part.sldprt"},
        {"C02",@"sheetmetal\formtools\cover.sldprt"},
        {"C03",@"api\sm1-remove-edges.sldprt"},
        {"C04",@"api\SMGussetAPI.SLDPRT"},
        {"C05",@"api\nist_ftc_08_asme1_rc_sw1702_ra.SLDPRT"},
        {"C06",@"swutilities\bracket_a.sldprt"},
        {"C07",@"dimxpert\bracket_auto_manual.sldprt"},
        {"C08",@"api\2012-sm.sldprt"},
        {"C09",@"advdrawings\base plate.sldprt"},
        {"C10",@"api\electronic housing.sldprt"},
        {"C11",@"api\beam with holes.sldprt"},
        {"C12",@"api\toaster base.sldprt"},
        {"C13",@"advdrawings\switch top plate.sldprt"},
        {"C14",@"advdrawings\motor casing.sldprt"},
        {"C15",@"advdrawings\switch bottom plate.sldprt"},
        {"C16",@"api\face_plate_ads_geo.sldprt"},
        {"C17","hood scoop.sldprt"},
        {"C18","strut.sldprt"},
        {"C19","bulk materials chute.sldprt"},
        {"C20","rectangular 2 round.sldprt"},
        {"C21","offset cone.sldprt"},
        {"G01","Panel-posterior.SLDPRT"},{"G02","Cuerpo.SLDPRT"},
        {"G03","Puerta.SLDPRT"},{"G04","pestana-montaje.SLDPRT"},
        {"G05","TE-1719_742924-02_SC1-Cover.SLDPRT"},{"G06","TE-1719_742923-02_SC1-Base.SLDPRT"}
    };
    // Optional, local copies of the GPL-3.0 cabinet parts and MIT housing parts.
    // github.com/eduardorasgado/SolidWorks18MetalSheetProjects @ 25f527aa827848e3f24e0975e74ff5f83e128118
    // github.com/ObeliskInc/obelisk-hardware @ 50bcbc128b59036f84f5400d7a70ac5f46c81f41
    static readonly string[] PublicParts={
        "3F0E46881AB175EBCBA04AD3574E2BE2B08FB587A7777E0CE2066ACF30C2604F",
        "8182004790323F838ABCEE2C26FC4DB0F9B6582219BF17F34709BECE2575A871",
        "C0592595C7468717AF7994A4FF543235628976FF1FFD16DF8D8E4C6735925911",
        "D3A29BEDAFD648902CF8ED61399DEF37707391FBE1920717B5EBD0FC1AD483C4",
        "FEB075FA0798BED918C9398EAA4BBA94B27652459E6958ADA863E596108FA72E",
        "AF7954E3389511ABC8D67D35A553E9B74256185DDA7575EAE4976932824870EA"
    };
    static string LocalCopy(string id){
        string folder=Path.GetFullPath(id=="G05"||id=="G06"?@"runs\public_models_50bcbc1":@"runs\public_models_25f527a");
        string path=Path.Combine(folder,Samples[id]);
        Sw.Require(File.Exists(path)&&(File.GetAttributes(folder)&FileAttributes.ReparsePoint)==0
            &&(File.GetAttributes(path)&(FileAttributes.ReadOnly|FileAttributes.ReparsePoint))==FileAttributes.ReadOnly,"Read-only public file required.");
        using(var f=File.OpenRead(path))using(var hash=System.Security.Cryptography.SHA256.Create())
            Sw.Require(BitConverter.ToString(hash.ComputeHash(f)).Replace("-","")==PublicParts[int.Parse(id.Substring(1))-1],"Unrecognized part file");
        return path;
    }
    static void Log(string line){
        Console.WriteLine(line);
        File.AppendAllText(Path.Combine(output,"review.log"),line+System.Environment.NewLine);
    }
    static string Vals(double[] a){return string.Join(",",a.Select(u=>Sw.F(u*1000)));}
    static void Describe(ModelDoc2 m){
        var solids=Sw.Items(((PartDoc)m).GetBodies2(0,false)).OfType<Body2>().ToArray();
        Log("SOLIDS "+solids.Length+"   "+string.Join(" / ",solids.Select(b=>"faces="+b.GetFaceCount()+" sheet="+b.IsSheetMetal())));
        var list=new List<string>();
        for(var f=(Feature)m.FirstFeature();f!=null;f=(Feature)f.GetNextFeature()){
            var t=f.GetTypeName2();
            if(t.EndsWith("Folder")||t.StartsWith("Ref")||t=="HistoryFolder"||t=="ProfileFeature"||t=="OriginProfileFeature")continue;
            var states=Sw.Items(f.IsSuppressed2(1,null));
            list.Add((states.Length>0&&(bool)states[0]?"[off]":"")+t+"("+f.Name+")");
        }
        Log("FEATURES "+string.Join(" ",list));
        var info=Properties.Read(m,false,Log);
        Log("INFO "+info.Category+" "+info.Length+" x "+info.Width+" x "+info.Height+" t="+info.Thickness+" kg="+info.Kg+" m2="+info.Area);
    }
    static void DescribeDrawing(ModelDoc2 doc){
        foreach(var view in Sw.Views(doc)){
            Log("VIEW "+view.Name+" "+view.GetOrientationName()+" "+view.ScaleDecimal+" "+Vals(Sw.Nums(view.GetOutline())));
            foreach(var d in Sw.Items(view.GetDisplayDimensions()).OfType<DisplayDimension>()){
                var a=(Annotation)d.GetAnnotation();
                string shown="";
                var data=a.GetDisplayData() as DisplayData;
                if(data!=null)for(int i=0;i<data.GetTextCount();i++)shown+=data.GetTextAtIndex(i);
                var dim=d.GetDimension2(0);
                Log("DIM "+d.Type2+" "+d.GetNameForSelection()+" "+Sw.F(Math.Abs(dim.SystemValue)*(d.Type2==3?180/Math.PI:1000))+" ["+shown+"] "+
                    Vals(Sw.Nums(a.GetPosition()))+(a.Visible==3?" hidden":"")+(d.ShowParenthesis?" ref":"")+(d.GetOverride()?" override":"")+
                    " ends "+string.Join("/",Sw.Items(dim.ReferencePoints).OfType<MathPoint>().Select(pt=>Vals(Sw.Nums(pt.ArrayData)))));
            }
        }
    }
    static void Export(SldWorks app,ModelDoc2 doc,string path){
        int e=0,w=0;
        var data=(ExportPdfData)app.GetExportFileData(1);data.ViewPdfAfterSaving=false;data.SetSheets(1,null);
        Sw.Require(!File.Exists(path)&&doc.Extension.SaveAs(path,0,1,data,ref e,ref w)&&e==0&&File.Exists(path),"PDF export "+e);
        Log("PDF "+path);
    }
    [STAThread]static int Main(string[] args){
        try{return Test(args);}catch(Exception exc){Console.WriteLine("FAIL "+exc.GetType().Name+" "+exc.Message);return 1;}
    }
    static int Test(string[] args){
        if(args.Length<2||!File.Exists(@"tests\PublicTrial.cs")||!Directory.Exists("runs"))return 2;
        if(!SwConnection.HasSession())return 3;
        var sw=Desktop.Connect(true);
        Sw.Require(sw!=null&&sw.GetProcessID()==int.Parse(args[0])&&sw.GetDocumentCount()==0&&sw.ActiveDoc==null,"Use an existing empty test instance.");
        string common=System.Environment.GetFolderPath(System.Environment.SpecialFolder.CommonDocuments);
        string sampleRoot=Path.Combine(common,"SOLIDWORKS","SOLIDWORKS "+Compatibility.Check(sw),@"samples\tutorial");
        string library=Path.Combine(System.Environment.GetFolderPath(System.Environment.SpecialFolder.CommonApplicationData),
            "SOLIDWORKS","SOLIDWORKS "+Compatibility.Check(sw),@"design library\parts\sheetmetal\lofted bends");
        int failures=0;
        foreach(string arg in args.Skip(1)){
            var split=arg.Split(':');
            string id=split[0];
            Sw.Require(Samples.ContainsKey(id)&&sw.GetDocumentCount()==0&&sw.ActiveDoc==null,"Only the public test suite in an empty session.");
            var path=id.StartsWith("G",StringComparison.Ordinal)?LocalCopy(id):Path.Combine(int.Parse(id.Substring(1))>=17?library:sampleRoot,Samples[id]);
            Sw.Require(File.Exists(path),"Missing sample "+path);
            var time=File.GetLastWriteTimeUtc(path);
            output=Path.GetFullPath(Path.Combine("runs","公开试图_"+DateTime.Now.ToString("yyyyMMdd_HHmmss_fff")+"_"+id));
            Sw.Require(!Directory.Exists(output),"Output exists");
            Directory.CreateDirectory(output);
            Log("START "+id+" "+Samples[id]+" "+output+" "+Compatibility.Summary(sw));
            int e=0,w=0;
            ModelDoc2 m=null;Report result=null;
            try{
                m=sw.OpenDoc6(path,1,3|64,"",ref e,ref w);
                Sw.Require(m!=null&&Sw.Eq(m.GetPathName(),path)&&m.IsOpenedReadOnly(),"Cannot read sample safely "+e+"/"+w);
                Sw.Activate(sw,m);
                Log("OPEN "+e+"/"+w+" config "+Sw.Config(m));
                bool prior=sw.CommandInProgress;
                try{sw.CommandInProgress=true;Describe(m);}finally{sw.CommandInProgress=prior;}
                if(split.Length>1&&split[1]=="info")continue;
                var settings=new Settings{OutputFolder=output,VerifyOpen=true};
                if(split.Length>1&&split[1]!="")settings.MainDirection=split[1];
                if(split.Length>2&&split[2]!="")settings.DefaultSheet=split[2];
                result=Engine.Generate(sw,m,settings,Log);
                var d=result.Drawing;
                Sw.Require(d!=null&&Sw.Eq(d.GetPathName(),result.FilePath)&&result.FilePath.StartsWith(output+"\\",StringComparison.OrdinalIgnoreCase),"Wrong drawing");
                Log("DRAWING "+result.FilePath);
                Export(sw,d,Path.Combine(output,id+".pdf"));
                var audit=Audit.Recheck(sw,d,Log);
                Log("RESULT "+id+" views="+result.Views+" dims="+result.VisibleDimensions+" create="+result.Issues.Count+" recheck="+audit.Issues.Count);
                prior=sw.CommandInProgress;
                try{sw.CommandInProgress=true;DescribeDrawing(d);}finally{sw.CommandInProgress=prior;}
            }catch(Exception ex){Log("FAIL "+id+" "+ex);failures++;}
            finally{
                if(result!=null&&result.Drawing!=null&&result.FilePath.StartsWith(output+"\\",StringComparison.OrdinalIgnoreCase)
                    &&Sw.Eq(result.Drawing.GetPathName(),result.FilePath))sw.CloseDoc(result.Drawing.GetTitle());
                if(m!=null&&Sw.Eq(m.GetPathName(),path)&&m.IsOpenedReadOnly())sw.CloseDoc(m.GetTitle());
                bool ok=File.GetLastWriteTimeUtc(path)==time&&sw.GetDocumentCount()==0&&sw.ActiveDoc==null;
                Log("END "+id+" unchanged="+(File.GetLastWriteTimeUtc(path)==time)+" docs="+sw.GetDocumentCount());
                Sw.Require(ok,"Inspect changed input or pending window before continuing.");
            }
        }
        return failures==0?0:1;
    }
}
