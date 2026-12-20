using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;
using View = SolidWorks.Interop.sldworks.View;

namespace SwDesk
{
    // The caller owns an independent working copy. Never assign Dimension.SystemValue,
    // change a driving dimension or delete model/sketch geometry.
    internal static class DimensionRepair
    {
        const double Eps = 1e-7;
        sealed class Item
        {
            internal DisplayDimension Display;
            internal Annotation Note;
            internal string Name, Printed;
            internal int Type, Precision;
            internal double Actual;
            internal bool Overridden, Wrong, Plain, Parentheses;
            internal object[] Entities;
            internal byte[][] Keys;
            internal P A, B;
        }
        static bool Real(double n) { return !Double.IsNaN(n) && !Double.IsInfinity(n); }
        static bool Linear(int type)
        {
            return type==(int)swDimensionType_e.swLinearDimension ||
                type==(int)swDimensionType_e.swHorLinearDimension || type==(int)swDimensionType_e.swVertLinearDimension;
        }
        static byte[] Key(ModelDoc2 doc, object obj)
        {
            try { return doc.Extension.GetPersistReference3(obj) as byte[]; }
            catch (COMException) { return null; }
        }
        static byte[] Identity(ModelDoc2 doc,View view,object entity)
        {
            byte[] id=Key(doc,entity);
            if (id!=null && id.Length>0) return id;
            // Never collapse distinct assembly occurrences through part-local IDs.
            ModelDoc2 model=view.ReferencedDocument;
            return model!=null && model.GetType()==1 ? Key(model,entity) : null;
        }
        static Item Read(ModelDoc2 doc, View view, DisplayDimension dd)
        {
            try
            {
                int type=dd.Type2;
                if (!Linear(type) && type!=(int)swDimensionType_e.swDiameterDimension &&
                    type!=(int)swDimensionType_e.swRadialDimension && type!=(int)swDimensionType_e.swAngularDimension) return null;
                Annotation note=dd.GetAnnotation() as Annotation;
                var dim=dd.GetDimension2(0);
                if (note==null || dim==null || note.Visible!=(int)swAnnotationVisibilityState_e.swAnnotationVisible ||
                    note.IsDangling() || !dd.IsReferenceDim() || !dd.ShowDimensionValue || dd.Inspection || dd.IsHoleCallout() ||
                    dim.DrivenState==(int)swDimensionDrivenState_e.swDimensionDriving ||
                    dim.Tolerance==null || dim.Tolerance.Type!=(int)swTolType_e.swTolNONE) return null;
                string name=dd.GetNameForSelection();
                if (String.IsNullOrEmpty(name) || !name.EndsWith("@"+view.Name,StringComparison.OrdinalIgnoreCase)) return null;
                // Do not reinterpret a linked note, a quantity, a stock designation
                // or a shop-specific prefix/suffix as a plain linear callout.
                for (int i=1;i<=4;i++)
                    if (!String.IsNullOrWhiteSpace(dd.GetText(i))) return null;
                object[] links=Sw.Items(note.GetAttachedEntities3());
                if (links.Length==0 || links.Length>2 || links.Length!=note.GetAttachedEntityCount3() ||
                    links.Any(x=>!(x is Edge) && !(x is Vertex) && !(x is Face2))) return null;
                double value=dim.SystemValue;
                if (!Real(value) || Math.Abs(value)<1e-10) return null;
                var item=new Item { Display=dd,Note=note,Name=name,Type=type,Actual=value,Parentheses=dd.ShowParenthesis,
                    Entities=links,Keys=links.Select(x=>Identity(doc,view,x)).ToArray(),Overridden=dd.GetOverride() };
                if (item.Overridden)
                {
                    double replacement=dd.GetOverrideValue();
                    item.Wrong=Real(replacement) && Math.Abs(replacement-value)>1e-8;
                    return item;
                }
                if (!Linear(type) || links.Any(x=>x is Face2)) return item;
                var data=note.GetDisplayData() as DisplayData;
                if (data==null || data.GetArrowHeadCount()!=2 || data.GetTextCount()==0) return item;
                item.Printed=String.Join("",Enumerable.Range(0,data.GetTextCount())
                    .Select(i=>(data.GetTextAtIndex(i)??"").Trim()));
                if (!item.Printed.Any(Char.IsDigit) ||
                    item.Printed.Any(c=>!Char.IsDigit(c) && ".,()-".IndexOf(c)<0)) return item;
                double[] a=Sw.Nums(data.GetArrowHeadAtIndex2(0)), b=Sw.Nums(data.GetArrowHeadAtIndex2(1));
                if (a.Length<2 || b.Length<2) return item;
                item.A=new P(a[0],a[1]); item.B=new P(b[0],b[1]);
                item.Precision=dd.GetPrimaryPrecision2();
                item.Plain=Real(item.A.D2(item.B)) && item.A.D2(item.B)>Eps;
                return item;
            }
            catch (COMException) { return null; }
        }

        static bool SameLink(Item a,int i,Item b,int j)
        {
            if (Object.ReferenceEquals(a.Entities[i],b.Entities[j])) return true;
            byte[] x=a.Keys[i],y=b.Keys[j];
            return x!=null && x.Length>0 && y!=null && x.SequenceEqual(y);
        }
        static bool SameObjects(Item a,Item b)
        {
            if (a.Entities.Length!=b.Entities.Length) return false;
            if (a.Entities.Length==1) return SameLink(a,0,b,0);
            return (SameLink(a,0,b,0) && SameLink(a,1,b,1)) || (SameLink(a,0,b,1) && SameLink(a,1,b,0));
        }

        internal static bool Projection(P a,P b,P x,P y)
        {
            if (!(a.D2(b)>Eps && x.D2(y)>Eps)) return false;
            P u=(b-a).Unit, v=(y-x).Unit;
            if (Math.Abs(u.X*v.Y-u.Y*v.X)>1e-7) return false;
            return Math.Abs(Math.Min(a.Dot(u),b.Dot(u))-Math.Min(x.Dot(u),y.Dot(u)))<Eps &&
                   Math.Abs(Math.Max(a.Dot(u),b.Dot(u))-Math.Max(x.Dot(u),y.Dot(u)))<Eps;
        }
        static bool Duplicate(Item a,Item b)
        {
            return a!=null && b!=null && a.Plain && b.Plain && a.Name!=b.Name && a.Type==b.Type &&
                a.Parentheses==b.Parentheses && a.Precision==b.Precision && a.Printed==b.Printed &&
                Math.Abs(a.Actual-b.Actual)<1e-10 &&
                Projection(a.A,a.B,b.A,b.B) && SameObjects(a,b);
        }
        static void RestoreValue(ModelDoc2 doc,View view,Item item)
        {
            if (!item.Display.SetOverride(false,0))
                throw new InvalidOperationException(item.Name+" 未能取消覆盖，请弃用本次副本。");
            Item now=Read(doc,view,item.Display);
            if (now==null || now.Overridden || now.Name!=item.Name || now.Type!=item.Type ||
                now.Parentheses!=item.Parentheses || Math.Abs(now.Actual-item.Actual)>1e-10 || !SameObjects(item,now))
                throw new InvalidOperationException(item.Name+" 取消覆盖后关联未能确认，请弃用本次副本。");
        }
        static bool RemoveCopy(ModelDoc2 doc,View view,Item keep,Item extra)
        {
            Item a=Read(doc,view,keep.Display), b=Read(doc,view,extra.Display);
            if (!Duplicate(a,b) || !SameObjects(a,keep) || !SameObjects(b,extra)) return false;
            var before=Audit.Dims(view).Select(d=>d.GetNameForSelection()).ToList();
            if (before.Count(n=>n==b.Name)!=1 || before.Count(n=>n==a.Name)!=1) return false;
            doc.ClearSelection2(true);
            try
            {
                var sel=(SelectionMgr)doc.SelectionManager;
                if (!b.Note.Select3(false,null) || sel.GetSelectedObjectCount2(-1)!=1 ||
                    sel.GetSelectedObjectType3(1,-1)!=(int)swSelectType_e.swSelDIMENSIONS) return false;
                var picked=sel.GetSelectedObject6(1,-1) as DisplayDimension;
                if (picked==null || picked.GetNameForSelection()!=b.Name || !picked.IsReferenceDim()) return false;
                if (!doc.Extension.DeleteSelection2(0))
                    throw new InvalidOperationException("未能安全删除重复参考尺寸，请弃用本次副本。");
            }
            finally { doc.ClearSelection2(true); }
            var remaining=Audit.Dims(view).ToList();
            var names=remaining.Select(d=>d.GetNameForSelection()).OrderBy(n=>n,StringComparer.Ordinal);
            if (!names.SequenceEqual(before.Where(n=>n!=b.Name).OrderBy(n=>n,StringComparer.Ordinal)))
                throw new InvalidOperationException("删除重复标注后其他尺寸发生变化，请弃用本次副本。");
            var survivor=Read(doc,view,remaining.Single(d=>d.GetNameForSelection()==a.Name));
            if (survivor==null || !survivor.Plain || !SameObjects(a,survivor) ||
                Math.Abs(survivor.Actual-a.Actual)>1e-10 || !Projection(a.A,a.B,survivor.A,survivor.B))
                throw new InvalidOperationException("保留尺寸的实体关联未能核实，请弃用本次副本。");
            return true;
        }
        static int[] Run(ModelDoc2 d,bool write,bool wrong,bool duplicate)
        {
            int[] result={0,0};
            if (d==null || d.GetType()!=3 || (!wrong && !duplicate)) return result;
            if (write && (d.IsOpenedReadOnly() || String.IsNullOrEmpty(d.GetPathName())))
                throw new InvalidOperationException("只能在已另存的可写工程图副本中修订。");
            foreach (View view in Sw.Views(d))
            {
                var dims=Audit.Dims(view).ToList();
                var names=dims.GroupBy(q=>q.GetNameForSelection()).Where(g=>g.Count()==1).Select(g=>g.First()).ToList();
                var keepers=new List<Item>();
                foreach (DisplayDimension dd in names)
                {
                    var item=Read(d,view,dd);
                    if (item==null) continue;
                    if (wrong && item.Wrong)
                    {
                        if (write) RestoreValue(d,view,item);
                        result[0]++;
                    }
                    if (!duplicate || !item.Plain) continue;
                    var prior=keepers.FirstOrDefault(k=>Duplicate(k,item));
                    if (prior==null) keepers.Add(item);
                    else if (!write || RemoveCopy(d,view,prior,item)) result[1]++;
                }
            }
            return result;
        }
        internal static int[] Scan(ModelDoc2 d) { return Run(d,false,true,true); }
        internal static int[] Apply(ModelDoc2 d,bool wrong,bool duplicate) { return Run(d,true,wrong,duplicate); }
    }
}
