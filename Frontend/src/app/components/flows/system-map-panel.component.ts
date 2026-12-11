import { Component, OnInit, computed, inject, signal } from '@angular/core';
import { CommonModule } from '@angular/common';
import { FormsModule } from '@angular/forms';
import { HttpClient } from '@angular/common/http';
import { MatIconModule } from '@angular/material/icon';
import { MatButtonModule } from '@angular/material/button';
import { MatTooltipModule } from '@angular/material/tooltip';
import { Subject, debounceTime, distinctUntilChanged, switchMap, of, catchError } from 'rxjs';
import { environment } from '../../../environments/environment';
import { TaskRecorderService } from '../../services/task-recorder.service';
import { EmptyStateComponent } from '../../ui/empty-state/empty-state.component';
import { SkeletonRowsComponent } from '../../ui/skeleton-rows/skeleton-rows.component';
import { CxProgressComponent } from '../cortex/cortex-kit';

interface MapPageRow { key: string; route: string; label: string; summary?: string; parent?: string; adminOnly?: boolean; dynamic?: boolean; controls: number; named: number; dialogs: number; }
interface MapModuleRow { key: string; label: string; icon: string; pages: MapPageRow[]; }
interface MapOverview {
  available: boolean; generatedAt?: string; modules: MapModuleRow[];
  counts?: { pages: number; controls: number; named: number; dialogs: number; recordingIssues: number };
  needsName?: { key: string; label: string; kind: string; page: string; pageLabel: string; route: string; recordings: number; wellyOnPage: number; component?: string; file?: string; line?: number }[];
  byModule?: { key: string; label: string; controls: number; named: number }[];
  target?: number;
}
interface MapControlRow { key: string; kind: string; label: string; icon?: string; welly?: string; guard?: string; dialog?: string; component?: string; file?: string; line?: number; usedBy?: string[]; }
interface MapPageDetail {
  page: { key: string; route: string; label: string; summary?: string; module?: string; permission?: string; adminOnly?: boolean; dynamic?: boolean; component?: string; file?: string };
  sections: { key: string; label: string; route: string; controls: number }[];
  parent?: { key: string; label: string; route: string } | null;
  controls: MapControlRow[];
  usedBy: { key: string; type: string; label: string; summary?: string; on: string[] }[];
}
interface MapHit { path: string; score: number; page: { key: string; route: string; label: string; dynamic?: boolean }; control?: { key: string; kind: string; label: string; welly?: string; guard?: string } | null; dialog?: { key: string; label: string } | null; }

const KIND_LABEL: Record<string, string> = {
  button: 'Buttons', menu: 'Menu items', link: 'Links', field: 'Fields', select: 'Dropdowns', date: 'Date fields', textarea: 'Text boxes',
  checkbox: 'Tick boxes', switch: 'Switches', radio: 'Options', tab: 'Tabs', upload: 'File pickers', control: 'Other',
};
const KIND_ORDER = ['tab', 'button', 'menu', 'upload', 'field', 'select', 'date', 'textarea', 'checkbox', 'switch', 'radio', 'link', 'control'];

/**
 * Cortex › System map: every page in the intranet and the buttons, fields, tabs and dialogs on it, generated from the code
 * on each release. Staff drill from a module into a page; Welly reads the same map to answer "where do I …?".
 */
@Component({
  selector: 'app-system-map-panel',
  standalone: true,
  imports: [CommonModule, FormsModule, MatIconModule, MatButtonModule, MatTooltipModule, EmptyStateComponent, SkeletonRowsComponent, CxProgressComponent],
  template: `
    @if (loading()) {
      <app-skeleton-rows [rows]="6" [avatar]="false"></app-skeleton-rows>
    } @else if (!overview()?.available) {
      <app-empty-state icon="map" title="The system map isn't loaded yet"
        message="It's generated from the code when the intranet is built. Once it's there, every page and button shows up here."></app-empty-state>
    } @else {
      <div class="sm-head">
        <div class="sm-stats">
          <div><b>{{ overview()!.counts!.pages }}</b><span>pages</span></div>
          <div><b>{{ overview()!.counts!.controls | number }}</b><span>buttons, fields and tabs</span></div>
          <div><b>{{ overview()!.counts!.dialogs }}</b><span>dialogs</span></div>
          <div [class.warn]="namedPct() < 20"><b>{{ overview()!.counts!.named }}</b><span>with a fixed name ({{ namedPct() }}%)</span></div>
          @if (overview()!.counts!.recordingIssues) {
            <div class="warn"><b>{{ overview()!.counts!.recordingIssues }}</b><span>recorded task{{ overview()!.counts!.recordingIssues === 1 ? '' : 's' }} may break</span></div>
          }
        </div>
        <div class="sm-right">
          <small class="sm-gen">Generated from the code {{ overview()!.generatedAt | date:'d MMM y, HH:mm' }}</small>
          <label class="sm-dev"><input type="checkbox" [checked]="dev()" (change)="setDev($any($event.target).checked)" />Developer details</label>
        </div>
      </div>

      <div class="sm-names">
        <details class="sm-box" open>
          <summary><mat-icon>push_pin</mat-icon><b>Fixed names</b><small>so recordings and Welly keep finding a button when its words change</small></summary>
          <div class="sm-prog">
            <app-cx-progress label="All of the intranet" [value]="overview()!.counts!.named" [of]="overview()!.counts!.controls" [target]="overview()!.target ?? 60"></app-cx-progress>
            @for (m of modulesByNeed(); track m.key) {
              <app-cx-progress [label]="m.label" [value]="m.named" [of]="m.controls" [target]="overview()!.target ?? 60"></app-cx-progress>
            }
          </div>
        </details>
        <details class="sm-box" open>
          <summary><mat-icon>priority_high</mat-icon><b>Needs a fixed name</b><small>controls recorded tasks use first, then those on pages where Welly works most</small></summary>
          <ul class="sm-need">
            @for (n of overview()!.needsName ?? []; track n.key) {
              <li class="click" (click)="openPage(n.page)" (keydown.enter)="openPage(n.page)" tabindex="0" role="link">
                <mat-icon class="k">{{ kindIcon(n.kind) }}</mat-icon>
                <div class="t"><span>{{ n.label }}</span><small>{{ n.pageLabel }}@if (n.recordings) { · used by {{ n.recordings }} recorded task{{ n.recordings === 1 ? '' : 's' }} }@if (n.wellyOnPage) { · Welly works on this page }@if (dev() && n.file) { · <code>{{ n.file }}:{{ n.line }}</code> }</small></div>
                <mat-icon class="chev">chevron_right</mat-icon>
              </li>
            } @empty { <li class="none">Every control that Welly or a recording uses has a fixed name.</li> }
          </ul>
        </details>
      </div>

      <div class="sm-search">
        <mat-icon>search</mat-icon>
        <input type="search" [ngModel]="query()" (ngModelChange)="onQuery($event)" placeholder="Where is… e.g. upload a POD, approve a payment, add a vehicle" aria-label="Search the system map" />
      </div>
      @if (query().trim().length >= 2) {
        <div class="sm-hits">
          @for (g of hitGroups(); track g.page.key) {
            <div class="sm-group">
              <div class="sm-ghead"><mat-icon>web</mat-icon><b>{{ g.pageLabel }}</b><span class="spacer"></span><button mat-button (click)="openPage(g.page.key)">See the page</button></div>
              @for (h of g.hits; track h.path) {
                <div class="sm-hit">
                  <mat-icon>{{ h.control ? kindIcon(h.control.kind) : 'open_in_browser' }}</mat-icon>
                  <div class="t"><b>{{ h.control ? h.control.label : 'The page itself' }}</b>@if (h.dialog) { <small>in the “{{ h.dialog.label }}” dialog</small> }@if (h.control?.guard) { <small>only shown to some people</small> }</div>
                  <button mat-stroked-button (click)="showMe(h)" [disabled]="h.page.dynamic"
                          [matTooltip]="h.page.dynamic ? 'This page opens from a list' : 'Welly opens the page and highlights it'"><mat-icon>near_me</mat-icon>Show me</button>
                </div>
              }
            </div>
          } @empty {
            <p class="sm-none">Nothing in the map matches that. Try other words, like the button's name.</p>
          }
          @if (weakCount() && !showWeak()) { <button mat-button class="sm-more" (click)="showWeak.set(true)">More ({{ weakCount() }} weaker matches)</button> }
        </div>
      }

      <div class="sm-body">
        <nav class="sm-tree" aria-label="Pages">
          @for (m of overview()!.modules; track m.key) {
            <button class="sm-mod" (click)="toggle(m.key)" [attr.aria-expanded]="open().has(m.key)">
              <mat-icon>{{ open().has(m.key) ? 'expand_more' : 'chevron_right' }}</mat-icon>
              <mat-icon class="mi">{{ m.icon }}</mat-icon><span>{{ m.label }}</span><small>{{ m.pages.length }}</small>
            </button>
            @if (open().has(m.key)) {
              @for (p of m.pages; track p.key) {
                <button class="sm-page" [class.sub]="!!p.parent" [class.active]="detail()?.page?.key === p.key" (click)="openPage(p.key)">
                  <span>{{ shortLabel(p.label) }}</span>
                  <small>{{ p.controls }}@if (p.named) { · <mat-icon class="tiny" matTooltip="Controls with a fixed name">push_pin</mat-icon>{{ p.named }} }</small>
                </button>
              }
            }
          }
        </nav>

        <section class="sm-detail">
          @if (pageLoading()) {
            <app-skeleton-rows [rows]="5" [avatar]="false"></app-skeleton-rows>
          } @else { @if (detail(); as d) {
            <header>
              <div>
                <h3>{{ d.page.label }}</h3>
                <code>{{ d.page.route }}</code>
                @if (d.page.summary) { <p>{{ d.page.summary }}</p> }
                <p class="meta">
                  @if (d.page.permission) { <span><mat-icon>lock</mat-icon>Needs the {{ d.page.permission }} module</span> } @else { <span><mat-icon>public</mat-icon>Anyone signed in</span> }
                  @if (d.page.adminOnly) { <span><mat-icon>admin_panel_settings</mat-icon>Admins only</span> }
                  @if (dev()) { <span><mat-icon>code</mat-icon>{{ d.page.component }}@if (d.page.file) { · {{ d.page.file }} }</span> }
                </p>
              </div>
              <button mat-flat-button color="primary" (click)="showPage(d)" [disabled]="d.page.dynamic"><mat-icon>open_in_browser</mat-icon>Open page</button>
            </header>

            @if (d.parent) { <p class="sm-crumb"><mat-icon>subdirectory_arrow_right</mat-icon>Part of <a (click)="openPage(d.parent.key)">{{ d.parent.label }}</a></p> }
            @if (d.sections.length) {
              <div class="sm-chips"><b>Sub-pages</b>
                @for (s of d.sections; track s.key) { <button class="chip" (click)="openPage(s.key)">{{ shortLabel(s.label) }} <small>{{ s.controls }}</small></button> }
              </div>
            }
            @if (d.usedBy.length) {
              <div class="sm-chips"><b>Welly here</b>
                @for (u of d.usedBy; track u.key) { <span class="chip welly" [matTooltip]="u.summary || ''"><mat-icon>{{ usedIcon(u.type) }}</mat-icon>{{ u.label }}</span> }
              </div>
            }

            @for (g of groups(); track g.kind) {
              <h4>{{ g.title }} <small>{{ g.items.length }}</small></h4>
              <ul class="sm-ctls">
                @for (c of g.items; track c.key) { <ng-container *ngTemplateOutlet="ctl; context: { $implicit: c }"></ng-container> }
              </ul>
            }
            @for (dl of dialogs(); track dl.dialog.key) {
              <h4><mat-icon>web_asset</mat-icon>{{ dl.dialog.label }} <small>dialog · {{ dl.items.length }}</small></h4>
              <ul class="sm-ctls in-dialog">
                @for (c of dl.items; track c.key) { <ng-container *ngTemplateOutlet="ctl; context: { $implicit: c }"></ng-container> }
                @if (!dl.items.length) { <li class="none">No buttons or fields found in it.</li> }
              </ul>
            }
            @if (!d.controls.length) { <p class="sm-none">No buttons or fields found on this page itself. Its sub-pages hold them.</p> }

            <ng-template #ctl let-c>
              <li>
                <mat-icon class="k">{{ kindIcon(c.kind) }}</mat-icon>
                <div class="t">
                  <span>{{ c.label }}</span>
                  <small>
                    @if (c.welly) { <span class="fixed" matTooltip="Fixed name: recordings and Welly find it even if the label changes"><mat-icon>push_pin</mat-icon>{{ c.welly }}</span> }
                    @else { <span class="nofix">no fixed name</span> }
                    @if (c.guard) { · <span matTooltip="{{ c.guard }}">only shown to some people</span> }
                    @if (c.usedBy?.length) { · <span class="used">used by {{ c.usedBy.length }} Welly task{{ c.usedBy.length === 1 ? '' : 's' }}</span> }
                    @if (dev() && c.file) { · <code>{{ c.file }}:{{ c.line }}</code> }
                  </small>
                </div>
                <button mat-icon-button (click)="showControl(d, c)" [disabled]="d.page.dynamic || c.kind === 'dialog'" matTooltip="Show me" aria-label="Show me"><mat-icon>near_me</mat-icon></button>
              </li>
            </ng-template>
          } @else {
            <app-empty-state icon="touch_app" title="Pick a page" message="Open a module on the left and pick a page to see every button, field, tab and dialog on it." [compact]="true"></app-empty-state>
          } }
        </section>
      </div>
    }
  `,
  styles: [`
    :host { display: block; }
    .sm-head { display: flex; flex-wrap: wrap; align-items: flex-end; justify-content: space-between; gap: 10px; margin-bottom: 12px; }
    .sm-stats { display: flex; flex-wrap: wrap; gap: 10px; }
    .sm-stats > div { padding: 8px 14px; border: 1px solid var(--color-line); border-radius: 12px; background: var(--color-surface); display: grid; }
    .sm-stats b { font-size: 20px; line-height: 1.2; }
    .sm-stats span { font-size: var(--text-xs); color: var(--color-text-3); }
    .sm-stats .warn { border-color: #f59e0b; } .sm-stats .warn b { color: #b45309; }
    .sm-gen { color: var(--color-text-3); font-size: var(--text-xs); }
    .sm-right { display: grid; justify-items: end; gap: 4px; }
    .sm-dev { display: inline-flex; align-items: center; gap: 6px; font-size: var(--text-xs); color: var(--color-text-2); cursor: pointer; }
    .sm-names { display: grid; grid-template-columns: minmax(0, 1fr) minmax(0, 1fr); gap: 12px; margin-bottom: 12px; }
    @media (max-width: 1000px) { .sm-names { grid-template-columns: 1fr; } }
    .sm-box { border: 1px solid var(--color-line); border-radius: 12px; background: var(--color-surface); padding: 4px 14px 10px; }
    .sm-box summary { display: flex; align-items: center; gap: 6px; padding: 8px 0; cursor: pointer; list-style: none; flex-wrap: wrap;
      &::-webkit-details-marker { display: none; } mat-icon { font-size: 18px; width: 18px; height: 18px; color: var(--accent, var(--color-primary)); } small { color: var(--color-text-3); font-size: var(--text-xs); } }
    .sm-prog { display: grid; gap: 10px; max-height: 300px; overflow: auto; padding-right: 4px; }
    .sm-need { list-style: none; margin: 0; padding: 0; display: grid; max-height: 300px; overflow: auto;
      li { display: flex; align-items: center; gap: 8px; padding: 4px 0; border-top: 1px solid var(--color-line); &:first-child { border-top: 0; } }
      li.none { color: var(--color-text-3); font-size: 13px; }
      li.click { cursor: pointer; border-radius: 6px; &:hover, &:focus-visible { background: var(--color-surface-2); outline: none; } }
      .chev { color: var(--color-text-3); font-size: 18px; width: 18px; height: 18px; }
      .k { font-size: 18px; width: 18px; height: 18px; color: var(--color-text-3); flex: none; }
      .t { flex: 1; min-width: 0; display: grid; font-size: 13px; span { overflow: hidden; text-overflow: ellipsis; white-space: nowrap; } small { color: var(--color-text-3); font-size: var(--text-xs); } } }
    code { font-size: var(--text-xs); }
    .sm-search { display: flex; align-items: center; gap: 8px; padding: 6px 12px; border: 1px solid var(--color-line); border-radius: 12px; background: var(--color-surface); }
    .sm-search mat-icon { color: var(--color-text-3); }
    .sm-search input { flex: 1; border: 0; outline: 0; background: transparent; font: inherit; font-size: 14px; padding: 6px 0; color: var(--color-text); min-width: 0; }
    .sm-hits { display: grid; gap: 8px; margin: 8px 0 4px; }
    .sm-group { border: 1px solid var(--color-line); border-radius: 12px; background: var(--color-surface); padding: 4px 10px 6px; }
    .sm-ghead { display: flex; align-items: center; gap: 6px; padding: 4px 0; font-size: 13.5px; mat-icon { font-size: 18px; width: 18px; height: 18px; color: var(--color-text-3); } }
    .sm-group .sm-hit { border: 0; border-top: 1px solid var(--color-line); border-radius: 0; padding: 6px 2px; }
    .sm-more { justify-self: start; }
    .spacer { flex: 1; }
    .sm-hit { display: flex; align-items: center; gap: 10px; padding: 8px 10px; border: 1px solid var(--color-line); border-radius: 10px; background: var(--color-surface); flex-wrap: wrap; }
    .sm-hit > mat-icon { color: #db2777; }
    .sm-hit .t { flex: 1; min-width: 200px; display: grid; } .sm-hit small { color: var(--color-text-3); }
    .sm-hit button mat-icon { margin-right: 4px; }
    .sm-none { color: var(--color-text-3); font-size: 13px; margin: 8px 2px; }
    .sm-body { display: grid; grid-template-columns: minmax(220px, 300px) 1fr; gap: 14px; margin-top: 12px; }
    @media (max-width: 860px) { .sm-body { grid-template-columns: 1fr; } .sm-tree { max-height: 320px; } }
    .sm-tree { display: grid; align-content: start; gap: 2px; border: 1px solid var(--color-line); border-radius: 12px; padding: 6px; background: var(--color-surface); max-height: 70vh; overflow: auto; }
    .sm-tree button { display: flex; align-items: center; gap: 6px; border: 0; background: transparent; font: inherit; color: var(--color-text); text-align: left; cursor: pointer; border-radius: 8px; padding: 6px 8px; width: 100%; }
    .sm-tree button:hover { background: var(--color-surface-2); }
    .sm-mod { font-weight: 600; } .sm-mod mat-icon { font-size: 18px; width: 18px; height: 18px; color: var(--color-text-3); } .sm-mod .mi { color: var(--color-text-2); }
    .sm-mod span { flex: 1; } .sm-mod small, .sm-page small { color: var(--color-text-3); font-weight: 400; font-size: var(--text-xs); display: inline-flex; align-items: center; gap: 2px; }
    .sm-page { padding-left: 34px !important; font-size: 13px; } .sm-page.sub { padding-left: 48px !important; }
    .sm-page span { flex: 1; min-width: 0; overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
    .sm-page.active { background: color-mix(in srgb, #db2777 12%, transparent) !important; }
    .tiny { font-size: var(--text-xs); width: 12px; height: 12px; }
    .sm-detail { border: 1px solid var(--color-line); border-radius: 12px; padding: 14px 16px; background: var(--color-surface); min-width: 0; }
    .sm-detail header { display: flex; gap: 12px; justify-content: space-between; align-items: flex-start; flex-wrap: wrap; }
    .sm-detail h3 { margin: 0 0 2px; } .sm-detail code { font-size: var(--text-xs); color: var(--color-text-3); }
    .sm-detail header p { margin: 6px 0 0; font-size: 13px; color: var(--color-text-2); }
    .meta { display: flex; flex-wrap: wrap; gap: 4px 14px; } .meta span { display: inline-flex; align-items: center; gap: 4px; font-size: var(--text-xs); color: var(--color-text-3); }
    .meta mat-icon { font-size: 15px; width: 15px; height: 15px; }
    .sm-crumb { display: flex; align-items: center; gap: 4px; font-size: 13px; color: var(--color-text-3); } .sm-crumb a { cursor: pointer; color: #db2777; }
    .sm-chips { display: flex; flex-wrap: wrap; align-items: center; gap: 6px; margin: 10px 0 0; } .sm-chips b { font-size: var(--text-xs); color: var(--color-text-3); margin-right: 4px; }
    .chip { display: inline-flex; align-items: center; gap: 4px; border: 1px solid var(--color-line); border-radius: 999px; padding: 3px 10px; font: inherit; font-size: var(--text-xs); background: var(--color-surface-2); color: var(--color-text); cursor: pointer; }
    .chip small { color: var(--color-text-3); } .chip.welly { cursor: default; border-color: #f9a8d4; } .chip mat-icon { font-size: 15px; width: 15px; height: 15px; color: #db2777; }
    h4 { display: flex; align-items: center; gap: 6px; margin: 16px 0 6px; font-size: 13.5px; } h4 small { color: var(--color-text-3); font-weight: 400; }
    h4 mat-icon { font-size: 18px; width: 18px; height: 18px; color: var(--color-text-3); }
    .sm-ctls { list-style: none; margin: 0; padding: 0; display: grid; grid-template-columns: repeat(auto-fill, minmax(260px, 1fr)); gap: 4px 10px; }
    .sm-ctls.in-dialog { padding-left: 12px; border-left: 2px solid var(--color-line); }
    .sm-ctls li { display: flex; align-items: center; gap: 8px; padding: 2px 0 2px 4px; border-radius: 8px; }
    .sm-ctls li:hover { background: var(--color-surface-2); } .sm-ctls li.none { color: var(--color-text-3); font-size: var(--text-xs); }
    .sm-ctls .k { font-size: 18px; width: 18px; height: 18px; color: var(--color-text-3); flex: none; }
    .sm-ctls .t { flex: 1; min-width: 0; display: grid; font-size: 13px; } .sm-ctls .t > span { overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
    .sm-ctls small { color: var(--color-text-3); font-size: var(--text-xs); display: flex; flex-wrap: wrap; gap: 0 4px; align-items: center; }
    .fixed { display: inline-flex; align-items: center; gap: 2px; color: #0f766e; } .fixed mat-icon { font-size: var(--text-xs); width: 12px; height: 12px; }
    .nofix { opacity: .8; } .used { color: #db2777; }
  `]
})
export class SystemMapPanelComponent implements OnInit {
  private http = inject(HttpClient);
  private recorder = inject(TaskRecorderService);
  private base = `${environment.apiUrl}/cortex/map`;

  loading = signal(true);
  overview = signal<MapOverview | null>(null);
  open = signal(new Set<string>());
  detail = signal<MapPageDetail | null>(null);
  pageLoading = signal(false);
  query = signal('');
  hits = signal<MapHit[]>([]);
  private query$ = new Subject<string>();

  dev = signal(this.readDev());
  private readDev() { try { return localStorage.getItem('cortex.dev') === '1'; } catch { return false; } }
  setDev(on: boolean) { this.dev.set(on); try { localStorage.setItem('cortex.dev', on ? '1' : '0'); } catch { } }
  /** Modules with the most controls first, so the progress list starts where the work is. */
  modulesByNeed = computed(() => [...(this.overview()?.byModule ?? [])].filter(m => m.controls > 0).sort((a, b) => b.controls - a.controls));
  namedPct = computed(() => { const c = this.overview()?.counts; return c && c.controls ? Math.round((c.named / c.controls) * 100) : 0; });
  groups = computed(() => {
    const d = this.detail(); if (!d) return [];
    const top = d.controls.filter(c => !c.dialog && c.kind !== 'dialog');
    return KIND_ORDER.map(k => ({ kind: k, title: KIND_LABEL[k] ?? k, items: top.filter(c => c.kind === k) })).filter(g => g.items.length);
  });
  dialogs = computed(() => {
    const d = this.detail(); if (!d) return [];
    return d.controls.filter(c => c.kind === 'dialog').map(dialog => ({ dialog, items: d.controls.filter(c => c.dialog === dialog.key && c.kind !== 'dialog') }));
  });

  ngOnInit() {
    this.http.get<MapOverview>(this.base).subscribe({
      next: o => { this.overview.set(o); this.loading.set(false); if (o.modules?.length) this.open.set(new Set([o.modules[0].key])); },
      error: () => { this.overview.set({ available: false, modules: [] }); this.loading.set(false); }
    });
    this.query$.pipe(debounceTime(250), distinctUntilChanged(),
      switchMap(q => q.trim().length < 2 ? of([]) : this.http.get<MapHit[]>(`${this.base}/find`, { params: { q, take: 15 } }).pipe(catchError(() => of([])))))
      .subscribe(h => this.hits.set(h));
  }

  onQuery(q: string) { this.query.set(q); this.showWeak.set(false); this.query$.next(q); }
  /** Matches well below the best one are hidden behind "More". */
  showWeak = signal(false);
  private strongCut = computed(() => (this.hits()[0]?.score ?? 0) * 0.6);
  weakCount = computed(() => this.hits().filter(h => h.score < this.strongCut()).length);
  /** Results grouped by page, best page first. */
  hitGroups = computed(() => {
    const list = this.showWeak() ? this.hits() : this.hits().filter(h => h.score >= this.strongCut());
    const groups: { page: MapHit['page']; pageLabel: string; hits: MapHit[] }[] = [];
    for (const h of list) {
      let g = groups.find(x => x.page.key === h.page.key);
      if (!g) { g = { page: h.page, pageLabel: h.path.split(' › ').slice(0, h.control ? -1 : undefined).filter(p => !p.endsWith('dialog')).join(' › ') || h.page.label, hits: [] }; groups.push(g); }
      g.hits.push(h);
    }
    return groups;
  });
  toggle(key: string) { const s = new Set(this.open()); s.has(key) ? s.delete(key) : s.add(key); this.open.set(s); }
  shortLabel(l: string) { const i = l.lastIndexOf('›'); return i >= 0 ? l.slice(i + 1).trim() : l; }

  openPage(key: string) {
    this.pageLoading.set(true);
    const mod = this.overview()?.modules.find(m => m.pages.some(p => p.key === key));
    if (mod && !this.open().has(mod.key)) this.toggle(mod.key);
    this.http.get<MapPageDetail>(`${this.base}/page`, { params: { key } }).subscribe({
      next: d => { this.detail.set(d); this.pageLoading.set(false); setTimeout(() => document.querySelector('app-system-map-panel .sm-detail')?.scrollIntoView({ behavior: 'smooth', block: 'start' }), 30); },
      error: () => { this.pageLoading.set(false); }
    });
  }

  showMe(h: MapHit) { this.recorder.showMe({ route: h.page.route, pageLabel: h.page.label, dynamic: h.page.dynamic, control: h.control ? { label: h.control.label, welly: h.control.welly, kind: h.control.kind } : null }); }
  showPage(d: MapPageDetail) { this.recorder.showMe({ route: d.page.route, pageLabel: d.page.label, dynamic: d.page.dynamic }); }
  showControl(d: MapPageDetail, c: MapControlRow) { this.recorder.showMe({ route: d.page.route, pageLabel: d.page.label, dynamic: d.page.dynamic, control: { label: c.label, welly: c.welly, kind: c.kind } }); }

  kindIcon(k: string) {
    return ({ button: 'smart_button', menu: 'menu_open', link: 'link', field: 'text_fields', select: 'arrow_drop_down_circle', date: 'event', textarea: 'notes',
      checkbox: 'check_box', switch: 'toggle_on', radio: 'radio_button_checked', tab: 'tab', upload: 'upload_file', dialog: 'web_asset' } as Record<string, string>)[k] ?? 'ads_click';
  }
  usedIcon(t: string) { return ({ action: 'bolt', skill: 'auto_fix_high', recording: 'videocam' } as Record<string, string>)[t] ?? 'smart_toy'; }
}
