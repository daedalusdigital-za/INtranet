import { companyLogo } from '../../core/company-logos';
import { Component, EventEmitter, Input, OnChanges, OnInit, Output, computed, inject, signal } from '@angular/core';
import { CommonModule } from '@angular/common';
import { FormsModule } from '@angular/forms';
import { ActivatedRoute, Router } from '@angular/router';
import { MatIconModule } from '@angular/material/icon';
import { MatButtonModule } from '@angular/material/button';
import { MatButtonToggleModule } from '@angular/material/button-toggle';
import { MatTooltipModule } from '@angular/material/tooltip';
import { MatProgressSpinnerModule } from '@angular/material/progress-spinner';
import { MatSnackBar } from '@angular/material/snack-bar';
import { Subject, debounceTime } from 'rxjs';
import {
  CallCentreService, CallCentreFilters, CcAgent, CcClient, CcErpSuggestion, CcMe, CcPendingCode, CC_STATUSES, CC_STATUS_LABEL, rands, errText,
} from '../../services/call-centre.service';
import { ClientPanelComponent } from './client-panel.component';

/** The agent's own clients (cold-calling list and customers), as a table or a pipeline board. */
@Component({
  selector: 'app-cc-clients',
  standalone: true,
  imports: [CommonModule, FormsModule, MatIconModule, MatButtonModule, MatButtonToggleModule, MatTooltipModule, MatProgressSpinnerModule, ClientPanelComponent],
  styleUrls: ['./cc-shared.scss'],
  template: `
    @if (pending().length) {
      <div class="cc-card banner warn">
        <h3><mat-icon>approval</mat-icon>Links waiting for you <span class="cc-count">these buyers already order privately; approving gives the agent the credit from today</span></h3>
        @for (p of pending(); track p.id) {
          <div class="cc-row line">
            <strong>{{ p.clientName }}</strong>
            <span class="cc-pill">{{ p.company }} {{ p.erpCode }}</span>
            <span class="cc-muted">{{ p.erpName }} · {{ rands(p.last12Months) }} in 12 months · asked by {{ p.requestedBy }}</span>
            <span class="cc-spacer"></span>
            <button mat-stroked-button (click)="decide(p, false)">Reject</button>
            <button mat-flat-button color="primary" (click)="decide(p, true)">Approve</button>
          </div>
        }
      </div>
    }
    @if (suggestions().length) {
      <div class="cc-card banner">
        <h3><mat-icon>auto_awesome</mat-icon>Looks like these clients are already buying <span class="cc-count">matched on phone, email or name in the invoice uploads</span></h3>
        @for (s of suggestions().slice(0, showAllSuggestions() ? 50 : 3); track s.clientId + s.erpCode) {
          <div class="cc-row line">
            <strong>{{ s.clientName }}</strong> <mat-icon inline>arrow_forward</mat-icon>
            <span class="cc-pill">{{ s.company }} {{ s.erpCode }}</span>
            <span class="cc-muted">{{ s.erpName }} · {{ rands(s.net90) }} in 90 days · {{ s.why }}</span>
            <span class="cc-spacer"></span>
            <button mat-stroked-button (click)="link(s)">Link</button>
          </div>
        }
        @if (suggestions().length > 3 && !showAllSuggestions()) { <button class="cc-link" (click)="showAllSuggestions.set(true)">Show all {{ suggestions().length }}</button> }
      </div>
    }

    <div class="cc-toolbar">
      <input class="cc-input search" [(ngModel)]="q" (ngModelChange)="search$.next()" placeholder="Search name, number, town, ERP code…" aria-label="Search" />
      <select class="cc-select" [(ngModel)]="status" (ngModelChange)="load()" aria-label="Status">
        <option value="">All statuses</option>
        @for (s of statuses; track s) { <option [value]="s">{{ label[s] }}</option> }
      </select>
      <mat-button-toggle-group [value]="view()" (change)="view.set($event.value)" aria-label="View">
        <mat-button-toggle value="table"><mat-icon>table_rows</mat-icon></mat-button-toggle>
        <mat-button-toggle value="board"><mat-icon>view_kanban</mat-icon></mat-button-toggle>
      </mat-button-toggle-group>
      <span class="cc-spacer"></span>
      <span class="cc-muted">{{ rows().length }} clients</span>
      <input #file type="file" accept=".xlsx,.csv" hidden (change)="importFile($any($event.target).files?.[0]); file.value = ''" />
      <button mat-stroked-button (click)="file.click()" [disabled]="importing()" matTooltip="Excel or CSV with columns like Name, Contact, Phone, Mobile, Email, Town, Province"><mat-icon>upload_file</mat-icon>Import</button>
      <button mat-flat-button color="primary" (click)="openNew()"><mat-icon>person_add</mat-icon>New lead</button>
    </div>

    <div class="wrap" [class.with-panel]="panelOpen()">
      <div class="list">
        @if (loading() && !rows().length) { <div class="cc-loading"><mat-spinner diameter="32"></mat-spinner></div> }
        @else if (!rows().length) { <div class="cc-card cc-empty"><mat-icon>contacts</mat-icon>No clients yet. Add a lead or import a list to start calling.</div> }
        @else if (view() === 'table') {
          <div class="cc-card cc-scroll" style="padding:0">
            <table class="app-table cc-table">
              <thead><tr><th>Client</th><th>Status</th><th>Where</th>@if (me.isSupervisor) { <th>Agent</th> }<th class="num">Sales this month</th><th>Next follow-up</th><th>Last contact</th></tr></thead>
              <tbody>
                @for (c of rows(); track c.id) {
                  <tr class="clickable" [class.sel]="c.id === selectedId()" (click)="open(c.id)">
                    <td><strong>{{ c.name }}</strong><small>{{ c.contactPerson }} {{ c.mobile || c.phone }}
                      @for (k of c.codes; track k.id) { <span class="cc-pill" [class.warn]="k.status === 'Pending'">{{ k.erpCode }}</span> }</small></td>
                    <td><span class="cc-pill st-{{ c.status }}">{{ label[c.status] || c.status }}</span></td>
                    <td>{{ c.town }}<small>{{ c.province }} @if (c.company) { · <span class="cc-co"><img [src]="logo(c.company)" class="cc-logo" [alt]="c.company" />{{ c.company }}</span> }</small></td>
                    @if (me.isSupervisor) { <td>{{ c.ownerName }}</td> }
                    <td class="num">{{ c.salesThisMonth ? rands(c.salesThisMonth) : '' }}</td>
                    <td>@if (c.nextFollowUp) { <span [class.overdue]="isPast(c.nextFollowUp)">{{ c.nextFollowUp | date:'d MMM HH:mm' }}</span> }</td>
                    <td>{{ c.lastContactAt ? (c.lastContactAt | date:'d MMM') : 'never' }}</td>
                  </tr>
                }
              </tbody>
            </table>
          </div>
        } @else {
          <div class="board">
            @for (s of statuses; track s) {
              <div class="col">
                <div class="col-h"><span class="cc-pill st-{{ s }}">{{ label[s] }}</span><span class="cc-muted">{{ byStatus()[s]?.length ?? 0 }}</span></div>
                @for (c of byStatus()[s] ?? []; track c.id) {
                  <button class="card" [class.sel]="c.id === selectedId()" (click)="open(c.id)">
                    <strong>{{ c.name }}</strong>
                    <span class="cc-muted">{{ c.town || c.province }}</span>
                    @if (c.nextFollowUp) { <span class="cc-muted" [class.overdue]="isPast(c.nextFollowUp)"><mat-icon inline>event</mat-icon> {{ c.nextFollowUp | date:'d MMM' }}</span> }
                    @if (c.salesThisMonth) { <span class="cc-pill ok">{{ rands(c.salesThisMonth) }}</span> }
                  </button>
                }
              </div>
            }
          </div>
        }
      </div>
      @if (panelOpen()) {
        <aside class="cc-card side">
          <app-cc-client-panel [clientId]="selectedId()" [me]="me" [agents]="agents" [prefillPhone]="prefillPhone"
            (closed)="close()" (changed)="onChanged($event)" (whatsapp)="openWhatsApp($event)"></app-cc-client-panel>
        </aside>
      }
    </div>
  `,
  styles: [`
    .banner { margin-bottom: 12px; display: grid; gap: 6px; }
    .banner.warn { border-color: var(--color-warn); }
    .banner h3 { margin-bottom: 4px; }
    .line { padding: 4px 0; }
    .wrap { display: grid; grid-template-columns: 1fr; gap: 16px; align-items: start; }
    .wrap.with-panel { grid-template-columns: minmax(0, 1fr) minmax(360px, 440px); }
    .side { position: sticky; top: 76px; max-height: calc(100vh - 100px); overflow-y: auto; }
    .overdue { color: var(--color-danger); font-weight: 700; }
    .board { display: grid; grid-template-columns: repeat(6, minmax(170px, 1fr)); gap: 10px; overflow-x: auto; }
    .col { background: var(--color-surface-2); border-radius: var(--radius-md); padding: 8px; display: grid; gap: 6px; align-content: start; min-height: 200px; }
    .col-h { display: flex; justify-content: space-between; align-items: center; padding: 2px 4px 6px; }
    .card { display: grid; gap: 3px; text-align: left; background: var(--color-surface); border: 0; box-shadow: var(--shadow-card); border-radius: var(--radius-md);
            padding: 8px 10px; cursor: pointer; font: inherit; color: var(--color-text); }
    .card:hover, .card.sel { border-color: var(--color-primary); }
    @media (max-width: 1100px) { .wrap.with-panel { grid-template-columns: 1fr; } .side { position: static; max-height: none; } }
  `],
})
export class ClientsComponent implements OnInit, OnChanges {
  logo(c: string): string { return companyLogo(c); }
  @Input({ required: true }) me!: CcMe;
  @Input() filters: CallCentreFilters = {};
  @Input() agents: CcAgent[] = [];
  @Output() goTab = new EventEmitter<string>();

  private api = inject(CallCentreService);
  private snack = inject(MatSnackBar);
  private route = inject(ActivatedRoute);
  private router = inject(Router);
  readonly rands = rands; readonly statuses = CC_STATUSES; readonly label = CC_STATUS_LABEL;

  rows = signal<CcClient[]>([]);
  pending = signal<CcPendingCode[]>([]);
  suggestions = signal<CcErpSuggestion[]>([]);
  showAllSuggestions = signal(false);
  loading = signal(false); importing = signal(false);
  view = signal<'table' | 'board'>('table');
  selectedId = signal<number | null>(null);
  panelOpen = signal(false);
  q = ''; status = ''; prefillPhone: string | null = null;
  search$ = new Subject<void>();

  byStatus = computed(() => {
    const m: Partial<Record<string, CcClient[]>> = {};
    for (const c of this.rows()) (m[c.status] ??= []).push(c);
    return m;
  });

  ngOnInit(): void {
    this.search$.pipe(debounceTime(300)).subscribe(() => this.load());
    const id = Number(this.route.snapshot.queryParamMap.get('client'));
    const phone = this.route.snapshot.queryParamMap.get('newPhone');
    if (id) this.open(id);
    else if (phone) { this.prefillPhone = phone; this.openNew(); }
  }
  ngOnChanges(): void { this.load(); this.loadBanners(); }

  load(): void {
    this.loading.set(true);
    this.api.clients({ ...this.filters, q: this.q.trim() || undefined, status: this.status || undefined }).subscribe({
      next: r => { this.rows.set(r); this.loading.set(false); },
      error: e => { this.loading.set(false); this.snack.open(errText(e), 'OK', { duration: 5000 }); },
    });
  }
  loadBanners(): void {
    if (this.me.isSupervisor) this.api.pendingCodes().subscribe({ next: p => this.pending.set(p), error: () => {} });
    this.api.erpSuggestions(this.filters.agentId).subscribe({ next: s => this.suggestions.set(s), error: () => {} });
  }

  isPast(d: string): boolean { return new Date(d).getTime() < Date.now(); }

  open(id: number): void { this.selectedId.set(id); this.panelOpen.set(true); this.setUrl(id); }
  openNew(): void { this.selectedId.set(null); this.panelOpen.set(true); this.setUrl(null); }
  close(): void { this.panelOpen.set(false); this.selectedId.set(null); this.prefillPhone = null; this.setUrl(null); }
  private setUrl(id: number | null): void {
    this.router.navigate([], { relativeTo: this.route.firstChild ?? this.route, queryParams: { client: id, newPhone: null }, queryParamsHandling: 'merge', replaceUrl: true });
  }

  onChanged(id: number): void {
    this.prefillPhone = null;
    if (this.selectedId() !== id) this.open(id);
    this.load(); this.loadBanners();
  }

  openWhatsApp(number: string): void {
    this.router.navigate(['/call-centre', 'comms'], { queryParams: { sub: 'whatsapp', waq: number.replace(/\D/g, '').replace(/^0/, '27'), client: null }, queryParamsHandling: 'merge' });
  }

  decide(p: CcPendingCode, approve: boolean): void {
    this.api.decideCode(p.id, approve).subscribe({
      next: () => { this.snack.open(approve ? 'Approved. Credit counts from today.' : 'Rejected.', '', { duration: 2500 }); this.loadBanners(); this.load(); },
      error: e => this.snack.open(errText(e), 'OK', { duration: 5000 }),
    });
  }

  link(s: CcErpSuggestion): void {
    this.api.addCode(s.clientId, s.company, s.erpCode).subscribe({
      next: r => { this.snack.open(r.status === 'Pending' ? 'Sent to a supervisor to approve.' : 'Linked.', '', { duration: 3000 }); this.loadBanners(); this.load(); },
      error: e => this.snack.open(errText(e), 'OK', { duration: 6000 }),
    });
  }

  importFile(f: File | undefined): void {
    if (!f) return;
    this.importing.set(true);
    this.api.importClients(f, this.filters.agentId).subscribe({
      next: r => {
        this.importing.set(false); this.load();
        this.snack.open(`Added ${r.added}.` + (r.skipped ? ` Skipped ${r.skipped} (already on the list or no name).` : ''), 'OK', { duration: 6000 });
      },
      error: e => { this.importing.set(false); this.snack.open(errText(e), 'OK', { duration: 6000 }); },
    });
  }
}
