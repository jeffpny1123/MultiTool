using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace MultiTool.Ai;

// =====================================================================
//  AI 遙控電腦（好似 Claude Code 嘅 computer use）：工具箱開一個本機 MCP 伺服器（HTTP，淨係 127.0.0.1），
//  俾 Claude Code 用截圖、撳滑鼠、打字、按鍵、捲動。每次操控一個新程式之前，喺對話入面問用家
//  （允許一次 / 呢個對話一律允許 / 拒絕）。唔准操控拉比工具箱自己（費事 AI 自己撳「允許」）。
// =====================================================================

internal sealed class PcSession
{
    public string Token { get; } = Guid.NewGuid().ToString("N");
    /// <summary>問用家：(程式名, 做乜) → "once" / "app" / "all" / "deny"。</summary>
    public required Func<string, string, Task<string>> Ask { get; init; }
    /// <summary>喺對話度顯示一行做咗乜。</summary>
    public required Action<string> Log { get; init; }
    /// <summary>用家准咗嘅程式 / 工具（同一個對話共用，「* 」= 全部）。</summary>
    public HashSet<string> Allowed { get; init; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>俾唔俾遙控電腦嘅工具（冇開就淨係有權限詢問工具）。</summary>
    public bool PcTools { get; init; }
    /// <summary>手動模式：控制電腦每個動作都問。</summary>
    public bool AlwaysAsk { get; init; }
    /// <summary>AI 用工具箱嘅工具整好咗嘢：(工具代號, 項目, 名稱) → 回覆底下出「前往」掣。</summary>
    public Action<string, string, string>? Created { get; init; }
    /// <summary>AI 更新咗工作清單：(內容, pending / in_progress / completed)。</summary>
    public Action<List<(string Text, string Status)>>? Plan { get; init; }
    public double Scale = 1;
    public Rectangle Screen;
}

internal static class PcControl
{
    private static TcpListener? _listener;
    private static int _port;
    private static readonly ConcurrentDictionary<string, PcSession> Sessions = new();
    public const string ServerName = "rabi_pc";

    public const string ApproveTool = "mcp__rabi_pc__approve";

    public static PcSession Open(Func<string, string, Task<string>> ask, Action<string> log, HashSet<string> allowed, bool pcTools, bool alwaysAsk,
        Action<List<(string Text, string Status)>>? plan = null, Action<string, string, string>? created = null)
    {
        var s = new PcSession { Ask = ask, Log = log, Allowed = allowed, PcTools = pcTools, AlwaysAsk = alwaysAsk, Plan = plan, Created = created };
        Sessions[s.Token] = s;
        return s;
    }

    public static void Close(PcSession s) => Sessions.TryRemove(s.Token, out _);

    /// <summary>呢個對話嘅 MCP 網址（Codex / Gemini 直接用）。</summary>
    public static string Url(PcSession s)
    {
        EnsureServer();
        return $"http://127.0.0.1:{_port}/mcp/{s.Token}";
    }

    /// <summary>Gemini CLI 用嘅設定檔（暫存，經 GEMINI_CLI_SYSTEM_SETTINGS_PATH 俾佢）。</summary>
    public static string GeminiSettings(PcSession s)
    {
        var json = new JsonObject
        {
            ["mcpServers"] = new JsonObject
            {
                // trust：唔使 Gemini 自己再問；權限由工具箱嘅權限卡管
                [ServerName] = new JsonObject { ["httpUrl"] = Url(s), ["trust"] = true, ["timeout"] = 600000 }
            }
        };
        string path = Path.Combine(Path.GetTempPath(), "rabi-gemini-" + s.Token[..8] + ".json");
        File.WriteAllText(path, json.ToJsonString());
        return path;
    }

    /// <summary>俾 Claude Code 用嘅 --mcp-config 檔（暫存）。</summary>
    public static string ConfigFile(PcSession s)
    {
        EnsureServer();
        var json = new JsonObject
        {
            ["mcpServers"] = new JsonObject
            {
                [ServerName] = new JsonObject { ["type"] = "http", ["url"] = $"http://127.0.0.1:{_port}/mcp/{s.Token}" }
            }
        };
        string path = Path.Combine(Path.GetTempPath(), "rabi-mcp-" + s.Token[..8] + ".json");
        File.WriteAllText(path, json.ToJsonString());
        return path;
    }

    private static void EnsureServer()
    {
        if (_listener != null) return;
        _listener = new TcpListener(IPAddress.Loopback, 0);
        _listener.Start();
        _port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        var l = _listener;
        _ = Task.Run(async () =>
        {
            while (true)
            {
                TcpClient c;
                try { c = await l.AcceptTcpClientAsync(); } catch { return; }
                _ = Task.Run(() => ServeAsync(c));
            }
        });
    }

    // ---------------- 細 HTTP 伺服器（MCP Streamable HTTP：POST JSON-RPC，回 JSON）----------------
    private static async Task ServeAsync(TcpClient client)
    {
        using var _ = client;
        var s = client.GetStream();
        try
        {
            while (true)
            {
                var (method, path, headers, body) = await ReadRequestAsync(s);
                if (method == null) return;
                string token = path.StartsWith("/mcp/") ? path[5..].Split('?')[0] : "";
                if (!Sessions.TryGetValue(token, out var sess)) { await WriteAsync(s, 404, "text/plain", "not found"); continue; }
                if (method == "DELETE") { await WriteAsync(s, 200, "text/plain", ""); continue; }
                if (method != "POST") { await WriteAsync(s, 405, "text/plain", ""); continue; }
                JsonNode? req;
                try { req = JsonNode.Parse(body); } catch { await WriteAsync(s, 400, "text/plain", "bad json"); continue; }
                if (req is JsonArray arr)
                {
                    var outs = new JsonArray();
                    foreach (var r in arr) if (await HandleAsync(sess, r!) is { } o) outs.Add(o);
                    if (outs.Count == 0) await WriteAsync(s, 202, "text/plain", "");
                    else await WriteAsync(s, 200, "application/json", outs.ToJsonString());
                }
                else
                {
                    var resp = await HandleAsync(sess, req!);
                    if (resp == null) await WriteAsync(s, 202, "text/plain", "");
                    else await WriteAsync(s, 200, "application/json", resp.ToJsonString());
                }
            }
        }
        catch { }
    }

    private static async Task<(string? Method, string Path, Dictionary<string, string> Headers, string Body)> ReadRequestAsync(NetworkStream s)
    {
        var head = new List<byte>();
        var one = new byte[1];
        while (true)
        {
            int n = await s.ReadAsync(one);
            if (n == 0) return (null, "", new(), "");
            head.Add(one[0]);
            int c = head.Count;
            if (c >= 4 && head[c - 1] == '\n' && head[c - 2] == '\r' && head[c - 3] == '\n' && head[c - 4] == '\r') break;
            if (c > 65536) return (null, "", new(), "");
        }
        var lines = Encoding.ASCII.GetString(head.ToArray()).Split("\r\n");
        var first = lines[0].Split(' ');
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var l in lines.Skip(1))
        {
            int i = l.IndexOf(':');
            if (i > 0) headers[l[..i].Trim()] = l[(i + 1)..].Trim();
        }
        int len = headers.TryGetValue("Content-Length", out var cl) && int.TryParse(cl, out var v) ? v : 0;
        var buf = new byte[len];
        int got = 0;
        while (got < len)
        {
            int n = await s.ReadAsync(buf.AsMemory(got));
            if (n == 0) break;
            got += n;
        }
        return (first[0], first.Length > 1 ? first[1] : "/", headers, Encoding.UTF8.GetString(buf, 0, got));
    }

    private static async Task WriteAsync(NetworkStream s, int code, string type, string body)
    {
        var b = Encoding.UTF8.GetBytes(body);
        string reason = code switch { 200 => "OK", 202 => "Accepted", 400 => "Bad Request", 404 => "Not Found", _ => "Method Not Allowed" };
        var h = Encoding.ASCII.GetBytes($"HTTP/1.1 {code} {reason}\r\nContent-Type: {type}\r\nContent-Length: {b.Length}\r\nConnection: keep-alive\r\n\r\n");
        await s.WriteAsync(h);
        await s.WriteAsync(b);
    }

    // ---------------- JSON-RPC / MCP ----------------
    private static async Task<JsonNode?> HandleAsync(PcSession sess, JsonNode req)
    {
        var id = req["id"]?.DeepClone();
        string method = req["method"]?.GetValue<string>() ?? "";
        if (id == null) return null;   // 通知：唔使回覆
        JsonNode result;
        try
        {
            switch (method)
            {
                case "initialize":
                    result = new JsonObject
                    {
                        ["protocolVersion"] = req["params"]?["protocolVersion"]?.GetValue<string>() ?? "2025-03-26",
                        ["capabilities"] = new JsonObject { ["tools"] = new JsonObject() },
                        ["serverInfo"] = new JsonObject { ["name"] = "rabi-pc", ["version"] = "1.0" },
                        ["instructions"] = "Control the user's Windows PC. Take a screenshot first; coordinates are in the latest screenshot's pixels. The user approves each new app in the chat."
                    };
                    break;
                case "ping":
                    result = new JsonObject();
                    break;
                case "tools/list":
                    var tools = sess.PcTools ? Tools() : new JsonArray();
                    // 用工具箱嘅工具（通用）：睇介面、撳掣、填欄位
                    tools.Add(new JsonObject
                    {
                        ["name"] = "app_view",
                        ["description"] = "Open a Rabi Toolkit tool and list its controls (buttons, text boxes, dropdowns, checkboxes, lists) with [id] numbers and current values. " +
                                          "If a dialog is open it lists the dialog instead. Use this to operate any feature of any installed tool. Installed tools (id=name): " + AppControl.ToolList(),
                        ["inputSchema"] = Schema(("tool", "string", "Tool id, e.g. scripts", true)),
                    });
                    tools.Add(new JsonObject
                    {
                        ["name"] = "app_click",
                        ["description"] = "Click a button / checkbox / radio / item by its [id] from the latest app_view. Then call app_view again to see the result.",
                        ["inputSchema"] = Schema(("id", "integer", "Control id", true)),
                    });
                    tools.Add(new JsonObject
                    {
                        ["name"] = "app_set",
                        ["description"] = "Set a value by [id] from the latest app_view: text box text, dropdown option, list item, number, date or checkbox (on/off).",
                        ["inputSchema"] = Schema(("id", "integer", "Control id", true), ("value", "string", "New value", true)),
                    });
                    // 工具箱入面嘅工具（每個工具本身嘅 AI 功能）
                    if (Extensions.IsInstalled(Extensions.Scripts))
                        tools.Add(new JsonObject
                        {
                            ["name"] = "create_script",
                            ["description"] = "Create a new automation script in Rabi Toolkit's \"My Scripts\" tool (key presses, clicks, waits, loops, conditions...). " +
                                              "Use this whenever the user asks for a script / macro / automation that My Scripts can do, instead of writing code. " +
                                              "The app shows a button to open the new script. Script format:\n" + ScriptJson.Spec,
                            ["inputSchema"] = new JsonObject
                            {
                                ["type"] = "object",
                                ["properties"] = new JsonObject
                                {
                                    ["name"] = new JsonObject { ["type"] = "string", ["description"] = "Script name in the user's language" },
                                    ["script"] = new JsonObject { ["type"] = "object", ["description"] = "The script JSON described above" },
                                },
                                ["required"] = new JsonArray("name", "script"),
                            },
                        });
                    tools.Add(new JsonObject
                    {
                        ["name"] = "plan",
                        ["description"] = "Show the user your task list for multi-step work (like a todo list). Call it at the start with all steps, then again whenever a step starts or finishes. Exactly one step should be in_progress while working.",
                        ["inputSchema"] = new JsonObject
                        {
                            ["type"] = "object",
                            ["properties"] = new JsonObject
                            {
                                ["items"] = new JsonObject
                                {
                                    ["type"] = "array",
                                    ["items"] = new JsonObject
                                    {
                                        ["type"] = "object",
                                        ["properties"] = new JsonObject
                                        {
                                            ["content"] = new JsonObject { ["type"] = "string" },
                                            ["status"] = new JsonObject { ["type"] = "string", ["enum"] = new JsonArray("pending", "in_progress", "completed") },
                                        },
                                        ["required"] = new JsonArray("content", "status"),
                                    },
                                },
                            },
                            ["required"] = new JsonArray("items"),
                        },
                    });
                    tools.Add(new JsonObject
                    {
                        ["name"] = "approve",
                        ["description"] = "Permission prompt: asks the user in the Rabi Toolkit chat whether a tool call may run.",
                        ["inputSchema"] = Schema(("tool_name", "string", "Tool", true), ("input", "object", "Tool input", true))
                    });
                    result = new JsonObject { ["tools"] = tools };
                    break;
                case "tools/call":
                    result = await CallAsync(sess, req["params"]?["name"]?.GetValue<string>() ?? "", req["params"]?["arguments"] as JsonObject ?? new JsonObject());
                    break;
                default:
                    return new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id, ["error"] = new JsonObject { ["code"] = -32601, ["message"] = "Method not found" } };
            }
        }
        catch (Exception ex)
        {
            result = Text("Error: " + ex.Message, true);
        }
        return new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id, ["result"] = result };
    }

    private static JsonObject Schema(params (string Name, string Type, string Desc, bool Req)[] ps)
    {
        var props = new JsonObject();
        foreach (var p in ps) props[p.Name] = new JsonObject { ["type"] = p.Type, ["description"] = p.Desc };
        return new JsonObject
        {
            ["type"] = "object",
            ["properties"] = props,
            ["required"] = new JsonArray(ps.Where(p => p.Req).Select(p => (JsonNode)JsonValue.Create(p.Name)!).ToArray())
        };
    }

    private static JsonArray Tools() => new()
    {
        new JsonObject { ["name"] = "screenshot", ["description"] = "Take a screenshot of the main screen. Use it before clicking; click coordinates use this image's pixels.", ["inputSchema"] = Schema() },
        new JsonObject { ["name"] = "click", ["description"] = "Click at (x, y) in the latest screenshot's pixels.", ["inputSchema"] = Schema(("x", "integer", "X", true), ("y", "integer", "Y", true), ("button", "string", "left (default), right or middle", false), ("double", "boolean", "Double-click", false)) },
        new JsonObject { ["name"] = "type", ["description"] = "Type text into the focused window.", ["inputSchema"] = Schema(("text", "string", "Text to type", true)) },
        new JsonObject { ["name"] = "key", ["description"] = "Press a key or combination, e.g. enter, tab, esc, ctrl+c, alt+tab, ctrl+shift+s.", ["inputSchema"] = Schema(("keys", "string", "Keys joined with +", true)) },
        new JsonObject { ["name"] = "scroll", ["description"] = "Scroll at (x, y).", ["inputSchema"] = Schema(("x", "integer", "X", true), ("y", "integer", "Y", true), ("direction", "string", "up or down", true), ("amount", "integer", "Notches (default 3)", false)) },
        new JsonObject { ["name"] = "move", ["description"] = "Move the mouse to (x, y) without clicking.", ["inputSchema"] = Schema(("x", "integer", "X", true), ("y", "integer", "Y", true)) },
    };

    private static JsonObject Text(string t, bool error = false) =>
        new() { ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = t }), ["isError"] = error };

    private static async Task<JsonObject> CallAsync(PcSession s, string name, JsonObject a)
    {
        int I(string k, int def = 0) => a[k] is JsonValue v && v.TryGetValue<int>(out var i) ? i : a[k] is JsonValue v2 && v2.TryGetValue<double>(out var d) ? (int)d : def;
        string S(string k) => a[k] is JsonValue v && v.TryGetValue<string>(out var t) ? t : "";
        Point P() { var r = s.Screen.IsEmpty ? Screen.PrimaryScreen!.Bounds : s.Screen; return new Point(r.X + (int)Math.Round(I("x") * s.Scale), r.Y + (int)Math.Round(I("y") * s.Scale)); }

        if (name == "approve") return await ApproveAsync(s, a);
        if (name == "create_script") return CreateScript(s, a);
        if (name is "app_view" or "app_click" or "app_set") return await AppAsync(s, name, a);
        if (name == "plan")
        {
            var list = new List<(string, string)>();
            if (a["items"] is JsonArray items)
                foreach (var it in items)
                    if (it?["content"]?.GetValue<string>() is { Length: > 0 } c) list.Add((c, it["status"]?.GetValue<string>() ?? "pending"));
            s.Plan?.Invoke(list);
            return Text("Task list updated.");
        }
        if (!s.PcTools) return Text("PC control is off for this chat.", true);
        // 目標程式：撳 / 捲 = 嗰點嘅視窗；打字 / 按鍵 = 而家最前嘅視窗；截圖 = 成個螢幕
        string app; uint pid;
        switch (name)
        {
            case "screenshot": app = Lang.T("螢幕畫面"); pid = 0; break;
            case "click": case "scroll": case "move": (app, pid) = AppAt(P()); break;
            case "type": case "key": (app, pid) = AppOf(GetForegroundWindow()); break;
            default: return Text("Unknown tool: " + name, true);
        }
        if (pid == (uint)Environment.ProcessId)
            return Text("Not allowed: this is the Rabi Toolkit window itself. Click the target app first.", true);

        string what = name switch
        {
            "screenshot" => Lang.T("睇你個螢幕"),
            "click" => Lang.F("撳 {0}", app),
            "type" => Lang.F("喺 {0} 打字", app),
            "key" => Lang.F("喺 {0} 按 {1}", app, S("keys")),
            "scroll" => Lang.F("喺 {0} 捲動", app),
            _ => Lang.F("移動滑鼠去 {0}", app),
        };
        string key = name == "screenshot" ? "#screen" : app;
        if (s.AlwaysAsk || !(s.Allowed.Contains("*") || s.Allowed.Contains(key)))
        {
            string choice = await s.Ask(key == "#screen" ? Lang.T("螢幕畫面") : app, what);
            if (choice == "deny") return Text("The user declined this action.", true);
            if (choice == "app") s.Allowed.Add(key);
            if (choice == "all") s.Allowed.Add("*");
        }

        switch (name)
        {
            case "screenshot":
            {
                var r = Screen.PrimaryScreen!.Bounds;
                using var full = new Bitmap(r.Width, r.Height, PixelFormat.Format24bppRgb);
                using (var g = Graphics.FromImage(full)) g.CopyFromScreen(r.Location, Point.Empty, r.Size);
                double scale = Math.Max(1, r.Width / 1280.0);
                int w = (int)(r.Width / scale), h = (int)(r.Height / scale);
                using var small = new Bitmap(w, h);
                using (var g = Graphics.FromImage(small)) { g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBilinear; g.DrawImage(full, 0, 0, w, h); }
                using var ms = new MemoryStream();
                small.Save(ms, ImageFormat.Png);
                s.Scale = scale; s.Screen = r;
                s.Log("📷 " + Lang.T("截咗螢幕"));
                return new JsonObject
                {
                    ["content"] = new JsonArray(
                        new JsonObject { ["type"] = "image", ["data"] = Convert.ToBase64String(ms.ToArray()), ["mimeType"] = "image/png" },
                        new JsonObject { ["type"] = "text", ["text"] = $"Screenshot {w}x{h} px (screen {r.Width}x{r.Height}). Use these pixel coordinates." })
                };
            }
            case "click":
            {
                var p = P();
                string btn = S("button").ToLowerInvariant();
                SetCursorPos(p.X, p.Y);
                await Task.Delay(60);
                int n = a["double"] is JsonValue dv && dv.TryGetValue<bool>(out var dbl) && dbl ? 2 : 1;
                for (int i = 0; i < n; i++)
                {
                    (uint down, uint up) = btn switch { "right" => (0x0008u, 0x0010u), "middle" => (0x0020u, 0x0040u), _ => (0x0002u, 0x0004u) };
                    mouse_event(down, 0, 0, 0, UIntPtr.Zero);
                    mouse_event(up, 0, 0, 0, UIntPtr.Zero);
                    if (n > 1) await Task.Delay(80);
                }
                s.Log("🖱 " + Lang.F("撳咗 {0}（{1}, {2}）", app, I("x"), I("y")));
                break;
            }
            case "move":
            {
                var p = P();
                SetCursorPos(p.X, p.Y);
                break;
            }
            case "scroll":
            {
                var p = P();
                SetCursorPos(p.X, p.Y);
                int amt = Math.Clamp(I("amount", 3), 1, 30);
                int dir = S("direction").Equals("up", StringComparison.OrdinalIgnoreCase) ? 1 : -1;
                mouse_event(0x0800, 0, 0, (uint)(dir * 120 * amt), UIntPtr.Zero);
                s.Log("🖱 " + Lang.F("喺 {0} 捲動", app));
                break;
            }
            case "type":
            {
                TypeText(S("text"));
                s.Log("⌨ " + Lang.F("喺 {0} 打咗 {1} 個字", app, S("text").Length));
                break;
            }
            case "key":
            {
                if (!PressKeys(S("keys"))) return Text("Unknown key: " + S("keys"), true);
                s.Log("⌨ " + Lang.F("喺 {0} 按咗 {1}", app, S("keys")));
                break;
            }
        }
        await Task.Delay(300);   // 等畫面更新
        return Text("Done.");
    }

    /// <summary>通用：睇 / 撳 / 填工具箱嘅工具（權限跟權限設定：手動逐次問、半自動每個工具問一次）。</summary>
    private static async Task<JsonObject> AppAsync(PcSession s, string name, JsonObject a)
    {
        int id = a["id"] is JsonValue iv && iv.TryGetValue<int>(out var i) ? i : 0;
        string value = a["value"] is JsonValue vv && vv.TryGetValue<string>(out var v) ? v : a["value"]?.ToJsonString() ?? "";
        string tool, label = "";
        if (name == "app_view") tool = a["tool"]?.GetValue<string>()?.Trim().ToLowerInvariant() ?? "";
        else
        {
            var got = await AppControl.OnUi(() => AppControl.Get(id) is { } g ? ((string, string)?)(g.Tool, Clip(g.C.Text)) : null);
            if (got == null) return Text("Unknown id " + id + ". Call app_view first (ids change after every app_view).", true);
            (tool, label) = got.Value;
        }
        if (!Extensions.IsInstalled(tool)) return Text("Unknown tool: " + tool + ". Installed (id=name): " + AppControl.ToolList(), true);
        string tname = AppControl.ToolName(tool);
        string what = name switch
        {
            "app_view" => Lang.F("打開「{0}」", tname),
            "app_click" => Lang.F("喺「{0}」撳「{1}」", tname, label.Length > 0 ? label : "#" + id),
            _ => Lang.F("喺「{0}」填「{1}」", tname, Clip(value)),
        };
        string key = "app:" + tool;
        if (s.AlwaysAsk || !(s.Allowed.Contains("*") || s.Allowed.Contains(key)))
        {
            string choice = await s.Ask(tname, what);
            if (choice == "deny") return Text("The user declined this action.", true);
            if (choice == "app") s.Allowed.Add(key);
            if (choice == "all") s.Allowed.Add("*");
        }
        try
        {
            switch (name)
            {
                case "app_view":
                    s.Log("🧰 " + what);
                    return Text(await AppControl.OnUi(() => AppControl.View(tool)));
                case "app_click":
                {
                    string r = await AppControl.OnUi(() => AppControl.Get(id) is { } g ? AppControl.Click(g.C) : "Control is gone; call app_view again.");
                    s.Log("🧰 " + what);
                    s.Created?.Invoke(tool, "", tname);
                    await Task.Delay(700);
                    return Text(r);
                }
                default:
                {
                    string r = await AppControl.OnUi(() => AppControl.Get(id) is { } g ? AppControl.Set(g.C, value) : "Control is gone; call app_view again.");
                    s.Log("🧰 " + what);
                    s.Created?.Invoke(tool, "", tname);
                    return Text(r);
                }
            }
        }
        catch (Exception ex) { return Text("Error: " + ex.Message, true); }
    }

    private static string Clip(string? t) { t = (t ?? "").Replace("\r", " ").Replace("\n", " ").Trim(); return t.Length > 40 ? t[..40] + "…" : t; }

    /// <summary>「我的腳本」：用腳本助手同一套 JSON 格式整一個新腳本。</summary>
    private static JsonObject CreateScript(PcSession s, JsonObject a)
    {
        string name = a["name"]?.GetValue<string>()?.Trim() is { Length: > 0 } n ? n : Lang.T("新腳本");
        if (a["script"] is not JsonObject spec) return Text("Missing \"script\" object.", true);
        var sc = new MultiTool.Scripts.Script { Name = name };
        ScriptJson.Parsed p;
        try { p = ScriptJson.FromJson(spec.ToJsonString(), sc); }
        catch (Exception ex) { return Text("Script JSON error: " + ex.Message + ". Fix it and call create_script again.", true); }
        sc.Loop = p.Loop;
        if (p.Runs is { } pr) sc.Runs = pr;
        sc.Steps.AddRange(p.Steps);
        sc.Ifs.AddRange(p.Ifs);
        if (p.Threads != null) sc.Threads.AddRange(p.Threads);
        sc.Save();
        s.Created?.Invoke(Extensions.Scripts, sc.Folder, sc.Name);
        string warn = p.Warnings.Count > 0 ? " Things the user must fill in: " + string.Join("; ", p.Warnings.Take(10)) : "";
        return Text($"Created script \"{sc.Name}\" in My Scripts ({sc.Steps.Count} steps). It is not running yet; the user starts it from My Scripts. " +
                    "The app shows a button under your reply to open it, so just tell the user it is done and how to start it." + warn);
    }

    /// <summary>Claude Code 嘅權限詢問（--permission-prompt-tool）：喺對話問用家准唔准用某個工具。</summary>
    private static async Task<JsonObject> ApproveAsync(PcSession s, JsonObject a)
    {
        string tool = a["tool_name"]?.GetValue<string>() ?? "?";
        var input = a["input"] as JsonObject ?? new JsonObject();
        string Str(string k) => input[k] is JsonValue v && v.TryGetValue<string>(out var t) ? t : "";
        string detail = Str("command") is { Length: > 0 } c ? c : Str("file_path") is { Length: > 0 } f ? f :
            Str("url") is { Length: > 0 } u ? u : Str("pattern") is { Length: > 0 } pt ? pt : Str("path");
        if (detail.Length > 300) detail = detail[..300] + "…";
        string key = "tool:" + tool;
        bool ok = s.Allowed.Contains("*") || s.Allowed.Contains(key);
        if (!ok)
        {
            string what = Lang.F("用 {0}", tool) + (detail.Length > 0 ? "：" + detail : "");
            string choice = await s.Ask(tool, what);
            ok = choice != "deny";
            if (choice == "app") s.Allowed.Add(key);
            if (choice == "all") s.Allowed.Add("*");
        }
        var reply = ok
            ? new JsonObject { ["behavior"] = "allow", ["updatedInput"] = input.DeepClone() }
            : new JsonObject { ["behavior"] = "deny", ["message"] = "The user declined this in Rabi Toolkit." };
        return Text(reply.ToJsonString());
    }

    // ---------------- 視窗 / 程式名 ----------------
    private static (string App, uint Pid) AppAt(Point p)
    {
        var h = WindowFromPoint(new POINT { X = p.X, Y = p.Y });
        return AppOf(GetAncestor(h, 2));
    }

    private static (string App, uint Pid) AppOf(IntPtr h)
    {
        if (h == IntPtr.Zero) return (Lang.T("桌面"), 0);
        GetWindowThreadProcessId(h, out uint pid);
        string name = Lang.T("未知程式");
        try
        {
            using var p = Process.GetProcessById((int)pid);
            name = p.ProcessName;
            try { if (p.MainModule?.FileVersionInfo.FileDescription is { Length: > 0 } d) name = d; } catch { }
        }
        catch { }
        return (name, pid);
    }

    // ---------------- 輸入 ----------------
    private static void TypeText(string text)
    {
        foreach (char ch in text.Replace("\r\n", "\n"))
        {
            if (ch == '\n') { PressKeys("enter"); continue; }
            var inputs = new INPUT[2];
            inputs[0] = new INPUT { type = 1, U = new InputUnion { ki = new KEYBDINPUT { wScan = ch, dwFlags = 0x0004 } } };
            inputs[1] = new INPUT { type = 1, U = new InputUnion { ki = new KEYBDINPUT { wScan = ch, dwFlags = 0x0004 | 0x0002 } } };
            SendInput(2, inputs, Marshal.SizeOf<INPUT>());
            Thread.Sleep(4);
        }
    }

    private static readonly Dictionary<string, byte> Vk = new(StringComparer.OrdinalIgnoreCase)
    {
        ["ctrl"] = 0x11, ["control"] = 0x11, ["shift"] = 0x10, ["alt"] = 0x12, ["win"] = 0x5B, ["windows"] = 0x5B, ["cmd"] = 0x5B,
        ["enter"] = 0x0D, ["return"] = 0x0D, ["tab"] = 0x09, ["esc"] = 0x1B, ["escape"] = 0x1B, ["space"] = 0x20, ["backspace"] = 0x08,
        ["delete"] = 0x2E, ["del"] = 0x2E, ["insert"] = 0x2D, ["home"] = 0x24, ["end"] = 0x23, ["pageup"] = 0x21, ["pagedown"] = 0x22,
        ["up"] = 0x26, ["down"] = 0x28, ["left"] = 0x25, ["right"] = 0x27,
    };

    private static bool PressKeys(string combo)
    {
        var keys = new List<byte>();
        foreach (var part in combo.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (Vk.TryGetValue(part, out var v)) keys.Add(v);
            else if (part.Length == 1 && char.IsLetterOrDigit(part[0])) keys.Add((byte)char.ToUpperInvariant(part[0]));
            else if (part.Length is 2 or 3 && (part[0] is 'f' or 'F') && int.TryParse(part[1..], out int f) && f is >= 1 and <= 12) keys.Add((byte)(0x6F + f));
            else return false;
        }
        if (keys.Count == 0) return false;
        foreach (var k in keys) keybd_event(k, 0, 0, UIntPtr.Zero);
        foreach (var k in Enumerable.Reverse(keys)) keybd_event(k, 0, 2, UIntPtr.Zero);
        return true;
    }

    // ---------------- Win32 ----------------
    [StructLayout(LayoutKind.Sequential)] private struct POINT { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] private struct KEYBDINPUT { public ushort wVk, wScan; public uint dwFlags, time; public IntPtr dwExtraInfo; }
    [StructLayout(LayoutKind.Sequential)] private struct MOUSEINPUT { public int dx, dy; public uint mouseData, dwFlags, time; public IntPtr dwExtraInfo; }
    [StructLayout(LayoutKind.Explicit)] private struct InputUnion { [FieldOffset(0)] public MOUSEINPUT mi; [FieldOffset(0)] public KEYBDINPUT ki; }
    [StructLayout(LayoutKind.Sequential)] private struct INPUT { public uint type; public InputUnion U; }

    [DllImport("user32.dll")] private static extern IntPtr WindowFromPoint(POINT p);
    [DllImport("user32.dll")] private static extern IntPtr GetAncestor(IntPtr h, uint flags);
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32.dll")] private static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")] private static extern void mouse_event(uint flags, int dx, int dy, uint data, UIntPtr extra);
    [DllImport("user32.dll")] private static extern void keybd_event(byte vk, byte scan, uint flags, UIntPtr extra);
    [DllImport("user32.dll")] private static extern uint SendInput(uint n, INPUT[] inputs, int size);
}

/// <summary>權限設定（右下角）：手動 / 半自動 / 全部授權。全部對話共用。</summary>
internal enum PermMode { Manual, Auto, Full }

internal static class AiPerm
{
    private static string FilePath => Path.Combine(AiProvider.WorkDir, "permission.txt");
    private static PermMode? _mode;

    public static PermMode Mode
    {
        get
        {
            if (_mode != null) return _mode.Value;
            try { _mode = File.Exists(FilePath) && Enum.TryParse<PermMode>(File.ReadAllText(FilePath).Trim(), out var m) ? m : PermMode.Full; }
            catch { _mode = PermMode.Full; }
            return _mode.Value;
        }
        set
        {
            _mode = value;
            try { Directory.CreateDirectory(AiProvider.WorkDir); File.WriteAllText(FilePath, value.ToString()); } catch { }
        }
    }

    public static string Label(PermMode m) => m switch
    {
        PermMode.Manual => Lang.T("手動"), PermMode.Auto => Lang.T("半自動"), _ => Lang.T("全部授權"),
    };

    public static string Describe(PermMode m) => m switch
    {
        PermMode.Manual => Lang.T("改檔案、行指令、上網同控制電腦，每次都喺對話度問你"),
        PermMode.Auto => Lang.T("改檔案自動；行指令、上網同操控新程式先問你"),
        _ => Lang.T("全部唔使問（私人位置照擋）"),
    };
}
