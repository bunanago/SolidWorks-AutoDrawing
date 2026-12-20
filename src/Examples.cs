using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using SolidWorks.Interop.sldworks;
using View=SolidWorks.Interop.sldworks.View;
using Path=System.IO.Path;

namespace SwDesk
{
    public sealed class ExampleResult {
        public Settings Candidate;
        public int Files,Pages,Views,Dimensions,Isometric,Tables,Slots,Skipped;
        public string Summary;
    }

    // The only reader for an approved drawing is the local SW session. Material,
    // customer names, file paths, note text and measured values are not persisted.
    public static class Examples
    {
        internal static string Consensus(List<string> data) {
            if(data.Count==0)return null;
            var g=data.GroupBy(x=>x).OrderByDescending(x=>x.Count()).First();
            return g.Count()*3>=data.Count*2?g.Key:null;
        }
        internal static double Median(List<double> numbers) {
            var values=numbers.OrderBy(z=>z).ToArray();
            if(values.Length==0)return 0;
            return (values[values.Length/2]+values[(values.Length-1)/2])*.5;
        }
        static string Direction(string name) {
            string t=(name??"").Trim('*',' ').ToLowerInvariant();
            string[] eng={"","front","back","left","right","top","bottom"};
            for(int i=1;i<RuleBook.Fronts.Length;i++)
                if(t==eng[i]||t==RuleBook.Fronts[i]||t==RuleBook.Fronts[i]+"图")return RuleBook.Fronts[i];
            return null;
        }
        static bool Iso(View v) {
            string n=v.GetOrientationName()??"";
            return n.Contains("等轴")||n.IndexOf("isometric",StringComparison.OrdinalIgnoreCase)>=0;
        }
        static void Layers(View view,List<double> gaps,ExampleResult result){
            var net=new Box(view);
            var levels=new List<double>[] {new List<double>(),new List<double>(),new List<double>(),new List<double>()};
            foreach(var dim in Audit.Dims(view)){
                var ann=(Annotation)dim.GetAnnotation();
                if(ann==null||ann.IsDangling()||ann.Visible!=1||dim.GetOverride())continue;
                result.Dimensions++;
                if(dim.Type2!=2)continue;
                var dp=ann.GetDisplayData() as DisplayData;if(dp==null||dp.GetTextCount()==0)continue;
                var pt=Sw.Nums(ann.GetPosition());if(pt.Length<2)continue;
                var angle=dp.GetTextAngleAtIndex(0);
                if(Math.Abs(Math.Sin(angle))<1e-4) {
                    if(pt[1]>net.T)levels[0].Add(pt[1]);
                    if(pt[1]<net.B)levels[1].Add(pt[1]);
                }else if(Math.Abs(Math.Cos(angle))<1e-4) {
                    if(pt[0]>net.R)levels[2].Add(pt[0]);
                    if(pt[0]<net.L)levels[3].Add(pt[0]);
                }
            }
            foreach(var side in levels) {
                side.Sort();
                for(int j=1;j<side.Count;j++){
                    double dist=(side[j]-side[j-1])*1000;
                    if(dist>=5.99&&dist<=14.01)gaps.Add(Math.Round(dist,1));
                }
            }
        }
        public static ExampleResult Study(SldWorks sw,string[] files,Settings active,Action<string> log) {
            var prior=sw.ActiveDoc as ModelDoc2;
            var res=new ExampleResult{Candidate=active.Clone()};
            var papers=new List<string>();var directions=new List<string>();var gaps=new List<double>();
            string[] paths=files.Select(Path.GetFullPath).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            Sw.Require(paths.Length>0&&paths.All(s=>Sw.Eq(Path.GetExtension(s),".slddrw")),"只读学习须选择原生 .SLDDRW 文件。");
            using(var session=new SwSession(sw)){
                try{
                    foreach(string path in paths) {
                        ModelDoc2 d=null;bool own=false;
                        try{
                            if(log!=null)log("本机读取合格图 "+(res.Files+res.Skipped+1)+" / "+paths.Length);
                            d=sw.GetOpenDocumentByName(path) as ModelDoc2;
                            if(d==null) {
                                int e=0,w=0;
                                d=sw.OpenDoc6(path,3,1|2|16,"",ref e,ref w);
                                own=d!=null&&Sw.Eq(path,d.GetPathName());
                                Sw.Require(d!=null&&e==0,"SW 无法打开该图，错误码 "+e);
                            }
                            Sw.Require(d.GetType()==3&&Sw.Eq(path,d.GetPathName()),"同名图路径不一致，已跳过。");
                            Sw.Require(own||!d.GetSaveFlag(),"当前合格图还有未保存的修改，已跳过。");
                            var sheets=(DrawingDoc)d;
                            var ids=Sw.Items(sheets.GetSheetNames()).OfType<string>().ToArray();
                            foreach(string id in ids) {
                                var sheet=sheets.get_Sheet(id);
                                var views=Sw.Items(sheet.GetViews()).OfType<View>().Where(v=>v.Type!=1).ToArray();
                                if(views.Length==0||views.Any(v=>v.IsFlatPatternView()))continue;
                                var front=views.FirstOrDefault(v=>!Iso(v)&&v.GetBaseView()==null);
                                if(front==null)continue;
                                double w=0,h=0;sheet.GetSize(ref w,ref h);
                                var paper=RuleBook.PaperName(w,h);if(paper!="自定义")papers.Add(paper);
                                var direction=Direction(front.GetOrientationName());if(direction!=null)directions.Add(direction);
                                if(views.Any(Iso))res.Isometric++;
                                res.Pages++;res.Views+=views.Length;
                                foreach(var view in views){
                                    if(!Iso(view))Layers(view,gaps,res);
                                    res.Slots+=Sw.Items(view.GetNotes()).OfType<Note>().Count(n=>(n.PropertyLinkedText??"").Contains("\"×\""));
                                }
                                res.Tables+=Sw.Items(sheet.GetViews()).OfType<View>().SelectMany(q=>Sw.Items(q.GetTableAnnotations()).OfType<TableAnnotation>()).Distinct().Count();
                            }
                            res.Files++;
                        }catch(Exception ex){
                            res.Skipped++;
                            if(log!=null)log("未纳入第 "+(res.Skipped+res.Files)+" 份图 · "+ex.Message);
                        }finally{if(own&&d!=null)sw.CloseDoc(d.GetTitle());}
                    }
                }finally{if(prior!=null)Sw.Activate(sw,prior);}
            }
            Sw.Require(res.Pages>0,"未找到能提取版式的合格成形图页。");
            var opt=res.Candidate;
            var evidence=new List<string>();
            var dominant=Consensus(papers);
            if(dominant!=null){opt.DefaultSheet=dominant;evidence.Add("常用图幅 "+dominant+"（"+papers.Count(x=>x==dominant)+"/"+papers.Count+"）");}
            dominant=Consensus(directions);
            if(dominant!=null){opt.MainDirection=dominant;evidence.Add("常用主视 "+dominant+"（"+directions.Count(x=>x==dominant)+"/"+directions.Count+"）");}
            if(res.Isometric*3>=res.Pages*2||res.Isometric*3<=res.Pages){
                opt.ShowIso=res.Isometric*3>=res.Pages*2;evidence.Add("等轴测图 "+res.Isometric+"/"+res.Pages+" 页");
            }
            if(gaps.Count>=2){opt.DimGap=Math.Round(Median(gaps),1);evidence.Add("尺寸线间距中位数 "+Sw.F(opt.DimGap)+" mm（"+gaps.Count+" 对）");}
            opt.RuleTitle="合格图习惯 · "+res.Pages+" 页";
            res.Summary="读取 "+res.Files+" 份 · 跳过 "+res.Skipped+" 份 · 纳入 "+res.Pages+" 页\r\n"+res.Views+
                " 个视图，"+res.Dimensions+" 项有效尺寸，"+res.Tables+" 张表\r\n"+string.Join("\r\n",evidence)+
                "\r\n\r\n只提议版式和间距。已指定的模板优先。技术要求、公差和签名仍须按当前设计确定。";
            return res;
        }
    }
}
