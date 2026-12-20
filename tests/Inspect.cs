using System;
using System.IO;
using System.Linq;
using System.Collections;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;
using View = SolidWorks.Interop.sldworks.View;
class Inspect {
 static SldWorks sw;
 static string S(object x) {
    if(x==null) return "-"; if(x is Array)return string.Join(",",((Array)x).Cast<object>().Select(S));
    if(x is double)return ((double)x).ToString("0.######"); return x.ToString();
 }
 static void Log(params object[] msg){Console.WriteLine(string.Join(" ",msg.Select(S)));Console.Out.Flush();}
 public static object[] Ar(object o){return (o as object[])??new object[0];}
 static void Report(ModelDoc2 m,bool geo){
    Log(m.GetTitle(),m.GetType(),m.GetPathName(),m.GetSaveFlag(),m.IsOpenedReadOnly());
    if(m.GetType()!=3)Log("views:",m.GetModelViewNames(),"cfg:",m.GetConfigurationNames(),m.ConfigurationManager.ActiveConfiguration.Name);
    if(m.GetType()!=3){
        var q=SwDesk.Properties.Read(m,false,s=>Log("! ",s));
        Log("properties",q.Category,q.Number,q.Name,q.Material,"mm",q.Length,q.Width,q.Height,"t",q.Thickness,"kg",q.Kg,"area",q.Area);
    }
    if(m.GetType()==1) {
       PartDoc p=(PartDoc)m;object[] bodies=Ar(p.GetBodies2(0,false));Log("bodies",bodies.Length,"weld",p.IsWeldment(),"bbox",p.GetPartBox(true));
       foreach(Body2 b in bodies.Take(3)){Log(b.Name,"sheet",b.IsSheetMetal(),"faces",b.GetFaceCount());}
       if(geo)for(Feature f=(Feature)m.FirstFeature();f!=null;f=(Feature)f.GetNextFeature())Log(f.GetTypeName2(),f.Name);
    }else if(m.GetType()==2) {AssemblyDoc aa=(AssemblyDoc)m;Log("box",aa.GetBox(0),"all",Ar(aa.GetComponents(false)).Length);
       foreach(Component2 c in Ar(aa.GetComponents(true)).Take(15))Log(c.Name2,c.ReferencedConfiguration,c.GetSuppression2(),c.GetModelDoc2()!=null);
    }else if(m.GetType()==3){DrawingDoc d=(DrawingDoc)m; Sheet s=(Sheet)d.GetCurrentSheet();Log("sheet",s.GetName(),s.GetSize(ref W,ref H),W,H,s.GetProperties2(),s.GetTemplateName());
      for(View v=(View)d.GetFirstView();v!=null;v=(View)v.GetNextView()){
        Log("view",v.Name,v.Type,v.Position,v.GetOutline(),v.ScaleDecimal,v.GetDisplayDimensionCount(),v.GetAnnotationCount());
        if(v.Type==1){
         if(geo) foreach(Annotation a in Ar(v.GetAnnotations())){
           Note n=a.GetSpecificAnnotation() as Note; if(n!=null)Log("note",S(a.GetPosition()),n.PropertyLinkedText,n.GetText());
         }continue;
        }
        Log(v.GetOrientationName(),v.ReferencedConfiguration,v.ModelToViewTransform.ArrayData);
        if(geo){
         Component2 comp=v.RootDrawingComponent.Component;
         var edges=Ar(v.GetVisibleEntities2(comp,1));
         Log("edges",edges.Length,"vertices",Ar(v.GetVisibleEntities2(comp,2)).Length);
         foreach(Edge e in edges.Take(8)){
          Curve c=(Curve)e.GetCurve();CurveParamData cp=e.GetCurveParams3();
          Log(cp.CurveType,cp.StartPoint,cp.EndPoint,cp.UMinValue,cp.UMaxValue,c.IsCircle()?c.CircleParams:null);
         }
         foreach(DisplayDimension dim in Ar(v.GetDisplayDimensions())){var a=(Annotation)dim.GetAnnotation();
          Log("dim",dim.Type2,dim.GetDimension2(0).SystemValue,dim.GetNameForSelection(),a.GetPosition(),a.GetAttachedEntityTypes(),a.IsDangling());
         }
        }
      }
    }
 }
 static double W,H;
 static string SampleFolder=Path.Combine(System.Environment.GetFolderPath(System.Environment.SpecialFolder.CommonDocuments),@"SOLIDWORKS\SOLIDWORKS 2022\samples\tutorial\api");
 [STAThread] static int Main(string[] args) {
  try{
    try {sw=(SldWorks)Marshal.GetActiveObject("SldWorks.Application");}
    catch(COMException) { if(!args.Contains("--start"))throw; sw=(SldWorks)Activator.CreateInstance(Type.GetTypeFromProgID("SldWorks.Application.30")); sw.Visible=true;sw.UserControl=true; }
    args=args.Where(x=>x!="--start").ToArray();
    Log("Connected",sw.RevisionNumber(),"Template",sw.GetUserPreferenceStringValue(10),sw.GetUserPreferenceStringValue(7));
    if(args.Length==0) {foreach(ModelDoc2 d in Ar(sw.GetDocuments()))Log(d.GetTitle(),d.GetSaveFlag());return 0;}
    foreach(string path in args){
     int err=0,warn=0;
     if(path=="--active"){Report((ModelDoc2)sw.ActiveDoc,true); continue;}
     if(path.EndsWith(".drwdot",StringComparison.OrdinalIgnoreCase)){
        ModelDoc2 m=(ModelDoc2)sw.NewDocument(Path.Combine(sw.GetUserPreferenceStringValue(6).TrimEnd(';'),path),0,0,0);
        if(m!=null)try{Report(m,true);}finally{sw.CloseDoc(m.GetTitle());}continue;
     }
     var full=Path.GetFullPath(Path.Combine(SampleFolder,path));
     int type=full.ToLowerInvariant().EndsWith("asm")?2:(full.ToLowerInvariant().EndsWith("drw")?3:1);
     ModelDoc2 existing=sw.GetOpenDocumentByName(full) as ModelDoc2;
     var doc=existing??sw.OpenDoc6(full,type,3|64,"",ref err,ref warn);Log(path,"Open",err,warn,existing!=null);
     if(doc!=null)try{Report(doc,args.Length==1);}finally{if(existing==null)sw.CloseDoc(doc.GetTitle());}
    }
    return 0;
  }catch(Exception e){Console.WriteLine(e);return 1;}
 }
}
