import { Injectable, inject, signal } from '@angular/core';
import { HttpClient } from '@angular/common/http';
import { Observable, forkJoin } from 'rxjs';
import { environment } from '../../../environments/environment';
import { CortexApiGap, FlowCatalog, FlowDefinition, FlowStats, FlowsService } from '../../services/flows.service';
import { CORTEX_NODES, CORTEX_STREAMS, CortexStream } from '../flows/cortex-model';

/** One Overview score, counted on the server with the definition shown in its "?" popover. */
export interface CortexScore { key: string; label: string; value: number; count: number; of: number; unit: string; previous: number | null; definition: string; }
export interface CortexOverview {
  generatedAt: string;
  scores: CortexScore[];
  runs: { live: number; done30: number; failed30: number };
  openGaps: number;
  topGaps: CortexApiGap[];
  moduleOwners: Record<string, string | null>;
}

/** A company process (Sage invoice to delivered, …) with how much of it runs by itself. */
export interface CortexProcessRow { key: string; slug: string; label: string; icon: string; color: string; blurb: string; steps: number; auto: number; pct: number; owner: string | null; modules: string[]; }

/** One plain-words definition per term, used by every "?" in Cortex. */
export const CORTEX_TERMS: Record<string, string> = {
  module: 'A part of the intranet, such as Logistics or Finance.',
  department: 'A team of people, such as the Logistics team.',
  handoff: 'Work passing from one module to another.',
  automatic: 'The system passes the work on by itself.',
  manual: 'A person must notice and do it.',
  read: 'One module only looks at another\'s data; no work passes.',
  gap: 'Nothing connects them yet: this hand-off isn\'t built.',
  process: 'An end-to-end piece of work, such as Sage invoice to delivered.',
  flow: 'A runnable process in Flows, switched on.',
  coverage: 'Share of departments or people with at least one flow that has run.',
  processPct: 'Share of this process\'s steps the system does by itself. The rest wait for someone.',
};

/** "Requisition to paid" → "requisition-to-paid": the process's name in the address. */
export function processSlug(label: string) { return label.toLowerCase().replace(/[^a-z0-9]+/g, '-').replace(/^-|-$/g, ''); }

/** Cortex pages share one copy of the flows data and the Overview. */
@Injectable({ providedIn: 'root' })
export class CortexDataService {
  private http = inject(HttpClient);
  private flowsApi = inject(FlowsService);
  private base = `${environment.apiUrl}/cortex`;

  flows = signal<FlowDefinition[]>([]);
  templates = signal<FlowDefinition[]>([]);
  catalog = signal<FlowCatalog | null>(null);
  stats = signal<FlowStats | null>(null);
  flowsLoaded = signal(false);
  private loadingFlows = false;

  /** Flows, templates, people and run stats (the map needs them). Loaded once per visit; reload() refreshes. */
  ensureFlows(force = false) {
    if ((this.flowsLoaded() && !force) || this.loadingFlows) return;
    this.loadingFlows = true;
    forkJoin({ catalog: this.flowsApi.catalog(), stats: this.flowsApi.stats(), flows: this.flowsApi.definitions(false), templates: this.flowsApi.definitions(true) })
      .subscribe({
        next: r => { this.catalog.set(r.catalog); this.stats.set(r.stats); this.flows.set(r.flows); this.templates.set(r.templates); this.flowsLoaded.set(true); this.loadingFlows = false; },
        error: () => { this.loadingFlows = false; this.flowsLoaded.set(true); }
      });
  }

  overview(): Observable<CortexOverview> { return this.http.get<CortexOverview>(`${this.base}/overview`); }

  /** The company processes, each with its share of automatic steps and the team that owns the most manual work. */
  processes(owners: Record<string, string | null> = {}): CortexProcessRow[] {
    return CORTEX_STREAMS.map((s: CortexStream) => {
      const auto = s.steps.filter(x => x.how === 'code').length;
      const manualBy = new Map<string, number>();
      for (const st of s.steps.filter(x => x.how === 'manual')) manualBy.set(st.node, (manualBy.get(st.node) ?? 0) + 1);
      const busiest = [...manualBy.entries()].sort((a, b) => b[1] - a[1])[0]?.[0];
      const modules = [...new Set(s.steps.map(x => x.node))].map(k => CORTEX_NODES.find(n => n.key === k)?.label ?? k);
      return { key: s.key, slug: processSlug(s.label), label: s.label, icon: s.icon, color: s.color, blurb: s.blurb, steps: s.steps.length, auto, pct: s.steps.length ? Math.round(100 * auto / s.steps.length) : 0,
        owner: busiest ? (owners[busiest] ?? null) : null, modules };
    });
  }
}
