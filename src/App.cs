using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using MultiTool.UI;

namespace MultiTool;

internal static class Program
{
    public static string AppName => Lang.T("多功能工具");
    /// <summary>檔名 / 資料夾名用嘅英文名（RabiToolkit.exe、Downloads\RabiToolkit…）。</summary>
    public const string FileName = "RabiToolkit";
    /// <summary>新預設資料夾：舊版用開「MultiTool」就照用舊嗰個（費事搵唔返之前嘅檔案）。</summary>
    public static string BrandFolder(string parent)
    {
        string old = Path.Combine(parent, "MultiTool");
        return Directory.Exists(old) ? old : Path.Combine(parent, FileName);
    }
#if STEAM
    /// <summary>Steam 版：由 Steam 更新、資料放 AppData、接 Steam 工作坊 / 成就。</summary>
    public const bool IsSteam = true;
#else
    public const bool IsSteam = false;
#endif
    public const string Version = "v0.3.0";
    /// <summary>
    /// 內部版本編號：每次發佈都要加大（同顯示嘅版本號無關）。自動更新用佢判斷新舊，
    /// 咁顯示嘅版本號以後點改（例如轉做 0.x）都唔會影響更新。發佈時 publish_release.py 會寫入 Release 說明。
    /// </summary>
    public const int Build = 259;
    /// <summary>開發者名：只用喺檔案內容資訊同發佈，介面唔顯示。</summary>
    public const string Author = "白兔糖v3v";
    /// <summary>介面顯示嘅聯絡電郵（設定頁「聯絡 Jeff」）。</summary>
    public const string ContactEmail = "jeffjob1123@gmail.com";
    /// <summary>程式啟動時間；開頭幾秒當係「啟動緊」，重嘢（例如插件嘅 WebView2）遲啲先做。</summary>
    public static readonly DateTime Started = DateTime.Now;
    public static bool StartupDone => (DateTime.Now - Started).TotalSeconds > 6;

    [STAThread]
    private static void Main()
    {
        Application.SetHighDpiMode(HighDpiMode.SystemAware);
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        Application.ThreadException += (_, e) =>
        {
            AppPaths.LogError("UI", e.Exception);
            string msg = e.Exception.Message is { Length: > 0 } m ? m : e.Exception.GetType().Name;
            MessageBox.Show(Lang.T("出錯：") + msg + Lang.T("\n\n詳情已寫入 data\\error.log"), AppName,
                MessageBoxButtons.OK, MessageBoxIcon.Error);
        };
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            if (e.ExceptionObject is Exception ex) AppPaths.LogError("Fatal", ex);
        };
        var argv = Environment.GetCommandLineArgs();
        // 自動更新：新版自己換走舊 exe 再重開（唔開介面、唔理單一實例）
        if (Updater.TryApply(argv)) return;
        // 右鍵影片 / 相片 →「開啟檔案」→ 影片剪輯：--edit 檔案
        var edit = Video.EdShell.EditArgs(argv) ?? Tools.DocShell.Args(argv);   // 或者 --pdf / --doc 檔案：用 PDF 修改器 / 文書工具開
        // 只准開一個：已經開咗就叫嗰個彈出嚟（或者交檔案俾佢開），自己即刻走
        // --restart（換語言 / 主題 / 還原備份 / 管理員重開）：等舊嗰個閂咗先開
        if (!AcquireSingle(argv.Contains("--restart") ? 15000 : 0))
        {
            var msg = edit ?? new[] { Video.EdShell.ShowMsg };
            bool sent = false;
            for (int i = 0; i < 10 && !(sent = Video.EdShell.TrySend(msg)); i++)
            {
                if (Video.EdShell.LastDenied) break;   // 冇權限：再試都冇用
                System.Threading.Thread.Sleep(300);
            }
            // 交唔到俾開緊嗰個（例如佢以系統管理員身分運行）：講清楚，唔好靜靜雞走
            if (!sent && edit != null)
                MessageBox.Show(Lang.T("拉比工具箱已經開緊，但係交唔到檔案俾佢（可能佢以系統管理員身分運行）。請閂咗佢再開一次檔案。"), AppName,
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        PendingEdit = edit;
        // Steam 版：要開住 Steam 同擁有呢個 App 先用到
        if (IsSteam && !SteamHub.Start()) return;
        // 第一次開：先揀語言（預設跟系統語言，唔支援就英文）
        if (!Lang.Chosen) LanguagePickDialog.Run();
        Updater.CleanupLeftover();
        ToolData.ProcessPending();   // 移除工具時刪唔到嘅資料（當時用緊）：而家未開任何頁，先刪
        MultiTool.Net.Vpn.Start();   // VPN：要喺任何連線 / 網頁之前開
        AutoStart.Migrate();
        bool startup = argv.Any(a => a == "--startup");
        // 由檔案總管開 PDF：主視窗最細化（或者收入系統匣），淨係彈 PDF 視窗
        ForDoc = edit != null && edit[0] == Tools.DocShell.PdfMsg;
        Application.Run(new MainForm(startup && edit == null));
        SteamHub.Shutdown();
    }

    /// <summary>今次係由檔案總管開文件（例如 PDF）而啟動：主視窗收入系統匣，淨係彈文件視窗。</summary>
    public static bool ForDoc;

    /// <summary>啟動時要用影片剪輯開嘅檔案。</summary>
    public static string[]? PendingEdit;

    private static System.Threading.Mutex? _single;

    /// <summary>攞單一實例鎖（成個程式運行期間都揸住）；攞唔到 = 已經有一個開緊。</summary>
    private static bool AcquireSingle(int waitMs)
    {
        try
        {
            _single = new System.Threading.Mutex(false, "MultiTool-Single-" + Environment.UserName);
            try { return _single.WaitOne(waitMs); }
            catch (System.Threading.AbandonedMutexException) { return true; } // 上一個閃退：當攞到
        }
        catch (UnauthorizedAccessException) { return false; } // 管理員身分開緊嗰個
        catch { return true; }
    }
}

/// <summary>主視窗：左邊側欄揀功能，右邊顯示嗰個功能嘅頁。以後加功能就喺 Pages 加一項。</summary>
internal sealed class MainForm : Form
{
    private readonly Panel _sidebar = new();
    private readonly Panel _content = new();
    private readonly NavHost _navHost = new();
    private int _step = Ui.S(44), _navOffset;
    private readonly System.Collections.Generic.List<(NavItem Nav, Func<Control> Build, Control? Page)> _pages = new();
    private readonly System.Collections.Generic.List<(string Key, string? Ext)> _pageKeys = new(); // 同 _pages 一一對應
    private int _current = -1;

    // ---- 側欄摺疊：摺起淨係顯示圖示；喺文書工具開住文件時自動摺起 ----
    private int SideWide => Ui.S(236);

    // ---- 側欄（好似 Marketing Tools / Claude）：上面 AI 助手 + 首頁，中間對話紀錄，下面「所有工具」（可以摺埋）----
    private static readonly string[] TopKeys = { "ai" };
    private readonly Panel _topNav = new() { BackColor = Ui.Panel };
    private readonly Panel _chatHost = new() { BackColor = Ui.Panel };
    private SideGroupHeader? _toolsHdr;
    private SideHeader? _sideHdr;
    private Ai.IconBtn? _hdrNew;
    private SideLink? _newLink, _schedLink, _libLink;
    private readonly Panel _line1 = new() { BackColor = Ui.Border, Height = 1 }, _line2 = new() { BackColor = Ui.Border, Height = 1 };
    private bool _toolsOpen = true;
    private static string ToolsOpenFile => System.IO.Path.Combine(AppPaths.Data, "sidebar_tools.txt");
    /// <summary>釘選咗嘅工具（側欄右鍵「釘選」）：「所有工具」摺埋都照顯示。</summary>
    private static string PinnedFile => System.IO.Path.Combine(AppPaths.Data, "sidebar_pinned.txt");
    private System.Collections.Generic.HashSet<string>? _pinnedKeys;
    private System.Collections.Generic.HashSet<string> PinnedKeys
    {
        get
        {
            if (_pinnedKeys != null) return _pinnedKeys;
            _pinnedKeys = new(StringComparer.OrdinalIgnoreCase);
            try { if (File.Exists(PinnedFile)) foreach (var l in File.ReadAllLines(PinnedFile)) if (l.Trim().Length > 0) _pinnedKeys.Add(l.Trim()); } catch { }
            return _pinnedKeys;
        }
    }
    private bool IsPinnedNav(int i) => PinnedKeys.Contains(_pageKeys[i].Key);

    private void TogglePin(int i)
    {
        string k = _pageKeys[i].Key;
        if (!PinnedKeys.Remove(k)) PinnedKeys.Add(k);
        try { Directory.CreateDirectory(AppPaths.Data); File.WriteAllLines(PinnedFile, PinnedKeys); } catch (Exception ex) { AppPaths.LogError("儲存釘選工具", ex); }
        _pages[i].Nav.Pinned = PinnedKeys.Contains(k);
        _placeSide?.Invoke();
    }
    private int SideNarrow => Ui.S(60);
    private bool _userCollapsed;     // 用家自己揀（記喺 data\sidebar.txt）
    private bool _docEditing;        // 文書工具（主視窗嗰頁）開住文件
    private bool _autoOff;           // 自動摺起之後用家撳返展開：今次開檔唔再自動摺
    private Label? _foldBtn;
    private readonly ToolTip _navTip = new();
    private Action? _placeSide;
    /// <summary>左下角「工具庫」「設定」文字連結：跟住而家開緊邊頁轉色。</summary>
    private Action? _bottomLinks;
    /// <summary>工具庫嘅側欄項：唔喺「所有工具」入面（改用上面「排程」下面嘅「工具庫」掣）。</summary>
    private NavItem? _moreNav;
    private static string SideFile => System.IO.Path.Combine(AppPaths.Data, "sidebar.txt");
    private bool Collapsed => _userCollapsed || (_docEditing && !_autoOff && _current >= 0 && _pageKeys[_current].Key == "office");

    /// <summary>文書工具（主視窗嗰頁）開咗 / 閂咗文件。</summary>
    internal void SetDocEditing(bool on)
    {
        _docEditing = on;
        if (!on) _autoOff = false;
        ApplySidebar();
    }

    private void ToggleSidebar()
    {
        if (Collapsed && !_userCollapsed) _autoOff = true;        // 自動摺起嗰陣撳展開
        else
        {
            _userCollapsed = !_userCollapsed;
            try { System.IO.File.WriteAllText(SideFile, _userCollapsed ? "1" : "0"); } catch { }
        }
        ApplySidebar();
    }

    private void ApplySidebar()
    {
        bool c = Collapsed;
        int w = c ? SideNarrow : SideWide;
        if (_sidebar.Width == w && _foldBtn?.Tag as string == (c ? "1" : "0")) return;
        SuspendLayout();
        foreach (var pg in _pages) pg.Nav.Compact = c;
        _navTip.Active = c;
        if (_foldBtn != null) { _foldBtn.Text = c ? "»" : "«"; _foldBtn.Tag = c ? "1" : "0"; _navTip.SetToolTip(_foldBtn, c ? Lang.T("展開側欄") : Lang.T("摺起側欄")); }
        _sidebar.Width = w;
        if (_titleBar != null) _titleBar.SidebarW = w;
        _placeSide?.Invoke();
        ResumeLayout(true);
    }

    private readonly bool _startup;
    private NotifyIcon? _tray;
    private bool _exiting;

    // ---- 俾插件（PluginMods.cs）用：搵頁、而家喺邊頁 ----
    internal static MainForm? Instance { get; private set; }
    internal static event Action<string>? PageShown;
    internal Control Sidebar => _sidebar;
    internal Control? TitleBarCtl => _titleBar;
    private TitleBar? _titleBar;
    internal Control Content => _content;
    internal string? CurrentKey => _current >= 0 ? _pageKeys[_current].Key : null;
    /// <summary>某頁嘅根控件（未整就 null）。</summary>
    internal Control? PageRoot(string key)
    {
        int i = _pageKeys.FindIndex(k => k.Key.Equals(key, StringComparison.OrdinalIgnoreCase));
        return i >= 0 ? _pages[i].Page : null;
    }
    /// <summary>呢個控件係咪某頁嘅根；係就回傳 key。</summary>
    internal string? PageKeyOf(Control c)
    {
        for (int i = 0; i < _pages.Count; i++) if (ReferenceEquals(_pages[i].Page, c)) return _pageKeys[i].Key;
        return null;
    }
    /// <summary>全部頁：(key, 名, 用緊)。</summary>
    internal System.Collections.Generic.List<(string Key, string Name, bool Shown)> PageList()
    {
        var l = new System.Collections.Generic.List<(string, string, bool)>();
        for (int i = 0; i < _pages.Count; i++) l.Add((_pageKeys[i].Key, _pages[i].Nav.Text, PageVisible(i)));
        return l;
    }

    public MainForm(bool startup = false)
    {
        Instance = this;
        _startup = startup;
        Text = Program.AppName;
        AutoScaleMode = AutoScaleMode.None;
        BackColor = Ui.Bg;
        ForeColor = Ui.Text;
        Font = Ui.F(9.75f);
        StartPosition = FormStartPosition.CenterScreen;
        ClientSize = new Size(Ui.S(1100), Ui.S(680));
        MinimumSize = new Size(Ui.S(900), Ui.S(500));
        // 記住上次嘅視窗大細同位置（data\window.txt）
        bool wasMax = LoadWindowBounds();
        if (wasMax) Shown += (_, _) => { if (Visible && WindowState == FormWindowState.Normal) WindowState = FormWindowState.Maximized; };
        ResizeEnd += (_, _) => SaveWindowBounds();
        FormClosing += (_, _) => SaveWindowBounds();
        // 拖視窗邊改大細：放手先重新排位（步驟多時唔會拖到卡）
        Size sizeAtBegin = Size.Empty;
        ResizeBegin += (_, _) => { sizeAtBegin = Size; LiveResize.Active = true; };
        // 腳本庫分享（有開先會行）
        Shown += (_, _) =>
        {
            Video.EdShell.Sync();
            Tools.DocShell.Sync();
            Video.EdShell.Listen(files => BeginInvoke(() =>
            {
                if (files.Length == 1 && files[0] == Video.EdShell.ShowMsg) RestoreFromTray();
                else if (!Tools.DocShell.Handle(files)) OpenInEditor(files);
            }));
            if (Program.PendingEdit is { } pe) { Program.PendingEdit = null; BeginInvoke(() => { if (!Tools.DocShell.Handle(pe)) OpenInEditor(pe); }); }
            // 啟用咗嘅插件（改介面）：等程式開好先行
            _ = StartModsAsync();
            // 工作坊工具有 "background": true（例如股票到價提醒）：開程式就喺背景載入，唔使撳開個頁
            foreach (var pid in Plugins.PluginStore.Pinned.ToList())
            {
                try
                {
                    var pm = Plugins.PluginStore.Load(pid);
                    if (!pm.Background || pm.IsMod || !Plugins.PluginStore.Approved(pm)) continue;
                    string key = "plugin:" + pid;
                    BeginInvoke(() =>
                    {
                        var pg = EnsurePage(_pageKeys.FindIndex(k => k.Key == key));
                        if (pg?.Page is { } c) _ = c.Handle; // 隱藏住都要建立，WebView2 先會開始
                    });
                }
                catch { }
            }
            // 第一次開：問要下載免費本地 AI，定用自己嘅 AI 服務
            if (Ai.AiWelcomeDialog.ShouldAsk) _ = AskAiAsync();
            // NAS 管理：有紀錄就開程式時預先載入頁面（頁面會自動連線）
            if (Extensions.IsInstalled(Extensions.Nas) && Tools.NasStore.Load().Count > 0)
                BeginInvoke(() => EnsurePage(_pageKeys.FindIndex(k => k.Key == "nas")));
            // 電子郵件：有帳戶就開程式即刻開始檢查新郵件（新郵件通知同 AI 監聽唔使等打開郵件頁）
            if (Extensions.IsInstalled(Extensions.Mail) && Mail.MailStore.All.Count > 0) Mail.MailWatch.Start();
        };
        ResizeEnd += (_, _) =>
        {
            if (Size == sizeAtBegin) LiveResize.Active = false; // 淨係搬視窗：唔使重新排
            else LiveResize.End(this);
        };
        try { Icon = Icon.ExtractAssociatedIcon(Environment.ProcessPath ?? "") ?? Icon; } catch { }

        _sidebar.Dock = DockStyle.Left;
        try { _userCollapsed = System.IO.File.Exists(SideFile) && System.IO.File.ReadAllText(SideFile).Trim() == "1"; } catch { }
        _sidebar.Width = SideWide;
        _sidebar.BackColor = Ui.Panel;
        _sidebar.Padding = new Padding(0, Ui.S(18), 0, Ui.S(12));
        _content.Dock = DockStyle.Fill;
        _content.BackColor = Ui.Bg;

        var title = Ui.Text_(Program.AppName, Ui.Text, Ui.F(12.5f, FontStyle.Bold), new Padding(0));
        title.Location = new Point(Ui.S(22), Ui.S(6));
        var ver = Ui.Text_(Program.Version, Ui.TextFaint, Ui.F(8.5f), new Padding(0));
        ver.Location = new Point(Ui.S(22), Ui.S(34));
        _sidebar.Controls.Add(title);
        _sidebar.Controls.Add(ver);
        // 撳左上角程式名 / 版本號 = 返主畫面（AI 助手）
        foreach (var c in new Control[] { title, ver })
        {
            c.Cursor = Cursors.Hand;
            c.Click += (_, _) => ShowKey("ai");
        }
        title.MouseEnter += (_, _) => title.ForeColor = Ui.Accent;
        title.MouseLeave += (_, _) => title.ForeColor = Ui.Text;
        new ToolTip().SetToolTip(title, Lang.T("AI 助手"));
        // 程式名同版本號：插件唔准改
        Plugins.ModEngine.Protect(title);
        Plugins.ModEngine.Protect(ver);
        Plugins.ModEngine.Protect(this, "Text");

        // 左下角：切換語言（介面唔再顯示開發者名）
        var lang = new Label
        {
            Text = "🌐 " + Lang.DisplayName(Lang.Current) + " ▾", AutoSize = true, ForeColor = Ui.TextDim, Font = Ui.F(9f),
            Cursor = Cursors.Hand, BackColor = Ui.Panel
        };
        var langMenu = new ContextMenuStrip();
        try { langMenu.Renderer = DarkTheme.MenuRenderer(); } catch { }
        langMenu.BackColor = Ui.CardHi;
        langMenu.ForeColor = Ui.Text;
        foreach (Language l in Lang.All)
        {
            var item = new ToolStripMenuItem(Lang.DisplayName(l)) { Checked = l == Lang.Current, ForeColor = Ui.Text };
            item.Click += (_, _) => SwitchLanguage(l);
            langMenu.Items.Add(item);
        }
        lang.Click += (_, _) => langMenu.Show(lang, new Point(0, -langMenu.PreferredSize.Height));
        lang.MouseEnter += (_, _) => lang.ForeColor = Ui.Text;
        lang.MouseLeave += (_, _) => lang.ForeColor = Ui.TextDim;
        _sidebar.Controls.Add(lang);
        // 左下角：日光 / 夜間主題（喺語言上面）
        // 左下角：主題下拉選單（日光 / 夜間 / 插件加嘅主題）
        var theme = new Label
        {
            Text = Lang.T("主題：") + ThemeStore.NameOf(ThemeStore.Active?.Id ?? (Ui.Light ? "light" : "dark")) + " ▾", AutoSize = true, ForeColor = Ui.TextDim, Font = Ui.F(9f),
            Cursor = Cursors.Hand, BackColor = Ui.Panel, Name = "themeMenu"
        };
        theme.Click += (_, _) =>
        {
            var tm = new ContextMenuStrip();
            try { tm.Renderer = DarkTheme.MenuRenderer(); } catch { }
            tm.BackColor = Ui.CardHi;
            tm.ForeColor = Ui.Text;
            string cur = ThemeStore.Active?.Id ?? (Ui.Light ? "light" : "dark");
            foreach (var (id, name) in ThemeStore.All())
            {
                if (id.StartsWith("mod:") && tm.Items.Count == 2) tm.Items.Add(new ToolStripSeparator());
                string tid = id;
                var it = new ToolStripMenuItem(name) { Checked = id == cur, ForeColor = Ui.Text };
                it.Click += (_, _) => { if (tid != cur) SwitchTheme(tid); };
                tm.Items.Add(it);
            }
            tm.Closed += (_, _) => BeginInvoke(() => tm.Dispose());
            tm.Show(theme, new Point(0, -tm.PreferredSize.Height));
        };
        theme.MouseEnter += (_, _) => theme.ForeColor = Ui.Text;
        theme.MouseLeave += (_, _) => theme.ForeColor = Ui.TextDim;
        _sidebar.Controls.Add(theme);
        // 語言下面：工具庫、設定（同主題 / 語言一樣嘅文字連結）
        Label BottomLink(string text, string key)
        {
            var l = new Label { Text = text, AutoSize = true, ForeColor = Ui.TextDim, Font = Ui.F(9f), Cursor = Cursors.Hand, BackColor = Ui.Panel, Tag = key };
            l.Click += (_, _) => ShowKey(key);
            l.MouseEnter += (_, _) => l.ForeColor = Ui.Text;
            l.MouseLeave += (_, _) => _bottomLinks?.Invoke();
            _sidebar.Controls.Add(l);
            return l;
        }
        var setLink = BottomLink("⚙ " + Lang.T("設定"), "settings");
        _bottomLinks = () =>
        {
            string cur = _current >= 0 && _current < _pageKeys.Count ? _pageKeys[_current].Key : "";
            foreach (var l in new[] { setLink })
                l.ForeColor = (string)l.Tag! == cur ? Ui.Accent : Ui.TextDim;
        };
        // 摺疊掣（版本號右邊；摺起咗就喺頂中間）
        _foldBtn = new Label
        {
            Text = "«", AutoSize = false, Size = new Size(Ui.S(26), Ui.S(24)), TextAlign = ContentAlignment.MiddleCenter, ForeColor = Ui.TextDim,
            Font = Ui.F(11f), Cursor = Cursors.Hand, BackColor = Ui.Panel, Tag = "0"
        };
        _foldBtn.Click += (_, _) => ToggleSidebar();
        _foldBtn.MouseEnter += (_, _) => _foldBtn.ForeColor = Ui.Text;
        _foldBtn.MouseLeave += (_, _) => _foldBtn.ForeColor = Ui.TextDim;
        _navTip.SetToolTip(_foldBtn, Lang.T("摺起側欄"));
        _navTip.Active = false;
        _sidebar.Controls.Add(_foldBtn);
        _foldBtn.BringToFront();
        void PlaceBy()
        {
            bool c = _sidebar.Width < SideWide;
            title.Visible = ver.Visible = false;
            lang.Visible = theme.Visible = setLink.Visible = !c;
            if (_sideHdr != null) _sideHdr.Visible = !c;
            if (_hdrNew != null) _hdrNew.Visible = !c;
            _line1.Visible = _line2.Visible = !c;
            if (_newLink != null) _newLink.Compact = c;
            if (_schedLink != null) _schedLink.Compact = c;
            if (_libLink != null) _libLink.Compact = c;
            _chatHost.Visible = !c;
            if (_toolsHdr != null) _toolsHdr.Visible = !c;
            _foldBtn.Location = c ? new Point((_sidebar.Width - _foldBtn.Width) / 2, Ui.S(18)) : new Point(_sidebar.Width - _foldBtn.Width - Ui.S(8), Ui.S(18));
            if (_sideHdr != null) _sideHdr.SetBounds(Ui.S(16), Ui.S(12), Math.Max(Ui.S(40), _sidebar.Width - Ui.S(100)), Ui.S(36));
            if (_hdrNew != null) _hdrNew.Location = new Point(_foldBtn.Left - Ui.S(4) - _hdrNew.Width, Ui.S(13));
            _line1.SetBounds(0, Ui.S(56), _sidebar.Width, 1);
            setLink.Location = new Point(Ui.S(20), _sidebar.ClientSize.Height - setLink.PreferredHeight - Ui.S(16));
            lang.Location = new Point(Ui.S(20), setLink.Top - lang.PreferredHeight - Ui.S(8));
            theme.Location = new Point(Ui.S(20), lang.Top - theme.PreferredHeight - Ui.S(8));
        }
        _sidebar.Controls.Add(_navHost);
        _sidebar.Controls.Add(_topNav);
        _sidebar.Controls.Add(_chatHost);
        _navHost.MouseWheel += (_, e) => ScrollNav(e.Delta);
        try { _toolsOpen = !(System.IO.File.Exists(ToolsOpenFile) && System.IO.File.ReadAllText(ToolsOpenFile).Trim() == "0"); } catch { }
        _toolsHdr = new SideGroupHeader(Lang.T("所有工具")) { Open = _toolsOpen };
        _toolsHdr.Click += (_, _) =>
        {
            _toolsOpen = !_toolsOpen;
            _toolsHdr.Open = _toolsOpen;
            try { System.IO.File.WriteAllText(ToolsOpenFile, _toolsOpen ? "1" : "0"); } catch { }
            _placeSide?.Invoke();
        };
        _sidebar.Controls.Add(_toolsHdr);
        _sideHdr = new SideHeader(Program.AppName);
        _sideHdr.Click += (_, _) => ShowKey("ai");
        _sidebar.Controls.Add(_sideHdr);
        _hdrNew = new Ai.IconBtn("\uE8BD", "＋", () => { ShowKey("ai"); Ai.AiPage.Instance?.StartNewChat(); }) { Size = new Size(Ui.S(30), Ui.S(30)) };
        new ToolTip().SetToolTip(_hdrNew, Lang.T("新對話"));
        // 標題右邊唔再放新對話圖示（用下面「新對話」掣）
        _sidebar.Controls.Add(_line1);
        _sidebar.Controls.Add(_line2);
        _newLink = new SideLink(Lang.T("新對話"), "\uE8BD", "＋");
        _newLink.Click += (_, _) => { ShowKey("ai"); Ai.AiPage.Instance?.StartNewChat(); };
        _navTip.SetToolTip(_newLink, Lang.T("新對話"));
        _topNav.Controls.Add(_newLink);
        // 「新對話」下面：排程
        _schedLink = new SideLink(Lang.T("排程"), "\uE121", "⏰") { Plain = true };
        _schedLink.Click += (_, _) => ShowKey("schedules");   // 排程頁喺右邊顯示
        _navTip.SetToolTip(_schedLink, Lang.T("排程"));
        _topNav.Controls.Add(_schedLink);
        // 「排程」下面：工具庫
        _libLink = new SideLink(Lang.T("工具庫"), "", "▦") { Plain = true };
        _libLink.Click += (_, _) => ShowKey("extensions");
        _navTip.SetToolTip(_libLink, Lang.T("工具庫"));
        _topNav.Controls.Add(_libLink);
        void PlaceNavHost()
        {
            bool c = _sidebar.Width < SideWide;
            int w = _sidebar.Width, top = c ? Ui.S(56) : Ui.S(64);
            // 上面：「新對話」一行，下面一條分隔線
            _topNav.SetBounds(0, top, w, Ui.S(122));
            _newLink?.SetBounds(c ? Ui.S(6) : Ui.S(10), 0, w - (c ? Ui.S(12) : Ui.S(20)), Ui.S(40));
            _schedLink?.SetBounds(c ? Ui.S(6) : Ui.S(10), Ui.S(44), w - (c ? Ui.S(12) : Ui.S(20)), Ui.S(36));
            _libLink?.SetBounds(c ? Ui.S(6) : Ui.S(10), Ui.S(84), w - (c ? Ui.S(12) : Ui.S(20)), Ui.S(36));
            _line2.SetBounds(0, _topNav.Bottom + Ui.S(6), w, 1);
            int y = _line2.Bottom + Ui.S(6);
            if (c)
            {
                int mb = _sidebar.ClientSize.Height - Ui.S(12);
                _navHost.SetBounds(0, y, w, Math.Max(Ui.S(40), mb - y));
                LayoutNav();
                return;
            }
            // 下面：所有工具（打開最多佔側欄 45%），工具庫 / 設定；中間：對話紀錄
            int bottom = theme.Top - Ui.S(10);
            int n = DisplayOrder().Count;   // 摺埋又冇開緊工具：唔留空位
            int toolsH = Math.Min(n * Ui.S(40), (int)(_sidebar.ClientSize.Height * 0.45));
            int hdrH = Ui.S(30);
            int navTop = bottom - toolsH;
            _toolsHdr?.SetBounds(Ui.S(10), navTop - hdrH, w - Ui.S(20), hdrH);
            _navHost.SetBounds(0, navTop, w, toolsH);
            _chatHost.SetBounds(0, y, w, Math.Max(0, navTop - hdrH - Ui.S(4) - y));
            LayoutNav();
        }
        _sidebar.Resize += (_, _) => { PlaceBy(); PlaceNavHost(); };
        _placeSide = () => { PlaceBy(); PlaceNavHost(); };
        PlaceBy();
        PlaceNavHost();

        // ---- 功能清單（以後喺度加）----
        AddPage(Lang.T("首頁"), BuildHomePage, "home");
        AddPage(Lang.T("電子郵件"), Mail.MailPage.Build, "mail", Extensions.Mail);
        AddPage(Lang.T("工作坊"), Plugins.PluginsPage.Build, "plugins", Extensions.Plugins);
        AddPage(Lang.T("我的腳本"), Scripts.ScriptsPage.Build, "scripts", Extensions.Scripts);
        AddPage(Lang.T("螢幕錄影"), Video.RecordPage.Build, "recorder", Extensions.Recorder);
        AddPage(Lang.T("影片剪輯"), Video.EditorPage.Build, "editor", Extensions.Editor);
        AddPage(Lang.T("精彩重播"), Video.ReplayPage.Build, "replay", Extensions.Replay);
        AddPage(Lang.T("遊戲改鍵"), Tools.RemapPage.Build, "remap", Extensions.Remap);
        AddPage(Lang.T("視窗管理"), Tools.WindowPage.Build, "window", Extensions.Window);
        AddPage(Lang.T("剪貼簿紀錄"), Tools.ClipboardPage.Build, "clipboard", Extensions.Clipboard);
        AddPage(Lang.T("文字辨識"), Tools.OcrPage.Build, "ocr", Extensions.Ocr);
        AddPage(Lang.T("格式轉換"), Tools.ConvertHub.Build, "convert", Extensions.Convert);
        AddPage(Lang.T("遊戲伺服器"), Tools.GameServerPage.Build, "gameserver", Extensions.GameServer);
        AddPage(Lang.T("遠端桌面（測試）"), Tools.RemotePage.Build, "remote", Extensions.Remote);
        AddPage(Lang.T("效能監控"), Tools.PerfHub.Build, "perf", Extensions.Perf);
        AddPage(Lang.T("磁碟及軟件管理"), Tools.DiskHub.Build, "disk", Extensions.Disk);
        AddPage(Lang.T("圖片處理"), Tools.ImagePage.Build, "image", Extensions.Image);
        AddPage(Lang.T("二維碼"), Tools.QrPage.Build, "qr", Extensions.Qr);
        AddPage(Lang.T("畫面翻譯"), Tools.ScreenTranslatePage.Build, "translate", Extensions.Translate);
        // 畫面翻譯嘅快捷鍵一開程式就生效（唔使先開過嗰一頁）；開始咗之後轉去第二頁、第二個視窗都會繼續翻譯
        Tools.ScreenTranslate.Load();
        HotkeyHub.Get("translate.toggle").Action = Tools.ScreenTranslate.Toggle;
        AddPage(Lang.T("記帳"), Tools.LedgerPage.Build, "ledger", Extensions.Ledger);
        AddPage(Lang.T("單位及匯率換算"), Tools.UnitPage.Build, "unit", Extensions.Unit);
        AddPage(Lang.T("檔案修復"), Tools.FileRepairPage.Build, "repair", Extensions.Repair);
        AddPage(Lang.T("NAS 管理"), Tools.NasPage.Build, "nas", Extensions.Nas);
        AddPage(Lang.T("雲端伺服器"), Tools.CloudPage.Build, "cloud", Extensions.Cloud);
        AddPage(Lang.T("Flash 小遊戲"), Tools.FlashGamesPage.Build, "flashgames", Extensions.Flash);
        AddPage(Lang.T("文書工具"), Tools.OfficePage.Build, "office", Extensions.Office);
        AddPage(Lang.T("繪圖"), Tools.OfficePage.BuildCad, "cad", Extensions.Cad);
        AddPage(Lang.T("設計工具"), Tools.DesignPage.Build, "design", Extensions.Design);
        AddPage(Lang.T("網頁工具"), Tools.DesignPage.BuildWeb, "webtool", Extensions.Web);
        // 加咗去工具欄嘅插件
        foreach (var id in Plugins.PluginStore.Pinned.ToList()) AddPluginPage(id);
        AddPage(Lang.T("新對話"), Ai.AiPage.Build, "ai");
        AddPage(Lang.T("排程"), () => new Ai.SchedulePage(), "schedules");
        AddPage(Lang.T("工具庫"), () => new ExtensionsPage(), "extensions");
        _moreNav = _pages[^1].Nav;
        _navHost.Controls.Remove(_moreNav);
        _moreNav.Visible = false;
        AddPage(Lang.T("設定"), BuildAboutPage, "settings");
        // AI 助手同首頁放喺側欄最上面（唔跟工具一齊排次序）
        foreach (var k in TopKeys)
        {
            int ti = _pageKeys.FindIndex(p => p.Key == k);
            if (ti < 0) continue;
            _navHost.Controls.Remove(_pages[ti].Nav);
            _topNav.Controls.Add(_pages[ti].Nav);
            _pages[ti].Nav.Visible = true;
            _pages[ti].Nav.Visible = false;   // 換咗做上面嘅「新對話」一行
        }
        LoadNavOrder();
        _placeSide?.Invoke();
        HotkeyHub.CurrentPage = () => _current >= 0 ? _pageKeys[_current].Key : null;
        HotkeyHub.Start();
        Tools.PerfOverlay.Wire();
        Plugins.PluginStore.PinsChanged += () => BeginInvoke(SyncPluginPages);
        Plugins.PluginStore.Changed += () => BeginInvoke(SyncPluginPages);
        Extensions.Changed += () => BeginInvoke(() =>
        {
            Video.EdShell.Sync();
            Tools.DocShell.Sync();
            SyncPluginPages();
            _placeSide?.Invoke();
            // 啱啱安裝咗：即刻整好個頁（佢嘅快捷鍵唔使打開過都用得）
            for (int i = 0; i < _pages.Count; i++)
                if (PageVisible(i)) EnsureBuilt(i);
        });

        Controls.Add(_content);
        Controls.Add(_sidebar);
        Controls.Add(_titleBar = new TitleBar(this, _sidebar.Width)); // 自己畫嘅標題列（最後加 = 最先 dock，橫跨成個頂）
        ApplySidebar();   // 上次摺起咗就照摺
        // 開頭就整晒所有（已安裝嘅）頁（咁各頁嘅快捷鍵唔使打開過都用得）
        for (int i = _pages.Count - 1; i >= 0; i--) if (PageVisible(i)) Show(i);
        // 側欄中間：AI 助手嘅對話紀錄（撳一個 = 去 AI 助手打開嗰個對話）
        if (Ai.AiPage.Instance is { } aiPage)
        {
            var hist = aiPage.History;
            hist.Parent?.Controls.Remove(hist);
            hist.Dock = DockStyle.Fill;
            hist.Picked += _ => ShowKey("ai");
            hist.NewInFolder += _ => ShowKey("ai");
            var histLbl = new Label
            {
                Text = Lang.T("最近對話"), Dock = DockStyle.Top, Height = Ui.S(26), ForeColor = Ui.TextFaint, Font = Ui.F(8.75f, FontStyle.Bold),
                BackColor = Ui.Panel, TextAlign = ContentAlignment.MiddleLeft, Padding = new Padding(Ui.S(16), 0, 0, 0)
            };
            _chatHost.Controls.Add(hist);
        }
        // 開程式先見到 AI 助手（主畫面）
        ShowKey("ai");
        // 插件主題有背景圖：鋪喺成個視窗底
        try { Wallpaper.Attach(this, _sidebar); } catch (Exception ex) { AppPaths.LogError("主題背景圖", ex); }
    }

    // ---------- 系統匣 ----------
    private void EnsureTray()
    {
        if (_tray != null) return;
        var menu = new ContextMenuStrip();
        try { menu.Renderer = DarkTheme.MenuRenderer(); } catch { }
        menu.BackColor = Ui.CardHi;
        menu.ForeColor = Ui.Text;
        menu.Items.Add(Lang.T("開啟"), null, (_, _) => RestoreFromTray());
        menu.Items.Add(Lang.T("結束"), null, (_, _) => ExitApp());
        _tray = new NotifyIcon { Icon = Icon, Text = Program.AppName, ContextMenuStrip = menu, Visible = false };
        // 左鍵撳一下：視窗收埋咗就打開，開住就搬去最前
        _tray.MouseClick += (_, e) => { if (e.Button == MouseButtons.Left) RestoreFromTray(); };
    }

    /// <summary>按設定顯示 / 收起系統匣圖示（視窗收埋咗嘅時候一定顯示，唔係就搵唔返）。</summary>
    private void SyncTray()
    {
        bool want = AppSettings.TrayIcon || !Visible || (AppSettings.MinToTray && WindowState == FormWindowState.Minimized);
        if (want) { EnsureTray(); _tray!.Visible = true; }
        else if (_tray != null) _tray.Visible = false;
    }

    private void HideToTray(bool tip)
    {
        EnsureTray();
        _tray!.Visible = true;
        Hide();
        if (tip) try { _tray.ShowBalloonTip(3000, Program.AppName, Lang.F("{0} 喺系統匣繼續運行，腳本同快捷鍵照用得。右鍵圖示可以結束。", Program.AppName), ToolTipIcon.Info); } catch { }
    }

    private static string WindowFile => Path.Combine(AppPaths.Data, "window.txt");

    /// <summary>讀返上次嘅視窗位置 / 大細；仲喺某個螢幕入面先用。回傳上次係咪最大化。</summary>
    private bool LoadWindowBounds()
    {
        try
        {
            if (!File.Exists(WindowFile)) return false;
            var p = File.ReadAllText(WindowFile).Trim().Split(',');
            if (p.Length < 4) return false;
            var r = new Rectangle(int.Parse(p[0]), int.Parse(p[1]), int.Parse(p[2]), int.Parse(p[3]));
            bool max = p.Length > 4 && p[4] == "1";
            r.Width = Math.Max(r.Width, MinimumSize.Width);
            r.Height = Math.Max(r.Height, MinimumSize.Height);
            // 螢幕拔走咗 / 解像度變咗：標題列要見得到先用，唔係就淨係用大細、放返中間
            bool visible = Screen.AllScreens.Any(s => s.WorkingArea.IntersectsWith(new Rectangle(r.X + 40, r.Y, Math.Max(1, r.Width - 80), Ui.S(30))));
            if (visible)
            {
                StartPosition = FormStartPosition.Manual;
                Bounds = r;
            }
            else
            {
                var wa = Screen.PrimaryScreen?.WorkingArea ?? new Rectangle(0, 0, 1280, 720);
                Size = new Size(Math.Min(r.Width, wa.Width), Math.Min(r.Height, wa.Height));
            }
            return max;
        }
        catch { return false; }
    }

    private void SaveWindowBounds()
    {
        try
        {
            if (WindowState == FormWindowState.Minimized && !Visible) return;
            var r = WindowState == FormWindowState.Normal ? Bounds : RestoreBounds;
            if (r.Width < 100 || r.Height < 100) return;
            File.WriteAllText(WindowFile, $"{r.X},{r.Y},{r.Width},{r.Height},{(WindowState == FormWindowState.Maximized ? 1 : 0)}");
        }
        catch { }
    }

    /// <summary>用影片剪輯開檔案（新專案）。</summary>
    private async System.Threading.Tasks.Task StartModsAsync()
    {
        await System.Threading.Tasks.Task.Delay(1500);
        try { if (Extensions.IsInstalled(Extensions.Plugins)) Plugins.ModHost.StartEnabled(); }
        catch (Exception ex) { AppPaths.LogError("開插件", ex); }
    }

    // 右鍵揀咗幾個檔：Windows 每個檔開一次程式，逐個經 pipe 交過嚟；儲埋一齊先開，費事開咗幾個專案
    private readonly System.Collections.Generic.List<string> _editBuf = new();
    private System.Windows.Forms.Timer? _editTimer;

    private void OpenInEditor(string[] files)
    {
        foreach (var f in files) if (!_editBuf.Contains(f, StringComparer.OrdinalIgnoreCase)) _editBuf.Add(f);
        if (_editTimer == null)
        {
            _editTimer = new System.Windows.Forms.Timer { Interval = 700 };
            _editTimer.Tick += (_, _) =>
            {
                _editTimer!.Stop();
                var all = _editBuf.ToArray();
                _editBuf.Clear();
                if (all.Length > 0) OpenInEditorNow(all);
            };
        }
        _editTimer.Stop();
        _editTimer.Start();
    }

    private void OpenInEditorNow(string[] files)
    {
        RestoreFromTray();
        if (!Extensions.IsInstalled(Extensions.Editor))
        {
            MessageBox.Show(this, Lang.T("未安裝影片剪輯：請去「工具庫」安裝。"), Program.AppName);
            return;
        }
        ShowKey("editor");
        Video.EditorPage.Instance?.OpenAsNewProject(files);
    }

    /// <summary>由外面叫：顯示主視窗並跳去某頁。</summary>
    internal void BringToFrontAndShow(string key)
    {
        RestoreFromTray();
        ShowKey(key);
        Activate();
    }

    private bool _docHidden;   // 因為開文件而收埋咗（用家未開過主視窗）

    /// <summary>
    /// 最後一個文件視窗閂咗：如果工具箱係為咗開文件先啟動、主視窗一直冇開過，而用家冇開「最少化至系統匣」，就結束程式
    /// （唔好留低一個用家唔知嘅背景程式）。有開系統匣設定就照留喺右下角。
    /// </summary>
    public static void DocWindowsClosed()
    {
        if (Application.OpenForms.OfType<MainForm>().FirstOrDefault() is { } m && m._docHidden && !AppSettings.Tray) m.ExitApp();
    }

    private void RestoreFromTray()
    {
        _docHidden = false;
        Show();
        if (WindowState == FormWindowState.Minimized) WindowState = _restoreState;
        Activate();
        SyncTray();
    }

    // 最少化之前係咪最大化（由系統匣打開時還原返）
    private FormWindowState _restoreState = FormWindowState.Normal;
    private bool _minTipShown;

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        if (WindowState != FormWindowState.Minimized) _restoreState = WindowState;
    }

    private void ExitApp()
    {
        _exiting = true;
        if (_tray != null) _tray.Visible = false;
        Close();
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (!_exiting && e.CloseReason == CloseReason.UserClosing)
        {
            if (!AppSettings.AskedClose)
            {
                // 第一次閂：問想閂定縮去系統匣（之後喺「設定」改）
                var r = MessageBox.Show(this,
                    Lang.T("閂視窗時要點做？\n\n「是」：最少化至系統匣（腳本同快捷鍵繼續用得）\n「否」：關閉程式\n\n之後可以喺「設定」改。"),
                    Program.AppName, MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question);
                if (r == DialogResult.Cancel) { e.Cancel = true; return; }
                AppSettings.Tray = r == DialogResult.Yes;
                AppSettings.AskedClose = true;
                AppSettings.Save();
                _trayBox?.Invoke(AppSettings.Tray);
            }
            if (AppSettings.Tray)
            {
                e.Cancel = true;
                HideToTray(tip: !_trayTipShown);
                _trayTipShown = true;
                return;
            }
        }
        if (_tray != null) { _tray.Visible = false; _tray.Dispose(); _tray = null; }
        base.OnFormClosing(e);
    }

    private bool _trayTipShown;
    private Action<bool>? _trayBox; // 設定頁個剔格（第一次問完同步）

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        // 開機自動啟動：有開「系統匣」就直接收埋，冇就最少化
        if (_startup)
        {
            _minTipShown = true;   // 開機自動啟動唔使彈提示
            if (AppSettings.Tray) HideToTray(tip: false);
            else WindowState = FormWindowState.Minimized;
        }
        // 由檔案總管開 PDF 而啟動：工具箱直接收入系統匣（右下角），淨係開 PDF 視窗
        else if (Program.ForDoc)
        {
            HideToTray(tip: false);
            _docHidden = true;
        }
        // 系統匣圖示：設定咗「一直顯示」就開程式即刻出現
        SyncTray();
        // 開程式自動檢查更新（冇網 / 冇新版就唔出聲）
        _ = Updater.CheckAsync(this, silent: true);
        // Steam 版：裝返訂閱咗嘅工作坊作品
        if (SteamHub.Ready)
        {
            BeginInvoke(SteamHub.SyncSubscribed);
            foreach (var id in new[] { Extensions.Scripts, Extensions.GameServer, Extensions.Perf, Extensions.Convert })
                if (Extensions.IsInstalled(id)) SteamHub.ToolInstalled(id);
        }
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        DarkTheme.DarkTitleBar(this);
        // 叫 Windows 重新計外框（拎走預設標題列）
        SetWindowPos(Handle, 0, 0, 0, 0, 0, 0x0002 | 0x0001 | 0x0004 | 0x0020 /*NOMOVE|NOSIZE|NOZORDER|FRAMECHANGED*/);
    }

    // ---------- 拎走 Windows 預設標題列，但保留邊框拉大細、陰影、貼邊分割畫面 ----------
    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct RECT { public int Left, Top, Right, Bottom; }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct NCCALCSIZE_PARAMS { public RECT R0, R1, R2; public nint Pos; }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool SetWindowPos(nint h, nint after, int x, int y, int cx, int cy, uint flags);
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool IsZoomed(nint h);
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int i);

    protected override void WndProc(ref Message m)
    {
        const int WM_NCCALCSIZE = 0x0083;
        if (m.Msg == WM_NCCALCSIZE && m.WParam != 0)
        {
            // 先等 Windows 計好左右下嘅（隱形）拉大細邊框，再將頂部改返去視窗最頂 = 冇標題列
            var p = System.Runtime.InteropServices.Marshal.PtrToStructure<NCCALCSIZE_PARAMS>(m.LParam);
            int top = p.R0.Top;
            base.WndProc(ref m);
            p = System.Runtime.InteropServices.Marshal.PtrToStructure<NCCALCSIZE_PARAMS>(m.LParam);
            // 最大化時視窗會超出螢幕少少，頂部要縮返入嚟
            p.R0.Top = top + (IsZoomed(Handle) ? GetSystemMetrics(33 /*SM_CYSIZEFRAME*/) + GetSystemMetrics(92 /*SM_CXPADDEDBORDER*/) : 0);
            System.Runtime.InteropServices.Marshal.StructureToPtr(p, m.LParam, false);
            m.Result = 0;
            return;
        }
        base.WndProc(ref m);
        // 最少化（WM_SIZE + SIZE_MINIMIZED）：設定咗「最少化時收入系統匣」就收埋，只留右下角圖示
        if (m.Msg == 0x0005 && m.WParam == 1 && AppSettings.MinToTray && !_exiting && IsHandleCreated)
            BeginInvoke(() => { if (Visible && WindowState == FormWindowState.Minimized) { HideToTray(tip: !_minTipShown && !_trayTipShown); _minTipShown = true; } });
    }


    /// <summary>換主題（light / dark / mod:插件/主題）：記低，再重新啟動程式。</summary>
    internal void SwitchTheme(string id)
    {
        if (MessageBox.Show(this, Lang.T("切換主題需要重新啟動程式，運行中嘅腳本會停止。而家重新啟動？"), Program.AppName,
                MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
        ThemeStore.SetCurrent(id);
        try
        {
            string exe = Environment.ProcessPath ?? Application.ExecutablePath;
            Process.Start(new ProcessStartInfo(exe, "--restart") { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(exe) ?? "" });
        }
        catch (Exception ex) { AppPaths.LogError("重新啟動", ex); }
        Application.Exit();
    }

    /// <summary>換語言：記低，再重新啟動程式（介面全部重新整過）。</summary>
    private void SwitchLanguage(Language l)
    {
        if (l == Lang.Current) return;
        if (MessageBox.Show(this, Lang.T("切換語言需要重新啟動程式，運行中嘅腳本會停止。而家重新啟動？"), Program.AppName,
                MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
        Lang.Save(l);
        try
        {
            string exe = Environment.ProcessPath ?? Application.ExecutablePath;
            Process.Start(new ProcessStartInfo(exe, "--restart") { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(exe) ?? "" });
        }
        catch (Exception ex) { AppPaths.LogError("重新啟動", ex); }
        Application.Exit();
    }

    private void AddPage(string name, Func<Control> build, string key, string? ext = null)
    {
        var nav = new NavItem(name);
        (nav.Glyph, nav.Hue) = Extensions.Look(ext ?? key);
        nav.Pinned = PinnedKeys.Contains(key);
        nav.Compact = _sidebar.Width < SideWide;
        _navTip.SetToolTip(nav, name);   // 摺起咗先會顯示（_navTip.Active）
        int index = _pages.Count;
        nav.SetBounds(0, index * Ui.S(44), _sidebar.Width, Ui.S(40));
        nav.Anchor = AnchorStyles.Left | AnchorStyles.Right | AnchorStyles.Top;
        nav.Click += (_, _) =>
        {
            if (_navNoClick) { _navNoClick = false; return; }
            Show(index);
        };
        // 拖住上下搬 = 自己排次序
        nav.MouseDown += (_, e) =>
        {
            if (e.Button != MouseButtons.Left || IsFixed(index)) return; // 首頁 / 工具庫 / 設定 固定位置
            _dragNav = index;
            _dragY = e.Y;
            _dragging = false;
        };
        nav.MouseMove += (_, e) =>
        {
            if (_dragNav != index || Control.MouseButtons != MouseButtons.Left) return;
            if (!_dragging)
            {
                if (Math.Abs(e.Y - _dragY) < Ui.S(6)) return;
                _dragging = true;
                nav.BringToFront();
                nav.Cursor = Cursors.SizeNS;
            }
            var vis = VisibleOrder();
            int minTop = -_navOffset + FixedTop * _step, maxTop = -_navOffset + (FixedTop + vis.Count - 1) * _step;
            nav.Top = Math.Max(minTop, Math.Min(maxTop, nav.Top + e.Y - _dragY));
            PreviewDrag(index, nav.Top + nav.Height / 2);
        };
        nav.MouseUp += (_, _) =>
        {
            if (_dragNav == index && _dragging)
            {
                CommitDrag(index, nav.Top + nav.Height / 2);
                nav.Cursor = Cursors.Hand;
                _navNoClick = true;
                // 部分情況 Click 唔會跟住嚟：之後清返個旗
                BeginInvoke(() => _navNoClick = false);
            }
            _dragNav = -1;
            _dragging = false;
        };
        nav.MouseClick += (_, e) =>
        {
            if (e.Button == MouseButtons.Right) ShowNavMenu(index, nav, e.Location);
        };
        nav.MouseWheel += (_, e) => ScrollNav(e.Delta);
        _navHost.Controls.Add(nav);
        _pages.Add((nav, build, null));
        _pageKeys.Add((key, ext));
        _order.Add(index);
    }

    // ---------- 側欄排序（存喺 data\nav_order.txt）----------
    private readonly System.Collections.Generic.List<int> _order = new();
    private int _dragNav = -1, _dragY;
    private bool _dragging, _navNoClick;

    private static string NavOrderFile => Path.Combine(AppPaths.Data, "nav_order.txt");

    private void LoadNavOrder()
    {
        try
        {
            if (!File.Exists(NavOrderFile)) return;
            var order = new System.Collections.Generic.List<int>();
            foreach (var l in File.ReadAllLines(NavOrderFile))
            {
                int i = _pageKeys.FindIndex(k => k.Key == l.Trim());
                if (i >= 0 && !order.Contains(i)) order.Add(i);
            }
            // 新版本加咗嘅頁：放喺佢預設前一頁後面
            for (int i = 0; i < _pages.Count; i++)
            {
                if (order.Contains(i)) continue;
                int at = i == 0 ? 0 : order.IndexOf(i - 1) + 1;
                order.Insert(Math.Max(0, Math.Min(at, order.Count)), i);
            }
            _order.Clear();
            _order.AddRange(order);
        }
        catch (Exception ex) { AppPaths.LogError("讀側欄排序", ex); }
    }

    private void SaveNavOrder()
    {
        try
        {
            Directory.CreateDirectory(AppPaths.Data);
            File.WriteAllLines(NavOrderFile, _order.Select(i => _pageKeys[i].Key));
        }
        catch (Exception ex) { AppPaths.LogError("儲存側欄排序", ex); }
    }

    // 首頁唔喺側欄顯示（撳左上角程式名返首頁）；工具庫、設定固定喺最底（唔可以拖 / 改次序）
    private static readonly string[] FixedTopKeys = { };
    private static readonly string[] FixedBottomKeys = { "extensions", "settings" };
    private static readonly string[] HiddenNavKeys = { "ai", "home", "schedules" };   // 首頁唔顯示；「新對話」放喺側欄最上面
    private bool IsFixed(int i) => HiddenNavKeys.Contains(_pageKeys[i].Key) || FixedTopKeys.Contains(_pageKeys[i].Key) || FixedBottomKeys.Contains(_pageKeys[i].Key);
    private int FixedTop => FixedTopKeys.Count(k => _pageKeys.Any(p => p.Key == k));

    /// <summary>可以排次序嘅項目（已安裝、唔係固定位置）。</summary>
    private System.Collections.Generic.List<int> VisibleOrder() => _order.Where(i => PageVisible(i) && !IsFixed(i)).ToList();

    /// <summary>側欄實際顯示次序：可排序嘅工具 → 工具庫 → 設定（首頁唔顯示）。</summary>
    private System.Collections.Generic.List<int> DisplayOrder()
    {
        int Find(string k) => _pageKeys.FindIndex(p => p.Key == k);
        var list = FixedTopKeys.Select(Find).Where(i => i >= 0).ToList();
        // 「所有工具」摺埋咗：淨係留而家開緊嗰個工具
        list.AddRange(_toolsOpen ? VisibleOrder() : VisibleOrder().Where(i => i == _current || IsPinnedNav(i)));
        if (_sidebar.Width < SideWide) list.Add(Find("settings"));
        return list.Where(PageVisible).ToList();
    }

    /// <summary>拖緊：其他項讓位。</summary>
    private void PreviewDrag(int dragged, int centerY)
    {
        var vis = VisibleOrder();
        vis.Remove(dragged);
        int slot = Math.Max(0, Math.Min(vis.Count, (centerY + _navOffset) / _step - FixedTop));
        int y = -_navOffset + FixedTop * _step;
        for (int k = 0; k < vis.Count; k++)
        {
            if (k == slot) y += _step;
            var n = _pages[vis[k]].Nav;
            if (n.Top != y) n.Top = y;
            y += _step;
        }
    }

    private void CommitDrag(int dragged, int centerY)
    {
        var vis = VisibleOrder();
        vis.Remove(dragged);
        int slot = Math.Max(0, Math.Min(vis.Count, (centerY + _navOffset) / _step - FixedTop));
        MoveNav(dragged, slot < vis.Count ? vis[slot] : -1, slot >= vis.Count && vis.Count > 0 ? vis[^1] : -1);
    }

    /// <summary>將 page 搬去 before 前面（或者 after 後面）。</summary>
    private void MoveNav(int page, int before, int after)
    {
        _order.Remove(page);
        if (before >= 0) _order.Insert(_order.IndexOf(before), page);
        else if (after >= 0) _order.Insert(_order.IndexOf(after) + 1, page);
        else _order.Add(page);
        SaveNavOrder();
        LayoutNav();
    }

    private void ShowNavMenu(int index, Control nav, Point at)
    {
        if (IsFixed(index)) return; // 固定位置：冇排序選單
        var vis = VisibleOrder();
        int pos = vis.IndexOf(index);
        var menu = new ContextMenuStrip();
        try { menu.Renderer = DarkTheme.MenuRenderer(); } catch { }
        menu.BackColor = Ui.CardHi;
        menu.ForeColor = Ui.Text;
        ToolStripMenuItem Item(string text, bool enabled, Action act)
        {
            var it = new ToolStripMenuItem(text) { Enabled = enabled, ForeColor = Ui.Text };
            it.Click += (_, _) => act();
            menu.Items.Add(it);
            return it;
        }
        Item(IsPinnedNav(index) ? Lang.T("取消釘選") : Lang.T("釘選"), true, () => TogglePin(index));
        menu.Items.Add(new ToolStripSeparator());
        Item(Lang.T("上移"), pos > 0, () => MoveNav(index, vis[pos - 1], -1));
        Item(Lang.T("下移"), pos >= 0 && pos < vis.Count - 1, () => MoveNav(index, -1, vis[pos + 1]));
        menu.Items.Add(new ToolStripSeparator());
        Item(Lang.T("重設排序"), true, () =>
        {
            _order.Clear();
            for (int i = 0; i < _pages.Count; i++) _order.Add(i);
            try { File.Delete(NavOrderFile); } catch { }
            LayoutNav();
        });
        var hint = new ToolStripMenuItem(Lang.T("（亦可以直接拖住上下搬）")) { Enabled = false };
        menu.Items.Add(hint);
        menu.Closed += (_, _) => BeginInvoke(() => menu.Dispose());
        menu.Show(nav, at);
    }

    private bool PageVisible(int i)
    {
        string key = _pageKeys[i].Key;
        if (key.StartsWith("plugin:"))
            return Extensions.IsInstalled(Extensions.Plugins) && Plugins.PluginStore.IsPinned(key[7..]);
        return _pageKeys[i].Ext is not { } e || Extensions.IsInstalled(e);
    }

    /// <summary>第一次開程式：等主視窗出咗先問點用 AI。</summary>
    private async System.Threading.Tasks.Task AskAiAsync()
    {
        await System.Threading.Tasks.Task.Delay(1500);
        if (IsDisposed || !Visible || WindowState == FormWindowState.Minimized || !Ai.AiWelcomeDialog.ShouldAsk) return;
        Ai.AiWelcomeDialog.Choice c;
        using (var dlg = new Ai.AiWelcomeDialog()) { dlg.ShowDialog(this); c = dlg.Result; }
        Ai.AiWelcomeDialog.MarkAsked();
        if (c == Ai.AiWelcomeDialog.Choice.Later) return;
        ShowKey("ai");
        await System.Threading.Tasks.Task.Delay(100);
        if (Ai.AiPage.Instance is not { } page) return;
        if (c == Ai.AiWelcomeDialog.Choice.Local) page.OpenLocalSetup();
        else page.OpenAccounts();
    }

    // ---------- 插件頁（插件工房「加到左側工具欄」）----------
    private void AddPluginPage(string id)
    {
        string name = id, icon = "🧩";
        try { var m = Plugins.PluginStore.Load(id); name = m.Name; icon = m.Icon; } catch { }
        AddPage(name, () => new Plugins.PluginSidePage(id), "plugin:" + id);
        var nav = _pages[^1].Nav;
        nav.Glyph = icon;
        nav.Hue = Ui.Accent2;
    }

    /// <summary>插件加咗 / 移除 / 改咗名：更新側欄。</summary>
    private void SyncPluginPages()
    {
        foreach (var id in Plugins.PluginStore.Pinned)
            if (!_pageKeys.Any(k => k.Key == "plugin:" + id)) AddPluginPage(id);
        for (int i = 0; i < _pages.Count; i++)
        {
            string key = _pageKeys[i].Key;
            if (!key.StartsWith("plugin:")) continue;
            var p = _pages[i];
            if (!PageVisible(i))
            {
                // 移除咗：停埋個插件
                if (p.Page != null)
                {
                    if (_current == i) Show(0);
                    _content.Controls.Remove(p.Page);
                    p.Page.Dispose();
                    _pages[i] = (p.Nav, p.Build, null);
                }
                continue;
            }
            try
            {
                var m = Plugins.PluginStore.Load(key[7..]);
                if (p.Nav.Text != m.Name || p.Nav.Glyph != m.Icon) { p.Nav.Text = m.Name; p.Nav.Glyph = m.Icon; p.Nav.Invalidate(); }
            }
            catch { }
            if (p.Page == null) EnsureBuilt(i); // 啱啱加：即刻開始運行
        }
        LayoutNav();
    }

    /// <summary>側欄：跟用家排嘅次序，淨係顯示已安裝嘅擴充工具。</summary>
    /// <summary>側欄項目：太多就逐格縮細少少，再唔夠位就可以用滑鼠滾輪捲。</summary>
    private void LayoutNav()
    {
        if (_pages.Count == 0) return;
        var shown = DisplayOrder();
        int n = shown.Count, avail = _navHost.Height;
        _step = n == 0 ? Ui.S(44) : Math.Clamp(avail / n, Ui.S(34), Ui.S(44));
        int total = n * _step;
        _navOffset = Math.Clamp(_navOffset, 0, Math.Max(0, total - avail));
        bool overflow = total > avail;
        int w = _navHost.Width - (overflow ? Ui.S(6) : 0);
        int y = -_navOffset;
        for (int i = 0; i < _pages.Count; i++)
            if (!TopKeys.Contains(_pageKeys[i].Key) && _pages[i].Nav != _moreNav) _pages[i].Nav.Visible = shown.Contains(i);
        foreach (int i in shown)
        {
            _pages[i].Nav.SetBounds(0, y, w, _step - Ui.S(4));
            y += _step;
        }
        _navHost.SetScroll(overflow ? _navOffset : -1, total, avail);
        // 而家顯示緊嘅頁被移除咗：返去首頁
        if (_current >= 0 && !PageVisible(_current)) Show(0);
    }

    private void ScrollNav(int delta)
    {
        int before = _navOffset;
        _navOffset -= Math.Sign(delta) * _step;
        LayoutNav();
        if (before != _navOffset) _navHost.Invalidate();
    }

    private void EnsureBuilt(int i)
    {
        if (_pages[i].Page != null) return;
        int cur = _current;
        Show(i);
        if (cur >= 0 && cur != i) { _current = -1; Show(cur); }
    }

    /// <summary>某個工具（擴充工具代號）嘅頁面根控件（AI 用嚟讀介面）；未整就整。</summary>
    internal Control? ToolRoot(string ext)
    {
        int i = _pageKeys.FindIndex(k => string.Equals(k.Ext, ext, StringComparison.OrdinalIgnoreCase) || k.Key == ext);
        return i >= 0 ? EnsurePage(i)?.Page : null;
    }

    /// <summary>AI 回覆入面撳「打開工具」：跳去嗰個工具（擴充工具代號）嘅頁。</summary>
    internal void OpenTool(string ext)
    {
        // 「scripts/腳本資料夾」：打開工具之後再打開嗰樣嘢
        string? item = null;
        int slash = ext.IndexOf('/');
        if (slash > 0) { item = Uri.UnescapeDataString(ext[(slash + 1)..]); ext = ext[..slash]; }
        int i = _pageKeys.FindIndex(k => string.Equals(k.Ext, ext, StringComparison.OrdinalIgnoreCase) || k.Key == ext);
        if (i < 0 || !PageVisible(i)) return;
        Show(i);
        if (item != null && ext == Extensions.Scripts) Scripts.ScriptsPage.Instance?.OpenFolder(item);
    }

    /// <summary>用 key 跳去某一頁（首頁「前往」用）。</summary>
    internal void ShowKey(string key)
    {
        if (key == "library") // 腳本庫喺「我的腳本」入面
        {
            ShowKey("scripts");
            Scripts.ScriptsPage.Instance?.OpenLibrary();
            return;
        }
        int i = _pageKeys.FindIndex(k => k.Key == key);
        if (i >= 0) Show(i);
    }

    private void Show(int index)
    {
        if (index == _current) return;
        var p = EnsurePage(index)!.Value;
        for (int i = 0; i < _pages.Count; i++)
        {
            _pages[i].Nav.Active = i == index;
            if (_pages[i].Page != null) _pages[i].Page!.Visible = i == index;
        }
        _current = index;
        _bottomLinks?.Invoke();
        ApplySidebar();   // 入 / 離開文書工具：開住文件就自動摺起
        if (!_toolsOpen) _placeSide?.Invoke();   // 「所有工具」摺埋：而家開緊嘅工具要顯示
        try { PageShown?.Invoke(_pageKeys[index].Key); } catch (Exception ex) { AppPaths.LogError("插件 page 事件", ex); }
    }

    /// <summary>
    /// 移除工具（揀咗刪資料）：閂咗屬於呢個工具嘅頁（下次打開會重新整過），
    /// 咁 WebView 先會放開資料夾，資料先刪得到。
    /// </summary>
    internal void UnloadPages(string ext)
    {
        for (int i = 0; i < _pages.Count; i++)
        {
            if (_pageKeys[i].Ext != ext || _pages[i].Page is not { } pg) continue;
            if (_current == i) _current = -1;
            try { _content.Controls.Remove(pg); pg.Dispose(); } catch (Exception ex) { AppPaths.LogError("閂頁 " + ext, ex); }
            _pages[i] = (_pages[i].Nav, _pages[i].Build, null);
        }
    }

    /// <summary>未起過嘅頁面就起佢（隱藏住），唔會切換過去。</summary>
    private (NavItem Nav, Func<Control> Build, Control? Page)? EnsurePage(int index)
    {
        if (index < 0 || index >= _pages.Count) return null;
        var p = _pages[index];
        if (p.Page == null)
        {
            Control page;
            try { page = p.Build(); }
            catch (Exception ex)
            {
                AppPaths.LogError("Build page " + p.Nav.Text, ex);
                page = new Label { Text = Lang.T("載入失敗：") + ex.Message, ForeColor = Ui.Danger, Dock = DockStyle.Fill, Padding = new Padding(Ui.S(24)) };
            }
            page.Dock = DockStyle.Fill;
            page.Visible = false;
            _pages[index] = (p.Nav, p.Build, page); // 先記低再加入：插件喺 ControlAdded 已經認得 @key
            _content.Controls.Add(page);
            p = _pages[index];
        }
        return p;
    }

    /// <summary>首頁：簡單介紹各個功能，撳「前往」直接跳去。</summary>
    /// <summary>首頁：歡迎橫額 + 已安裝工具一格格 + 小貼士。</summary>
    private Control BuildHomePage() => new HomePage(k => BeginInvoke(() => ShowKey(k)));

    private CardPanel Feature(string name, string key, string? ext, string text)
    {
        var card = new CardPanel { Title = name };
        var go = new FancyButton { Text = Lang.T("前往 →"), Kind = BtnKind.Primary, Font = Ui.F(9.75f, FontStyle.Bold) };
        go.Size = new Size(Ui.S(96), Ui.S(34));
        // 未安裝嘅擴充工具：帶去「擴充工具」頁安裝
        go.Click += (_, _) => BeginInvoke(() => ShowKey(ext != null && !Extensions.IsInstalled(ext) ? "extensions" : key));
        card.SetContent(new WrapText(text, go));
        return card;
    }

    private Control BuildAboutPage()
    {
        var stack = new CardStack();

        // ---- 設定 ----
        var set = new CardPanel { Title = Lang.T("設定") };
        var flow = new FlowLayoutPanel { AutoSize = true, BackColor = Ui.Card, FlowDirection = FlowDirection.TopDown, WrapContents = false };
        CheckBox Box(string text, bool value, Action<bool> changed)
        {
            var cb = new CheckBox { Text = text, Checked = value, AutoSize = true, ForeColor = Ui.Text, BackColor = Ui.Card, Font = Ui.F(10f), Margin = new Padding(0, Ui.S(4), 0, Ui.S(8)) };
            cb.CheckedChanged += (_, _) => changed(cb.Checked);
            flow.Controls.Add(cb);
            return cb;
        }
        var auto = Box(Lang.T("開機時啟動"), AutoStart.Enabled, v =>
        {
            if (!AutoStart.Set(v)) MessageBox.Show(this, Lang.T("設定唔到開機啟動。"), Program.AppName, MessageBoxButtons.OK, MessageBoxIcon.Warning);
        });
        var tray = Box(Lang.T("關閉時最少化至系統匣"), AppSettings.Tray, v =>
        {
            AppSettings.Tray = v;
            AppSettings.AskedClose = true;
            AppSettings.Save();
        });
        _trayBox = v => { if (!tray.IsDisposed) tray.Checked = v; };
        Box(Lang.T("一直喺系統匣（右下角）顯示圖示"), AppSettings.TrayIcon, v =>
        {
            AppSettings.TrayIcon = v;
            AppSettings.Save();
            SyncTray();
        });
        Box(Lang.T("最少化時收入系統匣"), AppSettings.MinToTray, v =>
        {
            AppSettings.MinToTray = v;
            AppSettings.Save();
        });
        set.SetContent(flow);
        stack.AddRow(set);

        // ---- VPN（成個工具箱經 VPN 連線）----
        stack.AddRow(MultiTool.Net.VpnUi.Card(this));

        // ---- 通知（我的腳本：完成 / 出錯 / 通知步驟）----
        var notify = new CardPanel
        {
            Title = Lang.T("通知"),
            Hint = Lang.T("我的腳本嘅「通知」步驟同「完成 / 出錯時通知」會彈 Windows 通知；填咗 Discord webhook 就可以同時發去 Discord（頻道設定 → 整合 → Webhook → 複製網址）。")
        };
        var hookBox = new TextBox { Text = Scripts.Notifier.DiscordUrl, PlaceholderText = "https://discord.com/api/webhooks/…", UseSystemPasswordChar = Scripts.Notifier.DiscordUrl.Length > 0 };
        var hookHost = new InputHost(hookBox, Ui.S(420));
        var hookStatus = Ui.Text_("", Ui.TextFaint, Ui.F(9f), new Padding(0, Ui.S(9), 0, 0));
        hookBox.Enter += (_, _) => hookBox.UseSystemPasswordChar = false;
        hookBox.Leave += (_, _) =>
        {
            var v = hookBox.Text.Trim();
            if (v.Length > 0 && !Scripts.Notifier.ValidUrl(v)) { hookStatus.Text = Lang.T("網址唔啱：要係 https://discord.com/api/webhooks/… 開頭"); hookStatus.ForeColor = Ui.Danger; return; }
            Scripts.Notifier.DiscordUrl = v;
            hookStatus.Text = v.Length > 0 ? Lang.T("已儲存") : "";
            hookStatus.ForeColor = Ui.Success;
            hookBox.UseSystemPasswordChar = v.Length > 0;
        };
        var hookTest = new FancyButton { Text = Lang.T("試發"), Kind = BtnKind.Default };
        hookTest.Size = new Size(Math.Max(Ui.S(72), hookTest.GetPreferredSize(Size.Empty).Width), Ui.S(34));
        hookTest.Click += async (_, _) =>
        {
            var v = hookBox.Text.Trim();
            Scripts.Notifier.Send(Program.AppName, Lang.T("測試通知"), toast: true, discord: false);
            if (v.Length == 0) { hookStatus.Text = Lang.T("已彈 Windows 通知（未填 Discord）"); hookStatus.ForeColor = Ui.TextFaint; return; }
            hookTest.Enabled = false;
            hookStatus.Text = Lang.T("發緊…"); hookStatus.ForeColor = Ui.TextFaint;
            var err = await Scripts.Notifier.SendDiscordAsync(Program.AppName, Lang.T("測試通知"), v);
            hookTest.Enabled = true;
            if (err == null) { Scripts.Notifier.DiscordUrl = v; hookStatus.Text = Lang.T("已發送，Discord 應該收到"); hookStatus.ForeColor = Ui.Success; }
            else { hookStatus.Text = Lang.T("發送失敗：") + err; hookStatus.ForeColor = Ui.Danger; }
        };
        var hookRow = new FlowLayoutPanel { AutoSize = true, BackColor = Ui.Card, WrapContents = true };
        hookRow.Controls.Add(Ui.Text_(Lang.T("Discord webhook"), Ui.TextDim, Ui.F(9.75f), new Padding(0, Ui.S(9), Ui.S(10), 0)));
        hookHost.Margin = new Padding(0, 0, Ui.S(10), 0);
        hookRow.Controls.Add(hookHost);
        hookTest.Margin = new Padding(0, 0, Ui.S(10), 0);
        hookRow.Controls.Add(hookTest);
        hookRow.Controls.Add(hookStatus);
        notify.SetContent(hookRow);
        stack.AddRow(notify);

        // ---- 備份及還原 ----
        var backup = new CardPanel
        {
            Title = Lang.T("備份及還原"),
            Hint = Lang.T("將我的腳本、各工具設定同快捷鍵打包做一個 zip，換電腦或者重裝都可以還原。唔包下載返嚟嘅工具（ffmpeg 等）、AI 模型、遊戲伺服器同大過 50 MB 嘅檔案。")
        };
        var bRow = new FlowLayoutPanel { AutoSize = true, BackColor = Ui.Card, WrapContents = true };
        var exp = new FancyButton { Text = Lang.T("匯出備份…"), Kind = BtnKind.Primary };
        exp.Size = exp.GetPreferredSize(Size.Empty);
        exp.Click += async (_, _) => { exp.Enabled = false; try { await DataBackup.ExportAsync(this); } finally { exp.Enabled = true; } };
        var imp = new FancyButton { Text = Lang.T("由備份還原…"), Kind = BtnKind.Default };
        imp.Size = imp.GetPreferredSize(Size.Empty);
        imp.Click += async (_, _) => { imp.Enabled = false; try { await DataBackup.ImportAsync(this); } finally { if (!imp.IsDisposed) imp.Enabled = true; } };
        bRow.Controls.Add(exp);
        bRow.Controls.Add(imp);
        backup.SetContent(bRow);
        stack.AddRow(backup);


        var card = new CardPanel { Title = Program.AppName + " " + Program.Version, Hint = Program.IsSteam ? Lang.T("設定同圖片全部存喺 AppData 入面嘅 data 資料夾，Steam 雲端會同步你嘅腳本。") : Lang.T("設定同圖片全部存喺 exe 隔籬嘅 data 資料夾。") };
        Plugins.ModEngine.Protect(card); // 程式名同版本號：插件唔准改
        var row = new FlowLayoutPanel { AutoSize = true, BackColor = Ui.Card, WrapContents = false };
        var update = new FancyButton { Text = Lang.T("檢查更新"), Kind = BtnKind.Primary };
        update.Size = update.GetPreferredSize(Size.Empty);
        update.Click += (_, _) => _ = Updater.CheckAsync(this, silent: false);
        if (!Program.IsSteam) row.Controls.Add(update);
        var gh = new FancyButton { Text = "GitHub", Kind = BtnKind.Default };
        gh.Size = gh.GetPreferredSize(Size.Empty);
        gh.Click += (_, _) =>
        {
            try { Process.Start(new ProcessStartInfo(Updater.RepoUrl) { UseShellExecute = true }); }
            catch (Exception ex) { MessageBox.Show(ex.Message, Program.AppName); }
        };
        if (!Program.IsSteam) row.Controls.Add(gh);
        var open = new FancyButton { Text = Lang.T("開啟 data 資料夾"), Kind = BtnKind.Default };
        open.Size = open.GetPreferredSize(Size.Empty);
        open.Click += (_, _) =>
        {
            try
            {
                Directory.CreateDirectory(AppPaths.Data);
                Process.Start(new ProcessStartInfo("explorer.exe", "\"" + AppPaths.Data + "\"") { UseShellExecute = true });
            }
            catch (Exception ex) { MessageBox.Show(ex.Message, Program.AppName); }
        };
        row.Controls.Add(open);
        // 聯絡開發者（Jeff 指定：寫 Jeff + 工作電郵）
        var mail = new FancyButton { Text = Lang.T("✉ 聯絡 Jeff"), Kind = BtnKind.Default };
        mail.Size = mail.GetPreferredSize(Size.Empty);
        mail.Click += (_, _) =>
        {
            try { Process.Start(new ProcessStartInfo("mailto:" + Program.ContactEmail + "?subject=Rabi%20Toolkit") { UseShellExecute = true }); }
            catch
            {
                try { Clipboard.SetText(Program.ContactEmail); Tools.Toast.Show(Lang.F("已複製電郵：{0}", Program.ContactEmail), Ui.Success, 2500); } catch { }
            }
        };
        new ToolTip().SetToolTip(mail, Program.ContactEmail);
        // 回報問題：寫低發生咩事，連埋系統資料同錯誤紀錄寄俾開發者
        var report = new FancyButton { Text = Lang.T("🐞 回報問題 / 功能建議"), Kind = BtnKind.Primary };
        report.Size = report.GetPreferredSize(Size.Empty);
        report.Click += (_, _) => { using var d = new ReportDialog(); d.ShowDialog(this); };
        row.Controls.Add(report);
        row.Controls.Add(mail);
        card.SetContent(new WrapText(Lang.F("問題、建議或者錯誤回報：Jeff（{0}）", Program.ContactEmail), row));
        stack.AddRow(card);

        var lic = new CardPanel { Title = Lang.T("授權") };
        // 介面唔顯示開發者名；Steam 版係收費商業軟件，唔再寫 PolyForm（免費分享 / 禁止商業用途）
        lic.SetContent(new WrapText(Program.IsSteam
            ? "© Rabi Toolkit. " + Lang.T("版權所有。使用本軟件受 Steam 訂戶協議約束。")
            : "© Rabi Toolkit" + Lang.T("。本軟件按 PolyForm Noncommercial License 1.0.0 授權：") +
              Lang.T("可以免費使用、修改同分享，但禁止轉售或任何商業用途。\n") +
              "https://polyformproject.org/licenses/noncommercial/1.0.0"));
        stack.AddRow(lic);
        return stack;
    }
}

/// <summary>程式設定（data\\settings.txt）。</summary>
internal static class AppSettings
{
    private static string File_ => Path.Combine(AppPaths.Data, "settings.txt");
    public static bool Tray;
    public static bool AskedClose;
    /// <summary>程式開住時一直喺系統匣（右下角）顯示圖示；預設開。</summary>
    public static bool TrayIcon = true;
    /// <summary>撳「最少化」時收埋入系統匣（工作列唔顯示）；預設關。</summary>
    public static bool MinToTray;

    static AppSettings()
    {
        try
        {
            if (!File.Exists(File_)) return;
            foreach (var line in File.ReadAllLines(File_))
            {
                if (line == "tray=1") Tray = true;
                if (line == "asked=1") AskedClose = true;
                if (line == "trayicon=0") TrayIcon = false;
                if (line == "mintray=1") MinToTray = true;
            }
        }
        catch { }
    }

    public static void Save()
    {
        try
        {
            Directory.CreateDirectory(AppPaths.Data);
            // 同一個檔仲有其他設定（例如介面語言 lang=）：保留返，淨係改自己嗰幾行
            string[] mine = { "tray=", "asked=", "trayicon=", "mintray=" };
            var keep = File.Exists(File_) ? File.ReadAllLines(File_).Where(l => !mine.Any(l.StartsWith)).ToList() : new System.Collections.Generic.List<string>();
            keep.AddRange(new[] { "tray=" + (Tray ? "1" : "0"), "asked=" + (AskedClose ? "1" : "0"), "trayicon=" + (TrayIcon ? "1" : "0"), "mintray=" + (MinToTray ? "1" : "0") });
            File.WriteAllLines(File_, keep);
        }
        catch { }
    }
}

/// <summary>開機啟動（目前用戶嘅 Run 登錄機碼，唔使管理員）。</summary>
internal static class AutoStart
{
    private const string Key = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string Name = Program.FileName, OldName = "MultiTool";
    private static string Exe => Environment.ProcessPath ?? Application.ExecutablePath;

    /// <summary>舊版用「MultiTool」做登錄名：改做新名，順便更新 exe 路徑；exe 搬咗位都會跟住改。</summary>
    public static void Migrate()
    {
        try
        {
            using var k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(Key, true);
            if (k == null) return;
            if (k.GetValue(OldName) is string)
            {
                k.DeleteValue(OldName, false);
                k.SetValue(Name, $"\"{Exe}\" --startup");
                return;
            }
            // exe 搬咗位（例如 Build\Normal）：舊路徑已經冇檔案就改做而家嘅位置
            if (k.GetValue(Name) is string v && !v.Contains(Exe, StringComparison.OrdinalIgnoreCase))
            {
                string old = v.Trim().StartsWith("\"") ? v.Trim()[1..].Split('"')[0] : v.Split(" --")[0].Trim();
                if (!File.Exists(old)) k.SetValue(Name, $"\"{Exe}\" --startup");
            }
        }
        catch { }
    }

    public static bool Enabled
    {
        get
        {
            try
            {
                using var k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(Key);
                return k?.GetValue(Name) is string v && v.Contains(Exe, StringComparison.OrdinalIgnoreCase);
            }
            catch { return false; }
        }
    }

    public static bool Set(bool on)
    {
        try
        {
            using var k = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(Key);
            if (on) k.SetValue(Name, $"\"{Exe}\" --startup");
            else k.DeleteValue(Name, false);
            return true;
        }
        catch (Exception ex) { AppPaths.LogError("開機啟動", ex); return false; }
    }
}

/// <summary>會自動換行嘅文字（可以喺右下角放一個掣）。</summary>
internal sealed class WrapText : Control
{
    private readonly Control? _button;

    public WrapText(string text, Control? button = null)
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint |
                 ControlStyles.ResizeRedraw | ControlStyles.SupportsTransparentBackColor, true);
        BackColor = Color.Transparent;
        Text = text;
        Font = Ui.F(10f);
        _button = button;
        if (button != null) Controls.Add(button);
    }

    private const TextFormatFlags Flags = TextFormatFlags.WordBreak | TextFormatFlags.NoPadding | TextFormatFlags.TextBoxControl;

    private int TextH(int width) => TextRenderer.MeasureText(Text, Font, new Size(Math.Max(10, width), 0), Flags).Height;

    public override Size GetPreferredSize(Size proposed)
    {
        int w = proposed.Width > 0 ? proposed.Width : Math.Max(Width, Ui.S(300));
        int h = TextH(w) + (_button != null ? Ui.S(14) + _button.Height : 0);
        return new Size(w, h);
    }

    protected override void OnLayout(LayoutEventArgs e)
    {
        base.OnLayout(e);
        if (_button != null) _button.Location = new Point(0, TextH(ClientSize.Width) + Ui.S(14));
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        TextRenderer.DrawText(e.Graphics, Text, Font, new Rectangle(0, 0, Width, TextH(Width)), Ui.TextDim, Flags);
    }
}

/// <summary>
/// 自己畫嘅標題列：左邊同側欄同色，右邊有最小化 / 最大化 / 關閉；
/// 拖住可以移動視窗，雙擊最大化，最頂幾 px 可以拉高。
/// </summary>
internal sealed class TitleBar : Control
{
    private readonly Form _form;
    private int _sidebarW;
    /// <summary>側欄而家幾闊（摺起 / 展開會變）。</summary>
    public int SidebarW { get => _sidebarW; set { _sidebarW = value; Invalidate(); } }
    private int _hover = -1, _down = -1; // 0 最小化, 1 最大化, 2 關閉

    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern bool ReleaseCapture();
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern nint SendMessage(nint h, int msg, nint w, nint l);

    public TitleBar(Form form, int sidebarWidth)
    {
        _form = form;
        _sidebarW = sidebarWidth;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint |
                 ControlStyles.ResizeRedraw, true);
        Dock = DockStyle.Top;
        Height = Ui.S(34);
        form.Resize += (_, _) => Invalidate();
        // VPN 狀態（右上角「連線至：…」）
        Action onVpn = () => { try { if (IsHandleCreated) BeginInvoke(Invalidate); } catch { } };
        MultiTool.Net.Vpn.Changed += onVpn;
        Disposed += (_, _) => MultiTool.Net.Vpn.Changed -= onVpn;
    }

    /// <summary>VPN 狀態字（冇開 VPN = 空）同顏色。</summary>
    private static (string Text, Color Color) VpnText()
    {
        if (!MultiTool.Net.Vpn.Running) return ("", Color.Empty);
        return MultiTool.Net.Vpn.State switch
        {
            MultiTool.Net.VpnState.Connected => (Lang.T("連線至：") + MultiTool.Net.Vpn.Destination, Ui.Success),
            MultiTool.Net.VpnState.Failed => (Lang.T("VPN 未連接"), Ui.Danger),
            _ => (Lang.T("VPN 連緊…"), Ui.TextDim),
        };
    }

    private Rectangle _vpnRect;

    private int BtnW => Ui.S(46);
    private Rectangle Btn(int i) => new(Width - BtnW * (3 - i), 0, BtnW, Height);

    private int HitButton(Point p)
    {
        for (int i = 0; i < 3; i++) if (Btn(i).Contains(p)) return i;
        if (!_vpnRect.IsEmpty && _vpnRect.Contains(p)) return 3;
        return -1;
    }

    private bool Maximized => _form.WindowState == FormWindowState.Maximized;
    private int TopGrip => Maximized ? 0 : Ui.S(5);

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        Ui.Clear(g, this, Ui.Bg);
        using (var side = new SolidBrush(Ui.Panel)) g.FillRectangle(side, 0, 0, _sidebarW, Height);

        // 最小化掣左邊：VPN 連線至邊度（撳落去打開 VPN 設定）
        var (vt, vc) = VpnText();
        _vpnRect = Rectangle.Empty;
        if (vt.Length > 0)
        {
            var f = Ui.F(9f);
            int tw = TextRenderer.MeasureText(g, vt, f, Size.Empty, TextFormatFlags.NoPadding).Width;
            int dot = Ui.S(7), padX = Ui.S(10), h = Ui.S(24);
            int w = padX + dot + Ui.S(6) + tw + padX;
            _vpnRect = new Rectangle(Btn(0).X - Ui.S(10) - w, (Height - h) / 2, w, h);
            Ui.Smooth(g);
            using (var pp = Ui.Round(_vpnRect, Ui.S(12f)))
            {
                using (var pb = new SolidBrush(_hover == 3 ? Ui.CardHi : Ui.Mix(Ui.Bg, vc, 0.12f))) g.FillPath(pb, pp);
                using (var pen = new Pen(Ui.Alpha(vc, 110), 1f)) g.DrawPath(pen, pp);
            }
            using (var db = new SolidBrush(vc)) g.FillEllipse(db, _vpnRect.X + padX, _vpnRect.Y + (h - dot) / 2, dot, dot);
            TextRenderer.DrawText(g, vt, f, new Rectangle(_vpnRect.X + padX + dot + Ui.S(6), _vpnRect.Y, tw + Ui.S(4), h), Ui.Text,
                TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix);
        }

        for (int i = 0; i < 3; i++)
        {
            var r = Btn(i);
            if (i == _hover)
            {
                var bg = i == 2 ? (_down == 2 ? ControlPaint.Dark(Ui.Danger, 0.1f) : Ui.Danger) : (_down == i ? Ui.BorderHi : Ui.CardHi);
                using var b = new SolidBrush(bg);
                g.FillRectangle(b, r);
            }
            var col = i == _hover && i == 2 ? Color.White : i == _hover ? Ui.Text : Ui.TextDim;
            using var pen = new Pen(col, Math.Max(1f, Ui.S(1f)));
            int cx = r.X + r.Width / 2, cy = r.Y + r.Height / 2, s = Ui.S(5);
            switch (i)
            {
                case 0: // 最小化
                    g.DrawLine(pen, cx - s, cy, cx + s, cy);
                    break;
                case 1: // 最大化 / 還原
                    if (Maximized)
                    {
                        g.DrawRectangle(pen, cx - s, cy - s + Ui.S(2), s * 2 - Ui.S(2), s * 2 - Ui.S(2));
                        g.DrawLine(pen, cx - s + Ui.S(2), cy - s, cx + s, cy - s);
                        g.DrawLine(pen, cx + s, cy - s, cx + s, cy + s - Ui.S(2));
                    }
                    else g.DrawRectangle(pen, cx - s, cy - s, s * 2, s * 2);
                    break;
                case 2: // 關閉
                    var old = g.SmoothingMode;
                    g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                    g.DrawLine(pen, cx - s, cy - s, cx + s, cy + s);
                    g.DrawLine(pen, cx + s, cy - s, cx - s, cy + s);
                    g.SmoothingMode = old;
                    break;
            }
        }
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        int h = HitButton(e.Location);
        if (h != _hover) { _hover = h; Invalidate(); }
        Cursor = h == 3 ? Cursors.Hand : h < 0 && e.Y < TopGrip ? Cursors.SizeNS : Cursors.Default;
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        _hover = _down = -1;
        Invalidate();
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button != MouseButtons.Left) return;
        int h = HitButton(e.Location);
        if (h >= 0) { _down = h; Invalidate(); return; }
        if (e.Clicks >= 2)
        {
            ToggleMax();
            return;
        }
        // 交俾 Windows：拖動 = 移動視窗（支援貼邊分割畫面）；最頂幾 px = 拉高
        const int WM_NCLBUTTONDOWN = 0xA1, HTCAPTION = 2, HTTOP = 12;
        ReleaseCapture();
        SendMessage(_form.Handle, WM_NCLBUTTONDOWN, e.Y < TopGrip ? HTTOP : HTCAPTION, 0);
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        int h = HitButton(e.Location);
        int down = _down;
        _down = -1;
        Invalidate();
        if (h < 0 || h != down) return;
        switch (h)
        {
            case 0: _form.WindowState = FormWindowState.Minimized; break;
            case 1: ToggleMax(); break;
            case 2: _form.Close(); break;
            case 3: { using var d = new MultiTool.Net.VpnDialog(); d.ShowDialog(_form); Invalidate(); break; }
        }
    }

    private void ToggleMax()
    {
        _form.WindowState = Maximized ? FormWindowState.Normal : FormWindowState.Maximized;
        Invalidate();
    }
}

/// <summary>側欄項目嘅容器：超出範圍時喺右邊畫細捲軸。</summary>
internal sealed class NavHost : Panel
{
    private int _offset = -1, _total, _view;

    public NavHost()
    {
        SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint, true);
        BackColor = Ui.Panel;
    }

    public void SetScroll(int offset, int total, int view)
    {
        if (offset == _offset && total == _total && view == _view) return;
        _offset = offset; _total = total; _view = view;
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        Ui.Clear(e.Graphics, this, BackColor);
        if (_offset < 0 || _total <= _view || _view <= 0) return;
        Ui.Smooth(e.Graphics);
        float h = Math.Max(Ui.S(24f), Height * (float)_view / _total);
        float y = (Height - h) * _offset / Math.Max(1, _total - _view);
        using var p = Ui.Round(new RectangleF(Width - Ui.S(5f), y, Ui.S(3f), h), Ui.S(1.5f));
        using var b = new SolidBrush(Ui.BorderHi);
        e.Graphics.FillPath(b, p);
    }
}

/// <summary>第一次開程式：揀介面語言（每種語言用自己嘅文字顯示）。</summary>
internal sealed class LanguagePickDialog : Form
{
    private Language _pick = Lang.Current;

    public static void Run()
    {
        using var d = new LanguagePickDialog();
        d.ShowDialog();
        Lang.Choose(d._pick);   // 撳 ✕ 閂都當揀咗預設，下次唔再問
    }

    private LanguagePickDialog()
    {
        Text = "Rabi Toolkit";
        try { Icon = Icon.ExtractAssociatedIcon(Environment.ProcessPath ?? "") ?? Icon; } catch { }
        FormBorderStyle = FormBorderStyle.FixedDialog;
        StartPosition = FormStartPosition.CenterScreen;
        MaximizeBox = MinimizeBox = false;
        BackColor = Ui.Bg;
        ForeColor = Ui.Text;
        AutoScaleMode = AutoScaleMode.None;
        int cols = 2, bw = Ui.S(200), bh = Ui.S(44), gap = Ui.S(10), pad = Ui.S(24);
        var head = new Label
        {
            Text = "🌐 Language · 語言 · 语言 · 言語 · 언어",
            AutoSize = false, TextAlign = ContentAlignment.MiddleCenter, ForeColor = Ui.Text, Font = Ui.F(12f, FontStyle.Bold),
            Bounds = new Rectangle(pad, Ui.S(18), cols * bw + gap, Ui.S(32))
        };
        Controls.Add(head);
        int y0 = Ui.S(62);
        for (int i = 0; i < Lang.All.Length; i++)
        {
            var l = Lang.All[i];
            var b = new FancyButton
            {
                Text = Lang.DisplayName(l), Font = Ui.F(11f),
                Kind = l == _pick ? BtnKind.Primary : BtnKind.Default,
                Bounds = new Rectangle(pad + i % cols * (bw + gap), y0 + i / cols * (bh + gap), bw, bh)
            };
            b.Click += (_, _) => { _pick = l; DialogResult = DialogResult.OK; Close(); };
            Controls.Add(b);
            if (l == _pick) AcceptButton = b;
        }
        int rows = (Lang.All.Length + cols - 1) / cols;
        ClientSize = new Size(pad * 2 + cols * bw + gap, y0 + rows * (bh + gap) + Ui.S(14));
    }
}

/// <summary>側欄分組標題（「所有工具」）：細粗灰字 + 分隔線 + 箭咀，撳一下打開 / 摺埋。</summary>
internal sealed class SideGroupHeader : Control
{
    private bool _open = true, _hover;

    public SideGroupHeader(string text)
    {
        Text = text;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        Cursor = Cursors.Hand;
        BackColor = Ui.Panel;
    }

    public bool Open { get => _open; set { _open = value; Invalidate(); } }

    protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); _hover = true; Invalidate(); }
    protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); _hover = false; Invalidate(); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Ui.Panel);
        Ui.Smooth(g);
        if (_hover)
        {
            using var path = Ui.Round(new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f), Ui.S(6f));
            using var b = new SolidBrush(Ui.Card);
            g.FillPath(b, path);
        }
        var f = Ui.F(8.75f, FontStyle.Bold);
        var col = _hover ? Ui.Text : Ui.TextFaint;
        int pad = Ui.S(8);
        var sz = TextRenderer.MeasureText(Text, f);
        TextRenderer.DrawText(g, Text, f, new Rectangle(pad, 0, sz.Width, Height), col, TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
        int lineX = pad + sz.Width + Ui.S(8), chevX = Width - pad - Ui.S(6);
        using (var pen = new Pen(Ui.Border, 1f)) g.DrawLine(pen, lineX, Height / 2, chevX - Ui.S(10), Height / 2);
        Field.Chevron(g, new PointF(chevX, Height / 2f), Ui.S(4f), _open, col);
    }
}

/// <summary>側欄頂部標題「✦ AI 助手」（好似 Marketing Tools）：撳一下返 AI 對話。</summary>
internal sealed class SideHeader : Control
{
    public SideHeader(string text)
    {
        Text = text;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        Cursor = Cursors.Hand;
        BackColor = Ui.Panel;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Ui.Panel);
        var flags = TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis;
        int ic = Ui.S(24);
        TextRenderer.DrawText(g, "✦", Ui.F(13f), new Rectangle(0, 0, ic, Height), Ui.Accent2, flags | TextFormatFlags.HorizontalCenter);
        TextRenderer.DrawText(g, Text, Ui.F(11.5f, FontStyle.Bold), new Rectangle(ic + Ui.S(6), 0, Width - ic - Ui.S(6), Height), Ui.Text, flags);
    }
}

/// <summary>側欄一行連結（例如「新對話」）：圖示 + 字，冇色底；滑過有淺色底。摺起側欄就淨係顯示圖示。</summary>
internal sealed class SideLink : Control
{
    private readonly string _glyph, _fallback;
    private bool _hover, _compact;

    public SideLink(string text, string glyph, string fallback)
    {
        Text = text;
        _glyph = glyph;
        _fallback = fallback;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        Cursor = Cursors.Hand;
        BackColor = Ui.Panel;
    }

    public bool Compact { get => _compact; set { _compact = value; Invalidate(); } }
    /// <summary>true = 普通一行連結（冇邊框，滑過先有淺色底）；false = 有邊框嘅掣。</summary>
    public bool Plain { get; set; }

    protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); _hover = true; Invalidate(); }
    protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); _hover = false; Invalidate(); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Ui.Panel);
        Ui.Smooth(g);
        using (var path = Ui.Round(new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f), Ui.S(9f)))
        {
            if (!Plain || _hover)
                using (var b = new SolidBrush(_hover ? (Plain ? Ui.Card : Ui.CardHi) : Ui.Card)) g.FillPath(b, path);
            if (!Plain)
            {
                // 一個掣：圓角、有邊框；滑過邊框著主題色
                using var pen = new Pen(_hover ? Ui.Accent : Ui.BorderHi, 1f);
                g.DrawPath(pen, path);
            }
        }
        var col = Plain && !_hover ? Ui.TextDim : Ui.Text;
        var fam = Ai.IconBtn.Family;
        using var icon = fam != null ? new Font(fam, 12f, FontStyle.Regular, GraphicsUnit.Point) : null;
        int ic = Ui.S(24), x = _compact ? (Width - ic) / 2 : Ui.S(12);
        var flags = TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.SingleLine;
        TextRenderer.DrawText(g, fam != null ? _glyph : _fallback, icon ?? Ui.F(11f), new Rectangle(x, 0, ic, Height), col, flags | TextFormatFlags.HorizontalCenter);
        if (!_compact)
            TextRenderer.DrawText(g, Text, Ui.F(10.5f), new Rectangle(x + ic + Ui.S(12), 0, Width - x - ic - Ui.S(16), Height), col, flags | TextFormatFlags.EndEllipsis);
    }
}
