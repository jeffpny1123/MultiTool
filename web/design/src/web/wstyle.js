// 網頁工具：元件樣式（編輯器同匯出共用，保證兩邊睇落一樣）。
import { COLS, ROW, GAP, FONTS, WebDoc } from './wdoc.js';

export const PAD_X = 24;            // 電腦版內容左右留白
export const MOBILE_W = 390;        // 手機預覽闊度
export const MOBILE_GAP = 12;
const px = v => Math.round(v * 100) / 100 + 'px';
const clamp = (v, a, b) => Math.max(a, Math.min(b, v));

/** 一欄有幾闊（px）。 */
export const colWidth = page => (Math.min(page.width, 4000) - PAD_X * 2 - GAP * (COLS - 1)) / COLS;

/** 元件本身嘅外觀（唔包位置）：回傳 { css 屬性: 值 }（屬性用 CSS 寫法）。 */
export function lookOf(it, page) {
  const p = it.props, s = {};
  const font = () => { s['font-size'] = px(p.size || 16); s['font-weight'] = String(p.weight || 400); s['color'] = p.color || '#111827'; s['text-align'] = p.align || 'left'; };
  switch (it.kind) {
    case 'heading': font(); s['line-height'] = '1.2'; s['margin'] = '0'; s['white-space'] = 'pre-wrap'; s['overflow-wrap'] = 'anywhere'; break;
    case 'text': font(); s['line-height'] = String(p.lineHeight || 1.6); s['margin'] = '0'; s['white-space'] = 'pre-wrap'; s['overflow-wrap'] = 'anywhere'; break;
    case 'button':
      font(); s['display'] = 'flex'; s['align-items'] = 'center'; s['justify-content'] = p.align === 'left' ? 'flex-start' : p.align === 'right' ? 'flex-end' : 'center';
      s['padding'] = '0 18px'; s['background'] = p.bg || '#2563eb'; s['border-radius'] = px(p.radius ?? 10); s['text-decoration'] = 'none'; s['box-sizing'] = 'border-box'; s['cursor'] = 'pointer';
      break;
    case 'image': s['display'] = 'block'; s['width'] = '100%'; s['height'] = '100%'; s['object-fit'] = p.fit || 'cover'; s['border-radius'] = px(p.radius || 0); break;
    case 'box':
      s['background'] = p.bg || 'transparent'; s['border-radius'] = px(p.radius || 0);
      if (p.border) s['border'] = px(p.border) + ' solid ' + (p.borderColor || '#e5e7eb');
      if (p.shadow) s['box-shadow'] = '0 10px 30px rgba(15,23,42,.12)';
      s['box-sizing'] = 'border-box';
      break;
    case 'divider': s['border'] = '0'; s['border-top'] = px(p.thick || 1) + ' solid ' + (p.color || '#e5e7eb'); s['margin'] = '0'; s['align-self'] = 'center'; break;
    case 'video': s['display'] = 'block'; s['width'] = '100%'; s['height'] = '100%'; s['border'] = '0'; s['border-radius'] = px(p.radius || 12); break;
  }
  if (p.opacity != null && p.opacity < 1) s['opacity'] = String(p.opacity);
  void page;
  return s;
}

/** 電腦版：格網位置。 */
export function gridPos(it) {
  return { 'grid-column': `${it.x + 1} / span ${it.w}`, 'grid-row': `${it.y + 1} / span ${it.h}`, 'min-width': '0', 'min-height': '0' };
}

/** 呢個元件係咪完全包住另一個（例如卡片底色方塊）。 */
const inside = (o, b) => o.x >= b.x && o.x + o.w <= b.x + b.w && o.y >= b.y && o.y + o.h <= b.y + b.h;

/**
 * 手機版：喺手機有冇顯示。用家冇揀就自動：包住其他元件嘅「底色方塊」（例如卡片背景）
 * 喺手機一個個疊落去會變成空白方塊，所以預設隱藏。
 */
export function mobileHidden(it, sec) {
  if (it.mobile.hidden != null) return !!it.mobile.hidden;
  return it.kind === 'box' && sec.items.some(o => o !== it && inside(o, it));
}
/** 手機版：要顯示嘅元件（已排次序）。 */
export const mobileItems = sec => WebDoc.mobileOrder(sec).filter(it => !mobileHidden(it, sec));

/** 手機版：元件高度。文字類跟內容；圖片、方塊、影片保持電腦版嘅長闊比例；用家揀咗高度就用佢。 */
/** 手機版字體：大字縮細（52px 嘅大標題喺手機會太大），細字唔郁。 */
export const mobileFont = size => size > 28 ? Math.round(Math.max(26, size * 0.62)) : size > 20 ? Math.round(size * 0.85) : size;

export function mobileSize(it, page) {
  const font = 'text' in it.props ? { 'font-size': px(mobileFont(it.props.size || 16)) } : {};
  if (it.mobile.h) return { height: px(it.mobile.h * ROW), ...font };
  if (it.kind === 'heading' || it.kind === 'text') return { height: 'auto', ...font };
  if (it.kind === 'button') return { height: px(clamp(it.h * ROW, 44, 56)), width: 'auto', 'min-width': '60%', 'align-self': it.props.align === 'right' ? 'flex-end' : it.props.align === 'left' ? 'flex-start' : 'center', ...font };
  if (it.kind === 'divider') return { height: 'auto' };
  const w = it.w * colWidth(page) + (it.w - 1) * GAP, h = it.h * ROW;
  return { height: 'auto', 'aspect-ratio': `${Math.round(w)} / ${Math.round(h)}` };
}

export const fontOf = page => FONTS[page.font] || FONTS.system;

/** { 'a-b': v } → 'a-b:v;'（匯出 CSS 用）。 */
export const cssText = o => Object.entries(o).map(([k, v]) => `${k}: ${v};`).join(' ');
/** 套用去 DOM element（編輯器用）。 */
export function applyCss(e, o) { for (const [k, v] of Object.entries(o)) e.style.setProperty(k, v); }
