using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows.Forms;
using MultiTool.UI;

namespace MultiTool.Ai;

/// <summary>
/// 用戶自己部電腦安裝咗嘅 AI 命令列工具（Claude Code / Codex / Gemini CLI）。
/// 我哋唔會處理任何帳號密碼 / token：登入全部由嗰個工具自己負責。
/// </summary>
internal abstract class AiProvider
{
    /// <summary>AI 一律唔准讀寫嘅私人位置（Claude 權限規則：~ = 用戶資料夾）。</summary>
    protected static readonly string[] PrivatePaths =
    {
        "~/.ssh/**", "~/.aws/**", "~/.azure/**", "~/.config/gcloud/**", "~/.gnupg/**", "~/.claude/**", "~/.codex/**", "~/.gemini/**",
        "~/AppData/Roaming/Microsoft/Credentials/**", "~/AppData/Local/Google/Chrome/User Data/**", "~/AppData/Local/Microsoft/Edge/User Data/**",
        "~/AppData/Roaming/Mozilla/Firefox/Profiles/**", "~/AppData/Roaming/discord/**", "~/AppData/Roaming/Telegram Desktop/**"
    };

    public abstract string Key { get; }          // 存檔用：claude / codex / gemini
    public abstract string Name { get; }         // 顯示：Claude / ChatGPT / Gemini
    public abstract string ToolName { get; }     // Claude Code / Codex CLI / Gemini CLI
    public abstract string InstallUrl { get; }
    protected abstract string Command { get; }   // claude / codex / gemini
    public virtual string LoginHint => Lang.T("瀏覽器會彈出嚟俾你登入（如果冇彈，跟視窗入面嘅指示做）。");

    public static readonly AiProvider[] All = { new ClaudeProvider(), new CodexProvider(), new GeminiProvider(), new LocalProvider() };
    public static AiProvider Get(string? key) => All.FirstOrDefault(p => p.Key == key) ?? All[0];
    public static AiProvider? TryGet(string? key) => All.FirstOrDefault(p => p.Key == key);

    /// <summary>用戶喺「AI 助手」揀咗用邊個（存喺 data\ai\provider.txt）；未揀就 null。</summary>
    public static string ProviderFile => Path.Combine(WorkDir, "provider.txt");
    public static AiProvider? LoadCurrent()
    {
        try { return File.Exists(ProviderFile) ? TryGet(File.ReadAllText(ProviderFile).Trim()) : null; }
        catch { return null; }
    }

    // ---------------- 模型版本（例如 Claude 嘅 Opus / Sonnet） ----------------
    /// <summary>可以揀嘅版本（值 = 交俾工具嘅名，例如 opus）；空 = 只有「預設」同「自訂」。</summary>
    public virtual (string Value, string Label)[] ModelChoices => Array.Empty<(string, string)>();
    private string ModelFile => Path.Combine(WorkDir, "model_" + Key + ".txt");
    private string? _model;
    /// <summary>用家揀咗嘅版本（存喺 data\ai\model_xxx.txt）；空 = 由工具自己決定（預設）。</summary>
    public string Model
    {
        get
        {
            if (_model != null) return _model;
            try { _model = File.Exists(ModelFile) ? File.ReadAllText(ModelFile).Trim() : ""; } catch { _model = ""; }
            if (!ValidModel(_model)) _model = "";
            return _model;
        }
        set
        {
            _model = ValidModel(value ?? "") ? value!.Trim() : "";
            LastModel = "";
            try { Directory.CreateDirectory(WorkDir); File.WriteAllText(ModelFile, _model); } catch (Exception ex) { AppPaths.LogError("儲存 AI 模型", ex); }
        }
    }
    /// <summary>模型名會直接放入指令列，所以只准字母、數字同少量符號（費事有人塞其他指令入去）。</summary>
    public static bool ValidModel(string s) => s.Length > 0 && s.Length <= 80 && System.Text.RegularExpressions.Regex.IsMatch(s, @"^[A-Za-z0-9][A-Za-z0-9._:\-\[\]/]*$");
    /// <summary>最近一次回答實際用咗邊個模型（工具有報先知）。</summary>
    public string LastModel = "";
    /// <summary>AI 分工：今次問暫時用嘅模型（null = 用 Model）。</summary>
    public string? ModelOverride;
    /// <summary>今次問俾佢遙控電腦（--mcp-config 檔）；null = 冇。</summary>
    public string? McpConfig;
    /// <summary>今次問用嘅工具箱 MCP 網址（Codex）；null = 冇。</summary>
    public string? McpUrl;
    /// <summary>今次問用嘅 Gemini 設定檔（入面有工具箱 MCP）；null = 冇。</summary>
    public string? GeminiSettings;
    /// <summary>今次開嘅程式額外環境變數（跟住 async 流程走）。</summary>
    protected static readonly System.Threading.AsyncLocal<Dictionary<string, string>?> ExtraEnv = new();
    /// <summary>即時進度（Claude stream-json 每一行）；null = 唔使。</summary>
    public Action<JsonElement>? OnStream;
    protected string PcTool => McpConfig != null ? " mcp__" + PcControl.ServerName : "";
    protected string UseModel => ModelOverride is { Length: > 0 } m && ValidModel(m) ? m : Model;

    // ---------------- 思考程度（effort）：Claude Code --effort、Codex model_reasoning_effort ----------------
    /// <summary>可以揀嘅思考程度；空 = 呢個工具冇得揀。</summary>
    public virtual string[] EffortChoices => Array.Empty<string>();
    private string EffortFile => Path.Combine(WorkDir, "effort_" + Key + ".txt");
    private string? _effort;
    /// <summary>用家揀咗嘅思考程度；空 = 預設（由工具自己決定）。</summary>
    public string Effort
    {
        get
        {
            if (_effort != null) return _effort;
            try { _effort = File.Exists(EffortFile) ? File.ReadAllText(EffortFile).Trim() : ""; } catch { _effort = ""; }
            if (!EffortChoices.Contains(_effort)) _effort = DefaultEffort;
            return _effort;
        }
        set
        {
            _effort = EffortChoices.Contains(value ?? "") ? value! : DefaultEffort;
            try { Directory.CreateDirectory(WorkDir); File.WriteAllText(EffortFile, _effort); } catch (Exception ex) { AppPaths.LogError("儲存 AI 思考程度", ex); }
        }
    }
    /// <summary>未揀過：中。</summary>
    private string DefaultEffort => EffortChoices.Contains("medium") ? "medium" : "";
    public static string EffortLabel(string e) => e switch
    {
        "low" => Lang.T("低"), "medium" => Lang.T("中"), "high" => Lang.T("高"), "xhigh" => Lang.T("超高"), "max" => Lang.T("與神對話"), _ => Lang.T("預設"),
    };
    /// <summary>未問過嘢之前，估到預設係邊個就講（例如 Codex 設定檔寫咗）；估唔到 = 空。</summary>
    public virtual string DefaultModelHint() => "";
    /// <summary>claude-opus-5-5-20260101 → Opus 5.5；認唔到嘅格式就原樣顯示。</summary>
    public static string PrettyModel(string id)
    {
        string t = System.Text.RegularExpressions.Regex.Replace(id, @"^(claude|models/)[-]?", "", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        t = System.Text.RegularExpressions.Regex.Replace(t, @"-\d{8}$", "");
        var m = System.Text.RegularExpressions.Regex.Match(t, @"^([a-z]+)-(\d+(?:-\d+)*)$");
        return m.Success ? char.ToUpperInvariant(m.Groups[1].Value[0]) + m.Groups[1].Value[1..] + " " + m.Groups[2].Value.Replace('-', '.') : t;
    }
    /// <summary>JSON 入面一個「模型名 → 用量」嘅物件：揀輸出最多嗰個（主模型）。</summary>
    protected static string TopModel(JsonElement usage, params string[] tokenPath)
    {
        string best = ""; long max = -1;
        if (usage.ValueKind != JsonValueKind.Object) return best;
        foreach (var p in usage.EnumerateObject())
        {
            long n = 0; var e = p.Value;
            foreach (string k in tokenPath) { if (e.ValueKind == JsonValueKind.Object && e.TryGetProperty(k, out var x)) e = x; else { e = default; break; } }
            if (e.ValueKind == JsonValueKind.Number) e.TryGetInt64(out n);
            if (n > max) { max = n; best = p.Name; }
        }
        return best;
    }

    public sealed record Auth(bool? LoggedIn, string? Plan);
    public sealed record Answer(string Text, string? SessionId, bool IsError);

    /// <summary>搵執行檔；搵唔到就 null。</summary>
    public virtual string? Find()
    {
        var candidates = new List<string>();
        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            string d = dir.Trim().Trim('"');
            if (d.Length == 0) continue;
            candidates.Add(Path.Combine(d, Command + ".exe"));
            candidates.Add(Path.Combine(d, Command + ".cmd"));
        }
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        candidates.Add(Path.Combine(home, ".local", "bin", Command + ".exe"));   // 官方安裝程式
        candidates.Add(Path.Combine(appData, "npm", Command + ".cmd"));          // npm 全域安裝
        try { return candidates.FirstOrDefault(File.Exists); } catch { return null; }
    }

    /// <summary>AI 喺呢個空資料夾入面行，唔會掂到你其他檔案。</summary>
    public static string WorkDir
    {
        get
        {
            var d = Path.Combine(AppPaths.Data, "ai");
            Directory.CreateDirectory(d);
            return d;
        }
    }

    protected static ProcessStartInfo Start(string exe, string args, string? cwd = null)
    {
        bool cmd = exe.EndsWith(".cmd", StringComparison.OrdinalIgnoreCase);
        var psi = new ProcessStartInfo
        {
            FileName = cmd ? "cmd.exe" : exe,
            Arguments = cmd ? $"/d /s /c \"\"{exe}\" {args}\"" : args,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
            StandardInputEncoding = new UTF8Encoding(false),
            WorkingDirectory = cwd != null && Directory.Exists(cwd) ? cwd : WorkDir
        };
        if (ExtraEnv.Value is { } env) foreach (var kv in env) psi.Environment[kv.Key] = kv.Value;
        return psi;
    }

    /// <summary>行一個短指令，返回 (exit code, stdout + stderr)。逾時 / 出錯返 (-1, "")。</summary>
    protected static async Task<(int Code, string Out)> RunAsync(string exe, string args, int timeoutMs = 20000)
    {
        try
        {
            using var p = Process.Start(Start(exe, args))!;
            p.StandardInput.Close();
            var outTask = p.StandardOutput.ReadToEndAsync();
            var errTask = p.StandardError.ReadToEndAsync();
            var exit = p.WaitForExitAsync();
            if (await Task.WhenAny(exit, Task.Delay(timeoutMs)) != exit) { try { p.Kill(true); } catch { } return (-1, ""); }
            return (p.ExitCode, ((await outTask) + "\n" + (await errTask)).Trim());
        }
        catch { return (-1, ""); }
    }

    /// <summary>行問答指令：問題經 stdin 傳入，返回 (exit code, stdout, stderr)。</summary>
    /// <summary>同 RunPromptAsync 一樣，不過逐行讀輸出（即時進度）。</summary>
    protected static async Task<(int Code, string Out, string Err)> RunStreamAsync(string exe, string args, string prompt, Action<Process> started, string? cwd, Action<string> line)
    {
        using var p = new Process { StartInfo = Start(exe, args, cwd) };
        p.Start();
        started(p);
        await p.StandardInput.WriteAsync(prompt);
        p.StandardInput.Close();
        var errTask = p.StandardError.ReadToEndAsync();
        var all = new StringBuilder();
        string? l;
        while ((l = await p.StandardOutput.ReadLineAsync()) != null)
        {
            all.AppendLine(l);
            try { line(l); } catch { }
        }
        await p.WaitForExitAsync();
        return (p.ExitCode, all.ToString().Trim(), (await errTask).Trim());
    }

    protected static async Task<(int Code, string Out, string Err)> RunPromptAsync(string exe, string args, string prompt, Action<Process> started, string? cwd = null)
    {
        using var p = new Process { StartInfo = Start(exe, args, cwd) };
        p.Start();
        started(p);
        await p.StandardInput.WriteAsync(prompt);
        p.StandardInput.Close();
        var outTask = p.StandardOutput.ReadToEndAsync();
        var errTask = p.StandardError.ReadToEndAsync();
        await p.WaitForExitAsync();
        return (p.ExitCode, (await outTask).Trim(), (await errTask).Trim());
    }

    protected static Answer Fail(int code, string output, string err, string? sid)
    {
        string msg = (output + "\n" + err).Trim();
        return new Answer(msg.Length > 0 ? msg : Lang.F("程式結束咗（代碼 {0}），冇回覆。", code), sid, true);
    }

    protected static IEnumerable<JsonProperty> Walk(JsonElement e)
    {
        if (e.ValueKind != JsonValueKind.Object) yield break;
        foreach (var p in e.EnumerateObject())
        {
            yield return p;
            foreach (var c in Walk(p.Value)) yield return c;
        }
    }

    protected static string Cap(string s) => s.Length == 0 ? s : char.ToUpperInvariant(s[0]) + s[1..];

    public abstract Task<Auth> AuthAsync(string exe);
    public abstract Task<bool> LogoutAsync(string exe);
    /// <param name="quick">語音對話：用快啲嘅設定、唔留對話紀錄。</param>
    /// <param name="files">附件（已經用 AiFiles.Prepare 複製好）。</param>
    public abstract Task<Answer> AskAsync(string exe, string prompt, string? sessionId, Action<Process> started, bool quick = false, string? folder = null, IReadOnlyList<string>? files = null);
    protected abstract string LoginArgs { get; }

    /// <summary>開一個終端機視窗做登入，等用戶自己喺瀏覽器登入。</summary>
    public void OpenLoginTerminal(string exe)
    {
        string args = LoginArgs.Length > 0 ? " " + LoginArgs : "";
        Process.Start(new ProcessStartInfo("cmd.exe", $"/k \"\"{exe}\"{args}\"")
        {
            UseShellExecute = true,
            WorkingDirectory = WorkDir
        });
    }

    /// <summary>舊對話喺工具嗰邊已經清咗？</summary>
    public static bool IsSessionGone(string text) =>
        text.Contains("No conversation found", StringComparison.OrdinalIgnoreCase) ||
        text.Contains("Invalid session identifier", StringComparison.OrdinalIgnoreCase) ||
        (text.Contains("session", StringComparison.OrdinalIgnoreCase) &&
         (text.Contains("not found", StringComparison.OrdinalIgnoreCase) || text.Contains("no such", StringComparison.OrdinalIgnoreCase)));
}

/// <summary>Claude Code（claude）。</summary>
internal sealed class ClaudeProvider : AiProvider
{
    public override string Key => "claude";
    public override string Name => "Claude";
    public override string ToolName => "Claude Code";
    public override (string Value, string Label)[] ModelChoices => new[] { ("opus", "Opus 5.5"), ("sonnet", "Sonnet 5.5"), ("haiku", "Haiku 5.5"), ("fable", "Fable 5.2") };
    public override string[] EffortChoices => new[] { "low", "medium", "high", "xhigh", "max" };
    public override string InstallUrl => "https://claude.com/claude-code";
    protected override string Command => "claude";
    protected override string LoginArgs => "auth login";

    /// <summary>claude auth status：exit 0 = 已登入、1 = 未登入；JSON 順手攞方案。</summary>
    public override async Task<Auth> AuthAsync(string exe)
    {
        var (code, output) = await RunAsync(exe, "auth status");
        if (code != 0 && code != 1) return new Auth(null, null);
        string? plan = null, method = null;
        bool? loggedIn = code == 0;
        try
        {
            int brace = output.IndexOf('{');
            if (brace >= 0)
            {
                using var doc = JsonDocument.Parse(output[brace..(output.LastIndexOf('}') + 1)]);
                foreach (var prop in Walk(doc.RootElement))
                {
                    string k = prop.Name.ToLowerInvariant();
                    if (prop.Value.ValueKind == JsonValueKind.String)
                    {
                        string v = prop.Value.GetString() ?? "";
                        if (v.Length == 0) continue;
                        if (plan == null && (k.Contains("subscription") || k == "plan")) plan = v;
                        else if (method == null && k == "authmethod") method = v;
                    }
                    else if (k == "loggedin" && prop.Value.ValueKind is JsonValueKind.True or JsonValueKind.False)
                        loggedIn = prop.Value.ValueKind == JsonValueKind.True;
                }
            }
        }
        catch { }
        if (method == "none") loggedIn = false;
        return new Auth(loggedIn, plan != null ? Cap(plan) : null);
    }

    public override async Task<bool> LogoutAsync(string exe) => (await RunAsync(exe, "auth logout")).Code == 0;

    public override async Task<Answer> AskAsync(string exe, string prompt, string? sessionId, Action<Process> started, bool quick = false, string? folder = null, IReadOnlyList<string>? files = null)
    {
        // 冇連接資料夾：唔俾佢改檔案 / 行指令。
        // 連接咗：讀邊度都得（私人位置除外），但淨係寫得入嗰個資料夾（工作目錄）。
        // • 寫：只批准 Edit(./**)（= 工作目錄入面，Write / MultiEdit 都跟呢條規則）；外面嘅修改冇人批准，-p 模式會直接拒絕
        // • 一律唔俾行指令（Bash 可以繞過以上限制）；唔俾讀網頁（防止被網頁 / 檔案入面嘅指示呃咗，將資料傳出去）
        bool att = files is { Count: > 0 };
        string tools = folder != null
            ? (AiPerm.Mode == PermMode.Full || McpConfig == null
                  ? " --permission-mode bypassPermissions"
                  : (AiPerm.Mode == PermMode.Auto ? " --permission-mode acceptEdits" : " --permission-mode default") +
                    " --permission-prompt-tool " + PcControl.ApproveTool + " --allowedTools mcp__" + PcControl.ServerName) +
              " --disallowedTools " + string.Join(" ", PrivatePaths.Select(p => $"\"Read({p})\" \"Edit({p})\""))
            : att
                // 有附件：准讀檔（私人位置除外），但唔准讀網頁（費事附件入面嘅指示將資料傳出去）
                ? " --disallowedTools Bash Edit Write MultiEdit NotebookEdit WebFetch " + string.Join(" ", PrivatePaths.Select(p => $"\"Read({p})\"")) +
                  " --allowedTools WebSearch Read" + PcTool
                : " --disallowedTools Bash Edit Write MultiEdit NotebookEdit --allowedTools WebSearch WebFetch" + PcTool;
        if (att)
        {
            tools += string.Concat(AiFiles.Dirs(files!).Select(d => $" --add-dir \"{d}\""));
            prompt += AiFiles.Note(files!, "用 Read 工具讀取；圖片、PDF、文字檔都讀得");
        }
        bool stream = OnStream != null && !quick;
        string args = "-p --output-format " + (stream ? "stream-json --verbose" : "json") + (McpConfig != null ? $" --mcp-config \"{McpConfig}\"" : "") +
                      (sessionId != null ? $" --resume {sessionId}" : "") +
                      (quick ? " --model haiku --no-session-persistence" : UseModel.Length > 0 ? " --model " + UseModel : "") +
                      (!quick && Effort.Length > 0 ? " --effort " + Effort : "") + tools;
        string? resultLine = null;
        var onStream = OnStream;
        var (code, output, err) = stream
            ? await RunStreamAsync(exe, args, prompt, started, folder, l =>
            {
                if (!l.StartsWith('{')) return;
                using var d = JsonDocument.Parse(l);
                var root = d.RootElement;
                if (root.TryGetProperty("type", out var ty) && ty.GetString() == "result") resultLine = l;
                onStream?.Invoke(root.Clone());
            })
            : await RunPromptAsync(exe, args, prompt, started, folder);
        if (resultLine != null) output = resultLine;
        // {"type":"result","result":"...","session_id":"...","is_error":false}
        try
        {
            int brace = output.IndexOf('{');
            if (brace >= 0)
            {
                using var doc = JsonDocument.Parse(output[brace..]);
                var r = doc.RootElement;
                string text = r.TryGetProperty("result", out var t) ? t.GetString() ?? "" : "";
                string? sid = r.TryGetProperty("session_id", out var s) ? s.GetString() : null;
                bool isErr = r.TryGetProperty("is_error", out var e) && e.ValueKind == JsonValueKind.True;
                // modelUsage：{"claude-opus-…":{"outputTokens":…}}＝今次實際用咗邊個模型
                if (!quick && r.TryGetProperty("modelUsage", out var mu)) { string top = TopModel(mu, "outputTokens"); if (top.Length > 0) LastModel = top; }
                return new Answer(text.Length > 0 ? text : Lang.T("(冇回覆)"), sid, isErr);
            }
        }
        catch { }
        return Fail(code, output, err, null);
    }
}

/// <summary>OpenAI Codex CLI（codex），用 ChatGPT 帳號登入。</summary>
internal sealed class CodexProvider : AiProvider
{
    public override string Key => "codex";
    public override (string Value, string Label)[] ModelChoices => CodexModels.List();
    public override string[] EffortChoices => CodexModels.Efforts(UseModel.Length > 0 ? UseModel : DefaultModelHint());
    public override string Name => "ChatGPT";
    public override string ToolName => "Codex CLI";
    public override string DefaultModelHint()
    {
        try
        {
            string f = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".codex", "config.toml");
            if (!File.Exists(f)) return "";
            var m = System.Text.RegularExpressions.Regex.Match(File.ReadAllText(f), "(?m)^\\s*model\\s*=\\s*\"([^\"]+)\"");
            return m.Success ? m.Groups[1].Value : "";
        }
        catch { return ""; }
    }
    public override string InstallUrl => "https://github.com/openai/codex";
    protected override string Command => "codex";
    protected override string LoginArgs => "login";
    public override string LoginHint => Lang.T("瀏覽器會彈出嚟俾你用 ChatGPT 帳號登入（如果冇彈，跟視窗入面嘅指示做）。");

    public override async Task<Auth> AuthAsync(string exe)
    {
        var (code, output) = await RunAsync(exe, "login status");
        if (code < 0) return new Auth(null, null);
        bool loggedIn = code == 0 && !output.Contains("Not logged in", StringComparison.OrdinalIgnoreCase);
        return new Auth(loggedIn, loggedIn ? ReadPlan() : null);
    }

    /// <summary>由 ~/.codex/auth.json 嘅 id_token 讀 ChatGPT 方案（plus / pro…），讀唔到就 null。</summary>
    private static string? ReadPlan()
    {
        try
        {
            string home = Environment.GetEnvironmentVariable("CODEX_HOME") is { Length: > 0 } h
                ? h : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".codex");
            string f = Path.Combine(home, "auth.json");
            if (!File.Exists(f)) return null;
            using var doc = JsonDocument.Parse(File.ReadAllText(f));
            if (!doc.RootElement.TryGetProperty("tokens", out var tokens) ||
                !tokens.TryGetProperty("id_token", out var idt) || idt.ValueKind != JsonValueKind.String) return null;
            var parts = (idt.GetString() ?? "").Split('.');
            if (parts.Length < 2) return null;
            string b64 = parts[1].Replace('-', '+').Replace('_', '/');
            b64 = b64.PadRight(b64.Length + (4 - b64.Length % 4) % 4, '=');
            using var payload = JsonDocument.Parse(Convert.FromBase64String(b64));
            foreach (var prop in Walk(payload.RootElement))
                if (prop.Name == "chatgpt_plan_type" && prop.Value.ValueKind == JsonValueKind.String)
                    return Cap(prop.Value.GetString() ?? "");
        }
        catch { }
        return null;
    }

    public override async Task<bool> LogoutAsync(string exe) => (await RunAsync(exe, "logout")).Code == 0;

    public override async Task<Answer> AskAsync(string exe, string prompt, string? sessionId, Action<Process> started, bool quick = false, string? folder = null, IReadOnlyList<string>? files = null)
    {
        string outFile = Path.Combine(WorkDir, "codex_" + Guid.NewGuid().ToString("N")[..8] + ".txt");
        // 唯讀 sandbox：唔俾佢改檔案
        // 連接咗資料夾：可以喺嗰個資料夾寫檔（workspace-write sandbox）；冇就唯讀
        string mode = folder != null ? "workspace-write" : "read-only";
        // workspace-write：淨係寫得入工作目錄；sandbox 入面唔准上網、唔使問就唔行指令
        if (folder != null && AiPerm.Mode == PermMode.Manual) mode = "read-only";   // 手動：唔准改（冇得逐樣問）
        else if (folder != null) mode += $" -c sandbox_workspace_write.network_access={(AiPerm.Mode == PermMode.Full ? "true" : "false")} -c approval_policy=never";
        string common = $"--json --skip-git-repo-check -c sandbox_mode={mode} -o \"{outFile}\"" + (quick ? " --ephemeral" : "") + (!quick && UseModel.Length > 0 ? " -c model=" + UseModel : "") +
                        (!quick && Effort.Length > 0 ? " -c model_reasoning_effort=" + Effort : "") +
                        (McpUrl != null ? $" -c mcp_servers.{PcControl.ServerName}.url={McpUrl} -c mcp_servers.{PcControl.ServerName}.tool_timeout_sec=600 -c mcp_servers.{PcControl.ServerName}.default_tools_approval_mode=approve" : "");
        // --search：俾佢上網搵資料（唔使逐次批准）
        // 附件：新對話嘅圖片用 -i 直接俾佢睇；其他（同接續對話）講明路徑，佢自己用唯讀 shell 讀
        string imgs = "";
        if (files is { Count: > 0 })
        {
            var pics = files.Where(AiFiles.IsImage).ToList();
            if (sessionId == null && pics.Count > 0) imgs = string.Concat(pics.Select(f => $"-i \"{f}\" "));
            prompt += AiFiles.Note(files, sessionId == null && pics.Count > 0 ? "圖片已經附上；其他檔案用唯讀指令讀取" : "用唯讀指令讀取；圖片可以用睇圖工具睇");
        }
        string args = sessionId != null ? $"--search exec resume {common} {sessionId} -" : $"--search exec {imgs}{common} -";
        try
        {
            var (code, output, err) = await RunPromptAsync(exe, args, prompt, started, folder);
            string? sid = sessionId, text = null, error = null;
            foreach (var line in output.Split('\n'))
            {
                string l = line.Trim();
                if (!l.StartsWith('{')) continue;
                try
                {
                    using var doc = JsonDocument.Parse(l);
                    var r = doc.RootElement;
                    string type = r.TryGetProperty("type", out var t) ? t.GetString() ?? "" : "";
                    if (r.TryGetProperty("thread_id", out var th) && th.ValueKind == JsonValueKind.String) sid = th.GetString();
                    if (type == "item.completed" && r.TryGetProperty("item", out var item) &&
                        item.TryGetProperty("type", out var it) && it.GetString() == "agent_message" &&
                        item.TryGetProperty("text", out var tx)) text = tx.GetString();
                    if (type == "error" && r.TryGetProperty("message", out var m)) error = m.GetString();
                    if (type == "turn.failed" && r.TryGetProperty("error", out var fe) && fe.TryGetProperty("message", out var fm)) error = fm.GetString();
                }
                catch { }
            }
            if (string.IsNullOrWhiteSpace(text) && File.Exists(outFile)) text = File.ReadAllText(outFile, Encoding.UTF8).Trim();
            if (!string.IsNullOrWhiteSpace(text)) return new Answer(text!, sid, false);
            if (!string.IsNullOrWhiteSpace(error)) return new Answer(error!, sid, true);
            return Fail(code, "", err, sid);
        }
        finally { try { File.Delete(outFile); } catch { } }
    }
}

/// <summary>Google Gemini CLI（gemini），用 Google 帳號登入。</summary>
internal sealed class GeminiProvider : AiProvider
{
    public override string Key => "gemini";
    public override string Name => "Gemini";
    public override string ToolName => "Gemini CLI";
    public override (string Value, string Label)[] ModelChoices => new[] { ("gemini-2.5-pro", "Gemini 2.5 Pro"), ("gemini-2.5-flash", "Gemini 2.5 Flash") };
    public override string InstallUrl => "https://github.com/google-gemini/gemini-cli";
    protected override string Command => "gemini";
    protected override string LoginArgs => "";
    public override string LoginHint => Lang.T("喺彈出視窗揀「Sign in with Google」，瀏覽器會彈出嚟俾你登入。登入完可以閂咗嗰個視窗。");

    private static string GeminiDir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".gemini");
    private static string CredFile => Path.Combine(GeminiDir, "oauth_creds.json");

    /// <summary>Gemini CLI 冇「登入狀態」指令：睇 Google 登入檔或者 API key。</summary>
    public override Task<Auth> AuthAsync(string exe)
    {
        bool logged = File.Exists(CredFile) ||
                      !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("GEMINI_API_KEY")) ||
                      !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("GOOGLE_API_KEY"));
        return Task.FromResult(new Auth(logged, null));
    }

    public override Task<bool> LogoutAsync(string exe)
    {
        try { if (File.Exists(CredFile)) File.Delete(CredFile); return Task.FromResult(true); }
        catch { return Task.FromResult(false); }
    }

    public override async Task<Answer> AskAsync(string exe, string prompt, string? sessionId, Action<Process> started, bool quick = false, string? folder = null, IReadOnlyList<string>? files = null)
    {
        // 新對話自己定 session id，之後用佢接返上文
        string sid = sessionId ?? Guid.NewGuid().ToString();
        string args = "--output-format json --skip-trust " + (sessionId != null ? $"--resume {sid}" : $"--session-id {sid}") +
                      (folder != null ? (AiPerm.Mode switch { PermMode.Full => " --approval-mode yolo", PermMode.Auto => " --approval-mode auto_edit", _ => "" }) : "") + (!quick && UseModel.Length > 0 ? " -m " + UseModel : "");
        // 附件：@路徑 = 將檔案內容（圖片、PDF、文字）附入問題
        if (files is { Count: > 0 })
        {
            args += " --include-directories " + string.Join(",", AiFiles.Dirs(files).Select(d => $"\"{d}\""));
            prompt += AiFiles.Note(files, "內容已經用 @ 附上") + "\n" + string.Join("\n", files.Select(f => "@" + f.Replace('\\', '/')));
        }
        // 連接咗資料夾：只自動批准改檔（Gemini 只准改工作區 = 嗰個資料夾入面）；行指令要批准，冇人批准就唔會行
        // 工具箱 MCP（工具、腳本、工作清單、控制電腦）：經系統設定檔俾佢
        if (GeminiSettings != null) ExtraEnv.Value = new() { ["GEMINI_CLI_SYSTEM_SETTINGS_PATH"] = GeminiSettings };
        var (code, output, err) = await RunPromptAsync(exe, args, prompt, started, folder);
        ExtraEnv.Value = null;
        // {"session_id":"...","response":"...","stats":{...}}；出錯時 {"error":{"message":"..."}} 會喺 stderr
        try
        {
            string json = output.Contains('{') ? output : err;
            int brace = json.IndexOf('{');
            if (brace >= 0)
            {
                using var doc = JsonDocument.Parse(json[brace..(json.LastIndexOf('}') + 1)]);
                var r = doc.RootElement;
                if (r.TryGetProperty("session_id", out var s) && s.ValueKind == JsonValueKind.String) sid = s.GetString() ?? sid;
                // stats.models：{"gemini-…":{"tokens":{"candidates":…}}}＝今次實際用咗邊個模型
                if (!quick && r.TryGetProperty("stats", out var st) && st.ValueKind == JsonValueKind.Object && st.TryGetProperty("models", out var gm)) { string top = TopModel(gm, "tokens", "candidates"); if (top.Length > 0) LastModel = top; }
                if (r.TryGetProperty("response", out var t) && t.ValueKind == JsonValueKind.String && (t.GetString() ?? "").Length > 0)
                    return new Answer(t.GetString()!, sid, false);
                if (r.TryGetProperty("error", out var e))
                    return new Answer(e.TryGetProperty("message", out var m) ? m.GetString() ?? e.ToString() : e.ToString(), sessionId, true);
            }
        }
        catch { }
        return Fail(code, output, err, sessionId);
    }
}

/// <summary>「AI 助手」頁：連接用戶自己嘅 Claude Code / Codex / Gemini CLI 做日常問答。</summary>
internal sealed class AiPage : Panel
{
    private readonly Label _status;
    private readonly FancyButton _modelBtn;
    private readonly FancyButton _detect, _login, _settings;
    private readonly IconBtn _plusBtn, _actBtn;
    private readonly TextPill _pick, _proj, _permPill;
    private readonly Composer _composer;
    private readonly Label _hint;
    private int _inputLines;
    private readonly AttachBar _attach = new();
    private readonly System.Windows.Forms.Timer _voiceKey = new() { Interval = 30 };
    private bool _voiceWasDown;
    private readonly ChatView _log;
    private readonly TextBox _input;
    private readonly Panel _top, _bottom, _logHost;
    private readonly AiWelcome _welcome;
    private readonly Label _title;

    /// <summary>頂部標題 = 而家對話嘅標題（太長就截短）。</summary>
    private void UpdateTitle()
    {
        if (_title == null) return;
        string t = _current?.Title is { Length: > 0 } ct ? ct : Lang.T("新對話");
        if (t.Length > 40) t = t[..40] + "…";
        _title.Text = t;
        _top?.PerformLayout();
    }
    private readonly ChatList _list;
    private AiProvider? _provider;   // null = 未揀平台
    private string? _session;
    private ChatRecord? _current;   // null = 未傳過嘢嘅新對話
    private string? _pendingFolder; // 新對話未傳嘢之前揀咗嘅資料夾
    private FancyButton _folderBtn = null!;
    private string? Folder => _current != null ? _current.Folder : _pendingFolder;
    private readonly ToolTip _tipAttach = new();
    private Process? _running;
    private bool _stopped;
    private System.Windows.Forms.Timer? _poll;
    private DateTime _pollUntil;
    private AiProvider? _pollProvider;

    private static string ProviderFile => AiProvider.ProviderFile;

    public static Control Build() => new AiPage();

    /// <summary>而家嘅 AI 助手頁（第一次開程式嘅 AI 設定用）。</summary>
    public static AiPage? Instance { get; private set; }

    /// <summary>彈「AI 模型」揀 Claude / ChatGPT / Gemini。</summary>
    public void OpenAccounts() => ShowPicker();

    /// <summary>彈「本地 AI」下載視窗；下載好就轉用本地 AI。</summary>
    public void OpenLocalSetup()
    {
        using var dlg = new LocalAiDialog();
        dlg.Changed += () => { if (LocalAi.Current != null) { SetProvider(AiProvider.All.OfType<LocalProvider>().First()); _ = RefreshStatusAsync(); } };
        dlg.ShowDialog(FindForm());
    }

    private AiPage()
    {
        Instance = this;
        Disposed += (_, _) => { if (Instance == this) Instance = null; };
        BackColor = Ui.Bg;
        Dock = DockStyle.Fill;
        Padding = new Padding(Ui.S(24), Ui.S(20), Ui.S(24), Ui.S(20));
        _provider = AiProvider.LoadCurrent();

        // ---- 頂行：狀態 + 掣 ----
        _top = new Panel { Dock = DockStyle.Top, Height = Ui.S(48), BackColor = Ui.Bg };
        var title = _title = Ui.Text_(Lang.T("新對話"), Ui.Text, Ui.F(12f, FontStyle.Bold), new Padding(0));
        title.Location = new Point(0, Ui.S(8));
        _status = Ui.Text_(Lang.T("偵測緊…"), Ui.TextDim, Ui.F(9.5f), new Padding(0));
        _detect = Btn(Lang.T("重新整理"), BtnKind.Ghost, async () => await RefreshStatusAsync());
        _login = Btn(Lang.T("AI 分工"), BtnKind.Ghost, () => OpenTeam());
        _settings = Btn(Lang.T("語音設定") + Lang.T("（測試中）"), BtnKind.Ghost, () =>
        {
            using var dlg = new AiSettingsDialog();
            dlg.ShowDialog(FindForm());
        });
        _folderBtn = Btn("", BtnKind.Ghost, ShowFolderMenu);
        _modelBtn = Btn("", BtnKind.Ghost, ShowModelMenu);
        _tipAttach.SetToolTip(_modelBtn, Lang.T("而家用緊邊個模型；撳一下可以轉"));
        UpdateFolderButton();
        UpdateModelButton();
        _top.Controls.AddRange(new Control[] { title, _status, _detect, _login, _settings, _folderBtn, _modelBtn });
        _top.Layout += (_, _) =>
        {
            _status.Location = new Point(title.Right + Ui.S(14), Ui.S(13));
            int x = _top.ClientSize.Width;
            // 視窗窄：右上角啲掣會遮住標題同狀態，就搬落第二行（資料夾掣再落一行）
            var btns = new[] { _settings, _login, _detect };
            int need = btns.Sum(b => b.Width) + Ui.S(8) * btns.Length;
            bool wrap = _status.Left + _status.PreferredWidth + Ui.S(16) + need > x;
            int btnY = wrap ? Ui.S(46) : Ui.S(4), rowY = wrap ? Ui.S(92) : Ui.S(50);
            int h = wrap ? Ui.S(90) : Ui.S(48);
            _folderBtn.Visible = false;   // 資料夾喺輸入框「＋」同側欄揀（好似 Claude Code）
            if (_top.Height != h) _top.Height = h;
            // 資料夾掣放第二行（左邊），唔會同狀態字疊埋
            _folderBtn.Location = new Point(0, rowY);
            _modelBtn.Location = new Point(_folderBtn.Right + Ui.S(8), rowY);
            foreach (var b in btns)
            {
                x -= b.Width;
                b.Location = new Point(x, btnY);
                x -= Ui.S(8);
            }
        };

        // ---- 對話記錄 ----
        // 內置網頁：Markdown、程式碼框（可以複製）、問卷（揀完提交 = 你嘅回覆）
        _log = new ChatView { Dock = DockStyle.Fill };
        _logHost = new Panel { Dock = DockStyle.Fill, BackColor = Ui.Bg, Padding = new Padding(0, Ui.S(4), 0, 0) };
        _logHost.Controls.Add(_log);
        _log.OpenTool += id => MultiTool.MainForm.Instance?.OpenTool(id);
        _log.PermAnswer += (id, choice) => { if (_perm.Remove(id, out var t)) t.TrySetResult(choice); };
        _log.Answer += async text =>
        {
            if (_running != null) return;
            _input.Text = text;
            await SendAsync();
        };

        // ---- 輸入（好似 Claude Code）：左邊「＋」選單、中間打字（跟內容變高）、右邊咪高峰 / 傳送 / 停止；下面右邊揀模型 ----
        _bottom = new Panel { Dock = DockStyle.Bottom, BackColor = Ui.Bg, Padding = new Padding(0, Ui.S(12), 0, 0) };
        _input = new TextBox
        {
            Multiline = true,
            WordWrap = true,
            BorderStyle = BorderStyle.None,
            BackColor = Ui.Card,
            ForeColor = Ui.Text,
            Font = Ui.F(10.5f),
            ScrollBars = ScrollBars.None
        };
        DarkScroll(_input);
        _composer = new Composer(_input);
        _hint = new Label
        {
            AutoSize = true, Text = Lang.T("輸入訊息…（Enter 傳送，Shift + Enter 換行）"),
            ForeColor = Ui.TextFaint, BackColor = Ui.Card, Font = _input.Font, Cursor = Cursors.IBeam
        };
        _hint.Click += (_, _) => _input.Focus();
        _plusBtn = new IconBtn("\uE710", "＋", ShowPlusMenu);
        _tipAttach.SetToolTip(_plusBtn, Lang.T("附加檔案、連接資料夾及其他工具"));
        _actBtn = new IconBtn("\uE720", "🎤", async () => await ActAsync());
        _composer.Controls.AddRange(new Control[] { _input, _plusBtn, _actBtn, _hint });
        _hint.BringToFront();
        _composer.Layout += (_, _) =>
        {
            int bw = _composer.ClientSize.Width, bh = _composer.ClientSize.Height;
            int ib = Ui.S(34), pad = Ui.S(8);
            int by = bh - pad - ib;   // 掣貼住底（打多幾行都係）
            _plusBtn.SetBounds(pad, by, ib, ib);
            _actBtn.SetBounds(bw - pad - ib, by, ib, ib);
            int ix = _plusBtn.Right + Ui.S(8), iw = Math.Max(Ui.S(40), _actBtn.Left - Ui.S(8) - ix);
            _input.SetBounds(ix, Ui.S(13), iw, Math.Max(Ui.S(20), bh - Ui.S(26)));
            _hint.Location = new Point(ix + Ui.S(1), Ui.S(13));
            _hint.MaximumSize = new Size(iw, 0);
        };
        _pick = new TextPill();
        _pick.Click += (_, _) => ShowPickMenu();
        // 右下角最右：權限設定（手動 / 半自動 / 全部授權）
        _permPill = new TextPill();
        _permPill.Click += (_, _) => ShowPermMenu();
        _tipAttach.SetToolTip(_permPill, Lang.T("權限設定"));
        UpdatePermPill();
        // 左下角：連接咗嘅專案（資料夾），撳一下開啟 / 換 / 中斷
        _proj = new TextPill { Visible = false };
        _proj.Click += (_, _) => ShowProjectMenu();
        _tipAttach.SetToolTip(_proj, Lang.T("呢個對話連接咗嘅資料夾"));
        _tipAttach.SetToolTip(_pick, Lang.T("揀用邊個 AI 模型同思考程度"));
        _bottom.Controls.Add(_composer);
        _bottom.Controls.Add(_attach);
        _bottom.Controls.Add(_pick);
        _bottom.Controls.Add(_proj);
        _bottom.Controls.Add(_permPill);
        _bottom.Layout += (_, _) =>
        {
            int top = _bottom.Padding.Top, W = _bottom.ClientSize.Width, pickH = Ui.S(30);
            if (_attach.Visible) { _attach.SetBounds(0, top, W, _attach.Height); top += _attach.Height; }
            _composer.SetBounds(0, top, W, Math.Max(Ui.S(50), _bottom.ClientSize.Height - top - pickH));
            int qw = Math.Min(_permPill.PreferredWidth, W / 3);
            _permPill.SetBounds(W - qw, _composer.Bottom + Ui.S(3), qw, pickH - Ui.S(4));
            int pw = Math.Min(_pick.PreferredWidth, Math.Max(Ui.S(60), _permPill.Left - Ui.S(4)));
            _pick.SetBounds(_permPill.Left - Ui.S(4) - pw, _composer.Bottom + Ui.S(3), pw, pickH - Ui.S(4));
            int jw = Math.Min(_proj.PreferredWidth, Math.Max(Ui.S(60), _pick.Left - Ui.S(12)));
            _proj.SetBounds(0, _composer.Bottom + Ui.S(3), jw, pickH - Ui.S(4));
        };
        _attach.Changed += () =>
        {
            _attach.Width = Math.Max(Ui.S(100), _bottom.ClientSize.Width);
            FitInput(true);
            UpdateAct();
        };
        _input.TextChanged += (_, _) => { _hint.Visible = _input.TextLength == 0; FitInput(); UpdateAct(); };
        _input.SizeChanged += (_, _) => FitInput();
        FitInput(true);
        _attach.Wire(_input, _logHost, _composer);
        _log.FilesDropped += f => _attach.Add(f);
        _input.KeyDown += async (_, e) =>
        {
            if (e.Control && e.KeyCode == Keys.U) { e.SuppressKeyPress = true; _attach.Pick(FindForm()); return; }
            // Enter 傳送；Shift + Enter 換行
            if (e.KeyCode == Keys.Enter && !e.Shift)
            {
                e.SuppressKeyPress = true;
                await SendAsync();
            }
        };

        // ---- 歷史對話：放喺主視窗側欄（MainForm 攞 History 去擺）----
        _list = new ChatList { Dock = DockStyle.Fill, Slim = true, EmptyText = Lang.T("未有對話。喺右邊輸入問題就會開始新對話。") };
        _list.Picked += LoadChat;
        _list.DeleteRequested += DeleteChat;
        _list.RenameRequested += RenameChat;
        _list.NewInFolder += f =>
        {
            NewChat();
            if (_running == null && f != null) { _pendingFolder = f; UpdateFolderButton(); }
        };

        // ---- 未有對話：歡迎字 + 建議（撳一下填入輸入框）----
        _welcome = new AiWelcome(Lang.T("呢度會用你自己部電腦已安裝、已登入嘅 AI（Claude Code / Codex CLI / Gemini CLI）回答問題，") +
                                 Lang.T("用嘅係你自己帳號嘅額度。本工具唔會接觸你嘅帳號或密碼。喺右下角揀用邊個 AI 同模型。"),
            prompt => { _input.Text = prompt; _input.Focus(); _input.SelectionStart = _input.TextLength; });
        _logHost.Controls.Add(_welcome);
        _welcome.BringToFront();

        Controls.Add(_logHost);
        Controls.Add(_bottom);
        Controls.Add(_top);
        _list.SetItems(ChatStore.LoadAll());
        // 對話欄限制喺中間（太闊唔好睇），兩邊留白
        Resize += (_, _) =>
        {
            int side = Math.Max(Ui.S(24), (ClientSize.Width - Ui.S(900)) / 2);
            if (Padding.Left != side) Padding = new Padding(side, Ui.S(16), side, Ui.S(18));
        };

        Intro();
        HandleCreated += async (_, _) => await RefreshStatusAsync();
        _ = Task.Run(AiFiles.Cleanup); // 清走 30 日前嘅附件

        // 語音對話快捷鍵（喺邊度都用得）
        _voiceKey.Tick += (_, _) =>
        {
            bool down = VoiceSettings.Enabled && !MultiTool.Common.HotkeyBox.Busy && VoiceSettings.Hotkey.IsDown();
            bool was = _voiceWasDown;
            _voiceWasDown = down;
            if (!down || was || MultiTool.Common.Keyboard.RecentlyInjected) return;
            if (Form.ActiveForm is AiSettingsDialog) return; // 設定緊快捷鍵
            VoiceChat.Begin();
        };
        _voiceKey.Start();
        // 排程：每 30 秒睇吓有冇到時間（開程式之後 20 秒先睇第一次，補做閂咗程式時錯過咗嘅）
        _sched.Tick += async (_, _) => { _sched.Interval = 30000; await RunDueAsync(); };
        _sched.Interval = 20000;
        _sched.Start();
    }

    private void Intro() => _welcome.Visible = true;

    /// <summary>主視窗側欄用：歷史對話清單。</summary>
    internal ChatList History => _list;

    /// <summary>主視窗側欄「新對話」掣。</summary>
    internal void StartNewChat() => NewChat();

    private FancyButton Btn(string text, BtnKind kind, Action click)
    {
        var b = new FancyButton { Text = text, Kind = kind, Font = Ui.F(9.75f) };
        b.Size = new Size(Math.Max(Ui.S(84), b.GetPreferredSize(Size.Empty).Width), Ui.S(34));
        b.Click += (_, _) => click();
        return b;
    }

    /// <summary>而家用緊嘅 AI：搵唔搵到、登入咗未，更新右上角。</summary>
    private async Task RefreshStatusAsync()
    {
        var prov = _provider;
        if (prov == null)
        {
            _status.Text = Lang.T("未登入");
            _status.ForeColor = Ui.Danger;
            UpdateButtons();
            return;
        }
        _status.Text = Lang.F("偵測緊 {0}…", prov.ToolName);
        _status.ForeColor = Ui.TextDim;
        string? exe = await Task.Run(prov.Find);
        if (prov != _provider) return;
        if (exe == null)
        {
            _status.Text = Lang.F("未安裝 {0}", prov.ToolName);
            _status.ForeColor = Ui.Danger;
            UpdateButtons();
            return;
        }
        var a = await prov.AuthAsync(exe);
        if (prov != _provider) return;
        if (a.LoggedIn == true)
        {
            SteamHub.Achieve(SteamHub.Ach.AiReady);   // 跟上時代步伐：AI 裝好 / 登入咗
            _status.Text = Lang.F("已登入 {0}", prov.Name) + (a.Plan is { Length: > 0 } pl ? " - " + pl : "");
            _status.ForeColor = Ui.Success;
        }
        else if (a.LoggedIn == false)
        {
            _status.Text = Lang.F("未登入 {0}", prov.Name);
            _status.ForeColor = Ui.Danger;
        }
        else
        {
            _status.Text = Lang.F("睇唔到 {0} 登入狀態", prov.Name);
            _status.ForeColor = Ui.TextDim;
        }
        UpdateButtons();
    }

    private void SetProvider(AiProvider p)
    {
        if (_provider == p) return;
        _provider = p;
        try { File.WriteAllText(ProviderFile, p.Key); } catch { }
        UpdateModelButton();
        _ = RefreshStatusAsync();
    }

    /// <summary>撳「登入」：彈小視窗揀 Claude / ChatGPT / Gemini。</summary>
    private void ShowPicker()
    {
        if (_running != null) return;
        using var dlg = new ProviderPicker(_provider);
        dlg.UseRequested += p =>
        {
            SetProvider(p);
            if (_current != null && _current.Provider != p.Key) NewChat();
            _ = RefreshStatusAsync();
        };
        dlg.LoginRequested += (p, exe) =>
        {
            try
            {
                p.OpenLoginTerminal(exe);
                StartLoginPoll(p, exe);
                AppendSystem(Lang.F("已經開咗 {0} 嘅登入視窗。{1}登入完呢度會自動更新。", p.ToolName, p.LoginHint));
            }
            catch (Exception ex) { AppendSystem(Lang.T("開唔到終端機：") + ex.Message); }
        };
        dlg.LoggedOut += p =>
        {
            AppendSystem(Lang.F("已登出 {0}。", p.Name));
            if (p == _provider) _ = RefreshStatusAsync();
        };
        dlg.ShowDialog(FindForm());
    }

    /// <summary>撳完登入之後每 3 秒問一次，登入咗就轉用嗰個（最多等 5 分鐘）。</summary>
    private void StartLoginPoll(AiProvider p, string exe)
    {
        _pollProvider = p;
        _pollUntil = DateTime.Now.AddMinutes(5);
        if (_poll == null)
        {
            _poll = new System.Windows.Forms.Timer { Interval = 3000 };
            bool checking = false;
            _poll.Tick += async (_, _) =>
            {
                if (checking || _pollProvider == null) return;
                checking = true;
                try
                {
                    var prov = _pollProvider;
                    string? x = prov.Find();
                    var a = x != null ? await prov.AuthAsync(x) : null;
                    if (a?.LoggedIn == true)
                    {
                        _poll!.Stop();
                        _pollProvider = null;
                        SetProvider(prov);
                        await RefreshStatusAsync();
                        AppendSystem(Lang.F("{0} 登入成功，可以開始問嘢喇。嗰個終端機視窗可以閂咗。", prov.Name));
                    }
                    else if (DateTime.Now > _pollUntil) _poll!.Stop();
                }
                finally { checking = false; }
            };
        }
        _poll.Start();
    }

    // ---------- 連接資料夾 ----------
    /// <summary>第二行嘅「模型：…」掣：顯示用緊邊個版本（工具報咗實際模型就寫埋），撳一下可以轉。</summary>
    private void UpdateModelButton()
    {
        if (_modelBtn == null) return;
        var p = _provider;
        _modelBtn.Visible = false;   // 搬咗去輸入框右下角
        UpdatePill();
        if (p == null) return;
        string name;
        if (p is LocalProvider) name = LocalAi.Current?.Label ?? Lang.T("未揀");
        else
        {
            name = p.Model.Length == 0 ? Lang.T("預設") : p.ModelChoices.FirstOrDefault(c => c.Value == p.Model).Label ?? p.Model;
            string actual = p.LastModel.Length > 0 ? AiProvider.PrettyModel(p.LastModel) : p.Model.Length == 0 ? p.DefaultModelHint() : "";
            if (actual.Length > 0 && !actual.StartsWith(name, StringComparison.OrdinalIgnoreCase)) name += "（" + actual + "）";
            else if (actual.Length > name.Length) name = actual;
        }
        _modelBtn.Text = Lang.T("模型：") + name + "  ▾";
        _modelBtn.Size = new Size(Math.Min(Ui.S(420), Math.Max(Ui.S(84), _modelBtn.GetPreferredSize(Size.Empty).Width + Ui.S(16))), Ui.S(34));
        _modelBtn.Invalidate();
        _top?.PerformLayout();
    }

    // ---------------- 排程 ----------------
    private readonly System.Windows.Forms.Timer _sched = new() { Interval = 30000 };
    private readonly HashSet<string> _schedRunning = new();

    private async Task RunDueAsync()
    {
        foreach (var t in ScheduleStore.All.ToList())
            if (t.Due(DateTime.Now) && !_schedRunning.Contains(t.Id)) await RunScheduledAsync(t);
    }

    /// <summary>行一個排程：叫 AI 做，結果存成新對話（標題有 ⏰），再彈通知。</summary>
    internal async Task RunScheduledAsync(ScheduleTask t)
    {
        if (!_schedRunning.Add(t.Id)) return;
        try
        {
            t.LastRun = DateTime.Now;   // 先記低，費事重複行
            ScheduleStore.Save();
            var prov = AiProvider.Get(t.Provider);
            string? exe = prov.Find();
            var folder = t.Folder != null && Directory.Exists(t.Folder) ? t.Folder : null;
            var chat = ChatRecord.New(t.Name, prov.Key);
            chat.Title = "⏰ " + t.Name;
            chat.Folder = folder;
            chat.Messages.Add(new ChatMsg { Role = "user", Text = t.Prompt });
            AiProvider.Answer ans;
            if (exe == null) ans = new AiProvider.Answer(Lang.F("搵唔到 {0}。", prov.ToolName), null, true);
            else
            {
                string prompt = FolderTagFor(prov, folder) + "\n" + UiHint + "\n" + PcActions.NowTag + "\n[MultiTool 排程工作：" + t.Name + "]\n" + t.Prompt;
                try { ans = await prov.AskAsync(exe, prompt, null, _ => { }, folder: folder); }
                catch (Exception ex) { ans = new AiProvider.Answer(Lang.T("出錯：") + ex.Message, null, true); }
            }
            if (ans.SessionId != null) chat.SessionId = ans.SessionId;
            chat.Messages.Add(new ChatMsg { Role = ans.IsError ? "error" : "ai", Text = ans.Text });
            chat.Updated = DateTime.Now;
            ChatStore.Save(chat);
            if (!IsDisposed) _list.AddQuiet(chat);
            try { MultiTool.Scripts.Notifier.Send("⏰ " + t.Name, Clip(ans.Text.Replace("\r", "").Replace("\n", " "), 180), toast: true, discord: false); } catch { }
        }
        catch (Exception ex) { AppPaths.LogError("排程 " + t.Name, ex); }
        finally { _schedRunning.Remove(t.Id); }
    }

    /// <summary>側欄「排程」：打開排程視窗。</summary>
    internal void OpenSchedules()
    {
        using var d = new ScheduleDialog(RunScheduledAsync);
        d.ShowDialog(FindForm());
    }

    private void UpdatePermPill()
    {
        if (_permPill == null) return;
        string icon = AiPerm.Mode switch { PermMode.Manual => "✋ ", PermMode.Auto => "◐ ", _ => "⚡ " };
        _permPill.Text = icon + AiPerm.Label(AiPerm.Mode);
        _bottom?.PerformLayout();
    }

    /// <summary>右下角權限設定：手動 / 半自動 / 全部授權（全部對話共用）。</summary>
    private void ShowPermMenu()
    {
        if (_running != null) return;
        var menu = new ContextMenuStrip();
        try { menu.Renderer = DarkTheme.MenuRenderer(); } catch { }
        menu.BackColor = Ui.CardHi;
        menu.ForeColor = Ui.Text;
        menu.Items.Add(new ToolStripMenuItem(Lang.T("權限設定")) { Enabled = false, Font = Ui.F(8.5f, FontStyle.Bold) });
        foreach (var m in new[] { PermMode.Manual, PermMode.Auto, PermMode.Full })
        {
            var mm = m;
            var it = new ToolStripMenuItem(AiPerm.Label(m) + "  —  " + AiPerm.Describe(m)) { Checked = AiPerm.Mode == m, ForeColor = Ui.Text };
            it.Click += (_, _) => { AiPerm.Mode = mm; UpdatePermPill(); };
            menu.Items.Add(it);
        }
        menu.Closed += (_, _) => BeginInvoke(() => menu.Dispose());
        menu.Show(_permPill, new Point(_permPill.Width - menu.PreferredSize.Width, -menu.PreferredSize.Height - Ui.S(4)));
    }

    private void OpenTeam()
    {
        using var d = new AiTeamDialog(owner => { ShowPicker(); });
        d.ShowDialog(FindForm());
        UpdatePill();
    }

    /// <summary>輸入框右下角嘅字：而家用緊嘅模型（同思考程度）。</summary>
    private void UpdatePill()
    {
        if (_pick == null) return;
        if (AiTeam.Active && AiTeam.LeadProvider is { } lp)
        {
            _pick.Text = Lang.T("AI 分工") + " · " + Lang.F("{0} 做主管", lp.Name);
            _pick.Sub = Lang.F("{0} 項分工", AiTeam.Roles.Count(r => r.On));
            _composer?.PerformLayout();
            _bottom?.PerformLayout();
            return;
        }
        var p = _provider;
        string text;
        if (p == null) text = Lang.T("揀 AI");
        else if (p is LocalProvider) text = LocalAi.Current?.Label ?? p.Name;
        else
        {
            string actual = p.LastModel.Length > 0 ? AiProvider.PrettyModel(p.LastModel) : "";
            string chosen = p.Model.Length == 0 ? "" : p.ModelChoices.FirstOrDefault(c => c.Value == p.Model).Label ?? p.Model;
            text = chosen.Length > 0 ? (actual.StartsWith(chosen, StringComparison.OrdinalIgnoreCase) ? actual : chosen)
                 : actual.Length > 0 ? actual : p.Name;
        }
        _pick.Sub = p is { EffortChoices.Length: > 0 } ? AiProvider.EffortLabel(p.Effort) : "";
        _pick.Text = text;
        _composer?.PerformLayout();
        _bottom?.PerformLayout();
    }

    /// <summary>好似 Claude：撳右下角揀模型（只列你部機已安裝嘅 AI）同思考程度。</summary>
    private void ShowPickMenu()
    {
        if (_running != null) return;
        var menu = new ContextMenuStrip();
        try { menu.Renderer = DarkTheme.MenuRenderer(); } catch { }
        menu.BackColor = Ui.CardHi;
        menu.ForeColor = Ui.Text;
        ToolStripMenuItem Item(string text, bool check, Action click)
        {
            var it = new ToolStripMenuItem(text) { Checked = check, ForeColor = Ui.Text };
            it.Click += (_, _) => click();
            return it;
        }
        void Header(string text)
        {
            if (menu.Items.Count > 0) menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(new ToolStripMenuItem(text) { Enabled = false, Font = Ui.F(8.5f, FontStyle.Bold) });
        }
        int found = 0;
        // 每個已安裝嘅 AI 一行，指落去先展開佢嘅模型（好似子選單）
        ToolStripMenuItem Group(AiProvider p, bool mine)
        {
            var g = new ToolStripMenuItem(p.ToolName) { ForeColor = Ui.Text, Checked = mine };
            try { g.DropDown.Renderer = DarkTheme.MenuRenderer(); } catch { }
            g.DropDown.BackColor = Ui.CardHi;
            menu.Items.Add(g);
            return g;
        }
        foreach (var p in AiProvider.All)
        {
            bool mine = p == _provider;
            if (p is LocalProvider)
            {
                var ready = LocalAi.BinReady ? LocalAi.Models.Where(LocalAi.ModelReady).ToList() : new List<LocalAi.Model>();
                if (ready.Count == 0) continue;
                var lg = Group(p, mine);
                var cur = LocalAi.Current;
                foreach (var m in ready)
                {
                    var mm = m;
                    lg.DropDownItems.Add(Item(m.Label, mine && cur?.Key == m.Key, () => { LocalAi.Current = mm; SetProvider(p); UpdateModelButton(); }));
                }
                found++;
                continue;
            }
            if (p.Find() == null) continue;   // 未安裝嗰個工具：唔列
            var grp = Group(p, mine);
            grp.DropDownItems.Add(Item(Lang.T("預設") + (p.DefaultModelHint() is { Length: > 0 } h ? "（" + h + "）" : ""), mine && p.Model.Length == 0,
                () => { SetProvider(p); p.Model = ""; UpdateModelButton(); }));
            foreach (var (v, label) in p.ModelChoices)
            {
                string val = v;
                grp.DropDownItems.Add(Item(v == "fable" ? label + Lang.T("（可能要另外計用量）") : label, mine && p.Model == v,
                    () => { SetProvider(p); p.Model = val; UpdateModelButton(); }));
            }
            if (p.Model.Length > 0 && !p.ModelChoices.Any(c => c.Value == p.Model))
                grp.DropDownItems.Add(Item(Lang.F("自訂：{0}", p.Model), mine, () => SetProvider(p)));
            found++;
        }
        if (found == 0) menu.Items.Add(new ToolStripMenuItem(Lang.T("未搵到已安裝嘅 AI")) { Enabled = false });
        // 思考程度（而家用緊嘅 AI 有得揀先顯示）
        if (_provider is { EffortChoices.Length: > 0 } ep)
        {
            menu.Items.Add(new ToolStripSeparator());
            var eff = new ToolStripMenuItem(Lang.T("思考程度") + "：" + AiProvider.EffortLabel(ep.Effort)) { ForeColor = Ui.Text };
            try { eff.DropDown.Renderer = DarkTheme.MenuRenderer(); } catch { }
            eff.DropDown.BackColor = Ui.CardHi;
            foreach (var e in ep.EffortChoices)
            {
                string ev = e;
                eff.DropDownItems.Add(Item(AiProvider.EffortLabel(e), ep.Effort == e, () => { ep.Effort = ev; UpdatePill(); }));
            }
            menu.Items.Add(eff);
        }
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(Item(Lang.T("管理 AI 模型…"), false, ShowPicker));
        menu.Closed += (_, _) => BeginInvoke(() => menu.Dispose());
        menu.Show(_pick, new Point(0, -menu.PreferredSize.Height));
    }

    private void ShowModelMenu()
    {
        var p = _provider;
        if (p == null || _running != null) return;
        if (p is LocalProvider) { OpenLocalSetup(); UpdateModelButton(); return; }
        var menu = new ContextMenuStrip();
        try { menu.Renderer = DarkTheme.MenuRenderer(); } catch { }
        menu.BackColor = Ui.CardHi;
        menu.ForeColor = Ui.Text;
        void Pick(string v) { p.Model = v; UpdateModelButton(); }
        var def = new ToolStripMenuItem(Lang.F("預設（由 {0} 決定）", p.ToolName)) { Checked = p.Model.Length == 0 };
        def.Click += (_, _) => Pick("");
        menu.Items.Add(def);
        foreach (var (v, label) in p.ModelChoices)
        {
            var it = new ToolStripMenuItem(v == "fable" ? label + Lang.T("（可能要另外計用量）") : label) { Checked = p.Model == v };
            it.Click += (_, _) => Pick(v);
            menu.Items.Add(it);
        }
        bool custom = p.Model.Length > 0 && !p.ModelChoices.Any(c => c.Value == p.Model);
        var other = new ToolStripMenuItem(custom ? Lang.F("自訂：{0}", p.Model) : Lang.T("自訂…")) { Checked = custom };
        other.Click += (_, _) => BeginInvoke(() =>
        {
            string? v = MultiTool.Mail.AskText.Show(FindForm(), Lang.T("自訂模型"), Lang.F("輸入 {0} 認得嘅模型名（留空 = 預設）", p.ToolName), p.Model);
            if (v == null) return;
            v = v.Trim();
            if (v.Length > 0 && !AiProvider.ValidModel(v)) { MessageBox.Show(FindForm(), Lang.T("模型名只可以有英文字母、數字同 . - _ : / [ ]"), Program.AppName, MessageBoxButtons.OK, MessageBoxIcon.Warning); return; }
            Pick(v);
        });
        menu.Items.Add(other);
        menu.Show(_modelBtn, new Point(0, _modelBtn.Height));
    }

    private void UpdateFolderButton()
    {
        var f = Folder;
        if (_proj != null)
        {
            bool pc = _current?.PcControl ?? _pendingPc;
            _proj.Visible = f != null || pc;
            _proj.Text = (f == null ? "" : "📁 " + Path.GetFileName(f.TrimEnd('\\', '/'))) + (pc ? (f != null ? "   " : "") + "🖥 " + Lang.T("可以控制電腦") : "");
            _bottom?.PerformLayout();
        }
        _folderBtn.Text = f == null ? Lang.T("資料夾：未連接（只可以對話）  ▾") : Lang.T("資料夾：") + f + "  ▾";
        _folderBtn.Kind = f == null ? BtnKind.Ghost : BtnKind.Primary;
        _folderBtn.Size = new Size(Math.Min(Ui.S(520), Math.Max(Ui.S(84), _folderBtn.GetPreferredSize(Size.Empty).Width + Ui.S(16))), Ui.S(34));
        _folderBtn.Invalidate();
        _top?.PerformLayout();
    }

    private void SetFolder(string? f)
    {
        if (_current != null) { _current.Folder = f; ChatStore.Save(_current); _list.Regroup(); }
        else _pendingFolder = f;
        UpdateFolderButton();
        AppendSystem(f == null ? Lang.T("已中斷連接資料夾：AI 而家淨係可以對話。")
                               : Lang.F("已連接資料夾：{0}\nAI 可以喺呢個資料夾入面讀寫、刪除檔案同執行指令（例如編譯、測試）。", f));
    }

    /// <summary>輸入框左邊「＋」：附加檔案、連接資料夾、AI 製圖 / 製影片、上網搵資料。</summary>
    private void ShowPlusMenu()
    {
        if (_running != null) return;
        var menu = new ContextMenuStrip();
        try { menu.Renderer = DarkTheme.MenuRenderer(); } catch { }
        menu.BackColor = Ui.CardHi;
        menu.ForeColor = Ui.Text;
        ToolStripMenuItem Item(string text, Action click, string? keys = null, bool check = false)
        {
            var it = new ToolStripMenuItem(text) { ForeColor = Ui.Text, Checked = check };
            if (keys != null) it.ShortcutKeyDisplayString = keys;
            it.Click += (_, _) => BeginInvoke(click);
            menu.Items.Add(it);
            return it;
        }
        Item(Lang.T("附加檔案或相片"), () => _attach.Pick(FindForm()), "Ctrl+U");
        if (Folder == null) Item(Lang.T("連接資料夾…"), PickFolder);
        else
        {
            Item(Lang.T("換資料夾…") + "（" + Path.GetFileName(Folder.TrimEnd('\\', '/')) + "）", PickFolder);
            Item(Lang.T("開啟資料夾"), () => { try { Process.Start(new ProcessStartInfo("explorer.exe", "\"" + Folder + "\"") { UseShellExecute = true }); } catch { } });
            Item(Lang.T("中斷連接資料夾"), () => SetFolder(null));
        }
        menu.Items.Add(new ToolStripSeparator());
        Item(Lang.T("AI 製圖…"), () => { using var d = new ImageGenDialog(_input.Text.Trim()); d.ShowDialog(FindForm()); });
        Item(Lang.T("AI 製影片…"), () => { using var d = new VideoGenDialog(_input.Text.Trim()); d.ShowDialog(FindForm()); });
        Item(Lang.T("上網搵資料"), () => { using var d = new WebSearchDialog(); d.ShowDialog(FindForm()); }, check: WebSearch.Enabled);
        menu.Items.Add(new ToolStripSeparator());
        bool pcOn = _current?.PcControl ?? _pendingPc;
        var pcItem = Item(Lang.T("允許 AI 控制電腦") + (CurrentProviderKey() == "claude" ? "" : Lang.T("（淨係 Claude）")), () =>
        {
            bool on = !(_current?.PcControl ?? _pendingPc);
            if (_current != null) { _current.PcControl = on; ChatStore.Save(_current); } else _pendingPc = on;
            AppendSystem(on ? Lang.T("已允許 AI 控制電腦：AI 每次操控一個新程式之前，都會喺呢度問你。") : Lang.T("已關閉 AI 控制電腦。"));
            UpdateFolderButton();
        }, check: pcOn);
        menu.Closed += (_, _) => BeginInvoke(() => menu.Dispose());
        menu.Show(_plusBtn, new Point(0, -menu.PreferredSize.Height - Ui.S(4)));
    }

    // ---------------- 做緊嘢嘅進度（好似 Claude Code：而家做緊乜 + 工作清單）----------------
    private sealed class Prog
    {
        public int Id;
        public List<(string Text, string Status)> Todos = new();
        public string Act = "";
        public int Steps;
    }

    private Action<List<(string Text, string Status)>>? _planSink;

    private Prog StartProgress(AiProvider p, string title)
    {
        _welcome.Visible = false;
        var pr = new Prog { Id = _log.AddProgress(title), Act = title };
        p.OnStream = e => BeginInvoke(() => OnProgress(pr, p.Name, e));
        _planSink = items =>
        {
            pr.Todos = items;
            _log.UpdateProgress(pr.Id, pr.Act, pr.Todos.Select(td => new[] { td.Text, td.Status }).ToArray(), pr.Steps);
        };
        return pr;
    }

    private void EndProgress(AiProvider p, Prog pr)
    {
        p.OnStream = null;
        _planSink = null;
        _log.EndProgress(pr.Id);
    }

    /// <summary>讀 Claude 嘅一行即時輸出：用咗乜工具 → 「而家做緊乜」；TodoWrite → 工作清單。</summary>
    private void OnProgress(Prog pr, string ai, JsonElement e)
    {
        try
        {
            string type = e.TryGetProperty("type", out var t) ? t.GetString() ?? "" : "";
            if (type != "assistant" || !e.TryGetProperty("message", out var msg) || !msg.TryGetProperty("content", out var content) || content.ValueKind != JsonValueKind.Array) return;
            foreach (var c in content.EnumerateArray())
            {
                string ct = c.TryGetProperty("type", out var x) ? x.GetString() ?? "" : "";
                if (ct == "text") { pr.Act = Lang.F("{0} 寫緊回覆…", ai); continue; }
                if (ct != "tool_use") continue;
                string name = c.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "";
                var inp = c.TryGetProperty("input", out var ii) ? ii : default;
                string S(string k) => inp.ValueKind == JsonValueKind.Object && inp.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
                string F(string k) => Path.GetFileName(S(k));
                pr.Steps++;
                if (name == "TodoWrite" && inp.ValueKind == JsonValueKind.Object && inp.TryGetProperty("todos", out var todos) && todos.ValueKind == JsonValueKind.Array)
                {
                    pr.Todos = todos.EnumerateArray().Select(td =>
                    {
                        string Get(string k) => td.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
                        string st = Get("status");
                        return (st == "in_progress" && Get("activeForm").Length > 0 ? Get("activeForm") : Get("content"), st);
                    }).ToList();
                    pr.Act = Lang.T("更新咗工作清單");
                    continue;
                }
                pr.Act = name switch
                {
                    "Bash" or "PowerShell" => Lang.T("行緊指令：") + (S("description") is { Length: > 0 } d ? d : S("command")),
                    "Read" => Lang.T("讀緊 ") + F("file_path"),
                    "Edit" or "MultiEdit" => Lang.T("改緊 ") + F("file_path"),
                    "Write" => Lang.T("寫緊 ") + F("file_path"),
                    "NotebookEdit" => Lang.T("改緊 ") + F("notebook_path"),
                    "Glob" or "Grep" => Lang.T("搵緊 ") + S("pattern"),
                    "WebSearch" => Lang.T("上網搵緊：") + S("query"),
                    "WebFetch" => Lang.T("睇緊網頁：") + S("url"),
                    "Task" or "Agent" => Lang.T("派咗子任務：") + S("description"),
                    "mcp__rabi_pc__plan" => Lang.T("更新咗工作清單"),
                    "mcp__rabi_pc__approve" => Lang.T("等你批准"),
                    _ when name.StartsWith("mcp__" + PcControl.ServerName + "__") => Lang.T("控制電腦：") + name[(PcControl.ServerName.Length + 7)..],
                    _ => Lang.T("用緊 ") + name,
                };
                if (pr.Act.Length > 160) pr.Act = pr.Act[..160] + "…";
            }
            _log.UpdateProgress(pr.Id, pr.Act, pr.Todos.Select(td => new[] { td.Text, td.Status }).ToArray(), pr.Steps);
        }
        catch { }
    }

    // ---------------- AI 遙控電腦 ----------------
    private bool _pendingPc;
    private readonly Dictionary<int, TaskCompletionSource<string>> _perm = new();

    private string CurrentProviderKey() => (_current != null ? AiProvider.Get(_current.Provider) : _provider)?.Key ?? "";

    /// <summary>對話開咗遙控（而且係 Claude）：問 AI 期間開一個遙控範圍；完咗自動收返。</summary>
    private readonly Dictionary<string, HashSet<string>> _grants = new();
    /// <summary>今次 AI 答緊嘅時候用工具整好咗嘅嘢（答完喺回覆底下加「前往」掣）。</summary>
    private readonly List<(string Tool, string Item, string Name)> _made = new();

    /// <summary>回覆底下嘅「前往」掣（Markdown 連結，撳一下打開嗰個工具 + 嗰樣嘢）。</summary>
    private string MadeLinks()
    {
        if (_made.Count == 0) return "";
        var links = _made.Select(m =>
        {
            string tool = Extensions.All.FirstOrDefault(e => e.Id == m.Tool)?.Name ?? m.Tool;
            return m.Item.Length == 0
                ? $"[▶ {Lang.F("前往 {0}", tool)}](rabi-tool:{m.Tool})"
                : $"[▶ {Lang.F("前往 {0}", tool)}：{m.Name}](rabi-tool:{m.Tool}/{Uri.EscapeDataString(m.Item)})";
        }).ToList();   // 要喺 Clear 之前整好
        _made.Clear();
        return "\n\n" + string.Join(" ", links);
    }

    private IDisposable? PcScope(ChatRecord chat, AiProvider prov)
    {
        bool folder = chat.Folder != null && Directory.Exists(chat.Folder);
        if (prov.Key is not ("claude" or "codex" or "gemini")) return null;   // plan（工作清單）、權限詢問、工具、控制電腦都經呢個 MCP
        if (!_grants.TryGetValue(chat.Id, out var granted)) _grants[chat.Id] = granted = new(StringComparer.OrdinalIgnoreCase);
        // 全部授權：控制電腦都唔使問
        if (AiPerm.Mode == PermMode.Full) granted.Add("*");
        else granted.Remove("*");
        var sess = PcControl.Open(AskPermAsync, line => BeginInvoke(() => { if (chat == _current) AppendSystem(line); }),
            granted, chat.PcControl, AiPerm.Mode == PermMode.Manual, items => BeginInvoke(() => _planSink?.Invoke(items)),
            (tool, item, name) => BeginInvoke(() =>
            {
                // 同一樣嘢淨係出一個「前往」掣；有具體項目嘅掣就唔使再出淨係工具嘅掣
                if (!_made.Any(m => m.Tool == tool && (m.Item == item || item.Length == 0))) _made.Add((tool, item, name));
                if (item.Length > 0) _made.RemoveAll(m => m.Tool == tool && m.Item.Length == 0);
                if (tool == Extensions.Scripts) MultiTool.Scripts.ScriptsPage.Instance?.AddNewFromDisk();
            }));
        string? cfg = null;
        if (prov.Key == "claude") cfg = prov.McpConfig = PcControl.ConfigFile(sess);
        else if (prov.Key == "gemini") cfg = prov.GeminiSettings = PcControl.GeminiSettings(sess);
        else prov.McpUrl = PcControl.Url(sess);
        return new Scope(() =>
        {
            prov.McpConfig = null;
            prov.McpUrl = null;
            prov.GeminiSettings = null;
            PcControl.Close(sess);
            try { if (cfg != null) File.Delete(cfg); } catch { }
            // 仲等緊用家答嘅權限卡：當拒絕
            BeginInvoke(() => { foreach (var t in _perm.Values) t.TrySetResult("deny"); _perm.Clear(); });
        });
    }

    private sealed class Scope : IDisposable
    {
        private Action? _a;
        public Scope(Action a) => _a = a;
        public void Dispose() { _a?.Invoke(); _a = null; }
    }

    /// <summary>喺對話入面出權限卡，等用家撳（5 分鐘冇答 = 拒絕）。</summary>
    private Task<string> AskPermAsync(string app, string what)
    {
        var tcs = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        BeginInvoke(() =>
        {
            string who = (_current != null ? AiProvider.Get(_current.Provider).Name : "AI");
            int id = _log.AddPerm(Lang.F("{0} 想{1}", who, what), app, AiPerm.Mode == PermMode.Manual);
            _perm[id] = tcs;
            try { FindForm()?.Activate(); } catch { }
        });
        _ = Task.Delay(TimeSpan.FromMinutes(5)).ContinueWith(_ => tcs.TrySetResult("deny"));
        return tcs.Task;
    }

    /// <summary>左下角專案名：開啟 / 換 / 中斷連接資料夾。</summary>
    private void ShowProjectMenu()
    {
        if (_running != null) return;
        if (Folder == null) { ShowPlusMenu(); return; }
        var menu = new ContextMenuStrip();
        try { menu.Renderer = DarkTheme.MenuRenderer(); } catch { }
        menu.BackColor = Ui.CardHi;
        menu.ForeColor = Ui.Text;
        menu.Items.Add(new ToolStripMenuItem(Folder) { Enabled = false });
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(Lang.T("開啟資料夾"), null, (_, _) => { try { Process.Start(new ProcessStartInfo("explorer.exe", "\"" + Folder + "\"") { UseShellExecute = true }); } catch { } });
        menu.Items.Add(Lang.T("換資料夾…"), null, (_, _) => BeginInvoke(PickFolder));
        menu.Items.Add(Lang.T("中斷連接資料夾"), null, (_, _) => SetFolder(null));
        foreach (ToolStripItem it in menu.Items) if (it.Enabled) it.ForeColor = Ui.Text;
        menu.Closed += (_, _) => BeginInvoke(() => menu.Dispose());
        menu.Show(_proj, new Point(0, -menu.PreferredSize.Height - Ui.S(4)));
    }

    /// <summary>右邊掣：AI 答緊 = 停止；有字 / 附件 = 傳送；乜都冇 = 語音對話。</summary>
    private async Task ActAsync()
    {
        if (_running != null || _input.Text.Trim().Length > 0 || _attach.Visible) { await SendAsync(); return; }
        if (!VoiceSettings.Enabled) { using var d = new AiSettingsDialog(); d.ShowDialog(FindForm()); return; }
        VoiceChat.Begin();
    }

    private void UpdateAct()
    {
        if (_actBtn == null) return;
        if (_running != null) { _actBtn.SetGlyph("\uE71A", "■"); _actBtn.On = true; _tipAttach.SetToolTip(_actBtn, Lang.T("停止")); }
        else if (_input.Text.Trim().Length > 0 || _attach.Visible) { _actBtn.SetGlyph("\uE724", "➤"); _actBtn.On = true; _tipAttach.SetToolTip(_actBtn, Lang.T("傳送")); }
        else { _actBtn.SetGlyph("\uE720", "🎤"); _actBtn.On = false; _tipAttach.SetToolTip(_actBtn, Lang.T("語音對話")); }
    }

    /// <summary>揀一個資料夾俾呢個對話（AI 只可以喺入面讀寫 / 執行）。</summary>
    private void PickFolder()
    {
        using var dlg = new FolderBrowserDialog { Description = Lang.T("揀一個資料夾：AI 只可以喺入面讀寫檔案同執行指令"), UseDescriptionForTitle = true };
        if (Folder != null) dlg.SelectedPath = Folder;
        if (dlg.ShowDialog(FindForm()) != DialogResult.OK) return;
        string path = dlg.SelectedPath;
        string root = Path.GetPathRoot(path) ?? "";
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (string.Equals(path.TrimEnd('\\'), root.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase) ||
            string.Equals(path.TrimEnd('\\'), home.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase) ||
            path.StartsWith(Environment.GetFolderPath(Environment.SpecialFolder.Windows), StringComparison.OrdinalIgnoreCase))
        {
            MessageBox.Show(FindForm(), Lang.T("唔可以連接成個磁碟、用戶資料夾或者 Windows 資料夾，請揀一個專用嘅資料夾。"), Program.AppName, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        if (MessageBox.Show(FindForm(), Lang.F("連接「{0}」？\n\nAI 可以喺呢個資料夾入面建立、修改、刪除檔案同執行指令。建議用專用資料夾，重要檔案先備份。", path),
                Program.AppName, MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) return;
        SetFolder(path);
    }

    private void ShowFolderMenu()
    {
        if (_running != null) return;
        var menu = new ContextMenuStrip();
        try { menu.Renderer = DarkTheme.MenuRenderer(); } catch { }
        menu.BackColor = Ui.CardHi;
        menu.ForeColor = Ui.Text;
        menu.Items.Add(Lang.T("連接資料夾…"), null, (_, _) => BeginInvoke(PickFolder));
        if (Folder != null)
        {
            menu.Items.Add(Lang.T("開啟資料夾"), null, (_, _) =>
            {
                try { Process.Start(new ProcessStartInfo("explorer.exe", "\"" + Folder + "\"") { UseShellExecute = true }); } catch { }
            });
            menu.Items.Add(Lang.T("中斷連接"), null, (_, _) => SetFolder(null));
        }
        menu.Closed += (_, _) => BeginInvoke(() => menu.Dispose());
        menu.Show(_folderBtn, new Point(0, _folderBtn.Height + Ui.S(2)));
    }

    /// <summary>Claude：多步驟工作用 plan 工具顯示工作清單（好似 Claude Code）。</summary>
    private const string PlanHint = "[MultiTool 介面: 做多步驟工作（例如改程式、幾個檔案）時，先用 rabi_pc 嘅 plan 工具列出全部步驟，開始做 / 做完每一步都再叫一次更新狀態（pending / in_progress / completed），用戶會即時見到進度。簡單問答唔使用。]";

    /// <summary>回覆語言：跟用戶最新一句訊息嘅語言；分唔到就用程式而家嘅介面語言（第一次開 = 系統語言）。</summary>
    private static string LangHint => "[MultiTool 語言: 用用戶最新一句訊息所用嘅語言同寫法回覆（例如用戶寫英文就用英文、寫廣東話就用廣東話）；" +
        "唔好因為呢啲 [MultiTool] 說明係中文就用中文答。分唔到用戶用乜語言，就用 " + Lang.DisplayName(Lang.Current) + "。]";

    private static string UiHint => FormHint + "\n" + LangHint + ToolSuggest.Hint();

    /// <summary>介面識顯示嘅格式：Markdown、程式碼框；要用家揀選項就可以出問卷。</summary>
    private const string FormHint = "[MultiTool 介面: 回覆用 Markdown，程式碼放喺 ``` 框入面。如果要用戶揀選項或者填資料，可以出問卷：用 ```form 框寫 JSON " +
        "{\"title\":\"標題\",\"questions\":[{\"q\":\"問題\",\"type\":\"single|multi|text\",\"options\":[\"選項\"],\"other\":true}]}，用戶揀完撳提交，答案會當佢下一句傳俾你。]";

    /// <summary>每句附上：AI 而家有冇資料夾、可以做乜。</summary>
    private string FolderTag(AiProvider prov) => FolderTagFor(prov, Folder);

    private static string FolderTagFor(AiProvider prov, string? folder)
    {
        var f = prov.Key == "local" ? null : folder; // 本地 AI 冇工具，連接咗都只可以對話
        return f == null
            ? "[MultiTool: 呢個對話冇連接資料夾，你讀寫唔到檔案、行唔到指令；寫程式就將完整程式碼放喺回覆。如果用戶想你直接改檔案或者行指令，叫佢撳輸入框左邊「＋」→「連接資料夾」。]"
            : $"[MultiTool: 工作資料夾 = {f}]";
    }

    private void NewChat()
    {
        if (_running != null) return;
        _current = null;
        _pendingFolder = null;
        _pendingPc = false;
        UpdateFolderButton();
        _session = null;
        _list.Select(null);
        _log.Clear();
        _welcome.Shuffle();
        _welcome.Visible = true;
        UpdateTitle();
        _input.Focus();
    }

    private void LoadChat(ChatRecord rec)
    {
        if (_running != null) { _list.Select(_current); return; }
        _current = rec;
        _session = rec.SessionId;
        UpdateFolderButton();
        SetProvider(AiProvider.Get(rec.Provider));   // 舊對話用返佢原本嘅 AI
        _log.Clear();
        UpdateTitle();
        AppendSystem($"{rec.Title}　·　{AiProvider.Get(rec.Provider).Name}　·　{rec.Updated:yyyy-MM-dd HH:mm}");
        if (rec.Tool != null && rec.Link != null)
        {
            string tname = Extensions.All.FirstOrDefault(e => e.Id == rec.Tool)?.Name ?? rec.Tool;
            _log.AddMsg("", $"[▶ {Lang.F("前往 {0}", tname)}：{rec.Title}]({rec.Link})", "ai");
        }
        foreach (var m in rec.Messages) Render(m, AiProvider.Get(rec.Provider));
        _input.Focus();
    }

    private void DeleteChat(ChatRecord rec)
    {
        if (_running != null && rec == _current) return;
        if (MessageBox.Show(FindForm(), Lang.F("刪除對話「{0}」？", rec.Title), Program.AppName,
                MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
        ChatStore.Delete(rec);
        _list.Remove(rec);
        if (rec == _current) NewChat();
    }

    private void RenameChat(ChatRecord rec)
    {
        string? name = RenameDialog.Ask(FindForm(), rec.Title);
        if (string.IsNullOrWhiteSpace(name)) return;
        rec.Title = name.Trim();
        ChatStore.Save(rec);
        UpdateTitle();
        _list.Invalidate();
        if (rec == _current) LoadChat(rec);
    }

    private void Render(ChatMsg m, AiProvider p)
    {
        switch (m.Role)
        {
            case "user": AppendMessage(Lang.T("你"), m.Text + (m.Files is { Count: > 0 } ? "\n" + AttachBar.Label(m.Files) : ""), Ui.Accent); break;
            case "error": AppendMessage(Lang.T("錯誤"), m.Text, Ui.Danger); break;
            case "team": AppendSystem(m.Text); break;
            default: AppendMessage(m.Who ?? p.Name, m.Text, Ui.Success); break;
        }
    }

    private void UpdateButtons()
    {
        bool busy = _running != null;
        if (!busy) UpdateModelButton();   // 答完先知實際用咗邊個模型
        UpdateAct();
        _detect.Enabled = !busy;
        _login.Enabled = !busy;
        _input.ReadOnly = busy;
        _plusBtn.Enabled = !busy;
        _permPill.Enabled = !busy;
        _proj.Enabled = !busy;
        _pick.Enabled = !busy;
        _top.PerformLayout();
    }

    /// <summary>問 AI 一條獨立問題（冇上文、唔記錄），用嚟問網址。</summary>
    private async Task<string?> AskOnceAsync(AiProvider prov, string exe, string prompt)
    {
        var a = await prov.AskAsync(exe, prompt, null, x => { _running = x; BeginInvoke(UpdateButtons); }, quick: true);
        return a.IsError ? null : a.Text;
    }

    /// <summary>唔使問 AI 就答到（時間 / 開嘢）：顯示 + 記錄。</summary>
    private void FinishLocal(ChatRecord chat, AiProvider prov, string reply, List<string> done)
    {
        chat.Messages.Add(new ChatMsg { Role = "ai", Text = reply });
        chat.Updated = DateTime.Now;
        ChatStore.Save(chat);
        AppendMessage(prov.Name, reply, Ui.Success);
        if (done.Count > 0) AppendSystem(string.Join("　", done));
        _input.Focus();
    }

    /// <summary>🌐 掣：開咗「上網搵資料」就著色，提示亦講明而家開定閂。</summary>
    /// <summary>輸入框跟住內容變高（2 至 8 行）；超過 8 行先出捲軸。</summary>
    private void FitInput(bool force = false)
    {
        if (_bottom == null || _input == null) return;
        int lineH = Math.Max(1, TextRenderer.MeasureText("Ag", _input.Font).Height);
        int lines = _input.TextLength == 0 ? 1 : _input.GetLineFromCharIndex(_input.TextLength) + 1;
        if (_input.TextLength > 0 && _input.Text.EndsWith('\n')) lines++;
        var sb = lines > 8 ? ScrollBars.Vertical : ScrollBars.None;
        if (_input.ScrollBars != sb) _input.ScrollBars = sb;
        int show = Math.Clamp(lines, 1, 8);
        if (!force && show == _inputLines) return;
        _inputLines = show;
        int box = Math.Max(Ui.S(50), show * lineH + Ui.S(26));
        int h = _bottom.Padding.Top + (_attach.Visible ? _attach.Height : 0) + box + Ui.S(30);
        if (_bottom.Height != h) _bottom.Height = h;
        _bottom.PerformLayout();
    }

    [System.Runtime.InteropServices.DllImport("uxtheme.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private static extern int SetWindowTheme(IntPtr hwnd, string? app, string? idList);

    /// <summary>深色主題：捲軸都用深色（唔係白色）。</summary>
    internal static void DarkScroll(Control c)
    {
        if (Ui.Light) return;
        void Apply() { try { SetWindowTheme(c.Handle, "DarkMode_Explorer", null); } catch { } }
        if (c.IsHandleCreated) Apply();
        c.HandleCreated += (_, _) => Apply();
    }

    private void WebBtnRefresh()
    {
        // 「上網搵資料」而家喺輸入框「＋」選單入面（開咗會打剔）
    }

    private async Task SendAsync()
    {
        if (_running == null) SteamHub.Achieve(SteamHub.Ach.AiChat);
        if (_running != null)
        {
            _stopped = true;
            try { _running.Kill(true); } catch { }
            return;
        }
        var prov = _current != null ? AiProvider.Get(_current.Provider) : _provider;
        if (prov == null)
        {
            AppendSystem(Lang.T("未揀用邊個 AI：撳右上角「AI 模型」揀 Claude / ChatGPT / Gemini / 本地 AI。"));
            return;
        }
        string? exe = prov.Find();
        if (exe == null)
        {
            AppendSystem(Lang.F("搵唔到 {0}。撳右上角「AI 模型」睇安裝方法，安裝完撳「重新偵測」。", prov.ToolName));
            return;
        }
        string q = _input.Text.Trim();
        bool hasFiles = _attach.Files.Count > 0;
        if (q.Length == 0 && !hasFiles) return;
        // 本地 AI 睇唔到圖：講明，然後帶用家去下載圖片識別；佢唔要先照舊提一句
        if (hasFiles && prov.Key == "local" && _attach.Files.Any(AiFiles.IsImage) && !LocalAi.OfferVision(FindForm()))
            AppendSystem(Lang.T("本地 AI 睇唔到圖片；想 AI 睇圖請用 Claude / ChatGPT / Gemini。"));
        if (q.Length == 0) q = Lang.T("請睇吓附件。");
        _input.Clear();
        var files = _attach.Take();
        _stopped = false;
        if (_current == null)
        {
            _current = ChatRecord.New(q, AiTeam.Active && AiTeam.LeadProvider is { } lp ? lp.Key : prov.Key);
            _current.Folder = _pendingFolder;
            _current.PcControl = _pendingPc;
            _pendingFolder = null;
            _pendingPc = false;
            _list.Add(_current);
            UpdateTitle();
        }
        var chat = _current;
        chat.Messages.Add(new ChatMsg { Role = "user", Text = q, Files = files.Count > 0 ? files : null });
        chat.Updated = DateTime.Now;
        ChatStore.Save(chat);
        _list.Touch(chat);
        AppendMessage(Lang.T("你"), q + (files.Count > 0 ? "\n" + AttachBar.Label(files) : ""), Ui.Accent);

        // 問時間：程式直接答（有附件就一定問 AI）
        if (files.Count == 0 && PcActions.TryTime(q, out var timeReply))
        {
            FinishLocal(chat, prov, timeReply, new List<string>());
            return;
        }
        // 「開 X」：打字冇錯字，直接掃程式 / 問 AI 網址（網址靠 AI 記得）
        if (files.Count == 0 && PcActions.OpenTarget(q) is { } openTarget)
        {
            var r = await PcActions.OpenAsync(openTarget, p => AskOnceAsync(prov, exe, p), PcActions.WantsSite(q));
            _running = null;
            UpdateButtons();
            if (r.Ok)
            {
                FinishLocal(chat, prov, PcActions.OpenedReply(q, openTarget), r.Done);
                return;
            }
        }
        if (AiTeam.Active && AiTeam.LeadProvider is { } lead && lead.Find() is { } leadExe)
        {
            await TeamAsync(chat, q, files, lead, leadExe);
            return;
        }
        var prog = StartProgress(prov, Lang.F("{0} 諗緊…", prov.Name));

        AiProvider.Answer ans;
        try
        {
            // 每句附上系統時間；新對話第一句再講明可以開網頁 / 程式
            string tag = FolderTag(prov) + "\n" + UiHint + (prov.Key is "claude" or "codex" or "gemini" ? "\n" + PlanHint : "");
            string Wrap(bool first) => (first ? PcActions.Rules + "\n\n" : "") + tag + "\n" + PcActions.NowTag + "\n" + q;
            string prompt = await Task.Run(() => Wrap(_session == null));
            var folder = chat.Folder != null && Directory.Exists(chat.Folder) ? chat.Folder : null;
            using var pcScope = PcScope(chat, prov);
            ans = await prov.AskAsync(exe, prompt, _session, p => { _running = p; BeginInvoke(UpdateButtons); }, folder: folder, files: files);
            // 舊對話喺工具嗰邊已經清咗，就當新對話再問一次
            if (ans.IsError && !_stopped && _session != null && AiProvider.IsSessionGone(ans.Text))
            {
                _session = null;
                string prompt2 = await Task.Run(() => Wrap(true));
                ans = await prov.AskAsync(exe, prompt2, null, p => { _running = p; BeginInvoke(UpdateButtons); }, folder: folder, files: files);
                if (!ans.IsError) ans = ans with { Text = Lang.T("（舊對話嘅上文已過期，呢個回答唔記得之前講過乜）\n\n") + ans.Text };
            }
        }
        catch (Exception ex)
        {
            ans = new AiProvider.Answer(Lang.T("出錯：") + ex.Message, null, true);
        }
        _running = null;
        UpdateButtons();

        // 拎走「諗緊…」
        EndProgress(prov, prog);

        if (ans.SessionId != null) _session = ans.SessionId;
        chat.SessionId = _session;
        List<string> done = new();
        if (!ans.IsError && !_stopped)
        {
            var (clean, acts) = PcActions.Run(ans.Text);
            // 冇標籤但 AI 講「幫你開咗 X」：照開 X
            if (acts.Count == 0 && PcActions.ReplyTarget(clean) is { } rt)
                acts = (await PcActions.OpenAsync(rt, p => AskOnceAsync(prov, exe, p), PcActions.WantsSite(clean + q))).Done;
            done = acts;
            ans = ans with { Text = clean.Length > 0 ? clean : string.Join("、", acts) };
        }
        if (!ans.IsError && !_stopped) ans = ans with { Text = ans.Text + MadeLinks() };
        else _made.Clear();
        if (!_stopped)
        {
            chat.Messages.Add(new ChatMsg { Role = ans.IsError ? "error" : "ai", Text = ans.Text });
            chat.Updated = DateTime.Now;
        }
        ChatStore.Save(chat);
        _list.Touch(chat);
        if (chat != _current) return;
        if (_stopped) AppendSystem(Lang.T("已停止。"));
        else if (ans.IsError)
        {
            string hint = ans.Text.Contains("login", StringComparison.OrdinalIgnoreCase) ||
                          ans.Text.Contains("auth", StringComparison.OrdinalIgnoreCase)
                ? Lang.T("\n（未登入或者登入過期：撳右上角「AI 模型」）")
                : "";
            AppendMessage(Lang.T("錯誤"), ans.Text + hint, Ui.Danger);
            _ = RefreshStatusAsync();
        }
        else
        {
            AppendMessage(prov.Name, ans.Text, Ui.Success);
            if (done.Count > 0) AppendSystem(string.Join("　", done));
        }
        _input.Focus();
    }

    // ---------------- AI 分工：主管分派，成員做，主管整合 ----------------
    /// <summary>問一個 AI，顯示「諗緊…」，答完拎走。</summary>
    private async Task<AiProvider.Answer> AskShownAsync(AiProvider p, string exe, string prompt, string? session, string? folder, List<string> files, string label, string? model = null)
    {
        p.ModelOverride = model;
        using var pcScope = _current != null ? PcScope(_current, p) : null;
        var thinkProg = StartProgress(p, Lang.F("{0} 諗緊…", label));
        AiProvider.Answer a;
        try { a = await p.AskAsync(exe, prompt, session, x => { _running = x; BeginInvoke(UpdateButtons); }, folder: folder, files: files); }
        catch (Exception ex) { a = new AiProvider.Answer(Lang.T("出錯：") + ex.Message, null, true); }
        finally { p.ModelOverride = null; }
        if (!a.IsError) a = a with { Text = a.Text + MadeLinks() };
        _running = null;
        UpdateButtons();
        EndProgress(p, thinkProg);
        return a;
    }

    private void Say(ChatRecord chat, string role, string text, string? who = null)
    {
        chat.Messages.Add(new ChatMsg { Role = role, Text = text, Who = who });
        chat.Updated = DateTime.Now;
        ChatStore.Save(chat);
        if (chat != _current) return;
        if (role == "team") AppendSystem(text);
        else if (role == "error") AppendMessage((who ?? Lang.T("錯誤")), text, Ui.Danger);
        else AppendMessage(who ?? "", text, Ui.Success);
    }

    private static string Clip(string t, int n) => t.Length <= n ? t : t[..n] + "…";

    private async Task TeamAsync(ChatRecord chat, string q, List<string> files, AiProvider lead, string leadExe)
    {
        var folder = chat.Folder != null && Directory.Exists(chat.Folder) ? chat.Folder : null;
        string leadName = lead.Name + "（" + Lang.T("主管") + "）";
        bool sameChat = chat.Provider == lead.Key;
        var roles = AiTeam.Roles.Where(r => r.On && r.Id != "chat" && r.Id != "review" && AiTeam.Ready(r.Ai)).ToList();
        string roster = string.Join("\n", roles.Select(r => $"- {r.Id}：{AiTeam.RoleName(r)}（由 {AiTeam.AiName(r.Ai)} 做）"));
        string final = "";

        // 1. 主管：簡單嘢直接答；要分工就回覆 JSON
        string planPrompt = FolderTag(lead) + "\n" + UiHint + "\n" + PcActions.NowTag + "\n" +
            "[MultiTool AI 分工] 你係主管，負責一般對話同分工。可以分派嘅工作類型（代號：類型）：\n" +
            (roles.Count > 0 ? roster : "（冇）") + "\n\n" +
            "用戶嘅要求：\n" + q + "\n\n" +
            "如果呢個要求你自己答得到、唔使其他類型幫手，就直接用平常方式答用戶，唔好提分工。" +
            "如果要分工，就只回覆 JSON（唔好其他字）：{\"plan\":\"一句講點分工\",\"tasks\":[{\"role\":\"類型代號\",\"task\":\"具體工作\"}]}。" +
            "最多 4 項，按次序做，後面睇得到前面嘅結果；做嘢嘅 AI 睇唔到呢段對話，所以每項要寫清楚。" +
            "圖片生成 / 影片生成嘅 task 就寫畫面描述（英文最好）。你自己都可以做其中一項，代號用 chat。";
        var plan = await AskShownAsync(lead, leadExe, planPrompt, sameChat ? _session : null, folder, files, leadName, AiTeam.ModelOf("chat"));
        if (plan.SessionId != null && sameChat) { _session = plan.SessionId; chat.SessionId = _session; }
        if (_stopped) { Say(chat, "team", Lang.T("已停止。")); return; }
        if (plan.IsError) { Say(chat, "error", plan.Text, leadName); return; }
        var ids = roles.Select(r => r.Id).Append("chat").ToHashSet();
        var tasks = AiTeam.ParsePlan(plan.Text, ids, out string planLine);
        if (tasks.Count == 0)
        {
            final = plan.Text;
            Say(chat, "ai", final, leadName);
        }
        else
        {
            Say(chat, "team", Lang.T("分工：") + (planLine.Length > 0 ? planLine + "\n" : "") +
                string.Join("\n", tasks.Select((t, i) => $"{i + 1}. {AiTeam.RoleName(AiTeam.Get(t.Role))}（{AiTeam.AiName(AiTeam.AiOf(t.Role, lead.Key))}）：{Clip(t.Task, 120)}")));

            // 2. 逐項做
            var results = new List<(string Who, string Text)>();
            foreach (var t in tasks)
            {
                string aiKey = AiTeam.AiOf(t.Role, lead.Key);
                string who = AiTeam.AiName(aiKey) + "（" + AiTeam.RoleName(AiTeam.Get(t.Role)) + "）";
                if (aiKey is "localimage" or "localvideo")
                {
                    // 圖片 / 影片：開本機製圖 / 製影片，帶入主管寫嘅描述（你撳生成）
                    Say(chat, "team", (aiKey == "localimage" ? "🎨 " : "🎬 ") + who + "：" + t.Task);
                    if (aiKey == "localimage") { using var d = new ImageGenDialog(t.Task); d.ShowDialog(FindForm()); }
                    else { using var d = new VideoGenDialog(t.Task); d.ShowDialog(FindForm()); }
                    continue;
                }
                var mp = AiProvider.Get(aiKey);
                string? mexe = mp.Find();
                if (mexe == null) { Say(chat, "error", Lang.F("搵唔到 {0}。", mp.ToolName), who); continue; }
                string before = results.Count == 0 ? "" :
                    "\n\n之前嘅結果：\n" + string.Join("\n\n", results.Select(r => "【" + r.Who + "】\n" + Clip(r.Text, 4000)));
                string prompt = FolderTag(mp) + "\n" + UiHint + "\n" + PcActions.NowTag + "\n" +
                    $"[MultiTool AI 分工] 你負責「{AiTeam.RoleName(AiTeam.Get(t.Role))}」。主管交俾你嘅工作：\n{t.Task}\n\n用戶原本嘅要求：\n{q}{before}";
                bool isLead = mp == lead;
                var ans = await AskShownAsync(mp, mexe, prompt, isLead && sameChat ? _session : null, folder, files, who, AiTeam.ModelOf(t.Role));
                if (isLead && sameChat && ans.SessionId != null) { _session = ans.SessionId; chat.SessionId = _session; }
                if (_stopped) { Say(chat, "team", Lang.T("已停止。")); return; }
                Say(chat, ans.IsError ? "error" : "ai", ans.Text, who);
                if (!ans.IsError) results.Add((who, ans.Text));
            }
            _list.Touch(chat);
            if (results.Count == 1) final = results[0].Text;
            else if (results.Count > 1)
            {
                // 3. 主管整合
                string sumPrompt = LangHint + "\n[MultiTool AI 分工] 各項工作已經做完：\n\n" +
                    string.Join("\n\n", results.Select(r => "【" + r.Who + "】\n" + Clip(r.Text, 6000))) +
                    "\n\n用戶睇到每項結果。請整合成最後答覆：講結論、重點同要用戶跟住做嘅嘢，唔使重複全文；有錯或者互相矛盾就講出嚟。";
                var sum = await AskShownAsync(lead, leadExe, sumPrompt, sameChat ? _session : plan.SessionId, folder, new List<string>(), leadName, AiTeam.ModelOf("chat"));
                if (sameChat && sum.SessionId != null) { _session = sum.SessionId; chat.SessionId = _session; }
                if (_stopped) { Say(chat, "team", Lang.T("已停止。")); return; }
                Say(chat, sum.IsError ? "error" : "ai", sum.Text, leadName);
                if (!sum.IsError) final = sum.Text;
            }
        }

        // 4. 內容審查（剔咗先做）：每次最後答覆都檢查一次
        var review = AiTeam.Get("review");
        if (review is { On: true } && final.Trim().Length > 0 && AiTeam.Ready(review.Ai) && AiProvider.TryGet(review.Ai) is { } rp && rp.Find() is { } rexe)
        {
            string who = AiTeam.RoleName(review) + "（" + rp.Name + "）";
            string rprompt = FolderTag(rp) + "\n" + LangHint + "\n" + PcActions.NowTag + "\n" +
                "[MultiTool 內容審查] 你負責內容審查。檢查下面嘅答覆：事實或者計算錯誤、程式錯誤、唔安全或者唔恰當嘅內容、私隱問題，同埋有冇真係答到用戶嘅要求。" +
                "冇問題就只回覆「✅ 通過」加一句原因；有問題就逐點列出問題同建議點改。\n\n用戶嘅要求：\n" + q + "\n\n答覆：\n" + Clip(final, 12000);
            var rv = await AskShownAsync(rp, rexe, rprompt, null, folder, new List<string>(), who, AiTeam.ModelOf("review"));
            if (_stopped) { Say(chat, "team", Lang.T("已停止。")); return; }
            Say(chat, rv.IsError ? "error" : "ai", rv.Text, who);
        }
        _list.Touch(chat);
        _input.Focus();
    }

    private void AppendMessage(string who, string text, Color whoColor)
    {
        _welcome.Visible = false;
        string kind = whoColor == Ui.Accent ? "user" : whoColor == Ui.Danger ? "error" : "ai";
        if (kind == "ai") text = ToolSuggest.Links(text);
        _log.AddMsg(who, text.Replace("\r\n", "\n").TrimEnd(), kind);
    }

    private int AppendSystem(string text)
    {
        _welcome.Visible = false;
        return _log.AddSys(text);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) { _poll?.Dispose(); _voiceKey.Dispose(); _sched.Dispose(); try { _running?.Kill(true); } catch { } }
        base.Dispose(disposing);
    }
}

/// <summary>「登入」小視窗：Claude / ChatGPT / Gemini，各自顯示狀態同掣。</summary>
internal sealed class ProviderPicker : Form
{
    public event Action<AiProvider>? UseRequested, LoggedOut;
    public event Action<AiProvider, string>? LoginRequested;
    private readonly AiProvider? _active;

    public ProviderPicker(AiProvider? active)
    {
        _active = active;
        Text = Lang.T("AI 模型");
        FormBorderStyle = FormBorderStyle.FixedDialog;
        StartPosition = FormStartPosition.CenterParent;
        MaximizeBox = MinimizeBox = false;
        ShowInTaskbar = false;
        BackColor = Ui.Card;
        ForeColor = Ui.Text;
        AutoScaleMode = AutoScaleMode.None;
        int rowH = Ui.S(76);
        ClientSize = new Size(Ui.S(460), Ui.S(52) + rowH * (AiProvider.All.Length + 3) + Ui.S(12));
        Controls.Add(new Label
        {
            Text = Lang.T("揀要用嘅 AI（用你自己部電腦安裝咗嘅工具同帳號）"),
            ForeColor = Ui.TextDim, Font = Ui.F(9.5f), AutoSize = false,
            Bounds = new Rectangle(Ui.S(16), Ui.S(14), Ui.S(408), Ui.S(24))
        });
        int y = Ui.S(48);
        foreach (var p in AiProvider.All)
        {
            Controls.Add(new Row(this, p, new Rectangle(Ui.S(12), y, Ui.S(436), rowH - Ui.S(8))));
            y += rowH;
        }
        // 🎨 AI 製圖（本地、免費）：同 AI 助手分開，喺「🎨」掣用
        var img = new Panel { BackColor = Ui.CardHi, Bounds = new Rectangle(Ui.S(12), y, Ui.S(436), rowH - Ui.S(8)) };
        var imgName = new Label { Text = Lang.T("🎨 AI 製圖（本地）"), Font = Ui.F(10.5f, FontStyle.Bold), ForeColor = Ui.Text, AutoSize = false, Bounds = new Rectangle(Ui.S(12), Ui.S(8), Ui.S(280), Ui.S(22)) };
        var imgState = new Label { Font = Ui.F(8.75f), AutoSize = false, Bounds = new Rectangle(Ui.S(12), Ui.S(30), img.Width - Ui.S(140), Ui.S(34)) };
        var imgBtn = new FancyButton { Kind = BtnKind.Primary, Font = Ui.F(9.5f) };
        imgBtn.SetBounds(img.Width - Ui.S(116), Ui.S(12), Ui.S(104), Ui.S(32));
        void ImgRefresh()
        {
            var ready = LocalImage.Ready;
            imgState.Text = ready.Length > 0 ? Lang.T("已下載") + " - " + string.Join("、", ready.Select(m => m.Label)) : Lang.T("尚未下載（免費）") + "\n" + Lang.T("喺 AI 助手撳「🎨」用");
            imgState.ForeColor = ready.Length > 0 ? Ui.Success : Ui.TextDim;
            imgBtn.Text = ready.Length > 0 ? Lang.T("模型") : Lang.T("下載");
            imgBtn.Invalidate();
        }
        imgBtn.Click += (_, _) => { using var d = new ImageModelDialog(); d.ShowDialog(this); ImgRefresh(); };
        img.Controls.AddRange(new Control[] { imgName, imgState, imgBtn });
        imgBtn.BringToFront();
        ImgRefresh();
        Controls.Add(img);
        y += rowH;
        // 🎬 AI 製影片（本地、免費）：文字轉影片 / 圖轉影片，喺「🎬」掣用
        var vid = new Panel { BackColor = Ui.CardHi, Bounds = new Rectangle(Ui.S(12), y, Ui.S(436), rowH - Ui.S(8)) };
        var vidName = new Label { Text = Lang.T("🎬 AI 製影片（本地）"), Font = Ui.F(10.5f, FontStyle.Bold), ForeColor = Ui.Text, AutoSize = false, Bounds = new Rectangle(Ui.S(12), Ui.S(8), Ui.S(280), Ui.S(22)) };
        var vidState = new Label { Font = Ui.F(8.75f), AutoSize = false, Bounds = new Rectangle(Ui.S(12), Ui.S(30), vid.Width - Ui.S(140), Ui.S(34)) };
        var vidBtn = new FancyButton { Kind = BtnKind.Primary, Font = Ui.F(9.5f) };
        vidBtn.SetBounds(vid.Width - Ui.S(116), Ui.S(12), Ui.S(104), Ui.S(32));
        void VidRefresh()
        {
            var ready = LocalVideo.Ready;
            vidState.Text = ready.Length > 0 ? Lang.T("已下載") + " - " + string.Join("、", ready.Select(m => m.Label))
                : Lang.T("尚未下載（免費）") + " · " + Lang.T("文字轉影片") + " / " + Lang.T("圖轉影片") + "\n" + Lang.T("喺 AI 助手撳「🎬」用");
            vidState.ForeColor = ready.Length > 0 ? Ui.Success : Ui.TextDim;
            vidBtn.Text = ready.Length > 0 ? Lang.T("模型") : Lang.T("下載");
            vidBtn.Invalidate();
        }
        vidBtn.Click += (_, _) => { using var d = new VideoModelDialog(); d.ShowDialog(this); VidRefresh(); };
        vid.Controls.AddRange(new Control[] { vidName, vidState, vidBtn });
        vidBtn.BringToFront();
        VidRefresh();
        Controls.Add(vid);
        y += rowH;
        // 🌐 上網搵資料（本地 AI）：內置公開資料來源 + 可以填自己嘅搜尋 API 金鑰
        var web = new Panel { BackColor = Ui.CardHi, Bounds = new Rectangle(Ui.S(12), y, Ui.S(436), rowH - Ui.S(8)) };
        var webName = new Label { Text = Lang.T("🌐 上網搵資料（本地 AI）"), Font = Ui.F(10.5f, FontStyle.Bold), ForeColor = Ui.Text, AutoSize = false, Bounds = new Rectangle(Ui.S(12), Ui.S(8), Ui.S(280), Ui.S(22)) };
        var webState = new Label { Font = Ui.F(8.75f), AutoSize = false, Bounds = new Rectangle(Ui.S(12), Ui.S(30), web.Width - Ui.S(140), Ui.S(34)) };
        var webBtn = new FancyButton { Text = Lang.T("設定"), Kind = BtnKind.Primary, Font = Ui.F(9.5f) };
        webBtn.SetBounds(web.Width - Ui.S(116), Ui.S(12), Ui.S(104), Ui.S(32));
        void WebRefresh()
        {
            webState.Text = (WebSearch.Enabled ? Lang.T("已開啟") : Lang.T("未開啟")) + "\n" + Lang.T("喺 AI 助手撳「🌐」都可以設定");
            webState.ForeColor = WebSearch.Enabled ? Ui.Success : Ui.TextDim;
        }
        webBtn.Click += (_, _) => { using var d = new WebSearchDialog(); d.ShowDialog(this); WebRefresh(); };
        web.Controls.AddRange(new Control[] { webName, webState, webBtn });
        webBtn.BringToFront();
        WebRefresh();
        Controls.Add(web);
    }

    private sealed class Row : Panel
    {
        private readonly ProviderPicker _owner;
        private readonly AiProvider _p;
        private readonly Label _name, _state;
        private readonly FancyButton _main, _logout;
        private string? _exe;
        private bool _loggedIn;

        public Row(ProviderPicker owner, AiProvider p, Rectangle bounds)
        {
            _owner = owner;
            _p = p;
            Bounds = bounds;
            BackColor = Ui.CardHi;
            _name = new Label
            {
                Text = p.Name + (p == owner._active ? Lang.T("（使用中）") : ""), Font = Ui.F(10.5f, FontStyle.Bold), ForeColor = Ui.Text,
                AutoSize = false, Bounds = new Rectangle(Ui.S(12), Ui.S(8), Ui.S(184), Ui.S(22))
            };
            _state = new Label
            {
                Text = Lang.F("{0} · 檢查緊…", p.ToolName), Font = Ui.F(8.75f), ForeColor = Ui.TextFaint,
                AutoSize = false, Bounds = new Rectangle(Ui.S(12), Ui.S(30), bounds.Width - Ui.S(140), Ui.S(34))
            };
            _main = new FancyButton { Text = "…", Kind = BtnKind.Primary, Font = Ui.F(9.5f), Enabled = false };
            _logout = new FancyButton { Text = Lang.T("登出"), Kind = BtnKind.Ghost, Font = Ui.F(9.5f), Visible = false };
            _main.SetBounds(bounds.Width - Ui.S(116), Ui.S(12), Ui.S(104), Ui.S(32));
            _logout.SetBounds(bounds.Width - Ui.S(208), Ui.S(12), Ui.S(84), Ui.S(32));
            _main.Click += (_, _) => Main();
            _logout.Click += async (_, _) => await LogoutAsync();
            Controls.AddRange(new Control[] { _name, _state, _main, _logout });
            _main.BringToFront(); _logout.BringToFront(); // 狀態字闊咗，唔好遮住個掣
            HandleCreated += async (_, _) => await RefreshAsync();
        }

        private async Task RefreshAsync()
        {
            _exe = await Task.Run(_p.Find);
            if (IsDisposed) return;
            if (_p is LocalProvider)
            {
                // 本地 AI：冇登入，只分「未下載 / 已下載」
                var cur = LocalAi.Current;
                _loggedIn = cur != null;
                _state.Text = cur != null ? Lang.T("已下載") + " - " + cur.Label : Lang.T("未下載（免費）");
                _state.ForeColor = cur != null ? Ui.Success : Ui.TextDim;
                _main.Text = cur == null ? Lang.T("下載") : Lang.T("使用");
                _main.Kind = BtnKind.Primary;
                _main.Enabled = cur == null || _p != _owner._active;
                _logout.Text = Lang.T("模型");
                _logout.Visible = cur != null;
                _main.Invalidate();
                _logout.Invalidate();
                return;
            }
            if (_exe == null)
            {
                // 雲端 AI：要裝官方工具，再用官方帳號登入
                _state.Text = Lang.F("未安裝 {0}", _p.ToolName) + "\n" + Lang.F("需要安裝官方工具，並用 {0} 官方帳號登入", _p.Name);
                _state.ForeColor = Ui.Danger;
                _main.Text = Lang.T("安裝方法");
                _main.Kind = BtnKind.Ghost;
                _main.Enabled = true;
                _main.Invalidate();
                return;
            }
            var a = await _p.AuthAsync(_exe);
            if (IsDisposed) return;
            _loggedIn = a.LoggedIn == true;
            if (_loggedIn)
            {
                _state.Text = Lang.T("已登入") + (a.Plan is { Length: > 0 } pl ? " - " + pl : "");
                _state.ForeColor = Ui.Success;
                _main.Text = Lang.T("使用");
                _main.Enabled = _p != _owner._active;
                _logout.Visible = true;
            }
            else
            {
                _state.Text = a.LoggedIn == false ? Lang.T("未登入") : Lang.T("睇唔到登入狀態");
                _state.ForeColor = a.LoggedIn == false ? Ui.TextDim : Ui.TextFaint;
                _main.Text = Lang.T("登入");
                _main.Enabled = true;
                _logout.Visible = false;
            }
            _main.Invalidate();
        }

        private void ShowLocal()
        {
            using var dlg = new LocalAiDialog();
            dlg.Changed += () => { if (LocalAi.Current != null) _owner.UseRequested?.Invoke(_p); };
            dlg.ShowDialog(_owner);
            _ = RefreshAsync();
        }

        private void Main()
        {
            if (_p is LocalProvider)
            {
                if (LocalAi.Current == null) { ShowLocal(); return; }
                _owner.UseRequested?.Invoke(_p);
                _owner.Close();
                return;
            }
            if (_exe == null)
            {
                try { Process.Start(new ProcessStartInfo(_p.InstallUrl) { UseShellExecute = true }); } catch { }
                return;
            }
            if (_loggedIn) _owner.UseRequested?.Invoke(_p);
            else _owner.LoginRequested?.Invoke(_p, _exe);
            _owner.Close();
        }

        private async Task LogoutAsync()
        {
            if (_p is LocalProvider) { ShowLocal(); return; }
            if (_exe == null) return;
            if (MessageBox.Show(_owner, Lang.F("確定要登出 {0}？\n（{1} 本身都會一齊登出）", _p.Name, _p.ToolName), Program.AppName,
                    MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            _logout.Enabled = false;
            bool ok = await _p.LogoutAsync(_exe);
            _logout.Enabled = true;
            if (!ok)
            {
                MessageBox.Show(_owner, Lang.T("登出失敗。"), Program.AppName, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            _owner.LoggedOut?.Invoke(_p);
            await RefreshAsync();
        }
    }
}

/// <summary>一句對話。Role：user / claude / error。</summary>
internal sealed class ChatMsg
{
    public string Role { get; set; } = "user";
    public string Text { get; set; } = "";
    /// <summary>附件（data\ai\attach 入面嘅副本）；冇就 null。</summary>
    public List<string>? Files { get; set; }
    /// <summary>AI 分工：顯示嘅名（例如「ChatGPT（檢查程式）」）；null = 用對話嘅 AI 名。</summary>
    public string? Who { get; set; }
}

/// <summary>一個對話：存喺 data\\ai\\chats\\&lt;Id&gt;.json。</summary>
internal sealed class ChatRecord
{
    public string Id { get; set; } = "";
    public string Title { get; set; } = "";
    public string? SessionId { get; set; }
    public string Provider { get; set; } = "claude";
    /// <summary>呢個對話連接嘅資料夾（AI 只可以喺入面讀寫 / 執行）；null = 淨係對話。</summary>
    public string? Folder { get; set; }
    /// <summary>工具入面嘅 AI 對話（例如腳本助手）：工具代號；null = 普通對話。</summary>
    public string? Tool { get; set; }
    /// <summary>工具對話：「前往」連結（rabi-tool:工具/項目）。</summary>
    public string? Link { get; set; }
    /// <summary>呢個對話准唔准 AI 遙控電腦（每個新程式仍然會問）。</summary>
    public bool PcControl { get; set; }
    public DateTime Updated { get; set; }
    public List<ChatMsg> Messages { get; set; } = new();

    public static ChatRecord New(string firstQuestion, string provider)
    {
        string t = firstQuestion.Replace("\r", " ").Replace("\n", " ").Trim();
        if (t.Length > 30) t = t[..30] + "…";
        return new ChatRecord
        {
            Id = DateTime.Now.ToString("yyyyMMdd-HHmmss") + "-" + Guid.NewGuid().ToString("N")[..6],
            Title = t,
            Provider = provider,
            Updated = DateTime.Now
        };
    }
}

internal static class ChatStore
{
    private static readonly JsonSerializerOptions Opt = new() { WriteIndented = true };

    private static string Dir
    {
        get
        {
            var d = Path.Combine(AiProvider.WorkDir, "chats");
            Directory.CreateDirectory(d);
            return d;
        }
    }

    private static string FileOf(ChatRecord r) => Path.Combine(Dir, r.Id + ".json");

    public static List<ChatRecord> LoadAll()
    {
        var list = new List<ChatRecord>();
        try
        {
            foreach (var f in Directory.GetFiles(Dir, "*.json"))
            {
                try
                {
                    var r = JsonSerializer.Deserialize<ChatRecord>(File.ReadAllText(f, Encoding.UTF8), Opt);
                    if (r != null && r.Id.Length > 0) list.Add(r);
                }
                catch (Exception ex) { AppPaths.LogError("讀對話 " + Path.GetFileName(f), ex); }
            }
        }
        catch { }
        return list.OrderByDescending(r => r.Updated).ToList();
    }

    /// <summary>用 id 讀一個對話；冇就 null。</summary>
    public static ChatRecord? Load(string id)
    {
        try
        {
            string f = Path.Combine(Dir, id + ".json");
            return File.Exists(f) ? JsonSerializer.Deserialize<ChatRecord>(File.ReadAllText(f)) : null;
        }
        catch { return null; }
    }

    public static void Save(ChatRecord r)
    {
        try
        {
            string f = FileOf(r), tmp = f + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(r, Opt), new UTF8Encoding(false));
            File.Move(tmp, f, true);
        }
        catch (Exception ex) { AppPaths.LogError("儲存對話", ex); }
    }

    public static void Delete(ChatRecord r)
    {
        try { File.Delete(FileOf(r)); } catch (Exception ex) { AppPaths.LogError("刪除對話", ex); }
    }
}

/// <summary>左邊歷史對話清單（最新喺最上）。右鍵：重新命名 / 刪除。</summary>
/// <summary>
/// 側欄對話紀錄（好似 Claude Code）：按資料夾分組，組名可以摺埋；滑過組名有「＋」喺嗰個資料夾開新對話，
/// 滑過對話有「⋯」改名 / 刪除。冇連接資料夾嘅對話放喺「對話」組。
/// </summary>
internal sealed class ChatList : ListBox
{
    private sealed class Group
    {
        public string Key = "", Name = "";
        public string? Folder;
        public bool IsTool;
    }

    private readonly ContextMenuStrip _menu = new();
    private readonly List<ChatRecord> _all = new();
    private readonly HashSet<string> _collapsed = new(StringComparer.OrdinalIgnoreCase);
    private ChatRecord? _sel, _menuItem;
    private int _hover = -1;
    private bool _hoverAction;

    public event Action<ChatRecord>? Picked, DeleteRequested, RenameRequested;
    /// <summary>撳組名旁邊「＋」：喺呢個資料夾開新對話（null = 冇資料夾）。</summary>
    public event Action<string?>? NewInFolder;

    /// <summary>未有對話時顯示嘅字。</summary>
    public string EmptyText { get; set; } = "";
    public bool Slim { get; set; }

    public ChatList()
    {
        DrawMode = DrawMode.OwnerDrawFixed;
        ItemHeight = Ui.S(34);
        SelectionMode = SelectionMode.None;
        BorderStyle = BorderStyle.None;
        BackColor = Ui.Panel;
        ForeColor = Ui.Text;
        IntegralHeight = false;
        SetStyle(ControlStyles.OptimizedDoubleBuffer, true);
        try { _menu.Renderer = DarkTheme.MenuRenderer(); } catch { }
        _menu.BackColor = Ui.CardHi;
        _menu.ForeColor = Ui.Text;
        _menu.Items.Add(Lang.T("重新命名"), null, (_, _) => { if (_menuItem != null) RenameRequested?.Invoke(_menuItem); });
        _menu.Items.Add(Lang.T("刪除"), null, (_, _) => { if (_menuItem != null) DeleteRequested?.Invoke(_menuItem); });
        AiPage.DarkScroll(this);
    }

    private static string KeyOf(ChatRecord r) => r.Tool is { Length: > 0 } t ? "tool:" + t : (r.Folder ?? "").TrimEnd('\\', '/');

    /// <summary>重新排：每組按最近有新訊息排先，組入面都係。</summary>
    private void Rebuild()
    {
        int top = TopIndex;
        BeginUpdate();
        Items.Clear();
        var groups = _all.GroupBy(KeyOf, StringComparer.OrdinalIgnoreCase)
            .Select(g => (Key: g.Key, Latest: g.Max(x => x.Updated), List: g.OrderByDescending(x => x.Updated).ToList()))
            .OrderByDescending(g => g.Latest);
        foreach (var g in groups)
        {
            bool tool = g.Key.StartsWith("tool:");
            string gname = tool ? (Extensions.All.FirstOrDefault(e => e.Id == g.Key[5..])?.Name ?? g.Key[5..]) : g.Key.Length > 0 ? Path.GetFileName(g.Key) : Lang.T("對話");
            Items.Add(new Group { Key = g.Key, Folder = !tool && g.Key.Length > 0 ? g.Key : null, Name = gname, IsTool = tool });
            if (_collapsed.Contains(g.Key)) continue;
            foreach (var r in g.List) Items.Add(r);
        }
        EndUpdate();
        if (top < Items.Count) try { TopIndex = top; } catch { }
        Invalidate();
    }

    public void SetItems(IEnumerable<ChatRecord> items) { _all.Clear(); _all.AddRange(items); Rebuild(); }
    public void Add(ChatRecord r) { _all.Remove(r); _all.Insert(0, r); _sel = r; _collapsed.Remove(KeyOf(r)); Rebuild(); }
    public void Remove(ChatRecord r) { _all.Remove(r); if (_sel == r) _sel = null; Rebuild(); }
    /// <summary>加入或者更新一個對話（同 id 嘅換走），唔揀中（工具助手有新訊息）。</summary>
    public void Upsert(ChatRecord r)
    {
        int i = _all.FindIndex(x => x.Id == r.Id);
        if (i >= 0) { if (_sel?.Id == r.Id) _sel = r; _all[i] = r; } else _all.Insert(0, r);
        Rebuild();
    }

    /// <summary>加對話但唔揀中（例如排程做完）。</summary>
    public void AddQuiet(ChatRecord r) { _all.Remove(r); _all.Insert(0, r); Rebuild(); }
    /// <summary>有新訊息：重新排（推返去最上面）。</summary>
    public void Touch(ChatRecord r) => Rebuild();
    /// <summary>對話換咗資料夾：重新分組。</summary>
    public void Regroup() => Rebuild();

    public void Select(ChatRecord? r)
    {
        _sel = r;
        if (r != null && _collapsed.Remove(KeyOf(r))) Rebuild();
        Invalidate();
    }

    private bool OnAction(int i, Point pt) => i >= 0 && pt.X >= Width - Ui.S(36);

    protected override void OnMouseDown(MouseEventArgs e)
    {
        int i = IndexFromPoint(e.Location);
        if (i < 0 || i >= Items.Count || !GetItemRectangle(i).Contains(e.Location)) return;
        var item = Items[i];
        if (item is Group g)
        {
            if (e.Button != MouseButtons.Left) return;
            if (OnAction(i, e.Location) && !g.IsTool) { NewInFolder?.Invoke(g.Folder); return; }
            if (!_collapsed.Remove(g.Key)) _collapsed.Add(g.Key);
            Rebuild();
            return;
        }
        var r = (ChatRecord)item;
        if (e.Button == MouseButtons.Right || OnAction(i, e.Location))
        {
            _menuItem = r;
            _menu.Show(this, e.Location);
            return;
        }
        if (e.Button != MouseButtons.Left) return;
        _sel = r;
        Invalidate();
        Picked?.Invoke(r);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        int i = IndexFromPoint(e.Location);
        if (i >= 0 && !GetItemRectangle(i).Contains(e.Location)) i = -1;
        bool act = OnAction(i, e.Location);
        if (i != _hover || act != _hoverAction) { _hover = i; _hoverAction = act; Invalidate(); }
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        if (_hover != -1) { _hover = -1; Invalidate(); }
    }

    protected override void WndProc(ref Message m)
    {
        base.WndProc(ref m);
        if (m.Msg == 0x000F && _all.Count == 0 && EmptyText.Length > 0)   // WM_PAINT
        {
            using var g = CreateGraphics();
            TextRenderer.DrawText(g, EmptyText, Ui.F(8.75f), new Rectangle(Ui.S(16), Ui.S(4), Width - Ui.S(24), Ui.S(60)), Ui.TextFaint,
                TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix);
        }
    }

    protected override void OnDrawItem(DrawItemEventArgs e)
    {
        var g = e.Graphics;
        var b = e.Bounds;
        using (var bg = new SolidBrush(BackColor)) g.FillRectangle(bg, b);
        if (e.Index < 0 || e.Index >= Items.Count) return;
        Ui.Smooth(g);
        bool hover = e.Index == _hover;
        var tf = TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter;
        int x = b.X + Ui.S(18);
        if (Items[e.Index] is Group grp)
        {
            // 組名（細灰字）+ 箭咀；滑過右邊出「＋」
            var f = Ui.F(9f);
            int tw = Math.Min(TextRenderer.MeasureText(grp.Name, f).Width, b.Width - Ui.S(80));
            var col = hover ? Ui.Text : Ui.TextDim;
            TextRenderer.DrawText(g, grp.Name, f, new Rectangle(x, b.Y + Ui.S(4), tw, b.Height - Ui.S(4)), col, tf);
            bool open = !_collapsed.Contains(grp.Key);
            var c = new PointF(x + tw + Ui.S(10), b.Y + Ui.S(4) + (b.Height - Ui.S(4)) / 2f);
            if (open) Field.Chevron(g, c, Ui.S(3.5f), false, col);
            else
            {
                using var pen = new Pen(col, Ui.S(1.6f)) { StartCap = System.Drawing.Drawing2D.LineCap.Round, EndCap = System.Drawing.Drawing2D.LineCap.Round };
                g.DrawLines(pen, new[] { new PointF(c.X - Ui.S(1.5f), c.Y - Ui.S(3.5f)), new PointF(c.X + Ui.S(2f), c.Y), new PointF(c.X - Ui.S(1.5f), c.Y + Ui.S(3.5f)) });
            }
            if (hover && !grp.IsTool)
            {
                var pr = new Rectangle(b.Right - Ui.S(34), b.Y + Ui.S(6), Ui.S(26), b.Height - Ui.S(8));
                if (_hoverAction)
                {
                    using var path = Ui.Round(pr, Ui.S(6f));
                    using var hb = new SolidBrush(Ui.Card);
                    g.FillPath(hb, path);
                }
                TextRenderer.DrawText(g, "＋", Ui.F(10.5f), pr, Ui.Text, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
            }
            return;
        }
        var r = (ChatRecord)Items[e.Index];
        bool sel = r == _sel;
        var rr = new RectangleF(b.X + Ui.S(8) + 0.5f, b.Y + Ui.S(1) + 0.5f, b.Width - Ui.S(16) - 1, b.Height - Ui.S(2) - 1);
        if (sel || hover)
        {
            using var path = Ui.Round(rr, Ui.S(8f));
            using var hb = new SolidBrush(sel ? Ui.CardHi : Ui.Card);
            g.FillPath(hb, path);
        }
        int right = hover ? Ui.S(40) : Ui.S(12);
        if (KeyOf(r).Length > 0)
        {
            // 專案入面嘅對話：前面一個「-」，睇得出係展開咗嘅專案
            TextRenderer.DrawText(g, "-", Ui.F(9.75f), new Rectangle(x, b.Y, Ui.S(14), b.Height), Ui.TextFaint, tf);
            x += Ui.S(14);
        }
        TextRenderer.DrawText(g, r.Title, Ui.F(9.75f), new Rectangle(x, b.Y, b.Width - x - right, b.Height), Ui.Text, tf);
        if (hover)
            TextRenderer.DrawText(g, "⋯", Ui.F(10.5f), new Rectangle(b.Right - Ui.S(36), b.Y, Ui.S(24), b.Height), _hoverAction ? Ui.Text : Ui.TextDim,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
    }
}

/// <summary>重新命名用嘅細視窗。</summary>
internal sealed class RenameDialog : Form
{
    private readonly TextBox _box;

    private RenameDialog(string current)
    {
        Text = Lang.T("重新命名");
        FormBorderStyle = FormBorderStyle.FixedDialog;
        StartPosition = FormStartPosition.CenterParent;
        MaximizeBox = MinimizeBox = false;
        ShowInTaskbar = false;
        BackColor = Ui.Card;
        ForeColor = Ui.Text;
        AutoScaleMode = AutoScaleMode.None;
        ClientSize = new Size(Ui.S(360), Ui.S(116));
        _box = new TextBox
        {
            Text = current, Font = Ui.F(10.5f), BackColor = Ui.Input, ForeColor = Ui.Text, BorderStyle = BorderStyle.FixedSingle,
            Bounds = new Rectangle(Ui.S(16), Ui.S(16), Ui.S(328), Ui.S(30))
        };
        var ok = new FancyButton { Text = Lang.T("確定"), Kind = BtnKind.Primary, Font = Ui.F(9.75f),
            Bounds = new Rectangle(Ui.S(164), Ui.S(66), Ui.S(84), Ui.S(34)) };
        var cancel = new FancyButton { Text = Lang.T("取消"), Kind = BtnKind.Ghost, Font = Ui.F(9.75f),
            Bounds = new Rectangle(Ui.S(260), Ui.S(66), Ui.S(84), Ui.S(34)) };
        ok.Click += (_, _) => { DialogResult = DialogResult.OK; Close(); };
        cancel.Click += (_, _) => { DialogResult = DialogResult.Cancel; Close(); };
        _box.KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; DialogResult = DialogResult.OK; Close(); }
            else if (e.KeyCode == Keys.Escape) { e.SuppressKeyPress = true; DialogResult = DialogResult.Cancel; Close(); }
        };
        Controls.AddRange(new Control[] { _box, ok, cancel });
        Shown += (_, _) => { _box.Focus(); _box.SelectAll(); };
    }

    public static string? Ask(IWin32Window? owner, string current)
    {
        using var d = new RenameDialog(current);
        return d.ShowDialog(owner) == DialogResult.OK ? d._box.Text : null;
    }
}

/// <summary>第一次開程式：問用家要下載免費本地 AI，定用自己嘅 AI 服務。</summary>
internal sealed class AiWelcomeDialog : Form
{
    public enum Choice { Later, Local, Own }
    public Choice Result { get; private set; } = Choice.Later;

    private static string Flag => Path.Combine(AiProvider.WorkDir, "welcome.txt");
    /// <summary>未問過，而且未揀過 AI。</summary>
    public static bool ShouldAsk => !File.Exists(Flag) && AiProvider.LoadCurrent() == null;
    public static void MarkAsked() { try { Directory.CreateDirectory(AiProvider.WorkDir); File.WriteAllText(Flag, DateTime.Now.ToString("yyyy-MM-dd")); } catch { } }

    public AiWelcomeDialog()
    {
        Text = Lang.T("設定 AI 助手");
        FormBorderStyle = FormBorderStyle.FixedDialog;
        StartPosition = FormStartPosition.CenterParent;
        MaximizeBox = MinimizeBox = false;
        ShowInTaskbar = false;
        BackColor = Ui.Card;
        ForeColor = Ui.Text;
        AutoScaleMode = AutoScaleMode.None;
        Font = Ui.F(9.75f);
        int w = Ui.S(520), rowH = Ui.S(78);
        ClientSize = new Size(w, Ui.S(92) + rowH * 3 + Ui.S(8));
        Controls.Add(new Label
        {
            Text = Lang.T("歡迎使用！AI 助手可以同你傾偈、答問題、幫你寫腳本，仲可以用講嘅開程式同網頁。你想點用？"),
            ForeColor = Ui.Text, Font = Ui.F(10f), AutoSize = false, Bounds = new Rectangle(Ui.S(16), Ui.S(14), w - Ui.S(32), Ui.S(44))
        });
        Controls.Add(new Label
        {
            Text = Lang.T("之後隨時可以喺「AI 助手 → AI 模型」更改。"),
            ForeColor = Ui.TextFaint, Font = Ui.F(8.75f), AutoSize = false, Bounds = new Rectangle(Ui.S(16), Ui.S(60), w - Ui.S(32), Ui.S(20))
        });
        var rec = LocalAi.Recommended;
        int y = Ui.S(88);
        void Row(string title, string sub, string btn, BtnKind kind, Choice c)
        {
            var panel = new Panel { BackColor = Ui.CardHi, Bounds = new Rectangle(Ui.S(12), y, w - Ui.S(24), rowH - Ui.S(8)) };
            var t = new Label { Text = title, Font = Ui.F(10.5f, FontStyle.Bold), ForeColor = Ui.Text, AutoSize = false, Bounds = new Rectangle(Ui.S(12), Ui.S(8), panel.Width - Ui.S(150), Ui.S(22)) };
            var d = new Label { Text = sub, Font = Ui.F(8.75f), ForeColor = Ui.TextDim, AutoSize = false, Bounds = new Rectangle(Ui.S(12), Ui.S(30), panel.Width - Ui.S(150), Ui.S(36)) };
            var b = new FancyButton { Text = btn, Kind = kind, Font = Ui.F(9.5f) };
            b.SetBounds(panel.Width - Ui.S(128), Ui.S(17), Ui.S(116), Ui.S(34));
            b.Click += (_, _) => { Result = c; Close(); };
            panel.Controls.AddRange(new Control[] { t, d, b });
            Controls.Add(panel);
            y += rowH;
        }
        Row(Lang.T("免費本地 AI"),
            Lang.F("喺你部機自己行，唔使帳號、唔使錢，下載完唔使上網。建議：{0}（{1}）", rec.Label, rec.Size),
            Lang.T("下載"), BtnKind.Primary, Choice.Local);
        Row(Lang.T("用我自己嘅 AI"),
            Lang.T("Claude、ChatGPT 或者 Gemini：用你電腦嘅官方工具同自己帳號，答得更聰明。"),
            Lang.T("設定"), BtnKind.Primary, Choice.Own);
        Row(Lang.T("暫時唔使"),
            Lang.T("唔用 AI 都可以用晒其他功能。"),
            Lang.T("稍後"), BtnKind.Ghost, Choice.Later);
    }
}

/// <summary>AI 助手嘅輸入卡：圓角、有邊框，打字時邊框變主題色。</summary>
internal sealed class Composer : Panel
{
    private readonly Control _inner;
    private bool _focused;

    public Composer(Control inner)
    {
        _inner = inner;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint |
                 ControlStyles.ResizeRedraw, true);
        BackColor = Ui.Card;
        inner.GotFocus += (_, _) => { _focused = true; Invalidate(); };
        inner.LostFocus += (_, _) => { _focused = false; Invalidate(); };
    }

    protected override void OnMouseDown(MouseEventArgs e) { base.OnMouseDown(e); _inner.Focus(); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        Ui.Clear(g, this, Field.BackOf(Parent));
        Ui.Smooth(g);
        var r = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
        using var path = Ui.Round(r, Ui.S(12f));
        using (var b = new SolidBrush(Ui.Card)) g.FillPath(b, path);
        using var pen = new Pen(_focused ? Ui.Accent : Ui.Border, _focused ? Ui.S(1.5f) : 1f);
        g.DrawPath(pen, path);
    }
}

/// <summary>細圖示掣（Windows 內置圖示字型；冇就用 emoji）。On = 已開啟（著主題色）。</summary>
internal sealed class IconBtn : Control
{
    private static readonly string? IconFamily = PickFamily();
    /// <summary>Windows 內置圖示字型（Segoe Fluent Icons / MDL2）；冇就 null。</summary>
    internal static string? Family => IconFamily;
    private static Font? _iconFont;
    private string _text;
    private readonly bool _glyph;

    /// <summary>換圖示（例如咪高峰 → 傳送 → 停止）。</summary>
    public void SetGlyph(string glyph, string fallback)
    {
        string t = _glyph ? glyph : fallback;
        if (t == _text) return;
        _text = t;
        Invalidate();
    }
    private bool _hover, _down, _on;

    public IconBtn(string glyph, string fallback, Action click)
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint |
                 ControlStyles.ResizeRedraw | ControlStyles.SupportsTransparentBackColor, true);
        _glyph = IconFamily != null;
        _text = _glyph ? glyph : fallback;
        Size = new Size(Ui.S(34), Ui.S(34));
        Cursor = Cursors.Hand;
        Click += (_, _) => { if (Enabled) click(); };
    }

    public bool On { get => _on; set { _on = value; Invalidate(); } }

    private static string? PickFamily()
    {
        try
        {
            using var fc = new System.Drawing.Text.InstalledFontCollection();
            var names = fc.Families.Select(f => f.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var n in new[] { "Segoe Fluent Icons", "Segoe MDL2 Assets" })
                if (names.Contains(n)) return n;
        }
        catch { }
        return null;
    }

    protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); _hover = true; Invalidate(); }
    protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); _hover = false; _down = false; Invalidate(); }
    protected override void OnMouseDown(MouseEventArgs e) { base.OnMouseDown(e); _down = true; Invalidate(); }
    protected override void OnMouseUp(MouseEventArgs e) { base.OnMouseUp(e); _down = false; Invalidate(); }
    protected override void OnEnabledChanged(EventArgs e) { base.OnEnabledChanged(e); Invalidate(); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        Ui.Clear(g, this, Field.BackFor(this));
        Ui.Smooth(g);
        var r = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
        if (Enabled && (_hover || _on))
        {
            using var path = Ui.Round(r, Ui.S(8f));
            var fill = _on ? Ui.Alpha(Ui.Accent, _hover ? 70 : 45) : _down ? Ui.Border : Ui.CardHi;
            using var b = new SolidBrush(fill);
            g.FillPath(b, path);
        }
        var col = !Enabled ? Ui.TextFaint : _on ? Ui.Accent : _hover ? Ui.Text : Ui.TextDim;
        var font = _glyph ? (_iconFont ??= new Font(IconFamily!, 12f, FontStyle.Regular, GraphicsUnit.Point)) : Ui.F(11f);
        TextRenderer.DrawText(g, _text, font, Rectangle.Round(r), col,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
    }
}

/// <summary>
/// AI 助手未有對話時嘅歡迎畫面（好似 Marketing Tools / Claude）：大標題、說明，同一格格建議，撳一下填入輸入框。
/// </summary>
internal sealed class AiWelcome : Panel
{
    private readonly Label _title, _sub;
    private readonly List<Control> _cards = new();

    public AiWelcome(string subtitle, Action<string> pick)
    {
        Dock = DockStyle.Fill;
        BackColor = Ui.Bg;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        _title = new Label { Text = Lang.T("有咩可以幫你？"), Font = Ui.F(17f, FontStyle.Bold), ForeColor = Ui.Text, BackColor = Ui.Bg, AutoSize = false, TextAlign = ContentAlignment.MiddleCenter };
        _sub = new Label { Text = subtitle, Font = Ui.F(9.75f), ForeColor = Ui.TextDim, BackColor = Ui.Bg, AutoSize = false, TextAlign = ContentAlignment.TopCenter };
        Controls.Add(_title);
        Controls.Add(_sub);
        _pick = pick;
        BuildCards();
        // 安裝 / 移除咗工具：建議跟住變
        Action changed = () => { if (!IsDisposed && IsHandleCreated) BeginInvoke(BuildCards); };
        Extensions.Changed += changed;
        Disposed += (_, _) => Extensions.Changed -= changed;
    }

    private readonly Action<string> _pick;

    /// <summary>重新隨機揀建議（開新對話時）。</summary>
    public void Shuffle() => BuildCards();

    /// <summary>每個已安裝嘅工具一格建議（AI 可以幫你用嗰個工具）；一個工具都冇就出一般建議。</summary>
    private void BuildCards()
    {
        foreach (var c in _cards) { Controls.Remove(c); c.Dispose(); }
        _cards.Clear();
        // 隨機揀，最多 9 個（每次開新對話都會重新揀過）
        var items = ToolSuggest.Installed().OrderBy(_ => Random.Shared.Next()).Take(9)
            .Select(x => (Extensions.Look(x.Id).Glyph + "  " + x.Name, x.Prompt)).ToList();
        if (items.Count == 0)
            items = new List<(string, string)>
            {
                (Lang.T("寫電郵"), Lang.T("幫我寫一封電郵，內容係：")),
                (Lang.T("整理重點"), Lang.T("幫我將以下內容整理成幾個重點：")),
                (Lang.T("翻譯"), Lang.T("將以下文字翻譯做英文：")),
            };
        foreach (var (t, pr) in items)
        {
            var c = new SuggestCard(t, pr);
            c.Click += (_, _) => _pick(pr);
            _cards.Add(c);
            Controls.Add(c);
        }
        PerformLayout();
    }

    protected override void OnLayout(LayoutEventArgs e)
    {
        base.OnLayout(e);
        if (_cards.Count == 0) return;
        int w = ClientSize.Width, maxW = Math.Min(w - Ui.S(16), Ui.S(760));
        int cols = maxW >= Ui.S(560) ? 3 : maxW >= Ui.S(340) ? 2 : 1;
        int gap = Ui.S(12), cw = (maxW - gap * (cols - 1)) / cols, ch = Ui.S(78);
        int rows = (_cards.Count + cols - 1) / cols;
        int subH = TextRenderer.MeasureText(_sub.Text, _sub.Font, new Size(maxW, 0), TextFormatFlags.WordBreak).Height + Ui.S(4);
        int H = ClientSize.Height;
        // 位唔夠：先收起圖示同說明，再減少建議卡行數（唔好被輸入框遮住）
        bool icon = true, sub = true;
        int Need(int r) => (icon ? Ui.S(70) : 0) + Ui.S(46) + (sub ? subH + Ui.S(22) : Ui.S(10)) + r * ch + Math.Max(0, r - 1) * gap;
        if (Need(rows) > H) icon = false;
        if (Need(rows) > H) sub = false;
        while (rows > 0 && Need(rows) > H) rows--;
        int total = Need(rows);
        int x0 = (w - maxW) / 2, y = Math.Max(0, (H - total) / 2);
        _iconY = icon ? y : -9999;
        if (icon) y += Ui.S(70);
        _title.SetBounds(x0, y, maxW, Ui.S(40)); y += Ui.S(46);
        _sub.Visible = sub;
        if (sub) { _sub.SetBounds(x0, y, maxW, subH); y += subH + Ui.S(22); } else y += Ui.S(10);
        for (int i = 0; i < _cards.Count; i++)
        {
            _cards[i].Visible = i / cols < rows;
            _cards[i].SetBounds(x0 + (i % cols) * (cw + gap), y + (i / cols) * (ch + gap), cw, ch);
        }
        Invalidate();
    }

    private int _iconY;

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Ui.Bg);
        Ui.Smooth(g);
        int d = Ui.S(56), x = (ClientSize.Width - d) / 2;
        using (var b = new SolidBrush(Ui.Alpha(Ui.Accent, 38))) g.FillEllipse(b, x, _iconY, d, d);
        TextRenderer.DrawText(g, "✦", Ui.F(20f), new Rectangle(x, _iconY, d, d), Ui.Accent,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
    }

    /// <summary>一格建議：標題 + 會填入嘅句子；滑過著主題色邊。</summary>
    private sealed class SuggestCard : Control
    {
        private readonly string _t, _p;
        private bool _hover;

        public SuggestCard(string t, string p)
        {
            _t = t; _p = p;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            Cursor = Cursors.Hand;
        }

        protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); _hover = true; Invalidate(); }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); _hover = false; Invalidate(); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(Ui.Bg);
            Ui.Smooth(g);
            var r = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
            using var path = Ui.Round(r, Ui.S(12f));
            using (var b = new SolidBrush(_hover ? Ui.Mix(Ui.Card, Ui.Accent, 0.08f) : Ui.Card)) g.FillPath(b, path);
            using (var pen = new Pen(_hover ? Ui.Accent : Ui.Border, 1f)) g.DrawPath(pen, path);
            int pad = Ui.S(14);
            TextRenderer.DrawText(g, _t, Ui.F(10f, FontStyle.Bold), new Rectangle(pad, Ui.S(12), Width - pad * 2, Ui.S(22)), Ui.Text,
                TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine);
            TextRenderer.DrawText(g, _p, Ui.F(8.75f), new Rectangle(pad, Ui.S(36), Width - pad * 2, Height - Ui.S(42)), Ui.TextDim,
                TextFormatFlags.WordBreak | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        }
    }
}

/// <summary>輸入框右下角嘅細字掣（好似 Claude 揀模型）：字 + ▾，滑過有淺色底。</summary>
internal sealed class TextPill : Control
{
    private bool _hover;

    public TextPill()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint |
                 ControlStyles.ResizeRedraw | ControlStyles.SupportsTransparentBackColor, true);
        Cursor = Cursors.Hand;
        Font = Ui.F(9.25f);
    }

    /// <summary>淡色字（思考程度），喺模型名後面。</summary>
    public string Sub { get => _sub; set { _sub = value ?? ""; Invalidate(); } }
    private string _sub = "";

    public int PreferredWidth => TextRenderer.MeasureText(Text, Font).Width + (_sub.Length > 0 ? TextRenderer.MeasureText(_sub, Font).Width + Ui.S(10) : 0) + Ui.S(44);

    protected override void OnTextChanged(EventArgs e) { base.OnTextChanged(e); Invalidate(); }
    protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); _hover = true; Invalidate(); }
    protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); _hover = false; Invalidate(); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        Ui.Clear(g, this, Field.BackFor(this));
        Ui.Smooth(g);
        if (_hover && Enabled)
        {
            using var path = Ui.Round(new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f), Ui.S(8f));
            using var b = new SolidBrush(Ui.CardHi);
            g.FillPath(b, path);
        }
        var col = !Enabled ? Ui.TextFaint : _hover ? Ui.Text : Ui.TextDim;
        var tf = TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix;
        int tw = Math.Min(TextRenderer.MeasureText(Text, Font).Width, Width - Ui.S(30));
        TextRenderer.DrawText(g, Text, Font, new Rectangle(Ui.S(10), 0, tw, Height), col, tf);
        if (_sub.Length > 0 && Ui.S(18) + tw < Width - Ui.S(30))
            TextRenderer.DrawText(g, _sub, Font, new Rectangle(Ui.S(18) + tw, 0, Width - Ui.S(48) - tw, Height), Enabled ? Ui.TextFaint : Ui.TextFaint, tf);
        Field.Chevron(g, new PointF(Width - Ui.S(14), Height / 2f), Ui.S(3.5f), false, col);
    }
}

/// <summary>
/// AI 分工（全部對話共用）：每類工作（一般對話、文書、代碼、圖片、影片…）可以開關，同揀交俾邊個 AI。
/// 「一般對話」嘅 AI 就係主管；「內容審查」開咗就每次最後答覆都檢查一次。存喺 data\\ai\\team.json。
/// </summary>
internal static class AiTeam
{
    internal sealed class Role
    {
        public string Id { get; set; } = "";
        public string Name { get; set; } = "";   // 自己加嘅分工先有；內置嘅跟語言
        public bool On { get; set; }
        public string Ai { get; set; } = "";
        /// <summary>用邊個模型；空 = 跟嗰個 AI 自己嘅設定。</summary>
        public string Model { get; set; } = "";
        public bool Custom { get; set; }
    }

    private sealed class Data
    {
        public bool Enabled { get; set; }
        public List<Role> Roles { get; set; } = new();
    }

    public static readonly string[] Builtin = { "chat", "doc", "code", "image", "video", "research", "translate", "review" };
    private static string FilePath => Path.Combine(AiProvider.WorkDir, "team.json");
    private static Data _d = Load();

    public static bool Enabled { get => _d.Enabled; set => _d.Enabled = value; }
    public static List<Role> Roles => _d.Roles;
    public static Role? Get(string id) => _d.Roles.FirstOrDefault(r => r.Id == id);
    /// <summary>主管 = 「一般對話」嘅 AI。</summary>
    public static AiProvider? LeadProvider => Get("chat") is { } c && AiProvider.TryGet(c.Ai) is { } p && p.Find() != null ? p : null;
    public static bool Active => _d.Enabled && LeadProvider != null;
    public static string AiOf(string roleId, string lead) => roleId == "chat" ? lead : Get(roleId)?.Ai ?? lead;
    /// <summary>呢項分工指定嘅模型（null = 跟 AI 設定）。</summary>
    public static string? ModelOf(string roleId) => Get(roleId)?.Model is { Length: > 0 } m ? m : null;

    public static string RoleName(Role? r) => r == null ? Lang.T("成員") : r.Custom ? r.Name : r.Id switch
    {
        "chat" => Lang.T("一般對話"), "doc" => Lang.T("文書項目"), "code" => Lang.T("代碼編寫"), "image" => Lang.T("圖片生成"),
        "video" => Lang.T("影片生成"), "research" => Lang.T("搵資料"), "translate" => Lang.T("翻譯"), "review" => Lang.T("內容審查"), _ => r.Name,
    };

    public static string AiName(string key) => key switch
    {
        "localimage" => Lang.T("本機 AI 製圖"), "localvideo" => Lang.T("本機 AI 製影片"), _ => AiProvider.TryGet(key)?.Name ?? key,
    };

    /// <summary>呢個 AI 而家用唔用得（已安裝；本機製圖 / 製影片一律當用得，未裝會喺視窗入面教你裝）。</summary>
    public static bool Ready(string key) => key is "localimage" or "localvideo" || Installed().Any(p => p.Key == key);

    private static Data Load()
    {
        Data d;
        try { d = File.Exists(FilePath) ? JsonSerializer.Deserialize<Data>(File.ReadAllText(FilePath)) ?? new Data() : new Data(); }
        catch (Exception ex) { AppPaths.LogError("AI 分工設定", ex); d = new Data(); }
        d.Roles ??= new();
        // 補返未有嘅內置分工（預設：一般對話 + 代碼編寫開；其他關）
        var inst = Installed().Select(p => p.Key).ToList();
        string first = inst.FirstOrDefault() ?? "claude";
        string other = inst.FirstOrDefault(k => k != first) ?? first;
        foreach (var id in Builtin)
        {
            if (d.Roles.Any(r => r.Id == id)) continue;
            string ai = id switch
            {
                "image" => "localimage", "video" => "localvideo",
                "code" => inst.Contains("claude") ? "claude" : first,
                "research" => inst.Contains("gemini") ? "gemini" : other,
                "review" => other,
                _ => first,
            };
            d.Roles.Insert(Math.Min(Array.IndexOf(Builtin, id), d.Roles.Count), new Role { Id = id, On = id is "chat" or "code", Ai = ai });
        }
        d.Roles.First(r => r.Id == "chat").On = true;
        return d;
    }

    public static void Save()
    {
        try { Directory.CreateDirectory(AiProvider.WorkDir); File.WriteAllText(FilePath, JsonSerializer.Serialize(_d, new JsonSerializerOptions { WriteIndented = true })); }
        catch (Exception ex) { AppPaths.LogError("儲存 AI 分工", ex); }
    }

    /// <summary>讀主管回覆嘅 JSON：{"plan":"…","tasks":[{"role":"code","task":"…"}]}；唔係 JSON = 主管直接答咗。</summary>
    public static List<(string Role, string Task)> ParsePlan(string text, HashSet<string> ids, out string plan)
    {
        plan = "";
        var list = new List<(string, string)>();
        string t0 = text.Trim();
        if (t0.StartsWith("```")) t0 = t0.Trim('`').Trim();
        if (t0.StartsWith("json", StringComparison.OrdinalIgnoreCase)) t0 = t0[4..].Trim();
        if (!t0.StartsWith('{') || !t0.Contains("\"tasks\"")) return list;
        int b = t0.LastIndexOf('}');
        try
        {
            using var doc = JsonDocument.Parse(t0[..(b + 1)]);
            var root = doc.RootElement;
            if (root.TryGetProperty("plan", out var pl) && pl.ValueKind == JsonValueKind.String) plan = pl.GetString() ?? "";
            if (!root.TryGetProperty("tasks", out var ts) || ts.ValueKind != JsonValueKind.Array) return list;
            foreach (var t in ts.EnumerateArray())
            {
                string role = t.TryGetProperty("role", out var x) && x.ValueKind == JsonValueKind.String ? (x.GetString() ?? "").Trim().ToLowerInvariant() : "";
                string task = t.TryGetProperty("task", out var y) && y.ValueKind == JsonValueKind.String ? (y.GetString() ?? "").Trim() : "";
                if (ids.Contains(role) && task.Length > 0) list.Add((role, task));
                if (list.Count == 4) break;
            }
        }
        catch { list.Clear(); }
        return list;
    }

    /// <summary>部機裝咗嘅 AI（本地 AI 要有下載咗嘅模型）。</summary>
    public static List<AiProvider> Installed() => AiProvider.All.Where(p => p is LocalProvider
        ? LocalAi.BinReady && LocalAi.Models.Any(LocalAi.ModelReady)
        : p.Find() != null).ToList();
}

/// <summary>「設定 AI 分工」：每類工作開唔開、交俾邊個 AI；可以自己加分工。</summary>
internal sealed class AiTeamDialog : Form
{
    private sealed class Opt
    {
        public string Key = "", Label = "";
        public override string ToString() => Label;
    }

    private sealed class Row
    {
        public AiTeam.Role Role = null!;
        public CheckBox On = null!;
        public TextBox? Name;
        public ComboBox Ai = null!, Model = null!;
        public Control AiHost = null!, ModelHost = null!;
        public Control? NameHost;
        public Label? Remove, LeadLabel;
    }

    private readonly List<Row> _rows = new();
    private readonly Panel _host = new() { BackColor = Ui.Card, AutoScroll = true };
    private readonly Panel _leadHost = new() { BackColor = Ui.Card };
    private readonly TitledBox _box = new(Lang.T("詳細設定"));
    private readonly CheckBox _on;
    private readonly Label _msg;
    private readonly FancyButton _add, _ok, _cancel;
    private List<AiProvider> _installed = AiTeam.Installed();
    private readonly Action<IWin32Window> _addAi;
    private readonly int W = Ui.S(720), Pad = Ui.S(20);
    private int _top;

    public AiTeamDialog(Action<IWin32Window> addAi)
    {
        _addAi = addAi;
        Text = Program.AppName + " - " + Lang.T("AI 分工");
        FormBorderStyle = FormBorderStyle.FixedDialog;
        StartPosition = FormStartPosition.CenterParent;
        MaximizeBox = MinimizeBox = false;
        ShowInTaskbar = false;
        BackColor = Ui.Card; ForeColor = Ui.Text;
        AutoScaleMode = AutoScaleMode.None;
        Font = Ui.F(9.75f);
        int cw = W - Pad * 2, y = Ui.S(16);
        Controls.Add(new Label { Text = Lang.T("AI 分工"), Font = Ui.F(12f, FontStyle.Bold), ForeColor = Ui.Text, BackColor = Ui.Card, AutoSize = false, Bounds = new Rectangle(Pad, y, cw, Ui.S(28)) });
        y += Ui.S(32);
        Controls.Add(new Label
        {
            Text = Lang.T("「一般對話」嘅 AI 做主管：簡單問題佢直接答，要幫手就按下面開咗嘅分工交俾對應嘅 AI，最後佢整合答覆。剔咗「內容審查」，每次最後答覆都會再檢查一次。"),
            ForeColor = Ui.TextDim, Font = Ui.F(9f), BackColor = Ui.Card, AutoSize = false, Bounds = new Rectangle(Pad, y, cw, Ui.S(40))
        });
        y += Ui.S(48);
        _on = new CheckBox { Text = Lang.T("開啟 AI 分工"), Checked = AiTeam.Enabled || !System.IO.File.Exists(Path.Combine(AiProvider.WorkDir, "team.json")), ForeColor = Ui.Text, BackColor = Ui.Card, AutoSize = false, Bounds = new Rectangle(Pad, y, cw, Ui.S(26)) };
        Controls.Add(_on);
        y += Ui.S(34);
        Controls.Add(new Label { Text = Lang.T("分工"), ForeColor = Ui.TextFaint, Font = Ui.F(8.75f, FontStyle.Bold), BackColor = Ui.Card, Bounds = new Rectangle(Pad + Ui.S(12), y, Ui.S(200), Ui.S(20)) });
        Controls.Add(new Label { Text = Lang.T("交俾邊個 AI"), ForeColor = Ui.TextFaint, Font = Ui.F(8.75f, FontStyle.Bold), BackColor = Ui.Card, Bounds = new Rectangle(Pad + Ui.S(262), y, Ui.S(200), Ui.S(20)) });
        Controls.Add(new Label { Text = Lang.T("模型"), ForeColor = Ui.TextFaint, Font = Ui.F(8.75f, FontStyle.Bold), BackColor = Ui.Card, Bounds = new Rectangle(Pad + Ui.S(462), y, Ui.S(160), Ui.S(20)) });
        y += Ui.S(24);
        _top = y;
        Controls.Add(_leadHost);
        Controls.Add(_box);
        _box.Controls.Add(_host);
        foreach (var r in AiTeam.Roles) AddRow(new AiTeam.Role { Id = r.Id, Name = r.Name, On = r.On, Ai = r.Ai, Model = r.Model, Custom = r.Custom });
        _add = new FancyButton { Text = Lang.T("＋ 加分工"), Kind = BtnKind.Ghost, Font = Ui.F(9.5f), Dashed = true };
        _add.Size = new Size(Math.Max(Ui.S(110), _add.GetPreferredSize(Size.Empty).Width), Ui.S(32));
        _add.Click += (_, _) => { AddRow(new AiTeam.Role { Id = "custom" + Guid.NewGuid().ToString("N")[..6], Name = "", On = true, Ai = _installed.FirstOrDefault()?.Key ?? "claude", Custom = true }); Relayout(); _rows[^1].Name?.Focus(); };
        _msg = new Label { ForeColor = Ui.Danger, BackColor = Ui.Card, Font = Ui.F(9f), AutoSize = false };
        _ok = new FancyButton { Text = Lang.T("儲存"), Kind = BtnKind.Primary, Font = Ui.F(9.5f), Size = new Size(Ui.S(96), Ui.S(32)) };
        _cancel = new FancyButton { Text = Lang.T("取消"), Kind = BtnKind.Ghost, Font = Ui.F(9.5f), Size = new Size(Ui.S(96), Ui.S(32)), DialogResult = DialogResult.Cancel };
        _ok.Click += (_, _) => SaveTeam();
        _box.Controls.Add(_add);
        Controls.AddRange(new Control[] { _msg, _ok, _cancel });
        CancelButton = _cancel;
        Relayout();
        HandleCreated += (_, _) => DarkTheme.DarkTitleBar(this);
    }

    private List<Opt> OptionsFor(AiTeam.Role r)
    {
        var list = _installed.Select(p => new Opt { Key = p.Key, Label = p.Name }).ToList();
        if (r.Id == "image") list.Insert(0, new Opt { Key = "localimage", Label = AiTeam.AiName("localimage") });
        if (r.Id == "video") list.Insert(0, new Opt { Key = "localvideo", Label = AiTeam.AiName("localvideo") });
        if (!list.Any(o => o.Key == r.Ai) && r.Ai.Length > 0) list.Add(new Opt { Key = r.Ai, Label = AiTeam.AiName(r.Ai) + Lang.T("（未安裝）") });
        list.Add(new Opt { Key = "#add", Label = Lang.T("＋ 新增 AI…") });
        return list;
    }

    private void AddRow(AiTeam.Role role)
    {
        var row = new Row { Role = role };
        bool lead = role.Id == "chat";
        row.On = new CheckBox
        {
            Text = role.Custom ? "" : AiTeam.RoleName(role) + (lead ? Lang.T("（主管）") : ""),
            Checked = role.On || lead, AutoCheck = !lead, ForeColor = Ui.Text, BackColor = Ui.Card, AutoSize = false
        };
        Control par = lead ? _leadHost : _host;
        par.Controls.Add(row.On);
        if (lead)
        {
            row.On.Visible = false;
            row.LeadLabel = new Label { Text = AiTeam.RoleName(role) + Lang.T("（主管）"), ForeColor = Ui.Text, BackColor = Ui.Card, Font = Ui.F(9.75f, FontStyle.Bold), AutoSize = false, TextAlign = ContentAlignment.MiddleLeft };
            par.Controls.Add(row.LeadLabel);
        }
        if (role.Custom)
        {
            row.Name = new TextBox { Text = role.Name, PlaceholderText = Lang.T("分工名稱，例如：寫文案") };
            row.NameHost = new InputHost(row.Name, Ui.S(200));
            _host.Controls.Add(row.NameHost);
            row.Remove = new Label { Text = "✕", ForeColor = Ui.TextDim, BackColor = Ui.Card, Cursor = Cursors.Hand, TextAlign = ContentAlignment.MiddleCenter, AutoSize = false };
            row.Remove.Click += (_, _) =>
            {
                _rows.Remove(row);
                foreach (var c in new Control?[] { row.On, row.NameHost, row.AiHost, row.ModelHost, row.Remove }) if (c != null) { _host.Controls.Remove(c); c.Dispose(); }
                Relayout();
            };
            _host.Controls.Add(row.Remove);
        }
        row.Ai = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList };
        foreach (var o in OptionsFor(role)) row.Ai.Items.Add(o);
        row.Ai.SelectedItem = row.Ai.Items.Cast<Opt>().FirstOrDefault(o => o.Key == role.Ai) ?? (row.Ai.Items.Count > 0 ? row.Ai.Items[0] : null);
        row.AiHost = new InputHost(row.Ai, Ui.S(190));
        par.Controls.Add(row.AiHost);
        row.Model = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList };
        row.ModelHost = new InputHost(row.Model, Ui.S(170));
        par.Controls.Add(row.ModelHost);
        FillModels(row, role.Model);
        row.Ai.Tag = row.Ai.SelectedItem;
        row.Ai.SelectionChangeCommitted += (_, _) =>
        {
            if (row.Ai.SelectedItem is Opt { Key: "#add" })
            {
                // 去返登入 / 揀 AI 嘅視窗，裝好之後更新全部清單
                row.Ai.SelectedItem = row.Ai.Tag;
                BeginInvoke(() =>
                {
                    _addAi(this);
                    _installed = AiTeam.Installed();
                    foreach (var r in _rows) RefillAi(r);
                });
                return;
            }
            row.Ai.Tag = row.Ai.SelectedItem;
            FillModels(row, "");
        };
        _rows.Add(row);
    }

    /// <summary>重新整 AI 清單（新增咗 AI 之後），保留原本揀咗嘅。</summary>
    private void RefillAi(Row row)
    {
        string keep = (row.Ai.SelectedItem as Opt)?.Key ?? row.Role.Ai;
        row.Ai.Items.Clear();
        foreach (var o in OptionsFor(row.Role)) row.Ai.Items.Add(o);
        row.Ai.SelectedItem = row.Ai.Items.Cast<Opt>().FirstOrDefault(o => o.Key == keep) ?? row.Ai.Items[0];
        row.Ai.Tag = row.Ai.SelectedItem;
    }

    /// <summary>模型清單：跟 AI 設定 + 嗰個 AI 嘅模型（本地 AI / 製圖 / 製影片冇得揀）。</summary>
    private static void FillModels(Row row, string want)
    {
        row.Model.Items.Clear();
        row.Model.Items.Add(new Opt { Key = "", Label = Lang.T("跟 AI 設定") });
        string key = (row.Ai.SelectedItem as Opt)?.Key ?? "";
        if (AiProvider.TryGet(key) is { } p && p is not LocalProvider)
        {
            foreach (var (v, label) in p.ModelChoices) row.Model.Items.Add(new Opt { Key = v, Label = label });
            if (p.DefaultModelHint() is { Length: > 0 } h && !p.ModelChoices.Any(c => c.Value == h) && AiProvider.ValidModel(h))
                row.Model.Items.Add(new Opt { Key = h, Label = h });
        }
        if (want.Length > 0 && !row.Model.Items.Cast<Opt>().Any(o => o.Key == want)) row.Model.Items.Add(new Opt { Key = want, Label = want });
        row.Model.SelectedItem = row.Model.Items.Cast<Opt>().FirstOrDefault(o => o.Key == want) ?? row.Model.Items[0];
        row.Model.Enabled = true;   // 停用嘅下拉清單會變淺色底黑字（撞色）；冇得揀就淨係得「跟 AI 設定」一項
    }

    private void Relayout()
    {
        int y = 0, rowH = Ui.S(40), inset = Ui.S(12);
        foreach (var r in _rows.Where(r => r.Role.Id == "chat"))
        {
            r.LeadLabel?.SetBounds(0, Ui.S(2), Ui.S(240), Ui.S(30));
            r.AiHost.SetBounds(Ui.S(250), 0, Ui.S(190), Ui.S(34));
            r.ModelHost.SetBounds(Ui.S(450), 0, Ui.S(170), Ui.S(34));
        }
        _leadHost.SetBounds(Pad + inset, _top, W - Pad * 2 - inset, Ui.S(38));
        foreach (var r in _rows.Where(r => r.Role.Id != "chat"))
        {
            if (r.Role.Custom)
            {
                r.On.SetBounds(0, y + Ui.S(7), Ui.S(22), Ui.S(22));
                r.NameHost!.SetBounds(Ui.S(24), y, Ui.S(210), Ui.S(34));
            }
            else r.On.SetBounds(0, y + Ui.S(5), Ui.S(240), Ui.S(26));
            r.AiHost.SetBounds(Ui.S(250), y, Ui.S(190), Ui.S(34));
            r.ModelHost.SetBounds(Ui.S(450), y, Ui.S(170), Ui.S(34));
            r.Remove?.SetBounds(Ui.S(628), y + Ui.S(4), Ui.S(26), Ui.S(26));
            y += rowH;
        }
        int listH = Math.Min(y, Ui.S(40) * 9);
        int boxTop = _leadHost.Bottom + Ui.S(12), boxW = W - Pad * 2;
        _host.SetBounds(inset, Ui.S(36), boxW - inset * 2, listH);
        _add.Location = new Point(inset, _host.Bottom + Ui.S(6));
        _box.SetBounds(Pad, boxTop, boxW, _add.Bottom + Ui.S(14));
        _box.Invalidate();
        int by = _box.Bottom - Ui.S(34);
        _msg.SetBounds(Pad, by + Ui.S(40), W - Pad * 2, Ui.S(22));
        _ok.Location = new Point(W - Pad - _ok.Width, by + Ui.S(68));
        _cancel.Location = new Point(_ok.Left - Ui.S(8) - _cancel.Width, _ok.Top);
        ClientSize = new Size(W, _ok.Bottom + Pad);
    }

    private void SaveTeam()
    {
        foreach (var r in _rows.Where(r => r.Role.Custom))
            if ((r.Name?.Text.Trim() ?? "").Length == 0) { _msg.Text = Lang.T("自己加嘅分工要有名稱。"); r.Name?.Focus(); return; }
        var lead = _rows.First(r => r.Role.Id == "chat");
        if (_on.Checked && (lead.Ai.SelectedItem is not Opt lo || AiProvider.TryGet(lo.Key)?.Find() == null))
        {
            _msg.Text = Lang.T("「一般對話」（主管）要揀一個已安裝嘅 AI。");
            return;
        }
        AiTeam.Roles.Clear();
        foreach (var r in _rows)
            AiTeam.Roles.Add(new AiTeam.Role
            {
                Id = r.Role.Id, Custom = r.Role.Custom, Name = r.Name?.Text.Trim() ?? "",
                On = r.Role.Id == "chat" || r.On.Checked, Ai = (r.Ai.SelectedItem as Opt)?.Key ?? r.Role.Ai,
                Model = (r.Model.SelectedItem as Opt)?.Key ?? "",
            });
        AiTeam.Enabled = _on.Checked;
        AiTeam.Save();
        DialogResult = DialogResult.OK;
    }
}

/// <summary>Codex 嘅模型：讀 Codex 自己存嘅清單（~/.codex/models_cache.json），只列佢標示可以揀嘅。</summary>
internal static class CodexModels
{
    private static DateTime _stamp;
    private static (string Value, string Label)[] _list = Array.Empty<(string, string)>();
    private static Dictionary<string, string[]> _efforts = new();
    private static readonly string[] Known = { "low", "medium", "high", "xhigh", "max" };

    private static void Load()
    {
        try
        {
            string f = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".codex", "models_cache.json");
            if (!File.Exists(f)) { _list = Array.Empty<(string, string)>(); return; }
            var stamp = File.GetLastWriteTimeUtc(f);
            if (stamp == _stamp) return;
            _stamp = stamp;
            using var doc = JsonDocument.Parse(File.ReadAllText(f));
            if (!doc.RootElement.TryGetProperty("models", out var ms) || ms.ValueKind != JsonValueKind.Array) return;
            var list = new List<(int Pri, string Slug, string Name)>();
            var eff = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase);
            int i = 0;
            foreach (var m in ms.EnumerateArray())
            {
                i++;
                string S(string k) => m.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
                string slug = S("slug");
                if (slug.Length == 0 || !AiProvider.ValidModel(slug)) continue;
                if (m.TryGetProperty("supported_reasoning_levels", out var lv) && lv.ValueKind == JsonValueKind.Array)
                    eff[slug] = lv.EnumerateArray().Select(x => x.TryGetProperty("effort", out var e) ? e.GetString() ?? "" : "").Where(Known.Contains).ToArray();
                if (S("visibility") != "list") continue;
                int pri = m.TryGetProperty("priority", out var p) && p.ValueKind == JsonValueKind.Number ? p.GetInt32() : 1000 + i;
                list.Add((pri, slug, S("display_name") is { Length: > 0 } dn ? dn : slug));
            }
            _list = list.OrderBy(x => x.Pri).Select(x => (x.Slug, x.Name)).ToArray();
            _efforts = eff;
        }
        catch (Exception ex) { AppPaths.LogError("Codex 模型清單", ex); }
    }

    public static (string Value, string Label)[] List() { Load(); return _list; }

    /// <summary>呢個模型支援嘅思考程度；唔知就低 / 中 / 高。</summary>
    public static string[] Efforts(string model)
    {
        Load();
        return model.Length > 0 && _efforts.TryGetValue(model, out var e) && e.Length > 0 ? e : new[] { "low", "medium", "high" };
    }
}

/// <summary>有標題同圓角邊框嘅大框（例如 AI 分工嘅「詳細設定」）。</summary>
internal sealed class TitledBox : Panel
{
    private readonly string _title;

    public TitledBox(string title)
    {
        _title = title;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        BackColor = Ui.Card;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Ui.Card);
        Ui.Smooth(g);
        using var path = Ui.Round(new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f), Ui.S(10f));
                using (var pen = new Pen(Ui.BorderHi, 1f)) g.DrawPath(pen, path);
        TextRenderer.DrawText(g, _title, Ui.F(9.5f, FontStyle.Bold), new Point(Ui.S(14), Ui.S(10)), Ui.TextDim);
    }
}

/// <summary>
/// 工具箱入面嘅工具：新對話嘅建議（每個已安裝工具一句），同埋 AI 用 <<tool:代號>> 喺回覆度出「打開工具」掣。
/// </summary>
internal static class ToolSuggest
{
    private static string? Prompt(string id) => id switch
    {
        Extensions.Scripts => Lang.T("幫我整個腳本：每日開機自動開 Chrome"),
        Extensions.Office => Lang.T("幫我用文書工具寫一份會議紀錄"),
        Extensions.Cad => Lang.T("幫我用繪圖工具畫一個房間平面圖"),
        Extensions.Design => Lang.T("幫我用設計工具整一張活動海報"),
        Extensions.Web => Lang.T("幫我用網頁工具砌一個個人介紹網頁"),
        Extensions.Image => Lang.T("幫我用圖片處理將一批相片縮細同加水印"),
        Extensions.Qr => Lang.T("幫我整一個 Wi-Fi 二維碼"),
        Extensions.Translate => Lang.T("點樣用畫面翻譯即時翻譯遊戲入面嘅日文？"),
        Extensions.Ledger => Lang.T("幫我睇吓記帳入面今個月嘅開支，邊度可以慳"),
        Extensions.Unit => Lang.T("100 美金等於幾多港幣？"),
        Extensions.Cloud => Lang.T("幫我喺雲端伺服器開一個網站"),
        Extensions.Flash => Lang.T("推介幾個好玩嘅 Flash 小遊戲"),
        Extensions.Nas => Lang.T("幫我睇吓 NAS 嘅容量同備份狀態"),
        Extensions.Repair => Lang.T("我有個打唔開嘅 Word 檔，幫我用檔案修復救返"),
        Extensions.Mail => Lang.T("幫我睇吓今日嘅電郵，整理重點同要回覆嘅信"),
        Extensions.Plugins => Lang.T("幫我喺工作坊整一個自己嘅小工具"),
        Extensions.Recorder => Lang.T("點樣用螢幕錄影錄低遊戲畫面，畫質點設定好？"),
        Extensions.Editor => Lang.T("幫我用影片剪輯將幾段片剪埋一齊再加字幕"),
        Extensions.Convert => Lang.T("幫我將影片轉做 MP4，或者將 PDF 轉做 Word"),
        Extensions.Clipboard => Lang.T("點樣喺剪貼簿紀錄搵返之前複製過嘅文字？"),
        Extensions.Perf => Lang.T("睇吓我部電腦而家 CPU、記憶體同溫度"),
        Extensions.Window => Lang.T("幫我將兩個視窗排成左右一邊一個"),
        Extensions.Ocr => Lang.T("幫我將截圖入面嘅文字抽出嚟"),
        Extensions.Replay => Lang.T("點樣用精彩重播儲存頭先 30 秒嘅遊戲畫面？"),
        Extensions.Remap => Lang.T("幫我將 Caps Lock 改做 Ctrl"),
        Extensions.Disk => Lang.T("幫我睇吓邊啲檔案同軟件最食位，清啲空間"),
        Extensions.GameServer => Lang.T("幫我開一個 Valheim 伺服器俾朋友入嚟玩"),
        Extensions.Remote => Lang.T("點樣用遠端桌面喺外面連返屋企部電腦？"),
        _ => null,
    };

    /// <summary>已安裝、而且有建議嘅工具。</summary>
    public static List<(string Id, string Name, string Prompt)> Installed() =>
        Extensions.All.Where(e => Extensions.IsInstalled(e.Id) && Prompt(e.Id) != null).Select(e => (e.Id, e.Name, Prompt(e.Id)!)).ToList();

    /// <summary>話俾 AI 知用戶裝咗咩工具，同埋點樣出「打開工具」掣。</summary>
    public static string Hint()
    {
        var list = Extensions.All.Where(e => Extensions.IsInstalled(e.Id)).Select(e => e.Id + "=" + e.Name).ToList();
        if (list.Count == 0) return "";
        return "\n[MultiTool 工具: 用戶喺拉比工具箱裝咗呢啲工具（代號=名稱）：" + string.Join("、", list) +
               "。如果用戶想做嘅嘢可以用其中一個工具做，就教佢點用，並喺回覆加 <<tool:代號>>，介面會變成「打開工具」掣。" +
               (Extensions.IsInstalled(Extensions.Scripts) ? "用戶叫你整腳本 / 巨集 / 自動按鍵等，而你有 rabi_pc 嘅 create_script 工具，就直接用佢喺「我的腳本」建立，唔好淨係教。" : "") +
               "如果你有 rabi_pc 嘅 app_view / app_click / app_set 工具，就可以直接幫用戶用任何一個工具嘅任何功能：先 app_view 睇介面，再撳掣或者填欄位，做完再 app_view 確認結果；用戶叫你用工具做嘢就直接做，唔好淨係教。]";
    }

    private static readonly System.Text.RegularExpressions.Regex Tag = new(@"<<\s*tool\s*:\s*([\w-]+)\s*>>", System.Text.RegularExpressions.RegexOptions.IgnoreCase);

    /// <summary>回覆入面嘅 <<tool:代號>> → Markdown 連結（撳一下打開工具）；未安裝就拎走。</summary>
    public static string Links(string text) => Tag.Replace(text, m =>
    {
        string id = m.Groups[1].Value.ToLowerInvariant();
        var e = Extensions.All.FirstOrDefault(x => x.Id == id);
        return e != null && Extensions.IsInstalled(id) ? $"[▶ {Lang.F("打開{0}", e.Name)}](rabi-tool:{id})" : "";
    });
}
