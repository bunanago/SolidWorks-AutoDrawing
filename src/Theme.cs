using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace SwDesk
{
    internal static class Ink
    {
        internal static readonly Color Paper=Color.FromArgb(246,248,251);
        internal static readonly Color Line=Color.FromArgb(212,221,232);
        internal static readonly Color Text=Color.FromArgb(25,44,70);
        internal static readonly Color Dim=Color.FromArgb(79,99,122);
        internal static readonly Color Navy=Color.FromArgb(18,42,71);
        internal static readonly Color Blue=Color.FromArgb(18,91,184);
        internal static readonly Color Light=Color.FromArgb(225,237,253);
        internal static readonly Color Green=Color.FromArgb(0,111,91);
        internal static readonly Color Orange=Color.FromArgb(159,73,0);
        internal static Font Face(float pt,bool bold=false){return new Font("Microsoft YaHei UI",pt,bold?FontStyle.Bold:FontStyle.Regular,GraphicsUnit.Point);}
        internal static Label Label(string text,float size=9,bool bold=false,Color? color=null){
            return new Label{Text=text,Font=Face(size,bold),AutoEllipsis=true,UseMnemonic=false,TextAlign=ContentAlignment.MiddleLeft,ForeColor=color??Text,BackColor=Color.Transparent};
        }
        internal static Button Button(string text,Action act,bool main=false) {
            var b=new Button{Text=text,TextAlign=ContentAlignment.MiddleCenter,UseMnemonic=false,Cursor=Cursors.Hand,
                Font=Face(main?10:9,main),FlatStyle=FlatStyle.Flat,BackColor=main?Blue:Color.White,ForeColor=main?Color.White:Blue};
            b.FlatAppearance.BorderSize=main?0:1;b.FlatAppearance.BorderColor=Line;
            b.FlatAppearance.MouseOverBackColor=main?Color.FromArgb(13,76,162):Light;
            b.FlatAppearance.MouseDownBackColor=main?Navy:Line;
            b.Click+=(s,e)=>act();
            return b;
        }
        internal static TextBox Input(bool multi=false) {
            return new TextBox{Font=Face(9),BackColor=Color.White,ForeColor=Text,BorderStyle=BorderStyle.FixedSingle,
                Multiline=multi,ScrollBars=multi?ScrollBars.Vertical:ScrollBars.None};
        }
        internal static ComboBox Combo(params string[] data){
            var c=new ComboBox{Font=Face(9),DropDownStyle=ComboBoxStyle.DropDownList,FlatStyle=FlatStyle.Standard,IntegralHeight=true,BackColor=Color.White,ForeColor=Text};
            if(data.Length>0){c.Items.AddRange(data);c.SelectedIndex=0;}
            return c;
        }
        internal static void Logo(Graphics g,float x,float y,float size,Color main,Color secondary){
            GraphicsState state=g.Save();g.SmoothingMode=SmoothingMode.AntiAlias;
            g.TranslateTransform(x,y);g.ScaleTransform(size/40f,size/40f);
            using(var pen=new Pen(main,2.15f){LineJoin=LineJoin.Round,StartCap=LineCap.Round,EndCap=LineCap.Round})
            using(var mark=new Pen(secondary,2.1f){LineJoin=LineJoin.Round,StartCap=LineCap.Round,EndCap=LineCap.Round}){
                g.DrawPolygon(pen,new[]{new Point(5,11),new Point(19,3),new Point(35,11),new Point(35,28),new Point(21,37),new Point(5,28)});
                g.DrawLines(pen,new[]{new Point(5,11),new Point(21,20),new Point(35,11)});
                g.DrawLine(pen,21,20,21,36);
                g.DrawLines(mark,new[]{new Point(11,21),new Point(11,25),new Point(16,28)});
                g.DrawLine(mark,25,25,31,21);
            }
            g.Restore(state);
        }
    }
    internal sealed class Header:Control {
        internal bool Connected;
        internal bool Offline;
        internal int Year;
        internal int CloseSize;
        public Header(){DoubleBuffered=true;BackColor=Ink.Navy;ForeColor=Color.White;}
        protected override void OnPaint(PaintEventArgs e){
            var g=e.Graphics;
            float k=Height/46f;
            Ink.Logo(g,13*k,10*k,26*k,Color.White,Color.FromArgb(97,211,196));
            using(var f=Ink.Face(10.5f,true))using(var small=Ink.Face(8f)){
                var left=TextFormatFlags.Left|TextFormatFlags.VerticalCenter|TextFormatFlags.NoPadding;
                TextRenderer.DrawText(g,"自动出图工作台",f,new Rectangle((int)(47*k),0,(int)(112*k),Height),ForeColor,left);
                if(Width-CloseSize>238*k){
                    var col=Connected?Color.FromArgb(126,226,202):Color.FromArgb(221,231,245);
                    int right=Width-CloseSize;
                    using(var br=new SolidBrush(col))g.FillEllipse(br,right-78*k,Height*.5f-3*k,6*k,6*k);
                    TextRenderer.DrawText(g,Connected?"SW "+Year:"未连接",small,new Rectangle(right-(int)(68*k),0,(int)(66*k),Height),col,TextFormatFlags.Left|TextFormatFlags.VerticalCenter);
                }
            }
        }
    }
    internal sealed class Stack:Panel {
        internal readonly float K;
        readonly List<Action<int>> layout=new List<Action<int>>();
        int bottom;
        bool placing;
        internal Stack(float factor){
            K=factor;bottom=U(10);Dock=DockStyle.Fill;AutoScroll=true;BackColor=Ink.Paper;
            SetStyle(ControlStyles.OptimizedDoubleBuffer,true);
        }
        internal int U(int n){return (int)Math.Round(n*K);}
        internal void Space(int height){bottom+=U(height);}
        internal void Row(int height,Control element,int after=6){
            int top=bottom,h=U(height);Controls.Add(element);
            layout.Add(width=>element.SetBounds(U(14),top,width,h));bottom+=h+U(after);
        }
        internal void Pair(int height,Control first,Control second,float ratio=.5f,int after=6){
            int top=bottom,h=U(height);Controls.AddRange(new[]{first,second});
            layout.Add(width=>{
                int split=(int)((width-U(7))*ratio);
                first.SetBounds(U(14),top,split,h);second.SetBounds(U(21)+split,top,width-U(7)-split,h);
            });bottom+=h+U(after);
        }
        internal void Caption(string name){Space(3);Row(23,Ink.Label(name,8.7f,true,Ink.Dim),2);}
        internal void Detail(string message,int height=38){Row(height,Ink.Label(message,8.4f,false,Ink.Dim),4);}
        internal void Finish(){bottom+=U(10);AutoScrollMinSize=new Size(0,bottom);Reflow();}
        int tailHeight;
        internal void Tail(Control element,params Control[] hints){
            int top=bottom;
            Controls.Add(element);Controls.AddRange(hints);
            layout.Add(width=>{
                element.SetBounds(U(14),top,width,tailHeight);
                for(int i=0;i<hints.Length;i++)hints[i].SetBounds(U(14),top+tailHeight+U(i*24),width,U(24));
            });
            Space(hints.Length*24+6);
        }
        internal void TailHeight(int height){
            if(tailHeight==U(height))return;
            tailHeight=U(height);
            AutoScrollMinSize=new Size(0,bottom+tailHeight);
            Reflow();
        }
        internal void Reflow(){
            if(placing||layout==null||K<=0||IsDisposed)return;
            placing=true;
            try{
                var top=AutoScrollPosition;AutoScrollPosition=Point.Empty;
                int width=Math.Max(U(156),ClientSize.Width-U(28));
                foreach(var act in layout)act(width);
                AutoScrollPosition=new Point(0,-top.Y);PerformLayout();
            }finally{placing=false;}
        }
        protected override void OnResize(EventArgs e){base.OnResize(e);Reflow();}
    }
    internal sealed class Metrics:Panel {
        internal readonly Label Extents,Mass,Area,Thickness,Descriptor,Source;
        readonly Font compact=Ink.Face(10.4f,true),normal=Ink.Face(11.7f,true),large;
        public Metrics(){
            DoubleBuffered=true;BackColor=Color.White;
            Source=Ink.Label("未选择模型",10.5f,true);
            Descriptor=Ink.Label("请在 SW 中打开零件或装配体",8.5f,false,Ink.Dim);
            Extents=Ink.Label("—",13.5f,true,Ink.Navy);large=Extents.Font;
            Thickness=Ink.Label("板厚   —",8.6f,false,Ink.Dim);
            Mass=Ink.Label("—",10.5f,true);Area=Ink.Label("—",10.5f,true);
            Controls.AddRange(new Control[]{Source,Descriptor,Ink.Label("外形   长 × 宽 × 高    mm",8.3f,false,Ink.Dim),Extents,
                Thickness,Ink.Label("重量   kg",8.3f,false,Ink.Dim),Ink.Label("表面积   m²",8.3f,false,Ink.Dim),Mass,Area});
        }
        protected override void OnPaint(PaintEventArgs e){
            base.OnPaint(e);int h=Height,w=Width;
            using(var p=new Pen(Ink.Line)){e.Graphics.DrawRectangle(p,0,0,w-1,h-1);
                e.Graphics.DrawLine(p,0,(int)(h*.674),w,(int)(h*.674));e.Graphics.DrawLine(p,w/2,(int)(h*.674),w/2,h);}
        }
        protected override void OnResize(EventArgs e){
            base.OnResize(e);if(Controls.Count<9)return;
            int width=Width;float k=Height/197f;int edge=Math.Max(6,(int)(k*12));
            int[] top={7,32,61,79,106,139,139,158,158},hs={25,19,19,30,20,19,19,28,28};
            for(int i=0;i<9;i++){
                bool right=i==6||i==8;
                Controls[i].SetBounds(edge+(right?width/2:0),(int)(k*top[i]),Math.Max(8,(i<5?width:width/2)-edge*2),(int)(k*hs[i]));
            }
        }
        protected override void Dispose(bool disposing){
            base.Dispose(disposing);
            if(disposing){compact.Dispose();normal.Dispose();if(large!=null)large.Dispose();}
        }
        internal static string Quantity(double? value,int precision=3){
            if(!value.HasValue)return "—";
            return value.Value.ToString("0."+new string('#',precision),System.Globalization.CultureInfo.InvariantCulture);
        }
        internal void Display(string file,PartInfo v) {
            Source.Text=file;
            Descriptor.Text=v==null?"可读取当前配置的实体属性":(v.Number!=""?v.Number+"   ·   ":"")+v.Category+"   ·   "+v.Configuration;
            bool flat=v!=null&&v.Category=="钣金件";
            Controls[2].Text=flat?"展开   长 × 宽 × 板厚    mm":"外形   长 × 宽 × 高    mm";
            Extents.Text=v==null?"—":flat?Quantity(v.FlatLength)+" × "+Quantity(v.FlatWidth)+" × "+Quantity(v.Thickness):Quantity(v.Length)+" × "+Quantity(v.Width)+" × "+Quantity(v.Height);
            Extents.Font=Extents.Text.Length>24?compact:Extents.Text.Length>19?normal:large;
            Mass.Text=v==null?"—":Quantity(v.Kg,6);Area.Text=v==null?"—":Quantity(v.Area,6);
            Thickness.Text=v==null?"板厚   —":(v.Thickness.HasValue?"板厚 "+Quantity(v.Thickness)+" mm   ·   ":"")+(string.IsNullOrWhiteSpace(v.Material)?"材料未指定":v.Material);
        }
    }
}
