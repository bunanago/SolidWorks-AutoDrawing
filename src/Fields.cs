using System;
using System.Linq;
using System.Text.RegularExpressions;
using System.Globalization;
using System.Runtime.InteropServices;
using SolidWorks.Interop.sldworks;
using View=SolidWorks.Interop.sldworks.View;

namespace SwDesk
{
    internal static class Fields
    {
        static readonly Regex Link=new Regex("^\\$PRPSHEET:\\s*\"([^\"]+)\"\\s*$",RegexOptions.IgnoreCase);
        static readonly Regex Generated=new Regex("^\\$PRP:\\s*\"工作台_(长mm|宽mm|高mm|板厚mm|重量kg|表面积m2)\"\\s*$",RegexOptions.IgnoreCase);
        internal static string Computed(PartInfo v,string unit) {
            if(v==null)return null;
            double? n=null;
            switch(unit){
                case "长mm":n=v.Length;break;
                case "宽mm":n=v.Width;break;
                case "高mm":n=v.Height;break;
                case "板厚mm":n=v.Thickness;break;
                case "重量kg":n=v.Kg;break;
                case "表面积m2":n=v.Area;break;
            }
            if(!n.HasValue||!Properties.Finite(n.Value)||n<=0)return null;
            string format=unit=="表面积m2"||unit=="重量kg"&&n.Value<.001?"0.######":"0.###";
            string text=n.Value.ToString(format,CultureInfo.InvariantCulture);
            return text=="0"?n.Value.ToString("0.############",CultureInfo.InvariantCulture):text;
        }
        internal static string Difference(PartInfo v,string linkedText,string shown) {
            var match=Generated.Match((linkedText??"").Trim());
            if(!match.Success)return null;
            string unit=match.Groups[1].Value,expected=Computed(v,unit);
            if(expected==null)return "标题栏的"+unit+"在当前模型中无法确认，请核实后再使用。";
            double actual;
            if(double.TryParse((shown??"").Trim().Replace(',','.'),NumberStyles.Float,CultureInfo.InvariantCulture,out actual)
                && Math.Abs(double.Parse(expected,CultureInfo.InvariantCulture)-actual)<1e-10)return null;
            return "标题栏的"+unit+"显示为“"+(shown??"").Trim()+"”，当前测量为 "+expected+"。请核对版本和测量基准后更新。";
        }
        // Drawing-local measurements are snapshots. Reading back a saved drawing
        // must never silently rewrite a title block, even when its part has changed.
        internal static void Recheck(ModelDoc2 d,PartInfo info,Report report){
            try{
                View format=(View)((DrawingDoc)d).GetFirstView();
                if(format==null)return;
                foreach(Annotation a in Sw.Items(format.GetAnnotations()).OfType<Annotation>()){
                    Note note=a.GetSpecificAnnotation() as Note;
                    if(note==null)continue;
                    string link=note.PropertyLinkedText;
                    if(string.IsNullOrEmpty(link)||!link.Contains("工作台_"))continue;
                    var issue=Difference(info,link,note.GetText());
                    if(issue!=null)report.Warn(issue);
                }
            }catch(COMException ex){report.Warn("未能核对标题栏的工作台测量值，SW 代码 "+ex.ErrorCode);}
        }
        internal static int Clean(ModelDoc2 d,PartInfo info,bool apply){
            if(info==null)return 0;
            int n=0;var v=(View)((DrawingDoc)d).GetFirstView();
            foreach(var a in Sw.Items(v.GetAnnotations()).OfType<Annotation>()){
                var note=a.GetSpecificAnnotation() as Note;if(note==null)continue;
                var match=Link.Match((note.PropertyLinkedText??"").Trim());if(!match.Success)continue;
                string key=match.Groups[1].Value.Trim().ToLowerInvariant(),shown=(note.GetText()??"").Trim();
                if(shown.Length==0)continue;
                bool blank=(new[]{"材料","材质","material","sw-材料(material)"}.Contains(key)&&
                     String.IsNullOrWhiteSpace(info.Material)&&Properties.MaterialText(shown)=="")||
                    (new[]{"代号","图号","图纸编号","图样代号"}.Contains(key)&&String.IsNullOrWhiteSpace(info.Number)&&Properties.PropertyText(shown)=="");
                double number;
                if(new[]{"质量","单重","重量","质量kg","重量kg","sw-质量(mass)"}.Contains(key)&&
                    !info.Kg.HasValue&&String.IsNullOrWhiteSpace(info.Material)&&
                    double.TryParse(shown.Replace(',','.'),NumberStyles.Float,CultureInfo.InvariantCulture,out number))blank=true;
                if(!blank)continue;
                n++;
                if(apply)note.PropertyLinkedText="$PRP:\"工作台_留空\"";
            }
            if(apply&&n>0)d.EditRebuild3();return n;
        }
        public static void Fill(ModelDoc2 d,PartInfo info,Report report){
            if(info==null)return;
            Clean(d,info,true);
            var dr=(DrawingDoc)d;View format=(View)dr.GetFirstView();
            int linked=0;
            foreach(Annotation a in Sw.Items(format.GetAnnotations()).OfType<Annotation>()){
                try{
                    Note note=a.GetSpecificAnnotation() as Note;if(note==null)continue;
                    string original=note.PropertyLinkedText??"";
                    var m=Link.Match(original.Trim());if(!m.Success)continue;
                    string name=m.Groups[1].Value.Trim();
                    string shown=(note.GetText()??"").Trim();
#if DEV
                    if(name=="代号"||name=="图号"||name=="质量"||name=="名称")report.Say("模板关联 "+name+"="+shown+" (#"+info.NumberKey+"="+info.Number+")");
#endif
                    // Never replace existing company data, signatures, dates, check marks or literal labels.
                    if(shown.Length>0&&!shown.StartsWith("$PRP",StringComparison.OrdinalIgnoreCase)&&shown.Trim('"','“','”')!="图样代号"&&shown.Trim('"','“','”')!="图样名称")continue;
                    string key=null,unit=null;
                    switch(name.ToLowerInvariant()){
                        case "图号":case "代号": case "图纸编号":case "图纸号":case "drawing number":
                            if(!String.IsNullOrEmpty(info.Number))key=info.NumberKey;
                            else if(shown.Trim('"','“','”')=="图样代号") { note.PropertyLinkedText="$PRP:\"工作台_图号留空\"";linked++; }
                            break;
                        case "名称":case "零件名称":
                            key="SW-文件名称(File Name)";break;
                        case "材料":case "材质":case "material":
                            if(!String.IsNullOrEmpty(info.Material))key="SW-材料(Material)";break;
                        case "单重":case "重量":case "质量":case "质量kg":case "重量kg":
                            unit="重量kg";break;
                        case "外形长":case "总长":case "最大长度":
                            unit="长mm";break;
                        case "外形宽":case "总宽":case "最大宽度":
                            unit="宽mm";break;
                        case "外形高":case "总高":case "最大高度":
                            unit="高mm";break;
                        case "表面积":case "总表面积":
                            unit="表面积m2";break;
                        case "板厚":
                            unit="板厚mm";break;
                    }
                    if(key!=null&&key!=name&&key.IndexOf('"')<0){
                        note.PropertyLinkedText="$PRPSHEET:\""+key+"\"";
                        linked++;
                    }else if(unit!=null){
                        string text=Computed(info,unit);
                        if(text==null)continue;
                        // Computed values belong to the drawing, never to the user's part or assembly.
                        string attr="工作台_"+unit;
                        var manager=d.Extension.get_CustomPropertyManager("");
                        string raw,resolved;bool valid,isLinked;
                        manager.Get6(attr,false,out raw,out resolved,out valid,out isLinked);
                        if(!string.IsNullOrWhiteSpace(raw)&&raw!=text){
                            report.Warn("模板已有属性 "+attr+"，已保留原值，请核对。");continue;
                        }
                        if(raw==text||manager.Add3(attr,30,text,2)==0){
                            note.PropertyLinkedText="$PRP:\""+attr+"\"";linked++;
                        }else report.Warn("模板属性 "+attr+" 未能写入。");
                    }
                }catch(COMException e){report.Warn("模板栏位无法关联，SW 代码 "+e.ErrorCode);}
            }
            if(linked>0){d.EditRebuild3();report.Say("更新模板已有栏位 "+linked+" 处。");}
        }
    }
}