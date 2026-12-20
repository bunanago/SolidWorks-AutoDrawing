using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;
using View = SolidWorks.Interop.sldworks.View;
using ChainNode = System.Tuple<long,long>;

namespace SwDesk
{
    // Read-only. Discover the openings on the folded solid independently of
    // the dimension generator. All model and drawing coordinates are in metres.
    internal static class Coverage
    {
        const double Eps = .0000005, AngleEps = .00001;
        static bool Close(double a, double b) { return Math.Abs(a-b) < Eps; }
        static bool Same(P a, P b) { return (a-b).Norm < Eps; }
        static string Mm(double x) { return Sw.F(x*1000); }
        static long Key(double x) { return (long)Math.Round(x*1e7); }
        static string Id(P p) { return Key(p.X)+","+Key(p.Y)+","+Key(p.Z); }
        static string Pair(string a, string b)
        {
            return String.CompareOrdinal(a,b)<0 ? a+"/"+b : b+"/"+a;
        }
        static readonly Regex Quantity = new Regex(@"^\s*(\d+)\s*[-×xX*]");
        static readonly Regex Label = new Regex(@"^\s*(?:(\d+)\s*-\s*)?""([^""]+@[^""]+)""\s*[×xX]\s*""([^""]+@[^""]+)""\s*$");

        internal sealed class Piece
        {
            internal Edge Edge;
            internal P A,B,C,Middle;
            internal double Radius, Sweep;
            internal bool Arc { get { return Radius > 0; } }
            internal string Identity
            {
                get { return Arc ? "a"+Id(C)+"/"+Key(Radius) : "l"+Pair(Id(A),Id(B)); }
            }
            internal Rim Ring;
            internal bool Joins(P a,P b)
            {
                return (Same(A,a)&&Same(B,b)) || (Same(A,b)&&Same(B,a));
            }
        }

        internal sealed class Rim
        {
            internal P First,Last,Normal;
            internal double Radius;
            internal bool Slot { get { return !Same(First,Last); } }
            internal double Width { get { return Radius*2; } }
            internal double Length { get { return Width+(Last-First).Norm; } }
            internal Piece[] Edges;
            internal Opening Owner;
            internal string Feature="",Wizard="";
            internal string At(P delta)
            {
                return Key(Radius)+"|"+Pair(Id(First+delta),Id(Last+delta));
            }
            // A machined block may have several parallel steps. Measure the spacing
            // along the local face normal and still require a shared wall in Through().
            internal bool OppositeAtAnyDepth(Rim other){
                return other!=null&&Opposite(other,(First-other.First).Dot(Normal));
            }
            internal bool Opposite(Rim other,double gauge)
            {
                if (other==null || !(gauge>Eps) || (Normal+other.Normal).Norm>AngleEps ||
                    Slot!=other.Slot || !Close(Radius,other.Radius)) return false;
                P a=First-Normal*gauge, b=Last-Normal*gauge;
                return (Same(a,other.First)&&Same(b,other.Last)) || (Same(a,other.Last)&&Same(b,other.First));
            }
        }

        internal sealed class Opening
        {
            internal Rim Front,Back;
            internal bool Seen,Marked,Sized,Oriented,X,Y;
            internal string ViewName="";
            internal P FirstX;
            readonly List<P> directions=new List<P>();
            // Compare in model space. X and Y in the diagnostic are relative
            // to the first true-shape view, even if a later view is rotated.
            internal void Locate(P axis)
            {
                if((X&&Y)||!(axis.Norm>.99))return;
                P u=axis.Unit;
                if(Math.Abs(Front.Normal.Dot(u))>AngleEps)return;
                if(directions.Any(e=>Math.Abs(e.Dot(u))<AngleEps)){X=Y=true;return;}
                if(directions.Any(e=>Math.Abs(e.Dot(u))>1-1e-10))return;
                directions.Add(u);
                if(X||Y)return;
                double alignment=Math.Abs(FirstX.Dot(u));
                if(alignment>1-1e-10)X=true;
                else if(alignment<AngleEps)Y=true;
            }
            internal bool ObliqueOnly {get{return directions.Count>0&&!X&&!Y;}}
            internal string Size
            {
                get { return Front.Slot ? "腰孔 "+Mm(Front.Width)+"×"+Mm(Front.Length) : "圆通孔 Ø"+Mm(Front.Width); }
            }
            internal string Location
            {
                get
                {
                    P c=(Front.First+Front.Last+Back.First+Back.Last)*.25;
                    return "模型中心 ("+Mm(c.X)+", "+Mm(c.Y)+", "+Mm(c.Z)+") mm";
                }
            }
        }

        // Only closed inner loops on planar faces reach this classifier.
        // A full circle may have more than one edge at a surface seam.
        internal static Rim Shape(P normal,Piece[] edges)
        {
            if (edges==null || edges.Length==0 || edges.Any(e=>e==null) || normal.Norm<.99) return null;
            Piece[] arcs=edges.Where(e=>e.Arc).ToArray();
            if (arcs.Length==0 || arcs.Any(e=>!Close(e.Radius,arcs[0].Radius))) return null;
            Piece a=arcs[0];
            var result=new Rim { First=a.C,Last=a.C,Radius=a.Radius,Normal=normal.Unit,Edges=edges };
            if (arcs.Length==edges.Length)
            {
                if (arcs.Any(s=>!Same(a.C,s.C)) || Math.Abs(arcs.Sum(s=>s.Sweep)-2*Math.PI)>AngleEps) return null;
            }
            else
            {
                if (arcs.Length!=2 || edges.Length!=4 || arcs.Any(e=>Math.Abs(e.Sweep-Math.PI)>AngleEps)) return null;
                Piece b=arcs[1];
                if (Same(a.C,b.C)) return null;
                P u=(b.C-a.C).Unit;
                if (Math.Abs(u.Dot(normal))>AngleEps || !Close((a.A-a.B).Norm,2*a.Radius) ||
                    !Close((b.A-b.B).Norm,2*b.Radius) || Math.Abs(u.Dot(a.A-a.C))>Eps ||
                    Math.Abs(u.Dot(b.A-b.C))>Eps || !Same(a.Middle,a.C-u*a.Radius) ||
                    !Same(b.Middle,b.C+u*b.Radius)) return null;
                var walls=edges.Where(e=>!e.Arc).ToArray();
                if (!walls.Any(l=>l.Joins(a.A,b.A)||l.Joins(a.A,b.B)) ||
                    !walls.Any(l=>l.Joins(a.B,b.A)||l.Joins(a.B,b.B)) ||
                    walls.Any(l=>!Close((l.B-l.A).Norm,(a.C-b.C).Norm))) return null;
                result.Last=b.C;
            }
            foreach (Piece edge in edges) edge.Ring=result;
            return result;
        }

        internal static Piece ReadPiece(Edge edge,P normal)
        {
            Curve c=edge.GetCurve() as Curve;
            if(c==null) return null;
            bool arc=c.IsCircle();
            if(!arc && !c.IsLine())return null;
            var span=edge.GetCurveParams3();
            if(span==null)return null;
            var e=new Piece { Edge=edge, A=new P(Sw.Nums(span.StartPoint)), B=new P(Sw.Nums(span.EndPoint)) };
            if(!arc)return e;
            double[] cp=Sw.Nums(c.CircleParams);
            if(cp.Length<7 || !(cp[6]>Eps) || Math.Abs(new P(cp[3],cp[4],cp[5]).Unit.Dot(normal))<1-1e-10) return null;
            e.C=new P(cp); e.Radius=cp[6]; e.Sweep=Math.Abs(span.UMaxValue-span.UMinValue);
            return e;
        }

        static void CheckArcTips(Piece[] edges)
        {
            // Ask the trimmed edge itself. A periodic curve and an oppositely
            // oriented coedge need not use the same angular parameter interval.
            if(edges.Length!=4)return;
            Piece[] arcs=edges.Where(e=>e!=null&&e.Arc&&Math.Abs(e.Sweep-Math.PI)<AngleEps).ToArray();
            if(arcs.Length!=2||Same(arcs[0].C,arcs[1].C))return;
            for(int i=0;i<2;i++)
            {
                Piece a=arcs[i];
                P q=a.C+(a.C-arcs[1-i].C).Unit*a.Radius;
                double[] xyz=Sw.Nums(a.Edge.GetClosestPointOn(q.X,q.Y,q.Z));
                if(xyz.Length>=3)a.Middle=new P(xyz);
            }
        }

        // Matching the two face loops alone would also admit coaxial blind
        // counterbores. Require each cylindrical wall to reach the other skin.
        static bool Through(Rim front,Rim back)
        {
            foreach(Piece a in front.Edges.Where(e=>e.Arc))
            {
                bool reaches=false;
                foreach(Face2 f in Sw.Items(a.Edge.GetTwoAdjacentFaces2()).OfType<Face2>())
                {
                    Surface s=f.GetSurface() as Surface;
                    if(s==null || !s.IsCylinder())continue;
                    var solidEdges=Sw.Items(f.GetEdges()).OfType<Edge>().ToArray();
                    var ends=back.Edges.Where(e=>e.Arc && Same(e.C,a.C-front.Normal*(a.C-back.First).Dot(front.Normal))).ToArray();
                    if(ends.Length==0) continue;
                    reaches=ends.Any(e=>solidEdges.Contains(e.Edge));
                    if(!reaches)
                    {
                        // The drawing and model can expose different COM wrappers.
                        foreach(Edge other in solidEdges)
                        {
                            Curve curve=other.GetCurve() as Curve;
                            if(curve==null || !curve.IsCircle())continue;
                            double[] cp=Sw.Nums(curve.CircleParams);
                            if(cp.Length>=7 && Close(cp[6],a.Radius) && ends.Any(e=>Same(e.C,new P(cp))))
                            { reaches=true; break; }
                        }
                    }
                    if(!reaches)continue;
                    Feature feature=f.GetFeature() as Feature;
                    front.Feature=back.Feature=feature==null?"":feature.GetTypeName2()??"";
                    if(front.Feature=="HoleWzd")front.Wizard=back.Wizard=feature.Name??"";
                    break;
                }
                if(!reaches)return false;
            }
            return true;
        }

        static List<Opening> Inventory(Body2 body,double t,Report r,ModelDoc2 drawing)
        {
            var rectangles=new List<RectangularReview>();
            var rings=new List<Rim>();
            int failed=0,unclassified=0;bool hasFlats=false;
            foreach(Face2 f in Sw.Items(body.GetFaces()).OfType<Face2>())
            {
                try
                {
                    if(f.GetLoopCount()<2)continue;
                    Surface face=f.GetSurface() as Surface;
                    if(face==null || !face.IsPlane())continue;
                    P normal=new P(Sw.Nums(f.Normal)).Unit;
                    foreach(Loop2 loop in Sw.Items(f.GetLoops()).OfType<Loop2>())
                    {
                        if(loop.IsOuter())continue;
                        int n=loop.GetEdgeCount();
                        if(t>Eps&&n==6&&HexOpenings.Handles(loop,normal))continue;
                        if(t>Eps&&n==8&&FourFlats.Handles(loop,normal)){hasFlats=true;continue;}
                        if(n<1 || n>4){unclassified++;continue;}
                        var edges=Sw.Items(loop.GetEdges()).OfType<Edge>().Select(e=>ReadPiece(e,normal)).ToArray();
                        if(edges.Length!=n){failed++;continue;}
                        CheckArcTips(edges);
                        Rim ring=Shape(normal,edges);
                        if(ring!=null)rings.Add(ring);
                        else if(RectangularReview.Rectangle(edges))rectangles.Add(new RectangularReview{Edges=edges,Normal=normal});
                        else unclassified++;
                    }
                }
                catch(COMException){failed++;}
            }
            RectangularReview.Check(rectangles,t,body,drawing,r);
            var byPosition=rings.ToLookup(x=>x.At(new P()));
            var holes=new List<Opening>();
            foreach(Rim rim in rings)
            {
                if(rim.Owner!=null)continue;
                IEnumerable<Rim> candidates;
                if(t>Eps){
                    var matched=byPosition[rim.At(rim.Normal*(-t))].Where(o=>o.Owner==null&&rim.Opposite(o,t)).ToList();
                    // Rounding at a hash-cell boundary must not discard a real pair.
                    candidates=matched.Count==0?rings.Where(o=>o.Owner==null&&rim.Opposite(o,t)):matched;
                }else{
                    candidates=rings.Where(o=>o.Owner==null&&rim.OppositeAtAnyDepth(o));
                }
                try
                {
                    var connected=candidates.Where(o=>Through(rim,o)).Take(2).ToArray();
                    if(connected.Length!=1)continue;
                    Rim other=connected[0];
                    var hole=new Opening { Front=rim,Back=other,Oriented=!rim.Slot };
                    rim.Owner=other.Owner=hole; holes.Add(hole);
                }
                catch(COMException){failed++;}
            }
            if(hasFlats)FourFlats.Check(body,t,drawing,r);
            if(unclassified>0)r.Warn("孔槽复核 · "+unclassified+" 个异形内环未归类，需确认轮廓、位置及切深。");
            foreach(var rim in rings.Where(o=>o.Owner==null)){
                P center=(rim.First+rim.Last)*.5;
                string name=rim.Slot?"腰形口 "+Mm(rim.Width)+"×"+Mm(rim.Length):"圆形边界 Ø"+Mm(rim.Width);
                r.Warn("孔槽复核 · "+name+"，模型坐标 ("+Mm(center.X)+", "+Mm(center.Y)+", "+Mm(center.Z)+") mm，未证实两端贯穿。请核对盲孔深度、沉头、台阶或凸台。");
            }
            foreach(var h in holes.Where(o=>Bore.Special(o.Front.Feature)))
                r.Warn("孔槽复核 · "+h.Size+"，"+h.Location+"，请按原特征复核螺纹、孔向导和孔口要求。");
            if(failed!=0)r.Warn("孔槽复核 · 有 "+failed+" 处实体边界未能读取，请复核孔槽数量。");
#if DEV
            r.Say("内环候选 "+rings.Count+"，贯穿确认 "+holes.Count+"，板厚 "+Mm(t));
#endif
            return holes;
        }

        // A rebuild can replace COM wrappers. Retain the exact model coordinates
        // in the fallback key, including depth, to distinguish stacked flanges.
        sealed class Edges
        {
            readonly Dictionary<Edge,Piece> known = new Dictionary<Edge,Piece>();
            readonly Dictionary<string,Piece> signatures = new Dictionary<string,Piece>();
            readonly Dictionary<string,List<Piece>> split = new Dictionary<string,List<Piece>>();
            readonly bool slots;
            internal Edges(List<Opening> openings)
            {
                slots=openings.Any(h=>h.Front.Slot);
                foreach(var h in openings)
                foreach(var rim in new[]{h.Front,h.Back})
                foreach(var e in rim.Edges)
                {
                    known[e.Edge]=e;
                    Piece prior;
                    string key=e.Identity;
                    if(!signatures.TryGetValue(key,out prior))signatures.Add(key,e);
                    else
                    {
                        List<Piece> list;
                        if(!split.TryGetValue(key,out list))split[key]=list=new List<Piece>{prior};
                        list.Add(e);
                    }
                }
            }
            static bool Includes(Edge edge,P point)
            {
                double[] q=Sw.Nums(edge.GetClosestPointOn(point.X,point.Y,point.Z));
                return q.Length>=3&&Same(new P(q),point);
            }
            static Piece SplitArc(Edge edge,List<Piece> split)
            {
                var span=edge.GetCurveParams3();
                if(span==null)return null;
                var a=new P(Sw.Nums(span.StartPoint)); var b=new P(Sw.Nums(span.EndPoint));
                Piece[] possible=split.Where(p=>p.Joins(a,b)).ToArray();
                if(possible.Length==1)return possible[0];
                if(possible.Length!=2)return null;
                // Two halves of a seam-split circle share both endpoints.
                // Probe an interior point of one arc to distinguish them.
                Piece first=possible[0];
                P v=(a+b)*.5-first.C;
                if(v.Norm<Eps)
                {
                    P normal=first.Ring.Normal;
                    P r=a-first.C;
                    v=new P(normal.Y*r.Z-normal.Z*r.Y,normal.Z*r.X-normal.X*r.Z,normal.X*r.Y-normal.Y*r.X);
                }
                if(v.Norm<Eps)return null;
                P probe=first.C+v.Unit*first.Radius;
                bool seen=Includes(edge,probe);
                var matched=possible.Where(p=>Includes(p.Edge,probe)==seen).ToArray();
                return matched.Length==1?matched[0]:null;
            }
            internal Piece Find(Edge edge)
            {
                Piece result;
                if(known.TryGetValue(edge,out result))return result;
                Curve c=edge.GetCurve() as Curve;
                if(c!=null && c.IsCircle())
                {
                    var p=Sw.Nums(c.CircleParams);
                    if(p.Length>=7)
                    {
                        string key="a"+Id(new P(p))+"/"+Key(p[6]);
                        List<Piece> parts;
                        if(split.TryGetValue(key,out parts))result=SplitArc(edge,parts);
                        else signatures.TryGetValue(key,out result);
                    }
                }
                else if(slots && c!=null && c.IsLine())
                {
                    var data=edge.GetCurveParams3();
                    if(data!=null)signatures.TryGetValue("l"+Pair(Id(new P(Sw.Nums(data.StartPoint))),
                        Id(new P(Sw.Nums(data.EndPoint)))),out result);
                }
                known[edge]=result;
                return result;
            }
            internal Piece[] Of(Annotation a)
            {
                return Sw.Items(a.GetAttachedEntities3()).OfType<Edge>().Select(Find).Where(x=>x!=null).Distinct().ToArray();
            }
        }

        internal static int Count(string text)
        {
            Match m=Quantity.Match(text??"");
            int n;
            return m.Success ? (int.TryParse(m.Groups[1].Value,out n) ? n : 0) : 1;
        }

        // Bit 1 is the line through the arc centres, bit 2 the perpendicular
        // line joining the side-wall midpoints. Neither alone is a cross.
        internal static int CentralAxis(P first,P last,double width,P a,P b)
        {
            P axis=last-first, line=b-a;
            if(axis.Norm<Eps||line.Norm<Eps||!(width>Eps)||!Same((first+last)*.5,(a+b)*.5))return 0;
            double dot=Math.Abs(axis.Unit.Dot(line.Unit));
            if(Close(axis.Norm,line.Norm)&&dot>1-1e-10)return 1;
            if(Close(width,line.Norm)&&dot<AngleEps)return 2;
            return 0;
        }

        // A pitch callout is not an absolute location. Propagate stations only
        // if a connected station is tied to a datum. Extra pitched positions
        // must actually exist on the measured row, not just in other rows.
        internal sealed class Chain
        {
            // An equal coordinate on a different skin is independent unless
            // a dimension explicitly connects the two actual centres.
            readonly HashSet<ChainNode> bases=new HashSet<ChainNode>();
            readonly Dictionary<ChainNode,HashSet<ChainNode>> links=new Dictionary<ChainNode,HashSet<ChainNode>>();
            internal static ChainNode Node(double a,long plane){return Tuple.Create(Key(a),plane);}
            internal void Anchor(double a,long plane=0){bases.Add(Node(a,plane));}
            void Link(ChainNode a,ChainNode b)
            {
                HashSet<ChainNode> set;
                if(!links.TryGetValue(a,out set))links[a]=set=new HashSet<ChainNode>();
                set.Add(b);
            }
            internal bool Step(double a,double b,int count,IEnumerable<double> row,long firstPlane=0,long nextPlane=0)
            {
                if(count<1||Close(a,b))return false;
                if(count>1)
                {
                    if(firstPlane!=nextPlane)return false;
                    var all=row.Select(Key).Distinct().ToArray();
                    if(count>=all.Length)return false;
                    for(int j=2;j<=count;j++)if(!all.Contains(Key(a+(b-a)*j)))return false;
                }
                ChainNode first=Node(a,firstPlane);
                for(int i=1;i<=count;i++)
                {
                    ChainNode next=Node(a+(b-a)*i,nextPlane);
                    Link(first,next); Link(next,first);
                }
                return true;
            }
            internal HashSet<ChainNode> Located()
            {
                var result=new HashSet<ChainNode>(bases);
                var q=new Queue<ChainNode>(bases);
                while(q.Count!=0)
                {
                    HashSet<ChainNode> next;
                    if(links.TryGetValue(q.Dequeue(),out next))
                        foreach(ChainNode v in next)if(result.Add(v))q.Enqueue(v);
                }
                return result;
            }
        }

        sealed class Projection
        {
            internal Opening Part;
            internal P A,B;
            internal string Group;
            internal long Plane;
            internal bool Width,Length;
            internal int Axes;
            internal bool Slot { get { return Part.Front.Slot; } }
            internal P Mid { get { return (A+B)*.5; } }
            internal bool Has(P p)
            {
                return Mid.D2(p)<Eps;
            }
        }

        sealed class DimensionLink
        {
            internal bool Width;
            internal Projection Target;
        }

        sealed class DrawingView
        {
            readonly View view;
            readonly string name;
            readonly double[] matrix;
            readonly double scale;
            readonly P xAxis,yAxis;
            readonly Edges index;
            readonly Report report;
            readonly Dictionary<Opening,Projection> items=new Dictionary<Opening,Projection>();
            readonly Dictionary<string,DimensionLink> links=new Dictionary<string,DimensionLink>();
            readonly Dictionary<SketchPoint,Projection> midpoints=new Dictionary<SketchPoint,Projection>();
            double[] toSketch,origin;
            readonly Chain[] chain={new Chain(),new Chain(),new Chain(),new Chain()};
            int errors;
            internal DrawingView(View v,Edges edges,Report r)
            {
                view=v; name=v.Name; index=edges; report=r; scale=v.ScaleDecimal;
                matrix=Sw.Nums(v.ModelToViewTransform.ArrayData);
                if(matrix.Length>=13){
                    xAxis=new P(matrix[0],matrix[3],matrix[6]).Unit;
                    yAxis=new P(matrix[1],matrix[4],matrix[7]).Unit;
                }
            }
            P Map(P p){return p.Map(matrix);}
            double[] Origin {get{return origin??(origin=Sw.Nums(view.Position));}}
            internal bool Prepare(List<Opening> all)
            {
                if(matrix.Length<13 || !(scale>0))return false;
                P n=new P(matrix[2],matrix[5],matrix[8]).Unit;
                var perpendicular=all.Where(h=>Math.Abs(h.Front.Normal.Dot(n))>1-1e-10).ToArray();
                if(perpendicular.Length==0)return false;
                var visible=new HashSet<Piece>();
                var component=view.RootDrawingComponent.Component;
                foreach(Edge edge in Sw.Items(view.GetVisibleEntities2(component,1)).OfType<Edge>())
                {
                    Piece e=index.Find(edge);
                    if(e!=null)visible.Add(e);
                }
                foreach(Opening h in perpendicular)
                {
                    Rim edge=new[]{h.Front,h.Back}.FirstOrDefault(r=>r.Edges.All(visible.Contains));
                    if(edge==null)continue;
                    h.Seen=true;
                    if(h.ViewName==""){h.ViewName=name;h.FirstX=xAxis;}
                    P a=Map(edge.First),b=Map(edge.Last);
                    P u=(b-a).Unit;
                    if(Math.Abs(u.X)>AngleEps?u.X<0:u.Y<0){P temp=a;a=b;b=temp;u=u*(-1);}
                    var item=new Projection{Part=h,A=a,B=b,Plane=Key(edge.First.Dot(n))};
                    item.Group=edge.Slot ? "s|"+Key(edge.Width)+"|"+Key(edge.Length)+"|"+Id(u) :
                        "h|"+Key(edge.Width)+"|"+Key(a.Z)+"|"+edge.Feature+"|"+edge.Wizard;
                    if(edge.Slot&&(Math.Abs(u.X)<AngleEps||Math.Abs(u.Y)<AngleEps))h.Oriented=true;
                    items.Add(h,item);
                }
                return items.Count!=0;
            }

            void MarkAt(P p,bool model)
            {
                // Circle-only legacy fallback. A slot requires its actual
                // centre symbol or two independently bound centre lines.
                var matches=items.Values.Where(s=>!s.Slot&&(model ?
                    Same(s.Part.Front.First,p)||Same(s.Part.Back.First,p) : s.Has(p))).ToArray();
                if(model&&matches.Length==0)
                {
                    P projected=Map(p);
                    matches=items.Values.Where(s=>!s.Slot&&s.Has(projected)).ToArray();
                }
                if(matches.Length==1)matches[0].Part.Marked=true;
            }

            Projection NativeSlot(double[] raw,Opening[] owners)
            {
                Projection found=null;
                foreach(var p in items.Values)
                {
                    if(!p.Slot||(owners.Length!=0&&!owners.Contains(p.Part)))continue;
                    if(!SlotCenter.NativeCenter(p.A,p.B,raw,matrix,Origin,scale))continue;
                    if(found!=null)return null;
                    found=p;
                }
                return found;
            }

            IEnumerable<CenterMark> Marks()
            {
                var visited=new HashSet<CenterMark>();
                for(CenterMark m=view.GetFirstCenterMark();m!=null&&visited.Add(m);m=m.GetNext())
                    yield return m;
                if(items.Keys.All(t=>t.Marked))yield break;
                foreach(CenterMark m in Sw.Items(view.GetCenterMarks()).OfType<CenterMark>())
                    if(visited.Add(m))yield return m;
                if(items.Keys.All(t=>t.Marked))yield break;
                // Depending on the drawing version symbols may only be
                // represented as annotations, not as legacy feature marks.
                foreach(Annotation a in Sw.Items(view.GetAnnotations()).OfType<Annotation>())
                {
                    if(a.GetType()!=(int)swAnnotationType_e.swCenterMarkSym)continue;
                    CenterMark m=a.GetSpecificAnnotation() as CenterMark;
                    if(m!=null&&visited.Add(m))yield return m;
                }
            }

            void Centers()
            {
                bool slots=items.Values.Any(s=>s.Slot);
                foreach(CenterMark m in Marks())
                {
                    try
                    {
                        Annotation a=m.GetAnnotation();
                        if(a==null || a.Visible==3 || a.IsDangling())continue;
                        int count=m.GroupCount;
                        bool group=m.IsGrouped;
                        if(!group&&slots&&count<1)count=1;
                        var attached=slots||!group||count==1?index.Of(a):new Piece[0];
                        var owners=attached.Select(e=>e.Ring.Owner).Distinct().ToArray();
                        if(!group||count==1)
                        {
                            if(group&&(m.IsDeleted(0)||m.IsDetached(0)))continue;
                            foreach(var edge in attached)
                                if(!edge.Ring.Slot&&items.ContainsKey(edge.Ring.Owner))edge.Ring.Owner.Marked=true;
                            var p=Sw.Nums(a.GetPosition());
                            if(p.Length>=2)MarkAt(new P(p),false);
                        }
                        for(int i=0;i<count;i++)
                        {
                            if(group&&(m.IsDeleted(i)||m.IsDetached(i)))continue;
                            double[] p=Sw.Nums(m.GetPosition(i));
                            if(p.Length<2)continue;
                            if(slots)
                            {
                                Projection slot=NativeSlot(p,owners);
                                if(slot!=null){slot.Part.Marked=true;continue;}
                            }
                            // In GB drawings a grouped mark may report view-local XY
                            // measured from View.Position, even with just one member.
                            if(Origin.Length>=2){
                                var xy=new P(Origin)+new P(p)*scale;
                                var at=items.Values.Where(x=>!x.Slot&&x.Has(xy)).ToArray();
                                if(at.Length==1){at[0].Part.Marked=true;continue;}
                            }
                            if(p.Length>=3)MarkAt(new P(p),true);
                        }
                    }
                    catch(COMException){errors++;}
                }
                if(items.Values.All(s=>s.Part.Marked))return;
                foreach(Centerline c in Sw.Items(view.GetCenterLines()).OfType<Centerline>())
                {
                    Annotation a=c.GetAnnotation();
                    if(a==null||a.Visible==3||a.IsDangling())continue;
                    foreach(var edge in index.Of(a))if(!edge.Ring.Slot&&items.ContainsKey(edge.Ring.Owner))edge.Ring.Owner.Marked=true;
                }
            }

            Piece EndOn(SketchPoint point,bool longitudinal)
            {
                int need=longitudinal?(int)swConstraintType_e.swConstraintType_CONCENTRIC:
                    (int)swConstraintType_e.swConstraintType_ATMIDDLE;
                Piece candidate=null;
                foreach(SketchRelation relation in Sw.Items(point.GetRelations()).OfType<SketchRelation>())
                {
                    if(relation.Suppressed)continue;
                    int type=relation.GetRelationType();
                    if(type==(int)swConstraintType_e.swConstraintType_FIXED)return null;
                    if(type!=need)continue;
                    foreach(Edge witness in Sw.Items(relation.GetDefinitionEntities2()).OfType<Edge>())
                    {
                        Piece edge=index.Find(witness);
                        if(edge==null||edge.Arc!=longitudinal||!edge.Ring.Slot||!items.ContainsKey(edge.Ring.Owner))return null;
                        if(candidate!=null&&candidate!=edge)return null;
                        candidate=edge;
                    }
                }
                return candidate;
            }

            P Local(P p)
            {
                var local=p.Map(toSketch);
                return new P(local.X,local.Y);
            }

            void SlotCrosses()
            {
                Projection[] slots=items.Values.Where(t=>t.Slot&&!t.Part.Marked).ToArray();
                if(slots.Length==0)return;
                var sketch=view.GetSketch() as Sketch;
                if(sketch==null)return;
                if(toSketch==null)toSketch=Sw.Nums(sketch.ModelToSketchTransform.ArrayData);
                foreach(SketchSegment segment in Sw.Items(sketch.GetSketchSegments()).OfType<SketchSegment>())
                {
                    SketchLine line=segment as SketchLine;
                    if(line==null || (!segment.ConstructionGeometry&&segment.Style!=(int)swLineStyles_e.swLineCENTER))continue;
                    var start=line.GetStartPoint2() as SketchPoint;
                    var end=line.GetEndPoint2() as SketchPoint;
                    if(start==null||end==null)continue;
                    P a=new P(start.X,start.Y),b=new P(end.X,end.Y);
                    foreach(Projection slot in slots)
                    {
                        if(slot.Part.Marked)continue;
                        P first=Local(slot.A),last=Local(slot.B);
                        double s=(first-last).Norm/(slot.Part.Front.First-slot.Part.Front.Last).Norm;
                        int axis=CentralAxis(first,last,s*slot.Part.Front.Width,a,b);
                        if(axis==0||(slot.Axes&axis)!=0)continue;
                        Piece x=EndOn(start,axis==1),y=EndOn(end,axis==1);
                        if(x==null||y==null||x==y||x.Ring.Owner!=slot.Part||y.Ring.Owner!=slot.Part)continue;
                        if(axis==1&&Same(x.C,y.C))continue;
                        if(axis==2&&Same((x.A+x.B)*.5,(y.A+y.B)*.5))continue;
                        slot.Axes|=axis;
                        if(slot.Axes==3)slot.Part.Marked=true;
                    }
                }
            }

            void Cover(Projection part,int n,bool angle)
            {
                var group=n==1?new[]{part}:items.Values.Where(p=>p.Group==part.Group).ToArray();
                if(n!=group.Length)
                {
                    report.Flag(name+" · "+part.Part.Size+" 数量标成 "+n+"，视图中同规格为 "+group.Length+"，请复核分组。",name,"");
                    return;
                }
                foreach(var p in group)if(angle)p.Part.Oriented=true;else p.Part.Sized=true;
            }

            Projection LinkedMidpoint(SketchPoint point)
            {
                Projection result;
                if(midpoints.TryGetValue(point,out result))return result;
                midpoints[point]=null;
                foreach(SketchRelation relation in Sw.Items(point.GetRelations()).OfType<SketchRelation>())
                {
                    if(relation.Suppressed)continue;
                    int type=relation.GetRelationType();
                    if(type==(int)swConstraintType_e.swConstraintType_FIXED)return null;
                    if(type!=(int)swConstraintType_e.swConstraintType_ATMIDDLE)continue;
                    // COM can expose several wrappers for the same segment.
                    // Do not concatenate definition and display references.
                    var defs=Sw.Items(relation.GetDefinitionEntities2());
                    if(!defs.OfType<SketchLine>().Any()&&defs.OfType<SketchPoint>().Count()<2)
                        defs=Sw.Items(relation.GetEntities());
                    var ends=new List<SketchPoint>();
                    foreach(SketchLine line in defs.OfType<SketchLine>())
                    {
                        var first=line.GetStartPoint2() as SketchPoint;
                        var last=line.GetEndPoint2() as SketchPoint;
                        if(first==null||last==null)continue;
                        ends.Add(first); ends.Add(last);
                    }
                    // Some releases return [midpoint, line end 1, line end 2]
                    // instead of the defining segment.
                    if(ends.Count==0)ends.AddRange(defs.OfType<SketchPoint>().Where(q=>
                        !Close(q.X,point.X)||!Close(q.Y,point.Y)));
                    if(ends.Count!=2)continue;
                    Piece a=EndOn(ends[0],true), b=EndOn(ends[1],true);
                    if(a==null||b==null||a.Ring.Owner!=b.Ring.Owner||Same(a.C,b.C))continue;
                    Projection p=items[a.Ring.Owner];
                    if(toSketch==null)toSketch=Sw.Nums(((Sketch)view.GetSketch()).ModelToSketchTransform.ArrayData);
                    P expected=p.Mid.Map(toSketch);
                    if(expected.D2(new P(point.X,point.Y))>Eps)continue;
                    if(result!=null&&result!=p)return null;
                    result=p;
                }
                return midpoints[point]=result;
            }

            Projection Symbol(CenterMark mark)
            {
                var a=mark.GetAnnotation();
                if(a==null||a.IsDangling()||a.Visible==3)return null;
                var candidates=index.Of(a).Select(e=>e.Ring.Owner).Distinct().ToArray();
                bool group=mark.IsGrouped;
                if(!group||mark.GroupCount==1)
                {
                    if(group&&(mark.IsDeleted(0)||mark.IsDetached(0)))return null;
                    var point=Sw.Nums(mark.GetPosition(0));
                    Projection slot=NativeSlot(point,candidates);
                    if(slot!=null)return slot;
                    if(point.Length>=3)
                    {
                        var found=items.Values.Where(p=>!p.Slot&&p.Has(Map(new P(point)))).ToArray();
                        if(found.Length==1&&(candidates.Length==0||candidates.Contains(found[0].Part)))return found[0];
                    }
                }
                if(candidates.Any(h=>h.Front.Slot))return null;
                if(candidates.Length==1&&items.ContainsKey(candidates[0]))return items[candidates[0]];
                var position=Sw.Nums(a.GetPosition());
                if(position.Length<2)return null;
                var matched=items.Values.Where(p=>!p.Slot&&p.Has(new P(position))).ToArray();
                return matched.Length==1?matched[0]:null;
            }

            static bool Witnesses(Annotation a,out bool horizontal,out double from,out double to)
            {
                horizontal=false; from=to=0;
                var data=a.GetDisplayData() as DisplayData;
                if(data==null||data.GetArrowHeadCount()!=2)return false;
                double[] first=Sw.Nums(data.GetArrowHeadAtIndex2(0)),second=Sw.Nums(data.GetArrowHeadAtIndex2(1));
                if(first.Length<2||second.Length<2)return false;
                P delta=new P(second)-new P(first);
                horizontal=Math.Abs(delta.Y)<Eps;
                from=first[horizontal?0:1];to=second[horizontal?0:1];
                return Math.Abs(to-from)>Eps&&(horizontal||Math.Abs(delta.X)<Eps);
            }

            static bool Stations(List<Projection> targets,bool x,double from,double to,double span)
            {
                return Close(Math.Abs(to-from),span)&&targets.All(p=>AtCenter(p.A,p.B,x,from,to));
            }

            bool ReferenceStations(DisplayDimension dim,List<Projection> targets,double span,
                out bool x,out double from,out double to)
            {
                x=false;from=to=0;
                var refs=Sw.Items(dim.GetDimension2(0).ReferencePoints).OfType<MathPoint>().Take(2)
                    .Select(p=>new P(Sw.Nums(p.ArrayData))).ToArray();
                if(refs.Length!=2)return false;
                // View-sketch D dimensions provide sheet coordinates, ordinary
                // RD dimensions model coordinates. A diagonal witness pair
                // that cannot unambiguously prove X or Y is left uncredited.
                foreach(bool model in new[]{false,true})
                {
                    P a=model?Map(refs[0]):refs[0], b=model?Map(refs[1]):refs[1];
                    bool horiz=Stations(targets,true,a.X,b.X,span);
                    bool vert=Stations(targets,false,a.Y,b.Y,span);
                    if(horiz==vert)continue;
                    x=horiz; from=a.At(x); to=b.At(x);
                    return true;
                }
                return false;
            }

            void Locate(DisplayDimension dim,Annotation note,object[] attachments,Piece[] hits,double value,int n)
            {
                // End arcs are legal witnesses for overall length, never for
                // location, even when one coordinate happens to match.
                if(hits.Any(e=>e.Ring.Slot))return;
                var targets=hits.Where(e=>e.Arc).Select(e=>items[e.Ring.Owner]).ToList();
                foreach(object entity in attachments)
                {
                    var point=entity as SketchPoint;
                    if(point!=null)
                    {
                        Projection p=LinkedMidpoint(point);
#if DEV
                        if(p==null&&items.Values.Any(t=>t.Slot))report.Say(dim.GetNameForSelection()+" · 草图点未证实为腰孔关联中点");
#endif
                        if(p==null)return;
                        targets.Add(p);
                    }
                    var mark=entity as CenterMark;
                    if(mark==null&&entity is Annotation)mark=((Annotation)entity).GetSpecificAnnotation() as CenterMark;
                    if(mark!=null)
                    {
                        Projection p=Symbol(mark);
                        if(p==null)return;
                        targets.Add(p);
                    }
                }
                if(targets.Count==0||targets.Count>2||attachments.Length<2)return;
                bool x; double from,to;
                if(!Witnesses(note,out x,out from,out to)||!Stations(targets,x,from,to,value*scale))
                    if(!ReferenceStations(dim,targets,value*scale,out x,out from,out to))return;
                bool slot=targets[0].Slot;
#if DEV
                if(slot)report.Say(dim.GetNameForSelection()+" · 腰孔中点 "+(x?"X ":"Y ")+Mm(targets[0].Mid.At(x))+
                    "，尺寸界线 "+Mm(from)+"、"+Mm(to));
#endif
                Chain part=chain[(slot?2:0)+(x?0:1)];
                P a=targets[0].Mid;
                if(targets.Count==1)
                {
                    // The centre edge itself cannot serve as a second datum.
                    if(attachments.Any(e=>e is Vertex||(e is Edge&&index.Find((Edge)e)==null)))
                        part.Anchor(a.At(x),targets[0].Plane);
                    return;
                }
                if(targets[0]==targets[1]||targets[1].Slot!=slot)return;
                P b=targets[1].Mid;
                if(!Close(Math.Abs(a.At(x)-b.At(x)),value*scale))return;
                if(n>1&&!Close(a.At(!x),b.At(!x)))return;
                long first=targets[0].Plane,last=targets[1].Plane;
                var row=items.Values.Where(t=>t.Slot==slot&&t.Plane==first&&Close(t.Mid.At(!x),a.At(!x))).Select(t=>t.Mid.At(x));
                if(!part.Step(a.At(x),b.At(x),n,row,first,last) && !part.Step(b.At(x),a.At(x),n,row,last,first))
                    report.Flag(name+" · 孔槽的"+(x?"水平":"竖直")+"等距标注未找到完整实有序列。",name,dim.GetNameForSelection());
            }

            void Read(DisplayDimension d)
            {
                var a=d.GetAnnotation() as Annotation;
                if(a==null||a.IsDangling()||d.GetOverride()||!d.ShowDimensionValue&&!HoleDetail.Linked(d))return;
                object[] attachments=Sw.Items(a.GetAttachedEntities3());
                Piece[] hits=attachments.OfType<Edge>().Select(index.Find).Where(e=>e!=null&&items.ContainsKey(e.Ring.Owner)).Distinct().ToArray();
                if(hits.Length==0&&!attachments.Any(e=>e is SketchPoint||e is CenterMark||e is Annotation))return;
                int type=d.Type2;
                double value=Math.Abs(d.GetDimension2(0).SystemValue);
                bool hidden=a.Visible==3;
                int count=Count(d.GetText(1));
                if(!hidden&&(type==2||type==11||type==12)&&!hits.Any(h=>h.Ring.Slot))
                { Locate(d,a,attachments,hits,value,count);return; }
                if(hits.Length==0)return;
                var target=items[hits[0].Ring.Owner];
                Rim r=target.Part.Front;
                if(!hidden&&!r.Slot&&r.Wizard.Length>0&&HoleDetail.Linked(d)){
                    string top=d.GetText(3)??"",line=d.GetText(1)??"";
                    int qty=Count(top.Length>0?top:line);
                    if(!line.Contains("<hw-")&&!top.Contains("<hw-"))Cover(target,qty,false);
                    return;
                }
                if(!r.Slot&&type==6&&!hidden&&Close(value,r.Width))
                { Cover(target,count,false); return; }
                if(r.Slot&&hits.All(h=>h.Ring.Owner==target.Part))
                {
                    if(type==3&&!hidden&&hits.Any(h=>!h.Arc))
                    {
                        double angle=Math.Acos(Math.Min(1,Math.Abs((target.B-target.A).Unit.X)));
                        if(Math.Abs(angle-value)<AngleEps)Cover(target,count,true);
                        return;
                    }
                    bool linear=type==2||type==11||type==12;
                    bool width=Close(value,r.Width)&&((linear&&hits.Count(e=>!e.Arc)==2)||(type==6&&hits.Any(e=>e.Arc)));
                    bool length=linear&&Close(value,r.Length)&&hits.Count(e=>e.Arc)==2;
                    if(width||length)
                    {
                        if(hidden)links[d.GetNameForSelection()]=new DimensionLink{Target=target,Width=width};
                        else
                        {
                            if(width)target.Width=true;else target.Length=true;
                            if(target.Width&&target.Length)Cover(target,count,false);
                        }
                        return;
                    }
                }
            }

            void CheckNote(Note note)
            {
                Match m=Label.Match(note.PropertyLinkedText??"");
                if(!m.Success)return;
                DimensionLink width,length;
                if(!links.TryGetValue(m.Groups[2].Value,out width)||!links.TryGetValue(m.Groups[3].Value,out length))return;
                if(!width.Width||length.Width||width.Target!=length.Target)return;
                Projection target=width.Target;
                int n=1;
                if(m.Groups[1].Success&&!int.TryParse(m.Groups[1].Value,out n))return;
                var a=note.GetAnnotation() as Annotation;
                if(a==null||a.IsDangling()||a.Visible==3||!index.Of(a).Any(e=>e.Ring.Owner==target.Part))return;
                var front=target.Part.Front;
                if(SlotNotes.Same(note.GetText(),SlotNotes.Caption(front.Width*1000,front.Length*1000,n)))Cover(target,n,false);
            }

            internal void Verify(Note[] notes)
            {
                bool table=Sw.Items(view.GetDatumOrigins()).OfType<DatumOrigin>().Any(o=>o.Table!=null&&o.Table.GetTableAnnotationCount()>0);
                if(table)
                {
                    // HoleTables.Audit owns the row count, datum, tags, centres,
                    // location and diameter validation for this specific view.
                    foreach(var s in items.Values.Where(s=>!s.Slot))
                        s.Part.Marked=s.Part.X=s.Part.Y=s.Part.Sized=true;
                }
                if(table&&!items.Values.Any(s=>s.Slot))return;
                try{Centers();}catch(COMException){errors++;}
                try{SlotCrosses();}catch(COMException){errors++;}
                foreach(DisplayDimension dim in Audit.Dims(view))
                    try{Read(dim);}catch(COMException){errors++;}
                if(links.Count>0)foreach(Note note in notes)
                    try{CheckNote(note);}catch(COMException){errors++;}
                var located=chain.Select(c=>c.Located()).ToArray();
                foreach(var p in items.Values)
                {
                    int k=p.Slot?2:0;
                    if(located[k].Contains(Chain.Node(p.Mid.X,p.Plane)))p.Part.Locate(xAxis);
                    if(located[k+1].Contains(Chain.Node(p.Mid.Y,p.Plane)))p.Part.Locate(yAxis);
                }
#if DEV
                if(items.Values.Any(s=>s.Slot&&!s.Part.Marked))
                    report.Say(name+" · 腰孔纵横中心线配对 "+String.Join(",",items.Values.Where(s=>s.Slot).Select(t=>t.Axes)));
                report.Say(name+" · 孔槽轮廓 "+items.Count+"，中心 "+items.Count(x=>x.Key.Marked)+"，规格 "+
                    items.Count(x=>x.Key.Sized)+"，定位 "+items.Count(x=>x.Key.X&&x.Key.Y)+"，接口异常 "+errors);
#endif
                if(errors>0&&items.Keys.Any(t=>!t.Marked||!t.Sized||!t.X||!t.Y))
                    report.Flag(name+" · 有 "+errors+" 处孔槽标注数据未能读取。",name,"");
            }
        }

        internal static bool AtCenter(P a,P b,bool horizontal,double from,double to)
        {
            double c=((a+b)*.5).At(horizontal);
            return Close(c,from)||Close(c,to);
        }

        internal static string Missing(Opening h)
        {
            if(!h.Seen)return "缺少能看清完整孔口的真形视图，请检查遮挡或补充视图";
            var result=new List<string>();
            if(!h.Marked)result.Add("中心标记");
            if(!h.Sized)result.Add(h.Front.Slot?"关联的宽×总长":"直径及数量");
            if(h.ObliqueOnly)result.Add("几何中心另一正交方向的定位");
            else {
                if(!h.X)result.Add("几何中心水平定位");
                if(!h.Y)result.Add("几何中心竖直定位");
            }
            if(!h.Oriented&&h.Front.Slot)result.Add("斜槽方向角");
            return result.Count==0?"":"未核实"+String.Join("、",result);
        }

        internal static void Check(ModelDoc2 source,ModelDoc2 drawing,Report r)
        {
            if(r!=null)r.VerifiedOpenings=-1;
            if(source==null||drawing==null||r==null||source.GetType()!=1||drawing.GetType()!=3)return;
            try
            {
                PartDoc part=(PartDoc)source;
                if(part.IsWeldment())return;
                var bodies=Sw.Items(part.GetBodies2(0,false)).OfType<Body2>().ToArray();
                if(bodies.Length!=1){r.Warn("孔槽复核需要单实体零件，请逐实体核查特征。");return;}
                bool sheetMetal=bodies[0].IsSheetMetal();
                if(sheetMetal&&source.GetBendState()==(int)swSMBendState_e.swSMBendStateFlattened)return;
                string path=source.GetPathName(),config=Sw.Config(source);
                if(!String.IsNullOrEmpty(r.Configuration)&&!Sw.Eq(config,r.Configuration))
                {r.Warn("孔槽复核 · 当前零件配置与图纸不同，未核对孔槽数量。");return;}
                double t=!sheetMetal||r.Info==null||!r.Info.Thickness.HasValue?0:r.Info.Thickness.Value*.001;
                if(sheetMetal&&(!(t>Eps)||Double.IsInfinity(t)))
                {r.Warn("孔槽复核 · 板厚未确认，不能核对上下贯穿的圆孔和腰孔。");return;}
#if DEV
                var elapsed=System.Diagnostics.Stopwatch.StartNew();
#endif
                if(sheetMetal){
                    EdgeNotches.Check(source,drawing,r);
                    HexOpenings.Check(source,drawing,r);
                }
                var all=Inventory(bodies[0],t,r,drawing);
#if DEV
                r.Say("孔槽实体内环遍历 "+elapsed.ElapsedMilliseconds+" ms");
#endif
                int slots=all.Count(h=>h.Front.Slot);
                if(r.Slots>0&&slots==0)
                    r.Warn("孔槽复核 · 视图识别到腰孔，未能在实体上核实前后两侧贯穿内环，请确认槽深和形状。");
                if(r.Holes>0&&all.Count==slots)
                    r.Warn("孔槽复核 · 视图识别到圆孔，未能核实完整等径贯穿孔，请确认是否存在盲孔或台阶孔。");
                r.Holes=all.Count-slots;
                r.Slots=slots;
                if(all.Count==0)
                {
                    r.VerifiedOpenings=0;
                    r.Say("孔槽复核 · 未识别到相对平面间的完整圆通孔或直腰孔。");
                    return;
                }
                var index=new Edges(all);
                View[] views=Sw.Views(drawing);
                var notes=r.Slots>0?views.Concat(new[]{(View)((DrawingDoc)drawing).GetFirstView()})
                    .SelectMany(v=>Sw.Items(v.GetNotes()).OfType<Note>()).ToArray():new Note[0];
                foreach(View v in views)
                {
                    if(v.IsFlatPatternView()||!Sw.Eq(config,Sw.ModelConfig(v))||!Sw.Eq(path,Sw.ModelPath(v)))continue;
                    try
                    {
                        var projected=new DrawingView(v,index,r);
#if DEV
                        long start=elapsed.ElapsedMilliseconds;
#endif
                        if(projected.Prepare(all))projected.Verify(notes);
#if DEV
                        r.Say(v.Name+" 孔槽视图核查 "+(elapsed.ElapsedMilliseconds-start)+" ms");
#endif
                    }
                    catch(COMException){r.Flag(v.Name+" · 无法核实该视图的孔槽轮廓或标注。",v.Name,"");}
                }
                foreach(var group in all.Where(h=>Missing(h)!="").GroupBy(h=>new {h.Size,h.ViewName,Issue=Missing(h)}))
                {
                    var h=group.First();
                    string locations=String.Join("，",group.Take(2).Select(g=>g.Location));
                    r.Flag((h.ViewName==""?"":h.ViewName+" · ")+h.Size+" 共 "+group.Count()+" 处"+group.Key.Issue+
                        "。"+locations+(group.Count()>2?" 等。":"。"),h.ViewName,"");
                }
                r.VerifiedOpenings=all.Count(h=>Missing(h)=="");
                r.Say("孔槽复核 · 实体圆通孔 "+r.Holes+"、直腰孔 "+r.Slots+"，真形可见 "+
                    all.Count(h=>h.Seen)+"/"+all.Count+"，标注核实 "+r.VerifiedOpenings+"/"+all.Count+"。");
            }
            catch(Exception ex){r.Warn("孔槽独立复核未完成，"+ex.Message);}
        }
    }
}
