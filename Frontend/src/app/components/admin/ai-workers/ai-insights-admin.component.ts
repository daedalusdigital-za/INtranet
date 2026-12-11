import { Component, EventEmitter, OnInit, Output, inject, signal } from '@angular/core';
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

export interface AiInsightRow {
  key: string; slug: string; kind: 'flow' | 'widget'; title: string; question: string; description: string; gap: string; schedule: string | null;
  enabled: boolean; flowId: number | null; defaultModel: string; defaultFallback: string | null;
  modelId: number | null; modelName: string | null; modelEnabled: boolean | null; fallbackModelName: string | null;
  lastRunAt: string | null; lastStatus: string | null; lastSummary: string | null; lastModel: string | null;
}

/**
 * Admin settings › AI models & tasks › AI insights: the AI flows and AI Home widgets built from Shadow and Cortex.
 * All ship switched off. Each has its own task key, so its model is chosen on the Tasks tab like any other AI work.
 */
@Component({
  selector: 'app-ai-insights-admin',
  standalone: true,
  imports: [DatePipe, FormsModule, RouterLink, MatButtonModule, MatIconModule, MatSlideToggleModule, MatTooltipModule, SkeletonRowsComponent],
  template: `
    <p class="ai-intro">
      AI flows and Home widgets built from what Shadow and Cortex show about the company: repeated manual steps and slow hand-offs.
      They are all <b>off</b> until you switch them on here. Which model runs each one is set on the
      <button type="button" class="lnk" (click)="openTasks.emit()">Tasks</button> tab, under <b>AI insights</b>; if that model is down, its fallback is used, and if none answers the flow or widget still shows the numbers.
    </p>
    @if (loading()) { <app-skeleton-rows [rows]="4"></app-skeleton-rows> }
    @for (kind of kinds; track kind.id) {
      @if (!loading()) {
        <h4 class="grp"><mat-icon>{{ kind.icon }}</mat-icon>{{ kind.label }}</h4>
        <div class="ai-grid">
          @for (r of rowsOf(kind.id); track r.key) {
            <section class="ai-card" [class.on]="r.enabled" [attr.data-key]="r.key">
              <header>
                <div class="t">
                  <b>{{ r.kind === 'widget' ? r.question : r.title }}</b>
                  <small><code>{{ r.key }}</code>@if (r.schedule) { · {{ r.schedule }} }</small>
                </div>
                <mat-slide-toggle [ngModel]="r.enabled" (ngModelChange)="toggle(r, $event)" [disabled]="busy() === r.key"
                  [aria-label]="(r.enabled ? 'Switch off ' : 'Switch on ') + r.title">{{ r.enabled ? 'On' : 'Off' }}</mat-slide-toggle>
              </header>
              <p class="d">{{ r.description }}</p>
              <p class="why"><mat-icon>insights</mat-icon><span><b>Why:</b> {{ r.gap }}</span></p>
              <div class="model">
                <mat-icon>memory</mat-icon>
                <span>Runs on <b>{{ r.modelName || 'the default worker' }}</b>@if (r.modelEnabled === false) { <em class="bad"> (model disabled)</em> }@if (r.fallbackModelName) {<span>, then <b>{{ r.fallbackModelName }}</b></span>}</span>
              </div>
              @if (r.lastRunAt) {
                <p class="last" [class.bad]="r.lastStatus === 'failed'">
                  Last: {{ r.lastRunAt | date:'dd MMM HH:mm' }}@if (r.lastModel) { on {{ r.lastModel }} } · {{ r.lastStatus }}@if (r.lastSummary) { — {{ r.lastSummary }} }
                </p>
              }
              <footer>
                @if (r.kind === 'flow' && r.flowId) { <a mat-button [routerLink]="['/flows']" [queryParams]="{ flow: r.flowId }"><mat-icon>account_tree</mat-icon> Open flow</a> }
                @if (r.kind === 'widget') { <span class="hint">{{ r.enabled ? 'People can add it under Home › Customise.' : 'Hidden from Home until switched on.' }}</span> }
                <button mat-stroked-button type="button" (click)="run(r)" [disabled]="!r.enabled || busy() === r.key"
                  [matTooltip]="r.enabled ? (r.kind === 'flow' ? 'Run it now instead of waiting for its schedule' : 'Ask the model to word it again now') : 'Switch it on first'">
                  <mat-icon>play_arrow</mat-icon> {{ r.kind === 'flow' ? 'Run now' : 'Refresh AI text' }}
                </button>
              </footer>
            </section>
          }
        </div>
      }
    }
  `,
  styles: [`
    :host { display: block; }
    .ai-intro { margin: 0 0 var(--space-4); color: var(--color-text-2); font-size: var(--text-sm); max-width: 900px; }
    .lnk { border: 0; background: none; padding: 0; font: inherit; font-weight: 700; color: var(--color-primary); cursor: pointer; }
    .grp { display: flex; align-items: center; gap: 6px; margin: var(--space-4) 0 var(--space-2); font-size: var(--text-sm); color: var(--color-text-2); text-transform: uppercase; letter-spacing: .05em; }
    .grp mat-icon { font-size: 18px; width: 18px; height: 18px; }
    .ai-grid { display: grid; grid-template-columns: repeat(auto-fill, minmax(360px, 1fr)); gap: var(--space-3); }
    .ai-card { display: flex; flex-direction: column; gap: 8px; padding: var(--space-3) var(--space-4); border: 1px solid var(--color-line); border-left: 4px solid var(--color-line); border-radius: var(--radius-md); background: var(--color-surface); }
    .ai-card.on { border-left-color: var(--color-ok); }
    header { display: flex; align-items: flex-start; gap: var(--space-3); }
    header .t { flex: 1; display: grid; gap: 2px; min-width: 0; }
    header b { font-size: var(--text-md); color: var(--color-text); }
    header small { color: var(--color-text-3); font-size: var(--text-xs); }
    code { font-size: 11px; background: var(--color-surface-2); padding: 1px 5px; border-radius: 4px; }
    .d { margin: 0; font-size: var(--text-sm); color: var(--color-text-2); }
    .why, .model { display: flex; gap: 6px; align-items: flex-start; margin: 0; font-size: var(--text-xs); color: var(--color-text-3); }
    .why mat-icon, .model mat-icon { font-size: 16px; width: 16px; height: 16px; flex: none; }
    .model { color: var(--color-text-2); }
    .last { margin: 0; font-size: var(--text-xs); color: var(--color-text-3); overflow: hidden; text-overflow: ellipsis; display: -webkit-box; -webkit-line-clamp: 2; -webkit-box-orient: vertical; }
    .bad { color: var(--color-danger); }
    footer { display: flex; align-items: center; gap: var(--space-2); margin-top: auto; padding-top: 4px; }
    footer button { margin-left: auto; }
    .hint { font-size: var(--text-xs); color: var(--color-text-3); }
  `]
})
export class AiInsightsAdminComponent implements OnInit {
  private readonly http = inject(HttpClient);
  private readonly toast = inject(ToastService);
  private readonly url = `${environment.apiUrl}/ai-insights`;
  /** Ask the parent page to show its Tasks tab. */
  @Output() openTasks = new EventEmitter<void>();

  readonly loading = signal(true);
  readonly busy = signal<string | null>(null);
  readonly rows = signal<AiInsightRow[]>([]);
  readonly kinds = [
    { id: 'flow', label: 'AI flows', icon: 'account_tree' },
    { id: 'widget', label: 'AI Home widgets', icon: 'dashboard' },
  ];

  ngOnInit(): void { this.load(); }

  load(): void {
    this.http.get<AiInsightRow[]>(this.url).subscribe({
      next: r => { this.rows.set(r); this.loading.set(false); },
      error: e => { this.loading.set(false); this.toast.error(e?.error?.message || 'Could not load AI insights'); }
    });
  }

  rowsOf(kind: string): AiInsightRow[] { return this.rows().filter(r => r.kind === kind); }

  toggle(r: AiInsightRow, on: boolean): void {
    this.busy.set(r.key);
    this.http.put(`${this.url}/${r.slug}/enabled`, { enabled: on }).subscribe({
      next: () => {
        this.busy.set(null);
        this.rows.update(l => l.map(x => x.key === r.key ? { ...x, enabled: on } : x));
        this.toast.done(`${r.kind === 'widget' ? r.question : r.title} switched ${on ? 'on' : 'off'}.`);
      },
      error: e => { this.busy.set(null); this.toast.error(e?.error?.message || 'Could not change it'); this.load(); }
    });
  }

  run(r: AiInsightRow): void {
    this.busy.set(r.key);
    this.http.post<{ message: string }>(`${this.url}/${r.slug}/run`, {}).subscribe({
      next: res => { this.busy.set(null); this.toast.done(res.message); setTimeout(() => this.load(), 15000); },
      error: e => { this.busy.set(null); this.toast.error(e?.error?.message || 'Could not start it'); }
    });
  }
}
