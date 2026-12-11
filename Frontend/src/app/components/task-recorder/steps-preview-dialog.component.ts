import { Component, inject } from '@angular/core';
import { MAT_DIALOG_DATA, MatDialogModule } from '@angular/material/dialog';
import { MatButtonModule } from '@angular/material/button';
import { MatIconModule } from '@angular/material/icon';

/** A step as Shadow captures it or a recorded task stores it. */
export interface PreviewStep { kind: string; label: string; url?: string; input?: { label: string } | null; note?: string; }

export interface StepsPreviewData {
  title: string;
  subtitle?: string;
  steps: PreviewStep[];
  /** Indexes Welly would keep; the others show struck through. Omit to show every step as kept. */
  keep?: number[] | null;
  /** Welly's verdict, when it analysed the task. */
  welly?: { workflow?: string; reason?: string; description?: string; confidence?: number; seen?: number; seenBy?: string[]; isWorkflow?: boolean } | null;
  /** Show a "Review & save" button (the dialog then closes with 'review'). */
  canReview?: boolean;
}

/** The eye: a quick read-only look at a task's steps, to judge whether it is worth keeping. */
@Component({
  selector: 'app-steps-preview-dialog',
  standalone: true,
  imports: [MatDialogModule, MatButtonModule, MatIconModule],
  template: `
    <h2 mat-dialog-title>{{ data.title }}</h2>
    <mat-dialog-content class="sp">
      @if (data.subtitle) { <p class="sub">{{ data.subtitle }}</p> }
      @if (data.welly; as w) {
        <div class="welly" [class.no]="w.isWorkflow === false">
          <mat-icon>{{ w.isWorkflow === false ? 'block' : 'auto_awesome' }}</mat-icon>
          <div>
            @if (w.isWorkflow !== false && w.workflow) { <b>Follows: {{ w.workflow }}</b> }
            @if (w.description) { <span>{{ w.description }}</span> }
            @if (w.reason) { <span class="why">Welly: {{ w.reason }}</span> }
            @if (w.seen && w.seen > 1) { <span class="seen">Seen {{ w.seen }} times@if (w.seenBy?.length) { · by {{ w.seenBy!.join(', ') }} }</span> }
            @if (w.confidence != null) { <span class="conf">Confidence {{ pct(w.confidence) }}%</span> }
          </div>
        </div>
      }
      <p class="count">{{ kept() }} of {{ data.steps.length }} steps@if (data.keep?.length && kept() < data.steps.length) { · struck-through steps are ones Welly would drop }</p>
      <ol class="steps">
        @for (s of data.steps; track $index; let i = $index) {
          <li [class.drop]="isDropped(i)">
            <mat-icon>{{ icon(s.kind) }}</mat-icon>
            <span class="l">{{ s.label }}@if (s.input) { <em> · asks “{{ s.input.label }}”</em> }</span>
          </li>
        }
      </ol>
    </mat-dialog-content>
    <mat-dialog-actions align="end">
      <button mat-button mat-dialog-close>Close</button>
      @if (data.canReview) { <button mat-flat-button color="primary" [mat-dialog-close]="'review'"><mat-icon>edit_note</mat-icon> Review &amp; save</button> }
    </mat-dialog-actions>
  `,
  styles: [`
    .sp { min-width: min(560px, 86vw); }
    .sub { margin: 0 0 8px; color: var(--color-text-3); font-size: var(--text-sm); }
    .welly { display: flex; gap: 10px; padding: 10px 12px; margin-bottom: 10px; border-radius: 10px; background: var(--color-primary-soft); color: var(--color-text);
      > mat-icon { color: var(--color-primary); flex: none; } div { display: grid; gap: 2px; font-size: var(--text-sm); }
      .why, .seen, .conf { color: var(--color-text-2); }
      &.no { background: var(--color-surface-2); > mat-icon { color: var(--color-text-3); } } }
    .count { margin: 0 0 6px; color: var(--color-text-3); font-size: var(--text-sm); }
    .steps { margin: 0; padding: 0; list-style: none; display: grid; gap: 2px; counter-reset: s;
      li { display: flex; align-items: center; gap: 8px; padding: 5px 6px; border-radius: 6px; font-size: var(--text-sm); counter-increment: s;
        &::before { content: counter(s); flex: none; width: 22px; height: 22px; display: grid; place-items: center; border-radius: 50%; background: var(--color-surface-2); font-size: var(--text-xs); font-weight: 700; }
        mat-icon { font-size: 18px; width: 18px; height: 18px; color: var(--color-text-3); flex: none; }
        .l { min-width: 0; overflow-wrap: anywhere; } em { color: var(--color-text-3); }
        &.drop { opacity: .5; .l { text-decoration: line-through; } } } }
    mat-dialog-actions button { display: inline-flex; align-items: center; gap: 6px; }
  `]
})
export class StepsPreviewDialogComponent {
  data = inject<StepsPreviewData>(MAT_DIALOG_DATA);
  private keepSet = this.data.keep?.length ? new Set(this.data.keep) : null;
  isDropped(i: number) { return !!this.keepSet && !this.keepSet.has(i); }
  kept() { return this.keepSet ? this.data.steps.filter((_, i) => this.keepSet!.has(i)).length : this.data.steps.length; }
  pct(c: number) { return Math.round((c <= 1 ? c * 100 : c)); }
  icon(kind: string) { return ({ navigate: 'open_in_browser', click: 'ads_click', fill: 'keyboard', select: 'arrow_drop_down_circle', check: 'check_box' } as Record<string, string>)[kind] ?? 'circle'; }
}
