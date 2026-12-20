// Build as a standalone x64 .NET Framework executable with Compression and Compression.FileSystem.
// Run on our own packages only. Loads the product from each package into a fresh staging folder.
// No network call, login probe, COM invocation, SW activation or registry change is made.
using System;
using System.IO;
using System.IO.Compression;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;

internal static class EditionChecks{
    static int count;
    static void Verify(bool ok,string description){
        if(!ok)throw new Exception(description);
        count++;
    }
    static string Digest(Stream stream){
        using(stream)using(var h=SHA256.Create())return BitConverter.ToString(h.ComputeHash(stream)).Replace("-","");
    }
    static string Contents(ZipArchiveEntry item){
        using(var s=new StreamReader(item.Open(),Encoding.UTF8,true))return s.ReadToEnd();
    }
    static void Gate(Type t,bool expectLocked,string scenario){
        bool locked=(bool)t.GetProperty("OfflineOnly").GetValue(null,null);
        Verify(locked==expectLocked,"Incorrect offline state: "+scenario);
        bool refused=false;
        try{t.GetMethod("RequireOnline",BindingFlags.NonPublic|BindingFlags.Static).Invoke(null,null);}
        catch(TargetInvocationException ex){
            if(!(ex.InnerException is InvalidOperationException))throw;
            refused=true;
        }
        Verify(locked==refused,"Call gate differs from UI: "+scenario);
    }
    static void Scenario(string dir,ZipArchiveEntry dll,bool offline,bool enable,bool disable){
        string scenario=(offline?"locked":"optional")+"-"+enable+"-"+disable;
        string path=Path.Combine(dir,scenario);
        Directory.CreateDirectory(path);
        string file=Path.Combine(path,"SwDesk.dll");
        dll.ExtractToFile(file);
        if(enable)File.WriteAllText(Path.Combine(path,"online.enable"),"");
        if(disable)File.WriteAllText(Path.Combine(path,"offline.flag"),"");
        Environment.SetEnvironmentVariable("SWDESK_OFFLINE",null);
        var library=Assembly.LoadFile(file);
        Verify(library.Location.Equals(file,StringComparison.OrdinalIgnoreCase),"Wrong product loaded");
        var t=library.GetType("SwDesk.RuleAssistant",true);
        var articles=library.GetManifestResourceNames().Where(k=>k.StartsWith("SwDesk.Knowledge.")).ToArray();
        Verify(articles.Length>=9&&articles.Any(n=>n.Contains("出图要点"))&&articles.Any(n=>n.Contains("孔槽与缺口"))&&
               articles.Any(n=>n.Contains("折弯与尺寸"))&&articles.Any(n=>n.Contains("整架明细")),"Embedded engineering guidance");
        foreach(var id in articles)using(var input=library.GetManifestResourceStream(id))
            Verify(input!=null&&input.Length>90,"Missing embedded article");
        Verify((bool)t.GetField("OfflineBuild").GetRawConstantValue()==offline,"Edition mismatch");
        var flags=BindingFlags.Static|BindingFlags.NonPublic;
        Verify((t.GetMethod("Transport",flags)==null)==offline,"Transport emission");
        Verify((t.GetProperty("EnvironmentKey",flags)==null)==offline,"Credential access");
        Verify((library.GetType("SwDesk.CodexBridge")==null)==offline,"CLI emission");
        Verify(library.GetReferencedAssemblies().Any(a=>a.Name=="System.Net.Http")!=offline,"HTTP dependency");
        Gate(t,offline||disable||!enable,scenario);
        foreach(string value in new[]{"1","TrUe"}){
            Environment.SetEnvironmentVariable("SWDESK_OFFLINE",value);
            Gate(t,true,scenario+" "+value);
        }
        Environment.SetEnvironmentVariable("SWDESK_OFFLINE",null);
    }
    static void Check(string root,string stage,bool offline){
        string name="SW出图工作台";
        string file=Path.Combine(root,name+".zip");
        Verify(File.ReadAllText(file+".sha256.txt").Trim()==Digest(File.OpenRead(file))+"  "+Path.GetFileName(file),"ZIP digest");
        using(var zip=ZipFile.OpenRead(file)){
            var files=new Dictionary<string,ZipArchiveEntry>(StringComparer.OrdinalIgnoreCase);
            foreach(var e in zip.Entries){
                string key=e.FullName.Replace('\\','/');
                Verify(key.StartsWith(name+"/",StringComparison.Ordinal)&&!key.Contains("../")&&!key.Contains(":")&&e.Length>0,"Unexpected entry");
                files.Add(key.Substring(name.Length+1),e);
            }
            string[] items=Contents(files["SHA256.txt"]).Split(new[]{"\r\n","\n"},StringSplitOptions.RemoveEmptyEntries);
            Verify(items.Length==files.Count-1,"Manifest entry count");
            var left=new HashSet<string>(files.Keys,StringComparer.OrdinalIgnoreCase);
            foreach(string entry in items){
                string key=entry.Substring(66);
                Verify(left.Remove(key)&&Digest(files[key].Open())==entry.Substring(0,64),"Bad manifest for "+key);
                Verify(Digest(File.OpenRead(Path.Combine(root,name,key)))==entry.Substring(0,64),"Unpacked file differs: "+key);
            }
            Verify(left.SetEquals(new[]{"SHA256.txt"}),"Missing manifest member");
            Verify(files.ContainsKey("offline.flag")==offline&&files.ContainsKey("online.enable")!=offline,"Marker");
            Verify(files.Keys.Count(x=>x.StartsWith("图解说明书/")&&x.EndsWith(".png"))==5,"5 PNG instructions expected");
            Verify(files.ContainsKey("图解说明书/SW出图工作台_20张验收样图.pdf")&&files.ContainsKey("图解说明书/SW出图工作台_部署与使用图解.pdf"),"PDFs");
            foreach(var id in new[]{"sldworks","swpublished","swconst"}){
                string key="SolidWorks.Interop."+id+".dll";
                Verify(files.ContainsKey(key)&&AssemblyName.GetAssemblyName(Path.Combine(root,name,key)).Version.Major==28,"SW2020 PIA");
            }
            var apps=new HashSet<string>(files.Keys.Where(s=>s.EndsWith(".exe",StringComparison.OrdinalIgnoreCase)));
            Verify(apps.SetEquals(new[]{"出图工作台.exe","独立版.exe","插件管理.exe"}),"Unexpected executables");
            Verify(Digest(files["独立版.exe"].Open())==Digest(files["出图工作台.exe"].Open()),"Launcher binary");
            foreach(bool enable in new[]{true,false})foreach(bool disable in new[]{false,true})
                Scenario(stage,files["SwDesk.dll"],offline,enable,disable);
            Console.WriteLine("Verified "+name+" ("+files.Count+" entries, 12 lock combinations).");
        }
    }
    static void Main(string[] args){
        if(args.Length!=1)throw new ArgumentException("Pass a local release directory");
        string root=Path.GetFullPath(args[0]);
        string stage=Path.GetFullPath(Path.Combine("build","pkgcheck",Guid.NewGuid().ToString("N")));
        Check(root,stage,false);
        Console.WriteLine("Package checks passed: "+count);
    }
}