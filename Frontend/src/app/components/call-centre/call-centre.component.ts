import { Component, OnInit, computed, inject, signal } from '@angular/core';
import { CommonModule } from '@angular/common';
import { ActivatedRoute, Router } from '@angular/router';
import { MatTabsModule } from '@angular/material/tabs';
import { MatIconModule } from '@angular/material/icon';
import { MatButtonModule } from '@angular/material/button';
import { MatProgressSpinnerModule } from '@angular/material/progress-spinner';
import { MatTooltipModule } from '@angular/material/tooltip';
import { NavbarComponent } from '../shared/navbar/navbar.component';
import { PageHeaderComponent } from '../../ui/page-header/page-header.component';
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

interface TabDef { key: string; label: string; icon: string; supervisor?: boolean; }
const TABS: TabDef[] = [
  { key: 'my-day', label: 'My day', icon: 'today' },
  { key: 'team', label: 'Team', icon: 'leaderboard', supervisor: true },
  { key: 'clients', label: 'Clients', icon: 'contacts' },
  { key: 'catalogue', label: 'Catalogue', icon: 'inventory_2' },
  { key: 'comms', label: 'Calls & messages', icon: 'forum' },
  { key: 'people', label: 'Attendance & leave', icon: 'event_available' },
  { key: 'learning', label: 'Training & knowledge', icon: 'school' },
  { key: 'settings', label: 'Settings', icon: 'tune', supervisor: true },
];

/**
 * Call Centre: private sales of slow-moving stock. Agents have their own clients (cold calling), and their sales come back
 * through the ERP invoice uploads once a client is linked to an ERP customer code. Left rail = filters every tab reads.
 */
@Component({
  selector: 'app-call-centre',
  standalone: true,
  imports: [CommonModule, MatTabsModule, MatIconModule, MatButtonModule, MatProgressSpinnerModule, MatTooltipModule,
            NavbarComponent, PageHeaderComponent, MyDayComponent, TeamComponent, ClientsComponent, CatalogueComponent,
            CommsComponent, AttendanceComponent, LearningComponent, SettingsComponent],
  styleUrls: ['./cc-shared.scss'],
  template: `
    <app-navbar></app-navbar>
    <div class="cc-page">
      <app-page-header [crumbs]="['Oversight', 'Call Centre']" title="Call Centre" icon="support_agent"
                       [subtitle]="subtitle()"></app-page-header>

      @if (loading()) {
        <div class="cc-loading"><mat-spinner diameter="40"></mat-spinner></div>
      } @else if (error()) {
        <div class="cc-card cc-empty"><mat-icon>error_outline</mat-icon>{{ error() }}
          <button mat-flat-button color="primary" (click)="load()">Try again</button></div>
      } @else if (me()) { @let m = me()!;
        <div class="cc-layout">
          <aside class="cc-rail" aria-label="Filters">
            <div class="rail-title">Company</div>
            <div class="co-list">
              <button class="co" [class.on]="!filters().company" (click)="set({ company: null })">
                <span class="co-all"><mat-icon>apps</mat-icon></span><span>All</span>
              </button>
              @for (c of companies(); track c) {
                <button class="co" [class.on]="filters().company === c" (click)="set({ company: c })" [matTooltip]="companyName(c)" matTooltipPosition="right">
                  <img [src]="logo(c)" alt="" class="cc-logo" /><span>{{ c }}</span>
                </button>
              }
            </div>
            <label class="rail-title" for="cc-prov">Province</label>
            <select id="cc-prov" class="cc-select" [value]="filters().province ?? ''" (change)="set({ province: $any($event.target).value || null })">
              <option value="">All provinces</option>
              @for (p of provinces; track p) { <option [value]="p">{{ p }}</option> }
            </select>
            @if (m.isSupervisor) {
              <label class="rail-title" for="cc-agent">Agent</label>
              <select id="cc-agent" class="cc-select" [value]="filters().agentId ?? ''" (change)="set({ agentId: +$any($event.target).value || null })">
                <option value="">Everyone</option>
                @for (a of agents(); track a.userId) { <option [value]="a.userId">{{ a.name }}</option> }
              </select>
            }
            @if (!m.isAgent && !m.isSupervisor) {
              <p class="cc-muted rail-note">You're not set up as an agent yet. Ask the admin to add you in Settings.</p>
            }
          </aside>

          <main class="cc-main">
            <mat-tab-group [selectedIndex]="tabIndex()" (selectedIndexChange)="selectTab($event)" animationDuration="150ms" mat-stretch-tabs="false">
              @for (t of tabs(); track t.key) {
                <mat-tab>
                  <ng-template mat-tab-label><mat-icon class="tab-ic">{{ t.icon }}</mat-icon>{{ t.label }}</ng-template>
                  <ng-template matTabContent>
                    <div class="tab-body">
                      @switch (t.key) {
                        @case ('my-day') { <app-cc-my-day [me]="m" [filters]="filters()" (goTab)="goTab($event)"></app-cc-my-day> }
                        @case ('team') { <app-cc-team [me]="m" [filters]="filters()"></app-cc-team> }
                        @case ('clients') { <app-cc-clients [me]="m" [filters]="filters()" [agents]="agents()" (goTab)="goTab($event)"></app-cc-clients> }
                        @case ('catalogue') { <app-cc-catalogue [me]="m" [filters]="filters()"></app-cc-catalogue> }
                        @case ('comms') { <app-cc-comms [me]="m" [filters]="filters()" [agents]="agents()" (goTab)="goTab($event)"></app-cc-comms> }
                        @case ('people') { <app-cc-attendance [me]="m" [filters]="filters()"></app-cc-attendance> }
                        @case ('learning') { <app-cc-learning [me]="m" [filters]="filters()"></app-cc-learning> }
                        @case ('settings') { <app-cc-settings [me]="m" (agentsChanged)="loadAgents()"></app-cc-settings> }
                      }
                    </div>
                  </ng-template>
                </mat-tab>
              }
            </mat-tab-group>
          </main>
        </div>
      }
    </div>
  `,
  styles: [`
    .cc-page { padding: 20px 24px 40px; max-width: 1600px; margin: 0 auto; display: grid; gap: 16px; }
    .cc-layout { display: grid; grid-template-columns: 190px 1fr; gap: 20px; align-items: start; }
    .cc-rail { position: sticky; top: 76px; display: grid; gap: 8px; background: var(--color-surface); border: 1px solid var(--color-line);
               border-radius: var(--radius-lg); padding: 14px; }
    .rail-title { font-size: var(--text-xs); font-weight: 700; color: var(--color-text-3); text-transform: uppercase; letter-spacing: .04em; margin-top: 6px; }
    .co-list { display: grid; gap: 2px; }
    .co { display: flex; align-items: center; gap: 8px; padding: 6px 8px; border: 0; background: none; border-radius: var(--radius-sm);
          cursor: pointer; font: inherit; font-size: var(--text-sm); font-weight: 600; color: var(--color-text-2); text-align: left; }
    .co:hover { background: var(--color-surface-2); }
    .co.on { background: var(--accent-soft, var(--color-primary-soft)); color: var(--accent, var(--color-primary)); }
    .co-all { width: 22px; height: 22px; border-radius: 50%; display: grid; place-items: center; background: var(--color-surface-2); }
    .co-all mat-icon { font-size: 15px; width: 15px; height: 15px; }
    .rail-note { margin: 8px 0 0; }
    .cc-main { min-width: 0; }
    .tab-ic { margin-right: 6px; font-size: 18px; width: 18px; height: 18px; }
    .tab-body { padding: 16px 2px 0; }
    @media (max-width: 1000px) {
      .cc-layout { grid-template-columns: 1fr; }
      .cc-rail { position: static; grid-template-columns: 1fr; }
      .co-list { display: flex; flex-wrap: wrap; }
    }
  `],
})
export class CallCentreComponent implements OnInit {
  private api = inject(CallCentreService);
  private route = inject(ActivatedRoute);
  private router = inject(Router);

  readonly provinces = CC_PROVINCES;
  readonly companyName = companyName;
  me = signal<CcMe | null>(null);
  agents = signal<CcAgent[]>([]);
  loading = signal(true);
  error = signal<string | null>(null);
  filters = signal<CallCentreFilters>({});
  private tabKey = signal<string>('');

  tabs = computed(() => TABS.filter(t => !t.supervisor || this.me()?.isSupervisor));
  tabIndex = computed(() => Math.max(0, this.tabs().findIndex(t => t.key === this.tabKey())));
  companies = computed(() => { const m = this.me(); return m && m.companies.length ? m.companies : CC_COMPANIES; });
  subtitle = computed(() => {
    const m = this.me(); if (!m) return 'Private sales of slow-moving stock';
    return m.isSupervisor ? 'Your team’s calls, clients and private sales' : 'Your calls, clients and private sales';
  });

  ngOnInit(): void { this.load(); }

  load(): void {
    this.loading.set(true); this.error.set(null);
    this.api.me().subscribe({
      next: m => {
        this.me.set(m);
        const q = this.route.snapshot.queryParamMap;
        const wanted = q.get('tab');
        this.tabKey.set(wanted && this.tabs().some(t => t.key === wanted) ? wanted : (m.isSupervisor ? 'team' : 'my-day'));
        const co = q.get('company'); const prov = q.get('province'); const ag = Number(q.get('agent')) || null;
        this.filters.set({ company: co, province: prov, agentId: m.isSupervisor ? ag : null });
        this.loading.set(false);
        if (m.isSupervisor) this.loadAgents();
      },
      error: e => { this.error.set(errText(e, 'Couldn’t open the Call Centre.')); this.loading.set(false); },
    });
  }

  loadAgents(): void { this.api.agents().subscribe({ next: a => this.agents.set(a.filter(x => x.isActive)), error: () => {} }); }

  logo(c: string): string { return companyLogo(c); }

  set(patch: Partial<CallCentreFilters>): void {
    this.filters.update(f => ({ ...f, ...patch }));
    this.syncUrl();
  }

  selectTab(i: number): void { const t = this.tabs()[i]; if (t) { this.tabKey.set(t.key); this.syncUrl(); } }
  goTab(key: string): void { if (this.tabs().some(t => t.key === key)) { this.tabKey.set(key); this.syncUrl(); } }

  private syncUrl(): void {
    const f = this.filters();
    this.router.navigate([], {
      relativeTo: this.route, replaceUrl: true, queryParamsHandling: 'merge',
      queryParams: { tab: this.tabKey(), company: f.company || null, province: f.province || null, agent: f.agentId || null },
    });
  }
}
