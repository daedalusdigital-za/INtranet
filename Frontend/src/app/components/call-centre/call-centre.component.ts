import { Component, DestroyRef, OnInit, computed, inject, signal } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { CommonModule } from '@angular/common';
import { ActivatedRoute, NavigationEnd, Params, Router } from '@angular/router';
import { filter } from 'rxjs';
import { MatTabsModule } from '@angular/material/tabs';
import { MatIconModule } from '@angular/material/icon';
import { MatButtonModule } from '@angular/material/button';
import { MatProgressSpinnerModule } from '@angular/material/progress-spinner';
import { MatTooltipModule } from '@angular/material/tooltip';
import { NavbarComponent } from '../shared/navbar/navbar.component';
import { PageHeaderComponent } from '../../ui/page-header/page-header.component';
import { SubNavComponent } from '../../ui/sub-nav/sub-nav.component';
import { SubPage, toQuery } from '../../ui/sub-pages';
import { companyLogo, companyName } from '../../core/company-logos';
import { CallCentreService, CallCentreFilters, CcAgent, CcMe, CC_COMPANIES, CC_PROVINCES, errText } from '../../services/call-centre.service';
import { MyDayComponent } from './my-day.component';
import { TeamComponent } from './team.component';
import { ClientsComponent } from './clients.component';
import { CatalogueComponent } from './catalogue.component';
import { CommsComponent } from './comms.component';
import { AttendanceComponent } from './attendance.component';
import { LearningComponent } from './learning.component';
import { SettingsComponent } from './settings.component';

export type CallCentreSlug = 'my-day' | 'team' | 'clients' | 'catalogue' | 'comms' | 'people' | 'learning' | 'settings';
interface CcPage extends SubPage<CallCentreSlug> { supervisor?: boolean; }

/** The Call Centre's sub-pages: /call-centre/<slug>, shown as tabs under the page title like Sales and Logistics. */
export const CALL_CENTRE_SECTIONS: readonly CcPage[] = [
  { slug: 'my-day', label: 'My day', icon: 'today', hint: 'Your calls, follow-ups and targets for today' },
  { slug: 'team', label: 'Team', icon: 'leaderboard', hint: 'How each agent is doing this month', supervisor: true },
  { slug: 'clients', label: 'Clients', icon: 'contacts', hint: 'Leads and private customers' },
  { slug: 'catalogue', label: 'Catalogue', icon: 'inventory_2', hint: 'Stock to sell, slow movers first' },
  { slug: 'comms', label: 'Calls & messages', icon: 'forum', hint: 'Calls, emails and WhatsApp' },
  { slug: 'people', label: 'Attendance & leave', icon: 'event_available', hint: 'Who’s in, who’s late, who’s on leave' },
  { slug: 'learning', label: 'Training & knowledge', icon: 'school', hint: 'Training material and answers to common questions' },
  { slug: 'settings', label: 'Settings', icon: 'tune', hint: 'Agents, targets, rules and WhatsApp', supervisor: true },
];

/**
 * Call Centre: private sales of slow-moving stock. Agents have their own clients (cold calling), and their sales come back
 * through the ERP invoice uploads once a client is linked to an ERP customer code. The header filters apply to every tab.
 */
@Component({
  selector: 'app-call-centre',
  standalone: true,
  imports: [CommonModule, MatTabsModule, MatIconModule, MatButtonModule, MatProgressSpinnerModule, MatTooltipModule,
            NavbarComponent, PageHeaderComponent, SubNavComponent, MyDayComponent, TeamComponent, ClientsComponent, CatalogueComponent,
            CommsComponent, AttendanceComponent, LearningComponent, SettingsComponent],
  styleUrls: ['./cc-shared.scss'],
  template: `
    <app-navbar></app-navbar>
    <div class="cc-page">
      <app-page-header class="cc-page-header" [crumbs]="['Operations']" title="Call Centre" [section]="current()?.label"
                       [subtitle]="current()?.hint ?? 'Private sales of slow-moving stock'">
        @if (me(); as m) {
          <div class="cc-filters" role="group" aria-label="Filters">
            <div class="co-seg" role="group" aria-label="Company">
              <button type="button" class="co all" [class.on]="!filters().company" (click)="set({ company: null })">All</button>
              @for (c of companies(); track c) {
                <button type="button" class="co" [class.on]="filters().company === c" (click)="set({ company: c })"
                        [matTooltip]="companyName(c)" [attr.aria-pressed]="filters().company === c">
                  <img [src]="logo(c)" alt="" class="cc-logo" />{{ c }}
                </button>
              }
            </div>
            <select class="cc-select" aria-label="Province" [value]="filters().province ?? ''" (change)="set({ province: $any($event.target).value || null })">
              <option value="">All provinces</option>
              @for (p of provinces; track p) { <option [value]="p">{{ p }}</option> }
            </select>
            @if (m.isSupervisor) {
              <select class="cc-select" aria-label="Agent" [value]="filters().agentId ?? ''" (change)="set({ agentId: +$any($event.target).value || null })">
                <option value="">Everyone</option>
                @for (a of agents(); track a.userId) { <option [value]="a.userId">{{ a.name }}</option> }
              </select>
            }
          </div>
        }
        @if (me()) {
          <app-sub-nav tabs [pages]="pages()" base="/call-centre" [active]="section()" [queries]="pageQueries()"
                       [panel]="ccPanel" label="Call Centre sections"></app-sub-nav>
        }
      </app-page-header>

      <mat-tab-nav-panel #ccPanel>
        @if (loading()) {
          <div class="cc-loading"><mat-spinner diameter="40"></mat-spinner></div>
        } @else if (error()) {
          <div class="cc-card cc-empty"><mat-icon>error_outline</mat-icon>{{ error() }}
            <button mat-flat-button color="primary" (click)="load()">Try again</button></div>
        } @else if (me()) { @let m = me()!;
          @if (!m.isAgent && !m.isSupervisor) {
            <div class="cc-note"><mat-icon>info</mat-icon>You’re not set up as an agent yet. Ask the admin to add you in Call Centre › Settings.</div>
          }
          @switch (section()) {
            @case ('my-day') { <app-cc-my-day [me]="m" [filters]="filters()" (goTab)="goTab($event)"></app-cc-my-day> }
            @case ('team') { <app-cc-team [me]="m" [filters]="filters()"></app-cc-team> }
            @case ('clients') { <app-cc-clients [me]="m" [filters]="filters()" [agents]="agents()" (goTab)="goTab($event)"></app-cc-clients> }
            @case ('catalogue') { <app-cc-catalogue [me]="m" [filters]="filters()"></app-cc-catalogue> }
            @case ('comms') { <app-cc-comms [me]="m" [filters]="filters()" [agents]="agents()" (goTab)="goTab($event)"></app-cc-comms> }
            @case ('people') { <app-cc-attendance [me]="m" [filters]="filters()"></app-cc-attendance> }
            @case ('learning') { <app-cc-learning [me]="m" [filters]="filters()"></app-cc-learning> }
            @case ('settings') { <app-cc-settings [me]="m" (agentsChanged)="loadAgents()"></app-cc-settings> }
          }
        }
      </mat-tab-nav-panel>
    </div>
  `,
  styles: [`
    /* Same frame as Sales, Logistics and Tenders: full width, the shared side padding. */
    .cc-page {
      padding: 28px; padding-top: var(--space-5); padding-inline: var(--space-6);
      min-height: calc(100vh - 64px); max-width: var(--page-max); margin: 0 auto;
    }
    .cc-page-header { display: block; margin-bottom: var(--space-5); }
    .cc-filters { display: flex; align-items: center; gap: var(--space-2); flex-wrap: wrap; justify-content: flex-end; }
    .co-seg { display: inline-flex; align-items: center; gap: 2px; padding: 3px; border-radius: var(--radius-control);
              background: var(--color-surface); box-shadow: var(--shadow-card); }
    .co { display: inline-flex; align-items: center; gap: 8px; height: 44px; padding: 0 12px 0 6px; border: 0; background: none;
          border-radius: calc(var(--radius-control) - 2px); cursor: pointer; font: 600 var(--text-sm) var(--font-body); color: var(--color-text-2); }
    .co:hover { background: var(--color-surface-2); color: var(--color-text); }
    .co.on { background: var(--accent-soft, var(--color-primary-soft)); color: var(--accent, var(--color-primary)); }
    .co:focus-visible { outline: 2px solid var(--color-focus); outline-offset: 1px; }
    .co .cc-logo { width: 34px; height: 34px; }
    .co.all { padding: 0 14px; }
    .cc-filters .cc-select { height: 36px; padding-block: 0; }
    .cc-note { display: flex; align-items: center; gap: var(--space-2); margin-bottom: var(--space-4); padding: var(--space-3) var(--space-4);
               border-radius: var(--radius-card); background: var(--color-primary-soft); color: var(--color-text-2); font-size: var(--text-sm); }
    .cc-note mat-icon { color: var(--color-primary); }
    @media (max-width: 768px) { .cc-page { padding: 16px; } .cc-filters { justify-content: flex-start; } }
  `],
})
export class CallCentreComponent implements OnInit {
  private api = inject(CallCentreService);
  private route = inject(ActivatedRoute);
  private router = inject(Router);
  private destroyRef = inject(DestroyRef);

  readonly provinces = CC_PROVINCES;
  readonly companyName = companyName;
  me = signal<CcMe | null>(null);
  agents = signal<CcAgent[]>([]);
  loading = signal(true);
  error = signal<string | null>(null);
  filters = signal<CallCentreFilters>({});
  section = signal<CallCentreSlug | ''>('');

  pages = computed(() => CALL_CENTRE_SECTIONS.filter(p => !p.supervisor || this.me()?.isSupervisor));
  current = computed(() => this.pages().find(p => p.slug === this.section()));
  companies = computed(() => { const m = this.me(); return m && m.companies.length ? m.companies : CC_COMPANIES; });
  /** Each tab link carries the current filters (and nothing else, so a client or chat left open doesn't follow you). */
  pageQueries = computed(() => {
    const q = this.filterQuery();
    return Object.fromEntries(this.pages().map(p => [p.slug, q])) as Record<string, Params>;
  });

  ngOnInit(): void {
    this.router.events.pipe(filter(e => e instanceof NavigationEnd), takeUntilDestroyed(this.destroyRef)).subscribe(() => this.readAddress());
    this.load();
  }

  load(): void {
    this.loading.set(true); this.error.set(null);
    this.api.me().subscribe({
      next: m => {
        this.me.set(m);
        this.loading.set(false);
        this.readAddress();
        if (m.isSupervisor) this.loadAgents();
      },
      error: e => { this.error.set(errText(e, 'Couldn’t open the Call Centre.')); this.loading.set(false); },
    });
  }

  /** The tab comes from the address (/call-centre/<tab>); old ?tab= links and tabs this person can't see go to their default tab. */
  private readAddress(): void {
    const m = this.me(); if (!m) return;
    const q = this.route.snapshot.queryParamMap;
    const slug = this.route.snapshot.firstChild?.paramMap.get('section') ?? q.get('tab');
    const ok = this.pages().find(p => p.slug === slug);
    if (!ok || !this.route.snapshot.firstChild?.paramMap.get('section')) {
      const to = ok?.slug ?? (m.isSupervisor ? 'team' : 'my-day');
      this.router.navigate(['/call-centre', to], { queryParams: { ...this.route.snapshot.queryParams, tab: null }, replaceUrl: true });
      return;
    }
    this.section.set(ok.slug);
    const f: CallCentreFilters = { company: q.get('company'), province: q.get('province'), agentId: m.isSupervisor ? (Number(q.get('agent')) || null) : null };
    const now = this.filters();
    if ((now.company ?? null) !== f.company || (now.province ?? null) !== f.province || (now.agentId ?? null) !== f.agentId) this.filters.set(f);
  }

  loadAgents(): void { this.api.agents().subscribe({ next: a => this.agents.set(a.filter(x => x.isActive)), error: () => {} }); }

  logo(c: string): string { return companyLogo(c); }

  private filterQuery(): Params {
    const f = this.filters();
    return toQuery({ company: f.company, province: f.province, agent: f.agentId ? String(f.agentId) : null });
  }

  set(patch: Partial<CallCentreFilters>): void {
    this.filters.update(f => ({ ...f, ...patch }));
    const f = this.filters();
    this.router.navigate([], {
      relativeTo: this.route.firstChild ?? this.route, replaceUrl: true, queryParamsHandling: 'merge',
      queryParams: { company: f.company || null, province: f.province || null, agent: f.agentId || null },
    });
  }

  goTab(slug: string): void {
    if (this.pages().some(p => p.slug === slug)) this.router.navigate(['/call-centre', slug], { queryParamsHandling: 'preserve' });
  }
}
