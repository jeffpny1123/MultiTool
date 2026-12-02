using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Forms;
using MultiTool.UI;

namespace MultiTool;

/// <summary>
/// 工具庫「移除」時可以清埋嗰個工具自己存低嘅資料（放入資源回收筒，有需要可以還原）。
///  • 每個工具只列佢自己嘅檔案；同其他工具共用嘅（例如設計工具同網頁工具、文書工具同繪圖）要冇其他用緊佢嘅工具先刪。
///  • 唔會刪：多個工具共用嘅（文字辨識引擎、通知設定、WebView2）、用家自己揀嘅資料夾（錄影檔、自訂嘅伺服器位置）。
///  • 刪唔到（例如個頁仲開住、檔案用緊）：記低，下次開程式先刪。
/// </summary>
internal static class ToolData
{
    /// <summary>一項資料：相對 data 嘅路徑；shared = 其他用緊佢嘅工具（有任何一個仲安裝緊就唔刪）。</summary>
    private sealed record Item(string Rel, string[]? Shared = null);

    private static Item I(string rel, params string[] shared) => new(rel, shared.Length > 0 ? shared : null);

    private static readonly Dictionary<string, Item[]> Map = new()
    {
        [Extensions.Scripts] = new[] { I("scripts"), I("scripts_ack.txt"), I("debug") },
        [Extensions.Recorder] = new[] { I("recorder.txt"), I("recorder_hotkey.txt") },
        [Extensions.Replay] = new[] { I("replay.txt") },
        [Extensions.Remap] = new[] { I("remap.txt") },
        [Extensions.Clipboard] = new[] { I("clipboard.txt"), I("clipboard_settings.txt") },
        [Extensions.Ocr] = new[] { I("ocr.txt") },
        [Extensions.GameServer] = new[] { I("servers"), I("servers_root.txt"), I(Path.Combine("tools", "steamcmd")) },
        [Extensions.Remote] = new[] { I("remote.txt"), I("remote_peers.txt"), I(Path.Combine("tools", "rustdesk")) },
        [Extensions.Perf] = new[] { I("perfmon.txt"), I("gamemode.txt"), I("ping.txt") },
        [Extensions.Disk] = new[] { I(Path.Combine("tools", "disk")) },
        [Extensions.Editor] = new[] { I("editor") },
        [Extensions.Mail] = new[] { I("mail") },
        [Extensions.Plugins] = new[] { I("plugins"), I("plugin-data"), I("plugins_pinned.txt"), I("plugins_mods.txt"), I(Path.Combine("webview", "plugins")), I(Path.Combine("webview", "editor")) },
        [Extensions.Repair] = new[] { I(Path.Combine("tools", "qpdf")), I(Path.Combine("tools", "untrunc")) },
        [Extensions.Nas] = new[] { I("nas") },
        [Extensions.Cloud] = new[] { I("cloud") },
        [Extensions.Flash] = new[] { I("flash-games"), I(Path.Combine("webview", "flash")) },
        [Extensions.Office] = new[] { I("office"), I("pdf"), I(Path.Combine("webview", "office"), Extensions.Cad), I(Path.Combine("lib", "office"), Extensions.Cad), I(Path.Combine("lib", "pdfedit")) },
        [Extensions.Cad] = new[] { I(Path.Combine("webview", "office"), Extensions.Office), I(Path.Combine("lib", "office"), Extensions.Office) },
        [Extensions.Design] = new[] { I("design", Extensions.Web), I(Path.Combine("webview", "design"), Extensions.Web), I(Path.Combine("lib", "design"), Extensions.Web) },
        [Extensions.Web] = new[] { I("design", Extensions.Design), I(Path.Combine("webview", "design"), Extensions.Design), I(Path.Combine("lib", "design"), Extensions.Design) },
        [Extensions.Translate] = new[] { I("screentranslate.txt") },
        [Extensions.Ledger] = new[] { I("ledger.json"), I("ledger-view.txt") },
        [Extensions.Unit] = new[] { I("rates.json"), I("units.txt") },
    };

    /// <summary>移除 id 時會刪嘅資料（只列存在嘅；共用而其他工具仲安裝緊嘅唔計）。</summary>
    public static List<string> PathsFor(string id)
    {
        var list = new List<string>();
        if (!Map.TryGetValue(id, out var items)) return list;
        foreach (var it in items)
        {
            if (it.Shared != null && it.Shared.Any(s => s != id && Extensions.IsInstalled(s))) continue;
            string p = Path.Combine(AppPaths.Data, it.Rel);
            if (File.Exists(p) || Directory.Exists(p)) list.Add(p);
        }
        return list;
    }

    public static long SizeOf(IEnumerable<string> paths)
    {
        long n = 0;
        foreach (var p in paths)
        {
            try
            {
                if (File.Exists(p)) n += new FileInfo(p).Length;
                else if (Directory.Exists(p)) n += new DirectoryInfo(p).EnumerateFiles("*", SearchOption.AllDirectories).Sum(f => { try { return f.Length; } catch { return 0L; } });
            }
            catch { }
        }
        return n;
    }

    public static string Human(long b) => b < 1024 ? b + " B" : b < 1 << 20 ? (b / 1024.0).ToString("0.#") + " KB" : b < 1L << 30 ? (b / 1048576.0).ToString("0.#") + " MB" : (b / 1073741824.0).ToString("0.##") + " GB";

    /// <summary>
    /// 放入資源回收筒。頁面啱啱閂，瀏覽器要少少時間先放開檔案：刪唔到就等一陣再試（最多大約 6 秒），
    /// 都係唔得就記低，下次開程式再刪。回傳刪唔到幾多項。
    /// </summary>
    public static async Task<int> DeleteAsync(IEnumerable<string> paths)
    {
        var left = paths.Where(InData).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        for (int round = 0; round < 12 && left.Count > 0; round++)
        {
            if (round > 0) await Task.Delay(500);
            left = left.Where(p => (File.Exists(p) || Directory.Exists(p)) && !Recycle(p)).ToList();
        }
        if (left.Count > 0)
        {
            try
            {
                var all = (File.Exists(PendingFile) ? File.ReadAllLines(PendingFile) : Array.Empty<string>()).Concat(left)
                    .Where(l => l.Trim().Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                File.WriteAllLines(PendingFile, all);
            }
            catch (Exception ex) { AppPaths.LogError("記低遲啲刪", ex); }
        }
        return left.Count;
    }

    /// <summary>工具自己開嘅獨立視窗（例如設計工具、文書工具視窗）：刪資料前要閂咗。</summary>
    private static readonly Dictionary<string, string[]> Windows = new()
    {
        [Extensions.Design] = new[] { "DesignWindow" },
        [Extensions.Web] = new[] { "DesignWindow" },
        [Extensions.Office] = new[] { "OfficeWindow" },
        [Extensions.Cad] = new[] { "OfficeWindow" },
    };
    public static void CloseWindows(string id)
    {
        if (!Windows.TryGetValue(id, out var names)) return;
        foreach (var f in Application.OpenForms.Cast<Form>().Where(f => names.Contains(f.GetType().Name)).ToList())
            try { f.Close(); } catch { }
    }

    private static string PendingFile => Path.Combine(AppPaths.Data, "pending_delete.txt");

    /// <summary>重新安裝工具：取消佢之前未刪完嘅資料（唔好開程式時先刪走佢新嘅資料）。</summary>
    public static void CancelPending(string id)
    {
        try
        {
            if (!File.Exists(PendingFile) || !Map.TryGetValue(id, out var items)) return;
            var mine = new HashSet<string>(items.Select(i => Path.GetFullPath(Path.Combine(AppPaths.Data, i.Rel))), StringComparer.OrdinalIgnoreCase);
            var left = File.ReadAllLines(PendingFile).Where(l => l.Trim().Length > 0 && !mine.Contains(Path.GetFullPath(l.Trim()))).ToList();
            if (left.Count == 0) File.Delete(PendingFile); else File.WriteAllLines(PendingFile, left);
        }
        catch (Exception ex) { AppPaths.LogError("取消遲啲刪", ex); }
    }

    /// <summary>開程式時（未開任何頁之前）：刪返上次刪唔到嘅。</summary>
    public static void ProcessPending()
    {
        try
        {
            if (!File.Exists(PendingFile)) return;
            var left = File.ReadAllLines(PendingFile).Where(l => l.Trim().Length > 0).Distinct()
                .Where(p => (File.Exists(p) || Directory.Exists(p)) && InData(p) && !Recycle(p)).ToList();
            if (left.Count == 0) File.Delete(PendingFile); else File.WriteAllLines(PendingFile, left);
        }
        catch (Exception ex) { AppPaths.LogError("遲啲刪", ex); }
    }

    /// <summary>安全：只准刪 data 資料夾入面嘅嘢。</summary>
    private static bool InData(string p)
    {
        try
        {
            string root = Path.GetFullPath(AppPaths.Data).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            string full = Path.GetFullPath(p);
            return full.StartsWith(root, StringComparison.OrdinalIgnoreCase) && full.Length > root.Length;
        }
        catch { return false; }
    }

    // ---------- 資源回收筒（SHFileOperation）----------
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct SHFILEOPSTRUCT
    {
        public IntPtr hwnd; public uint wFunc; public string pFrom; public string? pTo; public ushort fFlags;
        [MarshalAs(UnmanagedType.Bool)] public bool fAnyOperationsAborted; public IntPtr hNameMappings; public string? lpszProgressTitle;
    }
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] private static extern int SHFileOperation(ref SHFILEOPSTRUCT op);
    private const uint FO_DELETE = 3;
    private const ushort FOF_SILENT = 0x4, FOF_NOCONFIRMATION = 0x10, FOF_ALLOWUNDO = 0x40, FOF_NOERRORUI = 0x400;

    private static bool Recycle(string p)
    {
        try
        {
            var op = new SHFILEOPSTRUCT { wFunc = FO_DELETE, pFrom = Path.GetFullPath(p) + "\0\0", fFlags = FOF_ALLOWUNDO | FOF_NOCONFIRMATION | FOF_SILENT | FOF_NOERRORUI };
            int r = SHFileOperation(ref op);
            return r == 0 && !op.fAnyOperationsAborted && !File.Exists(p) && !Directory.Exists(p);
        }
        catch { return false; }
    }
}

/// <summary>移除工具嘅確認視窗：可以揀同時刪埋資料（預設唔刪）。</summary>
internal sealed class RemoveToolDialog : Form
{
    public bool DeleteData => _chk != null && _chk.Checked;
    private readonly CheckBox? _chk;

    /// <summary>回傳 (確定移除, 刪埋資料)。</summary>
    public static (bool Ok, bool Delete) Ask(IWin32Window? owner, string name, List<string> paths)
    {
        using var d = new RemoveToolDialog(name, paths);
        return d.ShowDialog(owner) == DialogResult.OK ? (true, d.DeleteData) : (false, false);
    }

    private RemoveToolDialog(string name, List<string> paths)
    {
        Text = Program.AppName;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        StartPosition = FormStartPosition.CenterParent;
        MaximizeBox = MinimizeBox = false;
        ShowInTaskbar = false;
        BackColor = Ui.Card; ForeColor = Ui.Text;
        AutoScaleMode = AutoScaleMode.None;
        Font = Ui.F(9.75f);
        int W = Ui.S(480), pad = Ui.S(18), y = Ui.S(16);
        var title = new Label { Text = Lang.F("移除「{0}」？", name), Font = Ui.F(12f, FontStyle.Bold), AutoSize = false, Bounds = new Rectangle(pad, y, W - pad * 2, Ui.S(28)) };
        Controls.Add(title); y += Ui.S(34);
        var info = new Label { Text = Lang.T("左邊會唔再顯示呢個工具。之後可以喺工具庫再安裝。"), ForeColor = Ui.TextDim, AutoSize = false, Bounds = new Rectangle(pad, y, W - pad * 2, Ui.S(40)) };
        Controls.Add(info); y += Ui.S(46);
        if (paths.Count > 0)
        {
            long size = ToolData.SizeOf(paths);
            _chk = new CheckBox { Text = Lang.F("同時刪除呢個工具嘅資料（{0}）", ToolData.Human(size)), ForeColor = Ui.Text, AutoSize = false, Bounds = new Rectangle(pad, y, W - pad * 2, Ui.S(26)), Checked = false };
            Controls.Add(_chk); y += Ui.S(30);
            string root = Path.GetFullPath(AppPaths.Data).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            var list = new TextBox
            {
                Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, BorderStyle = BorderStyle.FixedSingle, BackColor = Ui.Input, ForeColor = Ui.TextDim, Font = Ui.F(9f),
                Text = string.Join("\r\n", paths.Select(p => "data\\" + (p.StartsWith(root, StringComparison.OrdinalIgnoreCase) ? p[root.Length..] : p))),
                Bounds = new Rectangle(pad + Ui.S(22), y, W - pad * 2 - Ui.S(22), Ui.S(Math.Min(6, paths.Count) * 18 + 10)),
            };
            Controls.Add(list); y += list.Height + Ui.S(8);
            var warn = new Label { Text = Lang.T("資料會放入資源回收筒（有需要可以喺嗰度還原）。用緊嘅檔案會喺下次開程式先刪。"), ForeColor = Ui.Hex(0xE0A030), Font = Ui.F(9f), AutoSize = false, Bounds = new Rectangle(pad + Ui.S(22), y, W - pad * 2 - Ui.S(22), Ui.S(36)) };
            Controls.Add(warn); y += Ui.S(40);
            list.Enabled = warn.Enabled = false;
            _chk.CheckedChanged += (_, _) => { list.Enabled = warn.Enabled = _chk.Checked; };
        }
        else
        {
            var none = new Label { Text = Lang.T("呢個工具冇存低資料。"), ForeColor = Ui.TextDim, Font = Ui.F(9f), AutoSize = false, Bounds = new Rectangle(pad, y, W - pad * 2, Ui.S(22)) };
            Controls.Add(none); y += Ui.S(28);
        }
        y += Ui.S(6);
        var ok = new FancyButton { Text = Lang.T("移除"), Kind = BtnKind.Danger, Font = Ui.F(9.5f), Bounds = new Rectangle(W - pad - Ui.S(96), y, Ui.S(96), Ui.S(32)), DialogResult = DialogResult.OK };
        var cancel = new FancyButton { Text = Lang.T("取消"), Kind = BtnKind.Ghost, Font = Ui.F(9.5f), Bounds = new Rectangle(W - pad - Ui.S(96) * 2 - Ui.S(8), y, Ui.S(96), Ui.S(32)), DialogResult = DialogResult.Cancel };
        Controls.AddRange(new Control[] { ok, cancel });
        AcceptButton = ok; CancelButton = cancel;
        ClientSize = new Size(W, y + Ui.S(32) + pad);
        HandleCreated += (_, _) => DarkTheme.DarkTitleBar(this);
    }
}
