import { Component, OnInit, inject, signal, computed } from '@angular/core';
import { CommonModule } from '@angular/common';
import { FormsModule } from '@angular/forms';
import { MatIconModule } from '@angular/material/icon';
import { MatButtonModule } from '@angular/material/button';
import { MatTooltipModule } from '@angular/material/tooltip';
import { ToastService } from '../../ui/toast.service';
import { ConfirmService } from '../../ui/confirm.service';
import { CreditorPacksService, CashflowSettings, BankAccount, BankAccountInput, CreditorCompany } from '../../services/creditor-packs.service';

/**
 * Admin settings › Cashflow: who may do what on the Cashflow tab (permission matrix by finance role),
 * balance staleness thresholds, and the bank accounts statements are matched against.
 */
@Component({
  selector: 'app-cashflow-settings',
  standalone: true,
  imports: [CommonModule, FormsModule, MatIconModule, MatButtonModule, MatTooltipModule],
  template: `
  @if (s(); as s) {
    <div class="grid">
      <!-- Permissions -->
      <!-- Full row: the role matrix was squeezed into half the width (design review Dec 2026) -->
      <section class="card card-wide">
        <header><h3><mat-icon>admin_panel_settings</mat-icon> Cashflow permissions</h3><small>Tick which finance roles may do each action. Admins always can. Company scope still applies.</small></header>
        <div class="tbl-wrap">
          <table class="matrix">
            <thead><tr><th>Action</th>@for (r of s.roles; track r.key) { <th class="c">{{ r.title }}</th> }</tr></thead>
            <tbody>
              @for (a of s.actions; track a.key) {
                <tr>
                  <td><b>{{ a.title }}</b><small>{{ a.hint }}</small></td>
                  @for (r of s.roles; track r.key) {
                    <td class="c">@if (a.key === 'download') { <input type="checkbox" [checked]="r.key === 'cred.accountant'" disabled title="Fixed: only accountants and admins can download statements"> } @else { <input type="checkbox" [checked]="has(a.key, r.key)" (change)="toggle(a.key, r.key, $any($event.target).checked)" [disabled]="!s.canEdit"> }</td>
                  }
                </tr>
              }
            </tbody>
          </table>
        </div>
        <div class="row">
          <label>Amber after <input type="number" min="1" [(ngModel)]="s.staleAmber" [disabled]="!s.canEdit"> days</label>
          <label>Red after <input type="number" min="2" [(ngModel)]="s.staleRed" [disabled]="!s.canEdit"> days</label>
          <span class="muted small">A balance older than these shows an amber / red age pill on the Cashflow tab.</span>
          <span class="sp"></span>
          @if (s.canEdit) {
            <button mat-button (click)="resetDefaults()">Reset to defaults</button>
            <button mat-flat-button color="primary" [disabled]="busy()" (click)="save()">Save</button>
          }
        </div>
      </section>

      <!-- Bank accounts -->
      <section class="card">
        <header><h3><mat-icon>account_balance</mat-icon> Bank accounts</h3><small>Link each company's bank account(s) here. Uploaded statements are matched to a company by account number; a company with no account cannot have a statement captured. Only the last four digits are shown elsewhere.</small></header>
        @if (missing().length) {
          <p class="warn"><mat-icon>warning</mat-icon> No bank account yet for: @for (c of missing(); track c.code) { <button type="button" class="chip" (click)="startFor(c.code)" [disabled]="!s.canEdit">{{ c.name }}</button> }</p>
        }
        @if (!accounts().length) { <p class="muted small">No accounts yet.</p> }
        @else {
          <table class="accts">
            <thead><tr><th>Company</th><th>Bank</th><th>Account</th><th>Type</th><th>Branch</th><th></th></tr></thead>
            <tbody>
              @for (a of accounts(); track a.id) {
                <tr [class.off]="!a.isActive">
                  <td><b>{{ companyName(a.companyCode) }}</b> <small class="inline">{{ a.companyCode }}</small></td><td>{{ a.bankName }}</td><td class="mono">{{ a.accountNumber }}</td><td>{{ a.accountType || '—' }}</td><td class="mono">{{ a.branchCode || '—' }}</td>
                  <td class="nowrap">
                    @if (!a.isActive) { <span class="pill">inactive</span> }
                    @if (s.canEdit) {
                      <button aria-label="Edit" mat-icon-button (click)="edit(a)"><mat-icon>edit</mat-icon></button>
                      <button aria-label="Remove" mat-icon-button (click)="remove(a)"><mat-icon>delete_outline</mat-icon></button>
                    }
                  </td>
                </tr>
              }
            </tbody>
          </table>
        }
        @if (s.canEdit) {
          <div class="form" id="acct-form">
            <label>Company
              <select [(ngModel)]="form.companyCode" [disabled]="!!editingId">
                <option value="">Choose…</option>
                @for (c of companies(); track c.code) { <option [value]="c.code">{{ c.name }} ({{ c.code }})</option> }
              </select>
            </label>
            <label>Bank
              <input type="text" list="bank-names" [(ngModel)]="form.bankName" placeholder="FNB">
              <datalist id="bank-names">@for (b of banks; track b) { <option [value]="b"></option> }</datalist>
            </label>
            <label>Account number <input type="text" inputmode="numeric" [(ngModel)]="form.accountNumber" placeholder="digits only"></label>
            <label>Type
              <select [(ngModel)]="form.accountType"><option value="">—</option><option>Current</option><option>Cheque</option><option>Savings</option><option>Call</option><option>Credit card</option><option>Foreign currency</option></select>
            </label>
            <label>Branch code <input type="text" inputmode="numeric" [(ngModel)]="form.branchCode"></label>
            <label class="chk"><input type="checkbox" [(ngModel)]="form.isActive"> Active</label>
            <div class="acts">
              @if (editingId) { <button mat-button (click)="resetForm()">Cancel</button> }
              <button mat-stroked-button [disabled]="busy() || !formValid()" (click)="saveAccount()"><mat-icon>{{ editingId ? 'save' : 'add' }}</mat-icon> {{ editingId ? 'Save' : 'Add account' }}</button>
            </div>
          </div>
        }
      </section>
    </div>
  }
  `,
  styles: [`
    :host { display: block; margin-bottom: var(--space-4); }
    .muted { color: var(--color-text-3); } .small { font-size: var(--text-xs); } .sp { flex: 1; } .nowrap { white-space: nowrap; } .mono { font-family: var(--font-mono); font-size: var(--text-xs); }
    .card-wide { grid-column: 1 / -1; overflow-x: auto; }
    .grid { display: grid; grid-template-columns: repeat(auto-fit, minmax(420px, 1fr)); gap: var(--space-3); }
    .card { background: var(--color-surface); border: 1px solid var(--color-line); border-radius: var(--radius-lg); padding: var(--space-4);
      header { margin-bottom: var(--space-3); h3 { margin: 0; font-size: var(--text-md); display: flex; align-items: center; gap: 6px; mat-icon { color: var(--color-primary); } } small { color: var(--color-text-3); } } }
    .tbl-wrap { overflow-x: auto; }
    table { width: 100%; border-collapse: collapse; font-size: var(--text-sm); th, td { padding: 6px 8px; text-align: left; vertical-align: middle; border-bottom: 1px solid var(--color-line); } th { font-size: var(--text-xs); text-transform: uppercase; letter-spacing: .04em; color: var(--color-text-3); } .c { text-align: center; } td small { display: block; color: var(--color-text-3); font-size: var(--text-xs); } }
    .matrix input { width: 16px; height: 16px; cursor: pointer; }
    .row { display: flex; flex-wrap: wrap; align-items: center; gap: var(--space-2); margin-top: var(--space-3); label { display: flex; align-items: center; gap: 6px; font-size: var(--text-sm); font-weight: 600; input { width: 64px; height: 34px; padding: 0 8px; border: 1px solid var(--color-line-strong); border-radius: var(--radius-control); font: inherit; } } }
    .accts tr.off { opacity: .55; } .pill { padding: 0 7px; border-radius: 999px; font-size: 10px; font-weight: 700; background: var(--color-surface-3); color: var(--color-text-2); margin-right: 4px; }
    small.inline { display: inline !important; color: var(--color-text-3); font-size: var(--text-xs); margin-left: 4px; }
    .warn { display: flex; flex-wrap: wrap; align-items: center; gap: 6px; margin: 0 0 var(--space-3); padding: 8px 12px; border-radius: var(--radius-md); background: var(--color-warn-soft, #fff4e0); color: var(--color-warn, #b26a00); font-size: var(--text-sm); mat-icon { font-size: 18px; width: 18px; height: 18px; }
      .chip { font: inherit; font-size: var(--text-xs); font-weight: 600; padding: 2px 10px; border-radius: 999px; border: 1px solid currentColor; background: #fff; color: inherit; cursor: pointer; &:hover:not(:disabled) { background: var(--color-warn, #b26a00); color: var(--color-on-primary); } } }
    .form { display: flex; flex-wrap: wrap; align-items: flex-end; gap: var(--space-2); margin-top: var(--space-3); padding: var(--space-3); border: 1px dashed var(--color-line-strong); border-radius: var(--radius-md);
      label { display: flex; flex-direction: column; gap: 4px; font-size: var(--text-xs); font-weight: 600; color: var(--color-text-2); min-width: 120px; input, select { height: 34px; padding: 0 8px; border: 1px solid var(--color-line-strong); border-radius: var(--radius-control); font: inherit; font-weight: 400; background: var(--color-surface); color: var(--color-text); } &.chk { flex-direction: row; align-items: center; min-width: 0; padding-bottom: 8px; input { height: auto; } } }
      .acts { display: flex; gap: 6px; margin-left: auto; } }
  `]
})
export class CashflowSettingsComponent implements OnInit {
  private api = inject(CreditorPacksService);
  private toast = inject(ToastService);
  private confirm = inject(ConfirmService);
  s = signal<CashflowSettings | null>(null);
  accounts = signal<BankAccount[]>([]);
  companies = signal<CreditorCompany[]>([]);
  /** Active companies with no bank account linked yet — statements for these can't be captured. */
  missing = computed(() => { const have = new Set(this.accounts().map(a => a.companyCode)); return this.companies().filter(c => !have.has(c.code)); });
  readonly banks = ['FNB', 'Standard Bank', 'ABSA', 'Nedbank', 'Capitec', 'Investec', 'Bidvest Bank', 'African Bank', 'Discovery Bank', 'TymeBank', 'Mercantile Bank', 'Sasfin'];
  busy = signal(false);
  editingId: number | null = null;
  form: BankAccountInput = { companyCode: '', bankName: '', accountNumber: '', accountType: '', branchCode: '', isActive: true };

  ngOnInit(): void {
    this.api.cashflowSettings().subscribe({ next: s => this.s.set(s), error: () => this.toast.error("Couldn't load cashflow settings.") });
    this.api.meta().subscribe({ next: m => this.companies.set([...m.companies].filter(c => c.isActive).sort((a, b) => a.sortOrder - b.sortOrder || a.name.localeCompare(b.name))), error: () => { } });
    this.loadAccounts();
  }
  loadAccounts(): void { this.api.bankAccounts().subscribe({ next: a => this.accounts.set(a), error: () => { } }); }
  companyName(code: string): string { return this.companies().find(c => c.code === code)?.name ?? code; }
  startFor(code: string): void { this.resetForm(); this.form.companyCode = code; setTimeout(() => document.getElementById('acct-form')?.scrollIntoView({ behavior: 'smooth', block: 'center' })); }

  has(action: string, role: string): boolean { return (this.s()?.permissions[action] ?? []).some(r => r.toLowerCase() === role.toLowerCase()); }
  toggle(action: string, role: string, on: boolean): void {
    const s = this.s(); if (!s) return;
    const cur = (s.permissions[action] ?? []).filter(r => r.toLowerCase() !== role.toLowerCase());
    s.permissions[action] = on ? [...cur, role] : cur;
  }
  resetDefaults(): void { const s = this.s(); if (!s) return; s.permissions = JSON.parse(JSON.stringify(s.defaults)); s.staleAmber = 8; s.staleRed = 15; this.s.set({ ...s }); }
  save(): void {
    const s = this.s(); if (!s) return;
    if (s.staleRed <= s.staleAmber) { this.toast.error('Red must be greater than amber.'); return; }
    this.busy.set(true);
    this.api.saveCashflowSettings({ staleAmber: Number(s.staleAmber), staleRed: Number(s.staleRed), permissions: s.permissions })
      .subscribe({ next: r => { this.busy.set(false); this.s.set(r); this.toast.done('Cashflow settings saved'); }, error: e => { this.busy.set(false); this.toast.error(e?.error?.message || "Couldn't save."); } });
  }

  formValid(): boolean { return !!this.form.companyCode && !!this.form.bankName && this.form.accountNumber.replace(/\D/g, '').length >= 6; }
  edit(a: BankAccount): void { this.editingId = a.id; this.form = { companyCode: a.companyCode, bankName: a.bankName, accountNumber: a.accountNumber ?? '', accountType: a.accountType ?? '', branchCode: a.branchCode ?? '', isActive: a.isActive }; }
  resetForm(): void { this.editingId = null; this.form = { companyCode: '', bankName: '', accountNumber: '', accountType: '', branchCode: '', isActive: true }; }
  saveAccount(): void {
    const body: BankAccountInput = { ...this.form, companyCode: this.form.companyCode.trim().toUpperCase(), accountNumber: this.form.accountNumber.replace(/\D/g, ''), accountType: this.form.accountType || null, branchCode: this.form.branchCode || null };
    this.busy.set(true);
    (this.editingId ? this.api.updateBankAccount(this.editingId, body) : this.api.addBankAccount(body)).subscribe({
      next: () => { this.busy.set(false); this.toast.done(this.editingId ? 'Account updated' : 'Account added'); this.resetForm(); this.loadAccounts(); },
      error: e => { this.busy.set(false); this.toast.error(e?.error?.message || "Couldn't save the account."); }
    });
  }
  async remove(a: BankAccount): Promise<void> {
    if (!(await this.confirm.ask({ title: `Remove ${a.bankName} ${a.masked}?`, message: 'If balances were captured against it, the account is marked inactive instead.', confirmText: 'Remove', danger: true }))) return;
    this.api.deleteBankAccount(a.id).subscribe({ next: () => { this.toast.done('Account removed'); this.loadAccounts(); }, error: e => this.toast.error(e?.error?.message || "Couldn't remove the account.") });
  }
}
