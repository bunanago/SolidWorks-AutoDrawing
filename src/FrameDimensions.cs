using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
#if !FRAME_RULES_ONLY
using System.Runtime.InteropServices;
using SolidWorks.Interop.sldworks;
#endif

namespace SwDesk
{
    // Recover common model-space intervals from orthographic drawing views. All lengths
    // here are in metres, measured from the assembly minimum on the respective axis.
    internal static class FrameRules
    {
        internal const double Eps = 1e-6;

        internal sealed class Member
        {
            internal readonly string Name;
            internal readonly double[] Lo = { double.NaN, double.NaN, double.NaN };
            internal readonly double[] Hi = { double.NaN, double.NaN, double.NaN };

            internal Member(string name) { Name = name; }

            internal bool Include(int axis, bool positive, double origin, double far,
                double first, double last, double scale)
            {
                if (axis < 0 || axis > 2 || !(scale > 0) || double.IsInfinity(scale) ||
                    !(far > origin) || double.IsInfinity(far-origin) || !(last > first)) return false;
                double low = (positive ? first - origin : far - last) / scale;
                double high = (positive ? last - origin : far - first) / scale;
                if (Double.IsInfinity(low) || Double.IsInfinity(high) || !(high > low) ||
                    low < -Eps || high > (far - origin) / scale + Eps) return false;
                if (!double.IsNaN(Lo[axis]))
                    return Math.Abs(Lo[axis] - low) <= Eps && Math.Abs(Hi[axis] - high) <= Eps;
                Lo[axis] = low; Hi[axis] = high;
                return true;
            }

            internal bool Complete { get { return Lo.All(v => !double.IsNaN(v)) && Hi.All(v => !double.IsNaN(v)); } }
        }

        internal sealed class Measure
        {
            internal string First, Second;
            internal int Axis, ContactAxis;
            internal double Start, End, Contact;
            internal bool Reference;
            internal readonly List<Measure> Alternatives = new List<Measure>();
            internal double Value { get { return End - Start; } }
            internal string Id
            {
                get { return String.Format(CultureInfo.InvariantCulture, "frame|{0}|{1:F6}|{2:F6}", Axis, Start, End); }
            }
        }

        private static double Common(Member a, Member b, int i)
        {
            return Math.Min(a.Hi[i], b.Hi[i]) - Math.Max(a.Lo[i], b.Lo[i]);
        }

        // Line/point contacts and intersecting boxes are not sufficient evidence of a weld seat.
        private static int ContactAxis(Member a, Member b)
        {
            int contact = -1;
            for (int i = 0; i < 3; ++i)
            {
                double overlap = Common(a, b, i);
                if (overlap < -Eps) return -1;
                if (overlap > Eps) continue;
                if (contact >= 0) return -1;
                contact = i;
            }
            return contact;
        }

        private static void Add(List<Measure> list, Member a, Member b, int axis, double first, double last,
            int jointAxis, double joint)
        {
            if (Math.Abs(last - first) <= Eps) return;
            Measure m = new Measure {
                First = first < last ? a.Name : b.Name, Second = first < last ? b.Name : a.Name,
                Axis = axis, Start = Math.Min(first, last), End = Math.Max(first, last),
                ContactAxis = jointAxis, Contact = joint, Reference = jointAxis < 0
            };
            Measure same = list.FirstOrDefault(d => d.Axis == axis && Math.Abs(d.Start-m.Start) <= Eps &&
                Math.Abs(d.End-m.End) <= Eps);
            // Coincident stations can have several valid pairs of witnesses. Keep these
            // in case a nearer member hides the first pair in the side view. Do not let
            // optional opening geometry stand in for a required locating dimension.
            if (same == null) list.Add(m);
            else if (same.Reference == m.Reference) same.Alternatives.Add(m);
        }

        internal static List<Measure> Plan(IList<Member> parts, out int isolated)
        {
            var plan = new List<Measure>();
            isolated = 0;
            if (parts.Count < 2 || parts.Any(p => !p.Complete)) return plan;
            var neighbours = parts.Select(p => new HashSet<int>()).ToArray();
            double[] size = Enumerable.Range(0,3).Select(d => parts.Max(p => p.Hi[d])).ToArray();
            for (int i = 0; i < parts.Count; ++i)
                for (int j = i+1; j < parts.Count; ++j)
                {
                    Member a = parts[i], b = parts[j];
                    int joint = ContactAxis(a, b);
                    if (joint < 0) continue;
                    neighbours[i].Add(j);
                    neighbours[j].Add(i);
                    for (int k = 0; k < 3; ++k)
                    {
                        if (k == joint) continue;
                        double low = Math.Abs(a.Lo[k] - b.Lo[k]), high = Math.Abs(a.Hi[k] - b.Hi[k]);
                        // Flush edges provide the location. Measuring the other side would
                        // simply repeat a derived stock size. For insets choose one datum.
                        if (Math.Min(low, high) <= Eps) continue;
                        bool left = low <= high + Eps;
                        Add(plan, a, b, k, left ? a.Lo[k] : a.Hi[k], left ? b.Lo[k] : b.Hi[k],
                            joint, Math.Max(a.Lo[joint], b.Lo[joint]));
                    }
                }
            isolated = neighbours.Count(n => n.Count == 0);

            // An opening is optional reference information. Both sides must reach opposing
            // outside boundaries, have a common connecting member, and overlap in depth.
            for (int k = 0; k < 3; ++k)
                for (int i = 0; i < parts.Count; ++i)
                {
                    Member a = parts[i];
                    if (a.Lo[k] > Eps || a.Hi[k] >= size[k]-Eps) continue;
                    for (int j = 0; j < parts.Count; ++j)
                    {
                        Member b = parts[j];
                        if (b.Hi[k] < size[k]-Eps || b.Lo[k] <= a.Hi[k]+Eps) continue;
                        if (Common(a,b,(k+1)%3) <= Eps || Common(a,b,(k+2)%3) <= Eps) continue;
                        if (!neighbours[i].Any(n => neighbours[j].Contains(n) &&
                            parts[n].Lo[k] <= a.Hi[k]+Eps && parts[n].Hi[k] >= b.Lo[k]-Eps)) continue;
                        Add(plan, a, b, k, a.Hi[k], b.Lo[k], -1, 0);
                    }
                }
            return plan;
        }

        internal static bool Joins(double a0, double a1, double b0, double b1, double joint, double tol)
        {
            return (Math.Abs(Math.Max(a0,a1)-joint) <= tol && Math.Abs(Math.Min(b0,b1)-joint) <= tol) ||
                   (Math.Abs(Math.Max(b0,b1)-joint) <= tol && Math.Abs(Math.Min(a0,a1)-joint) <= tol);
        }
    }

#if !FRAME_RULES_ONLY
    internal static class FrameDimensions
    {
        private sealed class AxisView
        {
            internal Profile View;
            internal int Axis, Across;
            internal bool Horizontal, Forward, Up;
            internal Box? Isometric;
            internal double Project(double metres, bool across)
            {
                bool horizontal = across ? !Horizontal : Horizontal;
                bool increasing = across ? Up : Forward;
                Box box = View.Physical;
                return increasing ? (horizontal ? box.L : box.B) + metres*View.S :
                                    (horizontal ? box.R : box.T) - metres*View.S;
            }
        }

        private sealed class Candidate
        {
            internal AxisView Plane;
            internal Seg A, B;
            internal bool High;
            internal double Score;
            internal P Text;
        }

        private static int Axis(P v)
        {
            if (Math.Abs(v.X) > 1 - 1e-10) return 0;
            if (Math.Abs(v.Y) > 1 - 1e-10) return 1;
            if (Math.Abs(v.Z) > 1 - 1e-10) return 2;
            return -1;
        }

        private static bool Geometry(Maker m, List<AxisView> views, List<FrameRules.Member> members)
        {
            var found = new Dictionary<string,FrameRules.Member>(StringComparer.OrdinalIgnoreCase);
            Box? iso = m.Page.Iso == null ? (Box?)null : new Box(m.Page.Iso).Grow(.003);
            foreach (Profile p in m.Profiles)
            {
                if (!p.Measured || p.ComponentBounds.Count == 0 || Axis(p.XDir) < 0 || Axis(p.YDir) < 0) continue;
                foreach (bool horizontal in new[] { true, false })
                {
                    P dir = horizontal ? p.XDir : p.YDir, other = horizontal ? p.YDir : p.XDir;
                    var v = new AxisView { View = p, Axis = Axis(dir), Across = Axis(other), Isometric = iso,
                        Horizontal = horizontal, Forward = dir.X+dir.Y+dir.Z > 0, Up = other.X+other.Y+other.Z > 0 };
                    views.Add(v);
                    foreach (var pair in p.ComponentBounds)
                    {
                        FrameRules.Member part;
                        if (!found.TryGetValue(pair.Key, out part))
                        {
                            part = new FrameRules.Member(pair.Key);
                            found.Add(pair.Key, part);
                        }
                        Box b = pair.Value, a = p.Physical;
                        if (!part.Include(v.Axis, v.Forward, horizontal ? a.L : a.B, horizontal ? a.R : a.T,
                            horizontal ? b.L : b.B, horizontal ? b.R : b.T, p.S)) return false;
                    }
                }
            }
            members.AddRange(found.Values.OrderBy(c => c.Name, StringComparer.OrdinalIgnoreCase));
            return members.Count > 0 && members.All(c => c.Complete);
        }

        private static IEnumerable<Seg> Edges(AxisView v, string name, double pos, double tol)
        {
            return v.View.Edges.Where(e => String.Equals(e.ComponentName, name, StringComparison.OrdinalIgnoreCase)
                && e.Flat(v.Horizontal) && Math.Abs(e.A.At(v.Horizontal)-pos) <= tol
                && Math.Abs(e.A.Z-e.B.Z) <= tol).OrderByDescending(e => e.Len);
        }

        private static bool Opening(AxisView v, FrameRules.Measure target, double a, double b,
            double lo, double hi, double tol)
        {
            if (hi - lo <= tol) return false;
            double test = (lo+hi)/2;
            // Do not span a third post or a rail hiding the opening in a projected view.
            foreach (var p in v.View.ComponentBounds)
            {
                if (p.Key == target.First || p.Key == target.Second) continue;
                Box box = p.Value;
                double start = v.Horizontal ? box.L : box.B, stop = v.Horizontal ? box.R : box.T;
                double lower = v.Horizontal ? box.B : box.L, upper = v.Horizontal ? box.T : box.R;
                if (start < Math.Max(a,b)-tol && stop > Math.Min(a,b)+tol && lower < test+tol && upper > test-tol)
                    return false;
            }
            return true;
        }

        private static bool Room(Maker maker, AxisView v, P text, double length)
        {
            double w = v.Horizontal ? length : .006, h = v.Horizontal ? .006 : length;
            Box box = new Box(text.X-w/2, text.Y-h/2, text.X+w/2, text.Y+h/2);
            Page page = maker.Page;
            if (!box.Inside(page.Bounds) || box.Overlaps(page.Title.Grow(.002))) return false;
            if (v.Isometric.HasValue && box.Overlaps(v.Isometric.Value)) return false;
            if (page.TableWidth > 0 && box.Overlaps(new Box(page.TableRight-page.TableWidth, page.TableTop-page.TableHeight,
                page.TableRight,page.TableTop).Grow(.002))) return false;
            return !maker.Profiles.Any(other => other != v.View && other.Outline.Grow(.003).Overlaps(box));
        }

        private static IEnumerable<Candidate> Candidates(Maker maker, AxisView v, FrameRules.Measure target)
        {
            if (target.Axis != v.Axis || (!target.Reference && target.ContactAxis != v.Across)) yield break;
            Profile p = v.View;
            bool h = v.Horizontal;
            double tol = Math.Max(1e-8, p.S*FrameRules.Eps);
            double a = v.Project(target.Start,false), b = v.Project(target.End,false);
            double joint = v.Project(target.Contact,true);
            if (Math.Abs(b-a) <= 1e-7) yield break;
            double length = .006 + .0024*(Sw.F(target.Value*1000).Length + (target.Reference ? 2 : 0));
            double middle = (a+b)/2;
            var first = Edges(v,target.First,a,tol).Take(8).ToList();
            var second = Edges(v,target.Second,b,tol).Take(8).ToList();
            foreach (Seg lineA in first)
                foreach (Seg lineB in second)
                {
                    double a0 = lineA.A.At(!h), a1 = lineA.B.At(!h), b0 = lineB.A.At(!h), b1 = lineB.B.At(!h);
                    double lo = Math.Max(Math.Min(a0,a1), Math.Min(b0,b1));
                    double hi = Math.Min(Math.Max(a0,a1), Math.Max(b0,b1));
                    if (target.Reference)
                    {
                        if (!Opening(v,target,a,b,lo,hi,tol)) continue;
                    }
                    else if (!FrameRules.Joins(a0,a1,b0,b1,joint,tol)) continue;
                    foreach (bool high in new[] { false, true })
                    {
                        double lane = maker.Lane(p,h,high);
                        double along = middle;
                        if (Math.Abs(b-a) < length+.002)
                            along = middle > (h ? p.Physical.X : p.Physical.Y)
                                ? Math.Max(a,b)+length/2+.003 : Math.Min(a,b)-length/2-.003;
                        P text = h ? new P(along,lane) : new P(lane,along);
                        if (!Room(maker,v,text,length)) continue;
                        double reach = Math.Abs(lane-(target.Reference ? (high ? hi : lo) : joint));
                        double rank = reach - Math.Min(.010,Math.Min(lineA.Len,lineB.Len))*.25;
                        yield return new Candidate { Plane = v, A = lineA, B = lineB, High = high, Text = text, Score = rank };
                    }
                }
        }

        private static bool Insert(Maker maker, List<AxisView> views, FrameRules.Measure target)
        {
            var options = views.SelectMany(v => Candidates(maker,v,target)).OrderBy(c => c.Score);
            foreach (Candidate c in options)
            {
                Profile p = c.Plane.View;
                bool h = c.Plane.Horizontal;
                DisplayDimension dd = maker.Make(p,c.A.Link,c.B.Link,h ? 11 : 12,c.Text,target.Value);
                if (dd == null) continue;
                try
                {
                    dd.ShowParenthesis = target.Reference;
                    if (dd.ShowParenthesis != target.Reference) { maker.Remove(dd); continue; }
                }
                catch (COMException) { maker.Remove(dd); continue; }
                maker.Taken(p,h,c.High);
                maker.Witnessed.Add(target.Id);
                maker.R.Say(p.Name + (target.Reference ? " · 参考净距 " : " · 组件定位 ") +
                    "XYZ"[target.Axis] + " " + Sw.F(target.Value*1000) + " mm，" + target.First + " / " + target.Second);
                return true;
            }
            return false;
        }

        internal static void Apply(Maker m, ModelDoc2 source)
        {
            if (source.GetType() != 2) return;
            var views = new List<AxisView>();
            var parts = new List<FrameRules.Member>();
            if (!Geometry(m,views,parts))
            {
                m.R.Warn("组件范围不完整或各视图不一致，未自动标注组件定位。");
                return;
            }
            if (parts.Count < 2) return;
            int isolated;
            var plan = FrameRules.Plan(parts,out isolated);
            if (isolated > 0) m.R.Warn("有 " + isolated + " 个组件无法从正交轮廓确认接合位置，请核对装配尺寸。");
            foreach (FrameRules.Measure target in plan)
            {
                if (m.Witnessed.Contains(target.Id) || Insert(m,views,target)) continue;
                if (target.Alternatives.Any(other => Insert(m,views,other)))
                {
                    m.Witnessed.Add(target.Id);
                    continue;
                }
                if (!target.Reference)
                    m.R.Warn(target.First + " 与 " + target.Second + " 的 " + "XYZ"[target.Axis] +
                        " 向定位未找到可验证的可见边，请核对。");
            }
        }
    }
#endif
}
