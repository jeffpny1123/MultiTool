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

/// <summary>「排程」視窗：左邊清單，右邊改設定；可以新增、刪除、立即執行。</summary>
internal sealed class ScheduleDialog : Form
{
    private readonly ListBox _list = new() { BorderStyle = BorderStyle.None, DrawMode = DrawMode.OwnerDrawFixed, IntegralHeight = false };
    private readonly TextBox _name = new(), _prompt = new() { Multiline = true, ScrollBars = ScrollBars.Vertical };
    private readonly ComboBox _ai = new() { DropDownStyle = ComboBoxStyle.DropDownList }, _kind = new() { DropDownStyle = ComboBoxStyle.DropDownList };
    private readonly DateTimePicker _date = new() { Format = DateTimePickerFormat.Short }, _time = new() { Format = DateTimePickerFormat.Custom, CustomFormat = "HH:mm", ShowUpDown = true };
    private readonly NumericUpDown _hours = new() { Minimum = 1, Maximum = 168, Value = 1 };
    private readonly CheckBox[] _days = new CheckBox[7];
    private readonly CheckBox _on = new() { AutoSize = true };
    private readonly Label _folder = new() { AutoSize = false, AutoEllipsis = true }, _status = new() { AutoSize = false };
    private readonly Panel _edit = new();
    private string? _folderPath;
    private ScheduleTask? _cur;
    private readonly Func<ScheduleTask, System.Threading.Tasks.Task> _runNow;

    public ScheduleDialog(Func<ScheduleTask, System.Threading.Tasks.Task> runNow)
    {
        _runNow = runNow;
        Text = Program.AppName + " - " + Lang.T("排程");
        FormBorderStyle = FormBorderStyle.FixedDialog;
        StartPosition = FormStartPosition.CenterParent;
        MaximizeBox = MinimizeBox = false;
        ShowInTaskbar = false;
        BackColor = Ui.Card; ForeColor = Ui.Text;
        AutoScaleMode = AutoScaleMode.None;
        Font = Ui.F(9.75f);
        int W = Ui.S(860), H = Ui.S(560), pad = Ui.S(18);
        ClientSize = new Size(W, H);

        Controls.Add(new Label { Text = Lang.T("排程"), Font = Ui.F(12f, FontStyle.Bold), ForeColor = Ui.Text, BackColor = Ui.Card, Bounds = new Rectangle(pad, Ui.S(14), Ui.S(300), Ui.S(28)) });
        Controls.Add(new Label
        {
            Text = Lang.T("到時間就叫 AI 做指定嘅工作，結果會存成一個新對話（標題有 ⏰）同彈通知。程式要開住先會行；閂咗程式錯過咗嘅，下次開程式會補做一次。"),
            ForeColor = Ui.TextDim, Font = Ui.F(9f), BackColor = Ui.Card, AutoSize = false, Bounds = new Rectangle(pad, Ui.S(44), W - pad * 2, Ui.S(36))
        });
        int top = Ui.S(88), listW = Ui.S(260);
        _list.Bounds = new Rectangle(pad, top, listW, H - top - Ui.S(66));
        _list.BackColor = Ui.Panel; _list.ForeColor = Ui.Text; _list.ItemHeight = Ui.S(46);
        _list.DrawItem += DrawItem;
        _list.SelectedIndexChanged += (_, _) => { if (_list.SelectedItem is ScheduleTask t) Show(t); };
        Controls.Add(_list);
        var add = new FancyButton { Text = Lang.T("＋ 新增排程"), Kind = BtnKind.Ghost, Dashed = true, Font = Ui.F(9.5f), Bounds = new Rectangle(pad, H - Ui.S(56), listW, Ui.S(34)) };
        add.Click += (_, _) => NewTask();
        Controls.Add(add);

        // ---- 右邊：設定 ----
        int ex = pad + listW + Ui.S(18), ew = W - ex - pad;
        _edit.Bounds = new Rectangle(ex, top, ew, H - top - pad);
        _edit.BackColor = Ui.Card;
        Controls.Add(_edit);
        int y = 0, lw = Ui.S(92), fw = ew - lw;
        Label L(string t, int yy) { var l = new Label { Text = t, ForeColor = Ui.TextDim, BackColor = Ui.Card, Bounds = new Rectangle(0, yy + Ui.S(8), lw, Ui.S(22)) }; _edit.Controls.Add(l); return l; }
        L(Lang.T("名稱"), y); var nh = new InputHost(_name, fw) { Location = new Point(lw, y) }; _edit.Controls.Add(nh); y += Ui.S(42);
        L(Lang.T("要 AI 做乜"), y);
        var ph = new InputHost(_prompt, fw) { Location = new Point(lw, y), Height = Ui.S(96) }; _edit.Controls.Add(ph);
        _prompt.PlaceholderText = Lang.T("例如：睇吓今日嘅科技新聞，整理 5 個重點");
        AiPage.DarkScroll(_prompt);
        y += Ui.S(104);
        L(Lang.T("用邊個 AI"), y);
        foreach (var p in AiTeam.Installed().Where(p => p is not LocalProvider)) _ai.Items.Add(new Opt(p.Key, p.Name));
        _edit.Controls.Add(new InputHost(_ai, Ui.S(220)) { Location = new Point(lw, y) }); y += Ui.S(42);
        L(Lang.T("資料夾"), y);
        var pick = new FancyButton { Text = Lang.T("揀…"), Kind = BtnKind.Default, Font = Ui.F(9.25f), Bounds = new Rectangle(lw, y, Ui.S(70), Ui.S(32)) };
        var clear = new FancyButton { Text = Lang.T("唔使"), Kind = BtnKind.Ghost, Font = Ui.F(9.25f), Bounds = new Rectangle(lw + Ui.S(76), y, Ui.S(70), Ui.S(32)) };
        _folder.Bounds = new Rectangle(lw + Ui.S(154), y + Ui.S(7), fw - Ui.S(154), Ui.S(22)); _folder.ForeColor = Ui.TextDim; _folder.BackColor = Ui.Card;
        pick.Click += (_, _) =>
        {
            using var d = new FolderBrowserDialog { Description = Lang.T("揀一個資料夾：AI 喺入面讀寫檔案同執行指令"), UseDescriptionForTitle = true };
            if (_folderPath != null) d.SelectedPath = _folderPath;
            if (d.ShowDialog(this) == DialogResult.OK) { _folderPath = d.SelectedPath; ShowFolder(); }
        };
        clear.Click += (_, _) => { _folderPath = null; ShowFolder(); };
        _edit.Controls.AddRange(new Control[] { pick, clear, _folder }); y += Ui.S(42);
        L(Lang.T("幾時"), y);
        _kind.Items.AddRange(new object[] { Lang.T("一次"), Lang.T("每日"), Lang.T("每星期"), Lang.T("每幾個鐘") });
        _edit.Controls.Add(new InputHost(_kind, Ui.S(140)) { Location = new Point(lw, y) });
        _date.Bounds = new Rectangle(lw + Ui.S(150), y + Ui.S(4), Ui.S(130), Ui.S(26));
        _time.Bounds = new Rectangle(lw + Ui.S(290), y + Ui.S(4), Ui.S(80), Ui.S(26));
        _hours.Bounds = new Rectangle(lw + Ui.S(150), y + Ui.S(4), Ui.S(70), Ui.S(26));
        _edit.Controls.AddRange(new Control[] { _date, _time, _hours });
        y += Ui.S(40);
        for (int i = 0; i < 7; i++)
        {
            int day = (i + 1) % 7;   // 一至六，跟住日
            _days[day] = new CheckBox { Text = ScheduleTask.DayName(day), ForeColor = Ui.Text, BackColor = Ui.Card, AutoSize = true, Location = new Point(lw + i * Ui.S(50), y) };
            _edit.Controls.Add(_days[day]);
        }
        y += Ui.S(34);
        _on.Text = Lang.T("開啟呢個排程"); _on.ForeColor = Ui.Text; _on.BackColor = Ui.Card; _on.Location = new Point(lw, y);
        _edit.Controls.Add(_on); y += Ui.S(32);
        _status.Bounds = new Rectangle(lw, y, fw, Ui.S(40)); _status.ForeColor = Ui.TextFaint; _status.BackColor = Ui.Card; _status.Font = Ui.F(9f);
        _edit.Controls.Add(_status);
        _kind.SelectedIndexChanged += (_, _) => SyncKind();

        int by = _edit.Height - Ui.S(34);
        var save = new FancyButton { Text = Lang.T("儲存"), Kind = BtnKind.Primary, Font = Ui.F(9.5f), Bounds = new Rectangle(ew - Ui.S(96), by, Ui.S(96), Ui.S(32)) };
        var run = new FancyButton { Text = Lang.T("立即執行"), Kind = BtnKind.Default, Font = Ui.F(9.5f), Bounds = new Rectangle(ew - Ui.S(204), by, Ui.S(100), Ui.S(32)) };
        var del = new FancyButton { Text = Lang.T("刪除"), Kind = BtnKind.Ghost, Font = Ui.F(9.5f), Bounds = new Rectangle(lw, by, Ui.S(80), Ui.S(32)) };
        save.Click += (_, _) => Save();
        run.Click += async (_, _) =>
        {
            if (!Save()) return;
            var t = _cur!;
            run.Enabled = false;
            _status.Text = Lang.T("執行緊…完成之後會喺對話清單出現。");
            try { await _runNow(t); } finally { if (!IsDisposed) { run.Enabled = true; Show(t); } }
        };
        del.Click += (_, _) =>
        {
            if (_cur == null) return;
            if (MessageBox.Show(this, Lang.F("刪除排程「{0}」？", _cur.Name), Program.AppName, MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            ScheduleStore.All.Remove(_cur);
            ScheduleStore.Save();
            _cur = null;
            Reload();
        };
        _edit.Controls.AddRange(new Control[] { save, run, del });
        HandleCreated += (_, _) => DarkTheme.DarkTitleBar(this);
        Reload();
        if (ScheduleStore.All.Count == 0) NewTask();
    }

    private sealed record Opt(string Key, string Label) { public override string ToString() => Label; }

    private void Reload()
    {
        _list.Items.Clear();
        foreach (var t in ScheduleStore.All) _list.Items.Add(t);
        if (_cur != null && _list.Items.Contains(_cur)) _list.SelectedItem = _cur;
        else if (_list.Items.Count > 0) _list.SelectedIndex = 0;
        _edit.Visible = _list.Items.Count > 0 || _cur != null;
    }

    private void NewTask()
    {
        var t = new ScheduleTask { Name = Lang.T("新排程"), Provider = (_ai.Items.Count > 0 ? ((Opt)_ai.Items[0]).Key : "claude") };
        _cur = t;
        _list.ClearSelected();
        _edit.Visible = true;
        Show(t);
        _name.Focus();
        _name.SelectAll();
    }

    private void Show(ScheduleTask t)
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
        Reload();
        Show(t);
        return true;
    }

    private void DrawItem(object? sender, DrawItemEventArgs e)
    {
        var g = e.Graphics;
        using (var bg = new SolidBrush(Ui.Panel)) g.FillRectangle(bg, e.Bounds);
        if (e.Index < 0 || e.Index >= _list.Items.Count) return;
        var t = (ScheduleTask)_list.Items[e.Index];
        bool sel = (e.State & DrawItemState.Selected) != 0;
        if (sel) using (var b = new SolidBrush(Ui.CardHi)) g.FillRectangle(b, e.Bounds);
        var f = TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine;
        int x = e.Bounds.X + Ui.S(12), w = e.Bounds.Width - Ui.S(20);
        TextRenderer.DrawText(g, (t.Enabled ? "" : "⏸ ") + t.Name, Ui.F(9.75f), new Rectangle(x, e.Bounds.Y + Ui.S(5), w, Ui.S(20)), t.Enabled ? Ui.Text : Ui.TextFaint, f);
        TextRenderer.DrawText(g, t.Describe() + " · " + AiProvider.Get(t.Provider).Name, Ui.F(8.5f), new Rectangle(x, e.Bounds.Y + Ui.S(25), w, Ui.S(16)), Ui.TextFaint, f);
    }
}
