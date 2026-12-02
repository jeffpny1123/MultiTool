using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using MultiTool.UI;

namespace MultiTool.Ai;

/// <summary>
/// AI 助手嘅對話區（內置網頁）：Markdown 排版、程式碼框（有「複製」掣）、
/// 同埋 AI 用 ```form 寫嘅問卷（揀完撳「提交」就當你嘅回覆傳出去）。
/// </summary>
internal sealed class ChatView : Panel
{
    // 注意：呢個 class 唔可以直接用 WebView2 型別（DLL 要等 WebView2Lib.Prepare 之後先搵到），全部放喺 ChatWeb
    private ChatWeb? _web;
    private readonly List<string> _queue = new();
    private int _next;

    /// <summary>問卷撳咗「提交」：要傳俾 AI 嘅文字。</summary>
    public event Action<string>? Answer;
    /// <summary>拖咗檔案入嚟（當附件）。</summary>
    public event Action<string[]>? FilesDropped;
    /// <summary>撳咗「打開工具」連結（工具代號）。</summary>
    public event Action<string>? OpenTool;
    /// <summary>權限卡撳咗：(編號, once / app / all / deny)。</summary>
    public event Action<int, string>? PermAnswer;

    public ChatView()
    {
        BackColor = Ui.Bg;
        HandleCreated += async (_, _) => await InitAsync();
    }

    private async Task InitAsync()
    {
        if (_web != null) return;
        if (!MultiTool.Mail.WebView2Lib.Prepare())
        {
            Controls.Add(new Label
            {
                Text = Lang.T("要安裝 Microsoft Edge WebView2 Runtime 先顯示到對話。"), Dock = DockStyle.Fill,
                ForeColor = Ui.TextDim, BackColor = Ui.Bg, TextAlign = ContentAlignment.MiddleCenter
            });
            return;
        }
        try
        {
            _web = await ChatWeb.CreateAsync(this, _queue, t => Answer?.Invoke(t), f => FilesDropped?.Invoke(f), Html(),
                id => OpenTool?.Invoke(id),
                p => { int i = p.IndexOf(':'); if (i > 0 && int.TryParse(p[..i], out int id)) PermAnswer?.Invoke(id, p[(i + 1)..]); });
        }
        catch (Exception ex) { AppPaths.LogError("AI 對話區", ex); }
    }

    private void Post(object o)
    {
        if (InvokeRequired) { try { BeginInvoke(() => Post(o)); } catch { } return; }
        string j = JsonSerializer.Serialize(o);
        if (_web is { Ready: true }) _web.Send(j);
        else _queue.Add(j);
    }

    public void Clear() => Post(new { t = "clear" });

    /// <summary>加一段訊息；kind = user / ai / error。回傳編號（可以用嚟刪）。</summary>
    public int AddMsg(string who, string text, string kind)
    {
        int id = ++_next;
        Post(new { t = "msg", id, who, text, kind });
        return id;
    }

    /// <summary>加一行灰字（系統訊息）。</summary>
    public int AddSys(string text)
    {
        int id = ++_next;
        Post(new { t = "msg", id, who = "", text, kind = "sys" });
        return id;
    }

    public void Remove(int id) => Post(new { t = "remove", id });

    /// <summary>進度卡：轉圈 + 而家做緊乜 + 計時；之後可以加工作清單。</summary>
    public int AddProgress(string title)
    {
        int id = ++_next;
        Post(new { t = "prog", id, act = title });
        return id;
    }

    public void UpdateProgress(int id, string act, string[][] todos, int steps) => Post(new { t = "progupd", id, act, todos, steps });

    /// <summary>做完：拎走轉圈同計時；有工作清單就留低（全部打剔），冇就成張卡拎走。</summary>
    public void EndProgress(int id) => Post(new { t = "progend", id });

    /// <summary>權限卡：AI 想做乜 + 允許一次 / 呢個對話一律允許 / 拒絕。</summary>
    public int AddPerm(string text, string app, bool simple = false)
    {
        int id = ++_next;
        Post(new { t = "perm", id, text, app, simple });
        return id;
    }

    private static string Css(Color c) => $"#{c.R:X2}{c.G:X2}{c.B:X2}";

    private static string Html()
    {
        var labels = JsonSerializer.Serialize(new
        {
            copy = Lang.T("複製"), copied = Lang.T("已複製"), submit = Lang.T("提交"), submitted = Lang.T("已提交"),
            reply = Lang.T("問卷回覆"), other = Lang.T("其他："),
            once = Lang.T("允許一次"), always = Lang.T("呢個對話一律允許"), all = Lang.T("全部程式都允許"), deny = Lang.T("拒絕"),
            allowed = Lang.T("已允許"), denied = Lang.T("已拒絕"), perm = Lang.T("需要你批准"),
            steps = Lang.T("{0} 步"), sec = Lang.T("{0} 秒"), min = Lang.T("{0} 分 {1} 秒"),
        });
        return HtmlTemplate
            .Replace("%BG%", Css(Ui.Bg)).Replace("%CARD%", Css(Ui.Card)).Replace("%CARDHI%", Css(Ui.CardHi))
            .Replace("%TEXT%", Css(Ui.Text)).Replace("%DIM%", Css(Ui.TextDim)).Replace("%FAINT%", Css(Ui.TextFaint))
            .Replace("%BORDER%", Css(Ui.Border)).Replace("%ACCENT%", Css(Ui.Accent)).Replace("%DANGER%", Css(Ui.Danger))
            .Replace("%INPUT%", Css(Ui.Input)).Replace("%SCHEME%", Ui.Light ? "light" : "dark")
            .Replace("%LABELS%", labels);
    }

    private const string HtmlTemplate = """
<!doctype html>
<html><head><meta charset="utf-8">
<style>
:root{color-scheme:%SCHEME%;--bg:%BG%;--card:%CARD%;--cardhi:%CARDHI%;--text:%TEXT%;--dim:%DIM%;--faint:%FAINT%;--border:%BORDER%;--accent:%ACCENT%;--danger:%DANGER%;--input:%INPUT%}
*{box-sizing:border-box}
html,body{margin:0;background:var(--bg);color:var(--text);font:14.5px/1.65 "Segoe UI","Microsoft JhengHei UI","Microsoft YaHei UI",sans-serif}
#log{padding:8px 4px 24px}
::-webkit-scrollbar{width:10px;height:10px}
::-webkit-scrollbar-track{background:transparent}
::-webkit-scrollbar-thumb{background:var(--border);border-radius:6px;border:2px solid var(--bg)}
::-webkit-scrollbar-thumb:hover{background:var(--faint)}
.m{margin:14px 0}
.m.sys{color:var(--faint);font-size:12.5px;white-space:pre-wrap;margin:8px 0}
.who{font-size:12.5px;font-weight:600;color:var(--dim);margin-bottom:4px}
.m.error .who{color:var(--danger)}
.m.user{display:flex;justify-content:flex-end}
.m.user .bubble{background:var(--cardhi);border-radius:14px;padding:8px 14px;max-width:80%;white-space:pre-wrap;word-wrap:break-word}
.m.error .body{color:var(--danger);white-space:pre-wrap}
.body p{margin:0 0 10px}
.body h1,.body h2,.body h3,.body h4{margin:16px 0 8px;line-height:1.3}
.body h1{font-size:20px}.body h2{font-size:18px}.body h3{font-size:16px}.body h4{font-size:15px}
.body ul,.body ol{margin:0 0 10px;padding-left:24px}
.body li{margin:2px 0}
.body blockquote{margin:0 0 10px;padding:2px 12px;border-left:3px solid var(--border);color:var(--dim)}
.body hr{border:0;border-top:1px solid var(--border);margin:14px 0}
.body a{color:var(--accent);text-decoration:none;cursor:pointer}
.body a:hover{text-decoration:underline}
.body a.tool{display:inline-block;margin:4px 6px 4px 0;padding:5px 12px;border:1px solid var(--accent);border-radius:8px;color:var(--accent);font-weight:600;text-decoration:none}
.body a.tool:hover{background:var(--accent);color:#fff}
.body code.i{font-family:"Cascadia Mono",Consolas,monospace;font-size:13px;background:var(--card);border:1px solid var(--border);border-radius:5px;padding:1px 5px}
.body table{border-collapse:collapse;margin:0 0 12px;font-size:13.5px}
.body th,.body td{border:1px solid var(--border);padding:5px 10px;text-align:left}
.body th{background:var(--card)}
.code{border:1px solid var(--border);border-radius:10px;margin:0 0 12px;overflow:hidden;background:var(--card)}
.code .bar{display:flex;justify-content:space-between;align-items:center;padding:4px 8px 4px 12px;font-size:12px;color:var(--faint);border-bottom:1px solid var(--border)}
.code pre{margin:0;padding:12px 14px;overflow:auto;font:13px/1.5 "Cascadia Mono",Consolas,monospace;color:var(--text)}
button.cp,.tools button{background:none;border:1px solid transparent;color:var(--dim);border-radius:6px;font:12px "Segoe UI",sans-serif;padding:3px 8px;cursor:pointer}
button.cp:hover,.tools button:hover{background:var(--cardhi);color:var(--text)}
.tools{margin-top:2px;opacity:0;transition:opacity .15s}
.m.ai:hover .tools{opacity:1}
.form{border:1px solid var(--border);border-radius:12px;background:var(--card);padding:14px 16px;margin:0 0 12px}
.form .title{font-weight:600;margin-bottom:8px}
.form .q{margin:10px 0 6px;font-weight:500}
.form label{display:flex;gap:8px;align-items:flex-start;padding:5px 8px;border-radius:8px;cursor:pointer}
.form label:hover{background:var(--cardhi)}
.form input[type=radio],.form input[type=checkbox]{margin-top:5px;accent-color:var(--accent)}
.form textarea,.form input.o{width:100%;background:var(--input);color:var(--text);border:1px solid var(--border);border-radius:8px;padding:6px 10px;font:inherit;resize:vertical}
.form input.o{margin-top:2px}
.form .go{margin-top:12px;background:var(--accent);color:#fff;border:0;border-radius:8px;padding:7px 18px;font:600 13.5px "Segoe UI",sans-serif;cursor:pointer}
.form .go:disabled{background:var(--cardhi);color:var(--faint);cursor:default}
.form.done{opacity:.75}
.prog{border:1px solid var(--border);border-radius:12px;background:var(--card);padding:10px 14px;margin:10px 0}
.prog .hd{display:flex;align-items:center;gap:10px;color:var(--dim);font-size:13px}
.prog .hd .a{flex:1;min-width:0;overflow:hidden;text-overflow:ellipsis;white-space:nowrap;color:var(--text)}
.prog .hd .tm{color:var(--faint);font-size:12px;white-space:nowrap}
.prog .sp{width:14px;height:14px;border:2px solid var(--border);border-top-color:var(--accent);border-radius:50%;animation:spin .8s linear infinite;flex:none}
@keyframes spin{to{transform:rotate(360deg)}}
.prog ul{list-style:none;margin:8px 0 0;padding:0}
.prog li{display:flex;gap:10px;align-items:flex-start;padding:3px 0;color:var(--faint);font-size:13.5px}
.prog li .ic{width:16px;flex:none;text-align:center}
.prog li.in_progress{color:var(--text);font-weight:600}
.prog li.in_progress .ic{color:var(--accent)}
.prog li.completed{color:var(--dim)}
.prog li.completed .ic{color:#2bb673}
.prog.done .hd{display:none}
.prog.done ul{margin-top:0}
.perm{border:1px solid var(--accent);border-radius:12px;background:var(--card);padding:12px 16px;margin:10px 0}
.perm .t{font-size:12px;color:var(--accent);font-weight:600;margin-bottom:4px}
.perm .x{margin-bottom:10px}
.perm .bs{display:flex;gap:8px;flex-wrap:wrap}
.perm button{border:1px solid var(--border);background:var(--cardhi);color:var(--text);border-radius:8px;padding:6px 14px;font:13px "Segoe UI",sans-serif;cursor:pointer}
.perm button.ok{background:var(--accent);border-color:var(--accent);color:#fff}
.perm button:hover{filter:brightness(1.15)}
.perm.done{border-color:var(--border);opacity:.8}
.perm .r{color:var(--dim);font-size:12.5px}
</style></head>
<body><div id="log"></div>
<script>
const L = %LABELS%;
const log = document.getElementById('log');
const send = (t, v) => chrome.webview.postMessage({ t, v });
const esc = s => s.replace(/&/g,'&amp;').replace(/</g,'&lt;').replace(/>/g,'&gt;').replace(/"/g,'&quot;');
const nearBottom = () => window.innerHeight + window.scrollY >= document.body.scrollHeight - 80;

function inline(s) {
  const codes = [];
  s = s.replace(/`([^`\n]+)`/g, (_, c) => { codes.push(c); return '\u0000' + (codes.length - 1) + '\u0000'; });
  s = esc(s);
  s = s.replace(/\[([^\]\n]+)\]\((rabi-tool:[^\s)]+)\)/g, (_, t, u) => '<a class="tool" data-u="' + u + '">' + t + '</a>');
  s = s.replace(/\[([^\]\n]+)\]\((https?:\/\/[^\s)]+)\)/g, (_, t, u) => '<a data-u="' + u + '">' + t + '</a>');
  s = s.replace(/(^|[\s(])(https?:\/\/[^\s<)]+)/g, (_, a, u) => a + '<a data-u="' + u + '">' + u + '</a>');
  s = s.replace(/\*\*([^*\n]+)\*\*/g, '<b>$1</b>').replace(/__([^_\n]+)__/g, '<b>$1</b>');
  s = s.replace(/(^|[^*\w])\*([^*\n]+)\*(?!\w)/g, '$1<i>$2</i>');
  s = s.replace(/~~([^~\n]+)~~/g, '<s>$1</s>');
  return s.replace(/\u0000(\d+)\u0000/g, (_, i) => '<code class="i">' + esc(codes[+i]) + '</code>');
}

function blocks(text) {
  const lines = text.split('\n');
  let html = '', para = [], list = null;
  const flushP = () => { if (para.length) { html += '<p>' + para.map(inline).join('<br>') + '</p>'; para = []; } };
  const flushL = () => { if (list) { html += '<' + list.tag + '>' + list.items.map(x => '<li>' + inline(x) + '</li>').join('') + '</' + list.tag + '>'; list = null; } };
  for (let i = 0; i < lines.length; i++) {
    const ln = lines[i];
    let m;
    if (!ln.trim()) { flushP(); flushL(); continue; }
    if ((m = ln.match(/^(#{1,4})\s+(.*)$/))) { flushP(); flushL(); html += '<h' + m[1].length + '>' + inline(m[2]) + '</h' + m[1].length + '>'; continue; }
    if (/^\s*(-{3,}|\*{3,}|_{3,})\s*$/.test(ln)) { flushP(); flushL(); html += '<hr>'; continue; }
    if (/^\s*\|.*\|\s*$/.test(ln) && i + 1 < lines.length && /^\s*\|?\s*:?-{2,}/.test(lines[i + 1])) {
      flushP(); flushL();
      const cells = r => r.trim().replace(/^\||\|$/g, '').split('|').map(c => c.trim());
      let t = '<table><tr>' + cells(ln).map(c => '<th>' + inline(c) + '</th>').join('') + '</tr>';
      i += 2;
      while (i < lines.length && /^\s*\|.*\|\s*$/.test(lines[i])) { t += '<tr>' + cells(lines[i]).map(c => '<td>' + inline(c) + '</td>').join('') + '</tr>'; i++; }
      i--; html += t + '</table>'; continue;
    }
    if ((m = ln.match(/^\s*>\s?(.*)$/))) { flushP(); flushL(); html += '<blockquote>' + inline(m[1]) + '</blockquote>'; continue; }
    if ((m = ln.match(/^\s*[-*+]\s+(.*)$/))) { flushP(); if (!list || list.tag !== 'ul') { flushL(); list = { tag: 'ul', items: [] }; } list.items.push(m[1]); continue; }
    if ((m = ln.match(/^\s*\d+[.)]\s+(.*)$/))) { flushP(); if (!list || list.tag !== 'ol') { flushL(); list = { tag: 'ol', items: [] }; } list.items.push(m[1]); continue; }
    if (list && /^\s{2,}\S/.test(ln)) { list.items[list.items.length - 1] += ' ' + ln.trim(); continue; }
    flushL(); para.push(ln);
  }
  flushP(); flushL();
  return html;
}

function codeBox(lang, code) {
  const d = document.createElement('div');
  d.className = 'code';
  const bar = document.createElement('div'); bar.className = 'bar';
  const name = document.createElement('span'); name.textContent = lang || 'code';
  const b = document.createElement('button'); b.className = 'cp'; b.textContent = L.copy;
  b.onclick = () => { send('copy', code); b.textContent = L.copied; setTimeout(() => b.textContent = L.copy, 1500); };
  bar.append(name, b);
  const pre = document.createElement('pre'); pre.textContent = code;
  d.append(bar, pre);
  return d;
}

// AI 用 ```form 寫 JSON：{"title":"…","questions":[{"q":"…","type":"single|multi|text","options":["…"]}]}
function form(spec) {
  const f = document.createElement('div'); f.className = 'form';
  if (spec.title) { const t = document.createElement('div'); t.className = 'title'; t.textContent = spec.title; f.append(t); }
  const qs = (spec.questions || spec.items || []).map((q, i) => {
    const qd = document.createElement('div');
    const label = q.q || q.question || q.label || '';
    const type = (q.type || (q.options || q.choices ? 'single' : 'text')).toLowerCase();
    const opts = q.options || q.choices || [];
    const h = document.createElement('div'); h.className = 'q'; h.textContent = (i + 1) + '. ' + label; qd.append(h);
    const inputs = [];
    let other = null;
    if (type === 'text') {
      const ta = document.createElement('textarea'); ta.rows = 2; qd.append(ta);
      f.append(qd);
      return { label, get: () => ta.value.trim() };
    }
    const name = 'q' + Math.random().toString(36).slice(2);
    opts.forEach(o => {
      const lb = document.createElement('label');
      const inp = document.createElement('input'); inp.type = type === 'multi' ? 'checkbox' : 'radio'; inp.name = name; inp.value = String(o);
      const sp = document.createElement('span'); sp.textContent = String(o);
      lb.append(inp, sp); qd.append(lb); inputs.push(inp);
    });
    if (q.other) { other = document.createElement('input'); other.className = 'o'; other.placeholder = L.other; qd.append(other); }
    f.append(qd);
    return { label, get: () => [...inputs.filter(x => x.checked).map(x => x.value), ...(other && other.value.trim() ? [other.value.trim()] : [])].join('、') };
  });
  const go = document.createElement('button'); go.className = 'go'; go.textContent = spec.submit || L.submit;
  go.onclick = () => {
    const lines = qs.map((q, i) => (i + 1) + '. ' + q.label + '：' + (q.get() || '—'));
    send('answer', '【' + L.reply + '】' + (spec.title ? spec.title : '') + '\n' + lines.join('\n'));
    go.disabled = true; go.textContent = L.submitted; f.classList.add('done');
    f.querySelectorAll('input,textarea').forEach(x => x.disabled = true);
  };
  f.append(go);
  return f;
}

function render(text, into) {
  const re = /```([\w+#.-]*)[^\n]*\n([\s\S]*?)(?:```|$)/g;
  let last = 0, m;
  const addText = t => { if (t.trim()) { const d = document.createElement('div'); d.innerHTML = blocks(t); into.append(...d.childNodes); } };
  while ((m = re.exec(text))) {
    addText(text.slice(last, m.index));
    const lang = m[1].toLowerCase(), code = m[2].replace(/\n$/, '');
    let done = false;
    if (lang === 'form') { try { into.append(form(JSON.parse(code))); done = true; } catch (e) { } }
    if (!done) into.append(codeBox(m[1], code));
    last = re.lastIndex;
  }
  addText(text.slice(last));
}

const progs = {};
const fmtT = s => s < 60 ? L.sec.replace('{0}', s) : L.min.replace('{0}', Math.floor(s / 60)).replace('{1}', s % 60);
function progNew(m) {
  const d = document.createElement('div'); d.className = 'prog'; d.dataset.id = m.id;
  d.innerHTML = '<div class="hd"><div class="sp"></div><div class="a"></div><div class="tm"></div></div><ul></ul>';
  d.querySelector('.a').textContent = m.act;
  const start = Date.now();
  const tick = () => { const s = Math.floor((Date.now() - start) / 1000); const p = progs[m.id]; d.querySelector('.tm').textContent = fmtT(s) + (p && p.steps ? ' · ' + L.steps.replace('{0}', p.steps) : ''); };
  progs[m.id] = { el: d, timer: setInterval(tick, 1000), steps: 0 };
  tick();
  log.append(d); window.scrollTo(0, document.body.scrollHeight);
}
function progUpd(m) {
  const p = progs[m.id]; if (!p) return;
  const stick = nearBottom();
  p.steps = m.steps || 0;
  p.el.querySelector('.a').textContent = m.act;
  const ul = p.el.querySelector('ul'); ul.innerHTML = '';
  (m.todos || []).forEach(([text, st]) => {
    const li = document.createElement('li'); li.className = st;
    const ic = document.createElement('span'); ic.className = 'ic'; ic.textContent = st === 'completed' ? '✓' : st === 'in_progress' ? '◐' : '○';
    const tx = document.createElement('span'); tx.textContent = text;
    li.append(ic, tx); ul.append(li);
  });
  if (stick) window.scrollTo(0, document.body.scrollHeight);
}
function progEnd(m) {
  const p = progs[m.id]; if (!p) return;
  clearInterval(p.timer);
  const ul = p.el.querySelector('ul');
  if (ul.children.length) p.el.classList.add('done'); else p.el.remove();
  delete progs[m.id];
}

function perm(m) {
  const d = document.createElement('div'); d.className = 'perm'; d.dataset.id = m.id;
  const t = document.createElement('div'); t.className = 't'; t.textContent = '🖥 ' + L.perm;
  const x = document.createElement('div'); x.className = 'x'; x.textContent = m.text;
  const bs = document.createElement('div'); bs.className = 'bs';
  const mk = (label, v, cls) => { const b = document.createElement('button'); b.textContent = label; if (cls) b.className = cls;
    b.onclick = () => { send('perm', m.id + ':' + v); bs.remove(); const r = document.createElement('div'); r.className = 'r';
      r.textContent = (v === 'deny' ? L.denied : L.allowed) + '：' + label; d.append(r); d.classList.add('done'); }; bs.append(b); };
  mk(L.once, 'once', 'ok'); if (!m.simple) { mk(L.always + (m.app ? '（' + m.app + '）' : ''), 'app'); mk(L.all, 'all'); } mk(L.deny, 'deny');
  d.append(t, x, bs); log.append(d); window.scrollTo(0, document.body.scrollHeight);
}

function add(m) {
  const stick = nearBottom();
  const d = document.createElement('div');
  d.className = 'm ' + m.kind; d.dataset.id = m.id;
  if (m.kind === 'sys') d.textContent = m.text;
  else if (m.kind === 'user') { const b = document.createElement('div'); b.className = 'bubble'; b.textContent = m.text; d.append(b); }
  else {
    if (m.who) { const w = document.createElement('div'); w.className = 'who'; w.textContent = m.who; d.append(w); }
    const body = document.createElement('div'); body.className = 'body';
    if (m.kind === 'error') body.textContent = m.text; else render(m.text, body);
    d.append(body);
    if (m.kind === 'ai') {
      const tools = document.createElement('div'); tools.className = 'tools';
      const b = document.createElement('button'); b.textContent = L.copy;
      b.onclick = () => { send('copy', m.text); b.textContent = L.copied; setTimeout(() => b.textContent = L.copy, 1500); };
      tools.append(b); d.append(tools);
    }
  }
  log.append(d);
  if (stick || m.kind === 'user') window.scrollTo(0, document.body.scrollHeight);
}

chrome.webview.addEventListener('message', e => {
  const m = e.data;
  if (m.t === 'clear') log.innerHTML = '';
  else if (m.t === 'remove') { const d = log.querySelector('[data-id="' + m.id + '"]'); if (d) d.remove(); }
  else if (m.t === 'msg') add(m);
  else if (m.t === 'perm') perm(m);
  else if (m.t === 'prog') progNew(m);
  else if (m.t === 'progupd') progUpd(m);
  else if (m.t === 'progend') progEnd(m);
});
document.addEventListener('click', e => {
  const a = e.target.closest('a[data-u]');
  if (a) { e.preventDefault(); send('open', a.dataset.u); }
});
document.addEventListener('dragover', e => e.preventDefault());
document.addEventListener('drop', e => {
  e.preventDefault();
  if (e.dataTransfer && e.dataTransfer.files.length) chrome.webview.postMessageWithAdditionalObjects({ t: 'files' }, e.dataTransfer.files);
});
</script></body></html>
""";
}

/// <summary>對話區嘅 WebView2 部分（WebView2Lib.Prepare 之後先用）。</summary>
internal sealed class ChatWeb
{
    private CoreWebView2Controller _ctl = null!;
    private bool _loaded;
    public bool Ready { get; private set; }

    public static async Task<ChatWeb> CreateAsync(Control host, List<string> queue, Action<string> answer, Action<string[]> files, string html, Action<string> tool, Action<string> perm)
    {
        var w = new ChatWeb();
        string data = Path.Combine(AppPaths.Data, "webview", "ai");
        Directory.CreateDirectory(data);
        var env = await CoreWebView2Environment.CreateAsync(null, data, MultiTool.Net.Vpn.WvOptions());
        w._ctl = await MultiTool.Net.Vpn.ControllerAsync(env, host.Handle);
        var ctl = w._ctl;
        ctl.DefaultBackgroundColor = Ui.Bg;
        try { ctl.AllowExternalDrop = true; } catch { }
        ctl.Bounds = host.ClientRectangle;
        host.Resize += (_, _) => { try { ctl.Bounds = host.ClientRectangle; } catch { } };
        host.Disposed += (_, _) => { try { ctl.Close(); } catch { } };
        host.VisibleChanged += (_, _) => { try { ctl.IsVisible = host.Visible; } catch { } };
        var wv = ctl.CoreWebView2;
        var st = wv.Settings;
        st.IsScriptEnabled = true;
        st.IsWebMessageEnabled = true;
        st.AreHostObjectsAllowed = false;
        st.AreDevToolsEnabled = false;
        st.IsStatusBarEnabled = false;
        st.AreBrowserAcceleratorKeysEnabled = false;
        st.IsZoomControlEnabled = false;
        st.AreDefaultContextMenusEnabled = true;
        // 對話頁載入咗之後唔准再去其他網頁（連結交俾瀏覽器開）
        wv.NavigationStarting += (_, e) => { if (w._loaded) e.Cancel = true; };
        wv.NewWindowRequested += (_, e) => { e.Handled = true; OpenUrl(e.Uri); };
        wv.WebMessageReceived += (_, e) => OnMessage(e, answer, files, perm, tool);
        wv.NavigationCompleted += (_, _) =>
        {
            w._loaded = true;
            w.Ready = true;
            foreach (var j in queue) wv.PostWebMessageAsJson(j);
            queue.Clear();
        };
        wv.NavigateToString(html);
        return w;
    }

    public void Send(string json)
    {
        try { _ctl.CoreWebView2.PostWebMessageAsJson(json); } catch (Exception ex) { AppPaths.LogError("AI 對話區送出 thread=" + Environment.CurrentManagedThreadId, ex); }
    }

    private static void OnMessage(CoreWebView2WebMessageReceivedEventArgs e, Action<string> answer, Action<string[]> files, Action<string> perm, Action<string> tool)
    {
        try
        {
            using var doc = JsonDocument.Parse(e.WebMessageAsJson);
            var r = doc.RootElement;
            string t = r.TryGetProperty("t", out var x) ? x.GetString() ?? "" : "";
            string v = r.TryGetProperty("v", out var y) && y.ValueKind == JsonValueKind.String ? y.GetString() ?? "" : "";
            switch (t)
            {
                case "copy":
                    if (v.Length > 0) Clipboard.SetText(v);
                    break;
                case "open":
                    if (v.StartsWith("rabi-tool:", StringComparison.OrdinalIgnoreCase)) tool(v[10..]);
                    else OpenUrl(v);
                    break;
                case "answer":
                    if (v.Trim().Length > 0) answer(v);
                    break;
                case "perm":
                    perm(v);
                    break;
                case "files":
                    var paths = new List<string>();
                    if (e.AdditionalObjects != null)
                        foreach (var o in e.AdditionalObjects)
                            if (o is CoreWebView2File f && File.Exists(f.Path)) paths.Add(f.Path);
                    if (paths.Count > 0) files(paths.ToArray());
                    break;
            }
        }
        catch (Exception ex) { AppPaths.LogError("AI 對話區訊息", ex); }
    }

    private static void OpenUrl(string? u)
    {
        if (u == null || !(u.StartsWith("https://", StringComparison.OrdinalIgnoreCase) || u.StartsWith("http://", StringComparison.OrdinalIgnoreCase))) return;
        try { Process.Start(new ProcessStartInfo(u) { UseShellExecute = true }); } catch { }
    }
}

