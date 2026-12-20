using System;
using System.IO;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using System.Collections.Generic;
using SwDesk;

internal class WindowChecks
{
    static IEnumerable<Control> Descend(Control root){
        foreach(Control c in root.Controls){
            yield return c;
            foreach(Control sub in Descend(c))yield return sub;
        }
    }
    [STAThread]static int Main(string[] args){
        Application.EnableVisualStyles();Application.SetCompatibleTextRenderingDefault(false);
        string folder=AppDomain.CurrentDomain.BaseDirectory;
        Desktop.Icons(Path.Combine(folder,"assets"),true);
        if(args.Contains("--icons"))return 0;
        using(var window=Desktop.Window(args.Contains("--sw")?Desktop.Connect(true):null)){
            window.StartPosition=FormStartPosition.Manual;
            window.Left=-8000;window.Top=-3000;window.ShowInTaskbar=false;
            window.Show();Application.DoEvents();
            int i=0;
            foreach(var width in new[]{416,286}){
                window.ClientSize=new Size(width,width==416?785:689);Application.DoEvents();
                var panel=window.Controls[0];Console.WriteLine("pane "+panel.ClientSize);
                foreach(string page in new[]{"出图","历史","设置","明细","材料"}){
                    var btn=Descend(panel).OfType<Button>().First(b=>b.Visible&&b.Text==page);
                    btn.PerformClick();Application.DoEvents();
                    using(var bmp=new Bitmap(panel.Width,panel.Height)){
                        panel.DrawToBitmap(bmp,new Rectangle(0,0,panel.Width,panel.Height));
                        int index=page=="材料"?(width==416?8:9):i++;
                        bmp.Save(Path.Combine(folder,"page"+index+".png"),System.Drawing.Imaging.ImageFormat.Png);
                    }
                    foreach(var item in Descend(panel).Where(c=>c.Visible&&c is Button))
                        Console.WriteLine(page+" "+item.Text+" "+item.Bounds);
                }
            }
            window.Close();
        }
        return 0;
    }
}
