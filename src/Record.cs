using System;
using System.Linq;
using System.Collections.Generic;
using System.Globalization;
using System.Runtime.InteropServices;
using SolidWorks.Interop.sldworks;
using View=SolidWorks.Interop.sldworks.View;

namespace SwDesk
{
    // Minimal drawing-local baseline. A recheck later in the week must still catch
    // a removed overall dimension after the original Report has gone out of scope.
    // The row contains only counts, without file paths or model properties.
    internal static class Record
    {
        const string Field="SWDesk_首版项目数";
        static readonly string[] Labels={"关联视图","可见尺寸","腰孔组合注释","孔或圆直径","角度尺寸","材料及孔表","数字序号","参考尺寸","板厚标注"};
        internal static int[] Count(ModelDoc2 drawing,Report report){
            var views=Sw.Views(drawing);
            int[] actual={views.Length,0,0,0,0,report.Tables,report.Balloons,0,0};
            foreach(View v in views){
                foreach(var dim in Audit.Dims(v)){
                    var a=(Annotation)dim.GetAnnotation();
                    if(a==null||a.Visible==3)continue;
                    actual[1]++;
                    if(dim.Type2==6)actual[3]++;
                    if(dim.Type2==3)actual[4]++;
                    if(dim.ShowParenthesis)actual[7]++;
                    if((dim.GetText(1)??"").Trim().StartsWith("t=",StringComparison.OrdinalIgnoreCase))actual[8]++;
                }
                actual[2]+=Sw.Items(v.GetNotes()).OfType<Note>().Count(n=>{
                    string content=n.PropertyLinkedText??"";
                    return content.Contains("\"×\"")&&content.Contains("@")&&((Annotation)n.GetAnnotation()).Visible!=3;
                });
            }
            report.VisibleDimensions=actual[1];report.SlotNotes=actual[2];
            report.DiameterCount=actual[3];report.AngleCount=actual[4];
            report.ReferenceCount=actual[7];report.GaugeCount=actual[8];
            return actual;
        }
        internal static List<string> Compare(string saved,int[] counts){
            var problems=new List<string>();
            if(string.IsNullOrEmpty(saved))return problems;
            var tokens=saved.Split('|');
            if(tokens.Length!=Labels.Length+1||tokens[0]!="v1"){
                problems.Add("原始出图计数格式已改变，请按设计要求复核。");return problems;
            }
            for(int i=0;i<Labels.Length;i++){
                int reference;
                if(!int.TryParse(tokens[i+1],NumberStyles.None,CultureInfo.InvariantCulture,out reference)||reference<0){
                    problems.Add("首版"+Labels[i]+"记录无效。");continue;
                }
                if(counts[i]<reference)problems.Add("首版有 "+reference+" 项"+Labels[i]+"，当前仅 "+counts[i]+" 项，需确认是否有意移除或隐藏。");
            }
            return problems;
        }
        static int First(ModelDoc2 drawing) {
            var d=(DrawingDoc)drawing;
            var sheet=(Sheet)d.GetCurrentSheet();
            var names=Sw.Items(d.GetSheetNames()).OfType<string>().ToArray();
            return Array.IndexOf(names,sheet.GetName());
        }
        internal static void Process(ModelDoc2 drawing,Report r,bool write) {
            try{
                var actual=Count(drawing,r);
                if(First(drawing)!=0)return;
                var props=drawing.Extension.get_CustomPropertyManager("");
                string raw,text;bool resolved,linked;
                props.Get6(Field,false,out raw,out text,out resolved,out linked);
                if(write){
                    string stored="v1|"+string.Join("|",actual);
                    if(!string.IsNullOrWhiteSpace(raw)&&!raw.StartsWith("v1|",StringComparison.Ordinal)){
                        r.Warn("模板已有同名属性，未写入复核计数。");return;
                    }
                    if(props.Add3(Field,30,stored,2)!=0)r.Warn("工作台无法在新图保留后续复核所需的项目计数。");
                }else foreach(var item in Compare(raw,actual))r.Warn(item);
            }catch(COMException){r.Warn("读取首版出图项目计数失败。");}
        }
    }
}
