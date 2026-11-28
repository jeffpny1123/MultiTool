// 網頁工具自己畫嘅圖示（24×24，線條）。
const S = d => '<svg viewBox="0 0 24 24" width="18" height="18" fill="none" stroke="currentColor" stroke-width="1.7" stroke-linecap="round" stroke-linejoin="round">' + d + '</svg>';
export const WICON = {
  web: S('<rect x="3" y="4" width="18" height="16" rx="2.5"/><path d="M3 8.5h18"/><circle cx="6" cy="6.3" r=".6" fill="currentColor"/><circle cx="8.2" cy="6.3" r=".6" fill="currentColor"/><path d="M7 12h6M7 15.5h10"/>'),
  heading: S('<path d="M6 5v14M16 5v14M6 12h10"/><path d="M19.5 19v-5l-1.5 1"/>'),
  text: S('<path d="M5 6h14M5 10h14M5 14h14M5 18h9"/>'),
  button: S('<rect x="3" y="7.5" width="18" height="9" rx="4.5"/><path d="M9 12h6"/>'),
  image: S('<rect x="3" y="4.5" width="18" height="15" rx="2.5"/><circle cx="9" cy="10" r="2"/><path d="M21 16l-5-5-9 8.5"/>'),
  box: S('<rect x="4" y="4" width="16" height="16" rx="3.5"/>'),
  divider: S('<path d="M3 12h18"/><path d="M8 7h8M8 17h8" opacity=".4"/>'),
  video: S('<rect x="3" y="5" width="18" height="14" rx="2.5"/><path d="M10 9.5v5l4.5-2.5z"/>'),
  add: S('<rect x="4" y="4" width="16" height="16" rx="3"/><path d="M12 8.5v7M8.5 12h7"/>'),
  layers: S('<path d="M12 3.5l8.5 4.5L12 12.5 3.5 8z"/><path d="M3.5 12L12 16.5 20.5 12"/><path d="M3.5 16L12 20.5 20.5 16"/>'),
  props: S('<path d="M4 7h10M18 7h2M4 17h4M12 17h8"/><circle cx="16" cy="7" r="2"/><circle cx="10" cy="17" r="2"/>'),
  page: S('<path d="M6 3h8l4 4v14H6z"/><path d="M14 3v4h4"/>'),
  section: S('<rect x="3" y="5" width="18" height="6" rx="1.5"/><rect x="3" y="13" width="18" height="6" rx="1.5" opacity=".45"/>'),
  desktop: S('<rect x="3" y="4.5" width="18" height="12" rx="1.8"/><path d="M9 20h6M12 16.5V20"/>'),
  mobile: S('<rect x="7" y="2.8" width="10" height="18.4" rx="2.2"/><path d="M11 18h2"/>'),
};
