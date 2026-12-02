import { Component, Input, OnChanges, inject } from '@angular/core';
import { CommonModule } from '@angular/common';
import { HttpClient } from '@angular/common/http';
import { MatButtonModule } from '@angular/material/button';
import { MatIconModule } from '@angular/material/icon';
import { environment } from '../../../environments/environment';

interface ExcelSheet { name: string; rows: string[][]; more: boolean; }

/**
 * The Excel a trip sheet was imported from, shown as a read-only table (read in the browser from the stored file).
 * Used by the trip sheet preview ("Imported Excel") and the load details dialog.
 */
@Component({
  selector: 'app-import-excel-view',
  standalone: true,
  imports: [CommonModule, MatButtonModule, MatIconModule],
  template: `
    <div class="xv">
      <div class="xv-bar">
        <mat-icon class="xv-ic">table_chart</mat-icon>
        <span class="xv-name">{{ fileName || 'Imported Excel' }}</span>
        @if (sheets.length > 1) {
          <div class="xv-sheets" role="tablist" aria-label="Sheets">
            @for (s of sheets; track s.name; let i = $index) {
              <button type="button" role="tab" [attr.aria-selected]="i === sheet" [class.on]="i === sheet" (click)="sheet = i">{{ s.name }}</button>
            }
          </div>
        }
        <button mat-stroked-button type="button" (click)="download()"><mat-icon>download</mat-icon> Download</button>
      </div>
      @if (loading) {
        <p class="xv-note">Opening the spreadsheet&hellip;</p>
      } @else if (error) {
        <p class="xv-note">{{ error }}</p>
      } @else if (sheets.length) {
        @if (sheets[sheet].rows.length) {
          <div class="xv-scroll">
            <table>
              @for (row of sheets[sheet].rows; track $index; let r = $index) {
                <tr [class.head]="r === 0">
                  @for (c of row; track $index) { <td>{{ c }}</td> }
                </tr>
              }
            </table>
          </div>
          @if (sheets[sheet].more) { <p class="xv-note">Showing the first {{ sheets[sheet].rows.length }} rows. Download it to see the rest.</p> }
        } @else {
          <p class="xv-note">This sheet is empty.</p>
        }
      }
    </div>
  `,
  styles: [`
    :host { display: block; min-height: 0; }
    .xv { display: flex; flex-direction: column; gap: 8px; height: 100%; min-height: 0; color: var(--color-text); }
    .xv-bar { display: flex; align-items: center; flex-wrap: wrap; gap: 8px; }
    .xv-ic { color: var(--color-ok); }
    .xv-name { font-weight: 600; margin-right: auto; overflow-wrap: anywhere; }
    .xv-bar button[mat-stroked-button] { display: inline-flex; align-items: center; gap: 6px; }
    .xv-sheets { display: flex; flex-wrap: wrap; gap: 6px;
      button { border: 1px solid var(--color-line); background: var(--color-canvas); color: var(--color-text-2); border-radius: 999px; padding: 3px 12px; font: inherit; font-size: var(--text-xs); cursor: pointer; }
      button.on { background: var(--color-primary); border-color: var(--color-primary); color: var(--color-on-primary, #fff); } }
    .xv-note { margin: 4px 0; font-size: var(--text-sm); color: var(--color-text-3); }
    .xv-scroll { flex: 1; min-height: 0; max-height: var(--xv-max-height, 460px); overflow: auto; border: 1px solid var(--color-line); border-radius: 8px; background: var(--color-surface); }
    table { border-collapse: collapse; font-size: var(--text-xs); min-width: 100%; }
    td { border: 1px solid var(--color-line); padding: 4px 8px; white-space: nowrap; }
    tr.head td { position: sticky; top: 0; background: var(--color-surface-2); font-weight: 700; }
  `]
})
export class ImportExcelViewComponent implements OnChanges {
  @Input({ required: true }) attachmentId!: number;
  @Input() fileName = '';

  private http = inject(HttpClient);
  private static readonly MaxRows = 500;
  private static readonly MaxCols = 60;

  loading = false;
  error = '';
  sheets: ExcelSheet[] = [];
  sheet = 0;

  private get url() { return `${environment.apiUrl}/logistics/tripsheet/attachments/${this.attachmentId}/download`; }

  ngOnChanges(): void {
    const id = this.attachmentId;
    if (!id) return;
    this.loading = true; this.error = ''; this.sheets = []; this.sheet = 0;
    this.http.get(this.url, { responseType: 'arraybuffer' }).subscribe({
      next: async buf => {
        try {
          const XLSX = await import('xlsx');
          if (id !== this.attachmentId) return;   // switched while loading
          const wb = XLSX.read(new Uint8Array(buf), { type: 'array', cellDates: true });
          this.sheets = wb.SheetNames.map(name => {
            const all = XLSX.utils.sheet_to_json<any[]>(wb.Sheets[name], { header: 1, raw: false, blankrows: false, defval: '' });
            // Width = last column that holds something (sheets often claim thousands of empty formatted columns).
            const width = Math.min(ImportExcelViewComponent.MaxCols, all.reduce((w, r) => {
              for (let i = r.length - 1; i >= w; i--) if (String(r[i] ?? '').trim()) return i + 1;
              return w;
            }, 0));
            const rows = all.slice(0, ImportExcelViewComponent.MaxRows).map(r => Array.from({ length: width }, (_, i) => String(r[i] ?? '')));
            return { name, rows, more: all.length > ImportExcelViewComponent.MaxRows };
          });
        } catch {
          this.error = 'This spreadsheet could not be opened here. Download it instead.';
        }
        this.loading = false;
      },
      error: () => { this.loading = false; this.error = 'The spreadsheet could not be fetched. Download it instead.'; }
    });
  }

  download(): void {
    this.http.get(this.url, { responseType: 'blob' }).subscribe(blob => {
      const a = document.createElement('a');
      a.href = URL.createObjectURL(blob);
      a.download = this.fileName || 'tripsheet.xlsx';
      a.click();
      setTimeout(() => URL.revokeObjectURL(a.href), 1000);
    });
  }
}
