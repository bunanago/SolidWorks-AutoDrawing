using System;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using SwDesk;

internal class Start
{
    [STAThread]static int Main(string[] args){
        int pid;if(args.Length==2&&args[0]=="--print"&&int.TryParse(args[1],out pid))return BatchEntry.Serve(pid);
        try{Desktop.Run(Array.IndexOf(args,"--desktop")>=0 ||
            System.IO.Path.GetFileNameWithoutExtension(Application.ExecutablePath).Contains("独立"));return 0;}
        catch(Exception ex){MessageBox.Show(ex.Message,"出图工作台",MessageBoxButtons.OK,MessageBoxIcon.Error);return 1;}
    }
}