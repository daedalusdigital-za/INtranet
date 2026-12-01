import { Component, Input, OnInit, computed, inject, signal } from '@angular/core';
import { DatePipe } from '@angular/common';
import { HttpClient } from '@angular/common/http';
import { RouterLink } from '@angular/router';
import { MatButtonModule } from '@angular/material/button';
import { MatIconModule } from '@angular/material/icon';
import { MatProgressSpinnerModule } from '@angular/material/progress-spinner';
import { environment } from '../../../environments/environment';

type Status = 'ok' | 'warn' | 'fail' | 'info';
interface HealthItem { group: string; name: string; status: Status; detail: string; ms?: number | null; target?: string | null; }
interface IntegrityItem { module: string; title: string; status: Status; count: number; detail: string; why: string; samples: string[]; link?: string | null; }

/**
 * Admin settings › Health check (mode "health") and › Data integrity (mode "integrity").
 * Both run on demand against /api/system-health and only read data.
 */
@Component({
  selector: 'app-system-checks',
  standalone: true,
  imports: [DatePipe, RouterLink, MatButtonModule, MatIconModule, MatProgressSpinnerModule],
  template: `
    <div class="sc-bar">
      <div class="sc-sum" role="status">
        @if (loading()) { <mat-spinner diameter="18"></mat-spinner><span>{{ mode === 'health' ? 'Checking every service…' : 'Checking the data in every module…' }}</span> }
        @else if (error()) { <span class="pill fail"><mat-icon>error</mat-icon>{{ error() }}</span> }
        @else {
          <span class="pill fail" [class.zero]="!counts().fail"><mat-icon>cancel</mat-icon>{{ counts().fail }} {{ mode === 'health' ? 'down' : 'wrong' }}</span>
          <span class="pill warn" [class.zero]="!counts().warn"><mat-icon>error_outline</mat-icon>{{ counts().warn }} to look at</span>
          <span class="pill ok"><mat-icon>check_circle</mat-icon>{{ counts().ok }} fine</span>
          @if (checkedAt()) { <small class="when">Checked {{ checkedAt() | date:'d MMM HH:mm:ss' }}</small> }
        }
      </div>
      <span class="sp"></span>
      @if (mode === 'integrity') {
        <div class="seg" role="group" aria-label="Show">
          <button type="button" [class.on]="problemsOnly()" (click)="problemsOnly.set(true)">Problems</button>
          <button type="button" [class.on]="!problemsOnly()" (click)="problemsOnly.set(false)">All checks</button>
        </div>
      }
      <button mat-stroked-button (click)="run()" [disabled]="loading()"><mat-icon>refresh</mat-icon> Run again</button>
    </div>

    @if (mode === 'health') {
      @for (g of healthGroups(); track g.name) {
        <section class="sc-group">
          <h3>{{ g.name }}</h3>
          <table class="sc-table">
            <tbody>
              @for (i of g.items; track i.name) {
                <tr [class]="'st-' + i.status">
                  <td class="ic"><mat-icon [attr.aria-label]="label(i.status)">{{ icon(i.status) }}</mat-icon></td>
                  <td class="nm"><b>{{ i.name }}</b>@if (i.target) { <small>{{ i.target }}</small> }</td>
                  <td class="dt">{{ i.detail }}</td>
                  <td class="ms">{{ i.ms != null ? i.ms + ' ms' : '' }}</td>
                </tr>
              }
            </tbody>
          </table>
        </section>
      }
    } @else {
      @for (g of integrityGroups(); track g.name) {
        <section class="sc-group">
          <h3>{{ g.name }}</h3>
          @for (i of g.items; track i.title) {
            <details class="ic-card" [class]="'ic-card st-' + i.status" [open]="i.status === 'fail'">
              <summary>
                <mat-icon [attr.aria-label]="label(i.status)">{{ icon(i.status) }}</mat-icon>
                <span class="t"><b>{{ i.title }}</b><span>{{ i.detail }}</span></span>
                @if (i.status !== 'ok' && i.count > 0) { <span class="n">{{ i.count }}</span> }
              </summary>
              <div class="body">
                @if (i.why) { <p class="why"><mat-icon>info</mat-icon>{{ i.why }}</p> }
                @if (i.samples.length) {
                  <ul class="samples">@for (s of i.samples; track $index) { <li>{{ s }}</li> }</ul>
                }
                @if (i.link) { <a mat-stroked-button [routerLink]="path(i.link)" [queryParams]="query(i.link)"><mat-icon>open_in_new</mat-icon> Open where to fix it</a> }
              </div>
            </details>
          }
        </section>
      } @empty {
        @if (!loading() && !error()) { <p class="all-good"><mat-icon>verified</mat-icon> Every check passed.</p> }
      }
    }
  `,
  styles: [`
    :host { display: block; }
    .sc-bar { display: flex; flex-wrap: wrap; align-items: center; gap: 10px; margin-bottom: var(--space-4); }
    .sc-sum { display: flex; flex-wrap: wrap; align-items: center; gap: 8px; }
    .sp { flex: 1; }
    .when { color: var(--color-text-3); }
    .pill { display: inline-flex; align-items: center; gap: 4px; padding: 3px 10px; border-radius: 999px; font-weight: 600; font-size: var(--text-sm);
      mat-icon { font-size: 16px; width: 16px; height: 16px; }
      &.ok { background: var(--color-ok-soft); color: var(--color-ok); }
      &.warn { background: var(--color-warn-soft); color: var(--color-warn); }
      &.fail { background: var(--color-danger-soft); color: var(--color-danger); }
      &.zero { background: var(--color-surface-2); color: var(--color-text-3); } }
    .seg { display: inline-flex; border: 1px solid var(--color-line); border-radius: 999px; padding: 2px;
      button { border: 0; background: transparent; font: inherit; font-size: var(--text-sm); padding: 4px 12px; border-radius: 999px; cursor: pointer; color: var(--color-text-2);
        &.on { background: var(--color-primary); color: var(--color-on-primary); } } }
    .sc-group { margin-bottom: var(--space-4); h3 { margin: 0 0 6px; font-size: var(--text-md); color: var(--color-text-2); } }
    .sc-table { width: 100%; border-collapse: collapse; background: var(--color-surface); border: 1px solid var(--color-line); border-radius: var(--radius-md); overflow: hidden; font-size: var(--text-sm);
      td { padding: 8px 10px; border-bottom: 1px solid var(--color-line); vertical-align: middle; }
      tr:last-child td { border-bottom: 0; }
      .ic { width: 28px; } .nm { width: 30%; b { display: block; } small { color: var(--color-text-3); word-break: break-all; } }
      .dt { color: var(--color-text-2); } .ms { width: 80px; text-align: right; color: var(--color-text-3); white-space: nowrap; } }
    .st-ok mat-icon { color: var(--color-ok); } .st-warn mat-icon { color: var(--color-warn); } .st-fail mat-icon { color: var(--color-danger); } .st-info mat-icon { color: var(--color-text-3); }
    .ic-card { background: var(--color-surface); border: 1px solid var(--color-line); border-left: 4px solid var(--color-line-strong); border-radius: var(--radius-md); margin-bottom: 6px;
      &.st-warn { border-left-color: var(--color-warn); } &.st-fail { border-left-color: var(--color-danger); } &.st-ok { border-left-color: var(--color-ok); }
      summary { display: flex; align-items: flex-start; gap: 10px; padding: 10px 12px; cursor: pointer; list-style: none; &::-webkit-details-marker { display: none; }
        .t { flex: 1; display: flex; flex-direction: column; gap: 2px; span { color: var(--color-text-2); font-size: var(--text-sm); } }
        .n { min-width: 28px; padding: 0 8px; border-radius: 999px; background: var(--color-surface-2); font-weight: 700; text-align: center; } }
      .body { padding: 0 12px 12px 46px; display: grid; gap: 8px; }
      .why { display: flex; gap: 6px; margin: 0; color: var(--color-text-2); font-size: var(--text-sm); mat-icon { font-size: 18px; width: 18px; height: 18px; color: var(--color-text-3); flex: none; } }
      .samples { margin: 0; padding-left: 18px; font-size: var(--text-sm); color: var(--color-text-2); columns: 2 280px; } }
    .all-good { display: flex; align-items: center; gap: 8px; color: var(--color-ok); font-weight: 600; }
  `]
})
export class SystemChecksComponent implements OnInit {
  @Input() mode: 'health' | 'integrity' = 'health';
  private readonly http = inject(HttpClient);

  readonly loading = signal(false);
  readonly error = signal<string | null>(null);
  readonly checkedAt = signal<string | null>(null);
  readonly health = signal<HealthItem[]>([]);
  readonly integrity = signal<IntegrityItem[]>([]);
  readonly problemsOnly = signal(true);

  private readonly rank: Record<Status, number> = { fail: 0, warn: 1, info: 2, ok: 3 };

  readonly counts = computed(() => {
    const list: { status: Status }[] = this.mode === 'health' ? this.health() : this.integrity();
    return { fail: list.filter(i => i.status === 'fail').length, warn: list.filter(i => i.status === 'warn').length, ok: list.filter(i => i.status === 'ok').length };
  });

  readonly healthGroups = computed(() => this.group(this.health(), i => i.group, ['Containers', 'Modules', 'Storage', 'External']));
  readonly integrityGroups = computed(() => {
    const items = this.integrity().filter(i => !this.problemsOnly() || i.status === 'warn' || i.status === 'fail');
    return this.group(items, i => i.module, ['Feeds', 'Logistics', 'Finance', 'Stock', 'Sales', 'Tenders', 'People', 'Support', 'Customers', 'Checks']);
  });

  ngOnInit(): void { this.run(); }

  run(): void {
    this.loading.set(true); this.error.set(null);
    this.http.get<{ checkedAt: string; items: any[] }>(`${environment.apiUrl}/system-health/${this.mode}`).subscribe({
      next: r => {
        this.checkedAt.set(r.checkedAt + (r.checkedAt.endsWith('Z') ? '' : 'Z'));
        if (this.mode === 'health') this.health.set(r.items); else this.integrity.set(r.items);
        this.loading.set(false);
      },
      error: e => { this.error.set(e?.status === 403 ? 'Admins only' : 'Could not run the checks'); this.loading.set(false); }
    });
  }

  private group<T extends { status: Status }>(items: T[], key: (i: T) => string, order: string[]): { name: string; items: T[] }[] {
    const map = new Map<string, T[]>();
    for (const i of items) map.set(key(i), [...(map.get(key(i)) ?? []), i]);
    return [...map.entries()]
      .sort((a, b) => (order.indexOf(a[0]) + 100) % 100 - (order.indexOf(b[0]) + 100) % 100)
      .map(([name, list]) => ({ name, items: [...list].sort((x, y) => this.rank[x.status] - this.rank[y.status]) }));
  }

  icon(s: Status): string { return s === 'ok' ? 'check_circle' : s === 'warn' ? 'error_outline' : s === 'fail' ? 'cancel' : 'info'; }
  label(s: Status): string { return s === 'ok' ? 'Fine' : s === 'warn' ? 'Needs a look' : s === 'fail' ? 'Problem' : 'Information'; }
  path(link: string): string { return link.split('?')[0]; }
  query(link: string): Record<string, string> {
    const q = link.split('?')[1]; if (!q) return {};
    return Object.fromEntries(q.split('&').map(p => p.split('=').map(decodeURIComponent) as [string, string]));
  }
}
