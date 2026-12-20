using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Web.Script.Serialization;
using SwDesk;

// This executable never requests a model completion. Optional --probe only
// checks identification/help/login if the build is explicitly online-enabled.
internal static class CodexChecks
{
    static int count;
    static void Check(bool value, string label)
    {
        if (!value) throw new Exception(label);
        ++count;
    }
    static void Reject(Action operation, string label)
    {
        try { operation(); }
        catch (InvalidOperationException e) {
            Check(!e.Message.Contains("PRIVATE") && e.InnerException == null, label);
            return;
        }
        throw new Exception(label);
    }
    static void Payloads()
    {
        var json = new JavaScriptSerializer();
        foreach (bool review in new[] { true, false }) {
            var schema = json.Serialize(RuleAssistant.Schema(review));
            var other = json.Serialize(RuleAssistant.Schema(!review));
            string prompt = RuleAssistant.CodexPrompt("图幅 A3\r\n描述 “孔×槽” \"引号\" & 小于号<\t", review);
            bool mode;
            Check(CodexBridge.Approved(prompt, schema, out mode) && mode == review, "canonical envelope");
            Check(!CodexBridge.Approved(prompt, other, out mode), "wrong schema");
            Check(!CodexBridge.Approved("PRIVATE" + prompt, schema, out mode), "prefix");
            Check(!CodexBridge.Approved(prompt + "\nPRIVATE", schema, out mode), "suffix");
            Check(!CodexBridge.Approved(prompt, schema + " ", out mode), "edited schema");
            Check(!CodexBridge.Approved(prompt.Replace("图幅", "https://PRIVATE"), schema, out mode), "address");
            Check(!CodexBridge.Approved(prompt.Replace("图幅", "PRIVATE.SLDPRT"), schema, out mode), "model");
            Check(!CodexBridge.Approved(prompt.Replace("图幅", "sk-PRIVATE0000000"), schema, out mode), "secret");
            Check(!CodexBridge.Approved(prompt.Replace("图幅", new string('a', 2501)), schema, out mode), "oversize");
            if (RuleAssistant.OfflineOnly)
                Reject(() => CodexBridge.Ask(prompt, schema), "offline");
        }
        const string result = "{\"rules\":[\"图幅 A3\"],\"review\":[]}";
        const string reverse = "{ \"review\" : [\"查\\u6838\"],\n \"rules\": [] }";
        const string reviewOnly = "{\"review\":[\"核查孔槽宽度和位置。\"]}";
        Check(CodexBridge.StrictResult("  " + result + "\n", false) == result, "strict rules");
        Check(CodexBridge.StrictResult(reverse, false) == reverse, "reverse");
        Check(CodexBridge.StrictResult(reviewOnly, true) == reviewOnly, "strict review");
        Reject(() => CodexBridge.StrictResult(result, true), "wrong mode");
        Reject(() => CodexBridge.StrictResult(reviewOnly, false), "missing field");
        string[] malformed = { null, "", "PRIVATE", "[]", "{'review':[]}", "{review:[]}", "{\"review\":[],}",
            "{\"review\":[],\"review\":[]}", "{\"review\":[null]}", "{\"review\":[1]}", "{\"review\":[\"PRIVATE\",]}",
            "{\"review\":[\"\\x61\"]}", "{\"review\":[\"PRIVATE\n\"]}", "{\"review\":[\"PRIVATE.SLDASM\"]}",
            "{\"review\":[\"验收合格\"]}", "{\"review\":[\"直接投产\"],\"extra\":1}", reviewOnly + "PRIVATE", reviewOnly + reviewOnly,
            new string(' ', 131073) + reviewOnly };
        foreach (string value in malformed) Reject(() => CodexBridge.StrictResult(value, true), "bad response");
    }
    static void Processes()
    {
        const string exe = @"C:\Program Files\Codex\resources\codex.exe";
        const string path = @"C:\Program Files\Codex\resources";
        const string gui = @"C:\Program Files\Codex\Codex.exe";
        Check(CodexBridge.Candidates(exe, path, new[] { gui }).Single() == exe, "override");
        Check(CodexBridge.Candidates("codex.cmd", path, new[] { gui }).Single() == "codex.cmd", "explicit no fallback");
        Check(CodexBridge.Candidates(null, ".;..;\"" + path + "\"", new string[0]).Single() == exe, "PATH");
        Check(CodexBridge.Candidates(null, null, new[] { gui }).Single() == exe, "desktop");
        Check(CodexBridge.Candidates(null, null, new[] { exe }).Single() == exe, "resources");
        foreach (string bad in new[] { null, "codex.exe", ".\\codex.exe", "C:codex.exe", @"\\host\share\codex.exe",
            @"C:\bad\..\codex.exe", @"C:\bad:stream\codex.exe", @"C:\bad|tool\codex.exe" })
            Check(!CodexBridge.LocalPath(bad) && CodexBridge.OpenVerified(bad) == null, "untrusted path");
        Check(CodexBridge.OpenVerified(Path.Combine(Environment.SystemDirectory, "cmd.exe")) == null, "wrong filename");
        Check(!CodexBridge.DisplayLocation(@"C:\Users\PRIVATE\codex.exe").Contains("PRIVATE"), "anonymous path");
        Check(CodexBridge.VersionLabel(0, "codex-cli 0.178.0-alpha.5\r\n") != null, "version");
        Check(CodexBridge.VersionLabel(0, "codex-cli 1.0.0\r\nPRIVATE") == null, "bad version");
        Check(CodexBridge.VersionLabel(1, "codex-cli 1.0.0") == null, "failed version");
        Check(CodexBridge.ChatGpt(0, null, "Warning only\r\nLogged in using ChatGPT\n"), "stderr status");
        Check(CodexBridge.ChatGpt(0, "Logged in using ChatGPT", null), "stdout status");
        Check(!CodexBridge.ChatGpt(0, null, "Logged in using an API key"), "api login");
        Check(!CodexBridge.ChatGpt(0, null, "Not logged in"), "no login");
        Check(!CodexBridge.ChatGpt(0, "Logged in using ChatGPT", "Logged in using API key"), "ambiguous");
        Check(!CodexBridge.ChatGpt(1, "Logged in using ChatGPT", null), "failure code");
        Check(!CodexBridge.ChatGpt(0, "Logged in using ChatGPT PRIVATE", null), "unknown status");
        Check(CodexBridge.Compatible(CodexBridge.Arguments), "arguments");
        Check(CodexBridge.StatusArguments == "-c cli_auth_credentials_store=auto login status", "matched auth check");
        Check(CodexBridge.Arguments.Contains("-c cli_auth_credentials_store=auto") &&
            !CodexBridge.Arguments.Contains("forced_login_method"), "no login changes");
        Check(!CodexBridge.Compatible(CodexBridge.Arguments.Replace("--ephemeral", "")), "required arguments");
        var info = CodexBridge.StartInfo(exe, path, CodexBridge.Arguments);
        Check(!info.UseShellExecute && info.CreateNoWindow && info.RedirectStandardInput &&
            info.RedirectStandardOutput && info.RedirectStandardError, "pipes");
        Check(info.EnvironmentVariables.Keys.Cast<string>().All(s =>
            !s.Contains("API") && !s.Contains("TOKEN") && !s.Contains("PROXY") && !s.Contains("OPENAI") &&
            !s.Contains("THREAD") && !s.Contains("PASSWORD")), "environment");
        Check(info.Arguments.EndsWith(" -", StringComparison.Ordinal), "stdin");
        foreach (string token in new[] { "--sandbox read-only", "--ephemeral", "--ignore-user-config",
            "--disable shell_tool", "--disable unified_exec", "--disable apps", "--disable plugins", "--disable memories",
            "--disable hooks", "--disable computer_use", "--disable view_image", "--disable multi_agent", "--disable shell_snapshot",
            "web_search=disabled", "project_doc_max_bytes=0", "mcp_servers={}", "approval_policy=never", "history.persistence=none" })
            Check(info.Arguments.Contains(token), "restricted CLI");
        foreach (string token in new[] { "--ignore-rules", "--trust", "--dangerously", "--json", "--add-dir", "workspace-write", "resume" })
            Check(!info.Arguments.Contains(token), "forbidden option");
        Check(CodexBridge.ReadLimited(new StringReader("中文"), 2) == "中文", "UTF-8");
        Check(CodexBridge.ReadLimited(new StringReader("PRIVATE"), 3) == null, "oversize stream");
        Check(CodexBridge.ReadLimited(new StringReader("PRIVATE"), 0) == "", "discard stderr");
        byte[] image = new byte[256];
        using (var stream = new MemoryStream(image)) {
            Check(!CodexBridge.ConsoleImage(stream), "invalid PE");
            image[0] = 0x4d; image[1] = 0x5a; image[60] = 80; image[80] = 0x50; image[81] = 0x45;
            image[104] = 0x0b; image[105] = 0x02; image[172] = 2;
            Check(!CodexBridge.ConsoleImage(stream), "GUI rejected");
            image[172] = 3;
            Check(CodexBridge.ConsoleImage(stream), "console");
        }
    }
    public static int Main(string[] args)
    {
        try {
            Payloads(); Processes();
            if (RuleAssistant.OfflineOnly) Check(CodexBridge.Describe().Contains("离线"), "offline status");
            Console.WriteLine("Codex checks passed: {0}", count);
            if (args.Contains("--verify") || args.Contains("--probe")) {
                bool verified;
                try { using (var cli = CodexBridge.Locate()) verified = cli != null; } catch { verified = false; }
                Console.WriteLine("Trusted={0}", verified);
                if (!verified) return 2;
            }
            if (args.Contains("--probe")) {
                if (RuleAssistant.OfflineOnly) { Console.WriteLine("Offline=True"); return 3; }
                string description;
                try { description = CodexBridge.Describe(); }
                catch (InvalidOperationException e) { description = e.Message; }
                bool version = description.Contains("codex-cli");
                bool status = description.Contains("已使用 ChatGPT 登录");
                bool compatible = status || description.Contains("未确认 ChatGPT 登录");
                Console.WriteLine("Version={0} Compatible={1} ChatGPT={2}", version, compatible, status);
                return status ? 0 : 4;
            }
            return 0;
        } catch { Console.WriteLine("Check failed after {0} passes.", count); return 1; }
    }
}
