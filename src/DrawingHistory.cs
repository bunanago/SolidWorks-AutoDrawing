using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Xml;
using System.Xml.Linq;

namespace SwDesk
{
    // A local index of the most recent report per drawing. Reading the index
    // never probes model or drawing paths, including disconnected network shares.
    internal static class DrawingHistory
    {
        internal const int Limit=200, MaxDetails=16000;
        internal sealed class Entry
        {
            internal string Path,Status,Details;
            internal DateTime Utc;
        }

        internal static string DrawingPath(string path)
        {
            try{
                if(string.IsNullOrWhiteSpace(path)||path.Length>1024)return null;
                string p=path.Replace('/','\\');
                bool share=p.StartsWith(@"\\",StringComparison.Ordinal);
                if(share){
                    if(p.StartsWith(@"\\?\",StringComparison.Ordinal)||p.StartsWith(@"\\.\",StringComparison.Ordinal)
                        ||p.IndexOf(':')>=0||p.Split(new[]{'\\'},StringSplitOptions.RemoveEmptyEntries).Length<3)return null;
                }else if(p.Length<4||p[1]!=':'||p[2]!='\\'||p.IndexOf(':',2)>=0)return null;
                if(!string.Equals(Path.GetExtension(p),".slddrw",StringComparison.OrdinalIgnoreCase)
                    ||string.IsNullOrWhiteSpace(Path.GetFileNameWithoutExtension(p))||p.IndexOfAny(new[]{'*','?','\0','\r','\n'})>=0)return null;
                p=Path.GetFullPath(p);
                return p.Length<=1024&&Clean(p,1024,false)==p?p:null;
            }catch{return null;}
        }

        static string Clean(string value,int limit,bool lines)
        {
            if(string.IsNullOrEmpty(value))return "";
            // The end of a long report often contains the final advice and the
            // copy path. Preserve both the opening summary and that conclusion.
            const string mark="\n…（本机历史已截短，中间内容省略）…\n";
            if(value.Length>limit&&lines){
                int tail=limit/4,head=limit-mark.Length-tail;
                value=value.Substring(0,head)+mark+value.Substring(value.Length-tail);
            }
            int n=value.Length>limit?limit-1:value.Length;
            var b=new StringBuilder(n+1);
            for(int i=0;i<n;i++){
                char c=value[i];
                if(char.IsHighSurrogate(c)&&i+1<n&&char.IsLowSurrogate(value[i+1])){b.Append(c).Append(value[++i]);continue;}
                if(!XmlConvert.IsXmlChar(c)||(!lines&&char.IsControl(c)))c=' ';
                b.Append(c);
            }
            if(value.Length>limit)b.Append("…");
            return b.ToString();
        }

        static Store Local()
        {
#if REVIEW_TRIAL
            var folder=Path.Combine(Path.GetFullPath("build"),"trial_history",System.Diagnostics.Process.GetCurrentProcess().Id.ToString());
#else
            var folder=Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
#endif
            if(string.IsNullOrWhiteSpace(folder))throw new IOException();
            return new Store(Path.Combine(folder,"SwDesk","v1"));
        }
        internal static void Save(string path,string status,string details)
        {
            // A missing profile, full disk or locked file must not cancel a drawing.
            try{Local().Save(path,status,details);}catch{}
        }
        internal static Entry[] Read(out string warning)
        {
            warning=null;
            try{return Local().Read();}
            catch{warning="无法读取本机历史。仍可添加工程图复核。";return new Entry[0];}
        }
        internal static bool Clear()
        {
            try{Local().Clear();return true;}catch{return false;}
        }

        // The test suite uses a disposable directory, never the real user profile.
        internal sealed class Store
        {
            readonly string folder;
            internal readonly string Index;
            internal Store(string directory)
            {
                folder=Path.GetFullPath(directory);
                Index=Path.Combine(folder,"drawing-history.xml");
            }
            FileStream Lock()
            {
                Directory.CreateDirectory(folder);
                for(int attempt=0;;attempt++){
                    try{return new FileStream(Index+".lock",FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None,1,FileOptions.DeleteOnClose);}
                    catch(IOException){if(attempt>=15)throw;Thread.Sleep(20);}
                }
            }
            internal Entry[] Read()
            {
                if(!File.Exists(Index))return new Entry[0];
                var settings=new XmlReaderSettings{DtdProcessing=DtdProcessing.Prohibit,XmlResolver=null,MaxCharactersInDocument=20000000};
                XDocument doc;
                using(var f=new FileStream(Index,FileMode.Open,FileAccess.Read,FileShare.Read|FileShare.Delete)){
                    if(f.Length>20000000)throw new InvalidDataException();
                    using(var r=XmlReader.Create(f,settings))doc=XDocument.Load(r);
                }
                if(doc.Root==null||doc.Root.Name!="drawings"||(string)doc.Root.Attribute("version")!="1")throw new InvalidDataException();
                var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var result=new List<Entry>();
                foreach(var el in doc.Root.Elements("item")){
                    var p=DrawingPath((string)el.Attribute("path"));
                    DateTime utc;
                    if(p==null||!DateTime.TryParseExact((string)el.Attribute("utc"),"o",CultureInfo.InvariantCulture,
                        DateTimeStyles.RoundtripKind,out utc)||utc.Kind!=DateTimeKind.Utc||!seen.Add(p))continue;
                    result.Add(new Entry{Path=p,Utc=utc,Status=Clean((string)el.Attribute("status"),120,false),Details=Clean(el.Value,MaxDetails,true)});
                    if(result.Count==Limit)break;
                }
                return result.ToArray();
            }
            internal void Save(string path,string status,string details)
            {
                string canonical=DrawingPath(path);
                if(canonical==null)return;
                using(Lock()){
                    var rows=Read().Where(e=>!string.Equals(e.Path,canonical,StringComparison.OrdinalIgnoreCase)).Take(Limit-1).ToList();
                    rows.Insert(0,new Entry{Path=canonical,Utc=DateTime.UtcNow,Status=Clean(status,120,false),Details=Clean(details,MaxDetails,true)});
                    var root=new XElement("drawings",new XAttribute("version",1),
                        rows.Select(e=>new XElement("item",new XAttribute("path",e.Path),new XAttribute("status",e.Status),
                            new XAttribute("utc",e.Utc.ToString("o",CultureInfo.InvariantCulture)),e.Details)));
                    var tmp=Index+"."+Guid.NewGuid().ToString("N")+".tmp";
                    try{
                        using(var f=new FileStream(tmp,FileMode.CreateNew,FileAccess.Write,FileShare.None))
                        using(var w=XmlWriter.Create(f,new XmlWriterSettings{Encoding=new UTF8Encoding(false),NewLineHandling=NewLineHandling.Entitize}))root.Save(w);
                        if(File.Exists(Index))File.Replace(tmp,Index,null);else File.Move(tmp,Index);
                    }finally{if(File.Exists(tmp))File.Delete(tmp);}
                }
            }
            internal void Clear()
            {
                using(Lock())File.Delete(Index);
            }
        }
    }
}