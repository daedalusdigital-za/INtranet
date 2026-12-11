import { Component, OnDestroy, OnInit, inject, signal } from '@angular/core';
import { CommonModule } from '@angular/common';
import { DomSanitizer, SafeResourceUrl } from '@angular/platform-browser';
import { MatDialog, MatDialogModule, MAT_DIALOG_DATA } from '@angular/material/dialog';
import { MatIconModule } from '@angular/material/icon';
import { MatButtonModule } from '@angular/material/button';
import { MatProgressSpinnerModule } from '@angular/material/progress-spinner';
import { ToastService } from '../../ui/toast.service';
import { CreditorPacksService } from '../../services/creditor-packs.service';

export interface StatementPreviewData { fileId: number; fileName: string; canDownload: boolean }

/**
 * Shows an uploaded bank statement inside the app. Everyone who can see the cashflow gets this;
 * the Download button only shows for accountants and admins (the server enforces the same rule).
 */
@Component({
  selector: 'app-statement-preview-dialog',
  standalone: true,
  imports: [CommonModule, MatDialogModule, MatIconModule, MatButtonModule, MatProgressSpinnerModule],
  template: `
  <h2 mat-dialog-title><mat-icon>visibility</mat-icon> <span class="nm">{{ data.fileName }}</span></h2>
  <mat-dialog-content>
    @if (loading()) { <div class="state"><mat-spinner diameter="32"></mat-spinner><p>Opening the statement…</p></div> }
    @else if (error()) { <div class="state err"><mat-icon>error</mat-icon><p>{{ error() }}</p></div> }
    @else if (url()) { @if (image()) { <div class="img"><img [src]="url()" [alt]="data.fileName"></div> } @else { <iframe [src]="url()" [title]="data.fileName"></iframe> } }
    @else if (rows()) {
      <div class="tbl"><table><tbody>@for (r of rows()!; track $index) { <tr>@for (c of r; track $index) { <td [class.num]="isNum(c)">{{ c }}</td> }</tr> }</tbody></table></div>
    }
    @else if (text() != null) { <pre>{{ text() }}</pre> }
  </mat-dialog-content>
  <mat-dialog-actions align="end">
    @if (data.canDownload) { <button mat-stroked-button (click)="download()"><mat-icon>download</mat-icon> Download</button> }
    <button mat-flat-button color="primary" mat-dialog-close>Close</button>
  </mat-dialog-actions>
  `,
  styles: [`
    h2 { display: flex; align-items: center; gap: 8px; min-width: 0; mat-icon { color: var(--color-primary); flex: 0 0 auto; } .nm { overflow: hidden; text-overflow: ellipsis; white-space: nowrap; } }
    mat-dialog-content { width: min(1000px, 90vw); height: 75vh; max-height: 75vh; padding-bottom: 0; display: flex; flex-direction: column; }
    iframe { flex: 1; width: 100%; min-height: 0; border: 1px solid var(--color-line); border-radius: var(--radius-md); background: var(--color-surface-2); }
    .img { flex: 1; overflow: auto; text-align: center; background: var(--color-surface-2); border-radius: var(--radius-md); img { max-width: 100%; } }
    .tbl { flex: 1; overflow: auto; border: 1px solid var(--color-line); border-radius: var(--radius-md);
      table { border-collapse: collapse; font-size: var(--text-sm); } td { padding: 4px 10px; border-bottom: 1px solid var(--color-line); white-space: nowrap; } td.num { text-align: right; font-family: var(--font-mono); } tr:first-child td { font-weight: 700; background: var(--color-surface-2); } }
    pre { flex: 1; overflow: auto; margin: 0; padding: 10px; font-size: 12px; background: var(--color-surface-2); border-radius: var(--radius-md); white-space: pre-wrap; }
    .state { flex: 1; display: flex; flex-direction: column; align-items: center; justify-content: center; gap: 8px; color: var(--color-text-3); &.err { color: var(--color-danger); } }
  `]
})
export class StatementPreviewDialogComponent implements OnInit, OnDestroy {
  readonly data = inject<StatementPreviewData>(MAT_DIALOG_DATA);
  private api = inject(CreditorPacksService);
  private toast = inject(ToastService);
  private sanitizer = inject(DomSanitizer);

  static open(dialog: MatDialog, data: StatementPreviewData) {
    return dialog.open(StatementPreviewDialogComponent, { data, maxWidth: '96vw', autoFocus: false });
  }

  loading = signal(true);
  error = signal<string | null>(null);
  url = signal<SafeResourceUrl | null>(null);
  image = signal(false);
  rows = signal<string[][] | null>(null);
  text = signal<string | null>(null);
  private raw: string | null = null;

  ngOnInit(): void {
    this.api.vaultPreview(this.data.fileId).subscribe({
      next: async blob => {
        if (blob.type.includes('json')) {
          const j = JSON.parse(await blob.text());
          if (j.kind === 'table') this.rows.set(j.rows); else this.text.set(j.text ?? '');
        } else {
          this.raw = URL.createObjectURL(blob);
          this.image.set(blob.type.startsWith('image/'));
          // #toolbar=0 hides the PDF viewer's save/print bar; the file stays in the app.
          this.url.set(this.sanitizer.bypassSecurityTrustResourceUrl(this.raw + (blob.type.includes('pdf') ? '#toolbar=0&view=FitH' : '')));
        }
        this.loading.set(false);
      },
      error: async e => {
        let msg = "Couldn't open the statement.";
        try { if (e?.error instanceof Blob) msg = JSON.parse(await e.error.text()).message || msg; } catch { }
        this.error.set(msg); this.loading.set(false);
      }
    });
  }

  isNum(c: string): boolean { return /^-?[\d\s,]*\.?\d+$/.test(c.trim()) && c.trim().length > 0; }

  download(): void {
    this.api.vaultDownload(this.data.fileId).subscribe({ next: d => window.open(d.url, '_blank'), error: e => this.toast.error(e?.error?.message || "Couldn't prepare the download.") });
  }

  ngOnDestroy(): void { if (this.raw) URL.revokeObjectURL(this.raw); }
}
