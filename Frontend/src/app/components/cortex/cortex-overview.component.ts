import { Component, OnInit, computed, inject, signal } from '@angular/core';
import { CommonModule } from '@angular/common';
import { Router, RouterLink } from '@angular/router';
import { MatIconModule } from '@angular/material/icon';
import { MatButtonModule } from '@angular/material/button';
import { MatTooltipModule } from '@angular/material/tooltip';
import { EmptyStateComponent } from '../../ui/empty-state/empty-state.component';
import { SkeletonRowsComponent } from '../../ui/skeleton-rows/skeleton-rows.component';
import { CORTEX_TERMS, CortexDataService, CortexOverview } from './cortex-data.service';
import { CxBarComponent, CxDefineComponent, CxGapCardComponent, CxScoreComponent, ownerText } from './cortex-kit';

/** Cortex › Overview: four scores, the top five gaps, the company processes and runs. No map here. */
@Component({
  selector: 'app-cortex-overview',
  standalone: true,
  imports: [CommonModule, RouterLink, MatIconModule, MatButtonModule, MatTooltipModule, EmptyStateComponent, SkeletonRowsComponent,
    CxScoreComponent, CxGapCardComponent, CxBarComponent, CxDefineComponent],
  template: `
    @if (error()) {
      <app-empty-state icon="cloud_off" title="Cortex couldn't load" [message]="error()!"><button mat-flat-button color="primary" (click)="load()">Try again</button></app-empty-state>
    } @else if (!data()) {
      <app-skeleton-rows [rows]="6" [avatar]="false"></app-skeleton-rows>
    } @else {
      @let d = data()!;
      <section class="scores" aria-label="Scores">
        @for (s of d.scores; track s.key) {
          <app-cx-score [label]="s.label" [icon]="scoreIcon(s.key)" [value]="s.value" [previous]="s.previous" [detail]="s.count + ' of ' + s.of + ' ' + s.unit" [definition]="s.definition"></app-cx-score>
        }
      </section>

      <div class="cols">
        <section class="card">
          <header><h3>Top 5 gaps</h3><small>{{ d.openGaps }} open</small><span class="spacer"></span><a mat-button routerLink="/cortex/lists">See all</a></header>
          <div class="gaps">
            @for (g of d.topGaps; track g.key) { <app-cx-gap [gap]="g"></app-cx-gap> }
            @empty { <app-empty-state icon="task_alt" title="No open gaps" message="Everything Cortex found is closed." [compact]="true"></app-empty-state> }
          </div>
        </section>

        <section class="card">
          <header><h3>Processes</h3><app-cx-define term="% automatic" [text]="terms['processPct']"></app-cx-define><span class="spacer"></span><a mat-button routerLink="/cortex/map">Open the map</a></header>
          <ul class="procs">
            @for (p of processes(); track p.key) {
              <li class="click" (click)="follow(p.slug)" (keydown.enter)="follow(p.slug)" tabindex="0" role="link" [attr.aria-label]="'Follow ' + p.label + ' on the map'">
                <mat-icon [style.color]="p.color">{{ p.icon }}</mat-icon>
                <div class="t"><b>{{ p.label }}</b><small>{{ p.auto }} of {{ p.steps }} steps automatic · {{ p.owner ? 'Owner: ' + owner(p.owner) : 'No owner yet' }}</small></div>
                <app-cx-bar [pct]="p.pct"></app-cx-bar>
                <mat-icon class="go" matTooltip="Follow it on the map">route</mat-icon>
              </li>
            }
          </ul>
        </section>
      </div>

      <section class="runs" aria-label="Flow runs">
        <div><b>{{ d.runs.live }}</b><span>runs live now</span></div>
        <div><b>{{ d.runs.done30 }}</b><span>done in 30 days</span></div>
        <div [class.bad]="d.runs.failed30"><b>{{ d.runs.failed30 }}</b><span>failed in 30 days</span></div>
        <span class="spacer"></span>
        <a mat-stroked-button routerLink="/flows"><mat-icon>account_tree</mat-icon>Open Flows</a>
        <a mat-flat-button color="primary" routerLink="/cortex/map"><mat-icon>hub</mat-icon>Open the map</a>
      </section>
    }
  `,
  styles: [`
    :host { display: grid; gap: 16px; padding-top: 16px; }
    .scores { display: grid; grid-template-columns: repeat(4, minmax(0, 1fr)); gap: 12px; }
    @media (max-width: 1000px) { .scores { grid-template-columns: repeat(2, minmax(0, 1fr)); } }
    @media (max-width: 520px) { .scores { grid-template-columns: 1fr; } }
    .cols { display: grid; grid-template-columns: minmax(0, 1fr) minmax(0, 1fr); gap: 16px; align-items: start; }
    @media (max-width: 1000px) { .cols { grid-template-columns: 1fr; } }
    .card { padding: 14px 16px; border-radius: var(--radius-card, 12px); background: var(--color-surface); border: 1px solid var(--color-line); box-shadow: var(--shadow-card); }
    .card header { display: flex; align-items: center; gap: 8px; margin-bottom: 10px; h3 { margin: 0; font-size: 15px; } small { color: var(--color-text-3); } }
    .spacer { flex: 1; }
    .gaps { display: grid; gap: 6px; }
    .procs { list-style: none; margin: 0; padding: 0; display: grid; }
    .procs li { display: flex; align-items: center; gap: 10px; padding: 9px 6px; border-top: 1px solid var(--color-line); border-radius: 8px; &:first-child { border-top: 0; } }
    .procs li.click { cursor: pointer; &:hover, &:focus-visible { background: var(--color-surface-2); outline: none; } }
    .procs .go { color: var(--color-text-3); font-size: 20px; width: 20px; height: 20px; flex: none; }
    .procs .t { flex: 1; min-width: 0; display: grid; b { font-size: 13.5px; } small { font-size: var(--text-xs); color: var(--color-text-3); overflow: hidden; text-overflow: ellipsis; white-space: nowrap; } }
    .procs app-cx-bar { width: 150px; flex: none; }
    @media (max-width: 520px) { .procs app-cx-bar { width: 90px; min-width: 90px; } }
    .runs { display: flex; flex-wrap: wrap; align-items: center; gap: 10px 22px; padding: 12px 16px; border-radius: var(--radius-card, 12px); background: var(--color-surface); border: 1px solid var(--color-line);
      div { display: flex; align-items: baseline; gap: 6px; } b { font-size: 20px; font-variant-numeric: tabular-nums; } span { font-size: 13px; color: var(--color-text-2); }
      .bad b { color: #b91c1c; } a mat-icon { margin-right: 4px; } }
  `]
})
export class CortexOverviewComponent implements OnInit {
  private api = inject(CortexDataService);
  private router = inject(Router);
  /** A process row opens the map with that process traced (a process page comes in Phase 2). */
  follow(slug: string) { this.router.navigate(['/cortex/map'], { queryParams: { process: slug } }); }
  readonly terms = CORTEX_TERMS;
  data = signal<CortexOverview | null>(null);
  error = signal<string | null>(null);
  owner = ownerText;
  scoreIcon(k: string) { return ({ departments: 'groups', people: 'person', handoffs: 'bolt', gaps: 'task_alt' } as Record<string, string>)[k] ?? 'insights'; }
  processes = computed(() => this.api.processes(this.data()?.moduleOwners ?? {}).sort((a, b) => a.pct - b.pct));

  ngOnInit() { this.load(); }
  load() {
    this.error.set(null);
    this.api.overview().subscribe({
      next: d => this.data.set(d),
      error: e => this.error.set(e?.status === 403 ? 'Cortex is for admins and directors.' : (e?.error?.message ?? 'Please try again in a moment.'))
    });
  }
}
