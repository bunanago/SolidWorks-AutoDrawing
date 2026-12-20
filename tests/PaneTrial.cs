using System;
using System.Linq;
using SolidWorks.Interop.sldworks;
using SwDesk;
using Forms=System.Windows.Forms;

static class PaneTrial {
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern IntPtr GetParent(IntPtr h);
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool GetClientRect(IntPtr h,out System.Drawing.Rectangle rect);
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h,out int pid);
    static void BoundsOf(IntPtr h){
        for(int i=0;i<6&&h!=IntPtr.Zero;i++){
            int pid;GetWindowThreadProcessId(h,out pid);
            System.Drawing.Rectangle rect;GetClientRect(h,out rect);
            Console.WriteLine(i+" hwnd="+h+" pid="+pid+" visible="+IsWindowVisible(h)+" "+rect);
            h=GetParent(h);
        }
    }
    static System.Collections.Generic.IEnumerable<Forms.Control> Controls(Forms.Control parent){
        foreach(Forms.Control child in parent.Controls){
            yield return child;foreach(var sub in Controls(child))yield return sub;
        }
    }
    static void Capture(Workbench ui,string path){
        using(var b=new System.Drawing.Bitmap(ui.Width,ui.Height)){
            ui.DrawToBitmap(b,ui.ClientRectangle);b.Save(path);
        }
    }
    // End-to-end check of the same SessionPane that the portable launcher uses.
    // No settings are written, and only the public test part created by this run is used.
    static int Session(SldWorks sw){
        var root=System.IO.Path.GetFullPath("runs");
        if(!System.IO.Directory.Exists(root)||!System.IO.File.Exists("build.ps1")||sw.GetDocumentCount()!=0)return 2;
        Report r=null;
        int status=1;
        using(var session=new SessionPane(sw))using(var timer=new Forms.Timer{Interval=1000}){
            timer.Tick+=delegate{
                timer.Stop();
                try{
                    var ui=session.Content;
                    Sw.Require(PaneLayout.Fit(ui,sw.GetProcessID())&&ui.Width>110&&ui.Height>270,"Session pane is not attached.");
                    Sw.Require(sw.GetDocumentCount()==0&&sw.ActiveDoc==null,"Only an empty test session is supported");
                    r=LocalAcceptance.Generate(sw,13,root,new Settings(),Console.WriteLine);
                    Sw.Require(r.Drawing!=null&&Sw.Eq(r.Drawing.GetPathName(),r.FilePath)&&sw.ActiveDoc==r.Drawing&&
                        r.FilePath.StartsWith(root+"\\SW",StringComparison.OrdinalIgnoreCase),"Wrong sample drawing");
                    string dir=System.IO.Path.GetDirectoryName(r.FilePath);
                    session.Activate();ui.ActivatePane();ui.Refresh();
                    Capture(ui,System.IO.Path.Combine(dir,"工作台.png"));
                    var metrics=Controls(ui).OfType<Metrics>().Single();
                    Console.WriteLine("MEASURED "+metrics.Extents.Text+" "+metrics.Mass.Text+" "+metrics.Area.Text);
                    Sw.Require(metrics.Extents.Text=="180 × 100 × 2"&&metrics.Mass.Text!="—"&&metrics.Area.Text!="—",
                        "Missing metrics for active drawing");
                    var review=Controls(ui).OfType<Forms.Button>().FirstOrDefault(c=>c.Text=="复查当前工程图"&&c.Enabled&&c.Visible);
                    Sw.Require(review!=null,"No visible recheck action");
                    review.PerformClick();ui.Refresh();
                    Capture(ui,System.IO.Path.Combine(dir,"复核.png"));
                    var labels=Controls(ui).OfType<Forms.Label>().Where(x=>x.Visible).Select(x=>x.Text).ToArray();
                    Console.WriteLine("PANEL "+ui.Size+" "+string.Join(" / ",labels));
                    var ok=labels.Any(x=>x.Contains("自动复查完成"))&&labels.Any(x=>x.Contains("1 腰孔规格"));
                    Sw.Require(ok&&r.Issues.Count==0,"The visual review reported a discrepancy");
                    var pdf=(ExportPdfData)sw.GetExportFileData(1);pdf.ViewPdfAfterSaving=false;pdf.SetSheets(1,null);
                    int e=0,w=0;
                    Sw.Require(r.Drawing.Extension.SaveAs(System.IO.Path.ChangeExtension(r.FilePath,"pdf"),0,1,pdf,ref e,ref w)&&e==0,"Test PDF");
                    Console.WriteLine("PANEL PASS "+dir);status=0;
                }catch(Exception e){Console.WriteLine("PANEL ERROR "+e);}
                finally{
                    if(r!=null&&r.Drawing!=null&&sw.ActiveDoc==r.Drawing&&Sw.Eq(r.Drawing.GetPathName(),r.FilePath)&&
                        r.FilePath.StartsWith(root+"\\SW",StringComparison.OrdinalIgnoreCase))sw.CloseDoc(r.Drawing.GetTitle());
                    session.ExitThread();
                }
            };
            timer.Start();Forms.Application.Run(session);
            Console.WriteLine("remaining docs="+sw.GetDocumentCount()+" removed="+(session.Content==null));
            return sw.GetDocumentCount()==0&&session.Content==null?status:4;
        }
    }
    [STAThread]static int Main(string[] args){
        Forms.Application.EnableVisualStyles();Forms.Application.SetCompatibleTextRenderingDefault(false);
        Console.WriteLine("existing="+SwConnection.HasSession());
        var sw=Desktop.Connect(SwConnection.HasSession());
        if(sw==null){Console.WriteLine("No accessible instance. Did not start SW.");return 2;}
        int docs=sw.GetDocumentCount();
        Console.WriteLine(Compatibility.Summary(sw)+" PID "+sw.GetProcessID()+" doc count="+docs+" templates="+Sw.Templates(sw).Length);
        if(args.Contains("--session"))return Session(sw);
        if(!args.Contains("--pane")||docs!=0)return 0;
        var tab=Desktop.CreateTab(sw);
        Console.WriteLine("created");
        Workbench panel=null;
        try{
            panel=Addin.NewPanel(sw,tab);Console.WriteLine("embedded="+panel.IsHandleCreated);
            bool visible=tab.ShowView();Console.WriteLine("show="+visible);
            panel.AllowClose(delegate{});
            Console.WriteLine("Layout check="+PaneLayout.Fit(panel,sw.GetProcessID()));
            var timer=new Forms.Timer{Interval=340};
            int tick=0;
            timer.Tick+=delegate{
                tick++;
                if(tick<3)return;
                timer.Stop();
                var size=panel.ClientSize;
                using(var bmp=new System.Drawing.Bitmap(size.Width,size.Height)){
                    panel.DrawToBitmap(bmp,panel.ClientRectangle);
                    bmp.Save(System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"connected.png"));
                }
                Console.WriteLine("tab="+tab.GetTaskpaneViewWnd());BoundsOf(panel.Handle);
                if(tab.GetTaskpaneViewWnd()!=0)BoundsOf(new IntPtr(tab.GetTaskpaneViewWnd()));
                Console.WriteLine("area="+panel.ClientSize+" visible="+panel.Visible+" sw="+sw.RevisionNumber());
                Forms.Application.ExitThread();
            };
            timer.Start();Forms.Application.Run();timer.Dispose();
            return (visible&&panel.ClientSize.Width>100&&panel.ClientSize.Height>250)?0:4;
        }catch(Exception ex){Console.WriteLine("Could not embed: "+ex.Message);return 3;}
        finally{
            Console.WriteLine("remove tab="+tab.DeleteView());
            if(panel!=null)panel.Dispose();
            Console.WriteLine("remaining docs="+sw.GetDocumentCount());
        }
    }
}
