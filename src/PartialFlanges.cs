using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;

namespace SwDesk
{
    internal static class PartialFlanges
    {
        internal static void Apply(Maker m, ModelDoc2 source)
        {
            Bends.PartialEdges(source, m.D, m.Page.Orthos.ToArray(), m.R, true);
        }

        internal static void Check(ModelDoc2 source, ModelDoc2 drawing, Report r)
        {
            if (drawing != null) Bends.PartialEdges(source, drawing, Sw.Views(drawing), r, false);
        }
    }

    public static partial class Bends
    {
        // A local straight edge flange between two lower shoulders. Both
        // transverse terminal edges and both steps must belong to this bend.
        internal sealed class Wing
        {
            internal V Axis, Height, Out;
            internal double Low, High, Shelf, Base, Datum;
            internal Line Start, End, Before, After;
            internal readonly List<Line> Origins = new List<Line>();
            internal readonly List<Line> BaseEdges = new List<Line>();
            internal readonly List<Line> Shelves = new List<Line>();
            internal int Number;
        }

        static bool AtLevel(Line l, V d, double s)
        {
            return Math.Abs(l.A.Dot(d) - s) < Eps && Math.Abs(l.B.Dot(d) - s) < Eps;
        }

        static bool OtherTip(Line l, V p, out V q)
        {
            q = l.A.Near(p) ? l.B : l.A;
            return l.A.Near(p) || l.B.Near(p);
        }

        static Line Shoulder(List<Line> wall, V upper, V height, V away)
        {
            foreach (Line step in wall)
            {
                V toe;
                if (!OtherTip(step, upper, out toe) || (upper - toe).Dot(height) <= Eps ||
                    !(upper - toe).Unit().Parallel(height)) continue;
                foreach (Line shelf in wall)
                {
                    V end;
                    if (OtherTip(shelf, toe, out end) && (end - toe).Dot(away) > Eps &&
                        (end - toe).Unit().Parallel(away)) return shelf;
                }
            }
            return null;
        }

        internal static Wing PartialContour(Fold f, int lip, List<Line> lipRim, List<Line> wall)
        {
            if (!f.Square) return null;
            Contact face = f.Outer.Sides[lip], supporting = f.Outer.Sides[1 - lip];
            V axis = f.Outer.Axis, height = face.Radial, outward = f.Ray[lip];
            double lo = face.Low, hi = face.High;
            if (!(hi - lo > Eps) || Math.Abs(lo - supporting.Low) > Eps ||
                Math.Abs(hi - supporting.High) > Eps) return null;
            V tangent = f.Outer.Centre + supporting.Radial * f.Outer.Radius;
            Line before = Shoulder(wall, tangent + axis * lo, height, axis * -1);
            Line after = Shoulder(wall, tangent + axis * hi, height, axis);
            if (before == null || after == null || !AtLevel(after, height, before.A.Dot(height))) return null;
            // Reject tapered, slotted and cropped tabs. The straight free edge
            // must span the very same stations as the cylindrical contact.
            V contact = f.Outer.Centre + height * f.Outer.Radius;
            foreach (Line tip in lipRim)
            {
                if (!(tip.B - tip.A).Unit().Parallel(axis) ||
                    !SameSpan(lo, hi, tip.A.Dot(axis), tip.B.Dot(axis), Eps) ||
                    (tip.A - contact).Dot(outward) <= Eps || !AtLevel(tip, height, contact.Dot(height))) continue;
                V end = tip.A.Without(axis);
                Line first = new Line { A = contact + axis * lo, B = end + axis * lo };
                Line last = new Line { A = contact + axis * hi, B = end + axis * hi };
                Line x = lipRim.Find(first.Same), y = lipRim.Find(last.Same);
                if (x != null && y != null)
                    return new Wing { Axis = axis, Height = height, Out = outward, Low = lo, High = hi,
                        Shelf = before.A.Dot(height), Start = x, End = y, Before = before, After = after,
                        Number = f.Number };
            }
            return null;
        }

        // Use the real edge of the base sheet, never an endpoint on a relieved
        // side wall. The matching inner and outer rims must differ by one gauge.
        internal static bool WingDatum(Wing w, List<Line> outside, List<Line> inside, double t)
        {
            if (outside.Count == 0 || inside.Count == 0 || !(t > Eps)) return false;
            double foot = outside[0].A.Dot(w.Height);
            if (!(w.Shelf - foot > t) || outside.Any(l => !AtLevel(l,w.Height,foot)) ||
                inside.Any(l => !AtLevel(l,w.Height,foot+t))) return false;
            double lo = outside.Min(l => Math.Min(l.A.Dot(w.Axis),l.B.Dot(w.Axis)));
            double hi = outside.Max(l => Math.Max(l.A.Dot(w.Axis),l.B.Dot(w.Axis)));
            if (!(lo < w.Low - Eps && hi > w.High + Eps) ||
                !SameSpan(lo,hi,inside.Min(l => Math.Min(l.A.Dot(w.Axis),l.B.Dot(w.Axis))),
                          inside.Max(l => Math.Max(l.A.Dot(w.Axis),l.B.Dot(w.Axis))),Eps)) return false;
            var pairs = new List<Line>();
            foreach (Line line in outside.Where(l => AtLevel(l,w.Axis,lo)))
            {
                Line other = new Line { A = line.A + w.Height * t, B = line.B + w.Height * t };
                Line found = inside.Find(other.Same);
                if (found != null) { pairs.Add(line); pairs.Add(found); }
            }
            if (pairs.Count == 0) return false;
            w.Base = foot;
            w.Datum = lo;
            w.Origins.Clear(); w.Origins.AddRange(pairs);
            w.BaseEdges.Clear(); w.BaseEdges.AddRange(outside);
            return true;
        }

        static List<Line> ShelfRim(Line line, V normal)
        {
            foreach (Face2 face in Objects(line.Edge.GetTwoAdjacentFaces2()).OfType<Face2>())
            {
                Surface surface = face.GetSurface() as Surface;
                if (surface != null && surface.IsPlane() && (Normal(face) - normal).Length < DirEps)
                    return Rim(face);
            }
            return new List<Line>();
        }

        static bool WingBase(Wing w, Face2 wall, List<Line> wallRim, List<Fold> folds, double t)
        {
            // This path requires a real Z section. The outer skin of the return
            // meets the inner skin of the bend at the foot of the same wall.
            foreach (Fold turn in folds.Where(f => f.Square && f.Outer.Axis.Parallel(w.Axis)))
            {
                Contact mount = turn.Outer.Sides.FirstOrDefault(c => (c.Radial + w.Height).Length < DirEps);
                Contact floor = turn.Inner.Sides.FirstOrDefault(c => (c.Radial + w.Height).Length < DirEps);
                if (mount == null || floor == null) continue;
                Face2 next = turn.Inner.Sides.First(c => c != floor).Face;
                if (wall != next)
                {
                    List<Line> border = Rim(next);
                    if (wallRim.Count < 2 || wallRim.Count != border.Count || !wallRim.All(l => border.Any(l.Same)))
                        continue;
                }
                if (WingDatum(w, Rim(mount.Face), Rim(floor.Face), t)) return true;
            }
            return false;
        }

        static List<Wing> Wings(Body2 body, double t, Report r)
        {
            var result = new List<Wing>();
            List<Fold> folds = Identify(body,t,delegate {});
            foreach (Fold fold in folds.Where(f => f.Square))
            for (int i = 0; i < 2; i++)
            {
                Face2 lip = fold.Outer.Sides[i].Face, wall = fold.Outer.Sides[1 - i].Face;
                if (FeatureType(lip) != "EdgeFlange" || FeatureType(wall) != "SMBaseFlange") continue;
                List<Line> wallRim = Rim(wall);
                Wing w = PartialContour(fold,i,Rim(lip),wallRim);
                if (w == null) continue;
                List<Line> a = ShelfRim(w.Before,w.Height), b = ShelfRim(w.After,w.Height);
                if (a.Count == 0 || b.Count == 0) continue;
                w.Shelves.AddRange(a); w.Shelves.AddRange(b);
                if (!WingBase(w,wall,wallRim,folds,t))
                    r.Warn("局部翻边 " + w.Number + " 未确认相连的基板端面，请复核轴向定位与台肩。");
                result.Add(w);
            }
            return result;
        }

        static bool WingDimension(Frame v, DisplayDimension d, V axis, double length,
                                  List<Line> a, List<Line> b)
        {
            V dir = v.Dir(axis);
            int type = d.Type2;
            if (Math.Abs(dir.Z) > DirEps || (type != Horizontal && type != Vertical && type != Linear) ||
                (type == Horizontal && Math.Abs(dir.Y) > DirEps) ||
                (type == Vertical && Math.Abs(dir.X) > DirEps) ||
                !Live(d) || Math.Abs(Value(d) - length) > ValueEps) return false;
            object[] refs = Objects(((Annotation)d.GetAnnotation()).GetAttachedEntities3());
            return refs.Length == 2 && refs.Any(p => OnBoundary(p,a)) && refs.Any(p => OnBoundary(p,b));
        }

        static List<Line> VisibleRim(Frame v, List<Line> rim, V direction)
        {
            return v.Lines.Where(l => Math.Abs((l.B - l.A).Dot(direction)) <= Eps &&
                                     rim.Any(l.Same)).ToList();
        }

        static bool WingCall(Writer writer, List<Frame> views, Wing w, List<Line> a, List<Line> b,
                             V axis, double length, string name, Report r, bool shoulder, double? lane)
        {
            string label = "局部翻边 " + w.Number + " · " + name + " " + Fmt(length * 1000) + " mm";
            foreach (Frame v in views)
                if (v.Dims.Any(dd => WingDimension(v,dd,axis,length,a,b))) return true;
            if (writer != null)
            foreach (Frame v in views)
            {
                V ray = v.Dir(axis);
                bool horizontal = Math.Abs(ray.Y) <= DirEps;
                if (Math.Abs(ray.Z) > DirEps || (!horizontal && Math.Abs(ray.X) > DirEps) ||
                    (!shoulder && !v.Along(w.Height))) continue;
                var aa = VisibleRim(v,a,axis);
                var bb = VisibleRim(v,b,axis);
                V away = v.Dir(w.Out);
                if (shoulder && away.Plane.Length < DirEps) away = v.Dir(w.Axis * -1);
                bool positive = horizontal ? away.Y > 0 : away.X > 0;
                V edge = (horizontal ? new V(0,1) : new V(1,0)) * (positive ? 1 : -1);
                var pairs = from first in aa from last in bb
                            orderby Math.Max(v.At(first.A).Dot(edge),v.At(first.B).Dot(edge)) +
                                    Math.Max(v.At(last.A).Dot(edge),v.At(last.B).Dot(edge)) descending
                            select new { A = first, B = last };
                foreach (var pair in pairs.Take(3))
                {
                    V at = v.Label(horizontal, positive, v.At(pair.A.A), v.At(pair.B.A), length);
                    if (lane.HasValue) at = horizontal ? new V(at.X,lane.Value) : new V(lane.Value,at.Y);
                    if (writer.Create(v,pair.A,pair.B,horizontal ? Horizontal : Vertical,at,length,
                                      d => WingDimension(v,d,axis,length,a,b)))
                    {
                        r.Say(label + " · " + v.View.GetName2() + " 已核对实体边");
                        return true;
                    }
                }
            }
            r.Warn(label + " 未找到两端均关联的原生尺寸，请核对。");
            return false;
        }

        sealed class WingLabel
        {
            internal DisplayDimension Dimension;
            internal Annotation Note;
            internal V Original;
            internal double Offset, Low, High;
            internal bool Reference;
        }

        internal static bool WingOrder(double a, double b, double c, double lo, double hi,
                                      double innerLo, double innerHi, double outerLo, double outerHi)
        {
            return a >= .006 && b - a >= .0069 && c - b >= .0069 && Math.Abs(b-a-(c-b)) < .001 &&
                   hi > lo + Eps && lo > innerLo + Eps && hi < innerHi - Eps &&
                   innerLo > outerLo + Eps && innerHi < outerHi - Eps;
        }

        // Once BOTH new callouts have passed association checks, place their
        // shorter chain nearer the view, inside the longer pair of dimensions.
        // Only exchange occupied lanes. Keep the same witnesses and text centres.
        static void OrderWing(Frame v, Wing w, int prior, double lane, Report r)
        {
            if (v.Dims.Count != prior + 2) return;
            V d = v.Dir(w.Axis).Plane.Unit(), away = v.Dir(w.Out).Plane.Unit();
            bool horizontal = Math.Abs(d.Y) < DirEps;
            V across = horizontal ? new V(0,1) : new V(1,0);
            if (!across.Parallel(away)) return;
            int k = (horizontal ? 1 : 0) + (away.Dot(across) > 0 ? 2 : 0);
            double edge = v.Bounds[k] * away.Dot(across);
            double target = lane * away.Dot(across) - edge;
            if (target < .020) return;
            var nested = new List<WingLabel>();
            var added = new List<WingLabel>();
            var undo = new List<WingLabel>();
            bool settled = false;
            try
            {
                for (int i = 0; i < v.Dims.Count; i++)
                {
                    DisplayDimension dd = v.Dims[i];
                    if ((dd.Type2 != Horizontal && dd.Type2 != Vertical && dd.Type2 != Linear) || !Live(dd)) continue;
                    Annotation note = (Annotation)dd.GetAnnotation();
                    V at = new V((double[])note.GetPosition());
                    double offset = at.Dot(away) - edge;
                    if (offset < .005 || offset > target + Eps) continue;
                    DisplayData data = note.GetDisplayData() as DisplayData;
                    if (data == null || data.GetArrowHeadCount() != 2) continue;
                    V a = new V((double[])data.GetArrowHeadAtIndex2(0)).Plane;
                    V b = new V((double[])data.GetArrowHeadAtIndex2(1)).Plane;
                    if (Math.Abs((a-b).Dot(away)) > Eps ||
                        Math.Abs(Math.Abs((a-b).Dot(d)) - Value(dd) * v.Scale) > ValueEps) continue;
                    var label = new WingLabel { Dimension=dd, Note=note, Original=at, Offset=offset,
                        Low=Math.Min(a.Dot(d),b.Dot(d)), High=Math.Max(a.Dot(d),b.Dot(d)), Reference=dd.ShowParenthesis };
                    if (i < prior) nested.Add(label); else added.Add(label);
                }
                if (nested.Count != 2 || added.Count != 2 ||
                    added.Any(x => x.Reference || Math.Abs(x.Offset-target) > Eps)) return;
                WingLabel near = nested.OrderBy(x => x.Offset).First(), far = nested.First(x => x != near);
                if (near.Reference || !far.Reference ||
                    !WingOrder(near.Offset,far.Offset,target,added.Min(x => x.Low),added.Max(x => x.High),
                               near.Low,near.High,far.Low,far.High)) return;
                foreach (WingLabel label in new[] { far, near, added[0], added[1] })
                {
                    double dest = label == far ? target : label == near ? far.Offset : near.Offset;
                    V next = label.Original + away*(dest-label.Offset);
                    undo.Add(label);
                    if (!label.Note.SetPosition2(next.X,next.Y,0) ||
                        !new V((double[])label.Note.GetPosition()).Plane.Near(next.Plane) ||
                        !Live(label.Dimension) || label.Dimension.ShowParenthesis != label.Reference) return;
                }
                settled = true;
                r.Say(v.View.GetName2()+" · 局部翻边尺寸已移至内侧，整长与参考尺寸保留在外侧。");
            }
            // A drawing driver can omit display arrays until the next rebuild.
            // Layout is optional and must not invalidate a verified dimension.
            catch (Exception) { }
            finally
            {
                if (!settled)
                foreach (WingLabel label in undo.AsEnumerable().Reverse())
                {
                    try
                    {
                        V p = label.Original;
                        if (label.Note.SetPosition2(p.X,p.Y,0) && new V((double[])label.Note.GetPosition()).Plane.Near(p.Plane))
                            continue;
                    }
                    catch (Exception) { }
                    r.Warn("局部翻边的关联尺寸已保留，未能恢复原始排距，请核查图面。");
                }
            }
        }

        static void DrawWing(Writer writer, List<Frame> views, Wing w, Report r)
        {
            List<Line> start = new List<Line>{ w.Start }, end = new List<Line>{ w.End };
            var plan = views.Where(v => v.Along(w.Height)).ToList();
            double? lane = null;
            if (writer != null && plan.Count == 1)
            {
                Frame v = plan[0];
                bool horizontal = Math.Abs(v.Dir(w.Axis).Y) < DirEps;
                V away = v.Dir(w.Out);
                V a = v.At(w.Origins.Count > 0 ? w.Origins[0].A : w.Start.A);
                lane = v.Lane(horizontal,horizontal ? away.Y > 0 : away.X > 0,a,v.At(w.End.A));
            }
            // One station and the width locate both ends without a closed chain.
            int need = 1, ok = 0;
            int prior = lane.HasValue ? plan[0].Dims.Count : 0;
            if (WingCall(writer,plan,w,start,end,w.Axis,w.High-w.Low,"轴向宽度",r,false,lane)) ok++;
            if (w.Origins.Count > 0)
            {
                need += 2;
                if (WingCall(writer,plan,w,w.Origins,start,w.Axis,w.Low-w.Datum,"距基板端面",r,false,lane)) ok++;
                if (ok == 2 && lane.HasValue) OrderWing(plan[0], w, prior, lane.Value, r);
                if (WingCall(writer,views,w,w.BaseEdges,w.Shelves,w.Height,w.Shelf-w.Base,"台肩高度",r,true,null)) ok++;
            }
            if (writer == null) r.Say("局部翻边 " + w.Number + " · 已验证 " + ok + "/" + need + " 项关联尺寸");
        }

        internal static void PartialEdges(ModelDoc2 source, ModelDoc2 drawing, View[] views, Report r, bool write)
        {
            if (source == null || source.GetType() != 1 || r.Info == null || !r.Info.Thickness.HasValue ||
                (r.Features != null && r.Features.Returns == 0)) return;
            Writer writer = null;
            try
            {
                double t = r.Info.Thickness.Value / 1000;
                var bodies = Objects(((PartDoc)source).GetBodies2(0,false)).OfType<Body2>().ToList();
                if (!(t > Eps) || bodies.Count != 1 || !bodies[0].IsSheetMetal() ||
                    source.GetBendState() == (int)swSMBendState_e.swSMBendStateFlattened) return;
                List<Wing> wings = Wings(bodies[0],t,r);
                if (wings.Count == 0) return;
                string doc = source.GetPathName(), config = Sw.Config(source);
                var frames = new List<Frame>();
                foreach (View v in views)
                {
                    if (v == null || v.Type == 1 || v.IsFlatPatternView() || !Sw.Eq(Sw.ModelPath(v),doc) ||
                        !Sw.Eq(Sw.ModelConfig(v),config)) continue;
                    frames.Add(new Frame(v,bodies[0]));
                }
                if (write) writer = new Writer(drawing,frames,delegate{},r.Warn);
                foreach (Wing w in wings) DrawWing(writer,frames,w,r);
            }
            catch (UndoFailed) { throw; }
            catch (COMException ex) { r.Warn("局部翻边实体边读取未完成，请核对起止与台肩。" + ex.Message); }
            finally { if (writer != null) writer.Finish(); }
        }
    }
}
