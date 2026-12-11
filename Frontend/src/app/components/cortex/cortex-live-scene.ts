import { DEPT_LABEL, LiveDept, LiveGraph, LiveHandoff, LiveNode, LiveType } from './cortex-live-data';

/**
 * Cortex Live's stage: a rotating 3D scene drawn on a 2D canvas with a perspective projection (focal distance 1400).
 * World units: Welly at the origin, modules on a ring of 230, outside sources on a ring of 392, the floor at y 118
 * (y grows downwards, so Operations at −42 sits above Money at 0 and People and admin at +42).
 */

export type LineType = LiveType | 'welly';
export const LINE_STYLE: Record<LineType, { color: string; label: string; help: string; marker: string }> = {
  auto: { color: '#2EE6B6', label: 'Automatic', help: 'The system passes the work on by itself.', marker: 'Solid line, arrowhead' },
  human: { color: '#5AA9FF', label: 'Someone acts', help: 'A person must notice it and do it.', marker: 'Dashed line, person icon' },
  read: { color: '#A3AECB', label: 'Read only', help: 'One module only looks at another\'s data; no work passes.', marker: 'Dotted line, arrowhead' },
  gap: { color: '#FFB23E', label: 'Not built', help: 'Nothing connects them yet: this hand-off isn\'t built.', marker: 'Dashed line that stops, "!" circle' },
  welly: { color: '#B48CFF', label: 'Into Welly', help: 'Welly\'s agents can read this module\'s data.', marker: 'Thin curved line to the centre' },
};

/** Colours for each theme. The light set is darker so lines and labels keep their contrast on a light stage. */
export interface LivePalette {
  stage: [string, string]; grid: string; ring: string; sweep: string; drop: string; shadowA: number; solid: string;
  text: string; sourceText: string; nodeFill: string; hexTint: number; sourceFill: string; sourceLine: string; select: string;
  personBg: string; gapInk: string; badge: string; grey: string; glow: string; globe: string; orbit: string; orbitDot: string;
  lines: Record<LineType, string>; dept: Record<LiveDept, string>; token: string;
  /** The small plate behind node names, so lines never run through the text. */
  plate: string; plateLine: string;
  /** Department label colours on the stage (full strength, 4.5:1 or better). */
  deptText: Record<LiveDept, string>;
}
export const PALETTE: Record<'dark' | 'light', LivePalette> = {
  dark: {
    stage: ['#0D1630', '#050912'], grid: '120,160,255', ring: '140,175,255', sweep: '46,230,182', drop: '160,185,255', shadowA: 0.22, solid: '180,140,255',
    text: '#E8EEFF', sourceText: '#C9D3EE', nodeFill: '10,16,32', hexTint: 0.38, sourceFill: 'rgba(20,30,58,0.95)', sourceLine: '#A3AECB', select: '#FFE9A8',
    personBg: '#0A1020', gapInk: '#1A1000', badge: '#FFB23E', grey: '#59627A', glow: '180,140,255', globe: '232,220,255', orbit: '180,140,255', orbitDot: '#E8DCFF',
    lines: { auto: '#2EE6B6', human: '#5AA9FF', read: '#A3AECB', gap: '#FFB23E', welly: '#B48CFF' }, token: '#FFD45C', plate: 'rgba(8,13,28,0.84)', plateLine: 'rgba(160,185,255,0.22)',
    dept: { ops: '110,190,255', money: '120,235,190', people: '190,150,255' },
    deptText: { ops: '110,190,255', money: '120,235,190', people: '190,150,255' },
  },
  light: {
    stage: ['#FFFFFF', '#E4EAF6'], grid: '40,70,140', ring: '50,80,160', sweep: '14,159,126', drop: '60,80,130', shadowA: 0.1, solid: '123,79,214',
    text: '#0F1A33', sourceText: '#33405E', nodeFill: '255,255,255', hexTint: 0.24, sourceFill: 'rgba(255,255,255,0.96)', sourceLine: '#5D6A88', select: '#9A6400',
    personBg: '#FFFFFF', gapInk: '#1A1000', badge: '#F0A020', grey: '#A7AFBF', glow: '150,110,240', globe: '90,60,170', orbit: '123,79,214', orbitDot: '#7B4FD6',
    lines: { auto: '#0E9F7E', human: '#1F6FD1', read: '#5D6A88', gap: '#C27400', welly: '#7B4FD6' }, token: '#C98A00', plate: 'rgba(255,255,255,0.92)', plateLine: 'rgba(30,50,110,0.18)',
    dept: { ops: '30,110,200', money: '16,130,90', people: '120,70,200' },
    deptText: { ops: '20,90,170', money: '10,105,72', people: '100,55,180' },
  },
};

const F = 1400;
const FLOOR_Y = 118;
const MOD_R = 230;
const SRC_R = 392;
const DEPT_Y: Record<LiveDept, number> = { ops: -42, money: 0, people: 42 };
const DEPT_ORDER: LiveDept[] = ['ops', 'money', 'people'];
const MOD_ORDER = ['tenders', 'sales', 'logistics', 'stock', 'projects', 'finance', 'books', 'assets', 'callcentre', 'hr', 'paperless', 'tickets', 'flows'];

interface V3 { x: number; y: number; z: number; }
interface P2 { x: number; y: number; s: number; d: number; }
interface Edge { h: LiveHandoff | null; id: string; type: LineType; from: string; to: string; ctrl: V3; pts: P2[]; }
interface Particle { t: number; pauseUntil: number; paused: boolean; size: number; hollow: boolean; }
export interface Cam { yaw: number; pitch: number; zoom: number; panX: number; panY: number; }
export type Hover = { kind: 'node'; id: string; x: number; y: number } | { kind: 'edge'; id: string; x: number; y: number };
export type Focus = { kind: 'node' | 'edge' | 'process'; id: string } | null;

export interface SceneCallbacks {
  /** The scene dropped to its lighter mode (slow device). */
  lite?: () => void;
  hover(h: Hover | null): void;
  click(target: { kind: 'node' | 'edge'; id: string } | null): void;
  dbl(nodeId: string): void;
  rotating(on: boolean): void;
}

export class CortexLiveScene {
  // state the component sets
  hidden = new Set<LineType>();
  health = false;
  reduceMotion = false;
  autoRotate = true;
  solids = true;
  wellyLayer = true;
  speed = 1;
  following = false;
  /** The page's theme: the stage, lines and labels follow it. */
  light = false;
  private get pal() { return PALETTE[this.light ? 'light' : 'dark']; }
  matches = new Set<string>();
  /** Follow a record: what stays lit (the trail so far) and where the gold token is. */
  trail: { nodes: Set<string>; edges: Set<string> } | null = null;
  private token: { edgeId: string | null; nodeId: string; end: number; stuck: boolean; since: number } | null = null;
  /** Move the gold token along a hand-off (end 1 = arrived, 0.5 = waiting half way), or park it on a node. */
  setToken(t: { edgeId: string | null; nodeId: string; stuck: boolean } | null) {
    this.token = t ? { ...t, end: t.stuck ? 0.5 : 1, since: performance.now() / 1000 } : null;
  }
  focus: Focus = null;

  cam: Cam = { yaw: -0.6, pitch: 0.82, zoom: 1, panX: 0, panY: 0 };
  private target: Cam = { ...this.cam };
  static readonly HOME: Cam = { yaw: -0.6, pitch: 0.82, zoom: 1, panX: 0, panY: 0 };

  private ctx: CanvasRenderingContext2D;
  private graph: LiveGraph | null = null;
  private pos = new Map<string, V3>();
  private angle = new Map<string, number>();
  private deptArc = new Map<LiveDept, [number, number]>();
  private edges: Edge[] = [];
  private particles = new Map<string, Particle[]>();
  private nodeHit: { id: string; x: number; y: number; r: number; d: number }[] = [];
  private hex: V3[][] = [];
  private w = 0; private h = 0; private dpr = 1;
  private raf = 0; private last = 0; private time = 0; private sweep = 0;
  private hovered: Hover | null = null;
  private drag: { x: number; y: number; moved: boolean; pan: boolean; id: number } | null = null;
  private wasRotating = false;
  private ro: ResizeObserver;

  constructor(private canvas: HTMLCanvasElement, private cb: SceneCallbacks) {
    this.ctx = canvas.getContext('2d')!;
    this.ro = new ResizeObserver(() => this.resize());
    this.ro.observe(canvas);
    this.resize();
    this.buildHexFloor();
    canvas.addEventListener('pointerdown', this.onDown);
    canvas.addEventListener('pointermove', this.onMove);
    canvas.addEventListener('pointerup', this.onUp);
    canvas.addEventListener('pointercancel', this.onUp);
    canvas.addEventListener('pointerleave', this.onLeave);
    canvas.addEventListener('wheel', this.onWheel, { passive: false });
    canvas.addEventListener('dblclick', this.onDbl);
    canvas.addEventListener('contextmenu', e => e.preventDefault());
    document.addEventListener('visibilitychange', this.onVisibility);
  }

  /** Stop drawing while the tab is hidden; resume (without a time jump) when it is shown again. */
  private onVisibility = () => {
    if (document.hidden) { cancelAnimationFrame(this.raf); this.raf = 0; }
    else if (this.started && !this.raf) this.start();
  };
  private started = false;

  destroy() {
    cancelAnimationFrame(this.raf);
    this.ro.disconnect();
    this.canvas.removeEventListener('pointerdown', this.onDown);
    this.canvas.removeEventListener('pointermove', this.onMove);
    this.canvas.removeEventListener('pointerup', this.onUp);
    this.canvas.removeEventListener('pointercancel', this.onUp);
    this.canvas.removeEventListener('pointerleave', this.onLeave);
    this.canvas.removeEventListener('wheel', this.onWheel);
    this.canvas.removeEventListener('dblclick', this.onDbl);
    document.removeEventListener('visibilitychange', this.onVisibility);
  }

  start() {
    this.started = true;
    cancelAnimationFrame(this.raf);
    this.last = performance.now();
    const loop = (t: number) => { this.frame(t); this.raf = requestAnimationFrame(loop); };
    this.raf = requestAnimationFrame(loop);
  }

  /**
   * Performance fallback: when drawing a frame costs over 20 ms for 2 s, halve the particles and drop the floor grid
   * and the wireframe solids. Measured as the time spent drawing, so a slow display or a throttled tab does not count.
   */
  lite = false;
  private slowFor = 0;
  private watchCost(cost: number, dt: number) {
    if (this.lite) return;
    this.slowFor = cost > 20 ? this.slowFor + dt : 0;
    if (this.slowFor >= 2) { this.lite = true; this.trimParticles(); this.canvas.dataset['lite'] = 'true'; this.cb.lite?.(); }
  }
  private trimParticles() {
    for (const [k, ps] of this.particles) this.particles.set(k, ps.filter((_, i) => i % 2 === 0));
  }
  private maxParticles() { return this.lite ? CortexLiveScene.MAX_PARTICLES / 2 : CortexLiveScene.MAX_PARTICLES; }

  setData(g: LiveGraph) {
    this.graph = g;
    this.layout();
    this.particles.clear();
  }

  resetView() { this.target = { ...CortexLiveScene.HOME }; if (this.reduceMotion) this.cam = { ...this.target }; }

  /** Turn the scene so this node faces the viewer, and optionally zoom in on it. */
  focusNode(id: string, zoomIn = false) {
    const p = this.pos.get(id); if (!p) return;
    const t = this.target;
    if (id !== 'welly') {
      const a = Math.atan2(p.z, p.x);
      let yaw = -Math.PI / 2 - a;
      while (yaw - t.yaw > Math.PI) yaw -= Math.PI * 2;
      while (yaw - t.yaw < -Math.PI) yaw += Math.PI * 2;
      t.yaw = yaw;
    }
    if (zoomIn) {
      t.zoom = Math.max(t.zoom, 2);
      const q = this.projectWith(p, { ...t, panX: 0, panY: 0 });
      t.panX = -(q.x - this.cx()); t.panY = -(q.y - this.h / 2);
    } else { t.panX = 0; t.panY = 0; }
    if (this.reduceMotion) this.cam = { ...t };
  }

  /** Screen position of a node (for the keyboard list's tooltip-free announcements and tests). */
  screenOf(id: string) { const p = this.pos.get(id); return p ? this.project(p) : null; }

  // ── layout ────────────────────────────────────────────────────────────────
  private layout() {
    const g = this.graph!; this.pos.clear(); this.angle.clear(); this.deptArc.clear();
    const mods = g.nodes.filter(n => n.kind === 'module')
      .sort((a, b) => DEPT_ORDER.indexOf(a.department!) - DEPT_ORDER.indexOf(b.department!) || rank(a.id) - rank(b.id));
    const gapSlots = 0.7;
    const depts = DEPT_ORDER.filter(d => mods.some(m => m.department === d));
    const slots = mods.length + gapSlots * depts.length;
    const step = (Math.PI * 2) / slots;
    let a = -Math.PI / 2;
    for (const d of depts) {
      const start = a;
      for (const m of mods.filter(x => x.department === d)) {
        this.angle.set(m.id, a + step / 2);
        this.pos.set(m.id, { x: MOD_R * Math.cos(a + step / 2), y: DEPT_Y[d], z: MOD_R * Math.sin(a + step / 2) });
        a += step;
      }
      this.deptArc.set(d, [start, a]);
      a += step * gapSlots;
    }
    const welly = g.nodes.find(n => n.kind === 'welly');
    if (welly) this.pos.set(welly.id, { x: 0, y: 0, z: 0 });

    // sources: at the mean angle of what they feed, then spread so no two sit on top of each other
    const src = g.nodes.filter(n => n.kind === 'source').map(n => {
      const fed = n.feeds.map(f => this.angle.get(f)).filter((x): x is number => x != null);
      const ang = fed.length ? Math.atan2(fed.reduce((s, x) => s + Math.sin(x), 0), fed.reduce((s, x) => s + Math.cos(x), 0)) : 0;
      return { n, ang };
    }).sort((x, y) => x.ang - y.ang);
    const minSep = 0.34;
    for (let iter = 0; iter < 40; iter++) {
      let moved = false;
      for (let i = 0; i < src.length; i++) {
        const j = (i + 1) % src.length; if (j === i) break;
        let diff = src[j].ang - src[i].ang; if (j === 0) diff += Math.PI * 2;
        if (diff < minSep) { const push = (minSep - diff) / 2; src[i].ang -= push; src[j].ang += push; moved = true; }
      }
      if (!moved) break;
    }
    for (const s of src) { this.angle.set(s.n.id, s.ang); this.pos.set(s.n.id, { x: SRC_R * Math.cos(s.ang), y: -18, z: SRC_R * Math.sin(s.ang) }); }

    // edges: quadratic Béziers, control point pulled towards the centre and lifted; parallel ones fan out
    this.edges = [];
    const pairCount = new Map<string, number>();
    const add = (h: LiveHandoff | null, id: string, type: LineType, from: string, to: string) => {
      const p0 = this.pos.get(from), p2 = this.pos.get(to); if (!p0 || !p2) return;
      const key = [from, to].sort().join('|'); const i = pairCount.get(key) ?? 0; pairCount.set(key, i + 1);
      const mx = (p0.x + p2.x) / 2, my = (p0.y + p2.y) / 2, mz = (p0.z + p2.z) / 2;
      const pull = type === 'welly' ? 0.75 : 0.55;
      this.edges.push({ h, id, type, from, to, pts: [], ctrl: { x: mx * pull, y: my - 70 - i * 34, z: mz * pull } });
    };
    for (const h of g.handoffs) add(h, h.id, h.type, h.from, h.to);
    if (welly) for (const m of g.wellyReads) add(null, `welly:${m}`, 'welly', m, welly.id);
  }

  private buildHexFloor() {
    const s = 46, rMax = 470, w = Math.sqrt(3) * s;
    for (let row = -12; row <= 12; row++) for (let col = -12; col <= 12; col++) {
      const cx = col * w + (row % 2 ? w / 2 : 0), cz = row * s * 1.5;
      if (Math.hypot(cx, cz) > rMax - s) continue;
      const ring: V3[] = [];
      for (let k = 0; k < 6; k++) { const a = Math.PI / 6 + k * Math.PI / 3; ring.push({ x: cx + s * Math.cos(a), y: FLOOR_Y, z: cz + s * Math.sin(a) }); }
      this.hex.push(ring);
    }
  }

  // ── projection ────────────────────────────────────────────────────────────
  private fit() { return Math.min((this.w - this.inset()) / 960, this.h / 760); }
  /** Room the left rail takes on wide screens; the scene centres in what is left. */
  private inset() { return this.w > 900 ? this.leftInset : 0; }
  /** Set by the page: room the left rail takes (less when it is collapsed). */
  leftInset = 302;
  /** Set by the page: room the open drawer takes on the right (wide screens only). */
  rightInset = 0;
  private right() { return this.w > 900 ? this.rightInset : 0; }
  private cxNow = 0;
  private cx() { return this.cxNow || this.cxTarget(); }
  private cxTarget() { return this.inset() + (this.w - this.inset() - this.right()) / 2; }
  private project(p: V3): P2 { return this.projectWith(p, this.cam); }
  private projectWith(p: V3, c: Cam): P2 {
    const cy = Math.cos(c.yaw), sy = Math.sin(c.yaw), cp = Math.cos(c.pitch), sp = Math.sin(c.pitch);
    const x1 = p.x * cy - p.z * sy, z1 = p.x * sy + p.z * cy;
    const y2 = p.y * cp - z1 * sp, d = p.y * sp + z1 * cp;
    const s = (F / (F + d)) * this.fit() * c.zoom * 1.05;
    return { x: this.cx() + c.panX + x1 * s, y: this.h / 2 - 34 * this.fit() + c.panY + y2 * s, s, d };
  }
  private bez(a: V3, c: V3, b: V3, t: number): V3 {
    const u = 1 - t;
    return { x: u * u * a.x + 2 * u * t * c.x + t * t * b.x, y: u * u * a.y + 2 * u * t * c.y + t * t * b.y, z: u * u * a.z + 2 * u * t * c.z + t * t * b.z };
  }

  private resize() {
    const r = this.canvas.getBoundingClientRect();
    this.dpr = Math.min(window.devicePixelRatio || 1, 2);
    this.w = Math.max(1, r.width); this.h = Math.max(1, r.height);
    this.canvas.width = Math.round(this.w * this.dpr); this.canvas.height = Math.round(this.h * this.dpr);
  }

  // ── focus helpers ─────────────────────────────────────────────────────────
  /** The nodes and edges that stay bright: what is hovered, else what is selected. */
  private lit(): { nodes: Set<string>; edges: Set<string> } | null {
    if (!this.hovered && this.trail) return this.trail;
    const f: Focus = this.hovered ? { kind: this.hovered.kind, id: this.hovered.id } : this.focus;
    if (!f || !this.graph) return null;
    const nodes = new Set<string>(), edges = new Set<string>();
    if (f.kind === 'node') {
      nodes.add(f.id);
      for (const e of this.edges) if (!this.hidden.has(e.type) && (e.from === f.id || e.to === f.id)) { edges.add(e.id); nodes.add(e.from); nodes.add(e.to); }
    } else if (f.kind === 'edge') {
      const e = this.edges.find(x => x.id === f.id); if (e) { edges.add(e.id); nodes.add(e.from); nodes.add(e.to); }
    } else {
      const p = this.graph.processes.find(x => x.id === f.id); if (!p) return null;
      p.nodes.forEach(n => nodes.add(n)); p.handoffIds.forEach(h => edges.add(h));
    }
    return { nodes, edges };
  }

  // ── frame ─────────────────────────────────────────────────────────────────
  private frame(now: number) {
    const dt = Math.min(0.05, (now - this.last) / 1000); this.last = now;
    const moving = !this.reduceMotion;
    if (moving) this.time += dt;
    const rotating = moving && this.autoRotate && !this.hovered && !this.focus && !this.following && !this.drag?.moved;
    if (rotating !== this.wasRotating) { this.wasRotating = rotating; this.cb.rotating(rotating); }
    if (rotating) { this.cam.yaw += 0.16 * dt; this.target.yaw += 0.16 * dt; }
    if (moving) this.sweep += dt * 0.9;
    const k = this.reduceMotion ? 1 : Math.min(1, dt * 6);
    for (const key of ['yaw', 'pitch', 'zoom', 'panX', 'panY'] as const) this.cam[key] += (this.target[key] - this.cam[key]) * k;
    this.cxNow = this.cxNow ? this.cxNow + (this.cxTarget() - this.cxNow) * k : this.cxTarget();
    const t0 = performance.now();
    this.draw(dt, moving);
    if (!document.hidden) this.watchCost(performance.now() - t0, dt);
    // particles on screen, readable from the page (tests, support)
    if ((this.frames = (this.frames + 1) % 30) === 0) this.canvas.dataset['particles'] = String(this.particleCount());
  }
  private frames = 0;

  private draw(dt: number, moving: boolean) {
    const ctx = this.ctx, W = this.w, H = this.h;
    ctx.setTransform(this.dpr, 0, 0, this.dpr, 0, 0);
    const bg = ctx.createRadialGradient(W / 2, H / 2, 0, W / 2, H / 2, Math.hypot(W, H) / 1.6);
    bg.addColorStop(0, this.pal.stage[0]); bg.addColorStop(1, this.pal.stage[1]);
    ctx.fillStyle = bg; ctx.fillRect(0, 0, W, H);
    if (!this.graph) return;

    if (!this.lite) this.drawFloor(moving);
    this.drawDeptPlanes();
    const lit = this.lit();
    for (const e of this.edges) e.pts = Array.from({ length: 25 }, (_, i) => this.project(this.bez(this.pos.get(e.from)!, e.ctrl, this.pos.get(e.to)!, i / 24)));

    // drop-lines and shadows first, under everything
    for (const n of this.graph.nodes) this.drawDrop(n, lit);
    if (this.solids && !this.lite) this.drawSolids();
    for (const e of this.edges) if (!this.hidden.has(e.type) && !(e.type === 'welly' && !this.wellyLayer)) this.drawEdge(e, lit);
    if (moving) this.drawParticles(dt, lit);

    // nodes far to near, Welly in its place
    this.nodeHit = [];
    const order = this.graph.nodes.map(n => ({ n, p: this.project(this.pos.get(n.id)!) })).sort((a, b) => b.p.d - a.p.d);
    for (const { n, p } of order) {
      const alpha = lit && !lit.nodes.has(n.id) ? 0.18 : 1;
      if (n.kind === 'welly') this.drawWelly(p, alpha);
      else if (n.kind === 'module') this.drawModule(n, p, alpha);
      else this.drawSource(n, p, alpha);
    }
    this.drawLabels(lit);
    this.drawToken();
  }

  /**
   * Node names, placed after every node so they can avoid each other: what is lit or selected first, then modules,
   * then the nearest. A name that would overlap one already placed is left out (the list on the left has them all).
   */
  private labels: { id: string; text: string; x: number; y: number; font: string; color: string; alpha: number; prio: number }[] = [];
  private drawLabels(lit: ReturnType<CortexLiveScene['lit']>) {
    const ctx = this.ctx, placed: { x0: number; y0: number; x1: number; y1: number }[] = [];
    const sel = this.focus?.kind === 'node' ? this.focus.id : null, hov = this.hovered?.kind === 'node' ? this.hovered.id : null;
    const list = this.labels.map(l => ({ ...l, prio: l.prio - (l.id === hov || l.id === sel ? 1e6 : lit?.nodes.has(l.id) ? 1e5 : 0) }))
      .sort((a, b) => a.prio - b.prio);
    ctx.textAlign = 'center'; ctx.textBaseline = 'top';
    let hiddenCount = 0;
    for (const l of list) {
      ctx.font = l.font;
      const w = ctx.measureText(l.text).width, h = parseFloat(/(\d+(?:\.\d+)?)px/.exec(l.font)?.[1] ?? '12') * 1.2;
      const r = { x0: l.x - w / 2 - 4, y0: l.y - 1, x1: l.x + w / 2 + 4, y1: l.y + h + 1 };
      if (placed.some(o => r.x0 < o.x1 && r.x1 > o.x0 && r.y0 < o.y1 && r.y1 > o.y0)) { hiddenCount++; continue; }
      placed.push(r);
      // a plate behind the name, so lines and arrows never run through the text
      ctx.globalAlpha = Math.min(1, l.alpha + 0.1); ctx.fillStyle = this.pal.plate; ctx.strokeStyle = this.pal.plateLine; ctx.lineWidth = 1;
      ctx.beginPath(); ctx.roundRect(r.x0 - 2, r.y0 - 1, r.x1 - r.x0 + 4, r.y1 - r.y0 + 1, 5); ctx.fill(); ctx.stroke();
      ctx.globalAlpha = l.alpha; ctx.fillStyle = l.color; ctx.fillText(l.text, l.x, l.y + 1);
    }
    ctx.globalAlpha = 1;
    this.labels = [];
    if ((this.frames % 30) === 0) this.canvas.dataset['labelsHidden'] = String(hiddenCount);
  }

  /** The gold token of Follow a record: travels its hand-off in 2.2 s (at once with reduced motion), then rests. */
  private drawToken() {
    const tk = this.token; if (!tk) return;
    const ctx = this.ctx, now = performance.now() / 1000;
    const e = tk.edgeId ? this.edges.find(x => x.id === tk.edgeId) : undefined;
    let q: P2;
    if (e) {
      const k = this.reduceMotion ? 1 : Math.min(1, (now - tk.since) / 2.2);
      const ease = 1 - Math.pow(1 - k, 3);
      // the token always travels from the step's start to its end, whichever way the line is drawn
      const forward = e.to === tk.nodeId || (tk.stuck && e.from !== tk.nodeId);
      const t = forward ? ease * tk.end : 1 - ease * tk.end;
      q = this.at(e, t);
    } else {
      const v = this.pos.get(tk.nodeId); if (!v) return;
      q = this.project(v);
    }
    const s = q.s / this.fit(), col = this.pal.token;
    const pulse = this.reduceMotion ? 0.5 : (Math.sin(now * 5) + 1) / 2;
    const g = ctx.createRadialGradient(q.x, q.y, 0, q.x, q.y, 22 * s);
    g.addColorStop(0, col); g.addColorStop(1, 'rgba(255,212,92,0)');
    ctx.globalAlpha = 0.55; ctx.fillStyle = g; ctx.beginPath(); ctx.arc(q.x, q.y, 22 * s, 0, Math.PI * 2); ctx.fill();
    ctx.globalAlpha = 1; ctx.fillStyle = col; ctx.strokeStyle = this.light ? '#5A3E00' : '#FFF6D6'; ctx.lineWidth = 2;
    ctx.beginPath(); ctx.arc(q.x, q.y, 7 * s, 0, Math.PI * 2); ctx.fill(); ctx.stroke();
    if (tk.stuck) {
      ctx.strokeStyle = col; ctx.lineWidth = 2; ctx.globalAlpha = 0.4 + 0.6 * (1 - pulse);
      ctx.beginPath(); ctx.arc(q.x, q.y, (11 + 8 * pulse) * s, 0, Math.PI * 2); ctx.stroke(); ctx.globalAlpha = 1;
    }
  }

  private depthAlpha(p: P2) { return Math.max(0.5, Math.min(1, 0.55 + (p.s / (this.fit() * this.cam.zoom * 1.05) - 0.8) * 1.4)); }

  private drawFloor(moving: boolean) {
    const ctx = this.ctx;
    ctx.lineWidth = 1;
    ctx.strokeStyle = `rgba(${this.pal.grid},${this.light ? 0.035 : 0.03})`;
    ctx.beginPath();
    for (const ring of this.hex) { ring.forEach((v, i) => { const p = this.project(v); i ? ctx.lineTo(p.x, p.y) : ctx.moveTo(p.x, p.y); }); ctx.closePath(); }
    ctx.stroke();
    for (const [r, a] of [[120, 0.06], [MOD_R, 0.1], [SRC_R, 0.08], [470, 0.05]] as const) {
      ctx.strokeStyle = `rgba(${this.pal.ring},${a})`;
      ctx.beginPath();
      for (let i = 0; i <= 72; i++) { const t = (i / 72) * Math.PI * 2, p = this.project({ x: r * Math.cos(t), y: FLOOR_Y, z: r * Math.sin(t) }); i ? ctx.lineTo(p.x, p.y) : ctx.moveTo(p.x, p.y); }
      ctx.stroke();
    }
    if (moving) {
      // radar sweep: a fading wedge behind a bright leading edge
      const a0 = this.sweep % (Math.PI * 2), span = 0.7, c = this.project({ x: 0, y: FLOOR_Y, z: 0 });
      for (let k = 0; k < 6; k++) {
        const from = a0 - span * (k + 1) / 6, to = a0 - span * k / 6;
        ctx.fillStyle = `rgba(${this.pal.sweep},${0.06 * (1 - k / 6)})`;
        ctx.beginPath(); ctx.moveTo(c.x, c.y);
        for (let i = 0; i <= 6; i++) { const t = from + (to - from) * i / 6, p = this.project({ x: 470 * Math.cos(t), y: FLOOR_Y, z: 470 * Math.sin(t) }); ctx.lineTo(p.x, p.y); }
        ctx.closePath(); ctx.fill();
      }
      const e = this.project({ x: 470 * Math.cos(a0), y: FLOOR_Y, z: 470 * Math.sin(a0) });
      ctx.strokeStyle = `rgba(${this.pal.sweep},0.3)`; ctx.beginPath(); ctx.moveTo(c.x, c.y); ctx.lineTo(e.x, e.y); ctx.stroke();
    }
  }

  private drawDeptPlanes() {
    const ctx = this.ctx;
    for (const [d, [a0, a1]] of this.deptArc) {
      const y = DEPT_Y[d], rgb = this.pal.dept[d], pad = 0.04;
      const arc = (r: number, rev = false) => {
        const out: P2[] = [];
        for (let i = 0; i <= 20; i++) { const t = a0 + pad + (a1 - a0 - pad * 2) * (rev ? 1 - i / 20 : i / 20); out.push(this.project({ x: r * Math.cos(t), y, z: r * Math.sin(t) })); }
        return out;
      };
      const outer = arc(300), inner = arc(165, true);
      ctx.fillStyle = `rgba(${rgb},${this.light ? 0.06 : 0.045})`;
      ctx.beginPath(); [...outer, ...inner].forEach((p, i) => i ? ctx.lineTo(p.x, p.y) : ctx.moveTo(p.x, p.y)); ctx.closePath(); ctx.fill();
      ctx.strokeStyle = `rgba(${rgb},0.45)`; ctx.lineWidth = 1.5;
      ctx.beginPath(); outer.forEach((p, i) => i ? ctx.lineTo(p.x, p.y) : ctx.moveTo(p.x, p.y)); ctx.stroke();
      const mid = (a0 + a1) / 2, lp = this.project({ x: 318 * Math.cos(mid), y, z: 318 * Math.sin(mid) });
      ctx.font = `700 ${Math.round(11 * Math.max(0.85, lp.s / this.fit()))}px Sora, Manrope, sans-serif`;
      ctx.textAlign = 'center'; ctx.textBaseline = 'middle';
      ctx.fillStyle = `rgba(${this.pal.deptText[d]},${this.light ? 1 : Math.max(0.8, this.depthAlpha(lp))})`;
      ctx.fillText(DEPT_LABEL[d].toUpperCase(), lp.x, lp.y);
    }
  }

  private drawDrop(n: LiveNode, lit: ReturnType<CortexLiveScene['lit']>) {
    const v = this.pos.get(n.id)!; const ctx = this.ctx;
    const top = this.project(v), foot = this.project({ x: v.x, y: FLOOR_Y, z: v.z });
    const a = (lit && !lit.nodes.has(n.id) ? 0.3 : 1) * this.depthAlpha(top);
    ctx.setLineDash([1.5, 4]); ctx.lineWidth = 1; ctx.strokeStyle = `rgba(${this.pal.drop},${0.16 * a})`;
    ctx.beginPath(); ctx.moveTo(top.x, top.y); ctx.lineTo(foot.x, foot.y); ctx.stroke(); ctx.setLineDash([]);
    const r = (n.kind === 'welly' ? 46 : 22) * foot.s;
    const sh = ctx.createRadialGradient(foot.x, foot.y, 0, foot.x, foot.y, r);
    const sc = this.light ? '20,30,70' : '0,0,0'; sh.addColorStop(0, `rgba(${sc},${this.pal.shadowA * a})`); sh.addColorStop(1, `rgba(${sc},0)`);
    ctx.fillStyle = sh;
    ctx.beginPath(); ctx.ellipse(foot.x, foot.y, r, r * Math.max(0.15, Math.sin(this.cam.pitch)), 0, 0, Math.PI * 2); ctx.fill();
  }

  private drawSolids() {
    const ctx = this.ctx, t = this.time * 0.08;
    const solid = (verts: number[][], edges: number[][], r: number, rot: number, a: number) => {
      const cr = Math.cos(rot), sr = Math.sin(rot);
      const pts = verts.map(([x, y, z]) => { const n = Math.hypot(x, y, z); x /= n; y /= n; z /= n; return this.project({ x: r * (x * cr - z * sr), y: r * y, z: r * (x * sr + z * cr) }); });
      ctx.strokeStyle = `rgba(${this.pal.solid},${a})`; ctx.lineWidth = 1; ctx.beginPath();
      for (const [i, j] of edges) { ctx.moveTo(pts[i].x, pts[i].y); ctx.lineTo(pts[j].x, pts[j].y); }
      ctx.stroke();
    };
    solid(ICO.v, ICO.e, 112, t, 0.06);
    solid(OCT.v, OCT.e, 175, -t * 0.7, 0.04);
    solid(CUBE.v, CUBE.e, 205, t * 0.5, 0.03);
  }

  private edgeColor(type: LineType) {
    if (this.health && type !== 'auto' && type !== 'gap') return this.pal.grey;
    return this.pal.lines[type];
  }

  private strokePts(pts: P2[], until = 1) {
    const ctx = this.ctx, n = Math.round((pts.length - 1) * until);
    ctx.beginPath(); for (let i = 0; i <= n; i++) i ? ctx.lineTo(pts[i].x, pts[i].y) : ctx.moveTo(pts[i].x, pts[i].y); ctx.stroke();
  }

  private at(e: Edge, t: number): P2 { return this.project(this.bez(this.pos.get(e.from)!, e.ctrl, this.pos.get(e.to)!, t)); }

  private drawEdge(e: Edge, lit: ReturnType<CortexLiveScene['lit']>) {
    const ctx = this.ctx, color = this.edgeColor(e.type);
    const dim = lit && !lit.edges.has(e.id);
    // unrelated lines all but vanish while something is hovered or selected; at rest the many lines into Welly
    // and the dotted "reads" stay quiet so the hand-offs between modules read first
    const rest = !lit ? (e.type === 'welly' ? 0.55 : e.type === 'read' ? 0.6 : 1) : 1;
    const a = (dim ? 0.05 : rest) * this.depthAlpha(e.pts[12]);
    const bright = lit && lit.edges.has(e.id);
    ctx.globalAlpha = a; ctx.strokeStyle = color; ctx.lineCap = 'round';
    const s = e.pts[12].s / this.fit();
    if (e.type === 'auto') {
      ctx.globalAlpha = a * (this.light ? 0.14 : 0.22); ctx.lineWidth = 6 * s; this.strokePts(e.pts);
      ctx.globalAlpha = a; ctx.lineWidth = (bright ? 2.6 : 1.8) * s; this.strokePts(e.pts);
      this.arrow(e, color);
    } else if (e.type === 'human') {
      ctx.setLineDash([7 * s, 5 * s]); ctx.lineWidth = (bright ? 2.4 : 1.6) * s; this.strokePts(e.pts); ctx.setLineDash([]);
      this.person(this.at(e, 0.5), color, s);
    } else if (e.type === 'read') {
      ctx.setLineDash([0.5, 5 * s]); ctx.lineWidth = (bright ? 3 : 2.2) * s; this.strokePts(e.pts); ctx.setLineDash([]);
      this.arrow(e, color);
    } else if (e.type === 'gap') {
      ctx.setLineDash([8 * s, 6 * s]); ctx.lineWidth = (bright ? 2.4 : 1.8) * s; this.strokePts(e.pts, 0.55); ctx.setLineDash([]);
      const p = this.at(e, 0.55), pulse = this.reduceMotion ? 0.5 : (Math.sin(this.time * 4) + 1) / 2;
      ctx.globalAlpha = a * (0.25 + 0.3 * pulse); ctx.fillStyle = color;
      ctx.beginPath(); ctx.arc(p.x, p.y, (11 + 5 * pulse) * s, 0, Math.PI * 2); ctx.fill();
      ctx.globalAlpha = a; ctx.strokeStyle = color; ctx.lineWidth = 1.5;
      ctx.beginPath(); ctx.arc(p.x, p.y, 8.5 * s, 0, Math.PI * 2); ctx.fillStyle = this.pal.badge; ctx.fill();
      ctx.fillStyle = this.pal.gapInk; ctx.font = `800 ${Math.round(11 * s)}px Manrope, sans-serif`; ctx.textAlign = 'center'; ctx.textBaseline = 'middle';
      ctx.fillText('!', p.x, p.y + 0.5);
    } else {
      ctx.globalAlpha = a * (dim ? 1 : 0.4); ctx.lineWidth = 1 * s; this.strokePts(e.pts);
    }
    ctx.globalAlpha = 1; ctx.lineCap = 'butt';
  }

  private arrow(e: Edge, color: string) {
    const p = this.at(e, 0.84), q = this.at(e, 0.8), ang = Math.atan2(p.y - q.y, p.x - q.x), s = p.s / this.fit(), L = 9 * s;
    const ctx = this.ctx; ctx.fillStyle = color;
    ctx.beginPath(); ctx.moveTo(p.x + Math.cos(ang) * L * 0.6, p.y + Math.sin(ang) * L * 0.6);
    ctx.lineTo(p.x + Math.cos(ang + 2.5) * L, p.y + Math.sin(ang + 2.5) * L);
    ctx.lineTo(p.x + Math.cos(ang - 2.5) * L, p.y + Math.sin(ang - 2.5) * L); ctx.closePath(); ctx.fill();
  }

  private person(p: P2, color: string, s: number) {
    const ctx = this.ctx, r = 9 * s;
    ctx.fillStyle = this.pal.personBg; ctx.strokeStyle = color; ctx.lineWidth = 1.4;
    ctx.beginPath(); ctx.arc(p.x, p.y, r, 0, Math.PI * 2); ctx.fill(); ctx.stroke();
    ctx.fillStyle = color;
    ctx.beginPath(); ctx.arc(p.x, p.y - r * 0.3, r * 0.27, 0, Math.PI * 2); ctx.fill();
    ctx.beginPath(); ctx.arc(p.x, p.y + r * 0.55, r * 0.5, Math.PI, 0); ctx.fill();
  }

  /**
   * Particles: the spawn rate on each line follows its real volume, as an average per minute over the chosen window,
   * on one fixed scale for every window (1 record a minute = 12 dots a second, at most 6; any line with volume shows
   * at least one dot every 4 s). Lines with nothing measured carry one slow hollow dot that shows
   * direction only. Never more than 1,400 on screen.
   */
  private drawParticles(dt: number, lit: ReturnType<CortexLiveScene['lit']>) {
    const ctx = this.ctx;
    const speedOf: Record<LineType, number> = { auto: 0.42, human: 0.3, read: 0.13, gap: 0.3, welly: 0.6 };
    const sizeOf: Record<LineType, number> = { auto: 2.6, human: 2.6, read: 1.7, gap: 2.4, welly: 1.8 };
    let total = 0;
    for (const ps of this.particles.values()) total += ps.length;
    for (const e of this.edges) {
      const ps = this.particles.get(e.id) ?? [];
      this.particles.set(e.id, ps);
      if (this.hidden.has(e.type) || (e.type === 'welly' && !this.wellyLayer)) { total -= ps.length; ps.length = 0; continue; }
      const r = this.rateOf(e);
      // spawn
      const acc = (this.spawnAcc.get(e.id) ?? Math.random()) + r.rate * this.speed * dt;
      let n = Math.floor(acc); this.spawnAcc.set(e.id, acc - n);
      while (n-- > 0 && total < this.maxParticles()) { ps.push({ t: 0, pauseUntil: 0, paused: false, size: sizeOf[e.type], hollow: r.hollow }); total++; }
      const color = this.edgeColor(e.type);
      const a0 = lit && !lit.edges.has(e.id) ? 0.12 : 1;
      for (let i = ps.length - 1; i >= 0; i--) {
        const p = ps[i];
        if (p.paused) { if (this.time >= p.pauseUntil) p.paused = false; }
        else {
          const before = p.t;
          p.t += speedOf[e.type] * this.speed * dt;
          // someone acts: the work waits at the person for 0.7–1.8 s
          if (e.type === 'human' && before < 0.5 && p.t >= 0.5) { p.t = 0.5; p.paused = true; p.pauseUntil = this.time + 0.7 + Math.random() * 1.1; }
        }
        if (p.t >= (e.type === 'gap' ? 0.55 : 1)) { ps.splice(i, 1); total--; continue; }
        let a = a0;
        if (e.type === 'gap') a *= Math.max(0, 1 - p.t / 0.55);
        const q = this.at(e, p.t), s = q.s / this.fit();
        ctx.globalAlpha = a * this.depthAlpha(q);
        if (p.hollow) {
          ctx.strokeStyle = color; ctx.lineWidth = 1.2;
          ctx.beginPath(); ctx.arc(q.x, q.y, p.size * 1.1 * s, 0, Math.PI * 2); ctx.stroke();
          continue;
        }
        ctx.fillStyle = color;
        ctx.beginPath(); ctx.arc(q.x, q.y, p.size * s, 0, Math.PI * 2); ctx.fill();
        ctx.globalAlpha = a * 0.25; ctx.beginPath(); ctx.arc(q.x, q.y, p.size * 2.6 * s, 0, Math.PI * 2); ctx.fill();
      }
    }
    ctx.globalAlpha = 1;
  }

  /** Spawn rate (particles a second at speed 1) for one line, from its volume. */
  private rateOf(e: Edge): { rate: number; hollow: boolean } {
    if (e.type === 'gap') return { rate: 0.5, hollow: false };
    const v = e.type === 'welly' ? this.wellyVolume.get(e.from) : this.volume.get(e.id);
    if (v == null) return { rate: this.volume.size ? 0.12 : 0.25, hollow: true };
    if (v <= 0) return { rate: 0, hollow: false };
    return { rate: Math.min(6, Math.max(0.25, 12 * v)), hollow: false };
  }

  /**
   * Real volume per hand-off id as records a minute, averaged over the chosen window (null = not measured), and per
   * module for the Into Welly streams. Clears particles so the new window shows at once.
   */
  setVolume(byHandoff: Map<string, number | null>, byModule: Map<string, number>) {
    this.volume = byHandoff; this.wellyVolume = byModule;
    this.particles.clear(); this.spawnAcc.clear();
  }
  private volume = new Map<string, number | null>();
  private wellyVolume = new Map<string, number>();
  private spawnAcc = new Map<string, number>();
  static readonly MAX_PARTICLES = 1400;
  /** Particles on screen now (for the page's counter and tests). */
  particleCount() { let n = 0; for (const ps of this.particles.values()) n += ps.length; return n; }

  private drawWelly(p: P2, alpha: number) {
    const ctx = this.ctx, s = p.s / this.fit(), R = 34 * s, t = this.time;
    ctx.globalAlpha = alpha;
    const glow = ctx.createRadialGradient(p.x, p.y, 0, p.x, p.y, R * 3.2);
    const gl = this.pal.glow; glow.addColorStop(0, `rgba(${gl},0.45)`); glow.addColorStop(0.4, `rgba(${gl},0.12)`); glow.addColorStop(1, `rgba(${gl},0)`);
    ctx.fillStyle = glow; ctx.beginPath(); ctx.arc(p.x, p.y, R * 3.2, 0, Math.PI * 2); ctx.fill();
    const core = ctx.createRadialGradient(p.x - R * 0.3, p.y - R * 0.35, R * 0.1, p.x, p.y, R);
    core.addColorStop(0, '#F3EAFF'); core.addColorStop(0.45, '#B48CFF'); core.addColorStop(1, '#3B2373');
    ctx.fillStyle = core; ctx.beginPath(); ctx.arc(p.x, p.y, R, 0, Math.PI * 2); ctx.fill();
    // rotating wireframe globe, in world space around Welly
    const W = this.pos.get('welly')!, gr = 40;
    ctx.strokeStyle = `rgba(${this.pal.globe},0.35)`; ctx.lineWidth = 0.8;
    for (let m = 0; m < 6; m++) {
      const lon = t * 0.6 + (m / 6) * Math.PI; ctx.beginPath();
      for (let i = 0; i <= 24; i++) { const la = -Math.PI / 2 + (i / 24) * Math.PI, q = this.project({ x: W.x + gr * Math.cos(la) * Math.cos(lon), y: W.y + gr * Math.sin(la), z: W.z + gr * Math.cos(la) * Math.sin(lon) }); i ? ctx.lineTo(q.x, q.y) : ctx.moveTo(q.x, q.y); }
      ctx.stroke();
    }
    for (const la of [-0.6, 0, 0.6]) {
      ctx.beginPath();
      for (let i = 0; i <= 32; i++) { const lon = (i / 32) * Math.PI * 2, q = this.project({ x: W.x + gr * Math.cos(la) * Math.cos(lon), y: W.y + gr * Math.sin(la), z: W.z + gr * Math.cos(la) * Math.sin(lon) }); i ? ctx.lineTo(q.x, q.y) : ctx.moveTo(q.x, q.y); }
      ctx.stroke();
    }
    // orbiting rings, tilted
    for (const [r, tilt, sp] of [[62, 0.5, 0.5], [78, -0.35, -0.35]] as const) {
      ctx.strokeStyle = `rgba(${this.pal.orbit},0.45)`; ctx.lineWidth = 1; ctx.beginPath();
      const ct = Math.cos(tilt), st = Math.sin(tilt);
      for (let i = 0; i <= 48; i++) { const a = (i / 48) * Math.PI * 2, x = r * Math.cos(a), z = r * Math.sin(a), q = this.project({ x: W.x + x, y: W.y + z * st, z: W.z + z * ct }); i ? ctx.lineTo(q.x, q.y) : ctx.moveTo(q.x, q.y); }
      ctx.stroke();
      const a = t * sp * 2, x = r * Math.cos(a), z = r * Math.sin(a), q = this.project({ x: W.x + x, y: W.y + z * st, z: W.z + z * ct });
      ctx.fillStyle = this.pal.orbitDot; ctx.beginPath(); ctx.arc(q.x, q.y, 2.4 * s, 0, Math.PI * 2); ctx.fill();
    }
    this.ring(p, R + 8 * s, 'welly');
    this.labels.push({ id: 'welly', text: 'Welly', x: p.x, y: p.y + R + 14 * s, font: `700 ${Math.round(15 * Math.max(0.8, s))}px Sora, Manrope, sans-serif`,
      color: this.pal.text, alpha, prio: -1e7 });
    ctx.globalAlpha = 1;
    this.nodeHit.push({ id: 'welly', x: p.x, y: p.y, r: R + 6, d: p.d });
  }

  /** Selection and search rings around a node. */
  private ring(p: P2, r: number, id: string) {
    const ctx = this.ctx;
    if (this.focus?.kind === 'node' && this.focus.id === id) {
      ctx.strokeStyle = this.pal.select; ctx.lineWidth = 2.5; ctx.beginPath(); ctx.arc(p.x, p.y, r + 6, 0, Math.PI * 2); ctx.stroke();
    }
    if (this.matches.has(id)) {
      ctx.strokeStyle = this.pal.select; ctx.lineWidth = 1.6; ctx.setLineDash([5, 4]); ctx.lineDashOffset = -this.time * 12;
      ctx.beginPath(); ctx.arc(p.x, p.y, r + 12, 0, Math.PI * 2); ctx.stroke(); ctx.setLineDash([]); ctx.lineDashOffset = 0;
    }
  }

  private drawModule(n: LiveNode, p: P2, alpha: number) {
    const ctx = this.ctx, s = p.s / this.fit(), R = 24 * s, rgb = this.pal.dept[n.department ?? 'people'];
    const da = this.depthAlpha(p); ctx.globalAlpha = alpha * da;
    const mine = this.graph!.handoffs.filter(h => (h.from === n.id || h.to === n.id) && !this.hidden.has(h.type));
    // hexagon
    ctx.beginPath(); for (let k = 0; k < 6; k++) { const a = Math.PI / 6 + k * Math.PI / 3; const x = p.x + R * Math.cos(a), y = p.y + R * Math.sin(a); k ? ctx.lineTo(x, y) : ctx.moveTo(x, y); } ctx.closePath();
    const fill = ctx.createRadialGradient(p.x, p.y - R * 0.4, 0, p.x, p.y, R);
    fill.addColorStop(0, `rgba(${rgb},${this.pal.hexTint})`); fill.addColorStop(1, `rgba(${this.pal.nodeFill},0.95)`);
    ctx.fillStyle = fill; ctx.fill(); ctx.strokeStyle = `rgba(${rgb},0.9)`; ctx.lineWidth = 1.6; ctx.stroke();
    // ring split by type
    const types: LiveType[] = ['auto', 'human', 'read', 'gap'];
    const counts = types.map(t => mine.filter(h => h.type === t).length), total = counts.reduce((a, b) => a + b, 0);
    const rr = R + 7 * s;
    ctx.lineWidth = 3.2 * s;
    if (total) {
      let a = -Math.PI / 2; const gap = total > 1 ? 0.12 : 0;
      types.forEach((t, i) => {
        if (!counts[i]) return; const span = (counts[i] / total) * Math.PI * 2;
        ctx.strokeStyle = this.edgeColor(t); ctx.beginPath(); ctx.arc(p.x, p.y, rr, a + gap / 2, a + span - gap / 2); ctx.stroke(); a += span;
      });
    } else { ctx.strokeStyle = `rgba(${this.pal.drop},0.25)`; ctx.beginPath(); ctx.arc(p.x, p.y, rr, 0, Math.PI * 2); ctx.stroke(); }
    // number: hand-offs, or % automatic in Health
    const auto = counts[0];
    const label = this.health ? (total ? `${Math.round(100 * auto / total)}%` : '–') : String(total);
    ctx.globalAlpha = alpha * Math.max(0.8, da); ctx.fillStyle = this.pal.text; ctx.textAlign = 'center'; ctx.textBaseline = 'middle';
    ctx.font = `700 ${Math.round((this.health ? 12 : 15) * s)}px Sora, Manrope, sans-serif`; ctx.fillText(label, p.x, p.y + 0.5);
    // amber badge: gaps
    const gaps = counts[3];
    if (gaps && !this.hidden.has('gap')) {
      const bx = p.x + rr * 0.78, by = p.y - rr * 0.78, br = 8 * s;
      ctx.fillStyle = this.pal.badge; ctx.beginPath(); ctx.arc(bx, by, br, 0, Math.PI * 2); ctx.fill();
      ctx.fillStyle = this.pal.gapInk; ctx.font = `800 ${Math.round(10 * s)}px Manrope, sans-serif`; ctx.fillText(String(gaps), bx, by + 0.5);
    }
    this.ring(p, rr, n.id);
    this.labels.push({ id: n.id, text: n.name, x: p.x, y: p.y + rr + 6 * s, font: `600 ${Math.round(12.5 * Math.max(0.8, s))}px Manrope, sans-serif`,
      color: this.pal.text, alpha: alpha * Math.max(0.8, da), prio: p.d });
    ctx.globalAlpha = 1;
    this.nodeHit.push({ id: n.id, x: p.x, y: p.y, r: rr + 4, d: p.d });
  }

  private drawSource(n: LiveNode, p: P2, alpha: number) {
    const ctx = this.ctx, s = p.s / this.fit(), R = 13 * s;
    ctx.globalAlpha = alpha * this.depthAlpha(p);
    ctx.beginPath(); ctx.moveTo(p.x, p.y - R); ctx.lineTo(p.x + R, p.y); ctx.lineTo(p.x, p.y + R); ctx.lineTo(p.x - R, p.y); ctx.closePath();
    ctx.fillStyle = this.pal.sourceFill; ctx.fill(); ctx.strokeStyle = this.pal.sourceLine; ctx.lineWidth = 1.4; ctx.stroke();
    ctx.fillStyle = this.pal.sourceLine; ctx.beginPath(); ctx.arc(p.x, p.y, 2.5 * s, 0, Math.PI * 2); ctx.fill();
    this.ring(p, R, n.id);
    this.labels.push({ id: n.id, text: n.name, x: p.x, y: p.y + R + 5 * s, font: `600 ${Math.round(11.5 * Math.max(0.8, s))}px Manrope, sans-serif`,
      color: this.pal.sourceText, alpha: alpha * Math.max(0.8, this.depthAlpha(p)), prio: 1e4 + p.d });
    ctx.globalAlpha = 1;
    this.nodeHit.push({ id: n.id, x: p.x, y: p.y, r: R + 6, d: p.d });
  }

  // ── hit testing and input ─────────────────────────────────────────────────
  private hit(x: number, y: number): { kind: 'node' | 'edge'; id: string } | null {
    const pad = this.touchMode ? 10 : 0;
    const nodes = this.nodeHit.filter(n => Math.hypot(n.x - x, n.y - y) <= n.r + pad).sort((a, b) => a.d - b.d);
    if (nodes.length) return { kind: 'node', id: nodes[0].id };
    let best: { id: string; dist: number } | null = null;
    for (const e of this.edges) {
      if (this.hidden.has(e.type) || e.type === 'welly' || !e.pts.length) continue;
      const until = e.type === 'gap' ? 14 : e.pts.length;
      for (let i = 1; i < until; i++) { const d = segDist(x, y, e.pts[i - 1], e.pts[i]); if (d < (this.touchMode ? 14 : 6) && (!best || d < best.dist)) best = { id: e.id, dist: d }; }
    }
    return best ? { kind: 'edge', id: best.id } : null;
  }

  private local(ev: PointerEvent | MouseEvent | WheelEvent) { const r = this.canvas.getBoundingClientRect(); return { x: ev.clientX - r.left, y: ev.clientY - r.top }; }

  /** Fingers on the screen, for pinch and two-finger pan. */
  private touches = new Map<number, { x: number; y: number }>();
  private pinch: { dist: number; mx: number; my: number } | null = null;
  private touchMode = false;
  private pinchState() {
    const [a, b] = [...this.touches.values()];
    return { dist: Math.hypot(a.x - b.x, a.y - b.y), mx: (a.x + b.x) / 2, my: (a.y + b.y) / 2 };
  }
  /** Zoom by factor k about a screen point, keeping that point still. */
  private zoomAbout(x: number, y: number, k0: number) {
    const z0 = this.target.zoom, z1 = clamp(z0 * k0, 0.3, 3), k = z1 / z0;
    const ox = x - this.cx(), oy = y - this.h / 2 + 34 * this.fit();
    this.target.panX = ox - (ox - this.target.panX) * k; this.target.panY = oy - (oy - this.target.panY) * k;
    this.target.zoom = z1;
  }

  private onDown = (ev: PointerEvent) => {
    const p = this.local(ev);
    this.touchMode = ev.pointerType === 'touch';
    if (ev.pointerType === 'touch') {
      this.touches.set(ev.pointerId, p);
      if (this.touches.size === 2) {   // second finger: a pinch, not a tap or a turn
        this.pinch = this.pinchState(); this.drag = null;
        this.canvas.setPointerCapture(ev.pointerId);
        return;
      }
    }
    this.drag = { x: p.x, y: p.y, moved: false, pan: ev.shiftKey || ev.button === 2, id: ev.pointerId };
    this.canvas.setPointerCapture(ev.pointerId);
  };
  private onMove = (ev: PointerEvent) => {
    const p = this.local(ev);
    if (ev.pointerType === 'touch' && this.touches.has(ev.pointerId)) {
      this.touches.set(ev.pointerId, p);
      if (this.pinch && this.touches.size === 2) {
        const now = this.pinchState();
        this.zoomAbout(now.mx, now.my, now.dist / (this.pinch.dist || 1));
        this.target.panX += now.mx - this.pinch.mx; this.target.panY += now.my - this.pinch.my;
        this.cam = { ...this.target };
        this.pinch = now;
        return;
      }
    }
    if (this.drag) {
      const dx = p.x - this.drag.x, dy = p.y - this.drag.y;
      if (!this.drag.moved && Math.hypot(dx, dy) < 4) return;
      this.drag.moved = true; this.drag.x = p.x; this.drag.y = p.y;
      this.canvas.style.cursor = 'grabbing';
      if (this.drag.pan) { this.cam.panX += dx; this.cam.panY += dy; this.target.panX = this.cam.panX; this.target.panY = this.cam.panY; }
      else {
        this.cam.yaw += dx * 0.006; this.target.yaw = this.cam.yaw;
        this.cam.pitch = clamp(this.cam.pitch + dy * 0.004, 0.08, 1.3); this.target.pitch = this.cam.pitch;
      }
      return;
    }
    const h = this.hit(p.x, p.y);
    const next: Hover | null = h ? { ...h, x: p.x, y: p.y } : null;
    this.canvas.style.cursor = h ? 'pointer' : 'grab';
    if (next?.id !== this.hovered?.id || next?.kind !== this.hovered?.kind || (next && (Math.abs(next.x - this.hovered!.x) > 2 || Math.abs(next.y - this.hovered!.y) > 2))) {
      this.hovered = next; this.cb.hover(next);
    }
  };
  private onUp = (ev: PointerEvent) => {
    if (ev.pointerType === 'touch') {
      this.touches.delete(ev.pointerId);
      if (this.pinch) {   // lifting a finger ends the pinch; no tap, no turn until all fingers are up
        if (this.touches.size < 2) this.pinch = null;
        this.drag = null;
        try { this.canvas.releasePointerCapture(ev.pointerId); } catch { /* already released */ }
        return;
      }
    }
    const d = this.drag; this.drag = null;
    try { this.canvas.releasePointerCapture(ev.pointerId); } catch { /* already released */ }
    this.canvas.style.cursor = 'grab';
    if (d && !d.moved && ev.type === 'pointerup' && ev.button === 0) { const p = this.local(ev); this.cb.click(this.hit(p.x, p.y)); }
    if (ev.pointerType === 'touch' && this.hovered) { this.hovered = null; this.cb.hover(null); }
  };
  private onLeave = () => { if (!this.drag && this.hovered) { this.hovered = null; this.cb.hover(null); } };
  private onWheel = (ev: WheelEvent) => {
    ev.preventDefault();
    const p = this.local(ev);
    // zoom towards the cursor: keep the point under it still
    this.zoomAbout(p.x, p.y, Math.exp(-ev.deltaY * 0.0015));
    if (this.reduceMotion) this.cam = { ...this.target };
  };
  private onDbl = (ev: MouseEvent) => {
    const p = this.local(ev); const h = this.hit(p.x, p.y);
    if (h?.kind === 'node') this.cb.dbl(h.id);
  };
}

function rank(id: string) { const i = MOD_ORDER.indexOf(id); return i < 0 ? 99 : i; }
function clamp(v: number, a: number, b: number) { return Math.max(a, Math.min(b, v)); }
function segDist(x: number, y: number, a: P2, b: P2) {
  const dx = b.x - a.x, dy = b.y - a.y, l = dx * dx + dy * dy;
  const t = l ? clamp(((x - a.x) * dx + (y - a.y) * dy) / l, 0, 1) : 0;
  return Math.hypot(x - (a.x + t * dx), y - (a.y + t * dy));
}

// wireframe solids (unit-ish vertices; normalised when drawn)
const PHI = (1 + Math.sqrt(5)) / 2;
const ICO = {
  v: [[-1, PHI, 0], [1, PHI, 0], [-1, -PHI, 0], [1, -PHI, 0], [0, -1, PHI], [0, 1, PHI], [0, -1, -PHI], [0, 1, -PHI], [PHI, 0, -1], [PHI, 0, 1], [-PHI, 0, -1], [-PHI, 0, 1]],
  e: [] as number[][],
};
for (let i = 0; i < 12; i++) for (let j = i + 1; j < 12; j++) {
  const a = ICO.v[i], b = ICO.v[j];
  if (Math.abs(Math.hypot(a[0] - b[0], a[1] - b[1], a[2] - b[2]) - 2) < 0.01) ICO.e.push([i, j]);
}
const OCT = { v: [[1, 0, 0], [-1, 0, 0], [0, 1, 0], [0, -1, 0], [0, 0, 1], [0, 0, -1]], e: [[0, 2], [0, 3], [0, 4], [0, 5], [1, 2], [1, 3], [1, 4], [1, 5], [2, 4], [4, 3], [3, 5], [5, 2]] };
const CUBE = {
  v: [[-1, -1, -1], [1, -1, -1], [1, 1, -1], [-1, 1, -1], [-1, -1, 1], [1, -1, 1], [1, 1, 1], [-1, 1, 1]],
  e: [[0, 1], [1, 2], [2, 3], [3, 0], [4, 5], [5, 6], [6, 7], [7, 4], [0, 4], [1, 5], [2, 6], [3, 7]],
};
