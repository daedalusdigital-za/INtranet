import { Component, Inject, inject } from '@angular/core';
import { CommonModule } from '@angular/common';
import { FormsModule } from '@angular/forms';
import { HttpClient } from '@angular/common/http';
import { MatDialogModule, MatDialogRef, MAT_DIALOG_DATA } from '@angular/material/dialog';
import { MatButtonModule } from '@angular/material/button';
import { MatIconModule } from '@angular/material/icon';
import { MatFormFieldModule } from '@angular/material/form-field';
import { MatInputModule } from '@angular/material/input';
import { MatSelectModule } from '@angular/material/select';
import { MatTooltipModule } from '@angular/material/tooltip';
import { ToastService } from '../../ui/toast.service';
import { environment } from '../../../environments/environment';

interface LookupLine {
  key: string; commodityId: number | null; commodityCode: string | null; commodityName: string | null;
  productCode: string | null; description: string | null; invoicedQuantity: number;
  deducted: boolean; deductedOn: string | null;
}
interface LoadRef { loadId: number; loadNumber: string; status: string; warehouseId: number | null; warehouseName: string | null; deducted: boolean; date: string | null; }
interface Lookup {
  invoiceNumber: string; company: string; customerName: string | null; invoiceDate: string | null; source: 'invoice' | 'tripsheet';
  lines: LookupLine[]; loads: LoadRef[]; suggestedWarehouseId: number | null;
  alreadyReturned: { id: number; createdAt: string; createdByName: string | null; reason: string; warehouse: string | null } | null;
}
interface ReturnLine { line: LookupLine; quantity: number | null; }

const REASONS = ['Traffic / ran out of time', 'Customer closed', 'Customer refused', 'Wrong address', 'Vehicle breakdown', 'Other'];

/**
 * Stock › Return stock: goods that went out on a truck against an invoice but couldn't be delivered.
 * Look up the invoice (its lines pre-fill), say why and how much came back, pick the warehouse.
 */
@Component({
  selector: 'app-return-stock-dialog',
  standalone: true,
  imports: [CommonModule, FormsModule, MatDialogModule, MatButtonModule, MatIconModule,
            MatFormFieldModule, MatInputModule, MatSelectModule, MatTooltipModule],
  template: `
    <h2 mat-dialog-title>
      Return undelivered stock
      <small class="rs-sub">Stock that went out on a truck and came back. Enter the invoice, then what came back and why.</small>
    </h2>
    <mat-dialog-content>
      <div class="rs-find">
        <mat-form-field appearance="outline">
          <mat-label>Invoice number</mat-label>
          <input matInput [(ngModel)]="invoice" placeholder="e.g. IN148594" autocomplete="off" cdkFocusInitial
                 (keydown.enter)="lookUp()" (ngModelChange)="onInvoiceTyped()">
          <mat-icon matPrefix>receipt_long</mat-icon>
        </mat-form-field>
        <button mat-flat-button color="primary" (click)="lookUp()" [disabled]="invoice.trim().length < 4 || looking">
          <mat-icon>search</mat-icon> {{ looking ? 'Looking up…' : 'Look up' }}</button>
      </div>

      @if (companies.length) {
        <div class="rs-banner info">
          <mat-icon>help</mat-icon>
          <span>{{ invoice.toUpperCase() }} exists under more than one company. Which one?</span>
          @for (c of companies; track c) { <button mat-stroked-button (click)="lookUp(c)">{{ c }}</button> }
        </div>
      }
      @if (notFound) { <div class="rs-banner warn"><mat-icon>search_off</mat-icon><span>{{ notFound }}</span></div> }

      @if (found; as f) {
        <div class="rs-head">
          <div><span class="rs-lbl">Invoice</span><b class="mono">{{ f.invoiceNumber }}</b> @if (f.company) { <span class="rs-chip">{{ f.company }}</span> }</div>
          <div><span class="rs-lbl">Customer</span>{{ f.customerName || '—' }}</div>
          <div><span class="rs-lbl">Date</span>{{ f.invoiceDate ? (f.invoiceDate | date:'d MMM y') : '—' }}</div>
          <div><span class="rs-lbl">Tripsheet</span>
            @for (l of f.loads; track l.loadId) {
              <span class="rs-chip" [class.ok]="l.deducted" [matTooltip]="l.deducted ? 'Stock was deducted when this load was dispatched' : 'No stock deducted on this load'">
                {{ l.loadNumber }} · {{ l.warehouseName || 'no warehouse' }}</span>
            } @empty { <span class="rs-muted">Not on a tripsheet</span> }
          </div>
        </div>
        @if (f.source === 'tripsheet') {
          <div class="rs-banner info"><mat-icon>info</mat-icon><span>This invoice hasn't been imported from Sage yet, so the quantities come from the tripsheet.</span></div>
        }

        @if (f.alreadyReturned; as r) {
          <div class="rs-banner danger"><mat-icon>block</mat-icon>
            <span>Already returned on {{ r.createdAt | date:'d MMM y, HH:mm' }} by {{ r.createdByName || 'someone' }} to {{ r.warehouse || 'a warehouse' }} ({{ r.reason }}). Each invoice can be returned once.</span>
          </div>
        } @else {
          <table class="rs-table">
            <thead><tr><th>Code</th><th>Item</th><th class="num">Invoiced</th><th class="num qty">Came back</th><th></th></tr></thead>
            <tbody>
              @for (l of lines; track l.line.key; let i = $index) {
                <tr [class.off]="!l.line.commodityId" [class.bad]="lineError(l)">
                  <td class="mono">{{ l.line.commodityCode || l.line.productCode || '—' }}</td>
                  <td class="name">{{ l.line.commodityName || l.line.description }}
                    @if (l.line.commodityName && l.line.description && l.line.description !== l.line.commodityName) { <small>{{ l.line.description }}</small> }
                  </td>
                  <td class="num">{{ l.line.invoicedQuantity | number }}</td>
                  <td class="num qty">
                    @if (l.line.commodityId) {
                      <input class="rs-qty" type="number" min="0" [max]="l.line.invoicedQuantity" [(ngModel)]="l.quantity"
                             [attr.aria-label]="'Quantity returned for ' + (l.line.commodityCode || l.line.productCode)">
                    } @else { <span class="rs-muted" matTooltip="This code isn't linked to a stock item, so it can't be received back">Not a stock item</span> }
                  </td>
                  <td class="flag">
                    @if (lineError(l); as err) { <mat-icon class="bad-ico" [matTooltip]="err">error</mat-icon> }
                    @else if (l.line.commodityId && !l.line.deducted) {
                      <mat-icon class="warn-ico" matTooltip="No dispatch deduction found for this item on this invoice. Check the stock actually came off before returning it.">warning</mat-icon>
                    }
                  </td>
                </tr>
              }
            </tbody>
            <tfoot><tr>
              <td colspan="2"><button mat-button type="button" (click)="setAll(true)">All of it</button><button mat-button type="button" (click)="setAll(false)">Clear</button></td>
              <td class="num">{{ invoicedTotal() | number }}</td><td class="num qty"><b>{{ totalQty() | number }}</b></td><td></td>
            </tr></tfoot>
          </table>

          <div class="rs-form">
            <mat-form-field appearance="outline">
              <mat-label>Back into warehouse</mat-label>
              <mat-select [(ngModel)]="warehouseId" required>
                @for (w of data.warehouses; track w.id) { <mat-option [value]="w.id">{{ w.name }}</mat-option> }
              </mat-select>
              @if (f.suggestedWarehouseId && warehouseId === f.suggestedWarehouseId) { <mat-hint>Where the load left from</mat-hint> }
            </mat-form-field>
            <mat-form-field appearance="outline">
              <mat-label>Reason</mat-label>
              <mat-select [(ngModel)]="reason" required>
                @for (r of reasons; track r) { <mat-option [value]="r">{{ r }}</mat-option> }
              </mat-select>
            </mat-form-field>
            <mat-form-field appearance="outline" class="wide">
              <mat-label>{{ reason === 'Other' ? 'Notes (say what happened)' : 'Notes (optional)' }}</mat-label>
              <input matInput [(ngModel)]="notes" maxlength="1000" autocomplete="off">
            </mat-form-field>
          </div>
        }
      } @else if (!companies.length && !notFound) {
        <div class="rs-empty"><mat-icon>keyboard_return</mat-icon>Look up the invoice to see its lines.</div>
      }
    </mat-dialog-content>
    <mat-dialog-actions align="end">
      <button mat-button mat-dialog-close [disabled]="saving">Cancel</button>
      @if (found && !found.alreadyReturned) {
        <button mat-flat-button color="primary" [disabled]="!valid() || saving" (click)="save()">
          {{ saving ? 'Saving…' : 'Return ' + (totalQty() | number) + ' to ' + warehouseName() }}</button>
      }
    </mat-dialog-actions>
  `,
  styles: [`
    h2 { display: flex; flex-direction: column; align-items: flex-start; gap: 2px; }
    .rs-sub { font-size: var(--text-xs); font-weight: 400; color: var(--color-text-3); }
    .rs-find { display: grid; grid-template-columns: 1fr auto; gap: 12px; align-items: start; }
    .rs-find button { margin-top: 8px; }
    mat-form-field { width: 100%; }
    .mono { font-family: var(--font-mono); }
    .rs-banner { display: flex; gap: 8px; align-items: center; flex-wrap: wrap; padding: 10px 12px; border-radius: var(--radius-md); margin-bottom: 12px; font-size: var(--text-sm); }
    .rs-banner mat-icon { flex: none; }
    .rs-banner.info { background: var(--color-surface-2); color: var(--color-text-2); }
    .rs-banner.warn { background: var(--color-warn-soft, #fffbeb); color: var(--color-warn); }
    .rs-banner.danger { background: var(--color-danger-soft, #fef2f2); color: var(--color-danger); }
    .rs-head { display: grid; grid-template-columns: repeat(2, minmax(0, 1fr)); gap: 8px 16px; margin-bottom: 12px; font-size: var(--text-sm); }
    .rs-lbl { display: block; font-size: var(--text-xs); color: var(--color-text-3); text-transform: uppercase; letter-spacing: .02em; }
    .rs-chip { display: inline-block; padding: 1px 8px; margin: 0 4px 2px 0; border-radius: 10px; font-size: var(--text-xs); background: var(--color-surface-2); color: var(--color-text-2); }
    .rs-chip.ok { background: var(--color-ok-soft); color: var(--color-ok); }
    .rs-muted { color: var(--color-text-3); font-size: var(--text-xs); }
    .rs-table { width: 100%; border-collapse: collapse; margin-bottom: 16px; font-size: var(--text-sm); }
    .rs-table th { text-align: left; font-size: var(--text-xs); text-transform: uppercase; color: var(--color-text-3); padding: 6px 8px; border-bottom: 1px solid var(--color-line); }
    .rs-table td { padding: 4px 8px; border-bottom: 1px solid var(--color-surface-2); vertical-align: middle; }
    .rs-table tfoot td { border-bottom: 0; }
    .rs-table .num { text-align: right; white-space: nowrap; }
    .rs-table .qty { width: 120px; }
    .rs-table .name small { display: block; color: var(--color-text-3); font-size: var(--text-xs); }
    .rs-table .flag { width: 32px; }
    .rs-table tr.off td { color: var(--color-text-3); }
    .rs-table tr.bad td { background: var(--color-danger-soft, #fef2f2); }
    .warn-ico { color: var(--color-warn); font-size: 18px; width: 18px; height: 18px; }
    .bad-ico { color: var(--color-danger); font-size: 18px; width: 18px; height: 18px; }
    .rs-qty { width: 100%; box-sizing: border-box; padding: 6px 8px; border: 1px solid var(--color-line); border-radius: 6px; font: inherit; text-align: right; background: var(--color-surface); color: inherit; }
    .rs-qty:focus { outline: 2px solid var(--color-primary); outline-offset: -1px; }
    .rs-form { display: grid; grid-template-columns: 1fr 1fr; gap: 0 12px; }
    .rs-form .wide { grid-column: 1 / -1; }
    .rs-empty { display: flex; flex-direction: column; align-items: center; gap: 6px; padding: 36px 20px; color: var(--color-text-3); border: 1px dashed var(--color-line); border-radius: var(--radius-md); }
    .rs-empty mat-icon { font-size: 32px; width: 32px; height: 32px; opacity: .5; }
    @media (max-width: 640px) { .rs-head, .rs-form { grid-template-columns: 1fr; } }
  `]
})
export class ReturnStockDialog {
  invoice = '';
  looking = false;
  saving = false;
  companies: string[] = [];
  notFound = '';
  found: Lookup | null = null;
  lines: ReturnLine[] = [];
  warehouseId: number | null = null;
  reason = '';
  notes = '';
  readonly reasons = REASONS;

  private http = inject(HttpClient);
  private toast = inject(ToastService);

  constructor(public dialogRef: MatDialogRef<ReturnStockDialog>,
              @Inject(MAT_DIALOG_DATA) public data: { warehouses: { id: number; name: string }[]; warehouseId?: number | null }) {
    this.warehouseId = data.warehouseId ?? null;
  }

  onInvoiceTyped(): void {
    // A new number invalidates what was looked up
    if (this.found && this.found.invoiceNumber !== this.normalized()) { this.found = null; this.lines = []; }
    this.companies = []; this.notFound = '';
  }

  private normalized(): string { return this.invoice.replace(/[^a-z0-9]/gi, '').toUpperCase(); }

  lookUp(company?: string): void {
    const inv = this.normalized();
    if (inv.length < 4 || this.looking) return;
    this.looking = true; this.companies = []; this.notFound = ''; this.found = null; this.lines = [];
    const q = `invoice=${encodeURIComponent(inv)}` + (company ? `&company=${encodeURIComponent(company)}` : '');
    this.http.get<any>(`${environment.apiUrl}/logistics/undelivered-returns/lookup?${q}`).subscribe({
      next: d => {
        this.looking = false;
        if (d?.needsCompany) { this.companies = d.companies || []; return; }
        this.found = d as Lookup;
        this.lines = this.found.lines.map(line => ({ line, quantity: line.commodityId ? line.invoicedQuantity : null }));
        if (this.found.suggestedWarehouseId) this.warehouseId = this.found.suggestedWarehouseId;
      },
      error: e => {
        this.looking = false;
        if (e?.status === 404) this.notFound = e?.error?.message || `No invoice ${inv} found.`;
        else this.toast.error(e?.error?.message || 'Could not look up the invoice');
      }
    });
  }

  setAll(full: boolean): void {
    for (const l of this.lines) if (l.line.commodityId) l.quantity = full ? l.line.invoicedQuantity : 0;
  }

  lineError(l: ReturnLine): string {
    const q = Number(l.quantity || 0);
    if (!l.line.commodityId) return '';
    if (q < 0) return 'Can’t be negative';
    if (q > l.line.invoicedQuantity) return `More than the ${l.line.invoicedQuantity} on the invoice`;
    return '';
  }

  totalQty(): number { return this.lines.reduce((s, l) => s + (l.line.commodityId ? Math.max(0, Number(l.quantity || 0)) : 0), 0); }
  invoicedTotal(): number { return this.lines.reduce((s, l) => s + l.line.invoicedQuantity, 0); }
  warehouseName(): string { return this.data.warehouses.find(w => w.id === this.warehouseId)?.name || 'warehouse'; }

  valid(): boolean {
    return !!this.found && !this.found.alreadyReturned && !!this.warehouseId && !!this.reason
      && (this.reason !== 'Other' || !!this.notes.trim())
      && this.totalQty() > 0 && !this.lines.some(l => this.lineError(l));
  }

  save(): void {
    if (!this.valid() || this.saving || !this.found) return;
    this.saving = true;
    const body = {
      invoiceNumber: this.found.invoiceNumber, company: this.found.company, warehouseId: this.warehouseId,
      reason: this.reason, notes: this.notes.trim() || null,
      lines: this.lines.filter(l => l.line.commodityId && Number(l.quantity) > 0)
        .map(l => ({ commodityId: l.line.commodityId, quantity: Number(l.quantity) }))
    };
    this.http.post<any>(`${environment.apiUrl}/logistics/undelivered-returns`, body).subscribe({
      next: r => { this.toast.done(`${r.invoiceNumber}: ${r.totalQty} unit(s) back in ${r.warehouse}`); this.dialogRef.close(r); },
      error: e => { this.saving = false; this.toast.error(e?.error?.message || 'Could not save the return'); }
    });
  }
}
