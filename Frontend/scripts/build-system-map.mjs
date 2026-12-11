// Builds Welly's system map: every page in the intranet and the buttons, fields, tabs, tick boxes and dialogs on it.
// It reads the code (routes in core/modules.config.ts, each page's template, the child components it uses and the
// dialogs it opens), so the map is regenerated on every release and never drifts.
//
//   node scripts/build-system-map.mjs            -> writes ../ai-data/system-map.json
//
// Cortex loads the file as its Page and Control layers; Welly chat and the task recorder read it from there.
// A control's key is its fixed name (data-welly="...") when it has one, otherwise one made from page + kind + label.
import fs from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';

const here = path.dirname(fileURLToPath(import.meta.url));
const APP = path.resolve(here, '../src/app');
const OUT = path.resolve(here, '../../ai-data/system-map.json');
const rel = f => path.relative(path.resolve(here, '..'), f).replace(/\\/g, '/');

// ── helpers ────────────────────────────────────────────────────────────────
const read = f => fs.readFileSync(f, 'utf8');
const walk = d => fs.readdirSync(d, { withFileTypes: true }).flatMap(e => e.isDirectory() ? walk(path.join(d, e.name)) : [path.join(d, e.name)]);
const slug = s => s.toLowerCase().replace(/&amp;/g, 'and').replace(/[^a-z0-9]+/g, '-').replace(/^-|-$/g, '').slice(0, 48);
const clean = s => (s ?? '')
  .replace(/<!--[\s\S]*?-->/g, ' ')
  .replace(/<mat-icon\b[\s\S]*?<\/mat-icon>/g, ' ')
  .replace(/<mat-spinner\b[\s\S]*?<\/mat-spinner>/g, ' ')
  .replace(/\{\{[\s\S]*?\}\}/g, ' ')
  .replace(/@(if|else|for|switch|case|default)\b[^{]*\{|\}/g, ' ')
  .replace(/<[^>]+>/g, ' ')
  .replace(/&nbsp;/g, ' ').replace(/&amp;/g, '&').replace(/&gt;/g, '>').replace(/&lt;/g, '<').replace(/&rarr;|→/g, '→').replace(/&hellip;|…/g, '…')
  .replace(/\(\s*\)/g, ' ').replace(/\s+/g, ' ').trim();
const attr = (attrs, name) => {
  const m = attrs.match(new RegExp(`(?:^|\\s)${name}\\s*=\\s*"([^"]*)"`, 'i'));
  if (m) return m[1];
  const b = attrs.match(new RegExp(`\\[${name}\\]\\s*=\\s*"'([^'"]*)'"`, 'i'));
  return b ? b[1] : undefined;
};
const lineAt = (text, idx) => text.slice(0, idx).split('\n').length;
/** index of the brace that closes the one at `open` */
function closeBrace(s, open) {
  let d = 0;
  for (let i = open; i < s.length; i++) { if (s[i] === '{') d++; else if (s[i] === '}' && --d === 0) return i; }
  return s.length - 1;
}
/** index of the paren that closes the one at `open` */
function closeParen(s, open) {
  let d = 0;
  for (let i = open; i < s.length; i++) { if (s[i] === '(') d++; else if (s[i] === ')' && --d === 0) return i; }
  return s.length - 1;
}

// ── component index: selector -> component, class -> component ──────────────
const components = new Map();   // className -> { cls, selector, file, template, tplFile, tplLine0, ts }
const bySelector = new Map();
for (const file of walk(APP).filter(f => f.endsWith('.ts') && !f.endsWith('.spec.ts'))) {
  const ts = read(file);
  if (!ts.includes('@Component(')) continue;
  const parts = ts.split('@Component(').slice(1);
  let offset = ts.indexOf('@Component(');
  for (const part of parts) {
    const cls = part.match(/export\s+class\s+(\w+)/)?.[1];
    const selector = part.match(/selector\s*:\s*'([^']+)'/)?.[1];
    let template = '', tplFile = file, tplLine0 = 0;
    const url = part.match(/templateUrl\s*:\s*'([^']+)'/)?.[1];
    if (url) { tplFile = path.resolve(path.dirname(file), url); if (fs.existsSync(tplFile)) template = read(tplFile); }
    else {
      const t = part.indexOf('template:');
      const b = t >= 0 ? part.indexOf('`', t) : -1;
      if (b >= 0) {
        let e = b + 1;
        while (e < part.length && !(part[e] === '`' && part[e - 1] !== '\\')) e++;
        template = part.slice(b + 1, e);
        tplLine0 = lineAt(ts, offset + 11 + b) - 1;
      }
    }
    if (cls) {
      const c = { cls, selector, file, template, tplFile, tplLine0, ts };
      components.set(cls, c);
      if (selector) for (const s of selector.split(',').map(x => x.trim())) bySelector.set(s, c);
    }
    offset += part.length + 11;
  }
}

// Generic building blocks (page header, empty state, chips, …) carry no task-specific controls.
const isKit = c => /[\\/](ui|shared)[\\/]/.test(c.file) || /^app-(navbar|page-header|sub-nav|empty-state|skeleton|status-chip|loading|stat|kpi|chip|avatar|spinner)/.test(c.selector ?? '');

// ── control extraction from one template ───────────────────────────────────
function guards(tpl) {
  const out = [];
  const re = /@if\s*\(/g; let m;
  while ((m = re.exec(tpl))) {
    const p = closeParen(tpl, m.index + m[0].length - 1);
    const cond = tpl.slice(m.index + m[0].length, p);
    const ob = tpl.indexOf('{', p);
    if (ob < 0) continue;
    if (/\b(is[A-Z]?[a-z]*Admin\w*|admin\w*|Admin|isManager\w*|can[A-Z]\w*|hasPerm\w*|permissions?\w*|isOwner\w*|role|isSuper\w*|isDirector\w*|isFinance\w*)\b/.test(cond)) out.push({ from: ob, to: closeBrace(tpl, ob), cond: cond.replace(/\s+/g, ' ').trim().slice(0, 120) });
  }
  return out;
}

const extractCache = new Map();
function extract(c) {
  if (extractCache.has(c.cls)) return extractCache.get(c.cls);
  const r = extractUncached(c); extractCache.set(c.cls, r); return r;
}
function extractUncached(c) {
  const tpl = c.template.replace(/<!--[\s\S]*?-->/g, m => ' '.repeat(m.length));
  const gs = guards(tpl);
  const found = [];
  const push = (kind, label, idx, attrs = '', extra = {}) => {
    label = (label ?? '').replace(/\s+/g, ' ').trim();
    if (!label || label.length < 2 || /^[^a-zA-Z]+$/.test(label)) return;
    const g = gs.filter(x => idx > x.from && idx < x.to).map(x => x.cond);
    found.push({ kind, label: label.slice(0, 120), idx, line: c.tplLine0 + lineAt(tpl, idx), welly: attr(attrs, 'data-welly'), guard: g.length ? g.join(' && ').slice(0, 200) : undefined, ...extra });
  };
  let m;
  // buttons and button-like links
  const btn = /<(button|a)\b((?:[^>"\']|"[^"]*"|\'[^\']*\')*)>([\s\S]*?)<\/\1>/g;
  while ((m = btn.exec(tpl))) {
    const [, tag, attrs, inner] = m;
    if (tag === 'a' && !/mat-\w*button|routerLink|\(click\)|mat-menu-item/.test(attrs)) continue;
    const icon = inner.match(/<mat-icon[^>]*>\s*([a-z_0-9]+)\s*<\/mat-icon>/)?.[1];
    const text = clean(inner) || attr(attrs, 'matTooltip') || attr(attrs, 'aria-label') || attr(attrs, 'title');
    push(/mat-menu-item/.test(attrs) ? 'menu' : tag === 'a' ? 'link' : 'button', text, m.index, attrs, { icon });
  }
  // form fields
  const ff = /<mat-form-field\b((?:[^>"\']|"[^"]*"|\'[^\']*\')*)>([\s\S]*?)<\/mat-form-field>/g;
  while ((m = ff.exec(tpl))) {
    const inner = m[2];
    const label = clean(inner.match(/<mat-label[^>]*>([\s\S]*?)<\/mat-label>/)?.[1]) || attr(inner, 'placeholder');
    const ctl = inner.match(/<(input|textarea|mat-select|select|mat-date-range-input)\b((?:[^>"\']|"[^"]*"|\'[^\']*\')*)>/);
    const kind = !ctl ? 'field' : ctl[1] === 'mat-select' || ctl[1] === 'select' ? 'select' : ctl[1] === 'textarea' ? 'textarea' : /matDatepicker|type="date"/.test(ctl[2]) || ctl[1] === 'mat-date-range-input' ? 'date' : 'field';
    push(kind, label, m.index, (ctl?.[2] ?? '') + ' ' + m[1]);
  }
  // tick boxes, switches, radios
  const cb = /<(mat-checkbox|mat-slide-toggle|mat-radio-button)\b((?:[^>"\']|"[^"]*"|\'[^\']*\')*)>([\s\S]*?)<\/\1>/g;
  while ((m = cb.exec(tpl))) push(m[1] === 'mat-slide-toggle' ? 'switch' : m[1] === 'mat-radio-button' ? 'radio' : 'checkbox', clean(m[3]) || attr(m[2], 'aria-label'), m.index, m[2]);
  // tabs
  const tab = /<mat-tab\b((?:[^>"\']|"[^"]*"|\'[^\']*\')*)>/g;
  while ((m = tab.exec(tpl))) push('tab', attr(m[1], 'label'), m.index, m[1]);
  // file pickers
  const file = /<input\b([^>]*type="file"[^>]*)>/g;
  while ((m = file.exec(tpl))) push('upload', attr(m[1], 'aria-label') || attr(m[1], 'title') || `File picker${attr(m[1], 'accept') ? ` (${attr(m[1], 'accept')})` : ''}`, m.index, m[1]);
  // anything else someone gave a fixed name
  const named = /<([a-z][\w-]*)\b([^>]*data-welly="[^"]+"[^>]*)>/g;
  while ((m = named.exec(tpl))) if (!found.some(f => Math.abs(f.idx - m.index) < 3 || (f.welly && f.welly === attr(m[2], 'data-welly')))) push('control', attr(m[2], 'aria-label') || attr(m[2], 'data-welly'), m.index, m[2]);

  // child components and dialogs
  const children = [...new Set([...tpl.matchAll(/<(app-[\w-]+)/g)].map(x => x[1]))]
    .map(s => ({ c: bySelector.get(s), idx: tpl.indexOf('<' + s) })).filter(x => x.c);
  const dialogs = [...new Set([...c.ts.matchAll(/\.open\(\s*(\w+Component)\b/g)].map(x => x[1]))].map(n => components.get(n)).filter(Boolean);
  return { controls: found.sort((a, b) => a.idx - b.idx), children, dialogs, tpl };
}

// ── routes ─────────────────────────────────────────────────────────────────
const cfgFile = path.join(APP, 'core/modules.config.ts');
const cfg = read(cfgFile);
const modules = [...cfg.matchAll(/\{\s*key:\s*'([^']+)',\s*name:\s*'([^']+)',\s*description:\s*'([^']*)',\s*icon:\s*'([^']+)',\s*route:\s*'([^']+)'/g)]
  .map(m => ({ key: m[1], name: m[2], description: m[3], icon: m[4], route: m[5] }));
const body = cfg.slice(cfg.indexOf('export function getModuleRoutes'));
const starts = [...body.matchAll(/\bpath:\s*'([^']*)'/g)];
const routes = [];
for (let i = 0; i < starts.length; i++) {
  const seg = body.slice(starts[i].index, starts[i + 1]?.index ?? body.length);
  // a module with its own routes file (loadChildren): each child with a component is a page under this path
  const kids = seg.match(/loadChildren:\s*\(\)\s*=>\s*import\('([^']+)'\)/);
  if (kids) {
    const rf = path.resolve(path.dirname(cfgFile), kids[1] + '.ts');
    if (fs.existsSync(rf)) {
      const rt = read(rf);
      for (const m of rt.matchAll(/\{\s*path:\s*'([^']*)',\s*(?:title:\s*'([^']*)',\s*)?loadComponent:\s*\(\)\s*=>\s*import\('[^']+'\)\.then\(m => m\.(\w+)\)/g)) {
        const comp = components.get(m[3]);
        if (comp && /Shell/.test(m[3])) continue;
        routes.push({ path: '/' + starts[i][1] + (m[1] ? '/' + m[1] : ''), title: m[2] || seg.match(/title:\s*'([^']+)'/)?.[1], cls: m[3],
          module: seg.match(/module:\s*'([^']+)'/)?.[1], guarded: /moduleGuard/.test(seg), admin: /adminGuard|cortexGuard|roles?:\s*\[/.test(seg) });
      }
    }
    continue;
  }
  const imp = seg.match(/import\('([^']+)'\)\.then\(m => m\.(\w+)\)/);
  if (!imp) continue;
  routes.push({
    path: '/' + starts[i][1], title: seg.match(/title:\s*'([^']+)'/)?.[1], cls: imp[2],
    module: seg.match(/module:\s*'([^']+)'/)?.[1], guarded: /moduleGuard/.test(seg), admin: /adminGuard|roles?:\s*\[/.test(seg),
    sections: seg.match(/subPageRoutes\((\w+)/)?.[1],
  });
}
function sectionsOf(name) {
  const im = cfg.match(new RegExp(`import\\s*\\{[^}]*\\b${name}\\b[^}]*\\}\\s*from\\s*'([^']+)'`));
  if (!im) return [];
  const f = path.resolve(path.dirname(cfgFile), im[1] + '.ts');
  return [...read(f).matchAll(/\{\s*(?:group:\s*'[^']*',\s*)?slug:\s*'([^']+)',\s*label:\s*'([^']+)'(?:[^}]*?hint:\s*'((?:[^'\\]|\\.)*)')?/g)].map(m => ({ slug: m[1], label: m[2], hint: m[3] }));
}

// ── assemble pages ──────────────────────────────────────────────────────────
const pages = [], controls = [], keys = new Set();
const moduleOf = r => r.module ?? modules.find(m => r.path === m.route || r.path.startsWith(m.route + '/'))?.key ?? null;
function uniqueKey(k) { k = k.slice(0, 116); let u = k, n = 2; while (keys.has(u)) u = `${k}~${n++}`; keys.add(u); return u; }

/** Walk a component (and its children and dialogs) and add its controls to a page. Template slice limits for sections. */
function collect(page, c, range, depth, seen, dialogKey) {
  if (!c || depth > 4) return;
  const key = c.cls + '|' + (range ? range.join('-') : '');
  if (seen.has(key)) return; seen.add(key);
  const { controls: list, children, dialogs } = extract(c);
  const inRange = idx => !range || (idx >= range[0] && idx <= range[1]);
  for (const x of list.filter(x => inRange(x.idx) && !(range?.excl ?? []).some(([a, b]) => x.idx > a && x.idx < b))) {
    const base = x.welly ? `ctl:${x.welly}` : `ctl:${page.route}#${x.kind}:${slug(x.label)}`;
    controls.push({ key: uniqueKey(base), page: page.key, dialog: dialogKey, kind: x.kind, label: x.label, icon: x.icon, welly: x.welly, guard: x.guard, component: c.cls, file: rel(c.tplFile), line: x.line });
  }
  for (const ch of children.filter(ch => inRange(ch.idx) && !(range?.excl ?? []).some(([a, b]) => ch.idx > a && ch.idx < b))) {
    if (!isKit(ch.c)) collect(page, ch.c, null, depth + 1, seen, dialogKey);
  }
  if (!range || range.ownsDialogs) for (const d of dialogs) {
    if (seen.has(d.cls + '|')) continue;
    const dk = uniqueKey(`ctl:${page.route}#dialog:${slug(d.cls.replace(/Component$/, '').replace(/([a-z])([A-Z])/g, '$1 $2'))}`);
    const title = clean(d.template.match(/<h[12][^>]*mat-dialog-title[^>]*>([\s\S]*?)<\/h[12]>/)?.[1]) || d.cls.replace(/(Dialog)?Component$/, '').replace(/([a-z])([A-Z])/g, '$1 $2');
    controls.push({ key: dk, page: page.key, dialog: dialogKey, kind: 'dialog', label: title.slice(0, 120), component: d.cls, file: rel(d.tplFile), line: d.tplLine0 + 1 });
    collect(page, d, null, depth + 1, seen, dk);
  }
}

for (const r of routes) {
  const c = components.get(r.cls);
  const mod = moduleOf(r);
  const page = { key: `page:${r.path}`, route: r.path, label: r.title ?? r.cls, module: mod, permission: r.guarded ? mod : null, adminOnly: r.admin || undefined, component: r.cls, file: c ? rel(c.file) : undefined };
  if (r.path.includes(':')) page.dynamic = true;
  const secs = r.sections ? sectionsOf(r.sections) : [];
  if (!c) { pages.push(page); continue; }
  if (!secs.length) { pages.push(page); collect(page, c, null, 0, new Set()); continue; }

  // a page split into sections: each @case ('slug') { … } block belongs to its sub-page, the rest to the parent
  const tpl = c.template;
  const blocks = [];
  for (const s of secs) {
    const at = tpl.search(new RegExp(`@case\\s*\\(\\s*'${s.slug.replace(/[-]/g, '\\-')}'\\s*\\)\\s*\\{`));
    if (at >= 0) { const ob = tpl.indexOf('{', at); blocks.push({ s, range: [ob, closeBrace(tpl, ob)] }); } else blocks.push({ s, range: null });
  }
  page.sections = secs.map(s => s.slug);
  pages.push(page);
  const parentRange = [0, tpl.length]; parentRange.excl = blocks.filter(b => b.range).map(b => b.range); parentRange.ownsDialogs = true;
  collect(page, c, parentRange, 0, new Set());
  for (const b of blocks) {
    const sp = { key: `page:${r.path}/${b.s.slug}`, route: `${r.path}/${b.s.slug}`, label: `${r.title ?? mod} › ${b.s.label}`, summary: b.s.hint, module: mod, permission: page.permission, parent: page.key, component: r.cls, file: page.file };
    pages.push(sp);
    if (b.range) collect(sp, c, b.range, 0, new Set());
    else { // section rendered by its own component (selector named after the slug), if there is one
      const own = [...bySelector.values()].find(x => x.selector && new RegExp(`-${b.s.slug}$`).test(x.selector) && x.file.includes(path.sep + (r.path.split('/')[1]) ));
      if (own) collect(sp, own, null, 1, new Set());
    }
  }
}

const out = {
  generatedAt: new Date().toISOString(),
  note: 'Generated by Frontend/scripts/build-system-map.mjs. Do not edit by hand; run npm run map.',
  modules, pages, controls,
  counts: { pages: pages.length, controls: controls.length, named: controls.filter(c => c.welly).length, dialogs: controls.filter(c => c.kind === 'dialog').length },
};
fs.writeFileSync(OUT, JSON.stringify(out, null, 1));
console.log(`System map: ${out.counts.pages} pages, ${out.counts.controls} controls (${out.counts.dialogs} dialogs, ${out.counts.named} with fixed names) -> ${path.relative(process.cwd(), OUT)}`);
