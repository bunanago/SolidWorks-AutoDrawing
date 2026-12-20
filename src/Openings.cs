using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using SolidWorks.Interop.sldworks;

namespace SwDesk
{
    // Rectangular cut-outs and the end opening in a straight box section. A set of
    // four projected lines is accepted only when SW identifies the same inner loop.
    internal static class Openings
    {
        const double E=1e-7;
        internal sealed class Window
        {
            internal Box Area;
            internal Seg Left,Right,Top,Bottom;
        }
        internal static Window Identify(IList<Seg> lines,Box outside){
            if(lines.Count!=4||lines.Any(e=>!e.Line||Math.Abs(e.A.Z-lines[0].A.Z)>E||Math.Abs(e.A.Z-e.B.Z)>E))return null;
            var vertical=lines.Where(e=>e.Flat(true)).OrderBy(e=>e.Middle.X).ToArray();
            var horizontal=lines.Where(e=>e.Flat(false)).OrderBy(e=>e.Middle.Y).ToArray();
            if(vertical.Length!=2||horizontal.Length!=2)return null;
            var area=new Box(vertical[0].Middle.X,horizontal[0].Middle.Y,vertical[1].Middle.X,horizontal[1].Middle.Y);
            if(area.W<=E||area.H<=E||!area.Inside(outside.Grow(-E)))return null;
            foreach(var e in vertical)if(Math.Abs(Math.Min(e.A.Y,e.B.Y)-area.B)>E||Math.Abs(Math.Max(e.A.Y,e.B.Y)-area.T)>E)return null;
            foreach(var e in horizontal)if(Math.Abs(Math.Min(e.A.X,e.B.X)-area.L)>E||Math.Abs(Math.Max(e.A.X,e.B.X)-area.R)>E)return null;
            return new Window{Area=area,Left=vertical[0],Right=vertical[1],Bottom=horizontal[0],Top=horizontal[1]};
        }
        static List<Ref> One(Seg line){return new List<Ref>{line.Link};}
        static void ApplyOne(Maker m,Profile p,Window win){
            Box box=win.Area,part=p.Physical;
            // Keep the two small wall offsets at opposite corners. For narrow
            // section views SW can place the arrows outside with the text centred.
            bool sizeX=m.Between(p,One(win.Left),One(win.Right),true,box.L,box.R,true,0,"",true);
            bool sizeY=m.Between(p,One(win.Bottom),One(win.Top),false,box.B,box.T,false,0,"",true);
            bool x=m.Between(p,p.At(true,part.L,box.B),One(win.Left),true,part.L,box.L,false,0,"",false,box.W>.014);
            bool y=m.Between(p,p.At(false,part.B,box.R),One(win.Bottom),false,part.B,box.B,true);
            if(!sizeX||!sizeY||!x||!y)m.R.Flag(p.Name+" 矩形开口的宽、高或基准距离未能可靠标注。",p.Name,"");
            // RectangularReview independently verifies both closed loops, the four
            // connecting walls and the actual attached dimensions after rebuild.
            m.R.Say(p.Name+" · 矩形开口 "+Sw.F(box.W/p.S*1000)+" × "+Sw.F(box.H/p.S*1000)+
                " mm，左距 "+Sw.F((box.L-part.L)/p.S*1000)+"，下距 "+Sw.F((box.B-part.B)/p.S*1000)+" mm");
        }
        internal static void Apply(Maker m,Profile p){
            var candidates=p.Edges.Where(e=>e.Line&&Math.Abs(e.A.Z-e.B.Z)<E&&(e.Flat(true)||e.Flat(false))&&
                e.Middle.X>p.Physical.L+E&&e.Middle.X<p.Physical.R-E&&e.Middle.Y>p.Physical.B+E&&e.Middle.Y<p.Physical.T-E).ToArray();
            if(candidates.Length<4)return;
            var done=new HashSet<Edge>();
            foreach(var s in candidates.Where(e=>e.Flat(true))){
                if(done.Contains(s.Edge))continue;
                try{
                    foreach(var co in Sw.Items(s.Edge.GetCoEdges()).OfType<CoEdge>()){
                        var loop=co.GetLoop() as Loop2;
                        if(loop==null||loop.IsOuter()||loop.GetEdgeCount()!=4)continue;
                        var face=loop.GetFace() as Face2;
                        if(face==null)continue;
                        var normal=Sw.Nums(face.Normal);
                        if(normal.Length<3||Math.Abs(new P(normal).Dot(p.Normal))<.999999)continue;
                        var edges=Sw.Items(loop.GetEdges()).OfType<Edge>().ToArray();
                        if(edges.Length!=4||edges.Any(e=>done.Contains(e)))continue;
                        var shape=candidates.Where(e=>edges.Contains(e.Edge)).ToList();
                        if(shape.Count!=4)continue;
                        foreach(var e in edges)done.Add(e);
                        var win=Identify(shape,p.Physical);
                        if(win!=null)ApplyOne(m,p,win);
                    }
                }catch(COMException){m.R.Flag(p.Name+" 直边开口轮廓未能完整核对。",p.Name,"");}
            }
        }
    }
}
