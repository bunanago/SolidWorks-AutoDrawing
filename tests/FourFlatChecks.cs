using System;
using System.Linq;
using System.Collections.Generic;
using SwDesk;
using Piece=SwDesk.Coverage.Piece;
internal static class FourFlatChecks{
    static int count;
    static void Check(bool ok){count++;if(!ok)throw new Exception("FourFlatChecks "+count);}
    static Piece[] Sample(int deg,double z){
        double r=.012065,theta=Math.Asin(.00508/r);
        P center=new P(-.390525,.1,z);
        Func<double,P> ray=a=>center+new P(Math.Cos(a),Math.Sin(a))*r;
        var result=new List<Piece>();
        for(int i=0;i<4;i++){
            double angle=(deg+90*i)*Math.PI/180;
            result.Add(new Piece{A=ray(angle-theta),B=ray(angle+theta)});
            result.Add(new Piece{A=ray(angle+theta),B=ray(angle+Math.PI/2-theta),C=center,Radius=r,Sweep=Math.PI/2-2*theta});
        }
        return result.ToArray();
    }
    static void Main(){
        P n=new P(0,0,1);
        for(int deg=0;deg<180;deg+=5){
            var sample=Sample(deg,0);
            var top=FourFlats.Shape(sample,n);
            var back=FourFlats.Shape(Sample(deg,-.002).Reverse().ToArray(),n*(-1));
            Check(top!=null&&Math.Abs(top.W*1000-21.88678)<.00001);
            Check(FourFlats.Opposite(top,back,.002));
            Check(!FourFlats.Opposite(top,back,.003));
            Check(!FourFlats.Opposite(top,FourFlats.Shape(Sample(deg+1,-.002),n*(-1)),.002));
            Check(FourFlats.Shape(sample.Take(7).ToArray(),n)==null);
            sample[3].C+=new P(.0005,0);Check(FourFlats.Shape(sample,n)==null);
            sample=Sample(deg,0);sample[0].B+=new P(.0005,0);Check(FourFlats.Shape(sample,n)==null);
            sample=Sample(deg,0);sample[5].Sweep=Math.PI;Check(FourFlats.Shape(sample,n)==null);
        }
        var b=new Box(0,0,.220,.210);
        Check(!FourFlats.Spot(b,new[]{b}).HasValue);
        Check(FourFlats.Spot(b,new Box[0]).HasValue);
        Check(!FourFlats.Spot(new Box(0,0,.080,.090),new Box[0]).HasValue);
        Console.WriteLine("Four flats: "+count+" checks passed");
    }
}