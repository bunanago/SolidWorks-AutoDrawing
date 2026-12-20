using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;
using Environment=System.Environment;

namespace SwDesk
{
    /// <summary>Offline parts-only BOM. A frame or a purchased standard assembly counts as one item.</summary>
    public static class ExcelBom
    {
        private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
        private const string Ns = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
        private static readonly string[] Headings = {
            "类别", "图号", "名称", "材料", "数量", "长 (mm)", "宽 (mm)", "高 (mm)", "单重 (kg)", "表面积 (m²)"
        };

        internal sealed class Item
        {
            internal string Key, Name, Config, Problem;
            internal bool IsAssembly;
            internal Func<PartInfo> Read;
            internal readonly List<Item> Children = new List<Item>();
        }

        internal sealed class Row
        {
            internal PartInfo Info;
            internal string Label;
            internal int Count;
        }

        // A failed rollback must stop the export rather than silently continue in a different configuration.
        private sealed class RestoreFailure : InvalidOperationException
        {
            public RestoreFailure(string name, Exception error)
                : base("无法恢复原配置“" + name + "”，已停止导出。请在 SW 中检查配置。", error) { }
        }

        internal static T WithConfiguration<T>(string wanted, Func<string> current, Func<string, bool> change, Func<T> read)
        {
            string before = current();
            if (String.IsNullOrWhiteSpace(before) || String.IsNullOrWhiteSpace(wanted))
                throw new InvalidOperationException("缺少活动配置或引用配置。");
            var same = StringComparer.OrdinalIgnoreCase;
            try
            {
                if (!same.Equals(wanted, before) && (!change(wanted) || !same.Equals(current(), wanted)))
                    throw new InvalidOperationException("无法读取引用配置“" + wanted + "”。");
                T result = read();
                if (!same.Equals(current(), wanted)) throw new InvalidOperationException("读取时配置已变化。");
                return result;
            }
            finally
            {
                try
                {
                    if (!same.Equals(before, current()) && (!change(before) || !same.Equals(current(), before)))
                        throw new InvalidOperationException("SW 未恢复原配置。");
                }
                catch (Exception ex) { throw new RestoreFailure(before, ex); }
            }
        }

        static bool Same(string x,string y){return String.Equals(x,y,StringComparison.OrdinalIgnoreCase);}
        internal static bool AcceptFlat(PartInfo target,double x,double y,double z){
            if(target==null||!target.Thickness.HasValue||!Properties.Finite(x)||!Properties.Finite(y)||!Properties.Finite(z)||
               !(x>0&&y>0&&z>0&&Math.Abs(z-target.Thickness.Value)<=.001))return false;
            target.FlatLength=Math.Max(x,y);target.FlatWidth=Math.Min(x,y);return true;
        }
        // Only called on a hidden, read-only SW copy. Never unsuppress a feature on a source model.
        static bool UnfoldCopy(ModelDoc2 copy,PartInfo result){
            if(copy.Visible||!copy.IsOpenedReadOnly()||copy.GetType()!=1||!Same(copy.ConfigurationManager.ActiveConfiguration.Name,result.Configuration))return false;
            var part=(PartDoc)copy;
            var bodies=part.GetBodies2((int)swBodyType_e.swSolidBody,false) as object[];
            if(bodies==null||bodies.Length!=1||!((Body2)bodies[0]).IsSheetMetal())return false;
            if(copy.GetBendState()!=(int)swSMBendState_e.swSMBendStateFlattened){
                Feature flat=null;
                for(Feature f=copy.FirstFeature() as Feature;f!=null;f=f.GetNextFeature() as Feature){
                    if(f.GetTypeName2()!="FlatPattern")continue;
                    if(flat!=null)return false;
                    flat=f;
                }
                if(flat==null||!flat.SetSuppression2((int)swFeatureSuppressionAction_e.swUnSuppressFeature,
                    (int)swInConfigurationOpts_e.swThisConfiguration,null)||!copy.EditRebuild3())return false;
            }
            if(copy.GetBendState()!=(int)swSMBendState_e.swSMBendStateFlattened||
                !Same(copy.ConfigurationManager.ActiveConfiguration.Name,result.Configuration))return false;
            var flatInfo=Properties.ReadCurrent(copy,false,false,Properties.NoMessage);
            return flatInfo.Length.HasValue&&flatInfo.Width.HasValue&&flatInfo.Height.HasValue&&
                AcceptFlat(result,flatInfo.Length.Value,flatInfo.Width.Value,flatInfo.Height.Value);
        }
        internal static bool NeedsFlat(PartInfo p){
            return p!=null&&p.Category=="钣金件"&&p.Thickness.HasValue&&(!p.FlatLength.HasValue||!p.FlatWidth.HasValue);
        }
        // Capture the live document (including unsaved edits) using SOLIDWORKS's native
        // copy option. The work file stays under the same folder protection as its source.
        // No raw model reads, geometry exports, feature edits or configuration switches on the original.
        static PartInfo HiddenRead(SldWorks app,ModelDoc2 source,string conf,PartInfo info,Action<string> warn,bool forBom=true){
            string src=source.GetPathName();
            if(String.IsNullOrWhiteSpace(src)||!Path.IsPathRooted(src)||!File.Exists(src)||source.GetActiveSketch2()!=null)
                throw new InvalidOperationException("文件未落盘或正在编辑草图，无法后台测量。");
            int kind=source.GetType();
            string ext=kind==1?".SLDPRT":".SLDASM";
            if(!Same(Path.GetExtension(src),ext))throw new InvalidOperationException("无法确认源文件类型。");
            string path=Path.Combine(Path.GetDirectoryName(src),"SwDesk_"+Guid.NewGuid().ToString("N")+ext);
            if(path.Length>255||File.Exists(path)||app.GetOpenDocumentByName(path)!=null)throw new InvalidOperationException("临时路径不可用。");
            string originalConfig=source.ConfigurationManager.ActiveConfiguration.Name;
            bool dirty=source.GetSaveFlag(),visible=source.Visible,prior=app.GetDocumentVisible(kind);
            var active=app.ActiveDoc as ModelDoc2;
            bool created=false;
            ModelDoc2 work=null;
            try{
                int errors=0,warnings=0;
                const int save=(int)swSaveAsOptions_e.swSaveAsOptions_Silent|(int)swSaveAsOptions_e.swSaveAsOptions_Copy|
                    (int)swSaveAsOptions_e.swSaveAsOptions_AvoidRebuildOnSave;
                bool ok=source.Extension.SaveAs(path,0,save,null,ref errors,ref warnings);
                created=File.Exists(path);
                if(!ok||errors!=0||!created||!Same(src,source.GetPathName()))
                    throw new InvalidOperationException("SW 无法创建本地测量副本，代码 "+errors+"。");
                try{
                    if(prior)app.DocumentVisible(false,kind);
                    if(app.GetDocumentVisible(kind))throw new InvalidOperationException("SW 未启用隐藏读取。");
                    errors=warnings=0;
                    work=app.OpenDoc6(path,kind,(int)swOpenDocOptions_e.swOpenDocOptions_Silent|(int)swOpenDocOptions_e.swOpenDocOptions_ReadOnly,conf,ref errors,ref warnings);
                }finally{if(prior)app.DocumentVisible(true,kind);}
                if(work==null||errors!=0||!Same(work.GetPathName(),path)||work.Visible||!work.IsOpenedReadOnly()||
                    !Same(work.ConfigurationManager.ActiveConfiguration.Name,conf)||app.ActiveDoc!=active)
                    throw new InvalidOperationException("隐藏副本或引用配置校验失败。");
                if(info==null){
                    info=Properties.ReadCurrent(work,false,forBom,warn,src);
                    string temp=Path.GetFileNameWithoutExtension(path);
                    string actual=Path.GetFileNameWithoutExtension(src);
                    if(Same(info.Name,temp))info.Name=actual;
                    if(info.Number.IndexOf(temp,StringComparison.OrdinalIgnoreCase)>=0)info.Number="";
                }
                if(NeedsFlat(info)&&!UnfoldCopy(work,info))warn("未能核实单实体展开和板厚，展开长宽留空。");
                return info;
            }finally{
                try{
                    if(created&&work!=null&&Same(work.GetPathName(),path)&&!work.Visible)app.CloseDoc(work.GetTitle());
                }finally{
                    if(created&&File.Exists(path)&&app.GetOpenDocumentByName(path)==null){
                        try{File.Delete(path);}catch(IOException){warn("临时副本未清理 "+path);}catch(UnauthorizedAccessException){warn("临时副本未清理 "+path);}
                    }
                    if(!Same(src,source.GetPathName())||source.GetSaveFlag()!=dirty||source.Visible!=visible||
                      !Same(source.ConfigurationManager.ActiveConfiguration.Name,originalConfig)||app.ActiveDoc!=active||app.GetDocumentVisible(kind)!=prior)
                        throw new RestoreFailure(originalConfig,new InvalidOperationException("SW 文档状态发生变化。"));
                }
            }
        }
        internal static void MeasureBlank(SldWorks app,ModelDoc2 doc,PartInfo info,Action<string> warn){
            if(!NeedsFlat(info)||doc.GetType()!=1)return;
            try{HiddenRead(app,doc,info.Configuration,info,warn);}
            catch(RestoreFailure){throw;}
            catch(Exception ex){
                if(!(ex is COMException||ex is IOException||ex is UnauthorizedAccessException||ex is InvalidOperationException))throw;
                warn("后台展开未完成，长宽留空。"+ex.Message);
            }
        }
        internal static PartInfo ReadDocument(SldWorks app,ModelDoc2 doc,string conf,Action<string> warn,bool forBom=true){
            if(String.IsNullOrWhiteSpace(conf)||doc.GetConfigurationByName(conf)==null)
                throw new InvalidOperationException("SW 无法找到组件引用的配置。");
            if(!Same(doc.ConfigurationManager.ActiveConfiguration.Name,conf))
                return HiddenRead(app,doc,conf,null,warn,forBom);
            var info=Properties.ReadCurrent(doc,false,forBom,warn);
            MeasureBlank(app,doc,info,warn);
            return info;
        }
        private static bool Excluded(Component2 c)
        {
            Array values = c.GetExcludeFromBOM2((int)swInConfigurationOpts_e.swThisConfiguration, null) as Array;
            if (values == null || values.Length != 1)
                throw new InvalidOperationException("不能确定组件的 BOM 排除状态。");
            return Convert.ToBoolean(values.GetValue(values.GetLowerBound(0)), Inv);
        }

        internal static string Key(string identity, string conf)
        {
            return identity + "\u001F" + conf;
        }

        internal static string DefaultFolder(string preferred,string source)
        {
            if(!String.IsNullOrWhiteSpace(preferred)&&Directory.Exists(preferred))return Path.GetFullPath(preferred);
            if(!String.IsNullOrWhiteSpace(source)){
                string folder=Path.GetDirectoryName(source);
                if(Directory.Exists(folder))return folder;
            }
            foreach(var special in new[]{Environment.SpecialFolder.MyDocuments,Environment.SpecialFolder.DesktopDirectory,
                Environment.SpecialFolder.UserProfile}){
                string folder=Environment.GetFolderPath(special);
                if(Directory.Exists(folder))return folder;
            }
            string temp=Path.GetTempPath();
            if(Directory.Exists(temp))return temp;
            throw new DirectoryNotFoundException("无法找到可用的 BOM 输出目录，请先指定输出位置。");
        }

        internal static string DefaultName(string source,string title)
        {
            string name=Properties.DisplayName(source,title);
            return (String.IsNullOrWhiteSpace(name)?"装配体":name)+"_BOM";
        }

        // Capture the occurrence tree before ShowConfiguration2 can invalidate a component enumerator.
        // The snapshot holds live SW documents, never file bytes or decrypted copies.
        private static void Snapshot(SldWorks app,Component2 parent, List<Item> items, Action<string> warn)
        {
            foreach (Component2 component in (parent.GetChildren() as object[]) ?? new object[0])
            {
                int state = component.GetSuppression2();
                if (state == (int)swComponentSuppressionState_e.swComponentSuppressed
                    || component.IsEnvelope() || Excluded(component)) continue;
                string path = component.GetPathName() ?? "";
                string name = Properties.DisplayName(path, component.Name2);
                string conf = component.ReferencedConfiguration ?? "";
                string identity = path.Length == 0 ? "@" + component.Name2 : path;
                Item item = new Item { Name = name, Config = conf, Key = Key(identity, conf) };
                items.Add(item);
                if (!Properties.Resolved(state))
                    item.Problem = state == (int)swComponentSuppressionState_e.swComponentInternalIdMismatch
                        ? "组件内部标识不匹配，请检查引用。" : "组件未完全解析，请还原轻量状态后重新导出。";
                else if (component.IsSpeedPak) item.Problem = "SpeedPak 组件缺少完整的子件信息。";
                else if (conf.Length == 0) item.Problem = "找不到引用配置。";
                if (item.Problem != null) continue;
                ModelDoc2 model = component.GetModelDoc2() as ModelDoc2;
                if (model == null) { item.Problem = "SW 未返回已加载的组件。"; continue; }
                string actual = model.GetPathName();
                if (path.Length > 0 && !String.IsNullOrEmpty(actual) && !component.IsVirtual &&
                    !String.Equals(path, actual, StringComparison.OrdinalIgnoreCase))
                {
                    item.Problem = "已加载文档与引用路径不一致。";
                    continue;
                }
                item.IsAssembly = model.GetType() == (int)swDocumentTypes_e.swDocASSEMBLY;
                item.Read = () => ReadDocument(app,model, conf, message => warn(name + " [" + conf + "] " + message));
                if (item.IsAssembly) Snapshot(app,component, item.Children, warn);
            }
        }

        private static PartInfo Pending(Item item, string reason, Action<string> warn)
        {
            warn(item.Name + " [" + item.Config + "] " + reason + " 已保留实例数量，不能确认的属性留空。");
            return new PartInfo { Name = item.Name, Configuration = item.Config };
        }

        private static void Collect(List<Item> nodes, Dictionary<string, PartInfo> cache,
            Dictionary<string, Row> rows, Action<string> warn)
        {
            foreach (Item item in nodes)
            {
                // Never combine an unreadable occurrence with a resolved one just because paths match.
                string key = item.Problem == null ? item.Key : item.Key + "\u001E" + item.Problem;
                PartInfo info;
                if (!cache.TryGetValue(key, out info))
                {
                    if (item.Problem != null) info = Pending(item, item.Problem, warn);
                    else
                    {
                        try
                        {
                            info = item.Read();
                            if (info == null || !String.Equals(info.Configuration, item.Config, StringComparison.OrdinalIgnoreCase))
                                throw new InvalidOperationException("配置回读与组件引用不符。");
                        }
                        catch (RestoreFailure) { throw; }
                        catch (InvalidOperationException ex) { info = Pending(item, ex.Message, warn); }
                        catch (COMException ex) { info = Pending(item, "SW 读取失败，" + ex.Message, warn); }
                    }
                    cache.Add(key, info);
                }
                if (item.IsAssembly && info.Category != "机架" && info.Category != "标准件")
                {
                    Collect(item.Children, cache, rows, warn);
                    continue;
                }
                Row row;
                if (!rows.TryGetValue(key, out row))
                {
                    row = new Row { Info = info, Label = info.Name };
                    rows.Add(key, row);
                }
                checked { ++row.Count; }
            }
        }

        internal static List<Row> Aggregate(List<Item> items, Action<string> warn)
        {
            var cache = new Dictionary<string, PartInfo>(StringComparer.OrdinalIgnoreCase);
            var rows = new Dictionary<string, Row>(StringComparer.OrdinalIgnoreCase);
            Collect(items, cache, rows, warn);
            foreach (var group in rows.Values.GroupBy(r => Key(r.Info.Name, r.Info.Number), StringComparer.OrdinalIgnoreCase))
            {
                if (group.Count() < 2) continue;
                foreach (Row row in group)
                    if (!String.IsNullOrWhiteSpace(row.Info.Configuration))
                        row.Label += " [" + row.Info.Configuration + "]";
                if (group.Select(r => r.Label).Distinct(StringComparer.OrdinalIgnoreCase).Count() < group.Count())
                    warn(group.First().Info.Name + " 存在同名、同图号、同配置的不同来源，已分别计数，请核实。");
            }
            return rows.Values.OrderBy(r => Array.IndexOf(Properties.Categories, r.Info.Category))
                .ThenBy(r => r.Info.Number, StringComparer.OrdinalIgnoreCase)
                .ThenBy(r => r.Label, StringComparer.OrdinalIgnoreCase).ToList();
        }

        public static void Export(SldWorks app, ModelDoc2 assembly, string xlsxPath, Action<string> log, Action<string> warn)
        {
            if (app == null) throw new ArgumentNullException("app");
            if (assembly == null || assembly.GetType() != (int)swDocumentTypes_e.swDocASSEMBLY)
                throw new ArgumentException("请在 SW 中打开装配体再导出 BOM。", "assembly");
            log = log ?? Properties.NoMessage; warn = warn ?? Properties.NoMessage;
            ValidateOutput(xlsxPath);
            Configuration conf = assembly.ConfigurationManager.ActiveConfiguration;
            if (conf == null || conf.IsSpeedPak()) throw new InvalidOperationException("请使用完整的装配体配置。");
            string rootName = conf.Name;
            Component2 root = conf.GetRootComponent3(false);
            if (root == null) throw new InvalidOperationException("无法读取当前配置的装配结构。");
            log("正在读取装配体配置“" + rootName + "”的物料清单。");
            List<Item> items = new List<Item>();
            Snapshot(app,root, items, warn);
            List<Row> rows = Aggregate(items, warn);
            if (rows.Count == 0) throw new InvalidOperationException("当前配置没有可导出的组件。");
            if (!String.Equals(rootName, assembly.ConfigurationManager.ActiveConfiguration.Name, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("导出期间装配体配置发生变化，已停止写入。");
            WriteWorkbook(xlsxPath, rows);
            log("BOM 已导出，共 " + rows.Count + " 项、" + rows.Sum(r => (long)r.Count) +
                " 件，其中待分类 " + rows.Count(r => r.Info.Category == "待分类") + " 项。");
        }

        private static void ValidateOutput(string path)
        {
            if (String.IsNullOrWhiteSpace(path) || !String.Equals(Path.GetExtension(path), ".xlsx", StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("BOM 输出路径必须以 .xlsx 结尾。", "path");
            if (File.Exists(path)) throw new IOException("目标文件已经存在，请使用新文件名。");
            if (!Directory.Exists(Path.GetDirectoryName(Path.GetFullPath(path)))) throw new DirectoryNotFoundException("BOM 输出目录不存在。");
        }

        internal static void WriteWorkbook(string path, IList<Row> rows)
        {
            ValidateOutput(path);
            if (rows.Count > 1048575) throw new InvalidOperationException("数据超出单个 Excel 工作表容量。");
            // Assemble the archive in memory. CreateNew guards against a concurrent writer as well.
            using (MemoryStream buffer = new MemoryStream())
            {
                using (ZipArchive book = new ZipArchive(buffer, ZipArchiveMode.Create, true))
                {
                    TextEntry(book, "[Content_Types].xml", ContentTypes);
                    TextEntry(book, "_rels/.rels", PackageLinks);
                    TextEntry(book, "xl/workbook.xml", Workbook);
                    TextEntry(book, "xl/_rels/workbook.xml.rels", WorkbookLinks);
                    TextEntry(book, "xl/styles.xml", Styles);
                    using (Stream output = book.CreateEntry("xl/worksheets/sheet1.xml").Open())
                    using (XmlWriter xml = XmlWriter.Create(output, new XmlWriterSettings { Encoding = new UTF8Encoding(false) }))
                        Sheet(xml, rows);
                }
                buffer.Position = 0;
                using (FileStream file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    buffer.CopyTo(file);
                    file.Flush(true);
                }
            }
        }

        private static void TextEntry(ZipArchive zip, string name, string data)
        {
            using (StreamWriter writer = new StreamWriter(zip.CreateEntry(name).Open(), new UTF8Encoding(false)))
                writer.Write(data);
        }

        private static string CellText(string text)
        {
            if (String.IsNullOrEmpty(text)) return "";
            StringBuilder clean = new StringBuilder();
            for (int i = 0; i < text.Length; ++i)
            {
                if (XmlConvert.IsXmlChar(text[i])) clean.Append(text[i]);
                else if (Char.IsSurrogatePair(text, i)) { clean.Append(text[i]); clean.Append(text[++i]); }
                else clean.Append(' ');
            }
            if (clean.Length > 32767) throw new InvalidOperationException("组件属性超过 Excel 单元格长度限制。");
            return Regex.Replace(clean.ToString(), @"_(?=[xX][0-9A-Fa-f]{4}_)", "_x005F_");
        }

        private static void Cell(XmlWriter xml, int col, int row, int style, object value)
        {
            xml.WriteStartElement("c", Ns);
            xml.WriteAttributeString("r", (char)('A' + col) + row.ToString(Inv));
            xml.WriteAttributeString("s", style.ToString(Inv));
            if (value is string && ((string)value).Length > 0)
            {
                // Every property is an inline string, including leading '=', '+', '-' or '@' and leading zeroes.
                xml.WriteAttributeString("t", "inlineStr");
                xml.WriteStartElement("is", Ns);
                xml.WriteStartElement("t", Ns);
                xml.WriteAttributeString("xml", "space", "http://www.w3.org/XML/1998/namespace", "preserve");
                xml.WriteString(CellText((string)value));
                xml.WriteEndElement();
                xml.WriteEndElement();
            }
            else if (value is int) xml.WriteElementString("v", Ns, ((int)value).ToString(Inv));
            else if (value is double && Properties.Finite((double)value))
                xml.WriteElementString("v", Ns, ((double)value).ToString("G15", Inv));
            xml.WriteEndElement();
        }

        internal static string[] Titles(IList<Row> rows)
        {
            var titles=(string[])Headings.Clone();
            if(rows.Any(r=>r.Info.Category=="钣金件")){
                bool mixed=rows.Any(r=>r.Info.Category!="钣金件");
                titles[5]=mixed?"长 / 展开长 (mm)":"展开长 (mm)";
                titles[6]=mixed?"宽 / 展开宽 (mm)":"展开宽 (mm)";
                titles[7]=mixed?"高 / 板厚 (mm)":"板厚 (mm)";
            }
            return titles;
        }

        private static void Sheet(XmlWriter xml, IList<Row> rows)
        {
            string[] titles=Titles(rows);
            string range = "A1:J" + (rows.Count + 1).ToString(Inv);
            xml.WriteStartDocument();
            xml.WriteStartElement("worksheet", Ns);
            xml.WriteRaw("<sheetPr><pageSetUpPr fitToPage=\"1\"/></sheetPr><dimension ref=\"" + range + "\"/>" +
                "<sheetViews><sheetView showGridLines=\"0\" workbookViewId=\"0\"><pane ySplit=\"1\" topLeftCell=\"A2\" activePane=\"bottomLeft\" state=\"frozen\"/></sheetView></sheetViews>" +
                "<sheetFormatPr defaultRowHeight=\"21\"/><cols>");
            int[] sizes = { 15, 24, 34, 21, 10, 14, 14, 14, 17, 18 };
            if(titles[5].Contains("/"))sizes[5]=sizes[6]=sizes[7]=20;
            for (int i = 0; i < sizes.Length; i++)
            {
                xml.WriteStartElement("col", Ns);
                xml.WriteAttributeString("min", (i + 1).ToString(Inv));
                xml.WriteAttributeString("max", (i + 1).ToString(Inv));
                xml.WriteAttributeString("width", sizes[i].ToString(Inv));
                xml.WriteAttributeString("customWidth", "1");
                xml.WriteEndElement();
            }
            xml.WriteRaw("</cols>");
            xml.WriteStartElement("sheetData", Ns);
            for (int index = 0; index <= rows.Count; index++)
            {
                int number = index + 1;
                xml.WriteStartElement("row", Ns);
                xml.WriteAttributeString("r", number.ToString(Inv));
                if (index == 0)
                {
                    xml.WriteAttributeString("ht", "28");
                    xml.WriteAttributeString("customHeight", "1");
                    for (int k = 0; k < titles.Length; k++) Cell(xml, k, number, 1, titles[k]);
                }
                else
                {
                    Row row = rows[index-1];
                    PartInfo p = row.Info;
                    int style = index % 2 == 1 ? 2 : 6;
                    Cell(xml, 0, number, style+1, p.Category);
                    Cell(xml, 1, number, style, p.Number);
                    Cell(xml, 2, number, style, row.Label);
                    Cell(xml, 3, number, style, Properties.MaterialText(p.Material));
                    Cell(xml, 4, number, style+1, row.Count);
                    // Missing flat-pattern data must stay blank. A folded envelope
                    // cannot substitute for the blank size used to cut the sheet.
                    double?[] measures = p.Category=="钣金件"
                        ? new double?[]{p.FlatLength,p.FlatWidth,p.Thickness,p.Kg,p.Area}
                        : new double?[]{p.Length,p.Width,p.Height,p.Kg,p.Area};
                    for (int k = 0; k < measures.Length; k++)
                        Cell(xml, k+5, number, style+(k < 3 ? 2 : 3), p.Category == "标准件" ? null : measures[k]);
                }
                xml.WriteEndElement();
            }
            xml.WriteEndElement();
            xml.WriteRaw("<autoFilter ref=\"" + range + "\"/><pageMargins left=\"0.35\" right=\"0.35\" top=\"0.5\" bottom=\"0.5\" header=\"0.25\" footer=\"0.25\"/>" +
                "<pageSetup paperSize=\"9\" orientation=\"landscape\" fitToWidth=\"1\" fitToHeight=\"0\"/>");
            xml.WriteEndElement();
            xml.WriteEndDocument();
        }

        private const string ContentTypes =
            "<Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\">" +
            "<Default Extension=\"rels\" ContentType=\"application/vnd.openxmlformats-package.relationships+xml\"/>" +
            "<Default Extension=\"xml\" ContentType=\"application/xml\"/>" +
            "<Override PartName=\"/xl/workbook.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml\"/>" +
            "<Override PartName=\"/xl/worksheets/sheet1.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml\"/>" +
            "<Override PartName=\"/xl/styles.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.styles+xml\"/></Types>";
        private const string Links = "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">";
        private const string Rel = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
        private const string PackageLinks = Links +
            "<Relationship Id=\"rId1\" Type=\"" + Rel + "/officeDocument\" Target=\"xl/workbook.xml\"/></Relationships>";
        private const string WorkbookLinks = Links +
            "<Relationship Id=\"rId1\" Type=\"" + Rel + "/worksheet\" Target=\"worksheets/sheet1.xml\"/>" +
            "<Relationship Id=\"rId2\" Type=\"" + Rel + "/styles\" Target=\"styles.xml\"/></Relationships>";
        private const string Workbook = "<workbook xmlns=\"" + Ns + "\" xmlns:r=\"" + Rel + "\">" +
            "<bookViews><workbookView/></bookViews><sheets><sheet name=\"物料清单\" sheetId=\"1\" r:id=\"rId1\"/></sheets></workbook>";

        private static string Style(int font, int fill, int format, string align)
        {
            return String.Format(Inv, "<xf numFmtId=\"{0}\" fontId=\"{1}\" fillId=\"{2}\" borderId=\"0\" xfId=\"0\" applyFill=\"1\" applyFont=\"1\" applyNumberFormat=\"1\" applyAlignment=\"1\"><alignment vertical=\"center\" horizontal=\"{3}\" shrinkToFit=\"1\"/></xf>", format, font, fill, align);
        }

        private static readonly string Styles = "<styleSheet xmlns=\"" + Ns + "\">" +
            "<numFmts count=\"2\"><numFmt numFmtId=\"164\" formatCode=\"0.00##\"/><numFmt numFmtId=\"165\" formatCode=\"0.000#####\"/></numFmts>" +
            "<fonts count=\"2\"><font><sz val=\"10\"/><color rgb=\"FF173143\"/><name val=\"Microsoft YaHei\"/></font>" +
            "<font><b/><sz val=\"10\"/><color rgb=\"FFFFFFFF\"/><name val=\"Microsoft YaHei\"/></font></fonts>" +
            "<fills count=\"4\"><fill><patternFill patternType=\"none\"/></fill><fill><patternFill patternType=\"gray125\"/></fill>" +
            "<fill><patternFill patternType=\"solid\"><fgColor rgb=\"FF155467\"/><bgColor indexed=\"64\"/></patternFill></fill>" +
            "<fill><patternFill patternType=\"solid\"><fgColor rgb=\"FFEDF5F7\"/><bgColor indexed=\"64\"/></patternFill></fill></fills>" +
            "<borders count=\"1\"><border><left/><right/><top/><bottom/><diagonal/></border></borders>" +
            "<cellStyleXfs count=\"1\"><xf numFmtId=\"0\" fontId=\"0\" fillId=\"0\" borderId=\"0\"/></cellStyleXfs>" +
            "<cellXfs count=\"10\"><xf numFmtId=\"0\" fontId=\"0\" fillId=\"0\" borderId=\"0\" xfId=\"0\"/>" +
            Style(1, 2, 0, "center") +
            Style(0, 0, 0, "left") + Style(0, 0, 0, "center") + Style(0, 0, 164, "right") + Style(0, 0, 165, "right") +
            Style(0, 3, 0, "left") + Style(0, 3, 0, "center") + Style(0, 3, 164, "right") + Style(0, 3, 165, "right") +
            "</cellXfs><cellStyles count=\"1\"><cellStyle name=\"Normal\" xfId=\"0\" builtinId=\"0\"/></cellStyles></styleSheet>";
    }
}
