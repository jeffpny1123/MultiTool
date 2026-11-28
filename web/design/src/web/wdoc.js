// 網頁工具：文件模型。
//  • 一頁 = 由上至下嘅「區塊」（section）；區塊入面係格網：闊度 12 欄、每行 8 px。
//  • 元件（item）用格網座標：x（欄，0–11）、w（幾多欄）、y（行）、h（幾多行）。可以重疊，後面嗰個喺上面。
//  • 手機版：每個區塊入面嘅元件自動由上至下排（跟閱讀次序），可以逐個調次序、高度、喺手機隱藏。
//  • 圖片以 data URL 存喺 assets（專案檔自己包晒，唔使另外帶圖）。
//  • 復原：每一步記低成份文件嘅 JSON（網頁文件細，簡單又穩陣）。

export const COLS = 12, ROW = 8, GAP = 16;
let seq = 0;
export const uid = p => (p || 'n') + Date.now().toString(36).slice(-4) + (++seq).toString(36);

/** 每種元件嘅預設大細（欄 × 行）同屬性。 */
export const KINDS = {
  heading: { w: 8, h: 8, props: { text: 'Heading', level: 1, size: 44, weight: 700, color: '#111827', align: 'left' } },
  text: { w: 6, h: 10, props: { text: 'Write something here. Double-click to edit.', size: 17, weight: 400, color: '#374151', align: 'left', lineHeight: 1.6 } },
  button: { w: 2, h: 6, props: { text: 'Button', href: '#', size: 16, weight: 600, color: '#ffffff', bg: '#2563eb', radius: 10, align: 'center' } },
  image: { w: 4, h: 30, props: { src: '', alt: '', fit: 'cover', radius: 12 } },
  box: { w: 4, h: 24, props: { bg: '#f3f4f6', radius: 16, border: 0, borderColor: '#e5e7eb', shadow: false } },
  divider: { w: 12, h: 2, props: { color: '#e5e7eb', thick: 1 } },
  video: { w: 6, h: 40, props: { url: '' } },
};

export function newItem(kind, x, y, over) {
  const k = KINDS[kind];
  return { id: uid('i'), kind, x: x ?? 0, y: y ?? 0, w: k.w, h: k.h, props: { ...k.props, ...(over || {}) }, mobile: {} };
}
export function newSection(over) {
  return { id: uid('s'), name: '', rows: 50, bg: '#ffffff', bgImage: '', items: [], ...(over || {}) };
}

/** 新文件：一個大標題區塊做起點。 */
export function blankDoc(T) {
  const d = { format: 'rabi-web', version: 1, title: T ? T('w_untitled') : 'My page', page: { bg: '#ffffff', font: 'system', width: 1200 }, sections: [], assets: {} };
  d.sections.push(template('hero', T));
  return d;
}

/** 區塊範本：空白、頂部大標題、三欄特色、圖文、頁尾。 */
export const TEMPLATES = ['blank', 'hero', 'features', 'split', 'footer'];
export function template(name, T) {
  const t = k => (T ? T(k) : k);
  const s = newSection();
  const add = (kind, x, y, w, h, props) => { const it = newItem(kind, x, y, props); it.w = w; it.h = h; s.items.push(it); return it; };
  if (name === 'hero') {
    s.name = t('w_t_hero'); s.rows = 60; s.bg = '#eef2ff';
    add('heading', 1, 12, 10, 10, { text: t('w_s_herotitle'), size: 52, align: 'center' });
    add('text', 2, 24, 8, 8, { text: t('w_s_herotext'), size: 19, align: 'center' });
    add('button', 5, 36, 2, 6, { text: t('w_s_herobtn') });
  } else if (name === 'features') {
    s.name = t('w_t_features'); s.rows = 56;
    add('heading', 0, 6, 12, 7, { text: t('w_s_feattitle'), size: 34, align: 'center' });
    for (let i = 0; i < 3; i++) {
      add('box', i * 4, 18, 4, 32, { bg: '#f9fafb', radius: 16, border: 1 });
      add('heading', i * 4, 21, 4, 5, { text: t('w_s_feat') + ' ' + (i + 1), size: 22, align: 'center', level: 3 });
      add('text', i * 4, 28, 4, 14, { text: t('w_s_feattext'), size: 15, align: 'center' });
    }
  } else if (name === 'split') {
    s.name = t('w_t_split'); s.rows = 52;
    add('image', 0, 6, 6, 40, {});
    add('heading', 7, 10, 5, 8, { text: t('w_s_splittitle'), size: 32, level: 2 });
    add('text', 7, 20, 5, 14, { text: t('w_s_splittext') });
    add('button', 7, 36, 2, 6, { text: t('w_s_more') });
  } else if (name === 'footer') {
    s.name = t('w_t_footer'); s.rows = 20; s.bg = '#111827';
    add('text', 0, 6, 6, 6, { text: '© ' + new Date().getFullYear() + ' ' + t('w_s_company'), color: '#d1d5db', size: 14 });
    add('text', 6, 6, 6, 6, { text: t('w_s_contact'), color: '#d1d5db', size: 14, align: 'right' });
  } else s.name = t('w_t_blank');
  return s;
}

// ---------- 復原 ----------
export class WebDoc {
  constructor(data) {
    this.d = data;
    this.undoStack = []; this.redoStack = [];
    this.cur = JSON.stringify(data);
    this.dirty = false;
  }
  /** 做完一件事之後叫：記入復原紀錄。 */
  commit(label) {
    const s = JSON.stringify(this.d);
    if (s === this.cur) return false;
    this.undoStack.push({ label, before: this.cur });
    if (this.undoStack.length > 150) this.undoStack.shift();
    this.redoStack.length = 0;
    this.cur = s; this.dirty = true;
    return true;
  }
  undo() { const e = this.undoStack.pop(); if (!e) return null; this.redoStack.push({ label: e.label, after: this.cur }); this.cur = e.before; this.d = JSON.parse(e.before); this.dirty = true; return e.label; }
  redo() { const e = this.redoStack.pop(); if (!e) return null; this.undoStack.push({ label: e.label, before: this.cur }); this.cur = e.after; this.d = JSON.parse(e.after); this.dirty = true; return e.label; }
  /** 放棄未記低嘅改動（例如拖到一半撳 Esc）。 */
  revert() { this.d = JSON.parse(this.cur); }

  find(id) {
    for (const s of this.d.sections) { if (s.id === id) return { sec: s }; const it = s.items.find(i => i.id === id); if (it) return { sec: s, item: it }; }
    return null;
  }
  /** 呢個區塊內容最低去到第幾行（區塊唔可以縮到細過佢）。 */
  static bottom(sec) { return sec.items.reduce((m, i) => Math.max(m, i.y + i.h), 0); }
  /** 手機版次序：有自己設定就跟，冇就跟由上至下、由左至右。 */
  static mobileOrder(sec) {
    return [...sec.items].sort((a, b) => ((a.mobile.order ?? 1e6) - (b.mobile.order ?? 1e6)) || (a.y - b.y) || (a.x - b.x));
  }

  // ---------- 檔案 ----------
  bytes() { return new TextEncoder().encode(JSON.stringify(this.d)); }
  static fromBytes(buf) {
    const d = JSON.parse(new TextDecoder().decode(buf));
    if (!d || d.format !== 'rabi-web' || !Array.isArray(d.sections)) throw new Error('format');
    d.page = { bg: '#ffffff', font: 'system', width: 1200, ...(d.page || {}) };
    d.assets = d.assets || {};
    for (const s of d.sections) { s.items = s.items || []; for (const i of s.items) { i.mobile = i.mobile || {}; i.props = { ...(KINDS[i.kind] || {}).props, ...i.props }; } }
    return d;
  }
}

/** 字型選項：值 → CSS font-family。 */
export const FONTS = {
  system: 'system-ui, -apple-system, "Segoe UI", Roboto, "Noto Sans TC", "Microsoft JhengHei", sans-serif',
  serif: 'Georgia, "Times New Roman", "Noto Serif TC", serif',
  rounded: '"Nunito", "Segoe UI Rounded", "Arial Rounded MT Bold", system-ui, sans-serif',
  mono: 'ui-monospace, Consolas, "Courier New", monospace',
};

/** YouTube / Vimeo 網址 → 嵌入網址；唔認得就原樣。 */
export function embedUrl(u) {
  u = String(u || '').trim();
  let m = /(?:youtube\.com\/watch\?v=|youtu\.be\/|youtube\.com\/shorts\/)([\w-]{6,})/.exec(u);
  if (m) return 'https://www.youtube.com/embed/' + m[1];
  m = /vimeo\.com\/(\d+)/.exec(u);
  if (m) return 'https://player.vimeo.com/video/' + m[1];
  return /^https:\/\//.test(u) ? u : '';
}
