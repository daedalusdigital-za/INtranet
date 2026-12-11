import { Component, inject, signal, computed } from '@angular/core';
import { CommonModule } from '@angular/common';
import { FormsModule } from '@angular/forms';
import { MatDialog, MatDialogModule, MatDialogRef, MAT_DIALOG_DATA } from '@angular/material/dialog';
import { MatIconModule } from '@angular/material/icon';
import { MatButtonModule } from '@angular/material/button';
import { MatTooltipModule } from '@angular/material/tooltip';
import { MatProgressSpinnerModule } from '@angular/material/progress-spinner';
import { ToastService } from '../../ui/toast.service';
import { ZarPipe } from '../../ui/zar.pipe';
import { CreditorPacksService, CashCompany, ParsedStatement, CaptureInput, CaptureResult, BankAccount } from '../../services/creditor-packs.service';

export interface CashCaptureData {
  mode: 'upload' | 'manual';
  /** Fixed company (row button). Omitted for bulk upload from the toolbar. */
  company?: CashCompany;
  companies: CashCompany[];
}

interface Row {
  parsed?: ParsedStatement;
  companyCode: string;
  bankAccountId: number | null;
  accountNumber: string;
  balance: number | null;
  balanceDate: string;
  reason: string;
  note: string;
  showSnippet: boolean;
  warnings: string[];
  error: string | null;
  saved: boolean;
}

/**
 * Captures a bank balance for the Cashflow tab. Two ways in:
 *  • Upload statement(s) — the server reads bank, account, date and closing balance; the user confirms (and can fix) before saving.
 *  • Enter amount — manual figure with date and account; a reason is required when no proof file is attached.
 * Captures are append-only; the newest becomes the company's balance.
 */
@Component({
  selector: 'app-cash-capture-dialog',
  standalone: true,
  imports: [CommonModule, FormsModule, MatDialogModule, MatIconModule, MatButtonModule, MatTooltipModule, MatProgressSpinnerModule, ZarPipe],
  template: `
  <h2 mat-dialog-title>
    <mat-icon>{{ data.mode === 'upload' ? 'upload_file' : 'edit_note' }}</mat-icon>
    {{ data.mode === 'upload' ? (data.company ? 'Upload bank statement' : 'Upload bank statements') : 'Enter bank balance' }}
    @if (data.company) { <small>· {{ data.company.name }}</small> }
  </h2>
  <mat-dialog-content>
    @if (data.mode === 'upload' && !rows().length) {
      <!-- Step 1: pick files -->
      <label class="drop" [class.over]="over()" (dragover)="$event.preventDefault(); over.set(true)" (dragleave)="over.set(false)" (drop)="onDrop($event)">
        <input type="file" multiple accept=".pdf,.csv,.ofx,.qfx,.xls,.xlsx,.txt,.png,.jpg,.jpeg" (change)="onPick($event)" hidden #picker>
        @if (parsing()) { <mat-spinner diameter="28"></mat-spinner><p>Reading {{ pending() }} file{{ pending() === 1 ? '' : 's' }}…</p> }
        @else {
          <mat-icon>cloud_upload</mat-icon>
          <p><b>Drop statements here</b> or <button type="button" class="lnk" (click)="picker.click()">browse</button></p>
          <small>PDF, CSV, OFX or Excel from the bank. Up to 20 MB each. {{ data.company ? 'The closing balance, date and account are read for you to confirm.' : 'Each file is matched to a company by account number.' }}</small>
        }
      </label>
    }

    @if (data.mode === 'manual' && !rows().length) {
      <!-- Manual entry form -->
      <div class="form">
        <label>Company
          @if (data.company) { <input type="text" [value]="data.company.name" disabled> }
          @else { <select [(ngModel)]="manual.companyCode" (ngModelChange)="manual.bankAccountId = null"><option value="">Choose…</option>@for (c of data.companies; track c.code) { <option [value]="c.code">{{ c.name }}</option> }</select> }
        </label>
        <label>Bank account
          <select [(ngModel)]="manual.bankAccountId">
            <option [ngValue]="null">{{ accountsFor(manual.companyCode).length ? 'Not specified' : 'No accounts set up' }}</option>
            @for (a of accountsFor(manual.companyCode); track a.id) { <option [ngValue]="a.id">{{ a.bankName }} {{ a.masked }}</option> }
          </select>
          @if (manual.companyCode && !accountsFor(manual.companyCode).length) {
            <small class="warn">No bank account is linked to this company yet. <button type="button" class="lnk" (click)="startAdd(manual.companyCode)">Add one now</button></small>
          }
        </label>
        @if (adding && adding.companyCode === manual.companyCode) { <ng-container *ngTemplateOutlet="addAcct"></ng-container> }
        <label>Balance (R) <input type="number" step="0.01" [(ngModel)]="manual.balance" placeholder="0.00" autofocus></label>
        <label>Balance date <input type="date" [(ngModel)]="manual.balanceDate" [max]="today"></label>
        <label class="wide">Proof (optional)
          <input type="file" accept=".pdf,.csv,.ofx,.qfx,.xls,.xlsx,.txt,.png,.jpg,.jpeg" (change)="manualProof = $any($event.target).files?.[0] ?? null">
          <small>A screenshot or statement page. Without one the capture shows a <span class="pill amber">no proof</span> pill and needs a reason.</small>
        </label>
        <label class="wide">Reason {{ manualProof ? '(optional)' : '— required without proof' }}
          <input type="text" [(ngModel)]="manual.reason" placeholder="e.g. Read off internet banking before the statement is out">
        </label>
      </div>
    }

    @if (rows().length) {
      <!-- Step 2: confirm -->
      <p class="lead muted">
        @if (data.mode === 'upload') { Check what was read from {{ rows().length === 1 ? 'the statement' : 'each statement' }}. Fix anything that is wrong, then save. }
        @else { Check the details, then save. }
      </p>
      <div class="rows">
        @for (r of rows(); track $index; let i = $index) {
          <div class="row" [class.saved]="r.saved" [class.err]="r.error">
            @if (r.parsed) {
              <div class="file">
                <mat-icon>{{ fileIcon(r.parsed.fileName) }}</mat-icon>
                <div class="fn"><b>{{ r.parsed.fileName }}</b><small>{{ r.parsed.size | number:'1.0-0' }} bytes · {{ r.parsed.format }}@if (r.parsed.bankName) { · {{ r.parsed.bankName }} }</small></div>
                <span class="status" [class.ok]="r.parsed.status === 'Matched'" [class.warn]="r.parsed.status !== 'Matched' && r.parsed.status !== 'Failed'" [class.bad]="r.parsed.status === 'Failed'">{{ r.saved ? 'Saved' : r.parsed.status }}</span>
                @if (r.parsed.snippet) { <button type="button" mat-icon-button (click)="r.showSnippet = !r.showSnippet" matTooltip="Show the text read from the file"><mat-icon>{{ r.showSnippet ? 'visibility_off' : 'visibility' }}</mat-icon></button> }
              </div>
              @if (r.parsed.duplicate) { <p class="warn-line"><mat-icon>content_copy</mat-icon> This exact file was already uploaded{{ r.parsed.duplicateFolder ? ' to ' + r.parsed.duplicateFolder : '' }}.</p> }
              @for (n of r.parsed.notes; track n) { <p class="note-line"><mat-icon>info</mat-icon> {{ n }}</p> }
              @if (r.showSnippet) { <pre class="snippet">{{ r.parsed.snippet }}</pre> }
            }
            @if (!r.saved) {
              <div class="form">
                <label>Company
                  @if (data.company) { <input type="text" [value]="data.company.name" disabled> }
                  @else { <select [(ngModel)]="r.companyCode" (ngModelChange)="r.bankAccountId = matchAccount(r)"><option value="">Choose…</option>@for (c of data.companies; track c.code) { <option [value]="c.code">{{ c.name }}</option> }</select> }
                </label>
                <label>Bank account
                  <select [(ngModel)]="r.bankAccountId">
                    <option [ngValue]="null">{{ accountsFor(r.companyCode).length ? 'Not specified' : 'No accounts set up' }}</option>
                    @for (a of accountsFor(r.companyCode); track a.id) { <option [ngValue]="a.id">{{ a.bankName }} {{ a.masked }}</option> }
                  </select>
                  @if (r.companyCode && !accountsFor(r.companyCode).length) {
                    <small class="warn">No bank account is linked to this company yet. <button type="button" class="lnk" (click)="startAdd(r.companyCode, r, i)">Add {{ r.parsed?.accountMasked ? 'account ' + r.parsed!.accountMasked : 'one' }} now</button></small>
                  } @else if (r.parsed?.accountMasked && !r.bankAccountId) {
                    <small>Statement shows account {{ r.parsed!.accountMasked }} — not linked to this company. <button type="button" class="lnk" (click)="startAdd(r.companyCode, r, i)">Link it</button> or pick one above.</small>
                  }
                </label>
                @if (adding && adding.rowIndex === i) { <ng-container *ngTemplateOutlet="addAcct"></ng-container> }
                <label>Closing balance (R) <input type="number" step="0.01" [(ngModel)]="r.balance" placeholder="0.00"></label>
                <label>Balance date <input type="date" [(ngModel)]="r.balanceDate" [max]="today"></label>
                @if (!r.parsed) {
                  <label class="wide">Reason{{ manualProof ? '' : ' — required without proof' }} <input type="text" [(ngModel)]="r.reason"></label>
                } @else {
                  <label class="wide">Note (optional) <input type="text" [(ngModel)]="r.note" placeholder="e.g. after salaries"></label>
                }
              </div>
              @if (r.warnings.length) {
                <div class="warnings">
                  @for (w of r.warnings; track w) { <p><mat-icon>warning</mat-icon> {{ w }}</p> }
                </div>
              }
              @if (r.error) { <p class="err-line"><mat-icon>error</mat-icon> {{ r.error }}</p> }
            } @else {
              <p class="ok-line"><mat-icon>check_circle</mat-icon> Saved <b>{{ r.balance | zar:2 }}</b> as at {{ r.balanceDate | date:'d MMM yyyy' }}.</p>
            }
          </div>
        }
      </div>
    }
  </mat-dialog-content>
  <mat-dialog-actions align="end">
    @if (data.mode === 'upload' && rows().length && !anySaved()) { <button mat-button (click)="rows.set([])" [disabled]="busy()">Back</button> }
    <button mat-button mat-dialog-close>{{ anySaved() ? 'Close' : 'Cancel' }}</button>
    @if (data.mode === 'manual' && !rows().length) {
      <button mat-flat-button color="primary" [disabled]="busy() || !manualValid()" (click)="saveManual()">
        @if (busy()) { <mat-spinner diameter="18"></mat-spinner> } Save balance
      </button>
    }
    @if (rows().length && !allSaved()) {
      @if (anyWarnings()) {
        <button mat-flat-button color="warn" [disabled]="busy() || !rowsValid()" (click)="save(true)">Save anyway</button>
      } @else {
        <button mat-flat-button color="primary" [disabled]="busy() || !rowsValid()" (click)="save(false)">
          @if (busy()) { <mat-spinner diameter="18"></mat-spinner> } {{ unsavedCount() === 1 ? 'Save balance' : 'Save ' + unsavedCount() + ' balances' }}
        </button>
      }
    }
  </mat-dialog-actions>

  <ng-template #addAcct>
    <div class="addacct">
      <div class="ttl"><mat-icon>add_card</mat-icon> Link a bank account to {{ companyName(adding!.companyCode) }}</div>
      <div class="grid">
        <label>Bank <input type="text" list="cc-banks" [(ngModel)]="adding!.bankName" placeholder="FNB"><datalist id="cc-banks">@for (b of banks; track b) { <option [value]="b"></option> }</datalist></label>
        <label>Account number <input type="text" inputmode="numeric" [(ngModel)]="adding!.accountNumber" placeholder="digits only"></label>
        <label>Type <select [(ngModel)]="adding!.accountType"><option value="">—</option><option>Current</option><option>Cheque</option><option>Savings</option><option>Call</option><option>Credit card</option></select></label>
        <label>Branch code <input type="text" inputmode="numeric" [(ngModel)]="adding!.branchCode"></label>
      </div>
      <div class="acts">
        <button mat-button type="button" (click)="adding = null">Cancel</button>
        <button mat-flat-button color="primary" type="button" [disabled]="busy() || !addValid()" (click)="saveAdd()"><mat-icon>link</mat-icon> Link account</button>
      </div>
    </div>
  </ng-template>
  `,
  styles: [`
    h2 { display: flex; align-items: center; gap: 8px; mat-icon { color: var(--color-primary); } small { color: var(--color-text-3); font-weight: 400; font-size: var(--text-sm); } }
    mat-dialog-content { min-width: min(760px, 90vw); }
    .muted { color: var(--color-text-3); } .lead { margin: 0 0 var(--space-3); font-size: var(--text-sm); }
    .drop { display: flex; flex-direction: column; align-items: center; justify-content: center; gap: 6px; min-height: 180px; padding: var(--space-4); border: 2px dashed var(--color-line-strong); border-radius: var(--radius-lg); text-align: center; cursor: pointer; color: var(--color-text-2);
      &.over { border-color: var(--color-primary); background: var(--color-primary-soft); } mat-icon { font-size: 40px; width: 40px; height: 40px; color: var(--color-primary); } p { margin: 0; } small { color: var(--color-text-3); max-width: 480px; } }
    .lnk { font: inherit; font-weight: 700; color: var(--color-primary); background: none; border: 0; padding: 0; cursor: pointer; text-decoration: underline; }
    .form { display: grid; grid-template-columns: repeat(auto-fit, minmax(200px, 1fr)); gap: var(--space-2) var(--space-3);
      label { display: flex; flex-direction: column; gap: 4px; font-size: var(--text-xs); font-weight: 600; color: var(--color-text-2); &.wide { grid-column: 1 / -1; }
        input, select { height: 36px; padding: 0 10px; border: 1px solid var(--color-line-strong); border-radius: var(--radius-control); background: var(--color-surface); color: var(--color-text); font: inherit; font-weight: 400; &:disabled { background: var(--color-surface-2); } }
        input[type=file] { padding: 6px 10px; height: auto; } small { font-weight: 400; color: var(--color-text-3); } } }
    .pill { display: inline-block; padding: 0 7px; border-radius: 999px; font-size: var(--text-xs); font-weight: 700; &.amber { background: var(--color-warn-soft, #fff4e0); color: var(--color-warn, #b26a00); } }
    .rows { display: grid; gap: var(--space-3); }
    .row { border: 1px solid var(--color-line); border-radius: var(--radius-md); padding: var(--space-3); display: grid; gap: var(--space-2); &.saved { background: var(--color-success-soft, #eefaf0); } &.err { border-color: var(--color-danger); } }
    .file { display: flex; align-items: center; gap: 10px; mat-icon { color: var(--color-primary); } .fn { display: flex; flex-direction: column; line-height: 1.2; flex: 1; min-width: 0; b { overflow: hidden; text-overflow: ellipsis; white-space: nowrap; } small { color: var(--color-text-3); font-size: var(--text-xs); } }
      .status { padding: 2px 10px; border-radius: 999px; font-size: var(--text-xs); font-weight: 700; background: var(--color-surface-3); color: var(--color-text-2); &.ok { background: var(--color-success-soft, #eefaf0); color: var(--color-success, #1b7f3b); } &.warn { background: var(--color-warn-soft, #fff4e0); color: var(--color-warn, #b26a00); } &.bad { background: var(--color-danger-soft); color: var(--color-danger); } } }
    .snippet { max-height: 160px; overflow: auto; margin: 0; padding: 8px 10px; font-size: 11px; line-height: 1.35; background: var(--color-surface-2); border-radius: var(--radius-sm); white-space: pre-wrap; }
    .warn-line, .note-line, .err-line, .ok-line { display: flex; align-items: center; gap: 6px; margin: 0; font-size: var(--text-sm); mat-icon { font-size: 18px; width: 18px; height: 18px; } }
    .warn-line { color: var(--color-warn, #b26a00); } .note-line { color: var(--color-text-2); } .err-line { color: var(--color-danger); } .ok-line { color: var(--color-success, #1b7f3b); }
    .warnings { background: var(--color-warn-soft, #fff4e0); border-radius: var(--radius-sm); padding: 8px 10px; p { display: flex; align-items: center; gap: 6px; margin: 0; font-size: var(--text-sm); color: var(--color-warn, #b26a00); mat-icon { font-size: 18px; width: 18px; height: 18px; } } }
    mat-dialog-actions mat-spinner { display: inline-block; margin-right: 6px; }
    small.warn { color: var(--color-warn, #b26a00) !important; }
    .addacct { grid-column: 1 / -1; padding: var(--space-3); border: 1px dashed var(--color-primary); border-radius: var(--radius-md); background: var(--color-primary-soft); display: grid; gap: var(--space-2);
      .ttl { display: flex; align-items: center; gap: 6px; font-weight: 700; font-size: var(--text-sm); mat-icon { color: var(--color-primary); } }
      .grid { display: grid; grid-template-columns: repeat(auto-fit, minmax(160px, 1fr)); gap: var(--space-2); }
      .acts { display: flex; justify-content: flex-end; gap: 6px; } }
  `]
})
export class CashCaptureDialogComponent {
  readonly data = inject<CashCaptureData>(MAT_DIALOG_DATA);
  private ref = inject(MatDialogRef<CashCaptureDialogComponent>);
  private api = inject(CreditorPacksService);
  private toast = inject(ToastService);

  readonly today = new Date().toISOString().slice(0, 10);
  rows = signal<Row[]>([]);
  busy = signal(false);
  parsing = signal(false);
  pending = signal(0);
  over = signal(false);
  manual = { companyCode: this.data.company?.code ?? '', bankAccountId: null as number | null, balance: null as number | null, balanceDate: this.today, reason: '' };
  manualProof: File | null = null;
  /** Inline "link a bank account" form, shown when the chosen company has none (or the statement's account isn't linked). */
  adding: { companyCode: string; rowIndex: number | null; bankName: string; accountNumber: string; accountType: string; branchCode: string } | null = null;
  readonly banks = ['FNB', 'Standard Bank', 'ABSA', 'Nedbank', 'Capitec', 'Investec', 'Bidvest Bank', 'African Bank', 'Discovery Bank', 'TymeBank', 'Mercantile Bank', 'Sasfin'];

  companyName(code: string): string { return this.data.companies.find(c => c.code === code)?.name ?? code; }
  startAdd(companyCode: string, r?: Row, rowIndex: number | null = null): void {
    this.adding = { companyCode, rowIndex, bankName: r?.parsed?.bankName ?? '', accountNumber: (r?.parsed?.accountNumber ?? r?.accountNumber ?? '').replace(/\D/g, ''), accountType: '', branchCode: '' };
  }
  addValid(): boolean { const a = this.adding; return !!a && !!a.bankName.trim() && a.accountNumber.replace(/\D/g, '').length >= 6; }
  saveAdd(): void {
    const a = this.adding; if (!a) return;
    this.busy.set(true);
    this.api.addBankAccount({ companyCode: a.companyCode, bankName: a.bankName.trim(), accountNumber: a.accountNumber.replace(/\D/g, ''), accountType: a.accountType || null, branchCode: a.branchCode || null, isActive: true }).subscribe({
      next: acc => {
        this.busy.set(false);
        const co = this.data.companies.find(c => c.code === a.companyCode);
        if (co) co.bankAccounts = [...(co.bankAccounts ?? []), acc];
        if (a.rowIndex == null) this.manual.bankAccountId = acc.id;
        else this.rows.update(rows => { const r = rows[a.rowIndex!]; if (r) { r.bankAccountId = acc.id; r.accountNumber = acc.accountNumber ?? r.accountNumber; } return [...rows]; });
        this.adding = null;
        this.toast.done(`${acc.bankName} ${acc.masked} linked to ${this.companyName(a.companyCode)}`);
      },
      error: e => { this.busy.set(false); this.toast.error(e?.error?.message || "Couldn't link the account."); }
    });
  }

  anySaved = computed(() => this.rows().some(r => r.saved));
  allSaved = computed(() => this.rows().length > 0 && this.rows().every(r => r.saved));
  unsavedCount = computed(() => this.rows().filter(r => !r.saved).length);
  anyWarnings = computed(() => this.rows().some(r => !r.saved && r.warnings.length));

  static open(dialog: MatDialog, data: CashCaptureData) {
    return dialog.open(CashCaptureDialogComponent, { data, width: '820px', maxWidth: '94vw', autoFocus: 'first-tabbable', disableClose: false });
  }

  accountsFor(code: string): BankAccount[] { return this.data.companies.find(c => c.code === code)?.bankAccounts ?? []; }
  fileIcon(name: string): string { const e = name.split('.').pop()?.toLowerCase(); return e === 'pdf' ? 'picture_as_pdf' : e === 'csv' || e === 'xls' || e === 'xlsx' ? 'table_chart' : e === 'png' || e === 'jpg' || e === 'jpeg' ? 'image' : 'description'; }
  matchAccount(r: Row): number | null {
    const digits = (r.parsed?.accountNumber ?? '').replace(/\D/g, '');
    if (!digits) return null;
    return this.accountsFor(r.companyCode).find(a => (a.accountNumber ?? '') === digits || a.masked.endsWith(digits.slice(-4)))?.id ?? null;
  }

  onDrop(e: DragEvent): void { e.preventDefault(); this.over.set(false); const files = Array.from(e.dataTransfer?.files ?? []); if (files.length) this.parse(files); }
  onPick(e: Event): void { const files = Array.from((e.target as HTMLInputElement).files ?? []); if (files.length) this.parse(files); }

  private parse(files: File[]): void {
    const big = files.filter(f => f.size > 20 * 1024 * 1024); if (big.length) { this.toast.error(`${big[0].name} is over 20 MB.`); return; }
    this.parsing.set(true); this.pending.set(files.length);
    this.api.parseStatements(files, this.data.company?.code).subscribe({
      next: res => {
        this.parsing.set(false);
        this.rows.set(res.files.map(p => {
          const companyCode = this.data.company?.code ?? p.matchedCompanyCode ?? '';
          const r: Row = { parsed: p, companyCode, bankAccountId: p.matchedBankAccountId ?? null, accountNumber: p.accountNumber ?? '', balance: p.closingBalance ?? null, balanceDate: (p.statementDate ?? this.today).slice(0, 10), reason: '', note: '', showSnippet: !p.succeeded && !!p.snippet, warnings: [], error: null, saved: false };
          if (!r.bankAccountId && companyCode) r.bankAccountId = this.matchAccount(r);
          return r;
        }));
      },
      error: e => { this.parsing.set(false); this.toast.error(e?.error?.message || "Couldn't read the file(s)."); }
    });
  }

  rowsValid(): boolean { return this.rows().filter(r => !r.saved).every(r => r.companyCode && r.balance != null && r.balanceDate && (r.parsed || this.manualProof || r.reason.trim())); }
  manualValid(): boolean { return !!this.manual.companyCode && this.manual.balance != null && !!this.manual.balanceDate && (!!this.manualProof || !!this.manual.reason.trim()); }

  /** Manual: if there's a proof file, push it through parse first (to get a vault token), then save as Manual. */
  saveManual(): void {
    const m = this.manual;
    const row: Row = { companyCode: m.companyCode, bankAccountId: m.bankAccountId, accountNumber: '', balance: m.balance, balanceDate: m.balanceDate, reason: m.reason, note: '', showSnippet: false, warnings: [], error: null, saved: false };
    this.busy.set(true);
    if (this.manualProof) {
      this.api.parseStatements([this.manualProof], m.companyCode).subscribe({
        next: res => { row.parsed = res.files[0]; row.parsed.status = 'Matched'; row.parsed.notes = []; this.rows.set([row]); this.save(false, true); },
        error: e => { this.busy.set(false); this.toast.error(e?.error?.message || "Couldn't upload the proof file."); }
      });
    } else { this.rows.set([row]); this.save(false, true); }
  }

  save(acceptWarnings: boolean, manual = false): void {
    const pendingRows = this.rows().filter(r => !r.saved);
    const body: CaptureInput[] = pendingRows.map(r => ({
      companyCode: r.companyCode, bankAccountId: r.bankAccountId, balance: Number(r.balance), balanceDate: r.balanceDate,
      source: manual || this.data.mode === 'manual' ? 'Manual' : 'Statement', fileToken: r.parsed?.token ?? null, accountNumber: r.accountNumber || r.parsed?.accountNumber || null,
      reason: r.reason || null, note: r.note || null, extracted: r.parsed ? JSON.stringify({ bank: r.parsed.bankName, account: r.parsed.accountMasked, date: r.parsed.statementDate, balance: r.parsed.closingBalance, format: r.parsed.format }) : null,
      acceptWarnings
    }));
    this.busy.set(true);
    this.api.saveCaptures(body).subscribe({
      next: res => {
        this.busy.set(false);
        const results: CaptureResult[] = res.results;
        this.rows.update(rows => { results.forEach(x => { const r = pendingRows[x.index]; if (!r) return; r.saved = x.saved; r.warnings = x.saved ? [] : (x.warnings ?? []); r.error = x.error ?? null; }); return [...rows]; });
        if (res.saved) this.toast.done(res.saved === 1 ? 'Balance captured' : `${res.saved} balances captured`);
        if (this.allSaved()) this.ref.close(true);
      },
      error: e => { this.busy.set(false); this.toast.error(e?.error?.message || "Couldn't save."); }
    });
  }
}
