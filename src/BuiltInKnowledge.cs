using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
namespace SwDesk
{
    internal static class BuiltInKnowledge
    {
        internal const string Prefix="SwDesk.Knowledge.";
        internal static SortedDictionary<string,string> Load(){
            var list=new SortedDictionary<string,string>(StringComparer.Ordinal);
            var assembly=typeof(BuiltInKnowledge).Assembly;
            foreach(var id in assembly.GetManifestResourceNames()){
                if(!id.StartsWith(Prefix,StringComparison.Ordinal)||!id.EndsWith(".md",StringComparison.OrdinalIgnoreCase))continue;
                using(var reader=new StreamReader(assembly.GetManifestResourceStream(id),Encoding.UTF8,true))
                    list[id.Substring(Prefix.Length)]=reader.ReadToEnd();
            }
            // Plain test assemblies can also run directly from the source tree.
            if(list.Count==0&&Directory.Exists(RuleBook.KnowledgeFolder))
                foreach(string file in Directory.GetFiles(RuleBook.KnowledgeFolder,"*.md"))
                    list[System.IO.Path.GetFileName(file)]=File.ReadAllText(file,Encoding.UTF8);
            return list;
        }
    }
}
