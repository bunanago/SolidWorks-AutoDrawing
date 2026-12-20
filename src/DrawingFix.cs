using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;
using View = SolidWorks.Interop.sldworks.View;

namespace SwDesk
{
    // Only the caller owns the independently saved working copy. Never open,
    // save, close, switch configurations, select entities or edit the model here.
    internal static class DrawingFix
    {
        const double Eps = .000001;
        const int Hidden = (int)swDisplayTangentEdges_e.swTangentEdgesHidden;
        static bool Finite(double x) { return !Double.IsInfinity(x) && !Double.IsNaN(x); }

        internal static bool Eligible(Finding f)
        {
            if (f == null || f.Advisory || String.IsNullOrWhiteSpace(f.AnnotationName) || String.IsNullOrWhiteSpace(f.ViewName) ||
                String.IsNullOrWhiteSpace(f.Message) || !f.Message.StartsWith(f.AnnotationName + " ",StringComparison.Ordinal))
                return false;
            string s = f.Message.Substring(f.AnnotationName.Length + 1);
            return s == "标注超出图纸。" || s.StartsWith("的文字接近或超出常用 GB 图框内边",StringComparison.Ordinal) ||
                (s.StartsWith("与 ",StringComparison.Ordinal) && s.EndsWith("文字可能重叠。",StringComparison.Ordinal)) ||
                (s.StartsWith("的文字可能被",StringComparison.Ordinal) && s.Contains("穿过。")) ||
                (s.StartsWith("的文字进入 ",StringComparison.Ordinal) && s.EndsWith(" 的投影范围。",StringComparison.Ordinal));
        }

        static bool SameItem(Finding a, Finding b)
        {
            return a.ViewName == b.ViewName && a.AnnotationName == b.AnnotationName;
        }
        static bool Has(Report r, Finding f)
        {
            return r.Issues.Any(g => SameItem(f,g) && f.Message == g.Message);
        }

        // Compare exact issue identities. Replacing one warning by a different
        // one is a regression even when the total number happens to decrease.
        internal static bool Safe(Report before, Report after, Finding target)
        {
            if (before == null || after == null || before.Snapshot == null || after.Snapshot == null ||
                before.Snapshot.Count != after.Snapshot.Count || before.Views != after.Views ||
                before.Dimensions != after.Dimensions || before.VisibleDimensions != after.VisibleDimensions ||
                before.Reference != after.Reference || before.Configuration != after.Configuration ||
                before.Tables != after.Tables || before.Balloons != after.Balloons || before.SlotNotes != after.SlotNotes ||
                before.GaugeCount != after.GaugeCount || before.ReferenceCount != after.ReferenceCount ||
                before.DiameterCount != after.DiameterCount || before.AngleCount != after.AngleCount ||
                after.Issues.Any(f => !Has(before,f))) return false;
            foreach (var pair in before.Snapshot)
            {
                Witness now;
                if (!after.Snapshot.TryGetValue(pair.Key,out now) || !pair.Value.Same(now) ||
                    Math.Abs(pair.Value.Value - now.Value) > 1e-11) return false;
            }
            return target == null || (Eligible(target) && Has(before,target) && !Has(after,target) &&
                                      after.Issues.Count < before.Issues.Count);
        }

        static Report Inspect(ModelDoc2 drawing, Report baseline)
        {
            var r = new Report { Drawing=drawing, Reference=baseline.Reference, Configuration=baseline.Configuration,
                                 FilePath=drawing.GetPathName() };
            Audit.Check(drawing,r,Sw.Eq(Path.GetExtension(r.Reference),".sldasm"),true,true);
            Record.Count(drawing,r);
            return r;
        }

        static void Restored(ModelDoc2 drawing, Report prior)
        {
            Report now = Inspect(drawing,prior);
            if (!Safe(prior,now,null) || now.Issues.Count != prior.Issues.Count)
                throw new InvalidOperationException("恢复后图纸复核结果不一致，请丢弃修复副本。");
        }

        static bool Hide(ModelDoc2 drawing, ref Report current, Action<string> log)
        {
            var all = Sw.Items(((DrawingDoc)drawing).GetViews()).SelectMany(group => Sw.Items(group).OfType<View>())
                .Where(v => v.Type != 1).Select(v => new { V=v, Mode=v.GetDisplayTangentEdges2() }).ToList();
            int count = all.Count(x => x.Mode != Hidden);
            if (count == 0) return false;
            bool accepted = false;
            try
            {
                foreach (var v in all.Where(x => x.Mode != Hidden)) v.V.SetDisplayTangentEdges2(Hidden);
                if (all.Any(x => x.V.GetDisplayTangentEdges2() != Hidden) || Page.Tangents(drawing,false) != 0) return false;
                Report trial = Inspect(drawing,current);
                if (!Safe(current,trial,null)) return false;
                current = trial;
                accepted = true;
                log("切边隐藏 · 已修改 " + count + " 个视图，已核实全部图页的视图切边状态。");
                return true;
            }
            catch (COMException) { return false; }
            finally
            {
                if (!accepted)
                {
                    foreach (var v in all)
                        if (v.V.GetDisplayTangentEdges2() != v.Mode) v.V.SetDisplayTangentEdges2(v.Mode);
                    if (all.Any(x => x.V.GetDisplayTangentEdges2() != x.Mode))
                        throw new InvalidOperationException("无法恢复原有切边显示方式，请丢弃修复副本。");
                    Restored(drawing,current);
                    log("隐藏切边未通过核验，已恢复原显示方式。");
                }
            }
        }

        sealed class Label
        {
            internal DisplayDimension D;
            internal Annotation A;
            internal P Position;
            internal double[] First, Last;
            internal int Side, Type;
            internal double Value;
            internal bool Reference;
            internal string Text, Prefix, Suffix, Name;
            internal Box Ink;
            internal object[] Links;
            internal byte[][] Ids;
        }

        static byte[] Persistent(ModelDoc2 drawing, object entity)
        {
            try { return drawing.Extension.GetPersistReference3(entity) as byte[]; }
            catch (COMException) { return null; }
        }

        // XYZ tip, direction, width, height and style. Position-only checks
        // cannot see a flipped pair of automatically fitted arrowheads.
        internal static bool SameArrow(double[] a, double[] b)
        {
            if (a == null || b == null || a.Length < 9 || a.Length != b.Length) return false;
            for (int i = 0; i < a.Length; i++)
                if (!Finite(a[i]) || !Finite(b[i]) || Math.Abs(a[i]-b[i]) > Eps) return false;
            return true;
        }

        static Label Read(ModelDoc2 drawing, DisplayDimension dd)
        {
            int type = dd.Type2;
            if (type != (int)swDimensionType_e.swLinearDimension && type != (int)swDimensionType_e.swHorLinearDimension &&
                type != (int)swDimensionType_e.swVertLinearDimension) return null;
            var ann = dd.GetAnnotation() as Annotation;
            var dim = dd.GetDimension2(0);
            if (ann == null || dim == null || ann.Visible != (int)swAnnotationVisibilityState_e.swAnnotationVisible ||
                ann.IsDangling() || dd.GetOverride() || !dd.ShowDimensionValue || !Finite(dim.SystemValue) ||
                dim.DrivenState == (int)swDimensionDrivenState_e.swDimensionDriving ||
                dim.Tolerance == null || dim.Tolerance.Type != (int)swTolType_e.swTolNONE) return null;
            object[] links = Sw.Items(ann.GetAttachedEntities3());
            if (links.Length == 0 || links.Length > 2 || links.Length != ann.GetAttachedEntityCount3() ||
                links.Any(x => !(x is Vertex) && !(x is Edge))) return null;
            var data = ann.GetDisplayData() as DisplayData;
            if (data == null || data.GetArrowHeadCount() != 2 || data.GetTextCount() < 1) return null;
            double[] a = Sw.Nums(data.GetArrowHeadAtIndex2(0)), b = Sw.Nums(data.GetArrowHeadAtIndex2(1));
            if (!SameArrow(a,a) || !SameArrow(b,b)) return null;
            P span = new P(b[0]-a[0],b[1]-a[1]);
            if (span.Norm < .0001) return null;
            var ink = new List<Box>();
            var parts = new List<string>();
            for (int i = 0; i < data.GetTextCount(); i++)
            {
                string text = data.GetTextAtIndex(i);
                if (String.IsNullOrWhiteSpace(text)) continue;
                if (data.GetTextRefPositionAtIndex(i) != 1 || data.GetTextInvertAtIndex(i) != 0) return null;
                var token = PaperClearance.Printed(text,Sw.Nums(data.GetTextPositionAtIndex(i)),
                    data.GetTextAngleAtIndex(i),data.GetTextHeightAtIndex(i));
                if (token == null) return null;
                ink.Add(PaperClearance.Ink(token));
                parts.Add(text);
            }
            double[] pos = Sw.Nums(ann.GetPosition());
            if (ink.Count == 0 || pos.Length < 2 || !Finite(pos[0]) || !Finite(pos[1])) return null;
            return new Label { D=dd, A=ann, Name=dd.GetNameForSelection(), Position=new P(pos),
                Side=dd.ArrowSide, Type=type, Value=dim.SystemValue, Reference=dd.ShowParenthesis, First=a, Last=b,
                Prefix=dd.GetText(1), Suffix=dd.GetText(2), Text=String.Join("\n",parts), Links=links,
                Ids=links.Select(e => Persistent(drawing,e)).ToArray(),
                Ink=new Box(ink.Min(t=>t.L),ink.Min(t=>t.B),ink.Max(t=>t.R),ink.Max(t=>t.T)) };
        }

        static bool Same(Label a, Label b)
        {
            if (b == null || a.Name != b.Name || a.Side != b.Side || a.Type != b.Type || a.Reference != b.Reference ||
                Math.Abs(a.Value-b.Value) > 1e-11 || a.Text != b.Text || a.Prefix != b.Prefix || a.Suffix != b.Suffix ||
                !SameArrow(a.First,b.First) || !SameArrow(a.Last,b.Last) || a.Links.Length != b.Links.Length) return false;
            for (int i=0; i<a.Links.Length; i++)
                if (!Object.ReferenceEquals(a.Links[i],b.Links[i]) &&
                    (a.Ids[i]==null || a.Ids[i].Length==0 || b.Ids[i]==null || !a.Ids[i].SequenceEqual(b.Ids[i])))
                    return false;
            return true;
        }

        internal static Box Shift(Box b, P move)
        {
            return new Box(b.L+move.X,b.B+move.Y,b.R+move.X,b.T+move.Y);
        }

        internal static IEnumerable<P> Moves(P origin, P first, P last, Box ink)
        {
            P delta = new P(last.X-first.X,last.Y-first.Y);
            double span = delta.Norm;
            if (!Finite(span) || span < .0001 || !(ink.W>0) || !(ink.H>0)) yield break;
            P along = delta.Unit;
            double s = (origin-first).Dot(along);
            double radius = (Math.Abs(along.X)*ink.W + Math.Abs(along.Y)*ink.H)*.5 + .0018;
            foreach (double step in new[] {.004,.007,.011,.016,.022,.030})
            foreach (int sign in new[] {1,-1})
            {
                double t = s+step*sign;
                // Do not cross the extension line, switch the side of a short
                // dimension, or put a glyph onto either of the arrow tips.
                if (s < 0 ? t > -radius : s > span ? t < span+radius : t < radius || t > span-radius)
                    continue;
                yield return along*(step*sign);
            }
        }

        // A conservative printable region. The actual Audit.Check pass also
        // checks outlines, slot leaders and strokes of other dimensions.
        sealed class Paper
        {
            readonly Box inside;
            readonly List<Box> blocked = new List<Box>();
            internal Paper(ModelDoc2 drawing, Label label)
            {
                var doc = (DrawingDoc)drawing;
                var sheet = (Sheet)doc.GetCurrentSheet();
                double width=0,height=0;
                sheet.GetSize(ref width,ref height);
                double pad = Math.Min(width,height)>.32 ? .010 : .005;
                inside = new Box(.026,pad+.001,width-pad-.001,height-pad-.001);
                blocked.Add(new Box(width-pad-.190,0,width,pad+.065));
                foreach (View v in Sw.Views(drawing).Concat(new[]{(View)doc.GetFirstView()}))
                {
                    if (v.Type!=1)
                    {
                        var b = new Box(v);
                        blocked.Add(b.Grow(-Math.Min(Math.Min(b.W,b.H)*.45,height*.02)));
                        foreach (DisplayDimension dd in Audit.Dims(v))
                        {
                            if (dd.GetNameForSelection()==label.Name) continue;
                            var a = dd.GetAnnotation() as Annotation;
                            if (a==null || a.Visible==3) continue;
                            LabelBox text = LabelBox.Read(dd,v.Name,null);
                            if (text!=null) blocked.Add(text.Bounds);
                        }
                    }
                    foreach (Note note in Sw.Items(v.GetNotes()).OfType<Note>())
                    {
                        var a = note.GetAnnotation() as Annotation;
                        if (a==null || a.Visible==3) continue;
                        double[] p = Sw.Nums(note.GetExtent());
                        if (p.Length>=6)
                            blocked.Add(new Box(Math.Min(p[0],p[3]),Math.Min(p[1],p[4]),
                                                Math.Max(p[0],p[3]),Math.Max(p[1],p[4])));
                    }
                    foreach (TableAnnotation table in Sw.Items(v.GetTableAnnotations()).OfType<TableAnnotation>())
                    {
                        double[] p = Sw.Nums(table.GetAnnotation().GetPosition());
                        if (p.Length<2) throw new InvalidOperationException("无法确定表格边界。");
                        double w=0,h=0;
                        for (int i=0;i<table.ColumnCount;i++) w+=table.GetColumnWidth(i);
                        for (int j=0;j<table.RowCount;j++) h+=table.GetRowHeight(j);
                        var box=NativeTables.TableAt(p[0],p[1],w,h,table.AnchorType);
                        if (!box.Valid) throw new InvalidOperationException("表格范围未知。");
                        blocked.Add(new Box(box.Left,box.Bottom,box.Right,box.Top));
                    }
                }
            }
            internal bool Clear(Box ink)
            {
                Box b=ink.Grow(.00085);
                return b.Inside(inside) && !blocked.Any(x => b.Overlaps(x));
            }
        }

        static bool MatchesPosition(Label old, Label next, P move)
        {
            if (!Same(old,next) || next.Position.D2(old.Position+move)>Eps) return false;
            Box b = Shift(old.Ink,move);
            return Math.Abs(b.L-next.Ink.L)<Eps && Math.Abs(b.B-next.Ink.B)<Eps &&
                   Math.Abs(b.R-next.Ink.R)<Eps && Math.Abs(b.T-next.Ink.T)<Eps;
        }

        static void RestoreLabel(ModelDoc2 drawing, Label old, Report prior)
        {
            Label current = null;
            try { current = Read(drawing,old.D); } catch (COMException) { }
            if (!MatchesPosition(old,current,new P()))
            {
                old.A.SetPosition2(old.Position.X,old.Position.Y,0);
                if (!MatchesPosition(old,Read(drawing,old.D),new P()))
                    throw new InvalidOperationException(old.Name+" 原位置或关联无法恢复，请丢弃修复副本。");
            }
            Restored(drawing,prior);
        }

        static bool TryLabel(ModelDoc2 drawing, Finding issue, ref Report current, Action<string> log)
        {
            Label old;
            Paper paper;
            try
            {
                View[] views = Sw.Views(drawing).Where(x => x.Name==issue.ViewName).ToArray();
                if (views.Length!=1) return false;
                var dims = Audit.Dims(views[0]).Where(d => d.GetNameForSelection()==issue.AnnotationName).ToArray();
                if (dims.Length!=1) return false;
                old = Read(drawing,dims[0]);
                if (old==null || !MatchesPosition(old,Read(drawing,dims[0]),new P())) return false;
                paper = new Paper(drawing,old);
            }
            catch (COMException) { return false; }
            catch (InvalidOperationException) { return false; }
            int attempts=0;
            foreach (P move in Moves(old.Position,new P(old.First),new P(old.Last),old.Ink))
            {
                if (!paper.Clear(Shift(old.Ink,move))) continue;
                bool accepted=false;
                try
                {
                    P at=old.Position+move;
                    if (old.A.SetPosition2(at.X,at.Y,0) && MatchesPosition(old,Read(drawing,old.D),move))
                    {
                        Report trial=Inspect(drawing,current);
                        if (Safe(current,trial,issue) && MatchesPosition(old,Read(drawing,old.D),move))
                        {
                            accepted=true;
                            current=trial;
                            log(issue.AnnotationName+" · 沿原尺寸线移字 "+Sw.F(move.Norm*1000)+" mm，已核对关联、箭头和图面。");
                            return true;
                        }
                    }
                }
                catch (COMException) { }
                finally { if (!accepted) RestoreLabel(drawing,old,current); }
                if (++attempts>=4) break;
            }
            return false;
        }

        internal static bool Fresh(ModelDoc2 drawing,Report issues,Action<string> log){
            if(drawing==null||drawing.GetType()!=3||!String.IsNullOrWhiteSpace(drawing.GetPathName())||
                drawing.IsOpenedReadOnly()||issues==null||issues.Drawing!=drawing)return false;
            return ApplyCore(drawing,issues,false,true,log);
        }
        internal static bool Apply(ModelDoc2 drawing, Report issues, bool tangents, bool labels, Action<string> log)
        {
            if (drawing==null || drawing.GetType()!=(int)swDocumentTypes_e.swDocDRAWING || drawing.IsOpenedReadOnly() ||
                String.IsNullOrEmpty(drawing.GetPathName()) || !File.Exists(drawing.GetPathName()))
                throw new InvalidOperationException("修复需要已经独立另存的工程图副本。");
            return ApplyCore(drawing,issues,tangents,labels,log);
        }
        static bool ApplyCore(ModelDoc2 drawing, Report issues, bool tangents, bool labels, Action<string> log){
            if (issues==null || (!tangents && !labels)) return false;
            if (log==null) log=delegate {};
            Report current=Inspect(drawing,issues);
            bool hidden=tangents && Hide(drawing,ref current,log);
            bool changed=hidden;
            if (labels)
            {
                var queue=current.Issues.Where(f => Eligible(f) && issues.Issues.Any(g => Eligible(g) && SameItem(g,f)))
                    .GroupBy(f => new { f.ViewName,f.AnnotationName }).Select(g => g.First()).ToList();
                foreach (Finding f in queue)
                {
                    if (!Has(current,f)) continue;
                    if (current.Issues.Any(x => SameItem(x,f) && !Eligible(x)) ||
                        !TryLabel(drawing,f,ref current,log))
                        log(f.AnnotationName+" · 未确认安全的移字位置，保留原标注待核。");
                    else changed=true;
                }
            }
            if (changed)
            {
                Report final=Inspect(drawing,current);
                if (!Safe(current,final,null) || (hidden && Page.Tangents(drawing,false)!=0))
                    throw new InvalidOperationException("最终核验与试改结果不一致，请丢弃修复副本。");
            }
            return changed;
        }
    }
}