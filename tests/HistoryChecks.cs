using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using SwDesk;

// Compile with src/DrawingHistory.cs. The real user profile is never referenced.
internal static class HistoryChecks
{
    static int count;
    static void Check(bool value,string name)
    {
        if(!value)throw new InvalidOperationException(name);
        count++;
    }
    static int Main()
    {
        string dir=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"history-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var store=new DrawingHistory.Store(dir);
        string sample=Path.Combine(dir,"甲&乙.SLDDRW"),other=Path.Combine(dir,"子目录","甲&乙.SLDDRW");
        string reserved=Path.Combine(dir,"settings.json");
        try{
            File.WriteAllText(sample,"unchanged");
            File.WriteAllText(reserved,"keep");
            Check(store.Read().Length==0&&!File.Exists(store.Index),"read absent");
            foreach(string bad in new[]{null,"","  ","foo.slddrw","C:foo.slddrw",@"\foo.slddrw",@"C:\a.sldprt",
                @"C:\file.SLDDRW.exe",@"C:\a:b.slddrw",@"C:\?.slddrw",@"C:\*.slddrw",@"\\?\C:\a.slddrw",
                @"\\.\share\a.slddrw",@"\\host\a.slddrw","file:///C:/a.slddrw","https://domain/a.slddrw","C:\\x\na.slddrw",
                @"C:\"+new string('a',1025)+".slddrw"}){
                Check(DrawingHistory.DrawingPath(bad)==null,"invalid path");
                store.Save(bad,"bad","bad");
            }
            Check(!File.Exists(store.Index),"invalid ignored");
            Check(DrawingHistory.DrawingPath(@"\\server\drawings\a.slddrw")==@"\\server\drawings\a.slddrw","UNC syntactic only");
            Check(DrawingHistory.DrawingPath(@"Z:\机架\旧图\..\轴.slddrw")==@"Z:\机架\轴.slddrw","path canonicalization");
            string report="检查 <2/3> & '孔' \"槽\"\r\n卷边 6.5×10.2\n😀";
            store.Save(sample,"待核 2 项",report);
            var result=store.Read();
            Check(result.Length==1&&result[0].Path==sample,"unicode name");
            Check(result[0].Status=="待核 2 项"&&result[0].Details==report,"report round trip");
            Check(result[0].Utc.Kind==DateTimeKind.Utc&&result[0].Utc<=DateTime.UtcNow,"utc timestamp");
            store.Save(other,null,null);
            result=store.Read();
            Check(result.Length==2&&result[0].Path==other&&result[1].Path==sample,"same name different folder");
            Check(result[0].Status==""&&result[0].Details=="","empty report");
            store.Save(sample.ToLowerInvariant(),"较新\r\n记录","修改\0建议");
            result=store.Read();
            Check(result.Length==2&&result[0].Status.StartsWith("较新")&&!result[0].Status.Contains("\n"),"newest replaces same path");
            Check(!result[0].Details.Contains('\0')&&result[0].Details.Contains("建议"),"xml control chars");
            store.Save(sample,new string('a',180),"首行"+new string('图',16001)+"\ud800末尾建议");
            result=store.Read();
            Check(result[0].Status.Length<=120&&result[0].Details.Length<=16000&&result[0].Details.Contains("截短"),"limits");
            Check(result[0].Details.StartsWith("首行")&&result[0].Details.EndsWith("末尾建议"),"preserve summary and final advice");
            store.Save(sample,"测试","a\ud800b\udfff");
            Check(store.Read()[0].Details=="a b ","invalid UTF16");
            for(int i=0;i<DrawingHistory.Limit+4;i++)store.Save(Path.Combine(dir,i+".slddrw"),i.ToString(),"test");
            result=store.Read();
            Check(result.Length==DrawingHistory.Limit&&result.Last().Status=="4","retention");
            Check(result[0].Status==(DrawingHistory.Limit+3).ToString(),"latest first");
            Check(Directory.GetFiles(dir,"*.tmp").Length==0&&!File.Exists(store.Index+".lock"),"clean index");
            File.WriteAllText(store.Index,"<drawings version=\"2\"/>");
            bool failed=false;try{store.Read();}catch(InvalidDataException){failed=true;}
            Check(failed,"unknown version");
            string xml="<!DOCTYPE drawings [<!ENTITY test 'text'>]><drawings version='1'>&test;</drawings>";
            File.WriteAllText(store.Index,xml);
            failed=false;try{store.Read();}catch(System.Xml.XmlException){failed=true;}
            Check(failed,"no DTD");
            store.Clear();
            Check(!File.Exists(store.Index)&&File.ReadAllText(sample)=="unchanged"&&File.ReadAllText(reserved)=="keep","index only");
            Parallel.For(0,12,new ParallelOptions{MaxDegreeOfParallelism=3},i=>
                new DrawingHistory.Store(dir).Save(Path.Combine(dir,"thread"+i+".slddrw"),"状态","报告"));
            Check(store.Read().Length==12,"concurrent saves");
            store.Clear();store.Clear();Check(store.Read().Length==0,"idempotent clear");
            Console.WriteLine("History checks passed: "+count);
            return 0;
        }finally{
            if(File.Exists(store.Index))File.Delete(store.Index);
            File.Delete(sample);File.Delete(reserved);
            Directory.Delete(dir,false);
        }
    }
}

