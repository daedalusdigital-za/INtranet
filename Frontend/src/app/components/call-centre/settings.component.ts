import { Component, EventEmitter, Input, OnInit, Output, inject, signal } from '@angular/core';
import { CommonModule } from '@angular/common';
import { FormsModule } from '@angular/forms';
import { MatIconModule } from '@angular/material/icon';
import { MatButtonModule } from '@angular/material/button';
import { MatCheckboxModule } from '@angular/material/checkbox';
import { MatTooltipModule } from '@angular/material/tooltip';
import { MatSnackBar } from '@angular/material/snack-bar';
import { CallCentreService, CcAgent, CcCandidate, CcMe, CcSettings, WaStatus, CC_COMPANIES, CC_PROVINCES, rands, errText } from '../../services/call-centre.service';

interface AgentForm { userId: number; name: string; companies: string[]; provinces: string[]; target: number; isSupervisor: boolean; erpRepCode: string; }

/** Who the agents are (companies, provinces, monthly target), the slow-mover thresholds, and the WhatsApp set-up checklist. */
@Component({
  selector: 'app-cc-settings',
  standalone: true,
  imports: [CommonModule, FormsModule, MatIconModule, MatButtonModule, MatCheckboxModule, MatTooltipModule],
  styleUrls: ['./cc-shared.scss'],
  template: `
    <div class="cc-grid">
      <div class="cc-card">
        <h3><mat-icon>support_agent</mat-icon>Agents <span class="cc-count">
          <select class="cc-select" [(ngModel)]="addId" aria-label="Add agent">
            <option [ngValue]="null">Add someone…</option>
            @for (c of candidates(); track c.userId) { <option [ngValue]="c.userId">{{ c.name }}{{ c.department ? ' · ' + c.department : '' }}</option> }
          </select>
          <button mat-stroked-button (click)="startAdd()" [disabled]="!addId">Add</button></span></h3>

        @if (form(); as f) {
          <div class="edit">
            <strong>{{ f.name }}</strong>
            <div class="cc-field">Sells for
              <div class="cc-row">@for (c of companies; track c) { <mat-checkbox [checked]="f.companies.includes(c)" (change)="toggle(f.companies, c)">{{ c }}</mat-checkbox> }</div></div>
            <div class="cc-field">Provinces (leave empty for all)
              <div class="cc-row">@for (p of provinces; track p) { <mat-checkbox [checked]="f.provinces.includes(p)" (change)="toggle(f.provinces, p)">{{ p }}</mat-checkbox> }</div></div>
            <div class="cc-row">
              <label class="cc-field">Monthly private-sales target (R)<input class="cc-input" type="number" min="0" step="1000" [(ngModel)]="f.target" /></label>
              <label class="cc-field">ERP sales-rep code<input class="cc-input" [(ngModel)]="f.erpRepCode" placeholder="optional" /></label>
              @if (me.isAdmin) { <mat-checkbox [(ngModel)]="f.isSupervisor">Supervisor (sees and approves for the team)</mat-checkbox> }
            </div>
            <div class="cc-row"><span class="cc-spacer"></span><button mat-button (click)="form.set(null)">Cancel</button>
              <button mat-flat-button color="primary" (click)="saveAgent()" [disabled]="busy()">Save</button></div>
          </div>
        }

        @if (!agents().length) { <div class="cc-empty"><mat-icon>group_add</mat-icon>No agents yet. Add the people who make the calls.</div> }
        @else {
          <table class="app-table cc-table">
            <thead><tr><th>Agent</th><th>Companies</th><th>Provinces</th><th class="num">Target</th><th>Extension</th><th>Clock device</th><th></th></tr></thead>
            <tbody>
              @for (a of agents(); track a.userId) {
                <tr [class.inactive]="!a.isActive">
                  <td><strong>{{ a.name }}</strong> @if (a.isSupervisor) { <span class="cc-pill info">supervisor</span> } @if (!a.isActive) { <span class="cc-pill">removed</span> }<small>{{ a.email }}</small></td>
                  <td>{{ a.companies.join(', ') || '—' }}</td>
                  <td>{{ a.provinces.join(', ') || 'All' }}</td>
                  <td class="num">{{ rands(a.target) }}</td>
                  <td>@if (a.extensions.length) { {{ a.extensions.join(', ') }} } @else { <span class="cc-pill warn" matTooltip="Link an extension in the phone system settings, or calls won't be counted">none</span> }</td>
                  <td>@if (a.clockLinked) { <span class="cc-pill ok">linked</span> } @else { <span class="cc-pill warn" matTooltip="Set the clock device ID on their employee record">not linked</span> }</td>
                  <td class="acts">
                    <button mat-icon-button (click)="edit(a)" matTooltip="Edit"><mat-icon>edit</mat-icon></button>
                    @if (me.isAdmin && a.isActive) { <button mat-icon-button (click)="remove(a)" matTooltip="Remove from the call centre"><mat-icon>person_remove</mat-icon></button> }
                  </td>
                </tr>
              }
            </tbody>
          </table>
        }
      </div>

      <div class="two">
        <div class="cc-card">
          <h3><mat-icon>tune</mat-icon>Rules</h3>
          @if (settings(); as s) {
            <div class="cc-grid">
              <label class="cc-field">Slow mover: government hasn't ordered it in (days)<input class="cc-input" type="number" min="7" max="730" [(ngModel)]="s.slowWindowDays" [disabled]="!me.isAdmin" /></label>
              <label class="cc-field">…or stock covers more than (months of sales)<input class="cc-input" type="number" min="1" max="120" [(ngModel)]="s.slowCoverMonths" [disabled]="!me.isAdmin" /></label>
              <label class="cc-field">Late if clocked in after<input class="cc-input" type="time" [(ngModel)]="s.lateAfter" [disabled]="!me.isAdmin" /></label>
              @if (me.isAdmin) { <div class="cc-row"><span class="cc-spacer"></span><button mat-flat-button color="primary" (click)="saveSettings()" [disabled]="busy()">Save rules</button></div> }
              @else { <div class="cc-muted">Only the admin can change these.</div> }
            </div>
          }
        </div>

        <div class="cc-card">
          <h3><mat-icon>chat</mat-icon>WhatsApp shared number
            @if (wa(); as w) { <span class="cc-count"><span class="cc-pill" [class.ok]="w.configured" [class.warn]="!w.configured">{{ w.configured ? 'connected' : 'not set up' }}</span></span> }</h3>
          <ol class="steps">
            <li [class.done]="has('Phone number ID')">A WhatsApp Business number on Meta's Cloud API, and its <strong>Phone number ID</strong></li>
            <li [class.done]="has('WhatsApp Business Account ID')">The <strong>WhatsApp Business Account ID</strong></li>
            <li [class.done]="has('Permanent access token')">A <strong>permanent access token</strong> (a system user with whatsapp_business_messaging)</li>
            <li [class.done]="has('App secret')">The Meta app's <strong>App secret</strong> (to check that webhooks really come from Meta)</li>
            <li [class.done]="has('Webhook verify token')">A <strong>verify token</strong>: any phrase you choose, typed in both places</li>
            <li>In Meta's dashboard: webhook URL <code>{{ webhookUrl() }}</code>, subscribe to <em>messages</em></li>
          </ol>
          <p class="cc-muted">Fill items 1–5 in <strong>Admin settings › Integrations › WhatsApp</strong>. Templates for messaging people first are made and approved in Meta's WhatsApp Manager.</p>
        </div>
      </div>
    </div>
  `,
  styles: [`
    .two { display: grid; grid-template-columns: 1fr 1fr; gap: 16px; }
    .edit { border: 1px solid var(--color-primary); border-radius: var(--radius-md); padding: 12px; display: grid; gap: 10px; margin-bottom: 12px; background: var(--color-primary-soft); }
    tr.inactive td { opacity: .55; }
    .acts { white-space: nowrap; text-align: right; }
    .steps { margin: 0; padding-left: 20px; display: grid; gap: 6px; }
    .steps li.done { color: var(--color-ok); }
    .steps li.done::marker { content: '✓  '; }
    code { background: var(--color-surface-2); padding: 2px 6px; border-radius: 4px; word-break: break-all; }
    @media (max-width: 1000px) { .two { grid-template-columns: 1fr; } }
  `],
})
export class SettingsComponent implements OnInit {
  @Input({ required: true }) me!: CcMe;
  @Output() agentsChanged = new EventEmitter<void>();

  private api = inject(CallCentreService);
  private snack = inject(MatSnackBar);
  readonly rands = rands; readonly companies = CC_COMPANIES; readonly provinces = CC_PROVINCES;
  agents = signal<CcAgent[]>([]);
  candidates = signal<CcCandidate[]>([]);
  settings = signal<CcSettings | null>(null);
  wa = signal<WaStatus | null>(null);
  form = signal<AgentForm | null>(null);
  busy = signal(false);
  addId: number | null = null;

  ngOnInit(): void {
    this.load();
    this.api.settings().subscribe({ next: s => this.settings.set({ ...s, lateAfter: (s.lateAfter ?? '08:00').slice(0, 5) }), error: () => {} });
    this.api.waStatus().subscribe({ next: w => this.wa.set(w), error: () => {} });
  }
  private fail = (e: any) => { this.busy.set(false); this.snack.open(errText(e), 'OK', { duration: 5000 }); };

  load(): void {
    this.api.agents().subscribe({ next: a => this.agents.set(a), error: this.fail });
    this.api.candidates().subscribe({ next: c => this.candidates.set(c), error: () => {} });
  }

  webhookUrl(): string { return location.origin + (this.wa()?.webhookPath ?? '/api/whatsapp/webhook'); }
  has(item: string): boolean { const w = this.wa(); return !!w && !w.missing.includes(item); }

  toggle(list: string[], v: string): void { const i = list.indexOf(v); if (i >= 0) list.splice(i, 1); else list.push(v); }

  startAdd(): void {
    const c = this.candidates().find(x => x.userId === this.addId); if (!c) return;
    this.form.set({ userId: c.userId, name: c.name, companies: [...this.me.companies.slice(0, 1)], provinces: [], target: 0, isSupervisor: false, erpRepCode: '' });
    this.addId = null;
  }
  edit(a: CcAgent): void {
    this.form.set({ userId: a.userId, name: a.name, companies: [...a.companies], provinces: [...a.provinces], target: a.target, isSupervisor: a.isSupervisor, erpRepCode: a.erpRepCode ?? '' });
  }
  saveAgent(): void {
    const f = this.form()!; this.busy.set(true);
    this.api.saveAgent(f.userId, { companies: f.companies, provinces: f.provinces, target: Number(f.target) || 0, isSupervisor: f.isSupervisor, erpRepCode: f.erpRepCode.trim() || null }).subscribe({
      next: () => { this.busy.set(false); this.form.set(null); this.load(); this.agentsChanged.emit(); this.snack.open('Saved.', '', { duration: 1500 }); },
      error: this.fail,
    });
  }
  remove(a: CcAgent): void {
    if (!confirm(`Remove ${a.name} from the call centre? Their clients stay; reassign them from the Clients tab.`)) return;
    this.api.removeAgent(a.userId).subscribe({ next: () => { this.load(); this.agentsChanged.emit(); }, error: this.fail });
  }
  saveSettings(): void {
    this.busy.set(true);
    this.api.saveSettings(this.settings()!).subscribe({ next: () => { this.busy.set(false); this.snack.open('Rules saved.', '', { duration: 1500 }); }, error: this.fail });
  }
}
