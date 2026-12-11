import { Component, Inject, Injectable, Input, OnDestroy, OnInit, computed, inject, signal } from '@angular/core';
import { DatePipe, DecimalPipe } from '@angular/common';
import { FormsModule } from '@angular/forms';
import { ActivatedRoute, Router } from '@angular/router';
import { MatButtonModule } from '@angular/material/button';
import { MatIconModule } from '@angular/material/icon';
import { MatTooltipModule } from '@angular/material/tooltip';
import { MatProgressSpinnerModule } from '@angular/material/progress-spinner';
import { MAT_DIALOG_DATA, MatDialog, MatDialogModule, MatDialogRef } from '@angular/material/dialog';
import { Subscription, forkJoin, interval, of, catchError } from 'rxjs';

import { EmptyStateComponent } from '../../../ui/empty-state/empty-state.component';
import { SkeletonRowsComponent } from '../../../ui/skeleton-rows/skeleton-rows.component';
import { ToastService } from '../../../ui/toast.service';
import { AuthService } from '../../../services/auth.service';
import { AiJob, AiJobSummary, AiQueueStatus, AiWorkersService } from '../../../services/ai-workers.service';

/** One shared load of AI job data for every AI widget on Home. */
@Injectable({ providedIn: 'root' })
export class HomeAiStore {
  private readonly api = inject(AiWorkersService);
  private readonly dialog = inject(MatDialog);
  private readonly toast = inject(ToastService);

  readonly loading = signal(true);
  readonly jobs = signal<AiJobSummary[]>([]);
  readonly status = signal<AiQueueStatus | null>(null);
  readonly findings = computed(() => this.jobs().filter(j => j.status === 'done'));
  readonly unread = computed(() => this.findings().filter(j => !j.acknowledged).length);

  private users = 0; private poll?: Subscription; private loaded = false;

  attach(): void { this.users++; if (!this.loaded) this.refresh(true); if (!this.poll) this.poll = interval(60000).subscribe(() => this.refresh()); }
  detach(): void { this.users = Math.max(0, this.users - 1); if (!this.users) { this.poll?.unsubscribe(); this.poll = undefined; } }

  refresh(first = false): void {
    if (first) this.loading.set(true);
    const since = new Date(Date.now() - 7 * 86400000).toISOString();
    forkJoin({
      jobs: this.api.jobs({ take: 60, since }).pipe(catchError(() => of([] as AiJobSummary[]))),
      status: this.api.status().pipe(catchError(() => of(null)))
    }).subscribe(r => { this.jobs.set(r.jobs); this.status.set(r.status); this.loaded = true; this.loading.set(false); });
  }

  open(id: number): void {
    this.api.job(id).subscribe({
      next: j => {
        this.dialog.open(AiJobDialogComponent, { data: j, width: '760px', maxWidth: '94vw', maxHeight: '90vh' });
        if (!j.acknowledged) this.api.ack(id).subscribe({ next: () => this.jobs.update(l => l.map(x => x.id === id ? { ...x, acknowledged: true } : x)), error: () => {} });
      },
      error: () => this.toast.error("That job isn't available to you.")
    });
  }
}

@Component({
  selector: 'app-ai-job-dialog',
  standalone: true,
  imports: [DatePipe, DecimalPipe, MatDialogModule, MatButtonModule, MatIconModule],
  template: `
    <h2 mat-dialog-title><mat-icon>bedtime</mat-icon> {{ job.title }}</h2>
    <mat-dialog-content>
      <p class="meta">{{ job.ranOnModelName || 'AI' }} · {{ job.finishedAt | date:'EEE dd MMM HH:mm' }}@if (job.durationMs) { · took {{ job.durationMs / 1000 | number:'1.0-0' }}s }@if (job.department) { · {{ job.department }} }@if (job.requestedByName) { · asked by {{ job.requestedByName }} }</p>
      @if (job.status === 'failed') { <p class="err">{{ job.error }}</p> }
      @if (job.resultText) { <pre class="res">{{ job.resultText }}</pre> }
      @if (job.resultJson) { <pre class="res json">{{ pretty(job.resultJson) }}</pre> }
      <details><summary>What was asked</summary><pre>{{ job.prompt }}</pre></details>
    </mat-dialog-content>
    <mat-dialog-actions align="end"><button mat-flat-button color="primary" mat-dialog-close>Close</button></mat-dialog-actions>
  `,
  styles: [`
    h2 { display:flex; align-items:center; gap:8px; }
    .meta { color:var(--color-text-3); font-size:var(--text-xs); margin:0 0 10px; }
    .err { color:var(--color-danger); }
    pre { white-space:pre-wrap; word-break:break-word; font-family:inherit; font-size:var(--text-sm); margin:0; line-height:1.5; }
    .res { background: color-mix(in srgb, var(--color-text) 4%, transparent); padding:12px 14px; border-radius:10px; margin-bottom:10px; }
    .json { font-family: ui-monospace, monospace; font-size:var(--text-xs); }
    details { margin-top:8px; font-size:var(--text-sm); summary { cursor:pointer; color:var(--color-text-2); } pre { margin-top:6px; color:var(--color-text-2); font-size:var(--text-xs); } }
  `]
})
export class AiJobDialogComponent {
  constructor(@Inject(MAT_DIALOG_DATA) public job: AiJob, public ref: MatDialogRef<AiJobDialogComponent>) {}
  pretty(json: string): string { try { return JSON.stringify(JSON.parse(json), null, 2); } catch { return json; } }
}

// ── Overnight findings ────────────────────────────────────────────────────────

@Component({
  selector: 'app-ai-findings-widget',
  standalone: true,
  imports: [DatePipe, MatIconModule, MatButtonModule, MatTooltipModule, EmptyStateComponent, SkeletonRowsComponent],
  template: `
    @if (store.loading()) {
      <app-skeleton-rows [rows]="3"></app-skeleton-rows>
    } @else {
      @for (j of rows(); track j.id) {
        <button type="button" class="f-row" [class.new]="!j.acknowledged" (click)="store.open(j.id)">
          <span class="f-ic"><mat-icon>{{ j.taskKey.startsWith('finance') ? 'account_balance' : j.taskKey.startsWith('logistics') ? 'local_shipping' : 'bedtime' }}</mat-icon></span>
          <span class="f-t">{{ j.title }}<small>{{ j.summary || ('by ' + (j.ranOnModelName || 'AI')) }}</small><small class="when">{{ j.finishedAt | date:'EEE HH:mm' }}@if (j.department) { · {{ j.department }} }</small></span>
          @if (!j.acknowledged) { <span class="f-new">new</span> }
          <mat-icon class="f-go">chevron_right</mat-icon>
        </button>
      } @empty {
        <app-empty-state compact icon="bedtime" title="Nothing from the night shift yet" message="When a background model finishes a job for you or your department, the answer lands here."></app-empty-state>
      }
      @if (pending(); as p) { <div class="f-foot"><mat-icon>schedule</mat-icon> {{ p }} job{{ p === 1 ? '' : 's' }} waiting for the next run</div> }
    }
  `,
  styles: [`
    :host { display:block; }
    .f-row { display:flex; align-items:center; gap:var(--space-3); width:100%; padding:10px var(--space-4); border:0; border-bottom:1px solid var(--color-line); background:none; text-align:left; cursor:pointer; font:inherit; color:var(--color-text); &:last-child { border-bottom:0; } &:hover { background:var(--color-surface-2); } &.new .f-ic { background:var(--color-primary-soft); color:var(--color-primary); } }
    .f-ic { width:34px; height:34px; flex:none; border-radius:9px; display:grid; place-items:center; background:var(--color-surface-2); color:var(--color-text-2); mat-icon { font-size:20px; width:20px; height:20px; } }
    .f-t { flex:1; min-width:0; display:grid; gap:1px; font-size:var(--text-md); font-weight:650; small { font-size:var(--text-xs); font-weight:500; color:var(--color-text-2); white-space:nowrap; overflow:hidden; text-overflow:ellipsis; &.when { color:var(--color-text-3); } } }
    .f-new { font-size:10px; font-weight:800; text-transform:uppercase; letter-spacing:.05em; padding:2px 7px; border-radius:999px; background:var(--color-primary); color:#fff; }
    .f-go { color:var(--color-text-3); }
    .f-foot { display:flex; align-items:center; gap:6px; padding:8px var(--space-4); font-size:var(--text-xs); color:var(--color-text-3); border-top:1px solid var(--color-line); mat-icon { font-size:16px; width:16px; height:16px; } }
  `]
})
export class AiFindingsWidgetComponent implements OnInit, OnDestroy {
  readonly store = inject(HomeAiStore);
  private readonly route = inject(ActivatedRoute);
  private readonly router = inject(Router);
  @Input() size: 'sm' | 'md' | 'lg' | 'xl' = 'md';
  readonly rows = computed(() => this.store.findings().slice(0, this.size === 'sm' ? 4 : this.size === 'md' ? 6 : 10));
  readonly pending = computed(() => this.store.jobs().filter(j => j.status === 'queued' || j.status === 'running').length);
  ngOnInit(): void {
    this.store.attach();
    // Notification link: /dashboard?aiJob=123 opens that result straight away.
    const id = Number(this.route.snapshot.queryParamMap.get('aiJob'));
    if (id) { this.store.open(id); this.router.navigate([], { queryParams: { aiJob: null }, queryParamsHandling: 'merge', replaceUrl: true }); }
  }
  ngOnDestroy(): void { this.store.detach(); }
}

// ── AI worker status (admins) ─────────────────────────────────────────────────

@Component({
  selector: 'app-ai-worker-widget',
  standalone: true,
  imports: [DatePipe, DecimalPipe, MatIconModule, MatTooltipModule, SkeletonRowsComponent, EmptyStateComponent],
  template: `
    @if (store.loading()) {
      <app-skeleton-rows [rows]="2" [avatar]="false"></app-skeleton-rows>
    } @else {
    @if (store.status(); as s) {
      <div class="w-top">
        <div class="w-k"><b>{{ s.queued }}</b><small>queued</small></div>
        <div class="w-k" [class.live]="s.running"><b>{{ s.running }}</b><small>running</small></div>
        <div class="w-k ok"><b>{{ s.doneToday }}</b><small>done today</small></div>
        <div class="w-k" [class.bad]="s.failedToday"><b>{{ s.failedToday }}</b><small>failed</small></div>
      </div>
      @if (s.runningTitle) { <div class="w-now"><mat-icon class="spin">autorenew</mat-icon> {{ s.runningTitle }}<small>since {{ s.runningSince | date:'HH:mm' }}</small></div> }
      @for (w of s.workers; track w.id) {
        <div class="w-row" [class.off]="!w.enabled">
          <span class="w-dot" [class.on]="w.online" [class.bad]="w.online === false" [matTooltip]="w.lastCheckMessage || 'Not tested yet'"></span>
          <span class="w-t">{{ w.name }}<small>{{ w.modelId }}@if (w.tokensPerSecond) { · {{ w.tokensPerSecond | number:'1.0-1' }} tok/s }</small></span>
          <span class="w-win" [class.open]="w.inWindow">
            @if (!w.enabled) { disabled } @else if (!w.window) { any time } @else if (w.inWindow) { window open } @else { opens in {{ w.windowOpensIn || '?' }} }
            @if (w.queuedFor) { <small>{{ w.queuedFor }} waiting</small> }
          </span>
        </div>
      } @empty {
        <app-empty-state compact icon="memory" title="No worker models yet" message="Add one under Admin settings → AI models & tasks."></app-empty-state>
      }
    } @else {
      <app-empty-state compact icon="cloud_off" title="Status unavailable" message="The AI job runner did not answer."></app-empty-state>
    }
    }
  `,
  styles: [`
    :host { display:block; }
    .w-top { display:grid; grid-template-columns:repeat(4,1fr); gap:6px; padding:10px var(--space-4) 6px; }
    .w-k { text-align:center; padding:8px 4px; border-radius:10px; background:var(--color-surface-2); b { display:block; font-size:var(--text-xl, 20px); font-weight:800; } small { font-size:var(--text-xs); color:var(--color-text-3); }
      &.live { background:var(--color-primary-soft); b { color:var(--color-primary); } } &.ok b { color:var(--color-success); } &.bad { background:var(--color-danger-soft); b { color:var(--color-danger); } } }
    .w-now { display:flex; align-items:center; gap:6px; padding:6px var(--space-4); font-size:var(--text-sm); color:var(--color-primary); small { margin-left:auto; color:var(--color-text-3); } mat-icon { font-size:18px; width:18px; height:18px; } }
    .spin { animation: spin 1.6s linear infinite; } @keyframes spin { to { transform: rotate(360deg); } }
    .w-row { display:flex; align-items:center; gap:10px; padding:9px var(--space-4); border-top:1px solid var(--color-line); &.off { opacity:.55; } }
    .w-dot { width:10px; height:10px; border-radius:50%; background:var(--color-text-3); flex:none; &.on { background:var(--color-success); box-shadow:0 0 0 3px color-mix(in srgb, var(--color-success) 20%, transparent); } &.bad { background:var(--color-danger); } }
    .w-t { flex:1; min-width:0; display:grid; font-size:var(--text-sm); font-weight:650; small { font-size:var(--text-xs); font-weight:500; color:var(--color-text-3); white-space:nowrap; overflow:hidden; text-overflow:ellipsis; } }
    .w-win { font-size:var(--text-xs); color:var(--color-text-2); text-align:right; display:grid; &.open { color:var(--color-success); font-weight:700; } small { color:var(--color-text-3); font-weight:500; } }
  `]
})
export class AiWorkerWidgetComponent implements OnInit, OnDestroy {
  readonly store = inject(HomeAiStore);
  ngOnInit(): void { this.store.attach(); }
  ngOnDestroy(): void { this.store.detach(); }
}

// ── Ask Welly tonight ─────────────────────────────────────────────────────────

@Component({
  selector: 'app-ai-queue-widget',
  standalone: true,
  imports: [FormsModule, MatIconModule, MatButtonModule, MatProgressSpinnerModule],
  template: `
    <div class="q">
      <textarea [(ngModel)]="prompt" rows="4" placeholder="e.g. Go through this week's delivery notes and list every load where the POD is missing or the quantity differs from the invoice. Group by driver." [disabled]="busy()"></textarea>
      <div class="q-row">
        <div class="seg">
          <button type="button" [class.on]="when === 'overnight'" (click)="when = 'overnight'"><mat-icon>bedtime</mat-icon> Tonight</button>
          <button type="button" [class.on]="when === 'now'" (click)="when = 'now'"><mat-icon>bolt</mat-icon> Now</button>
        </div>
        <button mat-flat-button color="primary" (click)="send()" [disabled]="busy() || prompt.trim().length < 8">
          @if (busy()) { <mat-spinner diameter="16"></mat-spinner> } @else { <mat-icon>send</mat-icon> } Queue
        </button>
      </div>
      @if (last(); as l) { <div class="q-ok"><mat-icon>check_circle</mat-icon> Job #{{ l.id }} queued — {{ l.model ? l.model + ' will run it ' + l.willRun : 'no model is set up for background work yet' }}.</div> }
      <small class="q-hint">Welly answers when the job is done — you get a notification and it appears under Overnight findings. Mention the department if it is for the team.</small>
    </div>
  `,
  styles: [`
    :host { display:block; }
    .q { display:flex; flex-direction:column; gap:8px; padding:10px var(--space-4) 12px; }
    textarea { width:100%; box-sizing:border-box; resize:vertical; border:1px solid var(--color-line); border-radius:10px; padding:10px 12px; font:inherit; font-size:var(--text-sm); background:var(--color-surface); color:var(--color-text); &:focus { outline:2px solid var(--color-primary); outline-offset:-1px; } }
    .q-row { display:flex; align-items:center; gap:8px; justify-content:space-between; mat-spinner { display:inline-block; margin-right:6px; } }
    .seg { display:inline-flex; border:1px solid var(--color-line); border-radius:999px; overflow:hidden; button { display:inline-flex; align-items:center; gap:4px; padding:5px 12px; border:0; background:none; font:inherit; font-size:var(--text-xs); font-weight:650; color:var(--color-text-2); cursor:pointer; mat-icon { font-size:16px; width:16px; height:16px; } &.on { background:var(--color-primary); color:#fff; } } }
    .q-ok { display:flex; align-items:flex-start; gap:6px; font-size:var(--text-xs); color:var(--color-success); mat-icon { font-size:16px; width:16px; height:16px; } }
    .q-hint { font-size:var(--text-xs); color:var(--color-text-3); }
  `]
})
export class AiQueueWidgetComponent {
  private readonly api = inject(AiWorkersService);
  private readonly toast = inject(ToastService);
  private readonly store = inject(HomeAiStore);
  readonly auth = inject(AuthService);
  prompt = '';
  when: 'now' | 'overnight' = 'overnight';
  readonly busy = signal(false);
  readonly last = signal<{ id: number; model: string | null; willRun: string } | null>(null);

  send(): void {
    this.busy.set(true);
    const title = this.prompt.trim().split(/[.\n]/)[0].slice(0, 90);
    this.api.enqueue({ prompt: this.prompt.trim(), title, when: this.when, source: 'widget' }).subscribe({
      next: r => { this.busy.set(false); this.last.set(r); this.prompt = ''; this.store.refresh(); this.toast.done(`Queued job #${r.id}`); },
      error: e => { this.busy.set(false); this.toast.error(e?.error?.message || 'Could not queue the job'); }
    });
  }
}
