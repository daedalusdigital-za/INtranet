import { Component, ElementRef, Input, OnDestroy, OnInit, ViewChild, computed, inject, signal } from '@angular/core';
import { CommonModule } from '@angular/common';
import { FormsModule } from '@angular/forms';
import { MatIconModule } from '@angular/material/icon';
import { MatButtonModule } from '@angular/material/button';
import { MatButtonToggleModule } from '@angular/material/button-toggle';
import { MatTooltipModule } from '@angular/material/tooltip';
import { MatProgressSpinnerModule } from '@angular/material/progress-spinner';
import { MatSnackBar } from '@angular/material/snack-bar';
import * as signalR from '@microsoft/signalr';
import { environment } from '../../../environments/environment';
import { CallCentreService, CcAgent, CcClient, CcMe, WaConversation, WaStatus, WaTemplate, WaThread, errText } from '../../services/call-centre.service';

/**
 * Shared inbox for the one call-centre WhatsApp number. Unassigned chats sit in a pool any agent can claim; replying
 * claims the chat. Free text is only allowed within 24 hours of the customer's last message; after that, a template.
 */
@Component({
  selector: 'app-cc-whatsapp-inbox',
  standalone: true,
  imports: [CommonModule, FormsModule, MatIconModule, MatButtonModule, MatButtonToggleModule, MatTooltipModule, MatProgressSpinnerModule],
  styleUrls: ['./cc-shared.scss'],
  template: `
    @if (!status()) { <div class="cc-loading"><mat-spinner diameter="30"></mat-spinner></div> }
    @else if (!status()!.configured && !status()!.conversations) {
      <div class="cc-card setup">
        <h3><mat-icon>chat</mat-icon>WhatsApp isn't connected yet</h3>
        <p>Every agent will share one WhatsApp Business number. Customers' messages land here, and agents reply from the intranet.</p>
        @if (me.isSupervisor) {
          <p>The admin needs to fill in <strong>Admin settings › Integrations › WhatsApp</strong>. Still missing:</p>
          <ul>@for (m of status()!.missing; track m) { <li>{{ m }}</li> }</ul>
          <p class="cc-muted">Then in Meta's app dashboard set the webhook URL to <code>{{ webhookUrl() }}</code>, use the same verify token, and subscribe to <em>messages</em>.</p>
        } @else { <p class="cc-muted">Ask the admin to finish the set-up.</p> }
      </div>
    } @else {
      <div class="inbox">
        <div class="list cc-card">
          <mat-button-toggle-group [value]="filter()" (change)="filter.set($event.value); loadList()" aria-label="Which chats">
            <mat-button-toggle value="mine">Mine</mat-button-toggle>
            <mat-button-toggle value="unassigned">Pool @if (unassigned()) { <span class="cc-pill warn">{{ unassigned() }}</span> }</mat-button-toggle>
            <mat-button-toggle value="all">All</mat-button-toggle>
          </mat-button-toggle-group>
          <input class="cc-input" [(ngModel)]="q" (keyup.enter)="loadList()" placeholder="Search number, name, text" aria-label="Search chats" />
          <div class="convs">
            @if (!convs().length) { <div class="cc-empty">No chats here.</div> }
            @for (c of convs(); track c.id) {
              <button class="conv" [class.sel]="c.id === selectedId()" (click)="select(c.id)">
                <div class="cc-row"><strong>{{ c.clientName || c.customerName || ('+' + c.customerNumber) }}</strong><span class="cc-spacer"></span>
                  <span class="cc-muted">{{ c.lastMessageAt | date:'d MMM HH:mm' }}</span></div>
                <div class="cc-row"><span class="prev">{{ c.lastPreview }}</span><span class="cc-spacer"></span>
                  @if (c.unreadCount) { <span class="cc-pill ok">{{ c.unreadCount }}</span> }</div>
                <div class="cc-muted">{{ c.assignedName || 'Unassigned' }} @if (!c.windowOpen) { · 24h window closed }</div>
              </button>
            }
          </div>
        </div>

        <div class="thread cc-card">
          @if (!thread()) { <div class="cc-empty"><mat-icon>forum</mat-icon>Pick a chat.</div> }
          @else {
            @let t = thread()!;
            <div class="t-head cc-row">
              <div><strong>{{ t.conversation.customerName || ('+' + t.conversation.customerNumber) }}</strong>
                <div class="cc-muted">+{{ t.conversation.customerNumber }}</div></div>
              <span class="cc-spacer"></span>
              @if (!t.conversation.assignedUserId) { <button mat-stroked-button (click)="claim()">Take this chat</button> }
              @if (me.isSupervisor && agents.length) {
                <select class="cc-select" [ngModel]="t.conversation.assignedUserId ?? null" (ngModelChange)="assign($event)" aria-label="Assign to">
                  <option [ngValue]="null">Unassigned</option>
                  @for (a of agents; track a.userId) { <option [ngValue]="a.userId">{{ a.name }}</option> }
                </select>
              }
              <button mat-icon-button (click)="toggleClosed()" [matTooltip]="t.conversation.status === 'closed' ? 'Reopen' : 'Close chat'">
                <mat-icon>{{ t.conversation.status === 'closed' ? 'unarchive' : 'archive' }}</mat-icon></button>
            </div>
            <div class="cc-row link-row">
              @if (t.conversation.clientId) { <span class="cc-pill info"><mat-icon>person</mat-icon>linked to a client</span>
                <button class="cc-link" (click)="link(null)">unlink</button> }
              @else {
                <span class="cc-muted">Not linked to a client.</span>
                <input class="cc-input" [(ngModel)]="clientQ" (keyup.enter)="findClients()" placeholder="Find client to link" />
                <button mat-button (click)="findClients()">Find</button>
                @for (c of clientHits(); track c.id) { <button mat-stroked-button (click)="link(c.id)">{{ c.name }}</button> }
              }
            </div>
            <div class="msgs" #msgs>
              @for (m of t.messages; track m.id) {
                <div class="msg" [class.out]="m.direction === 'out'">
                  @if (m.hasMedia) {
                    @if (media()[m.id]; as src) {
                      @if (m.type === 'image') { <img [src]="src" alt="" class="m-img" /> }
                      @else { <a [href]="src" [download]="m.mediaFileName || 'file'" class="cc-link"><mat-icon inline>download</mat-icon> {{ m.mediaFileName || m.type }}</a> }
                    } @else { <button class="cc-link" (click)="loadMedia(m.id)"><mat-icon inline>attachment</mat-icon> Open {{ m.type }}</button> }
                  }
                  @if (m.body) { <div class="m-body">{{ m.body }}</div> }
                  <div class="m-meta">{{ m.at | date:'d MMM HH:mm' }} @if (m.sentByName) { · {{ m.sentByName }} }
                    @if (m.direction === 'out') { · <span [class.err]="m.status === 'failed'" [matTooltip]="m.error || ''">{{ m.status }}</span> }</div>
                </div>
              }
            </div>
            @if (t.conversation.canReply || !t.conversation.assignedUserId) {
              @if (t.conversation.windowOpen && !useTemplate()) {
                <div class="compose">
                  <textarea class="cc-textarea" [(ngModel)]="text" placeholder="Type a reply…" (keydown.control.enter)="send()"></textarea>
                  <div class="cc-row"><span class="cc-muted">Window open until {{ t.conversation.windowEndsAt | date:'d MMM HH:mm' }}</span>
                    <span class="cc-spacer"></span><button class="cc-link" (click)="useTemplate.set(true); loadTemplates()">Use a template</button>
                    <button mat-flat-button color="primary" (click)="send()" [disabled]="!text.trim() || busy()"><mat-icon>send</mat-icon>Send</button></div>
                </div>
              } @else {
                <div class="compose">
                  @if (!t.conversation.windowOpen) { <div class="cc-muted">It's been more than 24 hours since they last wrote, so WhatsApp only allows an approved template.</div> }
                  <div class="cc-row">
                    <select class="cc-select" [(ngModel)]="tplName" (ngModelChange)="pickTemplate()" aria-label="Template">
                      <option value="">Choose a template…</option>
                      @for (tp of templates(); track tp.name + tp.language) { <option [value]="tp.name + '|' + tp.language">{{ tp.name }} ({{ tp.language }})</option> }
                    </select>
                    @for (p of tplParams; track $index) { <input class="cc-input" [(ngModel)]="tplParams[$index]" [placeholder]="ph($index)" /> }
                    <span class="cc-spacer"></span>
                    @if (t.conversation.windowOpen) { <button mat-button (click)="useTemplate.set(false)">Free text</button> }
                    <button mat-flat-button color="primary" (click)="sendTemplate()" [disabled]="!tplName || busy()">Send template</button>
                  </div>
                  @if (tplPreview()) { <div class="cc-summary">{{ tplPreview() }}</div> }
                  @if (!templates().length) { <div class="cc-muted">No approved templates found in the WhatsApp Business account.</div> }
                </div>
              }
            } @else { <div class="cc-muted">This chat belongs to {{ convAssignee() }}.</div> }
          }
        </div>
      </div>
    }
  `,
  styles: [`
    .setup p { margin: 6px 0; } .setup code { background: var(--color-surface-2); padding: 2px 6px; border-radius: 4px; }
    .inbox { display: grid; grid-template-columns: 320px 1fr; gap: 14px; height: calc(100vh - 290px); min-height: 480px; }
    .list { display: grid; grid-template-rows: auto auto 1fr; gap: 8px; padding: 10px; min-height: 0; }
    .convs { overflow-y: auto; display: grid; align-content: start; gap: 4px; }
    .conv { text-align: left; border: 1px solid transparent; background: none; border-radius: var(--radius-sm); padding: 8px; cursor: pointer; font: inherit; color: var(--color-text); display: grid; gap: 2px; }
    .conv:hover { background: var(--color-surface-2); } .conv.sel { border-color: var(--color-primary); background: var(--color-primary-soft); }
    .prev { font-size: var(--text-sm); color: var(--color-text-2); overflow: hidden; text-overflow: ellipsis; white-space: nowrap; max-width: 230px; }
    .thread { display: grid; grid-template-rows: auto auto 1fr auto; gap: 8px; min-height: 0; }
    .link-row { font-size: var(--text-sm); }
    .msgs { overflow-y: auto; display: flex; flex-direction: column; gap: 6px; padding: 8px; background: var(--color-surface-2); border-radius: var(--radius-md); }
    .msg { max-width: 72%; align-self: flex-start; background: var(--color-surface); border-radius: 10px; padding: 6px 10px; box-shadow: 0 1px 1px rgba(0,0,0,.06); }
    .msg.out { align-self: flex-end; background: #dcf8c6; color: #111; }
    .m-body { white-space: pre-wrap; word-break: break-word; }
    .m-meta { font-size: 11px; color: var(--color-text-3); margin-top: 2px; text-align: right; }
    .msg.out .m-meta { color: #4b5563; }
    .err { color: var(--color-danger); font-weight: 700; }
    .m-img { max-width: 260px; max-height: 260px; border-radius: 6px; display: block; }
    .compose { display: grid; gap: 6px; }
    @media (max-width: 1000px) { .inbox { grid-template-columns: 1fr; height: auto; } }
  `],
})
export class WhatsAppInboxComponent implements OnInit, OnDestroy {
  @Input({ required: true }) me!: CcMe;
  @Input() agents: CcAgent[] = [];
  @Input() initialSearch = '';
  @ViewChild('msgs') msgsEl?: ElementRef<HTMLDivElement>;

  private api = inject(CallCentreService);
  private snack = inject(MatSnackBar);
  status = signal<WaStatus | null>(null);
  convs = signal<WaConversation[]>([]);
  unassigned = signal(0);
  filter = signal<'mine' | 'unassigned' | 'all'>('mine');
  selectedId = signal<number | null>(null);
  thread = signal<WaThread | null>(null);
  media = signal<Record<number, string>>({});
  templates = signal<WaTemplate[]>([]);
  clientHits = signal<CcClient[]>([]);
  useTemplate = signal(false);
  busy = signal(false);
  q = ''; text = ''; clientQ = ''; tplName = ''; tplParams: string[] = [];
  private hub?: signalR.HubConnection;

  webhookUrl = computed(() => location.origin + (this.status()?.webhookPath ?? '/api/whatsapp/webhook'));
  convAssignee(): string { return this.convs().find(c => c.id === this.selectedId())?.assignedName || 'another agent'; }

  ngOnInit(): void {
    this.q = this.initialSearch;
    if (this.initialSearch) this.filter.set('all');
    this.api.waStatus().subscribe({
      next: s => { this.status.set(s); if (s.configured || s.conversations) { this.loadList(true); this.connect(); } },
      error: e => this.snack.open(errText(e), 'OK', { duration: 5000 }),
    });
  }

  ngOnDestroy(): void {
    this.hub?.stop().catch(() => {});
    Object.values(this.media()).forEach(u => URL.revokeObjectURL(u));
  }

  private connect(): void {
    this.hub = new signalR.HubConnectionBuilder()
      .withUrl(`${environment.apiUrl.replace('/api', '')}/hubs/call-centre`, {
        accessTokenFactory: () => localStorage.getItem('token') || '',
        skipNegotiation: true, transport: signalR.HttpTransportType.WebSockets,
      })
      .withAutomaticReconnect().build();
    this.hub.on('wa', (e: { conversationId: number }) => {
      this.loadList();
      if (e?.conversationId === this.selectedId()) this.loadThread(false);
    });
    this.hub.start().catch(err => console.warn('Call Centre hub not connected', err));
  }

  loadList(openFirst = false): void {
    this.api.waConversations(this.filter(), this.q.trim() || undefined).subscribe({
      next: r => {
        this.convs.set(r.conversations); this.unassigned.set(r.unassigned);
        if (openFirst && this.initialSearch && r.conversations.length) this.select(r.conversations[0].id);
      },
      error: () => {},
    });
  }

  select(id: number): void { this.selectedId.set(id); this.text = ''; this.clientHits.set([]); this.useTemplate.set(false); this.loadThread(true); }

  loadThread(scroll: boolean): void {
    const id = this.selectedId(); if (!id) return;
    this.api.waThread(id).subscribe({
      next: t => {
        this.thread.set(t);
        if (!t.conversation.windowOpen) { this.useTemplate.set(true); this.loadTemplates(); }
        if (scroll) setTimeout(() => { const el = this.msgsEl?.nativeElement; if (el) el.scrollTop = el.scrollHeight; });
        this.convs.update(cs => cs.map(c => c.id === id ? { ...c, unreadCount: 0 } : c));
      },
      error: e => this.snack.open(errText(e), 'OK', { duration: 4000 }),
    });
  }

  private after = (msg?: string) => { this.busy.set(false); if (msg) this.snack.open(msg, '', { duration: 2000 }); this.loadThread(true); this.loadList(); };
  private fail = (e: any) => { this.busy.set(false); this.snack.open(errText(e), 'OK', { duration: 6000 }); };

  claim(): void { this.api.waClaim(this.selectedId()!).subscribe({ next: () => this.after('It’s yours.'), error: this.fail }); }
  assign(userId: number | null): void { this.api.waAssign(this.selectedId()!, userId).subscribe({ next: () => this.after('Reassigned.'), error: this.fail }); }
  toggleClosed(): void {
    const closed = this.thread()?.conversation.status === 'closed';
    this.api.waSetStatus(this.selectedId()!, closed ? 'open' : 'closed').subscribe({ next: () => this.after(closed ? 'Reopened.' : 'Closed.'), error: this.fail });
  }
  findClients(): void {
    if (!this.clientQ.trim()) return;
    this.api.clients({ q: this.clientQ.trim() }).subscribe({ next: r => this.clientHits.set(r.slice(0, 5)), error: this.fail });
  }
  link(clientId: number | null): void { this.api.waLink(this.selectedId()!, clientId).subscribe({ next: () => { this.clientHits.set([]); this.clientQ = ''; this.after(); }, error: this.fail }); }

  send(): void {
    const t = this.text.trim(); if (!t) return;
    this.busy.set(true);
    this.api.waSend(this.selectedId()!, t).subscribe({
      next: () => { this.text = ''; this.after(); },
      error: e => { if (e?.error?.code === 'outside24h') { this.useTemplate.set(true); this.loadTemplates(); } this.fail(e); },
    });
  }

  loadTemplates(): void { if (!this.templates().length) this.api.waTemplates().subscribe({ next: t => this.templates.set(t), error: () => {} }); }
  private chosen(): WaTemplate | undefined { const [n, l] = this.tplName.split('|'); return this.templates().find(t => t.name === n && t.language === l); }
  tplPreview(): string { return this.chosen()?.bodyText ?? ''; }
  ph(i: number): string { return 'Value ' + (i + 1); }
  pickTemplate(): void { this.tplParams = Array(this.chosen()?.paramCount ?? 0).fill(''); }
  sendTemplate(): void {
    const t = this.chosen(); if (!t) return;
    this.busy.set(true);
    this.api.waTemplate(this.selectedId()!, t.name, t.language, this.tplParams.map(p => p.trim())).subscribe({ next: () => { this.tplName = ''; this.tplParams = []; this.after('Template sent.'); }, error: this.fail });
  }

  loadMedia(id: number): void {
    this.api.waMedia(id).subscribe({ next: b => this.media.update(m => ({ ...m, [id]: URL.createObjectURL(b) })), error: () => this.snack.open('That file is no longer available.', 'OK', { duration: 4000 }) });
  }
}
