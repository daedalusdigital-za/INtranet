import { companyLogo } from '../../core/company-logos';
import { Component, EventEmitter, Input, OnChanges, Output, computed, inject, signal } from '@angular/core';
import { CommonModule } from '@angular/common';
import { Router, ActivatedRoute } from '@angular/router';
import { MatIconModule } from '@angular/material/icon';
import { MatButtonModule } from '@angular/material/button';
import { MatCheckboxModule } from '@angular/material/checkbox';
import { MatTooltipModule } from '@angular/material/tooltip';
import { MatProgressSpinnerModule } from '@angular/material/progress-spinner';
import { MatSnackBar } from '@angular/material/snack-bar';
import {
  CallCentreService, CallCentreFilters, CcDialer, CcMe, CcMyDay, CcCatalogueItem, CC_STATUSES, CC_STATUS_LABEL, rands, talk, errText,
} from '../../services/call-centre.service';

/** An agent's day: target, today's tallies, follow-ups due, hot leads, stock to push and recent calls with AI summaries. */
@Component({
  selector: 'app-cc-my-day',
  standalone: true,
  imports: [CommonModule, MatIconModule, MatButtonModule, MatCheckboxModule, MatTooltipModule, MatProgressSpinnerModule],
  styleUrls: ['./cc-shared.scss'],
  template: `
    @if (loading() && !data()) { <div class="cc-loading"><mat-spinner diameter="36"></mat-spinner></div> }
    @else if (error()) { <div class="cc-card cc-empty"><mat-icon>error_outline</mat-icon>{{ error() }}</div> }
    @else if (data()) { @let d = data()!;
      @if (!d.isAgent) {
        <div class="cc-card cc-empty">
          <mat-icon>person_add</mat-icon>
          @if (me.isSupervisor && !filters.agentId) { Pick an agent at the top to see their day, or open the Team tab. }
          @else { Ask the admin to add you as an agent (Call Centre › Settings), then this page fills with your day. }
          @if (me.isSupervisor) { <button mat-stroked-button (click)="goTab.emit('team')">Open Team</button> }
        </div>
      } @else {
        <div class="cc-grid">
          <div class="cc-card target">
            <div class="cc-row">
              <div>
                <div class="cc-muted">{{ d.name }} · private sales this month</div>
                <div class="big">{{ rands(d.salesMonth) }} <span class="of">of {{ rands(d.target) }}</span></div>
              </div>
              <span class="cc-spacer"></span>
              <span class="cc-pill" [class.ok]="pct() >= expectedPct()" [class.warn]="pct() < expectedPct()">
                {{ pct() | number:'1.0-0' }}% · {{ expectedPct() | number:'1.0-0' }}% of the month gone
              </span>
            </div>
            <div class="cc-bar" style="margin-top:10px"><span [style.width.%]="min(pct(), 100)"></span></div>
            <div class="cc-muted" style="margin-top:6px">Today {{ rands(d.salesToday) }} · Sales count once the invoice is uploaded and the client is linked to its ERP code.</div>
          </div>

          <div class="cc-tiles">
            <div class="cc-tile"><span class="lbl">Calls today</span><span class="val">{{ d.callsToday }}</span>
              <span class="sub">{{ d.outboundToday }} out · {{ d.inboundToday }} in · {{ talk(d.talkSecondsToday) }} talk</span></div>
            <div class="cc-tile" [class.danger]="d.missedToday > 0"><span class="lbl">Missed</span><span class="val">{{ d.missedToday }}</span>
              <span class="sub">call them back</span></div>
            <div class="cc-tile"><span class="lbl">Emails sent</span><span class="val">{{ d.emailsToday ?? '—' }}</span>
              <span class="sub">{{ d.emailsToday === null || d.emailsToday === undefined ? 'mailbox not linked' : 'counted hourly' }}</span></div>
            <div class="cc-tile" [class.warn]="d.whatsappUnread > 0"><span class="lbl">WhatsApp</span><span class="val">{{ d.whatsappUnread }}</span>
              <span class="sub">unread · {{ d.whatsappUnassigned }} waiting in the pool</span></div>
            <div class="cc-tile" [class.danger]="d.overdueCount > 0"><span class="lbl">Overdue follow-ups</span><span class="val">{{ d.overdueCount }}</span>
              <span class="sub">{{ d.followUpsDue.length }} due today or earlier</span></div>
          </div>

          <div class="two">
            <div class="cc-card">
              <h3><mat-icon>checklist</mat-icon>Follow-ups due <span class="cc-count">{{ d.followUpsDue.length }}</span></h3>
              @if (!d.followUpsDue.length) { <div class="cc-empty"><mat-icon>task_alt</mat-icon>Nothing due. Time for new leads.</div> }
              <div class="cc-list">
                @for (f of d.followUpsDue; track f.id) {
                  <div class="cc-item">
                    <mat-checkbox (change)="done(f.id)" [disabled]="busy()" aria-label="Mark done"></mat-checkbox>
                    <div class="main">
                      <div class="title">
                        @if (f.clientId) { <button class="cc-link" (click)="openClient(f.clientId)">{{ f.clientName }}</button> } @else { General }
                        @if (f.overdue) { <span class="cc-pill danger">overdue</span> }
                        @if (f.source === 'call') { <span class="cc-pill info" matTooltip="Made from a call recording summary"><mat-icon>auto_awesome</mat-icon>from call</span> }
                      </div>
                      <div class="meta">{{ f.dueAt | date:'EEE d MMM, HH:mm' }}</div>
                      @if (f.note) { <div class="text">{{ f.note }}</div> }
                    </div>
                    @if (f.phone) { <button mat-icon-button (click)="call(f.phone)" matTooltip="Call {{ f.phone }}"><mat-icon>call</mat-icon></button> }
                  </div>
                }
              </div>
            </div>

            <div class="cc-card">
              <h3><mat-icon>local_fire_department</mat-icon>Hot leads going cold <span class="cc-count">Interested, no contact in 7+ days</span></h3>
              @if (!d.hotLeads.length) { <div class="cc-empty"><mat-icon>thumb_up</mat-icon>None. Every interested client was spoken to this week.</div> }
              <div class="cc-list">
                @for (h of d.hotLeads; track h.id) {
                  <div class="cc-item">
                    <div class="main">
                      <div class="title"><button class="cc-link" (click)="openClient(h.id)">{{ h.name }}</button></div>
                      <div class="meta">{{ h.town || h.province || '' }} · last contact {{ h.lastContactAt ? (h.lastContactAt | date:'d MMM') : 'never' }}</div>
                    </div>
                    @if (h.mobile || h.phone) { <button mat-icon-button (click)="call(h.mobile || h.phone)" matTooltip="Call"><mat-icon>call</mat-icon></button> }
                  </div>
                }
              </div>
              <h3 style="margin-top:16px"><mat-icon>filter_alt</mat-icon>My pipeline</h3>
              <div class="cc-row">
                @for (s of statuses; track s) {
                  <span class="cc-pill st-{{ s }}">{{ label[s] }} {{ count(s) }}</span>
                }
              </div>
            </div>
          </div>

          <div class="cc-card">
            <h3><mat-icon>trending_down</mat-icon>Push these: slow-moving stock
              <span class="cc-count"><button class="cc-link" (click)="goTab.emit('catalogue')">Open catalogue</button></span></h3>
            @if (!push().length) { <div class="cc-empty">No slow movers found for this filter.</div> }
            <div class="push">
              @for (p of push(); track p.company + p.itemCode) {
                <div class="push-card">
                  @if (p.imageId) { <img [src]="api.imageUrl(p.imageId)" alt="" loading="lazy" /> }
                  @else { <div class="ph"><mat-icon>inventory_2</mat-icon></div> }
                  <div class="pc-body">
                    <div class="cc-muted cc-co"><img [src]="logo(p.company)" class="cc-logo" [alt]="p.company" />{{ p.company }} · {{ p.itemCode }}</div>
                    <div class="pc-name">{{ p.description }}</div>
                    <div class="cc-row"><strong>{{ p.typicalPrice ? rands(p.typicalPrice) : 'No recent price' }}</strong>
                      <span class="cc-spacer"></span><span class="cc-muted">{{ p.qtyAvailable | number:'1.0-0' }} {{ p.uom }}</span></div>
                  </div>
                </div>
              }
            </div>
          </div>

          <div class="cc-card">
            <h3><mat-icon>call</mat-icon>Recent calls <span class="cc-count"><button class="cc-link" (click)="goTab.emit('comms')">All calls</button></span></h3>
            @if (!d.recentCalls.length) { <div class="cc-empty">No calls yet today.</div> }
            <div class="cc-list">
              @for (c of d.recentCalls; track c.id) {
                <div class="cc-item">
                  <mat-icon [style.color]="c.direction === 'Outbound' ? 'var(--color-primary)' : 'var(--color-ok)'">{{ c.direction === 'Outbound' ? 'call_made' : 'call_received' }}</mat-icon>
                  <div class="main">
                    <div class="title">
                      @if (c.clientId) { <button class="cc-link" (click)="openClient(c.clientId)">{{ c.clientName }}</button> } @else { {{ c.outside || 'Unknown number' }}
                        @if (c.outside) { <button class="cc-link small-link" (click)="newLead(c.outside)">make lead</button> } }
                      @if (c.followUp) { <span class="cc-pill warn">follow-up</span> }
                    </div>
                    <div class="meta">{{ c.start | date:'HH:mm' }} · {{ talk(c.talkSec) }} @if (c.mood) { · {{ c.mood }} }</div>
                    @if (c.summary) { <div class="cc-summary">{{ c.summary }}</div> }
                  </div>
                </div>
              }
            </div>
          </div>
        </div>
      }
    }
  `,
  styles: [`
    .small-link { font-size: var(--text-xs); margin-left: 6px; }
    .big { font-size: var(--text-3xl); font-weight: 800; }
    .of { font-size: var(--text-lg); font-weight: 600; color: var(--color-text-3); }
    .two { display: grid; grid-template-columns: 1fr 1fr; gap: 16px; }
    .push { display: grid; grid-template-columns: repeat(auto-fill, minmax(190px, 1fr)); gap: 12px; }
    .push-card { background: var(--color-surface); box-shadow: var(--shadow-card); border-radius: var(--radius-card); overflow: hidden; display: grid; grid-template-rows: 120px auto; }
    .push-card img { width: 100%; height: 120px; object-fit: contain; background: #fff; }
    .ph { display: grid; place-items: center; background: var(--color-surface-2); color: var(--color-text-3); }
    .ph mat-icon { font-size: 40px; width: 40px; height: 40px; }
    .pc-body { padding: 8px 10px; display: grid; gap: 4px; }
    .pc-name { font-weight: 600; font-size: var(--text-sm); line-height: 1.25; display: -webkit-box; -webkit-line-clamp: 2; -webkit-box-orient: vertical; overflow: hidden; }
    @media (max-width: 900px) { .two { grid-template-columns: 1fr; } }
  `],
})
export class MyDayComponent implements OnChanges {
  logo(c: string): string { return companyLogo(c); }
  @Input({ required: true }) me!: CcMe;
  @Input() filters: CallCentreFilters = {};
  @Output() goTab = new EventEmitter<string>();

  api = inject(CallCentreService);
  private dialer = inject(CcDialer);
  private snack = inject(MatSnackBar);
  private router = inject(Router);
  private route = inject(ActivatedRoute);

  readonly rands = rands; readonly talk = talk; readonly min = Math.min;
  readonly statuses = CC_STATUSES; readonly label = CC_STATUS_LABEL;
  data = signal<CcMyDay | null>(null);
  push = signal<CcCatalogueItem[]>([]);
  loading = signal(false); busy = signal(false);
  error = signal<string | null>(null);

  pct = computed(() => { const d = this.data(); return d && d.target > 0 ? d.salesMonth / d.target * 100 : 0; });
  expectedPct = computed(() => {
    const n = new Date(); const days = new Date(n.getFullYear(), n.getMonth() + 1, 0).getDate();
    return n.getDate() / days * 100;
  });

  ngOnChanges(): void { this.load(); }

  load(): void {
    this.loading.set(true); this.error.set(null);
    this.api.myDay(this.filters.agentId).subscribe({
      next: d => { this.data.set(d); this.loading.set(false); },
      error: e => { this.error.set(errText(e)); this.loading.set(false); },
    });
    const company = this.filters.company ?? (this.me.companies.length === 1 ? this.me.companies[0] : null);
    this.api.catalogue({ company, slowOnly: true, pageSize: 6 }).subscribe({ next: c => this.push.set(c.items), error: () => this.push.set([]) });
  }

  count(s: string): number { return this.data()?.pipeline.find(p => p.status === s)?.n ?? 0; }

  done(id: number): void {
    this.busy.set(true);
    this.api.updateFollowUp(id, { done: true }).subscribe({
      next: () => { this.busy.set(false); this.data.update(d => d ? { ...d, followUpsDue: d.followUpsDue.filter(f => f.id !== id) } : d); this.snack.open('Done.', '', { duration: 1500 }); },
      error: e => { this.busy.set(false); this.snack.open(errText(e), 'OK', { duration: 4000 }); },
    });
  }

  call(n: string | null | undefined): void {
    this.dialer.dial(n).subscribe({ next: m => this.snack.open(m, '', { duration: 4000 }), error: e => this.snack.open(errText(e), 'OK', { duration: 5000 }) });
  }

  newLead(n: string): void {
    this.router.navigate(['/call-centre', 'clients'], { queryParams: { newPhone: n, client: null }, queryParamsHandling: 'merge' });
  }

  openClient(id: number): void {
    this.router.navigate(['/call-centre', 'clients'], { queryParams: { client: id }, queryParamsHandling: 'merge' });
  }
}
