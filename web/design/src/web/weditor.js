// 網頁工具編輯器：拖放砌網頁（格網吸附）、屬性、圖層、手機版、匯出 React + TypeScript。
import { T, $, el, toast, clamp, popupMenu, numInput } from '../common.js';
import { createDock } from '../dock.js';
import { WebDoc, KINDS, TEMPLATES, COLS, ROW, GAP, newItem, newSection, template, blankDoc, uid, embedUrl } from './wdoc.js';
import { PAD_X, MOBILE_W, lookOf, gridPos, mobileItems, mobileHidden, mobileSize, fontOf, applyCss } from './wstyle.js';
import { WICON } from './wicons.js';

let doc = null;                  // WebDoc
let ui = null;                   // main.js 交嚟嘅 callbacks
let sel = null;                  // 揀咗嘅 id（區塊或者元件）；null = 成頁
let device = 'desktop';          // desktop / mobile
let zoom = 1, autoFit = true;
let showGrid = true, preview = false;
let drag = null;
let clip = null;                 // 內部剪貼簿（元件 JSON）
let editingText = null;
let dock = null, propsEl, layersEl, addEl;
let docTitle = '';

export const wHasDoc = () => !!doc;
export const wIsDirty = () => !!(doc && doc.dirty);
export const wMarkSaved = () => { if (doc) doc.dirty = false; };
export const wCurrentDoc = () => doc;
export const wBlank = () => blankDoc(T);
export function wSetDocTitle(n) { docTitle = n; const t = $('wdtName'); if (t) t.textContent = n; }

// ---------- 開始 ----------
export function mountWeb(callbacks) {
  ui = callbacks;
  const root = $('weditor');
  root.innerHTML =
    '<div id="wopts" class="opts"></div>' +
    '<div id="wwork" class="vwork"><div id="wcenter" class="vcenter"><div class="doctabs"><div class="dtab on"><span id="wdtName"></span><button type="button" class="mini" id="wdtClose">×</button></div></div>' +
    '<div id="wstage" class="wstage"><div id="wpagewrap"><div id="wpage"></div></div></div></div></div>' +
    '<div id="wstatus" class="vstatus"><span id="wsZoom"></span><span id="wsSel"></span><span class="grow"></span><span id="wsHint"></span></div>';
  $('wdtClose').onclick = () => ui.goHome(); $('wdtClose').title = T('ph_close');
  addEl = el('div', 'wadd'); layersEl = el('div', 'wlayers'); propsEl = el('div', 'wprops');
  dock = createDock({
    work: $('wwork'), stage: $('wcenter'), T, key: 'rabi-design-web-layout-v1',
    panels: {
      add: { title: T('w_p_add'), icon: WICON.add, el: addEl, width: 230 },
      layers: { title: T('w_p_layers'), icon: WICON.layers, el: layersEl, weight: 2 },
      props: { title: T('vp_props'), icon: WICON.props, el: propsEl, width: 290 },
    },
    layout: {
      left: { w: 230, groups: [{ tabs: ['add', 'layers'], active: 'add' }] },
      right: { w: 290, groups: [{ tabs: ['props'], active: 'props' }] },
      floats: [], hidden: [],
    },
    onChange: () => { },
  });
  dock.render();
  buildAdd(); buildOpts();
  const st = $('wstage');
  st.addEventListener('pointerdown', onDown);
  addEventListener('pointermove', onMove);
  addEventListener('pointerup', onUp);
  st.addEventListener('dblclick', onDbl);
  st.addEventListener('dragover', onDragOver);
  st.addEventListener('dragleave', e => { if (!st.contains(e.relatedTarget)) clearGhost(); });
  st.addEventListener('drop', onDrop);
  st.addEventListener('wheel', e => { if (e.ctrlKey) { e.preventDefault(); setZoom(zoom * (e.deltaY < 0 ? 1.1 : 1 / 1.1)); } }, { passive: false });
  new ResizeObserver(() => { if (autoFit) fitZoom(); }).observe(st);
  addEventListener('keydown', onKey);
  addEventListener('paste', onPaste);
}

export function wSetDoc(data) {
  doc = new WebDoc(data);
  sel = null; drag = null; editingText = null; device = 'desktop'; preview = false; autoFit = true;
  buildOpts(); render(); fitZoom();
}

// ---------- 選單 ----------
export function wMenus() {
  const has = !!doc, it = selItem(), sc = selSec();
  return [
    {
      label: T('m_file'), items: () => [
        { label: T('w_new'), key: 'Ctrl+N', run: () => ui.newDoc() },
        { label: T('open'), key: 'Ctrl+O', run: () => ui.open() },
        '-',
        { label: T('save'), key: 'Ctrl+S', run: () => ui.save(false), disabled: !has },
        { label: T('saveas'), key: 'Ctrl+Shift+S', run: () => ui.save(true), disabled: !has },
        { label: T('w_export'), key: 'Ctrl+E', run: () => ui.exportAs('zip'), disabled: !has },
        '-',
        { label: T('newwin'), run: () => ui.newWindow() },
        { label: T('ph_close'), run: () => ui.goHome() },
      ]
    },
    {
      label: T('m_edit'), items: () => [
        { label: T('undo') + (doc && doc.undoStack.length ? '：' + doc.undoStack[doc.undoStack.length - 1].label : ''), key: 'Ctrl+Z', run: undo, disabled: !has || !doc.undoStack.length },
        { label: T('redo'), key: 'Ctrl+Y', run: redo, disabled: !has || !doc.redoStack.length },
        '-',
        { label: T('cut'), key: 'Ctrl+X', run: () => { copySel(); delSel(); }, disabled: !it },
        { label: T('copy'), key: 'Ctrl+C', run: copySel, disabled: !it },
        { label: T('paste'), key: 'Ctrl+V', run: pasteSel, disabled: !has || !clip },
        { label: T('w_duplicate'), key: 'Ctrl+D', run: dupSel, disabled: !it && !sc },
        { label: T('w_delete'), key: 'Delete', run: delSel, disabled: !it && !sc },
        '-',
        { label: T('w_front'), key: 'Ctrl+]', run: () => restack(1), disabled: !it },
        { label: T('w_back'), key: 'Ctrl+[', run: () => restack(-1), disabled: !it },
      ]
    },
    {
      label: T('w_m_insert'), items: () => [
        ...Object.keys(KINDS).map(k => ({ label: T('w_k_' + k), run: () => addItem(k) , disabled: !has })),
        '-',
        { label: T('w_section'), disabled: !has, sub: TEMPLATES.map(t => ({ label: T('w_t_' + t), run: () => addSection(t) })) },
      ]
    },
    {
      label: T('m_view'), items: () => [
        { label: T('w_desktop'), key: 'Ctrl+1', check: device === 'desktop', run: () => setDevice('desktop') },
        { label: T('w_mobile'), key: 'Ctrl+2', check: device === 'mobile', run: () => setDevice('mobile') },
        '-',
        { label: T('ph_zoomin'), key: 'Ctrl++', run: () => setZoom(zoom * 1.2) },
        { label: T('ph_zoomout'), key: 'Ctrl+-', run: () => setZoom(zoom / 1.2) },
        { label: T('ph_fit'), key: 'Ctrl+0', run: () => { autoFit = true; fitZoom(); } },
        '-',
        { label: T('w_grid'), key: "Ctrl+'", check: showGrid, run: () => { showGrid = !showGrid; render(); } },
        { label: T('w_preview'), key: 'Ctrl+P', check: preview, run: togglePreview },
      ]
    },
    {
      label: T('m_window'), items: () => [
        ...[['add', 'w_p_add'], ['layers', 'w_p_layers'], ['props', 'vp_props']].map(([id, k]) => ({ label: T(k), check: dock.isShown(id), run: () => dock.toggle(id) })),
        '-',
        { label: T('ph_togglepanels'), key: 'Tab', run: () => dock.toggleAll() },
        { label: T('ph_resetlayout'), run: () => dock.reset() },
      ]
    },
  ];
}

// ---------- 選取 ----------
const selItem = () => (doc && sel && doc.find(sel)?.item) || null;
const selSec = () => { if (!doc || !sel) return null; const f = doc.find(sel); return f ? f.sec : null; };
function select(id) {
  if (editingText) endEdit(true);
  sel = id;
  render();
}

// ---------- 畫頁面 ----------
function render() {
  if (!doc) return;
  if (sel && !doc.find(sel)) sel = null;
  const d = doc.d, pg = $('wpage');
  const mobile = device === 'mobile';
  const width = mobile ? MOBILE_W : d.page.width;
  pg.textContent = '';
  pg.className = 'wpage' + (mobile ? ' mobile' : '') + (preview ? ' preview' : '') + (showGrid && !preview && !mobile ? ' showgrid' : '');
  pg.style.width = width + 'px';
  pg.style.background = d.page.bg;
  pg.style.fontFamily = fontOf(d.page);
  d.sections.forEach((sec, si) => {
    const se = el('div', 'wsec' + (sel === sec.id ? ' sel' : ''));
    se.dataset.id = sec.id;
    se.style.backgroundColor = sec.bg || 'transparent';
    if (sec.bgImage && d.assets[sec.bgImage]) se.style.backgroundImage = `url("${d.assets[sec.bgImage]}")`;
    const g = el('div', 'wgrid');
    if (mobile) {
      g.classList.add('stack');
      const items = mobileItems(sec);
      items.forEach(it => g.appendChild(itemEl(it, sec, true)));
      if (!items.length) g.appendChild(el('div', 'wempty', T('w_emptysec')));
    } else {
      Object.assign(g.style, { maxWidth: d.page.width + 'px', padding: `0 ${PAD_X}px`, gridTemplateColumns: `repeat(${COLS}, minmax(0, 1fr))`, columnGap: GAP + 'px', gridTemplateRows: `repeat(${sec.rows}, ${ROW}px)` });
      // 欄線（拖放時對位用）
      const cols = el('div', 'wcols'); Object.assign(cols.style, { left: PAD_X + 'px', right: PAD_X + 'px', gridTemplateColumns: `repeat(${COLS}, minmax(0, 1fr))`, columnGap: GAP + 'px' });
      for (let c = 0; c < COLS; c++) cols.appendChild(el('div'));
      g.appendChild(cols);
      sec.items.forEach((it, k) => { const e = itemEl(it, sec, false); e.style.zIndex = String(k + 1); g.appendChild(e); });
      if (!sec.items.length) { const em = el('div', 'wempty', T('w_emptysec')); em.style.gridColumn = '1 / -1'; em.style.gridRow = '1 / -1'; g.appendChild(em); }
    }
    se.appendChild(g);
    // 區塊標籤 + 拉高度把手
    if (!preview) {
      const tag = el('div', 'wsectag', (sec.name || T('w_section')) + (mobile ? '' : ' · ' + sec.rows * ROW + 'px'));
      se.appendChild(tag);
      if (!mobile) { const hb = el('div', 'wsecsize'); hb.dataset.sizer = sec.id; hb.title = T('w_secheight_tip'); se.appendChild(hb); }
      const plus = el('button', 'wsecadd', '+'); plus.type = 'button'; plus.title = T('w_addsec');
      plus.onclick = e => { e.stopPropagation(); const r = plus.getBoundingClientRect(); popupMenu(TEMPLATES.map(t => ({ label: T('w_t_' + t), run: () => addSection(t, si) })), r.left, r.bottom + 4); };
      se.appendChild(plus);
    }
    pg.appendChild(se);
  });
  sizeWrap();
  if (!skipPanels) { buildLayers(); buildProps(); }
  syncStatus();
}

/** 一個元件嘅 DOM。 */
function itemEl(it, sec, mobile) {
  const d = doc.d, p = it.props;
  const w = el('div', 'witem k-' + it.kind + (sel === it.id ? ' sel' : ''));
  w.dataset.id = it.id;
  if (mobile) applyCss(w, mobileSize(it, d.page)); else applyCss(w, gridPos(it));
  const look = lookOf(it, d.page);
  let c;
  switch (it.kind) {
    case 'heading': case 'text': case 'button': c = el('div', 'wtxt'); c.textContent = p.text; break;
    case 'image':
      if (p.src && d.assets[p.src]) { c = el('img'); c.src = d.assets[p.src]; c.alt = p.alt || ''; c.draggable = false; }
      else { c = el('div', 'wph'); c.innerHTML = WICON.image + '<span>' + T('w_pickimg') + '</span>'; }
      break;
    case 'video': { c = el('div', 'wph'); const u = embedUrl(p.url); c.innerHTML = WICON.video + '<span>' + (u ? u.replace(/^https:\/\//, '') : T('w_videourl')) + '</span>'; break; }
    case 'divider': c = el('div', 'wline'); break;
    default: c = el('div', 'wfill');
  }
  if (it.kind !== 'video' && !(it.kind === 'image' && !(p.src && d.assets[p.src]))) applyCss(c, look);
  if (mobile && 'text' in p) c.style.fontSize = mobileSize(it, d.page)['font-size'];
  if (it.kind === 'image' || it.kind === 'video') c.style.borderRadius = (p.radius || 0) + 'px';
  w.appendChild(c);
  if (sel === it.id && !preview) {
    if (!mobile) for (const h of ['nw', 'n', 'ne', 'e', 'se', 's', 'sw', 'w']) { const hd = el('div', 'wh ' + h); hd.dataset.h = h; w.appendChild(hd); }
    const badge = el('div', 'wbadge', T('w_k_' + it.kind) + (mobile ? '' : `  ${it.w}×${it.h * ROW}px`)); w.appendChild(badge);
  }
  return w;
}

// ---------- 縮放 ----------
function sizeWrap() {
  const pg = $('wpage'), wrap = $('wpagewrap');
  pg.style.transform = `scale(${zoom})`;
  wrap.style.width = pg.offsetWidth * zoom + 'px';
  wrap.style.height = pg.offsetHeight * zoom + 'px';
}
function fitZoom() {
  if (!doc) return;
  const st = $('wstage'); if (!st.clientWidth) return;
  const w = device === 'mobile' ? MOBILE_W : doc.d.page.width;
  zoom = clamp((st.clientWidth - 48) / w, 0.2, device === 'mobile' ? 1.5 : 1);
  sizeWrap(); syncStatus();
}
function setZoom(z) { autoFit = false; zoom = clamp(z, 0.15, 3); sizeWrap(); syncStatus(); }
function setDevice(dv) { if (device === dv) return; device = dv; autoFit = true; buildOpts(); render(); fitZoom(); }
function togglePreview() { preview = !preview; if (preview) sel = null; buildOpts(); render(); }
function syncStatus() {
  if (!$('wsZoom')) return;
  $('wsZoom').textContent = Math.round(zoom * 100) + '%';
  const it = selItem(), sc = selSec();
  $('wsSel').textContent = it ? T('w_k_' + it.kind) + (device === 'desktop' ? `  X ${it.x + 1}  ${T('w_cols', it.w)}  Y ${it.y * ROW}px  ${it.h * ROW}px` : '') : sc ? (sc.name || T('w_section')) : T('w_pagesel');
  $('wsHint').textContent = T(device === 'mobile' ? 'w_h_mobile' : 'w_h_desktop');
}

// ---------- 頂部選項列 ----------
function buildOpts() {
  const o = $('wopts'); if (!o) return;
  o.textContent = '';
  const segBtn = (items, cur, set) => { const g = el('div', 'oseg'); for (const [v, label] of items) { const b = el('button', 'rb' + (cur === v ? ' on' : '')); b.type = 'button'; b.innerHTML = label; b.onclick = () => set(v); g.appendChild(b); } return g; };
  o.appendChild(segBtn([['desktop', WICON.desktop + ' ' + T('w_desktop')], ['mobile', WICON.mobile + ' ' + T('w_mobile')]], device, setDevice));
  const gb = el('button', 'rb' + (showGrid ? ' on' : ''), T('w_grid')); gb.type = 'button'; gb.onclick = () => { showGrid = !showGrid; buildOpts(); render(); };
  if (device === 'desktop') o.appendChild(gb);
  const pv = el('button', 'rb' + (preview ? ' on' : ''), T('w_preview')); pv.type = 'button'; pv.onclick = togglePreview; o.appendChild(pv);
  o.appendChild(el('span', 'grow'));
  const ex = el('button', 'rb pri', T('w_export')); ex.type = 'button'; ex.onclick = () => ui.exportAs('zip'); o.appendChild(ex);
}

// ---------- 元件面板（拖入頁面）----------
function buildAdd() {
  addEl.textContent = '';
  addEl.appendChild(el('div', 'wgh', T('w_elements')));
  const grid = el('div', 'wpal');
  for (const k of Object.keys(KINDS)) {
    const b = el('div', 'wpi'); b.draggable = true; b.innerHTML = WICON[k] + '<span>' + T('w_k_' + k) + '</span>';
    b.title = T('w_addtip');
    b.ondragstart = e => { e.dataTransfer.setData('text/x-rabi-web', 'item:' + k); e.dataTransfer.effectAllowed = 'copy'; };
    b.onclick = () => addItem(k);
    grid.appendChild(b);
  }
  addEl.appendChild(grid);
  addEl.appendChild(el('div', 'wgh', T('w_sections')));
  const tl = el('div', 'wtpl');
  for (const t of TEMPLATES) {
    const b = el('div', 'wti'); b.draggable = true; b.textContent = T('w_t_' + t);
    b.ondragstart = e => { e.dataTransfer.setData('text/x-rabi-web', 'sec:' + t); e.dataTransfer.effectAllowed = 'copy'; };
    b.onclick = () => addSection(t);
    tl.appendChild(b);
  }
  addEl.appendChild(tl);
  addEl.appendChild(el('div', 'wtip', T('w_addhelp')));
}

// ---------- 圖層面板 ----------
function buildLayers() {
  if (!layersEl) return;
  layersEl.textContent = '';
  const row = (label, icon, id, depth, hidden) => {
    const r = el('div', 'wlrow' + (sel === id || (!id && !sel) ? ' on' : '') + (hidden ? ' dim' : ''));
    r.style.paddingLeft = 8 + depth * 16 + 'px';
    r.innerHTML = icon;
    r.appendChild(el('span', '', label));
    r.onclick = () => select(id);
    layersEl.appendChild(r);
  };
  row(doc.d.title || T('w_page'), WICON.page, null, 0);
  doc.d.sections.forEach(sec => {
    row(sec.name || T('w_section'), WICON.section, sec.id, 1);
    const list = device === 'mobile' ? [...mobileItems(sec), ...sec.items.filter(i => mobileHidden(i, sec))] : [...sec.items].reverse();
    for (const it of list) {
      const p = it.props, txt = p.text ? String(p.text).split('\n')[0].slice(0, 28) : T('w_k_' + it.kind);
      row(txt, WICON[it.kind], it.id, 2, device === 'mobile' && mobileHidden(it, sec));
    }
  });
}

// ---------- 屬性面板 ----------
function buildProps() {
  if (!propsEl) return;
  propsEl.textContent = '';
  const it = selItem(), sc = selSec(), d = doc.d;
  const group = title => { propsEl.appendChild(el('div', 'wgh', title)); };
  const rowOf = (label, input) => { const r = el('label', 'wrow'); r.appendChild(el('span', '', label)); r.appendChild(input); propsEl.appendChild(r); return input; };
  const num = (label, val, min, max, step, set, live) => {
    const i = numInput(val, min, max, step); i.className = 'pnum';
    i.onchange = () => { const v = clamp(+i.value, min, max); if (isFinite(v)) { set(v); commit(label); } };
    if (live) i.oninput = () => { const v = +i.value; if (isFinite(v) && v >= min && v <= max) { set(v); renderQuiet(); } };
    return rowOf(label, i);
  };
  const color = (label, val, set) => {
    const i = el('input'); i.type = 'color'; i.value = /^#[0-9a-f]{6}$/i.test(val || '') ? val : '#ffffff'; i.className = 'pcol';
    i.oninput = () => { set(i.value); renderQuiet(); };
    i.onchange = () => { set(i.value); commit(label); };
    return rowOf(label, i);
  };
  const select_ = (label, val, opts, set) => {
    const s = el('select', 'psel');
    for (const [v, t] of opts) { const o = el('option', '', t); o.value = String(v); s.appendChild(o); }
    s.value = String(val); s.onchange = () => { set(s.value); commit(label); };
    return rowOf(label, s);
  };
  const text = (label, val, set, multi) => {
    const i = el(multi ? 'textarea' : 'input', 'ptext'); if (!multi) i.type = 'text'; i.value = val || ''; if (multi) i.rows = 4;
    i.oninput = () => { set(i.value); renderQuiet(); };
    i.onchange = () => { set(i.value); commit(label); };
    i.addEventListener('keydown', e => e.stopPropagation());
    return rowOf(label, i);
  };
  const check = (label, val, set) => { const i = el('input'); i.type = 'checkbox'; i.checked = !!val; i.onchange = () => { set(i.checked); commit(label); }; const r = rowOf(label, i); r.parentElement.classList.add('chk'); return r; };
  const btns = list => { const r = el('div', 'wbtns'); for (const [label, run, cls] of list) { const b = el('button', 'rb' + (cls ? ' ' + cls : ''), label); b.type = 'button'; b.onclick = run; r.appendChild(b); } propsEl.appendChild(r); };

  if (!it && !sc) {
    group(T('w_page'));
    text(T('w_pagetitle'), d.title, v => d.title = v);
    color(T('w_bg'), d.page.bg, v => d.page.bg = v);
    select_(T('w_font'), d.page.font, [['system', T('w_f_system')], ['serif', T('w_f_serif')], ['rounded', T('w_f_rounded')], ['mono', T('w_f_mono')]], v => d.page.font = v);
    num(T('w_maxwidth'), d.page.width, 720, 1920, 10, v => d.page.width = v);
    propsEl.appendChild(el('div', 'wtip', T('w_pagehelp')));
    return;
  }
  if (sc && !it) {
    group(T('w_section'));
    text(T('w_secname'), sc.name, v => sc.name = v);
    color(T('w_bg'), sc.bg, v => sc.bg = v);
    num(T('w_secheight'), sc.rows * ROW, 32, 4000, ROW, v => sc.rows = Math.max(WebDoc.bottom(sc), Math.round(v / ROW)));
    const imgRow = el('div', 'wbtns');
    const pick = el('button', 'rb', T(sc.bgImage ? 'w_changebg' : 'w_bgimg')); pick.type = 'button'; pick.onclick = () => chooseImage(id => { sc.bgImage = id; commit(T('w_bgimg')); });
    imgRow.appendChild(pick);
    if (sc.bgImage) { const rm = el('button', 'rb', T('w_removebg')); rm.type = 'button'; rm.onclick = () => { sc.bgImage = ''; commit(T('w_removebg')); }; imgRow.appendChild(rm); }
    propsEl.appendChild(imgRow);
    const si = d.sections.indexOf(sc);
    btns([[T('w_up'), () => moveSection(si, -1)], [T('w_down'), () => moveSection(si, 1)], [T('w_duplicate'), dupSel], [T('w_delete'), delSel, 'danger']]);
    return;
  }
  // ---- 元件 ----
  const p = it.props, k = it.kind;
  group(T('w_k_' + k));
  if (device === 'desktop') {
    const pos = el('div', 'wpos');
    const mk = (label, val, min, max, set) => { const w = el('label'); w.appendChild(el('span', '', label)); const i = numInput(val, min, max, 1); i.className = 'pnum'; i.onchange = () => { set(clamp(Math.round(+i.value), min, max)); fixItem(it); commit(T('w_position')); }; w.appendChild(i); pos.appendChild(w); };
    mk(T('w_col'), it.x + 1, 1, COLS, v => it.x = v - 1);
    mk(T('w_span'), it.w, 1, COLS, v => it.w = v);
    mk('Y (px)', it.y * ROW, 0, 20000, v => it.y = Math.round(v / ROW));
    mk(T('w_heightpx'), it.h * ROW, ROW, 20000, v => it.h = Math.max(1, Math.round(v / ROW)));
    propsEl.appendChild(pos);
  }
  if (k === 'heading' || k === 'text' || k === 'button') {
    text(T('w_text'), p.text, v => p.text = v, k !== 'button');
    if (k === 'heading') select_(T('w_level'), p.level || 1, [1, 2, 3, 4, 5, 6].map(n => [n, 'H' + n]), v => p.level = +v);
    num(T('w_fontsize'), p.size, 8, 200, 1, v => p.size = v, true);
    select_(T('w_weight'), p.weight || 400, [[300, T('w_w_light')], [400, T('w_w_normal')], [600, T('w_w_semi')], [700, T('w_w_bold')], [800, T('w_w_black')]], v => p.weight = +v);
    color(T('w_textcolor'), p.color, v => p.color = v);
    select_(T('w_align'), p.align || 'left', [['left', T('w_a_left')], ['center', T('w_a_center')], ['right', T('w_a_right')]], v => p.align = v);
    if (k === 'text') num(T('w_lineh'), p.lineHeight || 1.6, 1, 3, 0.1, v => p.lineHeight = v);
  }
  if (k === 'button') {
    text(T('w_link'), p.href, v => p.href = v);
    color(T('w_bg'), p.bg, v => p.bg = v);
    num(T('w_radius'), p.radius ?? 10, 0, 200, 1, v => p.radius = v, true);
  }
  if (k === 'image') {
    const r = el('div', 'wbtns');
    const pick = el('button', 'rb pri', T(p.src ? 'w_changeimg' : 'w_pickimg')); pick.type = 'button'; pick.onclick = () => chooseImage(id => { p.src = id; commit(T('w_pickimg')); });
    r.appendChild(pick); propsEl.appendChild(r);
    select_(T('w_fit'), p.fit || 'cover', [['cover', T('w_fit_cover')], ['contain', T('w_fit_contain')]], v => p.fit = v);
    text(T('w_alt'), p.alt, v => p.alt = v);
    num(T('w_radius'), p.radius || 0, 0, 500, 1, v => p.radius = v, true);
  }
  if (k === 'box') {
    color(T('w_bg'), p.bg, v => p.bg = v);
    num(T('w_radius'), p.radius || 0, 0, 500, 1, v => p.radius = v, true);
    num(T('w_border'), p.border || 0, 0, 40, 1, v => p.border = v, true);
    color(T('w_bordercolor'), p.borderColor, v => p.borderColor = v);
    check(T('w_shadow'), p.shadow, v => p.shadow = v);
  }
  if (k === 'divider') { color(T('w_color'), p.color, v => p.color = v); num(T('w_thick'), p.thick || 1, 1, 40, 1, v => p.thick = v, true); }
  if (k === 'video') { text(T('w_videourl'), p.url, v => p.url = v); propsEl.appendChild(el('div', 'wtip', T('w_videohelp'))); }
  num(T('w_opacity'), Math.round((p.opacity ?? 1) * 100), 0, 100, 1, v => p.opacity = v / 100, true);

  // ---- 手機 ----
  group(T('w_onmobile'));
  const sec = doc.find(it.id).sec;
  const auto = it.mobile.hidden == null;
  check(T('w_hidemobile') + (auto && mobileHidden(it, sec) ? ' ' + T('w_auto') : ''), mobileHidden(it, sec), v => it.mobile.hidden = v);
  num(T('w_mheight'), it.mobile.h ? it.mobile.h * ROW : 0, 0, 4000, ROW, v => { it.mobile.h = v > 0 ? Math.max(1, Math.round(v / ROW)) : undefined; });
  propsEl.appendChild(el('div', 'wtip', T('w_mobilehelp')));
  btns([[T('w_duplicate'), dupSel], [T('w_front'), () => restack(1)], [T('w_back'), () => restack(-1)], [T('w_delete'), delSel, 'danger']]);
}

/** 改屬性時即時睇（未記入復原）：淨係重畫頁面，唔重建屬性面板（費事打緊字甩 focus）。 */
let quietT = 0, skipPanels = false;
function renderLight() { skipPanels = true; try { render(); } finally { skipPanels = false; } }
function renderQuiet() {
  cancelAnimationFrame(quietT);
  quietT = requestAnimationFrame(() => { skipPanels = true; try { render(); } finally { skipPanels = false; } });
}

function commit(label) {
  if (!doc) return;
  for (const s of doc.d.sections) for (const i of s.items) fixItem(i, s);
  if (doc.commit(label)) ui.onDirty && ui.onDirty();
  render();
}
/** 元件唔好出界；區塊高度至少包住所有元件。 */
function fixItem(it, sec) {
  it.w = clamp(Math.round(it.w), 1, COLS); it.x = clamp(Math.round(it.x), 0, COLS - it.w);
  it.h = Math.max(1, Math.round(it.h)); it.y = Math.max(0, Math.round(it.y));
  sec = sec || doc.find(it.id)?.sec;
  if (sec && it.y + it.h > sec.rows) sec.rows = it.y + it.h;
}

// ---------- 加入 / 刪除 / 複製 ----------
/** 喺區塊入面搵一個放得落嘅位（由上至下，避開已有元件）。 */
function freeSpot(sec, w, h) {
  const used = (x, y) => sec.items.some(o => x < o.x + o.w && x + w > o.x && y < o.y + o.h && y + h > o.y);
  for (let y = 2; y < sec.rows + 200; y += 2) for (const x of [Math.floor((COLS - w) / 2), 0, Math.max(0, COLS - w)]) if (!used(x, y)) return { x, y };
  return { x: 0, y: WebDoc.bottom(sec) + 2 };
}
function targetSection() { return selSec() || doc.d.sections[doc.d.sections.length - 1] || null; }
function addItem(kind, at) {
  if (!doc) return;
  let sec = at ? at.sec : targetSection();
  if (!sec) { sec = newSection(); doc.d.sections.push(sec); }
  const it = newItem(kind);
  if (kind === 'heading' || kind === 'text' || kind === 'button') it.props.text = T('w_def_' + kind);
  const spot = at ? { x: clamp(at.x, 0, COLS - it.w), y: Math.max(0, at.y) } : freeSpot(sec, it.w, it.h);
  it.x = spot.x; it.y = spot.y;
  sec.items.push(it);
  sel = it.id;
  if (device === 'mobile') setDevice('desktop');
  commit(T('w_k_' + kind));
  if (kind === 'image') chooseImage(id => { it.props.src = id; commit(T('w_pickimg')); });
}
function addSection(t, afterIndex) {
  if (!doc) return;
  const s = template(t, T);
  const secs = doc.d.sections;
  const cur = selSec();
  const i = afterIndex != null ? afterIndex + 1 : cur ? secs.indexOf(cur) + 1 : secs.length;
  secs.splice(i, 0, s);
  sel = s.id;
  commit(T('w_addsec'));
  setTimeout(() => { const e = document.querySelector(`.wsec[data-id="${s.id}"]`); e && e.scrollIntoView({ block: 'nearest', behavior: 'smooth' }); }, 0);
}
function moveSection(i, dir) {
  const s = doc.d.sections, j = i + dir;
  if (j < 0 || j >= s.length) return;
  [s[i], s[j]] = [s[j], s[i]];
  commit(T(dir < 0 ? 'w_up' : 'w_down'));
}
function delSel() {
  const f = sel && doc.find(sel); if (!f) return;
  if (f.item) f.sec.items.splice(f.sec.items.indexOf(f.item), 1);
  else { if (doc.d.sections.length <= 1) { toast(T('w_lastsec')); return; } doc.d.sections.splice(doc.d.sections.indexOf(f.sec), 1); }
  sel = null;
  commit(T('w_delete'));
}
function dupSel() {
  const f = sel && doc.find(sel); if (!f) return;
  if (f.item) {
    const c = JSON.parse(JSON.stringify(f.item)); c.id = uid('i');
    c.y = f.item.y + f.item.h + 1; c.mobile = { ...c.mobile, order: undefined };
    f.sec.items.push(c); sel = c.id;
  } else {
    const c = JSON.parse(JSON.stringify(f.sec)); c.id = uid('s'); c.items.forEach(i => i.id = uid('i'));
    doc.d.sections.splice(doc.d.sections.indexOf(f.sec) + 1, 0, c); sel = c.id;
  }
  commit(T('w_duplicate'));
}
function copySel() { const it = selItem(); if (it) { clip = JSON.parse(JSON.stringify(it)); toast(T('w_copied'), 1000); } }
function pasteSel() {
  if (!clip || !doc) return;
  const sec = targetSection(); if (!sec) return;
  const c = JSON.parse(JSON.stringify(clip)); c.id = uid('i'); c.mobile = { ...c.mobile, order: undefined };
  const sp = freeSpot(sec, c.w, c.h); c.x = sp.x; c.y = sp.y;
  sec.items.push(c); sel = c.id;
  commit(T('paste'));
}
/** 上一層 / 下一層（重疊時邊個喺面）。 */
function restack(dir) {
  const f = sel && doc.find(sel); if (!f || !f.item) return;
  const a = f.sec.items, i = a.indexOf(f.item), j = clamp(i + dir, 0, a.length - 1);
  if (i === j) return;
  a.splice(i, 1); a.splice(j, 0, f.item);
  commit(T(dir > 0 ? 'w_front' : 'w_back'));
}

// ---------- 圖片 ----------
/** 揀圖片：縮細到最多 2000 px，存入專案。cb(assetId)。 */
function chooseImage(cb) {
  const i = el('input'); i.type = 'file'; i.accept = 'image/*';
  i.onchange = async () => { const f = i.files && i.files[0]; if (f) { const id = await addAsset(f); if (id) cb(id); } };
  i.click();
}
async function addAsset(blob) {
  try {
    const bmp = await createImageBitmap(blob);
    const s = Math.min(1, 2000 / Math.max(bmp.width, bmp.height));
    const c = document.createElement('canvas'); c.width = Math.round(bmp.width * s); c.height = Math.round(bmp.height * s);
    const g = c.getContext('2d'); g.drawImage(bmp, 0, 0, c.width, c.height); bmp.close && bmp.close();
    // 有透明位就 PNG，冇就 JPG（細啲）
    const px = g.getImageData(0, 0, c.width, c.height).data; let alpha = false;
    for (let k = 3; k < px.length; k += 4 * 13) if (px[k] < 250) { alpha = true; break; }
    const url = blob.type === 'image/svg+xml' ? await new Promise(ok => { const r = new FileReader(); r.onload = () => ok(r.result); r.readAsDataURL(blob); }) : c.toDataURL(alpha ? 'image/png' : 'image/jpeg', 0.88);
    const id = uid('a'); doc.d.assets[id] = url;
    return id;
  } catch (e) { console.error(e); toast(T('ph_badimg')); return null; }
}
/** 拖圖片檔 / 貼圖：喺指住嘅位（或者揀咗嘅區塊）加一張圖。 */
export async function wDropImage(file, clientX, clientY) {
  if (!doc) return;
  const id = await addAsset(file); if (!id) return;
  const at = clientX != null && device === 'desktop' ? cellAt(clientX, clientY) : null;
  addItemImage(id, at);
}
function addItemImage(id, at) {
  const sec = at ? at.sec : targetSection(); if (!sec) return;
  const it = newItem('image'); it.props.src = id;
  const sp = at ? { x: clamp(at.x - 2, 0, COLS - it.w), y: Math.max(0, at.y - 4) } : freeSpot(sec, it.w, it.h);
  it.x = sp.x; it.y = sp.y; sec.items.push(it); sel = it.id;
  commit(T('w_k_image'));
}
async function onPaste(e) {
  if (!doc || !$('weditor').classList.contains('show') || editingText) return;
  if (/INPUT|TEXTAREA/.test(document.activeElement?.tagName || '')) return;
  const item = [...(e.clipboardData?.items || [])].find(i => i.type.startsWith('image/'));
  if (item) { e.preventDefault(); const id = await addAsset(item.getAsFile()); if (id) addItemImage(id, null); return; }
  if (clip) { e.preventDefault(); pasteSel(); }
}

// ---------- 座標 ----------
/** 畫面座標 → 邊個區塊、第幾欄、第幾行（電腦版）。 */
function cellAt(cx, cy, grabX = 0, grabY = 0) {
  const secs = [...document.querySelectorAll('#wpage .wsec')];
  let se = secs.find(s => { const r = s.getBoundingClientRect(); return cy >= r.top && cy < r.bottom; });
  if (!se) se = cy < (secs[0]?.getBoundingClientRect().top ?? 0) ? secs[0] : secs[secs.length - 1];
  if (!se) return null;
  const sec = doc.d.sections.find(s => s.id === se.dataset.id);
  const g = se.querySelector('.wgrid').getBoundingClientRect();
  const inner = g.width - 2 * PAD_X * zoom, ux = (inner + GAP * zoom) / COLS, uy = ROW * zoom;
  const left = g.left + PAD_X * zoom;
  return { sec, x: Math.round((cx - left) / ux - grabX), y: Math.round((cy - g.top) / uy - grabY), fx: (cx - left) / ux, fy: (cy - g.top) / uy, ux, uy, left, top: g.top };
}

// ---------- 滑鼠 ----------
function onDown(e) {
  if (!doc || e.button !== 0 || preview) return;
  if (editingText && e.target.closest('.wtxt[contenteditable]')) return;
  if (editingText) endEdit(true);
  const t = e.target;
  // 區塊高度把手
  if (t.dataset && t.dataset.sizer) { const sec = doc.d.sections.find(s => s.id === t.dataset.sizer); sel = sec.id; drag = { kind: 'secsize', sec, sy: e.clientY, rows0: sec.rows }; e.preventDefault(); return; }
  // 縮放把手
  if (t.classList.contains('wh')) {
    const it = selItem(); if (!it) return;
    drag = { kind: 'resize', h: t.dataset.h, it, o: { ...it }, moved: false };
    e.preventDefault(); return;
  }
  const ie = t.closest('.witem'), se = t.closest('.wsec');
  if (ie) {
    const id = ie.dataset.id;
    if (sel !== id) select(id);
    const it = selItem();
    if (device === 'mobile') { drag = { kind: 'mreorder', it, sec: doc.find(id).sec, sy: e.clientY, moved: false }; e.preventDefault(); return; }
    const c = cellAt(e.clientX, e.clientY);
    drag = { kind: 'move', it, from: doc.find(id).sec, o: { ...it }, gx: c.fx - it.x, gy: c.fy - it.y, moved: false, sx: e.clientX, sy: e.clientY };
    e.preventDefault(); return;
  }
  if (se) { select(se.dataset.id); return; }
  if (t.closest('#wstage')) select(null);
}
function onMove(e) {
  if (!drag || !doc) return;
  if (drag.kind === 'secsize') {
    const rows = Math.max(Math.max(4, WebDoc.bottom(drag.sec)), drag.rows0 + Math.round((e.clientY - drag.sy) / (ROW * zoom)));
    if (rows !== drag.sec.rows) { drag.sec.rows = rows; drag.moved = true; renderLight(); }
    return;
  }
  if (drag.kind === 'move') {
    if (!drag.moved && Math.hypot(e.clientX - drag.sx, e.clientY - drag.sy) < 3) return;
    drag.moved = true;
    const c = cellAt(e.clientX, e.clientY, drag.gx, drag.gy); if (!c) return;
    const it = drag.it;
    // 拖去第二個區塊：搬過去
    const cur = doc.find(it.id).sec;
    if (c.sec && c.sec !== cur) { cur.items.splice(cur.items.indexOf(it), 1); c.sec.items.push(it); }
    it.x = clamp(c.x, 0, COLS - it.w); it.y = Math.max(0, c.y);
    if (it.y + it.h > c.sec.rows) c.sec.rows = it.y + it.h;
    renderLight(); return;
  }
  if (drag.kind === 'resize') {
    const it = drag.it, o = drag.o, h = drag.h, sec = doc.find(it.id).sec;
    const secEl = document.querySelector(`.wsec[data-id="${sec.id}"]`); if (!secEl) return;
    const c = cellAt(e.clientX, secEl.getBoundingClientRect().top + 1);
    const g = secEl.querySelector('.wgrid').getBoundingClientRect();
    const col = Math.round(c.fx), row = Math.round((e.clientY - g.top) / (ROW * zoom));
    let x1 = o.x, x2 = o.x + o.w, y1 = o.y, y2 = o.y + o.h;
    if (h.includes('w')) x1 = clamp(col, 0, x2 - 1);
    if (h.includes('e')) x2 = clamp(col, x1 + 1, COLS);
    if (h.includes('n')) y1 = clamp(row, 0, y2 - 1);
    if (h.includes('s')) y2 = Math.max(y1 + 1, row);
    // Shift：保持比例（圖片常用）
    if (e.shiftKey && (h.length === 2)) { const r = o.h / o.w; const nw = x2 - x1; const nh = Math.max(1, Math.round(nw * r * ((c.ux / zoom) / ROW))); if (h.includes('n')) y1 = y2 - nh; else y2 = y1 + nh; }
    Object.assign(it, { x: x1, w: x2 - x1, y: y1, h: y2 - y1 });
    if (it.y + it.h > sec.rows) sec.rows = it.y + it.h;
    drag.moved = true;
    renderLight(); return;
  }
  if (drag.kind === 'mreorder') {
    if (!drag.moved && Math.abs(e.clientY - drag.sy) < 4) return;
    drag.moved = true;
    const secEl = document.querySelector(`.wsec[data-id="${drag.sec.id}"]`);
    const items = [...secEl.querySelectorAll('.witem')].filter(x => x.dataset.id !== drag.it.id);
    let idx = items.findIndex(x => { const r = x.getBoundingClientRect(); return e.clientY < r.top + r.height / 2; });
    if (idx < 0) idx = items.length;
    const order = mobileItems(drag.sec).filter(i => i !== drag.it);
    order.splice(idx, 0, drag.it);
    order.forEach((i, k) => i.mobile.order = k);
    renderLight(); return;
  }
}
function onUp() {
  if (!drag) return;
  const d = drag; drag = null;
  if (!d.moved) return;
  commit(T(d.kind === 'move' ? 'ph_t_move' : d.kind === 'resize' ? 'w_resize' : d.kind === 'secsize' ? 'w_secheight' : 'w_mobileorder'));
}
function onDbl(e) {
  if (preview || device === 'mobile') return;
  const ie = e.target.closest('.witem'); if (!ie) return;
  const it = doc.find(ie.dataset.id)?.item; if (!it) return;
  if (it.kind === 'image') { chooseImage(id => { it.props.src = id; commit(T('w_pickimg')); }); return; }
  if (!('text' in it.props)) return;
  startEdit(it, ie.querySelector('.wtxt'));
}

// ---------- 直接喺頁面改字 ----------
function startEdit(it, c) {
  if (!c) return;
  editingText = { it, c, before: it.props.text };
  c.contentEditable = 'plaintext-only';
  c.classList.add('editing');
  c.focus();
  const r = document.createRange(); r.selectNodeContents(c); const s = getSelection(); s.removeAllRanges(); s.addRange(r);
  c.addEventListener('keydown', ev => {
    ev.stopPropagation();
    if (ev.key === 'Escape') { ev.preventDefault(); endEdit(false); }
    else if (ev.key === 'Enter' && (ev.ctrlKey || (it.kind !== 'text' && !ev.shiftKey))) { ev.preventDefault(); endEdit(true); }
  });
  c.addEventListener('blur', () => { if (editingText && editingText.c === c) endEdit(true); });
}
function endEdit(ok) {
  const e = editingText; if (!e) return;
  editingText = null;
  e.c.contentEditable = 'false';
  if (ok) { e.it.props.text = e.c.innerText.replace(/\n$/, ''); commit(T('w_edittext')); }
  else render();
}

// ---------- 由元件面板拖入 ----------
let ghost = null;
function onDragOver(e) {
  const tp = [...(e.dataTransfer?.types || [])];
  if (!doc || (!tp.includes('text/x-rabi-web') && !tp.includes('Files'))) return;
  e.preventDefault();
  if (device !== 'desktop' || !tp.includes('text/x-rabi-web')) return;
  const c = cellAt(e.clientX, e.clientY); if (!c) return;
  // 顯示放落去嘅位置
  if (!ghost) { ghost = el('div', 'wghost'); }
  const se = document.querySelector(`.wsec[data-id="${c.sec.id}"] .wgrid`);
  if (ghost.parentElement !== se) se.appendChild(ghost);
  const w = 4, h = 8;
  ghost.style.gridColumn = `${clamp(c.x - 1, 0, COLS - w) + 1} / span ${w}`;
  ghost.style.gridRow = `${Math.max(0, c.y - 2) + 1} / span ${h}`;
}
function clearGhost() { if (ghost) { ghost.remove(); ghost = null; } }
function onDrop(e) {
  const data = e.dataTransfer?.getData('text/x-rabi-web');
  clearGhost();
  if (!data || !doc) return;
  e.preventDefault(); e.stopPropagation();
  const [type, name] = data.split(':');
  if (type === 'sec') {
    // 放喺指住嗰個區塊後面
    const c = device === 'desktop' ? cellAt(e.clientX, e.clientY) : null;
    const i = c ? doc.d.sections.indexOf(c.sec) : doc.d.sections.length - 1;
    addSection(name, i);
    return;
  }
  const c = device === 'desktop' ? cellAt(e.clientX, e.clientY) : null;
  const w = KINDS[name].w;
  addItem(name, c ? { sec: c.sec, x: clamp(c.x - Math.floor(w / 2), 0, COLS - w), y: Math.max(0, c.y - 2) } : null);
}

// ---------- 復原 ----------
function undo() { const l = doc.undo(); if (l) toast(T('undo') + '：' + l, 1000); render(); }
function redo() { const l = doc.redo(); if (l) toast(T('redo') + '：' + l, 1000); render(); }

// ---------- 快捷鍵 ----------
function onKey(e) {
  if (!doc || !$('weditor').classList.contains('show') || document.querySelector('.rmask') || editingText) return;
  const tag = document.activeElement?.tagName || '';
  if (/INPUT|TEXTAREA|SELECT/.test(tag)) return;
  const k = e.key.toLowerCase(), c = e.ctrlKey || e.metaKey;
  const run = f => { e.preventDefault(); e.stopPropagation(); f(); };
  if (c) {
    if (k === 'z' && !e.shiftKey) return run(undo);
    if (k === 'y' || (k === 'z' && e.shiftKey)) return run(redo);
    if (k === 'c') return run(copySel);
    if (k === 'x') return run(() => { copySel(); delSel(); });
    if (k === 'd') return run(dupSel);
    if (k === 'e') return run(() => ui.exportAs('zip'));
    if (k === ']') return run(() => restack(1));
    if (k === '[') return run(() => restack(-1));
    if (k === '1') return run(() => setDevice('desktop'));
    if (k === '2') return run(() => setDevice('mobile'));
    if (k === '0') return run(() => { autoFit = true; fitZoom(); });
    if (k === '=' || k === '+') return run(() => setZoom(zoom * 1.2));
    if (k === '-') return run(() => setZoom(zoom / 1.2));
    if (k === "'") return run(() => { showGrid = !showGrid; buildOpts(); render(); });
    if (k === 'p') return run(togglePreview);
    return;
  }
  if (k === 'escape') return run(() => { if (preview) togglePreview(); else select(null); });
  if (k === 'delete' || k === 'backspace') return run(delSel);
  if (k === 'tab') return run(() => dock.toggleAll());
  if (k === 'enter') { const it = selItem(); if (it && 'text' in it.props && device === 'desktop') return run(() => startEdit(it, document.querySelector(`.witem[data-id="${it.id}"] .wtxt`))); }
  if (k.startsWith('arrow')) {
    const it = selItem();
    if (it && device === 'desktop') return run(() => {
      const step = e.shiftKey ? 4 : 1;
      if (k === 'arrowleft') it.x -= 1; if (k === 'arrowright') it.x += 1;
      if (k === 'arrowup') it.y -= step; if (k === 'arrowdown') it.y += step;
      fixItem(it); commit(T('ph_t_move'));
    });
    const sc = selSec();
    if (sc && !it && e.altKey && (k === 'arrowup' || k === 'arrowdown')) return run(() => moveSection(doc.d.sections.indexOf(sc), k === 'arrowup' ? -1 : 1));
  }
}
