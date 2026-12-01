import { Component, OnInit, computed, inject, signal } from '@angular/core';
import { CommonModule } from '@angular/common';
import { FormsModule } from '@angular/forms';
import { HttpClient } from '@angular/common/http';
import { MatButtonModule } from '@angular/material/button';
import { MatIconModule } from '@angular/material/icon';
import { MatFormFieldModule } from '@angular/material/form-field';
import { MatInputModule } from '@angular/material/input';
import { MatSelectModule } from '@angular/material/select';
import { MatCheckboxModule } from '@angular/material/checkbox';
import { MatTooltipModule } from '@angular/material/tooltip';
import { MatProgressSpinnerModule } from '@angular/material/progress-spinner';
import { environment } from '../../../../environments/environment';
import { ToastService } from '../../../ui/toast.service';

interface FrameworkOption { id: string; label: string; factor: number; note: string; }
interface AppKindOption { kind: 'web' | 'mobile' | 'desktop'; label: string; icon: string; frameworks: FrameworkOption[]; }
interface Options { apps: AppKindOption[]; rateLow: number; rateHigh: number; }

interface CostLine { workstream: string; hours: number; low: number; high: number; basis: string; }
interface OngoingCost { item: string; frequency: string; low: number; high: number; basis: string; }
interface Phase { phase: number; name: string; startWeek: number; endWeek: number; weeks: number; deliverables: string[]; exitGate: string; }
interface Area { title: string; points: string[]; }
interface Risk { title: string; detail?: string; mitigation?: string; }

export interface ProjectCheckerResult {
  projectName: string;
  client?: string;
  summary: string;
  provider: 'claude' | 'local-llm' | 'rules';
  fileName: string;
  documentStats: { words: number; headings: number; tables: number; characters: number };
  apps: { kind: string; label: string; frameworkId: string; framework: string; factor: number }[];
  assumptions: { rateLow: number; rateHigh: number; rateBlended: number; vat: string; productiveHoursPerWeek: number; teamSize: number; teamNote: string; contingencyPct: number; scopePoints: number };
  scope: {
    modules: { name: string; description?: string; complexity: string }[];
    integrations: { name: string; description?: string }[];
    compliance: string[];
    estimatedUsers?: number | null;
    sites?: number | null;
    offlineRequired: boolean;
    dataMigration: boolean;
    hardwareRequired: boolean;
  };
  architecture: Area[];
  phases: Phase[];
  totalWeeks: number;
  costLines: CostLine[];
  totals: { hours: number; low: number; high: number; mid: number; contingencyPct: number; contingencyLow: number; contingencyHigh: number; teamSize: number; weeks: number; months: number };
  ongoing: OngoingCost[];
  risks: Risk[];
  governance: string[];
  warnings: string[];
}

/**
 * Admin Settings → Project checker.
 * Upload a Word project document (tender, proposal, spec), tick the apps to build and their frameworks, and get
 * architecture, a phased roadmap, a ZAR price breakdown with ongoing costs, and risks & governance.
 * Hours come from formulas on the server; each cost line shows its working.
 */
@Component({
  selector: 'app-project-checker',
  standalone: true,
  imports: [CommonModule, FormsModule, MatButtonModule, MatIconModule, MatFormFieldModule, MatInputModule, MatSelectModule,
    MatCheckboxModule, MatTooltipModule, MatProgressSpinnerModule],
  template: `
  <div class="pc">
    <!-- ═══ Inputs ═══ -->
    <section class="pc-card pc-input">
      <div class="pc-steps">
        <!-- 1. Document -->
        <div class="pc-step">
          <h3><span class="pc-num">1</span> Project document</h3>
          <label class="pc-drop" [class.has-file]="file()" [class.drag]="dragging()"
                 (dragover)="$event.preventDefault(); dragging.set(true)" (dragleave)="dragging.set(false)" (drop)="onDrop($event)">
            <input type="file" accept=".docx,application/vnd.openxmlformats-officedocument.wordprocessingml.document" (change)="onFile($event)" hidden />
            <mat-icon>{{ file() ? 'description' : 'upload_file' }}</mat-icon>
            @if (file(); as f) {
              <strong>{{ f.name }}</strong>
              <span>{{ (f.size / 1024) | number:'1.0-0' }} KB · click to change</span>
            } @else {
              <strong>Drop a Word document here</strong>
              <span>or click to choose a .docx (tender, proposal or requirement spec)</span>
            }
          </label>
        </div>

        <!-- 2. Apps -->
        <div class="pc-step">
          <h3><span class="pc-num">2</span> What would you like to build?</h3>
          @for (a of options()?.apps ?? []; track a.kind) {
            <div class="pc-app" [class.on]="chosen[a.kind].on">
              <mat-checkbox [(ngModel)]="chosen[a.kind].on" color="primary">
                <span class="pc-app-label"><mat-icon>{{ a.icon }}</mat-icon>{{ a.label }}</span>
              </mat-checkbox>
              @if (chosen[a.kind].on) {
                <mat-form-field appearance="outline" subscriptSizing="dynamic" class="pc-fw">
                  <mat-label>{{ a.kind === 'web' ? 'Language / framework' : a.kind === 'mobile' ? 'Mobile framework' : 'Desktop framework' }}</mat-label>
                  <mat-select [(ngModel)]="chosen[a.kind].fw">
                    @for (f of a.frameworks; track f.id) {
                      <mat-option [value]="f.id" [matTooltip]="f.note" matTooltipPosition="right">
                        {{ f.label }} <span class="pc-factor">× {{ f.factor | number:'1.2-2' }}</span>
                      </mat-option>
                    }
                  </mat-select>
                </mat-form-field>
              }
            </div>
          }
        </div>

        <!-- 3. Rates -->
        <div class="pc-step">
          <h3><span class="pc-num">3</span> Rates & notes</h3>
          <div class="pc-rates">
            <mat-form-field appearance="outline" subscriptSizing="dynamic">
              <mat-label>Low rate (R/h)</mat-label>
              <input matInput type="number" min="1" [(ngModel)]="rateLow" />
            </mat-form-field>
            <mat-form-field appearance="outline" subscriptSizing="dynamic">
              <mat-label>High rate (R/h)</mat-label>
              <input matInput type="number" min="1" [(ngModel)]="rateHigh" />
            </mat-form-field>
          </div>
          <p class="pc-hint">Blended South African agency rate, excluding VAT. The default R850–R1,150/h covers a mixed team of analysts, developers, testers and a PM.</p>
          <mat-form-field appearance="outline" subscriptSizing="dynamic" class="pc-notes">
            <mat-label>Notes for the estimate (optional)</mat-label>
            <textarea matInput rows="2" [(ngModel)]="notes" placeholder="e.g. Phase 1 covers 3 districts only; client provides tablets"></textarea>
          </mat-form-field>
        </div>
      </div>

      <div class="pc-actions">
        @if (busy()) {
          <span class="pc-busy"><mat-spinner diameter="20"></mat-spinner> Reading the document and estimating — this can take a minute…</span>
        }
        <button mat-flat-button color="primary" (click)="analyse()" [disabled]="!canRun() || busy()">
          <mat-icon>auto_awesome</mat-icon> Check project
        </button>
      </div>
    </section>

    <!-- ═══ Result ═══ -->
    @if (result(); as r) {
      <section class="pc-card pc-head">
        <div class="pc-head-main">
          <div>
            <h2>{{ r.projectName }}</h2>
            @if (r.client) { <div class="pc-client">{{ r.client }}</div> }
            <p>{{ r.summary }}</p>
            <div class="pc-meta">
              <span class="pc-badge" [class]="'pc-badge prov-' + r.provider">{{ providerLabel(r.provider) }}</span>
              <span>{{ r.fileName }} · {{ r.documentStats.words | number }} words · {{ r.documentStats.headings }} headings · {{ r.documentStats.tables }} tables</span>
            </div>
          </div>
          <div class="pc-export">
            <button mat-stroked-button (click)="copy(r)"><mat-icon>content_copy</mat-icon> Copy</button>
            <button mat-stroked-button (click)="downloadWord(r)"><mat-icon>description</mat-icon> Word</button>
            <button mat-stroked-button (click)="printPdf(r)"><mat-icon>picture_as_pdf</mat-icon> PDF</button>
          </div>
        </div>
        @for (w of r.warnings; track w) { <div class="pc-warn"><mat-icon>warning_amber</mat-icon>{{ w }}</div> }

        <div class="pc-kpis">
          <div><span>Estimated effort</span><strong>{{ r.totals.hours | number }} h</strong></div>
          <div><span>Build price (excl. VAT)</span><strong>{{ rands(r.totals.low) }} – {{ rands(r.totals.high) }}</strong></div>
          <div><span>Timeline</span><strong>{{ r.totalWeeks }} weeks</strong><em>≈ {{ r.totals.months }} months</em></div>
          <div><span>Team</span><strong>{{ r.totals.teamSize }} people</strong><em>{{ r.assumptions.productiveHoursPerWeek }} productive h/week each</em></div>
        </div>

        <div class="pc-scope">
          <div class="pc-scope-row">
            <span class="pc-scope-lbl">Modules ({{ r.scope.modules.length }} · {{ r.assumptions.scopePoints | number:'1.0-1' }} scope points)</span>
            @for (m of r.scope.modules; track m.name) {
              <span class="pc-chip" [class]="'pc-chip cx-' + m.complexity" [matTooltip]="m.description || ''">{{ m.name }} <em>{{ m.complexity }}</em></span>
            }
          </div>
          @if (r.scope.integrations.length) {
            <div class="pc-scope-row">
              <span class="pc-scope-lbl">Integrations</span>
              @for (i of r.scope.integrations; track i.name) { <span class="pc-chip" [matTooltip]="i.description || ''">{{ i.name }}</span> }
            </div>
          }
          <div class="pc-scope-row">
            <span class="pc-scope-lbl">Context</span>
            @for (c of r.scope.compliance; track c) { <span class="pc-chip cx-comp">{{ c }}</span> }
            @if (r.scope.estimatedUsers) { <span class="pc-chip">~{{ r.scope.estimatedUsers | number }} users</span> }
            @if (r.scope.sites) { <span class="pc-chip">{{ r.scope.sites | number }} sites</span> }
            @if (r.scope.offlineRequired) { <span class="pc-chip">Offline required</span> }
            @if (r.scope.dataMigration) { <span class="pc-chip">Data migration</span> }
            @if (r.scope.hardwareRequired) { <span class="pc-chip">Hardware</span> }
          </div>
        </div>
      </section>

      <!-- 1. Architecture -->
      <section class="pc-card">
        <h2 class="pc-sec"><span>1</span> Recommended technical architecture</h2>
        <div class="pc-apps">
          @for (a of r.apps; track a.kind) { <span class="pc-chip cx-app">{{ a.label }}: <strong>{{ a.framework }}</strong></span> }
        </div>
        <div class="pc-arch">
          @for (a of r.architecture; track a.title) {
            <div class="pc-arch-card">
              <h4>{{ a.title }}</h4>
              <ul>@for (p of a.points; track $index) { <li>{{ p }}</li> }</ul>
            </div>
          }
        </div>
      </section>

      <!-- 2. Roadmap -->
      <section class="pc-card">
        <h2 class="pc-sec"><span>2</span> Phased roadmap — {{ r.totalWeeks }} weeks</h2>
        <div class="pc-table-wrap">
          <table class="pc-table">
            <thead><tr><th>Phase</th><th>Weeks</th><th class="pc-gantt-h">Timeline</th><th>Key deliverables</th><th>Exit gate</th></tr></thead>
            <tbody>
              @for (p of r.phases; track p.phase) {
                <tr>
                  <td class="pc-nowrap"><strong>{{ p.phase }}. {{ p.name }}</strong></td>
                  <td class="pc-nowrap">{{ p.startWeek === p.endWeek ? 'Wk ' + p.startWeek : 'Wk ' + p.startWeek + '–' + p.endWeek }}<br /><em>{{ p.weeks }} wk</em></td>
                  <td class="pc-gantt"><div class="pc-bar" [style.left.%]="(p.startWeek - 1) / r.totalWeeks * 100" [style.width.%]="p.weeks / r.totalWeeks * 100"></div></td>
                  <td><ul>@for (d of p.deliverables; track $index) { <li>{{ d }}</li> }</ul></td>
                  <td>{{ p.exitGate }}</td>
                </tr>
              }
            </tbody>
          </table>
        </div>
      </section>

      <!-- 3. Pricing -->
      <section class="pc-card">
        <h2 class="pc-sec"><span>3</span> Price estimate (ZAR, excl. VAT)</h2>
        <p class="pc-assume">
          <mat-icon>info</mat-icon>
          Rate assumption: blended <strong>{{ rands(r.assumptions.rateLow) }}–{{ rands(r.assumptions.rateHigh) }} per hour</strong> (South African agency rates), {{ r.assumptions.vat }}.
          {{ r.assumptions.teamNote }}. Hours scale with the {{ r.scope.modules.length }} modules ({{ r.assumptions.scopePoints | number:'1.0-1' }} scope points), {{ r.apps.length }} app(s) and {{ r.scope.integrations.length }} integration(s); the working is in each row.
        </p>
        <div class="pc-table-wrap">
          <table class="pc-table pc-cost">
            <thead><tr><th>Workstream</th><th class="num">Hours</th><th class="num">Low</th><th class="num">High</th><th>How it was worked out</th></tr></thead>
            <tbody>
              @for (c of r.costLines; track c.workstream) {
                <tr>
                  <td><strong>{{ c.workstream }}</strong></td>
                  <td class="num">{{ c.hours | number }}</td>
                  <td class="num">{{ rands(c.low) }}</td>
                  <td class="num">{{ rands(c.high) }}</td>
                  <td class="pc-basis">{{ c.basis }}</td>
                </tr>
              }
            </tbody>
            <tfoot>
              <tr><td>Total build</td><td class="num">{{ r.totals.hours | number }}</td><td class="num">{{ rands(r.totals.low) }}</td><td class="num">{{ rands(r.totals.high) }}</td><td>≈ {{ rands(r.totals.mid) }} midpoint</td></tr>
              <tr class="pc-cont"><td>Recommended contingency ({{ r.totals.contingencyPct * 100 | number:'1.0-0' }}%)</td><td></td><td class="num">{{ rands(r.totals.contingencyLow) }}</td><td class="num">{{ rands(r.totals.contingencyHigh) }}</td><td>Held as a risk reserve, released through change control</td></tr>
            </tfoot>
          </table>
        </div>

        <h3 class="pc-sub">Ongoing & once-off costs</h3>
        <div class="pc-table-wrap">
          <table class="pc-table pc-cost">
            <thead><tr><th>Item</th><th>Frequency</th><th class="num">Low</th><th class="num">High</th><th>Basis</th></tr></thead>
            <tbody>
              @for (o of r.ongoing; track o.item) {
                <tr>
                  <td>{{ o.item }}</td>
                  <td><span class="pc-freq" [class]="'pc-freq f-' + o.frequency.toLowerCase()">{{ o.frequency }}</span></td>
                  <td class="num">{{ rands(o.low) }}</td>
                  <td class="num">{{ rands(o.high) }}</td>
                  <td class="pc-basis">{{ o.basis }}</td>
                </tr>
              }
            </tbody>
          </table>
        </div>
      </section>

      <!-- 4. Risks & governance -->
      <section class="pc-card">
        <h2 class="pc-sec"><span>4</span> Critical aspects, risks & governance</h2>
        <div class="pc-table-wrap">
          <table class="pc-table">
            <thead><tr><th>Risk</th><th>Why it matters</th><th>Safeguard</th></tr></thead>
            <tbody>
              @for (k of r.risks; track k.title) {
                <tr><td><strong>{{ k.title }}</strong></td><td>{{ k.detail }}</td><td>{{ k.mitigation }}</td></tr>
              }
            </tbody>
          </table>
        </div>
        <h3 class="pc-sub">Governance safeguards</h3>
        <ul class="pc-gov">@for (g of r.governance; track $index) { <li><mat-icon>verified</mat-icon>{{ g }}</li> }</ul>
      </section>
    }
  </div>
  `,
  styles: [`
    .pc { display: flex; flex-direction: column; gap: 16px; }
    .pc-card { background: var(--color-surface); border: 1px solid var(--color-line); border-radius: 12px; padding: 18px 20px; }
    .pc-steps { display: grid; grid-template-columns: repeat(auto-fit, minmax(260px, 1fr)); gap: 20px; }
    .pc-step h3 { display: flex; align-items: center; gap: 8px; margin: 0 0 12px; font-size: 15px; color: var(--color-text); }
    .pc-num { display: inline-grid; place-items: center; width: 22px; height: 22px; border-radius: 50%; background: var(--color-primary); color: var(--color-on-primary); font-size: var(--text-xs); }
    .pc-drop { display: flex; flex-direction: column; align-items: center; justify-content: center; gap: 4px; min-height: 150px; padding: 16px;
      border: 2px dashed var(--color-line-strong); border-radius: 10px; cursor: pointer; text-align: center; color: var(--color-text-2); transition: background .15s, border-color .15s; }
    .pc-drop:hover, .pc-drop.drag { border-color: var(--color-primary); background: var(--color-primary-soft); }
    .pc-drop.has-file { border-style: solid; border-color: var(--color-ok); background: var(--color-ok-soft); }
    .pc-drop mat-icon { font-size: 36px; width: 36px; height: 36px; color: var(--color-primary); }
    .pc-drop strong { color: var(--color-text); word-break: break-all; }
    .pc-drop span { font-size: var(--text-xs); }
    .pc-app { border: 1px solid var(--color-line); border-radius: 10px; padding: 6px 10px; margin-bottom: 8px; }
    .pc-app.on { border-color: var(--color-primary); background: var(--color-primary-soft); }
    .pc-app-label { display: inline-flex; align-items: center; gap: 6px; font-weight: 500; }
    .pc-app-label mat-icon { font-size: 18px; width: 18px; height: 18px; }
    .pc-fw { width: 100%; margin: 4px 0 6px; }
    .pc-factor { color: var(--color-text-3); font-size: var(--text-xs); margin-left: 4px; }
    .pc-rates { display: grid; grid-template-columns: 1fr 1fr; gap: 10px; }
    .pc-hint { font-size: var(--text-xs); color: var(--color-text-3); margin: 8px 0 12px; }
    .pc-notes { width: 100%; }
    .pc-actions { display: flex; justify-content: flex-end; align-items: center; gap: 16px; margin-top: 16px; flex-wrap: wrap; }
    .pc-busy { display: inline-flex; align-items: center; gap: 10px; color: var(--color-text-2); font-size: 13px; }

    .pc-head-main { display: flex; justify-content: space-between; gap: 16px; flex-wrap: wrap; }
    .pc-head h2 { margin: 0; font-size: 20px; color: var(--color-text); }
    .pc-client { color: var(--color-text-2); font-weight: 500; margin-top: 2px; }
    .pc-head p { margin: 8px 0; color: var(--color-text-2); max-width: 900px; }
    .pc-meta { display: flex; align-items: center; gap: 10px; flex-wrap: wrap; font-size: var(--text-xs); color: var(--color-text-3); }
    .pc-badge { padding: 2px 8px; border-radius: 999px; font-weight: 600; font-size: var(--text-xs); }
    .prov-claude { background: var(--color-cat-purple-soft); color: var(--color-cat-purple); }
    .prov-local-llm { background: var(--color-cat-teal-soft); color: var(--color-cat-teal); }
    .prov-rules { background: var(--color-warn-soft); color: var(--color-warn); }
    .pc-export { display: flex; gap: 8px; align-items: flex-start; flex-wrap: wrap; }
    .pc-warn { display: flex; gap: 8px; align-items: center; margin-top: 10px; padding: 8px 12px; border-radius: 8px; background: var(--color-warn-soft); color: var(--color-warn); font-size: 13px; }
    .pc-kpis { display: grid; grid-template-columns: repeat(auto-fit, minmax(180px, 1fr)); gap: 12px; margin: 16px 0; }
    .pc-kpis > div { background: var(--color-surface-2); border-radius: 10px; padding: 10px 14px; display: flex; flex-direction: column; }
    .pc-kpis span { font-size: var(--text-xs); color: var(--color-text-3); }
    .pc-kpis strong { font-size: 18px; color: var(--color-text); }
    .pc-kpis em { font-size: var(--text-xs); color: var(--color-text-3); font-style: normal; }
    .pc-scope-row { display: flex; flex-wrap: wrap; gap: 6px; align-items: center; margin-top: 8px; }
    .pc-scope-lbl { font-size: var(--text-xs); font-weight: 600; color: var(--color-text-2); margin-right: 4px; }
    .pc-chip { font-size: var(--text-xs); padding: 3px 9px; border-radius: 999px; background: var(--color-surface-2); color: var(--color-text); border: 1px solid var(--color-line); }
    .pc-chip em { font-style: normal; font-size: var(--text-xs); text-transform: uppercase; opacity: .7; margin-left: 3px; }
    .cx-low { background: var(--color-ok-soft); border-color: transparent; }
    .cx-medium { background: var(--color-primary-soft); border-color: transparent; }
    .cx-high { background: var(--color-danger-soft); border-color: transparent; }
    .cx-comp { background: var(--color-cat-amber-soft); border-color: transparent; }
    .cx-app { background: var(--color-primary-soft); border-color: transparent; }

    .pc-sec { display: flex; align-items: center; gap: 10px; margin: 0 0 14px; font-size: 17px; color: var(--color-text); }
    .pc-sec span { display: inline-grid; place-items: center; width: 26px; height: 26px; border-radius: 8px; background: var(--color-brand); color: var(--color-on-dark); font-size: 13px; }
    .pc-sub { margin: 20px 0 10px; font-size: 15px; color: var(--color-text); }
    .pc-apps { display: flex; gap: 6px; flex-wrap: wrap; margin-bottom: 12px; }
    .pc-arch { display: grid; grid-template-columns: repeat(auto-fit, minmax(260px, 1fr)); gap: 12px; }
    .pc-arch-card { border: 1px solid var(--color-line); border-radius: 10px; padding: 12px 14px; background: var(--color-surface); }
    .pc-arch-card h4 { margin: 0 0 6px; color: var(--color-primary); font-size: 14px; }
    .pc-arch-card ul, .pc-table ul { margin: 0; padding-left: 18px; }
    .pc-arch-card li { font-size: 13px; color: var(--color-text-2); margin: 3px 0; }

    .pc-table-wrap { overflow-x: auto; }
    .pc-table { width: 100%; border-collapse: collapse; font-size: 13px; }
    .pc-table th { text-align: left; background: var(--color-surface-2); color: var(--color-text-2); font-weight: 600; padding: 8px 10px; border-bottom: 1px solid var(--color-line-strong); white-space: nowrap; }
    .pc-table td { padding: 8px 10px; border-bottom: 1px solid var(--color-line); vertical-align: top; color: var(--color-text); }
    .pc-table td em { color: var(--color-text-3); font-style: normal; font-size: var(--text-xs); }
    .pc-table .num { text-align: right; white-space: nowrap; font-variant-numeric: tabular-nums; }
    .pc-table tfoot td { font-weight: 700; background: var(--color-surface-2); border-top: 2px solid var(--color-line-strong); }
    .pc-table tfoot .pc-cont td { font-weight: 500; background: transparent; color: var(--color-text-2); border-top: none; }
    .pc-nowrap { white-space: nowrap; }
    .pc-basis { color: var(--color-text-3) !important; font-size: var(--text-xs); min-width: 260px; }
    .pc-gantt-h { min-width: 140px; }
    .pc-gantt { position: relative; min-width: 140px; }
    .pc-bar { position: absolute; top: 14px; height: 10px; border-radius: 5px; background: var(--color-primary); min-width: 4px; }
    .pc-freq { font-size: var(--text-xs); padding: 2px 8px; border-radius: 999px; background: var(--color-surface-2); white-space: nowrap; }
    .f-monthly { background: var(--color-primary-soft); color: var(--color-primary); }
    .f-annual { background: var(--color-cat-teal-soft); color: var(--color-cat-teal); }
    .f-once-off { background: var(--color-cat-amber-soft); color: var(--color-cat-amber); }
    .pc-assume { display: flex; gap: 8px; align-items: flex-start; background: var(--color-primary-soft); color: var(--color-text); padding: 10px 12px; border-radius: 8px; font-size: 13px; margin: 0 0 12px; }
    .pc-assume mat-icon { color: var(--color-primary); flex: none; }
    .pc-gov { list-style: none; padding: 0; margin: 0; display: grid; gap: 6px; }
    .pc-gov li { display: flex; gap: 8px; align-items: flex-start; font-size: 13px; color: var(--color-text); }
    .pc-gov mat-icon { color: var(--color-ok); font-size: 18px; width: 18px; height: 18px; flex: none; }
  `]
})
export class ProjectCheckerComponent implements OnInit {
  private http = inject(HttpClient);
  private toast = inject(ToastService);
  private api = `${environment.apiUrl}/admin/project-checker`;

  options = signal<Options | null>(null);
  file = signal<File | null>(null);
  dragging = signal(false);
  busy = signal(false);
  result = signal<ProjectCheckerResult | null>(null);

  chosen: Record<'web' | 'mobile' | 'desktop', { on: boolean; fw: string }> = {
    web: { on: true, fw: 'angular' },
    mobile: { on: false, fw: 'ionic-angular' },
    desktop: { on: false, fw: 'electron' },
  };
  rateLow = 850;
  rateHigh = 1150;
  notes = '';

  private readonly zar = new Intl.NumberFormat('en-ZA', { style: 'currency', currency: 'ZAR', maximumFractionDigits: 0 });

  ngOnInit(): void {
    this.http.get<Options>(`${this.api}/options`).subscribe({
      next: o => { this.options.set(o); this.rateLow = o.rateLow; this.rateHigh = o.rateHigh; },
      error: () => this.toast.error('Could not load the project checker options.'),
    });
  }

  canRun(): boolean {
    return !!this.file() && (['web', 'mobile', 'desktop'] as const).some(k => this.chosen[k].on && this.chosen[k].fw);
  }

  onFile(ev: Event): void {
    const f = (ev.target as HTMLInputElement).files?.[0];
    if (f) this.pick(f);
  }

  onDrop(ev: DragEvent): void {
    ev.preventDefault();
    this.dragging.set(false);
    const f = ev.dataTransfer?.files?.[0];
    if (f) this.pick(f);
  }

  private pick(f: File): void {
    if (!f.name.toLowerCase().endsWith('.docx')) {
      this.toast.warn('Choose a Word .docx file. For an older .doc, open it in Word and save as .docx.');
      return;
    }
    this.file.set(f);
  }

  analyse(): void {
    const f = this.file();
    if (!f) return;
    const fd = new FormData();
    fd.append('file', f, f.name);
    for (const k of ['web', 'mobile', 'desktop'] as const) {
      if (this.chosen[k].on && this.chosen[k].fw) fd.append(k, this.chosen[k].fw);
    }
    fd.append('rateLow', String(this.rateLow || 850));
    fd.append('rateHigh', String(this.rateHigh || 1150));
    if (this.notes.trim()) fd.append('notes', this.notes.trim());

    this.busy.set(true);
    this.http.post<ProjectCheckerResult>(`${this.api}/analyse`, fd).subscribe({
      next: r => { this.result.set(r); this.busy.set(false); },
      error: err => { this.busy.set(false); this.toast.error(err?.error?.message || 'The project check failed. Try again.'); },
    });
  }

  rands(v: number): string { return this.zar.format(v ?? 0).replace(/ /g, ' '); }

  providerLabel(p: string): string {
    return p === 'claude' ? 'Read by Claude' : p === 'local-llm' ? 'Read by Welly (local AI)' : 'Read by keyword rules';
  }

  // ───────────── Export ─────────────

  copy(r: ProjectCheckerResult): void {
    const md = this.toMarkdown(r);
    navigator.clipboard.writeText(md).then(
      () => this.toast.done('Breakdown copied — paste it into Word, Teams or an e-mail.'),
      () => this.toast.error('Copy failed: the browser blocked clipboard access.'));
  }

  downloadWord(r: ProjectCheckerResult): void {
    // Word opens HTML saved as .doc, keeping the headings and tables.
    const html = `<html xmlns:o="urn:schemas-microsoft-com:office:office" xmlns:w="urn:schemas-microsoft-com:office:word"><head><meta charset="utf-8"><title>${this.esc(r.projectName)}</title>${this.exportStyle()}</head><body>${this.toHtml(r)}</body></html>`;
    const blob = new Blob(['﻿', html], { type: 'application/msword' });
    const a = document.createElement('a');
    a.href = URL.createObjectURL(blob);
    a.download = `${this.safeName(r.projectName)} - project breakdown.doc`;
    a.click();
    setTimeout(() => URL.revokeObjectURL(a.href), 2000);
  }

  printPdf(r: ProjectCheckerResult): void {
    const w = window.open('', '_blank');
    if (!w) { this.toast.warn('Allow pop-ups to save the breakdown as PDF.'); return; }
    w.document.write(`<html><head><meta charset="utf-8"><title>${this.esc(r.projectName)} - project breakdown</title>${this.exportStyle()}</head><body>${this.toHtml(r)}</body></html>`);
    w.document.close();
    w.focus();
    setTimeout(() => w.print(), 300);
  }

  private safeName(s: string): string { return (s || 'Project').replace(/[\\/:*?"<>|]+/g, ' ').trim().slice(0, 80); }

  private esc(s: unknown): string {
    return String(s ?? '').replace(/&/g, '&amp;').replace(/</g, '&lt;').replace(/>/g, '&gt;').replace(/"/g, '&quot;');
  }

  private exportStyle(): string {
    return `<style>
      body { font-family: Calibri, Arial, sans-serif; font-size: 10.5pt; color: #1a1936; margin: 24px; }
      h1 { color: #262262; font-size: 20pt; margin: 0 0 4px; } h2 { color: #262262; font-size: 14pt; margin: 22px 0 8px; border-bottom: 2px solid #2167a8; padding-bottom: 3px; }
      h3 { color: #2167a8; font-size: 11.5pt; margin: 14px 0 6px; }
      table { border-collapse: collapse; width: 100%; margin: 6px 0 10px; } th, td { border: 1px solid #c5c9da; padding: 5px 7px; vertical-align: top; text-align: left; }
      th { background: #eef0f7; } td.num, th.num { text-align: right; white-space: nowrap; } tfoot td { font-weight: bold; background: #eef0f7; }
      .muted { color: #737896; font-size: 9pt; } ul { margin: 2px 0; padding-left: 18px; }
      @media print { body { margin: 0; } tr { page-break-inside: avoid; } }
    </style>`;
  }

  private toHtml(r: ProjectCheckerResult): string {
    const e = (s: unknown) => this.esc(s);
    const list = (xs: string[]) => `<ul>${xs.map(x => `<li>${e(x)}</li>`).join('')}</ul>`;
    const a = r.assumptions;
    let h = `<h1>${e(r.projectName)}</h1>`;
    if (r.client) h += `<div><b>${e(r.client)}</b></div>`;
    h += `<p>${e(r.summary)}</p>`;
    h += `<p class="muted">Applications: ${r.apps.map(x => `${e(x.label)} (${e(x.framework)})`).join(', ')}. Effort ${r.totals.hours.toLocaleString('en-ZA')} h · ${r.totalWeeks} weeks · team of ${r.totals.teamSize} · ${e(this.rands(r.totals.low))} – ${e(this.rands(r.totals.high))} excl. VAT.</p>`;

    h += `<h2>1. Recommended technical architecture</h2>`;
    for (const ar of r.architecture) h += `<h3>${e(ar.title)}</h3>${list(ar.points)}`;

    h += `<h2>2. Phased roadmap (${r.totalWeeks} weeks)</h2><table><thead><tr><th>Phase</th><th>Weeks</th><th>Key deliverables</th><th>Exit gate</th></tr></thead><tbody>`;
    for (const p of r.phases) h += `<tr><td><b>${p.phase}. ${e(p.name)}</b></td><td>Wk ${p.startWeek}–${p.endWeek}</td><td>${list(p.deliverables)}</td><td>${e(p.exitGate)}</td></tr>`;
    h += `</tbody></table>`;

    h += `<h2>3. Price estimate (ZAR, excl. VAT)</h2><p class="muted">Blended rate ${e(this.rands(a.rateLow))}–${e(this.rands(a.rateHigh))}/hour (South African agency rates), ${e(a.vat)}. ${e(a.teamNote)}.</p>`;
    h += `<table><thead><tr><th>Workstream</th><th class="num">Hours</th><th class="num">Low</th><th class="num">High</th><th>Basis</th></tr></thead><tbody>`;
    for (const c of r.costLines) h += `<tr><td>${e(c.workstream)}</td><td class="num">${c.hours.toLocaleString('en-ZA')}</td><td class="num">${e(this.rands(c.low))}</td><td class="num">${e(this.rands(c.high))}</td><td class="muted">${e(c.basis)}</td></tr>`;
    h += `</tbody><tfoot><tr><td>Total build</td><td class="num">${r.totals.hours.toLocaleString('en-ZA')}</td><td class="num">${e(this.rands(r.totals.low))}</td><td class="num">${e(this.rands(r.totals.high))}</td><td></td></tr>`;
    h += `<tr><td>Contingency (${Math.round(r.totals.contingencyPct * 100)}%)</td><td></td><td class="num">${e(this.rands(r.totals.contingencyLow))}</td><td class="num">${e(this.rands(r.totals.contingencyHigh))}</td><td class="muted">Risk reserve</td></tr></tfoot></table>`;
    h += `<h3>Ongoing &amp; once-off costs</h3><table><thead><tr><th>Item</th><th>Frequency</th><th class="num">Low</th><th class="num">High</th><th>Basis</th></tr></thead><tbody>`;
    for (const o of r.ongoing) h += `<tr><td>${e(o.item)}</td><td>${e(o.frequency)}</td><td class="num">${e(this.rands(o.low))}</td><td class="num">${e(this.rands(o.high))}</td><td class="muted">${e(o.basis)}</td></tr>`;
    h += `</tbody></table>`;

    h += `<h2>4. Critical aspects, risks &amp; governance</h2><table><thead><tr><th>Risk</th><th>Why it matters</th><th>Safeguard</th></tr></thead><tbody>`;
    for (const k of r.risks) h += `<tr><td><b>${e(k.title)}</b></td><td>${e(k.detail)}</td><td>${e(k.mitigation)}</td></tr>`;
    h += `</tbody></table><h3>Governance safeguards</h3>${list(r.governance)}`;
    return h;
  }

  private toMarkdown(r: ProjectCheckerResult): string {
    const cell = (s: unknown) => String(s ?? '').replace(/\|/g, '/').replace(/\n/g, ' ');
    const L: string[] = [];
    L.push(`# ${r.projectName}`);
    if (r.client) L.push(`**${r.client}**`);
    L.push('', r.summary, '');
    L.push(`Applications: ${r.apps.map(x => `${x.label} (${x.framework})`).join(', ')}`);
    L.push(`Effort ${r.totals.hours.toLocaleString('en-ZA')} h · ${r.totalWeeks} weeks · team of ${r.totals.teamSize} · ${this.rands(r.totals.low)} – ${this.rands(r.totals.high)} excl. VAT`, '');
    L.push('## 1. Recommended technical architecture');
    for (const a of r.architecture) { L.push(`### ${a.title}`); a.points.forEach(p => L.push(`- ${p}`)); }
    L.push('', `## 2. Phased roadmap (${r.totalWeeks} weeks)`, '', '| Phase | Weeks | Key deliverables | Exit gate |', '|---|---|---|---|');
    for (const p of r.phases) L.push(`| ${p.phase}. ${cell(p.name)} | ${p.startWeek}–${p.endWeek} | ${cell(p.deliverables.join('; '))} | ${cell(p.exitGate)} |`);
    L.push('', '## 3. Price estimate (ZAR, excl. VAT)', `Blended rate ${this.rands(r.assumptions.rateLow)}–${this.rands(r.assumptions.rateHigh)}/hour. ${r.assumptions.teamNote}.`, '');
    L.push('| Workstream | Hours | Low | High | Basis |', '|---|---:|---:|---:|---|');
    for (const c of r.costLines) L.push(`| ${cell(c.workstream)} | ${c.hours.toLocaleString('en-ZA')} | ${this.rands(c.low)} | ${this.rands(c.high)} | ${cell(c.basis)} |`);
    L.push(`| **Total build** | **${r.totals.hours.toLocaleString('en-ZA')}** | **${this.rands(r.totals.low)}** | **${this.rands(r.totals.high)}** | |`);
    L.push(`| Contingency (${Math.round(r.totals.contingencyPct * 100)}%) | | ${this.rands(r.totals.contingencyLow)} | ${this.rands(r.totals.contingencyHigh)} | Risk reserve |`);
    L.push('', '### Ongoing & once-off costs', '', '| Item | Frequency | Low | High | Basis |', '|---|---|---:|---:|---|');
    for (const o of r.ongoing) L.push(`| ${cell(o.item)} | ${o.frequency} | ${this.rands(o.low)} | ${this.rands(o.high)} | ${cell(o.basis)} |`);
    L.push('', '## 4. Critical aspects, risks & governance', '', '| Risk | Why it matters | Safeguard |', '|---|---|---|');
    for (const k of r.risks) L.push(`| ${cell(k.title)} | ${cell(k.detail)} | ${cell(k.mitigation)} |`);
    L.push('', '### Governance safeguards');
    r.governance.forEach(g => L.push(`- ${g}`));
    return L.join('\n');
  }
}
