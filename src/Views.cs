using System;
using System.Collections.Generic;
using System.Linq;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;
using View=SolidWorks.Interop.sldworks.View;

namespace SwDesk
{
    internal struct Box
    {
        public double L,B,R,T;
        public Box(double l,double b,double r,double t){L=l;B=b;R=r;T=t;}
        public Box(View v){double[] a=Sw.Nums(v.GetOutline());L=a[0];B=a[1];R=a[2];T=a[3];}
        public double W{get{return R-L;}}public double H{get{return T-B;}}
        public double X{get{return (R+L)*.5;}}public double Y{get{return (T+B)*.5;}}
        public Box Grow(double val){return new Box(L-val,B-val,R+val,T+val);}
        public bool Overlaps(Box b){return L<b.R&&R>b.L&&B<b.T&&T>b.B;}
        public bool Inside(Box b){return L>=b.L&&B>=b.B&&R<=b.R&&T<=b.T;}
    }

    internal class Page
    {
        readonly SldWorks app;
        internal SldWorks Application{get{return app;}}
        readonly ModelDoc2 source, drawing;
        readonly DrawingDoc dd;
        readonly Sheet sheet;
        readonly Settings options;
        readonly Report report;
        readonly bool frame,first;
        readonly double[] dims;
        public List<View> Orthos=new List<View>(),All=new List<View>();
        public double Width,Height,TableRight,TableTop,TableWidth,TableHeight;
        public Box Bounds,Title,ViewSpace;
        public double Scale;
        bool IsoRight;
        public View Iso;
        public static readonly double[] Scales={10,5,4,2.5,2,1,.5,.4,.25,.2,.125,.1,.08,.05,.04,.025,.02,.01,.005,.002,.001};
        public Page(SldWorks app,ModelDoc2 source,ModelDoc2 drawing,Settings options,Report r,bool frame,double[] box) {
            this.app=app;this.source=source;this.drawing=drawing;dd=(DrawingDoc)drawing;sheet=(Sheet)dd.GetCurrentSheet();
            this.frame=frame;this.options=options;report=r;
            sheet.GetSize(ref Width,ref Height);
            Sw.Require(Width>.13&&Height>.13,"模板图幅无效，未生成视图。");
            double[] p=Sw.Nums(sheet.GetProperties2());first=p.Length<5||p[4]!=0;
            double pad=Width>.55?.016:.011;
            Bounds=new Box(.027,pad,Width-pad,Height-pad);
            Title=new Box(Bounds.R-options.TitleWidth/1000,Bounds.B,Bounds.R,Bounds.B+options.TitleHeight/1000);
            var format=(View)dd.GetFirstView();
            bool gbTitle=Sw.Items(format.GetAnnotations()).OfType<Annotation>().Select(a=>a.GetSpecificAnnotation() as Note).Where(n=>n!=null)
                .Any(n=>(n.PropertyLinkedText??"").Contains("阶段标记A"));
            bool standardTitle=gbTitle&&Math.Abs(options.TitleHeight-58)<1e-6&&Math.Abs(options.TitleWidth-180)<1e-6;
            if(standardTitle)
                {
                    double border=Math.Min(Width,Height)>.32?.010:.005;
                    Title=new Box(Width-.180-border,border,Width-border,border+.056);
                }
            TableRight=Title.R;TableTop=Bounds.T-.012;
            bool autoGb=standardTitle&&frame&&options.IncludeTable&&source.GetType()==2&&
                String.IsNullOrWhiteSpace(options.Template)&&String.IsNullOrWhiteSpace(options.AssemblyTable);
            TableWidth=frame&&options.IncludeTable?NativeTables.ReservedWidth(Bounds.W,Title.W,autoGb):0;
            TableHeight=TableTop-Title.T;
            if(TableWidth>0&&source.GetType()==2){
                int items=Sw.Items(((AssemblyDoc)source).GetComponents(true)).OfType<Component2>().Where(c=>!c.IsSuppressed())
                          .Select(c=>c.GetPathName()+"@"+c.ReferencedConfiguration).Distinct(StringComparer.OrdinalIgnoreCase).Count();
                double needed=Math.Max(.042,.009*(items+2));
                if(needed+.090<TableHeight){
                    IsoRight=true;TableHeight=needed; TableTop=Title.T+needed;
                }
            }
            ViewSpace=new Box(Bounds.L+.006,Title.T+.003,Bounds.R-TableWidth-(TableWidth>0?.015:.005),Bounds.T-.013);
            if(frame&&TableWidth>0&&ViewSpace.R<Title.L+.005)ViewSpace.B=Bounds.B+.008;
            if(!frame&&options.DimensionDetails){
                double reserve=HoleTables.Reserve(source,options.HoleTableThreshold);
                if(reserve>0&&ViewSpace.W-reserve>.18){
                    ViewSpace.R-=reserve;
                    report.Say("检测到分散密集孔，为孔表保留 "+Sw.F(reserve*1000)+" mm。");
                }
            }
            dims=new double[]{box[3]-box[0],box[4]-box[1],box[5]-box[2]};
            report.Say("图幅 "+Sw.F(Width*1000)+" × "+Sw.F(Height*1000)+" mm · "+(first?"第一角法":"第三角法"));
        }
        int Front() {
            int requested=Array.IndexOf(new[]{"自动","前视","后视","左视","右视","上视","下视"},options.MainDirection);
            if(requested>0)return requested;
            return AutoFront(dims[0],dims[1],dims[2],ViewSpace.W,ViewSpace.H);
        }
        internal static int AutoFront(double x,double y,double z,double sheetWidth,double sheetHeight){
            // A long square tube modelled along Z fits a landscape sheet much better
            // in the right view. Preserve the dominant broad face on flat stock.
            if(sheetWidth>sheetHeight&&Math.Min(x,y)>=.64*Math.Max(x,y)&&z>1.5*Math.Max(x,y))return 4;
            if(x<y*.75&&x<z*.75)return 4;
            if(y<z*.8)return 5;
            return 1;
        }
        static double PickScale(double max){
            double s=Scales.FirstOrDefault(a=>a<=max+.000001);
            Sw.Require(s>0,"零件尺寸与图幅不匹配，请选择大图幅。");return s;
        }
        void SheetScale(double scale) {
            int num=1,den=1;
            for(den=1;den<=1000;den++)if(Math.Abs(scale*den-Math.Round(scale*den))<.00001){num=(int)Math.Round(scale*den);break;}
            Sw.Require(sheet.SetScale(num,den,false,false),"模板比例调整失败。");
            Scale=scale;
        }
        void Configure(View v,bool parent,bool iso){
            Sw.Require(v!=null,"视图创建失败，检查模型引用与 SW 视图名称。");
            if(!parent) {
                if(!Sw.Eq(v.ReferencedConfiguration,report.Configuration))v.ReferencedConfiguration=report.Configuration;
                v.UseSheetScale=1;
            }else v.UseParentScale=true;
            v.SetDisplayMode3(false,(int)swViewDisplayMode_e.swViewDisplayMode_HiddenLinesRemoved,false,true);
            All.Add(v);if(!iso)Orthos.Add(v);else Iso=v;
        }
        View Named(int n,double x,double y){
            var names=Sw.Items(source.GetModelViewNames());
            Sw.Require(names.Length>n,"SW 未返回标准视图名。");
            return dd.CreateDrawViewFromModelView3(report.Reference,(string)names[n],x,y,0);
        }
        View Project(View mother,double x,double y){
            drawing.ClearSelection2(true);
            var ok=drawing.Extension.SelectByID2(mother.Name,"DRAWINGVIEW",0,0,0,false,0,null,0);
            Sw.Require(ok,"无法选择主视图进行投影。");
            var v=dd.CreateUnfoldedViewAt3(x,y,0,false);drawing.ClearSelection2(true);
            Sw.Require(v!=null&&v.GetBaseView()!=null,"无法建立对齐的投影视图。");
            return v;
        }
        static void Place(View v,double cx,double cy){
            double[] pos=Sw.Nums(v.Position);Box b=new Box(v);
            pos[0]+=cx-b.X;pos[1]+=cy-b.Y;v.Position=pos;
        }
        void Predefined(View[] before){
            Sw.Require(before.All(v=>v.ReferencedDocument==null),"所选模板已含模型引用，请使用空白模板或预定义视图。");
            Sw.Require(dd.InsertModelInPredefinedView(report.Reference),"无法填充模板预定义视图。");
            drawing.EditRebuild3();
            foreach(View v in Sw.Views(drawing)){
                if(v.ReferencedDocument==null){report.Warn("模板视图 "+v.Name+" 未关联模型。");continue;}
                if(v.GetBaseView()==null&&!Sw.Eq(v.ReferencedConfiguration,report.Configuration))v.ReferencedConfiguration=report.Configuration;
                string name=v.GetOrientationName()??"";
                bool iso=name.Contains("等轴")||name.IndexOf("isometric",StringComparison.OrdinalIgnoreCase)>=0;
                if(iso)Iso=v;else Orthos.Add(v);
            }
            All.AddRange(Orthos);if(Iso!=null)All.Add(Iso);
            Sw.Require(Orthos.Count>0,"模板中未找到可用的正交视图。");
            Scale=Orthos[0].ScaleDecimal;
        }
        public static int Tangents(ModelDoc2 drawing,bool set) {
            int count=0;
            foreach(object group in Sw.Items(((DrawingDoc)drawing).GetViews()))
                foreach(View v in Sw.Items(group).OfType<View>()){
                    if(v.Type==1)continue;
                    int mode=(int)swDisplayTangentEdges_e.swTangentEdgesHidden;
                    if(set)v.SetDisplayTangentEdges2(mode);
                    if(v.GetDisplayTangentEdges2()!=mode)count++;
                }
            return count;
        }
        public void Build(){
            var before=Sw.Views(drawing);
            if(before.Length>0)Predefined(before);else BuildNew();
            sheet.CustomPropertyView=Orthos[0].Name;
            Tangents(drawing,true);
            drawing.ClearSelection2(true);dd.ActivateView("");drawing.EditRebuild3();
            foreach(View v in All) {
                if(v.IsFlatPatternView())throw new InvalidOperationException("模板产生了展开图，请选择成形图模板。");
                if(!Sw.Eq(Sw.ModelPath(v),report.Reference)||!Sw.Eq(Sw.ModelConfig(v),report.Configuration))
                    throw new InvalidOperationException("视图 "+v.Name+" 与文件或配置不符，已停止。");
            }
            if(before.Length==0)ViewScale.Label(drawing,this,report);
            report.Say("视图已关联 · "+Orthos[0].GetOrientationName()+" · "+All.Count+" 个视图");
        }
        void BuildNew(){
            int id=Front();
            double x=id<=2?dims[0]:id<=4?dims[2]:dims[0];
            double y=id<=4?dims[1]:dims[2];
            double z=id<=2?dims[2]:id<=4?dims[0]:dims[1];
            double gap=ViewSpace.W>=.28?.035:.027;
            double reserve=ViewSpace.H>=.19?.033:.024;
            bool dense=report.Features!=null&&report.Features.Dense;
            if(dense){
                // Baseline dimensions are split across both sides. Keep extra room
                // outside the main view while leaving the lower projection clear.
                gap=Math.Min(ViewSpace.H*.40,Math.Max(.071,options.DimGap*.006+.023));
                reserve=.080;
            }
            double cap=frame?2:5;
            double initial=PickScale(Math.Min(cap,Math.Min((ViewSpace.W-gap-reserve)/(x+z),(ViewSpace.H-gap-reserve)/(y+z))));
            SheetScale(initial);
            double left=ViewSpace.L+ViewSpace.W*.27,right=ViewSpace.L+ViewSpace.W*.76;
            double top=ViewSpace.T-ViewSpace.H*.26,bot=ViewSpace.B+ViewSpace.H*.24;
            if(!first){double h=bot;bot=top;top=h;}
            View main=Named(id,left,top);Configure(main,false,false);
            View side=Project(main,right,top);Configure(side,true,false);
            View plan=Project(main,left,bot);Configure(plan,true,false);
            if(options.ShowIso){View iso=Named(7,right,bot);if(iso!=null)Configure(iso,false,true);else report.Warn("等轴测视图无法创建。");}
            drawing.EditRebuild3();
            Box a=new Box(main),b=new Box(side),c=new Box(plan);
            double wx=Math.Max(a.W,c.W),wy=Math.Max(a.H,b.H);
            double quotaX=ViewSpace.W-reserve-gap, quotaY=ViewSpace.H-reserve-gap;
            double k=PickScale(Math.Min(cap,initial*Math.Min(quotaX/Math.Max(.001,wx+b.W-.008),quotaY/Math.Max(.001,wy+c.H-.015))));
            if(Math.Abs(k-initial)>1e-6){
                SheetScale(k);drawing.EditRebuild3();a=new Box(main);b=new Box(side);c=new Box(plan);
                wx=Math.Max(a.W,c.W);wy=Math.Max(a.H,b.H);
            }
            double scaleIso=Scale;
            bool slim=!frame&&Iso!=null&&b.W<.032&&c.H<.032&&ViewSpace.W-wx>.14;
            if(Iso!=null) {
                var ib=new Box(Iso);
                double f=IsoRight?Math.Min((TableWidth-.052)/ib.W,(Bounds.T-TableTop-.040)/ib.H):
                    Math.Min((ViewSpace.W-reserve-gap-wx)/Math.Max(.001,ib.W),(ViewSpace.H-reserve-gap-wy)/Math.Max(.001,ib.H));
                if(slim){
                    double available=ViewSpace.W-wx-b.W-.080;
                    double alt=Math.Min(available/Math.Max(.001,ib.W-.008),(ViewSpace.H-.038)/ib.H);
                    if(alt>f)f=alt;else slim=false;
                }
                scaleIso=PickScale(Scale*Math.Min(1,Math.Max(.05,f)));
                if(Math.Abs(scaleIso-Scale)>1e-6){
                    Iso.UseSheetScale=0;Iso.ScaleDecimal=scaleIso;
                    drawing.EditRebuild3();
                }
            }
            Box isoBox=Iso==null||IsoRight||slim?new Box():new Box(Iso);
            double xr=Math.Max(b.W,isoBox.W), yb=Math.Max(c.H,isoBox.H);
            double spaceX=ViewSpace.W-wx-xr,spaceY=ViewSpace.H-wy-yb;
            double leftRoom=spaceX*.255,topRoom=spaceY*.24,bottomRoom=topRoom;
            if(dense){
                leftRoom=Math.Min(leftRoom,Math.Max(.032,(spaceX-gap)*.45));
                bottomRoom=Math.Min(.024,Math.Max(.012,spaceY*.17));
                topRoom=Math.Min(.062,Math.Max(.027,spaceY-gap-bottomRoom));
                if(spaceX-2*leftRoom<gap-.003||spaceY-topRoom-bottomRoom<gap-.003)
                    report.Warn("密集尺寸剩余空间不足，请检查相邻投影视图，必要时改用大图幅。");
            }
            left=ViewSpace.L+leftRoom+.5*wx;right=ViewSpace.R-leftRoom-.5*xr;
            top=ViewSpace.T-topRoom-.5*wy;bot=ViewSpace.B+bottomRoom+.5*yb;
            if(!first){top=ViewSpace.B+topRoom+.5*wy;bot=ViewSpace.T-bottomRoom-.5*yb;}
            double isoX=IsoRight?TableRight-TableWidth/2:right,isoY=IsoRight?(Bounds.T+TableTop)/2:bot;
            if(slim){
                Box ib=new Box(Iso);
                double gaps=(ViewSpace.W-wx-b.W-ib.W);
                left=ViewSpace.L+gaps*.235+wx/2;
                right=left+wx/2+b.W/2+gaps*.415;
                isoX=ViewSpace.R-ib.W/2-gaps*.07;
                isoY=ViewSpace.Y;
            }
            Place(main,left,top);Place(side,right,top);Place(plan,left,bot);if(Iso!=null)Place(Iso,isoX,isoY);
            drawing.EditRebuild3();
            if(spaceX<.033||spaceY<.033)report.Warn("视图间距偏小，请检查尺寸和引线。");
            report.Say("主比例 "+Sw.F(Scale)+" · 轴测比例 "+Sw.F(scaleIso));
        }
    }
}
