import { Component, Input, OnInit, computed, inject, signal } from '@angular/core';
import { DatePipe, DecimalPipe } from '@angular/common';
import { HttpClient } from '@angular/common/http';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { MatButtonModule } from '@angular/material/button';
import { MatIconModule } from '@angular/material/icon';
import { MatTooltipModule } from '@angular/material/tooltip';
import { environment } from '../../../environments/environment';
import { ToastService } from '../../ui/toast.service';
import { SkeletonRowsComponent } from '../../ui/skeleton-rows/skeleton-rows.component';
import { NavbarComponent } from '../shared/navbar/navbar.component';

interface Proposal {
  id: number; automationKey: string; itemKey: string; title: string; summary: string | null; detail: string | null;
  actionType: string; actionJson: string | null; evidenceJson: string | null; confidence: number; status: string; module: string;
  department: string | null; assignedUserId: number | null; modelName: string | null; route: string | null;
  createdAt: string; updatedAt: string; decidedAt: string | null; decidedByName: string | null; resultMessage: string | null;
}
interface WorkerCount { key: string; title: string; department: string | null; pending: number; done: number; }
interface Evidence { label: string; value: string | null; url: string | null; }

const APPROVE_LABEL: Record<string, string> = {
  'pod.link': 'Link POD', 'invoice.set_address': 'Fill address', 'invoice.mark_delivered': 'Set Delivered',
  'shadow.make_task': 'Make routine', 'client.set_address': 'Save address', 'brief': 'Done', 'none': 'Done'
};

/** Welly inbox: work AI workers prepared for you to approve (the change then runs as you), and what Welly did itself. */
@Component({
  selector: 'app-welly-inbox',
  standalone: true,
  imports: [NavbarComponent, DatePipe, DecimalPipe, RouterLink, MatButtonModule, MatIconModule, MatTooltipModule, SkeletonRowsComponent],
  template: `
    @if (!embedded) { <app-navbar></app-navbar> }
    <div class="page" [class.embedded]="embedded">
      <header class="top">
        @if (!embedded) {
        <div>
          <h1><mat-icon>inbox</mat-icon> Welly inbox</h1>
          <p>Work Welly's AI workers did or prepared for you. Approve and Welly makes the change as you; reject and it is not asked again.</p>
        </div>
        }
        <div class="tabs" role="tablist">
          @for (t of tabs; track t.id) {
            <button type="button" role="tab" [class.on]="status() === t.id" [attr.aria-selected]="status() === t.id" (click)="setStatus(t.id)">{{ t.label }}</button>
          }
        </div>
      </header>

      @if (workers().length) {
        <div class="chips">
          <button type="button" [class.on]="!automation()" (click)="setAutomation(null)">All</button>
          @for (w of workers(); track w.key) {
            <button type="button" [class.on]="automation() === w.key" (click)="setAutomation(w.key)">
              {{ w.title }} @if (status() === 'pending' && w.pending) { <b>{{ w.pending }}</b> } @else if (status() === 'done' && w.done) { <b>{{ w.done }}</b> }
            </button>
          }
        </div>
      }

      @if (loading()) { <app-skeleton-rows [rows]="6"></app-skeleton-rows> }
      @else if (!items().length) {
        <div class="empty">
          <mat-icon>task_alt</mat-icon>
          <b>{{ status() === 'pending' ? 'Nothing waiting for you' : 'Nothing here yet' }}</b>
          <span>AI workers are switched on by an admin under <a routerLink="/settings">Admin settings › AI models &amp; tasks › AI workers</a>.</span>
        </div>
      } @else {
        <ul class="list">
          @for (p of items(); track p.id) {
            <li class="item" [class.sel]="p.id === selected()" [attr.data-id]="p.id">
              <div class="head" (click)="toggle(p.id)">
                <span class="conf" [class.hi]="p.confidence >= .8" [class.lo]="p.confidence < .5" [matTooltip]="'How sure Welly is: ' + (p.confidence * 100 | number:'1.0-0') + '%'">{{ p.confidence * 100 | number:'1.0-0' }}%</span>
                <div class="t">
                  <b>{{ p.title }}</b>
                  @if (p.summary) { <span class="s">{{ p.summary }}</span> }
                  <small>{{ workerTitle(p.automationKey) }} · {{ p.createdAt | date:'d MMM HH:mm' }}@if (p.modelName) { · {{ p.modelName }} }@if (p.decidedByName) { · {{ statusWord(p.status) }} by {{ p.decidedByName }} }</small>
                </div>
                @if (p.status === 'pending') {
                  <div class="acts" (click)="$event.stopPropagation()">
                    <button mat-flat-button color="primary" type="button" (click)="approve(p)" [disabled]="busy() === p.id">{{ approveLabel(p) }}</button>
                    <button mat-button type="button" (click)="reject(p)" [disabled]="busy() === p.id">{{ p.actionType === 'brief' ? 'Dismiss' : 'Reject' }}</button>
                  </div>
                } @else { <span class="st" [class.bad]="p.status === 'failed'">{{ statusWord(p.status) }}</span> }
              </div>
              @if (p.id === selected()) {
                <div class="body">
                  @if (evidence(p).length) {
                    <dl>
                      @for (e of evidence(p); track e.label) {
                        <div><dt>{{ e.label }}</dt><dd>@if (e.url) { <a [routerLink]="e.url">{{ e.value }}</a> } @else { {{ e.value }} }</dd></div>
                      }
                    </dl>
                  }
                  @if (p.detail) { <pre>{{ p.detail }}</pre> }
                  @if (p.resultMessage) { <p class="res" [class.bad]="p.status === 'failed'"><mat-icon>info</mat-icon> {{ p.resultMessage }}</p> }
                  @if (p.route) { <a mat-button [routerLink]="routePath(p.route)" [queryParams]="routeQuery(p.route)"><mat-icon>open_in_new</mat-icon> Open where this lives</a> }
                </div>
              }
            </li>
          }
        </ul>
      }
    </div>
  `,
  styles: [`
    .page { padding: var(--space-5); max-width: 1100px; margin: 0 auto; }
    .page.embedded { padding: 0; max-width: none; }
    .top { display: flex; flex-wrap: wrap; align-items: flex-end; gap: var(--space-3); justify-content: space-between; margin-bottom: var(--space-3); }
    h1 { display: flex; align-items: center; gap: 8px; margin: 0; font-size: var(--text-xl); }
    .top p { margin: 4px 0 0; color: var(--color-text-2); font-size: var(--text-sm); }
    .tabs { display: flex; gap: 4px; background: var(--color-surface-2); padding: 3px; border-radius: var(--radius-md); }
    .tabs button, .chips button { border: 0; background: none; padding: 6px 12px; border-radius: var(--radius-sm); font: inherit; font-size: var(--text-sm); cursor: pointer; color: var(--color-text-2); }
    .tabs button.on { background: var(--color-surface); color: var(--color-text); font-weight: 700; box-shadow: 0 1px 2px rgba(0,0,0,.08); }
    .chips { display: flex; flex-wrap: wrap; gap: 6px; margin-bottom: var(--space-3); }
    .chips button { border: 1px solid var(--color-line); border-radius: 999px; padding: 4px 10px; font-size: var(--text-xs); }
    .chips button.on { border-color: var(--color-primary); color: var(--color-primary); font-weight: 700; }
    .chips b { margin-left: 4px; }
    .list { list-style: none; margin: 0; padding: 0; display: grid; gap: 8px; }
    .item { border: 1px solid var(--color-line); border-radius: var(--radius-md); background: var(--color-surface); }
    .item.sel { border-color: var(--color-primary); }
    .head { display: flex; align-items: center; gap: var(--space-3); padding: 10px var(--space-3); cursor: pointer; }
    .conf { flex: none; width: 44px; text-align: center; font-size: var(--text-xs); font-weight: 700; padding: 3px 0; border-radius: 999px; background: var(--color-surface-2); color: var(--color-text-2); }
    .conf.hi { background: color-mix(in srgb, var(--color-ok) 15%, transparent); color: var(--color-ok); }
    .conf.lo { background: color-mix(in srgb, var(--color-warn, #c80) 15%, transparent); color: var(--color-warn, #a60); }
    .t { flex: 1; min-width: 0; display: grid; gap: 2px; }
    .t b { font-size: var(--text-sm); }
    .t .s { font-size: var(--text-sm); color: var(--color-text-2); }
    .t small { font-size: var(--text-xs); color: var(--color-text-3); }
    .acts { display: flex; gap: 4px; flex: none; }
    .st { font-size: var(--text-xs); color: var(--color-text-3); text-transform: capitalize; }
    .bad { color: var(--color-danger); }
    .body { padding: 0 var(--space-3) var(--space-3) calc(44px + 2 * var(--space-3)); display: grid; gap: 8px; }
    dl { display: flex; flex-wrap: wrap; gap: 6px 18px; margin: 0; font-size: var(--text-xs); }
    dl div { display: flex; gap: 4px; } dt { color: var(--color-text-3); } dd { margin: 0; font-weight: 600; }
    pre { white-space: pre-wrap; font: inherit; font-size: var(--text-sm); margin: 0; padding: var(--space-3); background: var(--color-surface-2); border-radius: var(--radius-sm); max-height: 420px; overflow: auto; }
    .res { display: flex; gap: 6px; align-items: center; margin: 0; font-size: var(--text-sm); }
    .res mat-icon { font-size: 16px; width: 16px; height: 16px; }
    .empty { display: grid; justify-items: center; gap: 6px; padding: 48px; color: var(--color-text-2); text-align: center; }
    .empty mat-icon { font-size: 40px; width: 40px; height: 40px; color: var(--color-ok); }
    .empty a { color: var(--color-primary); }
  `]
})
export class WellyInboxComponent implements OnInit {
  /** Shown inside another page (Flows › Findings): no navbar or page title, and the URL keeps its other params. */
  @Input() embedded = false;
  private readonly http = inject(HttpClient);
  private readonly toast = inject(ToastService);
  private readonly route = inject(ActivatedRoute);
  private readonly router = inject(Router);
  private readonly url = `${environment.apiUrl}/welly/prepared`;

  readonly tabs = [{ id: 'pending', label: 'Waiting for you' }, { id: 'done', label: 'Done by Welly' }, { id: 'decided', label: 'Approved or declined' }];
  readonly status = signal('pending');
  readonly automation = signal<string | null>(null);
  readonly selected = signal<number | null>(null);
  readonly loading = signal(true);
  readonly busy = signal<number | null>(null);
  readonly items = signal<Proposal[]>([]);
  readonly workers = signal<WorkerCount[]>([]);
  private readonly titles = computed(() => new Map(this.workers().map(w => [w.key, w.title])));

  ngOnInit(): void {
    const q = this.route.snapshot.queryParamMap;
    if (q.get('automation')) this.automation.set(q.get('automation'));
    if (q.get('item')) { this.selected.set(+q.get('item')!); this.status.set('all'); }
    this.load();
  }

  load(): void {
    this.loading.set(true);
    const params: Record<string, string> = { status: this.status() };
    if (this.automation()) params['automation'] = this.automation()!;
    this.http.get<{ items: Proposal[]; workers: WorkerCount[] }>(this.url, { params }).subscribe({
      next: r => { this.items.set(r.items); this.workers.set(r.workers); this.loading.set(false); },
      error: e => { this.loading.set(false); this.toast.error(e?.error?.message || 'Could not load the Welly inbox'); }
    });
  }

  setStatus(s: string): void { this.status.set(s); this.selected.set(null); this.load(); }
  setAutomation(k: string | null): void {
    this.automation.set(k);
    this.router.navigate([], { queryParams: { automation: k }, queryParamsHandling: this.embedded ? 'merge' : undefined, replaceUrl: true });
    this.load();
  }
  toggle(id: number): void { this.selected.set(this.selected() === id ? null : id); }
  workerTitle(k: string): string { return this.titles().get(k) ?? k; }
  approveLabel(p: Proposal): string { return APPROVE_LABEL[p.actionType] ?? 'Approve'; }
  statusWord(s: string): string { return ({ done: 'done by Welly', approved: 'approved', rejected: 'rejected', failed: 'failed', noted: 'noted' } as Record<string, string>)[s] ?? s; }
  evidence(p: Proposal): Evidence[] { try { return p.evidenceJson ? JSON.parse(p.evidenceJson) : []; } catch { return []; } }
  routePath(r: string): string { return r.split('?')[0]; }
  routeQuery(r: string): Record<string, string> | null { const q = r.split('?')[1]; return q ? Object.fromEntries(new URLSearchParams(q)) : null; }

  approve(p: Proposal): void { this.decide(p, 'approve'); }
  reject(p: Proposal): void { this.decide(p, 'reject'); }

  private decide(p: Proposal, what: 'approve' | 'reject'): void {
    this.busy.set(p.id);
    this.http.post<Proposal>(`${this.url}/${p.id}/${what}`, {}).subscribe({
      next: r => {
        this.busy.set(null);
        if (r.status === 'failed') this.toast.error(r.resultMessage || 'Welly could not make the change.');
        else this.toast.done(what === 'approve' ? (r.resultMessage || 'Done.') : 'Rejected. Welly will not ask again.');
        this.items.update(l => this.status() === 'all' ? l.map(x => x.id === r.id ? r : x) : l.filter(x => x.id !== p.id));
        this.workers.update(l => l.map(w => w.key === p.automationKey ? { ...w, pending: Math.max(0, w.pending - 1) } : w));
      },
      error: e => { this.busy.set(null); this.toast.error(e?.error?.message || 'Could not save that'); this.load(); }
    });
  }
}
