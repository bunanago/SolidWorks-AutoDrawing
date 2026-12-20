// Only for the developer-controlled fixture directory.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;
using Path = System.IO.Path;
using Environment = System.Environment;

namespace SwDesk
{
internal static partial class Fixtures
{
    private static string Folder()
    {
        string root = Path.GetFullPath(Environment.CurrentDirectory);
        string runs = Path.Combine(root, "runs");
        Require(File.Exists(Path.Combine(root, "build.ps1")) && Directory.Exists(runs) &&
            (File.GetAttributes(runs) & FileAttributes.ReparsePoint) == 0, "请从含 build.ps1 与 runs 目录的项目根目录运行。");
        string dir = Path.Combine(runs, "fixtures_" + DateTime.Now.ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture) +
            "_" + Guid.NewGuid().ToString("N").Substring(0,8));
        Require(!File.Exists(dir) && !Directory.Exists(dir), "样件目录冲突。");
        Directory.CreateDirectory(dir);
        return dir;
    }

    [STAThread] private static int Main(string[] args)
    {
        int sheetIndex = 0;
        bool assemblies = args.Length == 1 && (args[0] == "--assemblies" || args[0] == "--all");
        bool sheets = args.Length == 1 && (args[0] == "--sheets" || args[0] == "--all");
        if (args.Length == 2 && args[0] == "--sheet" && Int32.TryParse(args[1], out sheetIndex)
            && sheetIndex >= 1 && sheetIndex <= 17) sheets = true;
        if (!assemblies && !sheets)
        {
            Log("Usage: Fixtures.exe --assemblies | --sheets | --sheet 1..17 | --all (bulk runs use 1..12)");
            return 2;
        }
        bool ok = false;
        ModelDoc2 previous = null;
        try
        {
            sw=SwDesk.SwConnection.Existing()??SwDesk.SwConnection.ConnectOrStart();
            SwDesk.Compatibility.Check(sw);
            previous = sw.ActiveDoc as ModelDoc2;
            // SW cannot have two different files open with the same name. Never touch a colliding document.
            foreach (ModelDoc2 model in (sw.GetDocuments() as object[]) ?? new object[0])
            {
                string stem = Path.GetFileNameWithoutExtension(model.GetTitle()).TrimEnd(' ', '*');
                bool collides = assemblies && System.Text.RegularExpressions.Regex.IsMatch(stem, "^(P0[1-4]|A0[1-3])$",
                    System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                collides |= sheets && (sheetIndex > 0 ? stem.Equals("S" + sheetIndex.ToString("00"),StringComparison.OrdinalIgnoreCase)
                    : System.Text.RegularExpressions.Regex.IsMatch(stem, "^S(0[1-9]|1[0-2])$", System.Text.RegularExpressions.RegexOptions.IgnoreCase));
                Require(!collides, "已有同名文档，未创建样件 " + stem);
            }
            partTemplate = Template(false);
            if (assemblies) assemblyTemplate = Template(true);
            folder = Folder();
            Log("OUTPUT " + folder);
            if (assemblies) Assemblies();
            if (sheets && sheetIndex > 0) MakeSheet(sheetIndex);
            else if (sheets) for (int i = 1; i <= 12; ++i) MakeSheet(i);
            ok = true;
        }
        catch (Exception ex) { Log("FAIL " + ex); }
        finally
        {
            foreach (ModelDoc2 model in own.ToArray().Reverse())
                try { Close(model); } catch (Exception ex) { Log("CLOSE " + ex.Message); ok = false; }
            if (previous != null)
                try
                {
                    int error = 0;
                    if (sw.ActiveDoc != previous && sw.ActivateDoc3(previous.GetTitle(), false,
                        (int)swRebuildOnActivation_e.swDontRebuildActiveDoc, ref error) == null)
                    { Log("RESTORE " + error); ok = false; }
                }
                catch (COMException ex) { Log("RESTORE " + ex.Message); ok = false; }
        }
        Log(ok ? "DONE" : "STOP");
        return ok ? 0 : 1;
    }
}
}
