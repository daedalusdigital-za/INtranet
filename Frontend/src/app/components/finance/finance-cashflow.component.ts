import { Component, OnInit, inject, signal, computed, Input, Output, EventEmitter, effect } from '@angular/core';
import { CommonModule } from '@angular/common';
import { FormsModule } from '@angular/forms';
import { MatIconModule } from '@angular/material/icon';
import { MatButtonModule } from '@angular/material/button';
import { MatTooltipModule } from '@angular/material/tooltip';
import { MatProgressSpinnerModule } from '@angular/material/progress-spinner';
import { MatMenuModule } from '@angular/material/menu';
import { MatDialog } from '@angular/material/dialog';
import { ExplainerDialogComponent } from './explainer-dialog.component';
import { CashCaptureDialogComponent } from './cash-capture-dialog.component';
import { StatementUploadDialogComponent } from './statement-upload-dialog.component';
import { StatementPreviewDialogComponent } from './statement-preview-dialog.component';
import { StatementLinesDialogComponent } from './statement-lines-dialog.component';
import { BankMatchDialogComponent } from './bank-match-dialog.component';
import { companyRoundLogo, companyMonogram, companyHue } from '../../core/company-logos';
import { TrimLogoDirective } from '../../core/trim-logo.directive';
import { ToastService } from '../../ui/toast.service';
import { ConfirmService } from '../../ui/confirm.service';
import { AuthService } from '../../services/auth.service';
import { CreditorPacksService, Cashflow, CashCompany, CashLine, CashLineInput, CashSection, CashCapture, VaultDownloadRow } from '../../services/creditor-packs.service';
import { ZarPipe } from '../../ui/zar.pipe';

interface LineForm extends CashLineInput { id?: number }
type SortKey = 'name' | 'balance' | 'outflows' | 'coverage' | 'closing';
interface Prefs { q: string; onlyShort: boolean; hideEmpty: boolean; sort: SortKey; dir: 1 | -1 }
const DEFAULT_PREFS: Prefs = { q: '', onlyShort: false, hideEmpty: false, sort: 'closing', dir: 1 };

/**
 * Finance → Creditors → Cashflow. Group position first (summary strip), then one row per company:
 * Balance − Outflows (packs + debit orders + monthly) = Closing, with a coverage bar.
 * Bank balances are captured by Treasury/accountants from statements (filed in the Vault) or typed in with a reason.
 */
@Component({
  selector: 'app-finance-cashflow',
  standalone: true,
  imports: [ZarPipe, CommonModule, FormsModule, MatIconModule, MatButtonModule, MatTooltipModule, MatProgressSpinnerModule, MatMenuModule, TrimLogoDirective],
  template: `
  @if (!cf()) {
    <div class="cf-state"><mat-spinner diameter="36"></mat-spinner><p>Working out the group cashflow…</p></div>
  } @else {
    <!-- ── Company tiles (pick one; everything below follows it) ── -->
    <div class="cf-companies" [style.--cols]="tileCols()">
      @for (c of tiles(); track c.code) {
        <button type="button" class="cf-co" [id]="'cf-row-' + c.code" [class.active]="sel() === c.code" [class.dim]="sel() && sel() !== c.code" [class.short]="c.closing < 0" [class.nocap]="c.balance == null && c.outflows > 0" [class.empty]="c.balance == null" [class.fresh]="c.statementToday" (click)="toggle(c.code)" [matTooltip]="c.statementToday ? 'Bank statement uploaded today' : ''">
          <span class="mark">@if (logo(c.code); as src) { @if (!failed().has(c.code)) { <img [trimLogo]="src" [alt]="c.name" (error)="logoFailed(c.code)"> } @else { <span class="mono" [style.--hue]="hue(c.code)">{{ monogram(c.code, c.name) }}</span> } } @else { <span class="mono" [style.--hue]="hue(c.code)">{{ monogram(c.code, c.name) }}</span> }</span>
          <span class="txt">
            <span class="n">{{ c.name }} <small class="code">{{ c.code }}</small></span>
            @if (c.balance != null) {
              <span class="v" [class.neg]="c.closing < 0">{{ c.closing | zar }}</span>
              <span class="d">balance {{ c.balance | zar }} · {{ c.balanceAsAt | date:'dd MMM' }}
                @if (staleClass(c.balanceAgeDays); as sc) { <i class="stale" [class.amber]="sc === 'amber'" [class.red]="sc === 'red'">{{ c.balanceAgeDays }}d</i> }
                @if (c.balanceNoProof) { <i class="pill amber">no proof</i> }
              </span>
            } @else {
              <span class="v muted">—</span>
              <span class="d">{{ c.outflows ? 'No balance · ' + short(c.outflows) + ' due' : 'No balance captured' }}</span>
            }
          </span>
          @if (c.closing < 0 && c.balance != null) { <i class="badge red">Short</i> } @else if (c.balance == null && c.outflows > 0) { <i class="badge amber">No balance</i> } @else if (c.statementToday) { <i class="badge green"><mat-icon>task_alt</mat-icon> Statement today</i> } @else if (c.balance != null) { <i class="badge green"><mat-icon>check</mat-icon></i> }
        </button>
      }
    </div>
    @if (hiddenTiles().length) {
      <div class="cf-missing">
        <span class="lbl">Hidden by filters</span>
        @for (c of hiddenTiles(); track c.code) { <button type="button" class="cf-miss" [class.active]="sel() === c.code" (click)="reveal(c.code)">{{ c.name }}</button> }
      </div>
    }

    <!-- ── Summary strip: the group, or the picked company ── -->
    @if (selected(); as c) {
      <div class="cf-strip-head"><span class="mark">@if (logo(c.code); as src) { @if (!failed().has(c.code)) { <img [trimLogo]="src" [alt]="c.name" (error)="logoFailed(c.code)"> } @else { <span class="mono" [style.--hue]="hue(c.code)">{{ monogram(c.code, c.name) }}</span> } } @else { <span class="mono" [style.--hue]="hue(c.code)">{{ monogram(c.code, c.name) }}</span> }</span><div class="ttl"><h3>{{ c.name }}</h3><small class="muted">{{ c.code }} · balance − outflows = closing · as at {{ asAt() | date:'d MMM yyyy' }}</small></div><span class="sp"></span><button mat-stroked-button (click)="toggle(c.code)"><mat-icon>groups</mat-icon> Back to group</button></div>
      <div class="cf-strip">
        <div class="card closing" [class.neg]="c.closing < 0">
          <mat-icon class="ic">account_balance_wallet</mat-icon>
          <small>Closing</small>
          <b>{{ c.closing | zar:0 }}</b>
          <span>@if (c.balance == null) { No balance captured } @else if (c.closing < 0) { Short by {{ -c.closing | zar:0 }} } @else if (c.outflows) { Covers {{ c.coverage | number:'1.0-0' }}% of outflows } @else { No outflows }</span>
        </div>
        <div class="card">
          <mat-icon class="ic">savings</mat-icon>
          <small>Bank balance</small>
          <b [class.zero]="c.balance == null">{{ c.balance != null ? (c.balance | zar:0) : '—' }}</b>
          <span>@if (c.balance != null) { as at {{ c.balanceAsAt | date:'d MMM' }} @if (staleClass(c.balanceAgeDays); as sc) { <i class="stale" [class.amber]="sc === 'amber'" [class.red]="sc === 'red'">{{ c.balanceAgeDays }}d</i> } @if (c.balanceNoProof) { <i class="pill amber">no proof</i> } @if (c.balanceBank) { · {{ c.balanceBank }} } } @else { Not captured }</span>
        </div>
        <div class="card"><mat-icon class="ic">receipt_long</mat-icon><small>Packs paid</small><b [class.zero]="!c.payments">{{ c.payments | zar:0 }}</b><span>{{ c.batchCount }} pack{{ c.batchCount === 1 ? '' : 's' }} paid in {{ asAt() | date:'MMMM' }}</span></div>
        <div class="card"><mat-icon class="ic">autorenew</mat-icon><small>Debit orders</small><b [class.zero]="!c.debitOrders">{{ c.debitOrders | zar:0 }}</b><span>{{ c.debitOrderCount }} line{{ c.debitOrderCount === 1 ? '' : 's' }}</span></div>
        <div class="card"><mat-icon class="ic">event_repeat</mat-icon><small>Monthly payments</small><b [class.zero]="!c.monthly">{{ c.monthly | zar:0 }}</b><span>{{ c.monthlyCount }} line{{ c.monthlyCount === 1 ? '' : 's' }}</span></div>
      </div>
    } @else {
      <div class="cf-strip-head"><span class="mark grp"><mat-icon>groups</mat-icon></span><div class="ttl"><h3>Group cashflow</h3><small class="muted">{{ s().companyCount }} companies · balance − outflows = closing · as at {{ asAt() | date:'d MMM yyyy' }}</small></div></div>
      <div class="cf-strip">
        <div class="card closing" [class.neg]="s().groupClosing < 0">
          <mat-icon class="ic">account_balance_wallet</mat-icon>
          <small>Group closing</small>
          <b>{{ s().groupClosing | zar:0 }}</b>
          <span>{{ s().shortCount ? s().shortCount + ' of ' + s().companyCount + ' companies short' : 'All ' + s().companyCount + ' companies covered' }}</span>
        </div>
        <div class="card">
          <mat-icon class="ic">savings</mat-icon>
          <small>Bank balances</small>
          <b [class.zero]="!s().balances">{{ s().balances | zar:0 }}</b>
          <span>{{ s().balancesCaptured }} of {{ s().companyCount }} captured
            @if (s().oldestBalanceDate) { · oldest {{ s().oldestBalanceDate | date:'d MMM' }} <i class="stale" [class.amber]="staleClass(s().oldestBalanceAgeDays) === 'amber'" [class.red]="staleClass(s().oldestBalanceAgeDays) === 'red'" [matTooltip]="'Oldest balance is ' + s().oldestBalanceAgeDays + ' days old'">{{ s().oldestBalanceAgeDays }}d</i> }
          </span>
        </div>
        <div class="card"><mat-icon class="ic">receipt_long</mat-icon><small>Packs paid</small><b [class.zero]="!s().packs">{{ s().packs | zar:0 }}</b><span>{{ s().packCount }} pack{{ s().packCount === 1 ? '' : 's' }} paid in {{ asAt() | date:'MMMM' }}</span></div>
        <div class="card"><mat-icon class="ic">autorenew</mat-icon><small>Debit orders</small><b [class.zero]="!s().debitOrders">{{ s().debitOrders | zar:0 }}</b><span>{{ s().debitOrderCompanies }} compan{{ s().debitOrderCompanies === 1 ? 'y' : 'ies' }}</span></div>
        <div class="card"><mat-icon class="ic">event_repeat</mat-icon><small>Monthly payments</small><b [class.zero]="!s().monthly">{{ s().monthly | zar:0 }}</b><span>{{ s().monthlyCompanies }} compan{{ s().monthlyCompanies === 1 ? 'y' : 'ies' }}</span></div>
      </div>
    }

    <!-- ── Toolbar ── -->
    <div class="cf-toolbar">
      @if (!selected()) {
      <label class="search"><mat-icon>search</mat-icon><input type="text" placeholder="Search company" [ngModel]="p().q" (ngModelChange)="setP({ q: $event })"></label>
      <label class="check"><input type="checkbox" [ngModel]="p().onlyShort" (ngModelChange)="setP({ onlyShort: $event })"> Only short</label>
      <label class="check"><input type="checkbox" [ngModel]="p().hideEmpty" (ngModelChange)="setP({ hideEmpty: $event })"> Hide companies with nothing due</label>
      <span class="count muted">{{ visible().length }} of {{ cf()!.companies.length }} companies</span>
      <label class="sortsel">Sort
        <select [ngModel]="p().sort" (ngModelChange)="setP({ sort: $event })">
          <option value="closing">Closing</option><option value="balance">Bank balance</option><option value="outflows">Outflows</option><option value="coverage">Coverage</option><option value="name">Name</option>
        </select>
        <button type="button" mat-icon-button (click)="setP({ dir: p().dir === 1 ? -1 : 1 })" [matTooltip]="p().dir === 1 ? 'Ascending' : 'Descending'"><mat-icon>{{ p().dir === 1 ? 'arrow_upward' : 'arrow_downward' }}</mat-icon></button>
      </label>
      }
      <label class="asat">As at <input type="date" [ngModel]="asAt()" (ngModelChange)="asAt.set($event); load()"></label>
      <span class="sp"></span>
      @if (grants().capture) {
        <span [matTooltip]="selected() ? 'Upload a statement for ' + selected()!.name : 'Pick a company above first'"><button mat-flat-button color="primary" (click)="upload()" [disabled]="busy() || !selected()"><mat-icon>upload_file</mat-icon> Upload statement</button></span>
      } @else {
        <span class="ro" matTooltip="Bank balances are captured by Treasury and accountants. Ask them to upload a statement or enter an amount."><mat-icon>lock</mat-icon> View only</span>
      }
      @if (grants().download) {
        <button mat-stroked-button [matMenuTriggerFor]="dlMenu" [disabled]="busy()"><mat-icon>folder_zip</mat-icon> Download statements</button>
        <mat-menu #dlMenu="matMenu">
          @for (m of recentMonths; track m.key) { <button mat-menu-item (click)="zipMonth(m.key)"><mat-icon>calendar_month</mat-icon> {{ m.label }}</button> }
        </mat-menu>
      }
      <span [matTooltip]="selected() ? 'Match deposits on the bank statements to remittance advices' : 'Pick a company above first'"><button mat-stroked-button (click)="matchDeposits()" [disabled]="!selected()"><mat-icon>link</mat-icon> Match deposits</button></span>
      <button aria-label="How the cashflow is worked out" mat-icon-button (click)="explain()" matTooltip="How the cashflow is worked out"><mat-icon>help_outline</mat-icon></button>
      <button aria-label="Refresh" mat-icon-button (click)="load()" matTooltip="Refresh"><mat-icon>refresh</mat-icon></button>
      <button mat-stroked-button (click)="exportXlsx()" [disabled]="busy()"><mat-icon>table_view</mat-icon> Excel</button>
    </div>

    @if (!selected()) {
      <p class="note muted"><mat-icon>info</mat-icon> Balance − outflows = closing. Outflows are packs actually paid this month, debit orders and monthly payments — open or approved packs are not counted until they are paid. {{ grants().capture ? 'Treasury and accountants can capture balances from statements or by amount.' : 'Balances are captured by Treasury and accountants.' }} Pick a company above to see only its figures.</p>
    }

    <!-- ── Selected company detail ── -->
    @if (selected(); as c) {
      <div class="cf-card cf-selected" id="cf-detail">
        <ng-container *ngTemplateOutlet="detail; context: { $implicit: c }"></ng-container>
      </div>
    }
  }

  <!-- ── Company detail ── -->
  <ng-template #detail let-c>
    <div class="cf-detail">
      <!-- Bank balance + history -->
      <section class="bal">
        <h4><mat-icon>savings</mat-icon> Bank balance
          @if (c.balance != null) { <span class="sp"></span><b>{{ c.balance | zar:2 }}</b><small class="muted"> as at {{ c.balanceAsAt | date:'d MMM yyyy' }}@if (c.balanceBank) { · {{ c.balanceBank }} }</small> }
          @if (grants().capture) {
            <button mat-stroked-button (click)="manual(c)"><mat-icon>edit_note</mat-icon> Enter amount</button>
          }
        </h4>
        @if (history()[c.code]; as h) {
          @if (!h.rows.length) { <p class="muted small">No balance captured yet.</p> }
          @else {
            <table class="cf-lines hist">
              <thead><tr><th>Source</th><th class="num">Balance</th><th>Balance date</th><th>Captured by</th><th>Captured at</th><th></th></tr></thead>
              <tbody>
                @for (r of h.rows; track r.id) {
                  <tr>
                    <td class="src">
                      @if (r.vaultFileId) { <mat-icon>description</mat-icon> <span class="fname" [matTooltip]="r.fileName || ''">{{ r.fileName }}</span> }
                      @else { <mat-icon>edit_note</mat-icon> Manual <i class="pill amber" matTooltip="No statement or proof attached">no proof</i> }
                      @if (r.bankAccount) { <small>{{ r.bankAccount }}</small> }
                      @if (r.reason || r.note) { <small class="muted">{{ r.reason || r.note }}</small> }
                      @if (r.vaultFileId && r.source === 'Statement') {
                        @switch (r.linesStatus) {
                          @case ('Pending') { <span class="lines busy"><mat-spinner diameter="12"></mat-spinner> Waiting to read lines…</span> }
                          @case ('Reading') { <span class="lines busy"><mat-spinner diameter="12"></mat-spinner> Reading lines…</span> }
                          @case ('Done') { <button type="button" class="lines ok" (click)="openLines(r)" [matTooltip]="r.linesNote || ''"><mat-icon>task_alt</mat-icon> {{ r.linesRead }} lines</button> }
                          @case ('Mismatch') { <button type="button" class="lines warn" (click)="openLines(r)" [matTooltip]="r.linesNote || ''"><mat-icon>warning</mat-icon> {{ r.linesRead }} lines · don't add up</button> }
                          @case ('Failed') { <span class="lines warn" [matTooltip]="r.linesNote || ''"><mat-icon>error_outline</mat-icon> Lines not read</span>@if (grants().capture && r.hasAccount) { <button type="button" class="lnk small" (click)="readLines(r)">Try again</button> } }
                          @default { @if (grants().capture && r.hasAccount) { <button type="button" class="lnk small" (click)="readLines(r)" matTooltip="Read every transaction on this statement for the bank reconciliation">Read lines</button> } }
                        }
                      }
                    </td>
                    <td class="num">{{ r.balance | zar:2 }}</td>
                    <td class="nowrap">{{ r.asAt | date:'d MMM yyyy' }}</td>
                    <td>{{ r.capturedBy || '—' }}@if (r.capturedByRole) { <small class="muted"> · {{ r.capturedByRole }}</small> }</td>
                    <td class="nowrap">{{ r.capturedAt | date:'d MMM, HH:mm' }}</td>
                    <td class="nowrap acts">
                      @if (r.vaultFileId) { <button aria-label="Preview statement" mat-icon-button (click)="preview(r)" matTooltip="Preview statement"><mat-icon>visibility</mat-icon></button> }
                      @if (r.vaultFileId && grants().download) { <button aria-label="Download" mat-icon-button (click)="download(r.vaultFileId!)" matTooltip="Download file (link valid 5 minutes)"><mat-icon>download</mat-icon></button> }
                      @if (r.vaultFileId && grants().log) { <button type="button" class="lnk small" (click)="viewLog(r)" matTooltip="Who downloaded this file">{{ r.downloadCount }}× · log</button> }
                      @if (grants().delete) { <button aria-label="Delete capture" mat-icon-button (click)="deleteCapture(r)" matTooltip="Delete this capture (Treasury)"><mat-icon>delete_outline</mat-icon></button> }
                    </td>
                  </tr>
                  @if (r.vaultFileId && logFor() === r.vaultFileId && logRows(); as lr) {
                    <tr class="logrow"><td colspan="6">
                      @if (!lr.length) { <span class="muted small">Not downloaded yet.</span> }
                      @else { <ul>@for (d of lr; track d.id) { <li>{{ d.downloadedAt | date:'d MMM yyyy, HH:mm' }} — <b>{{ d.userName }}</b>@if (d.role) { ({{ d.role }}) }@if (d.shareLink) { via share link "{{ d.shareLink }}" }@if (d.ipAddress) { <small class="muted"> · {{ d.ipAddress }}</small> }</li> }</ul> }
                    </td></tr>
                  }
                }
              </tbody>
            </table>
            @if (h.total > h.rows.length) { <button type="button" class="lnk small" (click)="loadHistory(c.code, 500)">View all {{ h.total }} captures</button> }
          }
        } @else { <p class="muted small"><mat-spinner diameter="16"></mat-spinner></p> }
      </section>

      <!-- Payments from packs -->
      <section>
        <h4><mat-icon>receipt_long</mat-icon> Packs paid in {{ asAt() | date:'MMMM' }} <span class="cnt">{{ c.paymentLines.length }}</span><span class="sp"></span><b>{{ c.payments | zar:2 }}</b></h4>
        @if (!c.paymentLines.length) { <p class="muted small">No packs paid for this company in {{ asAt() | date:'MMMM yyyy' }}.</p> }
        @else {
          <table class="cf-lines">
            <thead><tr><th>#</th><th>Supplier</th><th>Date</th><th>Document no.</th><th>Description</th><th>Paid on</th><th class="num">Amount</th><th>Pack</th></tr></thead>
            <tbody>
              @for (l of c.paymentLines; track $index) {
                <tr>
                  <td>{{ l.no }}</td><td>{{ l.supplier }}</td><td class="nowrap">{{ l.invoiceDate ? (l.invoiceDate | date:'dd.MM.yyyy') : '—' }}</td><td class="ref">{{ l.documentNumber || '—' }}</td>
                  <td class="desc">{{ l.description || '' }}</td><td class="nowrap">{{ l.payableBy | date:'dd.MM.yyyy' }}</td><td class="num">{{ l.amount | zar:2 }}</td>
                  <td><button type="button" class="lnk" (click)="openBatch.emit(batchId(c, l.batchNumber)); $event.stopPropagation()">{{ l.batchNumber }}</button><small class="st">{{ statusTitle(l.status) }}</small></td>
                </tr>
              }
            </tbody>
          </table>
        }
      </section>

      <!-- Debit orders & monthly -->
      @for (sec of sections; track sec.key) {
        <section>
          <h4><mat-icon>{{ sec.icon }}</mat-icon> {{ sec.title }} <span class="cnt">{{ linesFor(c, sec.key).length }}</span><span class="sp"></span><b>{{ (sec.key === 'DebitOrder' ? c.debitOrders : c.monthly) | zar:2 }}</b>
            @if (canEdit()) { <button mat-stroked-button (click)="startLine(c.code, sec.key)"><mat-icon>add</mat-icon> Add</button> }
          </h4>
          <p class="muted small">{{ sec.hint }}</p>
          @if (form() && form()!.companyCode === c.code && form()!.section === sec.key) {
            <div class="lineform">
              <label>Payee <input type="text" [(ngModel)]="form()!.payee" placeholder="e.g. Standard Bank"></label>
              <label>Reference / account <input type="text" [(ngModel)]="form()!.reference"></label>
              <label>Frequency <input type="text" [(ngModel)]="form()!.frequency" placeholder="Monthly on the 1st"></label>
              <label class="sm">Due day <input type="number" min="1" max="31" [(ngModel)]="form()!.dueDay"></label>
              <label class="grow">Description <input type="text" [(ngModel)]="form()!.description"></label>
              <label>Amount (R) <input type="number" step="0.01" [(ngModel)]="form()!.amount"></label>
              <div class="acts">
                <button mat-button (click)="form.set(null)">Cancel</button>
                <button mat-flat-button color="primary" [disabled]="busy() || !form()!.payee || form()!.amount == null" (click)="saveLine()">{{ form()!.id ? 'Save' : 'Add' }}</button>
              </div>
            </div>
          }
          @if (linesFor(c, sec.key).length) {
            <table class="cf-lines">
              <thead><tr><th>#</th><th>Payee</th><th>Reference</th><th>Frequency</th><th>Due</th><th>Description</th><th class="num">Amount</th>@if (canEdit()) { <th></th> }</tr></thead>
              <tbody>
                @for (l of linesFor(c, sec.key); track l.id; let i = $index) {
                  <tr>
                    <td>{{ i + 1 }}</td><td><b>{{ l.payee }}</b></td><td class="ref">{{ l.reference || '—' }}</td><td>{{ l.frequency || '—' }}</td><td>{{ l.dueDay ? ('Day ' + l.dueDay) : '—' }}</td>
                    <td class="desc">{{ l.description || '' }}</td><td class="num">{{ l.amount | zar:2 }}</td>
                    @if (canEdit()) {
                      <td class="nowrap">
                        <button aria-label="Edit" mat-icon-button (click)="editLine(l)" matTooltip="Edit"><mat-icon>edit</mat-icon></button>
                        <button aria-label="Remove" mat-icon-button (click)="removeLine(l)" matTooltip="Remove"><mat-icon>delete_outline</mat-icon></button>
                      </td>
                    }
                  </tr>
                }
              </tbody>
            </table>
          }
        </section>
      }
    </div>
  </ng-template>
  `,
  styles: [`
    /* all sizes are the app scale + 2px, per Finance's request for a more readable cashflow */
    :host { display: block; --fs-xs: calc(var(--text-xs) + 2px); --fs-sm: calc(var(--text-sm) + 2px); --fs-md: calc(var(--text-md) + 2px); --fs-lg: calc(var(--text-lg) + 2px); --fs-xl: calc(var(--text-xl, 22px) + 2px); font-size: var(--fs-sm); }
    .muted { color: var(--color-text-3); } .small { font-size: var(--fs-sm); } .nowrap { white-space: nowrap; } .ref { font-family: var(--font-mono); font-size: var(--fs-xs); } .sp { flex: 1; }
    .zero { color: var(--color-text-3); font-weight: 400; }
    .note { display: flex; align-items: flex-start; gap: 8px; margin: var(--space-2) 0 var(--space-3); padding: 10px 14px; font-size: var(--fs-sm); line-height: 1.45; background: var(--color-surface-2); border: 1px solid var(--color-line); border-radius: var(--radius-md); mat-icon { flex: 0 0 auto; font-size: 20px; width: 20px; height: 20px; color: var(--color-primary); margin-top: 1px; } }
    .cf-state { display: flex; flex-direction: column; align-items: center; gap: var(--space-2); padding: var(--space-8) var(--space-4); color: var(--color-text-3); font-size: var(--fs-md); }
    .neg { color: var(--color-danger); }

    /* shared round company mark */
    .mark { position: relative; width: 76px; height: 76px; flex: 0 0 auto; border-radius: 50%; overflow: hidden; background: #fff; box-shadow: 0 0 0 1px var(--color-line); display: grid; place-items: center; padding: 4px; box-sizing: border-box;
      img { width: 100%; height: 100%; object-fit: contain; display: block; }
      .mono { position: absolute; inset: 0; display: grid; place-items: center; font-weight: 800; font-size: var(--fs-md); letter-spacing: .06em; color: hsl(var(--hue) 45% 32%); background: linear-gradient(135deg, hsl(var(--hue) 55% 94%), hsl(var(--hue) 45% 86%)); }
      &.grp { background: var(--color-primary-soft); color: var(--color-primary); mat-icon { font-size: 34px; width: 34px; height: 34px; } } }

    /* company tiles (same pattern as Aging) */
    .cf-companies { display: grid; grid-template-columns: repeat(var(--cols, 4), minmax(0, 1fr)); gap: var(--space-3); margin-bottom: var(--space-2);
      @media (max-width: 1000px) { grid-template-columns: repeat(2, minmax(0, 1fr)); } @media (max-width: 560px) { grid-template-columns: 1fr; } }
    .cf-co { display: flex; align-items: center; gap: 14px; padding: 14px 16px; text-align: left; cursor: pointer; font: inherit; color: var(--color-text); background: var(--color-surface); border: 2px solid var(--color-line); border-radius: var(--radius-lg); transition: border-color .15s, box-shadow .15s, opacity .15s, transform .15s; min-width: 0; position: relative; overflow: hidden;
      &::before { content: ''; position: absolute; left: 0; top: 0; bottom: 0; width: 5px; background: transparent; }
      .txt { display: flex; flex-direction: column; gap: 2px; min-width: 0; flex: 1; }
      .n { font-weight: 700; font-size: var(--fs-md); white-space: nowrap; overflow: hidden; text-overflow: ellipsis; .code { font-weight: 600; font-size: var(--fs-xs); color: var(--color-text-3); margin-left: 4px; letter-spacing: .04em; } }
      .v { font-family: var(--font-mono); font-size: var(--fs-lg); font-weight: 700; line-height: 1.15; font-variant-numeric: tabular-nums; }
      .d { font-size: var(--fs-xs); color: var(--color-text-3); white-space: nowrap; overflow: hidden; text-overflow: ellipsis; display: flex; gap: 5px; align-items: center; }
      .badge { position: absolute; top: 10px; right: 10px; display: inline-flex; align-items: center; padding: 1px 9px; border-radius: 999px; font-style: normal; font-size: var(--fs-xs); font-weight: 700; mat-icon { font-size: 16px; width: 16px; height: 16px; }
        &.red { background: var(--color-danger-soft); color: var(--color-danger); } &.amber { background: var(--color-warn-soft, #fff4e0); color: var(--color-warn, #b26a00); } &.green { background: var(--color-success-soft, #e3f5e9); color: var(--color-success, #1b7f3b); padding: 2px; } }
      &:hover { box-shadow: var(--shadow-md); transform: translateY(-1px); border-color: var(--color-line-strong); }
      &.active { border-color: var(--color-primary); background: var(--color-primary-soft); box-shadow: 0 0 0 3px color-mix(in srgb, var(--color-primary) 18%, transparent); .mark { box-shadow: 0 0 0 3px var(--color-primary); } }
      &.dim { opacity: .55; } &.empty .mark img { filter: grayscale(1); opacity: .7; }
      &.fresh { border-color: color-mix(in srgb, var(--color-success, #1b7f3b) 55%, var(--color-line)); background: linear-gradient(135deg, color-mix(in srgb, var(--color-success, #1b7f3b) 9%, var(--color-surface)), var(--color-surface) 65%); box-shadow: 0 0 0 3px color-mix(in srgb, var(--color-success, #1b7f3b) 14%, transparent);
        &.active { border-color: var(--color-primary); } .badge.green { gap: 4px; padding: 1px 9px 1px 6px; } }
      &.short::before { background: var(--color-danger); } &.nocap::before { background: var(--color-warn, #e0a200); } }
    .cf-missing { display: flex; flex-wrap: wrap; align-items: center; gap: 6px; margin-bottom: var(--space-3); opacity: .8; .lbl { font-size: var(--fs-sm); color: var(--color-text-3); margin-right: 4px; } }
    .cf-miss { font: inherit; font-size: var(--fs-sm); padding: 3px 12px; border-radius: 999px; border: 1px dashed var(--color-line-strong); background: transparent; color: var(--color-text-2); cursor: pointer; &:hover, &.active { border-style: solid; border-color: var(--color-primary); color: var(--color-primary); } }
    .cf-selected { .cf-detail { padding: 0; } }

    /* summary strip */
    .cf-strip-head { display: flex; align-items: center; gap: 14px; margin: var(--space-4) 0 var(--space-3); .mark { width: 64px; height: 64px; } .ttl { display: flex; flex-direction: column; gap: 2px; min-width: 0; } h3 { margin: 0; font-size: var(--fs-lg); line-height: 1.2; } small { font-size: var(--fs-xs); } }
    .cf-strip { display: grid; grid-template-columns: repeat(auto-fit, minmax(200px, 1fr)); gap: var(--space-3); margin-bottom: var(--space-3);
      .card { position: relative; background: var(--color-surface); border: 1px solid var(--color-line); border-top: 4px solid var(--color-line-strong); border-radius: var(--radius-lg); padding: 14px 16px 12px; display: flex; flex-direction: column; gap: 3px; overflow: hidden;
        .ic { position: absolute; right: 12px; top: 12px; font-size: 26px; width: 26px; height: 26px; color: var(--color-text-3); opacity: .35; }
        small { font-size: var(--fs-xs); text-transform: uppercase; letter-spacing: .05em; color: var(--color-text-3); font-weight: 700; }
        b { font-family: var(--font-mono); font-size: var(--fs-xl); line-height: 1.2; letter-spacing: -.01em; } span { font-size: var(--fs-xs); color: var(--color-text-2); display: flex; align-items: center; gap: 5px; flex-wrap: wrap; margin-top: 2px; }
        &.closing { border-top-color: var(--color-success, #1b7f3b); background: linear-gradient(180deg, var(--color-success-soft, #e3f5e9) 0%, var(--color-surface) 70%); .ic { color: var(--color-success, #1b7f3b); opacity: .5; }
          &.neg { border-top-color: var(--color-danger); background: linear-gradient(180deg, var(--color-danger-soft) 0%, var(--color-surface) 70%); b { color: var(--color-danger); } .ic { color: var(--color-danger); } } } } }
    .stale { display: inline-block; font-style: normal; padding: 0 7px; border-radius: 999px; font-size: var(--fs-xs); font-weight: 700; background: var(--color-surface-3); color: var(--color-text-2); &.amber { background: var(--color-warn-soft, #fff4e0); color: var(--color-warn, #b26a00); } &.red { background: var(--color-danger-soft); color: var(--color-danger); } }
    .pill { display: inline-block; font-style: normal; padding: 0 7px; border-radius: 999px; font-size: var(--fs-xs); font-weight: 700; &.amber { background: var(--color-warn-soft, #fff4e0); color: var(--color-warn, #b26a00); } }

    /* toolbar */
    .cf-toolbar { display: flex; flex-wrap: wrap; align-items: center; gap: var(--space-2); padding: 10px 12px; margin-bottom: var(--space-3); background: var(--color-surface); border: 1px solid var(--color-line); border-radius: var(--radius-lg); font-size: var(--fs-sm);
      .search { display: flex; align-items: center; gap: 6px; height: 40px; padding: 0 12px; border: 1px solid var(--color-line-strong); border-radius: var(--radius-control); background: var(--color-surface); mat-icon { color: var(--color-text-3); font-size: 22px; width: 22px; height: 22px; } input { border: 0; background: none; font: inherit; color: var(--color-text); outline: none; width: 200px; } }
      .check { display: flex; align-items: center; gap: 6px; font-size: var(--fs-sm); cursor: pointer; input { width: 16px; height: 16px; } }
      .count { font-size: var(--fs-xs); }
      .sortsel { display: flex; align-items: center; gap: 4px; font-size: var(--fs-xs); font-weight: 600; color: var(--color-text-2); select { height: 36px; padding: 0 8px; border: 1px solid var(--color-line-strong); border-radius: var(--radius-control); background: var(--color-surface); color: var(--color-text); font: inherit; font-size: var(--fs-sm); font-weight: 400; } }
      .asat { display: flex; align-items: center; gap: 8px; font-size: var(--fs-sm); font-weight: 600; input { height: 40px; padding: 0 10px; border: 1px solid var(--color-line-strong); border-radius: var(--radius-control); background: var(--color-surface); color: var(--color-text); font: inherit; } }
      .ro { display: inline-flex; align-items: center; gap: 4px; padding: 4px 12px; border-radius: 999px; font-size: var(--fs-xs); font-weight: 600; background: var(--color-surface-3); color: var(--color-text-2); mat-icon { font-size: 16px; width: 16px; height: 16px; } } }

    .cf-card { background: var(--color-surface); border: 1px solid var(--color-line); border-radius: var(--radius-lg); padding: var(--space-4); margin-bottom: var(--space-4); box-shadow: var(--shadow-sm); }
    table { width: 100%; border-collapse: collapse; font-size: var(--fs-sm); th, td { padding: 10px 12px; text-align: left; vertical-align: middle; } th { font-size: var(--fs-xs); text-transform: uppercase; letter-spacing: .05em; color: var(--color-text-3); font-weight: 700; border-bottom: 1px solid var(--color-line-strong); background: var(--color-surface-2); } .num { text-align: right; font-family: var(--font-mono); white-space: nowrap; font-variant-numeric: tabular-nums; small { display: block; font-family: var(--font-body); color: var(--color-text-3); font-size: var(--fs-xs); font-weight: 400; } } }
    .cf-detail { padding: var(--space-3) var(--space-4); display: grid; gap: var(--space-5);
      section { h4 { display: flex; align-items: center; gap: 10px; margin: 0 0 10px; padding-bottom: 8px; border-bottom: 2px solid var(--color-line); font-size: var(--fs-md); flex-wrap: wrap; mat-icon { color: var(--color-primary); font-size: 24px; width: 24px; height: 24px; } .cnt { font-size: var(--fs-xs); background: var(--color-surface-3); padding: 2px 10px; border-radius: 999px; } b { font-family: var(--font-mono); font-size: var(--fs-lg); } small { font-size: var(--fs-xs); font-weight: 400; } }
        p.small { margin: 0 0 10px; } }
      .cf-lines { background: var(--color-surface); border: 1px solid var(--color-line); border-radius: var(--radius-md); overflow: hidden; td { border-top: 1px solid var(--color-line); } tbody tr:hover td { background: var(--color-surface-2); } .desc { color: var(--color-text-2); max-width: 360px; } .st { display: block; color: var(--color-text-3); font-size: var(--fs-xs); } }
      .hist { .src { mat-icon { font-size: 18px; width: 18px; height: 18px; vertical-align: -4px; color: var(--color-primary); margin-right: 4px; } .fname { font-weight: 600; max-width: 260px; display: inline-block; overflow: hidden; text-overflow: ellipsis; white-space: nowrap; vertical-align: bottom; } small { display: block; font-size: var(--fs-xs); } }
        .lines { display: inline-flex; align-items: center; gap: 4px; margin-top: 3px; padding: 1px 8px; border-radius: 999px; font: inherit; font-size: var(--fs-xs); font-weight: 600; border: 0; background: var(--color-surface-3); color: var(--color-text-2);
          mat-icon { font-size: 14px !important; width: 14px !important; height: 14px !important; margin: 0 !important; color: inherit !important; vertical-align: 0 !important; }
          &.ok { cursor: pointer; background: var(--color-success-soft, #e3f5e9); color: var(--color-success, #1b7f3b); } &.warn { background: var(--color-warn-soft, #fff4e0); color: var(--color-warn, #b26a00); } }
        button.lines { cursor: pointer; &:hover { text-decoration: underline; } }
        .lines + .lnk { margin-left: 6px; }
        .acts { text-align: right; } .logrow td { background: var(--color-surface-2); font-size: var(--fs-xs); ul { margin: 0; padding-left: 18px; } } }
      .lnk { font: inherit; font-family: var(--font-mono); font-weight: 600; color: var(--color-primary); background: none; border: 0; padding: 0; cursor: pointer; &:hover { text-decoration: underline; } &.small { font-family: var(--font-body); font-size: var(--fs-xs); } }
      .lineform { display: flex; flex-wrap: wrap; align-items: flex-end; gap: var(--space-2); padding: var(--space-3); margin-bottom: var(--space-2); background: var(--color-surface); border: 1px dashed var(--color-line-strong); border-radius: var(--radius-md);
        label { display: flex; flex-direction: column; gap: 4px; font-size: var(--fs-xs); color: var(--color-text-2); font-weight: 600; min-width: 140px; &.grow { flex: 1; min-width: 220px; } &.sm { min-width: 90px; }
          input { height: 38px; padding: 0 10px; border: 1px solid var(--color-line-strong); border-radius: var(--radius-control); background: var(--color-surface); color: var(--color-text); font: inherit; font-size: var(--fs-sm); font-weight: 400; } }
        .acts { display: flex; gap: 6px; margin-left: auto; } } }
  `]
})
export class FinanceCashflowComponent implements OnInit {
  private api = inject(CreditorPacksService);
  private toast = inject(ToastService);
  private confirm = inject(ConfirmService);
  private dialog = inject(MatDialog);
  private auth = inject(AuthService);
  /** Ask the parent to open a payment pack (batch id). */
  @Output() openBatch = new EventEmitter<number>();
  /** When true, the debit-order/monthly lines are not editable here (they're kept in Treasury / Admin settings). Balance capture follows the permission matrix regardless. */
  @Input() readOnly = false;
  canEdit(): boolean { return !this.readOnly && !!this.cf()?.canEdit; }

  cf = signal<Cashflow | null>(null);
  busy = signal(false);
  asAt = signal(new Date().toISOString().slice(0, 10));
  sel = signal<string | null>(null);
  form = signal<LineForm | null>(null);
  history = signal<Record<string, { total: number; rows: CashCapture[] }>>({});
  logFor = signal<number | null>(null);
  logRows = signal<VaultDownloadRow[] | null>(null);

  private prefsKey = `cashflow.prefs.${this.auth.currentUserValue?.userId ?? 'anon'}`;
  p = signal<Prefs>(this.loadPrefs());
  setP(patch: Partial<Prefs>): void { this.p.update(x => ({ ...x, ...patch })); }
  private loadPrefs(): Prefs { try { const raw = localStorage.getItem(this.prefsKey); if (raw) return { ...DEFAULT_PREFS, ...JSON.parse(raw) }; } catch { } return { ...DEFAULT_PREFS }; }
  private persist = effect(() => { try { localStorage.setItem(this.prefsKey, JSON.stringify(this.p())); } catch { } });

  s = computed(() => this.cf()!.summary);
  grants = computed(() => this.cf()?.grants ?? { view: true, capture: false, delete: false, download: false, log: false, share: false, settings: false, role: '' });
  /** Rows after search/filter/sort. Companies with outflows but no balance always stay visible (they need attention). */
  visible = computed(() => {
    const cf = this.cf(); if (!cf) return [];
    const { q, onlyShort, hideEmpty, sort, dir } = this.p(); const needle = q.trim().toLowerCase();
    const rows = cf.companies.filter(c => {
      if (needle && !(c.name.toLowerCase().includes(needle) || c.code.toLowerCase().includes(needle))) return false;
      const needsAttention = c.balance == null && c.outflows > 0;
      if (onlyShort && !(c.closing < 0 || needsAttention)) return false;
      if (hideEmpty && !c.outflows && !needsAttention) return false;
      return true;
    });
    const val = (c: CashCompany): number | string => sort === 'name' ? c.name.toLowerCase() : sort === 'balance' ? (c.balance ?? Number.NEGATIVE_INFINITY) : sort === 'outflows' ? c.outflows : sort === 'coverage' ? (c.coverage ?? (c.balance == null ? Number.NEGATIVE_INFINITY : Number.POSITIVE_INFINITY)) : c.closing;
    return rows.sort((a, b) => { const x = val(a), y = val(b); return (x < y ? -1 : x > y ? 1 : a.name.localeCompare(b.name)) * dir; });
  });
  hiddenNoBalance = computed(() => { const v = new Set(this.visible().map(c => c.code)); return (this.cf()?.companies ?? []).filter(c => !v.has(c.code) && c.balance == null); });
  hiddenHealthy = computed(() => { const v = new Set(this.visible().map(c => c.code)); return (this.cf()?.companies ?? []).filter(c => !v.has(c.code) && c.balance != null && c.closing >= 0); });
  /** Tiles follow the same filter/sort as the table. */
  tiles = computed(() => this.visible());
  hiddenTiles = computed(() => { const v = new Set(this.visible().map(c => c.code)); return (this.cf()?.companies ?? []).filter(c => !v.has(c.code)); });
  tileCols(): number { const n = this.tiles().length || 1; return Math.ceil(n / Math.ceil(n / 5)); }
  selected = computed(() => this.cf()?.companies.find(c => c.code === this.sel()) ?? null);
  /** Totals for the rows shown (sticky footer). */
  vt = computed(() => { const rows = this.visible(); const balance = rows.reduce((s, c) => s + (c.balance ?? 0), 0), outflows = rows.reduce((s, c) => s + c.outflows, 0); return { balance, outflows, closing: rows.reduce((s, c) => s + c.closing, 0), coverage: outflows > 0 && rows.some(c => c.balance != null) ? Math.round(balance / outflows * 1000) / 10 : null }; });

  readonly sections: { key: CashSection; title: string; icon: string; hint: string }[] = [
    { key: 'DebitOrder', title: 'Debit orders', icon: 'autorenew', hint: 'Taken by the bank automatically — fuel cards, tracking, finance, bank charges. Not in any payment pack.' },
    { key: 'Monthly', title: 'Monthly payments', icon: 'event_repeat', hint: 'Fixed outflows paid outside packs — salaries, SARS (VAT, EMP201), rent, intercompany.' },
  ];
  readonly recentMonths = Array.from({ length: 6 }, (_, i) => { const d = new Date(); d.setDate(1); d.setMonth(d.getMonth() - i); return { key: `${d.getFullYear()}-${String(d.getMonth() + 1).padStart(2, '0')}`, label: d.toLocaleDateString('en-ZA', { month: 'long', year: 'numeric' }) }; });

  logo = companyRoundLogo; monogram = companyMonogram; hue = companyHue;
  failed = signal<Set<string>>(new Set());
  logoFailed(code: string) { const s = new Set(this.failed()); s.add(code); this.failed.set(s); }

  ngOnInit(): void { this.load(); }

  load(): void {
    this.api.cashflow(this.asAt()).subscribe({ next: c => { this.cf.set(c); if (this.sel()) this.loadHistory(this.sel()!); }, error: e => this.toast.error(e?.error?.message || "Couldn't load the cashflow.") });
  }
  toggle(code: string): void { const open = this.sel() === code; this.sel.set(open ? null : code); this.form.set(null); this.logFor.set(null); if (!open) this.loadHistory(code); }
  loadHistory(code: string, take = 5): void {
    this.api.cashBalanceHistory(code, take).subscribe({ next: h => {
      this.history.update(x => ({ ...x, [code]: h }));
      // While statement lines are being read in the background, check again every few seconds.
      clearTimeout(this.linesPoll);
      if (this.sel() === code && h.rows.some(r => r.linesStatus === 'Pending' || r.linesStatus === 'Reading')) this.linesPoll = setTimeout(() => { if (this.sel() === code) this.loadHistory(code, take); }, 5000);
    }, error: () => { } });
  }
  private linesPoll?: ReturnType<typeof setTimeout>;
  openLines(r: CashCapture): void { StatementLinesDialogComponent.open(this.dialog, { captureId: r.id, title: r.fileName || 'Statement' }); }
  readLines(r: CashCapture): void {
    this.api.readStatementLines(r.id).subscribe({ next: () => { this.toast.done('Reading the statement lines'); this.loadHistory(r.companyCode); }, error: e => this.toast.error(e?.error?.message || "Couldn't start reading the lines.") });
  }
  reveal(code: string): void { this.setP({ q: '', onlyShort: false, hideEmpty: false }); setTimeout(() => { document.getElementById('cf-row-' + code)?.scrollIntoView({ behavior: 'smooth', block: 'center' }); if (this.sel() !== code) this.toggle(code); }, 50); }
  sortBy(k: SortKey): void { const cur = this.p(); this.setP(cur.sort === k ? { dir: cur.dir === 1 ? -1 : 1 } : { sort: k, dir: 1 }); }
  sortIcon(k: SortKey): string { const cur = this.p(); return cur.sort !== k ? 'unfold_more' : cur.dir === 1 ? 'expand_less' : 'expand_more'; }
  staleClass(days: number | null | undefined): 'amber' | 'red' | null { const cf = this.cf(); if (days == null || !cf) return null; return days >= cf.staleRed ? 'red' : days >= cf.staleAmber ? 'amber' : null; }
  min100(v: number): number { return Math.max(0, Math.min(100, v)); }
  breakdown(c: CashCompany): string {
    const parts: string[] = [];
    if (c.payments) parts.push(`${c.batchCount} pack${c.batchCount === 1 ? '' : 's'} paid ${this.short(c.payments)}`);
    if (c.debitOrders) parts.push(`${this.short(c.debitOrders)} debit`);
    if (c.monthly) parts.push(`${this.short(c.monthly)} monthly`);
    return parts.join(' · ');
  }
  short(v: number): string { const a = Math.abs(v); return a >= 1e6 ? `R ${(v / 1e6).toFixed(1)}m` : a >= 1e3 ? `R ${Math.round(v / 1e3)}k` : `R ${Math.round(v)}`; }
  linesFor(c: CashCompany, s: CashSection): CashLine[] { return c.lines.filter(l => l.section === s); }
  batchId(c: CashCompany, no: string): number { return c.batches.find(b => b.batchNumber === no)?.id ?? 0; }
  statusTitle(s: string): string { return ({ Draft: 'Draft', ChecksFailed: 'Checks failed', AwaitingAccountant: 'With accountant', QueriedByAccountant: 'Queried', AwaitingDirector: 'With director', QueriedByDirector: 'Queried', Approved: 'Approved', LoadedOnBank: 'Loaded on bank' } as Record<string, string>)[s] ?? s; }

  private apply(c: Cashflow, msg: string): void { this.cf.set(c); this.busy.set(false); this.form.set(null); this.toast.done(msg); }
  private fail(e: any, fallback: string): void { this.busy.set(false); this.toast.error(e?.error?.message || fallback); }

  // ── balance capture ──
  private companies(): CashCompany[] { return this.cf()?.companies ?? []; }
  /** The one upload button: for the picked company and its saved account (neither can be changed in the dialog). */
  matchDeposits(): void { const c = this.selected(); if (!c) return; BankMatchDialogComponent.open(this.dialog, { companyCode: c.code, companyName: c.name, canEdit: this.grants().capture }); }
  upload(): void { const c = this.selected(); if (!c) return; StatementUploadDialogComponent.open(this.dialog, { company: c }).afterClosed().subscribe(ok => { if (ok) this.load(); }); }
  preview(r: CashCapture): void { StatementPreviewDialogComponent.open(this.dialog, { fileId: r.vaultFileId!, fileName: r.fileName || 'Statement', canDownload: this.grants().download }); }
  manual(c: CashCompany): void { CashCaptureDialogComponent.open(this.dialog, { mode: 'manual', company: c, companies: this.companies() }).afterClosed().subscribe(ok => { if (ok) this.load(); }); }
  async deleteCapture(r: CashCapture): Promise<void> {
    const reason = await this.confirm.askText({ title: 'Delete this capture?', message: `R ${r.balance.toFixed(2)} as at ${new Date(r.asAt).toLocaleDateString('en-ZA')} will be removed from the cashflow. The record is kept for audit.`, label: 'Reason', required: true, confirmText: 'Delete capture', danger: true });
    if (reason === null) return;
    this.busy.set(true);
    this.api.deleteCashCapture(r.id, reason).subscribe({ next: c => { this.apply(c, 'Capture deleted'); this.loadHistory(r.companyCode); }, error: e => this.fail(e, "Couldn't delete the capture.") });
  }
  download(fileId: number): void {
    this.api.vaultDownload(fileId).subscribe({ next: d => { window.open(d.url, '_blank'); }, error: e => this.toast.error(e?.error?.message || "Couldn't prepare the download.") });
  }
  zipMonth(month: string): void {
    this.busy.set(true);
    this.api.vaultZip({ month }).subscribe({ next: d => { this.busy.set(false); window.open(d.url, '_blank'); this.toast.done(`${d.files} statement${d.files === 1 ? '' : 's'} zipped`); }, error: e => this.fail(e, "No statements for that month.") });
  }
  viewLog(r: CashCapture): void {
    if (this.logFor() === r.vaultFileId) { this.logFor.set(null); return; }
    this.logFor.set(r.vaultFileId!); this.logRows.set(null);
    this.api.vaultDownloadLog(r.vaultFileId!).subscribe({ next: l => this.logRows.set(l.rows), error: () => { this.logFor.set(null); this.toast.error("Couldn't load the download log."); } });
  }

  // ── standing lines ──
  startLine(code: string, section: CashSection): void { this.form.set({ companyCode: code, section, payee: '', reference: '', description: '', frequency: section === 'Monthly' ? 'Monthly' : 'Monthly on the 1st', dueDay: 1, amount: 0, isActive: true }); }
  editLine(l: CashLine): void { this.form.set({ id: l.id, companyCode: l.companyCode, section: l.section, payee: l.payee, reference: l.reference ?? '', description: l.description ?? '', frequency: l.frequency ?? '', dueDay: l.dueDay ?? null, amount: l.amount, isActive: l.isActive }); }
  saveLine(): void {
    const f = this.form(); if (!f) return;
    const body: CashLineInput = { companyCode: f.companyCode, section: f.section, payee: f.payee.trim(), reference: f.reference || null, description: f.description || null, frequency: f.frequency || null, dueDay: f.dueDay ? Number(f.dueDay) : null, amount: Number(f.amount), isActive: true };
    this.busy.set(true);
    (f.id ? this.api.updateCashLine(f.id, body) : this.api.addCashLine(body)).subscribe({ next: c => this.apply(c, f.id ? 'Line updated' : 'Line added'), error: e => this.fail(e, "Couldn't save the line.") });
  }
  async removeLine(l: CashLine): Promise<void> {
    if (!(await this.confirm.ask({ title: `Remove ${l.payee}?`, message: `R ${l.amount.toFixed(2)} will no longer count against ${l.section === 'Monthly' ? 'monthly payments' : 'debit orders'}.`, confirmText: 'Remove', danger: true }))) return;
    this.busy.set(true);
    this.api.deleteCashLine(l.id).subscribe({ next: c => this.apply(c, 'Line removed'), error: e => this.fail(e, "Couldn't remove the line.") });
  }
  exportXlsx(): void {
    this.busy.set(true);
    this.api.cashflowXlsx(this.asAt()).subscribe({
      next: blob => { this.busy.set(false); const url = URL.createObjectURL(blob); const a = document.createElement('a'); a.href = url; a.download = `Group-cashflow-${this.asAt()}.xlsx`; a.click(); setTimeout(() => URL.revokeObjectURL(url), 1000); },
      error: () => this.fail(null, "Couldn't build the workbook.")
    });
  }
  explain(): void {
    ExplainerDialogComponent.open(this.dialog, {
      title: 'How the cashflow is worked out',
      intro: 'The strip at the top is the group position. Below it, one row per company; click a row for the detail behind each figure.',
      steps: [
        { icon: 'savings', title: 'Bank balance', body: 'The latest balance captured on or before the "as at" date. Treasury and accountants capture it by picking a company and uploading its monthly or daily bank statement (Claude reads the closing balance and date for you to confirm) or by entering an amount with a reason. Every capture is kept; nothing is overwritten.' },
        { icon: 'payments', title: 'Outflows', body: 'Money that actually went out: payment packs marked paid in the month of the "as at" date, plus debit orders and monthly payments. Draft, approved or loaded packs are not counted until Treasury marks them paid.' },
        { icon: 'speed', title: 'Coverage', body: 'Balance ÷ outflows. Green at 100% or more, amber from 50%, red below 50%. "—" means no balance is captured yet.' },
        { icon: 'functions', title: 'Closing', body: 'Balance − outflows. A red left border and "Short" mean the company cannot cover everything from its current balance; amber means outflows exist but no balance is captured.' },
        { icon: 'schedule', title: 'Staleness', body: `A balance older than ${this.cf()?.staleAmber ?? 8} days shows an amber age pill, older than ${this.cf()?.staleRed ?? 15} days red. Thresholds are set in Admin settings.` },
        { icon: 'folder_zip', title: 'Statements', body: 'Uploaded statements are filed in the Vault under Bank statements / company / year / month. Anyone who can see the cashflow can preview them; only accountants and admins can download them (5-minute link, logged).' },
      ]
    });
  }
}
