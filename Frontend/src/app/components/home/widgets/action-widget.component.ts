import { Component, EventEmitter, Input, OnChanges, OnDestroy, OnInit, Output, SimpleChanges, inject, signal } from '@angular/core';
import { NgTemplateOutlet } from '@angular/common';
import { HttpClient } from '@angular/common/http';
import { RouterLink } from '@angular/router';
import { MatIconModule } from '@angular/material/icon';
import { MatTooltipModule } from '@angular/material/tooltip';
import { Subscription, interval } from 'rxjs';

import { environment } from '../../../../environments/environment';
import { EmptyStateComponent } from '../../../ui/empty-state/empty-state.component';
import { SkeletonRowsComponent } from '../../../ui/skeleton-rows/skeleton-rows.component';
import { WidgetSize } from '../../../services/home-layout.service';

/**
 * Action widgets: one question, one number, up to five rows, one button.
 *
 * Every action widget follows the same rules (the "Waiting for you" pattern):
 *  1. its title is the question it answers;
 *  2. it shows the count, the most urgent items and a button that does something;
 *  3. it shows the person's own items first, with a switch to everyone's when they may see them;
 *  4. its data comes from an endpoint guarded by the same module permission as the page it summarises;
 *  5. it shows age: the oldest item and how long it has waited;
 *  6. it links to the full list, opening the module where the work is done.
 *
 * The data for each lives at api/home/widgets/act/{endpoint}; the wording, button and link live here.
 */

export interface ActionRow {
  title: string; detail?: string | null; since?: string | null; daysLeft?: number | null;
  amount?: number | null; tone: 'ok' | 'info' | 'warn' | 'danger'; route?: string | null;
}
export interface ActionCard {
  count: number; value?: number | null; summary?: string | null;
  oldestSince?: string | null; oldestLabel?: string | null;
  rows: ActionRow[]; scope: string; scopes: string[]; countAll?: number | null;
  /** AI insight widgets: switched off by an admin. */
  disabled?: boolean;
  /** AI insight widgets: the model's words (null text while it is still thinking or when no model answered). */
  ai?: { text: string | null; model: string | null; at: string | null; pending: boolean; error: string | null } | null;
}

interface Target { label: string; icon?: string; route: string }
export interface ActionDef {
  endpoint: string;
  /** "load" / "loads" next to the number. */
  unit: [string, string];
  /** The one button that does something. */
  action: Target;
  /** "See all" — the full list in the module. */
  link: Target;
  /** Show money in the rows and under the number. */
  money?: boolean;
  /** Rows count down to a date (closing, expiry) instead of up from one. */
  due?: boolean;
}

export const ACTION_WIDGETS: Record<string, ActionDef> = {
  'act-pod-missing': {
    endpoint: 'pod-missing', unit: ['load', 'loads'], money: true,
    action: { label: 'Upload POD', icon: 'upload_file', route: '/logistics/pods' },
    link: { label: 'All PODs', route: '/logistics/pods' },
  },
  'act-fleet': {
    endpoint: 'fleet-attention', unit: ['vehicle issue', 'vehicle issues'],
    action: { label: 'Schedule maintenance', icon: 'build', route: '/logistics/maintenance' },
    link: { label: 'Fleet', route: '/logistics/fleet' },
  },
  'act-invoices-unplanned': {
    endpoint: 'invoices-unplanned', unit: ['invoice', 'invoices'], money: true,
    action: { label: 'Plan delivery', icon: 'local_shipping', route: '/logistics/trip-sheets' },
    link: { label: 'Trip sheets', route: '/logistics/trip-sheets' },
  },
  'act-transfers': {
    endpoint: 'transfers-open', unit: ['transfer', 'transfers'],
    action: { label: 'Receive', icon: 'move_to_inbox', route: '/logistics/movement' },
    link: { label: 'Movements', route: '/logistics/movement' },
  },
  'act-debtors-risk': {
    endpoint: 'debtors-at-risk', unit: ['customer', 'customers'], money: true,
    action: { label: 'Chase or request POD', icon: 'call', route: '/finance?tab=aging&view=nopod' },
    link: { label: 'Aging', route: '/finance?tab=aging' },
  },
  'act-remittances': {
    endpoint: 'remittances-new', unit: ['remittance', 'remittances'], money: true,
    action: { label: 'Allocate', icon: 'playlist_add_check', route: '/finance?tab=remittances' },
    link: { label: 'Remittances', route: '/finance?tab=remittances' },
  },
  'act-tenders-closing': {
    endpoint: 'tenders-closing', unit: ['tender', 'tenders'], money: true, due: true,
    action: { label: 'Open tenders', icon: 'gavel', route: '/tenders' },
    link: { label: 'Calendar', route: '/tenders/calendar' },
  },
  'act-compliance': {
    endpoint: 'compliance-expiring', unit: ['document', 'documents'], due: true,
    action: { label: 'Update document', icon: 'upload', route: '/tenders/compliance' },
    link: { label: 'Compliance vault', route: '/tenders/compliance' },
  },
  'act-contracts': {
    endpoint: 'contracts-ending', unit: ['contract', 'contracts'], due: true,
    action: { label: 'Open people', icon: 'badge', route: '/people' },
    link: { label: 'People', route: '/people' },
  },
  'act-cases': {
    endpoint: 'cases-open', unit: ['case', 'cases'], due: true,
    action: { label: 'Open case', icon: 'gavel', route: '/people' },
    link: { label: 'People', route: '/people' },
  },
  'act-tickets': {
    endpoint: 'tickets-open', unit: ['ticket', 'tickets'],
    action: { label: 'Open ticket', icon: 'support_agent', route: '/support-ticket' },
    link: { label: 'All tickets', route: '/support-ticket' },
  },
  'act-welly-prepared': {
    endpoint: 'welly-prepared', unit: ['item waiting for your OK', 'items waiting for your OK'],
    action: { label: 'Open Welly inbox', icon: 'inbox', route: '/welly/prepared' },
    link: { label: 'Welly inbox', route: '/welly/prepared' },
  },
  // AI insight widgets (api/home/widgets/act/ai-*): same card, plus a line from the model picked in AI models & tasks.
  'ai-handoff-brief': {
    endpoint: 'ai-handoff-brief', unit: ['hand-off to look at', 'hand-offs to look at'],
    action: { label: 'Open Cortex Live', icon: 'hub', route: '/cortex/map' },
    link: { label: 'Cortex', route: '/cortex' },
  },
  'ai-overdue-plan': {
    endpoint: 'ai-overdue-plan', unit: ['overdue invoice', 'overdue invoices'], money: true,
    action: { label: 'Plan delivery', icon: 'local_shipping', route: '/logistics/trip-sheets' },
    link: { label: 'Trip sheets', route: '/logistics/trip-sheets' },
  },
  'ai-shadow-repeats': {
    endpoint: 'ai-shadow-repeats', unit: ['repeated task', 'repeated tasks'],
    action: { label: 'Open Shadow', icon: 'repeat', route: '/cortex/shadow' },
    link: { label: 'Flows', route: '/flows' },
  },
  'act-welly-help': {
    endpoint: 'welly-handbacks', unit: ['run', 'runs'],
    action: { label: 'Open Welly', icon: 'smart_toy', route: '/ai' },
    link: { label: 'Welly', route: '/ai' },
  },
};

export function isActionWidget(type: string): boolean { return type in ACTION_WIDGETS; }

const SCOPE_LABEL: Record<string, string> = { mine: 'Mine', team: 'My team', all: 'Everyone' };

function short(v: number): string {
  const a = Math.abs(v);
  if (a >= 1_000_000) return `R${(v / 1_000_000).toFixed(1)}m`;
  if (a >= 1_000) return `R${Math.round(v / 1_000)}k`;
  return `R${Math.round(v)}`;
}

/** "45m", "5h", "3d", "7w", "4mo" — how long something has waited. */
export function age(since: string | null | undefined, now = Date.now()): string {
  if (!since) return '';
  const mins = Math.max(0, (now - new Date(since).getTime()) / 60_000);
  if (mins < 60) return `${Math.round(mins)}m`;
  const h = mins / 60;
  if (h < 24) return `${Math.round(h)}h`;
  const d = h / 24;
  if (d < 14) return `${Math.floor(d)}d`;
  if (d < 70) return `${Math.floor(d / 7)}w`;
  if (d < 730) return `${Math.floor(d / 30)}mo`;
  return `${Math.floor(d / 365)}y`;
}

function due(days: number | null | undefined): string {
  if (days === null || days === undefined) return '';
  if (days < 0) return `${-days}d late`;
  if (days === 0) return 'today';
  if (days === 1) return 'tomorrow';
  return `in ${days}d`;
}

@Component({
  selector: 'app-action-widget',
  standalone: true,
  imports: [NgTemplateOutlet, RouterLink, MatIconModule, MatTooltipModule, SkeletonRowsComponent, EmptyStateComponent],
  template: `
    @if (loading()) {
      <app-skeleton-rows [rows]="3" [avatar]="false"></app-skeleton-rows>
    } @else if (failed() || !card()) {
      <app-empty-state compact icon="cloud_off" title="Couldn't load this" message="Try again in a moment."></app-empty-state>
    } @else if (card()!.disabled) {
      <app-empty-state compact icon="toggle_off" title="Switched off" message="An admin has switched this AI widget off (Admin settings › AI models & tasks › AI insights)."></app-empty-state>
    } @else {
      @let c = card()!;
      <div class="aw-top">
        <div class="aw-num" [class.zero]="!c.count">
          <b>{{ c.count }}</b>
          <span>{{ c.count === 1 ? def.unit[0] : def.unit[1] }}@if (def.money && c.value) { <em>· {{ money(c.value) }}</em> }</span>
        </div>
        @if (c.scopes.length > 1) {
          <div class="aw-scope" role="group" aria-label="Whose items">
            @for (s of c.scopes; track s) {
              <button type="button" [class.on]="c.scope === s" (click)="setScope(s)" [attr.aria-pressed]="c.scope === s">{{ scopeLabel(s) }}</button>
            }
          </div>
        }
      </div>
      @if (c.summary) { <p class="aw-sum">{{ c.summary }}</p> }
      @if (c.ai && c.count) {
        <p class="aw-ai" [class.wait]="!c.ai.text" aria-live="polite">
          <mat-icon>auto_awesome</mat-icon>
          @if (c.ai.text) { <span>{{ c.ai.text }}@if (c.ai.model) { <small> · {{ c.ai.model }}</small> }</span> }
          @else if (c.ai.pending) { <span>Welly is reading the numbers…</span> }
          @else if (c.ai.error) { <span>{{ c.ai.error }}</span> }
        </p>
      }
      @if (c.count && (c.oldestSince || (def.due && c.rows[0]?.daysLeft !== null && c.rows[0]?.daysLeft !== undefined))) {
        <p class="aw-oldest" [class.hot]="hot(c)">
          <mat-icon>{{ def.due ? 'hourglass_bottom' : 'schedule' }}</mat-icon>
          @if (def.due) { Next: <b>{{ c.oldestLabel }}</b>&nbsp;{{ dueText(c.rows[0]?.daysLeft) }} }
          @else { Oldest: <b>{{ c.oldestLabel }}</b>&nbsp;waiting {{ ageText(c.oldestSince) }} }
        </p>
      }

      @if (c.rows.length) {
        <div class="aw-rows">
          @for (r of c.rows.slice(0, take); track $index) {
            @if (r.route) {
              <a class="aw-row" [routerLink]="path(r.route)" [queryParams]="query(r.route)">
                <ng-container *ngTemplateOutlet="rowTpl; context: { $implicit: r }"></ng-container>
              </a>
            } @else {
              <div class="aw-row">
                <ng-container *ngTemplateOutlet="rowTpl; context: { $implicit: r }"></ng-container>
              </div>
            }
          }
        </div>
      } @else if (c.scope === 'mine' && c.countAll) {
        <p class="aw-none">Nothing of yours. <button type="button" (click)="setScope('all')">Show everyone's {{ c.countAll }}</button></p>
      } @else {
        <p class="aw-none ok"><mat-icon>check_circle</mat-icon>All clear.</p>
      }

      <div class="aw-foot">
        @if (c.count) {
          <a class="aw-btn" [routerLink]="path(def.action.route)" [queryParams]="query(def.action.route)">
            @if (def.action.icon) { <mat-icon>{{ def.action.icon }}</mat-icon> }{{ def.action.label }}
          </a>
        }
        <a class="aw-all" [routerLink]="path(def.link.route)" [queryParams]="query(def.link.route)">
          {{ c.count > take ? 'See all ' + c.count : def.link.label }}<mat-icon>chevron_right</mat-icon>
        </a>
      </div>
    }

    <ng-template #rowTpl let-r>
      <span class="aw-dot" [class]="'aw-dot tone-' + r.tone"></span>
      <span class="aw-t">{{ r.title }}@if (r.detail) { <small>{{ r.detail }}</small> }</span>
      <span class="aw-meta">
        @if (def.money && r.amount) { <b>{{ money(r.amount) }}</b> }
        @if (r.daysLeft !== null && r.daysLeft !== undefined) { <i [class]="'tone-' + r.tone">{{ dueText(r.daysLeft) }}</i> }
        @else if (r.since) { <i [class]="'tone-' + r.tone" [matTooltip]="'Waiting since ' + dateText(r.since)">{{ ageText(r.since) }}</i> }
      </span>
    </ng-template>
  `,
  styles: [`
    :host { flex: 1; display: flex; flex-direction: column; }
    .aw-top { display: flex; align-items: center; gap: var(--space-3); padding: var(--space-3) var(--space-4) 0; }
    .aw-num { flex: 1; display: flex; align-items: baseline; gap: 8px; min-width: 0; }
    .aw-num b { font-size: 30px; line-height: 1.1; font-weight: 800; color: var(--color-text); font-variant-numeric: tabular-nums; }
    .aw-num.zero b { color: var(--color-ok); }
    .aw-num span { font-size: var(--text-sm); font-weight: 650; color: var(--color-text-2); white-space: nowrap; overflow: hidden; text-overflow: ellipsis; }
    .aw-num em { font-style: normal; color: var(--color-text-3); }
    .aw-scope { display: inline-flex; border: 1px solid var(--color-line); border-radius: 14px; overflow: hidden; flex: none; }
    .aw-scope button { border: 0; background: transparent; padding: 3px 10px; font: inherit; font-size: var(--text-xs); font-weight: 650; color: var(--color-text-2); cursor: pointer; }
    .aw-scope button.on { background: var(--color-primary-soft); color: var(--color-primary); }
    .aw-sum { margin: 2px 0 0; padding: 0 var(--space-4); font-size: var(--text-xs); color: var(--color-text-3); }
    .aw-ai { display: flex; gap: 6px; align-items: flex-start; margin: 6px var(--space-4) 0; padding: 6px 8px; border-radius: var(--radius-sm, 6px); background: var(--color-primary-soft); color: var(--color-text); font-size: var(--text-xs); line-height: 1.45; }
    .aw-ai mat-icon { font-size: 15px; width: 15px; height: 15px; flex: none; color: var(--color-primary); margin-top: 1px; }
    .aw-ai small { color: var(--color-text-3); }
    .aw-ai.wait { background: var(--color-surface-2); color: var(--color-text-3); }
    .aw-oldest { display: flex; align-items: center; gap: 4px; margin: 6px var(--space-4) 0; padding: 4px 8px; border-radius: var(--radius-sm, 6px); background: var(--color-surface-2); font-size: var(--text-xs); color: var(--color-text-2); white-space: nowrap; overflow: hidden; }
    .aw-oldest b { overflow: hidden; text-overflow: ellipsis; }
    .aw-oldest.hot { background: var(--color-danger-soft); color: var(--color-danger); }
    .aw-oldest mat-icon { font-size: 15px; width: 15px; height: 15px; flex: none; }
    .aw-rows { margin-top: var(--space-2); }
    .aw-row { display: grid; grid-template-columns: 8px 1fr auto; gap: var(--space-3); align-items: center; padding: 7px var(--space-4); border-top: 1px solid var(--color-line); color: inherit; text-decoration: none; }
    a.aw-row:hover { background: var(--color-surface-2); }
    .aw-dot { width: 8px; height: 8px; border-radius: 50%; background: var(--color-primary); }
    .aw-dot.tone-warn { background: var(--color-warn); } .aw-dot.tone-danger { background: var(--color-danger); } .aw-dot.tone-ok { background: var(--color-ok); }
    .aw-t { min-width: 0; display: grid; font-size: var(--text-sm); font-weight: 650; color: var(--color-text); }
    .aw-t, .aw-t small { white-space: nowrap; overflow: hidden; text-overflow: ellipsis; }
    .aw-t small { font-size: var(--text-xs); font-weight: 500; color: var(--color-text-3); }
    .aw-meta { display: grid; justify-items: end; gap: 1px; font-size: var(--text-xs); font-variant-numeric: tabular-nums; }
    .aw-meta b { font-weight: 700; color: var(--color-text); }
    .aw-meta i { font-style: normal; font-weight: 700; color: var(--color-text-3); }
    .aw-meta i.tone-warn { color: var(--color-warn); } .aw-meta i.tone-danger { color: var(--color-danger); }
    .aw-none { display: flex; align-items: center; gap: 6px; margin: var(--space-2) 0 0; padding: 8px var(--space-4); font-size: var(--text-sm); color: var(--color-text-3); }
    .aw-none.ok mat-icon { color: var(--color-ok); font-size: 18px; width: 18px; height: 18px; }
    .aw-none button { border: 0; background: none; padding: 0; font: inherit; font-weight: 700; color: var(--color-primary); cursor: pointer; }
    .aw-foot { display: flex; align-items: center; gap: var(--space-3); margin-top: auto; padding: var(--space-3) var(--space-4); border-top: 1px solid var(--color-line); }
    .aw-btn { display: inline-flex; align-items: center; gap: 6px; padding: 6px 12px; border-radius: var(--radius-md); background: var(--color-primary); color: var(--color-on-primary); font-size: var(--text-sm); font-weight: 700; text-decoration: none; }
    .aw-btn:hover { filter: brightness(1.08); }
    .aw-btn mat-icon { font-size: 18px; width: 18px; height: 18px; }
    .aw-all { margin-left: auto; display: inline-flex; align-items: center; font-size: var(--text-xs); font-weight: 700; color: var(--color-primary); text-decoration: none; }
    .aw-all mat-icon { font-size: 16px; width: 16px; height: 16px; }
  `]
})
export class ActionWidgetComponent implements OnInit, OnChanges, OnDestroy {
  private readonly http = inject(HttpClient);
  @Input({ required: true }) type!: string;
  @Input() size: WidgetSize = 'md';
  /** Saved scope choice ("mine" / "all"); the server falls back to the first scope the person may use. */
  @Input() scope: string | null = null;
  @Output() scopeChange = new EventEmitter<string>();

  readonly loading = signal(true);
  readonly failed = signal(false);
  readonly card = signal<ActionCard | null>(null);
  private sub?: Subscription;
  private current: string | null = null;
  private aiPolls = 0;

  get def(): ActionDef { return ACTION_WIDGETS[this.type]; }
  get take(): number { return this.size === 'sm' ? 2 : this.size === 'md' ? 3 : 5; }

  ngOnInit(): void {
    this.current = this.scope;
    this.load();
    this.sub = interval(3 * 60_000).subscribe(() => this.load());
  }
  ngOnChanges(ch: SimpleChanges): void {
    if (ch['scope'] && !ch['scope'].firstChange && this.scope !== this.current) { this.current = this.scope; this.load(); }
  }
  ngOnDestroy(): void { this.sub?.unsubscribe(); }

  load(): void {
    if (!this.def) { this.loading.set(false); this.failed.set(true); return; }
    const params: Record<string, string> = this.current ? { scope: this.current } : {};
    this.http.get<ActionCard>(`${environment.apiUrl}/home/widgets/act/${this.def.endpoint}`, { params }).subscribe({
      next: c => {
        this.card.set(c); this.loading.set(false); this.failed.set(false);
        // AI insight widgets: the model words it in the background; look again shortly instead of waiting 3 minutes.
        if (c.ai?.pending && this.aiPolls++ < 8) setTimeout(() => this.load(), 20_000); else if (!c.ai?.pending) this.aiPolls = 0;
      },
      error: () => { this.loading.set(false); this.failed.set(true); }
    });
  }

  setScope(s: string): void {
    if (s === this.card()?.scope) return;
    this.current = s;
    this.scopeChange.emit(s);
    this.load();
  }

  scopeLabel(s: string): string { return SCOPE_LABEL[s] ?? s; }
  money(v: number): string { return short(v); }
  ageText(s: string | null | undefined): string { return age(s); }
  dueText(d: number | null | undefined): string { return due(d); }
  dateText(s: string): string { return new Date(s).toLocaleString('en-ZA', { day: 'numeric', month: 'short', hour: '2-digit', minute: '2-digit' }); }
  hot(c: ActionCard): boolean {
    if (this.def.due) { const d = c.rows[0]?.daysLeft; return d !== null && d !== undefined && d <= 2; }
    return !!c.oldestSince && (Date.now() - new Date(c.oldestSince).getTime()) / 86_400_000 >= 30;
  }
  path(route: string): string { return route.split('?')[0]; }
  query(route: string): Record<string, string> | null {
    const q = route.split('?')[1];
    return q ? Object.fromEntries(new URLSearchParams(q).entries()) : null;
  }
}
