import { Component, HostListener, OnDestroy, computed, inject, signal } from '@angular/core';
import { CommonModule } from '@angular/common';
import { FormsModule } from '@angular/forms';
import { MAT_DIALOG_DATA, MatDialog, MatDialogModule, MatDialogRef } from '@angular/material/dialog';
import { MatIconModule } from '@angular/material/icon';
import { MatButtonModule } from '@angular/material/button';
import { MatTooltipModule } from '@angular/material/tooltip';
import { MatProgressSpinnerModule } from '@angular/material/progress-spinner';
import { firstValueFrom } from 'rxjs';
import { BatchDetail, CreditorPacksService, ScanPage, ScanResult } from '../../services/creditor-packs.service';
import { ToastService } from '../../ui/toast.service';
import { ZarPipe } from '../../ui/zar.pipe';

export interface CreditorScanData {
  batchId: number; batchNumber: string;
  /** Payment the clerk opened the upload from — pages default to it. */
  itemId: number | null;
  /** The document slot that was clicked, for the single-upload path. */
  docType: string;
  /** Skip the single / batch question and go straight to the scan. */
  batchOnly?: boolean;
  /** Where the question is asked: a new pack / Add payment ("how is the paperwork coming in?") or a document slot. */
  context?: 'pack' | 'slot';
}
/** 'single' → the caller carries on with its normal flow; 'batch' → documents (and maybe payments) were saved. */
export type CreditorScanResult = { mode: 'single' } | { mode: 'batch'; batch: BatchDetail; submit?: boolean } | undefined;

/**
 * A payment pages can be assigned to: one already on the pack ('i:12') or one this scan will create ('n:ACME#1').
 * Every invoice is its own payment; payments to the same supplier share a group, and the recon / statement / bank letter
 * are put on the whole group ('g:ACME') — saved onto each of its payments.
 */
interface Pay { ref: string; name: string; amount: number | null; isNew: boolean; group: string; invoiceNo: string | null; }
/** Same normalisation as the server's SupplierKey. */
const supplierKey = (name: string) => name.toUpperCase().replace(/\b(PTY|LTD|CC|INC|LIMITED|PROPRIETARY)\b|[^A-Z0-9]/g, '');
interface Page extends ScanPage { sel: boolean; pay: string; }
interface Doc { index: number; kind: string; pay: string; pages: Page[]; }

/** Colour per kind (tile badge + group border). */
const KIND_HUE: Record<string, string> = {
  TaxInvoice: 'var(--color-primary)', SupplierRecon: 'var(--color-cat-purple)', SupplierStatement: 'var(--color-cat-teal)',
  GRV: 'var(--color-cat-amber)', DeliveryNote: 'var(--color-cat-pink)', BankLetter: 'var(--color-ok)',
  PurchaseOrder: 'var(--color-text-2)', SageAgedPayables: 'var(--color-text-2)', CreditorsRecon: 'var(--color-cat-purple)',
  Other: 'var(--color-text-3)', Skip: 'var(--color-text-3)',
};
/** The kinds shown as big buttons (keys 1–7); the rest sit under "More". */
/** One colour per payment number (1, 2, 3…), repeated after ten. */
const PAY_HUES = ['#2563eb', '#d97706', '#7c3aed', '#db2777', '#0891b2', '#65a30d', '#dc2626', '#4f46e5', '#ca8a04', '#0d9488'];
const MAIN_KINDS = ['TaxInvoice', 'SupplierRecon', 'SupplierStatement', 'GRV', 'DeliveryNote', 'BankLetter', 'Skip'];
/** Categorised: one PDF, one payment — every page must be one of these (keys 1–8), and each type except "Leave out" is required. */
const CAT_KINDS = ['TaxInvoice', 'GRV', 'DeliveryNote', 'SupplierRecon', 'SupplierStatement', 'SageAgedPayables', 'BankLetter', 'Skip'];
const CAT_REF = 'n:cat';

/**
 * Monthly creditors: the paperwork comes in either one document at a time (the normal payment form and slots) or as one
 * scan — a single PDF with many pages holding several suppliers' invoices, recons, statements, GRVs, delivery notes and
 * bank confirmation letters. Every page of the scan is shown; the clerk tags what each page is and which payment
 * (supplier) it belongs to — creating payments on the spot — splits / joins pages into documents, and saves. The
 * payments are created and each document lands in its own slot under them.
 */
@Component({
  selector: 'app-creditor-scan-dialog',
  standalone: true,
  imports: [ZarPipe, CommonModule, FormsModule, MatDialogModule, MatIconModule, MatButtonModule, MatTooltipModule, MatProgressSpinnerModule],
  template: `
  <div class="cs">
    <header class="cs__head">
      <mat-icon class="cs__hicon">document_scanner</mat-icon>
      <div class="cs__title">
        <h2>{{ scan() ? (cat() ? 'Categorise the pages — one payment' : 'Tag the scanned pages') : chosenBatch() || data.batchOnly ? 'Upload the scan' : 'How is the paperwork coming in?' }}</h2>
        <p>{{ data.batchNumber }} · Monthly creditor@if (scan(); as s) { · {{ s.fileName }} · {{ s.pageCount }} page{{ s.pageCount === 1 ? '' : 's' }}@if (s.method === 'ocr' || s.method === 'mixed') { · read by OCR } }</p>
      </div>
      <button mat-icon-button type="button" (click)="close()" aria-label="Close"><mat-icon>close</mat-icon></button>
    </header>

    @if (!scan()) {
      @if (!chosenBatch() && !data.batchOnly) {
        <!-- ───── single or one scan ───── -->
        <div class="cs__mode">
          <button type="button" class="cs__opt" (click)="single()">
            <mat-icon>description</mat-icon>
            <b>Single — split up</b>
            <span>{{ data.context === 'slot' ? 'One file is one document — pick the PDF (or Excel recon) for this slot.' : 'Add each payment on its own: upload its invoice and recon, then the other documents under it.' }}</span>
          </button>
          <button type="button" class="cs__opt" (click)="chosenBatch.set(true)">
            <mat-icon>library_books</mat-icon>
            <b>Multiple — one scanned PDF</b>
            <span>One PDF with many pages: several invoices, recons, statements, GRVs, delivery notes and the bank confirmation letter. You tick what each page is and which supplier it's for — the payments are made from it.</span>
          </button>
          @if (data.context !== 'slot') {
            <button type="button" class="cs__opt" (click)="cat.set(true); chosenBatch.set(true)">
              <mat-icon>fact_check</mat-icon>
              <b>Categorised — one PDF, one payment</b>
              <span>One PDF with all the invoices, GRVs and delivery notes plus one recon, one statement, one age analysis and one bank confirmation letter. You only say what each page is; every type must be there, the invoices are added up into one payment, and you can send it straight to the accountant.</span>
            </button>
          }
        </div>
      } @else {
        <!-- ───── pick the scan ───── -->
        <div class="cs__start">
          @if (!busy()) {
            <label class="cs__drop" [class.drag]="dragging()" (dragover)="$event.preventDefault(); dragging.set(true)" (dragleave)="dragging.set(false)" (drop)="onDrop($event)">
              <input type="file" hidden multiple accept=".pdf,.jpg,.jpeg,.png" (change)="onPick($event)" />
              <mat-icon>upload_file</mat-icon>
              <b>Drop the scan here, or click to choose it</b>
              <span>One PDF with all the papers (or several PDFs / photos — they are joined in order) · up to 150 pages</span>
            </label>
            <ul class="cs__how">
              <li><mat-icon>auto_awesome</mat-icon> Every page is read and gets a first guess: invoice, recon, statement, GRV, delivery note, bank letter — and which supplier it's from.</li>
              <li><mat-icon>touch_app</mat-icon> Click pages to select them (Shift-click for a run), then press what they are. Pages next to each other with the same type become one document.</li>
              <li><mat-icon>format_list_numbered</mat-icon> Select the first invoice with its GRV / delivery note and click <b>Payment 1</b>, the next set <b>Payment 2</b> (or <b>+ Payment</b>), and so on. The recon and bank letter go on <b>All payments</b>.</li>
              <li><mat-icon>content_cut</mat-icon> Use the scissors to start a new document — e.g. two invoices back to back.</li>
              <li><mat-icon>playlist_add</mat-icon> Suppliers not on the pack yet become new payments — check the name and amount on the right before saving.</li>
            </ul>
          } @else {
            <div class="cs__busy"><mat-spinner diameter="40"></mat-spinner><b>{{ progress() < 100 ? 'Uploading ' + progress() + '%' : 'Reading every page…' }}</b><span>Scanned pages are OCR'd — a big pile can take a minute.</span></div>
          }
        </div>
      }
    } @else {
      <!-- ───── tag pages ───── -->
      <div class="cs__bar">
        <span class="cs__selcount">{{ selCount() ? selCount() + ' selected' : 'Click pages to select' }}</span>
        <div class="cs__kinds">
          @for (k of mainKinds(); track k.kind) {
            <button type="button" class="cs__kbtn" [style.--hue]="hue(k.kind)" [disabled]="!selCount()" (click)="setKind(k.kind)" [matTooltip]="'Mark selected pages as ' + kindTitle(k.kind) + ' (key ' + keyOf(k.kind) + ')'">
              <i></i>{{ kindTitle(k.kind) }}<kbd>{{ keyOf(k.kind) }}</kbd>
            </button>
          }
          @if (!cat()) {
          <select #more class="cs__more" [disabled]="!selCount()" (change)="more.value && setKind(more.value); more.value = ''">
            <option value="">More…</option>
            @for (k of moreKinds(); track k.kind) { <option [value]="k.kind">{{ k.title }}</option> }
          </select>
          }
        </div>
        @if (!cat()) {
        <label class="cs__pay">Payment
          <select #pay [disabled]="!selCount()" (change)="onPayPick(pay.value); pay.value = ''">
            <option value="">Put selected under…</option>
            @for (g of pickerGroups(); track g.key) {
              <optgroup [label]="g.name">
                @for (p of g.pays; track p.ref) { <option [value]="p.ref">Payment {{ payNo(p.ref) || '–' }} · {{ p.invoiceNo || 'no invoice no.' }}{{ p.isNew ? '' : ' (on the pack)' }}</option> }
                <option [value]="'g:' + g.key">All {{ g.name }} payments (shared — recon, bank letter…)</option>
              </optgroup>
            }
            <option value="+">+ New payment…</option>
          </select>
        </label>
        <button mat-stroked-button type="button" class="cs__newpay" (click)="newPaymentHere()" [disabled]="!canSplitPayment()" matTooltip="This page and the ones after it (for the same payment) become a new payment — for an invoice the system didn't spot"><mat-icon>call_split</mat-icon> New payment from here</button>
        }
        <span class="cs__sp"></span>
        <button mat-button type="button" (click)="selectAll()">Select all</button>
        <button mat-button type="button" [disabled]="!selCount()" (click)="clearSel()">Clear</button>
      </div>
      <!-- ───── put the selection on payment 1, 2, 3… ───── -->
      @if (!cat()) {
      <div class="cs__paybar">
        <span class="lbl"><mat-icon>format_list_numbered</mat-icon> Put selected pages on</span>
        @for (p of payButtons(); track p.ref) {
          <button type="button" class="cs__pbtn" [style.--ph]="payHue(p.ref)" [disabled]="!selCount()" (click)="setPay(p.ref)"
                  [matTooltip]="p.name + (p.invoiceNo ? ' · invoice ' + p.invoiceNo : '') + (p.isNew ? ' (new payment)' : ' (already on the pack)')">
            <b>{{ payNo(p.ref) }}</b><span>Payment {{ payNo(p.ref) }}<small>{{ p.invoiceNo || p.name }}</small></span>
          </button>
        }
        <button type="button" class="cs__pbtn add" [disabled]="!selCount()" (click)="addPaymentForSelection()" matTooltip="Make the selected pages a new payment (same supplier) — select the invoice with its GRV / delivery note, then click this">
          <b>+</b><span>Payment {{ payButtons().length + 1 }}<small>new payment</small></span>
        </button>
        @for (g of pickerGroups(); track g.key) {
          <button type="button" class="cs__pbtn shared" [disabled]="!selCount()" (click)="setPay('g:' + g.key)" [matTooltip]="'One recon / statement / bank letter for every ' + g.name + ' payment'">
            <b><mat-icon>share</mat-icon></b><span>All payments<small>shared · {{ g.name }}</small></span>
          </button>
        }
      </div>
      }

      <div class="cs__body">
        <div class="cs__docs">
          @for (d of docs(); track d.index) {
            <section class="cs__doc" [class.skip]="d.kind === 'Skip'" [class.paid]="!cat() && payNo(d.pay) > 0" [style.--hue]="hue(d.kind)" [style.--ph]="payHue(d.pay)">
              @if (isUnknown(d.kind)) {
                <div class="cs__what">
                  <span><mat-icon>help</mat-icon> Not recognised — what is this?</span>
                  @for (k of mainKinds(); track k.kind) {
                    <button type="button" class="cs__qk" [style.--hue]="hue(k.kind)" (click)="setDocKind(d, k.kind)"><i></i>{{ kindTitle(k.kind) }}</button>
                  }
                </div>
              }
              <header>
                <b>{{ d.kind === 'Skip' ? 'Left out' : d.kind === 'Other' ? 'Other (not recognised)' : kindTitle(d.kind) }}</b>
                @if (d.kind !== 'Skip' && !cat()) {
                  @if (payNo(d.pay); as no) { <span class="pno" [style.background]="payHue(d.pay)">Payment {{ no }}</span> }
                  @if (d.pay.startsWith('g:')) { <span class="pno shared">Shared</span> }
                  <span class="who" [class.miss]="needsPay(d)">{{ isBatchLevel(d.kind) ? 'whole pack' : (payName(d.pay) || 'choose the payment') }}@if (isNewPay(d.pay)) { <em>new</em> }</span>
                }
                <small>{{ d.pages.length }} page{{ d.pages.length === 1 ? '' : 's' }}</small>
                @if (d.index > 0) { <button aria-label="Join with the document before it" mat-icon-button type="button" class="cs__join" (click)="join(d.pages[0])" matTooltip="Join with the document before it"><mat-icon>link</mat-icon></button> }
              </header>
              <div class="cs__tiles">
                @for (p of d.pages; track p.n; let first = $first) {
                  @if (!first) { <button type="button" class="cs__cut" (click)="split(p)" [attr.aria-label]="'Start a new document at page ' + p.n" matTooltip="Start a new document at page {{ p.n }}"><mat-icon>content_cut</mat-icon></button> }
                  <div class="cs__tile" [class.sel]="p.sel" [class.focus]="focus() === p.n" [class.faint]="p.faint" (click)="clickPage(p, $event)">
                    <div class="cs__thumb">
                      @if (img(p.n); as src) { <img [src]="src" alt="" draggable="false" /> }
                      @else if (p.hasImage) { <mat-spinner diameter="18"></mat-spinner> }
                      @else { <p class="cs__txt">{{ p.snippet || 'No text read on this page' }}</p> }
                    </div>
                    <span class="cs__no">{{ p.n }}</span>
                    @if (p.sel) { <mat-icon class="cs__tick">check_circle</mat-icon> }
                    @if (p.invoiceNumber || p.amount) { <span class="cs__num">{{ p.invoiceNumber || '' }}@if (p.invoiceNumber && p.amount) { · }@if (p.amount) { {{ p.amount | zar }} }</span> }
                  </div>
                }
              </div>
            </section>
          }
        </div>

        <aside class="cs__side">
          @if (cat()) {
          <section class="cs__pays cs__check">
            <h4><mat-icon>fact_check</mat-icon> One payment — checklist</h4>
            <label class="cs__rename">Supplier <input [ngModel]="catName()" (ngModelChange)="setCatName($event)" placeholder="Supplier name" /></label>
            <ul class="cs__req">
              @for (r of checklist(); track r.kind) {
                <li [class.ok]="r.count > 0" [style.--hue]="hue(r.kind)">
                  <mat-icon>{{ r.count > 0 ? 'check_circle' : 'cancel' }}</mat-icon>
                  <span>{{ r.title }}</span>
                  <small>{{ r.count > 0 ? r.count + ' document' + (r.count === 1 ? '' : 's') : 'missing' }}</small>
                </li>
              }
              <li [class.ok]="!unknownPages()"><mat-icon>{{ unknownPages() ? 'cancel' : 'check_circle' }}</mat-icon><span>Every page identified</span><small>{{ unknownPages() ? unknownPages() + ' left' : 'yes' }}</small></li>
            </ul>
            <h4 class="sub"><mat-icon>receipt_long</mat-icon> Invoices</h4>
            @for (iv of invoiceRows(); track iv.first) {
              <div class="cs__invrow">
                <button type="button" class="pg" (click)="focus.set(iv.first)" matTooltip="Show this invoice">p{{ iv.pages }}</button>
                <input class="inv" [ngModel]="iv.no" (ngModelChange)="setInv(iv.first, 'no', $event)" placeholder="Invoice no." />
                <input class="amt" type="number" step="0.01" [ngModel]="iv.amount" (ngModelChange)="setInv(iv.first, 'amount', $event)" placeholder="Amount" />
              </div>
            } @empty { <p class="muted">Mark the invoice pages — their amounts are added up here.</p> }
            <div class="cs__total" [class.miss]="!catTotal()"><span>Total of {{ invoiceRows().length }} invoice{{ invoiceRows().length === 1 ? '' : 's' }}</span><b>{{ catTotal() | zar:2 }}</b></div>
            @if (missingAmounts()) { <p class="cs__warnline"><mat-icon>warning</mat-icon> {{ missingAmounts() }} invoice{{ missingAmounts() === 1 ? '' : 's' }} without an amount — type it in.</p> }
          </section>
          } @else {
          <section class="cs__pays">
            <h4><mat-icon>payments</mat-icon> Payments from this scan <span class="cnt">{{ usedPays().length }}</span></h4>
            @for (g of supplierGroups(); track g.key) {
              <div class="cs__sup">
                <div class="cs__suphead"><b>{{ g.name }}</b><small>{{ g.pays.length }} payment{{ g.pays.length === 1 ? '' : 's' }}</small></div>
                @for (p of g.pays; track p.ref) {
                  <div class="cs__payrow" [class.new]="p.isNew">
                    <button type="button" class="no" [style.background]="payHue(p.ref)" [disabled]="!selCount()" (click)="setPay(p.ref)" matTooltip="Put the selected pages on this payment">{{ payNo(p.ref) }}</button>
                    @if (p.isNew) {
                      <input class="inv" [ngModel]="p.invoiceNo" (ngModelChange)="setInvoice(p.ref, $event)" placeholder="Invoice no." />
                      <input class="amt" type="number" step="0.01" [ngModel]="p.amount" (ngModelChange)="setAmount(p.ref, $event)" [placeholder]="'R ' + (guessAmount(p.ref) ?? 'amount')" matTooltip="Leave empty to take the amount off this payment's invoice" />
                    } @else {
                      <span class="inv">{{ p.invoiceNo || '—' }} <em>on the pack</em></span><span class="amt">{{ p.amount | zar:2 }}</span>
                    }
                    <small>{{ docKinds(p) }}</small>
                  </div>
                }
                <div class="cs__shared" [class.none]="!g.shared.length"><mat-icon>share</mat-icon> {{ g.shared.length ? 'Shared by all: ' + g.shared.join(', ') : 'No shared recon / bank letter tagged yet' }}</div>
                @if (g.hasNew) { <label class="cs__rename">Supplier name <input [ngModel]="g.name" (ngModelChange)="renameGroup(g.key, $event)" /></label> }
              </div>
            } @empty { <p class="muted">Tag pages and put them under a payment — every invoice becomes its own payment.</p> }
          </section>
          }
          <div class="cs__view">
            @if (focusPage(); as p) {
              <div class="cs__vhead">
                <button aria-label="Previous page (←)" mat-icon-button type="button" [disabled]="p.n <= 1" (click)="move(-1)" matTooltip="Previous page (←)"><mat-icon>chevron_left</mat-icon></button>
                <b>Page {{ p.n }} of {{ scan()!.pageCount }}</b>
                <button mat-icon-button type="button" [disabled]="p.n >= scan()!.pageCount" (click)="move(1)" matTooltip="Next page (→)"><mat-icon>chevron_right</mat-icon></button>
                <span class="cs__vk" [style.--hue]="hue(p.kind)">{{ kindTitle(p.kind) }}</span>
              </div>
              <div class="cs__vtype">
                <small>This page is:</small>
                @for (k of mainKinds(); track k.kind) {
                  <button type="button" class="cs__qk" [class.on]="p.kind === k.kind" [style.--hue]="hue(k.kind)" (click)="setKind(k.kind, [p.n])"><i></i>{{ kindTitle(k.kind) }}</button>
                }
              </div>
              <div class="cs__vimg">
                @if (img(p.n); as src) { <img [src]="src" alt="Page {{ p.n }}" /> }
                @else { <p class="cs__txt big">{{ p.snippet || 'No preview and no text for this page.' }}</p> }
              </div>
              <dl class="cs__facts">
                <dt>Payment</dt><dd>{{ payName(p.pay) || '—' }}</dd>
                @if (p.supplier) { <dt>Letterhead</dt><dd>{{ p.supplier }}</dd> }
                @if (p.invoiceNumber) { <dt>Invoice no.</dt><dd>{{ p.invoiceNumber }}</dd> }
                @if (p.amount) { <dt>Amount</dt><dd>{{ p.amount | zar:2 }}</dd> }
                @if (p.date) { <dt>Date</dt><dd>{{ p.date | date:'dd MMM yyyy' }}</dd> }
              </dl>
            } @else { <p class="cs__vnone"><mat-icon>preview</mat-icon> Click a page to see it large.</p> }
          </div>
        </aside>
      </div>

      <footer class="cs__foot">
        <div class="cs__sum">
          @for (s of summary(); track s.title) { <span class="chip" [style.--hue]="hue(s.kind)"><i></i>{{ s.count }} × {{ s.title }}</span> }
          @if (newCount()) { <span class="chip new">{{ newCount() }} new payment{{ newCount() === 1 ? '' : 's' }}</span> }
          @if (skipped()) { <span class="chip skip">{{ skipped() }} page{{ skipped() === 1 ? '' : 's' }} left out</span> }
          @if (unknownPages()) { <span class="warn soft"><mat-icon>help</mat-icon> {{ unknownPages() }} page{{ unknownPages() === 1 ? '' : 's' }} not recognised — pick a type</span> }
          @if (missingPays() && !cat()) { <span class="warn"><mat-icon>warning</mat-icon> {{ missingPays() }} document{{ missingPays() === 1 ? '' : 's' }} still need a payment</span> }
          @if (unnamed()) { <span class="warn"><mat-icon>warning</mat-icon> give every new payment a supplier name</span> }
        </div>
        <button mat-button type="button" (click)="close()">Cancel</button>
        @if (cat()) {
          <button mat-stroked-button type="button" [disabled]="saving() || !toSave().length || !catName().trim()" (click)="save(false)" matTooltip="Save the payment and its documents on the pack — finish and send later">
            <mat-icon>save</mat-icon> Save
          </button>
          <button mat-flat-button color="primary" type="button" [disabled]="saving() || !catReady()" (click)="save(true)"
                  [matTooltip]="catReady() ? 'Save the payment, then sign and send the pack to the accountant' : 'Every type must have a document, every page must be identified and every invoice needs an amount'">
            @if (saving()) { <mat-spinner diameter="16"></mat-spinner> } @else { <mat-icon>send</mat-icon> }
            Save &amp; submit to accountant · {{ catTotal() | zar:2 }}
          </button>
        } @else {
        <button mat-flat-button color="primary" type="button" [disabled]="saving() || !toSave().length || missingPays() > 0 || unnamed()" (click)="save()">
          @if (saving()) { <mat-spinner diameter="16"></mat-spinner> } @else { <mat-icon>save</mat-icon> }
          Save {{ toSave().length }} document{{ toSave().length === 1 ? '' : 's' }}
        </button>
        }
      </footer>
    }
  </div>
  `,
  styles: [`
    :host { display:block; }
    .cs { display:flex; flex-direction:column; max-height:94vh; min-height:min(560px, 90vh); background:var(--color-surface); color:var(--color-text); }
    .cs__head { display:flex; align-items:center; gap:12px; padding:14px 18px; border-bottom:1px solid var(--color-line);
      h2 { margin:0; font-size:var(--text-lg); } p { margin:2px 0 0; color:var(--color-text-2); font-size:var(--text-sm); } }
    .cs__hicon { color:var(--color-primary); }
    .cs__title { flex:1; min-width:0; }

    .cs__mode { display:grid; grid-template-columns:repeat(auto-fit, minmax(260px, 1fr)); gap:16px; padding:28px; }
    .cs__opt { display:flex; flex-direction:column; align-items:flex-start; gap:8px; text-align:left; padding:22px; border:2px solid var(--color-line); border-radius:14px; background:var(--color-surface); color:inherit; cursor:pointer; font:inherit;
      mat-icon { color:var(--color-primary); font-size:32px; width:32px; height:32px; } b { font-size:var(--text-lg); } span { color:var(--color-text-2); font-size:var(--text-sm); line-height:1.45; }
      &:hover, &:focus-visible { border-color:var(--color-primary); background:var(--color-primary-soft); outline:none; } }

    .cs__start { padding:24px 28px 28px; }
    .cs__drop { display:flex; flex-direction:column; align-items:center; gap:6px; padding:42px 18px; border:2px dashed var(--color-line); border-radius:14px; cursor:pointer; text-align:center;
      mat-icon { font-size:40px; width:40px; height:40px; color:var(--color-primary); } span { color:var(--color-text-2); font-size:var(--text-sm); }
      &.drag, &:hover { border-color:var(--color-primary); background:var(--color-primary-soft); } }
    .cs__how { list-style:none; padding:0; margin:18px 0 0; display:grid; gap:8px; li { display:flex; gap:8px; align-items:flex-start; color:var(--color-text-2); font-size:var(--text-sm); } mat-icon { color:var(--color-primary); font-size:18px; width:18px; height:18px; flex:none; } }
    .cs__busy { display:flex; flex-direction:column; align-items:center; gap:10px; padding:60px 0; span { color:var(--color-text-2); font-size:var(--text-sm); } }

    .cs__bar { display:flex; flex-wrap:wrap; align-items:center; gap:8px 12px; padding:10px 18px; border-bottom:1px solid var(--color-line); background:var(--color-surface-2); }
    .cs__selcount { font-weight:700; font-size:var(--text-sm); min-width:110px; }
    .cs__kinds { display:flex; flex-wrap:wrap; gap:6px; align-items:center; }
    .cs__kbtn { display:inline-flex; align-items:center; gap:6px; padding:5px 10px; border:1px solid var(--color-line); border-radius:999px; background:var(--color-surface); color:inherit; font:inherit; font-size:var(--text-sm); font-weight:600; cursor:pointer;
      i { width:10px; height:10px; border-radius:50%; background:var(--hue); } kbd { font-size:var(--text-xs); padding:0 4px; border:1px solid var(--color-line); border-radius:4px; color:var(--color-text-3); }
      &:hover:not(:disabled) { border-color:var(--hue); } &:disabled { opacity:.45; cursor:default; } }
    .cs__more, .cs__pay select { padding:5px 8px; border:1px solid var(--color-line); border-radius:8px; background:var(--color-surface); color:inherit; font:inherit; font-size:var(--text-sm); max-width:260px; }
    .cs__pay { display:inline-flex; align-items:center; gap:6px; font-size:var(--text-sm); color:var(--color-text-2); }
    .cs__sp { flex:1; }

    .cs__body { flex:1; min-height:0; display:grid; grid-template-columns:minmax(0, 1fr) minmax(320px, 38%); }
    .cs__docs { overflow:auto; padding:14px 18px; display:flex; flex-direction:column; gap:12px; }
    .cs__doc { border:1px solid var(--color-line); border-left:4px solid var(--hue); border-radius:10px; padding:8px 10px 10px;
      header { display:flex; align-items:center; gap:8px; margin-bottom:8px; b { color:var(--hue); } small { color:var(--color-text-3); } }
      .who { font-size:var(--text-sm); color:var(--color-text-2); em { font-style:normal; font-size:var(--text-xs); font-weight:800; margin-left:4px; padding:0 6px; border-radius:999px; background:var(--color-primary-soft); color:var(--color-primary); } &.miss { color:var(--color-danger); font-weight:700; } }
      &.skip { opacity:.6; border-left-style:dashed; }
      &.paid { box-shadow:inset 0 3px 0 var(--ph); } }
    .cs__what { display:flex; flex-wrap:wrap; align-items:center; gap:6px; margin:0 0 8px; padding:6px 8px; border-radius:8px; background:var(--color-warning-soft, #fef3c7);
      > span { display:inline-flex; align-items:center; gap:4px; font-size:var(--text-sm); font-weight:700; color:var(--color-warning, #b45309); margin-right:4px; mat-icon { font-size:18px; width:18px; height:18px; } } }
    .cs__qk { display:inline-flex; align-items:center; gap:5px; padding:3px 10px; border:1px solid var(--hue); border-radius:999px; background:var(--color-surface); color:var(--color-text); font:inherit; font-size:var(--text-xs); font-weight:700; cursor:pointer;
      i { width:8px; height:8px; border-radius:50%; background:var(--hue); }
      &:hover { background:color-mix(in srgb, var(--hue) 14%, var(--color-surface)); }
      &.on { background:var(--hue); color:#fff; i { background:#fff; } } }
    .cs__vtype { display:flex; flex-wrap:wrap; align-items:center; gap:5px; padding:6px 10px; border-bottom:1px solid var(--color-line); small { color:var(--color-text-3); font-size:var(--text-xs); margin-right:2px; } }
    .cs__check { max-height:55%;
      h4.sub { margin:12px 0 6px; } }
    .cs__req { list-style:none; margin:8px 0 0; padding:0; display:grid; gap:3px;
      li { display:grid; grid-template-columns:20px 1fr auto; align-items:center; gap:6px; font-size:var(--text-sm); color:var(--color-danger);
        mat-icon { font-size:18px; width:18px; height:18px; } span { color:var(--color-text); font-weight:600; } small { font-size:var(--text-xs); }
        &.ok { color:var(--color-ok); small { color:var(--color-text-3); } } } }
    .cs__invrow { display:grid; grid-template-columns:auto minmax(0,1fr) 110px; gap:6px; align-items:center; padding:3px 0;
      .pg { border:1px solid var(--color-line); background:var(--color-surface-2); color:var(--color-text-2); border-radius:6px; font:inherit; font-size:var(--text-xs); padding:2px 6px; cursor:pointer; }
      input { padding:4px 6px; border:1px solid var(--color-line); border-radius:6px; background:var(--color-surface); color:inherit; font:inherit; font-size:var(--text-sm); min-width:0; }
      .inv { font-family:ui-monospace, Menlo, Consolas, monospace; } .amt { text-align:right; } }
    .cs__total { display:flex; justify-content:space-between; align-items:baseline; margin-top:8px; padding-top:8px; border-top:2px solid var(--color-line); font-size:var(--text-sm);
      b { font-size:var(--text-lg); } &.miss b { color:var(--color-danger); } }
    .cs__warnline { display:flex; align-items:center; gap:4px; margin:6px 0 0; color:var(--color-danger); font-size:var(--text-xs); mat-icon { font-size:16px; width:16px; height:16px; } }
    .cs__paybar { display:flex; flex-wrap:wrap; align-items:center; gap:6px 8px; padding:8px 18px; border-bottom:1px solid var(--color-line);
      .lbl { display:inline-flex; align-items:center; gap:4px; font-size:var(--text-sm); font-weight:700; color:var(--color-text-2); margin-right:4px; mat-icon { font-size:18px; width:18px; height:18px; } } }
    .cs__pbtn { --ph:var(--color-primary); display:inline-flex; align-items:center; gap:7px; padding:3px 10px 3px 3px; border:1.5px solid var(--ph); border-radius:999px; background:var(--color-surface); color:var(--color-text); cursor:pointer; font:inherit; text-align:left;
      b { width:26px; height:26px; border-radius:50%; background:var(--ph); color:#fff; display:grid; place-items:center; font-size:var(--text-sm); font-weight:800; mat-icon { font-size:16px; width:16px; height:16px; } }
      span { display:flex; flex-direction:column; line-height:1.1; font-size:var(--text-sm); font-weight:700; max-width:150px; }
      small { font-weight:400; font-size:var(--text-xs); color:var(--color-text-3); white-space:nowrap; overflow:hidden; text-overflow:ellipsis; }
      &:hover:not(:disabled) { background:color-mix(in srgb, var(--ph) 12%, var(--color-surface)); }
      &:disabled { opacity:.5; cursor:default; }
      &.add { --ph:var(--color-text-2); border-style:dashed; }
      &.shared { --ph:var(--color-ok); } }
    .cs__join { margin-left:auto; width:30px; height:30px; padding:3px; mat-icon { font-size:18px; width:18px; height:18px; } }
    .cs__tiles { display:flex; flex-wrap:wrap; align-items:center; gap:6px; }
    .cs__cut { border:none; background:none; color:var(--color-text-3); cursor:pointer; padding:2px; border-radius:6px; mat-icon { font-size:16px; width:16px; height:16px; } &:hover { color:var(--color-danger); background:var(--color-danger-soft); } }
    .cs__tile { position:relative; width:96px; height:128px; border:2px solid var(--color-line); border-radius:8px; overflow:hidden; cursor:pointer; user-select:none; background:var(--color-surface);
      &.sel { border-color:var(--color-primary); box-shadow:0 0 0 2px color-mix(in srgb, var(--color-primary) 25%, transparent); }
      &.focus { outline:2px dashed var(--hue); outline-offset:2px; } &.faint .cs__thumb { opacity:.55; } }
    .cs__thumb { width:100%; height:100%; display:grid; place-items:center; background:var(--color-surface-2); img { width:100%; height:100%; object-fit:cover; object-position:top; } }
    .cs__txt { margin:0; padding:6px; font-size:var(--text-xs); line-height:1.25; color:var(--color-text-2); overflow:hidden; height:100%; &.big { font-size:var(--text-sm); height:auto; } }
    .cs__no { position:absolute; top:3px; left:3px; background:rgba(17,24,39,.8); color:#fff; font-size:var(--text-xs); font-weight:800; padding:0 6px; border-radius:999px; }
    .cs__tick { position:absolute; top:2px; right:2px; color:var(--color-primary); background:var(--color-surface); border-radius:50%; font-size:18px; width:18px; height:18px; }
    .cs__num { position:absolute; left:0; right:0; bottom:0; padding:2px 4px; font-size:var(--text-xs); font-family:ui-monospace, Menlo, Consolas, monospace; background:var(--color-surface); border-top:1px solid var(--color-line); white-space:nowrap; overflow:hidden; text-overflow:ellipsis; }

    .cs__side { border-left:1px solid var(--color-line); display:flex; flex-direction:column; min-height:0; }
    .cs__pays { padding:10px 12px; border-bottom:1px solid var(--color-line); max-height:38%; overflow:auto;
      h4 { display:flex; align-items:center; gap:6px; margin:0 0 8px; font-size:var(--text-sm); mat-icon { font-size:18px; width:18px; height:18px; color:var(--color-primary); } }
      .muted { margin:0; color:var(--color-text-3); font-size:var(--text-sm); } }
    .cs__sup { border:1px solid var(--color-line); border-radius:10px; padding:6px 10px 8px; margin-bottom:8px; }
    .cs__suphead { display:flex; align-items:baseline; gap:8px; b { font-size:var(--text-sm); } small { color:var(--color-text-3); font-size:var(--text-xs); } }
    .cs__payrow { display:grid; grid-template-columns:22px minmax(0, 1fr) 110px; gap:2px 8px; align-items:center; padding:5px 0; border-top:1px solid var(--color-line);
      .no { grid-row:span 2; align-self:start; margin-top:3px; width:20px; height:20px; padding:0; border:none; border-radius:50%; background:var(--color-primary); color: var(--color-on-primary); font-size:var(--text-xs); font-weight:800; display:grid; place-items:center; cursor:pointer; &:disabled { cursor:default; } }
      .inv { font-family:ui-monospace, Menlo, Consolas, monospace; font-size:var(--text-sm); min-width:0; overflow:hidden; text-overflow:ellipsis; em { font-family:inherit; font-style:normal; font-size:var(--text-xs); color:var(--color-text-3); } }
      .amt { text-align:right; font-size:var(--text-sm); }
      input { padding:4px 6px; border:1px solid var(--color-line); border-radius:6px; background:var(--color-surface); color:inherit; font:inherit; font-size:var(--text-sm); min-width:0; }
      small { grid-column:2 / -1; color:var(--color-text-3); font-size:var(--text-xs); } }
    .cs__shared { display:flex; align-items:center; gap:6px; margin-top:4px; padding:4px 8px; border-radius:6px; background:var(--color-ok-soft); color:var(--color-ok); font-size:var(--text-xs); font-weight:700;
      mat-icon { font-size:14px; width:14px; height:14px; } &.none { background:var(--color-warn-soft); color:var(--color-warn); } }
    .cs__rename { display:flex; align-items:center; gap:6px; margin-top:6px; font-size:var(--text-xs); color:var(--color-text-3);
      input { flex:1; padding:3px 6px; border:1px solid var(--color-line); border-radius:6px; background:var(--color-surface); color:inherit; font:inherit; font-size:var(--text-sm); } }
    .cs__newpay { font-size:var(--text-sm); }
    .pno { font-size:var(--text-xs); font-weight:800; padding:1px 7px; border-radius:999px; background:var(--color-primary); color:var(--color-on-primary, #fff); &.shared { background:var(--color-ok); } }
    .cs__view { flex:1; min-height:0; display:flex; flex-direction:column; }
    .cs__vhead { display:flex; align-items:center; gap:4px; padding:6px 10px; border-bottom:1px solid var(--color-line); b { font-size:var(--text-sm); } }
    .cs__vk { margin-left:auto; font-size:var(--text-xs); font-weight:800; padding:2px 8px; border-radius:999px; color:var(--hue); border:1px solid var(--hue); }
    .cs__vimg { flex:1; min-height:0; overflow:auto; padding:10px; background:var(--color-surface-2); img { width:100%; display:block; box-shadow:0 1px 4px rgba(0,0,0,.15); } }
    .cs__facts { display:grid; grid-template-columns:auto 1fr; gap:2px 10px; margin:0; padding:8px 12px; font-size:var(--text-sm); border-top:1px solid var(--color-line); dt { color:var(--color-text-3); } dd { margin:0; } }
    .cs__vnone { display:flex; gap:8px; align-items:center; padding:24px; color:var(--color-text-3); }

    .cs__foot { display:flex; align-items:center; gap:10px; padding:10px 18px; border-top:1px solid var(--color-line);
      button mat-spinner { display:inline-block; margin-right:6px; } }
    .cs__sum { flex:1; display:flex; flex-wrap:wrap; gap:6px; align-items:center;
      .chip { display:inline-flex; align-items:center; gap:5px; font-size:var(--text-xs); font-weight:700; padding:3px 9px; border-radius:999px; background:var(--color-surface-2); i { width:8px; height:8px; border-radius:50%; background:var(--hue); } &.skip { color:var(--color-text-3); } &.new { background:var(--color-primary-soft); color:var(--color-primary); } }
      .warn { display:inline-flex; align-items:center; gap:4px; color:var(--color-danger); font-size:var(--text-sm); font-weight:600; mat-icon { font-size:16px; width:16px; height:16px; } &.soft { color:var(--color-warning, #b45309); } } }

    @media (max-width: 860px) {
      .cs__body { grid-template-columns:1fr; } .cs__view { display:none; } .cs__side { border-left:none; border-top:1px solid var(--color-line); }
    }
  `]
})
export class CreditorScanDialogComponent implements OnDestroy {
  data = inject<CreditorScanData>(MAT_DIALOG_DATA);
  private ref = inject(MatDialogRef<CreditorScanDialogComponent, CreditorScanResult>);
  private api = inject(CreditorPacksService);
  private toast = inject(ToastService);

  static open(dialog: MatDialog, data: CreditorScanData) {
    return dialog.open<CreditorScanDialogComponent, CreditorScanData, CreditorScanResult>(CreditorScanDialogComponent, {
      data, width: 'min(1440px, 97vw)', maxWidth: '97vw', maxHeight: '96vh', disableClose: true, autoFocus: false,
    });
  }

  chosenBatch = signal(false);
  /** Categorised: one PDF, one payment — only say what each page is. */
  cat = signal(false);
  dragging = signal(false);
  busy = signal(false);
  progress = signal(0);
  saving = signal(false);
  scan = signal<ScanResult | null>(null);
  pages = signal<Page[]>([]);
  pays = signal<Pay[]>([]);
  focus = signal<number>(0);
  private images = signal<Record<number, string>>({});
  private groupNames = new Map<string, string>();
  private lastClicked = 0;
  private newSeq = 0;

  private kindList(): string[] { return this.cat() ? CAT_KINDS : MAIN_KINDS; }
  mainKinds = computed(() => { const l = this.kindList(); return (this.scan()?.kinds ?? []).filter(k => l.includes(k.kind)).sort((a, b) => l.indexOf(a.kind) - l.indexOf(b.kind)); });
  moreKinds = computed(() => (this.scan()?.kinds ?? []).filter(k => !MAIN_KINDS.includes(k.kind)));
  selCount = computed(() => this.pages().filter(p => p.sel).length);
  focusPage = computed(() => this.pages().find(p => p.n === this.focus()) ?? null);

  /** Consecutive pages with the same kind and payment form one document, unless a page starts a new one. */
  docs = computed<Doc[]>(() => {
    const out: Doc[] = [];
    let cur: Doc | null = null;
    for (const p of this.pages()) {
      const pay = this.isBatchLevel(p.kind) || p.kind === 'Skip' ? '' : p.pay;
      if (!cur || p.startsNew || p.kind !== cur.kind || pay !== cur.pay) { cur = { index: out.length, kind: p.kind, pay, pages: [] }; out.push(cur); }
      cur.pages.push(p);
    }
    return out;
  });
  toSave = computed(() => this.docs().filter(d => d.kind !== 'Skip'));
  skipped = computed(() => this.pages().filter(p => p.kind === 'Skip').length);
  missingPays = computed(() => this.toSave().filter(d => this.needsPay(d)).length);
  /** Payments that documents of their own point at. */
  private ownRefs = computed(() => new Set(this.toSave().filter(d => !d.pay.startsWith('g:')).map(d => d.pay)));
  /** Payments that will exist after saving and get documents: new ones with their own invoice / GRV…, and existing ones on the pack. */
  usedPays = computed(() => {
    const own = this.ownRefs(), groups = new Set(this.toSave().filter(d => d.pay.startsWith('g:')).map(d => d.pay.slice(2)));
    return this.pays().filter(p => own.has(p.ref) || (!p.isNew && groups.has(p.group)));
  });
  /** Suppliers in this scan, each with its payments and the documents shared by all of them. */
  supplierGroups = computed(() => {
    const out: { key: string; name: string; pays: Pay[]; shared: string[]; hasNew: boolean }[] = [];
    for (const p of this.usedPays()) {
      let g = out.find(x => x.key === p.group);
      if (!g) { g = { key: p.group, name: this.groupName(p.group), pays: [], shared: [], hasNew: false }; out.push(g); }
      if (p.isNew) g.hasNew = true;
      g.pays.push(p);
    }
    for (const d of this.toSave().filter(d => d.pay.startsWith('g:'))) {
      const g = out.find(x => x.key === d.pay.slice(2)); if (g) g.shared.push(this.kindTitle(d.kind));
    }
    return out;
  });
  /** Every supplier the pay picker offers ("All … payments"), in order of first appearance. */
  pickerGroups = computed(() => {
    const keys: string[] = [];
    for (const p of this.pays()) if (!keys.includes(p.group)) keys.push(p.group);
    return keys.map(k => ({ key: k, name: this.groupName(k), pays: this.pays().filter(p => p.group === k) }));
  });
  newCount = computed(() => this.usedPays().filter(p => p.isNew).length);
  unnamed = computed(() => this.usedPays().some(p => p.isNew && !p.name.trim()));
  summary = computed(() => {
    const m = new Map<string, { kind: string; title: string; count: number }>();
    for (const d of this.toSave()) { const s = m.get(d.kind) ?? { kind: d.kind, title: this.kindTitle(d.kind), count: 0 }; s.count++; m.set(d.kind, s); }
    return [...m.values()];
  });

  // ── step 1 ──
  single(): void { this.ref.close({ mode: 'single' }); }
  onPick(e: Event): void { const inp = e.target as HTMLInputElement; const files = Array.from(inp.files ?? []); inp.value = ''; this.start(files); }
  onDrop(e: DragEvent): void { e.preventDefault(); this.dragging.set(false); this.start(Array.from(e.dataTransfer?.files ?? [])); }

  private start(files: File[]): void {
    files = files.filter(f => /\.(pdf|jpe?g|png)$/i.test(f.name));
    if (!files.length) { this.toast.warn('Choose a PDF (or JPG / PNG photos of the pages).'); return; }
    this.busy.set(true); this.progress.set(0);
    this.api.scanUpload(this.data.batchId, files, this.data.itemId, pct => this.progress.set(pct)).subscribe({
      next: r => {
        this.busy.set(false);
        this.pays.set([
          ...r.items.map(i => ({ ref: 'i:' + i.id, name: i.supplierName, amount: i.amount, isNew: false, group: i.group ?? supplierKey(i.supplierName), invoiceNo: i.invoiceNumbers ?? null })),
          ...(r.proposals ?? []).map(p => ({ ref: 'n:' + p.key, name: p.supplierName, amount: null, isNew: true, group: p.group || supplierKey(p.supplierName), invoiceNo: p.invoiceNumber ?? null })),
        ]);
        for (const g of r.groups ?? []) this.groupNames.set(g.key, g.name);
        if (this.cat()) {
          const counts = new Map<string, number>();
          for (const p of r.proposals ?? []) if (p.supplierName) counts.set(p.supplierName, (counts.get(p.supplierName) ?? 0) + 1);
          const name = [...counts.entries()].sort((a, b) => b[1] - a[1])[0]?.[0] ?? r.groups?.[0]?.name ?? r.pages.find(p => p.supplier)?.supplier ?? '';
          this.pays.set([{ ref: CAT_REF, name, amount: null, isNew: true, group: supplierKey(name || 'SUPPLIER'), invoiceNo: null }]);
          this.pages.set(r.pages.map(p => ({ ...p, sel: false, pay: CAT_REF })));
          this.scan.set(r); this.focus.set(1); this.loadImages(r);
          return;
        }
        this.pages.set(r.pages.map(p => ({ ...p, sel: false, pay: p.shareGroup ? 'g:' + p.shareGroup : p.itemId ? 'i:' + p.itemId : p.newKey ? 'n:' + p.newKey : '' })));
        this.scan.set(r);
        this.focus.set(1);
        this.loadImages(r);
      },
      error: e => { this.busy.set(false); this.toast.error(e?.error?.message || 'The scan could not be read.'); },
    });
  }

  private async loadImages(r: ScanResult): Promise<void> {
    const queue = r.pages.filter(p => p.hasImage).map(p => p.n);
    const worker = async () => {
      while (queue.length && this.scan()?.scanId === r.scanId) {
        const n = queue.shift()!;
        try {
          const blob = await firstValueFrom(this.api.scanPageImage(this.data.batchId, r.scanId, n));
          this.images.update(m => ({ ...m, [n]: URL.createObjectURL(blob) }));
        } catch { /* tile falls back to the text snippet */ }
      }
    };
    await Promise.all([worker(), worker(), worker(), worker()]);
  }
  img(n: number): string | null { return this.images()[n] ?? null; }

  // ── look-ups ──
  kindTitle(kind: string): string { return kind === 'SageAgedPayables' ? 'Age analysis' : this.scan()?.kinds.find(k => k.kind === kind)?.title ?? kind; }
  /** The system couldn't tell what it is — or, when categorising, it's a type that pack doesn't take. */
  isUnknown(kind: string): boolean { return kind === 'Other' || (this.cat() && !CAT_KINDS.includes(kind)); }
  hue(kind: string): string { return KIND_HUE[kind] ?? 'var(--color-text-3)'; }
  isBatchLevel(kind: string): boolean { return !!this.scan()?.kinds.find(k => k.kind === kind)?.batchLevel; }
  isShared(kind: string): boolean { return !!this.scan()?.kinds.find(k => k.kind === kind)?.shared; }
  groupName(key: string): string { return this.groupNames.get(key) ?? this.pays().find(p => p.group === key)?.name ?? 'Supplier'; }
  /** The payments a document shared with a supplier ends up on. */
  groupTargets(key: string): Pay[] { const own = this.ownRefs(); return this.pays().filter(p => p.group === key && (own.has(p.ref) || !p.isNew)); }
  needsPay(d: Doc): boolean {
    if (d.kind === 'Skip' || this.isBatchLevel(d.kind)) return false;
    if (d.pay.startsWith('g:')) return this.groupTargets(d.pay.slice(2)).length === 0;
    return !this.pays().some(p => p.ref === d.pay);
  }
  payName(ref: string): string {
    if (ref.startsWith('g:')) { const n = this.groupTargets(ref.slice(2)).length; return `All ${this.groupName(ref.slice(2))} payments` + (n ? ` (${n})` : ''); }
    const p = this.pays().find(x => x.ref === ref);
    return p ? p.name + (p.invoiceNo ? ' · ' + p.invoiceNo : '') : '';
  }
  isNewPay(ref: string): boolean { return !!this.pays().find(p => p.ref === ref)?.isNew; }
  keyOf(kind: string): string { const i = this.kindList().indexOf(kind); return i >= 0 ? String(i + 1) : ''; }
  /** Document kinds this payment gets: its own plus the supplier's shared ones. */
  docKinds(p: Pay): string {
    const own = this.toSave().filter(d => d.pay === p.ref).map(d => this.kindTitle(d.kind));
    return own.join(', ') || 'shared documents only';
  }
  /** What the server will fill in when the amount is left empty: this payment's invoice(s) added up. */
  guessAmount(ref: string): string | null {
    const inv = this.toSave().filter(d => d.pay === ref && d.kind === 'TaxInvoice').map(d => d.pages.find(p => p.amount)?.amount ?? 0).reduce((a, b) => a + b, 0);
    return inv ? inv.toFixed(2) : null;
  }

  // ── tagging ──
  clickPage(p: Page, e: MouseEvent): void {
    this.focus.set(p.n);
    const list = this.pages();
    if (e.shiftKey && this.lastClicked) {
      const [a, b] = [Math.min(this.lastClicked, p.n), Math.max(this.lastClicked, p.n)];
      this.pages.set(list.map(x => x.n >= a && x.n <= b ? { ...x, sel: true } : x));
    } else {
      this.pages.set(list.map(x => x.n === p.n ? { ...x, sel: !x.sel } : x));
    }
    this.lastClicked = p.n;
  }
  selectAll(): void { this.pages.update(l => l.map(p => ({ ...p, sel: true }))); }
  clearSel(): void { this.pages.update(l => l.map(p => ({ ...p, sel: false }))); }

  /** Selected pages (or the page in view when nothing is selected) become this kind; the selection is cleared. */
  setKind(kind: string, only?: number[]): void {
    const target = only ? new Set(only) : this.targets();
    if (!target.size) return;
    const shared = this.isShared(kind);
    const list = this.pages();
    this.pages.set(list.map(p => {
      if (!target.has(p.n)) return p;
      let pay = p.pay;
      if (this.cat()) return { ...p, kind, pay: CAT_REF, sel: false };
      // Recon / statement / bank letter go on all of the supplier's payments; anything else on one payment.
      if (shared && !pay.startsWith('g:')) pay = 'g:' + (this.groupOf(pay) ?? '');
      else if (!shared && pay.startsWith('g:')) pay = this.nearestPay(list, p.n, pay.slice(2));
      return { ...p, kind, pay, sel: false };
    }));
  }
  /** Quick-type a whole document (e.g. one the system couldn't recognise) in one click. */
  setDocKind(d: Doc, kind: string): void { this.setKind(kind, d.pages.map(p => p.n)); }
  /** Pages still typed "Other" — the system couldn't tell what they are. */
  unknownPages = computed(() => this.pages().filter(p => this.isUnknown(p.kind)).length);

  // ── categorised: one payment ──
  private invEdits = signal<Record<number, { no?: string | null; amount?: number | null }>>({});
  catName = computed(() => this.pays().find(p => p.ref === CAT_REF)?.name ?? '');
  setCatName(v: string): void { this.pays.update(l => l.map(p => p.ref === CAT_REF ? { ...p, name: v, group: supplierKey(v || 'SUPPLIER') } : p)); }
  /** Each required type and how many documents it has. */
  checklist = computed(() => CAT_KINDS.filter(k => k !== 'Skip').map(kind => ({ kind, title: this.kindTitle(kind), count: this.toSave().filter(d => d.kind === kind).length })));
  /** Every invoice document with the number and amount read off it (or typed over). */
  invoiceRows = computed(() => this.toSave().filter(d => d.kind === 'TaxInvoice').map(d => {
    const first = d.pages[0].n, last = d.pages[d.pages.length - 1].n, e = this.invEdits()[first] ?? {};
    const read = [...d.pages].reverse().find(p => p.amount)?.amount ?? null;
    return { first, pages: first === last ? `${first}` : `${first}–${last}`,
      no: e.no !== undefined ? e.no : d.pages.find(p => p.invoiceNumber)?.invoiceNumber ?? null,
      amount: e.amount !== undefined ? e.amount : read };
  }));
  setInv(first: number, field: 'no' | 'amount', v: string | number | null): void {
    const val = field === 'amount' ? (v === '' || v === null || !isFinite(Number(v)) ? null : Number(v)) : (String(v ?? '').trim() || null);
    this.invEdits.update(m => ({ ...m, [first]: { ...(m[first] ?? {}), [field]: val } }));
  }
  catTotal = computed(() => Math.round(this.invoiceRows().reduce((a, r) => a + (r.amount ?? 0), 0) * 100) / 100);
  missingAmounts = computed(() => this.invoiceRows().filter(r => !r.amount).length);
  /** Ready to go to the accountant: every type there, every page identified, every invoice priced, a supplier. */
  catReady = computed(() => this.checklist().every(r => r.count > 0) && !this.unknownPages() && !this.missingAmounts() && this.catTotal() > 0 && !!this.catName().trim());
  private groupOf(ref: string): string | null { return ref.startsWith('g:') ? ref.slice(2) : this.pays().find(p => p.ref === ref)?.group ?? null; }
  /** The payment of the closest page before (else after) this one, for the same supplier. */
  private nearestPay(list: Page[], n: number, group: string): string {
    const ok = (p: Page) => !p.pay.startsWith('g:') && p.pay && this.groupOf(p.pay) === group;
    return [...list].reverse().find(p => p.n < n && ok(p))?.pay ?? list.find(p => p.n > n && ok(p))?.pay ?? '';
  }
  onPayPick(v: string): void {
    if (!v) return;
    if (v !== '+') { this.setPay(v); return; }
    const first = this.pages().find(p => p.sel) ?? this.focusPage();
    const cur = first ? this.pays().find(p => p.ref === first.pay) ?? null : null;
    const curGroup = first ? this.groupOf(first.pay) : null;
    const name = prompt('Supplier for the new payment', cur?.name ?? (curGroup ? this.groupName(curGroup) : first?.supplier ?? ''))?.trim();
    if (!name) return;
    const key = supplierKey(name);
    const group = [...this.groupNames.keys(), ...this.pays().map(p => p.group)].find(g => g === key) ?? key;
    if (!this.groupNames.has(group)) this.groupNames.set(group, name);
    const ref = `n:new${++this.newSeq}`;
    const inv = this.pages().filter(p => p.sel).find(p => p.invoiceNumber)?.invoiceNumber ?? first?.invoiceNumber ?? null;
    this.pays.update(l => [...l, { ref, name, amount: null, isNew: true, group, invoiceNo: inv }]);
    this.setPay(ref);
  }
  setPay(ref: string): void {
    const target = this.targets();
    if (!target.size) return;
    this.pages.update(l => l.map(p => target.has(p.n) ? { ...p, pay: ref, sel: false } : p));
  }
  /** Payment 1, 2, 3… buttons, in the order they appear in the pile. */
  payButtons = computed(() => [...this.usedPays()].sort((a, b) => this.payNo(a.ref) - this.payNo(b.ref)));
  /** Each payment number gets its own colour so the pile reads as payment 1, payment 2, … at a glance. */
  payHue(ref: string): string {
    if (ref?.startsWith('g:')) return 'var(--color-ok)';
    const n = this.payNo(ref);
    return n ? PAY_HUES[(n - 1) % PAY_HUES.length] : 'transparent';
  }
  /** "+ Payment N": the selected pages become the next payment, to the same supplier as the pages around them. */
  addPaymentForSelection(): void {
    const sel = this.pages().filter(p => p.sel);
    if (!sel.length) return;
    const list = this.pages();
    const group = sel.map(p => p.pay ? this.groupOf(p.pay) : null).find(g => !!g)
      ?? this.nearestGroup(list, sel[0].n) ?? this.pickerGroups()[0]?.key ?? null;
    if (!group) { this.onPayPick('+'); return; }
    const ref = `n:new${++this.newSeq}`;
    const inv = sel.find(p => p.kind === 'TaxInvoice' && p.invoiceNumber)?.invoiceNumber ?? sel.find(p => p.invoiceNumber)?.invoiceNumber ?? null;
    this.pays.update(l => [...l, { ref, name: this.groupName(group), amount: null, isNew: true, group, invoiceNo: inv }]);
    const first = sel[0].n;
    this.pages.update(l => l.map(p => p.sel ? { ...p, pay: ref, sel: false, startsNew: p.n === first ? true : p.startsNew } : p));
  }
  private nearestGroup(list: Page[], n: number): string | null {
    const ok = (p: Page) => !!p.pay && !!this.groupOf(p.pay);
    const p = [...list].reverse().find(x => x.n < n && ok(x)) ?? list.find(x => x.n > n && ok(x));
    return p ? this.groupOf(p.pay) : null;
  }
  /** Payment numbers in the order the payments appear in the scan (what the clerk sees as Payment 1, 2, 3…). */
  private payOrder = computed(() => {
    const m = new Map<string, number>();
    for (const d of this.toSave()) if (!d.pay.startsWith('g:') && d.pay && !m.has(d.pay)) m.set(d.pay, m.size + 1);
    for (const p of this.usedPays()) if (!m.has(p.ref)) m.set(p.ref, m.size + 1);
    return m;
  });
  payNo(ref: string): number { return this.payOrder().get(ref) ?? 0; }
  setInvoice(ref: string, v: string): void { this.pays.update(l => l.map(p => p.ref === ref ? { ...p, invoiceNo: v?.trim() || null } : p)); }
  /** Rename the supplier on all of its new payments. */
  renameGroup(key: string, name: string): void {
    this.groupNames.set(key, name);
    this.pays.update(l => l.map(p => p.group === key && p.isNew ? { ...p, name } : p));
  }
  /** The page in view (or first selected) — and the pages after it on the same payment — become a new payment to the same supplier. */
  canSplitPayment(): boolean { const p = this.anchor(); return !!p && !!p.pay && !p.pay.startsWith('g:'); }
  private anchor(): Page | null { return this.pages().find(p => p.sel) ?? this.focusPage(); }
  newPaymentHere(): void {
    const a = this.anchor(); if (!a || !a.pay || a.pay.startsWith('g:')) return;
    const cur = this.pays().find(p => p.ref === a.pay); if (!cur) return;
    const ref = `n:new${++this.newSeq}`;
    const group = cur.group;
    this.pays.update(l => [...l, { ref, name: this.groupName(group) || cur.name, amount: null, isNew: true, group, invoiceNo: a.invoiceNumber ?? null }]);
    // Pages from here on that were on the old payment move — up to the next page of another payment.
    const list = this.pages(); let moving = true;
    this.pages.set(list.map(p => {
      if (p.n < a.n || !moving) return p;
      if (p.pay.startsWith('g:')) return p;
      if (p.pay !== cur.ref) { moving = false; return p; }
      return { ...p, pay: ref, sel: false, startsNew: p.n === a.n ? true : p.startsNew };
    }));
  }
  setAmount(ref: string, v: number | string | null): void {
    const n = v === '' || v === null ? null : Number(v);
    this.pays.update(l => l.map(p => p.ref === ref ? { ...p, amount: n !== null && isFinite(n) ? n : null } : p));
  }
  private targets(): Set<number> {
    const sel = this.pages().filter(p => p.sel).map(p => p.n);
    return new Set(sel.length ? sel : this.focus() ? [this.focus()] : []);
  }
  split(p: Page): void { this.pages.update(l => l.map(x => x.n === p.n ? { ...x, startsNew: true } : x)); }
  /** Merge a document into the one before it: its pages take that document's type and payment. */
  join(first: Page): void {
    const docs = this.docs();
    const i = docs.findIndex(d => d.pages[0].n === first.n);
    if (i <= 0) return;
    const prev = docs[i - 1], ns = new Set(docs[i].pages.map(p => p.n));
    this.pages.update(l => l.map(x => ns.has(x.n) ? { ...x, kind: prev.kind, pay: prev.pay || x.pay, startsNew: false } : x));
  }
  move(step: number): void {
    const n = Math.min(Math.max(1, this.focus() + step), this.scan()?.pageCount ?? 1);
    this.focus.set(n);
    document.querySelectorAll('.cs__tile')[n - 1]?.scrollIntoView({ block: 'nearest', behavior: 'smooth' });
  }

  /** Keys 1–7 tag the selection (or the page in view) and step to the next page; arrows move through the pile. */
  @HostListener('document:keydown', ['$event'])
  onKey(e: KeyboardEvent): void {
    if (!this.scan() || this.saving()) return;
    const tag = (e.target as HTMLElement)?.tagName;
    if (tag === 'INPUT' || tag === 'SELECT' || tag === 'TEXTAREA') return;
    if (e.key === 'ArrowRight') { this.move(1); e.preventDefault(); return; }
    if (e.key === 'ArrowLeft') { this.move(-1); e.preventDefault(); return; }
    const i = Number(e.key) - 1;
    const kl = this.kindList();
    if (Number.isInteger(i) && i >= 0 && i < kl.length && this.scan()!.kinds.some(k => k.kind === kl[i])) {
      const hadSel = this.selCount() > 0;
      this.setKind(kl[i]);
      if (!hadSel) this.move(1);
      e.preventDefault();
    }
  }

  // ── save ──
  save(submit = false): void {
    const s = this.scan(); if (!s) return;
    if (this.cat()) { this.saveCat(s.scanId, submit); return; }
    const documents = this.toSave().map(d => {
      const batchLevel = this.isBatchLevel(d.kind);
      const shared = !batchLevel && d.pay.startsWith('g:') ? this.groupTargets(d.pay.slice(2)) : [];
      return {
        kind: d.kind,
        itemId: !batchLevel && d.pay.startsWith('i:') ? +d.pay.slice(2) : null,
        newKey: !batchLevel && d.pay.startsWith('n:') ? d.pay.slice(2) : null,
        shareItemIds: shared.filter(p => p.ref.startsWith('i:')).map(p => +p.ref.slice(2)),
        shareNewKeys: shared.filter(p => p.ref.startsWith('n:')).map(p => p.ref.slice(2)),
        pages: d.pages.map(p => p.n),
      };
    });
    const newPayments = this.usedPays().filter(p => p.isNew).map(p => ({ key: p.ref.slice(2), supplierName: p.name.trim(), amount: p.amount, invoiceNumbers: p.invoiceNo }));
    this.saving.set(true);
    this.api.scanCommit(this.data.batchId, s.scanId, documents, newPayments).subscribe({
      next: r => {
        this.saving.set(false);
        if (r.errors.length) r.errors.forEach(m => this.toast.warn(m));
        if (r.saved) this.toast.done(`${r.saved} document${r.saved === 1 ? '' : 's'} added from the scan` + (r.created ? ` · ${r.created} payment${r.created === 1 ? '' : 's'} created — check the amounts and bank details` : ''));
        this.ref.close({ mode: 'batch', batch: r.batch });
      },
      error: e => { this.saving.set(false); this.toast.error(e?.error?.message || 'Saving the documents failed.'); },
    });
  }

  /** Categorised: every document on the one payment, its amount the total of the invoices. */
  private saveCat(scanId: string, submit: boolean): void {
    const documents = this.toSave().map(d => ({ kind: d.kind, itemId: null, newKey: 'cat', shareItemIds: [], shareNewKeys: [], pages: d.pages.map(p => p.n) }));
    const nos = [...new Set(this.invoiceRows().map(r => r.no).filter((x): x is string => !!x))].join(', ');
    const newPayments = [{ key: 'cat', supplierName: this.catName().trim(), amount: this.catTotal() || null, invoiceNumbers: nos || null }];
    this.saving.set(true);
    this.api.scanCommit(this.data.batchId, scanId, documents, newPayments).subscribe({
      next: r => {
        this.saving.set(false);
        if (r.errors.length) r.errors.forEach(m => this.toast.warn(m));
        this.toast.done(`${r.saved} document${r.saved === 1 ? '' : 's'} saved on one payment · R ${this.catTotal().toLocaleString('en-ZA', { minimumFractionDigits: 2 })}`);
        this.ref.close({ mode: 'batch', batch: r.batch, submit: submit && !r.errors.length });
      },
      error: e => { this.saving.set(false); this.toast.error(e?.error?.message || 'Saving the documents failed.'); },
    });
  }
  close(): void {
    const s = this.scan();
    if (s && !confirm('Close without saving? The tagged pages will be thrown away.')) return;
    if (s) this.api.scanDiscard(this.data.batchId, s.scanId).subscribe({ error: () => {} });
    this.ref.close(undefined);
  }

  ngOnDestroy(): void { for (const u of Object.values(this.images())) URL.revokeObjectURL(u); }
}
