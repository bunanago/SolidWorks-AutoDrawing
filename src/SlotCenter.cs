using System;
using System.Linq;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;
namespace SwDesk
{
    internal sealed class Station {
        public P C;
        public List<Ref> Refs=new List<Ref>();
        internal Station(P at,Ref point){C=at;if(point!=null)Refs.Add(point);}
    }
    internal static class SlotCenter
    {
        static P Local(P point,double[] tf){P q=point.Map(tf);q.Z=0;return q;}
        static bool Close(SketchPoint point,P target){return (new P(point.X,point.Y,point.Z)-target).Norm<1e-7;}
        static bool Has(SketchPoint pt,int kind,object owner){
            foreach(SketchRelation relation in Sw.Items(pt.GetRelations()).OfType<SketchRelation>()){
                if(relation.Suppressed||relation.GetRelationType()!=kind)continue;
                foreach(object ob in Sw.Items(relation.GetDefinitionEntities2())){
                    if(ob==owner)return true;
                    if(owner is Edge&&ob is Edge){
                        var c=((Edge)owner).GetCurve() as Curve;
                        var q=((Edge)ob).GetCurve() as Curve;
                        if(c==null||q==null||!c.IsCircle()||!q.IsCircle())continue;
                        double[] t=Sw.Nums(c.CircleParams),s=Sw.Nums(q.CircleParams);
                        if((new P(t)-new P(s)).Norm<1e-7&&Math.Abs(s[6]-t[6])<1e-7)return true;
                    }
                }
            }
            return false;
        }
        static bool BoundMiddle(SketchPoint point,SketchSegment line,Maker m){
            var coords=((SketchLine)line);
            foreach(SketchRelation r in Sw.Items(point.GetRelations()).OfType<SketchRelation>()){
                var defs=Sw.Items(r.GetDefinitionEntities2()).Concat(Sw.Items(r.GetEntities())).ToArray();
#if DEV
                m.R.Say("中点关系 "+r.GetRelationType()+" · "+string.Join(",",defs.Select(d=>d==point?"中心":d==line?"同线":d is SketchPoint?"点":d is SketchLine?"线":d is Edge?"实体边":"其他")));
#endif
                if(r.Suppressed||r.GetRelationType()!=(int)swConstraintType_e.swConstraintType_ATMIDDLE)continue;
                if(defs.Contains(line)||defs.Contains(coords.GetStartPoint2())&&defs.Contains(coords.GetEndPoint2()))return true;
                // Drawing COM wrappers can be different instances for the same logical
                // sketch segment. Compare the segment ID and both constrained endpoints.
                var first=(SketchPoint)coords.GetStartPoint2();var second=(SketchPoint)coords.GetEndPoint2();
                var a=new P(first.X,first.Y,first.Z);var b=new P(second.X,second.Y,second.Z);
                foreach(SketchLine test in defs.OfType<SketchLine>()){
                    var x=(SketchPoint)test.GetStartPoint2();var y=(SketchPoint)test.GetEndPoint2();
                    if(!((Close(x,a)&&Close(y,b))||(Close(x,b)&&Close(y,a))))continue;
                    var ids=Sw.Items(((SketchSegment)test).GetID());var mine=Sw.Items(line.GetID());
                    if(ids.SequenceEqual(mine)&&ids.Length>=2)return true;
#if DEV
                    m.R.Say("中心线编号 "+string.Join(",",ids)+" / "+string.Join(",",mine));
#endif
                }
            }
            return false;
        }
        static bool End(Maker m,Profile p,SketchPoint pt,Seg arc,P target){
            m.D.ClearSelection2(true);
            if(!pt.Select4(false,null)||!m.Select(p,arc.Link,true,0))return false;
            m.D.SketchAddConstraints("sgCONCENTRIC");
            return Close(pt,target)&&Has(pt,(int)swConstraintType_e.swConstraintType_CONCENTRIC,arc.Edge);
        }
        static void Delete(Maker m,object obj){
            m.D.ClearSelection2(true);
            bool ok=obj is SketchPoint?((SketchPoint)obj).Select4(false,null):((SketchSegment)obj).Select4(false,null);
            Sw.Require(ok&&((SelectionMgr)m.D.SelectionManager).GetSelectedObjectCount2(-1)==1&&m.D.Extension.DeleteSelection2(0),
                "未能清理新建的腰孔辅助几何，已停止保存。");
        }
        static Ref LinkedMidpoint(Maker m,Profile p,Details.Slot slot){
            m.D.ClearSelection2(true);
            if(!m.Draw.ActivateView(p.Name))return null;
            var sk=(Sketch)p.V.GetSketch();if(sk==null)return null;
            double[] tf=Sw.Nums(sk.ModelToSketchTransform.ArrayData);
            P a=Local(slot.First.C,tf),b=Local(slot.Last.C,tf),c=Local(slot.Center,tf);
            var sm=m.D.SketchManager;
            bool direct=sm.AddToDB;
            SketchSegment line=null;SketchPoint center=null;bool keep=false;
            string step="轴线";
            try{
                try{sm.AddToDB=true;line=sm.CreateCenterLine(a.X,a.Y,0,b.X,b.Y,0);}
                finally{sm.AddToDB=direct;}
                if(line==null)return null;
                var xline=(SketchLine)line;
                var aPoint=(SketchPoint)xline.GetStartPoint2();var bPoint=(SketchPoint)xline.GetEndPoint2();
                step="圆弧同心";
                if(!End(m,p,aPoint,slot.First,a)||!End(m,p,bPoint,slot.Last,b))return null;
                line.Style=(int)swLineStyles_e.swLineCENTER;line.Width=(int)swLineWeights_e.swLW_THIN;
                m.D.ClearSelection2(true);
                step="中点";
                try{sm.AddToDB=true;center=sm.CreatePoint(c.X,c.Y,0);}
                finally{sm.AddToDB=direct;}
                if(center==null)return null;
                m.D.ClearSelection2(true);
                step="选中点";
                if(!center.Select4(false,null))return null;
                step="选中心线";
                if(!line.Select4(true,null))return null;
                step="点在线中";
                m.D.SketchAddConstraints("sgATMIDDLE");
                if(!BoundMiddle(center,line,m)&&center.GetRelationsCount()==0){
                    m.D.ClearSelection2(true);
                    sk.RelationManager.AddRelation(new object[]{line,center},(int)swConstraintType_e.swConstraintType_ATMIDDLE);
                }
                if(!BoundMiddle(center,line,m)||!Close(center,c))return null;
                keep=true;
                return new Ref(center,slot.Center);
            }catch(COMException){return null;}
            finally{
                if(!keep){
                    m.R.Say("腰孔辅助轴线未采用 · "+step);
                    if(center!=null)Delete(m,center);
                    if(line!=null)Delete(m,line);
                }
                m.D.ClearSelection2(true);
            }
        }
        static bool WallCenter(Maker m,Profile p,SketchPoint point,P target,Seg wall) {
            m.D.ClearSelection2(true);
            if(!point.Select4(false,null)||!m.Select(p,wall.Link,true,0))return false;
            m.D.SketchAddConstraints("sgATMIDDLE");
            if(!Close(point,target))return false;
            foreach(var r in Sw.Items(point.GetRelations()).OfType<SketchRelation>().Where(x=>!x.Suppressed&&x.GetRelationType()==12)){
                foreach(var edge in Sw.Items(r.GetDefinitionEntities2()).OfType<Edge>()){
                    var data=edge.GetCurveParams3();if(data==null)continue;
                    P a=p.Map(new P(Sw.Nums(data.StartPoint))),b=p.Map(new P(Sw.Nums(data.EndPoint)));
                    if(a.D2(wall.A)<1e-6&&b.D2(wall.B)<1e-6||a.D2(wall.B)<1e-6&&b.D2(wall.A)<1e-6)return true;
                }
            }
            return false;
        }
        static bool Cross(Maker m,Profile p,Details.Slot slot) {
            if(!m.Draw.ActivateView(p.Name))return false;
            var tf=Sw.Nums(((Sketch)p.V.GetSketch()).ModelToSketchTransform.ArrayData);
            P a=Local(slot.Wall1.Middle,tf),b=Local(slot.Wall2.Middle,tf);
            var sm=m.D.SketchManager;
            bool direct=sm.AddToDB,keep=false;
            SketchSegment segment=null;
            try{
                m.D.ClearSelection2(true);
                try{sm.AddToDB=true;segment=sm.CreateCenterLine(a.X,a.Y,0,b.X,b.Y,0);}
                finally{sm.AddToDB=direct;}
                if(segment==null)return false;
                var line=(SketchLine)segment;
                if(!WallCenter(m,p,(SketchPoint)line.GetStartPoint2(),a,slot.Wall1)||
                    !WallCenter(m,p,(SketchPoint)line.GetEndPoint2(),b,slot.Wall2))return false;
                segment.Style=(int)swLineStyles_e.swLineCENTER;segment.Width=(int)swLineWeights_e.swLW_THIN;
                keep=true;return true;
            }catch(COMException){return false;}
            finally{
                if(!keep&&segment!=null)Delete(m,segment);
                m.D.ClearSelection2(true);
            }
        }
        // A member may expose a model point or a view-local point. The
        // annotation's draggable origin is never a centre witness. Test both
        // coordinates; an end arc can share one ordinate with the midpoint.
        internal static bool NativeCenter(P first,P last,double[] raw,double[] matrix,double[] origin,double scale){
            const double tol=5e-7;
            if(raw==null||raw.Length<2||first.D2(last)<2*tol)return false;
            P local=new P(raw),mid=(first+last)*.5;
            bool seen=false;
            if(raw.Length>=3&&matrix!=null&&matrix.Length>=13){
                P projected=local.Map(matrix);
                if(projected.D2(first)<tol||projected.D2(last)<tol)return false;
                seen=projected.D2(mid)<tol;
            }
            if(origin!=null&&origin.Length>=2&&scale>0){
                P projected=new P(origin)+local*scale;
                if(projected.D2(first)<tol||projected.D2(last)<tol)return false;
                seen|=projected.D2(mid)<tol;
            }
            return seen;
        }
        static bool OwnEdge(Edge edge,Profile p,Details.Slot slot){
            var rim=new[]{slot.First,slot.Last,slot.Wall1,slot.Wall2};
            if(rim.Any(s=>s.Edge==edge))return true;
            // The same model edge can arrive through a different COM wrapper.
            // Include depth so that a projected edge from another skin cannot win.
            var cp=edge.GetCurveParams3();
            if(cp==null)return false;
            P a=p.Map(new P(Sw.Nums(cp.StartPoint))),b=p.Map(new P(Sw.Nums(cp.EndPoint)));
            return rim.Any(s=>((s.A-a).Norm<1e-7&&(s.B-b).Norm<1e-7)||
                              ((s.A-b).Norm<1e-7&&(s.B-a).Norm<1e-7));
        }
        internal static Station Resolve(Maker m,Profile p,Details.Slot slot,List<CenterMark> symbols) {
            var station=new Station(slot.Center,null);
            bool native=false;
            var origin=symbols.Count==0?null:Sw.Nums(p.V.Position);
            foreach(CenterMark mark in symbols)try{
                Annotation a=mark.GetAnnotation();
                if(a==null||a.Visible==3||a.IsDangling())continue;
                bool group=mark.IsGrouped;
                int count=group?mark.GroupCount:1;
                for(int i=0;i<count;i++){
                    if(group&&(mark.IsDeleted(i)||mark.IsDetached(i)))continue;
                    if(!NativeCenter(slot.First.C,slot.Last.C,Sw.Nums(mark.GetPosition(i)),p.M,origin,p.S))continue;
                    var edges=Sw.Items(a.GetAttachedEntities3()).OfType<Edge>().ToArray();
                    if(edges.Length>0&&!edges.Any(e=>OwnEdge(e,p,slot)))continue;
                    native=true;
                    // A group can supply a cross, but selecting the whole
                    // group cannot prove which member a dimension will use.
                    if(!group)station.Refs.Add(new Ref(mark,slot.Center));
                    break;
                }
                if(station.Refs.Count>0)break;
            }catch(COMException){}
            Ref mid=LinkedMidpoint(m,p,slot);
            if(mid!=null){
                station.Refs.Insert(0,mid);
                if(!native&&!Cross(m,p,slot))m.R.Flag(p.Name+" 腰孔中心十字线需核查。",p.Name,"");
            }
            if(station.Refs.Count==0)m.R.Flag(p.Name+" 腰孔几何中心未取得可靠关联，禁止以端部圆心代替。",p.Name,"");
            return station;
        }
    }
}
