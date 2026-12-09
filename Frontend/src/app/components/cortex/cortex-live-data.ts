import { Injectable, inject } from '@angular/core';
import { HttpClient } from '@angular/common/http';
import { Observable, map } from 'rxjs';
import { environment } from '../../../environments/environment';
import { CORTEX_EDGES, CORTEX_NODES, CORTEX_STREAMS, CortexHow } from '../flows/cortex-model';

/**
 * Cortex Live's data: the real Cortex graph (GET /api/cortex/graph, built from the code's hand-off list, people and
 * flows) turned into the shape the 3D map draws. Descriptions, who acts and the processes come from cortex-model.ts,
 * the same file the flat map and the Overview read. Nothing here is a made-up figure: volume stays null until a
 * real source exists (see the Cortex Live hand-over notes).
 */

export type LiveType = 'auto' | 'human' | 'read' | 'gap';
export type LiveDept = 'ops' | 'money' | 'people';
export type LiveKind = 'module' | 'source' | 'welly';

export interface LiveNode {
  id: string;
  name: string;
  kind: LiveKind;
  department: LiveDept | null;
  description: string;
  icon: string;
  route: string | null;
  /** Day-to-day owner from the graph (who holds the module's permission). */
  owner: string | null;
  /** Sources only: the modules this source feeds. */
  feeds: string[];
  /** Open server gaps (Cortex › Work lists) that sit under this node. */
  serverGaps: { key: string; label: string }[];
}

export interface LiveHandoff {
  id: string;
  from: string;
  to: string;
  type: LiveType;
  label: string;
  /** Who acts, for 'human' hand-offs. */
  actor: string | null;
  /** The next step, for gaps. */
  todo: string | null;
  ref: string | null;
  /** Real volume from GET /api/cortex/volume, or null when the hand-off leaves no record of its own. live = per minute (last 15 min). */
  volume: LiveVolume | null;
  /** True when the hand-off comes from the curated list below rather than the server graph. */
  curated: boolean;
}

export interface LiveVolume { live: number | null; today: number | null; d30: number | null; unit: string; source: string; }
export type LiveWindow = 'live' | 'today' | 'd30';
export const WINDOW_LABEL: Record<LiveWindow, string> = { live: 'Live', today: 'Today', d30: '30 days' };

interface VolumeRow { from: string; to: string; match: string; unit: string; source: string; live: number | null; today: number | null; d30: number | null; }
export interface VolumeResponse { generatedAt: string; liveMinutes: number; todayStartsAt: string; d30StartsAt: string; handoffs: VolumeRow[]; }

/** Follow a record: an invoice to pick, and its trail (GET /api/cortex/trace/…). */
export interface TracePick { number: string; customer: string; importedAt: string; status: string; onLoad: boolean; company: string | null; }
export interface TraceStep { from: string; to: string; match: string; title: string; detail: string; at: string | null; who: string | null; state: 'done' | 'waiting' | 'missing'; }
/** A Welly insight (GET /api/cortex/insights): a count from real records on one hand-off, and a question for Welly. */
export interface LiveInsight { id: string; tone: 'warn' | 'info'; from: string; to: string; match: string; count: number; title: string; detail: string; examples: string[]; question: string; }
export interface TraceInvoice { number: string; customer: string; company: string | null; status: string; amount: number; steps: TraceStep[]; }

export interface LiveStep { node: string; text: string; type: LiveType; actor: string | null; }
export interface LiveProcess { id: string; name: string; blurb: string; steps: LiveStep[]; handoffIds: string[]; nodes: string[]; auto: number; pctAuto: number; }

export interface LiveGraph {
  generatedAt: string;
  nodes: LiveNode[];
  handoffs: LiveHandoff[];
  processes: LiveProcess[];
  /** Modules Welly's agents may read (agent registry: "reads every module"). Drawn as the Into Welly layer. */
  wellyReads: string[];
  /** Open gaps on the server, all of them (badge in the left rail). */
  openServerGaps: number;
}

/** Department per module. Operations moves goods, Money moves money, People and admin runs the company. */
export const LIVE_DEPT: Record<string, LiveDept> = {
  tenders: 'ops', sales: 'ops', logistics: 'ops', stock: 'ops', projects: 'ops',
  finance: 'money', books: 'money', assets: 'money', mgmt: 'money',
  hr: 'people', paperless: 'people', tickets: 'people', flows: 'people',
};
export const DEPT_LABEL: Record<LiveDept, string> = { ops: 'Operations', money: 'Money', people: 'People and admin' };
export const DEPT_RGB: Record<LiveDept, string> = { ops: '110,190,255', money: '120,235,190', people: '190,150,255' };

/** Who acts on a hand-off that needs someone, where the model does not already say. Keyed "from>to". */
const ACTORS: Record<string, string> = {
  'src-sage>sales': 'A sales, logistics or finance user uploads and commits the Sage sales report',
  'src-sage>stock': 'Someone with Stock access uploads and commits the stock-on-hand file',
  'sales>logistics': 'Logistics, or Welly on request',
  'logistics>stock': 'A manager or stock dispatch approver',
  'logistics>finance': 'Finance',
  'books>finance': 'Creditors clerk, then the accountant and the named approvers',
  'logistics>hr': 'HR',
};

/**
 * Hand-offs that are not built yet, each checked against the code on 9 Dec 2026. The server's hand-off list
 * (CortexGraphBuilder.Handoffs) has none marked "gap" since the tender, POD and payroll hand-offs were built,
 * so these live here until they move into that list.
 */
const LIVE_GAPS: Omit<LiveHandoff, 'volume' | 'curated' | 'actor' | 'type'>[] = [
  { id: 'gap:assets>hr', from: 'assets', to: 'hr', label: 'An asset is not linked to the employee who has it',
    todo: 'Link assets to the HR employee (AssignedTo is free text today), so a leaver\'s laptop and phone can be listed and recovered.', ref: 'AssetRegister.cs:44' },
  { id: 'gap:finance>logistics', from: 'finance', to: 'logistics', label: 'A paid requisition does not reach the vehicle, driver or load it was for',
    todo: 'Link requisitions to the vehicle and load (only "paid to" is recorded), so cost per vehicle and per trip can sit next to fuel.', ref: 'Requisition.cs:26' },
  { id: 'gap:src-mail>sales', from: 'src-mail', to: 'sales', label: 'An order email does not become an order',
    todo: 'Let Welly read order emails and draft the order or flag it, so nothing waits on the next Sage export.', ref: 'SalesMailboxMonitorService.cs' },
];

const HOW_TO_TYPE: Record<string, LiveType> = { automatic: 'auto', code: 'auto', manual: 'human', read: 'read', gap: 'gap' };

interface GraphNode { key: string; type: string; label: string; parent?: string | null; ownerLabel?: string | null; route?: string | null; data?: string | null; status?: string | null; }
interface GraphEdge { id: number; from: string; to: string; relation: string; label: string; handoff: string | null; codeRef: string | null; }
interface GraphResponse { generatedAt: string; nodes: GraphNode[]; edges: GraphEdge[]; }

@Injectable({ providedIn: 'root' })
export class CortexLiveDataService {
  private http = inject(HttpClient);

  load(): Observable<LiveGraph> {
    return this.http.get<GraphResponse>(`${environment.apiUrl}/cortex/graph`).pipe(map(g => buildLiveGraph(g)));
  }

  /** Counts per hand-off for now (per minute), today and the last 30 days. Cached ~45 s on the server. */
  insights(): Observable<{ generatedAt: string; insights: LiveInsight[] }> {
    return this.http.get<{ generatedAt: string; insights: LiveInsight[] }>(`${environment.apiUrl}/cortex/insights`);
  }
  traceInvoices(q: string): Observable<TracePick[]> {
    return this.http.get<TracePick[]>(`${environment.apiUrl}/cortex/trace/invoices`, { params: q ? { q } : {} });
  }
  traceInvoice(number: string): Observable<TraceInvoice> {
    return this.http.get<TraceInvoice>(`${environment.apiUrl}/cortex/trace/invoice/${encodeURIComponent(number)}`);
  }

  volume(): Observable<VolumeResponse> {
    return this.http.get<VolumeResponse>(`${environment.apiUrl}/cortex/volume`);
  }
}

export function buildLiveGraph(g: GraphResponse): LiveGraph {
  const byKey = new Map(g.nodes.map(n => [n.key, n]));
  const model = new Map(CORTEX_NODES.map(n => [n.key, n]));
  const nodes: LiveNode[] = [];
  for (const n of g.nodes) {
    if (n.type !== 'module' && n.type !== 'source' && n.type !== 'welly') continue;
    const m = model.get(n.key);
    nodes.push({
      id: n.key, name: n.type === 'welly' ? 'Welly' : m?.label ?? n.label, kind: n.type as LiveKind,
      department: n.type === 'module' ? (LIVE_DEPT[n.key] ?? 'people') : null,
      description: m?.blurb ?? '', icon: m?.icon ?? 'widgets', route: n.route ?? m?.route ?? null,
      owner: n.ownerLabel ?? null, feeds: [], serverGaps: [],
    });
  }
  const ids = new Set(nodes.map(n => n.id));

  // module-level hand-offs only (flow steps have their own hand-offs inside Flows)
  const handoffs: LiveHandoff[] = [];
  for (const e of g.edges) {
    if (!e.relation.startsWith('handoff') || !ids.has(e.from) || !ids.has(e.to)) continue;
    const type = HOW_TO_TYPE[e.handoff ?? ''] ?? 'human';
    const modelEdge = CORTEX_EDGES.find(x => x.from === e.from && x.to === e.to && x.label.slice(0, 18) === e.label.slice(0, 18));
    handoffs.push({
      id: `h${e.id}`, from: e.from, to: e.to, type, label: e.label, ref: e.codeRef,
      actor: type === 'human' ? (modelEdge?.who ? cap(modelEdge.who) : ACTORS[`${e.from}>${e.to}`] ?? ownerActor(nodes, e.to)) : null,
      todo: null, volume: null, curated: false,
    });
  }
  for (const gap of LIVE_GAPS) {
    if (!ids.has(gap.from) || !ids.has(gap.to)) continue;
    if (handoffs.some(h => h.type === 'gap' && h.from === gap.from && h.to === gap.to)) continue;
    handoffs.push({ ...gap, type: 'gap', actor: null, volume: null, curated: true });
  }
  for (const n of nodes) if (n.kind === 'source') n.feeds = [...new Set(handoffs.filter(h => h.from === n.id).map(h => h.to))];

  // server gaps: walk each gap's parent chain up to the module or source it sits under
  let openServerGaps = 0;
  for (const n of g.nodes) {
    if (n.type !== 'gap' || n.status === 'closed') continue;
    openServerGaps++;
    let p = n.parent ?? null, guard = 0;
    while (p && !ids.has(p) && guard++ < 12) p = byKey.get(p)?.parent ?? null;
    const owner = p ? nodes.find(x => x.id === p) : undefined;
    owner?.serverGaps.push({ key: n.key, label: n.label });
  }

  // Into Welly: the agent registry says which node types Welly's agents read
  const agentReadsModules = g.edges.some(e => e.relation === 'can_access' && e.to === 'type:module');
  const wellyReads = agentReadsModules ? nodes.filter(n => n.kind === 'module').map(n => n.id) : [];

  const processes: LiveProcess[] = CORTEX_STREAMS.map(s => {
    const steps: LiveStep[] = s.steps.map(st => ({ node: st.node, text: st.text, type: HOW_TO_TYPE[st.how as CortexHow] ?? 'human', actor: st.who ? cap(st.who) : null }));
    const handoffIds: string[] = [];
    for (let i = 1; i < steps.length; i++) {
      const a = steps[i - 1].node, b = steps[i].node;
      if (a === b) continue;
      const h = handoffs.find(x => x.from === a && x.to === b) ?? handoffs.find(x => x.from === b && x.to === a);
      if (h && !handoffIds.includes(h.id)) handoffIds.push(h.id);
    }
    const auto = steps.filter(x => x.type === 'auto').length;
    return { id: s.key, name: s.label, blurb: s.blurb, steps, handoffIds, nodes: [...new Set(steps.map(x => x.node))].filter(k => ids.has(k)), auto,
      pctAuto: steps.length ? Math.round(100 * auto / steps.length) : 0 };
  });

  return { generatedAt: g.generatedAt, nodes, handoffs, processes, wellyReads, openServerGaps };
}

function cap(s: string) { return s.charAt(0).toUpperCase() + s.slice(1); }
function ownerActor(nodes: LiveNode[], to: string) {
  const n = nodes.find(x => x.id === to);
  return n?.owner ? `Someone in ${n.name} (owner: ${n.owner})` : `Someone in ${n?.name ?? to}`;
}

/** Put each measured count on its hand-off (matched on from, to and a phrase of the label). Returns how many matched. */
export function applyVolume(g: LiveGraph, v: VolumeResponse): number {
  let matched = 0;
  for (const h of g.handoffs) h.volume = null;
  for (const row of v.handoffs) {
    const h = g.handoffs.find(x => x.from === row.from && x.to === row.to && !x.volume && x.label.toLowerCase().includes(row.match.toLowerCase()));
    if (!h) continue;
    h.volume = { live: row.live ?? null, today: row.today ?? null, d30: row.d30 ?? null, unit: row.unit, source: row.source };
    matched++;
  }
  return matched;
}

/** One hand-off's value in a window (null = not measured). */
export function volumeIn(h: LiveHandoff, w: LiveWindow): number | null {
  return h.volume ? h.volume[w] : null;
}

/**
 * Records counted in a window across every measured hand-off, each source table counted once (a POD feeds two
 * hand-offs but is one record). Welly's agents can read all of them, so this is the "Into Welly" total.
 */
export function recordsIn(g: LiveGraph, w: LiveWindow): { total: number; measured: number; perModule: Map<string, number> } {
  const seen = new Set<string>();
  let total = 0, measured = 0;
  const perModule = new Map<string, number>();
  for (const h of g.handoffs) {
    const v = volumeIn(h, w);
    if (v == null) continue;
    measured++;
    for (const m of [h.from, h.to]) perModule.set(m, (perModule.get(m) ?? 0) + v);
    if (seen.has(h.volume!.source)) continue;
    seen.add(h.volume!.source); total += v;
  }
  return { total, measured, perModule };
}

/** Minutes a window covers, to turn its count into an average per minute (live is already per minute). */
export function windowMinutes(v: VolumeResponse, w: LiveWindow): number {
  if (w === 'live') return 1;
  const now = new Date(v.generatedAt).getTime();
  const from = new Date(w === 'today' ? v.todayStartsAt : v.d30StartsAt).getTime();
  return Math.max(1, (now - from) / 60000);
}
