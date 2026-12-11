import { Component, OnInit, inject, signal } from '@angular/core';
import { CommonModule } from '@angular/common';
import { FormsModule } from '@angular/forms';
import { MatDialog, MatDialogModule, MAT_DIALOG_DATA } from '@angular/material/dialog';
import { MatIconModule } from '@angular/material/icon';
import { MatButtonModule } from '@angular/material/button';
import { MatTooltipModule } from '@angular/material/tooltip';
import { MatProgressSpinnerModule } from '@angular/material/progress-spinner';
import { MatSnackBar } from '@angular/material/snack-bar';
import { Observable } from 'rxjs';
import { ZarPipe } from '../../ui/zar.pipe';
import { CreditorPacksService, Deposit, ReconcileView, RemittanceRef } from '../../services/creditor-packs.service';

export interface BankMatchData { companyCode: string; companyName: string; canEdit: boolean }

/** Bank reconciliation, phase 2: which remittance advice each deposit pays. Suggestions are confirmed or rejected by a person. */
@Component({
  selector: 'app-bank-match-dialog',
  standalone: true,
  imports: [CommonModule, FormsModule, MatDialogModule, MatIconModule, MatButtonModule, MatTooltipModule, MatProgressSpinnerModule, ZarPipe],
  template: `
  <h2 mat-dialog-title><mat-icon>link</mat-icon> Match deposits · {{ data.companyName }}</h2>
  <mat-dialog-content>
    <div class="bar">
      <div class="tabs">
        @for (t of tabs; track t.key) {
          <button type="button" [class.on]="status() === t.key" (click)="setStatus(t.key)">{{ t.label }}@if (count(t.key); as n) { <b>{{ n }}</b> }</button>
        }
      </div>
      <span class="sp"></span>
      @if (v()?.rereading) { <span class="muted"><mat-spinner diameter="14"></mat-spinner> Reading remittances…</span> }
      @if (data.canEdit) {
        <button mat-stroked-button (click)="reread()" [disabled]="busy() || v()?.rereading" matTooltip="Have Claude read remittances from the last 200 days that it hasn't read yet: payment date, reference and amount banked"><mat-icon>mark_email_read</mat-icon> Read remittances</button>
        <button mat-stroked-button (click)="run()" [disabled]="busy()" matTooltip="Look for new suggestions now"><mat-icon>auto_fix_high</mat-icon> Find matches</button>
      }
    </div>
    <p class="muted hint">Deposits from the statement lines of the last 120 days. A suggestion needs the same amount (or within R1) and a date close to the remittance's payment date. Nothing is matched until someone confirms it.
      @if (v(); as x) { @if (x.unmatchedRemittances) { {{ x.unmatchedRemittances }} remittance{{ x.unmatchedRemittances === 1 ? '' : 's' }} for this company {{ x.unmatchedRemittances === 1 ? 'has' : 'have' }} no deposit yet. } }</p>

    @if (!v()) { <div class="state"><mat-spinner diameter="32"></mat-spinner></div> }
    @else {
      <div class="list">
        @for (d of v()!.deposits; track d.id) {
          <div class="dep" [class.done]="d.matchStatus === 'Matched'" [class.ign]="d.matchStatus === 'Ignored'">
            <div class="top">
              <span class="date">{{ d.date | date:'dd MMM yyyy' }}</span>
              <span class="desc">{{ d.description }}@if (d.reference) { <small> · {{ d.reference }}</small> }</span>
              <span class="amt">{{ d.amount | zar:2 }}</span>
              <span class="st" [attr.data-s]="d.matchStatus">{{ label(d.matchStatus) }}</span>
              @if (data.canEdit && d.matchStatus !== 'Matched') {
                <button type="button" class="lnk small" (click)="toggleLink(d)">{{ linking() === d.id ? 'Close' : 'Link by hand' }}</button>
                <button type="button" class="lnk small" (click)="ignore(d, d.matchStatus !== 'Ignored')" [matTooltip]="d.matchStatus === 'Ignored' ? '' : 'No remittance expected, e.g. a transfer between our own accounts'">{{ d.matchStatus === 'Ignored' ? 'Bring back' : 'Set aside' }}</button>
              }
            </div>
            @for (m of d.matches; track m.id) {
              <div class="m" [class.ok]="m.status === 'Confirmed'">
                <mat-icon>{{ m.status === 'Confirmed' ? 'check_circle' : 'help_outline' }}</mat-icon>
                <div class="who">
                  <b>{{ m.remittance.payer || m.remittance.from || 'Remittance' }}</b>
                  <span class="muted"> · {{ m.remittance.subject }}</span>
                  <div class="why muted">
                    {{ m.remittance.total | zar:2 }}
                    @if (m.remittance.paymentDate) { · pays {{ m.remittance.paymentDate | date:'d MMM' }} } @else { · emailed {{ m.remittance.receivedAt | date:'d MMM' }} }
                    @if (m.remittance.paymentReference) { · ref {{ m.remittance.paymentReference }} }
                    · {{ m.remittance.invoiceCount }} invoice{{ m.remittance.invoiceCount === 1 ? '' : 's' }}
                    @if (m.status === 'Confirmed') { · confirmed by {{ m.decidedBy }} {{ m.decidedAt | date:'d MMM' }} } @else { · {{ m.reasons }} }
                  </div>
                </div>
                @if (m.status === 'Suggested') { <span class="score" [matTooltip]="m.reasons || ''">{{ m.score }}%</span> }
                <a class="lnk small" [href]="'/finance?side=debtors&tab=remittances&id=' + m.remittance.id" target="_blank" rel="noopener">Open</a>
                @if (data.canEdit) {
                  @if (m.status === 'Suggested') {
                    <button mat-flat-button color="primary" class="sm" (click)="act(confirm(m.id))" [disabled]="busy()">Confirm</button>
                    <button mat-stroked-button class="sm" (click)="act(reject(m.id))" [disabled]="busy()">Not this one</button>
                  } @else { <button type="button" class="lnk small" (click)="act(undo(m.id))" [disabled]="busy()">Undo</button> }
                }
              </div>
            }
            @if (linking() === d.id) {
              <div class="pick">
                <label class="search"><mat-icon>search</mat-icon><input type="text" placeholder="Search payer, subject, reference or invoice number" [(ngModel)]="q" (keyup.enter)="find(d)"></label>
                <button mat-stroked-button class="sm" (click)="find(d)">Search</button>
                @if (cands() === null) { <mat-spinner diameter="18"></mat-spinner> }
                @for (r of cands() ?? []; track r.id) {
                  <div class="cand">
                    <span class="amt" [class.same]="r.total != null && abs(r.total - d.amount) <= 1">{{ r.total != null ? (r.total | zar:2) : '—' }}</span>
                    <span class="who"><b>{{ r.payer || r.from }}</b> <span class="muted">· {{ r.subject }} · {{ (r.paymentDate || r.receivedAt) | date:'d MMM' }}</span></span>
                    <button mat-flat-button color="primary" class="sm" (click)="act(link(d.id, r.id))" [disabled]="busy()">Link</button>
                  </div>
                } @empty { @if (cands() !== null) { <p class="muted">No unmatched remittances from 60 days before to 10 days after this deposit.</p> } }
              </div>
            }
          </div>
        } @empty { <p class="empty muted">{{ status() === 'open' ? 'No deposits waiting. Read the lines of a statement first, or everything is matched.' : 'Nothing here.' }}</p> }
      </div>
    }
  </mat-dialog-content>
  <mat-dialog-actions align="end"><button mat-flat-button color="primary" mat-dialog-close>Close</button></mat-dialog-actions>
  `,
  styles: [`
    h2 { display: flex; align-items: center; gap: 8px; mat-icon { color: var(--color-primary); } }
    mat-dialog-content { width: min(1100px, 92vw); height: 74vh; max-height: 74vh; display: flex; flex-direction: column; gap: 8px; }
    .bar { display: flex; align-items: center; gap: 8px; flex-wrap: wrap; .sp { flex: 1; } .muted { display: flex; align-items: center; gap: 6px; font-size: var(--text-sm); } }
    .tabs { display: flex; gap: 4px; button { border: 1px solid var(--color-line-strong); background: var(--color-surface); border-radius: 999px; padding: 4px 12px; font: inherit; font-size: var(--text-sm); cursor: pointer; color: var(--color-text-2);
      b { margin-left: 6px; font-size: var(--text-xs); } &.on { background: var(--color-primary); border-color: var(--color-primary); color: #fff; } } }
    .hint { margin: 0; font-size: var(--text-xs); }
    .muted { color: var(--color-text-3); }
    .state { flex: 1; display: grid; place-items: center; }
    .list { flex: 1; min-height: 0; overflow: auto; display: flex; flex-direction: column; gap: 6px; }
    .dep { border: 1px solid var(--color-line); border-radius: var(--radius-md); padding: 8px 10px; display: flex; flex-direction: column; gap: 6px;
      &.done { border-color: var(--color-success, #1b7f3b); } &.ign { opacity: .6; } }
    .top { display: flex; align-items: center; gap: 4px 10px; flex-wrap: wrap; font-size: var(--text-sm);
      .date { white-space: nowrap; color: var(--color-text-2); width: 90px; } .desc { flex: 1 1 220px; min-width: 0; small { color: var(--color-text-3); } }
      .amt { font-family: var(--font-mono); font-weight: 700; color: var(--color-success, #1b7f3b); white-space: nowrap; } }
    .st { font-size: var(--text-xs); padding: 2px 8px; border-radius: 999px; background: var(--color-surface-2); color: var(--color-text-2); white-space: nowrap;
      &[data-s=Matched] { background: var(--color-success-soft, #e3f5e9); color: var(--color-success, #1b7f3b); } &[data-s=Suggested] { background: var(--color-warn-soft, #fff4e0); color: var(--color-warn, #b26a00); } }
    .m { display: flex; align-items: center; gap: 8px; padding: 6px 8px; border-radius: var(--radius-sm); background: var(--color-surface-2); font-size: var(--text-sm);
      mat-icon { color: var(--color-warn, #b26a00); flex: 0 0 auto; } &.ok mat-icon { color: var(--color-success, #1b7f3b); }
      .who { flex: 1; min-width: 0; } .why { font-size: var(--text-xs); }
      .score { font-family: var(--font-mono); font-size: var(--text-xs); font-weight: 700; } }
    .sm { height: 30px; line-height: 30px; padding: 0 12px; font-size: var(--text-sm); }
    .pick { display: flex; flex-direction: column; gap: 6px; padding: 8px; border: 1px dashed var(--color-line-strong); border-radius: var(--radius-sm);
      > .search { align-self: flex-start; } > button { align-self: flex-start; }
      .search { display: flex; align-items: center; gap: 4px; height: 34px; padding: 0 10px; border: 1px solid var(--color-line-strong); border-radius: var(--radius-control);
        mat-icon { color: var(--color-text-3); font-size: 20px; width: 20px; height: 20px; } input { border: 0; outline: none; background: none; font: inherit; color: var(--color-text); width: 360px; } }
      .cand { display: flex; align-items: center; gap: 10px; font-size: var(--text-sm); .who { flex: 1; min-width: 0; }
        .amt { font-family: var(--font-mono); width: 120px; text-align: right; &.same { color: var(--color-success, #1b7f3b); font-weight: 700; } } } }
    .lnk { background: none; border: 0; padding: 0; color: var(--color-primary); cursor: pointer; font: inherit; text-decoration: underline; &.small { font-size: var(--text-xs); } }
    .empty { text-align: center; padding: 32px; }
  `]
})
export class BankMatchDialogComponent implements OnInit {
  readonly data = inject<BankMatchData>(MAT_DIALOG_DATA);
  private api = inject(CreditorPacksService);
  private snack = inject(MatSnackBar);

  static open(dialog: MatDialog, data: BankMatchData) {
    return dialog.open(BankMatchDialogComponent, { data, maxWidth: '96vw', autoFocus: false });
  }

  readonly tabs = [
    { key: 'open', label: 'To match' }, { key: 'Matched', label: 'Matched' }, { key: 'Ignored', label: 'Set aside' }, { key: 'all', label: 'All' },
  ] as const;
  status = signal<'open' | 'Matched' | 'Ignored' | 'all'>('open');
  v = signal<ReconcileView | null>(null);
  busy = signal(false);
  linking = signal<number | null>(null);
  cands = signal<RemittanceRef[] | null>([]);
  q = '';
  private poll?: ReturnType<typeof setTimeout>;

  ngOnInit(): void { this.load(); }
  ngOnDestroy(): void { clearTimeout(this.poll); }

  abs = Math.abs;
  label(s: Deposit['matchStatus']): string { return s === 'Unmatched' ? 'No match yet' : s === 'Suggested' ? 'Check suggestion' : s === 'Ignored' ? 'Set aside' : 'Matched'; }
  count(k: string): number {
    const c = this.v()?.counts ?? [];
    const n = (s: string) => c.find(x => x.status === s)?.n ?? 0;
    return k === 'open' ? n('Unmatched') + n('Suggested') : k === 'all' ? c.reduce((a, x) => a + x.n, 0) : n(k);
  }
  setStatus(s: 'open' | 'Matched' | 'Ignored' | 'all'): void { this.status.set(s); this.load(); }

  load(): void {
    clearTimeout(this.poll);
    this.api.reconcile(this.data.companyCode, this.status()).subscribe({
      next: v => { this.v.set(v); if (v.rereading) this.poll = setTimeout(() => this.load(), 8000); },
      error: e => this.err(e),
    });
  }

  confirm(id: number) { return this.api.confirmMatch(id); }
  reject(id: number) { return this.api.rejectMatch(id); }
  undo(id: number) { return this.api.undoMatch(id); }
  link(dep: number, rem: number) { this.linking.set(null); return this.api.linkDeposit(dep, rem); }
  ignore(d: Deposit, on: boolean): void { this.act(this.api.ignoreDeposit(d.id, on)); }

  act(o: Observable<unknown>): void {
    this.busy.set(true);
    o.subscribe({ next: () => { this.busy.set(false); this.load(); }, error: e => { this.busy.set(false); this.err(e); } });
  }

  toggleLink(d: Deposit): void {
    if (this.linking() === d.id) { this.linking.set(null); return; }
    this.linking.set(d.id); this.q = ''; this.find(d);
  }
  find(d: Deposit): void {
    this.cands.set(null);
    this.api.reconcileCandidates(d.id, this.q).subscribe({ next: r => this.cands.set(r), error: e => { this.cands.set([]); this.err(e); } });
  }

  run(): void {
    this.busy.set(true);
    this.api.runMatching(this.data.companyCode).subscribe({
      next: r => { this.busy.set(false); this.snack.open(r.added ? `${r.added} new suggestion${r.added === 1 ? '' : 's'}.` : 'No new suggestions.', 'OK', { duration: 3500 }); this.load(); },
      error: e => { this.busy.set(false); this.err(e); },
    });
  }
  reread(): void {
    this.busy.set(true);
    this.api.rereadRemittances().subscribe({
      next: r => { this.busy.set(false); this.snack.open(r.started ? `Reading ${r.count} remittance${r.count === 1 ? '' : 's'}. Suggestions appear when it's done.` : 'Every remittance is already read.', 'OK', { duration: 5000 }); this.load(); },
      error: e => { this.busy.set(false); this.err(e); },
    });
  }

  private err(e: any): void { this.snack.open(e?.error?.message || 'Something went wrong.', 'OK', { duration: 5000 }); }
}
