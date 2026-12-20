using System;
using System.Collections.Generic;
using System.Linq;
using SolidWorks.Interop.swconst;
using Box = SwDesk.NativeTables.Box;

namespace SwDesk.Tests
{
    /// <summary>与 NativeTables.cs 一起编译后调用 Run。无需打开 SW 或持有模型。</summary>
    public static class TableChecks
    {
        private static void Require(bool ok, string detail)
        {
            if (!ok) throw new InvalidOperationException(detail);
        }

        private static bool Near(double a, double b) { return Math.Abs(a - b) < 1e-9; }

        public static string Run()
        {
            // 读取文本内容类型的 Note 枚举和写入气泡的枚举相差一位。
            Require((int)swBalloonTextContent_e.swBalloonTextItemNumber == 1 &&
                    (int)swDetailingNoteTextContent_e.swDetailingNoteTextItemNumber == 2, "SW 2022 序号枚举");
            Require(NativeTables.NumericId("1") && NativeTables.NumericId("103"), "正整数序号");
            foreach (var text in new[] { null, "", "*", "0", "-1", "1.2", "A2", "1+1" })
                Require(!NativeTables.NumericId(text), "错误序号 " + text);
            foreach (var text in new[] { null, "", "*", "0", "-1", "1.2", "1 kg", "1+1", "2147483648" })
                Require(NativeTables.Quantity(text) < 0, "错误件数 " + text);
            Require(NativeTables.Quantity("  2  ") == 2 && NativeTables.Quantity("3.00") == 3, "BOM 件数");
            Require(NativeTables.CombineNumbers(new[] { "P01", "", "00003", "", "X4" },
                new[] { "", "P02", "", "", "冲突" }).SequenceEqual(new[] { "P01", "P02", "00003", "", "X4" }),
                "图号优先，代号补缺，保留前导零");
            Require(NativeTables.CombineNumbers(new[] { "01" }, new string[0]) == null, "行数不能错位");
            Require(NativeTables.CombineNumbers(new[] { "P01", "", "“图样代号”", "$PRP:\"图号\"", "#003" },
                new[] { "“图样代号”", "“图样代号”", "002", "004", "" }).SequenceEqual(new[] { "P01", "", "002", "004", "#003" }),
                "国标占位符和未解析属性不得充当图纸编号");
            var rows = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                { "P01-1", "1" }, { "P01-2", "1" }, { "A02-1", "2" }, { "A03-1/P01-1", "3" }
            };
            Require(NativeTables.ItemForName(rows, "A01-4/P01-2", "A01") == "1", "重复件与视图前缀");
            Require(NativeTables.ItemForName(rows, "A01-1/A02-1/P01-2", "A01") == "2", "子装配内同名叶组件");
            Require(NativeTables.ItemForName(rows, "A01-2/A03-1/P01-1", "A01") == "3", "提升组件");
            Require(NativeTables.ItemForName(rows, "Other-1/P01-1", "A01") == null, "未知父装配不得误归属");
            Require(NativeTables.ItemForName(rows, "A01-4/P01-3", "A01") == null, "缺少组件不得误认");

            int top = (int)swTableHeaderPosition_e.swTableHeader_Top;
            int bottom = (int)swTableHeaderPosition_e.swTableHeader_Bottom;
            Require(!NativeTables.DataRow(0, 3, 1, top) && NativeTables.DataRow(2, 3, 1, top), "上表头");
            Require(NativeTables.DataRow(0, 3, 1, bottom) && !NativeTables.DataRow(2, 3, 1, bottom), "国标下表头");
            Require(!NativeTables.DataRow(1, 4, 2, top) && NativeTables.DataRow(2, 4, 2, top), "双行表头");
            Require(NativeTables.DataRow(0, 1, 0, 0) && !NativeTables.DataRow(-1, 1, 0, 0), "无表头");

            Box sheet = new Box(0, 0, .420, .297);
            Box area = new Box(.246, .109, .406, .274);
            int tr = (int)swBOMConfigurationAnchorType_e.swBOMConfigurationAnchor_TopRight;
            int tl = (int)swBOMConfigurationAnchorType_e.swBOMConfigurationAnchor_TopLeft;
            int br = (int)swBOMConfigurationAnchorType_e.swBOMConfigurationAnchor_BottomRight;
            int bl = (int)swBOMConfigurationAnchorType_e.swBOMConfigurationAnchor_BottomLeft;
            foreach (var test in new[] {
                NativeTables.TableAt(.406,.274,.158,.021,tr),
                NativeTables.TableAt(.248,.274,.158,.021,tl),
                NativeTables.TableAt(.406,.253,.158,.021,br),
                NativeTables.TableAt(.248,.253,.158,.021,bl) })
            {
                Require(area.Contains(test, 1e-8) && Near(test.Top, .274) && Near(test.Left, .248), "四向表格锚点");
                Require(!test.Overlaps(new Box(.10, .19, .22, .27), 0), "视图与表分离");
                Require(test.Overlaps(new Box(.22, .19, .25, .27), 0), "表格遮挡视图");
            }
            Require(!sheet.Contains(NativeTables.TableAt(.406, .274, .158, .30, tr), 0), "表格超出图纸");
            Require(!area.Contains(NativeTables.TableAt(.406, .274, .180, .021, tr), 0), "表格超出预留区");
            Require(!sheet.Contains(new Box(0, 0, double.NaN, .456), 0), "数值非法");
            double a3 = .420 - .027 - .011;
            double tableWidth = NativeTables.ReservedWidth(a3, .180, true);
            var aligned = NativeTables.TableAt(.415, .061, tableWidth, .023, br);
            Require(Near(tableWidth,.180) && Near(aligned.Left,.235) && Near(aligned.Right,.415) &&
                Near(aligned.Bottom,.061), "自动国标表左右边与标题栏齐平");
            Require(Near(NativeTables.ReservedWidth(.594-.027-.016, .180, true), .180), "大幅面保持国标表宽");
            Require(Near(NativeTables.ReservedWidth(a3, .180, false), a3*.47), "自定模板保持原有预留");
            Require(Near(NativeTables.ReservedWidth(.259, .180, true), .259*.47), "窄幅保留视图空间");
            Require(Near(NativeTables.ReservedWidth(.370, .176, true), .176), "按实际标题栏预留");
            Require(NativeTables.ReservedWidth(double.NaN,.180,true)==0, "无效的可用宽度");
            double[] full = { .015, .080, .016, .069 };
            double[] fits = NativeTables.FitColumns(full, new[] { .015, .032, .012, .021 }, .158);
            Require(Near(fits.Sum(), .158) && Near(fits[0], .015) && Near(full.Sum(), .180), "锁定列与宽度分配");
            Require(NativeTables.FitColumns(full, full, .05).SequenceEqual(full), "无法缩小保留原宽");
            Require(NativeTables.FitColumns(full, full, .20).SequenceEqual(full), "适配宽度无需修改");

            Require(area.Crosses(.120, .20, .39, .20), "引线横穿");
            Require(area.Crosses(.25, .05, .25, .29), "引线纵穿");
            Require(!area.Crosses(.12, .1, .12, .30), "引线在左");
            Require(!area.Crosses(.36, .08, .41, .08), "引线在下");
            Require(!area.Crosses(.20, .12, .27, .05), "引线斜向擦过");
            Require(NativeTables.Cross(.10,.1,.2,.2, .10,.2,.2,.1), "引线交叉");
            Require(!NativeTables.Cross(.10,.1,.2,.2, .10,.3,.2,.4), "引线平行");
            double x = .366, y = .1816;
            double[] oldCenterAndText = { x, y, .365, .183 };
            double[] movedText = { .3721, .185 };
            NativeTables.CorrectStaleCenter(oldCenterAndText, movedText, ref x, ref y);
            Require(Near(x, .3731) && Near(y, .1836), "实测文字坐标纠正旧圆心");
            NativeTables.CorrectStaleCenter(oldCenterAndText, movedText, ref x, ref y);
            Require(Near(x, .3731) && Near(y, .1836), "SW 圆心已更新时不得重复移动");

            List<string> warnings = new List<string>();
            NativeTables.Insert(null, null, null, null, false, .1, .1, .1, .1, null, null, warnings.Add);
            NativeTables.Audit(null, null, warnings.Add);
            Require(warnings.Count == 2 && warnings.All(message => message.Length > 0), "不完整输入必须诊断");
            return "NativeTables offline tests passed";
        }
    }
}
