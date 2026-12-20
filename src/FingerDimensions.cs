using System;
using System.Collections.Generic;
using System.Linq;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;

namespace SwDesk
{
    public static partial class Bends
    {
        // A common end-on profile is sufficient for the return depth, never for
        // the cuts separating the fingers. All stations below are model metres.
        internal sealed class FingerSpan
        {
            internal readonly int Number;
            internal readonly double Low, High;
            internal FingerSpan(int number, double low, double high)
            {
                Number = number; Low = low; High = high;
            }
        }

        internal sealed class FingerBoundary
        {
            internal int Number;
            internal double Station;
            internal bool High;
            internal readonly List<Line> Rim = new List<Line>();
            internal FingerBoundary(FingerSpan part, bool high)
            {
                Number = part.Number; High = high; Station = high ? part.High : part.Low;
            }
        }

        // Count a cut only if there is clear air between two physical tips.
        // Touching partitions collapse. Coincident/overlapping caps are ambiguous.
        internal static FingerBoundary[] FingerBoundaries(IEnumerable<FingerSpan> parts)
        {
            var list = new List<FingerBoundary>();
            foreach (FingerSpan s in parts.OrderBy(p => p.Low))
            {
                if (!(s.High - s.Low > Eps) || Double.IsInfinity(s.High - s.Low)) return null;
                if (list.Count > 0)
                {
                    FingerBoundary end = list[list.Count - 1];
                    if (s.Low < end.Station - Eps) return null;
                    if (s.Low <= end.Station + Eps)
                    {
                        list[list.Count - 1] = new FingerBoundary(s, true);
                        continue;
                    }
                }
                list.Add(new FingerBoundary(s, false));
                list.Add(new FingerBoundary(s, true));
            }
            return list.ToArray();
        }

        internal static bool SameFingerBend(Fold a, Fold b)
        {
            return (a.Outer.Axis - b.Outer.Axis).Length < DirEps &&
                (a.Outer.Centre - b.Outer.Centre).Without(a.Outer.Axis).Length < Eps &&
                Math.Abs(a.Outer.Radius - b.Outer.Radius) < Eps &&
                Math.Abs(a.Angle - b.Angle) < AngleEps &&
                a.Ray.All(d => b.Ray.Any(e => (e - d).Length < DirEps));
        }

        internal static bool FingerRim(Line l, V axis, V ray, double station, double end)
        {
            return l != null && (l.B - l.A).Length > Eps && (l.B - l.A).Unit().Parallel(ray) &&
                Math.Abs(l.A.Dot(axis) - station) < Eps && Math.Abs(l.B.Dot(axis) - station) < Eps &&
                Math.Abs(Math.Max(l.A.Dot(ray), l.B.Dot(ray)) - end) < Eps;
        }

        sealed class FingerGroup
        {
            internal V Axis, Ray;
            internal FingerBoundary[] Marks;
            internal readonly Dictionary<int, Leg> Legs = new Dictionary<int, Leg>();
        }

        // The cut at the free end may be offset from the bend contact (relief,
        // chamfer, different flange width). Only a unique straight cap and its
        // actual side rims qualify. Never dimension the hidden tangent edge.
        static FingerGroup FingerEnds(List<Section> sections, V ray)
        {
            var group = new FingerGroup { Axis = sections[0].Joint.Outer.Axis, Ray = ray };
            var spans = new List<FingerSpan>();
            foreach (Section s in sections)
            {
                int i = (s.Joint.Ray[0] - ray).Length < DirEps ? 0 : 1;
                Leg leg = s.Ends[i];
                if (leg == null || leg.To != null) return null;
                Contact c = s.Joint.Outer.Sides[i];
                double end = leg.End.Dot(ray);
                var caps = s.Rims[i].Where(l => Math.Abs(l.A.Dot(ray) - end) < Eps &&
                    Math.Abs(l.B.Dot(ray) - end) < Eps && (l.B - l.A).Unit().Parallel(group.Axis))
                    .Select(l => new FingerSpan(s.Joint.Number, Math.Min(l.A.Dot(group.Axis), l.B.Dot(group.Axis)),
                        Math.Max(l.A.Dot(group.Axis), l.B.Dot(group.Axis))))
                    .Where(p => Math.Min(p.High, c.High) - Math.Max(p.Low, c.Low) > Eps).ToArray();
                if (caps.Length != 1) return null;
                spans.Add(caps[0]);
                group.Legs.Add(s.Joint.Number, leg);
            }
            group.Marks = FingerBoundaries(spans);
            if (group.Marks == null || group.Marks.Length <= 2) return null;
            foreach (var pair in group.Legs)
            {
                Leg leg = pair.Value;
                Fold fold = leg.From.Joint;
                V radial = fold.Outer.Sides[leg.Side].Radial;
                Contact inner = fold.Inner.Sides.First(c => (c.Radial - radial).Length < DirEps);
                // Either skin can face the viewer. Test real 3D edge endpoints,
                // not coincident sheet lines from the web or a different flange.
                var rim = leg.From.Rims[leg.Side].Concat(Rim(inner.Face)).ToArray();
                foreach (FingerBoundary mark in group.Marks.Where(m => m.Number == pair.Key))
                    mark.Rim.AddRange(rim.Where(l => FingerRim(l, group.Axis, ray, mark.Station, leg.End.Dot(ray))));
            }
            return group;
        }

        internal static bool FingerProjection(V axis, V ray, out bool horizontal)
        {
            horizontal = Math.Abs(axis.Y) < DirEps;
            return Math.Abs(axis.Z) < DirEps && Math.Abs(ray.Z) < DirEps &&
                Math.Abs(axis.Dot(ray)) < DirEps && (horizontal || Math.Abs(axis.X) < DirEps) &&
                Math.Abs(axis.Length - 1) < DirEps && Math.Abs(ray.Length - 1) < DirEps;
        }

        // Output +1 starts at the model low end, -1 at the model high end.
        // A cropped group can have an apparent end which is not a body datum.
        internal static int FingerDirection(bool low, bool high, double scale, double lowWidth, double highWidth)
        {
            if (!low && !high) return 0;
            if (!high) return 1;
            if (!low) return -1;
            // Keep the first label inside the witness lines if one choice
            // provides room and the other would force a very short callout.
            bool fitsLow = Math.Abs(scale) * lowWidth >= .010;
            bool fitsHigh = Math.Abs(scale) * highWidth >= .010;
            if (fitsLow != fitsHigh) return fitsLow ? 1 : -1;
            return scale > 0 ? 1 : -1;
        }

        sealed class FingerView
        {
            internal Frame View;
            internal Line[] Visible;
            internal bool Horizontal, Positive;
            internal int Direction;
            internal bool AtLow, AtHigh;
        }

        static FingerView FingerProjection(FingerGroup g, Frame v)
        {
            V dir = v.Dir(g.Axis), ray = v.Dir(g.Ray);
            bool horizontal;
            if (!FingerProjection(dir, ray, out horizontal)) return null;
            double scale = (horizontal ? dir.X : dir.Y) * v.Scale;
            V zero = v.At(new V());
            double origin = horizontal ? zero.X : zero.Y;
            int k = horizontal ? 0 : 1;
            double lo = (v.Bounds[k] - origin) / scale, hi = (v.Bounds[k + 2] - origin) / scale;
            var result = new FingerView { View = v, Horizontal = horizontal,
                Positive = (horizontal ? ray.Y : ray.X) > 0,
                AtLow = Math.Abs(g.Marks[0].Station - Math.Min(lo, hi)) < Eps,
                AtHigh = Math.Abs(g.Marks.Last().Station - Math.Max(lo, hi)) < Eps,
                Visible = g.Marks.Select(m => v.Lines.FirstOrDefault(l => m.Rim.Any(l.Same))).ToArray() };
            // Prefer a bottom/left material datum. If it is obscured, a visible
            // opposite material extreme is the only permitted alternative.
            bool low = result.AtLow && result.Visible[0] != null;
            bool high = result.AtHigh && result.Visible.Last() != null;
            int last = g.Marks.Length - 1;
            result.Direction = FingerDirection(low, high, scale, g.Marks[1].Station - g.Marks[0].Station,
                g.Marks[last].Station - g.Marks[last - 1].Station);
            return result;
        }

        // Build a graph only from verified pairs of model witnesses. This
        // handles an existing chain or opposite datum without closing a loop.
        internal static bool[] FingerCovered(FingerBoundary[] marks, IEnumerable<double[]> links)
        {
            var roots = Enumerable.Range(0, marks.Length).ToArray();
            foreach (double[] pair in links)
            {
                if (pair == null || pair.Length < 3 || !(Math.Abs(Math.Abs(pair[0] - pair[1]) - pair[2]) < ValueEps)) continue;
                int a = Array.FindIndex(marks, m => Math.Abs(m.Station - pair[0]) < Eps);
                int b = Array.FindIndex(marks, m => Math.Abs(m.Station - pair[1]) < Eps);
                if (a < 0 || b < 0 || roots[a] == roots[b]) continue;
                int old = roots[b], next = roots[a];
                for (int i = 0; i < roots.Length; i++) if (roots[i] == old) roots[i] = next;
            }
            return roots.Select(x => x == roots[0]).ToArray();
        }

        internal static bool FingerWitness(FingerBoundary mark, Line line, V point, V axis, bool extreme)
        {
            if (line != null)
                return Math.Abs(line.A.Dot(axis) - mark.Station) < Eps &&
                    Math.Abs(line.B.Dot(axis) - mark.Station) < Eps && (extreme || mark.Rim.Any(line.Same));
            return Math.Abs(point.Dot(axis) - mark.Station) < Eps &&
                (extreme || mark.Rim.Any(l => l.A.Near(point) || l.B.Near(point)));
        }

        static double[] FingerLink(FingerGroup g, Frame v, DisplayDimension dd, bool wholeWidth)
        {
            V d = v.Dir(g.Axis);
            int type = dd.Type2;
            if (Math.Abs(d.Z) >= DirEps || (type != Horizontal && type != Vertical && type != Linear) ||
                (type == Horizontal && Math.Abs(d.Y) >= DirEps) || (type == Vertical && Math.Abs(d.X) >= DirEps) ||
                !Live(dd) || dd.ShowParenthesis) return null;
            Annotation note = (Annotation)dd.GetAnnotation();
            if (note.Visible == (int)swAnnotationVisibilityState_e.swAnnotationHidden) return null;
            object[] sources = Objects(note.GetAttachedEntities3());
            // A pre-existing width can be attached to just the real end-cut
            // edge. Its two vertices must pass the same rim checks as a pair
            // of manually selected points before accepting it into the chain.
            if (sources.Length == 1 && sources[0] is Edge)
            {
                Line cap = Line.Read((Edge)sources[0]);
                if (cap == null || !(cap.B - cap.A).Unit().Parallel(g.Axis)) return null;
                sources = new object[] { cap.Start, cap.End };
            }
            if (sources.Length != 2) return null;
            var pair = new double[3];
            for (int j = 0; j < 2; j++)
            {
                Line line = sources[j] is Edge ? Line.Read((Edge)sources[j]) : null;
                if (line == null && !(sources[j] is Vertex)) return null;
                V pt = line == null ? Point((Vertex)sources[j]) : line.A;
                int index = Array.FindIndex(g.Marks, m => Math.Abs(m.Station - pt.Dot(g.Axis)) < Eps);
                if (index < 0) return null;
                bool extreme = wholeWidth && (index == 0 || index == g.Marks.Length - 1);
                if (!FingerWitness(g.Marks[index], line, pt, g.Axis, extreme)) return null;
                pair[j] = g.Marks[index].Station;
            }
            pair[2] = Value(dd);
            return Math.Abs(Math.Abs(pair[0] - pair[1]) - pair[2]) < ValueEps ? pair : null;
        }

        internal static double FingerLane(double edge, bool positive, double limit, List<double> occupied)
        {
            double sign = positive ? 1 : -1;
            // One off-grid label can obstruct two adjacent lanes.
            for (int i = 0; i <= occupied.Count * 2; i++)
            {
                double lane = edge + sign * (.009 + i * .008);
                if ((limit - lane) * sign < -Eps) break;
                if (!occupied.Any(p => Math.Abs(p - lane) < .0069)) return lane;
            }
            return Double.NaN;
        }

        internal static bool FingerInsideArrows(FingerBoundary[] marks, int i, int last, double scale)
        {
            // A short dimension's outside arrow can intersect the next
            // extension line. Keep both members of a close pair consistent.
            double length = Math.Abs(marks[i].Station - marks[0].Station) * scale;
            if (length < .010 || length > .024) return false;
            return (i < last && Math.Abs(marks[i + 1].Station - marks[i].Station) * scale < .007) ||
                   (i > 1 && Math.Abs(marks[i - 1].Station - marks[i].Station) * scale < .007);
        }

        // Reserve the complete stack on the free-tip side. All distances are
        // paper metres, independent of model scale. Include the isometric view.
        static double FingerLimit(ModelDoc2 drawing, FingerView proj, List<double> occupied)
        {
            Sheet sheet = (Sheet)((DrawingDoc)drawing).GetCurrentSheet();
            double w = 0, h = 0;
            sheet.GetSize(ref w, ref h);
            int along = proj.Horizontal ? 0 : 1, across = 1 - along;
            double[] b = proj.View.Bounds;
            double limit = proj.Positive ? (proj.Horizontal ? h : w) - .014 : (proj.Horizontal ? .068 : .033);
            foreach (View other in Objects(sheet.GetViews()).OfType<View>())
            {
                if (other.Type == 1 || other.GetName2() == proj.View.View.GetName2()) continue;
                double[] box = (double[])other.GetOutline();
                if (box[along] > b[along + 2] + .006 || box[along + 2] < b[along] - .006) continue;
                if (proj.Positive && box[across + 2] > b[across + 2]) limit = Math.Min(limit, box[across] - .007);
                if (!proj.Positive && box[across] < b[across]) limit = Math.Max(limit, box[across + 2] + .007);
            }
            foreach (DisplayDimension dd in proj.View.Dims)
            {
                Annotation a = dd.GetAnnotation() as Annotation;
                if (a == null || a.Visible == (int)swAnnotationVisibilityState_e.swAnnotationHidden) continue;
                double[] p = a.GetPosition() as double[];
                if (p != null && p.Length > 1 && p[along] >= b[along] - .012 && p[along] <= b[along + 2] + .012)
                    occupied.Add(p[across]);
            }
            return limit;
        }

        static string FingerLabel(FingerBoundary m, double datum)
        {
            return "折弯 " + m.Number + " 分爪" + (m.High == (m.Station > datum) ? "远边" : "近边") +
                "（距共同基准 " + Fmt(Math.Abs(m.Station - datum) * 1000) + " mm）";
        }

        static void FingerDimensions(FingerGroup g, List<Frame> frames, ModelDoc2 drawing, Writer writer,
            Action<string> log, Action<string> warn)
        {
            FingerView p = frames.Select(candidate => FingerProjection(g, candidate)).Where(x => x != null)
                .OrderByDescending(x => x.Direction != 0)
                .ThenByDescending(x => x.Visible.Count(l => l != null)).FirstOrDefault();
            if (p != null && p.Direction < 0) { Array.Reverse(g.Marks); Array.Reverse(p.Visible); }
            FingerBoundary[] marks = g.Marks;
            double origin = marks[0].Station;
            bool full = p != null && p.AtLow && p.AtHigh;
            if (p == null || p.Direction == 0)
            {
                string issue = p == null ? "缺少能看清分爪的正投影视图。" : "缺少可见的外侧基准边。";
                foreach (FingerBoundary m in marks.Skip(1).Take(marks.Length - 2)) warn(FingerLabel(m, origin) + issue);
                if (p != null && !p.AtLow) warn("折弯 " + marks[0].Number + " 分爪外侧至零件起始边的距离需核实。");
                if (p != null && !p.AtHigh) warn("折弯 " + marks.Last().Number + " 分爪外侧至零件终止边的距离需核实。");
                return;
            }
            var links = new List<double[]>();
            foreach (Frame view in frames.Where(candidate => Math.Abs(candidate.Dir(g.Axis).Z) < DirEps))
            foreach (DisplayDimension dd in view.Dims)
            {
                try
                {
                    double[] pair = FingerLink(g, view, dd, full);
                    if (pair != null) links.Add(pair);
                }
                catch (System.Runtime.InteropServices.COMException) { }
            }
            int last = marks.Length - 1;
            double total = Math.Abs(marks[last].Station - origin);
            if (full && !links.Any(t => SameSpan(t[0], t[1], origin, marks[last].Station, Eps)))
                warn("分爪两端总宽 " + Fmt(total * 1000) + " mm 未能核实为可见关联尺寸，请检查外形总尺寸。");
            int count = full ? last - 1 : last;
            var occupied = new List<double>();
            double limit = writer == null ? 0 : FingerLimit(drawing, p, occupied);
            Frame v = p.View;
            double edge = v.Bounds[(p.Horizontal ? 1 : 0) + (p.Positive ? 2 : 0)];
            int ok = 0;
            for (int i = 1; i <= count; i++)
            {
                string label = FingerLabel(marks[i], origin);
                if (p.Visible[i] == null) { warn(label + "未找到与自由端相接的可见实边。"); continue; }
                if (FingerCovered(marks, links)[i]) { ok++; continue; }
                if (writer == null) { warn(label + "缺少可核实的关联位置尺寸。"); continue; }
                double lane = FingerLane(edge, p.Positive, limit, occupied);
                if (Double.IsNaN(lane)) { warn(label + "标注空间不足，请调整视图间距。"); continue; }
                double station = marks[i].Station;
                double span = Math.Abs(station - origin);
                V mid = (v.At(p.Visible[0].A) + v.At(p.Visible[i].A)) * .5;
                V at = p.Horizontal ? new V(mid.X, lane) : new V(lane, mid.Y);
                int type = p.Horizontal ? Horizontal : Vertical;
                Func<DisplayDimension, bool> validate = dd =>
                {
                    double[] pair = FingerLink(g, v, dd, full);
                    return pair != null && SameSpan(origin, station, pair[0], pair[1], Eps);
                };
                try
                {
                    if (!writer.Create(v, p.Visible[0], p.Visible[i], type, at, span, validate))
                    {
                        Vertex a = p.Visible[0].At(g.Legs[marks[0].Number].End.Dot(g.Ray), g.Ray);
                        Vertex b = p.Visible[i].At(g.Legs[marks[i].Number].End.Dot(g.Ray), g.Ray);
                        if (!writer.Create(v, a, b, type, at, span, validate))
                        { warn(label + "未能验证两侧实边或顶点的关联。"); continue; }
                    }
                    occupied.Add(lane);
                    links.Add(new[] { origin, station, span });
                    ok++;
                    if (FingerInsideArrows(marks, i, count, v.Scale))
                    {
                        try { v.Dims.Last().ArrowSide = (int)swDimensionArrowsSide_e.swDimArrowsInside; }
                        catch (System.Runtime.InteropServices.COMException)
                        { warn(label + "已关联，请核对短尺寸箭头与相邻尺寸界线。"); }
                    }
                }
                catch (UndoFailed) { throw; }
                catch (Exception ex) { warn(label + "标注失败，" + ex.Message); }
            }
            log(v.View.GetName2() + " · " + marks.Length / 2 + " 个分爪，已核实 " + ok + "/" + count +
                " 个轴向边界位置" + (full ? "，总宽单独核查" : ""));
        }

        static void CheckFingers(List<Section> sections, List<Frame> frames, ModelDoc2 drawing,
            Writer writer, Action<string> log, Action<string> warn)
        {
            var remaining = new List<Section>(sections);
            while (remaining.Count > 0)
            {
                Fold first = remaining[0].Joint;
                var group = remaining.Where(s => s.Joint == first || SameFingerBend(first, s.Joint)).ToList();
                remaining.RemoveAll(group.Contains);
                if (group.Count < 2) continue;
                try
                {
                    FingerGroup[] ends = first.Ray.Select(d => FingerEnds(group, d)).Where(x => x != null).ToArray();
                    if (ends.Length == 1)
                    {
                        FingerDimensions(ends[0], frames, drawing, writer, log, warn);
                        continue;
                    }
                    var spans = group.Select(s =>
                    {
                        Contact c = s.Joint.Outer.Sides.First(x => (x.Radial - first.Outer.Sides[0].Radial).Length < DirEps);
                        return new FingerSpan(s.Joint.Number, c.Low, c.High);
                    });
                    FingerBoundary[] bounds = FingerBoundaries(spans);
                    if (bounds == null)
                        warn(first.Label + "，同轴分段范围重叠，无法核实分爪边界。");
                    else foreach (FingerBoundary m in bounds.Skip(1).Take(bounds.Length - 2))
                        warn("折弯 " + m.Number + " 同轴分段" + (m.High ? "上界" : "下界") +
                            "未确定唯一自由端，请核实切口与分爪位置。");
                }
                catch (UndoFailed) { throw; }
                catch (Exception ex) { warn(first.Label + "，同轴分爪位置核查未完成，" + ex.Message); }
            }
        }
    }
}
