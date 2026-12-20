using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Globalization;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;

namespace SwDesk
{
    // A feature definition can stand for several occurrences in a pattern.
    // Counts here must never be printed as the quantity on a drawing.
    internal sealed class PartFeatures
    {
        internal int Faces,Dies,Hems,Gussets,Miter,Lofts,Returns,Steps,Fillets,Guides;
        internal bool Sheet,Dense,HasForm;
        internal static bool Active(object raw){
            var states=Sw.Items(raw);
            return !states.Any(x=>x is bool&&(bool)x);
        }
        internal void Count(string kind){
            switch(kind??""){
                case "FormToolInstance":case "FormTool":case "Punch":Dies++;break;
                case "Hem":Hems++;break;
                case "SMGusset":case "SheetMetalGusset":Gussets++;break;
                case "SMMiteredFlange":Miter++;break;
                case "LoftedBend":Lofts++;break;
                case "EdgeFlange":Returns++;break;
                case "Fillet":case "Round fillet corner":case "Chamfer":Fillets++;break;
                case "Extrusion":case "ICE":case "Cut":case "Boss":Steps++;break;
                case "HoleWzd":Guides++;break;
            }
        }
        internal void Finish(){
            HasForm=Dies+Hems+Gussets+Lofts>0;
            Dense=!Sheet&&(Faces>=105||Guides>=4&&Faces>=64);
        }
        internal static PartFeatures Read(ModelDoc2 source,Report r){
            var result=new PartFeatures();
            if(source==null||source.GetType()!=1)return result;
            try{
                foreach(var b in Sw.Items(((PartDoc)source).GetBodies2(0,false)).OfType<Body2>()){
                    result.Sheet|=b.IsSheetMetal();result.Faces+=b.GetFaceCount();
                }
                for(var feature=(Feature)source.FirstFeature();feature!=null;feature=(Feature)feature.GetNextFeature()){
                    string type=feature.GetTypeName2()??"";
                    if(type.EndsWith("Folder",StringComparison.Ordinal)||type.StartsWith("Ref",StringComparison.Ordinal)
                        ||type=="ProfileFeature"||type=="OriginProfileFeature"||type=="DetailCabinet")continue;
                    try{
                        if(Active(feature.IsSuppressed2(1,null)))result.Count(type);
                    }catch(COMException){r.Warn("部分模型特征状态未能核实，请检查配置和附加成形要求。");}
                }
            }catch(COMException){r.Warn("特征清单读取不完整，请核对成形与加工要求。");}
            result.Finish();
            return result;
        }
        internal void Review(Report r){
            if(Sheet){
                if(Hems>0)r.Warn("卷边 · 请核实类型、回折长度、间隙、端部避让和方向，必要时补局部剖视。");
                if(Dies>0)r.Warn("成形工具 · "+Dies+" 个启用的工具特征。请逐处核实压脚、百叶等的数量、位置、方向、高度及模具图号，另查阵列与镜像。");
                if(Gussets>0)r.Warn("钣金加强筋 · 请确认起止位置、截面、压筋方向及成形高度。");
                if(Miter>0)r.Warn("斜接法兰 · 请核查翻边起止、角部缺口、斜接间隙和开缝端点。");
                if(Lofts>0)r.Warn("放样折弯 · 请按两端截面核实宽高、口径、轴线偏移、过渡高度、开缝和接合要求。不能按矩形包络下料。");
                if(Returns>=3)r.Warn("多级翻边 · 请沿各折弯轴检查翻边位置、端部退让、相邻台阶与缺口。");
                if(HasForm)r.Say("附加成形特征独立复核。孔槽计数不包含压型、卷边或放样。");
            }else{
                if(Dense)r.Warn("复杂机加工件 · 请按设计基准检查尺寸链、各加工面的公差、局部放大和剖视。原模型的 PMI 和几何公差未自动移植。");
                if(Dense)r.Warn("孔径和孔组 · 当前数值取自实体。请按原设计核对公称值、配合及上下偏差，等径孔也可能采用不同基准或位置公差。");
                if(Fillets>0)r.Warn("独立圆角或倒角 · 核对加工边范围、大小和标注，切边不可见可能使过渡轮廓不明显。");
                if(Steps>=4)r.Warn("多处拉伸或切除 · 请逐一检查台阶、内腔、薄壁及加工深度，必要时补充剖视。");
            }
        }
        internal string Paper(double span){
            if(Dense)return span>.6||Faces>=180?"A1":"A2";
            if(Sheet&&(Miter>0||HasForm||Returns>=3||Faces>=60))return span>1.0?"A2":"A3";
            if(Sheet&&span>1.0)return "A2";
            return "";
        }
        internal static void Sketches(ModelDoc2 drawing,Report report){
            // swDisplaySketches is per-document. Change it only on the newly
            // generated drawing, not the model and not system preferences.
            if(drawing==null||drawing.GetType()!=3)return;
            try{
                int key=(int)swUserPreferenceToggle_e.swDisplaySketches;
                if(!drawing.GetUserPreferenceToggle(key))return;
                drawing.SetUserPreferenceToggle(key,false);
                if(drawing.GetUserPreferenceToggle(key))
                    report.Warn("工程图仍显示草图，请检查是否混入建模辅助线。");
            }catch(COMException){report.Warn("无法核实工程图草图显示状态，请检查建模辅助线。");}
        }
        internal static int Precision(double mm,bool stock){
            if(!(mm>0)||double.IsInfinity(mm))return 0;
            int n=Maker.StockPrecision(mm);
            if(n<=2)return 0;
            if(stock||n<=4)return n;
            // Preserve a terminating, converted imperial dimension where SW has
            // supplied it exactly. Do not imply six-place accuracy on constructed lengths.
            if(Math.Abs(mm-Math.Round(mm,5))<=1e-9)return 5;
            return 0;
        }
        internal static void ExactDisplay(ModelDoc2 drawing,Report report){
            foreach(var view in Sw.Views(drawing))foreach(var d in Audit.Dims(view)){
                try{
                    if(d.Type2==3||d.IsHoleCallout()||d.GetOverride()||!d.ShowDimensionValue||((Annotation)d.GetAnnotation()).Visible==3)continue;
                    var dim=d.GetDimension2(0);if(dim==null)continue;
                    int n=Precision(Math.Abs(dim.SystemValue)*1000,EnvelopeReview.GaugeLabel(d.GetText(1)));
                    if(n>0&&d.GetPrimaryPrecision2()<n)d.SetPrecision3(n,-1,-1,-1);
                }catch(COMException){report.Flag("请检查线性尺寸的显示精度。",view.Name,"");}
            }
        }
        internal static string GaugeText(double value){
            return value.ToString("0.######",CultureInfo.InvariantCulture);
        }
    }
}