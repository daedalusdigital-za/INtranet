import { Component } from '@angular/core';
import { SystemMapPanelComponent } from '../flows/system-map-panel.component';

/** Cortex › System map: every page and button, search, Show me, and fixed-name progress. */
@Component({
  selector: 'app-cortex-system-map',
  standalone: true,
  imports: [SystemMapPanelComponent],
  template: `<app-system-map-panel></app-system-map-panel>`,
  styles: [`:host { display: block; padding-top: 16px; }`]
})
export class CortexSystemMapComponent {}
