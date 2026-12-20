using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;
using System.Runtime.InteropServices;
using SolidWorks.Interop.sldworks;
using View=SolidWorks.Interop.sldworks.View;
using Path=System.IO.Path;

namespace SwDesk
{
    public static class RuleBook
    {
        public static readonly string[] Papers={"自动","A4","A3","A2","A1","A0"};
        public static readonly string[] Fronts={"自动","前视","后视","左视","右视","上视","下视"};
        static readonly double[] Short={0,210,297,420,594,841};
        static readonly double[] Long={0,297,420,594,841,1189};
        public const string Invariants="成形图  ·  切边不可见  ·  省略折弯 R 与常规直角  ·  外尺寸优先  ·  腰孔按宽×总长标注并定位几何中心";
        public static string Home{
            get {return Path.Combine(System.Environment.GetFolderPath(System.Environment.SpecialFolder.LocalApplicationData),"SwDesk","v1");}
        }
        public static string DefaultFile{get{return Path.Combine(Home,"settings.json");}}
        public static string KnowledgeFolder{
            get{
                string folder=Path.GetDirectoryName(typeof(RuleBook).Assembly.Location);
                if(Directory.Exists(Path.Combine(folder,"docs")))return Path.Combine(folder,"docs");
                return Path.GetFullPath(Path.Combine(folder,"..","docs"));
            }
        }
        internal static string PaperName(double width,double height) {
            for(int i=1;i<Papers.Length;i++)if(Math.Abs(Math.Min(width,height)*1000-Short[i])<2&&Math.Abs(Math.Max(width,height)*1000-Long[i])<2)return Papers[i];
            return "自定义";
        }
        static bool ValidText(string value,int max) {
            return value!=null&&value.Length<=max&&!value.Any(c=>c=='\0'||c=='\u202e'||c=='\u202d');
        }
        internal static void Validate(Settings o) {
            Sw.Require(Papers.Contains(o.DefaultSheet)&&Fronts.Contains(o.MainDirection),"无法识别图幅或主视方向。");
            Sw.Require(o.DimGap>=6&&o.DimGap<=14,"尺寸线间距须在 6 至 14 mm 之间。");
            Sw.Require(o.HoleTableThreshold>=16&&o.HoleTableThreshold<=300,"孔表门槛须在 16 至 300 之间。");
            Sw.Require(o.TitleWidth>=60&&o.TitleWidth<=350&&o.TitleHeight>=25&&o.TitleHeight<=150,"标题栏预留尺寸超出可用范围。");
            Sw.Require(ValidText(o.NumberField,160)&&!Regex.IsMatch(o.NumberField,"[\"<>\\r\\n\\$]")&&!string.IsNullOrWhiteSpace(o.NumberField),"请输入有效的模型图号属性名。");
            Sw.Require(ValidText(o.RuleTitle,80)&&ValidText(o.ManualChecks,4000),"规则名称或审签清单过长。");
            foreach(string path in new[]{o.Template,o.OutputFolder,o.AssemblyTable,o.WeldTable}){
                Sw.Require(ValidText(path,1000),"模板或输出路径无效。");
            }
        }
        internal static string Serialize(Settings o,bool paths) {
            Validate(o);
            var dict=new Dictionary<string,object> {
                {"Schema",1},{"RuleTitle",o.RuleTitle},{"MainDirection",o.MainDirection},{"DefaultSheet",o.DefaultSheet},
                {"NumberField",o.NumberField},{"ShowIso",o.ShowIso},{"IncludeTable",o.IncludeTable},
                {"DimGap",o.DimGap},{"HoleTableThreshold",o.HoleTableThreshold},{"TitleWidth",o.TitleWidth},
                {"TitleHeight",o.TitleHeight},{"ManualChecks",o.ManualChecks},{"UseReference",o.UseReference}
            };
            if(paths){dict["Template"]=o.Template;dict["OutputFolder"]=o.OutputFolder;dict["AssemblyTable"]=o.AssemblyTable;dict["WeldTable"]=o.WeldTable;}
            var json=new JavaScriptSerializer();
            return "{\r\n"+string.Join(",\r\n",dict.Select(k=>"  "+json.Serialize(k.Key)+" : "+json.Serialize(k.Value)))+"\r\n}\r\n";
        }
        static double Number(object value){
            double n;
            Sw.Require(value!=null&&Double.TryParse(Convert.ToString(value,CultureInfo.InvariantCulture),NumberStyles.Float,CultureInfo.InvariantCulture,out n),"规则应使用数字。");
            return Convert.ToDouble(value,CultureInfo.InvariantCulture);
        }
        internal static Settings Parse(string raw,Settings seed,bool paths){
            Sw.Require(raw!=null&&raw.Length<=65536&&!raw.Contains("__type"),"规则文件太大或含有不支持的类型字段。");
            var dict=new JavaScriptSerializer{MaxJsonLength=65536,RecursionLimit=5}.DeserializeObject(raw) as Dictionary<string,object>;
            Sw.Require(dict!=null,"请使用工作台导出的 JSON 规则。");
            var o=seed.Clone();
            foreach(var k in dict){
                var val=k.Value;
                Sw.Require(val is string||val is bool||val is int||val is decimal||val is double,"仅接受文本、数字和开关。");
                switch(k.Key) {
                    case "Schema":Sw.Require(Number(val)==1,"规则版本不支持。");break;
                    case "RuleTitle":o.RuleTitle=(string)val;break;
                    case "DefaultSheet":o.DefaultSheet=(string)val;break;
                    case "MainDirection":o.MainDirection=(string)val;break;
                    case "NumberField":o.NumberField=(string)val;break;
                    case "ShowIso":o.ShowIso=(bool)val;break;
                    case "IncludeTable":o.IncludeTable=(bool)val;break;
                    case "UseReference":o.UseReference=(bool)val;break;
                    case "HoleTableThreshold":double threshold=Number(val);Sw.Require(threshold==Math.Floor(threshold),"孔数必须是整数。");o.HoleTableThreshold=(int)threshold;break;
                    case "DimGap":o.DimGap=Number(val);break;
                    case "TitleWidth":o.TitleWidth=Number(val);break;
                    case "TitleHeight":o.TitleHeight=Number(val);break;
                    case "ManualChecks":o.ManualChecks=(string)val;break;
                    case "Template":if(paths)o.Template=(string)val;break;
                    case "OutputFolder":if(paths)o.OutputFolder=(string)val;break;
                    case "AssemblyTable":if(paths)o.AssemblyTable=(string)val;break;
                    case "WeldTable":if(paths)o.WeldTable=(string)val;break;
                    default:throw new InvalidOperationException("无法识别规则字段 "+k.Key);
                }
            }
            Validate(o);
            return o;
        }
        public static Settings Read(string file,Settings seed,bool paths){
            Sw.Require(new FileInfo(file).Length<=65536,"规则文件超过 64 KB。");
            return Parse(File.ReadAllText(file,Encoding.UTF8),seed,paths);
        }
        public static Settings Load(){
            return File.Exists(DefaultFile)?Read(DefaultFile,new Settings(),true):new Settings();
        }
        public static void Save(Settings o){
            Directory.CreateDirectory(Home);
            string content=Serialize(o,true);
            string file=DefaultFile,tmp=file+"."+Guid.NewGuid().ToString("N")+".tmp";
            File.WriteAllText(tmp,content,new UTF8Encoding(false));
            if(File.Exists(file))File.Replace(tmp,file,null);else File.Move(tmp,file);
        }
        public static Settings Interpret(string text,Settings seed) {
            Sw.Require(ValidText(text,4000)&&!String.IsNullOrWhiteSpace(text),"请先输入公司的制图要求。");
            var next=seed.Clone();
            var review=new List<string>();
            foreach(string line in Regex.Split(text,"[。；;\\n\\r，,]+").Select(z=>z.Trim()).Where(z=>z.Length>0)){
                Match m;
                if((m=Regex.Match(line,@"^(?:图幅|图纸大小|默认图幅|纸张|优先使用)\s*[为用设成选是 =:：]*\s*(自动|A[0-4])$",RegexOptions.IgnoreCase)).Success){
                    next.DefaultSheet=m.Groups[1].Value.ToUpperInvariant();continue;
                }
                if((m=Regex.Match(line,@"^(?:主视图|主视方向|主视)\s*[为用设成选是 =:：]*\s*(自动|[前后左右上下]视)图?$")).Success){
                    next.MainDirection=m.Groups[1].Value;continue;
                }
                if((m=Regex.Match(line,@"^(?:尺寸线?间距|标注间距)\s*[为用设成选是 =:：]*\s*(\d+(?:\.\d+)?)\s*(?:mm|毫米)?$",RegexOptions.IgnoreCase)).Success){
                    next.DimGap=Number(m.Groups[1].Value);continue;
                }
                if((m=Regex.Match(line,@"^孔表(?:门槛|阈值)?\s*[为用设成选是 =:：]*\s*(\d+)\s*(?:孔|个)?$")).Success){
                    next.HoleTableThreshold=int.Parse(m.Groups[1].Value);continue;
                }
                if((m=Regex.Match(line,@"^图号(?:读取|字段|属性|取自)\s*[为用是 =:：]*\s*(.{1,80})$")).Success){
                    next.NumberField=m.Groups[1].Value.Trim('“','”','"');continue;
                }
                if(Regex.IsMatch(line,@"^(不需要|关闭|取消|不出|不显示|隐藏)(等轴测|轴测|等轴测图|轴测图)$")){next.ShowIso=false;continue;}
                if(Regex.IsMatch(line,@"^(需要|打开|增加|显示|保留|出)(等轴测|轴测|等轴测图|轴测图)$")){next.ShowIso=true;continue;}
                if(new[]{"不出展开图","不要展开图","不需要展开图","切边不可见","不标折弯R","不标折弯圆角","优先尺寸标注","腰孔中心定位","装配体插入明细表"}.Contains(line)){
                    if(line.Contains("明细表"))next.IncludeTable=true;
                    continue;
                }
                review.Add(line);
            }
            next.ManualChecks=Append(next.ManualChecks,review);
            Validate(next);return next;
        }
        internal static Settings FromAssistant(string[] normalized,Settings seed){
            // Do not pass arbitrary text under "review" back to the preference
            // parser. It can contain punctuation or configuration-like phrases.
            var candidate=seed.Clone();
            var manual=new List<string>();
            const string prefix="人工复核 ";
            foreach(string item in normalized){
                if(item.StartsWith(prefix,StringComparison.Ordinal)){
                    manual.Add(item.Substring(prefix.Length));continue;
                }
                if(!Regex.IsMatch(item,@"\A(?:图幅 (?:自动|A[0-4])|主视方向 (?:自动|[前后左右上下]视)|尺寸线间距 \d{1,2}(?:\.\d+)?|孔表门槛 \d{1,3}|图号字段 [\w .()（）-]{1,80}|(?:显示|隐藏)轴测图)\z"))
                    manual.Add(item);
                else candidate=Interpret(item,candidate);
            }
            candidate.ManualChecks=Append(candidate.ManualChecks,manual);
            Validate(candidate);return candidate;
        }
        internal static string Append(string existing,IEnumerable<string> lines) {
            return string.Join("\r\n",Regex.Split(existing??"","[\\r\\n]+").Concat(lines).Select(t=>t.Trim()).Where(t=>t.Length>0).Distinct());
        }
        public static string Summary(Settings o){
            return o.RuleTitle+"\r\n图幅  "+o.DefaultSheet+"     主视  "+o.MainDirection+"     轴测图  "+(o.ShowIso?"开":"关")+
                "\r\n尺寸线间距  "+Sw.F(o.DimGap)+" mm     分散孔表门槛  "+o.HoleTableThreshold+
                "\r\n图号  "+o.NumberField+"     整架明细表  "+(o.IncludeTable?"开":"关")+
                "\r\n手选测量基准  "+(o.UseReference?"开":"关")+"     标题栏  "+Sw.F(o.TitleWidth)+" × "+Sw.F(o.TitleHeight)+" mm"+
                (string.IsNullOrWhiteSpace(o.ManualChecks)?"":"\r\n\r\n须人工复核的公司要求\r\n"+o.ManualChecks);
        }
    }
}
