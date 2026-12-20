using System;
using System.Collections.Generic;
using System.Text;

namespace SwDesk
{
    // The only route from report to text is selection of fixed entries.
    // Never format an issue, a path, a property, a counter or a COM value.
    internal static class ReviewEvidence
    {
        sealed class Entry
        {
            internal readonly string Code,Fact,Source,Link;
            internal Entry(string id,string fact,string source,string link="")
            {
                Code="["+id+"] ";
                Fact=Code+fact;
                Source=source;
                Link=link;
            }
        }

        const string Standard="https://openstd.samr.gov.cn/bzgk/std/newGbInfo?hcno=";
        static readonly Entry Size=new Entry("D",
            "按国标核对完工尺寸及例外说明。同一尺寸通常只在最清楚的视图标一次。",
            "GB/T 4458.4—2003《机械制图 尺寸注法》第 3.1～3.4 条",
            Standard+"08588A5F3FE19F16B9EE8D5D87E064D5");
        static readonly Entry Course=new Entry("U",
            "广东工业大学课程强调直接标注关键尺寸。核对装配接口及其设计基准。",
            "广东工业大学《画法几何与机械制图》零件图的尺寸标注，第 11 页",
            "https://courses.gdut.edu.cn/pluginfile.php/413650/mod_resource/content/0/9-3%E9%9B%B6%E4%BB%B6%E5%9B%BE%E7%9A%84%E5%B0%BA%E5%AF%B8%E6%A0%87%E6%B3%A8.pdf#page=11");
        static readonly Entry Book=new Entry("T",
            "清华大学出版社教材建议避免封闭尺寸链。次要派生量可省略或加参考括号。",
            "清华大学出版社《AutoCAD 2014 机械设计入门》样章，第 8 页",
            "https://www.tup.com.cn/upload/books/yz/051109-01.pdf#page=8");
        static readonly Entry Layout=new Entry("L",
            "国标要求图线避开尺寸数字。放大核对界线、引线和相邻短尺寸。",
            "GB/T 4458.4—2003 第 4.3.4 条、图 24",
            Standard+"08588A5F3FE19F16B9EE8D5D87E064D5");
        static readonly Entry Assembly=new Entry("A",
            "按装配图序号标准复核引线指向，逐项对应实际组件。",
            "GB/T 4458.2—2003《机械制图 装配图中零、部件序号及其编排方法》",
            Standard+"6A25994FA2F4188305AE8AB6DF632347");
        static readonly Entry Rows=new Entry("B",
            "按明细栏标准核对表头和项目，再查配置、数量及漏项。",
            "GB/T 10609.2—2009《技术制图 明细栏》",
            Standard+"9CEFF0911E541E55BCBCAFD161583376");
        static readonly Entry Machining=new Entry("M",
            "按公差与配合标准核对公称尺寸和偏差。公差须查原设计。",
            "GB/T 4458.5—2003《机械制图 尺寸公差与配合注法》",
            "https://std.samr.gov.cn/gb/search/gbDetailed?id=71F772D7A186D3A7E05397BE0A0AB82A");
        static readonly Entry Views=new Entry("V",
            "复核投影方向和轮廓。内部台阶、孔底不清时补剖视。",
            "视图依据为 GB/T 4458.1—2002《机械制图 图样画法 视图》。补剖视为审图建议",
            Standard+"1B3AE836354647D640A592D775EDB683");
        static readonly Entry Holes=new Entry("H",
            "孔组简化前查孔型、实有孔数、首孔基准、间隔数和节距。盲孔另查深度。",
            "简化表示参照 GB/T 16675.2—2012《技术制图 简化表示法 第 2 部分 尺寸注法》，检查方法见《孔槽与缺口》",
            Standard+"B417261FEA72D7DFA7511F436BCC5344");
        static readonly Entry Slot=new Entry("S",
            "项目约定按腰孔几何中心在两正交方向定位，标宽×实际总长，斜槽查方向。",
            "《孔槽与缺口》。SOLIDWORKS 槽口属性区分总长与端圆心距",
            "https://help.solidworks.com/2020/english/SolidWorks/sldworks/hidd_dve_sketch_slot.htm?format=P&value=");
        static readonly Entry Cut=new Entry("N",
            "项目约定查缺口基准。半圆查半径和圆心，开边槽查宽深。",
            "工作台《复杂试图_缺口及机柜审阅》及《孔槽与缺口》");
        static readonly Entry Sheet=new Entry("F",
            "项目约定只出成形图，隐藏切边。核实板厚、外虚交点和非直角内夹角，省略折弯半径。",
            "工作台《折弯与尺寸依据》。普通直角折弯不逐项注角，折弯半径按项目约定省略");
        static readonly Entry Tools=new Entry("P",
            "项目约定核实压型方向、数量和高度。区分压脚与通孔。",
            "工作台《复杂试图_缺口及机柜审阅》。SOLIDWORKS 成形工具及定位草图",
            "https://help.solidworks.com/2020/english/SolidWorks/sldworks/t_Creating_Forming_Tools.htm?id=26.2.0");
        static readonly Entry Return=new Entry("E",
            "项目约定核对翻边起止、肩高、卷边及斜接间隙。",
            "工作台《折弯与尺寸依据》。SOLIDWORKS 斜接法兰设置",
            "https://help.solidworks.com/2022/english/solidworks/sldworks/HIDD_SHEET_METAL_DVE_MITERED_FLANGE.htm");
        static readonly Entry Live=new Entry("R",
            "项目约定查配置和附着边，排查悬空、隐藏和替换值。",
            "工作台《使用指南》。组合规格引用的隐藏辅助尺寸须另查引用关系");
        static readonly Entry Fields=new Entry("W",
            "项目约定核对图号、材料和密度。重量缺依据时留空。",
            "工作台《使用指南》及《样件数据》");
        static readonly Entry Company=new Entry("Q",
            "项目约定由审签人对照公司规则确认特殊要求。",
            "工作台《公司规则与合格图》");

        static IEnumerable<Entry> Select(Report r)
        {
            // Collapse the issue list to a SET of locally defined topics.
            // Neither free text nor the order, frequency or length survives.
            var topics=new HashSet<string>(StringComparer.Ordinal);
            if(r!=null&&r.Issues!=null)
                foreach(var issue in r.Issues)
                    if(issue!=null&&!issue.Advisory)topics.Add(ReviewDigest.Topic(issue.Message));

            yield return Size;
            yield return Course;
            yield return Book;
            if(r==null)yield break;
            if(topics.Contains("图面与间距"))yield return Layout;
            if(topics.Contains("模型和配置")||topics.Contains("悬空、隐藏或替换"))yield return Live;
            if(r.IsAssembly||topics.Contains("明细表与引线")){
                yield return Assembly;
                yield return Rows;
            }else{
                var f=r.Features;
                bool sheet=(f!=null&&f.Sheet)||(r.Info!=null&&r.Info.Thickness.HasValue)||
                    r.BendCount>0||topics.Contains("成形边与角度");
                if(sheet){
                    yield return Sheet;
                    if(f!=null&&(f.Dies>0||f.Gussets>0))yield return Tools;
                    if(f!=null&&(f.Hems>0||f.Miter>0||f.Returns>=3))yield return Return;
                }else{
                    yield return Machining;
                }
                bool unknown=topics.Contains("孔槽和开口")&&r.Holes==0&&r.Slots==0&&r.Notches==0;
                if(r.Slots>0||r.SlotNotes>0||unknown)yield return Slot;
                if(r.Notches>0||unknown)yield return Cut;
                if(r.Holes>0||(f!=null&&f.Guides>0)||topics.Contains("孔槽和开口"))yield return Holes;
            }
            if(topics.Contains("物性与标题栏"))yield return Fields;
            if(topics.Contains("企业人工复核"))yield return Company;
            if(topics.Contains("视图状态")||topics.Contains("定位基准")||
               topics.Contains("外形与板厚")||topics.Contains("成形边与角度")||
               (r.Features!=null&&(r.Features.Dense||r.Features.Lofts>0||r.Features.Steps>=4)))yield return Views;
        }

        // Keep the identical short facts and codes in both reports. Links
        // and local documentation titles are deliberately local only.
        internal static string Local(Report r)
        {
            var text=new StringBuilder("按图种和待核类别选取的审签检查点");
            var sources=new StringBuilder("\r\n\r\n核查出处");
            var printed=new HashSet<string>(StringComparer.Ordinal);
            foreach(Entry entry in Select(r)){
                text.Append("\r\n").Append(entry.Fact);
                sources.Append("\r\n").Append(entry.Code).Append(entry.Source);
                if(entry.Link.Length!=0&&printed.Add(entry.Link))
                    sources.Append("\r\n    ").Append(entry.Link);
            }
            return text.Append(sources.ToString()).ToString();
        }

        internal static string Facts(Report r)
        {
            var text=new StringBuilder();
            foreach(Entry entry in Select(r)){
                if(text.Length+(text.Length==0?0:1)+entry.Fact.Length>500)continue;
                if(text.Length!=0)text.Append('\n');
                text.Append(entry.Fact);
            }
            return text.ToString();
        }
    }
}
