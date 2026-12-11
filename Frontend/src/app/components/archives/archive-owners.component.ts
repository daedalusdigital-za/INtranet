import { Component, Input, OnDestroy, OnInit, computed, inject, signal } from '@angular/core';
import { CommonModule } from '@angular/common';
import { FormsModule } from '@angular/forms';
import { HttpClient } from '@angular/common/http';
import { RouterLink } from '@angular/router';
import { MatIconModule } from '@angular/material/icon';
import { NavbarComponent } from '../shared/navbar/navbar.component';
import { PageHeaderComponent } from '../../ui/page-header/page-header.component';
import { ConfirmService } from '../../ui/confirm.service';
import { ToastService } from '../../ui/toast.service';
import { environment } from '../../../environments/environment';

type LinkStatus = 'auto_matched' | 'needs_review' | 'confirmed' | 'rejected' | 'unreadable';

interface LinkRow {
  id: number; relativePath: string; fileName: string; company?: string; sizeBytes: number;
  detectedOwnerName?: string; detectedOwnerEmail?: string; userId?: number; userName?: string; userEmail?: string;
  confidence: number; status: LinkStatus; reason?: string; error?: string; hasAiOpinion: boolean;
  scannedAt?: string; reviewedAt?: string; reviewedBy?: string;
}
interface AddressCount { address: string; name?: string; count: number; }
interface Candidate { userId: number; name: string; email: string; score: number; why: string[]; }
interface Evidence {
  fileHint?: { local?: string; domain?: string; guessedEmail?: string };
  storeName?: string; topFolders?: string[]; totalMessages?: number; foldersSampled?: number;
  receivedSampled?: number; sentSampled?: number; received?: AddressCount[]; sent?: AddressCount[];
  ownerSource?: string; candidates?: Candidate[]; seconds?: number; note?: string; error?: string;
}
interface AiOpinion { model?: string; userId?: number; ownerName?: string; ownerEmail?: string; confidence?: number; reason?: string; agrees?: boolean; }
interface LinkEvent { id: number; at: string; actor: string; action: string; detail?: string; confidence?: number; }
interface LinkDetail extends LinkRow { evidence?: Evidence; aiOpinion?: AiOpinion; events: LinkEvent[]; fileModifiedAt?: string; scannedBy?: string; }
interface ScanStatus {
  running: boolean; phase: string; mode?: string; startedAt?: string; finishedAt?: string; startedBy?: string;
  total: number; scanned: number; skipped: number; autoMatched: number; needsReview: number; unreadable: number;
  aiTotal: number; aiDone: number; aiModel?: string; aiNote?: string; current: string[]; error?: string;
}
interface UserOption { id: number; name: string; email: string; }

const STATUS_LABEL: Record<LinkStatus, string> = {
  needs_review: 'Needs review', auto_matched: 'Matched by Overseer', confirmed: 'Confirmed', rejected: 'No owner', unreadable: 'Could not read',
};

/**
 * Admin › Email archive owners. Overseer links each NAS PST archive to the intranet user it belongs to;
 * strong matches show on that user's Email Archive page straight away, the rest wait here for an admin.
 */
@Component({
  selector: 'app-archive-owners',
  standalone: true,
  imports: [CommonModule, FormsModule, RouterLink, MatIconModule, NavbarComponent, PageHeaderComponent],
  template: `
@if (!embedded) { <app-navbar></app-navbar> }
<div class="ao" [class.embedded]="embedded">
  @if (!embedded) {
    <app-page-header [crumbs]="['Admin', 'Email archives']" title="Email archive owners" icon="manage_accounts"
      subtitle="Overseer reads each archive's header metadata and links it to its owner. Check the ones it was not sure about.">
      <a class="btn ghost" routerLink="/archives"><mat-icon>archive</mat-icon> Email archives</a>
    </app-page-header>
  }

  <!-- Overview: linked, not linked, not scanned yet -->
  <div class="tiles" aria-label="Archive owners overview">
    <button class="tile ok" (click)="setStatus('linked')" [class.on]="status() === 'linked'">
      <span class="t-n">{{ linked() }}</span><span class="t-l">Linked to a user</span>
      <span class="t-s">{{ linkedUsers() }} {{ linkedUsers() === 1 ? 'person' : 'people' }} see their archives</span>
    </button>
    <button class="tile warn" (click)="setStatus('needs_review')" [class.on]="status() === 'needs_review'">
      <span class="t-n">{{ countFor('needs_review') }}</span><span class="t-l">Needs review</span>
      <span class="t-s">Overseer was not sure</span>
    </button>
    <button class="tile" (click)="setStatus('unlinked')" [class.on]="status() === 'unlinked'">
      <span class="t-n">{{ total() - linked() }}</span><span class="t-l">Not linked</span>
      <span class="t-s">{{ countFor('rejected') }} no owner · {{ countFor('unreadable') }} could not read</span>
    </button>
    <div class="tile muted-tile">
      <span class="t-n">{{ notScanned() ?? '—' }}</span><span class="t-l">Not scanned yet</span>
      <span class="t-s">{{ onNas() != null ? onNas() + ' archives on the NAS' : 'NAS not reachable' }}</span>
      <div class="bar" [attr.aria-label]="coverage() + '% of NAS archives scanned'"><span [style.width.%]="coverage()"></span></div>
    </div>
  </div>

  <!-- Overseer run -->
  <section class="card scan" aria-label="Overseer scan">
    <div class="scan-main">
      <div class="scan-title"><mat-icon>smart_toy</mat-icon> Overseer</div>
      @if (scan(); as s) {
        @if (s.running) {
          <div class="scan-line">
            {{ s.phase === 'overseer' ? 'Asking ' + (s.aiModel || 'Overseer') + ' about archives that need review' : s.phase === 'listing' ? 'Listing archives on the NAS' : 'Reading archives' }}…
            @if (s.phase === 'overseer') { {{ s.aiDone }} of {{ s.aiTotal }} } @else { {{ s.scanned }} of {{ s.total }} }
          </div>
          <div class="bar" role="progressbar" [attr.aria-valuenow]="pct(s)" aria-valuemin="0" aria-valuemax="100"><span [style.width.%]="pct(s)"></span></div>
          @if (s.current.length) { <div class="scan-sub">Now: {{ s.current.join(' · ') }}</div> }
        } @else if (s.phase !== 'idle') {
          <div class="scan-line">Last run {{ s.phase }} {{ s.finishedAt | date:'d MMM, HH:mm' }}{{ s.startedBy ? ' (started by ' + s.startedBy + ')' : '' }}:
            {{ s.scanned }} read, {{ s.autoMatched }} matched, {{ s.needsReview }} need review, {{ s.unreadable }} could not be read{{ s.aiDone ? ', ' + s.aiDone + ' Overseer opinions' : '' }}.</div>
        } @else {
          <div class="scan-line">Not run since the backend started. New and changed archives are read; admin decisions are never changed.</div>
        }
        @if (s.aiNote) { <div class="scan-sub warn">{{ s.aiNote }}</div> }
        @if (s.error) { <div class="scan-sub err">{{ s.error }}</div> }
      }
    </div>
    <div class="scan-actions">
      <label class="chk"><input type="checkbox" [(ngModel)]="askOverseer"> Ask Overseer's model about unclear ones</label>
      @if (scan()?.running) {
        <button class="btn" (click)="stopScan()"><mat-icon>stop</mat-icon> Stop</button>
      } @else {
        <button class="btn" (click)="startScan('all')" title="Read every archive again, except ones an admin decided">Rescan all</button>
        <button class="btn primary" (click)="startScan('new')"><mat-icon>play_arrow</mat-icon> Scan new archives</button>
      }
    </div>
  </section>

  <!-- Filters -->
  <div class="filters" role="tablist" aria-label="Filter by status">
    @for (f of filters; track f.key) {
      <button role="tab" class="pill" [class.on]="status() === f.key" [attr.aria-selected]="status() === f.key" (click)="setStatus(f.key)">
        {{ f.label }} <span class="n">{{ countFor(f.key) }}</span>
      </button>
    }
    <input class="search" type="search" placeholder="Search file, owner or user" [ngModel]="q()" (ngModelChange)="q.set($event); reloadSoon()" aria-label="Search archives">
  </div>

  <div class="split">
    <!-- List -->
    <div class="card list" aria-label="Archives">
      @if (loading() && !rows().length) { <div class="empty">Loading…</div> }
      @if (!loading() && !rows().length) { <div class="empty">{{ total() ? 'Nothing here.' : 'No archives scanned yet. Run Overseer to read the NAS.' }}</div> }
      @for (r of rows(); track r.id) {
        <button class="row" [class.sel]="selected()?.id === r.id" (click)="open(r)">
          <div class="r-file">
            <div class="r-name">{{ r.fileName }}</div>
            <div class="r-path">{{ r.company || 'Archives' }} · {{ size(r.sizeBytes) }}</div>
          </div>
          <div class="r-owner">
            <div>{{ r.detectedOwnerEmail || '—' }}</div>
            @if (r.detectedOwnerName) { <div class="muted">{{ r.detectedOwnerName }}</div> }
          </div>
          <div class="r-user">
            @if (r.userName) { <div>{{ r.userName }}</div><div class="muted">{{ r.userEmail }}</div> } @else { <span class="muted">No user</span> }
          </div>
          <div class="r-conf" [title]="'Confidence ' + (r.confidence * 100 | number:'1.0-0') + '%'">
            <div class="meter"><span [style.width.%]="r.confidence * 100" [class]="tone(r.confidence)"></span></div>
            <span class="muted">{{ r.confidence * 100 | number:'1.0-0' }}%</span>
          </div>
          <span class="chip" [class]="'chip s-' + r.status">{{ label(r.status) }}</span>
        </button>
      }
    </div>

    <!-- Detail -->
    <aside class="card detail" aria-label="Archive evidence">
      @if (!selected()) {
        <div class="empty">Pick an archive to see Overseer's evidence and decide who owns it.</div>
      } @else {
        @let d = selected()!;
        <h2>{{ d.fileName }}</h2>
        <div class="muted path">{{ d.relativePath }}</div>
        <span class="chip" [class]="'chip s-' + d.status">{{ label(d.status) }}</span>
        @if (d.reviewedBy) { <span class="muted small"> by {{ d.reviewedBy }}, {{ d.reviewedAt | date:'d MMM HH:mm' }}</span> }

        <p class="reason">{{ d.status === 'unreadable' ? (d.error || d.reason) : d.reason }}</p>

        <!-- Decide -->
        <div class="decide">
          <label for="ao-user">Owner</label>
          <select id="ao-user" [(ngModel)]="pickUserId">
            <option [ngValue]="null">Choose a user…</option>
            @for (u of users(); track u.id) { <option [ngValue]="u.id">{{ u.name }} · {{ u.email }}</option> }
          </select>
          <div class="decide-btns">
            <button class="btn primary" [disabled]="busy() || !pickUserId" (click)="confirm(d)">
              <mat-icon>check</mat-icon> {{ pickUserId && pickUserId !== d.userId ? 'Assign to this user' : 'Confirm owner' }}
            </button>
            <button class="btn" [disabled]="busy() || d.status === 'rejected'" (click)="reject(d)" title="This archive belongs to nobody on the intranet">No owner</button>
            @if (d.userId && (d.status === 'auto_matched' || d.status === 'confirmed')) {
              <button class="btn" [disabled]="busy()" (click)="unlink(d)" title="Take it away from the user and put it back for review">Unlink</button>
            }
            @if (d.status !== 'confirmed' && d.status !== 'rejected') {
              <button class="btn" [disabled]="busy()" (click)="rescan(d)" title="Read this archive again now">Rescan</button>
            }
          </div>
        </div>

        @if (d.aiOpinion; as ai) {
          <h3><mat-icon>smart_toy</mat-icon> {{ ai.model || 'Overseer' }} says</h3>
          <p class="ai">{{ ai.userId ? 'Owner: ' + userLabel(ai.userId) : 'Not sure who owns it' }}
            @if (ai.confidence != null) { <span class="muted">({{ ai.confidence * 100 | number:'1.0-0' }}% sure)</span> }
            @if (ai.agrees) { <span class="agree">agrees with the rules</span> }
            <br><span class="muted">{{ ai.reason }}</span></p>
        }

        @if (d.evidence; as ev) {
          <h3>Evidence</h3>
          <dl class="ev">
            @if (ev.fileHint?.guessedEmail) { <dt>File name suggests</dt><dd>{{ ev.fileHint?.guessedEmail }}</dd> }
            @if (ev.ownerSource) { <dt>Owner address from</dt><dd>{{ ev.ownerSource }}</dd> }
            <dt>Mail received by</dt>
            <dd>@for (a of ev.received || []; track a.address) { <div>{{ a.address }}@if (a.name && a.name !== a.address) { <span class="muted"> "{{ a.name }}"</span> } <span class="muted">× {{ a.count }}</span></div> } @empty { <span class="muted">nothing sampled</span> }
              <span class="muted small">{{ ev.receivedSampled || 0 }} messages sampled</span></dd>
            <dt>Sent folder</dt>
            <dd>@for (a of ev.sent || []; track a.address) { <div>{{ a.address }}@if (a.name && a.name !== a.address) { <span class="muted"> "{{ a.name }}"</span> } <span class="muted">× {{ a.count }}</span></div> } @empty { <span class="muted">nothing sampled</span> }
              <span class="muted small">{{ ev.sentSampled || 0 }} messages sampled</span></dd>
            @if (ev.topFolders?.length) { <dt>Folders</dt><dd class="small">{{ ev.topFolders?.join(', ') }}</dd> }
            @if (ev.totalMessages) { <dt>Messages</dt><dd>{{ ev.totalMessages | number }}</dd> }
            @if (ev.note) { <dt>Note</dt><dd>{{ ev.note }}</dd> }
          </dl>
          @if (ev.candidates?.length) {
            <h3>Candidates</h3>
            @for (c of ev.candidates; track c.userId) {
              <button class="cand" (click)="pickUserId = c.userId" [class.on]="pickUserId === c.userId">
                <span><b>{{ c.name }}</b> <span class="muted">{{ c.email }}</span></span>
                <span class="muted">{{ c.score * 100 | number:'1.0-0' }}%</span>
                <span class="small muted why">{{ c.why.join('; ') }}</span>
              </button>
            }
          }
        }

        <h3>Log</h3>
        <ol class="log">
          @for (e of d.events; track e.id) {
            <li><span class="muted small">{{ e.at | date:'d MMM HH:mm' }}</span> <b>{{ e.actor }}</b> {{ e.action.replace('_', ' ') }}<br><span class="small">{{ e.detail }}</span></li>
          }
        </ol>
      }
    </aside>
  </div>
</div>
  `,
  styles: [`
:host { display: block; }
.ao { padding: 20px 28px 40px; background: var(--color-canvas); min-height: calc(100vh - 64px); color: var(--color-text); box-sizing: border-box; }
.ao.embedded { padding: 0; min-height: 0; background: transparent; }
.ao.embedded .list { max-height: 60vh; }
.tiles { display: grid; grid-template-columns: repeat(auto-fit, minmax(190px, 1fr)); gap: 12px; margin: 16px 0 4px; }
.tile { display: flex; flex-direction: column; gap: 2px; text-align: left; padding: 14px 16px; border: 1px solid var(--color-line); border-radius: var(--radius-md);
  background: var(--color-surface); color: var(--color-text); font: inherit; }
button.tile { cursor: pointer; }
button.tile:hover, .tile.on { border-color: var(--color-primary); }
.tile.on { box-shadow: inset 0 -3px 0 var(--color-primary); }
.tile:focus-visible { outline: 2px solid var(--color-focus); outline-offset: 1px; }
.t-n { font-size: var(--text-3xl); font-weight: 700; line-height: 1.1; font-variant-numeric: tabular-nums; }
.tile.ok .t-n { color: var(--color-success, #2e7d32); }
.tile.warn .t-n { color: var(--color-warning, #b26b00); }
.t-l { font-weight: 600; font-size: var(--text-sm); }
.t-s { font-size: var(--text-xs); color: var(--color-text-3); }
.card { background: var(--color-surface); border: 1px solid var(--color-line); border-radius: var(--radius-md); }
.btn { display: inline-flex; align-items: center; gap: 6px; padding: 8px 14px; border-radius: var(--radius-control); border: 1px solid var(--color-line);
  background: var(--color-surface); color: var(--color-text); cursor: pointer; font-size: var(--text-sm); text-decoration: none; }
.btn mat-icon { font-size: 18px; width: 18px; height: 18px; }
.btn:hover:not(:disabled) { border-color: var(--color-primary); }
.btn:disabled { opacity: .5; cursor: default; }
.btn.primary { background: var(--color-primary); color: var(--color-on-primary); border-color: var(--color-primary); }
.btn.primary:hover:not(:disabled) { background: var(--color-primary-hover); }
.btn:focus-visible, .pill:focus-visible, .row:focus-visible, .cand:focus-visible { outline: 2px solid var(--color-focus); outline-offset: 1px; }
.muted { color: var(--color-text-3); }
.small { font-size: var(--text-xs); }
.err { color: var(--color-danger); }
.warn { color: var(--color-warning, #b26b00); }

.scan { display: flex; gap: 20px; align-items: center; justify-content: space-between; padding: 16px 20px; margin: 16px 0; flex-wrap: wrap; }
.scan-main { flex: 1; min-width: 280px; }
.scan-title { display: flex; align-items: center; gap: 6px; font-weight: 600; margin-bottom: 4px; }
.scan-line { font-size: var(--text-sm); }
.scan-sub { font-size: var(--text-xs); color: var(--color-text-3); margin-top: 4px; word-break: break-all; }
.bar { height: 6px; background: var(--color-surface-2); border-radius: 3px; margin-top: 8px; overflow: hidden; }
.bar span { display: block; height: 100%; background: var(--color-primary); transition: width .4s; }
.scan-actions { display: flex; gap: 8px; align-items: center; flex-wrap: wrap; }
.chk { font-size: var(--text-sm); display: inline-flex; gap: 6px; align-items: center; margin-right: 8px; }

.filters { display: flex; gap: 8px; align-items: center; flex-wrap: wrap; margin-bottom: 12px; }
.pill { border: 1px solid var(--color-line); background: var(--color-surface); color: var(--color-text); padding: 6px 12px; border-radius: 999px; cursor: pointer; font-size: var(--text-sm); }
.pill.on { background: var(--color-primary); color: var(--color-on-primary); border-color: var(--color-primary); }
.pill .n { opacity: .75; margin-left: 4px; }
.search { margin-left: auto; padding: 8px 12px; border: 1px solid var(--color-line); border-radius: var(--radius-control); background: var(--color-surface); color: var(--color-text); min-width: 240px; }

.split { display: grid; grid-template-columns: minmax(0, 1.6fr) minmax(320px, 1fr); gap: 16px; align-items: start; }
@media (max-width: 1100px) { .split { grid-template-columns: 1fr; } }
.list { max-height: calc(100vh - 330px); overflow-y: auto; }
.row { display: grid; grid-template-columns: minmax(0, 1.4fr) minmax(0, 1.2fr) minmax(0, 1.1fr) 90px 150px; gap: 12px; align-items: center; width: 100%;
  text-align: left; padding: 10px 14px; border: 0; border-bottom: 1px solid var(--color-line); background: transparent; color: var(--color-text); cursor: pointer; font-size: var(--text-sm); }
.row:hover { background: var(--color-surface-2); }
.row.sel { background: var(--color-surface-2); box-shadow: inset 3px 0 0 var(--color-primary); }
.r-name { font-weight: 600; word-break: break-all; }
.r-path, .r-owner .muted, .r-user .muted { font-size: var(--text-xs); }
.r-owner, .r-user { word-break: break-all; }
.r-conf { display: flex; flex-direction: column; gap: 2px; font-size: var(--text-xs); }
.meter { height: 6px; background: var(--color-surface-2); border-radius: 3px; overflow: hidden; }
.meter span { display: block; height: 100%; }
.meter .hi { background: var(--color-success, #2e7d32); } .meter .mid { background: var(--color-warning, #ed6c02); } .meter .lo { background: var(--color-danger, #c62828); }
.chip { justify-self: start; font-size: var(--text-xs); padding: 3px 9px; border-radius: 999px; border: 1px solid var(--color-line); white-space: nowrap; }
.s-needs_review { background: #fff4e5; color: #8a4b00; border-color: #f3c27a; }
.s-auto_matched { background: #e8f1fd; color: #0b4a8b; border-color: #9cc2ef; }
.s-confirmed { background: #e8f5e9; color: #1b5e20; border-color: #9ccc9f; }
.s-rejected { background: var(--color-surface-2); color: var(--color-text-3); }
.s-unreadable { background: #fdecea; color: #8e1c1c; border-color: #efa7a7; }
.empty { padding: 28px; text-align: center; color: var(--color-text-3); }

.detail { padding: 18px 20px; position: sticky; top: 12px; max-height: calc(100vh - 120px); overflow-y: auto; }
.detail h2 { margin: 0 0 2px; font-size: var(--text-xl); word-break: break-all; }
.detail h3 { display: flex; align-items: center; gap: 6px; font-size: var(--text-sm); text-transform: uppercase; letter-spacing: .04em; color: var(--color-text-3); margin: 18px 0 8px; }
.detail h3 mat-icon { font-size: 18px; width: 18px; height: 18px; }
.path { font-size: var(--text-xs); word-break: break-all; margin-bottom: 8px; }
.reason { font-size: var(--text-sm); margin: 10px 0; }
.decide { display: flex; flex-direction: column; gap: 6px; padding: 12px; border: 1px solid var(--color-line); border-radius: var(--radius-md); background: var(--color-surface-2); }
.decide label { font-size: var(--text-xs); color: var(--color-text-3); }
.decide select { padding: 8px; border-radius: var(--radius-control); border: 1px solid var(--color-line); background: var(--color-surface); color: var(--color-text); }
.decide-btns { display: flex; gap: 6px; flex-wrap: wrap; margin-top: 4px; }
.ai { font-size: var(--text-sm); margin: 0; }
.agree { margin-left: 6px; font-size: var(--text-xs); color: var(--color-success, #2e7d32); }
.ev { display: grid; grid-template-columns: 130px 1fr; gap: 6px 10px; margin: 0; font-size: var(--text-sm); }
.ev dt { color: var(--color-text-3); } .ev dd { margin: 0; word-break: break-all; }
.cand { display: grid; grid-template-columns: 1fr auto; gap: 2px 8px; width: 100%; text-align: left; padding: 8px 10px; margin-bottom: 6px; border: 1px solid var(--color-line); border-radius: var(--radius-sm); background: var(--color-surface); color: var(--color-text); cursor: pointer; font-size: var(--text-sm); }
.cand.on { border-color: var(--color-primary); box-shadow: inset 3px 0 0 var(--color-primary); }
.cand .why { grid-column: 1 / -1; }
.log { list-style: none; padding: 0; margin: 0; font-size: var(--text-sm); }
.log li { padding: 6px 0; border-bottom: 1px dashed var(--color-line); }
  `]
})
export class ArchiveOwnersComponent implements OnInit, OnDestroy {
  private http = inject(HttpClient);
  private confirmSvc = inject(ConfirmService);
  private toast = inject(ToastService);
  private api = `${environment.apiUrl}/archive-links`;

  readonly filters: { key: string; label: string }[] = [
    { key: 'linked', label: 'Linked' }, { key: 'unlinked', label: 'Not linked' },
    { key: 'needs_review', label: 'Needs review' }, { key: 'auto_matched', label: 'Matched by Overseer' },
    { key: 'confirmed', label: 'Confirmed' }, { key: 'unreadable', label: 'Could not read' }, { key: 'rejected', label: 'No owner' }, { key: 'all', label: 'All' },
  ];

  /** Shown inside Admin settings: no navbar or page header. */
  @Input() embedded = false;

  status = signal('needs_review');
  linked = signal(0);
  linkedUsers = signal(0);
  onNas = signal<number | null>(null);
  notScanned = computed(() => this.onNas() == null ? null : Math.max(0, this.onNas()! - this.total()));
  coverage = computed(() => this.onNas() ? Math.min(100, Math.round(this.total() * 100 / this.onNas()!)) : 0);
  q = signal('');
  rows = signal<LinkRow[]>([]);
  counts = signal<{ status: string; count: number }[]>([]);
  scan = signal<ScanStatus | null>(null);
  users = signal<UserOption[]>([]);
  selected = signal<LinkDetail | null>(null);
  loading = signal(false);
  busy = signal(false);
  askOverseer = true;
  pickUserId: number | null = null;
  total = computed(() => this.counts().reduce((a, c) => a + c.count, 0));

  private poll?: ReturnType<typeof setInterval>;
  private searchTimer?: ReturnType<typeof setTimeout>;
  private wasRunning = false;

  ngOnInit(): void {
    this.load();
    this.http.get<UserOption[]>(`${this.api}/users`).subscribe(u => this.users.set(u));
    this.poll = setInterval(() => this.pollScan(), 4000);
  }

  ngOnDestroy(): void { clearInterval(this.poll); clearTimeout(this.searchTimer); }

  load(): void {
    this.loading.set(true);
    const params: Record<string, string> = { status: this.status() };
    if (this.q().trim()) params['q'] = this.q().trim();
    this.http.get<{ items: LinkRow[]; counts: { status: string; count: number }[]; linked: number; linkedUsers: number; onNas: number | null; scan: ScanStatus }>(this.api, { params }).subscribe({
      next: r => { this.rows.set(r.items); this.counts.set(r.counts); this.linked.set(r.linked); this.linkedUsers.set(r.linkedUsers); this.onNas.set(r.onNas); this.scan.set(r.scan); this.wasRunning = r.scan.running; this.loading.set(false); },
      error: () => { this.loading.set(false); this.toast.error('Could not load the archive links.'); }
    });
  }

  reloadSoon(): void { clearTimeout(this.searchTimer); this.searchTimer = setTimeout(() => this.load(), 300); }

  private pollScan(): void {
    if (!this.scan()?.running && !this.wasRunning) return;
    this.http.get<ScanStatus>(`${this.api}/scan`).subscribe(s => {
      const prev = this.scan();
      this.scan.set(s);
      // Refresh the list as results land, and once more when the run ends.
      if (!s.running || (prev && (prev.scanned !== s.scanned || prev.aiDone !== s.aiDone))) this.load();
      this.wasRunning = s.running;
    });
  }

  setStatus(k: string): void { this.status.set(k); this.load(); }
  countFor(k: string): number { if (k === 'linked') return this.linked(); if (k === 'unlinked') return this.total() - this.linked(); return k === 'all' ? this.total() : this.counts().find(c => c.status === k)?.count ?? 0; }
  label(s: LinkStatus): string { return STATUS_LABEL[s] ?? s; }
  tone(c: number): string { return c >= 0.85 ? 'hi' : c >= 0.5 ? 'mid' : 'lo'; }
  pct(s: ScanStatus): number { const [d, t] = s.phase === 'overseer' ? [s.aiDone, s.aiTotal] : [s.scanned, s.total]; return t ? Math.round(d * 100 / t) : 0; }
  userLabel(id: number): string { const u = this.users().find(x => x.id === id); return u ? `${u.name} (${u.email})` : `user ${id}`; }
  size(b: number): string { if (!b) return '0 B'; const u = ['B', 'KB', 'MB', 'GB', 'TB']; const i = Math.min(u.length - 1, Math.floor(Math.log(b) / Math.log(1024))); return `${(b / Math.pow(1024, i)).toFixed(i ? 1 : 0)} ${u[i]}`; }

  open(r: LinkRow): void {
    this.http.get<LinkDetail>(`${this.api}/${r.id}`).subscribe({
      next: d => { this.selected.set(d); this.pickUserId = d.userId ?? d.aiOpinion?.userId ?? null; },
      error: () => this.toast.error('Could not load this archive.')
    });
  }

  startScan(mode: 'new' | 'all'): void {
    this.http.post<{ scan: ScanStatus }>(`${this.api}/scan`, { mode, askOverseer: this.askOverseer }).subscribe({
      next: r => { this.scan.set(r.scan); this.wasRunning = true; this.toast.info(mode === 'all' ? 'Overseer is reading every archive again.' : 'Overseer is reading new archives.'); },
      error: e => this.toast.error(e?.error?.message || 'Could not start Overseer.')
    });
  }

  stopScan(): void { this.http.post<ScanStatus>(`${this.api}/scan/stop`, {}).subscribe(s => this.scan.set(s)); }

  async confirm(d: LinkDetail): Promise<void> {
    if (!this.pickUserId) return;
    const reassign = this.pickUserId !== d.userId;
    const who = this.userLabel(this.pickUserId);
    if (reassign && d.userId && !(await this.confirmSvc.ask({ title: `Give ${d.fileName} to ${who}?`, message: `It is linked to ${d.userName} now. They will stop seeing it.`, confirmText: 'Assign archive' }))) return;
    this.act(d, reassign ? 'reassign' : 'confirm', { userId: this.pickUserId }, reassign ? `Assigned to ${who}.` : `Confirmed: ${who}.`);
  }

  async reject(d: LinkDetail): Promise<void> {
    if (!(await this.confirmSvc.ask({ title: `Mark ${d.fileName} as having no owner?`, message: 'No user will see it on their Email Archive page, and Overseer will leave it alone.', confirmText: 'No owner' }))) return;
    this.act(d, 'reject', {}, 'Marked as no owner.');
  }

  async unlink(d: LinkDetail): Promise<void> {
    if (!(await this.confirmSvc.ask({ title: `Unlink ${d.fileName} from ${d.userName}?`, message: 'They will stop seeing it. It goes back to Needs review.', confirmText: 'Unlink' }))) return;
    this.act(d, 'unlink', {}, 'Unlinked; back in Needs review.');
  }

  rescan(d: LinkDetail): void {
    this.busy.set(true);
    this.toast.info('Overseer is reading this archive again…');
    this.http.post<LinkDetail>(`${this.api}/${d.id}/rescan`, {}, { params: { ai: this.askOverseer } }).subscribe({
      next: r => { this.busy.set(false); this.selected.set(r); this.pickUserId = r.userId ?? r.aiOpinion?.userId ?? null; this.load(); },
      error: e => { this.busy.set(false); this.toast.error(e?.error?.message || 'Rescan failed.'); }
    });
  }

  private act(d: LinkDetail, action: string, body: object, done: string): void {
    this.busy.set(true);
    this.http.post(`${this.api}/${d.id}/${action}`, body).subscribe({
      next: () => { this.busy.set(false); this.toast.done(done); this.load(); this.open(d); },
      error: e => { this.busy.set(false); this.toast.error(e?.error?.message || 'That did not work.'); }
    });
  }
}
