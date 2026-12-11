import { Component, EventEmitter, OnDestroy, OnInit, Output, computed, inject, signal } from '@angular/core';
import { DatePipe } from '@angular/common';
import { FormsModule } from '@angular/forms';
import { HttpClient } from '@angular/common/http';
import { RouterLink } from '@angular/router';
import { MatButtonModule } from '@angular/material/button';
import { MatIconModule } from '@angular/material/icon';
import { MatSlideToggleModule } from '@angular/material/slide-toggle';
import { MatTooltipModule } from '@angular/material/tooltip';
import { environment } from '../../../../environments/environment';
import { ToastService } from '../../../ui/toast.service';
import { SkeletonRowsComponent } from '../../../ui/skeleton-rows/skeleton-rows.component';

export interface AiAutomationRow {
  key: string; slug: string; title: string; department: string; module: string; imitates: string; evidence: string; whatItDoes: string;
  mode: string; schedule: string; vision: boolean; enabled: boolean; flowId: number | null; running: boolean; usesAi: boolean;
  modelName: string | null; fallbackModelName: string | null;
  lastRunAt: string | null; lastStatus: string | null; lastSummary: string | null; lastModel: string | null; lastDurationMs: number | null;
  pending: number; done: number; approved: number; rejected: number;
}

/**
 * Admin settings › AI models & tasks › AI workers: routines people do by hand every day (seen by Shadow, described in
 * their blueprints) that Welly takes over. All off until switched on; each runs on the model set for its task key.
 */
@Component({
  selector: 'app-ai-automations-admin',
  standalone: true,
  imports: [DatePipe, FormsModule, RouterLink, MatButtonModule, MatIconModule, MatSlideToggleModule, MatTooltipModule, SkeletonRowsComponent],
  template: `
    <p class="ai-intro">
      Each AI worker takes over a routine people were recorded doing by hand. Workers run on their schedule, <b>many at once</b>, each on the
      model set for it on the <button type="button" class="lnk" (click)="openTasks.emit()">Tasks</button> tab (group <b>AI workers</b>), with its fallback when that model is off or busy.
      <b>Does it</b> steps are safe and reversible and run with the rights of the admin who switched the worker on;
      everything else waits in the <a routerLink="/welly/prepared">Welly inbox</a> for a person with that module to approve, and then runs as that person.
      Each worker is also a flow under <b>Flows › AI</b>: switching the flow on or off is the same switch as here. All workers are <b>off</b> until you switch them on.
    </p>
    @if (loading()) { <app-skeleton-rows [rows]="5"></app-skeleton-rows> }
    @if (!loading()) {
      <div class="sum">
        <span><b>{{ onCount() }}</b> of {{ rows().length }} on</span>
        <span><b>{{ pendingTotal() }}</b> waiting for approval</span>
        <span><b>{{ doneTotal() }}</b> done by Welly</span>
        <a mat-stroked-button routerLink="/welly/prepared"><mat-icon>inbox</mat-icon> Open Welly inbox</a>
      </div>
      <div class="ai-grid">
        @for (r of rows(); track r.key) {
          <section class="ai-card" [class.on]="r.enabled" [attr.data-key]="r.key">
            <header>
              <div class="t">
                <b>{{ r.title }}</b>
                <small><span class="dept">{{ r.department }}</span> · {{ r.mode }} · {{ r.schedule }} · <code>{{ r.key }}</code></small>
              </div>
              <mat-slide-toggle [ngModel]="r.enabled" (ngModelChange)="toggle(r, $event)" [disabled]="busy() === r.key"
                [aria-label]="(r.enabled ? 'Switch off ' : 'Switch on ') + r.title">{{ r.enabled ? 'On' : 'Off' }}</mat-slide-toggle>
            </header>
            <p class="d">{{ r.whatItDoes }}</p>
            <p class="why"><mat-icon>person_search</mat-icon><span><b>Takes over from:</b> {{ r.imitates }}. {{ r.evidence }}</span></p>
            <div class="model">
              <mat-icon>{{ r.vision ? 'visibility' : 'memory' }}</mat-icon>
              @if (r.usesAi) {
                <span>Runs on <b>{{ r.modelName || 'the default worker' }}</b>@if (r.fallbackModelName) {<span>, then <b>{{ r.fallbackModelName }}</b></span>}@if (r.vision) {<span> (needs a model that reads images)</span>}</span>
              } @else { <span>Rules only, no AI model needed.</span> }
            </div>
            @if (r.pending || r.done || r.approved || r.rejected) {
              <p class="counts">
                @if (r.pending) { <a routerLink="/welly/prepared" [queryParams]="{ automation: r.key }">{{ r.pending }} waiting</a> }
                @if (r.done) { <span>{{ r.done }} done by Welly</span> }
                @if (r.approved) { <span>{{ r.approved }} approved</span> }
                @if (r.rejected) { <span>{{ r.rejected }} rejected</span> }
              </p>
            }
            @if (r.running) { <p class="last run"><mat-icon>autorenew</mat-icon> Running now…</p> }
            @else if (r.lastRunAt) {
              <p class="last" [class.bad]="r.lastStatus === 'failed'">
                Last: {{ r.lastRunAt | date:'dd MMM HH:mm' }}@if (r.lastModel) { on {{ r.lastModel }} } · {{ r.lastStatus }}@if (r.lastSummary) { — {{ r.lastSummary }} }
              </p>
            }
            <footer>
              @if (r.flowId) { <a mat-button [routerLink]="['/flows']" [queryParams]="{ flow: r.flowId }"><mat-icon>account_tree</mat-icon> Open flow</a> }
              <button mat-stroked-button type="button" (click)="run(r)" [disabled]="!r.enabled || r.running || busy() === r.key"
                [matTooltip]="r.enabled ? 'Run it now instead of waiting for its schedule' : 'Switch it on first'">
                <mat-icon>play_arrow</mat-icon> Run now
              </button>
            </footer>
          </section>
        }
      </div>
    }
  `,
  styles: [`
    :host { display: block; }
    .ai-intro { margin: 0 0 var(--space-3); color: var(--color-text-2); font-size: var(--text-sm); max-width: 960px; }
    .ai-intro a, .counts a { color: var(--color-primary); font-weight: 600; }
    .lnk { border: 0; background: none; padding: 0; font: inherit; font-weight: 700; color: var(--color-primary); cursor: pointer; }
    .sum { display: flex; flex-wrap: wrap; align-items: center; gap: var(--space-4); margin-bottom: var(--space-3); font-size: var(--text-sm); color: var(--color-text-2); }
    .sum a { margin-left: auto; }
    .ai-grid { display: grid; grid-template-columns: repeat(auto-fill, minmax(380px, 1fr)); gap: var(--space-3); }
    .ai-card { display: flex; flex-direction: column; gap: 8px; padding: var(--space-3) var(--space-4); border: 1px solid var(--color-line); border-left: 4px solid var(--color-line); border-radius: var(--radius-md); background: var(--color-surface); }
    .ai-card.on { border-left-color: var(--color-ok); }
    header { display: flex; align-items: flex-start; gap: var(--space-3); }
    header .t { flex: 1; display: grid; gap: 2px; min-width: 0; }
    header b { font-size: var(--text-md); color: var(--color-text); }
    header small { color: var(--color-text-3); font-size: var(--text-xs); }
    .dept { font-weight: 700; color: var(--color-text-2); }
    code { font-size: 11px; background: var(--color-surface-2); padding: 1px 5px; border-radius: 4px; }
    .d { margin: 0; font-size: var(--text-sm); color: var(--color-text-2); }
    .why, .model, .last.run { display: flex; gap: 6px; align-items: flex-start; margin: 0; font-size: var(--text-xs); color: var(--color-text-3); }
    .why mat-icon, .model mat-icon, .last.run mat-icon { font-size: 16px; width: 16px; height: 16px; flex: none; }
    .model { color: var(--color-text-2); }
    .counts { display: flex; gap: var(--space-3); margin: 0; font-size: var(--text-xs); color: var(--color-text-2); }
    .last { margin: 0; font-size: var(--text-xs); color: var(--color-text-3); overflow: hidden; text-overflow: ellipsis; display: -webkit-box; -webkit-line-clamp: 2; -webkit-box-orient: vertical; }
    .bad { color: var(--color-danger); }
    footer { display: flex; align-items: center; gap: var(--space-2); margin-top: auto; padding-top: 4px; }
    footer button { margin-left: auto; }
  `]
})
export class AiAutomationsAdminComponent implements OnInit, OnDestroy {
  private readonly http = inject(HttpClient);
  private readonly toast = inject(ToastService);
  private readonly url = `${environment.apiUrl}/ai-workers/automations`;
  @Output() openTasks = new EventEmitter<void>();

  readonly loading = signal(true);
  readonly busy = signal<string | null>(null);
  readonly rows = signal<AiAutomationRow[]>([]);
  readonly onCount = computed(() => this.rows().filter(r => r.enabled).length);
  readonly pendingTotal = computed(() => this.rows().reduce((a, r) => a + r.pending, 0));
  readonly doneTotal = computed(() => this.rows().reduce((a, r) => a + r.done, 0));
  private timer: ReturnType<typeof setInterval> | null = null;

  ngOnInit(): void {
    this.load();
    // Keep "Running now…" and counts current while the tab is open.
    this.timer = setInterval(() => { if (this.rows().some(r => r.running)) this.load(); }, 10000);
  }
  ngOnDestroy(): void { if (this.timer) clearInterval(this.timer); }

  load(): void {
    this.http.get<AiAutomationRow[]>(this.url).subscribe({
      next: r => { this.rows.set(r); this.loading.set(false); },
      error: e => { this.loading.set(false); this.toast.error(e?.error?.message || 'Could not load AI workers'); }
    });
  }

  toggle(r: AiAutomationRow, on: boolean): void {
    this.busy.set(r.key);
    this.http.put(`${this.url}/${r.slug}/enabled`, { enabled: on }).subscribe({
      next: () => {
        this.busy.set(null);
        this.rows.update(l => l.map(x => x.key === r.key ? { ...x, enabled: on } : x));
        this.toast.done(`${r.title} switched ${on ? 'on' : 'off'}.`);
      },
      error: e => { this.busy.set(null); this.toast.error(e?.error?.message || 'Could not change it'); this.load(); }
    });
  }

  run(r: AiAutomationRow): void {
    this.busy.set(r.key);
    this.http.post(`${this.url}/${r.slug}/run`, {}).subscribe({
      next: () => { this.busy.set(null); this.toast.done(`${r.title} started.`); this.rows.update(l => l.map(x => x.key === r.key ? { ...x, running: true } : x)); },
      error: e => { this.busy.set(null); this.toast.error(e?.error?.message || 'Could not start it'); }
    });
  }
}
