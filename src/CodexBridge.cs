#if !OFFLINE_EDITION
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace SwDesk
{
    // The optional ChatGPT channel has no SW references. Never launch a shell, an
    // installer, a sign-in flow or an API fallback. Only fixed arguments reach argv.
    internal static class CodexBridge
    {
        const string Offline = "离线模式已锁定，未启动 Codex。";
        const string Login = "请先在官方 Codex 中使用 ChatGPT 登录，确认 codex login status 显示 ChatGPT 后重试。";
        const string Incompatible = "此 Codex CLI 不支持所需的隔离参数，请更新官方 Codex 后重试。";
        const string Failed = "Codex 未完成。请核对本机权限、Codex 版本、企业策略、网络与订阅用量。未自动重试。";
        const string SchemaName = "schema.json";
        const string Publisher = "OpenAI OpCo, LLC";
        static readonly UTF8Encoding Utf8 = new UTF8Encoding(false, true);
        // An ignored user config can otherwise make exec look in a different
        // credential store. Check both the normal login and the exact per-run
        // store. Never force a login method, which can log out a mismatched user.
        const string AuthStore = "-c cli_auth_credentials_store=auto";
        internal const string StatusArguments = AuthStore + " login status";

        // Do not use --ignore-rules, --trust, --dangerously-* or a writable sandbox.
        // Managed requirements still apply. A CLI is an independent client, not an
        // API-level tools=[] guarantee. Never relax a restriction on failure.
        internal const string Arguments =
            "exec --sandbox read-only --skip-git-repo-check --ephemeral --ignore-user-config --strict-config" +
            " --color never --output-schema " + SchemaName + " " + AuthStore +
            " --disable shell_tool --disable unified_exec --disable shell_snapshot --disable shell_snapshot_v2" +
            " --disable apps --disable enable_mcp_apps --disable plugins --disable remote_plugin --disable hooks" +
            " --disable memories --disable external_agent_memory_import --disable multi_agent --disable multi_agent_v2" +
            " --disable computer_use --disable view_image --disable image_generation --disable code_mode_host" +
            " --disable skill_mcp_dependency_install --disable browser_use_external" +
            " -c approval_policy=never -c web_search=disabled -c model_provider=openai" +
            " -c shell_environment_policy.inherit=none -c history.persistence=none" +
            " -c features.code_mode.enabled=false -c skills.bundled.enabled=false -c skills.include_instructions=false" +
            " -c memories.generate_memories=false -c memories.use_memories=false -c mcp_servers={}" +
            " -c project_doc_max_bytes=0 -c project_root_markers=['" + SchemaName + "'] -";

        sealed class Problem : InvalidOperationException { internal Problem(string text) : base(text) {} }

        internal static string Describe()
        {
            if (RuleAssistant.OfflineOnly) return Offline;
            try { return Execute(null, null, false); }
            catch (Problem) { throw; }
            catch { throw new Problem("无法检查 Codex。请确认临时目录可写、官方程序已安装且公司策略允许运行。"); }
        }

        internal static string Ask(string approvedPrompt, string schemaJson)
        {
            if (RuleAssistant.OfflineOnly) throw new Problem(Offline);
            bool review;
            if (!Approved(approvedPrompt, schemaJson, out review))
                throw new Problem("仅支持工作台已确认的规则或匿名复核摘要，未发起请求。");
            try { return Execute(approvedPrompt, schemaJson, review); }
            catch (Problem) { throw; }
            catch { throw new Problem(Failed); }
        }

        // Require a byte-for-byte match to one of the two in-process envelopes.
        // In particular there is no caller-selectable schema, path, role or command.
        internal static bool Approved(string prompt, string schema, out bool review)
        {
            review = false;
            if (String.IsNullOrEmpty(prompt) || prompt.Length > 18000 || String.IsNullOrEmpty(schema) || schema.Length > 2048) return false;
            try {
                var json = new JavaScriptSerializer { RecursionLimit = 12, MaxJsonLength = 18000 };
                review = schema == json.Serialize(RuleAssistant.Schema(true));
                if (!review && schema != json.Serialize(RuleAssistant.Schema(false))) return false;
                string payload = prompt.Substring(prompt.LastIndexOf('\n') + 1);
                if (!payload.StartsWith("{\"input\":\"", StringComparison.Ordinal) || !payload.EndsWith("\"}", StringComparison.Ordinal)) return false;
                string input = json.Deserialize<string>(payload.Substring(9, payload.Length - 10));
                Utf8.GetByteCount(prompt);
                return String.Equals(prompt, RuleAssistant.CodexPrompt(input, review), StringComparison.Ordinal);
            } catch { return false; }
        }

        // JavaScriptSerializer also accepts JavaScript syntax. Check strict JSON
        // first, including duplicate fields, escapes and trailing non-JSON output.
        internal static string StrictResult(string raw, bool review)
        {
            const string Space = @"[ \r\n\t]*";
            const string Quoted = @"""(?>[^""\\\x00-\x1f]|\\(?:[""\\/bfnrt]|u[0-9a-fA-F]{4}))*""";
            const string Strings = Space + ":" + Space + @"\[" + Space + "(?:" + Quoted + Space + "(?:," + Space + Quoted + Space + ")*)?" + @"\]";
            const string Rules = "\"rules\"" + Strings;
            const string Review = "\"review\"" + Strings;
            const string Comma = Space + "," + Space;
            string keys = review ? Review : "(?:" + Rules + Comma + Review + "|" + Review + Comma + Rules + ")";
            string format = @"\A" + Space + @"\{" + Space + keys + Space + @"\}" + Space + @"\z";
            if (raw != null && raw.Length <= 131072) {
                try {
                    if (Regex.IsMatch(raw, format, RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(500))) {
                        foreach (string line in RuleAssistant.ParseResult(raw, review)) Utf8.GetByteCount(line);
                        return raw.Trim(' ', '\t', '\r', '\n');
                    }
                } catch { }
            }
            throw new Problem("Codex 返回格式或内容不符合约定，结果已丢弃，原设置与本机检查保留。");
        }

        static string Execute(string prompt, string schema, bool review)
        {
            using (FileStream binary = Locate()) {
                string dir = Path.Combine(Path.GetTempPath(), "SwDesk_" + Guid.NewGuid().ToString("N"));
                if (!LocalPath(dir) || Directory.Exists(dir)) throw new Problem("请使用可写的本机临时目录。");
                Directory.CreateDirectory(dir);
                string file = Path.Combine(dir, SchemaName);
                bool created = false;
                try {
                    if ((File.GetAttributes(dir) & FileAttributes.ReparsePoint) != 0 || Directory.EnumerateFileSystemEntries(dir).Any())
                        throw new Problem("无法创建独立的本机临时目录。");
                    var version = Run(binary.Name, dir, "--version", null);
                    string name = VersionLabel(version.Code, version.Output);
                    if (name == null) throw new Problem(Incompatible);
                    string info = name + "（已验证 OpenAI 签名）\r\n" + DisplayLocation(binary.Name) + "\r\n";
                    var help = Run(binary.Name, dir, "exec --help", null);
                    if (help.Code != 0 || !Compatible(help.Output)) throw new Problem(info + Incompatible);
                    var status = Run(binary.Name, dir, "login status", null);
                    if (ChatGpt(status.Code, status.Output, status.Error))
                        status = Run(binary.Name, dir, StatusArguments, null);
                    if (!ChatGpt(status.Code, status.Output, status.Error)) {
                        if (prompt == null) throw new Problem(info + "未确认 ChatGPT 登录。\r\n" + Login);
                        throw new Problem(Login);
                    }
                    if (prompt == null) return info + "已使用 ChatGPT 登录。";
                    if (RuleAssistant.OfflineOnly) throw new Problem(Offline);
                    if (Directory.EnumerateFileSystemEntries(dir).Any()) throw new Problem("临时目录状态异常，已停止提交。");
                    using (var stream = new FileStream(file, FileMode.CreateNew, FileAccess.Write, FileShare.Read)) {
                        created = true;
                        byte[] bytes = Utf8.GetBytes(schema);
                        stream.Write(bytes, 0, bytes.Length);
                        stream.Flush();
                        var result = Run(binary.Name, dir, Arguments, prompt);
                        if (result.Code != 0) throw new Problem(Failed);
                        return StrictResult(result.Output, review);
                    }
                } finally {
                    // Never recurse through an unexpected directory or remove other files.
                    try { if (created) File.Delete(file); } catch { }
                    try { Directory.Delete(dir, false); } catch { }
                }
            }
        }

        internal static string DisplayLocation(string path)
        {
            // File locations are useful locally, but a custom directory name can
            // contain an account, customer, or project identifier.
            foreach (string key in new[] { "ProgramFiles", "LOCALAPPDATA", "APPDATA", "USERPROFILE" }) {
                string root = Environment.GetEnvironmentVariable(key);
                if (String.IsNullOrEmpty(root) || !path.StartsWith(root + "\\", StringComparison.OrdinalIgnoreCase)) continue;
                string tail = path.Substring(root.Length);
                if (Regex.IsMatch(tail, @"\A\\(?:WindowsApps\\OpenAI\.Codex_[A-Za-z0-9_.-]+\\app\\resources|(?:Programs\\)?Codex\\resources|\.local\\bin|\.codex\\bin)\\codex\.exe\z", RegexOptions.IgnoreCase))
                    return "%" + key + "%" + tail;
                return "%" + key + @"%\…\codex.exe";
            }
            return path.Substring(0, 2) + @"\…\codex.exe";
        }

        internal static string VersionLabel(int code, string output)
        {
            string text = (output ?? "").Trim();
            return code == 0 && Regex.IsMatch(text, @"\Acodex-cli [0-9]{1,5}\.[0-9]{1,5}\.[0-9]{1,5}(?:[-+][A-Za-z0-9.+-]{1,48})?\z") ? text : null;
        }

        internal static bool Compatible(string help)
        {
            string[] flags = { "--sandbox", "read-only", "--skip-git-repo-check", "--ephemeral", "--ignore-user-config", "--output-schema", "--disable", "--strict-config", "--color" };
            return help != null && flags.All(help.Contains);
        }

        internal static bool ChatGpt(int code, string output, string error)
        {
            if (code != 0) return false;
            string[] lines = ((output ?? "") + "\n" + (error ?? "")).Split(new[] { '\n', '\r' }, StringSplitOptions.RemoveEmptyEntries);
            var status = lines.Select(t => t.Trim()).Where(t => t.StartsWith("Logged in", StringComparison.OrdinalIgnoreCase) ||
                t.StartsWith("Not logged", StringComparison.OrdinalIgnoreCase)).ToArray();
            return status.Length == 1 && String.Equals(status[0], "Logged in using ChatGPT", StringComparison.OrdinalIgnoreCase);
        }

        internal static bool LocalPath(string path)
        {
            try {
                if (String.IsNullOrEmpty(path) || !Regex.IsMatch(path, @"\A[A-Za-z]:\\[^:*?""<>|\x00-\x1F]+\z") ||
                    !String.Equals(Path.GetFullPath(path), path, StringComparison.OrdinalIgnoreCase)) return false;
                return new DriveInfo(Path.GetPathRoot(path)).DriveType == DriveType.Fixed;
            } catch { return false; }
        }

        internal static IEnumerable<string> Candidates(string configured, string path, IEnumerable<string> running)
        {
            if (!String.IsNullOrWhiteSpace(configured)) { yield return configured.Trim().Trim('"'); yield break; }
            foreach (string folder in (path ?? "").Split(';')) {
                string root = folder.Trim().Trim('"').TrimEnd('\\');
                if (LocalPath(root)) yield return Path.Combine(root, "codex.exe");
            }
            foreach (string exe in running) {
                if (!LocalPath(exe)) continue;
                string root = Path.GetDirectoryName(exe);
                if (String.Equals(Path.GetFileName(root), "resources", StringComparison.OrdinalIgnoreCase)) yield return exe;
                else yield return Path.Combine(root, "resources", "codex.exe");
            }
        }

        static IEnumerable<string> Running()
        {
            Process[] processes = Process.GetProcessesByName("Codex");
            try {
                foreach (var p in processes) {
                    string path = null;
                    try { path = p.MainModule.FileName; } catch { }
                    if (!String.IsNullOrEmpty(path)) yield return path;
                }
            } finally { foreach (var p in processes) p.Dispose(); }
        }

        internal static FileStream Locate()
        {
            string configured = Environment.GetEnvironmentVariable("SWDESK_CODEX_EXE");
            foreach (string path in Candidates(configured, Environment.GetEnvironmentVariable("PATH"), Running()).Distinct(StringComparer.OrdinalIgnoreCase)) {
                var trusted = OpenVerified(path);
                if (trusted != null) return trusted;
            }
            if (!String.IsNullOrWhiteSpace(configured))
                throw new Problem("SWDESK_CODEX_EXE 无效。请指定本机带 OpenAI 有效签名的命令行 codex.exe 绝对路径。");
            throw new Problem("找不到可验证的官方 Codex CLI。请打开 Codex 桌面版，或将官方 codex.exe 加入 PATH，也可设置 SWDESK_CODEX_EXE 为其绝对路径。");
        }

        // Refuse aliases, redirected paths and GUI executables before any launch.
        // The same open handle stays locked for reading throughout the exchange.
        internal static FileStream OpenVerified(string path)
        {
            FileStream input = null;
            try {
                if (!LocalPath(path) || !String.Equals(Path.GetFileName(path), "codex.exe", StringComparison.OrdinalIgnoreCase)) return null;
                input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
                var full = new StringBuilder(32768);
                if (GetFinalPathNameByHandle(input.SafeFileHandle.DangerousGetHandle(), full, full.Capacity, 0) == 0 ||
                    !String.Equals(full.ToString(), @"\\?\" + path, StringComparison.OrdinalIgnoreCase) ||
                    !ConsoleImage(input) || !SignedByOpenAI(input)) return null;
                var result = input; input = null;
                return result;
            } catch { return null; }
            finally { if (input != null) input.Dispose(); }
        }

        internal static bool ConsoleImage(Stream stream)
        {
            if (stream.Length < 160) return false;
            using (var reader = new BinaryReader(stream, Encoding.ASCII, true)) {
                stream.Position = 0;
                if (reader.ReadUInt16() != 0x5A4D) return false;
                stream.Position = 60;
                int pe = reader.ReadInt32();
                if (pe < 64 || pe > stream.Length - 94) return false;
                stream.Position = pe;
                if (reader.ReadUInt32() != 0x4550) return false;
                stream.Position = pe + 24;
                if (reader.ReadUInt16() != 0x20B) return false;
                stream.Position = pe + 24 + 68;
                return reader.ReadUInt16() == 3; // IMAGE_SUBSYSTEM_WINDOWS_CUI
            }
        }

        [StructLayout(LayoutKind.Sequential)]
        struct TrustFile { public int Size; public IntPtr Name, Handle, Subject; }
        [StructLayout(LayoutKind.Sequential)]
        struct TrustData {
            public int Size; public IntPtr Callback, Client; public int Ui, Revocation, Choice;
            public IntPtr File; public int Action; public IntPtr State, Url; public int Flags, Context; public IntPtr Settings;
        }
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        static extern uint GetFinalPathNameByHandle(IntPtr file, StringBuilder path, int size, uint flags);
        [DllImport("wintrust.dll", ExactSpelling = true)]
        static extern int WinVerifyTrust(IntPtr owner, ref Guid action, ref TrustData data);
        [DllImport("wintrust.dll")] static extern IntPtr WTHelperProvDataFromStateData(IntPtr state);
        [DllImport("wintrust.dll")] static extern IntPtr WTHelperGetProvSignerFromChain(IntPtr data, int i, int counter, int j);
        [DllImport("wintrust.dll")] static extern IntPtr WTHelperGetProvCertFromChain(IntPtr signer, int i);

        static bool SignedByOpenAI(FileStream binary)
        {
            Guid action = new Guid("00AAC56B-CD44-11D0-8CC2-00C04FC295EE");
            var file = new TrustFile { Size = Marshal.SizeOf(typeof(TrustFile)), Handle = binary.SafeFileHandle.DangerousGetHandle() };
            // No UI or certificate downloads. Read the actual signer selected by
            // WinVerifyTrust, not an independent certificate from the PE file.
            var data = new TrustData { Size = Marshal.SizeOf(typeof(TrustData)), Ui = 2, Choice = 1, Action = 1, Flags = 0x1000 | 0x2000 };
            try {
                file.Name = Marshal.StringToCoTaskMemUni(binary.Name);
                data.File = Marshal.AllocCoTaskMem(file.Size);
                Marshal.StructureToPtr(file, data.File, false);
                if (WinVerifyTrust(new IntPtr(-1), ref action, ref data) != 0 || data.State == IntPtr.Zero) return false;
                IntPtr context = WTHelperProvDataFromStateData(data.State);
                if (context == IntPtr.Zero) return false;
                IntPtr signer = WTHelperGetProvSignerFromChain(context, 0, 0, 0);
                if (signer == IntPtr.Zero) return false;
                IntPtr cert = WTHelperGetProvCertFromChain(signer, 0);
                if (cert == IntPtr.Zero) return false;
                using (var leaf = new X509Certificate2(Marshal.ReadIntPtr(cert, IntPtr.Size))) {
                    var subject = leaf.SubjectName.Decode(X500DistinguishedNameFlags.UseNewLines);
                    return leaf.GetNameInfo(X509NameType.SimpleName, false) == Publisher &&
                        subject.Split('\n').Any(s => s.Trim() == "O=\"" + Publisher + "\"" || s.Trim() == "O=" + Publisher);
                }
            } finally {
                if (data.State != IntPtr.Zero) { data.Action = 2; WinVerifyTrust(new IntPtr(-1), ref action, ref data); }
                Marshal.FreeCoTaskMem(data.File);
                Marshal.FreeCoTaskMem(file.Name);
            }
        }

        // Drop inherited API keys, model/provider overrides, project context,
        // proxies with credentials and terminal integrations. Authentication is
        // performed exclusively by the verified CLI with its existing profile.
        internal static ProcessStartInfo StartInfo(string exe, string directory, string arguments)
        {
            var psi = new ProcessStartInfo(exe, arguments) {
                UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = directory,
                RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
                StandardOutputEncoding = Utf8, StandardErrorEncoding = Utf8
            };
            psi.EnvironmentVariables.Clear();
            string[] allow = { "SystemRoot", "WINDIR", "SystemDrive", "USERPROFILE", "APPDATA", "LOCALAPPDATA",
                "ProgramData", "ProgramFiles", "HOMEDRIVE", "HOMEPATH", "TMP", "TEMP", "CODEX_HOME" };
            foreach (string key in allow) {
                string value = Environment.GetEnvironmentVariable(key);
                if (!String.IsNullOrWhiteSpace(value)) {
                    if (key == "CODEX_HOME" && !LocalPath(value.TrimEnd('\\'))) throw new Problem("CODEX_HOME 须使用现有的本机配置目录。");
                    psi.EnvironmentVariables[key] = value;
                }
            }
            psi.EnvironmentVariables["PATH"] = Environment.SystemDirectory;
            return psi;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct Limits {
            public long ProcessTime, JobTime; public uint Flags; public UIntPtr MinSet, MaxSet;
            public uint Active; public UIntPtr Affinity; public uint Priority, Scheduling;
            public ulong Read, Write, Other, ReadBytes, WriteBytes, OtherBytes;
            public UIntPtr ProcessMemory, JobMemory, ProcessPeak, JobPeak;
        }
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern IntPtr CreateJobObject(IntPtr attributes, string name);
        [DllImport("kernel32.dll")] static extern bool SetInformationJobObject(IntPtr job, int type, ref Limits limits, int length);
        [DllImport("kernel32.dll")] static extern bool AssignProcessToJobObject(IntPtr job, IntPtr process);
        [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr handle);

        sealed class Reply { internal int Code; internal string Output, Error; }
        static Reply Run(string exe, string directory, string arguments, string prompt)
        {
            if (RuleAssistant.OfflineOnly) throw new Problem(Offline);
            using (var process = new Process { StartInfo = StartInfo(exe, directory, arguments) }) {
                IntPtr job = CreateJobObject(IntPtr.Zero, null);
                if (job == IntPtr.Zero) throw new Problem("无法创建受限 Codex 进程，未发送内容。");
                try {
                    // JOB_OBJECT_LIMIT_ACTIVE_PROCESS and KILL_ON_JOB_CLOSE.
                    var limits = new Limits { Flags = 0x2008, Active = 1 };
                    if (!SetInformationJobObject(job, 9, ref limits, Marshal.SizeOf(typeof(Limits)))) throw new Problem("无法限制子进程，未发送内容。");
                    if (RuleAssistant.OfflineOnly) throw new Problem(Offline);
                    if (!process.Start()) throw new Problem("无法启动官方 Codex CLI。");
                    if (!AssignProcessToJobObject(job, process.Handle) && !(prompt == null && process.HasExited)) {
                        try { process.Kill(); } catch { }
                        throw new Problem("当前环境无法限制 Codex 子进程，未发送内容。请联系管理员。");
                    }
                    Task<string> stdout = Task.Run(() => ReadLimited(process.StandardOutput, 131072));
                    bool status = arguments == "login status" || arguments == StatusArguments;
                    Task<string> stderr = Task.Run(() => ReadLimited(process.StandardError, status ? 16384 : 0));
                    Task stdin = Task.Run(() => {
                        using (Stream input = process.StandardInput.BaseStream) {
                            if (prompt == null) return;
                            if (RuleAssistant.OfflineOnly) throw new Problem(Offline);
                            var bytes = Utf8.GetBytes(prompt);
                            input.Write(bytes, 0, bytes.Length);
                        }
                    });
                    if (!process.WaitForExit(prompt == null ? 10000 : 100000) ||
                        !Task.WaitAll(new Task[] { stdin, stdout, stderr }, 2500))
                        throw new Problem("Codex 响应超时，已终止本次调用，未自动重试。");
                    if (stdout.Result == null || stderr.Result == null) throw new Problem("Codex 响应超出限制，内容已丢弃。");
                    return new Reply { Code = process.ExitCode, Output = stdout.Result, Error = stderr.Result };
                } finally { CloseHandle(job); }
            }
        }

        internal static string ReadLimited(TextReader reader, int limit)
        {
            var text = new StringBuilder();
            var chars = new char[4096];
            int read;
            while ((read = reader.Read(chars, 0, chars.Length)) > 0) {
                if (limit > 0 && text.Length <= limit) text.Append(chars, 0, Math.Min(read, limit + 1 - text.Length));
            }
            return text.Length <= limit ? text.ToString() : null;
        }
    }
}
#endif
