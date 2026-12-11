import { Component } from '@angular/core';
import { WellyInboxComponent } from '../welly-inbox/welly-inbox.component';

/** Cortex › Findings: what Welly's AI workers found (the Welly inbox, inside Cortex). */
@Component({
  selector: 'app-cortex-findings',
  standalone: true,
  imports: [WellyInboxComponent],
  template: `<app-welly-inbox [embedded]="true"></app-welly-inbox>`
})
export class CortexFindingsComponent {}
