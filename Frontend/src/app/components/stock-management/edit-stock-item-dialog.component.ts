import { Component, Inject, inject } from '@angular/core';
import { CommonModule } from '@angular/common';
import { FormsModule } from '@angular/forms';
import { HttpClient } from '@angular/common/http';
import { MatDialogModule, MatDialogRef, MAT_DIALOG_DATA } from '@angular/material/dialog';
import { MatButtonModule } from '@angular/material/button';
import { MatIconModule } from '@angular/material/icon';
import { MatFormFieldModule } from '@angular/material/form-field';
import { MatInputModule } from '@angular/material/input';
import { ToastService } from '../../ui/toast.service';
import { environment } from '../../../environments/environment';

export interface EditStockItemData {
  commodityId: number;
  code: string | null;
  name: string;
  description: string | null;
  /** Warehouses holding this item, so the user knows the rename applies everywhere. */
  warehouseCount: number;
}

/** Stock controllers rename a stock item or edit its description (the shared item master). */
@Component({
  selector: 'app-edit-stock-item-dialog',
  standalone: true,
  imports: [CommonModule, FormsModule, MatDialogModule, MatButtonModule, MatIconModule, MatFormFieldModule, MatInputModule],
  template: `
    <h2 mat-dialog-title>Edit stock item <span class="esi-code">{{ data.code || 'No code' }}</span></h2>
    <mat-dialog-content>
      <mat-form-field appearance="outline">
        <mat-label>Name</mat-label>
        <input matInput [(ngModel)]="name" maxlength="200" required cdkFocusInitial autocomplete="off" (keydown.enter)="save()">
        <mat-hint align="end">{{ name.length }}/200</mat-hint>
      </mat-form-field>
      <mat-form-field appearance="outline">
        <mat-label>Description (optional)</mat-label>
        <textarea matInput [(ngModel)]="description" maxlength="1000" rows="3"></textarea>
        <mat-hint align="end">{{ description.length }}/1000</mat-hint>
      </mat-form-field>
      @if (data.warehouseCount > 1) {
        <p class="esi-note"><mat-icon>info</mat-icon> This item is stocked in {{ data.warehouseCount }} warehouses. The change shows in all of them.</p>
      }
    </mat-dialog-content>
    <mat-dialog-actions align="end">
      <button mat-button mat-dialog-close [disabled]="saving">Cancel</button>
      <button mat-flat-button color="primary" [disabled]="!name.trim() || saving || !changed()" (click)="save()">
        {{ saving ? 'Saving…' : 'Save' }}</button>
    </mat-dialog-actions>
  `,
  styles: [`
    mat-form-field { width: 100%; }
    .esi-code { font-family: var(--font-mono); font-size: var(--text-sm); font-weight: 500; color: var(--color-text-3); margin-left: 8px; }
    .esi-note { display: flex; gap: 6px; align-items: center; font-size: var(--text-sm); color: var(--color-text-2); margin: 4px 0 0; }
    .esi-note mat-icon { font-size: 18px; width: 18px; height: 18px; color: var(--color-text-3); }
  `]
})
export class EditStockItemDialog {
  name: string;
  description: string;
  saving = false;
  private http = inject(HttpClient);
  private toast = inject(ToastService);

  constructor(public dialogRef: MatDialogRef<EditStockItemDialog>, @Inject(MAT_DIALOG_DATA) public data: EditStockItemData) {
    this.name = data.name || '';
    this.description = data.description || '';
  }

  changed(): boolean {
    return this.name.trim() !== (this.data.name || '') || this.description.trim() !== (this.data.description || '');
  }

  save(): void {
    if (!this.name.trim() || this.saving || !this.changed()) return;
    this.saving = true;
    this.http.put<any>(`${environment.apiUrl}/logistics/stock-movements/commodities/${this.data.commodityId}`,
      { name: this.name.trim(), description: this.description.trim() || null }).subscribe({
      next: res => { this.toast.done('Stock item updated'); this.dialogRef.close(res); },
      error: e => { this.saving = false; this.toast.error(e?.error?.message || 'Could not save the item'); }
    });
  }
}
