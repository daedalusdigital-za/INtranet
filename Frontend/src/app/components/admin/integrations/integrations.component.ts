import { Component, OnInit, inject, signal } from '@angular/core';
import { CommonModule } from '@angular/common';
import { FormsModule } from '@angular/forms';
import { HttpClient } from '@angular/common/http';
import { MatButtonModule } from '@angular/material/button';
import { MatIconModule } from '@angular/material/icon';
import { MatFormFieldModule } from '@angular/material/form-field';
import { MatInputModule } from '@angular/material/input';
import { MatSelectModule } from '@angular/material/select';
import { MatSlideToggleModule } from '@angular/material/slide-toggle';
import { MatTooltipModule } from '@angular/material/tooltip';
import { MatProgressSpinnerModule } from '@angular/material/progress-spinner';
import { environment } from '../../../../environments/environment';
import { ConfirmService } from '../../../ui/confirm.service';
import { ToastService } from '../../../ui/toast.service';
import { SkeletonRowsComponent } from '../../../ui/skeleton-rows/skeleton-rows.component';

interface IntegrationField {
  key: string; label: string; secret: boolean; type: 'text' | 'url' | 'number' | 'bool' | 'select';
  hint?: string; placeholder?: string; options?: string[];
  value?: string | null; masked?: string | null; isSet: boolean; source: 'admin' | 'config' | 'none';
}
interface IntegrationProvider {
  id: string; name: string; icon: string; description: string; docsUrl?: string; canTest: boolean;
  configured: boolean; updatedAt?: string; updatedBy?: string; fields: IntegrationField[];
}
interface Draft { [key: string]: string }

/** Sentinel the API treats as "leave this secret as it is". */
const UNCHANGED = '••••••••';

/**
 * Admin settings → Integrations & API keys.
 * Every external service in one place: see what's configured (and where it came from), paste a new
 * key, clear it, and run a connectivity test. Secrets are only ever shown masked.
 */
@Component({
  selector: 'app-integrations',
  standalone: true,
  imports: [CommonModule, FormsModule, MatButtonModule, MatIconModule, MatFormFieldModule, MatInputModule, MatSelectModule,
    MatSlideToggleModule, MatTooltipModule, MatProgressSpinnerModule, SkeletonRowsComponent],
  template: `
    <div class="ig">
      <div class="ig-intro">
        <mat-icon aria-hidden="true">lock</mat-icon>
        <div>
          <strong>Keys saved here are live immediately</strong> — no restart. Secrets are encrypted in the database and
          never shown again in full; a value from the server's config file is used until you override it here.
          @if (error()) { <div class="ig-err"><mat-icon>warning</mat-icon> Database settings could not be loaded: {{ error() }}</div> }
        </div>
        <button mat-stroked-button type="button" (click)="load()" [disabled]="loading()"><mat-icon>refresh</mat-icon> Refresh</button>
      </div>

      @if (loading()) { <app-skeleton-rows [rows]="6"></app-skeleton-rows> }

      <div class="ig-grid">
        @for (p of providers(); track p.id) {
          <section class="ig-card" [class.open]="open() === p.id" [class.ok]="p.configured">
            <header class="ig-head" (click)="toggle(p)" role="button" tabindex="0" (keydown.enter)="toggle(p)">
              <span class="ig-tile"><mat-icon>{{ p.icon }}</mat-icon></span>
              <div class="ig-title">
                <h3>{{ p.name }}</h3>
                <p>{{ p.description }}</p>
              </div>
              <div class="ig-status">
                @if (p.configured) {
                  <span class="chip ok"><mat-icon>check_circle</mat-icon> Configured</span>
                } @else {
                  <span class="chip none"><mat-icon>radio_button_unchecked</mat-icon> Not set</span>
                }
                @if (p.updatedAt) { <small>Updated {{ p.updatedAt | date:'dd MMM yyyy HH:mm' }} by {{ p.updatedBy }}</small> }
              </div>
              <mat-icon class="chev">{{ open() === p.id ? 'expand_less' : 'expand_more' }}</mat-icon>
            </header>

            @if (open() === p.id) {
              <div class="ig-body">
                <div class="ig-fields">
                  @for (f of p.fields; track f.key) {
                    <div class="ig-field">
                      @switch (f.type) {
                        @case ('bool') {
                          <mat-slide-toggle [checked]="draft(p)[f.key] === 'true'" (change)="draft(p)[f.key] = $event.checked ? 'true' : 'false'">
                            {{ f.label }}
                          </mat-slide-toggle>
                          @if (f.hint) { <small class="hint">{{ f.hint }}</small> }
                        }
                        @case ('select') {
                          <mat-form-field appearance="outline" subscriptSizing="dynamic">
                            <mat-label>{{ f.label }}</mat-label>
                            <mat-select [(ngModel)]="draft(p)[f.key]">
                              @for (o of f.options || []; track o) { <mat-option [value]="o">{{ o || '— none —' }}</mat-option> }
                            </mat-select>
                            @if (f.hint) { <mat-hint>{{ f.hint }}</mat-hint> }
                          </mat-form-field>
                        }
                        @default {
                          <mat-form-field appearance="outline" subscriptSizing="dynamic">
                            <mat-label>{{ f.label }}</mat-label>
                            <input matInput [(ngModel)]="draft(p)[f.key]" [type]="f.secret && !reveal()[p.id + f.key] ? 'password' : (f.type === 'number' ? 'number' : 'text')"
                                   [placeholder]="f.placeholder || ''" autocomplete="off" spellcheck="false"
                                   (focus)="onSecretFocus(p, f)" />
                            @if (f.secret) {
                              <button matSuffix mat-icon-button type="button" [attr.aria-label]="reveal()[p.id + f.key] ? 'Hide' : 'Show'"
                                      (click)="toggleReveal(p, f)" [matTooltip]="reveal()[p.id + f.key] ? 'Hide' : 'Show what you typed'">
                                <mat-icon>{{ reveal()[p.id + f.key] ? 'visibility_off' : 'visibility' }}</mat-icon>
                              </button>
                            }
                            <mat-hint>
                              @if (f.secret && f.isSet) { Current: <code>{{ f.masked }}</code> · }
                              <span class="src" [class.admin]="f.source === 'admin'" [class.cfg]="f.source === 'config'">
                                {{ f.source === 'admin' ? 'set by admin' : f.source === 'config' ? 'from server config' : 'not set' }}
                              </span>
                              @if (f.hint) { · {{ f.hint }} }
                            </mat-hint>
                          </mat-form-field>
                        }
                      }
                    </div>
                  }
                </div>

                @if (testResult()[p.id]; as t) {
                  <div class="ig-test" [class.ok]="t.ok" [class.bad]="!t.ok">
                    <mat-icon>{{ t.ok ? 'check_circle' : 'error' }}</mat-icon>
                    <span>{{ t.message }}</span>
                    @if (t.ms != null) { <small>{{ t.ms }} ms</small> }
                  </div>
                }

                <div class="ig-actions">
                  <button mat-flat-button color="primary" type="button" (click)="save(p)" [disabled]="busy()">
                    @if (busy() === 'save:' + p.id) { <mat-spinner diameter="16"></mat-spinner> } @else { <mat-icon>save</mat-icon> } Save
                  </button>
                  @if (p.canTest) {
                    <button mat-stroked-button type="button" (click)="test(p)" [disabled]="busy()">
                      @if (busy() === 'test:' + p.id) { <mat-spinner diameter="16"></mat-spinner> } @else { <mat-icon>network_check</mat-icon> } Test connection
                    </button>
                  }
                  @if (hasAdminValues(p)) {
                    <button mat-button color="warn" type="button" (click)="clear(p)" [disabled]="busy()"><mat-icon>backspace</mat-icon> Clear admin values</button>
                  }
                  <span class="spacer"></span>
                  @if (p.docsUrl) { <a mat-button [href]="p.docsUrl" target="_blank" rel="noopener"><mat-icon>open_in_new</mat-icon> Where to get the key</a> }
                </div>
              </div>
            }
          </section>
        }
      </div>
    </div>
  `,
  styles: [`
    .ig { display:flex; flex-direction:column; gap:16px; }
    .ig-intro { display:flex; gap:12px; align-items:flex-start; padding:12px 14px; border-radius:12px; background: color-mix(in srgb, var(--color-primary) 7%, transparent); border:1px solid color-mix(in srgb, var(--color-primary) 25%, transparent); font-size:var(--text-sm); color:var(--color-text-2);
      > mat-icon { color: var(--color-primary); } > div { flex:1; } strong { color: var(--color-text); } }
    .ig-err { margin-top:6px; color: var(--color-danger); display:flex; gap:6px; align-items:center; mat-icon { font-size:18px; width:18px; height:18px; } }
    .ig-grid { display:flex; flex-direction:column; gap:10px; }
    .ig-card { border:1px solid var(--color-line); border-radius:14px; background: var(--color-surface); overflow:hidden; transition: box-shadow .15s;
      &.open { box-shadow: 0 6px 24px rgba(0,0,0,.08); } }
    .ig-head { display:grid; grid-template-columns: auto 1fr auto auto; gap:14px; align-items:center; padding:14px 16px; cursor:pointer; user-select:none;
      &:hover { background: color-mix(in srgb, var(--color-text) 3%, transparent); } }
    .ig-tile { width:42px; height:42px; border-radius:12px; display:grid; place-items:center; background: color-mix(in srgb, var(--color-primary) 10%, transparent); color: var(--color-primary);
      .ok & { background: color-mix(in srgb, var(--color-success) 12%, transparent); color: var(--color-success); } }
    .ig-title { min-width:0; h3 { margin:0; font-size:var(--text-md); font-weight:700; } p { margin:2px 0 0; font-size:var(--text-sm); color: var(--color-text-2); } }
    .ig-status { display:flex; flex-direction:column; align-items:flex-end; gap:3px; small { color: var(--color-text-3); font-size:var(--text-xs); white-space:nowrap; } }
    .chip { display:inline-flex; align-items:center; gap:4px; padding:3px 10px 3px 6px; border-radius:999px; font-size:var(--text-xs); font-weight:600;
      mat-icon { font-size:16px; width:16px; height:16px; }
      &.ok { background: color-mix(in srgb, var(--color-success) 14%, transparent); color: var(--color-success); }
      &.none { background: color-mix(in srgb, var(--color-text) 7%, transparent); color: var(--color-text-2); } }
    .chev { color: var(--color-text-3); }
    .ig-body { padding: 4px 16px 16px; border-top:1px solid var(--color-line); }
    .ig-fields { display:grid; grid-template-columns: repeat(auto-fill, minmax(320px, 1fr)); gap:12px 16px; padding-top:14px; }
    .ig-field mat-form-field { width:100%; }
    .ig-field code { font-size:.85em; background: color-mix(in srgb, var(--color-text) 6%, transparent); padding:1px 5px; border-radius:4px; }
    .hint { display:block; color: var(--color-text-3); font-size:var(--text-xs); margin:4px 0 0 2px; }
    .src { font-weight:600; &.admin { color: var(--color-success); } &.cfg { color: var(--color-warning, #b26a00); } }
    .ig-test { margin-top:14px; display:flex; align-items:center; gap:8px; padding:10px 12px; border-radius:10px; font-size:var(--text-sm);
      small { margin-left:auto; color: var(--color-text-3); }
      &.ok { background: color-mix(in srgb, var(--color-success) 10%, transparent); color: var(--color-success); }
      &.bad { background: color-mix(in srgb, var(--color-danger) 10%, transparent); color: var(--color-danger); } }
    .ig-actions { display:flex; gap:8px; align-items:center; flex-wrap:wrap; margin-top:14px; .spacer { flex:1; } mat-spinner { display:inline-block; margin-right:6px; } }
    @media (max-width: 720px) { .ig-head { grid-template-columns: auto 1fr auto; } .ig-status { display:none; } }
  `]
})
export class IntegrationsComponent implements OnInit {
  private readonly http = inject(HttpClient);
  private readonly toast = inject(ToastService);
  private readonly confirm = inject(ConfirmService);
  private readonly api = `${environment.apiUrl}/admin/integrations`;

  readonly providers = signal<IntegrationProvider[]>([]);
  readonly loading = signal(false);
  readonly error = signal<string | null>(null);
  readonly open = signal<string | null>(null);
  readonly busy = signal<string | null>(null);
  readonly reveal = signal<Record<string, boolean>>({});
  readonly testResult = signal<Record<string, { ok: boolean; message: string; ms?: number }>>({});
  private drafts: Record<string, Draft> = {};

  ngOnInit(): void { this.load(); }

  load(): void {
    this.loading.set(true);
    this.http.get<{ providers: IntegrationProvider[]; error?: string }>(this.api).subscribe({
      next: r => {
        this.providers.set(r.providers);
        this.error.set(r.error || null);
        for (const p of r.providers) this.drafts[p.id] = this.fresh(p);
        this.loading.set(false);
      },
      error: e => { this.loading.set(false); this.toast.error(e?.error?.message || 'Could not load integrations'); }
    });
  }

  draft(p: IntegrationProvider): Draft { return this.drafts[p.id] ??= this.fresh(p); }

  private fresh(p: IntegrationProvider): Draft {
    const d: Draft = {};
    for (const f of p.fields) d[f.key] = f.secret ? (f.isSet ? UNCHANGED : '') : (f.value ?? (f.type === 'bool' ? 'false' : ''));
    return d;
  }

  toggle(p: IntegrationProvider): void { this.open.set(this.open() === p.id ? null : p.id); }
  hasAdminValues(p: IntegrationProvider): boolean { return p.fields.some(f => f.source === 'admin'); }

  /** Clicking into a masked secret clears the sentinel so the admin can paste straight away. */
  onSecretFocus(p: IntegrationProvider, f: IntegrationField): void {
    if (f.secret && this.draft(p)[f.key] === UNCHANGED) this.draft(p)[f.key] = '';
  }
  toggleReveal(p: IntegrationProvider, f: IntegrationField): void {
    const k = p.id + f.key; this.reveal.update(r => ({ ...r, [k]: !r[k] }));
  }

  save(p: IntegrationProvider): void {
    const values: Record<string, string> = {};
    const d = this.draft(p);
    for (const f of p.fields) {
      const v = (d[f.key] ?? '').trim();
      // Secret left blank after the admin focused it but typed nothing → treat as unchanged, not "clear".
      if (f.secret && v === '' && f.isSet && f.source === 'admin') { values[f.key] = UNCHANGED; continue; }
      values[f.key] = v;
    }
    this.busy.set('save:' + p.id);
    this.http.put<IntegrationProvider>(`${this.api}/${p.id}`, { values }).subscribe({
      next: up => { this.replace(up); this.busy.set(null); this.toast.done(`${p.name} saved — active now`); },
      error: e => { this.busy.set(null); this.toast.error(e?.error?.message || `Couldn't save ${p.name}`); }
    });
  }

  test(p: IntegrationProvider): void {
    this.busy.set('test:' + p.id);
    this.http.post<{ ok: boolean; message: string; ms?: number }>(`${this.api}/${p.id}/test`, {}).subscribe({
      next: r => { this.testResult.update(t => ({ ...t, [p.id]: r })); this.busy.set(null); },
      error: e => { this.testResult.update(t => ({ ...t, [p.id]: { ok: false, message: e?.error?.message || 'Request failed' } })); this.busy.set(null); }
    });
  }

  async clear(p: IntegrationProvider): Promise<void> {
    if (!(await this.confirm.ask({
      title: `Clear the admin values for ${p.name}?`,
      message: 'The keys saved here are removed. The app falls back to whatever is in the server config file — if there is nothing there, the integration stops working until a new key is saved.',
      confirmText: 'Clear', danger: true
    }))) return;
    const values: Record<string, string> = {};
    for (const f of p.fields) values[f.key] = '';
    this.busy.set('save:' + p.id);
    this.http.put<IntegrationProvider>(`${this.api}/${p.id}`, { values }).subscribe({
      next: up => { this.replace(up); this.busy.set(null); this.toast.done(`${p.name} admin values cleared`); },
      error: e => { this.busy.set(null); this.toast.error(e?.error?.message || `Couldn't clear ${p.name}`); }
    });
  }

  private replace(up: IntegrationProvider): void {
    this.providers.update(list => list.map(x => x.id === up.id ? up : x));
    this.drafts[up.id] = this.fresh(up);
    this.reveal.update(r => { const c = { ...r }; for (const k of Object.keys(c)) if (k.startsWith(up.id)) delete c[k]; return c; });
  }
}
