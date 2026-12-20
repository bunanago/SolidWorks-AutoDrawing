using System;
using System.Linq;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using SolidWorks.Interop.sldworks;
namespace SwDesk {
internal static class HoleDetail {
    internal static bool ShortThread(bool through,string size,string fields){
        if(!through||String.IsNullOrWhiteSpace(size)||String.IsNullOrEmpty(fields))return false;
        // Keep blind depths, optional countersinks, pipe thread and special thread details.
        return System.Text.RegularExpressions.Regex.IsMatch(size.Trim(),@"^[Mm]\d+(?:[.,]\d+)?(?:\s*[xX×]\s*\d+(?:[.,]\d+)?)?$")&&
            fields.IndexOf("<hw-threaddesc>",StringComparison.OrdinalIgnoreCase)>=0&&
            fields.IndexOf("<hw-thru>",StringComparison.OrdinalIgnoreCase)>=0&&
            !System.Text.RegularExpressions.Regex.IsMatch(fields,@"(?i)hw-(cs|cb|threaddepth|near|far)|HOLE-(SINK|DEPTH|SPOT)|\bLH\b|左旋");
    }
    internal static string LiveCaption(int count){
        return (count>1?"<NUM_INST>×":"")+"<hw-threaddesc>";
    }
    internal static bool Linked(DisplayDimension d){
        if(!d.IsHoleCallout())return false;
        string t=(d.GetText(5)??"")+(d.GetText(7)??"");
        return t.IndexOf("<hw-",StringComparison.OrdinalIgnoreCase)>=0;
    }
    internal static bool Insert(Maker m,Profile p,Seg circle,string thread,bool through,int count){
        if(!m.Draw.ActivateView(p.Name))return false;
        var q=Leaders.Place(m,p,circle,thread.Length>0?.025:.036,false,new P());
        for(int method=0;method<2;method++){
            DisplayDimension call=null;
            try{
                m.D.ClearSelection2(true);
                if(!m.Select(p,circle.Link,false,method))continue;
                call=m.Draw.AddHoleCallout2(q.X,q.Y,0) as DisplayDimension;
                if(call==null)continue;
                var a=(Annotation)call.GetAnnotation();
                if(!call.IsHoleCallout()||a==null||a.IsDangling()){m.Remove(call);call=null;continue;}
                m.D.EditRebuild3();
                string primary=call.GetText(5)??"",above=call.GetText(7)??"";
                if(ShortThread(through,thread,primary+above)){
                    string original=call.GetText(4)??"";
                    call.SetText(3,"");call.SetText(4,"");
                    call.SetText(1,LiveCaption(count));m.D.EditRebuild3();
                    string current=(call.GetText(1)??"").Replace(" ","");
                    if(!Linked(call)||current.Contains("<")||Coverage.Count(current)!=count||
                        !System.Text.RegularExpressions.Regex.IsMatch(current,@"(?i)^(?:\d+[×x])?M\d")){
                        call.SetText(1,primary);call.SetText(3,above);call.SetText(4,original);m.D.EditRebuild3();
                    }
                }
                if(!Linked(call)||a.IsDangling()){m.Remove(call);call=null;continue;}
                m.R.Say(p.Name+" · 原生孔标注 "+call.GetText(3)+" "+call.GetText(1));
                return true;
            }catch(COMException){if(call!=null)m.Remove(call);}
            finally{m.D.ClearSelection2(true);}
        }
        return false;
    }
    // Dimension equality is defined in the view plane. Two 60 mm runs
    // can locate different stations. A scalar comparison loses one of them.
    internal static string Span(P a,P b){
        bool x=Math.Abs(a.Y-b.Y)<1e-7;
        if(!x&&Math.Abs(a.X-b.X)>1e-7)return null;
        double low=Math.Min(a.At(x),b.At(x)),high=Math.Max(a.At(x),b.At(x));
        if(high-low<1e-7)return null;
        return (x?"X":"Y")+Details.Key(low)+"|"+Details.Key(high);
    }
    internal static void Unique(Maker m){
        foreach(var p in m.Profiles.Where(s=>s.Measured)){
            var seen=new Dictionary<string,DisplayDimension>();
            var remove=new List<DisplayDimension>();
            foreach(DisplayDimension dd in Audit.Dims(p.V)){
                try{
                    if(dd.Type2!=2||dd.GetOverride()||!dd.ShowDimensionValue||dd.IsHoleCallout()||
                        !String.IsNullOrEmpty(dd.GetText(1))||!String.IsNullOrEmpty(dd.GetText(2)))continue;
                    var ann=(Annotation)dd.GetAnnotation();
                    if(ann==null||ann.Visible==3||ann.IsDangling())continue;
                    var display=ann.GetDisplayData() as DisplayData;
                    if(display==null||display.GetArrowHeadCount()!=2)continue;
                    var a=Sw.Nums(display.GetArrowHeadAtIndex2(0));var b=Sw.Nums(display.GetArrowHeadAtIndex2(1));
                    if(a.Length<2||b.Length<2)continue;
                    string key=Span(new P(a),new P(b));
                    if(key==null)continue;
                    key+="|"+Details.Key(Math.Abs(dd.GetDimension2(0).SystemValue));
                    DisplayDimension first;
                    if(seen.TryGetValue(key,out first)){
                        // Only collapse an envelope paired with a more specific bend
                        // dimension. A coincident span on two different flanges is not proof.
                        if(m.IsEnvelope(first)){remove.Add(first);seen[key]=dd;}
                        else if(m.IsEnvelope(dd))remove.Add(dd);
                    }else seen.Add(key,dd);
                }catch(COMException){}
            }
            if(remove.Count>0){m.Draw.ActivateView(p.Name);foreach(var dd in remove)m.Remove(dd);m.R.Say(p.Name+" 合并重复尺寸 "+remove.Count);}
        }
    }
}
}