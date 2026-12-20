using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;

namespace SwDesk
{
    // All geometric calculations use model metres and radians. Drawing coordinates
    // are introduced only when projecting or selecting actual entities in a view.
    public static partial class Bends
    {
        const double Eps = 0.0000005;
        const double DirEps = 0.000005;
        const double AngleEps = 0.000002;
        const double ValueEps = 0.000001;
        const int Angular = (int)swDimensionType_e.swAngularDimension;
        const int Horizontal = (int)swDimensionType_e.swHorLinearDimension;
        const int Vertical = (int)swDimensionType_e.swVertLinearDimension;
        const int Linear = (int)swDimensionType_e.swLinearDimension;
        static readonly object[] Empty = new object[0];

        static object[] Objects(object value) { return value as object[] ?? Empty; }
        static double Clamp(double n) { return Math.Max(-1, Math.Min(1, n)); }
        static string Fmt(double n) { return n.ToString("0.####", CultureInfo.InvariantCulture); }

        internal struct V
        {
            internal readonly double X, Y, Z;
            internal V(double x, double y, double z = 0) { X = x; Y = y; Z = z; }
            internal V(double[] a, int i = 0) : this(a[i], a[i + 1], a[i + 2]) { }
            public static V operator +(V u, V v) { return new V(u.X + v.X, u.Y + v.Y, u.Z + v.Z); }
            public static V operator -(V u, V v) { return new V(u.X - v.X, u.Y - v.Y, u.Z - v.Z); }
            public static V operator *(V v, double t) { return new V(v.X * t, v.Y * t, v.Z * t); }
            internal double Dot(V v) { return X * v.X + Y * v.Y + Z * v.Z; }
            internal double Length { get { return Math.Sqrt(Dot(this)); } }
            internal V Unit()
            {
                double d = Length;
                if (!(d > 1e-12) || Double.IsInfinity(d)) throw new InvalidOperationException("无效方向向量");
                return this * (1 / d);
            }
            internal V Without(V axis) { return this - axis * Dot(axis); }
            internal bool Near(V v) { return (this - v).Length < Eps; }
            internal bool Parallel(V axis) { return Without(axis).Length < DirEps; }
            internal V Plane { get { return new V(X, Y); } }
        }

        // Each contact is the straight generatrix shared with a tangent plane.
        // Axial intervals prevent concentric but disjoint patches being paired.
        internal sealed class Contact
        {
            internal Face2 Face;
            internal V Radial;
            internal double Low, High;
            internal bool Exterior;
        }

        internal sealed class Skin
        {
            internal Face2 Face;
            internal V Axis, Centre;
            internal double Radius, Arc;
            internal string Feature;
            internal readonly List<Contact> Sides = new List<Contact>();
        }

        internal sealed class Fold
        {
            internal Skin Inner, Outer;
            internal readonly V[] Ray = new V[2];
            internal V Sharp;
            internal double Angle;
            internal bool Square { get { return Math.Abs(Angle - Math.PI / 2) < AngleEps; } }
            internal int Number;
            internal string Label { get { return "折弯 " + Number + "（内夹角 " + Fmt(Angle * 180 / Math.PI) + "°）"; } }
        }

        static bool NativeBend(string type)
        {
            return type == "OneBend" || type == "SketchBend" || type == "SM3dBend" ||
                   type == "ToroidalBend" || type == "Hem" || type == "Jog";
        }

        static string FeatureType(Face2 face)
        {
            Feature feature = face.GetFeature() as Feature;
            return feature == null ? "" : feature.GetTypeName2();
        }

        static V Point(Vertex v) { return new V((double[])v.GetPoint()); }
        static V Normal(Face2 f) { return new V((double[])f.Normal).Unit(); }

        static Skin Cylinder(Face2 face)
        {
            Surface s = face.GetSurface() as Surface;
            if (s == null || !s.IsCylinder()) return null;
            double[] data = (double[])s.CylinderParams;
            if (data == null || data.Length < 7 || !(data[6] > 0)) return null;
            V axis = new V(data, 3).Unit();
            // Consistent sign, even when the two underlying parametric axes are reversed.
            double key = Math.Abs(axis.X) > .5 ? axis.X : Math.Abs(axis.Y) > .5 ? axis.Y : axis.Z;
            if (key < 0) axis = axis * -1;
            return new Skin { Face = face, Axis = axis, Centre = new V(data).Without(axis), Radius = data[6] };
        }

        static void ReadContacts(Skin s)
        {
            s.Feature = FeatureType(s.Face);
            foreach (Edge edge in Objects(s.Face.GetEdges()).OfType<Edge>())
            {
                Curve curve = edge.GetCurve() as Curve;
                if (curve == null) continue;
                if (curve.IsCircle())
                {
                    double[] circle = curve.CircleParams as double[];
                    if (circle != null && circle.Length >= 7 && Math.Abs(circle[6] - s.Radius) < Eps &&
                        new V(circle, 3).Unit().Parallel(s.Axis))
                    {
                        CurveParamData interval = edge.GetCurveParams3();
                        if (interval != null)
                            s.Arc = Math.Max(s.Arc, Math.Abs(curve.GetLength3(interval.UMinValue, interval.UMaxValue)) / s.Radius);
                    }
                    continue;
                }
                if (!curve.IsLine()) continue;
                Vertex va = edge.GetStartVertex() as Vertex, vb = edge.GetEndVertex() as Vertex;
                if (va == null || vb == null) continue;
                V a = Point(va), b = Point(vb);
                if ((b - a).Length < Eps || !(b - a).Unit().Parallel(s.Axis)) continue;
                V radial = ((a + b) * .5 - s.Centre).Without(s.Axis);
                if (Math.Abs(radial.Length - s.Radius) > Eps) continue;
                V n = radial.Unit();
                foreach (Face2 f in Objects(edge.GetTwoAdjacentFaces2()).OfType<Face2>())
                {
                    Surface plane = f.GetSurface() as Surface;
                    if (plane == null || !plane.IsPlane()) continue;
                    V normal = Normal(f);
                    if (!normal.Parallel(n)) continue;
                    double lo = Math.Min(a.Dot(s.Axis), b.Dot(s.Axis)), hi = Math.Max(a.Dot(s.Axis), b.Dot(s.Axis));
                    Contact prior = s.Sides.Find(c => (c.Radial - n).Length < DirEps);
                    if (prior == null)
                        s.Sides.Add(new Contact { Face = f, Radial = n, Exterior = normal.Dot(n) > 0, Low = lo, High = hi });
                    else if (prior.Face == f)
                    {
                        prior.Low = Math.Min(prior.Low, lo);
                        prior.High = Math.Max(prior.High, hi);
                    }
                    else if (hi - lo > prior.High - prior.Low)
                    {
                        prior.Face = f; prior.Low = lo; prior.High = hi;
                    }
                }
            }
        }

        static bool Coaxial(Skin a, Skin b, double t)
        {
            return a.Axis.Parallel(b.Axis) && (a.Centre - b.Centre).Without(a.Axis).Length < Eps &&
                   Math.Abs(Math.Abs(a.Radius - b.Radius) - t) <= Math.Max(Eps, t * 0.0001);
        }

        internal static bool Pair(Skin a, Skin b, double t)
        {
            if (a == null || b == null || !(t > 0) || a.Sides.Count != 2 || b.Sides.Count != 2 || !Coaxial(a, b, t)) return false;
            Skin outer = a.Radius > b.Radius ? a : b, inner = outer == a ? b : a;
            if (outer.Axis.Dot(inner.Axis) < 0) return false; // canonicalized in Cylinder
            foreach (Contact side in outer.Sides)
            {
                Contact mate = inner.Sides.Find(c => (side.Radial - c.Radial).Length < DirEps);
                if (!side.Exterior || mate == null || mate.Exterior ||
                    Math.Min(side.High, mate.High) - Math.Max(side.Low, mate.Low) < Eps) return false;
            }
            // A planar U-shaped cutout can have two concentric walls and tangent
            // faces. Its wall height equals the gauge and is not evidence of a bend.
            if (!NativeBend(outer.Feature) && !NativeBend(inner.Feature) &&
                outer.Sides.Concat(inner.Sides).All(c => Math.Abs(c.High - c.Low - t) < Eps)) return false;
            return true;
        }

        internal static Fold Resolve(Skin a, Skin b, double t)
        {
            if (!Pair(a, b, t)) return null;
            Skin outer = a.Radius > b.Radius ? a : b;
            V n = outer.Sides[0].Radial, m = outer.Sides[1].Radial;
            double dot = Clamp(n.Dot(m));
            // Parallel leaves, hems and reflex rolls have no unambiguous, finite
            // exterior intersection. Do not manufacture a far-away point for them.
            if (Math.Abs(dot) > 1 - 1e-9 || Math.Max(a.Arc, b.Arc) > Math.Acos(dot) + .00002) return null;
            Fold joint = new Fold { Outer = outer, Inner = a == outer ? b : a };
            joint.Sharp = outer.Centre + (n + m) * (outer.Radius / (1 + dot));
            joint.Ray[0] = (n * dot - m).Unit();
            joint.Ray[1] = (m * dot - n).Unit();
            joint.Angle = Math.Acos(Clamp(joint.Ray[0].Dot(joint.Ray[1])));
            return joint;
        }

        // Deliberately no static COM cache: a rebuild can change face identities.
        public static bool IsBendFace(Face2 face, double thicknessMm)
        {
            if (face == null || !(thicknessMm > 0)) return false;
            try
            {
                Skin s = Cylinder(face);
                if (s == null) return false;
                ReadContacts(s);
                if (s.Sides.Count != 2) return false;
                Body2 body = face.GetBody() as Body2;
                if (body == null || !body.IsSheetMetal()) return false;
                double t = thicknessMm / 1000;
                foreach (Face2 f in Objects(body.GetFaces()).OfType<Face2>())
                {
                    Skin other = Cylinder(f);
                    if (other == null || !Coaxial(s, other, t)) continue;
                    ReadContacts(other);
                    if (Pair(s, other, t)) return true;
                }
            }
            catch (System.Runtime.InteropServices.COMException) { return false; }
            return false;
        }

        internal static V Transform(V p, double[] m, bool direction)
        {
            V r = new V(p.X * m[0] + p.Y * m[3] + p.Z * m[6],
                        p.X * m[1] + p.Y * m[4] + p.Z * m[7],
                        p.X * m[2] + p.Y * m[5] + p.Z * m[8]);
            return direction ? r : r * m[12] + new V(m, 9);
        }

        internal sealed class Line
        {
            internal Edge Edge;
            internal Vertex Start, End;
            internal V A, B;

            internal static Line Read(Edge e)
            {
                Curve curve = e.GetCurve() as Curve;
                if (curve == null || !curve.IsLine()) return null;
                Vertex a = e.GetStartVertex() as Vertex, b = e.GetEndVertex() as Vertex;
                if (a == null || b == null) return null;
                V p = Point(a), q = Point(b);
                if ((p - q).Length <= Eps) return null;
                return new Line { Edge = e, Start = a, End = b, A = p, B = q };
            }
            internal bool Same(Line other)
            {
                return other != null && ((A.Near(other.A) && B.Near(other.B)) || (A.Near(other.B) && B.Near(other.A)));
            }
            internal Vertex At(double station, V d)
            {
                if (Math.Abs(A.Dot(d) - station) < Eps) return Start;
                return Math.Abs(B.Dot(d) - station) < Eps ? End : null;
            }
        }

        sealed class ArcTip
        {
            internal Vertex Vertex;
            internal V Point, Centre, Axis;
            internal double Radius;
        }

        sealed class Frame
        {
            internal readonly View View;
            internal readonly double[] Matrix;
            internal readonly double Scale;
            internal readonly List<Line> Lines = new List<Line>();
            readonly List<Edge> curves = new List<Edge>();
            List<ArcTip> tips;
            internal readonly double[] Bounds;
            internal readonly List<DisplayDimension> Dims = new List<DisplayDimension>();
            internal readonly Dictionary<Fold, SketchPoint> Sharps = new Dictionary<Fold, SketchPoint>();
            internal Frame(View view, Body2 body)
            {
                View = view;
                Matrix = (double[])view.ModelToViewTransform.ArrayData;
                Scale = view.ScaleDecimal;
                if (Matrix == null || Matrix.Length < 13 || Math.Abs(Matrix[12]) < 1e-12 || !(Scale > 0))
                    throw new InvalidOperationException("图纸比例或视图坐标变换无效");
                Bounds = (double[])view.GetOutline();
                // GetOutline includes a sheet-dependent margin (6 mm on A3).
                // Use material extrema for the inner dimension lane so it stays
                // inside the overall dimension, even when that margin changes.
                V horizontal = new V(Matrix[0], Matrix[3], Matrix[6]).Unit();
                V vertical = new V(Matrix[1], Matrix[4], Matrix[7]).Unit();
                V[] axes = { horizontal * -1, vertical * -1, horizontal, vertical };
                for (int i = 0; i < 4; i++)
                {
                    double x, y, z;
                    V d = axes[i];
                    if (body.GetExtremePoint(d.X, d.Y, d.Z, out x, out y, out z))
                    {
                        V point = At(new V(x, y, z));
                        Bounds[i] = (i & 1) == 0 ? point.X : point.Y;
                    }
                }
                Component2 component = view.RootDrawingComponent.Component;
                foreach (Edge e in Objects(view.GetVisibleEntities2(component, (int)swViewEntityType_e.swViewEntityType_Edge)).OfType<Edge>())
                {
                    Line line = Line.Read(e);
                    if (line == null) curves.Add(e);
                    else if (Dir(line.B - line.A).Plane.Length > Eps) Lines.Add(line);
                }
                Dims.AddRange(Objects(view.GetDisplayDimensions()).OfType<DisplayDimension>());
            }
            internal V At(V p) { return Transform(p, Matrix, false).Plane * (Scale / Math.Abs(Matrix[12])); }
            internal V Dir(V v) { return Transform(v, Matrix, true); }
            internal bool Along(V axis) { return Dir(axis).Plane.Length <= DirEps; }
            internal List<ArcTip> Tangencies(Section section, int side)
            {
                if (tips == null)
                {
                    tips = new List<ArcTip>();
                    // Most views do not need this fallback. Defer curve data
                    // until straight edges on a real supporting face run out.
                    foreach (Edge edge in curves)
                    {
                        try
                        {
                            Curve curve = edge.GetCurve() as Curve;
                            if (curve == null || !curve.IsCircle()) continue;
                            double[] p = curve.CircleParams as double[];
                            if (p == null || p.Length < 7 || !(p[6] > Eps)) continue;
                            V axis = new V(p,3).Unit();
                            if (!Along(axis)) continue;
                            Vertex start = edge.GetStartVertex() as Vertex, end = edge.GetEndVertex() as Vertex;
                            if (start == null || end == null) continue;
                            V x = Point(start), y = Point(end);
                            if (x.Near(y)) continue;
                            tips.Add(new ArcTip { Vertex = start, Point = x, Centre = new V(p), Axis = axis, Radius = p[6] });
                            tips.Add(new ArcTip { Vertex = end, Point = y, Centre = new V(p), Axis = axis, Radius = p[6] });
                        }
                        catch (System.Runtime.InteropServices.COMException) { }
                    }
                }
                return tips.Where(t => OuterTip(section.Joint.Outer,side,t.Point,t.Centre,t.Axis,t.Radius) &&
                    section.Rims[side].Any(l => l.A.Near(t.Point) || l.B.Near(t.Point))).ToList();
            }
            internal double Lane(bool horizontal, bool positive, V a, V b)
            {
                double edge = Bounds[(horizontal ? 1 : 0) + (positive ? 2 : 0)];
                var blocked = new List<double>();
                double low = horizontal ? Math.Min(a.X, b.X) : Math.Min(a.Y, b.Y);
                double high = horizontal ? Math.Max(a.X, b.X) : Math.Max(a.Y, b.Y);
                foreach (DisplayDimension dd in Dims)
                {
                    if (dd.Type2 != Horizontal && dd.Type2 != Vertical && dd.Type2 != Linear) continue;
                    try
                    {
                        Annotation note = dd.GetAnnotation() as Annotation;
                        if (note == null) continue;
                        V pos = new V((double[])note.GetPosition());
                        double station = horizontal ? pos.X : pos.Y;
                        double reach = Math.Max(.008, Value(dd) * Scale * .5);
                        if (station + reach >= low - .003 && station - reach <= high + .003)
                            blocked.Add(horizontal ? pos.Y : pos.X);
                    }
                    catch (System.Runtime.InteropServices.COMException) { }
                }
                return NextLane(edge, positive, blocked);
            }
            internal V Label(bool horizontal, bool positive, V a, V b, double length)
            {
                double lane = Lane(horizontal, positive, a, b);
                double lo = horizontal ? Math.Min(a.X,b.X) : Math.Min(a.Y,b.Y);
                double hi = horizontal ? Math.Max(a.X,b.X) : Math.Max(a.Y,b.Y);
                int k = horizontal ? 0 : 1;
                bool after = lo + hi > Bounds[k] + Bounds[k + 2];
                double station = TextStation(lo, hi, length, after);
                if (station < lo || station > hi)
                {
                    // Short text on the extension must also clear any neighbouring
                    // thickness note or dimension already in that corner.
                    foreach (DisplayDimension dd in Dims)
                    {
                        try
                        {
                            Annotation note = dd.GetAnnotation() as Annotation;
                            if (note == null) continue;
                            V p = new V((double[])note.GetPosition());
                            if (Math.Abs((horizontal ? p.Y : p.X) - lane) < .011 &&
                                Math.Abs((horizontal ? p.X : p.Y) - station) < .012)
                            {
                                station = TextStation(lo, hi, length, !after);
                                break;
                            }
                        }
                        catch (System.Runtime.InteropServices.COMException) { }
                    }
                }
                return horizontal ? new V(station, lane) : new V(lane, station);
            }
            internal V Oblique(V start, V finish, V normal)
            {
                // In an acute section the actual radius can be inside the virtual
                // corner. Its overall witness line can pass through the sloping
                // dimension text even though the two text boxes never overlap.
                var existing = new List<V[]>();
                foreach (DisplayDimension dd in Dims)
                {
                    try
                    {
                        Annotation note = dd.GetAnnotation() as Annotation;
                        if (note == null) continue;
                        DisplayData data = note.GetDisplayData() as DisplayData;
                        if (data == null) continue;
                        int count = data.GetLineCount();
                        for (int i = 0; i < count; i++)
                        {
                            // Version 2 exposes a fixed layout: four attributes
                            // followed by the two sheet-space XYZ coordinates.
                            double[] line = data.GetLineAtIndex2(i) as double[];
                            if (line != null && line.Length == 10)
                                existing.Add(new[] { new V(line, 4).Plane, new V(line, 7).Plane });
                        }
                    }
                    catch (System.Runtime.InteropServices.COMException) { }
                }
                return ObliqueLane(start, finish, normal, existing);
            }
            internal Line Find(List<Line> rim, V dir)
            {
                // Interior holes and notches can project onto the very same line.
                // Match both 3D endpoints on the actual exterior face boundary.
                return Lines.Where(l => Dir(l.B - l.A).Plane.Unit().Parallel(Dir(dir).Plane.Unit()) &&
                                   rim.Any(l.Same))
                            .OrderByDescending(l => Math.Abs((l.B - l.A).Dot(dir))).FirstOrDefault();
            }
        }

        static List<Line> Rim(Face2 f)
        {
            return Objects(f.GetLoops()).OfType<Loop2>().Where(x => x.IsOuter())
                .SelectMany(x => Objects(x.GetEdges()).OfType<Edge>()).Select(Line.Read)
                .Where(l => l != null).ToList();
        }

        sealed class Section
        {
            internal Fold Joint;
            internal readonly List<Line>[] Rims = new List<Line>[2];
            internal readonly Dictionary<Frame, Line[]> Profiles = new Dictionary<Frame, Line[]>();
            internal readonly Leg[] Ends = new Leg[2];
            internal Section Representative;
            internal int Count = 1;

            internal Section(Fold joint, IList<Frame> views)
            {
                Joint = joint;
                Representative = this;
                for (int i = 0; i < 2; i++)
                    Rims[i] = Rim(joint.Outer.Sides[i].Face);
                foreach (Frame v in views.Where(v => v.Along(joint.Outer.Axis)))
                {
                    Line[] pair = new Line[2];
                    for (int i = 0; i < 2; i++)
                        pair[i] = v.Find(Rims[i], joint.Ray[i]);
                    if (pair[0] != null && pair[1] != null) Profiles.Add(v, pair);
                }
            }
        }

        sealed class Leg
        {
            internal Section From, To;
            internal int Side, OtherSide;
            internal V End;
            internal List<Line> Cap;
            internal bool NeedsTerminal;
            internal List<Leg> MiterHeight;
            internal V Start { get { return From.Joint.Sharp; } }
            internal V Dir { get { return From.Joint.Ray[Side]; } }
            internal double Length { get { return (End - Start).Dot(Dir); } }
        }

        // Follow a sheet face from the bend to its far end. A second bend can
        // meet this face on either skin (U and Z sections respectively).
        static Leg DescribeEnd(Section section, int side, List<Section> all)
        {
            Fold bend = section.Joint;
            V d = bend.Ray[side], axis = bend.Outer.Axis;
            List<Line> rim = section.Rims[side];
            if (rim.Count == 0) return null;
            double max = rim.Max(l => Math.Max(l.A.Dot(d), l.B.Dot(d)));
            List<Line> ends = rim.Where(l => Math.Abs(l.A.Dot(d) - max) <= Eps &&
                Math.Abs(l.B.Dot(d) - max) <= Eps && (l.B - l.A).Unit().Parallel(axis)).ToList();
            if (ends.Count == 0) return null;
            var matches = new List<Leg>();
            foreach (Section next in all)
            {
                if (next == section || !next.Joint.Outer.Axis.Parallel(axis)) continue;
                for (int j = 0; j < 2; j++)
                {
                    if ((next.Joint.Ray[j] + d).Length > DirEps) continue;
                    V normal = next.Joint.Outer.Sides[j].Radial;
                    foreach (Skin skin in new Skin[] { next.Joint.Outer, next.Joint.Inner })
                    {
                        Contact contact = skin.Sides.First(c => (c.Radial - normal).Length < DirEps);
                        V tangent = skin.Centre + contact.Radial * skin.Radius;
                        if (!ends.Any(l => (l.A - tangent).Without(axis).Length < Eps &&
                                       Math.Min(Math.Max(l.A.Dot(axis), l.B.Dot(axis)), contact.High) -
                                       Math.Max(Math.Min(l.A.Dot(axis), l.B.Dot(axis)), contact.Low) > Eps)) continue;
                        matches.Add(new Leg { From = section, To = next, Side = side, OtherSide = j, End = next.Joint.Sharp });
                    }
                }
            }
            if (matches.Count != 0)
            {
                if (matches.Any(l => (l.End - matches[0].End).Without(axis).Length > Eps)) return null;
                // A slotted flange can meet several collinear bends. Only a
                // visible one can supply the second witness edge in this view.
                return matches.OrderByDescending(l => section.Profiles.Keys.Any(l.To.Profiles.ContainsKey)).First();
            }
            // A free end has a planar cut normal to the leg. A bend tangent, an
            // oblique cut or a rounded tip is not a substitute for that cut.
            foreach (Line end in ends.OrderByDescending(l => (l.B - l.A).Length))
            {
                foreach (Face2 face in Objects(end.Edge.GetTwoAdjacentFaces2()).OfType<Face2>())
                {
                    Surface plane = face.GetSurface() as Surface;
                    if (plane != null && plane.IsPlane() && Normal(face).Parallel(d))
                        return new Leg { From = section, Side = side, End = end.A, Cap = Rim(face) };
                }
            }
            return null;
        }

        internal static bool SameProfile(Fold a, Fold b, double[] spansA, double[] spansB, bool[] freeA, bool[] freeB)
        {
            if (!a.Outer.Axis.Parallel(b.Outer.Axis) || Math.Abs(a.Angle - b.Angle) > AngleEps ||
                Math.Abs(a.Outer.Radius - b.Outer.Radius) > Eps ||
                (a.Sharp - b.Sharp).Without(a.Outer.Axis).Length > Eps) return false;
            for (int i = 0; i < 2; i++)
            {
                int j = (a.Ray[i] - b.Ray[0]).Length < DirEps ? 0 : 1;
                if ((a.Ray[i] - b.Ray[j]).Length > DirEps || freeA[i] != freeB[j] ||
                    !(spansA[i] > Eps && spansB[j] > Eps) || Math.Abs(spansA[i] - spansB[j]) > Eps) return false;
            }
            return true;
        }

        static bool SameProfile(Section a, Section b)
        {
            if (a.Ends.Any(l => l == null) || b.Ends.Any(l => l == null)) return false;
            return SameProfile(a.Joint, b.Joint, a.Ends.Select(l => l.Length).ToArray(), b.Ends.Select(l => l.Length).ToArray(),
                               a.Ends.Select(l => l.To == null).ToArray(), b.Ends.Select(l => l.To == null).ToArray());
        }

        static void GroupSections(List<Section> sections, Action<string> log)
        {
            // Evaluate even the occluded fingers. A different depth or a missing
            // bend is not covered by its neighbour merely because they overlap.
            foreach (Section section in sections)
                for (int side = 0; side < 2; side++)
                    try { section.Ends[side] = DescribeEnd(section, side, sections); }
                    catch (System.Runtime.InteropServices.COMException) { section.Ends[side] = null; }
            var representatives = new List<Section>();
            foreach (Section section in sections.OrderByDescending(s => s.Profiles.Count))
            {
                Section prior = representatives.FirstOrDefault(p => SameProfile(p, section));
                if (prior == null) representatives.Add(section);
                else
                {
                    section.Representative = prior;
                    prior.Count++;
                }
            }
            foreach (Section section in representatives.Where(s => s.Count > 1))
                log(section.Joint.Label + " · " + section.Count + " 处同轴折弯，已逐处核对两侧长度并归为同一截面");
            // Opposite legs of a U channel can have the same height but are
            // independently controlled. A common value or even a common pair
            // of datum levels cannot prove both terminal surfaces were called out.
            Leg[] free = representatives.SelectMany(s => s.Ends).Where(l => l != null && l.To == null).ToArray();
            foreach (Leg leg in free)
                leg.NeedsTerminal = free.Any(other => other != leg &&
                    SameStations(leg.Start, leg.End, leg.Dir, other.Start, other.End, other.Dir));
            if (representatives.Any(s => s.Profiles.Count > 0))
                GroupMiterHeights(representatives, free, log);
        }

        // A single miter flange can turn around several sides of one extruded
        // base. Its common height is distinct from the independently measured
        // lip widths. Require both generating features and a connected path of
        // real base bends between the affected walls.
        static string MiterKey(Leg leg)
        {
            if (!leg.NeedsTerminal || !leg.From.Joint.Square) return null;
            try
            {
                Skin outer = leg.From.Joint.Outer;
                Feature lip = outer.Sides[1 - leg.Side].Face.GetFeature() as Feature;
                if (lip == null || lip.GetTypeName2() != "SMMiteredFlange") return null;
                Feature wall = outer.Sides[leg.Side].Face.GetFeature() as Feature;
                if (wall == null || wall.GetTypeName2() != "SMBaseFlange") return null;
                if (String.IsNullOrEmpty(lip.Name) || String.IsNullOrEmpty(wall.Name)) return null;
                return lip.Name + "\n" + wall.Name;
            }
            catch (System.Runtime.InteropServices.COMException) { return null; }
        }

        static bool SameWall(Section wall, int index, Section turn, int side)
        {
            if (wall.Joint.Outer.Sides[index].Face == turn.Joint.Outer.Sides[side].Face) return true;
            List<Line> a = wall.Rims[index], b = turn.Rims[side];
            return a.Count >= 2 && a.Count == b.Count && a.All(l => b.Any(l.Same));
        }

        internal static bool CommonHeight(Fold a, int i, V endA, Fold b, int j, V endB, Fold turn)
        {
            if (!a.Square || !b.Square || !turn.Square ||
                !a.Ray[i].Parallel(turn.Outer.Axis) || (a.Ray[i] - b.Ray[j]).Length > DirEps ||
                Math.Abs(a.Outer.Axis.Dot(b.Outer.Axis)) > DirEps ||
                Math.Abs(a.Outer.Radius - b.Outer.Radius) > Eps ||
                Math.Abs(a.Inner.Radius - b.Inner.Radius) > Eps) return false;
            return SameStations(a.Sharp, endA, a.Ray[i], b.Sharp, endB, b.Ray[j]);
        }

        static bool ConnectedHeight(Leg a, Leg b, Section turn)
        {
            if (!CommonHeight(a.From.Joint, a.Side, a.End, b.From.Joint, b.Side, b.End, turn.Joint)) return false;
            return (SameWall(a.From, a.Side, turn, 0) && SameWall(b.From, b.Side, turn, 1)) ||
                   (SameWall(a.From, a.Side, turn, 1) && SameWall(b.From, b.Side, turn, 0));
        }

        static void GroupMiterHeights(List<Section> sections, Leg[] free, Action<string> log)
        {
#if DEV
            foreach (Leg l in free.Where(x => x.NeedsTerminal && x.From.Joint.Square))
            {
                try
                {
                    var sides = l.From.Joint.Outer.Sides;
                    log("共高候选 " + l.From.Joint.Number + "/" + (l.Side + 1) + " · " +
                        Fmt(l.Length * 1000) + " mm · " + FeatureType(sides[l.Side].Face) + " / " +
                        FeatureType(sides[1 - l.Side].Face) + " · " +
                        (MiterKey(l) ?? "独立端面").Replace("\n"," / "));
                }
                catch (System.Runtime.InteropServices.COMException) { }
            }
#endif
            foreach (var feature in free.GroupBy(MiterKey).Where(g => g.Key != null))
            {
                var remaining = feature.ToList();
                while (remaining.Count > 1)
                {
                    var group = new List<Leg> { remaining[0] };
                    remaining.RemoveAt(0);
                    for (int i = 0; i < group.Count; i++)
                        foreach (Leg next in remaining.ToArray())
                            if (sections.Any(t => ConnectedHeight(group[i], next, t)))
                            {
                                group.Add(next);
                                remaining.Remove(next);
                            }
                    if (group.Count < 2) continue;
                    foreach (Leg leg in group) leg.MiterHeight = group;
                    log("同一斜接法兰与基体 · " + group.Count + " 道相连侧壁共用高度 " +
                        Fmt(1000 * group[0].Length) + " mm，翻边宽度分别核对");
                }
            }
        }

        internal static bool SameStations(V start, V end, V dir, V a, V b, V otherDir)
        {
            return dir.Parallel(otherDir) && SameSpan(start.Dot(dir), end.Dot(dir), a.Dot(dir), b.Dot(dir), Eps);
        }

        internal static bool SameSpan(double a, double b, double u, double v, double tol)
        {
            return Math.Abs(Math.Min(a, b) - Math.Min(u, v)) <= tol &&
                   Math.Abs(Math.Max(a, b) - Math.Max(u, v)) <= tol;
        }

        internal static double NextLane(double edge, bool positive, List<double> occupied)
        {
            double direction = positive ? 1 : -1;
            double at = edge + direction * .009;
            for (int i = 0; i < 4 && occupied.Any(p => Math.Abs(p - at) < .0069); i++)
                at += direction * .008;
            return at;
        }

        // Length is a model distance. The available span and text clearance are
        // in paper metres, so changing view scale does not squeeze the label.
        internal static double TextStation(double lo, double hi, double length, bool after)
        {
            double mm = length * 1000;
            string value = mm.ToString(Math.Abs(mm - Math.Round(mm)) < .0001 ? "0" : "0.00",
                                        CultureInfo.InvariantCulture);
            double required = .0025 + .0019 * value.Length;
            if (hi - lo >= required) return (lo + hi) * .5;
            double offset = Math.Max(.009, required * .5 + .002);
            return after ? hi + offset : lo - offset;
        }

        static double Gap(V at, V[] line)
        {
            V delta = line[1] - line[0], a = at - line[0];
            double t = delta.Dot(delta);
            return (t <= 1e-16 ? a : a - delta * Math.Max(0, Math.Min(1, a.Dot(delta) / t))).Length;
        }

        internal static V ObliqueLane(V start, V finish, V normal, List<V[]> lines)
        {
            V mid = (start + finish) * .5, best = mid + normal * .009;
            double bestScore = Double.MaxValue;
            for (int i = 0; i <= 6; i++)
            {
                V shift = normal * (.009 + i * .002);
                double score = 0;
                foreach (V[] line in lines)
                {
                    // Keep the number clear first, then the two arrowheads.
                    score += Math.Max(0, .0065 - Gap(mid + shift, line)) * 10;
                    score += Math.Max(0, .002 - Gap(start + shift, line));
                    score += Math.Max(0, .002 - Gap(finish + shift, line));
                }
                if (score < bestScore) { best = mid + shift; bestScore = score; }
                if (score == 0) break;
            }
            return best;
        }

        static double Value(DisplayDimension dimension)
        {
            Dimension d = dimension.GetDimension2(0);
            return d == null ? Double.NaN : Math.Abs(d.SystemValue);
        }

        static bool Live(DisplayDimension dimension)
        {
            Annotation a = dimension.GetAnnotation() as Annotation;
            return a != null && a.Visible == (int)swAnnotationVisibilityState_e.swAnnotationVisible &&
                   !a.IsDangling() && !dimension.GetOverride() && dimension.ShowDimensionValue;
        }

        static bool RealIntersection(Frame v, SketchPoint point, Section section)
        {
            if (section == null || section.Joint.Square || !section.Profiles.ContainsKey(v)) return false;
            Sketch sketch = v.View.GetSketch() as Sketch;
            if (sketch == null) return false;
            V at = Transform(v.At(section.Joint.Sharp), (double[])sketch.ModelToSketchTransform.ArrayData, false).Plane;
            if (!at.Near(new V(point.X, point.Y, point.Z))) return false;
            return Writer.BoundEdges(point, section.Profiles[v]) == 3;
        }

        // A hem can occlude one tangent plane in the end view. A square wall can
        // still be dimensioned in a second true projection from the two outer
        // support planes. Keep both contacts on the actual run of the wall.
        static bool NeedsSideWitnesses(Leg leg)
        {
            return leg.To != null && leg.From.Joint.Square && leg.To.Joint.Square &&
                   !leg.From.Profiles.Keys.Any(leg.To.Profiles.ContainsKey);
        }

        internal static bool SidePair(Line a, Line b, V direction, V axis, V start, V end,
                                      double low, double high)
        {
            if (a == null || b == null || high - low < Eps ||
                Math.Abs(direction.Dot(axis)) > DirEps ||
                Math.Abs((end - start).Dot(direction)) < Eps) return false;
            V da = a.B - a.A, db = b.B - b.A;
            if (da.Length < Eps || db.Length < Eps || !da.Unit().Parallel(axis) || !db.Unit().Parallel(axis) ||
                Math.Abs((a.A - start).Dot(direction)) > Eps || Math.Abs((a.B - start).Dot(direction)) > Eps ||
                Math.Abs((b.A - end).Dot(direction)) > Eps || Math.Abs((b.B - end).Dot(direction)) > Eps) return false;
            low = Math.Max(low, Math.Max(Math.Min(a.A.Dot(axis), a.B.Dot(axis)), Math.Min(b.A.Dot(axis), b.B.Dot(axis))));
            high = Math.Min(high, Math.Min(Math.Max(a.A.Dot(axis), a.B.Dot(axis)), Math.Max(b.A.Dot(axis), b.B.Dot(axis))));
            return high - low > Eps;
        }

        static bool OnBoundary(object entity, List<Line> rim)
        {
            if (entity is Edge)
            {
                Line line = Line.Read((Edge)entity);
                return line != null && rim.Any(line.Same);
            }
            if (!(entity is Vertex)) return false;
            V p = Point((Vertex)entity);
            return rim.Any(l => p.Near(l.A) || p.Near(l.B));
        }

        internal static bool OuterTip(Skin skin, int side, V p, V centre, V axis, double radius)
        {
            Contact c = skin.Sides[side];
            double station = p.Dot(skin.Axis);
            return c.Exterior && station >= c.Low-Eps && station <= c.High+Eps &&
                Math.Abs(radius-skin.Radius) < Eps && axis.Parallel(skin.Axis) &&
                centre.Without(skin.Axis).Near(skin.Centre) && (p-centre).Near(c.Radial*skin.Radius);
        }

        internal static bool TangentSpan(V a, V b, V dir, V from, V to)
        {
            return (b-a).Without(dir).Length < Eps && (b-a).Dot(dir) > Eps &&
                   Math.Abs((a-from).Dot(dir)) < Eps && Math.Abs((b-to).Dot(dir)) < Eps;
        }

        static bool ExistingLength(Frame v, Leg leg, DisplayDimension dd)
        {
            int type = dd.Type2;
            if (type != Linear && type != Horizontal && type != Vertical) return false;
            V d = leg.Dir, ray = v.Dir(d);
            if (Math.Abs(ray.Z) > DirEps || (type == Horizontal && Math.Abs(ray.Y) > DirEps) ||
                (type == Vertical && Math.Abs(ray.X) > DirEps) ||
                !(Math.Abs(Value(dd) - leg.Length) < ValueEps) || !Live(dd)) return false;
            V direction = ray.Plane.Unit();
            double origin = leg.Start.Dot(d), target = leg.End.Dot(d);
            double u = v.At(leg.Start).Dot(direction), w = v.At(leg.End).Dot(direction);
            // Compare both physical witness stations. Equal numeric values alone
            // must never suppress another dimension on a different flange.
            Annotation note = (Annotation)dd.GetAnnotation();
            object[] entities = Objects(note.GetAttachedEntities3());
            if (leg.MiterHeight != null)
            {
                // The existing overall may use a vertex on one wall and an edge
                // on another. Both must be on the connected flange and its cut.
                return entities.Length == 2 &&
                    entities.Any(e => leg.MiterHeight.Any(l => OnBoundary(e, l.From.Rims[1 - l.Side]))) &&
                    entities.Any(e => leg.MiterHeight.Any(l => OnBoundary(e, l.Cap)));
            }
            if (NeedsSideWitnesses(leg))
            {
                // Equal-height opposing walls can give identical points in
                // projection. Do not count the far wall unless it is attached.
                return entities.Length == 2 &&
                    entities.Any(e => OnBoundary(e, leg.From.Rims[1 - leg.Side])) &&
                    entities.Any(e => OnBoundary(e, leg.To.Rims[1 - leg.OtherSide]));
            }
            var attached = new List<double>();
            bool terminal = false;
            foreach (object entity in entities)
            {
                SketchPoint corner = entity as SketchPoint;
                if (corner != null && !RealIntersection(v, corner, leg.From) && !RealIntersection(v, corner, leg.To))
                    return false;
                if (entity is Vertex)
                {
                    V point = Point((Vertex)entity);
                    attached.Add(point.Dot(d));
                    if (leg.NeedsTerminal && leg.Cap.Any(l => l.A.Near(point) || l.B.Near(point))) terminal = true;
                }
                if (entity is Edge)
                {
                    Line line = Line.Read((Edge)entity);
                    if (line == null) continue;
                    if (leg.NeedsTerminal && leg.Cap.Any(line.Same)) terminal = true;
                    if (Math.Abs((line.B - line.A).Dot(d)) < Eps) attached.Add(line.A.Dot(d));
                    else if (!leg.NeedsTerminal && note.GetAttachedEntityCount3() == 1 &&
                        SameSpan(origin, target, line.A.Dot(d), line.B.Dot(d), Eps)) return true;
                }
            }
            if (leg.NeedsTerminal && !terminal) return false;
            if (attached.Count == 2 && SameSpan(origin, target, attached[0], attached[1], Eps)) return true;
            MathPoint[] pts = Objects(dd.GetDimension2(0).ReferencePoints).OfType<MathPoint>().Take(2).ToArray();
            if (pts.Length == 2)
            {
                V p = new V((double[])pts[0].ArrayData), q = new V((double[])pts[1].ArrayData);
                if (SameSpan(origin, target, p.Dot(d), q.Dot(d), Eps) ||
                    SameSpan(u, w, p.Dot(direction), q.Dot(direction), Eps)) return true;
            }
            DisplayData data = note.GetDisplayData() as DisplayData;
            if (data == null || data.GetArrowHeadCount() != 2) return false;
            V x = new V((double[])data.GetArrowHeadAtIndex2(0)), y = new V((double[])data.GetArrowHeadAtIndex2(1));
            return SameSpan(u, w, x.Dot(direction), y.Dot(direction), Eps);
        }

        static bool ExistingAngle(Frame view, Section section, DisplayDimension dd)
        {
            Fold fold = section.Joint;
            if (dd.Type2 != Angular || !Live(dd) || !(Math.Abs(Value(dd) - fold.Angle) < AngleEps)) return false;
            Line[] pair = section.Profiles[view];
            var lines = Objects(((Annotation)dd.GetAnnotation()).GetAttachedEntities3())
                .OfType<Edge>().Select(Line.Read).Where(l => l != null).ToList();
            if (pair.All(expected => lines.Any(expected.Same))) return true;
            object[] points = Objects(dd.GetDimension2(0).ReferencePoints);
            if (points.Length < 3 || !(points[2] is MathPoint)) return false;
            V apex = new V((double[])((MathPoint)points[2]).ArrayData);
            return (apex - fold.Sharp).Without(fold.Outer.Axis).Length < Eps ||
                   apex.Plane.Near(view.At(fold.Sharp));
        }

        static string OtherWall(Leg leg, List<Section> sections, List<Frame> views)
        {
            if (!NeedsSideWitnesses(leg)) return null;
            foreach (Leg other in sections.SelectMany(s => s.Ends))
            {
                if (other == null || !NeedsSideWitnesses(other) || other.From == leg.From || other.To == leg.To ||
                    other.From == leg.To || other.To == leg.From ||
                    !SameStations(leg.Start,leg.End,leg.Dir,other.Start,other.End,other.Dir)) continue;
                if (views.Any(v => v.Dims.Any(d => ExistingLength(v,other,d))))
                    return "折弯 " + leg.From.Joint.Number + " · 图中 " + Fmt(1000 * leg.Length) +
                        " mm 已关联折弯 " + other.From.Joint.Number + " 的另一侧壁。本侧未能独立关联，请核对两壁是否同高。";
            }
            return null;
        }

        // A failed operation must not leave a free point or a bogus angular
        // dimension in a document that the caller is about to save.
        sealed class UndoFailed : InvalidOperationException
        {
            internal UndoFailed(string message) : base(message) { }
        }

        sealed class Writer
        {
            readonly ModelDoc2 doc;
            readonly DrawingDoc drawing;
            readonly SelectionMgr selection;
            readonly Action<string> log, warn;
            readonly List<Frame> views;
            readonly Dictionary<SketchPoint, Section> created = new Dictionary<SketchPoint, Section>();
            readonly HashSet<SketchPoint> used = new HashSet<SketchPoint>();
            readonly string restoreView;
            int added, covered;

            internal Writer(ModelDoc2 drawingModel, List<Frame> frames, Action<string> output, Action<string> warning)
            {
                doc = drawingModel; drawing = (DrawingDoc)doc; selection = (SelectionMgr)doc.SelectionManager;
                log = output; warn = warning; views = frames;
                View active = drawing.ActiveDrawingView as View;
                restoreView = active == null || active.Type == 1 ? "" : active.GetName2();
            }

            bool Activate(Frame view)
            {
                doc.ClearSelection2(true);
                View active = drawing.ActiveDrawingView as View;
                return (active != null && active.GetName2() == view.View.GetName2()) ||
                        drawing.ActivateView(view.View.GetName2());
            }

            bool Select(Frame view, params object[] items)
            {
                if (!Activate(view)) return false;
                for (int i = 0; i < items.Length; ++i)
                {
                    Line line = items[i] as Line;
                    SketchPoint point = items[i] as SketchPoint;
                    bool success;
                    if (point != null)
                        success = point.Select4(i > 0, null);
                    else
                    {
                        object entity = line == null ? items[i] : line.Edge;
                        if (!(entity is Entity)) return false;
                        SelectData data = selection.CreateSelectData();
                        data.View = view.View;
                        V click = line == null ? view.At(Point((Vertex)entity)) : view.At((line.A + line.B) * .5);
                        data.X = click.X; data.Y = click.Y; data.Z = 0;
                        success = ((Entity)entity).Select4(i > 0, data);
                        if (!success && selection.GetSelectedObjectCount2(-1) == i)
                            success = view.View.SelectEntity(entity, i > 0);
                    }
                    if (!success || selection.GetSelectedObjectCount2(-1) != i + 1) return false;
                    View owner = selection.GetSelectedObjectsDrawingView2(i + 1, -1);
                    if (owner != null && owner.GetName2() != view.View.GetName2()) return false;
                    object selected = selection.GetSelectedObject6(i + 1, -1);
                    if (line != null && (!(selected is Edge) || !line.Same(Line.Read((Edge)selected)))) return false;
                    if (items[i] is Vertex && (!(selected is Vertex) || !Point((Vertex)items[i]).Near(Point((Vertex)selected)))) return false;
                }
                return true;
            }

            void Remove(object value)
            {
                try
                {
                    doc.ClearSelection2(true);
                    SketchPoint p = value as SketchPoint;
                    SketchSegment segment = value as SketchSegment;
                    bool selected = p != null ? p.Select4(false, null) : segment != null ? segment.Select4(false, null) :
                        ((Annotation)((DisplayDimension)value).GetAnnotation()).Select3(false, null);
                    if (!selected || selection.GetSelectedObjectCount2(-1) != 1 ||
                        !doc.Extension.DeleteSelection2(0)) throw new InvalidOperationException();
                }
                catch (Exception)
                {
                    throw new UndoFailed("无法撤销未通过校验的折弯标注，已停止保存。请检查当前工程图。");
                }
                finally { doc.ClearSelection2(true); }
            }

            // Check actual external edges, not only a relation count. SOLIDWORKS
            // may expose internal projected segments through GetEntities().
            internal static int BoundEdges(SketchPoint point, Line[] pair)
            {
                int mask = 0;
                foreach (SketchRelation relation in Objects(point.GetRelations()).OfType<SketchRelation>())
                {
                    if (relation.Suppressed) continue;
                    int type = relation.GetRelationType();
                    if (type == (int)swConstraintType_e.swConstraintType_FIXED) return -1;
                    if (type != (int)swConstraintType_e.swConstraintType_ATINTERSECT &&
                        type != (int)swConstraintType_e.swConstraintType_COINCIDENT &&
                        type != (int)swConstraintType_e.swConstraintType_INTERSECTION) continue;
                    foreach (Edge e in Objects(relation.GetDefinitionEntities2()).OfType<Edge>())
                    {
                        Line l = Line.Read(e);
                        if (pair[0].Same(l)) mask |= 1;
                        else if (pair[1].Same(l)) mask |= 2;
                        else return -1;
                    }
                }
                return mask;
            }

            static V Local(SketchPoint p) { return new V(p.X, p.Y, p.Z); }
            static string PointID(SketchPoint p)
            {
                int[] id = p.GetID() as int[];
                if (id == null || id.Length < 2) throw new InvalidOperationException("视图草图点缺少标识");
                return id[0] + "/" + id[1];
            }

            bool ConstrainIntersection(Frame view, SketchPoint p, Line[] pair, V local)
            {
                int mask = BoundEdges(p, pair);
                if (mask < 0) return false;
                if (mask == 0 && Select(view, p, pair[0], pair[1]))
                {
                    doc.SketchAddConstraints("sgATINTERSECT");
                    mask = BoundEdges(p, pair);
                }
                for (int i = 0; i < 2 && mask >= 0; ++i)
                {
                    if ((mask & (1 << i)) != 0) continue;
                    if (!Select(view, p, pair[i])) return false;
                    doc.SketchAddConstraints("sgCOINCIDENT");
                    mask = BoundEdges(p, pair);
                }
                return mask == 3 && Local(p).Near(local);
            }

            SketchPoint Sharp(Frame view, Section section)
            {
                Fold joint = section.Joint;
                SketchPoint p;
                if (view.Sharps.TryGetValue(joint, out p)) return p;
                if (!Activate(view)) return null;
                Line[] pair = section.Profiles[view];
                Sketch sketch = (Sketch)view.View.GetSketch();
                V local = Transform(view.At(joint.Sharp), (double[])sketch.ModelToSketchTransform.ArrayData, false).Plane;
                var before = Objects(sketch.GetSketchPoints2()).OfType<SketchPoint>().ToArray();
                foreach (SketchPoint prior in before)
                {
                    if (!Local(prior).Near(local)) continue;
                    if (BoundEdges(prior, pair) == 3) return view.Sharps[joint] = prior;
                    // Never alter or delete a pre-existing sketch point.
                    return null;
                }
                var ids = new HashSet<string>(before.Select(PointID));
                p = doc.SketchManager.CreatePoint(local.X, local.Y, 0);
                if (p == null) return null;
                bool mine = !before.Any(old => old == p);
                if (!mine) return null;
                bool retain = false;
                try
                {
                    if (ids.Contains(PointID(p))) { mine = false; return null; }
                    if (!Objects(sketch.GetSketchPoints2()).OfType<SketchPoint>().Any(q => PointID(q) == PointID(p))) return null;
                    if (!ConstrainIntersection(view, p, pair, local)) return null;
                    retain = true;
                    created.Add(p, section);
                    return view.Sharps[joint] = p;
                }
                finally
                {
                    doc.ClearSelection2(true);
                    if (!retain && mine) Remove(p);
                }
            }

            static bool BoundVertex(SketchPoint p, Vertex vertex)
            {
                foreach (SketchRelation r in Objects(p.GetRelations()).OfType<SketchRelation>())
                {
                    if (r.Suppressed || r.GetRelationType() != (int)swConstraintType_e.swConstraintType_COINCIDENT)
                        continue;
                    if (Objects(r.GetDefinitionEntities2()).OfType<Vertex>().Any(v => Point(v).Near(Point(vertex)))) return true;
                }
                return false;
            }

            // Extend the two true outside edges to the virtual corner with thin
            // associative lines, never a fixed pair of sheet-space coordinates.
            // Create these last so they cannot be selected as model boundaries.
            bool Extend(Frame view, Section section, int side, SketchPoint sharp)
            {
                Fold joint = section.Joint;
                V tangent = joint.Outer.Centre + joint.Outer.Sides[side].Radial * joint.Outer.Radius;
                Vertex vertex = null;
                foreach (Line l in view.Lines.Where(x => section.Rims[side].Any(x.Same)))
                {
                    if ((l.A - tangent).Without(joint.Outer.Axis).Length < Eps) vertex = l.Start;
                    if ((l.B - tangent).Without(joint.Outer.Axis).Length < Eps) vertex = l.End;
                    if (vertex != null) break;
                }
                if (vertex == null || !Activate(view)) return false;
                var sketch = (Sketch)view.View.GetSketch();
                V a = Local(sharp);
                V b = Transform(view.At(Point(vertex)), (double[])sketch.ModelToSketchTransform.ArrayData, false).Plane;
                if ((a - b).Length * view.Scale < .00015) return true;
                SketchSegment segment = null;
                bool verified = false;
                try
                {
                    SketchManager manager = doc.SketchManager;
                    // Avoid auto-merging either endpoint with an existing user
                    // point. Restore the transient insert mode before solving.
                    bool direct = manager.AddToDB;
                    try
                    {
                        manager.AddToDB = true;
                        segment = manager.CreateLine(a.X, a.Y, 0, b.X, b.Y, 0);
                    }
                    finally { manager.AddToDB = direct; }
                    if (segment == null) return false;
                    SketchLine line = (SketchLine)segment;
                    SketchPoint start = (SketchPoint)line.GetStartPoint2(), end = (SketchPoint)line.GetEndPoint2();
                    if (!ConstrainIntersection(view, start, section.Profiles[view], a)) return false;
                    if (!BoundVertex(end, vertex))
                    {
                        if (!Select(view, end, vertex)) return false;
                        doc.SketchAddConstraints("sgCOINCIDENT");
                    }
                    if (!BoundVertex(end, vertex) || !Local(start).Near(a) || !Local(end).Near(b) ||
                        BoundEdges(start, section.Profiles[view]) != 3) return false;
                    segment.Style = (int)swLineStyles_e.swLineCONTINUOUS;
                    segment.Width = (int)swLineWeights_e.swLW_THIN;
                    verified = true;
                    return true;
                }
                finally
                {
                    doc.ClearSelection2(true);
                    if (segment != null && !verified) Remove(segment);
                }
            }

            static bool Correct(DisplayDimension dd, int type, double expected)
            {
                if (!Live(dd)) return false;
                if (type == Angular) return dd.Type2 == Angular && Math.Abs(Value(dd) - expected) < AngleEps;
                return (dd.Type2 == Linear || dd.Type2 == type) && Math.Abs(Value(dd) - expected) < ValueEps;
            }

            internal bool Create(Frame view, object first, object second, int type, V at, double expected,
                Func<DisplayDimension, bool> validate = null)
            {
                if (first == null || second == null || !Select(view, first, second)) return false;
                DisplayDimension dd = null;
                bool keep = false;
                try
                {
                    int error = 0;
                    if (type == Angular)
                        dd = doc.Extension.AddSpecificDimension(at.X, at.Y, 0, type, ref error) as DisplayDimension;
                    else if (type == Horizontal)
                        dd = doc.AddHorizontalDimension2(at.X, at.Y, 0) as DisplayDimension;
                    else if (type == Vertical)
                        dd = doc.AddVerticalDimension2(at.X, at.Y, 0) as DisplayDimension;
                    else
                        dd = doc.AddDimension2(at.X, at.Y, 0) as DisplayDimension;
                    if (dd == null) return false;
                    string name = dd.GetNameForSelection();
                    if (view.Dims.Any(d => d == dd || (!String.IsNullOrEmpty(name) && d.GetNameForSelection() == name)))
                    {
                        keep = true;
                        return false;
                    }
                    if (type == Angular && dd.Type2 == Angular && !Correct(dd, type, expected))
                    {
                        double read = Value(dd);
                        doc.ClearSelection2(true);
                        Annotation a = (Annotation)dd.GetAnnotation();
                        if (a.Select3(false, null))
                        {
                            if (Math.Abs(read + expected - 2 * Math.PI) < AngleEps) dd.SupplementaryAngle();
                            else if (Math.Abs(read + expected - Math.PI) < AngleEps) dd.ExplementaryAngle();
                        }
                    }
                    if (error != 0 || !Correct(dd, type, expected) || (validate != null && !validate(dd))) return false;
                    if (type == Angular)
                    {
                        // GB/T 4458.4-2003, 4.3.3. Apply only to this newly
                        // created angle; leave the template and defaults alone.
                        try
                        {
                            int style = (int)swDisplayDimensionLeaderText_e.swBrokenLeaderHorizontalText;
                            if (dd.SetBrokenLeader2(false, style) != 0 || dd.GetBrokenLeader2() != style)
                                warn("成形内角数值已核对，请确认角度数字水平方向及尺寸线中断。");
                        }
                        catch (System.Runtime.InteropServices.COMException)
                        { warn("成形内角已关联，无法核实角度数字是否水平。"); }
                    }
                    if (first is SketchPoint) used.Add((SketchPoint)first);
                    if (second is SketchPoint) used.Add((SketchPoint)second);
                    keep = true;
                    view.Dims.Add(dd);
                    added++;
                    return true;
                }
                finally
                {
                    doc.ClearSelection2(true);
                    if (!keep && dd != null) Remove(dd);
                }
            }

            internal void Angle(Section section)
            {
                Fold joint = section.Joint;
                if (joint.Square) return;
                foreach (Frame view in views.Where(section.Profiles.ContainsKey))
                    if (view.Dims.Any(dd => ExistingAngle(view, section, dd))) { covered++; return; }
                foreach (Frame view in views.Where(section.Profiles.ContainsKey))
                {
                    Line[] pair = section.Profiles[view];
                    V middle = view.Dir(joint.Ray[0] + joint.Ray[1]).Plane.Unit();
                    double offset = Math.Max(.014, .007 + joint.Outer.Radius * view.Scale / Math.Sin(joint.Angle / 2));
                    V at = view.At(joint.Sharp) + middle * offset;
                    if (Create(view, pair[0], pair[1], Angular, at, joint.Angle) ||
                        Create(view, pair[1], pair[0], Angular, at, joint.Angle))
                    {
                        log(joint.Label + " · 已核对成形内夹角");
                        return;
                    }
                }
                warn(joint.Label + "，未能验证关联内夹角，请核对角度与补角。");
            }

            object Limit(Frame view, Section section, int index)
            {
                if (section.Joint.Square) return section.Profiles[view][1 - index];
                return Sharp(view, section);
            }

            static object FreeEnd(Frame v, Leg leg)
            {
                V normal = leg.From.Joint.Outer.Sides[leg.Side].Radial;
                Line other = v.Find(leg.Cap, normal);
                if (other != null) return other;
                double end = leg.End.Dot(leg.Dir);
                foreach (Line line in v.Lines.Where(l => leg.From.Rims[leg.Side].Any(l.Same)))
                {
                    Vertex p = line.At(end, leg.Dir);
                    if (p != null) return p;
                }
                return null;
            }

            bool SideLength(Leg leg)
            {
                Fold first = leg.From.Joint, second = leg.To.Joint;
                V axis = first.Outer.Axis;
                Contact a = first.Outer.Sides[1 - leg.Side], b = second.Outer.Sides[1 - leg.OtherSide];
                if (!axis.Parallel(second.Outer.Axis) || !a.Radial.Parallel(leg.Dir) ||
                    !b.Radial.Parallel(leg.Dir) || a.Radial.Dot(b.Radial) > 0) return false;
                double low = Math.Max(a.Low,b.Low), high = Math.Min(a.High,b.High);
                foreach (Frame v in views)
                {
                    V ray = v.Dir(leg.Dir), along = v.Dir(axis);
                    bool horizontal = Math.Abs(ray.Y) < DirEps;
                    if (Math.Abs(ray.Z) > DirEps || Math.Abs(along.Z) > DirEps ||
                        (!horizontal && Math.Abs(ray.X) > DirEps)) continue;
                    var left = v.Lines.Where(l => leg.From.Rims[1 - leg.Side].Any(l.Same));
                    var right = v.Lines.Where(l => leg.To.Rims[1 - leg.OtherSide].Any(l.Same)).ToList();
                    var pairs = from x in left from y in right
                        where SidePair(x, y, leg.Dir, axis, leg.Start, leg.End, low, high)
                        orderby (x.A - leg.Start).Without(axis).Length + (y.A - leg.End).Without(axis).Length
                        select new { X = x, Y = y };
                    foreach (var pair in pairs.Take(3))
                    {
                        V x = v.At(pair.X.A), y = v.At(pair.Y.A);
                        V x2 = v.At(pair.X.B), y2 = v.At(pair.Y.B);
                        V across = horizontal ? new V(0,1) : new V(1,0);
                        // Place the dimension on the side with shorter extension
                        // lines. This keeps a hem on the far end out of the way.
                        int k = horizontal ? 1 : 0;
                        double n = Math.Min(x.Dot(across), x2.Dot(across)) +
                                   Math.Min(y.Dot(across), y2.Dot(across)) - 2 * v.Bounds[k];
                        double p = 2 * v.Bounds[k + 2] - Math.Max(x.Dot(across), x2.Dot(across)) -
                                   Math.Max(y.Dot(across), y2.Dot(across));
                        V at = v.Label(horizontal, p < n - Eps, x, y, leg.Length);
                        int type = horizontal ? Horizontal : Vertical;
                        if (Create(v, pair.X, pair.Y, type, at, leg.Length, dd => ExistingLength(v,leg,dd)))
                        {
                            log(first.Label + " · " + v.View.GetName2() + " 已核对两外侧面的实体边，成形壁高 " +
                                Fmt(1000 * leg.Length) + " mm");
                            return true;
                        }
                    }
                }
                return false;
            }

            // On a narrow return the supporting straight edge may be invisible
            // while the two round ends are still exposed. Only the exact tangent
            // vertices on the OUTER skins, in the same transverse section, can
            // witness the outside length. Never dimension a centre or a chord.
            bool TangentLength(Leg leg)
            {
                V axis = leg.From.Joint.Outer.Axis;
                if (!leg.To.Joint.Outer.Axis.Parallel(axis)) return false;
                foreach (Frame v in views.Where(f => f.Along(axis)))
                {
                    V direction = v.Dir(leg.Dir);
                    bool horizontal = Math.Abs(direction.Y) < DirEps;
                    if (Math.Abs(direction.Z) > DirEps || (!horizontal && Math.Abs(direction.X) > DirEps)) continue;
                    List<ArcTip> first = v.Tangencies(leg.From,1-leg.Side);
                    List<ArcTip> last = v.Tangencies(leg.To,1-leg.OtherSide);
                    foreach (ArcTip a in first)
                    foreach (ArcTip b in last)
                    {
                        if (!TangentSpan(a.Point,b.Point,leg.Dir,leg.Start,leg.End)) continue;
                        V x = v.At(a.Point), y = v.At(b.Point);
                        int k = horizontal ? 1 : 0;
                        bool high = (horizontal ? x.Y + y.Y : x.X + y.X) > v.Bounds[k] + v.Bounds[k+2];
                        V at = v.Label(horizontal,high,x,y,leg.Length);
                        if (Create(v,a.Vertex,b.Vertex,horizontal ? Horizontal : Vertical,at,leg.Length,
                                   dd => ExistingLength(v,leg,dd)))
                        {
                            log(leg.From.Joint.Label + " · " + v.View.GetName2() + " 已核对同截面两处外圆角相切顶点，外边 " +
                                Fmt(leg.Length*1000) + " mm");
                            return true;
                        }
                    }
                }
                return false;
            }

            // A return lip is most legible in the main view when both its free cut
            // and its outside wall appear there as real parallel silhouettes.
            internal static bool FrontPair(Frame v,Leg l,out Line a,out Line b) {
                a=b=null;
                if(v==null||l.To!=null||!l.From.Joint.Square||l.Cap==null)return false;
                V ray=v.Dir(l.Dir),axis=l.From.Joint.Outer.Axis;
                if(Math.Abs(ray.Z)>DirEps||Math.Abs(v.Dir(axis).Z)>DirEps||
                    Math.Min(Math.Abs(ray.X),Math.Abs(ray.Y))>DirEps)return false;
                Func<Line,double,bool> station=(x,p)=>(x.B-x.A).Unit().Parallel(axis)&&
                    Math.Abs(x.A.Dot(l.Dir)-p)<Eps&&Math.Abs(x.B.Dot(l.Dir)-p)<Eps;
                foreach(var y in v.Lines.Where(x=>station(x,l.End.Dot(l.Dir))&&l.Cap.Any(x.Same)))
                foreach(var x in v.Lines.Where(z=>station(z,l.Start.Dot(l.Dir))&&l.From.Rims[1-l.Side].Any(z.Same))){
                    if(Math.Min(Math.Max(x.A.Dot(axis),x.B.Dot(axis)),Math.Max(y.A.Dot(axis),y.B.Dot(axis)))-
                       Math.Max(Math.Min(x.A.Dot(axis),x.B.Dot(axis)),Math.Min(y.A.Dot(axis),y.B.Dot(axis)))<Eps)continue;
                    a=x;b=y;return true;
                }
                return false;
            }
            internal static bool Simple(DisplayDimension d){
                return d.GetNameForSelection().StartsWith("RD",StringComparison.OrdinalIgnoreCase)&&!d.GetOverride()&&
                  !d.ShowParenthesis&&d.ShowDimensionValue&&d.GetDimension2(0).GetToleranceType()==0&&
                  Enumerable.Range(1,4).All(i=>String.IsNullOrWhiteSpace(d.GetText(i)));
            }
            bool Front(Leg l,Frame oldView=null,DisplayDimension old=null){
                Frame v=views.FirstOrDefault();Line a,b;
                if(!FrontPair(v,l,out a,out b))return false;
                V x=v.At(a.A),y=v.At(b.A);
                bool h=Math.Abs(v.Dir(l.Dir).Y)<DirEps;int k=h?1:0;
                V near=v.At(b.B);
                bool high=(h?y.Y+near.Y:y.X+near.X)>=v.Bounds[k]+v.Bounds[k+2]-Eps;
                // Put local widths opposite the long overall dimension.
                if(v.Dims.Any(dd=>Math.Abs(Value(dd)-((h?v.Bounds[2]-v.Bounds[0]:v.Bounds[3]-v.Bounds[1])/v.Scale))<ValueEps))high=true;
                if(!Create(v,a,b,h?Horizontal:Vertical,v.Label(h,high,x,y,l.Length),l.Length,d=>ExistingLength(v,l,d)))return false;
                if(old!=null){oldView.Dims.Remove(old);Remove(old);}
                log("主视图已关联折边 "+Fmt(l.Length*1000)+" mm");
                return true;
            }
            internal bool Length(Leg leg)
            {
                foreach (Frame v in views)
                {
                    var existing=v.Dims.FirstOrDefault(d=>ExistingLength(v,leg,d));
                    if(existing==null)continue;
                    if(v!=views[0]&&Simple(existing)&&Front(leg,v,existing))return true;
                    covered++;
                    log(leg.From.Joint.Label + " · 既有尺寸已覆盖外边 " + Fmt(1000 * leg.Length) + " mm");
                    return true;
                }
                if(Front(leg))return true;
                foreach (Frame v in views.Where(leg.From.Profiles.ContainsKey))
                {
                    if (leg.To != null && !leg.To.Profiles.ContainsKey(v)) continue;
                    V direction = v.Dir(leg.Dir).Plane.Unit();
                    V normal = v.Dir(leg.From.Joint.Outer.Sides[leg.Side].Radial).Plane.Unit();
                    V start = v.At(leg.Start), finish = v.At(leg.End);
                    int type = Math.Abs(direction.Y) < DirEps ? Horizontal :
                               Math.Abs(direction.X) < DirEps ? Vertical : Linear;
                    if (type == Linear && !(finish - start).Unit().Parallel(direction) &&
                        !leg.From.Joint.Square && leg.To != null && !leg.To.Joint.Square) continue;
                    V at = type == Horizontal ? v.Label(true, normal.Y > 0, start, finish, leg.Length) :
                           type == Vertical ? v.Label(false, normal.X > 0, start, finish, leg.Length) :
                           v.Oblique(start, finish, normal);
                    object first = Limit(v, leg.From, leg.Side);
                    if (first == null) continue;
                    object second = leg.To == null ? FreeEnd(v, leg) : Limit(v, leg.To, leg.OtherSide);
                    if (second != null && Create(v, first, second, type, at, leg.Length,dd=>ExistingLength(v,leg,dd)))
                    {
                        log(leg.From.Joint.Label + " · 已核对外边 " + Fmt(1000 * leg.Length) + " mm");
                        return true;
                    }
                }
                return NeedsSideWitnesses(leg) && (SideLength(leg) || TangentLength(leg));
            }

            internal void Finish()
            {
                try
                {
                    foreach (SketchPoint p in created.Keys.Where(p => !used.Contains(p))) Remove(p);
                    foreach (Frame v in views)
                    foreach (var item in v.Sharps)
                    {
                        SketchPoint p = item.Value;
                        if (!used.Contains(p) || !created.ContainsKey(p)) continue;
                        Section section = created[p];
                        int linked = 0;
                        for (int i = 0; i < 2; i++)
                        {
                            try { if (Extend(v, section, i, p)) linked++; }
                            catch (UndoFailed) { throw; }
                            catch (System.Runtime.InteropServices.COMException) { }
                        }
                        if (linked == 2) log(section.Joint.Label + " · 外虚交点与两侧轮廓延长线已关联");
                        else warn(section.Joint.Label + "，外虚交点尺寸已关联，轮廓延长线请复核。");
                    }
                    log("折弯核查 · 新建 " + added + " 项，既有尺寸覆盖 " + covered + " 项");
                }
                finally
                {
                    doc.ClearSelection2(true);
                    drawing.ActivateView(restoreView);
                }
            }
        }

        static List<Fold> Identify(Body2 body, double t, Action<string> warn)
        {
            var skins = new List<Skin>();
            int failed = 0;
            foreach (Face2 face in Objects(body.GetFaces()).OfType<Face2>())
            {
                try
                {
                    Skin s = Cylinder(face);
                    if (s == null) continue;
                    ReadContacts(s);
                    if (s.Sides.Count > 0 || NativeBend(s.Feature)) skins.Add(s);
                }
                catch (System.Runtime.InteropServices.COMException) { failed++; }
            }
            if (failed != 0) warn("有 " + failed + " 个面的几何读取失败，请核查是否遗漏折弯。");
            var result = new List<Fold>();
            var visited = new HashSet<Skin>();
            foreach (Skin skin in skins.OrderByDescending(s => s.Radius))
            {
                if (visited.Contains(skin)) continue;
                Skin match = skins.FirstOrDefault(other => !visited.Contains(other) &&
                    other.Radius < skin.Radius && Pair(skin, other, t));
                if (match == null)
                {
                    if (NativeBend(skin.Feature) || ((skin.Feature == "EdgeFlange" || skin.Feature == "SMMiteredFlange") &&
                        skin.Sides.Count == 2 && skin.Sides.Any(x => x.High - x.Low > t + Eps)))
                        warn("原生折弯特征 " + skin.Feature + " 未找到同轴、相差板厚的成对曲面，请复核。");
                    continue;
                }
                visited.Add(skin); visited.Add(match);
                Fold f = Resolve(skin, match, t);
                if (f == null)
                {
                    warn("存在卷边、闭合折弯或超出常规角度的成形面，未能确定唯一外虚交点。");
                    continue;
                }
                f.Number = result.Count + 1;
                result.Add(f);
            }
            return result;
        }

        // Test the two measured extreme stations, not just the envelope size.
        // A formed corner can have its maximum on the arc or on the inner side
        // of a cut end. The imaginary sharp itself is never a material extreme.
        internal static bool ObliqueEnvelope(Fold fold, double[] lengths, V axis, double min, double max)
        {
            if (fold.Square || Math.Abs(axis.Dot(fold.Outer.Axis)) > DirEps) return false;
            V n = fold.Outer.Sides[0].Radial, m = fold.Outer.Sides[1].Radial;
            V bisector = (n + m).Unit();
            double tangent = fold.Outer.Radius / Math.Tan(fold.Angle / 2);
            double t = fold.Outer.Radius - fold.Inner.Radius;
            var stations = new List<double>();
            for (int i = 0; i < 2; i++)
            {
                if (!(lengths[i] > tangent + Eps)) return false;
                V end = fold.Sharp + fold.Ray[i] * lengths[i];
                V outward = fold.Outer.Sides[i].Radial;
                stations.Add(end.Dot(axis));
                stations.Add((end - outward * t).Dot(axis));
                if (axis.Parallel(fold.Ray[i]) &&
                    SameSpan(fold.Sharp.Dot(axis), end.Dot(axis), min, max, Eps)) return false;
                foreach (Skin s in new[] { fold.Outer, fold.Inner })
                {
                    stations.Add((s.Centre + outward * s.Radius).Dot(axis));
                    V extremum = i == 0 ? axis : axis * -1;
                    if (extremum.Dot(bisector) >= n.Dot(bisector) - 1e-10)
                        stations.Add((s.Centre + extremum * s.Radius).Dot(axis));
                }
            }
            return SameSpan(stations.Min(), stations.Max(), min, max, Eps);
        }

        internal static bool ZEnvelope(Fold a, int i, double la, Fold b, int j, double lb,
            V axis, double min, double max)
        {
            if (!a.Square || !b.Square || !a.Outer.Axis.Parallel(b.Outer.Axis) ||
                !axis.Parallel(a.Ray[i]) || (a.Ray[i] + b.Ray[j]).Length > DirEps ||
                (a.Ray[1-i] + b.Ray[1-j]).Length > DirEps ||
                !(la > a.Outer.Radius + Eps && lb > b.Outer.Radius + Eps)) return false;
            // In a Z the outer planes of the web lie one gauge apart. A U
            // instead has both free rays pointing the same way.
            double t = a.Outer.Radius - a.Inner.Radius;
            if (Math.Abs((b.Sharp - a.Sharp).Dot(a.Ray[i]) - t) > Eps ||
                (b.Sharp - a.Sharp).Dot(a.Ray[1-i]) <= a.Outer.Radius + b.Inner.Radius + Eps) return false;
            double p = (a.Sharp + a.Ray[i] * la).Dot(axis);
            double q = (b.Sharp + b.Ray[j] * lb).Dot(axis);
            return SameSpan(p, q, min, max, Eps) && Math.Abs(max - min - (la + lb - t)) < Eps;
        }

        // A channel with two outward returns contains a Z on each side.
        // Each return starts one material thickness inside the end of the web.
        // Do not use the arithmetic sum alone: a tab could determine one of the
        // actual support planes, or an unrelated flange could have the same size.
        internal static bool ReturnedEnvelope(Fold left, int i, Fold right, int j,
            Fold a, int ia, double la, Fold b, int ib, double lb, V axis, double min, double max)
        {
            V across = left.Ray[i], web = right.Sharp - left.Sharp;
            if (!left.Outer.Axis.Parallel(right.Outer.Axis) || !axis.Parallel(across) ||
                (across + right.Ray[j]).Length > DirEps ||
                (left.Ray[1-i] - right.Ray[1-j]).Length > DirEps ||
                web.Without(left.Outer.Axis).Without(across).Length > Eps) return false;
            double width = web.Dot(across), gauge = left.Outer.Radius - left.Inner.Radius;
            if (!(width > left.Outer.Radius + right.Outer.Radius + Eps && gauge > Eps) ||
                new[] { right, a, b }.Any(f => Math.Abs(f.Outer.Radius - f.Inner.Radius - gauge) > Eps)) return false;
            double lo = (a.Sharp + a.Ray[ia] * la).Dot(axis), hi = (b.Sharp + b.Ray[ib] * lb).Dot(axis);
            double start = left.Sharp.Dot(axis), end = right.Sharp.Dot(axis);
            return SameSpan(lo, hi, min, max, Eps) &&
                ZEnvelope(left, i, width, a, ia, la, axis, Math.Min(lo, end), Math.Max(lo, end)) &&
                ZEnvelope(right, j, width, b, ib, lb, axis, Math.Min(hi, start), Math.Max(hi, start));
        }

        static bool ReturnedEnvelope(List<Section> sections, V axis, double min, double max)
        {
            // Traverse actual tangent contacts recovered by DescribeEnd. Two
            // independent chains in orthogonal planes can coexist on one part.
            foreach (Section left in sections)
            for (int i = 0; i < 2; ++i)
            {
                Leg web = left.Ends[i], sideA = left.Ends[1-i];
                if (web == null || web.To == null || !axis.Parallel(web.Dir) || sideA == null || sideA.To == null) continue;
                Section right = web.To;
                Leg sideB = right.Ends[1-web.OtherSide];
                if (sideB == null || sideB.To == null || sideA.To == sideB.To) continue;
                Leg a = sideA.To.Ends[1-sideA.OtherSide], b = sideB.To.Ends[1-sideB.OtherSide];
                if (a == null || b == null || a.To != null || b.To != null || a.Cap == null || b.Cap == null) continue;
                if (ReturnedEnvelope(left.Joint, i, right.Joint, web.OtherSide, a.From.Joint, a.Side, a.Length,
                    b.From.Joint, b.Side, b.Length, axis, min, max)) return true;
            }
            return false;
        }

        // Geometry-only eligibility. Caller still checks actual dimension
        // coverage and only changes the display of its own overall dimensions.
        internal static bool IsDerivedEnvelope(ModelDoc2 source, double thicknessMm, double[] worldAxis)
        {
            if (source == null || worldAxis == null || worldAxis.Length < 3 ||
                !(thicknessMm > 0) || Double.IsInfinity(thicknessMm)) return false;
            try
            {
                if (source.GetType() != (int)swDocumentTypes_e.swDocPART ||
                    source.GetBendState() == (int)swSMBendState_e.swSMBendStateFlattened) return false;
                Body2[] bodies = Objects(((PartDoc)source).GetBodies2((int)swBodyType_e.swSolidBody, false))
                                    .OfType<Body2>().ToArray();
                if (bodies.Length != 1 || !bodies[0].IsSheetMetal()) return false;
                Body2 body = bodies[0];
                bool incomplete = false;
                var folds = Identify(body, thicknessMm / 1000, delegate { incomplete = true; });
                if (incomplete || folds.Count < 1) return false;
                V axis = new V(worldAxis).Unit();
                if (folds.Count > 2)
                {
                    folds = folds.Where(f => f.Square && Math.Abs(axis.Dot(f.Outer.Axis)) <= DirEps &&
                        f.Ray.Any(axis.Parallel)).ToList();
                    if (folds.Count < 4) return false;
                }
                else if (folds.Any(f => f.Square != (folds.Count == 2) ||
                    Math.Abs(axis.Dot(f.Outer.Axis)) > DirEps)) return false;
                double x, y, z;
                if (!body.GetExtremePoint(axis.X, axis.Y, axis.Z, out x, out y, out z)) return false;
                double max = new V(x, y, z).Dot(axis);
                if (!body.GetExtremePoint(-axis.X, -axis.Y, -axis.Z, out x, out y, out z)) return false;
                double min = new V(x, y, z).Dot(axis);
                var sections = folds.Select(f => new Section(f, new Frame[0])).ToList();
                GroupSections(sections, delegate { });
                if (folds.Count >= 4) return ReturnedEnvelope(sections, axis, min, max);
                if (sections.SelectMany(s => s.Ends).Any(l => l == null || !(l.Length > Eps))) return false;
                if (folds.Count == 1)
                    return ObliqueEnvelope(folds[0], sections[0].Ends.Select(l => l.Length).ToArray(), axis, min, max);
                Leg[] free = sections.SelectMany(s => s.Ends).Where(l => l.To == null).ToArray();
                if (free.Length != 2 || free[0].From == free[1].From) return false;
                return ZEnvelope(folds[0], free[0].Side, free[0].Length,
                                 folds[1], free[1].Side, free[1].Length, axis, min, max);
            }
            catch (System.Runtime.InteropServices.COMException) { return false; }
            catch (InvalidOperationException) { return false; }
        }

        public static void Apply(ModelDoc2 source, ModelDoc2 drawing, View[] orthos,
            double thicknessMm, Action<string> log, Action<string> warn)
        {
            Run(source, drawing, orthos, thicknessMm, log, warn, true);
        }

        // Recreate the expected set from the current folded model. No selection,
        // sketch edits, or dimension creation are performed during this review.
        public static void Review(ModelDoc2 source, ModelDoc2 drawing, View[] orthos,
            double thicknessMm, Action<string> log, Action<string> warn, Action<int,int,int,int> counts=null)
        {
            Run(source, drawing, orthos, thicknessMm, log, warn, false, counts);
        }

        static void Verify(List<Section> sections, List<Frame> views,
            Action<string> log, Action<string> warn, Action<int,int> checkedItems)
        {
            var measured = new HashSet<string>();
            int linked = 0, expected = 0;
            foreach (Section s in sections.Where(x => x.Representative == x))
            {
                Fold fold = s.Joint;
                if (s.Profiles.Count == 0)
                {
                    warn(fold.Label + "，缺少两侧轮廓均可见的轴向真形视图。");
                    continue;
                }
                if (!fold.Square)
                {
                    expected++;
                    if (s.Profiles.Keys.Any(v => v.Dims.Any(d => ExistingAngle(v, s, d)))) linked++;
                    else warn(fold.Label + "，未找到数值及关联正确的内夹角。");
                }
                for (int i = 0; i < 2; i++)
                {
                    Leg leg = s.Ends[i];
                    string label = fold.Label + "，第 " + (i + 1) + " 侧";
                    if (leg == null || !(leg.Length > Eps))
                    {
                        warn(label + "未能确定唯一端面或相邻折弯，请复核外边。");
                        continue;
                    }
                    if (leg.To != null)
                    {
                        int n = leg.To.Representative.Joint.Number;
                        if (!measured.Add(Math.Min(fold.Number, n) + "/" + Math.Max(fold.Number, n))) continue;
                    }
                    expected++;
                    if (views.Any(v => v.Dims.Any(dd => ExistingLength(v, leg, dd)))) {
                        linked++;Line a,b;var front=views.FirstOrDefault();
                        if(Writer.FrontPair(front,leg,out a,out b)&&!front.Dims.Any(dd=>ExistingLength(front,leg,dd))&&
                            views.Skip(1).Any(v=>v.Dims.Any(dd=>ExistingLength(v,leg,dd)&&Writer.Simple(dd))))
                            warn("折边可移至主视图 · "+label);
                    }
                    else warn(OtherWall(leg,sections,views) ??
                              (label + "未找到与外边 " + Fmt(1000 * leg.Length) + " mm 对应的有效关联尺寸。"));
                }
            }
            if(checkedItems!=null)checkedItems(linked,expected);
            log("折弯复核 · 已验证 " + linked + "/" + expected + " 项可判定的外边与成形内角");
        }

        static void Run(ModelDoc2 source, ModelDoc2 drawing, View[] orthos,
            double thicknessMm, Action<string> log, Action<string> warn, bool write, Action<int,int,int,int> counts=null)
        {
            if (log == null) log = delegate { };
            if (warn == null) warn = log;
            if (source == null || source.GetType() != (int)swDocumentTypes_e.swDocPART) return;
            var bodies = Objects(((PartDoc)source).GetBodies2((int)swBodyType_e.swSolidBody, false)).OfType<Body2>().ToArray();
            if (!bodies.Any(b => b.IsSheetMetal())) return;
            if (bodies.Length != 1) { warn("多实体钣金不自动推断折弯外边，请分实体复核。"); return; }
            if (drawing == null || drawing.GetType() != (int)swDocumentTypes_e.swDocDRAWING)
                throw new ArgumentException("折弯标注的目标必须是工程图。");
            if (!(thicknessMm > 0) || Double.IsInfinity(thicknessMm))
            { warn("无法核实板厚，已跳过折弯外边与成形角度。"); return; }
            if (source.GetBendState() == (int)swSMBendState_e.swSMBendStateFlattened)
            { warn("当前配置为展开状态，已跳过折弯标注。"); return; }
            var folds = Identify(bodies[0], thicknessMm / 1000, warn);
            int oblique=folds.Count(f => !f.Square);
            if(counts!=null)counts(folds.Count,oblique,-1,-1);
            log("成形件 · 已识别 " + folds.Count + " 道折弯，其中 " + oblique + " 道非直角");
            if (folds.Count == 0) return;
            var frames = new List<Frame>();
            string path = source.GetPathName(), config = source.ConfigurationManager.ActiveConfiguration.Name;
            foreach (View view in orthos ?? new View[0])
            {
                if (view == null || view.Type == 1) continue;
                try
                {
                    ModelDoc2 model = view.ReferencedDocument;
                    string referenced = view.ReferencedConfiguration;
                    if (view.IsFlatPatternView() || (model != null && !String.Equals(model.GetPathName(), path, StringComparison.OrdinalIgnoreCase)) ||
                        (!String.IsNullOrEmpty(referenced) && !String.Equals(referenced, config, StringComparison.OrdinalIgnoreCase)))
                    {
                        warn(view.GetName2() + " 与当前成形配置不符，未用作折弯尺寸依据。");
                        continue;
                    }
                    frames.Add(new Frame(view, bodies[0]));
                }
                catch (Exception ex) { warn("无法读取正投影视图的可见轮廓及已有标注，" + ex.Message); }
            }
            var sections = new List<Section>();
            foreach (Fold fold in folds)
            {
                try { sections.Add(new Section(fold, frames)); }
                catch (Exception ex) { warn(fold.Label + "，无法读取折弯两侧的边界，" + ex.Message); }
            }
            GroupSections(sections, log);
            if (!write)
            {
                try { Verify(sections, frames, log, warn, (got,expected)=>{if(counts!=null)counts(folds.Count,oblique,got,expected);}); }
                catch (Exception ex) { warn("折弯尺寸复查未能完成，" + ex.Message); }
                CheckFingers(sections, frames, drawing, null, log, warn);
                return;
            }
            var writer = new Writer(drawing, frames, log, warn);
            var done = new List<Leg>();
            var pending = new List<Leg>();
            try
            {
                foreach (Section s in sections.Where(x => x.Representative == x))
                {
                    if (s.Profiles.Count == 0)
                    {
                        warn(s.Joint.Label + "，未找到沿折弯轴且两侧外轮廓可见的真形视图，请核对外边" +
                            (s.Joint.Square ? "。" : "与内夹角。"));
                        continue;
                    }
                    try { writer.Angle(s); }
                    catch (UndoFailed) { throw; }
                    catch (Exception ex) { warn(s.Joint.Label + "，内夹角需复核，" + ex.Message); }
                    for (int side = 0; side < 2; side++)
                    {
                        if (done.Any(l => l.To != null && l.To.Representative == s &&
                            (l.Dir + s.Joint.Ray[side]).Length < DirEps)) continue;
                        try
                        {
                            Leg leg = s.Ends[side];
                            if (leg == null || !(leg.Length > Eps))
                            {
                                warn(s.Joint.Label + "，第 " + (side + 1) + " 侧未能确定唯一端面或相邻折弯，请复核外边长度。");
                                continue;
                            }
                            if (writer.Length(leg)) done.Add(leg);
                            else pending.Add(leg);
                        }
                        catch (UndoFailed) { throw; }
                        catch (Exception ex) { warn(s.Joint.Label + "，第 " + (side + 1) + " 侧外边需复核，" + ex.Message); }
                    }
                }
                foreach (Leg leg in pending)
                {
                    if (leg.To != null && done.Any(l => l.To != null && l.To.Representative == leg.From.Representative &&
                        leg.To.Representative == l.From.Representative && (l.Dir + leg.Dir).Length < DirEps)) continue;
                    if (leg.To != null && pending.Any(l => l.To != null && l.To.Representative == leg.From.Representative &&
                        leg.To.Representative == l.From.Representative && l.From.Joint.Number < leg.From.Joint.Number)) continue;
                    warn(OtherWall(leg,sections,frames) ??
                         (leg.From.Joint.Label + "，第 " + (leg.Side + 1) + " 侧外边 " + Fmt(1000 * leg.Length) +
                         " mm 未能验证关联边或虚交点，请复核。"));
                }
                CheckFingers(sections, frames, drawing, writer, log, warn);
            }
            finally { writer.Finish(); }
        }
    }
}
