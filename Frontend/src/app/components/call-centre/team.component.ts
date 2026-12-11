import { AfterViewInit, Component, ElementRef, Input, OnChanges, OnDestroy, ViewChild, computed, inject, signal } from '@angular/core';
import { CommonModule } from '@angular/common';
import { MatIconModule } from '@angular/material/icon';
import { MatButtonModule } from '@angular/material/button';
import { MatTooltipModule } from '@angular/material/tooltip';
import { MatProgressSpinnerModule } from '@angular/material/progress-spinner';
import Chart from 'chart.js/auto';
import { CallCentreService, CallCentreFilters, CcMe, CcTeam, CcTeamRow, CC_PROVINCES, rands, talk, errText } from '../../services/call-centre.service';
import { companyLogo } from '../../core/company-logos';

type SortKey = keyof Pick<CcTeamRow, 'name' | 'sales' | 'calls' | 'talkSeconds' | 'missed' | 'emails' | 'leadsAdded' | 'conversions'> | 'pct';

/** Supervisor view: agent leaderboard, government vs private per company, private sales by province and company. */
@Component({
  selector: 'app-cc-team',
  standalone: true,
  imports: [CommonModule, MatIconModule, MatButtonModule, MatTooltipModule, MatProgressSpinnerModule],
  styleUrls: ['./cc-shared.scss'],
  template: `
    <div class="cc-toolbar">
      <button mat-icon-button (click)="shift(-1)" aria-label="Previous month"><mat-icon>chevron_left</mat-icon></button>
      <strong>{{ monthLabel() }}</strong>
      <button mat-icon-button (click)="shift(1)" [disabled]="isThisMonth()" aria-label="Next month"><mat-icon>chevron_right</mat-icon></button>
      <span class="cc-spacer"></span>
      @if (loading()) { <mat-spinner diameter="20"></mat-spinner> }
    </div>
    @if (error()) { <div class="cc-card cc-empty"><mat-icon>error_outline</mat-icon>{{ error() }}</div> }
    @if (data(); as t) {
      <div class="cc-grid">
        <div class="cc-tiles">
          <div class="cc-tile"><span class="lbl">Agents' private sales</span><span class="val">{{ rands(sum('sales')) }}</span>
            <span class="sub">target {{ rands(sum('target')) }}</span></div>
          <div class="cc-tile"><span class="lbl">Calls</span><span class="val">{{ sum('calls') | number }}</span><span class="sub">{{ talk(sum('talkSeconds')) }} talk · {{ sum('missed') }} missed</span></div>
          <div class="cc-tile"><span class="lbl">New leads</span><span class="val">{{ sum('leadsAdded') }}</span><span class="sub">{{ sum('conversions') }} became customers</span></div>
          <div class="cc-tile"><span class="lbl">All private sales</span><span class="val">{{ rands(t.privateTotal) }}</span>
            <span class="sub">{{ rands(t.linkedPrivate) }} through agents</span></div>
          <div class="cc-tile" [class.warn]="t.unlinkedPrivate > 0"><span class="lbl">Private, no agent</span><span class="val">{{ rands(t.unlinkedPrivate) }}</span>
            <span class="sub">buyers no agent has linked yet</span></div>
          <div class="cc-tile" [class.warn]="t.pendingCodes > 0"><span class="lbl">Links to approve</span><span class="val">{{ t.pendingCodes }}</span>
            <span class="sub">see Clients tab</span></div>
        </div>

        <div class="cc-card">
          <h3><mat-icon>leaderboard</mat-icon>Leaderboard <span class="cc-count">today's clock-in from the attendance device</span></h3>
          @if (!t.agents.length) { <div class="cc-empty"><mat-icon>group_add</mat-icon>No agents yet. Add them in Settings.</div> }
          @else {
          <div class="cc-scroll">
            <table class="app-table cc-table">
              <thead><tr>
                <th class="sortable" (click)="sortBy('name')">Agent</th>
                <th class="num sortable" (click)="sortBy('sales')">Sales</th>
                <th class="num sortable" (click)="sortBy('pct')">Target</th>
                <th class="num sortable" (click)="sortBy('calls')">Calls</th>
                <th class="num sortable" (click)="sortBy('talkSeconds')">Talk</th>
                <th class="num sortable" (click)="sortBy('missed')">Missed</th>
                <th class="num sortable" (click)="sortBy('emails')">Emails</th>
                <th class="num sortable" (click)="sortBy('leadsAdded')">Leads</th>
                <th class="num sortable" (click)="sortBy('conversions')">Won</th>
                <th>Today</th>
              </tr></thead>
              <tbody>
                @for (a of sorted(); track a.userId; let i = $index) {
                  <tr>
                    <td><strong>{{ a.name }}</strong> @if (a.isSupervisor) { <span class="cc-pill info">supervisor</span> }
                      <small>@for (c of a.companies; track c) { <img [src]="logo(c)" class="cc-logo mini" [alt]="c" /> } ext {{ a.extensions.join(', ') || '—' }}</small></td>
                    <td class="num">{{ rands(a.sales) }}</td>
                    <td class="num">@if (a.target > 0) { <span class="cc-pill" [class.ok]="a.sales >= a.target">{{ a.sales / a.target * 100 | number:'1.0-0' }}%</span> } @else { — }</td>
                    <td class="num">{{ a.calls }} <small>{{ a.outbound }} out</small></td>
                    <td class="num">{{ talk(a.talkSeconds) }}</td>
                    <td class="num">{{ a.missed }}</td>
                    <td class="num">{{ a.emails }}</td>
                    <td class="num">{{ a.leadsAdded }}</td>
                    <td class="num">{{ a.conversions }}</td>
                    <td>
                      @if (a.onLeave) { <span class="cc-pill info">{{ a.leaveType || 'leave' }}</span> }
                      @else if (!a.clockLinked) { <span class="cc-pill" matTooltip="Not linked to the clocking device (People › employee)">not linked</span> }
                      @else if (a.clockIn) { <span class="cc-pill" [class.warn]="a.late" [class.ok]="!a.late">{{ a.clockIn }}{{ a.late ? ' late' : '' }}</span> }
                      @else { <span class="cc-pill danger">not in</span> }
                    </td>
                  </tr>
                }
              </tbody>
            </table>
          </div>
          }
        </div>

        <div class="two">
          <div class="cc-card">
            <h3><mat-icon>account_balance</mat-icon>Government vs private, by company</h3>
            <div class="chart-box"><canvas #split></canvas></div>
          </div>
          <div class="cc-card">
            <h3><mat-icon>map</mat-icon>Private sales by province</h3>
            <div class="cc-scroll">
              <table class="app-table cc-table heat">
                <thead><tr><th>Province</th>@for (c of gridCompanies(); track c) { <th class="num">{{ c }}</th> }<th class="num">Total</th></tr></thead>
                <tbody>
                  @for (p of gridProvinces(); track p) {
                    <tr><td>{{ p }}</td>
                      @for (c of gridCompanies(); track c) {
                        <td class="num" [style.background]="heat(cell(p, c))">{{ cell(p, c) ? rands(cell(p, c)) : '' }}</td>
                      }
                      <td class="num"><strong>{{ rands(rowTotal(p)) }}</strong></td></tr>
                  }
                </tbody>
              </table>
            </div>
          </div>
        </div>
      </div>
    }
  `,
  styles: [`
    .two { display: grid; grid-template-columns: 1fr 1fr; gap: 16px; }
    .chart-box { position: relative; height: 280px; }
    .mini { width: 22px; height: 22px; margin-right: 3px; }
    .heat td { transition: background .2s; }
    @media (max-width: 1100px) { .two { grid-template-columns: 1fr; } }
  `],
})
export class TeamComponent implements OnChanges, AfterViewInit, OnDestroy {
  @Input({ required: true }) me!: CcMe;
  @Input() filters: CallCentreFilters = {};
  @ViewChild('split') splitCanvas?: ElementRef<HTMLCanvasElement>;

  private api = inject(CallCentreService);
  readonly rands = rands; readonly talk = talk;
  data = signal<CcTeam | null>(null);
  loading = signal(false);
  error = signal<string | null>(null);
  month = signal(this.monthKey(new Date()));
  sortKey = signal<SortKey>('sales'); sortDesc = signal(true);
  private chart?: Chart;

  monthLabel = computed(() => { const [y, m] = this.month().split('-').map(Number); return new Date(y, m - 1, 1).toLocaleDateString('en-ZA', { month: 'long', year: 'numeric' }); });
  isThisMonth = computed(() => this.month() === this.monthKey(new Date()));
  sorted = computed(() => {
    const rows = [...(this.data()?.agents ?? [])]; const k = this.sortKey(); const dir = this.sortDesc() ? -1 : 1;
    const val = (r: CcTeamRow): number | string => k === 'pct' ? (r.target ? r.sales / r.target : 0) : r[k];
    return rows.sort((a, b) => { const x = val(a), y = val(b); return (x < y ? -1 : x > y ? 1 : 0) * dir; });
  });
  gridCompanies = computed(() => [...new Set((this.data()?.provinceGrid ?? []).map(g => g.company))].sort());
  gridProvinces = computed(() => {
    const have = new Set((this.data()?.provinceGrid ?? []).map(g => g.province));
    return [...CC_PROVINCES.filter(p => have.has(p)), ...[...have].filter(p => !CC_PROVINCES.includes(p)).sort()];
  });
  private maxCell = computed(() => Math.max(1, ...(this.data()?.provinceGrid ?? []).map(g => g.privateSales)));

  ngOnChanges(): void { this.load(); }
  ngAfterViewInit(): void { this.drawChart(); }
  ngOnDestroy(): void { this.chart?.destroy(); }

  private monthKey(d: Date): string { return `${d.getFullYear()}-${String(d.getMonth() + 1).padStart(2, '0')}`; }
  shift(n: number): void { const [y, m] = this.month().split('-').map(Number); this.month.set(this.monthKey(new Date(y, m - 1 + n, 1))); this.load(); }

  load(): void {
    this.loading.set(true); this.error.set(null);
    this.api.team(this.filters, this.month()).subscribe({
      next: t => { this.data.set(t); this.loading.set(false); setTimeout(() => this.drawChart()); },
      error: e => { this.error.set(errText(e)); this.loading.set(false); },
    });
  }

  sortBy(k: SortKey): void { if (this.sortKey() === k) this.sortDesc.update(d => !d); else { this.sortKey.set(k); this.sortDesc.set(k !== 'name'); } }
  sum(k: 'sales' | 'target' | 'calls' | 'talkSeconds' | 'missed' | 'leadsAdded' | 'conversions'): number { return (this.data()?.agents ?? []).reduce((s, a) => s + (a[k] ?? 0), 0); }
  logo(c: string): string { return companyLogo(c); }
  cell(p: string, c: string): number { return this.data()?.provinceGrid.find(g => g.province === p && g.company === c)?.privateSales ?? 0; }
  rowTotal(p: string): number { return (this.data()?.provinceGrid ?? []).filter(g => g.province === p).reduce((s, g) => s + g.privateSales, 0); }
  heat(v: number): string { return v > 0 ? `color-mix(in srgb, var(--acc-sales, #059669) ${Math.round(8 + 50 * v / this.maxCell())}%, transparent)` : ''; }

  private drawChart(): void {
    const t = this.data(); const el = this.splitCanvas?.nativeElement;
    if (!t || !el) return;
    this.chart?.destroy();
    const css = getComputedStyle(document.documentElement);
    const text = css.getPropertyValue('--color-text-2').trim() || '#555';
    this.chart = new Chart(el, {
      type: 'bar',
      data: {
        labels: t.split.map(s => s.company),
        datasets: [
          { label: 'Government', data: t.split.map(s => Math.round(s.government)), backgroundColor: '#64748b', borderRadius: 4 },
          { label: 'Private', data: t.split.map(s => Math.round(s.private)), backgroundColor: '#059669', borderRadius: 4 },
        ],
      },
      options: {
        responsive: true, maintainAspectRatio: false,
        scales: { x: { stacked: true, ticks: { color: text } }, y: { stacked: true, ticks: { color: text, callback: v => 'R ' + (Number(v) / 1e6).toFixed(1) + 'm' } } },
        plugins: { legend: { labels: { color: text } }, tooltip: { callbacks: { label: c => `${c.dataset.label}: ${rands(Number(c.raw))}` } } },
      },
    });
  }
}
