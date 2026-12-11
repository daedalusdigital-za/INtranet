import { Component, OnInit, OnDestroy, signal, computed, inject, effect } from '@angular/core';
import { CommonModule } from '@angular/common';
import { FormsModule } from '@angular/forms';
import { MatIconModule } from '@angular/material/icon';
import { HttpClient, HttpHeaders } from '@angular/common/http';
import { DomSanitizer, SafeHtml } from '@angular/platform-browser';
import { sanitizeUntrustedHtml } from '../../utils/sanitize-html';
import { RouterLink } from '@angular/router';
import { NavbarComponent } from '../shared/navbar/navbar.component';
import { AuthService } from '../../services/auth.service';
import { environment } from '../../../environments/environment';
import { ArchiveHit, ArchiveQuery, ArchiveSearchOutcome, ArchiveSearchResult, ArchiveWellyBridge, parseArchiveQuery } from './archive-search';

interface CompanyInfo { key: string; label: string; exists: boolean; archiveCount: number; }
interface ArchiveFile { name: string; relativePath: string; sizeBytes: number; modified?: string; }
/** An archive Overseer (or an admin) linked to the signed-in user. Opened with company=mine, file=id. */
interface MyArchive { id: number; fileName: string; company?: string; sizeBytes: number; fileModifiedAt?: string; status: string; detectedOwnerEmail?: string; }
interface FolderNode { name: string; path: string; count: number; unread: number; children: FolderNode[]; }
interface MessageSummary { index: number; subject: string; from: string; to: string; date?: string; isRead: boolean; hasAttachments: boolean; }
interface MessagePage { total: number; page: number; pageSize: number; totalPages: number; items: MessageSummary[]; }
interface AttachmentInfo { attIndex: number; fileName: string; size: number; }
interface MessageDetail { index: number; subject: string; from: string; to: string; cc: string; date?: string; htmlBody?: string; textBody?: string; hasAttachments: boolean; attachments: AttachmentInfo[]; }

@Component({
  selector: 'app-archives',
  standalone: true,
  imports: [CommonModule, FormsModule, MatIconModule, NavbarComponent, RouterLink],
  templateUrl: './archives.component.html',
  styleUrls: ['./archives.component.scss']
})
export class ArchivesComponent implements OnInit, OnDestroy {
  private http = inject(HttpClient);
  private sanitizer = inject(DomSanitizer);
  private api = `${environment.apiUrl}/archives`;
  private bridge = inject(ArchiveWellyBridge);
  private auth = inject(AuthService);
  isAdmin = this.auth.isAdmin;

  /** 'mine' = the archives linked to me (default, no code); 'all' = every archive behind the shared code. */
  mode = signal<'mine' | 'all'>('mine');
  myArchives = signal<MyArchive[]>([]);
  myLoaded = signal(false);

  // State machine: locked -> companies -> files -> browse
  password = signal('');
  unlocked = signal(false);
  unlockError = signal('');
  loading = signal(false);
  error = signal('');

  companies = signal<CompanyInfo[]>([]);
  selectedCompany = signal<CompanyInfo | null>(null);

  files = signal<ArchiveFile[]>([]);
  selectedFile = signal<ArchiveFile | null>(null);

  folders = signal<FolderNode[]>([]);
  selectedFolder = signal<FolderNode | null>(null);

  messages = signal<MessagePage | null>(null);
  page = signal(1);
  search = signal('');

  selectedMessage = signal<MessageDetail | null>(null);

  // Ask Welly: whole-archive search by subject and/or sender (server-side, every folder).
  wellyText = signal('');
  wellyQuery = signal<ArchiveQuery | null>(null);
  wellyResult = signal<ArchiveSearchResult | null>(null);
  wellyBusy = signal(false);
  wellyError = signal('');
  /** folderPath + index of the hit open in the reader, to highlight its row. */
  openedHit = signal<string | null>(null);
  get wellyModel(): string { return this.wellyText(); }
  set wellyModel(v: string) { this.wellyText.set(v); }
  /** Live read of the box, so people see how Welly understood it before searching. */
  wellyPreview = computed(() => this.wellyText().trim() ? parseArchiveQuery(this.wellyText()) : null);

  view = computed<'mine' | 'locked' | 'companies' | 'files' | 'browse'>(() => {
    if (this.mode() === 'mine') return this.selectedFile() ? 'browse' : 'mine';
    if (!this.unlocked()) return 'locked';
    if (!this.selectedCompany()) return 'companies';
    if (!this.selectedFile()) return 'files';
    return 'browse';
  });

  constructor() {
    // While an archive is open, Welly in the chat can search it (through this page, so the password gate holds).
    effect(() => {
      const c = this.selectedCompany(), f = this.selectedFile();
      if ((this.unlocked() || this.mode() === 'mine') && c && f) this.bridge.register(`${c.label} · ${f.name}`, q => this.runWellySearch(q));
      else this.bridge.unregister();
    }, { allowSignalWrites: true });
  }

  ngOnInit(): void { this.loadMine(); }

  loadMine(): void {
    this.loading.set(true); this.error.set('');
    this.http.get<MyArchive[]>(`${environment.apiUrl}/archive-links/mine`).subscribe({
      next: list => { this.myArchives.set(list); this.myLoaded.set(true); this.loading.set(false); },
      error: () => { this.error.set('Could not load your archives.'); this.myLoaded.set(true); this.loading.set(false); }
    });
  }

  pickMine(a: MyArchive): void {
    this.selectedCompany.set({ key: 'mine', label: 'My archives', exists: true, archiveCount: this.myArchives().length });
    this.pickFile({ name: a.fileName, relativePath: String(a.id), sizeBytes: a.sizeBytes, modified: a.fileModifiedAt });
  }

  /** Switch to the full archive browser (asks for the shared archives code). */
  browseAll(): void { this.backToCompanies(); this.mode.set('all'); }
  backToMine(): void { this.backToCompanies(); this.mode.set('mine'); }

  ngOnDestroy(): void { this.bridge.unregister(); }

  // ngModel bridges to signals
  get passwordModel(): string { return this.password(); }
  set passwordModel(v: string) { this.password.set(v); }
  get searchModel(): string { return this.search(); }
  set searchModel(v: string) { this.search.set(v); }

  private headers(): HttpHeaders {
    return new HttpHeaders({ 'X-Archive-Password': this.password() });
  }

  unlock(): void {
    this.unlockError.set('');
    const pw = this.password().trim();
    if (!pw) { this.unlockError.set('Enter the archives password.'); return; }
    this.loading.set(true);
    this.http.post(`${this.api}/unlock`, { password: pw }).subscribe({
      next: () => { this.unlocked.set(true); this.loading.set(false); this.loadCompanies(); },
      error: () => { this.unlockError.set('Incorrect password.'); this.loading.set(false); }
    });
  }

  loadCompanies(): void {
    this.loading.set(true); this.error.set('');
    this.http.get<CompanyInfo[]>(`${this.api}/companies`, { headers: this.headers() }).subscribe({
      next: c => { this.companies.set(c); this.loading.set(false); },
      error: () => { this.error.set('Could not load companies.'); this.loading.set(false); }
    });
  }

  pickCompany(c: CompanyInfo): void {
    if (!c.exists) return;
    this.selectedCompany.set(c);
    this.files.set([]); this.selectedFile.set(null);
    this.loading.set(true); this.error.set('');
    this.http.get<ArchiveFile[]>(`${this.api}/files`, { headers: this.headers(), params: { company: c.key } }).subscribe({
      next: f => { this.files.set(f); this.loading.set(false); },
      error: () => { this.error.set('Could not load archives.'); this.loading.set(false); }
    });
  }

  pickFile(f: ArchiveFile): void {
    this.selectedFile.set(f);
    this.clearWelly();
    this.folders.set([]); this.selectedFolder.set(null);
    this.messages.set(null); this.selectedMessage.set(null);
    this.loading.set(true); this.error.set('');
    const company = this.selectedCompany()!.key;
    this.http.get<FolderNode[]>(`${this.api}/folders`, { headers: this.headers(), params: { company, file: f.relativePath } }).subscribe({
      next: t => { this.folders.set(t); this.loading.set(false); const first = this.firstWithMail(t); if (first) this.pickFolder(first); },
      error: () => { this.error.set('Could not open this archive.'); this.loading.set(false); }
    });
  }

  private firstWithMail(nodes: FolderNode[]): FolderNode | null {
    for (const n of nodes) {
      if (n.count > 0) return n;
      const c = this.firstWithMail(n.children);
      if (c) return c;
    }
    return nodes.length ? nodes[0] : null;
  }

  pickFolder(f: FolderNode): void {
    this.selectedFolder.set(f);
    this.wellyResult.set(null); this.wellyQuery.set(null); this.openedHit.set(null);
    this.page.set(1); this.selectedMessage.set(null);
    this.loadMessages();
  }

  loadMessages(): void {
    const company = this.selectedCompany()!.key;
    const file = this.selectedFile()!.relativePath;
    const folder = this.selectedFolder()!.path;
    this.loading.set(true); this.error.set('');
    this.http.get<MessagePage>(`${this.api}/messages`, {
      headers: this.headers(),
      params: { company, file, folder, page: this.page(), pageSize: 50, search: this.search() }
    }).subscribe({
      next: m => { this.messages.set(m); this.loading.set(false); },
      error: () => { this.error.set('Could not load messages.'); this.loading.set(false); }
    });
  }

  openMessage(m: MessageSummary): void {
    const company = this.selectedCompany()!.key;
    const file = this.selectedFile()!.relativePath;
    const folder = this.selectedFolder()!.path;
    this.loading.set(true);
    this.http.get<MessageDetail>(`${this.api}/message`, {
      headers: this.headers(),
      params: { company, file, folder, index: m.index }
    }).subscribe({
      next: d => { this.selectedMessage.set(d); this.loading.set(false); },
      error: () => { this.error.set('Could not open message.'); this.loading.set(false); }
    });
  }

  // ── Ask Welly ─────────────────────────────────────────────────────────

  askWelly(): void {
    const text = this.wellyText().trim();
    if (!text) return;
    this.runWellySearch(parseArchiveQuery(text));
  }

  /** Search the whole open archive. Used by the box on this page and by Welly in the chat. */
  runWellySearch(q: ArchiveQuery): Promise<ArchiveSearchOutcome> {
    const c = this.selectedCompany(), f = this.selectedFile();
    if (!c || !f) return Promise.resolve({ ok: false, summary: 'Open an archive first.', query: q });
    if (!q.subject && !q.from) {
      this.wellyError.set('Tell me a subject or a sender, e.g. "from john@acme.co.za about invoice".');
      return Promise.resolve({ ok: false, summary: 'Tell me a subject or a sender to look for, e.g. "emails from john@acme.co.za about invoice".', query: q });
    }
    this.wellyQuery.set(q);
    this.wellyBusy.set(true); this.wellyError.set(''); this.wellyResult.set(null);
    const params: Record<string, string> = { company: c.key, file: f.relativePath };
    if (q.subject) params['subject'] = q.subject;
    if (q.from) params['from'] = q.from;
    return new Promise(resolve => {
      this.http.get<ArchiveSearchResult>(`${this.api}/search`, { headers: this.headers(), params }).subscribe({
        next: r => {
          this.wellyResult.set(r); this.wellyBusy.set(false);
          resolve({ ok: true, summary: this.describe(q, r, f.name), query: q, result: r });
        },
        error: e => {
          const msg = e?.error?.error || 'Could not search this archive.';
          this.wellyError.set(msg); this.wellyBusy.set(false);
          resolve({ ok: false, summary: msg, query: q });
        }
      });
    });
  }

  describe(q: ArchiveQuery, r: ArchiveSearchResult, archive: string): string {
    const what = [q.subject ? `subject "${q.subject}"` : '', q.from ? `from "${q.from}"` : ''].filter(Boolean).join(' and ');
    if (!r.total) return `No emails with ${what} in ${archive}${r.timedOut ? ' (I stopped early: the archive is very large)' : ''}.`;
    const shown = r.shown < r.total ? ` (showing the newest ${r.shown})` : '';
    return `Found ${r.total} email${r.total === 1 ? '' : 's'} with ${what} in ${archive}${shown}. They're listed on the archives page; click one to open it.`
      + (r.timedOut ? ' I stopped early because the archive is very large, so there may be more.' : '');
  }

  clearWelly(): void {
    this.wellyResult.set(null); this.wellyQuery.set(null); this.wellyError.set(''); this.openedHit.set(null);
  }

  hitKey(h: ArchiveHit): string { return `${h.folderPath}#${h.index}`; }

  openHit(h: ArchiveHit): void {
    const node = this.findNode(this.folders(), h.folderPath);
    if (node) this.selectedFolder.set(node);
    this.openedHit.set(this.hitKey(h));
    const c = this.selectedCompany()!.key, file = this.selectedFile()!.relativePath;
    this.loading.set(true);
    this.http.get<MessageDetail>(`${this.api}/message`, {
      headers: this.headers(), params: { company: c, file, folder: h.folderPath, index: h.index }
    }).subscribe({
      next: d => { this.selectedMessage.set(d); this.loading.set(false); },
      error: () => { this.error.set('Could not open message.'); this.loading.set(false); }
    });
  }

  private findNode(nodes: FolderNode[], path: string): FolderNode | null {
    for (const n of nodes) {
      if (n.path.toLowerCase() === path.toLowerCase()) return n;
      const c = this.findNode(n.children, path);
      if (c) return c;
    }
    return null;
  }

  doSearch(): void { this.page.set(1); this.loadMessages(); }

  nextPage(): void { const m = this.messages(); if (m && this.page() < m.totalPages) { this.page.update(p => p + 1); this.loadMessages(); } }
  prevPage(): void { if (this.page() > 1) { this.page.update(p => p - 1); this.loadMessages(); } }

  backToCompanies(): void { this.clearWelly(); this.selectedCompany.set(null); this.selectedFile.set(null); this.files.set([]); this.folders.set([]); this.messages.set(null); this.selectedMessage.set(null); }
  backToFiles(): void { if (this.mode() === 'mine') this.selectedCompany.set(null); this.clearWelly(); this.selectedFile.set(null); this.folders.set([]); this.messages.set(null); this.selectedMessage.set(null); }

  /** Archived (external) mail HTML: purified with DOMPurify before being marked trusted. */
  safeHtml(html: string): SafeHtml { return this.sanitizer.bypassSecurityTrustHtml(sanitizeUntrustedHtml(html)); }

  openAttachment(a: AttachmentInfo): void {
    const d = this.selectedMessage();
    if (!d) return;
    const company = this.selectedCompany()!.key;
    const file = this.selectedFile()!.relativePath;
    const folder = this.selectedFolder()!.path;
    this.loading.set(true);
    this.http.get(`${this.api}/attachment`, {
      headers: this.headers(),
      params: { company, file, folder, index: d.index, att: a.attIndex },
      responseType: 'blob'
    }).subscribe({
      next: blob => {
        this.loading.set(false);
        const url = URL.createObjectURL(blob);
        window.open(url, '_blank');
        // Revoke later to allow the new tab to load.
        setTimeout(() => URL.revokeObjectURL(url), 60000);
      },
      error: () => { this.loading.set(false); this.error.set('Could not open attachment.'); }
    });
  }

  formatSize(bytes: number): string {
    if (bytes >= 1024 * 1024 * 1024) return (bytes / 1024 / 1024 / 1024).toFixed(1) + ' GB';
    if (bytes >= 1024 * 1024) return (bytes / 1024 / 1024).toFixed(0) + ' MB';
    if (bytes >= 1024) return (bytes / 1024).toFixed(0) + ' KB';
    return bytes + ' B';
  }
}
