import { Component, OnDestroy, OnInit, computed, inject, signal } from '@angular/core';
import { CommonModule } from '@angular/common';
import { FormsModule } from '@angular/forms';
import { RouterLink } from '@angular/router';
import { MatIconModule } from '@angular/material/icon';
import { MatButtonModule } from '@angular/material/button';
import { MatSlideToggleModule } from '@angular/material/slide-toggle';
import { MatTooltipModule } from '@angular/material/tooltip';
import { MatDialog, MatDialogModule } from '@angular/material/dialog';
import { StepsPreviewDialogComponent, StepsPreviewData } from '../task-recorder/steps-preview-dialog.component';
import { RecordingReviewDialogComponent, RecordingReviewData } from '../task-recorder/recording-review-dialog.component';
import { RecStep } from '../../services/task-recorder.service';
import { EmptyStateComponent } from '../../ui/empty-state/empty-state.component';
import { SkeletonRowsComponent } from '../../ui/skeleton-rows/skeleton-rows.component';
import { ToastService } from '../../ui/toast.service';
import { ConfirmService } from '../../ui/confirm.service';
import { ShadowAnalysis, ShadowOverview, ShadowSegment, ShadowService, ShadowStep, ShadowSubject } from './shadow.service';

const CAT_ICON: Record<string, string> = {
  approve: 'verified', create: 'add_circle', upload: 'upload_file', send: 'send', export: 'download',
  delete: 'delete', edit: 'edit', lookup: 'search', other: 'bolt',
};

/**
 * Cortex › Shadow: pick who Welly learns from, then review the tasks it grouped from their work and turn the useful
 * ones into recorded tasks a person or an agent can run. Admins and directors only. Shows which controls were used,
 * never anything typed.
 */
@Component({
  selector: 'app-cortex-shadow',
  standalone: true,
  imports: [CommonModule, FormsModule, RouterLink, MatIconModule, MatButtonModule, MatSlideToggleModule, MatTooltipModule, MatDialogModule, EmptyStateComponent, SkeletonRowsComponent],
  template: `
    <div class="intro">
      <mat-icon>blur_on</mat-icon>
      <p>Shadow watches how the people you choose use the intranet — which pages and buttons, never what they type — so Welly can group the steps into tasks, name them, and turn the useful ones into something a person or an agent can run. Raw clicks are kept for 30 days; the tasks Welly groups are kept.</p>
    </div>

    @if (over(); as o) {
      <section class="stats">
        <div><b>{{ o.watching }}</b><span>people shadowed</span></div>
        <div><b>{{ o.events | number }}</b><span>steps captured</span></div>
        <div><b>{{ o.newSegments }}</b><span>tasks to review</span></div>
        <div><b>{{ o.madeTasks }}</b><span>made into tasks</span></div>
      </section>
    }

    <div class="cols">
      <!-- Who Welly shadows -->
      <section class="card people">
        <header><mat-icon>groups</mat-icon><h3>Who Welly shadows</h3><span class="spacer"></span>
          <input class="find" type="search" [(ngModel)]="search" placeholder="Find a person" aria-label="Find a person" /></header>
        @if (subjects() === null) {
          <app-skeleton-rows [rows]="6" [avatar]="true"></app-skeleton-rows>
        } @else {
          @if (shadowed().length) {
            <div class="on-row">
              <small>On for {{ shadowed().length }}:</small>
              @for (s of shadowed(); track s.userId) { <span class="pill">{{ s.name }}<button (click)="toggle(s, false)" aria-label="Turn off" matTooltip="Stop shadowing"><mat-icon>close</mat-icon></button></span> }
            </div>
          }
          <ul class="plist">
            @for (s of filteredPeople(); track s.userId) {
              <li>
                <span class="av" [class.on]="s.on">{{ initials(s.name) }}</span>
                <div class="t"><b>{{ s.name }}</b><small>{{ s.title || s.role }}{{ s.dept ? ' · ' + s.dept : '' }}@if (s.events) { · {{ s.events }} steps }</small></div>
                <mat-slide-toggle [checked]="s.on" (change)="toggle(s, $event.checked)" [matTooltip]="s.on ? 'Shadow is on' : 'Shadow is off'" [attr.aria-label]="'Shadow ' + s.name"></mat-slide-toggle>
              </li>
            } @empty { <li class="none">No one matches.</li> }
          </ul>
        }
      </section>

      <!-- Tasks Welly grouped -->
      <section class="card tasks">
        <header><mat-icon>auto_awesome</mat-icon><h3>Tasks Welly found</h3><span class="spacer"></span>
          <button mat-stroked-button (click)="categorize()" [disabled]="busy()"><mat-icon>auto_fix_high</mat-icon>{{ busy() ? 'Sorting…' : 'Sort new activity' }}</button>
          <button mat-flat-button color="primary" (click)="analyse()" [disabled]="analysis()?.running"
                  matTooltip="Welly checks every task to review against the company's workflows, keeps the real workflows as drafts, merges repeats and skips the rest">
            <mat-icon>psychology</mat-icon>{{ analysis()?.running ? 'Analysing…' : 'Analyse' }}</button></header>

        @if (analysis(); as a) {
          @if (a.running) {
            <div class="an run" role="status"><mat-icon>psychology</mat-icon>
              <span>Welly is analysing {{ a.total }} task{{ a.total === 1 ? '' : 's' }} · {{ a.done }} done</span>
              <span class="bar"><i [style.width.%]="a.total ? a.done / a.total * 100 : 5"></i></span></div>
          } @else if (a.finishedAt && showResult()) {
            <div class="an" [class.err]="!!a.error" role="status"><mat-icon>{{ a.error ? 'error' : 'task_alt' }}</mat-icon>
              @if (a.error) { <span>The analysis stopped: {{ a.error }}</span> }
              @else { <span>Welly suggested <b>{{ a.suggested }}</b> task{{ a.suggested === 1 ? '' : 's' }} that follow a workflow, merged {{ a.merged }} repeat{{ a.merged === 1 ? '' : 's' }} and skipped {{ a.skipped }} that don't.</span> }
              <button mat-button (click)="showResult.set(false)" aria-label="Hide">OK</button></div>
          }
        }

        <div class="filters">
          <button class="chip welly" [class.on]="status() === 'suggested'" (click)="setStatus('suggested')"><mat-icon>auto_awesome</mat-icon>Welly's suggestions@if (over()?.suggested) { · {{ over()!.suggested }} }</button>
          <button class="chip" [class.on]="status() === 'new'" (click)="setStatus('new')">To review@if (over()) { · {{ over()!.newSegments }} }</button>
          <button class="chip" [class.on]="status() === 'kept'" (click)="setStatus('kept')">Kept</button>
          <button class="chip" [class.on]="status() === 'made_task'" (click)="setStatus('made_task')">Made into tasks</button>
          <button class="chip" [class.on]="status() === 'skipped'" (click)="setStatus('skipped')">Skipped by Welly@if (over()?.skipped) { · {{ over()!.skipped }} }</button>
          <span class="sep"></span>
          @for (c of over()?.categories ?? []; track c.key) {
            @if (c.count) { <button class="chip cat" [class.on]="category() === c.key" (click)="setCategory(category() === c.key ? null : c.key)"><mat-icon>{{ icon(c.key) }}</mat-icon>{{ c.label }} · {{ c.count }}</button> }
          }
        </div>

        @if (segments() === null) {
          <app-skeleton-rows [rows]="5" [avatar]="false"></app-skeleton-rows>
        } @else if (!segments()!.length) {
          <app-empty-state icon="blur_on" title="Nothing to review"
            [message]="over()?.watching ? 'Welly groups new activity into tasks every hour, once a run of work has gone quiet. Press Sort new activity to do it now.' : 'Turn Shadow on for a few people first, then their common tasks show up here.'" [compact]="true"></app-empty-state>
        } @else {
          <ul class="slist">
            @for (s of segments()!; track s.id) {
              <li [attr.data-cat]="s.category">
                <div class="row" (click)="toggleExpand(s.id)">
                  <span class="cat-ic" [matTooltip]="catLabel(s.category)"><mat-icon>{{ icon(s.category) }}</mat-icon></span>
                  <div class="t">
                    <b>{{ s.title }}</b>
                    <small>{{ s.userName }} · {{ s.stepCount }} steps · {{ s.endedAt | date:'d MMM, HH:mm' }}@if (s.recordedTaskId) { · <a [routerLink]="'/flows'" [queryParams]="{ tab: 'ai' }">made into a task</a> }</small>
                    @if (s.welly; as w) {
                      <small class="wl" [class.no]="s.status === 'skipped'"><mat-icon>{{ s.status === 'skipped' ? 'block' : 'auto_awesome' }}</mat-icon>
                        @if (s.status === 'skipped') { {{ w.reason }} }
                        @else { {{ w.workflow }}@if (w.seen && w.seen > 1) { · seen {{ w.seen }}× } }</small>
                    }
                  </div>
                  <button mat-icon-button class="eye" (click)="$event.stopPropagation(); preview(s)" matTooltip="Preview the steps" aria-label="Preview the steps"><mat-icon>visibility</mat-icon></button>
                  <mat-icon class="chev" [class.open]="expand() === s.id">expand_more</mat-icon>
                </div>
                @if (expand() === s.id) {
                  <div class="detail">
                    @if (s.welly?.reason && s.status !== 'skipped') { <p class="why"><mat-icon>auto_awesome</mat-icon>{{ s.welly!.description }} {{ s.welly!.reason }}</p> }
                    @if (steps() === null) { <small class="muted">Loading steps…</small> }
                    @else {
                      <ol class="steps">
                        @for (st of steps()!; track $index; let i = $index) { <li [class.drop]="dropped(s, i)"><mat-icon>{{ stepIcon(st.kind) }}</mat-icon>{{ st.label }}</li> }
                      </ol>
                    }
                    <div class="acts">
                      @if (s.status === 'skipped') {
                        <button mat-stroked-button (click)="setSegStatus(s, 'new')"><mat-icon>undo</mat-icon>Restore to review</button>
                        <button mat-button (click)="setSegStatus(s, 'dismissed')"><mat-icon>close</mat-icon>Not useful</button>
                      } @else if (s.status !== 'made_task') {
                        <button mat-flat-button color="primary" (click)="review(s)" [disabled]="acting() === s.id"><mat-icon>edit_note</mat-icon>Review &amp; save as a task</button>
                        @if (s.status === 'new') { <button mat-stroked-button (click)="setSegStatus(s, 'kept')">Keep for later</button> }
                        <button mat-button (click)="setSegStatus(s, 'dismissed')"><mat-icon>close</mat-icon>Not useful</button>
                      } @else if (s.recordedTaskId) {
                        <a mat-stroked-button [routerLink]="'/flows'" [queryParams]="{ tab: 'ai' }"><mat-icon>open_in_new</mat-icon>Open in AI flows</a>
                      }
                    </div>
                  </div>
                }
              </li>
            }
          </ul>
        }
      </section>
    </div>
  `,
  styles: [`
    :host { display: grid; gap: 16px; padding-top: 16px; }
    .intro { display: flex; gap: 12px; padding: 12px 16px; border-radius: var(--radius-card, 12px); background: var(--color-surface-2); border: 1px solid var(--color-line);
      mat-icon { color: var(--accent, var(--color-primary)); flex: none; } p { margin: 0; font-size: 13px; color: var(--color-text-2); line-height: 1.5; } }
    .stats { display: grid; grid-template-columns: repeat(4, 1fr); gap: 12px; }
    @media (max-width: 700px) { .stats { grid-template-columns: repeat(2, 1fr); } }
    .stats > div { padding: 12px 16px; border-radius: var(--radius-card, 12px); background: var(--color-surface); border: 1px solid var(--color-line); display: grid; box-shadow: var(--shadow-card); b { font-size: 24px; font-variant-numeric: tabular-nums; } span { font-size: var(--text-xs); color: var(--color-text-3); } }
    .cols { display: grid; grid-template-columns: minmax(0, 360px) minmax(0, 1fr); gap: 16px; align-items: start; }
    @media (max-width: 960px) { .cols { grid-template-columns: 1fr; } }
    .card { padding: 14px 16px; border-radius: var(--radius-card, 12px); background: var(--color-surface); border: 1px solid var(--color-line); box-shadow: var(--shadow-card); min-width: 0; }
    .card header { display: flex; align-items: center; gap: 8px; margin-bottom: 10px; h3 { margin: 0; font-size: 15px; } > mat-icon { color: var(--color-text-3); } }
    .spacer { flex: 1; }
    .find { width: 150px; max-width: 45%; border: 1px solid var(--color-line); border-radius: 8px; padding: 5px 9px; font: inherit; font-size: var(--text-xs); background: var(--color-surface); color: var(--color-text); }
    .on-row { display: flex; flex-wrap: wrap; align-items: center; gap: 6px; padding-bottom: 10px; margin-bottom: 6px; border-bottom: 1px solid var(--color-line); small { color: var(--color-text-3); font-size: var(--text-xs); } }
    .pill { display: inline-flex; align-items: center; gap: 2px; padding: 2px 4px 2px 10px; border-radius: 999px; background: var(--accent-soft, #eef2ff); color: var(--accent, #4338ca); font-size: var(--text-xs); font-weight: 600;
      button { display: grid; place-items: center; border: 0; background: none; cursor: pointer; color: inherit; padding: 2px; border-radius: 50%; mat-icon { font-size: 15px; width: 15px; height: 15px; } &:hover { background: rgba(0,0,0,.08); } } }
    .plist, .slist { list-style: none; margin: 0; padding: 0; display: grid; }
    .plist { max-height: 540px; overflow: auto; }
    .plist li { display: flex; align-items: center; gap: 10px; padding: 7px 2px; border-top: 1px solid var(--color-line); &:first-child { border-top: 0; } &.none { color: var(--color-text-3); font-size: 13px; padding: 10px 2px; } }
    .av { display: grid; place-items: center; width: 30px; height: 30px; border-radius: 50%; flex: none; font-size: var(--text-xs); font-weight: 800; background: var(--color-surface-2); color: var(--color-text-2); border: 1px solid var(--color-line);
      &.on { background: var(--accent-soft, #eef2ff); color: var(--accent, #4338ca); border-color: transparent; } }
    .t { flex: 1; min-width: 0; display: grid; b { font-size: 13.5px; overflow: hidden; text-overflow: ellipsis; white-space: nowrap; } small { font-size: var(--text-xs); color: var(--color-text-3); overflow: hidden; text-overflow: ellipsis; white-space: nowrap; } }
    .filters { display: flex; flex-wrap: wrap; align-items: center; gap: 6px; margin-bottom: 10px; }
    .chip { display: inline-flex; align-items: center; gap: 4px; height: 28px; padding: 0 10px; border-radius: 999px; border: 1px solid var(--color-line); background: var(--color-surface); font: inherit; font-size: var(--text-xs); color: var(--color-text-2); cursor: pointer;
      mat-icon { font-size: 15px; width: 15px; height: 15px; } &.on { border-color: var(--accent, var(--color-primary)); color: var(--accent, var(--color-primary)); background: var(--accent-soft, var(--color-surface-2)); font-weight: 600; } }
    .sep { flex: 1; min-width: 8px; }
    .slist li { border: 1px solid var(--color-line); border-radius: 12px; margin-bottom: 8px; overflow: hidden; border-left: 3px solid var(--color-line); }
    .slist li[data-cat="approve"] { border-left-color: #059669; } .slist li[data-cat="create"] { border-left-color: #2563eb; }
    .slist li[data-cat="upload"] { border-left-color: #7c3aed; } .slist li[data-cat="delete"] { border-left-color: #dc2626; }
    .slist li[data-cat="send"] { border-left-color: #0891b2; } .slist li[data-cat="export"] { border-left-color: #ca8a04; }
    .row { display: flex; align-items: center; gap: 10px; padding: 10px 12px; cursor: pointer; &:hover { background: var(--color-surface-2); } }
    .cat-ic { display: grid; place-items: center; width: 30px; height: 30px; flex: none; border-radius: 8px; background: var(--color-surface-2); color: var(--color-text-2); mat-icon { font-size: 18px; width: 18px; height: 18px; } }
    .chev { color: var(--color-text-3); transition: transform .15s; &.open { transform: rotate(180deg); } }
    .detail { padding: 4px 14px 12px; border-top: 1px solid var(--color-line); }
    .steps { margin: 8px 0; padding-left: 0; list-style: none; display: grid; gap: 2px; counter-reset: s;
      li { display: flex; align-items: center; gap: 8px; font-size: var(--text-xs); color: var(--color-text-2); counter-increment: s; &::before { content: counter(s); flex: none; width: 18px; height: 18px; display: grid; place-items: center; border-radius: 50%; background: var(--color-surface-2); font-size: var(--text-xs); font-weight: 700; }
        mat-icon { font-size: 15px; width: 15px; height: 15px; color: var(--color-text-3); } } }
    .acts { display: flex; flex-wrap: wrap; gap: 8px; margin-top: 6px; mat-icon { margin-right: 4px; } }
    .muted { color: var(--color-text-3); font-size: var(--text-xs); }
    .an { display: flex; align-items: center; gap: 10px; margin: 0 0 10px; padding: 8px 12px; border-radius: 10px; background: var(--color-primary-soft); font-size: var(--text-sm);
      > mat-icon { color: var(--color-primary); } span { flex: 1; } &.err { background: var(--color-danger-soft); > mat-icon { color: var(--color-danger); } }
      .bar { flex: 0 0 140px; height: 6px; border-radius: 999px; background: var(--color-surface); overflow: hidden; i { display: block; height: 100%; background: var(--color-primary); transition: width .3s; } } }
    .chip.welly { mat-icon { color: var(--color-primary); } }
    .wl { display: flex !important; align-items: center; gap: 4px; color: var(--color-primary) !important; mat-icon { font-size: 15px; width: 15px; height: 15px; flex: none; }
      &.no { color: var(--color-text-3) !important; } }
    .eye { flex: none; color: var(--color-text-3); }
    .why { display: flex; gap: 6px; margin: 8px 0 0; font-size: var(--text-sm); color: var(--color-text-2); mat-icon { font-size: 18px; width: 18px; height: 18px; color: var(--color-primary); flex: none; } }
    .steps li.drop { opacity: .5; text-decoration: line-through; }
  `]
})
export class CortexShadowComponent implements OnInit, OnDestroy {
  private api = inject(ShadowService);
  private dialog = inject(MatDialog);
  private toast = inject(ToastService);
  private confirm = inject(ConfirmService);

  over = signal<ShadowOverview | null>(null);
  private subs = signal<ShadowSubject[] | null>(null);
  subjects = this.subs;
  segments = signal<ShadowSegment[] | null>(null);
  status = signal('new');
  category = signal<string | null>(null);
  busy = signal(false);
  acting = signal<number | null>(null);
  expand = signal<number | null>(null);
  steps = signal<ShadowStep[] | null>(null);
  search = '';
  analysis = signal<ShadowAnalysis | null>(null);
  showResult = signal(false);
  private pollTimer: any;

  shadowed = computed(() => (this.subs() ?? []).filter(s => s.on));
  filteredPeople = computed(() => {
    const q = this.search.trim().toLowerCase();
    return (this.subs() ?? []).filter(s => !q || s.name.toLowerCase().includes(q) || (s.dept ?? '').toLowerCase().includes(q) || (s.title ?? '').toLowerCase().includes(q));
  });

  ngOnInit() {
    this.loadSubjects();
    // Open on Welly's suggestions when there are any; otherwise on "To review".
    this.api.overview().subscribe({ next: o => { this.over.set(o); if (o.suggested) this.status.set('suggested'); this.loadSegments(); }, error: () => this.loadSegments() });
    this.api.analysis().subscribe({ next: a => { this.analysis.set(a); if (a.running) this.poll(); }, error: () => {} });
  }
  ngOnDestroy() { clearTimeout(this.pollTimer); }

  private loadOverview() { this.api.overview().subscribe({ next: o => this.over.set(o), error: () => {} }); }

  /** Analyse: Welly sorts every task to review into real workflows (drafts), repeats and the rest. Runs in the background. */
  analyse() {
    this.api.analyze().subscribe({
      next: a => { this.analysis.set(a); this.showResult.set(true); this.poll(); },
      error: e => this.toast.error(e?.error?.message || 'Could not start the analysis')
    });
  }
  private poll() {
    clearTimeout(this.pollTimer);
    this.pollTimer = setTimeout(() => this.api.analysis().subscribe({
      next: a => {
        this.analysis.set(a);
        if (a.running) { this.poll(); return; }
        this.showResult.set(true); this.loadOverview();
        if (!a.error && a.suggested) this.status.set('suggested');
        this.loadSegments();
      },
      error: () => this.poll()
    }), 3000);
  }

  /** Steps Welly would drop from this task (struck through). */
  dropped(s: ShadowSegment, i: number) { const k = s.welly?.keepSteps; return !!k?.length && !k.includes(i); }

  /** The eye: a quick read-only look at the steps. */
  preview(s: ShadowSegment) {
    this.api.segment(s.id).subscribe({
      next: d => {
        const data: StepsPreviewData = {
          title: s.title, subtitle: `${s.userName ?? ''} · ${s.stepCount} steps`,
          steps: d.steps, keep: s.welly?.keepSteps ?? null,
          welly: s.welly ? { ...s.welly, isWorkflow: s.status === 'skipped' ? false : s.welly.isWorkflow } : null,
          canReview: s.status !== 'made_task' && s.status !== 'skipped'
        };
        this.dialog.open(StepsPreviewDialogComponent, { data, width: '640px', maxWidth: '96vw', maxHeight: '90vh', autoFocus: false })
          .afterClosed().subscribe(r => { if (r === 'review') this.review(s); });
      },
      error: () => this.toast.error('Could not load the steps')
    });
  }

  /** Review & save: edit the name, description and steps (Welly's dropped steps can be put back), then save a real task. */
  review(s: ShadowSegment) {
    this.api.segment(s.id).subscribe({
      next: d => {
        const all = d.steps as unknown as RecStep[];
        const keep = s.welly?.keepSteps?.length ? s.welly.keepSteps : null;
        const steps = keep ? keep.filter(i => i >= 0 && i < all.length).map(i => all[i]) : all;
        const dropped = keep ? all.filter((_, i) => !keep.includes(i)) : [];
        const w = s.welly;
        const data: RecordingReviewData = {
          draft: { name: s.title, description: w?.description ?? '', visibility: 'shared', steps },
          dropped,
          wellyNote: w ? `${w.workflow ? 'Follows: ' + w.workflow + '. ' : ''}${w.reason ?? ''}${w.seen && w.seen > 1 ? ` Seen ${w.seen} times.` : ''}` : undefined,
          saveWith: body => this.api.makeTask(s.id, { title: body.name, description: body.description, visibility: body.visibility, steps: body.steps })
        };
        this.dialog.open(RecordingReviewDialogComponent, { data, width: '760px', maxWidth: '96vw', maxHeight: '92vh', autoFocus: false })
          .afterClosed().subscribe((r: { recordedTaskId?: number } | undefined) => {
            if (!r) return;
            this.patchLocal(s.id, { status: 'made_task', recordedTaskId: r.recordedTaskId ?? null });
            if (this.status() !== 'made_task') this.segments.update(l => (l ?? []).filter(x => x.id !== s.id));
            this.loadOverview();
          });
      },
      error: () => this.toast.error('Could not load the steps')
    });
  }
  private loadSubjects() { this.api.subjects().subscribe({ next: s => this.subs.set(s), error: () => this.subs.set([]) }); }
  private loadSegments() {
    this.segments.set(null);
    this.api.segments({ status: this.status(), category: this.category() ?? undefined }).subscribe({ next: s => this.segments.set(s), error: () => this.segments.set([]) });
  }

  setStatus(s: string) { this.status.set(s); this.loadSegments(); }
  setCategory(c: string | null) { this.category.set(c); this.loadSegments(); }

  toggle(s: ShadowSubject, on: boolean) {
    this.api.setSubject(s.userId, on).subscribe({
      next: () => { this.subs.update(list => (list ?? []).map(x => x.userId === s.userId ? { ...x, on } : x)); this.loadOverview(); this.toast.done(on ? `Shadowing ${s.name}` : `Stopped shadowing ${s.name}`); },
      error: e => this.toast.error(e?.error?.message || 'Could not change it')
    });
  }

  categorize() {
    this.busy.set(true);
    this.api.categorize().subscribe({
      next: r => { this.busy.set(false); this.toast.done(r.created ? `Welly grouped ${r.created} new task${r.created === 1 ? '' : 's'}` : 'No new activity to group yet'); this.loadOverview(); this.loadSegments(); },
      error: e => { this.busy.set(false); this.toast.error(e?.error?.message || 'Could not sort it'); }
    });
  }

  toggleExpand(id: number) {
    if (this.expand() === id) { this.expand.set(null); return; }
    this.expand.set(id); this.steps.set(null);
    this.api.segment(id).subscribe({ next: d => this.steps.set(d.steps), error: () => this.steps.set([]) });
  }

  async makeTask(s: ShadowSegment) {
    this.acting.set(s.id);
    this.api.makeTask(s.id).subscribe({
      next: r => { this.acting.set(null); this.toast.done(`"${r.name}" is now in AI flows`); this.patchLocal(s.id, { status: 'made_task', recordedTaskId: r.recordedTaskId }); this.loadOverview(); },
      error: e => { this.acting.set(null); this.toast.error(e?.error?.message || 'Could not make the task'); }
    });
  }
  setSegStatus(s: ShadowSegment, status: string) {
    this.api.patch(s.id, { status }).subscribe({
      next: () => { if (status === 'dismissed' || status !== this.status()) this.segments.update(l => (l ?? []).filter(x => x.id !== s.id)); this.loadOverview(); },
      error: e => this.toast.error(e?.error?.message || 'Could not update it')
    });
  }
  private patchLocal(id: number, p: Partial<ShadowSegment>) { this.segments.update(l => (l ?? []).map(x => x.id === id ? { ...x, ...p } : x)); }

  icon(cat: string) { return CAT_ICON[cat] ?? 'bolt'; }
  catLabel(c: string) { return this.over()?.categories.find(x => x.key === c)?.label ?? c; }
  stepIcon(kind: string) { return ({ navigate: 'open_in_browser', click: 'ads_click', fill: 'keyboard', select: 'arrow_drop_down_circle', check: 'check_box' } as Record<string, string>)[kind] ?? 'circle'; }
  initials(n: string) { return n.split(/\s+/).filter(w => /^[A-Za-z]/.test(w)).slice(0, 2).map(w => w[0].toUpperCase()).join(''); }
}
