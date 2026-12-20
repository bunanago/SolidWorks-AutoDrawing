using System;
using SwDesk;
class OneClickChecks {
    static int checks;
    static void Check(bool ok){checks++;if(!ok)throw new Exception("OneClick "+checks);}
    static void Main(){
        string through="<hw-thrutapdrldia> <hw-thru><NUM_INST> x  <hw-threaddesc> - 6H <hw-thru>";
        Check(HoleDetail.ShortThread(true,"M6",through));
        Check(!HoleDetail.ShortThread(false,"M6",through));
        Check(!HoleDetail.ShortThread(true,"M6","<hw-thruholedia><hw-thru>"));
        Check(!HoleDetail.ShortThread(true,"M6",through+" <hw-cbdia>"));
        Check(!HoleDetail.ShortThread(true,"G1/2",through));
        Check(!HoleDetail.ShortThread(true,"M6",through+" <hw-threaddepth>"));
        Check(!HoleDetail.ShortThread(true,"M6",through+" LH"));
        Check(HoleDetail.LiveCaption(2)=="<NUM_INST>×<hw-threaddesc>");
        Check(HoleDetail.LiveCaption(1)=="<hw-threaddesc>");
        Check(PartFeatures.Precision(56.80173008,false)==0);
        Check(PartFeatures.Precision(.7366,true)==4);
        Check(PartFeatures.Precision(41.275,false)==3);
        Check(Coverage.Count("2×M6")==2);
        for(int i=0;i<32;i++){
            double y=i*.003;
            string a=HoleDetail.Span(new P(0,y),new P(0,y+.06));
            Check(a==HoleDetail.Span(new P(.04,y+.06),new P(.04,y)));
            Check(a!=HoleDetail.Span(new P(0,y+.005),new P(0,y+.065)));
            Check(a!=HoleDetail.Span(new P(y,0),new P(y+.06,0)));
            Check(null==HoleDetail.Span(new P(0,y),new P(.002,y+.06)));
        }
        Console.WriteLine("One-click: "+checks+" passed.");
    }
}