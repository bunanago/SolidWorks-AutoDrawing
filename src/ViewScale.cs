using System;
using System.Linq;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;
using View=SolidWorks.Interop.sldworks.View;
namespace SwDesk
{
    internal static class ViewScale
    {
        internal static bool Match(string text,double scale){
            var match=Regex.Match((text??"").Replace(',','.'),@"(?<![\d.])(\d+(?:\.\d+)?)\s*[:：/]\s*(\d+(?:\.\d+)?)(?![\d.])");
            if(!match.Success)return false;
            double x,y;
            return double.TryParse(match.Groups[1].Value,NumberStyles.AllowDecimalPoint,CultureInfo.InvariantCulture,out x)&&
                double.TryParse(match.Groups[2].Value,NumberStyles.AllowDecimalPoint,CultureInfo.InvariantCulture,out y)&&
                y>0 && Math.Abs(x/y-scale)<1e-7;
        }
        static bool Linked(Note n){return (n.PropertyLinkedText??"").IndexOf("SW-View Scale",StringComparison.OrdinalIgnoreCase)>=0;}
        static bool Valid(Note n,View v){
            var a=(Annotation)n.GetAnnotation();
            return Linked(n)&&a!=null&&a.Visible!=3&&Match(n.GetText(),v.ScaleDecimal);
        }
        internal static void Verify(View v,Report r) {
            foreach(var n in Sw.Items(v.GetNotes()).OfType<Note>().Where(Linked))
                if(!Valid(n,v))r.Flag(v.Name+" 比例注释没有随视图更新。",v.Name,"");
        }
        internal static void Label(ModelDoc2 drawing,Page page,Report report) {
            var v=page.Iso;
            if(v==null||Math.Abs(page.Scale-v.ScaleDecimal)<1e-7)return;
            if(Sw.Items(v.GetNotes()).OfType<Note>().Any(n=>Valid(n,v)))return;
            var rect=new Box(v);
            double y=rect.B-.001;
            if(y-.006<page.Title.T&&rect.X>page.Title.L-.010 || y-.006<page.Bounds.B ||
                page.TableWidth>0 && rect.X>page.TableRight-page.TableWidth-.010 && y-.006<page.TableTop)y=rect.T+.006;
            if(y>page.Bounds.T || y-.006<page.Bounds.B){
                report.Flag(v.Name+" 轴测比例与主比例不同，需手动确认比例文字位置。",v.Name,"");return;
            }
            drawing.ClearSelection2(true);
            var dd=(DrawingDoc)drawing;
            Note note=null;
            bool keep=false;
            try{
                if(dd.ActivateView(v.Name)){
                    note=drawing.InsertNote("轴测图  $PRP:\"SW-View Scale\"") as Note;
                    if(note!=null){
                        var anno=(Annotation)note.GetAnnotation();
                        anno.SetLeader3((int)swLeaderStyle_e.swNO_LEADER,0,false,false,false,false);
                        note.SetTextJustification((int)swTextJustification_e.swTextJustificationCenter);
                        anno.SetPosition2(rect.X,y,0);
                        drawing.EditRebuild3();
                        keep=Valid(note,v)&&Sw.Items(v.GetNotes()).OfType<Note>().Any(n=>Valid(n,v));
                        if(keep)report.Say("轴测图独立比例已关联 · "+note.GetText());
                    }
                }
            }catch(COMException){}
            finally{
                drawing.ClearSelection2(true);
                if(!keep){
                    if(note!=null){
                        var anno=(Annotation)note.GetAnnotation();
                        Sw.Require(anno.Select3(false,null)&&((SelectionMgr)drawing.SelectionManager).GetSelectedObjectCount2(-1)==1
                            &&drawing.Extension.DeleteSelection2(0),"无法清理未通过验证的轴测比例注释，已停止保存。");
                    }
                    report.Flag(v.Name+" 轴测图比例未能自动关联，请复核。",v.Name,"");
                }
                drawing.ClearSelection2(true);dd.ActivateView("");
            }
        }
    }
}
