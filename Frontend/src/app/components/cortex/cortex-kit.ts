import { Component, computed, inject, input } from '@angular/core';
import { CommonModule } from '@angular/common';
import { Router } from '@angular/router';
import { MatIconModule } from '@angular/material/icon';
import { MatMenuModule } from '@angular/material/menu';
import { MatTooltipModule } from '@angular/material/tooltip';
import { CortexApiGap } from '../../services/flows.service';

/**
 * Cortex building blocks: the same few pieces on every Cortex page, so numbers, colours and words always match.
 * Colours: green Automatic, blue Someone acts, grey Read only, amber Not built, red gap. Always icon + colour + word.
 */

/** "?" that opens a plain explanation of how a number is counted. */
@Component({
  selector: 'app-cx-define',
  standalone: true,
  imports: [MatIconModule, MatMenuModule, MatTooltipModule],
  template: `
    <button type="button" class="q" [matMenuTriggerFor]="m" [matTooltip]="text()" matTooltipClass="cx-define-tip" [attr.aria-label]="'How ' + (term() || 'this') + ' is counted'"><mat-icon>help_outline</mat-icon></button>
    <mat-menu #m="matMenu" class="cx-define-menu" xPosition="before">
      <div class="cx-define" (click)="$event.stopPropagation()">
        @if (term()) { <b>{{ term() }}</b> }
        <p>{{ text() }}</p>
      </div>
    </mat-menu>
  `,
  styles: [`
    :host { display: inline-flex; }
    .q { display: inline-grid; place-items: center; width: 22px; height: 22px; padding: 0; border: 0; border-radius: 50%; background: transparent; color: var(--color-text-3); cursor: pointer;
      mat-icon { font-size: 16px; width: 16px; height: 16px; } &:hover { color: var(--accent, var(--color-primary)); background: var(--color-surface-2); } }
    .cx-define { padding: 10px 14px; max-width: 300px; font-size: 13px; line-height: 1.45; b { display: block; margin-bottom: 4px; } p { margin: 0; color: var(--color-text-2); } }
  `]
})
export class CxDefineComponent { term = input(''); text = input.required<string>(); }

/** One number with a label, a trend against 30 days ago and a "?" definition. */
@Component({
  selector: 'app-cx-score',
  standalone: true,
  imports: [CommonModule, MatIconModule, CxDefineComponent],
  template: `
    <div class="tile">
      <div class="top">@if (icon()) { <mat-icon class="ic">{{ icon() }}</mat-icon> }<span class="lbl">{{ label() }}</span><app-cx-define [term]="label()" [text]="definition()"></app-cx-define></div>
      <div class="val"><b>{{ value() }}</b><small>%</small>
        @if (delta() !== null) {
          <span class="trend" [attr.data-d]="delta()! > 0 ? 'up' : delta()! < 0 ? 'down' : 'flat'">
            <mat-icon>{{ delta()! > 0 ? 'trending_up' : delta()! < 0 ? 'trending_down' : 'trending_flat' }}</mat-icon>{{ delta() === 0 ? 'No change' : (delta()! > 0 ? '+' : '') + delta() + (Math.abs(delta()!) === 1 ? ' point' : ' points') }} in 30 days
          </span>
        }
      </div>
      <small class="sub">{{ detail() }}</small>
    </div>
  `,
  styles: [`
    :host { display: block; }
    .tile { padding: 14px 16px; border-radius: var(--radius-card, 12px); background: var(--color-surface); border: 1px solid var(--color-line); box-shadow: var(--shadow-card); display: grid; gap: 4px; height: 100%; box-sizing: border-box; }
    .top { display: flex; align-items: center; gap: 6px; }
    .ic { font-size: 18px; width: 18px; height: 18px; color: var(--accent, var(--color-primary)); }
    .lbl { flex: 1; font-size: 13px; font-weight: 600; color: var(--color-text-2); }
    .val { display: flex; align-items: baseline; gap: 2px; flex-wrap: wrap; b { font-size: 30px; line-height: 1.1; font-weight: 800; font-variant-numeric: tabular-nums; } small { font-size: 15px; color: var(--color-text-3); margin-right: 10px; } }
    .trend { display: inline-flex; align-items: center; gap: 3px; font-size: var(--text-xs); font-weight: 600; color: var(--color-text-3);
      mat-icon { font-size: 16px; width: 16px; height: 16px; }
      &[data-d="up"] { color: #047857; } &[data-d="down"] { color: #b91c1c; } }
    .sub { font-size: var(--text-xs); color: var(--color-text-3); }
  `]
})
export class CxScoreComponent {
  label = input.required<string>(); value = input.required<number>(); previous = input<number | null>(null);
  detail = input(''); definition = input(''); icon = input('');
  readonly Math = Math;
  delta = computed(() => this.previous() == null ? null : this.value() - this.previous()!);
}

/** Thin bar for % automatic with the number beside it. */
@Component({
  selector: 'app-cx-bar',
  standalone: true,
  template: `<span class="bar" role="meter" aria-valuemin="0" aria-valuemax="100" [attr.aria-valuenow]="pct()" [attr.aria-label]="pct() + '% automatic'"><i [style.width.%]="pct()"></i></span><b>{{ pct() }}%</b>`,
  styles: [`
    :host { display: inline-flex; align-items: center; gap: 8px; min-width: 120px; }
    .bar { flex: 1; height: 6px; border-radius: 999px; background: #dbeafe; overflow: hidden; i { display: block; height: 100%; border-radius: 999px; background: #059669; } }
    b { font-size: var(--text-xs); font-variant-numeric: tabular-nums; min-width: 34px; text-align: right; }
  `]
})
export class CxBarComponent { pct = input.required<number>(); }

export type CxHow = 'automatic' | 'code' | 'manual' | 'read' | 'gap';
/** Automatic, Someone acts, Read only or Not built: own colour, icon and word. */
@Component({
  selector: 'app-cx-how',
  standalone: true,
  imports: [MatIconModule],
  template: `<mat-icon>{{ meta().icon }}</mat-icon>{{ meta().word }}`,
  host: { '[attr.data-h]': 'meta().key' },
  styles: [`
    :host { display: inline-flex; align-items: center; gap: 4px; padding: 1px 8px 1px 5px; border-radius: 999px; font-size: var(--text-xs); font-weight: 600; border: 1px solid; white-space: nowrap; }
    mat-icon { font-size: 14px; width: 14px; height: 14px; }
    :host([data-h="automatic"]) { color: #047857; background: #ecfdf5; border-color: #a7f3d0; }
    :host([data-h="manual"]) { color: #1d4ed8; background: #eff6ff; border-color: #bfdbfe; }
    :host([data-h="read"]) { color: #475569; background: #f1f5f9; border-color: #cbd5e1; }
    :host([data-h="gap"]) { color: #b45309; background: #fffbeb; border-color: #fde68a; }
  `]
})
export class CxHowComponent {
  how = input.required<CxHow | string>();
  meta = computed(() => {
    const h = this.how();
    return h === 'automatic' || h === 'code' ? { key: 'automatic', icon: 'bolt', word: 'Automatic' }
      : h === 'manual' ? { key: 'manual', icon: 'person', word: 'Someone acts' }
      : h === 'read' ? { key: 'read', icon: 'visibility', word: 'Read only' }
      : { key: 'gap', icon: 'link_off', word: 'Not built' };
  });
}

/** Current vs target, e.g. fixed names 1% of 60%. */
@Component({
  selector: 'app-cx-progress',
  standalone: true,
  template: `
    <div class="h"><span>{{ label() }}</span><b>{{ pct() }}%</b><small>target {{ target() }}%</small></div>
    <span class="bar"><i [style.width.%]="pct()"></i><em [style.left.%]="target()"></em></span>
  `,
  styles: [`
    :host { display: grid; gap: 4px; }
    .h { display: flex; align-items: baseline; gap: 8px; font-size: var(--text-xs); span { flex: 1; color: var(--color-text-2); } b { font-variant-numeric: tabular-nums; } small { color: var(--color-text-3); } }
    .bar { position: relative; height: 8px; border-radius: 999px; background: var(--color-surface-2); border: 1px solid var(--color-line); overflow: visible;
      i { display: block; height: 100%; border-radius: 999px; background: var(--accent, var(--color-primary)); max-width: 100%; }
      em { position: absolute; top: -3px; bottom: -3px; width: 2px; background: var(--color-text-2); border-radius: 2px; } }
  `]
})
export class CxProgressComponent { label = input(''); value = input(0); of = input(0); target = input(60);
  pct = computed(() => this.of() ? Math.round(100 * this.value() / this.of()) : 0); }

/** What one click does about a gap, by its kind. */
export function gapAction(g: CortexApiGap): { label: string; icon: string; url: string; query?: Record<string, string> } {
  const on = g.on ?? '';
  const flowId = /^flow:(\d+)/.exec(on)?.[1];
  switch (g.kind) {
    case 'no_events': return flowId ? { label: 'Open the flow', icon: 'account_tree', url: '/flows', query: { flow: flowId } } : { label: 'Open Flows', icon: 'account_tree', url: '/flows' };
    case 'uncaptured': return { label: 'Map their work', icon: 'add_task', url: '/flows', query: { newHuman: g.onLabel ?? '' } };
    case 'no_owner': return { label: 'Assign owner', icon: 'person_add', url: '/settings/users' };
    case 'data_quality': return { label: 'Fix data', icon: 'build', url: '/settings/users' };
    case 'recording_health': return { label: 'Fix the recording', icon: 'videocam', url: '/flows', query: { tab: 'ai' } };
    case 'overdue': return { label: 'Review it', icon: 'rate_review', url: '/cortex/lists' };
    case 'not_built': return { label: 'See where it breaks', icon: 'hub', url: '/cortex/map', query: { focus: on } };
    default: return { label: 'See on the map', icon: 'hub', url: '/cortex/map', query: on ? { focus: on } : {} };
  }
}

/** Plain titles for gap kinds (the gap's own label is the title). */
const GAP_KIND: Record<string, string> = {
  not_built: 'Hand-off not built', no_events: 'Flow never run', uncaptured: 'Work not captured', no_owner: 'No owner',
  data_quality: 'Data to tidy', slow: 'Slow step', overdue: 'Review overdue', recording_health: 'Recorded task may break',
};

/** "Sales (21 of 41 holders)" → "Sales · 21 of 41 people involved". */
export function ownerText(o: string | null | undefined): string {
  if (!o) return '';
  const m = /^(.*?)\s*\((\d+) of (\d+) holders\)$/.exec(o);
  return m ? `${m[1]} · ${m[2]} of ${m[3]} people involved` : o;
}

/** Red only for gaps that block money or deliveries; grey for flows that never ran; amber for the rest. */
export function gapSeverity(g: CortexApiGap): 'red' | 'amber' | 'grey' {
  if (g.kind === 'no_events') return 'grey';
  const money = /finance|books|logistics|sales|debtor|creditor|invoice|pod|deliver|payment/i;
  if (g.kind === 'not_built' && (money.test(g.on ?? '') || money.test(g.label))) return 'red';
  return 'amber';
}

/** One compact row: title, owner and one action; the longer explanation sits behind "?". */
@Component({
  selector: 'app-cx-gap',
  standalone: true,
  imports: [MatIconModule, MatTooltipModule, CxDefineComponent],
  template: `
    <div class="row" [attr.data-sev]="sev()">
      <div class="t">
        <b [matTooltip]="gap().label">{{ gap().label }}</b>
        <small><span class="kind">{{ kind() }}</span> · @if (gap().owner) { Owner: {{ owner() }} } @else { <span class="none">No owner yet</span> }</small>
      </div>
      @if (gap().detail) { <app-cx-define [term]="kind()" [text]="gap().detail!"></app-cx-define> }
      <button type="button" (click)="act()">{{ action().label }}</button>
    </div>
  `,
  styles: [`
    :host { display: block; }
    .row { display: flex; align-items: center; gap: 8px; padding: 8px 10px; border-radius: 10px; background: var(--color-surface); border: 1px solid var(--color-line); border-left: 3px solid #f59e0b; }
    .row[data-sev="red"] { border-left-color: #dc2626; } .row[data-sev="grey"] { border-left-color: #cbd5e1; }
    .t { flex: 1; min-width: 0; display: grid; gap: 1px;
      b { font-size: 13.5px; font-weight: 600; overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
      small { font-size: var(--text-xs); color: var(--color-text-3); overflow: hidden; text-overflow: ellipsis; white-space: nowrap; } }
    .row[data-sev="red"] .kind { color: #b91c1c; } .row[data-sev="amber"] .kind { color: #b45309; }
    .none { color: #b45309; }
    button { flex: none; height: 30px; padding: 0 12px; border-radius: 8px; border: 1px solid var(--color-line); background: var(--color-surface); font: inherit; font-size: var(--text-xs); font-weight: 600; color: var(--color-text); cursor: pointer; white-space: nowrap;
      &:hover { border-color: var(--color-primary); color: var(--color-primary); } }
  `]
})
export class CxGapCardComponent {
  private router = inject(Router);
  gap = input.required<CortexApiGap>();
  kind = computed(() => GAP_KIND[this.gap().kind] ?? 'Gap');
  sev = computed(() => gapSeverity(this.gap()));
  owner = computed(() => ownerText(this.gap().owner));
  action = computed(() => gapAction(this.gap()));
  act() { const a = this.action(); this.router.navigate([a.url], { queryParams: a.query ?? {} }); }
}
