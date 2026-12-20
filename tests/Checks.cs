using System;
using System.Linq;
using System.IO;
using System.Text.RegularExpressions;
using System.Collections.Generic;
using SwDesk;
class Checks {
    static int total;
    static void Assert(bool ok,string action){total++;if(!ok)throw new Exception(action);}
    static void Reject(Action f,string test){try{f();}catch(Exception){total++;return;}throw new Exception("Must reject "+test);}
    static Seg Line(P a,P b){return new Seg{Line=true,A=a,B=b,ComponentName=""};}
    static Seg Arc(P o,P d,double r){return new Seg{Front=true,Circle=true,Sweep=Math.PI,A=o+d*r,B=o-d*r,C=o,R=r,ComponentName=""};}
    static void Slot(double w,double len,double deg,int count){
        double pitch=len-w;
        P a=new P(.13456,.192),u=new P(Math.Cos(deg*Math.PI/180),Math.Sin(deg*Math.PI/180)),n=new P(-u.Y,u.X);
        var b=a+u*(pitch/1000);
        var start=Arc(a,n,w/2000);var end=Arc(b,n,w/2000);
        var edges=new List<Seg>{start,end,Line(start.A,end.A),Line(end.B,start.B)};
        var slots=Details.Slots(edges);
        Assert(slots.Count==1,"Recognize slot "+deg);
        var s=slots[0];
        Assert(Math.Abs(s.Length*1000-len)<1e-7,"Overall length");
        Assert(Math.Abs(s.First.R*2000-w)<1e-7,"Width from radius");
        Assert(s.Center.D2((a+b)*.5)<1e-8,"Locate the slot centre, independent of direction");
        Assert(Math.Abs(s.First.C.D2(s.Last.C)*1000-pitch)<1e-7,"Centre distance");
        Assert(Math.Abs(SlotNotes.Straight(w,len)-pitch)<1e-8,"Straight wall length");
        Assert(SlotNotes.Caption(w,len,count)==(count==1?"":count+"-")+Sw.F(w)+"×"+Sw.F(len),"Native note order and separator");
        edges.RemoveAt(3);Assert(Details.Slots(edges).Count==0,"Open contours are not slots");
    }
    static void Main(){
        P[] close={new P(.056,.012),new P(.036,.018),new P(.0126,.05016),new P(.03566,.05065)};
        Assert(Leaders.Sides(close,false,true,false).SequenceEqual(new[]{true,true,false,true}),"Near ordinates route on opposite sides");
        Assert(Leaders.Sides(close,false,true,true).All(useHigh=>useHigh),"Do not split a pitch dimension");
        Assert(Leaders.Sides(close.Take(2).ToArray(),false,true,false).All(useHigh=>useHigh),"Two points retain native chain");
        var vertical=new Leaders.Stroke(new P(.1,.02),new P(.1,.08));
        Assert(Leaders.Separation(new P(.09,.068),new P(.13,.03),vertical)==0,"Crossed leader text");
        Assert(Math.Abs(Leaders.Separation(new P(.09,.085),new P(.11,.085),vertical)-.005)<1e-8,"Near but clear stroke");
        Assert(Math.Abs(Leaders.Separation(new P(.105,.03),new P(.105,.09),vertical)-.005)<1e-8,"Parallel stroke");
        foreach(bool horizontal in new[]{true,false}){
            Assert(Leaders.SlotSide(horizontal,true)==horizontal,"Mixed slots opposite circular pitches");
            Assert(Leaders.SlotSide(horizontal,false)!=horizontal,"Standalone slot dimension side");
            var span=Leaders.Span(horizontal,.01,.05,.12);
            Assert(span.A.At(horizontal)==.01&&span.B.At(horizontal)==.05&&span.A.At(!horizontal)==.12&&span.B.At(!horizontal)==.12,"Reserve complete paper pitch");
        }
        // Native paper data captured from the first mixed U cover. These witness
        // lines crossed the printed values, even though their numerical links were correct.
        var eighty=PaperClearance.Printed(" 80 ",new[]{.126950,.157665,-.0125},0,.0035);
        var oneTen=PaperClearance.Printed(" 110 ",new[]{.177015,.208330,-.0125},Math.PI/2,.0035);
        Assert(PaperClearance.Crosses(eighty,new P(.130015,.212165),new P(.130015,.147665)),"Witness cuts 80");
        Assert(PaperClearance.Crosses(oneTen,new P(.130015,.212165),new P(.187015,.212165)),"Witness cuts rotated 110");
        Assert(!PaperClearance.Crosses(eighty,new P(.130015,.212165),new P(.130015,.261)),"Opposite routing clears 80");
        Assert(!PaperClearance.Crosses(oneTen,new P(.130015,.212165),new P(.091,.212165)),"Opposite routing clears 110");
        Assert(!PaperClearance.Crosses(eighty,new P(.11,.157665),new P(.15,.157665)),"Baseline is not a strike");
        Assert(!PaperClearance.Crosses(eighty,new P(.127,.16),new P(.127,.15)),"Blank padding");
        Assert(PaperClearance.Printed(" ",new double[2],0,.0035)==null&&PaperClearance.Printed("1",new[]{.1},0,.0035)==null,"Unsupported print data");
        P ca,cb;
        Assert(PaperClearance.Endpoints(new[]{0.0,0,0,0,.13,.21,-.0125,.13,.14,.02},out ca,out cb)&&ca.X==.13&&cb.Y==.14&&ca.Z==0,"Displayed line coordinates");
        Assert(!PaperClearance.Endpoints(new double[9],out ca,out cb)&&!PaperClearance.Endpoints(new double[10],out ca,out cb),"Skipped line data");
        for(int k=0;k<36;k++){
            double angle=Math.PI*k/18;P u=new P(Math.Cos(angle),Math.Sin(angle)),n=new P(-u.Y,u.X),basePt=new P(.2,.18);
            var run=PaperClearance.Printed(" 65 ",new[]{.2,.18},angle,.0035);
            var mid=basePt+u*.00305;
            Assert(PaperClearance.Crosses(run,mid+n*.006,mid-n*.006),"Inclined stroke "+k);
            Assert(!PaperClearance.Crosses(run,mid+n*.006,mid+n*.0033),"Clearance "+k);
        }
        var outsideArrows=Leaders.WithArrows(Leaders.Span(false,.11,.1275,.099));
        Assert(Leaders.Separation(new P(.097,.1065),new P(.118,.1065),outsideArrows)==0,"Outside arrow crosses slot quantity");
        Assert(Math.Abs(outsideArrows.A.Y-.1025)<1e-8&&Math.Abs(outsideArrows.B.Y-.135)<1e-8,"Reserve both arrow tails");
        var reverseArrows=Leaders.WithArrows(Leaders.Span(true,.1275,.11,.099));
        Assert(Math.Abs(reverseArrows.B.X-.1025)<1e-8&&Math.Abs(reverseArrows.A.X-.135)<1e-8,"Reversed short span");
        Assert(Leaders.WithArrows(Leaders.Span(false,.11,.15,.099)).A.Y==.11,"Leave full-size dimensions alone");
        var witness=new Witness{Value=.05,Type=2,Visible=true};
        var reopened=new Witness{Value=.05,Type=2,Visible=true};
        Assert(witness.Same(reopened),"Unchanged dimension");
        reopened.Visible=false;
        Assert(!witness.Same(reopened),"Hidden after reopen");
        reopened.Visible=true;reopened.Reference=true;
        Assert(!witness.Same(reopened),"Reference changed after reopen");
        Assert(SwConnection.SingleTarget(new int[0])==0&&SwConnection.SingleTarget(new[]{20})==20,"Single SW process");
        Reject(()=>SwConnection.SingleTarget(new[]{20,22}),"No arbitrary SW instance");
        Assert(Compatibility.Year("28.0.0")==2020 && Compatibility.Year("28.5.1")==2020,"SW 2020 family");
        Assert(Compatibility.Year("30.5.0")==2022,"SW 2022 family");
        Reject(()=>Compatibility.Year("27.5.0"),"Pre-2020 SW");
        Reject(()=>Compatibility.Year(""),"Empty revision");
        Assert(ViewScale.Match("轴测图  1:2",.5)&&ViewScale.Match("轴测图 2.5：1",2.5),"View scale ratio");
        Assert(!ViewScale.Match("轴测图  1:5",.5)&&!ViewScale.Match("SW-View Scale",.2),"Incorrect view scale");
        const ulong MB=1024UL*1024UL;
        Assert(Capacity.Low(400*MB,8192*MB)&&Capacity.Low(1800*MB,250*MB),"Low available commit pauses batch");
        Assert(!Capacity.Low(2100*MB,350*MB)&&!Capacity.Low(1200*MB,1024*MB),"Ordinary capacity");
        var props=new PartInfo{Length=180,Width=100,Height=2,Kg=.27175,Area=.03715618,Thickness=2};
        Assert(Fields.Difference(props,"$PRP:\"工作台_重量kg\"","0,272")==null,"Local mass display");
        Assert(Fields.Difference(props,"$PRP:\"工作台_长mm\"","179")!=null,"Stale length");
        Assert(Fields.Difference(props,"$PRP:\"工作台_板厚mm\"","")!=null,"Missing template value");
        Assert(Fields.Difference(props,"$PRPSHEET:\"质量\"","0.278")==null,"Do not change company fields");
        Assert(Fields.Computed(props,"表面积m2")=="0.037156","Sheet area precision");
        Assert(Fields.Computed(new PartInfo{Kg=.00003},"重量kg")=="0.00003","Do not render zero for a light part");
        Assert(Fields.Difference(new PartInfo(),"$PRP:\"工作台_重量kg\"","1.5")!=null,"Missing material after model change");
        string locked=System.Environment.GetEnvironmentVariable("SWDESK_OFFLINE");
        try {
            System.Environment.SetEnvironmentVariable("SWDESK_OFFLINE","1");
            Assert(RuleAssistant.OfflineOnly&&!RuleAssistant.Configured,"Offline flag overrides API keys");
            Reject(()=>RuleAssistant.Translate("图幅 A2"),"Offline policy blocks requests");
        } finally {System.Environment.SetEnvironmentVariable("SWDESK_OFFLINE",locked);}
        Assert(Page.AutoFront(.04,.04,.36,.35,.21)==4,"Square tube length along landscape width");
        Assert(Page.AutoFront(.18,.1,.002,.35,.21)==1,"Preserve broad face for slot plates");
        Assert(Page.AutoFront(.18,.002,.10,.35,.21)==5,"Preserve broad top face");
        var baseCounts=new[]{4,5,1,0,0,0,0,0,1};
        Assert(!Record.Compare("v1|4|5|1|0|0|0|0|0|1",baseCounts).Any(),"Baseline persists");
        Assert(Record.Compare("v1|4|6|2|0|0|1|2|0|1",baseCounts).Count==4,"Missing dimension, slot, BOM and callouts");
        foreach(double angle in new[]{0,15,30,45,60,90,120,135,149,180,235,270,330,359.99}){
            Slot(6.5,10.2,angle,1);Slot(10,75,angle,1);Slot(10,40,angle,2);
        }
        Assert(SlotNotes.Same("6.50 × 10.20","6.5×10.2"),"GB precision");
        Assert(!SlotNotes.Same("6.50 × 10.20","6.5×10.3"),"Size typo");
        Assert(!SlotNotes.Same("6.5 × 3.7","6.5×10.2"),"Not the arc centre pitch");
        Assert(!SlotNotes.Same("10 × 75","2-10×75"),"Multiplicity");
        Assert(!Maker.Match(.0575,.090),"Forbidden end location");
        Assert(!Maker.Match(.075,.065),"False centre pitch");
        Assert(Details.Uniform(new[]{.01,.03,.05,.07}),"Pitch");
        Assert(!Details.Uniform(new[]{.01,.01,.01}),"No zero pitch");
        foreach(bool horizontal in new[]{true,false}){
            P[] row=new[]{.08019,.11019,.14019}.Select(x=>horizontal?new P(x,.04238):new P(.04238,x)).ToArray();
            Assert(Details.PitchRow(row,horizontal)&&Maker.Match(row[2].At(horizontal)-row[0].At(horizontal),.060),"Actual first-to-last span");
            Assert(!Details.PitchRow(row.Take(2).ToArray(),horizontal),"No reference for two centres");
            row[1].Z=.002;
            Assert(!Details.PitchRow(row,horizontal),"Do not span different faces");
            row[1].Z=0;row[1].Y+=.001;
            Assert(!Details.PitchRow(row,horizontal),"Reject staggered or uneven pitch");
        }
        Assert(!Details.Uniform(new[]{.01,.03,.07}),"No inferred missing holes");
        var box=new Box(0,0,.18,.1);
        P[] outline={new P(0,.1),new P(.06,.1),new P(.06,.082),new P(.09,.082),new P(.09,.1),new P(.18,.1)};
        var edges=outline.Zip(outline.Skip(1),Line).ToList();var recess=Contours.Find(edges,box);
        Assert(recess.Count==1,"One notch");
        Assert(Maker.Match(recess[0].End-recess[0].Start,.030)&&Maker.Match(recess[0].Outside-recess[0].Deep,.018)&&Maker.Match(recess[0].Start,.060),"30 deep18 from60");
        edges[3].B.Z=.01;
        Assert(Contours.Find(edges,box).Count==0,"Disjoint projections do not create notches");
        P[] aperture={new P(.003,.003),new P(.037,.003),new P(.037,.037),new P(.003,.037),new P(.003,.003)};
        var sides=aperture.Zip(aperture.Skip(1),Line).ToList();
        var cut=Openings.Identify(sides,new Box(0,0,.040,.040));
        Assert(cut!=null&&Maker.Match(cut.Area.W,.034)&&Maker.Match(cut.Area.B,.003),"Tube opening and wall offset");
        sides[2].B.X+=.0003;
        Assert(Openings.Identify(sides,new Box(0,0,.040,.040))==null,"Disconnected opening");
        var z=new P(0,0,1);
        Assert(Bore.Exit(z,z*(-1),z*(-.02),.004,.004,2*Math.PI),"Straight through bore");
        Assert(!Bore.Exit(z,z,z*(-.02),.004,.004,2*Math.PI),"A shoulder faces the same way");
        Assert(!Bore.Exit(z,z*(-1),z*(-.02),.004,.002,2*Math.PI),"Stepped bore");
        Assert(!Bore.Exit(z,z*(-1),z*(-.02)+new P(.0001,0),.004,.004,2*Math.PI),"Misaligned back circle");
        Assert(!Bore.Exit(z,z*(-1),z*(-.02),.004,.004,Math.PI),"Partial exit arc");
        Assert(!Bore.Exit(z,z*(-1),z*.02,.004,.004,2*Math.PI),"Outward boss");
        Assert(Bore.Special("HoleWzd")&&Bore.Special("CosmeticThread")&&!Bore.Special("Cut"),"Special holes keep review prompts");
        Func<P,Coverage.Piece[]> window=offset=>aperture.Zip(aperture.Skip(1),(start,finish)=>new Coverage.Piece{A=start+offset,B=finish+offset}).ToArray();
        var front=new RectangularReview{Edges=window(new P()),Normal=z};
        var back=new RectangularReview{Edges=window(z*(-.36)),Normal=z*(-1)};
        Assert(RectangularReview.Rectangle(front.Edges.Reverse().ToArray()),"Rectangular inner loop");
        Assert(front.Opposite(back,0)&&front.Opposite(back,.36),"Exact opposite window in tube or sheet");
        Assert(!front.Opposite(back,.06),"Rectangular opening cannot use any edge of equal length");
        back.Edges[1].B.X+=.0001;
        Assert(!RectangularReview.Rectangle(back.Edges)&&!front.Opposite(back,0),"Broken exit window");
        var settings=new Settings{OutputFolder=@"E:\private",Template=@"E:\private\customer.drwdot"};
        string raw=RuleBook.Serialize(settings,false);
        Assert(!raw.Contains("private"),"Portable rules carry no local paths");
        string persisted=RuleBook.Serialize(settings,true);
        var clone=RuleBook.Parse(persisted,new Settings(),false);
        Assert(clone.OutputFolder==""&&clone.Template=="","Imported preferences cannot set output or template");
        Assert(RuleBook.Parse(persisted,new Settings(),true).OutputFolder==settings.OutputFolder,"Local settings round trip");
        var result=RuleBook.Interpret("图幅 A2，尺寸线间距 9.5，孔表门槛 25，图号字段 企业图号，主视方向 上视，隐藏轴测图，外观面无压痕",settings);
        Assert(result.DefaultSheet=="A2"&&result.DimGap==9.5&&result.HoleTableThreshold==25&&result.NumberField=="企业图号"&&result.MainDirection=="上视"&&!result.ShowIso&&result.ManualChecks=="外观面无压痕","Rule parsing");
        Assert(settings.DefaultSheet=="自动"&&settings.ManualChecks=="","Proposal requires approval");
        Reject(()=>RuleBook.Parse("{\"ForceDimension\":true}",settings,false),"Undeclared setting");
        Reject(()=>RuleBook.Interpret("孔表门槛 2",settings),"Small group forced to table");
        Reject(()=>RuleBook.Interpret("尺寸线间距 101",settings),"Gap");
        var assistant=typeof(RuleAssistant);
        var binding=System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Static;
        var payload=assistant.GetMethod("Payload",binding,null,new[]{typeof(string)},null);
        if((bool)assistant.GetField("OfflineBuild").GetRawConstantValue()){
            Assert(payload==null&&assistant.GetMethod("Transport",binding)==null,"No HTTP in locked build");
            Assert(assistant.Assembly.GetType("SwDesk.CodexBridge")==null,"No CLI in locked build");
        }else{
            var make=(Func<string,string>)Delegate.CreateDelegate(typeof(Func<string,string>),payload);
            Reject(()=>make(@"E:\work\part.sldprt"),"Block file paths in network prompt");
            Assert(!make("采用A3").Contains("private"),"Text only, no workspace");
        }
        Assert(RuleBook.PaperName(.420,.297)=="A3"&&RuleBook.PaperName(.594,.420)=="A2","GB sizes");
        Assert(Examples.Consensus(new List<string>{"A3","A3","A2"})=="A3","Dominant paper");
        Assert(Examples.Consensus(new List<string>{"A3","A2"})==null,"Mixed paper");
        Assert(Examples.Median(new List<double>{6,8,8,14})==8,"Robust spacing");
        Assert(Sw.SafeName(@"plate<>:?*|/\")=="plate________","Sanitize names");
        Console.WriteLine("OK  "+total+" tests");
    }
}
