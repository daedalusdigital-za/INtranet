import { Component, OnDestroy, inject, signal, computed } from '@angular/core';
import { CommonModule } from '@angular/common';
import { FormsModule } from '@angular/forms';
import { DomSanitizer, SafeResourceUrl } from '@angular/platform-browser';
import { MatDialog, MatDialogModule, MatDialogRef, MAT_DIALOG_DATA } from '@angular/material/dialog';
import { MatIconModule } from '@angular/material/icon';
import { MatButtonModule } from '@angular/material/button';
import { MatProgressSpinnerModule } from '@angular/material/progress-spinner';
import { ToastService } from '../../ui/toast.service';
import { ZarPipe } from '../../ui/zar.pipe';
import { CreditorPacksService, CashCompany, BankAccount, StatementRead, CaptureInput } from '../../services/creditor-packs.service';

export interface StatementUploadData { company: CashCompany }
type Kind = 'monthly' | 'daily';

const MONTHS = ['January', 'February', 'March', 'April', 'May', 'June', 'July', 'August', 'September', 'October', 'November', 'December'];
const iso = (d: Date) => `${d.getFullYear()}-${String(d.getMonth() + 1).padStart(2, '0')}-${String(d.getDate()).padStart(2, '0')}`;

/**
 * Cashflow › Upload statement. The company and its saved bank account are fixed (shown, not editable).
 * Step 1 asks monthly or daily (and which month / which day) and takes the file. Claude reads the period and the
 * closing balance; step 2 shows them prefilled and editable, and saving adds the balance to the cashflow.
 */
@Component({
  selector: 'app-statement-upload-dialog',
  standalone: true,
  imports: [CommonModule, FormsModule, MatDialogModule, MatIconModule, MatButtonModule, MatProgressSpinnerModule, ZarPipe],
  template: `
  <h2 mat-dialog-title><mat-icon>upload_file</mat-icon> Upload statement</h2>
  <mat-dialog-content>
    <div class="fixed">
      <div><small>Company</small><b>{{ data.company.name }}</b><span class="muted">{{ data.company.code }}</span></div>
      <div><small>Bank account</small>
        @if (account; as a) { <b>{{ a.bankName }} {{ a.masked }}</b>@if (a.accountType) { <span class="muted">{{ a.accountType }}</span> } }
        @else { <b class="warn">No bank account saved</b> }
      </div>
      <mat-icon class="lock" title="Set on the company. Change it under Admin settings → Cashflow → Bank accounts.">lock</mat-icon>
    </div>

    @if (!account) {
      <p class="err-line"><mat-icon>error</mat-icon> This company has no bank account saved yet. Add it under Admin settings → Cashflow → Bank accounts, then upload the statement.</p>
    } @else if (!read()) {
      <!-- Step 1: type, period, file -->
      <h3>Monthly or daily statement?</h3>
      <div class="kinds">
        <button type="button" class="kind" [class.on]="kind() === 'monthly'" (click)="kind.set('monthly')"><mat-icon>calendar_month</mat-icon><b>Monthly</b><small>The statement for one month</small></button>
        <button type="button" class="kind" [class.on]="kind() === 'daily'" (click)="kind.set('daily')"><mat-icon>today</mat-icon><b>Daily</b><small>The balance for one day</small></button>
      </div>
      @if (kind() === 'monthly') {
        <div class="period">
          <label>Month <select [(ngModel)]="month">@for (m of months; track $index) { <option [ngValue]="$index">{{ m }}</option> }</select></label>
          <label>Year <select [(ngModel)]="year">@for (y of years; track y) { <option [ngValue]="y">{{ y }}</option> }</select></label>
        </div>
      } @else if (kind() === 'daily') {
        <div class="period"><label>Day <input type="date" [(ngModel)]="day" [max]="today"></label></div>
      }
      @if (kind()) {
        <label class="drop" [class.over]="over()" (dragover)="$event.preventDefault(); over.set(true)" (dragleave)="over.set(false)" (drop)="onDrop($event)">
          <input type="file" accept=".pdf,.png,.jpg,.jpeg,.csv,.xls,.xlsx,.ofx,.qfx,.txt" (change)="onPick($event)" hidden #picker>
          @if (reading()) { <mat-spinner diameter="28"></mat-spinner><p>Claude is reading {{ file()?.name }}…</p><small>This usually takes a few seconds.</small> }
          @else {
            <mat-icon>cloud_upload</mat-icon>
            <p><b>Drop the statement here</b> or <button type="button" class="lnk" (click)="picker.click()">browse</button></p>
            <small>PDF, photo or spreadsheet, up to 20 MB. Claude reads the closing balance and the date for you to check.</small>
          }
        </label>
      }
    } @else {
      <!-- Step 2: check what was read -->
      @let r = read()!;
      <div class="file">
        <mat-icon>{{ fileIcon() }}</mat-icon>
        <div class="fn"><b>{{ r.fileName }}</b><small>{{ r.size | number:'1.0-0' }} bytes@if (r.bankName) { · {{ r.bankName }} }@if (r.accountMasked) { · account {{ r.accountMasked }} }</small></div>
        <span class="src" [class.ai]="r.source === 'claude'">{{ r.source === 'claude' ? 'Read by Claude' : r.source === 'parser' ? 'Read by pattern matching' : 'Not read' }}</span>
        @if (localUrl()) { <button type="button" mat-stroked-button (click)="showFile.set(!showFile())"><mat-icon>{{ showFile() ? 'visibility_off' : 'visibility' }}</mat-icon> {{ showFile() ? 'Hide' : 'Show' }} statement</button> }
      </div>
      @if (showFile() && localUrl()) {
        <div class="viewer">@if (isImage()) { <img [src]="localUrl()" alt="Statement"> } @else { <iframe [src]="localUrl()" title="Statement"></iframe> }</div>
      }
      @if (r.duplicate) { <p class="warn-line"><mat-icon>content_copy</mat-icon> This exact file was already uploaded{{ r.duplicateFolder ? ' to ' + r.duplicateFolder : '' }}.</p> }
      @if (r.periodStart || r.periodEnd) { <p class="note-line"><mat-icon>date_range</mat-icon> The statement covers {{ r.periodStart ? (r.periodStart | date:'d MMM yyyy') + ' to ' : '' }}{{ r.periodEnd | date:'d MMM yyyy' }}.</p> }
      @if (changed()) { <p class="note-line"><mat-icon>info</mat-icon> {{ changed() }}</p> }
      @for (n of r.notes; track n) { <p class="note-line"><mat-icon>info</mat-icon> {{ n }}</p> }

      <div class="form">
        <label>Statement
          <select [ngModel]="kind()" (ngModelChange)="kind.set($event)"><option value="monthly">Monthly</option><option value="daily">Daily</option></select>
        </label>
        @if (kind() === 'monthly') {
          <label>Month <select [(ngModel)]="month">@for (m of months; track $index) { <option [ngValue]="$index">{{ m }}</option> }</select></label>
          <label>Year <select [(ngModel)]="year">@for (y of years; track y) { <option [ngValue]="y">{{ y }}</option> }</select></label>
        } @else {
          <label>Day <input type="date" [(ngModel)]="day" [max]="today"></label>
        }
        <label class="bal">{{ kind() === 'daily' ? 'Balance at the end of the day (R)' : 'Closing balance (R)' }}
          <input type="number" step="0.01" [(ngModel)]="balance" placeholder="0.00" autofocus>
        </label>
      </div>
      <p class="muted small">Saved as the {{ data.company.name }} balance on {{ balanceDate() | date:'d MMM yyyy' }}. Negative means overdrawn.</p>
      @if (warnings().length) { <div class="warnings">@for (w of warnings(); track w) { <p><mat-icon>warning</mat-icon> {{ w }}</p> }</div> }
      @if (error()) { <p class="err-line"><mat-icon>error</mat-icon> {{ error() }}</p> }
    }
  </mat-dialog-content>
  <mat-dialog-actions align="end">
    @if (read()) { <button mat-button (click)="back()" [disabled]="busy()">Use a different file</button> }
    <button mat-button mat-dialog-close>Cancel</button>
    @if (read()) {
      <button mat-flat-button [color]="warnings().length ? 'warn' : 'primary'" [disabled]="busy() || balance == null || !balanceDate()" (click)="save()">
        @if (busy()) { <mat-spinner diameter="18"></mat-spinner> } {{ warnings().length ? 'Save anyway' : 'Save balance' }}
      </button>
    }
  </mat-dialog-actions>
  `,
  styles: [`
    h2 { display: flex; align-items: center; gap: 8px; mat-icon { color: var(--color-primary); } }
    h3 { margin: var(--space-3) 0 var(--space-2); font-size: var(--text-md); }
    mat-dialog-content { min-width: min(640px, 90vw); }
    .muted { color: var(--color-text-3); } .small { font-size: var(--text-sm); margin: 6px 0 0; } .warn { color: var(--color-warn, #b26a00); }
    .fixed { position: relative; display: grid; grid-template-columns: 1fr 1fr; gap: var(--space-3); padding: 12px 44px 12px 14px; background: var(--color-surface-2); border: 1px solid var(--color-line); border-radius: var(--radius-md);
      div { display: flex; flex-direction: column; gap: 1px; min-width: 0; } small { font-size: var(--text-xs); text-transform: uppercase; letter-spacing: .05em; font-weight: 700; color: var(--color-text-3); }
      b { font-size: var(--text-md); } span { font-size: var(--text-xs); }
      .lock { position: absolute; right: 12px; top: 12px; color: var(--color-text-3); font-size: 20px; width: 20px; height: 20px; } }
    .kinds { display: grid; grid-template-columns: 1fr 1fr; gap: var(--space-2); }
    .kind { display: flex; flex-direction: column; align-items: flex-start; gap: 2px; padding: 14px 16px; font: inherit; text-align: left; cursor: pointer; color: var(--color-text); background: var(--color-surface); border: 2px solid var(--color-line); border-radius: var(--radius-md);
      mat-icon { color: var(--color-primary); margin-bottom: 4px; } small { color: var(--color-text-3); }
      &:hover { border-color: var(--color-line-strong); } &.on { border-color: var(--color-primary); background: var(--color-primary-soft); } }
    .period { display: flex; gap: var(--space-3); margin: var(--space-3) 0; }
    label { display: flex; flex-direction: column; gap: 4px; font-size: var(--text-xs); font-weight: 600; color: var(--color-text-2);
      input, select { height: 38px; padding: 0 10px; border: 1px solid var(--color-line-strong); border-radius: var(--radius-control); background: var(--color-surface); color: var(--color-text); font: inherit; font-weight: 400; min-width: 150px; } }
    .drop { display: flex; flex-direction: column; align-items: center; justify-content: center; gap: 6px; min-height: 150px; padding: var(--space-4); border: 2px dashed var(--color-line-strong); border-radius: var(--radius-lg); text-align: center; cursor: pointer; color: var(--color-text-2); font-size: var(--text-sm); font-weight: 400;
      &.over { border-color: var(--color-primary); background: var(--color-primary-soft); } mat-icon { font-size: 40px; width: 40px; height: 40px; color: var(--color-primary); } p { margin: 0; } small { color: var(--color-text-3); max-width: 440px; } }
    .lnk { font: inherit; font-weight: 700; color: var(--color-primary); background: none; border: 0; padding: 0; cursor: pointer; text-decoration: underline; }
    .file { display: flex; align-items: center; gap: 10px; margin: var(--space-3) 0 var(--space-2); mat-icon { color: var(--color-primary); }
      .fn { display: flex; flex-direction: column; line-height: 1.2; flex: 1; min-width: 0; b { overflow: hidden; text-overflow: ellipsis; white-space: nowrap; } small { color: var(--color-text-3); font-size: var(--text-xs); } }
      .src { padding: 2px 10px; border-radius: 999px; font-size: var(--text-xs); font-weight: 700; background: var(--color-surface-3); color: var(--color-text-2); white-space: nowrap; &.ai { background: var(--color-primary-soft); color: var(--color-primary); } } }
    .viewer { height: 420px; border: 1px solid var(--color-line); border-radius: var(--radius-md); overflow: auto; margin-bottom: var(--space-2); background: var(--color-surface-2); iframe { width: 100%; height: 100%; border: 0; } img { max-width: 100%; display: block; margin: 0 auto; } }
    .form { display: grid; grid-template-columns: repeat(auto-fit, minmax(150px, 1fr)); gap: var(--space-2) var(--space-3); margin-top: var(--space-2); .bal { grid-column: 1 / -1; input { font-size: var(--text-lg); font-family: var(--font-mono); height: 44px; } } }
    .warn-line, .note-line, .err-line { display: flex; align-items: flex-start; gap: 6px; margin: 4px 0; font-size: var(--text-sm); mat-icon { flex: 0 0 auto; font-size: 18px; width: 18px; height: 18px; } }
    .warn-line { color: var(--color-warn, #b26a00); } .note-line { color: var(--color-text-2); } .err-line { color: var(--color-danger); }
    .warnings { margin-top: var(--space-2); background: var(--color-warn-soft, #fff4e0); border-radius: var(--radius-sm); padding: 8px 10px; p { display: flex; align-items: center; gap: 6px; margin: 0; font-size: var(--text-sm); color: var(--color-warn, #b26a00); mat-icon { font-size: 18px; width: 18px; height: 18px; } } }
    mat-dialog-actions mat-spinner { display: inline-block; margin-right: 6px; }
  `]
})
export class StatementUploadDialogComponent implements OnDestroy {
  readonly data = inject<StatementUploadData>(MAT_DIALOG_DATA);
  private ref = inject(MatDialogRef<StatementUploadDialogComponent>);
  private api = inject(CreditorPacksService);
  private toast = inject(ToastService);
  private sanitizer = inject(DomSanitizer);

  static open(dialog: MatDialog, data: StatementUploadData) {
    return dialog.open(StatementUploadDialogComponent, { data, width: '720px', maxWidth: '94vw', autoFocus: false });
  }

  readonly months = MONTHS;
  readonly today = iso(new Date());
  readonly years = Array.from({ length: 6 }, (_, i) => new Date().getFullYear() - i);
  /** The company's saved account: the only one, else the one its current balance came from, else the first. */
  readonly account: BankAccount | null = (() => {
    const list = (this.data.company.bankAccounts ?? []).filter(a => a.isActive);
    return list.find(a => `${a.bankName} ${a.masked}` === this.data.company.balanceBank) ?? list[0] ?? null;
  })();

  kind = signal<Kind | null>(null);
  // Monthly defaults to last month (statements arrive after month end); daily to today.
  month = (new Date().getMonth() + 11) % 12;
  year = new Date().getMonth() === 0 ? new Date().getFullYear() - 1 : new Date().getFullYear();
  day = this.today;
  balance: number | null = null;

  file = signal<File | null>(null);
  read = signal<StatementRead | null>(null);
  reading = signal(false);
  busy = signal(false);
  over = signal(false);
  showFile = signal(false);
  localUrl = signal<SafeResourceUrl | null>(null);
  private rawUrl: string | null = null;
  changed = signal<string | null>(null);
  warnings = signal<string[]>([]);
  error = signal<string | null>(null);

  isImage = computed(() => /\.(png|jpe?g)$/i.test(this.file()?.name ?? ''));
  fileIcon(): string { const n = this.file()?.name ?? ''; return /\.pdf$/i.test(n) ? 'picture_as_pdf' : /\.(png|jpe?g)$/i.test(n) ? 'image' : /\.(csv|xlsx?)$/i.test(n) ? 'table_chart' : 'description'; }

  private periodLabel(): string { return this.kind() === 'daily' ? new Date(this.day + 'T00:00').toLocaleDateString('en-ZA', { day: 'numeric', month: 'long', year: 'numeric' }) : `${MONTHS[this.month]} ${this.year}`; }

  /** The date the balance is saved against: the day, or the statement's closing date within the month (else month end), never after today. */
  balanceDate(): string {
    if (this.kind() === 'daily') return this.day;
    const last = iso(new Date(this.year, this.month + 1, 0));
    const read = this.read()?.balanceDate?.slice(0, 10);
    const inMonth = read && read.slice(0, 7) === last.slice(0, 7) ? read : last;
    return inMonth > this.today ? this.today : inMonth;
  }

  onDrop(e: DragEvent): void { e.preventDefault(); this.over.set(false); const f = e.dataTransfer?.files?.[0]; if (f) this.start(f); }
  onPick(e: Event): void { const input = e.target as HTMLInputElement; const f = input.files?.[0]; input.value = ''; if (f) this.start(f); }

  private start(f: File): void {
    if (!this.account || !this.kind() || this.reading()) return;
    if (f.size > 20 * 1024 * 1024) { this.toast.error(`${f.name} is over 20 MB.`); return; }
    this.file.set(f); this.reading.set(true);
    const picked = { kind: this.kind()!, label: this.periodLabel() };
    this.api.readStatement(f, this.data.company.code, this.account.id, picked.kind, picked.label).subscribe({
      next: r => { this.reading.set(false); this.prefill(r, picked); },
      error: e => { this.reading.set(false); this.file.set(null); this.toast.error(e?.error?.message || "Couldn't read the statement."); }
    });
  }

  /** Fill step 2 from what was read; say so when it differs from what the user picked. */
  private prefill(r: StatementRead, picked: { kind: Kind; label: string }): void {
    this.read.set(r);
    this.balance = r.closingBalance ?? null;
    if (r.statementType === 'monthly' || r.statementType === 'daily') this.kind.set(r.statementType);
    const d = (r.balanceDate ?? r.periodEnd)?.slice(0, 10);
    if (d) { const dt = new Date(d + 'T00:00'); this.month = dt.getMonth(); this.year = dt.getFullYear(); if (!this.years.includes(this.year)) this.years.push(this.year); this.day = d > this.today ? this.today : d; }
    const now = `${this.kind() === 'daily' ? 'a daily' : 'a monthly'} statement for ${this.periodLabel()}`;
    const was = `${picked.kind === 'daily' ? 'a daily' : 'a monthly'} statement for ${picked.label}`;
    this.changed.set(now !== was ? `You picked ${was}; the file reads as ${now}. Check before saving.` : null);
    const f = this.file();
    if (f && /\.(pdf|png|jpe?g)$/i.test(f.name)) { this.rawUrl = URL.createObjectURL(f); this.localUrl.set(this.sanitizer.bypassSecurityTrustResourceUrl(this.rawUrl + (/\.pdf$/i.test(f.name) ? '#view=FitH' : ''))); }
  }

  back(): void { this.read.set(null); this.file.set(null); this.warnings.set([]); this.error.set(null); this.changed.set(null); this.showFile.set(false); this.revoke(); }

  save(): void {
    const r = this.read(); if (!r || !this.account || this.balance == null) return;
    const body: CaptureInput = {
      companyCode: this.data.company.code, bankAccountId: this.account.id, balance: Number(this.balance), balanceDate: this.balanceDate(), source: 'Statement',
      fileToken: r.token, note: `${this.kind() === 'daily' ? 'Daily' : 'Monthly'} statement · ${this.periodLabel()}`,
      extracted: JSON.stringify({ by: r.source, type: r.statementType, periodStart: r.periodStart, periodEnd: r.periodEnd, date: r.balanceDate, balance: r.closingBalance, bank: r.bankName, account: r.accountMasked, currency: r.currency }),
      acceptWarnings: this.warnings().length > 0
    };
    this.busy.set(true); this.error.set(null);
    this.api.saveCaptures([body]).subscribe({
      next: res => {
        this.busy.set(false);
        const x = res.results[0];
        if (x?.saved) { this.toast.done('Balance captured'); this.ref.close(true); return; }
        this.warnings.set(x?.warnings ?? []); this.error.set(x?.error ?? null);
      },
      error: e => { this.busy.set(false); this.toast.error(e?.error?.message || "Couldn't save."); }
    });
  }

  private revoke(): void { if (this.rawUrl) { URL.revokeObjectURL(this.rawUrl); this.rawUrl = null; } this.localUrl.set(null); }
  ngOnDestroy(): void { this.revoke(); }
}
