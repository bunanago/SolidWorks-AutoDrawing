using System;
using System.Collections.Generic;
using System.Linq;

namespace SwDesk
{
    // Only code-defined categories and aggregate integer counts can leave this
    // boundary. Never serialize Report, a Finding, a property, or a COM object.
    internal static class ReviewDigest
    {
        internal static string Topic(string raw){
            string t=raw??"";
            if(t.StartsWith("公司复核",StringComparison.Ordinal))return "企业人工复核";
            if(t.Contains("悬空")||t.Contains("替换")||t.Contains("首版")||t.Contains("隐藏"))return "悬空、隐藏或替换";
            if(t.Contains("引用")||t.Contains("配置")||t.Contains("关联模型"))return "模型和配置";
            if(t.Contains("展开")||t.Contains("切边"))return "视图状态";
            if(t.Contains("重叠")||t.Contains("越界")||t.Contains("超出")||t.Contains("间距")||t.Contains("穿过")||t.Contains("纸面")||t.Contains("打印效果")||t.Contains("投影范围")||t.Contains("图框内边"))return "图面与间距";
            if(t.Contains("槽")||t.Contains("孔")||t.Contains("圆形")||t.Contains("矩形口")||t.Contains("缺口"))return "孔槽和开口";
            if(t.Contains("外形")||t.Contains("板厚"))return "外形与板厚";
            if(t.Contains("折弯")||t.Contains("夹角")||t.Contains("分爪"))return "成形边与角度";
            if(t.Contains("标题栏")||t.Contains("重量")||t.Contains("材料")||t.Contains("质量")||t.Contains("密度"))return "物性与标题栏";
            if(t.Contains("序号")||t.Contains("气泡")||t.Contains("明细")||t.Contains("BOM"))return "明细表与引线";
            if(t.Contains("定位")||t.Contains("中心")||t.Contains("基准"))return "定位基准";
            return "其他待核";
        }
        internal static string Make(Report r){
            if(r==null)throw new ArgumentNullException("r");
            string type=r.IsAssembly?"装配体总图":r.Info!=null&&r.Info.Thickness.HasValue?"钣金成形图":"零件图";
            var lines=new List<string>{
                "本机独立复查统计，仅供审签建议",
                "图种  "+type,
                "视图数  "+r.Views+"    可见尺寸数  "+r.VisibleDimensions+"    参考尺寸数  "+r.ReferenceCount,
                "直径标注数  "+r.DiameterCount+"    角度标注数  "+r.AngleCount+"    板厚标注数  "+r.GaugeCount,
                "表格数  "+r.Tables+"    数字气泡数  "+r.Balloons
            };
            if(r.IsAssembly&&r.BomRows>=0)
                lines.Add("可核对明细行数  "+r.BomRows+"    有对应序号的明细行数  "+r.NumberedRows);
            if(!r.IsAssembly){
                if(r.BendCount>=0)lines.Add("识别折弯数  "+r.BendCount+"    非直角折弯数  "+r.NonSquare);
                if(r.VerifiedBends>=0)lines.Add("已核实折弯外边及内角项数  "+r.VerifiedBends+"    可判定项数  "+r.ExpectedBends);
                if(r.VerifiedOpenings>=0){
                    lines.Add("实体圆通孔数  "+r.Holes+"    直腰孔数  "+r.Slots+"    腰孔组合引线数  "+r.SlotNotes);
                    lines.Add("已核实孔槽标注数  "+r.VerifiedOpenings+"    识别的孔槽合计  "+(r.Holes+r.Slots));
                }else lines.Add("圆通孔与直腰孔独立检查未完成或不适用");
                if(r.VerifiedEnvelope>=0)lines.Add("已核实外形及板厚项数  "+r.VerifiedEnvelope+"    应核项目数  "+r.ExpectedEnvelope);
            }
            var pending=r.Issues.Where(f=>!f.Advisory).ToArray();
            lines.Add("本机待核项目数  "+pending.Length);
            foreach(var topic in pending.GroupBy(f=>Topic(f.Message)).OrderByDescending(g=>g.Count()).ThenBy(g=>g.Key))
                lines.Add("  "+topic.Key+"  "+topic.Count()+" 项");
            lines.Add("计数不含未识别的加工特征。仍需对图形、工艺、公差和打印效果进行人工审签。");
            return string.Join("\r\n",lines);
        }
        internal static string LocalSummary(Report r){
            var values=new List<string>();
            if(r.VerifiedEnvelope>=0)values.Add((r.Info!=null&&r.Info.Thickness.HasValue?"外形及板厚 ":"外形 ")+r.VerifiedEnvelope+"/"+r.ExpectedEnvelope);
            if(r.VerifiedOpenings>=0&&r.Holes+r.Slots>0)values.Add("孔槽 "+r.VerifiedOpenings+"/"+(r.Holes+r.Slots));
            if(r.VerifiedBends>=0)values.Add("折弯外边及内角 "+r.VerifiedBends+"/"+r.ExpectedBends);
            if(r.BomRows>=0)values.Add("明细行对应序号 "+r.NumberedRows+"/"+r.BomRows);
            return (values.Count==0?"本轮未发现已检查项目异常。":"已核实   "+string.Join("   ",values)+"\r\n")+
                "仍需核对加工要素、基准、尺寸链与设计要求。";
        }
        internal static bool IsFresh(string prepared,bool sameDocument,string current){
            return sameDocument&&!string.IsNullOrEmpty(prepared)&&string.Equals(prepared,current,StringComparison.Ordinal);
        }
        internal static void Append(Report report,bool codex,string[] suggestions){
            foreach(var text in suggestions){
                var item=new Finding{Advisory=true,Message=(codex?"Codex 建议 · ":"API 建议 · ")+text};
                report.Issues.Add(item);
                report.Say(item.Message);
            }
            if(suggestions.Length==0)report.Say("在线复核没有额外建议。保留本机检查结果，请人工审签。");
        }
    }
}