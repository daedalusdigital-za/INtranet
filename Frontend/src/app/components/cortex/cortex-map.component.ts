import { Component, OnInit, computed, inject } from '@angular/core';
import { ActivatedRoute, Router } from '@angular/router';
import { toSignal } from '@angular/core/rxjs-interop';
import { map } from 'rxjs';
import { SkeletonRowsComponent } from '../../ui/skeleton-rows/skeleton-rows.component';
import { FlowCortexComponent } from '../flows/flow-cortex.component';
import { FlowDefinition } from '../../services/flows.service';
import { CortexDataService } from './cortex-data.service';
import { CortexLiveComponent, webglAvailable } from './cortex-live.component';

/** Actions on the map that belong to Flows open Flows at the right place (Flows reads these deep links). */
abstract class CortexFlowsLinks {
  protected router = inject(Router);
  protected data = inject(CortexDataService);
  viewFlow(f: FlowDefinition) { this.router.navigate(['/flows'], { queryParams: { flow: f.id } }); }
  startFlow(f: FlowDefinition) { this.router.navigate(['/flows'], { queryParams: { start: f.id } }); }
  useTemplate(f: FlowDefinition) { this.router.navigate(['/flows'], { queryParams: { template: f.id } }); }
  newHuman(e: { dept: string | null; owner: { employeeId: string; name: string } | null }) {
    this.router.navigate(['/flows'], { queryParams: { newHuman: e.dept ?? '', owner: e.owner?.employeeId ?? null } });
  }
  openHuman(e: { dept: string; personKey: string | null }) { this.router.navigate(['/flows'], { queryParams: { human: e.dept, person: e.personKey } }); }
  design() { this.router.navigate(['/flows'], { queryParams: { design: 1 } }); }
}

/**
 * Cortex › Map: Cortex Live (the 3D view) by default; ?view=flat, or a browser without WebGL, shows the flat map.
 * The flat map: Brain as an optional overview, filters in one line, and a side panel
 * that opens with the selection. ?focus=logistics opens on a module; ?process=invoice follows a process.
 */
@Component({
  selector: 'app-cortex-map',
  standalone: true,
  imports: [FlowCortexComponent, SkeletonRowsComponent, CortexLiveComponent],
  template: `
    @if (live()) {
      <app-cortex-live></app-cortex-live>
    } @else if (data.flowsLoaded()) {
      @if (webgl) { <div class="to-live"><button type="button" class="live-btn" (click)="toLive()">Open Cortex Live (3D)</button></div> }
      <app-flow-cortex layout="map" [flows]="data.flows()" [templates]="data.templates()" [catalog]="data.catalog()" [stats]="data.stats()"
        [isDesigner]="data.catalog()?.isDesigner ?? false" [initialFocus]="focus()" [initialStream]="process()"
        (viewFlow)="viewFlow($event)" (startFlow)="startFlow($event)" (useTemplate)="useTemplate($event)" (newHumanFlow)="newHuman($event)"
        (openHuman)="openHuman($event)" (designFlow)="design()" (flowsChanged)="data.ensureFlows(true)"></app-flow-cortex>
    } @else {
      <app-skeleton-rows [rows]="8" [avatar]="false"></app-skeleton-rows>
    }
  `,
  styles: [`:host { display: block; padding-top: 14px; }
    .to-live { display: flex; justify-content: flex-end; margin-bottom: 8px; }
    .live-btn { font: 700 13px Manrope, sans-serif; padding: 6px 14px; border-radius: 10px; border: 1px solid var(--border, #cbd5e1); background: none; color: inherit; cursor: pointer; }
    .live-btn:focus-visible { outline: 2px solid var(--primary, #2563eb); outline-offset: 2px; }`]
})
export class CortexMapComponent extends CortexFlowsLinks implements OnInit {
  private route = inject(ActivatedRoute);
  readonly webgl = webglAvailable();
  focus = toSignal(this.route.queryParamMap.pipe(map(p => p.get('focus'))), { initialValue: null });
  process = toSignal(this.route.queryParamMap.pipe(map(p => p.get('process'))), { initialValue: null });
  private view = toSignal(this.route.queryParamMap.pipe(map(p => p.get('view'))), { initialValue: null });
  /** Deep links to the flat map (?focus=, ?process=) keep opening it; everything else opens Cortex Live. */
  live = computed(() => this.webgl && this.view() !== 'flat' && !this.focus() && !this.process());
  ngOnInit() { this.data.ensureFlows(); }
  toLive() { this.router.navigate(['/cortex/map']); }
}

/** Cortex › Work lists: gaps, hand-offs, Welly's guesses, blank knowledge and the change log, until Phases 2–3 give them pages. */
@Component({
  selector: 'app-cortex-lists',
  standalone: true,
  imports: [FlowCortexComponent, SkeletonRowsComponent],
  template: `
    @if (data.flowsLoaded()) {
      <app-flow-cortex layout="work" [flows]="data.flows()" [templates]="data.templates()" [catalog]="data.catalog()" [stats]="data.stats()"
        [isDesigner]="data.catalog()?.isDesigner ?? false"
        (viewFlow)="viewFlow($event)" (startFlow)="startFlow($event)" (useTemplate)="useTemplate($event)" (newHumanFlow)="newHuman($event)"
        (openHuman)="openHuman($event)" (designFlow)="design()" (flowsChanged)="data.ensureFlows(true)"></app-flow-cortex>
    } @else {
      <app-skeleton-rows [rows]="8" [avatar]="false"></app-skeleton-rows>
    }
  `,
  styles: [`:host { display: block; padding-top: 14px; }`]
})
export class CortexListsComponent extends CortexFlowsLinks implements OnInit {
  ngOnInit() { this.data.ensureFlows(); }
}
