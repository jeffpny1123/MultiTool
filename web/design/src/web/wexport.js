// 網頁工具：匯出 React + TypeScript 專案（Vite）。
//   package.json、index.html、vite.config.ts、tsconfig.json、src/main.tsx、src/App.tsx、
//   src/sections/<區塊>.tsx（每個區塊一個元件）、src/styles.css、src/assets/（圖片）、README.md
// 打 npm install、npm run dev 就行到；npm run build 出可以放上網嘅檔案。
import JSZip from 'jszip';
import { COLS, ROW, GAP, embedUrl } from './wdoc.js';
import { PAD_X, lookOf, gridPos, mobileItems, mobileHidden, mobileSize, fontOf, cssText } from './wstyle.js';

const J = s => JSON.stringify(String(s ?? ''));               // JSX 入面嘅字串（自動處理引號同換行）
const pascal = (s, i) => {
  const w = String(s || '').replace(/[^A-Za-z0-9]+/g, ' ').trim().split(' ').filter(Boolean).map(x => x[0].toUpperCase() + x.slice(1).toLowerCase()).join('');
  if (!/^[A-Za-z]/.test(w)) return 'Section' + (i + 1);
  return /Section$/.test(w) ? w : w + 'Section';
};
const slug = s => String(s || '').toLowerCase().replace(/[^a-z0-9]+/g, '-').replace(/^-+|-+$/g, '') || 'my-site';
const extOfData = u => (/^data:image\/(png|jpeg|jpg|gif|webp|svg\+xml)/.exec(u) || [])[1]?.replace('jpeg', 'jpg').replace('svg+xml', 'svg') || 'png';
const dataBytes = u => { const b = atob(u.slice(u.indexOf(',') + 1)); const a = new Uint8Array(b.length); for (let i = 0; i < b.length; i++) a[i] = b.charCodeAt(i); return a; };

/** 生成所有檔案：回傳 { 路徑: 字串 / Uint8Array }。 */
export function buildFiles(d) {
  const files = {}, page = d.page, title = d.title || 'My page', name = slug(title);
  // 用到嘅圖片：每張變成 src/assets/img-N.ext，元件 import 佢
  const assetFile = {};
  let n = 0;
  const assetOf = id => {
    if (!id || !d.assets[id]) return null;
    if (!assetFile[id]) { n++; assetFile[id] = { file: `img-${n}.${extOfData(d.assets[id])}`, varName: `img${n}` }; files['src/assets/' + assetFile[id].file] = dataBytes(d.assets[id]); }
    return assetFile[id];
  };

  // ---------- CSS ----------
  let css = `/* 由 Rabi Toolkit 網頁工具產生 */\n*, *::before, *::after { box-sizing: border-box; }\nbody { margin: 0; }\n`;
  css += `.page { background: ${page.bg}; font-family: ${fontOf(page)}; color: #111827; min-height: 100vh; }\n`;
  css += `.section { position: relative; background-size: cover; background-position: center; }\n`;
  css += `.grid { max-width: ${page.width}px; margin: 0 auto; padding: 0 ${PAD_X}px; display: grid; grid-template-columns: repeat(${COLS}, minmax(0, 1fr)); column-gap: ${GAP}px; }\n`;
  css += `.item { position: relative; }\n`;
  let mcss = '';
  const names = new Set();
  const comps = d.sections.map((sec, si) => {
    let cname = pascal(sec.name, si); while (names.has(cname)) cname += si + 1; names.add(cname);
    const sc = `s${si + 1}`;
    css += `\n/* ${String(sec.name || cname).replace(/\*\//g, '')} */\n`;
    const bg = assetOf(sec.bgImage);
    css += `.${sc} { background-color: ${sec.bg || 'transparent'}; }\n`;
    css += `.${sc} > .grid { grid-template-rows: repeat(${sec.rows}, ${ROW}px); }\n`;
    // 元件：位置 + 外觀；重疊嘅時候後面嗰個喺上面
    const order = new Map(mobileItems(sec).map((it, k) => [it.id, k]));
    const jsx = [];
    const imports = new Set();
    sec.items.forEach((it, k) => {
      const ic = `${sc}-${k + 1}`;
      css += `.${ic} { ${cssText({ ...gridPos(it), 'z-index': String(k + 1) })} }\n`;
      const look = lookOf(it, page);
      if (it.kind === 'button' || it.kind === 'heading' || it.kind === 'text' || it.kind === 'box' || it.kind === 'divider') css += `.${ic} { ${cssText(look)} }\n`;
      else css += `.${ic} > * { ${cssText(look)} }\n`;
      // 手機
      if (mobileHidden(it, sec)) mcss += `  .${ic} { display: none; }\n`;
      else mcss += `  .${ic} { order: ${order.get(it.id)}; ${cssText(mobileSize(it, page))} }\n`;
      const p = it.props;
      switch (it.kind) {
        case 'heading': { const h = 'h' + Math.min(6, Math.max(1, p.level || 1)); jsx.push(`<${h} className="item ${ic}">{${J(p.text)}}</${h}>`); break; }
        case 'text': jsx.push(`<p className="item ${ic}">{${J(p.text)}}</p>`); break;
        case 'button': {
          const ext = /^https?:\/\//i.test(p.href || '');
          jsx.push(`<a className="item ${ic}" href={${J(p.href || '#')}}${ext ? ' target="_blank" rel="noreferrer"' : ''}>{${J(p.text)}}</a>`);
          break;
        }
        case 'image': {
          const a = assetOf(p.src);
          if (a) { imports.add(`import ${a.varName} from '../assets/${a.file}';`); jsx.push(`<div className="item ${ic}"><img src={${a.varName}} alt={${J(p.alt)}} /></div>`); }
          else jsx.push(`<div className="item ${ic}"><div style={{ width: '100%', height: '100%', background: '#e5e7eb', borderRadius: ${p.radius || 0} }} /></div>`);
          break;
        }
        case 'box': jsx.push(`<div className="item ${ic}" />`); break;
        case 'divider': jsx.push(`<hr className="item ${ic}" />`); break;
        case 'video': {
          const u = embedUrl(p.url);
          jsx.push(u ? `<div className="item ${ic}"><iframe src={${J(u)}} title={${J(p.title || 'Video')}} allow="accelerometer; autoplay; clipboard-write; encrypted-media; gyroscope; picture-in-picture" allowFullScreen /></div>` : `<div className="item ${ic}" />`);
          break;
        }
      }
    });
    const style = bg ? ` style={{ backgroundImage: \`url(\${${bg.varName}})\` }}` : '';
    if (bg) imports.add(`import ${bg.varName} from '../assets/${bg.file}';`);
    const body = `${[...imports].join('\n')}${imports.size ? '\n\n' : ''}/** ${String(sec.name || cname).replace(/\*\//g, '')} */\nexport default function ${cname}(): JSX.Element {\n  return (\n    <section className="section ${sc}"${style}>\n      <div className="grid">\n${jsx.map(x => '        ' + x).join('\n')}\n      </div>\n    </section>\n  );\n}\n`;
    files[`src/sections/${cname}.tsx`] = body;
    return cname;
  });
  css += `\n/* 手機（闊度 767px 或以下）：元件由上至下排 */\n@media (max-width: 767px) {\n  .grid { display: flex; flex-direction: column; gap: 12px; padding: 32px 16px; grid-template-rows: none !important; }\n  .item { width: 100%; }\n${mcss}}\n`;
  files['src/styles.css'] = css;

  files['src/App.tsx'] = comps.map(c => `import ${c} from './sections/${c}';`).join('\n') +
    `\n\nexport default function App(): JSX.Element {\n  return (\n    <main className="page">\n${comps.map(c => `      <${c} />`).join('\n')}\n    </main>\n  );\n}\n`;
  files['src/main.tsx'] = `import { StrictMode } from 'react';\nimport { createRoot } from 'react-dom/client';\nimport App from './App';\nimport './styles.css';\n\ncreateRoot(document.getElementById('root')!).render(\n  <StrictMode>\n    <App />\n  </StrictMode>,\n);\n`;
  files['src/vite-env.d.ts'] = `/// <reference types="vite/client" />\n`;
  files['index.html'] = `<!doctype html>\n<html lang="en">\n  <head>\n    <meta charset="UTF-8" />\n    <meta name="viewport" content="width=device-width, initial-scale=1.0" />\n    <title>${title.replace(/[<>&]/g, c => ({ '<': '&lt;', '>': '&gt;', '&': '&amp;' }[c]))}</title>\n  </head>\n  <body>\n    <div id="root"></div>\n    <script type="module" src="/src/main.tsx"></script>\n  </body>\n</html>\n`;
  files['package.json'] = JSON.stringify({
    name, private: true, version: '0.1.0', type: 'module',
    scripts: { dev: 'vite', build: 'tsc -b && vite build', preview: 'vite preview' },
    dependencies: { react: '^18.3.1', 'react-dom': '^18.3.1' },
    devDependencies: { '@types/react': '^18.3.12', '@types/react-dom': '^18.3.1', '@vitejs/plugin-react': '^4.3.3', typescript: '~5.6.3', vite: '^5.4.11' },
  }, null, 2) + '\n';
  files['vite.config.ts'] = `import { defineConfig } from 'vite';\nimport react from '@vitejs/plugin-react';\n\nexport default defineConfig({\n  plugins: [react()],\n  base: './',\n});\n`;
  files['tsconfig.json'] = JSON.stringify({
    compilerOptions: {
      target: 'ES2020', useDefineForClassFields: true, lib: ['ES2020', 'DOM', 'DOM.Iterable'], module: 'ESNext', skipLibCheck: true,
      moduleResolution: 'bundler', allowImportingTsExtensions: true, isolatedModules: true, moduleDetection: 'force', noEmit: true, jsx: 'react-jsx',
      strict: true, noUnusedLocals: true, noUnusedParameters: true, noFallthroughCasesInSwitch: true,
    },
    include: ['src'],
  }, null, 2) + '\n';
  files['.gitignore'] = 'node_modules\ndist\n';
  files['README.md'] = `# ${title}\n\nMade with the Rabi Toolkit web page tool. React + TypeScript + Vite.\n\n\`\`\`\nnpm install\nnpm run dev      # preview at http://localhost:5173\nnpm run build    # files to upload are in dist/\n\`\`\`\n\nEach section is a component in \`src/sections/\`; layout and colours are in \`src/styles.css\`.\nDesktop uses a ${COLS}-column CSS grid; screens 767px wide or less stack items top to bottom.\n`;
  return files;
}

/** 打包成 zip（入面一個資料夾，名 = 網站名）。 */
export async function exportZip(d) {
  const files = buildFiles(d), root = slug(d.title) + '/', zip = new JSZip();
  for (const [p, v] of Object.entries(files)) zip.file(root + p, v);
  return zip.generateAsync({ type: 'uint8array', compression: 'DEFLATE', compressionOptions: { level: 6 } });
}
