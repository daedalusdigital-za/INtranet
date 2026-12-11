import { companyLogo } from '../../core/company-logos';
import { Component, Input, OnChanges, OnInit, inject, signal } from '@angular/core';
import { CommonModule } from '@angular/common';
import { FormsModule } from '@angular/forms';
import { MatIconModule } from '@angular/material/icon';
import { MatButtonModule } from '@angular/material/button';
import { MatSlideToggleModule } from '@angular/material/slide-toggle';
import { MatTooltipModule } from '@angular/material/tooltip';
import { MatProgressSpinnerModule } from '@angular/material/progress-spinner';
import { MatSnackBar } from '@angular/material/snack-bar';
import { Subject, debounceTime } from 'rxjs';
import { CallCentreService, CallCentreFilters, CcCatalogue, CcCatalogueItem, CcMe, rands, errText } from '../../services/call-centre.service';

/** Stock on hand with pictures, codes and a typical selling price. "Slow movers" = what government isn't ordering. */
@Component({
  selector: 'app-cc-catalogue',
  standalone: true,
  imports: [CommonModule, FormsModule, MatIconModule, MatButtonModule, MatSlideToggleModule, MatTooltipModule, MatProgressSpinnerModule],
  styleUrls: ['./cc-shared.scss'],
  template: `
    <div class="cc-toolbar">
      <input class="cc-input search" [(ngModel)]="q" (ngModelChange)="search$.next()" placeholder="Search code or description…" aria-label="Search" />
      <mat-slide-toggle [(ngModel)]="slowOnly" (ngModelChange)="page = 1; load()">Slow movers only</mat-slide-toggle>
      <span class="cc-spacer"></span>
      @if (data(); as d) {
        <span class="cc-muted" matTooltip="Slow = government hasn't ordered it in {{ d.windowDays }} days, or stock covers more than {{ d.coverMonths }} months of sales">
          {{ d.total | number }} items · {{ d.slowCount | number }} slow · stock as at {{ d.stockAsAt ? (d.stockAsAt | date:'d MMM yyyy') : '—' }}</span>
      }
    </div>
    @if (loading() && !data()) { <div class="cc-loading"><mat-spinner diameter="32"></mat-spinner></div> }
    @if (error()) { <div class="cc-card cc-empty"><mat-icon>error_outline</mat-icon>{{ error() }}</div> }
    @if (data(); as d) {
      @if (!d.items.length) { <div class="cc-card cc-empty"><mat-icon>inventory_2</mat-icon>No stock matches.</div> }
      <div class="grid">
        @for (i of d.items; track i.company + i.itemCode) {
          <div class="item" [class.slow]="i.isSlow">
            <div class="pic">
              @if (i.imageId) { <img [src]="api.imageUrl(i.imageId)" [alt]="i.description" loading="lazy" /> }
              @else { <mat-icon>image</mat-icon> }
              @if (i.isSlow) { <span class="cc-pill warn tag">slow</span> }
              @if (me.isSupervisor) {
                <label class="upload" matTooltip="Add a picture">
                  <mat-icon>add_a_photo</mat-icon>
                  <input type="file" accept="image/jpeg,image/png,image/webp" hidden (change)="upload(i, $any($event.target).files?.[0]); $any($event.target).value = ''" />
                </label>
              }
            </div>
            <div class="body">
              <div class="cc-muted cc-co"><img [src]="logo(i.company)" class="cc-logo" [alt]="i.company" />{{ i.company }} · <strong>{{ i.itemCode }}</strong></div>
              <div class="name">{{ i.description }}</div>
              <div class="cc-row">
                <span class="price">{{ i.typicalPrice ? rands(i.typicalPrice) : '—' }}</span>
                <span class="cc-muted">{{ i.uom }}</span>
                <span class="cc-spacer"></span>
                <span class="cc-muted">{{ i.qtyAvailable | number:'1.0-0' }} on hand</span>
              </div>
              <div class="cc-muted">
                @if (i.coverMonths !== null && i.coverMonths !== undefined) { {{ i.coverMonths | number:'1.0-0' }} months' cover · }
                gov {{ i.govSoldWindow | number:'1.0-0' }} / private {{ i.privateSoldWindow | number:'1.0-0' }} sold
                @if (i.lastSold) { · last {{ i.lastSold | date:'d MMM' }} }
              </div>
              @if (i.stockValueAtCost) { <div class="cc-muted">{{ rands(i.stockValueAtCost) }} at cost</div> }
              @if (editing() === i.itemCode) {
                <textarea class="cc-textarea" [(ngModel)]="noteText" placeholder="Selling points, who buys it…"></textarea>
                <div class="cc-row"><span class="cc-spacer"></span><button mat-button (click)="editing.set(null)">Cancel</button>
                  <button mat-stroked-button (click)="saveNote(i)">Save</button></div>
              } @else {
                @if (i.note) { <div class="note">{{ i.note }}</div> }
                @if (me.isSupervisor) { <button class="cc-link small" (click)="editNote(i)">{{ i.note ? 'Edit pitch note' : 'Add pitch note' }}</button> }
              }
            </div>
          </div>
        }
      </div>
      @if (d.total > d.pageSize) {
        <div class="cc-row pager">
          <span class="cc-spacer"></span>
          <button mat-icon-button [disabled]="page <= 1" (click)="page = page - 1; load()" aria-label="Previous page"><mat-icon>chevron_left</mat-icon></button>
          <span>Page {{ page }} of {{ pages() }}</span>
          <button mat-icon-button [disabled]="page >= pages()" (click)="page = page + 1; load()" aria-label="Next page"><mat-icon>chevron_right</mat-icon></button>
        </div>
      }
    }
  `,
  styles: [`
    .grid { display: grid; grid-template-columns: repeat(auto-fill, minmax(230px, 1fr)); gap: 14px; }
    .item { background: var(--color-surface); border-radius: var(--radius-card); box-shadow: var(--shadow-card); overflow: hidden; display: grid; grid-template-rows: 160px auto; }
    .item.slow { border-color: color-mix(in srgb, var(--color-warn) 55%, var(--color-line)); }
    .pic { position: relative; display: grid; place-items: center; background: #fff; color: var(--color-text-3); }
    .pic img { width: 100%; height: 160px; object-fit: contain; }
    .pic > mat-icon { font-size: 48px; width: 48px; height: 48px; opacity: .35; }
    .tag { position: absolute; top: 8px; left: 8px; }
    .upload { position: absolute; bottom: 6px; right: 6px; background: var(--color-surface); border: 1px solid var(--color-line); border-radius: 50%;
              width: 32px; height: 32px; display: grid; place-items: center; cursor: pointer; color: var(--color-text-2); }
    .upload mat-icon { font-size: 18px; width: 18px; height: 18px; }
    .body { padding: 10px 12px; display: grid; gap: 4px; align-content: start; }
    .name { font-weight: 600; line-height: 1.25; }
    .price { font-size: var(--text-lg); font-weight: 800; }
    .note { font-size: var(--text-sm); background: var(--color-primary-soft); border-radius: var(--radius-sm); padding: 6px 8px; }
    .small { font-size: var(--text-xs); justify-self: start; }
    .pager { margin-top: 12px; }
  `],
})
export class CatalogueComponent implements OnInit, OnChanges {
  logo(c: string): string { return companyLogo(c); }
  @Input({ required: true }) me!: CcMe;
  @Input() filters: CallCentreFilters = {};

  api = inject(CallCentreService);
  private snack = inject(MatSnackBar);
  readonly rands = rands;
  data = signal<CcCatalogue | null>(null);
  loading = signal(false);
  error = signal<string | null>(null);
  editing = signal<string | null>(null);
  q = ''; slowOnly = true; page = 1; noteText = '';
  search$ = new Subject<void>();

  ngOnInit(): void { this.search$.pipe(debounceTime(300)).subscribe(() => { this.page = 1; this.load(); }); }
  ngOnChanges(): void { this.page = 1; this.load(); }

  pages(): number { const d = this.data(); return d ? Math.max(1, Math.ceil(d.total / d.pageSize)) : 1; }

  load(): void {
    this.loading.set(true); this.error.set(null);
    this.api.catalogue({ company: this.filters.company, q: this.q.trim() || undefined, slowOnly: this.slowOnly, page: this.page, pageSize: 60 }).subscribe({
      next: d => { this.data.set(d); this.loading.set(false); },
      error: e => { this.error.set(errText(e)); this.loading.set(false); },
    });
  }

  upload(i: CcCatalogueItem, f: File | undefined): void {
    if (!f) return;
    if (f.size > 5 * 1024 * 1024) { this.snack.open('Pictures must be under 5 MB.', 'OK', { duration: 4000 }); return; }
    this.api.uploadImage(i.itemCode, f, i.company).subscribe({ next: () => { this.snack.open('Picture added.', '', { duration: 2000 }); this.load(); }, error: e => this.snack.open(errText(e), 'OK', { duration: 5000 }) });
  }

  editNote(i: CcCatalogueItem): void { this.noteText = i.note ?? ''; this.editing.set(i.itemCode); }
  saveNote(i: CcCatalogueItem): void {
    this.api.saveItemNote(i.itemCode, this.noteText.trim()).subscribe({ next: () => { this.editing.set(null); this.load(); }, error: e => this.snack.open(errText(e), 'OK', { duration: 5000 }) });
  }
}
