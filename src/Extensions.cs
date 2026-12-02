using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using MultiTool.UI;

namespace MultiTool;

/// <summary>
/// 擴充工具：功能本身已經喺 exe 入面，用家「安裝」先喺側欄顯示；要額外檔案（例如 ffmpeg）嘅就安裝時先下載。
/// 已安裝清單存喺 data\extensions.txt。
/// </summary>
internal static class Extensions
{
    public const string Scripts = "scripts";
    public const string Recorder = "recorder";
    public const string Replay = "replay";
    public const string Remap = "remap";
    public const string Window = "window";
    public const string Clipboard = "clipboard";
    public const string Ocr = "ocr";
    public const string Convert = "convert";
    public const string GameServer = "gameserver";
    public const string Remote = "remote";
    public const string Perf = "perf";
    public const string Disk = "disk";
    public const string Doc = "doc";
    public const string Editor = "editor";
    public const string Mail = "mail";
    public const string Plugins = "plugins";
    public const string Repair = "repair";
    public const string Nas = "nas";
    public const string Cloud = "cloud";
    public const string Flash = "flashgames";
    public const string Pdf = "pdf";   // 舊：PDF 修改器（已併入文書工具）
    public const string Office = "office";
    public const string Design = "design";
    public const string Web = "webtool";
    public const string Image = "image";
    public const string Qr = "qr";
    public const string Translate = "translate";
    public const string Ledger = "ledger";
    public const string Unit = "unit";
    public const string Cad = "cad";

    /// <summary>工具庫分類（一個工具可以屬幾類）。</summary>
    public static readonly string[] Categories = { "game", "doc", "media", "system", "net" };

    public static string CategoryName(string c) => c switch
    {
        "game" => Lang.T("遊戲"),
        "media" => Lang.T("媒體"),
        "doc" => Lang.T("文書"),
        "system" => Lang.T("系統"),
        "net" => Lang.T("網絡"),
        _ => c
    };

    /// <summary>每個工具只屬一類，分類先清楚。</summary>
    public static string[] CategoriesOf(string id) => id switch
    {
        // 遊戲
        Scripts or Remap or GameServer or Flash or Replay => new[] { "game" },
        // 文書
        Office or Cad or Mail or Ocr or Translate or Qr or Ledger or Unit or Clipboard => new[] { "doc" },
        // 媒體
        Recorder or Editor or Convert or Image or Design => new[] { "media" },
        Web => new[] { "doc" },
        // 系統
        Perf or Disk or Window or Repair or Plugins => new[] { "system" },
        // 網絡
        Cloud or Nas or Remote => new[] { "net" },
        _ => Array.Empty<string>()
    };

    /// <summary>用 ffmpeg 嘅工具：最後一個移除先刪 ffmpeg。</summary>
    private static readonly string[] FfmpegUsers = { Recorder, Replay, Convert, Editor, Repair };

    private static void RemoveFfmpeg(string id)
    {
        if (FfmpegUsers.Any(x => x != id && IsInstalled(x))) return;
        Video.Ffmpeg.Delete();
    }

    private static Info FfmpegTool(string id, string name, string desc, string? since = null) =>
        new(id, name, desc, false, (p, ct) => Video.Ffmpeg.InstallAsync(p, ct), () => Video.Ffmpeg.Ready, () => RemoveFfmpeg(id), "~100 MB", since);

    internal sealed record Info(
        string Id, string Name, string Desc, bool DefaultOn,
        Func<Action<string, double>, CancellationToken, Task>? Install = null, // 安裝時要做嘅嘢（例如下載）
        Func<bool>? Ready = null,                                              // 額外檔案齊唔齊
        Action? Remove = null,                                                 // 移除時清理
        string? Size = null,
        string? Since = null);                                                 // 邊個版本推出（新工具：工具庫右上角顯示 NEW）

    /// <summary>
    /// 新推出嘅工具：淨係最新嗰批（Since 最大嘅版本）先顯示 NEW，再新一批出咗舊嘅就冇。
    /// 以後加新工具記得喺 All 入面填 Since: "vX.Y"。
    /// </summary>
    public static bool IsNew(Info e) => ShowNew && !string.IsNullOrEmpty(e.Since) && Num(e.Since) == LatestSince;

    /// <summary>NEW 標籤暫時唔顯示（一次過加咗太多新工具，成版都係 NEW）；想用返就改做 true。</summary>
    private const bool ShowNew = false;

    /// <summary>熱門工具：工具庫右上角顯示 HOT，排最前（照呢個次序）。</summary>
    private static readonly string[] Hot = { Office, Scripts, GameServer, Mail, Recorder };
    public static bool IsHot(Info e) => Array.IndexOf(Hot, e.Id) >= 0;

    private static int Num(string v)
    {
        var p = v.Trim().TrimStart('v', 'V').Split('.');
        int major = p.Length > 0 && int.TryParse(p[0], out var a) ? a : 0;
        int minor = p.Length > 1 && int.TryParse(p[1], out var b) ? b : 0;
        int patch = p.Length > 2 && int.TryParse(p[2], out var c) ? c : 0;
        // 新格式 v0.2.7 → 1207（一定大過舊嘅 v2.6 = 206、v0.252 = 252）
        if (major == 0 && p.Length >= 3) return 1000 + minor * 100 + patch;
        return major * 100 + minor;
    }

    private static int LatestSince => All.Where(x => !string.IsNullOrEmpty(x.Since)).Select(x => Num(x.Since!)).DefaultIfEmpty(-1).Max();

    public static readonly List<Info> All = new()
    {
        new(Scripts, Lang.T("我的腳本"),
            Lang.T("自己砌自動化腳本（按鍵、滑鼠、搵圖、循環、IF、錄製…），包括腳本庫。"), true),
        FfmpegTool(Recorder, Lang.T("螢幕錄影"),
            Lang.T("錄低螢幕、範圍或者視窗，連電腦聲同咪高峰，輸出 MP4。需要下載 ffmpeg。")),
        FfmpegTool(Editor, Lang.T("影片剪輯"),
            Lang.T("好似 Clipchamp 咁剪片：時間軸剪接、分割、文字標題、背景音樂、轉場、速度同濾鏡，即時預覽連聲，匯出 MP4（可以用顯示卡加速）。需要下載 ffmpeg。"), "v2.3"),
        FfmpegTool(Replay, Lang.T("精彩重播"),
            Lang.T("背景一直錄住最近 15 秒至 5 分鐘，撳快捷鍵先存低，錯過精彩位都唔怕。需要下載 ffmpeg。")),
        new(Remap, Lang.T("遊戲改鍵"),
            Lang.T("將一粒鍵變成另一粒鍵，滑鼠側鍵都得，可以只限某個遊戲生效。"), false),
        new(Window, Lang.T("視窗管理"),
            Lang.T("將視窗置頂、設透明度、變無邊框全螢幕或者置中，有快捷鍵。"), false),
        new(Clipboard, Lang.T("剪貼簿紀錄"),
            Lang.T("記低你複製過嘅文字同圖片，快捷鍵叫出細視窗，撳 1-9 就貼上。"), false),
        new(Ocr, Lang.T("文字辨識"),
            Lang.T("框住畫面上嘅文字就抽出嚟複製，用 Windows 內置辨識，唔使上網。"), false),
        new(Convert, Lang.T("格式轉換"),
            Lang.T("影音：影片、聲音、圖片互轉（MP4、GIF、MP3、PNG…），剪頭尾同縮細，第一次用要下載 ffmpeg（~100 MB）。文件：試算表、CSV、TSV、JSON 互轉，修正 CSV 中文亂碼。"), false,
            Remove: () => RemoveFfmpeg(Convert)),
        new(GameServer, Lang.T("遊戲伺服器"),
            Lang.T("一撳架設 Palworld、Valheim、7 Days to Die 等 Steam 遊戲伺服器，有設定、自動備份同開端口。需要下載 SteamCMD。"), false,
            (p, ct) => Tools.SteamCmd.InstallAsync(p, ct), () => Tools.SteamCmd.Ready, Tools.SteamCmd.Delete, "~5 MB"),
        new(Remote, Lang.T("遠端桌面（測試）"),
            Lang.T("MultiTool 內置嘅遠端桌面：用 ID + 密碼控制其他電腦或者俾人連入嚟，全程加密。冇中轉伺服器：被控電腦用流動數據、CGNAT 或者公共網絡就連唔到。"), false,
            Remove: () => Tools.RemoteHost.Stop()),
        new(Perf, Lang.T("效能監控"),
            Lang.T("即時睇 CPU、GPU、RAM、VRAM、磁碟、網速同 GPU 溫度，仲可以喺遊戲畫面角落顯示；有 Ping 監看同一撳閂背景程式嘅遊戲模式。用 Windows 內置資料，唔使第三方程式。"), false,
            Remove: () => Tools.PerfOverlay.Set(false, false)),
        new(Mail, Lang.T("電子郵件"),
            Lang.T("好似 Gmail 咁收信、睇信、搜尋、寫信、回覆、轉寄同附件，支援 Gmail 同 Outlook / Hotmail 多個帳戶，有新郵件通知，仲可以叫 AI 摘要、整理收件匣同草擬回覆。"), false,
            Remove: () => MultiTool.Mail.MailWatch.Stop(), Since: "v2.5"),
        new(Plugins, Lang.T("工作坊"),
            Lang.T("用 HTML + JavaScript 寫你自己嘅工具：連網上 API、彈通知、儲存資料、叫 AI 幫手；亦可以寫插件改 MultiTool 原有嘅介面（例如換背景、改顏色、加掣）。有程式碼編輯器、即時試行，唔識寫 code 可以叫 AI 幫你寫；工具同插件都可以匯出俾其他人用。"), true, // 預設安裝：Steam 工作坊訂閱嘅插件要有佢先用到
            Remove: () =>
            {
                foreach (var id in MultiTool.Plugins.PluginRuntime.Running.Keys.ToList()) MultiTool.Plugins.PluginRuntime.Stop(id);
                MultiTool.Plugins.ModHost.StopAll(); // 插件改咗嘅介面即刻還原
            },
            Since: "v2.5"),
        new(Repair, Lang.T("檔案修復"),
            Lang.T("開唔到嘅影片、聲音、相片、ZIP / 文件 / 試算表 / 簡報、PDF 拖入嚟就自動修復，修好嘅另存一份。部分修復第一次用要下載免費開源工具（ffmpeg、qpdf、untrunc）。"), false,
            Remove: () => { Tools.RepairTools.Delete(); RemoveFfmpeg(Repair); }, Since: "v0.252"),
        new(Nas, Lang.T("NAS 管理"),
            Lang.T("連接自己嘅 Synology NAS：好似 Google Drive 咁瀏覽同管理檔案，拖放上載、下載、建立分享連結，睇 CPU、RAM、硬碟狀態，遙距開機、重新啟動同關機。支援兩步驗證。"), false,
            Since: "v0.2.7"),
        new(Cloud, Lang.T("雲端伺服器"),
            Lang.T("向 Vultr 租一部雲端伺服器（費用按用量由 Vultr 直接收），一鍵開 Minecraft、Palworld、Valheim、Terraria 伺服器同 Discord bot，幾樣可以同時行，24 小時唔使開住自己部電腦。效能唔夠隨時升級。"), false,
            Since: "v0.2.9"),
        new(Flash, Lang.T("Flash 小遊戲"),
            Lang.T("加入 .swf 檔就可以直接玩以前嘅 Flash 小遊戲。用開源 Flash 模擬器 Ruffle（第一次用自動下載，約 10 MB），唔使裝 Flash Player，安全啲。"), false,
            Since: "v0.2.9"),
        new(Office, Lang.T("文書工具"),
            Lang.T("一個工具處理文書檔案，開乜檔就用對應嘅編輯器。文件（.docx）：字型、樣式、表格、圖片、頁首頁尾、列印。PDF：加文字、簽名、圖片、螢光筆、塗白，製作同填寫表單，旋轉、刪除、排頁同合併。試算表同簡報之後加入。檔案只喺你部電腦處理；有連接 AI 就可以問內容或者叫 AI 幫手改。"), true,
            Since: "v0.2.9"),
        new(Web, Lang.T("網頁工具"),
            Lang.T("唔使寫 code 都砌到網頁：將標題、文字、按鈕、圖片、方塊拖入頁面，自動對齊格線；手機版自動由上至下排，可以再調。完成後匯出 React + TypeScript 專案（Vite），可以繼續改或者放上網。檔案只喺你部電腦處理。"), false,
            Since: "v0.3.0"),
        new(Design, Lang.T("設計工具"),
            Lang.T("自己嘅修圖同向量繪圖工具。修圖：圖層、混合模式、選取、筆刷、擦膠、填色、裁切同旋轉，開同存 PNG、JPG、WebP。向量繪圖：鋼筆、形狀、文字、對齊同形狀運算，開同存 SVG，匯出 PDF 同 PNG。兩樣都可以存做專案。檔案只喺你部電腦處理。"), false,
            Since: "v0.2.9"),
        new(Disk, Lang.T("磁碟及軟件管理"),
            Lang.T("睇每個磁碟剩幾多位同硬碟健康，搵出邊個資料夾最食位、邊啲檔案重複咗；管理開機自動行嘅程式，睇晒已安裝嘅軟件同解除安裝。"), false),
        new(Image, Lang.T("圖片處理"),
            Lang.T("一次過處理好多張圖：縮細、壓縮、轉格式、自動調整光暗、銳化、加水印、改名、清除相片入面嘅位置資料。原圖唔會被改。"), false,
            Since: "v0.2.9"),
        new(Qr, Lang.T("二維碼"),
            Lang.T("產生二維碼（文字、網址、Wi-Fi、聯絡人），或者框住畫面、揀圖片讀取二維碼。全部喺你部機做，唔使上網。"), false,
            Since: "v0.2.9"),
        new(Translate, Lang.T("畫面翻譯"),
            Lang.T("喺畫面上面畫一個框，框入面嘅字一變就即時翻譯，遊戲、影片、網頁都得。用 Windows 內置文字辨識加你揀咗嘅 AI（本地 AI 都得）。"), false,
            Remove: () => Tools.ScreenTranslate.Stop(), Since: "v0.2.9"),
        new(Ledger, Lang.T("記帳"),
            Lang.T("記低每日收支，按月睇總數同每類用咗幾多，可以匯出 CSV。資料只存喺你部電腦。"), false,
            Since: "v0.2.9"),
        new(Unit, Lang.T("單位及匯率換算"),
            Lang.T("長度、重量、溫度、面積、容量、速度等單位互換（離線）；匯率用免費公開嘅每日數據，唔使 AI、唔使帳戶。"), false,
            Since: "v0.2.9"),
        new(Cad, Lang.T("繪圖"),
            Lang.T("2D 製圖：直線、聚合線、圓、弧、文字同尺寸標註；圖層、物件捕捉、指令列（L、C、M、TR…）；移動、複製、旋轉、鏡射、偏移、修剪、延伸、圓角。支援開啟同儲存 DXF，可以匯出 SVG / PNG，按比例列印。"), false,
            Since: "v0.2.9"),
    };

    /// <summary>工具庫 / 首頁排序：新工具最前，跟住常用嘅，我的腳本第一，測試版最後。</summary>
    private static readonly string[] Order =
        { Scripts, Office, Cad, Design, Web, Image, Translate, Qr, Ledger, Unit, Cloud, Flash, Nas, Repair, Mail, Plugins, Recorder, Editor, Convert, Clipboard, Perf, Window, Ocr, Replay, Remap, Disk, GameServer, Remote };

    private static readonly bool Sorted = SortAll();

    private static bool SortAll()
    {
        // 熱門（HOT）最前（照 Hot 嘅次序），跟住新工具（NEW），之後照 Order
        var list = All.OrderBy(e => { int h = Array.IndexOf(Hot, e.Id); return h < 0 ? Hot.Length : h; }).ThenByDescending(IsNew).ThenBy(e => Rank(e.Id)).ToList();
        All.Clear();
        All.AddRange(list);
        return true;
        static int Rank(string id) { int i = Array.IndexOf(Order, id); return i < 0 ? Order.Length : i; }
    }

    private static string File_ => Path.Combine(AppPaths.Data, "extensions.txt");
    private static HashSet<string>? _installed;
    public static event Action? Changed;

    private static HashSet<string> Installed
    {
        get
        {
            if (_installed != null) return _installed;
            _installed = new HashSet<string>();
            try
            {
                if (File.Exists(File_))
                {
                    foreach (var l in File.ReadAllLines(File_))
                        if (l.Trim().Length > 0) _installed.Add(l.Trim());
                }
                else foreach (var e in All.Where(e => e.DefaultOn)) _installed.Add(e.Id); // 第一次：用預設
                if (_installed.Remove(Doc)) _installed.Add(Convert); // 舊版「文件轉檔」併咗入格式轉換
                if (_installed.Remove(Pdf)) _installed.Add(Office);  // 「PDF 修改器」併咗入文書工具
            }
            catch { }
            return _installed;
        }
    }

    public static bool IsInstalled(string id) => Installed.Contains(id);

    /// <summary>每個工具嘅圖示同顏色（工具庫同首頁用）。</summary>
    public static (string Glyph, Color Hue) Look(string id) => id switch
    {
        Scripts => ("▶", Ui.Accent),
        Recorder => ("●", Ui.Danger),
        Editor => ("✂", Ui.Hex(0xE07A5F)),
        Replay => ("↺", Ui.Danger),
        Remap => ("⌨", Ui.Accent2),
        Window => ("▣", Ui.Accent),
        Clipboard => ("≡", Ui.Success),
        Ocr => ("T", Ui.Accent2),
        Convert => ("⇄", Ui.Success),
        GameServer => ("◆", Ui.Success),
        Remote => ("⇆", Ui.Accent),
        Perf => ("▤", Ui.Success),
        Disk => ("◔", Ui.Accent2),
        Image => ("🖼", Ui.Hex(0x3BA776)),
        Qr => ("▩", Ui.Hex(0x5B6EE1)),
        Translate => ("文", Ui.Hex(0xE08A2E)),
        Ledger => ("＄", Ui.Hex(0x2FA36B)),
        Unit => ("⇌", Ui.Hex(0x8A63D2)),
        Cad => ("📐", Ui.Hex(0x3A7BD5)),
        Mail => ("✉", Ui.Hex(0xEA4335)),
        Plugins => ("◈", Ui.Accent2),
        Repair => ("✚", Ui.Success),
        Nas => ("🗄", Ui.Hex(0x4A90D9)),
        Cloud => ("☁", Ui.Hex(0x007BFC)),
        Flash => ("🎮", Ui.Hex(0xE8473C)),
        Office => ("📝", Ui.Hex(0x2F6FED)),
        Design => ("🎨", Ui.Hex(0xD9468F)),
        Web => ("🌐", Ui.Hex(0x0EA5E9)),
        Doc => ("▦", Ui.Accent),
        "ai" => ("✦", Ui.Accent2),
        "home" => ("⌂", Ui.Accent),
        "extensions" => ("▦", Ui.Success),
        "settings" => ("⚙", Ui.TextDim),
        "add" => ("+", Ui.Accent),
        _ => ("★", Ui.Accent2)
    };

    public static void Set(string id, bool on)
    {
        if (on && Installed.Add(id))
        {
            SteamHub.Achieve(SteamHub.Ach.FirstTool);   // 新世界：第一次喺工具庫安裝工具
            SteamHub.ToolInstalled(id);
        }
        if (!on) Installed.Remove(id);
        try
        {
            Directory.CreateDirectory(AppPaths.Data);
            File.WriteAllLines(File_, Installed);
        }
        catch { }
        Changed?.Invoke();
    }
}

/// <summary>「擴充工具」頁：一格一格排（好似 App Store），闊啲就多幾欄。</summary>
internal sealed class ExtensionsPage : Panel
{
    private readonly Label _title, _hint, _empty;
    private readonly TextBox _query = new();
    private readonly InputHost _queryHost;
    private readonly Tools.TabStrip _tabs;
    private readonly ChipRow _cats;
    private readonly List<ExtTile> _tiles = new();
    private bool _ready;

    public ExtensionsPage()
    {
        SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint, true);
        BackColor = Ui.Bg;
        Dock = DockStyle.Fill;
        AutoScroll = true;
        _title = Ui.Text_(Lang.T("工具庫"), Ui.Text, Ui.F(14f, FontStyle.Bold), new Padding(0));
        _query.PlaceholderText = Lang.T("搜尋工具…");
        _query.TextChanged += (_, _) => PerformLayout();
        _queryHost = new InputHost(_query, Ui.S(260));
        Controls.Add(_queryHost);
        // 分頁：全部 / 已安裝 / 未安裝
        _tabs = new Tools.TabStrip(Lang.T("全部"), Lang.T("已安裝"), Lang.T("未安裝"));
        _tabs.Selected += _ => PerformLayout();
        Controls.Add(_tabs);
        // 分類：全部 / 遊戲 / 媒體 …
        _cats = new ChipRow(new[] { Lang.T("全部類別") }.Concat(Extensions.Categories.Select(Extensions.CategoryName)).ToArray());
        _cats.Selected += _ => PerformLayout();
        Controls.Add(_cats);
        Extensions.Changed += OnExtChanged;
        Disposed += (_, _) => Extensions.Changed -= OnExtChanged;
        _empty = Ui.Text_(Lang.T("搵唔到相關工具"), Ui.TextDim, Ui.F(9.75f), new Padding(0));
        Controls.Add(_empty);
        _hint = Ui.Text_(Lang.T("揀你想用嘅工具：安裝之後會喺左邊顯示；唔用可以移除（移除時可以揀要唔要刪埋資料）。"), Ui.TextDim, Ui.F(9.5f), new Padding(0));
        Controls.Add(_title);
        Controls.Add(_hint);
        foreach (var e in Extensions.All)
        {
            var t = new ExtTile(e);
            _tiles.Add(t);
            Controls.Add(t);
        }
        _ready = true;
        PerformLayout();
    }

    private bool _relayoutQueued;

    protected override void OnLayout(LayoutEventArgs e)
    {
        if (!_ready) { base.OnLayout(e); return; } // 建構期間（AutoScroll / 加控件都會觸發排位）
        var before = AutoScrollMinSize;
        try { Arrange(); }
        catch (Exception ex) { AppPaths.LogError("擴充工具排位", ex); }
        // 排好位先俾 ScrollableControl 計捲軸；高度變咗再排多次，捲軸先會即刻出
        base.OnLayout(e);
        if (before != AutoScrollMinSize && IsHandleCreated && !_relayoutQueued)
        {
            _relayoutQueued = true;
            BeginInvoke(() => { _relayoutQueued = false; PerformLayout(); Invalidate(true); });
        }
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        if (_ready) PerformLayout();
    }

    private void OnExtChanged()
    {
        if (IsDisposed || !IsHandleCreated) return;
        BeginInvoke(() => { PerformLayout(); Invalidate(true); });
    }

    private void Arrange()
    {
        int pad = Ui.S(24), gap = Ui.S(14);
        // 永遠預留捲軸闊度，唔係捲軸一出一收欄數會跳
        int sb = VerticalScroll.Visible ? 0 : SystemInformation.VerticalScrollBarWidth;
        int w = Math.Max(Ui.S(200), ClientSize.Width - sb - pad * 2);
        int min = Ui.S(240), max = Ui.S(320);
        int cols = Math.Max(1, (w + gap) / (min + gap));
        int tw = Math.Min(max, (w - gap * (cols - 1)) / cols);
        int th = Ui.S(196);
        var o = AutoScrollPosition;
        int y = Ui.S(20);
        _title.Location = new Point(pad + o.X, y + o.Y);
        y += _title.PreferredHeight + Ui.S(6);
        _hint.MaximumSize = new Size(w, 0);
        _hint.Location = new Point(pad + o.X, y + o.Y);
        y += _hint.PreferredHeight + Ui.S(14);
        _queryHost.Location = new Point(pad + o.X, y + o.Y);
        _queryHost.Width = Math.Min(Ui.S(360), w);
        y += _queryHost.Height + Ui.S(12);
        _cats.SetBounds(pad + o.X, y + o.Y, w, _cats.Height);
        y += _cats.Height + Ui.S(8);
        _tabs.SetBounds(pad + o.X, y + o.Y, w, _tabs.Height);
        y += _tabs.Height + Ui.S(16);
        // 搜尋：名或者簡介有齊所有關鍵字先顯示
        var words = _query.Text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        string? cat = _cats.Index == 0 ? null : Extensions.Categories[_cats.Index - 1];
        var shown = _tiles.Where(t => words.All(t.Matches) && (_tabs.Index == 0 || (_tabs.Index == 1) == t.IsOn) &&
                                      (cat == null || Extensions.CategoriesOf(t.Id).Contains(cat))).ToList();
        foreach (var t in _tiles) t.Visible = shown.Contains(t);
        _empty.Visible = shown.Count == 0;
        _empty.Location = new Point(pad + o.X, y + o.Y);
        for (int i = 0; i < shown.Count; i++)
            shown[i].SetBounds(pad + (i % cols) * (tw + gap) + o.X, y + (i / cols) * (th + gap) + o.Y, tw, th);
        int rows = Math.Max(1, (shown.Count + cols - 1) / cols);
        int bottom = y + rows * (th + gap) + Ui.S(30);
        var want = new Size(0, bottom);
        if (AutoScrollMinSize != want) AutoScrollMinSize = want;
    }

    /// <summary>一格工具：圖示、名、簡介、大細，底部一個掣。</summary>
    private sealed class ExtTile : Control
    {
        private readonly Extensions.Info _e;
        private readonly FancyButton _btn;
        private string _status = "";
        private bool _hover;
        private CancellationTokenSource? _cts;

        public ExtTile(Extensions.Info e)
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint |
                     ControlStyles.ResizeRedraw, true);
            _e = e;
            BackColor = Ui.Card;
            _btn = new FancyButton { Font = Ui.F(9.75f, FontStyle.Bold), Size = new Size(Ui.S(96), Ui.S(32)) };
            _btn.Click += async (_, _) => await ClickAsync();
            _btn.MouseEnter += (_, _) => { _hover = true; Invalidate(); };
            _btn.MouseLeave += (_, _) =>
            {
                if (!ClientRectangle.Contains(PointToClient(MousePosition))) { _hover = false; Invalidate(); }
            };
            Controls.Add(_btn);
            Refresh_();
        }

        private (string Glyph, Color Hue) Look => Extensions.Look(_e.Id);

        private bool Installed => Extensions.IsInstalled(_e.Id) && (_e.Ready?.Invoke() ?? true);

        public bool IsOn => Installed;
        public string Id => _e.Id;

        public bool Matches(string word) =>
            _e.Name.Contains(word, StringComparison.OrdinalIgnoreCase) || _e.Desc.Contains(word, StringComparison.OrdinalIgnoreCase) ||
            _e.Id.Contains(word, StringComparison.OrdinalIgnoreCase) ||
            Extensions.CategoriesOf(_e.Id).Any(c => Extensions.CategoryName(c).Contains(word, StringComparison.OrdinalIgnoreCase));

        protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); _hover = true; Invalidate(); }
        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            if (!ClientRectangle.Contains(PointToClient(MousePosition))) { _hover = false; Invalidate(); }
        }

        protected override void OnLayout(LayoutEventArgs e)
        {
            base.OnLayout(e);
            if (_btn == null) return;
            int p = Ui.S(16);
            _btn.Location = new Point(p, Height - p - _btn.Height);
        }

        private void Refresh_()
        {
            bool on = Installed;
            _btn.Text = _cts != null ? Lang.T("取消") : on ? Lang.T("移除") : Lang.T("安裝");
            _btn.Kind = _cts != null || on ? BtnKind.Default : BtnKind.Success;
            if (_cts == null) _status = on ? Lang.T("✓ 已安裝") : _e.Size ?? "";
            _btn.Invalidate();
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            Ui.Clear(g, this, Parent?.BackColor ?? Ui.Bg);
            Ui.Smooth(g);
            var r = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
            bool on = Installed;
            using (var path = Ui.Round(r, Ui.S(12f)))
            {
                using var b = new SolidBrush(Ui.Card);
                g.FillPath(b, path);
                using var pen = new Pen(_hover ? Ui.BorderHi : Ui.Border, 1f);
                g.DrawPath(pen, path);
            }
            int p = Ui.S(16);
            // 圖示
            var (glyph, hue) = Look;
            var ir = new RectangleF(p, p, Ui.S(44f), Ui.S(44f));
            using (var ip = Ui.Round(ir, Ui.S(10f)))
            {
                using var ib = new SolidBrush(Ui.Mix(Ui.Card, hue, 0.22f));
                g.FillPath(ib, ip);
            }
            TextRenderer.DrawText(g, glyph, Ui.F(15f, FontStyle.Bold), Rectangle.Round(ir), Ui.OnTint(hue),
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
            // 名 + 狀態
            int tx = (int)ir.Right + Ui.S(12);
            var tf = Ui.F(11.5f, FontStyle.Bold);
            int nameRight = Width - p;
            bool hot = Extensions.IsHot(_e);
            if (hot || Extensions.IsNew(_e))
            {
                // 右上角標籤：HOT（橙色）或者 NEW（紅色）
                string tag = hot ? "HOT" : "NEW";
                var nf = Ui.F(7.75f, FontStyle.Bold);
                var ns = TextRenderer.MeasureText(tag, nf);
                var nr = new RectangleF(Width - p - ns.Width - Ui.S(12), p - Ui.S(4), ns.Width + Ui.S(12), ns.Height + Ui.S(4));
                using (var np = Ui.Round(nr, nr.Height / 2f))
                using (var nb = new SolidBrush(hot ? Ui.Hex(0xF2762E) : Ui.Danger))
                    g.FillPath(nb, np);
                TextRenderer.DrawText(g, tag, nf, Rectangle.Round(nr), Color.White,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
                nameRight = (int)nr.Left - Ui.S(6);
            }
            tf = Ui.Fit(_e.Name, new Size(Math.Max(10, nameRight - tx), tf.Height + 2), 11.5f, 9f, FontStyle.Bold, wrap: false);
            TextRenderer.DrawText(g, _e.Name, tf, new Rectangle(tx, p + Ui.S(2), Math.Max(10, nameRight - tx), tf.Height + 2), Ui.Text,
                TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine);
            var sf = Ui.F(8.75f);
            string sub = on ? Lang.T("✓ 已安裝") : Lang.T("未安裝");
            TextRenderer.DrawText(g, sub, sf, new Point(tx, p + Ui.S(4) + tf.Height), on ? Ui.Success : Ui.TextFaint,
                TextFormatFlags.NoPadding);
            // 簡介
            int dy = (int)ir.Bottom + Ui.S(12);
            var dr = new Rectangle(p, dy, Width - p * 2, Math.Max(0, _btn.Top - Ui.S(10) - dy));
            TextRenderer.DrawText(g, _e.Desc, Ui.Fit(_e.Desc, dr.Size, 9f, 7.5f), dr, Ui.TextDim,
                TextFormatFlags.NoPadding | TextFormatFlags.WordBreak | TextFormatFlags.EndEllipsis | TextFormatFlags.TextBoxControl);
            // 掣隔籬：下載大細 / 進度
            if (_status.Length > 0 && !(on && _cts == null))
            {
                int sx = _btn.Right + Ui.S(10);
                TextRenderer.DrawText(g, _status, sf, new Rectangle(sx, _btn.Top, Width - sx - p, _btn.Height), Ui.TextDim,
                    TextFormatFlags.NoPadding | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine);
            }
        }

        private void SetStatus(string s) { _status = s; Invalidate(); }

        private async Task ClickAsync()
        {
            if (_cts != null) { _cts.Cancel(); return; }
            if (Installed)
            {
                // 問埋要唔要刪資料（預設唔刪；刪就放入資源回收筒）
                var data = ToolData.PathsFor(_e.Id);
                var (ok, wipe) = RemoveToolDialog.Ask(FindForm(), _e.Name, data);
                if (!ok) return;
                if (_e.Id == Extensions.Scripts) Scripts.ScriptRunner.StopEverything(Lang.T("已移除我的腳本"));
                try { _e.Remove?.Invoke(); } catch { }
                Extensions.Set(_e.Id, false);
                Refresh_();
                if (wipe)
                {
                    SetStatus(Lang.T("刪緊資料…"));
                    try { MainForm.Instance?.UnloadPages(_e.Id); } catch (Exception ex) { AppPaths.LogError("閂頁", ex); }
                    ToolData.CloseWindows(_e.Id);
                    int left = await ToolData.DeleteAsync(data);
                    SetStatus(left == 0 ? Lang.T("已刪除資料（喺資源回收筒）") : Lang.F("已刪除資料；{0} 項用緊，下次開程式先刪", left));
                }
                return;
            }
            if (_e.Install != null && !(_e.Ready?.Invoke() ?? false))
            {
                _cts = new CancellationTokenSource();
                SetStatus(Lang.T("準備緊…"));
                Refresh_();
                try
                {
                    await _e.Install((text, frac) => BeginInvoke(() =>
                        SetStatus(text + (frac >= 0 && frac < 1 ? $" {frac:P0}" : ""))), _cts.Token);
                }
                catch (OperationCanceledException) { _cts = null; Refresh_(); SetStatus(Lang.T("已取消")); return; }
                catch (Exception ex)
                {
                    AppPaths.LogError("安裝 " + _e.Id, ex);
                    _cts = null;
                    Refresh_();
                    SetStatus(Lang.T("安裝失敗：") + ex.Message);
                    return;
                }
                _cts = null;
            }
            ToolData.CancelPending(_e.Id);   // 之前移除時刪唔到、等緊下次開程式先刪嘅：而家裝返，唔好刪
            Extensions.Set(_e.Id, true);
            Refresh_();
        }
    }
}

/// <summary>一排圓角分類掣（揀一個）。</summary>
internal sealed class ChipRow : Control
{
    private readonly string[] _items;
    private int _sel, _hover = -1;
    public event Action<int>? Selected;

    public ChipRow(params string[] items)
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        _items = items;
        Height = Ui.S(34);
        Cursor = Cursors.Hand;
    }

    public int Index { get => _sel; set { _sel = value; Invalidate(); Selected?.Invoke(value); } }

    private Rectangle ChipRect(int i)
    {
        int x = 0;
        for (int k = 0; k < _items.Length; k++)
        {
            int w = TextRenderer.MeasureText(_items[k], Ui.F(9.75f, FontStyle.Bold)).Width + Ui.S(26);
            if (k == i) return new Rectangle(x, Ui.S(2), w, Height - Ui.S(4));
            x += w + Ui.S(8);
        }
        return Rectangle.Empty;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        int h = Enumerable.Range(0, _items.Length).FirstOrDefault(i => ChipRect(i).Contains(e.Location), -1);
        if (h != _hover) { _hover = h; Invalidate(); }
    }

    protected override void OnMouseLeave(EventArgs e) { _hover = -1; Invalidate(); }

    protected override void OnMouseClick(MouseEventArgs e)
    {
        for (int i = 0; i < _items.Length; i++) if (ChipRect(i).Contains(e.Location)) { Index = i; return; }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        Ui.Clear(g, this, Parent?.BackColor ?? Ui.Bg);
        Ui.Smooth(g);
        for (int i = 0; i < _items.Length; i++)
        {
            var r = ChipRect(i);
            bool sel = i == _sel;
            using (var p = Ui.Round(new RectangleF(r.X + 0.5f, r.Y + 0.5f, r.Width - 1, r.Height - 1), (r.Height - 1) / 2f))
            {
                using var b = new SolidBrush(sel ? Ui.Accent : i == _hover ? Ui.CardHi : Ui.Card);
                g.FillPath(b, p);
                if (!sel) { using var pen = new Pen(Ui.Border); g.DrawPath(pen, p); }
            }
            TextRenderer.DrawText(g, _items[i], Ui.F(9.75f, sel ? FontStyle.Bold : FontStyle.Regular), r,
                sel ? Color.White : Ui.TextDim, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
        }
    }
}
