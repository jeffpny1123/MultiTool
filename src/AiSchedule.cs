using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Windows.Forms;
using MultiTool.UI;

namespace MultiTool.Ai;

// =====================================================================
//  排程（好似 Claude Code 嘅 Scheduled）：到時間就叫 AI 做指定嘅工作，結果存成一個新對話，再彈通知。
//  程式要開住先會行；閂咗程式錯過咗嘅，下次開程式會補做一次。
// =====================================================================

internal enum ScheduleKind { Once, Daily, Weekly, Hourly }

internal sealed class ScheduleTask
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..10];
    public string Name { get; set; } = "";
    public string Prompt { get; set; } = "";
    public string Provider { get; set; } = "claude";
    public string? Folder { get; set; }
    public ScheduleKind Kind { get; set; } = ScheduleKind.Daily;
    /// <summary>一次：日期 + 時間；每日 / 每星期：用佢嘅時間。</summary>
    public DateTime At { get; set; } = DateTime.Today.AddHours(9);
    /// <summary>每星期：星期幾（0 = 星期日）。</summary>
    public List<int> Days { get; set; } = new() { 1, 2, 3, 4, 5 };
    /// <summary>每幾個鐘。</summary>
    public int Hours { get; set; } = 1;
    public bool Enabled { get; set; } = true;
    public DateTime Created { get; set; } = DateTime.Now;
    public DateTime? LastRun { get; set; }

    /// <summary>喺 after 之後下一次要行嘅時間；冇（一次已經行咗）就 null。</summary>
    public DateTime? NextAfter(DateTime after)
    {
        switch (Kind)
        {
            case ScheduleKind.Once:
                return LastRun == null ? At : null;
            case ScheduleKind.Daily:
            {
                var d = after.Date + At.TimeOfDay;
                return d > after ? d : d.AddDays(1);
            }
            case ScheduleKind.Weekly:
            {
                if (Days.Count == 0) return null;
                for (int i = 0; i < 8; i++)
                {
                    var d = after.Date.AddDays(i) + At.TimeOfDay;
                    if (d > after && Days.Contains((int)d.DayOfWeek)) return d;
                }
                return null;
            }
            default:
                return (LastRun ?? Created).AddHours(Math.Max(1, Hours));
        }
    }

    /// <summary>而家應唔應該行（包括閂咗程式時錯過咗嘅）。</summary>
    public bool Due(DateTime now) => Enabled && NextAfter(LastRun ?? Created) is { } n && n <= now;

    public string Describe()
    {
        string t = At.ToString("HH:mm");
        return Kind switch
        {
            ScheduleKind.Once => Lang.F("一次：{0}", At.ToString("yyyy-MM-dd HH:mm")),
            ScheduleKind.Daily => Lang.F("每日 {0}", t),
            ScheduleKind.Weekly => Lang.F("每星期 {0} {1}", string.Join("、", Days.OrderBy(x => x == 0 ? 7 : x).Select(DayName)), t),
            _ => Lang.F("每 {0} 個鐘", Math.Max(1, Hours)),
        };
    }

    public static string DayName(int d) => d switch
    {
        0 => Lang.T("日"), 1 => Lang.T("一"), 2 => Lang.T("二"), 3 => Lang.T("三"), 4 => Lang.T("四"), 5 => Lang.T("五"), _ => Lang.T("六"),
    };
}

internal static class ScheduleStore
{
    private static string FilePath => Path.Combine(AiProvider.WorkDir, "schedules.json");
    public static List<ScheduleTask> All { get; private set; } = Load();
    public static event Action? Changed;

    private static List<ScheduleTask> Load()
    {
        try { if (File.Exists(FilePath)) return JsonSerializer.Deserialize<List<ScheduleTask>>(File.ReadAllText(FilePath)) ?? new(); }
        catch (Exception ex) { AppPaths.LogError("排程", ex); }
        return new();
    }

    public static void Save()
    {
        try
        {
            Directory.CreateDirectory(AiProvider.WorkDir);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(All, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch (Exception ex) { AppPaths.LogError("儲存排程", ex); }
        try { Changed?.Invoke(); } catch { }
    }
}

/// <summary>「排程」頁（喺右邊顯示）：一個表列晒所有排程；右上角新增、撳一行修改，都係彈一個細視窗填設定。</summary>
internal sealed class SchedulePage : Panel
{
    private readonly Label _title, _hint, _empty;
    private readonly FancyButton _add;
    // ---- 表 ----
    private readonly Panel _table = new();
    private readonly Panel _head = new();
    private readonly ListBox _list = new() { BorderStyle = BorderStyle.None, DrawMode = DrawMode.OwnerDrawFixed, IntegralHeight = false };
    // ---- 改設定（彈出視窗入面）----
    private readonly Panel _edit = new();
    private Form? _dlg;
    private readonly TextBox _name = new(), _prompt = new() { Multiline = true, ScrollBars = ScrollBars.Vertical };
    private readonly ComboBox _ai = new() { DropDownStyle = ComboBoxStyle.DropDownList }, _kind = new() { DropDownStyle = ComboBoxStyle.DropDownList };
    private readonly DateTimePicker _date = new() { Format = DateTimePickerFormat.Short }, _time = new() { Format = DateTimePickerFormat.Custom, CustomFormat = "HH:mm", ShowUpDown = true };
    private readonly NumericUpDown _hours = new() { Minimum = 1, Maximum = 168, Value = 1 };
    private readonly CheckBox[] _days = new CheckBox[7];
    private readonly CheckBox _on = new() { AutoSize = true };
    private readonly Label _folder = new() { AutoSize = false, AutoEllipsis = true }, _status = new() { AutoSize = false };
    private readonly FancyButton _run, _del;
    private string? _folderPath;
    private ScheduleTask? _cur;
    private readonly Action _changed;

    // 欄：名稱（闊）、幾時、AI、下次執行、狀態
    private static readonly int[] ColW = { 0, 230, 120, 150, 90 };

    private static System.Threading.Tasks.Task RunNow(ScheduleTask t) => AiPage.Instance?.RunScheduledAsync(t) ?? System.Threading.Tasks.Task.CompletedTask;

    public SchedulePage()
    {
        BackColor = Ui.Bg;
        Dock = DockStyle.Fill;
        DoubleBuffered = true;
        _title = Ui.Text_(Lang.T("排程"), Ui.Text, Ui.F(14f, FontStyle.Bold), new Padding(0));
        _hint = Ui.Text_(Lang.T("到時間就叫 AI 做指定嘅工作，結果會存成一個新對話（標題有 ⏰）同彈通知。程式要開住先會行；閂咗程式錯過咗嘅，下次開程式會補做一次。"), Ui.TextDim, Ui.F(9.5f), new Padding(0));
        _hint.AutoSize = false;
        _add = new FancyButton { Text = Lang.T("＋ 新增排程"), Kind = BtnKind.Primary, Font = Ui.F(9.75f, FontStyle.Bold), Size = new Size(Ui.S(130), Ui.S(36)) };
        _add.Click += (_, _) => NewTask();
        Controls.AddRange(new Control[] { _title, _hint, _add });

        // ---- 表 ----
        _table.BackColor = Ui.Panel;
        _head.BackColor = Ui.Panel;
        _head.Paint += (_, e) => PaintHead(e.Graphics);
        _head.Resize += (_, _) => _head.Invalidate();
        _list.BackColor = Ui.Panel; _list.ForeColor = Ui.Text; _list.ItemHeight = Ui.S(54);
        _list.DrawItem += DrawRow;
        _list.Resize += (_, _) => _list.Invalidate();
        _list.MouseUp += (_, e) =>
        {
            int i = _list.IndexFromPoint(e.Location);
            if (i < 0 || i >= _list.Items.Count) return;
            var t = (ScheduleTask)_list.Items[i];
            if (e.Button == MouseButtons.Left) ShowEdit(t);
            else if (e.Button == MouseButtons.Right) RowMenu(t, e.Location);
        };
        _list.MouseMove += (_, e) => _list.Cursor = _list.IndexFromPoint(e.Location) >= 0 ? Cursors.Hand : Cursors.Default;
        _empty = Ui.Text_(Lang.T("未有排程。撳右上角「＋ 新增排程」加一個。"), Ui.TextDim, Ui.F(9.75f), new Padding(0));
        _empty.BackColor = Ui.Panel;
        _table.Controls.AddRange(new Control[] { _empty, _list, _head });
        _table.Resize += (_, _) => LayoutTable();
        Controls.Add(_table);

        // ---- 改設定（彈出視窗用）----
        _edit.BackColor = Ui.Bg;
        int lw = Ui.S(100), fw = Ui.S(560), y = 0;
        Label L(string t, int yy) { var l = new Label { Text = t, ForeColor = Ui.TextDim, BackColor = Ui.Bg, Bounds = new Rectangle(0, yy + Ui.S(8), lw, Ui.S(22)) }; _edit.Controls.Add(l); return l; }
        L(Lang.T("名稱"), y); _edit.Controls.Add(new InputHost(_name, fw) { Location = new Point(lw, y) }); y += Ui.S(44);
        L(Lang.T("要 AI 做乜"), y);
        _prompt.Height = Ui.S(90);
        _edit.Controls.Add(new InputHost(_prompt, fw) { Location = new Point(lw, y), Height = Ui.S(104) });
        _prompt.PlaceholderText = Lang.T("例如：睇吓今日嘅科技新聞，整理 5 個重點");
        AiPage.DarkScroll(_prompt);
        y += Ui.S(114);
        L(Lang.T("用邊個 AI"), y);
        foreach (var p in AiTeam.Installed().Where(p => p is not LocalProvider)) _ai.Items.Add(new Opt(p.Key, p.Name));
        _edit.Controls.Add(new InputHost(_ai, Ui.S(220)) { Location = new Point(lw, y) }); y += Ui.S(44);
        L(Lang.T("資料夾"), y);
        var pick = new FancyButton { Text = Lang.T("揀…"), Kind = BtnKind.Default, Font = Ui.F(9.25f), Bounds = new Rectangle(lw, y, Ui.S(70), Ui.S(32)) };
        var clear = new FancyButton { Text = Lang.T("唔使"), Kind = BtnKind.Ghost, Font = Ui.F(9.25f), Bounds = new Rectangle(lw + Ui.S(76), y, Ui.S(70), Ui.S(32)) };
        _folder.Bounds = new Rectangle(lw + Ui.S(154), y + Ui.S(7), fw - Ui.S(154), Ui.S(22)); _folder.ForeColor = Ui.TextDim; _folder.BackColor = Ui.Bg;
        pick.Click += (_, _) =>
        {
            using var d = new FolderBrowserDialog { Description = Lang.T("揀一個資料夾：AI 喺入面讀寫檔案同執行指令"), UseDescriptionForTitle = true };
            if (_folderPath != null) d.SelectedPath = _folderPath;
            if (d.ShowDialog(FindForm()) == DialogResult.OK) { _folderPath = d.SelectedPath; ShowFolder(); }
        };
        clear.Click += (_, _) => { _folderPath = null; ShowFolder(); };
        _edit.Controls.AddRange(new Control[] { pick, clear, _folder }); y += Ui.S(44);
        L(Lang.T("幾時"), y);
        _kind.Items.AddRange(new object[] { Lang.T("一次"), Lang.T("每日"), Lang.T("每星期"), Lang.T("每幾個鐘") });
        _edit.Controls.Add(new InputHost(_kind, Ui.S(140)) { Location = new Point(lw, y) });
        _date.Bounds = new Rectangle(lw + Ui.S(150), y + Ui.S(4), Ui.S(130), Ui.S(26));
        _time.Bounds = new Rectangle(lw + Ui.S(290), y + Ui.S(4), Ui.S(80), Ui.S(26));
        _hours.Bounds = new Rectangle(lw + Ui.S(150), y + Ui.S(4), Ui.S(70), Ui.S(26));
        _edit.Controls.AddRange(new Control[] { _date, _time, _hours });
        y += Ui.S(42);
        for (int i = 0; i < 7; i++)
        {
            int day = (i + 1) % 7;   // 一至六，跟住日
            _days[day] = new CheckBox { Text = ScheduleTask.DayName(day), ForeColor = Ui.Text, BackColor = Ui.Bg, AutoSize = true, Location = new Point(lw + i * Ui.S(50), y) };
            _edit.Controls.Add(_days[day]);
        }
        y += Ui.S(34);
        _on.Text = Lang.T("開啟呢個排程"); _on.ForeColor = Ui.Text; _on.BackColor = Ui.Bg; _on.Location = new Point(lw, y);
        _edit.Controls.Add(_on); y += Ui.S(34);
        _status.Bounds = new Rectangle(lw, y, fw, Ui.S(40)); _status.ForeColor = Ui.TextFaint; _status.BackColor = Ui.Bg; _status.Font = Ui.F(9f);
        _edit.Controls.Add(_status); y += Ui.S(48);
        _kind.SelectedIndexChanged += (_, _) => SyncKind();

        var save = new FancyButton { Text = Lang.T("儲存"), Kind = BtnKind.Primary, Font = Ui.F(9.5f), Bounds = new Rectangle(lw, y, Ui.S(96), Ui.S(34)) };
        _run = new FancyButton { Text = Lang.T("立即執行"), Kind = BtnKind.Default, Font = Ui.F(9.5f), Bounds = new Rectangle(lw + Ui.S(104), y, Ui.S(100), Ui.S(34)) };
        _del = new FancyButton { Text = Lang.T("刪除"), Kind = BtnKind.Ghost, Font = Ui.F(9.5f), Bounds = new Rectangle(lw + fw - Ui.S(80), y, Ui.S(80), Ui.S(34)) };
        save.Click += (_, _) => { if (Save()) _dlg?.Close(); };
        _run.Click += async (_, _) =>
        {
            if (!Save()) return;
            var t = _cur!;
            _run.Enabled = false;
            _status.Text = Lang.T("執行緊…完成之後會喺對話清單出現。");
            try { await RunNow(t); } finally { if (!IsDisposed) { _run.Enabled = true; if (_cur == t) Fill(t); } }
        };
        _del.Click += (_, _) => { if (_cur != null && Delete(_cur)) _dlg?.Close(); };
        _edit.Controls.AddRange(new Control[] { save, _run, _del });
        _edit.Size = new Size(lw + fw, y + Ui.S(34));

        _changed = () => { try { BeginInvoke(Reload); } catch { } };
        ScheduleStore.Changed += _changed;
        Disposed += (_, _) => ScheduleStore.Changed -= _changed;
        Resize += (_, _) => LayoutPage();
        VisibleChanged += (_, _) => { if (Visible) Reload(); };
        Reload();
        LayoutPage();
    }

    private sealed record Opt(string Key, string Label) { public override string ToString() => Label; }

    private void LayoutPage()
    {
        int pad = Ui.S(28), w = ClientSize.Width - pad * 2;
        _title.Location = new Point(pad, Ui.S(24));
        _add.Location = new Point(ClientSize.Width - pad - _add.Width, Ui.S(20));
        _hint.SetBounds(pad, _title.Bottom + Ui.S(8), Math.Max(Ui.S(100), w), Ui.S(40));
        int top = _hint.Bottom + Ui.S(10);
        _table.SetBounds(pad, top, Math.Max(Ui.S(100), w), Math.Max(Ui.S(80), ClientSize.Height - top - pad));
    }

    private void LayoutTable()
    {
        int hh = Ui.S(38);
        _head.SetBounds(0, 0, _table.Width, hh);
        _list.SetBounds(0, hh, _table.Width, Math.Max(0, _table.Height - hh));
        _empty.Location = new Point(Ui.S(16), hh + Ui.S(18));
    }

    /// <summary>每一欄嘅 x 同闊度（名稱欄食晒剩低嘅位）。</summary>
    private (int X, int W)[] Cols(int width)
    {
        int pad = Ui.S(16), fixedW = ColW.Skip(1).Sum(Ui.S);
        var r = new (int, int)[ColW.Length];
        int nameW = Math.Max(Ui.S(120), width - pad * 2 - fixedW);
        int x = pad;
        for (int i = 0; i < ColW.Length; i++)
        {
            int w = i == 0 ? nameW : Ui.S(ColW[i]);
            r[i] = (x, w - Ui.S(10));
            x += w;
        }
        return r;
    }

    private void PaintHead(Graphics g)
    {
        g.Clear(Ui.Panel);
        var cols = Cols(_head.Width);
        string[] names = { Lang.T("名稱"), Lang.T("幾時"), "AI", Lang.T("下次執行"), Lang.T("狀態") };
        var f = TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter;
        for (int i = 0; i < names.Length; i++)
            TextRenderer.DrawText(g, names[i], Ui.F(9f, FontStyle.Bold), new Rectangle(cols[i].X, 0, cols[i].W, _head.Height), Ui.TextDim, f);
        using var pen = new Pen(Ui.Border);
        g.DrawLine(pen, 0, _head.Height - 1, _head.Width, _head.Height - 1);
    }

    private static string NextText(ScheduleTask t)
    {
        if (!t.Enabled) return "—";
        var n = t.NextAfter(t.LastRun ?? t.Created);
        return n is { } d ? (d < DateTime.Now ? DateTime.Now : d).ToString("MM-dd HH:mm") : Lang.T("唔會再執行");
    }

    private void DrawRow(object? sender, DrawItemEventArgs e)
    {
        var g = e.Graphics;
        var b = e.Bounds;
        using (var bg = new SolidBrush(Ui.Panel)) g.FillRectangle(bg, b);
        if (e.Index < 0 || e.Index >= _list.Items.Count) return;
        var t = (ScheduleTask)_list.Items[e.Index];
        bool hot = (e.State & DrawItemState.Selected) != 0;
        if (hot) using (var hb = new SolidBrush(Ui.CardHi)) g.FillRectangle(hb, b);
        var cols = Cols(b.Width);
        var f = TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter;
        Color main = t.Enabled ? Ui.Text : Ui.TextFaint;
        // 名稱 + 要做嘅嘢（細字）
        TextRenderer.DrawText(g, t.Name, Ui.F(9.75f, FontStyle.Bold), new Rectangle(cols[0].X, b.Y + Ui.S(7), cols[0].W, Ui.S(20)), main, f);
        TextRenderer.DrawText(g, t.Prompt.Replace("\r", " ").Replace("\n", " "), Ui.F(8.75f), new Rectangle(cols[0].X, b.Y + Ui.S(28), cols[0].W, Ui.S(18)), Ui.TextFaint, f);
        var mid = new Func<int, Rectangle>(i => new Rectangle(cols[i].X, b.Y, cols[i].W, b.Height));
        TextRenderer.DrawText(g, t.Describe(), Ui.F(9f), mid(1), main, f);
        TextRenderer.DrawText(g, AiProvider.Get(t.Provider).Name, Ui.F(9f), mid(2), main, f);
        TextRenderer.DrawText(g, NextText(t), Ui.F(9f), mid(3), main, f);
        // 狀態：小圓點 + 字
        var sr = mid(4);
        Color dot = t.Enabled ? Ui.Success : Ui.TextFaint;
        int ds = Ui.S(8);
        using (var db = new SolidBrush(dot)) { Ui.Smooth(g); g.FillEllipse(db, sr.X, b.Y + (b.Height - ds) / 2, ds, ds); }
        TextRenderer.DrawText(g, t.Enabled ? Lang.T("開啟") : Lang.T("已暫停"), Ui.F(9f), new Rectangle(sr.X + ds + Ui.S(6), b.Y, sr.Width - ds - Ui.S(6), b.Height), main, f);
        using var pen = new Pen(Ui.Border);
        g.DrawLine(pen, b.X + Ui.S(12), b.Bottom - 1, b.Right - Ui.S(12), b.Bottom - 1);
    }

    private void RowMenu(ScheduleTask t, Point at)
    {
        var menu = new ContextMenuStrip();
        try { menu.Renderer = DarkTheme.MenuRenderer(); } catch { }
        menu.BackColor = Ui.CardHi; menu.ForeColor = Ui.Text;
        void Item(string text, Action act) { var it = new ToolStripMenuItem(text) { ForeColor = Ui.Text }; it.Click += (_, _) => act(); menu.Items.Add(it); }
        Item(Lang.T("修改"), () => ShowEdit(t));
        Item(Lang.T("立即執行"), () => _ = RunNow(t));
        Item(t.Enabled ? Lang.T("暫停") : Lang.T("開啟"), () => { t.Enabled = !t.Enabled; ScheduleStore.Save(); });
        menu.Items.Add(new ToolStripSeparator());
        Item(Lang.T("刪除"), () => Delete(t));
        menu.Closed += (_, _) => BeginInvoke(() => menu.Dispose());
        menu.Show(_list, at);
    }

    private bool Delete(ScheduleTask t)
    {
        if (MessageBox.Show(FindForm(), Lang.F("刪除排程「{0}」？", t.Name), Program.AppName, MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return false;
        ScheduleStore.All.Remove(t);
        ScheduleStore.Save();
        return true;
    }

    private void Reload()
    {
        if (IsDisposed) return;
        _list.BeginUpdate();
        _list.Items.Clear();
        foreach (var t in ScheduleStore.All) _list.Items.Add(t);
        _list.ClearSelected();
        _list.EndUpdate();
        _empty.Visible = _list.Items.Count == 0;
        _list.Visible = _list.Items.Count > 0;
        if (_empty.Visible) _empty.BringToFront();
    }

    /// <summary>彈一個細視窗新增 / 修改排程（同一組欄位，關咗就放返入嚟）。</summary>
    private void ShowEdit(ScheduleTask t)
    {
        if (_dlg != null) return;
        bool isNew = !ScheduleStore.All.Contains(t);
        int m = Ui.S(24);
        var f = new Form
        {
            Text = Program.AppName + " - " + (isNew ? Lang.T("新增排程") : Lang.T("修改排程")),
            FormBorderStyle = FormBorderStyle.FixedDialog, StartPosition = FormStartPosition.CenterParent,
            MaximizeBox = false, MinimizeBox = false, ShowInTaskbar = false, BackColor = Ui.Bg, ForeColor = Ui.Text,
            AutoScaleMode = AutoScaleMode.None, Font = Ui.F(9.75f), ClientSize = new Size(_edit.Width + m * 2, _edit.Height + m * 2),
        };
        f.HandleCreated += (_, _) => DarkTheme.DarkTitleBar(f);
        _edit.Location = new Point(m, m);
        f.Controls.Add(_edit);
        _del.Visible = !isNew;
        _status.ForeColor = Ui.TextFaint;
        Fill(t);
        _dlg = f;
        f.Shown += (_, _) => { if (isNew) { _name.Focus(); _name.SelectAll(); } };
        try { f.ShowDialog(FindForm()); }
        finally
        {
            f.Controls.Remove(_edit);
            _dlg = null;
            _cur = null;
            f.Dispose();
            Reload();
        }
    }

    private void NewTask()
    {
        var t = new ScheduleTask { Name = Lang.T("新排程"), Provider = (_ai.Items.Count > 0 ? ((Opt)_ai.Items[0]).Key : "claude") };
        ShowEdit(t);
    }

    private void Fill(ScheduleTask t)
    {
        _cur = t;
        _name.Text = t.Name;
        _prompt.Text = t.Prompt;
        _ai.SelectedItem = _ai.Items.Cast<Opt>().FirstOrDefault(o => o.Key == t.Provider) ?? (_ai.Items.Count > 0 ? _ai.Items[0] : null);
        _folderPath = t.Folder;
        ShowFolder();
        _kind.SelectedIndex = (int)t.Kind;
        _date.Value = t.At.Date < _date.MinDate ? DateTime.Today : t.At.Date;
        _time.Value = DateTime.Today + t.At.TimeOfDay;
        _hours.Value = Math.Clamp(t.Hours, 1, 168);
        for (int i = 0; i < 7; i++) _days[i].Checked = t.Days.Contains(i);
        _on.Checked = t.Enabled;
        SyncKind();
        var next = t.Enabled ? t.NextAfter(t.LastRun ?? t.Created) : null;
        _status.Text = (t.LastRun is { } lr ? Lang.F("上次執行：{0}", lr.ToString("yyyy-MM-dd HH:mm")) + "\n" : "") +
                       (next is { } n ? Lang.F("下次執行：{0}", (n < DateTime.Now ? DateTime.Now : n).ToString("yyyy-MM-dd HH:mm")) : t.Enabled ? Lang.T("唔會再執行") : Lang.T("已暫停"));
    }

    private void ShowFolder() => _folder.Text = _folderPath ?? Lang.T("冇（只係對話）");

    private void SyncKind()
    {
        var k = (ScheduleKind)Math.Max(0, _kind.SelectedIndex);
        _date.Visible = k == ScheduleKind.Once;
        _time.Visible = k != ScheduleKind.Hourly;
        _time.Left = k == ScheduleKind.Once ? _date.Right + Ui.S(10) : _date.Left;
        _hours.Visible = k == ScheduleKind.Hourly;
        foreach (var d in _days) d.Visible = k == ScheduleKind.Weekly;
    }

    private bool Save()
    {
        if (_cur == null) return false;
        if (_name.Text.Trim().Length == 0) { _status.Text = Lang.T("要有名稱。"); _status.ForeColor = Ui.Danger; return false; }
        if (_prompt.Text.Trim().Length == 0) { _status.Text = Lang.T("要寫低叫 AI 做乜。"); _status.ForeColor = Ui.Danger; return false; }
        if (_ai.SelectedItem is not Opt ai) { _status.Text = Lang.T("未搵到已安裝嘅 AI"); _status.ForeColor = Ui.Danger; return false; }
        var k = (ScheduleKind)Math.Max(0, _kind.SelectedIndex);
        var days = Enumerable.Range(0, 7).Where(i => _days[i].Checked).ToList();
        if (k == ScheduleKind.Weekly && days.Count == 0) { _status.Text = Lang.T("揀最少一日。"); _status.ForeColor = Ui.Danger; return false; }
        var t = _cur;
        bool timingChanged = t.Kind != k || t.At != (_date.Value.Date + _time.Value.TimeOfDay) || t.Hours != (int)_hours.Value || !t.Days.SequenceEqual(days);
        t.Name = _name.Text.Trim();
        t.Prompt = _prompt.Text.Trim();
        t.Provider = ai.Key;
        t.Folder = _folderPath;
        t.Kind = k;
        t.At = k == ScheduleKind.Once ? _date.Value.Date + _time.Value.TimeOfDay : DateTime.Today + _time.Value.TimeOfDay;
        t.Hours = (int)_hours.Value;
        t.Days = days;
        t.Enabled = _on.Checked;
        // 改咗時間：由而家開始計（唔會即刻補做之前嘅）
        if (timingChanged) { t.Created = DateTime.Now; if (k == ScheduleKind.Once) t.LastRun = null; else if (t.LastRun != null) t.LastRun = DateTime.Now; }
        if (!ScheduleStore.All.Contains(t)) ScheduleStore.All.Add(t);
        ScheduleStore.Save();
        _status.ForeColor = Ui.TextFaint;
        _del.Visible = true;
        return true;
    }
}
