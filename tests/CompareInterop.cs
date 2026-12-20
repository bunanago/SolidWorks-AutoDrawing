// Standalone .NET Framework 4.8 / C# 5. No reference to SOLIDWORKS or the product is linked into this tool.
// From repository root, use Framework64\v4.0.30319\csc.exe /platform:x64 /out:build\verify\CompareInterop.exe tests\CompareInterop.cs
// CompareInterop.exe [older product directory] [newer product directory] [source root]
// The two product builds must use the same source. Each directory must contain its own three PIAs.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;

[Serializable]
public sealed class InteropSnapshot
{
    public Version Version;
    public int DispatchIds;
    public Dictionary<string,string> Members = new Dictionary<string,string>();
    public Dictionary<string,string> Interfaces = new Dictionary<string,string>();
    public Dictionary<string,string> Constants = new Dictionary<string,string>();
}

public sealed class InteropReader : MarshalByRefObject
{
    const string Prefix = "SolidWorks.Interop.";
    readonly Dictionary<string,Assembly> local = new Dictionary<string,Assembly>(StringComparer.OrdinalIgnoreCase);
    readonly InteropSnapshot result = new InteropSnapshot();
    static readonly Type[] Context = Enumerable.Repeat(typeof(object),32).ToArray();

    Assembly Load(string dir,string file)
    {
        string path = Path.GetFullPath(Path.Combine(dir,file));
        if (!File.Exists(path)) throw new FileNotFoundException("Missing input "+path);
        Assembly a = Assembly.ReflectionOnlyLoadFrom(path);
        if (!a.ReflectionOnly || !String.Equals(a.Location,path,StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Unexpected assembly binding for "+path);
        local.Add(a.GetName().Name,a);
        return a;
    }

    void CheckReferences(Assembly a)
    {
        foreach (var name in a.GetReferencedAssemblies())
        {
            Assembly dependency;
            if (local.TryGetValue(name.Name,out dependency))
            {
                if (!String.Equals(name.FullName,dependency.FullName,StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException(a.GetName().Name+" expects "+name.FullName+
                        " but the folder contains "+dependency.FullName);
            }
            else if (name.Name=="mscorlib" || name.Name=="System" || name.Name.StartsWith("System.",StringComparison.Ordinal)
                || name.Name=="Microsoft.CSharp" || name.Name=="Microsoft.VisualBasic" || name.Name=="Accessibility")
                Assembly.ReflectionOnlyLoad(name.FullName);
            else throw new InvalidOperationException("Unresolved product reference "+name.FullName);
        }
    }

    static string Arg(ParameterInfo p)
    {
        // Use metadata only. Do not construct attributes from either input.
        string marshaling=String.Join(",",p.GetCustomAttributesData()
            .Where(a=>a.AttributeType.FullName=="System.Runtime.InteropServices.MarshalAsAttribute")
            .Select(a=>a.ToString()));
        return p.ParameterType.FullName+"/"+(int)p.Attributes+"/"+marshaling;
    }

    void Add(MethodInfo m)
    {
        if (m==null) throw new MissingMethodException("A required PIA member is missing.");
        Type t=m.DeclaringType;
        string key=t.FullName+"."+m.Name;
        if (result.Members.ContainsKey(key)) return;
        // Managed event adapters and delegates are ComVisible(false). Their
        // auto-generated CLR GUID depends on the PIA version. The actual COM
        // connection point is the imported source of ComEventInterfaceAttribute.
        if(t.IsImport)result.Interfaces[t.FullName]=t.GUID.ToString("D");
        else if(m.Name.StartsWith("add_")||m.Name.StartsWith("remove_")){
            var metadata=t.GetCustomAttributesData().Single(a=>a.AttributeType.FullName=="System.Runtime.InteropServices.ComEventInterfaceAttribute");
            var source=(Type)metadata.ConstructorArguments[0].Value;
            if(!source.IsImport||source.Assembly!=t.Assembly)throw new InvalidOperationException("Invalid event source "+key);
            result.Interfaces[t.FullName]="event source "+source.FullName;
            Add(source.GetMethod(m.Name.Substring(m.Name.IndexOf('_')+1)));
        }else if(t.BaseType==null||t.BaseType.FullName!="System.MulticastDelegate")
            result.Interfaces[t.FullName]=t.GUID.ToString("D");
        var methods=t.GetMethods(BindingFlags.Instance|BindingFlags.Public|BindingFlags.DeclaredOnly)
            .OrderBy(x=>x.MetadataToken).ToArray();
        int position=Array.FindIndex(methods,x=>x.MetadataToken==m.MetadataToken);
        if (position<0) throw new InvalidOperationException("Cannot resolve member order for "+key);
        var attr=m.GetCustomAttributesData().FirstOrDefault(a=>a.AttributeType.FullName=="System.Runtime.InteropServices.DispIdAttribute");
        string disp=attr==null?"-":attr.ConstructorArguments[0].Value.ToString();
        if (attr!=null) result.DispatchIds++;
        result.Members.Add(key,"order="+position+",disp="+disp+",return="+Arg(m.ReturnParameter)+
            ",args="+String.Join(";",m.GetParameters().Select(Arg)));
    }

    void ReadMembers(Assembly product)
    {
        // ECMA-335 MemberRef table, token type 0x0a, starts at row 1. Resolve generic placeholders
        // so unrelated LINQ and framework references also decode without skipped rows.
        var module=product.ManifestModule;
        for (int i=1;i<=0x00ffffff;i++)
        {
            MemberInfo member;
            try { member=module.ResolveMember(0x0a000000|i,Context,Context); }
            catch (ArgumentOutOfRangeException) { break; }
            catch (Exception e) { throw new InvalidOperationException(product.FullName+" MemberRef "+i+" failed.",e); }
            Type t=member.DeclaringType;
            if (t==null || t.Namespace==null || !t.Namespace.StartsWith(Prefix,StringComparison.Ordinal)) continue;
            if (!t.Assembly.ReflectionOnly || !local.ContainsKey(t.Assembly.GetName().Name))
                throw new InvalidOperationException("Reference outside local PIA set "+member.Name);
            // Event subscriptions reference a delegate constructor, not a COM method.
            // Compare its signature AND the actual callback shape on both PIAs.
            var ctor=member as ConstructorInfo;
            if(ctor!=null && t.BaseType!=null && t.BaseType.FullName=="System.MulticastDelegate"){
                result.Members[t.FullName+".ctor"]=String.Join(";",ctor.GetParameters().Select(Arg));
                Add(t.GetMethod("Invoke"));
            }else Add(member as MethodInfo);
        }
    }

    public InteropSnapshot Inspect(string dir,string[] constants)
    {
        var tokens=new Dictionary<string,string> {
            {"sldworks","7c4797c3e4eeac03"}, {"swconst","19f43e188e4269d8"}, {"swpublished","89a97bdc5284e6d8"} };
        foreach (var pair in tokens)
        {
            var a=Load(dir,Prefix+pair.Key+".dll");
            var n=a.GetName();
            string token=BitConverter.ToString(n.GetPublicKeyToken()).Replace("-","").ToLowerInvariant();
            if (n.Name!=Prefix+pair.Key || token!=pair.Value || (result.Version!=null && result.Version!=n.Version))
                throw new InvalidOperationException("Unexpected or mixed PIA identity "+n.FullName);
            result.Version=n.Version;
        }
        var programs=new[]{"SwDesk.dll","SwDesk.Start.exe","SwDesk.Setup.exe"}.Select(n=>Load(dir,n)).ToArray();
        foreach (var assembly in programs) CheckReferences(assembly);
        foreach (var assembly in programs) ReadMembers(assembly);
        if (result.Members.Count==0) throw new InvalidOperationException("No direct PIA calls found.");
        var callback=local[Prefix+"swpublished"].GetType(Prefix+"swpublished.ISwAddin",true);
        Add(callback.GetMethod("ConnectToSW"));
        Add(callback.GetMethod("DisconnectFromSW"));
        var swconst=local[Prefix+"swconst"];
        foreach (string constant in constants)
        {
            int dot=constant.LastIndexOf('.');
            Type t=swconst.GetType(Prefix+"swconst."+constant.Substring(0,dot),true);
            FieldInfo f=t.GetField(constant.Substring(dot+1));
            if (f==null || !f.IsLiteral) throw new MissingFieldException("Missing PIA enum "+constant);
            result.Constants[constant]=Convert.ToString(f.GetRawConstantValue(),CultureInfo.InvariantCulture);
        }
        return result;
    }
}

internal static class CompareInterop
{
    static string[] Constants(string root)
    {
        var re=new Regex(@"\b(sw\w+_e)\s*\.\s*(sw\w+)\b",RegexOptions.CultureInvariant);
        var names=new HashSet<string>();
        foreach (string dir in new[]{"src","app"})
            foreach (string path in Directory.GetFiles(Path.Combine(root,dir),"*.cs",SearchOption.AllDirectories))
                foreach (Match m in re.Matches(File.ReadAllText(path))) names.Add(m.Groups[1].Value+"."+m.Groups[2].Value);
        if (names.Count==0) throw new InvalidOperationException("No swconst literals in src or app under "+root);
        return names.OrderBy(s=>s).ToArray();
    }

    static InteropSnapshot Inspect(string folder,string[] constants)
    {
        // Product versions and simple names can be identical. A separate reflection-only load context per
        // build prevents the second pass silently reusing the first assembly.
        var domain=AppDomain.CreateDomain("Metadata "+folder);
        try
        {
            var type=typeof(InteropReader);
            var reader=(InteropReader)domain.CreateInstanceAndUnwrap(type.Assembly.FullName,type.FullName);
            var report=reader.Inspect(folder,constants);
            Console.WriteLine("{0}  PIA {1}  interfaces={2}  members={3}  DispIds={4}  enums={5}",
                folder,report.Version,report.Interfaces.Count,report.Members.Count,report.DispatchIds,report.Constants.Count);
            return report;
        }
        finally { AppDomain.Unload(domain); }
    }

    static int Diff(string label,Dictionary<string,string> oldValues,Dictionary<string,string> newValues)
    {
        int differences=0;
        foreach (string key in oldValues.Keys.Union(newValues.Keys).OrderBy(x=>x))
        {
            string a,b;
            if (!oldValues.TryGetValue(key,out a)) a="<absent>";
            if (!newValues.TryGetValue(key,out b)) b="<absent>";
            if (a==b) continue;
            differences++;
            Console.WriteLine("DIFF {0} {1}\n  older {2}\n  newer {3}",label,key,a,b);
        }
        return differences;
    }

    static int Main(string[] args)
    {
        try
        {
            if (args.Length>3) throw new ArgumentException("CompareInterop [older-folder] [newer-folder] [source-root]");
            var root=Path.GetFullPath(args.Length>2?args[2]:".");
            var older=Path.GetFullPath(args.Length>0?args[0]:Path.Combine(root,"build","2020"));
            var newer=Path.GetFullPath(args.Length>1?args[1]:Path.Combine(root,"build","verify"));
            var constants=Constants(root);
            var a=Inspect(older,constants);
            var b=Inspect(newer,constants);
            if (a.Version.Major>=b.Version.Major)
                throw new InvalidOperationException("Expected genuinely different PIA generations, older build first.");
            int differences=Diff("IID",a.Interfaces,b.Interfaces)+Diff("member",a.Members,b.Members)+
                Diff("constant",a.Constants,b.Constants);
            Console.WriteLine("{0}. Metadata differences={1}. No SW process or product code ran.",
                differences==0?"PASS":"FAIL",differences);
            return differences==0?0:1;
        }
        catch(Exception ex){Console.Error.WriteLine("CHECK FAILED "+ex);return 2;}
    }
}
