import { Component, EventEmitter, Input, OnChanges, OnDestroy, Output, SimpleChanges, inject, signal } from '@angular/core';
import { CommonModule } from '@angular/common';
import { FormsModule } from '@angular/forms';
import { MatIconModule } from '@angular/material/icon';
import { MatButtonModule } from '@angular/material/button';
import { MatTooltipModule } from '@angular/material/tooltip';
import { MatProgressSpinnerModule } from '@angular/material/progress-spinner';
import { MatSnackBar } from '@angular/material/snack-bar';
import {
  CallCentreService, CcAgent, CcClientDetail, CcClientInput, CcDialer, CcFollowUp, CcMe, CcTimelineItem, WaTemplate,
  CC_COMPANIES, CC_PROVINCES, CC_STATUSES, CC_STATUS_LABEL, rands, talk, errText,
} from '../../services/call-centre.service';

/** One client: contact buttons, status, notes, follow-ups, ERP code links and the full timeline. clientId null = new lead. */
@Component({
  selector: 'app-cc-client-panel',
  standalone: true,
  imports: [CommonModule, FormsModule, MatIconModule, MatButtonModule, MatTooltipModule, MatProgressSpinnerModule],
  styleUrls: ['./cc-shared.scss'],
  template: `
    <div class="panel">
      <div class="p-head">
        <h2>{{ clientId ? (detail()?.client?.name ?? '…') : 'New lead' }}</h2>
        <button mat-icon-button (click)="closed.emit()" aria-label="Close"><mat-icon>close</mat-icon></button>
      </div>

      @if (editing()) {
        <form class="form" (ngSubmit)="save()">
          <label class="cc-field full">Business / person name *<input class="cc-input" name="name" [(ngModel)]="form.name" required /></label>
          <label class="cc-field">Contact person<input class="cc-input" name="cp" [(ngModel)]="form.contactPerson" /></label>
          <label class="cc-field">Type<input class="cc-input" name="type" [(ngModel)]="form.type" placeholder="Pharmacy, clinic, practice…" /></label>
          <label class="cc-field">Phone<input class="cc-input" name="phone" [(ngModel)]="form.phone" /></label>
          <label class="cc-field">Mobile<input class="cc-input" name="mobile" [(ngModel)]="form.mobile" /></label>
          <label class="cc-field">WhatsApp<input class="cc-input" name="wa" [(ngModel)]="form.whatsApp" placeholder="Same as mobile if empty" /></label>
          <label class="cc-field">Email<input class="cc-input" name="email" type="email" [(ngModel)]="form.email" /></label>
          <label class="cc-field">Province
            <select class="cc-select" name="prov" [(ngModel)]="form.province"><option [ngValue]="null">—</option>
              @for (p of provinces; track p) { <option [ngValue]="p">{{ p }}</option> }</select></label>
          <label class="cc-field">Town<input class="cc-input" name="town" [(ngModel)]="form.town" /></label>
          <label class="cc-field">Selling for
            <select class="cc-select" name="co" [(ngModel)]="form.company"><option [ngValue]="null">—</option>
              @for (c of companiesFor(); track c) { <option [ngValue]="c">{{ c }}</option> }</select></label>
          <label class="cc-field">Source<input class="cc-input" name="src" [(ngModel)]="form.source" placeholder="Cold call, referral, walk-in…" /></label>
          @if (!clientId && me.isSupervisor && agents.length) {
            <label class="cc-field">Agent
              <select class="cc-select" name="owner" [(ngModel)]="form.ownerUserId"><option [ngValue]="null">Me</option>
                @for (a of agents; track a.userId) { <option [ngValue]="a.userId">{{ a.name }}</option> }</select></label>
          }
          <label class="cc-field full">Notes<textarea class="cc-textarea" name="notes" [(ngModel)]="form.notes"></textarea></label>
          <div class="cc-row full">
            <span class="cc-spacer"></span>
            @if (clientId) { <button mat-button type="button" (click)="editing.set(false)">Cancel</button> }
            <button mat-flat-button color="primary" type="submit" [disabled]="busy() || !form.name.trim()">{{ clientId ? 'Save' : 'Add lead' }}</button>
          </div>
        </form>
      } @else if (detail()) { @let d = detail()!;
        <div class="cc-row">
          <select class="cc-select" [ngModel]="d.client.status" (ngModelChange)="setStatus($event)" aria-label="Status">
            @for (s of statuses; track s) { <option [value]="s">{{ label[s] }}</option> }
          </select>
          <span class="cc-muted">{{ d.ownerName }} · {{ d.client.company || 'any company' }} · {{ d.client.town || d.client.province || '' }}</span>
          <span class="cc-spacer"></span>
          <button mat-icon-button (click)="startEdit()" matTooltip="Edit details"><mat-icon>edit</mat-icon></button>
        </div>

        <div class="contact">
          @if (d.client.mobile) { <button mat-stroked-button (click)="call(d.client.mobile)"><mat-icon>smartphone</mat-icon>{{ d.client.mobile }}</button> }
          @if (d.client.phone) { <button mat-stroked-button (click)="call(d.client.phone)"><mat-icon>call</mat-icon>{{ d.client.phone }}</button> }
          @if (d.client.email) { <a mat-stroked-button [href]="'mailto:' + d.client.email"><mat-icon>mail</mat-icon>Email</a> }
          @if (d.client.whatsApp || d.client.mobile) {
            <button mat-stroked-button (click)="whatsapp.emit(d.client.whatsApp || d.client.mobile || '')" matTooltip="Open the chat with this number"><mat-icon>chat</mat-icon>WhatsApp</button>
            <button mat-stroked-button (click)="openStart()" matTooltip="Message them first, with an approved template"><mat-icon>send</mat-icon>Start WhatsApp</button>
          }
        </div>
        @if (starting()) {
          <div class="cc-card start">
            <div class="cc-muted">WhatsApp only lets a business message someone first with an approved template.</div>
            <select class="cc-select" [(ngModel)]="tplKey" (ngModelChange)="pickTpl()" aria-label="Template">
              <option value="">Choose a template…</option>
              @for (t of templates(); track t.name + t.language) { <option [value]="t.name + '|' + t.language">{{ t.name }} ({{ t.language }})</option> }
            </select>
            @if (tplBody()) { <div class="cc-summary">{{ tplBody() }}</div> }
            @for (p of tplParams; track $index) { <input class="cc-input" [(ngModel)]="tplParams[$index]" [placeholder]="'Value ' + ($index + 1)" /> }
            @if (!templates().length) { <div class="cc-muted">No approved templates found, or WhatsApp isn't set up yet.</div> }
            <div class="cc-row"><span class="cc-spacer"></span><button mat-button (click)="starting.set(false)">Cancel</button>
              <button mat-flat-button color="primary" (click)="startChat()" [disabled]="!tplKey || busy()">Send</button></div>
          </div>
        }
        @if (d.client.contactPerson) { <div class="cc-muted">Speak to {{ d.client.contactPerson }}</div> }

        <div class="cc-tiles small">
          <div class="cc-tile"><span class="lbl">This month</span><span class="val">{{ rands(d.salesThisMonth) }}</span></div>
          <div class="cc-tile"><span class="lbl">This year</span><span class="val">{{ rands(d.salesThisYear) }}</span></div>
        </div>

        @if (me.isSupervisor && agents.length) {
          <div class="cc-row">
            <span class="cc-muted">Agent</span>
            <select class="cc-select" [ngModel]="d.client.ownerUserId" (ngModelChange)="reassign($event)" aria-label="Agent">
              @for (a of agents; track a.userId) { <option [ngValue]="a.userId">{{ a.name }}</option> }
            </select>
          </div>
        }

        <section>
          <h4>ERP customer codes <span class="cc-muted">sales count from these codes</span></h4>
          @for (c of d.codes; track c.id) {
            <div class="cc-row code">
              <span class="cc-pill" [class.ok]="c.status === 'Linked'" [class.warn]="c.status === 'Pending'">{{ c.company }} {{ c.erpCode }}</span>
              <span class="cc-muted">{{ c.status === 'Pending' ? 'waiting for supervisor' : ('credited from ' + (c.creditFrom | date:'d MMM yyyy')) }}</span>
              <span class="cc-spacer"></span>
              <button mat-icon-button (click)="removeCode(c.id)" matTooltip="Remove link"><mat-icon>link_off</mat-icon></button>
            </div>
          }
          <div class="cc-row">
            <select class="cc-select" [(ngModel)]="codeCompany" aria-label="Company">
              @for (c of allCompanies; track c) { <option [value]="c">{{ c }}</option> }</select>
            <input class="cc-input" [(ngModel)]="codeValue" placeholder="ERP customer code" (keyup.enter)="addCode()" />
            <button mat-stroked-button (click)="addCode()" [disabled]="!codeValue.trim() || busy()">Link</button>
          </div>
        </section>

        <section>
          <h4>Follow-ups</h4>
          @for (f of followUps(); track f.id) {
            <div class="cc-row fu" [class.overdue]="f.overdue">
              <button mat-icon-button (click)="doneFollowUp(f)" matTooltip="Mark done"><mat-icon>radio_button_unchecked</mat-icon></button>
              <div class="main"><strong>{{ f.dueAt | date:'EEE d MMM, HH:mm' }}</strong> <span class="cc-muted">{{ f.note }}</span></div>
            </div>
          }
          <div class="cc-row">
            <input class="cc-input" type="datetime-local" [(ngModel)]="fuDue" aria-label="Due" />
            <input class="cc-input grow" [(ngModel)]="fuNote" placeholder="What to do" (keyup.enter)="addFollowUp()" />
            <button mat-stroked-button (click)="addFollowUp()" [disabled]="!fuDue || busy()">Add</button>
          </div>
        </section>

        <section>
          <h4>Add a note</h4>
          <textarea class="cc-textarea" [(ngModel)]="note" placeholder="What happened on the call, what they want…"></textarea>
          <div class="cc-row"><span class="cc-spacer"></span><button mat-stroked-button (click)="addNote()" [disabled]="!note.trim() || busy()">Save note</button></div>
        </section>

        <section>
          <h4>Timeline</h4>
          @if (!timeline().length) { <div class="cc-muted">Nothing yet.</div> }
          <div class="cc-list">
            @for (t of timeline(); track $index) {
              <div class="cc-item">
                <mat-icon class="t-ic">{{ icon(t) }}</mat-icon>
                <div class="main">
                  <div class="meta">{{ t.at | date:'d MMM yyyy, HH:mm' }} @if (t.by) { · {{ t.by }} }</div>
                  @switch (t.kind) {
                    @case ('call') {
                      <div class="title">{{ t.direction === 'Outbound' ? 'Called them' : 'They called' }} · {{ talk(t.talkSec) }} <span class="cc-muted">ext {{ t.extension }}</span>
                        @if (t.mood) { <span class="cc-pill">{{ t.mood }}</span> }</div>
                      @if (t.summary) { <div class="cc-summary">{{ t.summary }}</div> }
                      @if (t.hasRecording && t.callId) {
                        @if (audio()[t.callId]; as src) { <audio class="cc-audio" [src]="src" controls autoplay></audio> }
                        @else { <button class="cc-link" (click)="play(t.callId)"><mat-icon inline>play_circle</mat-icon> Play recording</button> }
                      }
                    }
                    @case ('invoice') { <div class="title">Invoice {{ t.company }} {{ t.number }} · {{ rands(t.net) }}</div><div class="text">{{ t.text }}</div> }
                    @case ('whatsapp') { <div class="title">WhatsApp {{ t.direction === 'in' ? 'from them' : 'to them' }}</div><div class="text">{{ t.text }}</div> }
                    @default { <div class="text">{{ t.text }}</div> }
                  }
                </div>
              </div>
            }
          </div>
        </section>
      } @else { <div class="cc-loading"><mat-spinner diameter="30"></mat-spinner></div> }
    </div>
  `,
  styles: [`
    .panel { display: grid; gap: 14px; }
    .p-head { display: flex; align-items: center; gap: 8px; }
    .p-head h2 { margin: 0; font-size: var(--text-xl); flex: 1; min-width: 0; overflow: hidden; text-overflow: ellipsis; }
    .form { display: grid; grid-template-columns: 1fr 1fr; gap: 10px; }
    .form .full { grid-column: 1 / -1; }
    .contact { display: flex; gap: 8px; flex-wrap: wrap; }
    .cc-tiles.small { grid-template-columns: 1fr 1fr; }
    section { border-top: 1px solid var(--color-line); padding-top: 10px; display: grid; gap: 8px; }
    h4 { margin: 0; font-size: var(--text-sm); display: flex; gap: 8px; align-items: baseline; }
    .grow { flex: 1; }
    .fu.overdue strong { color: var(--color-danger); }
    .fu .main { flex: 1; }
    .start { display: grid; gap: 8px; border-color: var(--color-primary); }
    .t-ic { color: var(--color-text-3); font-size: 20px; width: 20px; height: 20px; }
  `],
})
export class ClientPanelComponent implements OnChanges, OnDestroy {
  @Input() clientId: number | null = null;
  @Input({ required: true }) me!: CcMe;
  @Input() agents: CcAgent[] = [];
  /** Phone number to fill in on a new lead (e.g. from an unknown caller). */
  @Input() prefillPhone: string | null = null;
  @Output() closed = new EventEmitter<void>();
  @Output() changed = new EventEmitter<number>();
  @Output() whatsapp = new EventEmitter<string>();

  private api = inject(CallCentreService);
  private dialer = inject(CcDialer);
  private snack = inject(MatSnackBar);
  readonly rands = rands; readonly talk = talk;
  readonly statuses = CC_STATUSES; readonly label = CC_STATUS_LABEL; readonly provinces = CC_PROVINCES; readonly allCompanies = CC_COMPANIES;

  detail = signal<CcClientDetail | null>(null);
  timeline = signal<CcTimelineItem[]>([]);
  followUps = signal<CcFollowUp[]>([]);
  audio = signal<Record<number, string>>({});
  editing = signal(false);
  starting = signal(false);
  templates = signal<WaTemplate[]>([]);
  tplKey = ''; tplParams: string[] = [];
  busy = signal(false);
  form: CcClientInput = { name: '' };
  note = ''; fuDue = ''; fuNote = ''; codeValue = ''; codeCompany = 'PMT';

  companiesFor(): string[] { return this.me.companies.length ? this.me.companies : CC_COMPANIES; }

  ngOnChanges(ch: SimpleChanges): void {
    if (!ch['clientId']) return;
    this.revoke(); this.detail.set(null); this.timeline.set([]); this.followUps.set([]);
    if (this.clientId) { this.editing.set(false); this.load(); }
    else {
      const ph = (this.prefillPhone ?? '').trim();
      const mobile = /^(\+?27|0)[6-8]/.test(ph.replace(/\s/g, ''));
      this.form = { name: '', status: 'Lead', company: this.me.companies.length === 1 ? this.me.companies[0] : null, province: this.me.provinces[0] ?? null,
                    ownerUserId: null, phone: ph && !mobile ? ph : null, mobile: ph && mobile ? ph : null, source: ph ? 'Phone call' : null };
      this.editing.set(true);
    }
  }
  ngOnDestroy(): void { this.revoke(); }
  private revoke(): void { Object.values(this.audio()).forEach(u => URL.revokeObjectURL(u)); this.audio.set({}); }

  private fail = (e: any) => { this.busy.set(false); this.snack.open(errText(e), 'OK', { duration: 6000 }); };

  load(): void {
    const id = this.clientId!;
    this.api.client(id).subscribe({ next: d => { this.detail.set(d); this.codeCompany = d.client.company || this.companiesFor()[0]; }, error: this.fail });
    this.api.timeline(id).subscribe({ next: t => this.timeline.set(t), error: () => this.timeline.set([]) });
    this.api.followUps({ clientId: id }).subscribe({ next: f => this.followUps.set(f), error: () => this.followUps.set([]) });
  }

  startEdit(): void { const c = this.detail()!.client; this.form = { ...c }; this.editing.set(true); }

  save(): void {
    this.busy.set(true);
    const body = { ...this.form, name: this.form.name.trim() };
    if (this.clientId) {
      this.api.updateClient(this.clientId, body).subscribe({ next: () => { this.busy.set(false); this.editing.set(false); this.load(); this.changed.emit(this.clientId!); }, error: this.fail });
    } else {
      this.api.createClient(body).subscribe({ next: r => { this.busy.set(false); this.snack.open('Lead added.', '', { duration: 2000 }); this.changed.emit(r.id); }, error: this.fail });
    }
  }

  setStatus(s: string): void {
    const c = this.detail()!.client;
    this.api.updateClient(c.id, { ...c, status: s }).subscribe({ next: () => { this.load(); this.changed.emit(c.id); }, error: this.fail });
  }

  reassign(userId: number): void {
    this.api.reassign(this.clientId!, userId).subscribe({ next: () => { this.snack.open('Moved, with its open follow-ups.', '', { duration: 2500 }); this.load(); this.changed.emit(this.clientId!); }, error: this.fail });
  }

  addCode(): void {
    this.busy.set(true);
    this.api.addCode(this.clientId!, this.codeCompany, this.codeValue.trim()).subscribe({
      next: r => {
        this.busy.set(false); this.codeValue = '';
        this.snack.open(r.status === 'Pending' ? 'This buyer already orders privately, so a supervisor must approve the link.' : 'Linked. Sales count from today.', 'OK', { duration: 5000 });
        this.load(); this.changed.emit(this.clientId!);
      }, error: this.fail,
    });
  }
  removeCode(codeId: number): void {
    if (!confirm('Remove this ERP link? Sales on this code stop counting for this client.')) return;
    this.api.removeCode(this.clientId!, codeId).subscribe({ next: () => { this.load(); this.changed.emit(this.clientId!); }, error: this.fail });
  }

  addFollowUp(): void {
    this.busy.set(true);
    this.api.addFollowUp({ clientId: this.clientId, dueAt: this.fuDue, note: this.fuNote.trim() || undefined }).subscribe({
      next: () => { this.busy.set(false); this.fuDue = ''; this.fuNote = ''; this.load(); this.changed.emit(this.clientId!); }, error: this.fail,
    });
  }
  doneFollowUp(f: CcFollowUp): void {
    this.api.updateFollowUp(f.id, { done: true }).subscribe({ next: () => { this.load(); this.changed.emit(this.clientId!); }, error: this.fail });
  }

  addNote(): void {
    this.busy.set(true);
    this.api.addNote(this.clientId!, this.note.trim()).subscribe({ next: () => { this.busy.set(false); this.note = ''; this.load(); this.changed.emit(this.clientId!); }, error: this.fail });
  }

  openStart(): void {
    this.starting.set(true); this.tplKey = ''; this.tplParams = [];
    if (!this.templates().length) this.api.waTemplates().subscribe({ next: t => this.templates.set(t), error: () => {} });
  }
  private tpl(): WaTemplate | undefined { const [n, l] = this.tplKey.split('|'); return this.templates().find(t => t.name === n && t.language === l); }
  tplBody(): string { return this.tpl()?.bodyText ?? ''; }
  pickTpl(): void { this.tplParams = Array(this.tpl()?.paramCount ?? 0).fill(''); }
  startChat(): void {
    const t = this.tpl(); const c = this.detail()?.client; if (!t || !c) return;
    this.busy.set(true);
    this.api.waStart(c.id, t.name, t.language, this.tplParams.map(p => p.trim())).subscribe({
      next: () => { this.busy.set(false); this.starting.set(false); this.snack.open('Sent. Their reply will land in your WhatsApp chats.', '', { duration: 3000 }); this.load(); },
      error: this.fail,
    });
  }

  call(n: string): void { this.dialer.dial(n).subscribe({ next: m => this.snack.open(m, '', { duration: 4000 }), error: this.fail }); }

  play(callId: number): void {
    this.api.recording(callId).subscribe({
      next: b => this.audio.update(a => ({ ...a, [callId]: URL.createObjectURL(b) })),
      error: e => this.snack.open(e?.status === 403 ? 'Only the agent on the call or a supervisor can play this.' : 'Couldn’t load the recording.', 'OK', { duration: 4000 }),
    });
  }

  icon(t: CcTimelineItem): string {
    switch (t.kind) {
      case 'call': return t.direction === 'Outbound' ? 'call_made' : 'call_received';
      case 'invoice': return 'receipt_long';
      case 'whatsapp': return 'chat';
      case 'status': return 'flag';
      case 'code': return 'link';
      case 'reassigned': return 'swap_horiz';
      case 'created': return 'person_add';
      default: return 'sticky_note_2';
    }
  }
}
