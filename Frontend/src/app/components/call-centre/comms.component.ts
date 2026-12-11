import { Component, EventEmitter, Input, OnChanges, OnDestroy, OnInit, Output, inject, signal } from '@angular/core';
import { CommonModule } from '@angular/common';
import { FormsModule } from '@angular/forms';
import { ActivatedRoute, Router } from '@angular/router';
import { MatIconModule } from '@angular/material/icon';
import { MatButtonModule } from '@angular/material/button';
import { MatButtonToggleModule } from '@angular/material/button-toggle';
import { MatCheckboxModule } from '@angular/material/checkbox';
import { MatTooltipModule } from '@angular/material/tooltip';
import { MatProgressSpinnerModule } from '@angular/material/progress-spinner';
import { MatSnackBar } from '@angular/material/snack-bar';
import { CallCentreService, CallCentreFilters, CcAgent, CcCalls, CcDialer, CcEmailDaily, CcEmailRecent, CcMe, talk, errText } from '../../services/call-centre.service';
import { WhatsAppInboxComponent } from './whatsapp-inbox.component';

/** Calls (with AI summaries and recordings), emails sent per day, and the shared WhatsApp inbox. */
@Component({
  selector: 'app-cc-comms',
  standalone: true,
  imports: [CommonModule, FormsModule, MatIconModule, MatButtonModule, MatButtonToggleModule, MatCheckboxModule, MatTooltipModule,
            MatProgressSpinnerModule, WhatsAppInboxComponent],
  styleUrls: ['./cc-shared.scss'],
  template: `
    <div class="cc-toolbar">
      <mat-button-toggle-group [value]="sub()" (change)="setSub($event.value)" aria-label="Channel">
        <mat-button-toggle value="calls"><mat-icon>call</mat-icon> Calls</mat-button-toggle>
        <mat-button-toggle value="email"><mat-icon>mail</mat-icon> Email</mat-button-toggle>
        <mat-button-toggle value="whatsapp"><mat-icon>chat</mat-icon> WhatsApp</mat-button-toggle>
      </mat-button-toggle-group>
    </div>

    @switch (sub()) {
      @case ('calls') {
        <div class="cc-toolbar">
          <label class="cc-field">From<input class="cc-input" type="date" [(ngModel)]="from" (change)="loadCalls()" /></label>
          <label class="cc-field">To<input class="cc-input" type="date" [(ngModel)]="to" (change)="loadCalls()" /></label>
          <label class="cc-field">Direction
            <select class="cc-select" [(ngModel)]="direction" (change)="loadCalls()"><option value="">Both</option><option value="Outbound">Out</option><option value="Inbound">In</option></select></label>
          <label class="cc-field">Search<input class="cc-input" [(ngModel)]="q" (keyup.enter)="loadCalls()" placeholder="Number, client, words in summary" /></label>
          <mat-checkbox [(ngModel)]="missedOnly" (change)="loadCalls()">Missed only</mat-checkbox>
          <span class="cc-spacer"></span>
          @if (callsLoading()) { <mat-spinner diameter="20"></mat-spinner> }
        </div>
        @if (calls(); as c) {
          <div class="cc-tiles" style="margin-bottom:12px">
            <div class="cc-tile"><span class="lbl">Calls</span><span class="val">{{ c.total }}</span></div>
            <div class="cc-tile"><span class="lbl">Answered</span><span class="val">{{ c.answered }}</span></div>
            <div class="cc-tile" [class.danger]="c.missed > 0"><span class="lbl">Missed</span><span class="val">{{ c.missed }}</span></div>
            <div class="cc-tile"><span class="lbl">Talk time</span><span class="val">{{ talk(c.talkSeconds) }}</span></div>
          </div>
          @if (!c.calls.length) { <div class="cc-card cc-empty"><mat-icon>call</mat-icon>No calls in this range. Agents need an extension linked (Settings › agents).</div> }
          @else {
            <div class="cc-card" style="padding:0">
              <table class="app-table cc-table">
                <thead><tr><th></th><th>When</th><th>Who</th>@if (me.isSupervisor) { <th>Agent</th> }<th class="num">Talk</th><th>Summary</th><th></th></tr></thead>
                <tbody>
                  @for (r of c.calls; track r.id) {
                    <tr>
                      <td><mat-icon [style.color]="r.missed ? 'var(--color-danger)' : r.direction === 'Outbound' ? 'var(--color-primary)' : 'var(--color-ok)'">
                        {{ r.missed ? 'call_missed' : r.direction === 'Outbound' ? 'call_made' : 'call_received' }}</mat-icon></td>
                      <td>{{ r.start | date:'d MMM HH:mm' }}</td>
                      <td>{{ r.clientName || r.outside || '—' }}<small>@if (r.clientName) { {{ r.outside }} }</small></td>
                      @if (me.isSupervisor) { <td>{{ r.agentName }}<small>ext {{ r.extension }}</small></td> }
                      <td class="num">{{ r.answered ? talk(r.talkSec) : '' }}</td>
                      <td class="sum">
                        @if (r.summary) { {{ r.summary }} }
                        @if (r.mood) { <span class="cc-pill">{{ r.mood }}</span> }
                        @if (r.followUp) { <span class="cc-pill warn">follow-up</span> }
                        @if (audio()[r.id]; as src) { <audio class="cc-audio" [src]="src" controls autoplay></audio> }
                      </td>
                      <td class="acts">
                        @if (r.hasRecording && !audio()[r.id]) { <button mat-icon-button (click)="play(r.id)" matTooltip="Play recording"><mat-icon>play_circle</mat-icon></button> }
                        @if (r.outside) { <button mat-icon-button (click)="call(r.outside)" matTooltip="Call back"><mat-icon>call</mat-icon></button> }
                        @if (r.outside && !r.clientId) { <button mat-icon-button (click)="newLead(r.outside)" matTooltip="Make this number a lead"><mat-icon>person_add</mat-icon></button> }
                      </td>
                    </tr>
                  }
                </tbody>
              </table>
            </div>
          }
        }
      }
      @case ('email') {
        @if (daily(); as d) {
          <div class="cc-card">
            <h3><mat-icon>outgoing_mail</mat-icon>Emails sent per day <span class="cc-count">{{ d.connectedAgents }} of {{ d.agents }} agents have a mailbox linked · counted hourly from the Sent folder</span></h3>
            <div class="bars">
              @for (x of d.days; track x.day) {
                <div class="b" [matTooltip]="(x.day | date:'EEE d MMM') + ': ' + x.sent">
                  <span [style.height.%]="maxDay() ? x.sent / maxDay() * 100 : 0"></span>
                </div>
              }
            </div>
          </div>
        }
        <div class="cc-toolbar" style="margin-top:12px">
          <mat-button-toggle-group [value]="folder()" (change)="folder.set($event.value); loadRecent()" aria-label="Folder">
            <mat-button-toggle value="sent">Sent</mat-button-toggle><mat-button-toggle value="inbox">Inbox</mat-button-toggle>
          </mat-button-toggle-group>
          @if (me.isSupervisor && !filters.agentId) { <span class="cc-muted">Showing your own mailbox. Pick an agent on the left to see theirs.</span> }
          <span class="cc-spacer"></span>
          @if (recentLoading()) { <mat-spinner diameter="20"></mat-spinner> }
        </div>
        @if (recent(); as r) {
          @if (!r.connected) { <div class="cc-card cc-empty"><mat-icon>mail_lock</mat-icon>{{ r.message }}</div> }
          @else {
            <div class="cc-card" style="padding:0">
              <table class="app-table cc-table">
                <thead><tr><th>When</th><th>{{ folder() === 'sent' ? 'To' : 'From' }}</th><th>Subject</th><th>Client</th></tr></thead>
                <tbody>
                  @for (m of r.emails; track m.uid) {
                    <tr [class.unread]="!m.isRead && folder() === 'inbox'">
                      <td>{{ m.date | date:'d MMM HH:mm' }}</td>
                      <td>{{ folder() === 'sent' ? m.to.join(', ') : (m.fromName || m.fromEmail) }}</td>
                      <td>{{ m.subject }} @if (m.hasAttachments) { <mat-icon inline>attach_file</mat-icon> }</td>
                      <td>{{ m.clientName }}</td>
                    </tr>
                  }
                </tbody>
              </table>
            </div>
          }
        }
      }
      @case ('whatsapp') { <app-cc-whatsapp-inbox [me]="me" [agents]="agents" [initialSearch]="waq"></app-cc-whatsapp-inbox> }
    }
  `,
  styles: [`
    .sum { max-width: 520px; font-size: var(--text-sm); color: var(--color-text-2); }
    .acts { white-space: nowrap; }
    .bars { display: flex; gap: 3px; align-items: flex-end; height: 120px; }
    .b { flex: 1; height: 100%; display: flex; align-items: flex-end; }
    .b span { display: block; width: 100%; background: var(--accent, var(--color-primary)); border-radius: 3px 3px 0 0; min-height: 1px; }
    tr.unread td { font-weight: 700; }
  `],
})
export class CommsComponent implements OnInit, OnChanges, OnDestroy {
  @Input({ required: true }) me!: CcMe;
  @Input() filters: CallCentreFilters = {};
  @Input() agents: CcAgent[] = [];
  @Output() goTab = new EventEmitter<string>();

  private router = inject(Router);
  private api = inject(CallCentreService);
  private dialer = inject(CcDialer);
  private snack = inject(MatSnackBar);
  private route = inject(ActivatedRoute);
  readonly talk = talk;

  sub = signal<'calls' | 'email' | 'whatsapp'>('calls');
  calls = signal<CcCalls | null>(null); callsLoading = signal(false);
  daily = signal<CcEmailDaily | null>(null);
  recent = signal<CcEmailRecent | null>(null); recentLoading = signal(false);
  folder = signal<'sent' | 'inbox'>('sent');
  audio = signal<Record<number, string>>({});
  from = this.iso(new Date(Date.now() - 6 * 864e5)); to = this.iso(new Date());
  direction = ''; q = ''; missedOnly = false; waq = '';
  private started = false;

  private iso(d: Date): string { return `${d.getFullYear()}-${String(d.getMonth() + 1).padStart(2, '0')}-${String(d.getDate()).padStart(2, '0')}`; }

  ngOnInit(): void {
    const qp = this.route.snapshot.queryParamMap;
    const s = qp.get('sub'); this.waq = qp.get('waq') ?? '';
    if (s === 'email' || s === 'whatsapp') this.sub.set(s);
    this.started = true; this.reload();
  }
  ngOnChanges(): void { if (this.started) this.reload(); }
  ngOnDestroy(): void { Object.values(this.audio()).forEach(u => URL.revokeObjectURL(u)); }

  setSub(s: 'calls' | 'email' | 'whatsapp'): void { this.sub.set(s); this.reload(); }
  private reload(): void { if (this.sub() === 'calls') this.loadCalls(); else if (this.sub() === 'email') { this.loadDaily(); this.loadRecent(); } }

  loadCalls(): void {
    this.callsLoading.set(true);
    this.api.calls({ agentId: this.filters.agentId, from: this.from, to: this.to, direction: this.direction || undefined, q: this.q.trim() || undefined, missedOnly: this.missedOnly }).subscribe({
      next: c => { this.calls.set(c); this.callsLoading.set(false); },
      error: e => { this.callsLoading.set(false); this.snack.open(errText(e), 'OK', { duration: 5000 }); },
    });
  }
  loadDaily(): void { this.api.emailsDaily(this.filters.agentId).subscribe({ next: d => this.daily.set(d), error: () => {} }); }
  loadRecent(): void {
    this.recentLoading.set(true);
    this.api.emailsRecent(this.folder(), this.filters.agentId).subscribe({
      next: r => { this.recent.set(r); this.recentLoading.set(false); },
      error: e => { this.recentLoading.set(false); this.recent.set({ connected: false, message: errText(e), emails: [] }); },
    });
  }
  maxDay(): number { return Math.max(0, ...(this.daily()?.days ?? []).map(d => d.sent)); }

  play(id: number): void {
    this.api.recording(id).subscribe({
      next: b => this.audio.update(a => ({ ...a, [id]: URL.createObjectURL(b) })),
      error: e => this.snack.open(e?.status === 403 ? 'Only the agent on the call or a supervisor can play this.' : 'Couldn’t load the recording.', 'OK', { duration: 4000 }),
    });
  }
  newLead(n: string): void {
    this.router.navigate([], { relativeTo: this.route, queryParams: { newPhone: n, client: null }, queryParamsHandling: 'merge', replaceUrl: true })
      .then(() => this.goTab.emit('clients'));
  }
  call(n: string): void { this.dialer.dial(n).subscribe({ next: m => this.snack.open(m, '', { duration: 4000 }), error: e => this.snack.open(errText(e), 'OK', { duration: 5000 }) }); }
}
