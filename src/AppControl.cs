using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;
using MultiTool.UI;

namespace MultiTool.Ai;

// =====================================================================
//  俾 AI 用工具箱嘅工具（通用）：讀工具頁 / 彈出視窗有乜掣、欄位、清單（有編號），
//  再撳掣、填欄位。咁每個工具嘅所有功能 AI 都用得，以後加功能都唔使再寫接口。
//  內置網頁做嘅工具（文書、設計、網頁工具）入面睇唔到，要用控制電腦。
// =====================================================================

internal static class AppControl
{
    private static readonly Dictionary<int, WeakReference<Control>> Ids = new();
    private static int _next;
    /// <summary>最近一次 app_view 嘅工具代號（權限同顯示用）。</summary>
    private static readonly Dictionary<int, string> IdTool = new();

    /// <summary>喺 UI thread 做嘢再等結果（MCP 喺背景 thread 收到要求）。</summary>
    public static Task<T> OnUi<T>(Func<T> f)
    {
        var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        var form = MainForm.Instance;
        if (form == null || form.IsDisposed) { tcs.SetException(new InvalidOperationException("App window not ready")); return tcs.Task; }
        form.BeginInvoke(() => { try { tcs.SetResult(f()); } catch (Exception ex) { tcs.SetException(ex); } });
        return tcs.Task;
    }

    /// <summary>已安裝嘅工具（代號=名稱），AI 用嚟揀。</summary>
    public static string ToolList() =>
        string.Join("、", Extensions.All.Where(e => Extensions.IsInstalled(e.Id)).Select(e => e.Id + "=" + e.Name));

    public static string ToolName(string id) => Extensions.All.FirstOrDefault(e => e.Id == id)?.Name ?? id;

    /// <summary>有冇彈出咗嘅視窗（對話框）：有就 AI 要先處理佢。</summary>
    private static Form? OpenDialog() =>
        Application.OpenForms.Cast<Form>().LastOrDefault(f => f.Visible && f != MainForm.Instance && f.Modal);

    /// <summary>讀工具頁（或者而家彈出咗嘅對話框）嘅介面。</summary>
    public static string View(string tool)
    {
        if (!Extensions.IsInstalled(tool)) return "Unknown or not installed tool: " + tool + ". Installed: " + ToolList();
        Ids.Clear(); IdTool.Clear(); _next = 0;
        var sb = new StringBuilder();
        Control root;
        if (OpenDialog() is { } dlg)
        {
            root = dlg;
            sb.AppendLine($"[Dialog open: \"{dlg.Text}\" — handle it first]");
        }
        else
        {
            MainForm.Instance!.OpenTool(tool);
            root = MainForm.Instance.ToolRoot(tool) ?? throw new InvalidOperationException("Tool page not found");
            sb.AppendLine($"[Tool: {ToolName(tool)} ({tool})]");
        }
        Dump(root, tool, sb, 0);
        string text = sb.ToString();
        if (text.Length > 12000) text = text[..12000] + "\n…(truncated)";
        return text + "\nUse app_click / app_set with the [id] numbers. Ids change after every app_view.";
    }

    private static void Dump(Control c, string tool, StringBuilder sb, int depth)
    {
        if (!c.Visible || depth > 40) return;
        string indent = new(' ', Math.Min(depth, 10));
        string? line = Describe(c, tool);
        if (line != null) sb.Append(indent).AppendLine(line);
        if (c.GetType().Name is "ChatView" or "Wv2Host") { sb.Append(indent).AppendLine("(web content: not readable here)"); return; }
        if (c is TextBoxBase or ComboBox or ListBox or NumericUpDown or DateTimePicker) return;   // 入面嘅子控件唔使
        foreach (Control k in c.Controls.Cast<Control>().OrderBy(k => k.Top).ThenBy(k => k.Left)) Dump(k, tool, sb, depth + 1);
    }

    private static int Id(Control c, string tool)
    {
        int id = ++_next;
        Ids[id] = new WeakReference<Control>(c);
        IdTool[id] = tool;
        return id;
    }

    private static string Clip(string s, int n = 80)
    {
        s = s.Replace("\r", " ").Replace("\n", " ").Trim();
        return s.Length > n ? s[..n] + "…" : s;
    }

    /// <summary>一個控件 → 一行描述（有得操作嘅先有編號）；冇嘢講就 null。</summary>
    private static string? Describe(Control c, string tool)
    {
        string t = Clip(c.Text ?? "");
        string state = c.Enabled ? "" : " (disabled)";
        switch (c)
        {
            case CheckBox cb: return $"[{Id(c, tool)}] checkbox \"{t}\" = {(cb.Checked ? "on" : "off")}{state}";
            case RadioButton rb: return $"[{Id(c, tool)}] radio \"{t}\" = {(rb.Checked ? "selected" : "-")}{state}";
            case ButtonBase: return t.Length > 0 ? $"[{Id(c, tool)}] button \"{t}\"{state}" : null;
            case TextBoxBase tb:
                string ph = c is TextBox tx && tx.PlaceholderText is { Length: > 0 } p ? $" (hint: {Clip(p, 40)})" : "";
                bool pw = c is TextBox t2 && (t2.UseSystemPasswordChar || t2.PasswordChar != '\0');
                return $"[{Id(c, tool)}] text = \"{(pw ? "***" : Clip(tb.Text, 200))}\"{ph}{(tb.ReadOnly ? " (read-only)" : "")}{state}";
            case ComboBox co:
                var opts = co.Items.Cast<object>().Select(o => Clip(co.GetItemText(o), 30)).Take(25);
                return $"[{Id(c, tool)}] dropdown = \"{Clip(co.Text, 60)}\" options: {string.Join(" | ", opts)}{state}";
            case NumericUpDown nu: return $"[{Id(c, tool)}] number = {nu.Value} (min {nu.Minimum}, max {nu.Maximum}){state}";
            case DateTimePicker dp: return $"[{Id(c, tool)}] date = {dp.Value:yyyy-MM-dd HH:mm}{state}";
            case ListBox lb:
                var items = lb.Items.Cast<object>().Select((o, i) => (i == lb.SelectedIndex ? "*" : "") + Clip(lb.GetItemText(o), 50)).Take(30);
                return $"[{Id(c, tool)}] list ({lb.Items.Count} items, set value = item text to select): {string.Join(" | ", items)}";
            case Label: return t.Length > 0 ? $"\"{t}\"" : null;
            case Panel or Form or GroupBox or SplitContainer or TabControl or UserControl or ScrollableControl:
                return c is CardPanel cp && cp.Title is { Length: > 0 } title ? $"== {Clip(title)} ==" : null;
        }
        // 自己畫嘅掣（例如側欄項目、圖示掣、卡片）：有手指游標當可以撳
        if (c.Cursor == Cursors.Hand && c.Controls.Count == 0)
        {
            string name = t.Length > 0 ? t : c.AccessibleName is { Length: > 0 } an ? an : "";
            return name.Length > 0 ? $"[{Id(c, tool)}] button \"{name}\"{state}" : $"[{Id(c, tool)}] button (icon){state}";
        }
        return t.Length > 0 && c.Controls.Count == 0 ? $"\"{t}\"" : null;
    }

    public static (Control C, string Tool)? Get(int id)
    {
        if (!Ids.TryGetValue(id, out var w) || !w.TryGetTarget(out var c) || c.IsDisposed) return null;
        return (c, IdTool.TryGetValue(id, out var t) ? t : "");
    }

    private static readonly MethodInfo OnClick = typeof(Control).GetMethod("OnClick", BindingFlags.Instance | BindingFlags.NonPublic)!;
    private static readonly MethodInfo OnLeave = typeof(Control).GetMethod("OnLeave", BindingFlags.Instance | BindingFlags.NonPublic)!;

    /// <summary>撳：唔等佢做完（可能會彈出對話框），交返俾 UI 慢慢做。</summary>
    public static string Click(Control c)
    {
        if (!c.Visible || !c.Enabled) return "That control is hidden or disabled.";
        c.BeginInvoke(() =>
        {
            try
            {
                switch (c)
                {
                    case CheckBox cb: cb.Checked = !cb.Checked; break;
                    case RadioButton rb: rb.Checked = true; break;
                    case Button b: b.PerformClick(); break;
                    default: OnClick.Invoke(c, new object[] { EventArgs.Empty }); break;
                }
            }
            catch (Exception ex) { AppPaths.LogError("AI 撳掣", ex); }
        });
        return "Clicked. Call app_view again to see the result (a dialog may have opened).";
    }

    public static string Set(Control c, string value)
    {
        if (!c.Visible || !c.Enabled) return "That control is hidden or disabled.";
        switch (c)
        {
            case TextBoxBase tb:
                if (tb.ReadOnly) return "That text box is read-only.";
                tb.Text = value;
                try { OnLeave.Invoke(c, new object[] { EventArgs.Empty }); } catch { }
                return "Text set.";
            case ComboBox co:
            {
                var items = co.Items.Cast<object>().ToList();
                var hit = items.FirstOrDefault(o => string.Equals(co.GetItemText(o), value, StringComparison.OrdinalIgnoreCase))
                          ?? items.FirstOrDefault(o => co.GetItemText(o).Contains(value, StringComparison.OrdinalIgnoreCase));
                if (hit != null) { co.SelectedItem = hit; return "Selected: " + co.GetItemText(hit); }
                if (co.DropDownStyle != ComboBoxStyle.DropDownList) { co.Text = value; return "Text set."; }
                return "No such option. Options: " + string.Join(" | ", items.Select(co.GetItemText));
            }
            case ListBox lb:
            {
                var items = lb.Items.Cast<object>().ToList();
                int i = items.FindIndex(o => lb.GetItemText(o).Contains(value, StringComparison.OrdinalIgnoreCase));
                if (i < 0) return "No such item.";
                lb.SelectedIndex = i;
                return "Selected: " + lb.GetItemText(items[i]);
            }
            case NumericUpDown nu:
                if (!decimal.TryParse(value, out var d)) return "Not a number.";
                nu.Value = Math.Clamp(d, nu.Minimum, nu.Maximum);
                return "Number set to " + nu.Value;
            case DateTimePicker dp:
                if (!DateTime.TryParse(value, out var dt)) return "Not a date/time.";
                dp.Value = dt;
                return "Date set.";
            case CheckBox cb:
                cb.Checked = value.Trim().ToLowerInvariant() is "on" or "true" or "1" or "yes";
                return "Checkbox " + (cb.Checked ? "on" : "off");
            default:
                return "This control has no value to set; use app_click.";
        }
    }
}
