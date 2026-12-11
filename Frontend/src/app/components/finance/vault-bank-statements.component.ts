import { Component, OnInit, inject, signal, computed } from '@angular/core';
import { CommonModule } from '@angular/common';
import { FormsModule } from '@angular/forms';
import { MatIconModule } from '@angular/material/icon';
import { MatButtonModule } from '@angular/material/button';
import { MatTooltipModule } from '@angular/material/tooltip';
import { MatProgressSpinnerModule } from '@angular/material/progress-spinner';
import { ToastService } from '../../ui/toast.service';
import { ConfirmService } from '../../ui/confirm.service';
import { CreditorPacksService, VaultListing, VaultFile, VaultFolder, VaultShareLink, VaultDownloadRow } from '../../services/creditor-packs.service';

interface Tree { code: string; name: string; years: { year: string; months: { path: string; month: string; label: string; count: number; size: number }[] }[]; count: number }

/**
 * Finance → Vault → Bank statements. Folder tree Bank statements / company / year / month,
 * single-file and monthly-zip downloads (5-minute signed links, logged), and Treasury's share links.
 */
@Component({
  selector: 'app-vault-bank-statements',
  standalone: true,
  imports: [CommonModule, FormsModule, MatIconModule, MatButtonModule, MatTooltipModule, MatProgressSpinnerModule],
  template: `
  <section class="bs">
    <header>
      <h3><mat-icon>account_balance</mat-icon> Bank statements</h3>
      <small>Filed from the Cashflow tab as Bank statements / company / year / month. Downloads use a 5-minute link and are logged.</small>
      <span class="sp"></span>
      @if (listing()?.grants?.share) { <button mat-stroked-button (click)="showShares.set(!showShares())"><mat-icon>link</mat-icon> Share links @if (links().length) { ({{ activeLinks() }}) }</button> }
      <button aria-label="Refresh" mat-icon-button (click)="load()" matTooltip="Refresh"><mat-icon>refresh</mat-icon></button>
    </header>

    @if (!listing()) { <div class="state"><mat-spinner diameter="28"></mat-spinner></div> }
    @else if (!tree().length) { <p class="muted empty"><mat-icon>inbox</mat-icon> No statements filed yet. Upload one from Finance › Creditors › Cashflow.</p> }
    @else {
      <div class="cols">
        <!-- tree -->
        <nav class="tree">
          @for (c of tree(); track c.code) {
            <div class="co">
              <button type="button" class="node" (click)="openCo.set(openCo() === c.code ? null : c.code)"><mat-icon>{{ openCo() === c.code ? 'folder_open' : 'folder' }}</mat-icon> <b>{{ c.name }}</b> <small>{{ c.count }}</small></button>
              @if (openCo() === c.code) {
                @for (y of c.years; track y.year) {
                  <div class="yr"><span class="node static"><mat-icon>calendar_today</mat-icon> {{ y.year }}</span>
                    @for (m of y.months; track m.path) {
                      <button type="button" class="node mo" [class.on]="selPath() === m.path" (click)="select(m.path)"><mat-icon>description</mat-icon> {{ m.label }} <small>{{ m.count }}</small></button>
                    }
                  </div>
                }
              }
            </div>
          }
        </nav>

        <!-- files -->
        <div class="files">
          @if (!selPath()) { <p class="muted">Pick a month on the left.</p> }
          @else {
            <div class="bar">
              <b>{{ selPath() }}</b> <small class="muted">{{ selFiles().length }} file{{ selFiles().length === 1 ? '' : 's' }}</small>
              <span class="sp"></span>
              @if (listing()!.grants.download) { <button mat-stroked-button (click)="zip(selPath()!)" [disabled]="busy()"><mat-icon>folder_zip</mat-icon> Download month (zip)</button> }
              @if (listing()!.grants.share) { <button mat-stroked-button (click)="share(selPath()!)" [disabled]="busy()"><mat-icon>link</mat-icon> Share this month</button> }
            </div>
            <table>
              <thead><tr><th>File</th><th>Uploaded</th><th>By</th><th class="num">Size</th><th class="num">Downloads</th><th></th></tr></thead>
              <tbody>
                @for (f of selFiles(); track f.id) {
                  <tr>
                    <td><mat-icon class="fi">{{ icon(f.name) }}</mat-icon> {{ f.name }} @if (!f.linked) { <i class="pill" matTooltip="Not linked to a balance capture (the capture may have been deleted)">unlinked</i> }</td>
                    <td class="nowrap">{{ f.uploadedAt | date:'d MMM yyyy, HH:mm' }}</td>
                    <td>{{ f.uploadedBy || '—' }}</td>
                    <td class="num">{{ f.size / 1024 | number:'1.0-0' }} KB</td>
                    <td class="num">@if (listing()!.grants.log) { <button type="button" class="lnk" (click)="log(f)">{{ f.downloadCount }}</button> } @else { {{ f.downloadCount }} }</td>
                    <td class="nowrap">@if (listing()!.grants.download) { <button aria-label="Download" mat-icon-button (click)="download(f)" matTooltip="Download (link valid 5 minutes)"><mat-icon>download</mat-icon></button> }</td>
                  </tr>
                  @if (logFor() === f.id) {
                    <tr class="logrow"><td colspan="6">
                      @if (!logRows()) { <mat-spinner diameter="16"></mat-spinner> }
                      @else if (!logRows()!.length) { <span class="muted">Not downloaded yet.</span> }
                      @else { <ul>@for (d of logRows(); track d.id) { <li>{{ d.downloadedAt | date:'d MMM yyyy, HH:mm' }} — <b>{{ d.userName }}</b>@if (d.role) { ({{ d.role }}) }@if (d.shareLink) { via share link "{{ d.shareLink }}" }@if (d.ipAddress) { <small class="muted"> · {{ d.ipAddress }}</small> }</li> }</ul> }
                    </td></tr>
                  }
                }
              </tbody>
            </table>
          }
        </div>
      </div>
    }

    <!-- share links -->
    @if (showShares()) {
      <div class="shares">
        <h4><mat-icon>link</mat-icon> Share links <small class="muted">Time-limited (max 30 days), optional password, revocable. Downloads through a link are logged as "External".</small></h4>
        @if (!links().length) { <p class="muted">No share links yet. Pick a month and click "Share this month".</p> }
        @else {
          <table>
            <thead><tr><th>Folder</th><th>Label</th><th>Created</th><th>Expires</th><th class="num">Downloads</th><th>Status</th><th></th></tr></thead>
            <tbody>
              @for (l of links(); track l.id) {
                <tr [class.off]="!l.active">
                  <td>{{ l.folderPath }}</td><td>{{ l.label || '—' }}</td><td class="nowrap">{{ l.createdAt | date:'d MMM' }} · {{ l.createdByName }}</td><td class="nowrap">{{ l.expiresAt | date:'d MMM yyyy, HH:mm' }}</td>
                  <td class="num">{{ l.downloadCount }}</td>
                  <td>@if (l.revokedAt) { <span class="pill">revoked</span> } @else if (!l.active) { <span class="pill">expired</span> } @else { <span class="pill ok">active</span> } @if (l.hasPassword) { <mat-icon class="fi" matTooltip="Password protected">lock</mat-icon> }</td>
                  <td class="nowrap">
                    @if (l.active) {
                      <button aria-label="Copy link" mat-icon-button (click)="copy(l.url)" matTooltip="Copy link"><mat-icon>content_copy</mat-icon></button>
                      <button aria-label="Revoke" mat-icon-button (click)="revoke(l)" matTooltip="Revoke"><mat-icon>link_off</mat-icon></button>
                    }
                  </td>
                </tr>
              }
            </tbody>
          </table>
        }
      </div>
    }
  </section>
  `,
  styles: [`
    :host { display: block; margin-top: var(--space-4); }
    .muted { color: var(--color-text-3); } .sp { flex: 1; } .nowrap { white-space: nowrap; } .num { text-align: right; font-family: var(--font-mono); }
    .bs { background: var(--color-surface); border: 1px solid var(--color-line); border-radius: var(--radius-lg); padding: var(--space-4);
      header { display: flex; align-items: center; gap: var(--space-2); flex-wrap: wrap; margin-bottom: var(--space-3); h3 { margin: 0; font-size: var(--text-md); display: flex; align-items: center; gap: 6px; mat-icon { color: var(--color-primary); } } small { color: var(--color-text-3); } } }
    .state { display: grid; place-items: center; padding: var(--space-4); } .empty { display: flex; align-items: center; gap: 6px; }
    .cols { display: grid; grid-template-columns: 280px 1fr; gap: var(--space-3); @media (max-width: 900px) { grid-template-columns: 1fr; } }
    .tree { border: 1px solid var(--color-line); border-radius: var(--radius-md); padding: 6px; max-height: 480px; overflow: auto; font-size: var(--text-sm);
      .node { display: flex; align-items: center; gap: 6px; width: 100%; text-align: left; padding: 5px 8px; border: 0; background: none; font: inherit; color: var(--color-text); border-radius: var(--radius-sm); cursor: pointer; mat-icon { font-size: 18px; width: 18px; height: 18px; color: var(--color-text-3); } small { margin-left: auto; color: var(--color-text-3); font-size: var(--text-xs); } &:hover { background: var(--color-surface-2); } &.on { background: var(--color-primary-soft); color: var(--color-primary); mat-icon { color: var(--color-primary); } } &.static { cursor: default; color: var(--color-text-2); font-size: var(--text-xs); text-transform: uppercase; letter-spacing: .04em; &:hover { background: none; } } }
      .yr { padding-left: 16px; } .mo { padding-left: 24px; } }
    .files { min-width: 0; .bar { display: flex; align-items: center; gap: 8px; flex-wrap: wrap; margin-bottom: 8px; } }
    table { width: 100%; border-collapse: collapse; font-size: var(--text-sm); th, td { padding: 6px 8px; text-align: left; vertical-align: middle; border-bottom: 1px solid var(--color-line); } th { font-size: var(--text-xs); text-transform: uppercase; letter-spacing: .04em; color: var(--color-text-3); } th.num { text-align: right; } }
    .fi { font-size: 16px; width: 16px; height: 16px; vertical-align: -3px; color: var(--color-primary); margin-right: 3px; }
    .pill { display: inline-block; font-style: normal; padding: 0 7px; border-radius: 999px; font-size: 10px; font-weight: 700; background: var(--color-surface-3); color: var(--color-text-2); margin-left: 4px; &.ok { background: var(--color-success-soft, #eefaf0); color: var(--color-success, #1b7f3b); } }
    .lnk { font: inherit; font-family: var(--font-mono); color: var(--color-primary); background: none; border: 0; padding: 0; cursor: pointer; text-decoration: underline; }
    .logrow td { background: var(--color-surface-2); font-size: var(--text-xs); ul { margin: 0; padding-left: 18px; } }
    .shares { margin-top: var(--space-4); border-top: 1px solid var(--color-line); padding-top: var(--space-3); h4 { display: flex; align-items: center; gap: 6px; margin: 0 0 8px; font-size: var(--text-sm); flex-wrap: wrap; mat-icon { color: var(--color-primary); font-size: 18px; width: 18px; height: 18px; } small { font-weight: 400; } } tr.off { opacity: .6; } }
  `]
})
export class VaultBankStatementsComponent implements OnInit {
  private api = inject(CreditorPacksService);
  private toast = inject(ToastService);
  private confirm = inject(ConfirmService);
  listing = signal<VaultListing | null>(null);
  links = signal<VaultShareLink[]>([]);
  showShares = signal(false);
  openCo = signal<string | null>(null);
  selPath = signal<string | null>(null);
  busy = signal(false);
  logFor = signal<number | null>(null);
  logRows = signal<VaultDownloadRow[] | null>(null);

  tree = computed<Tree[]>(() => {
    const folders = this.listing()?.folders ?? []; const byCo = new Map<string, Tree>();
    for (const f of folders) {
      const [, code, year, month] = f.path.split('/'); if (!code || !year || !month) continue;
      let t = byCo.get(code); if (!t) { t = { code, name: f.companyName || code, years: [], count: 0 }; byCo.set(code, t); }
      let y = t.years.find(x => x.year === year); if (!y) { y = { year, months: [] }; t.years.push(y); }
      y.months.push({ path: f.path, month, label: new Date(Number(year), Number(month) - 1, 1).toLocaleDateString('en-ZA', { month: 'long' }), count: f.count, size: f.size });
      t.count += f.count;
    }
    const out = [...byCo.values()].sort((a, b) => a.name.localeCompare(b.name));
    out.forEach(t => { t.years.sort((a, b) => b.year.localeCompare(a.year)); t.years.forEach(y => y.months.sort((a, b) => b.month.localeCompare(a.month))); });
    return out;
  });
  selFiles = computed<VaultFile[]>(() => (this.listing()?.files ?? []).filter(f => f.folderPath === this.selPath()).sort((a, b) => b.uploadedAt.localeCompare(a.uploadedAt)));
  activeLinks = computed(() => this.links().filter(l => l.active).length);

  ngOnInit(): void { this.load(); }
  load(): void {
    this.api.vaultFiles().subscribe({ next: l => { this.listing.set(l); if (l.grants.share) this.api.vaultShareLinks().subscribe({ next: x => this.links.set(x), error: () => { } }); }, error: e => this.toast.error(e?.error?.message || "Couldn't open bank statements.") });
  }
  select(path: string): void { this.selPath.set(path); this.logFor.set(null); }
  icon(name: string): string { const e = name.split('.').pop()?.toLowerCase(); return e === 'pdf' ? 'picture_as_pdf' : e === 'csv' || e === 'xls' || e === 'xlsx' ? 'table_chart' : e === 'png' || e === 'jpg' || e === 'jpeg' ? 'image' : 'description'; }
  download(f: VaultFile): void { this.api.vaultDownload(f.id).subscribe({ next: d => { window.open(d.url, '_blank'); setTimeout(() => this.load(), 1500); }, error: e => this.toast.error(e?.error?.message || "Couldn't prepare the download.") }); }
  zip(path: string): void { this.busy.set(true); this.api.vaultZip({ path }).subscribe({ next: d => { this.busy.set(false); window.open(d.url, '_blank'); }, error: e => { this.busy.set(false); this.toast.error(e?.error?.message || "Couldn't build the zip."); } }); }
  log(f: VaultFile): void {
    if (this.logFor() === f.id) { this.logFor.set(null); return; }
    this.logFor.set(f.id); this.logRows.set(null);
    this.api.vaultDownloadLog(f.id).subscribe({ next: l => this.logRows.set(l.rows), error: () => { this.logFor.set(null); this.toast.error("Couldn't load the download log."); } });
  }
  async share(path: string): Promise<void> {
    const r = await this.confirm.askForm({
      title: 'Share this month', message: `Creates a link to ${path}. Anyone with the link can download the files until it expires or you revoke it.`, confirmText: 'Create link',
      fields: [
        { key: 'label', label: 'Label (who it is for)', type: 'text', placeholder: 'e.g. Auditors — Nov 2026' },
        { key: 'days', label: 'Valid for (days, max 30)', type: 'number', value: 7, required: true, min: 1 },
        { key: 'password', label: 'Password (optional)', type: 'text', placeholder: 'Leave blank for none' },
      ]
    });
    if (!r) return;
    const days = Math.min(30, Math.max(1, Number(r['days']) || 7));
    this.busy.set(true);
    this.api.createShareLink({ folderPath: path, days, label: (r['label'] as string) || null, password: (r['password'] as string) || null }).subscribe({
      next: l => { this.busy.set(false); this.links.update(x => [{ ...l, active: true, createdAt: new Date().toISOString(), downloadCount: 0 }, ...x]); this.showShares.set(true); this.copy(l.url); },
      error: e => { this.busy.set(false); this.toast.error(e?.error?.message || "Couldn't create the link."); }
    });
  }
  copy(url: string): void { navigator.clipboard?.writeText(url).then(() => this.toast.done('Link copied'), () => this.toast.info(url)); }
  async revoke(l: VaultShareLink): Promise<void> {
    if (!(await this.confirm.ask({ title: 'Revoke this link?', message: 'Anyone holding it will no longer be able to download.', confirmText: 'Revoke', danger: true }))) return;
    this.api.revokeShareLink(l.id).subscribe({ next: () => { this.links.update(x => x.map(y => y.id === l.id ? { ...y, active: false, revokedAt: new Date().toISOString() } : y)); this.toast.done('Link revoked'); }, error: e => this.toast.error(e?.error?.message || "Couldn't revoke.") });
  }
}
