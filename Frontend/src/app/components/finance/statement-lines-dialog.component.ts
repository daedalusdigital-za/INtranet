import { Component, OnInit, inject, signal } from '@angular/core';
import { CommonModule } from '@angular/common';
import { FormsModule } from '@angular/forms';
import { MatDialog, MatDialogModule, MAT_DIALOG_DATA } from '@angular/material/dialog';
import { MatIconModule } from '@angular/material/icon';
import { MatButtonModule } from '@angular/material/button';
import { MatProgressSpinnerModule } from '@angular/material/progress-spinner';
import { ZarPipe } from '../../ui/zar.pipe';
import { CreditorPacksService, StatementLines } from '../../services/creditor-packs.service';

export interface StatementLinesData { captureId: number; title: string }

/** Every transaction line read from one bank statement, with the opening + lines = closing check. */
@Component({
  selector: 'app-statement-lines-dialog',
  standalone: true,
  imports: [CommonModule, FormsModule, MatDialogModule, MatIconModule, MatButtonModule, MatProgressSpinnerModule, ZarPipe],
  template: `
  <h2 mat-dialog-title><mat-icon>receipt_long</mat-icon> <span class="nm">Statement lines · {{ data.title }}</span></h2>
  <mat-dialog-content>
    @if (!d()) { <div class="state"><mat-spinner diameter="32"></mat-spinner></div> }
    @else {
      @let x = d()!;
      <div class="head">
        <span>@if (x.bankAccount) { {{ x.bankAccount }} · } @if (x.linesFrom) { {{ x.linesFrom | date:'d MMM' }} – {{ x.linesTo | date:'d MMM yyyy' }} · } {{ x.lines.length }} lines</span>
        <span class="sp"></span>
        <span class="tot in">In {{ x.moneyIn | zar:2 }}</span><span class="tot out">Out {{ -x.moneyOut | zar:2 }}</span>
      </div>
      @if (x.linesNote) { <p class="check" [class.bad]="x.linesStatus === 'Mismatch' || x.linesStatus === 'Failed'"><mat-icon>{{ x.linesStatus === 'Done' ? 'task_alt' : 'warning' }}</mat-icon> {{ x.linesNote }}</p> }
      <div class="filters">
        <label class="search"><mat-icon>search</mat-icon><input type="text" placeholder="Search description or reference" [(ngModel)]="q"></label>
        <label><input type="radio" name="dir" value="all" [(ngModel)]="dir"> All</label>
        <label><input type="radio" name="dir" value="in" [(ngModel)]="dir"> Money in</label>
        <label><input type="radio" name="dir" value="out" [(ngModel)]="dir"> Money out</label>
      </div>
      <div class="tbl">
        <table>
          <thead><tr><th>Date</th><th>Description</th><th>Reference</th><th class="num">In</th><th class="num">Out</th><th class="num">Balance</th></tr></thead>
          <tbody>
            @for (l of shown(); track l.id) {
              <tr [class.other]="!l.fromThisStatement">
                <td class="nowrap">{{ l.date | date:'dd MMM' }}</td>
                <td>{{ l.description }}@if (!l.fromThisStatement) { <small> · from an earlier statement</small> }@if (l.amount > 0 && l.matchStatus !== 'Unmatched') { <span class="ms" [attr.data-s]="l.matchStatus">{{ l.matchStatus === 'Suggested' ? 'remittance suggested' : l.matchStatus === 'Ignored' ? 'set aside' : 'matched' }}</span> }</td>
                <td class="ref">{{ l.reference || '' }}</td>
                <td class="num in">{{ l.amount > 0 ? (l.amount | zar:2) : '' }}</td>
                <td class="num out">{{ l.amount < 0 ? (-l.amount | zar:2) : '' }}</td>
                <td class="num">{{ l.balance != null ? (l.balance | zar:2) : '' }}</td>
              </tr>
            } @empty { <tr><td colspan="6" class="empty">No lines{{ q || dir !== 'all' ? ' match' : '' }}.</td></tr> }
          </tbody>
        </table>
      </div>
    }
  </mat-dialog-content>
  <mat-dialog-actions align="end"><button mat-flat-button color="primary" mat-dialog-close>Close</button></mat-dialog-actions>
  `,
  styles: [`
    h2 { display: flex; align-items: center; gap: 8px; min-width: 0; mat-icon { color: var(--color-primary); flex: 0 0 auto; } .nm { overflow: hidden; text-overflow: ellipsis; white-space: nowrap; } }
    mat-dialog-content { width: min(1100px, 92vw); height: 72vh; max-height: 72vh; display: flex; flex-direction: column; gap: 8px; }
    .state { flex: 1; display: grid; place-items: center; }
    .head { display: flex; align-items: center; gap: 12px; flex-wrap: wrap; font-size: var(--text-sm); color: var(--color-text-2); .sp { flex: 1; }
      .tot { font-family: var(--font-mono); font-weight: 700; } .in { color: var(--color-success, #1b7f3b); } .out { color: var(--color-danger); } }
    .check { display: flex; align-items: flex-start; gap: 6px; margin: 0; padding: 8px 10px; border-radius: var(--radius-sm); font-size: var(--text-sm); background: var(--color-success-soft, #e3f5e9); color: var(--color-success, #1b7f3b);
      mat-icon { flex: 0 0 auto; font-size: 18px; width: 18px; height: 18px; } &.bad { background: var(--color-warn-soft, #fff4e0); color: var(--color-warn, #b26a00); } }
    .filters { display: flex; align-items: center; gap: 14px; flex-wrap: wrap; font-size: var(--text-sm); label { display: flex; align-items: center; gap: 4px; cursor: pointer; }
      .search { height: 36px; padding: 0 10px; border: 1px solid var(--color-line-strong); border-radius: var(--radius-control); mat-icon { color: var(--color-text-3); font-size: 20px; width: 20px; height: 20px; } input { border: 0; outline: none; background: none; font: inherit; color: var(--color-text); width: 240px; } } }
    .tbl { flex: 1; min-height: 0; overflow: auto; border: 1px solid var(--color-line); border-radius: var(--radius-md); }
    table { width: 100%; border-collapse: collapse; font-size: var(--text-sm);
      th { position: sticky; top: 0; background: var(--color-surface-2); text-align: left; font-size: var(--text-xs); text-transform: uppercase; letter-spacing: .05em; color: var(--color-text-3); padding: 8px 10px; border-bottom: 1px solid var(--color-line-strong); }
      td { padding: 6px 10px; border-top: 1px solid var(--color-line); vertical-align: top; } .num { text-align: right; font-family: var(--font-mono); white-space: nowrap; }
      td.in { color: var(--color-success, #1b7f3b); } td.out { color: var(--color-danger); } .ref { font-family: var(--font-mono); font-size: var(--text-xs); } .nowrap { white-space: nowrap; }
      .ms { margin-left: 6px; font-size: var(--text-xs); padding: 1px 6px; border-radius: 999px; background: var(--color-surface-2); color: var(--color-text-2); white-space: nowrap;
        &[data-s=Matched] { background: var(--color-success-soft, #e3f5e9); color: var(--color-success, #1b7f3b); } &[data-s=Suggested] { background: var(--color-warn-soft, #fff4e0); color: var(--color-warn, #b26a00); } }
      tr.other td { color: var(--color-text-3); } small { color: var(--color-text-3); } .empty { text-align: center; color: var(--color-text-3); padding: 24px; } }
  `]
})
export class StatementLinesDialogComponent implements OnInit {
  readonly data = inject<StatementLinesData>(MAT_DIALOG_DATA);
  private api = inject(CreditorPacksService);

  static open(dialog: MatDialog, data: StatementLinesData) {
    return dialog.open(StatementLinesDialogComponent, { data, maxWidth: '96vw', autoFocus: false });
  }

  d = signal<StatementLines | null>(null);
  q = ''; dir: 'all' | 'in' | 'out' = 'all';
  shown(): StatementLines['lines'] {
    const x = this.d(); if (!x) return [];
    const needle = this.q.trim().toLowerCase();
    return x.lines.filter(l => (this.dir === 'all' || (this.dir === 'in' ? l.amount > 0 : l.amount < 0))
      && (!needle || l.description.toLowerCase().includes(needle) || (l.reference ?? '').toLowerCase().includes(needle)));
  }

  ngOnInit(): void { this.api.statementLines(this.data.captureId).subscribe({ next: d => this.d.set(d), error: () => this.d.set({ id: 0, companyCode: '', moneyIn: 0, moneyOut: 0, lines: [], linesStatus: 'Failed', linesNote: "Couldn't load the lines." }) }); }
}
