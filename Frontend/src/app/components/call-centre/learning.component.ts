import { Component, Input, OnChanges, computed, inject, signal } from '@angular/core';
import { CommonModule } from '@angular/common';
import { FormsModule } from '@angular/forms';
import { MatIconModule } from '@angular/material/icon';
import { MatButtonModule } from '@angular/material/button';
import { MatButtonToggleModule } from '@angular/material/button-toggle';
import { MatCheckboxModule } from '@angular/material/checkbox';
import { MatTooltipModule } from '@angular/material/tooltip';
import { MatSnackBar } from '@angular/material/snack-bar';
import { CallCentreService, CallCentreFilters, CcArticle, CcMe, CcTraining, CC_COMPANIES, errText } from '../../services/call-centre.service';

/** Training material (files, links, videos, with "required" items agents tick off) and the knowledge base (scripts, FAQs). */
@Component({
  selector: 'app-cc-learning',
  standalone: true,
  imports: [CommonModule, FormsModule, MatIconModule, MatButtonModule, MatButtonToggleModule, MatCheckboxModule, MatTooltipModule],
  styleUrls: ['./cc-shared.scss'],
  template: `
    <div class="cc-toolbar">
      <mat-button-toggle-group [value]="sub()" (change)="sub.set($event.value)" aria-label="Section">
        <mat-button-toggle value="training"><mat-icon>school</mat-icon> Training</mat-button-toggle>
        <mat-button-toggle value="kb"><mat-icon>menu_book</mat-icon> Knowledge base</mat-button-toggle>
      </mat-button-toggle-group>
      <span class="cc-spacer"></span>
      @if (me.isSupervisor) {
        @if (sub() === 'training') { <button mat-flat-button color="primary" (click)="adding.set(!adding())"><mat-icon>add</mat-icon>Add training</button> }
        @else { <button mat-flat-button color="primary" (click)="newArticle()"><mat-icon>add</mat-icon>New article</button> }
      }
    </div>

    @if (sub() === 'training') {
      @if (adding()) {
        <div class="cc-card form">
          <label class="cc-field full">Title *<input class="cc-input" [(ngModel)]="t.title" /></label>
          <label class="cc-field">Category<input class="cc-input" [(ngModel)]="t.category" placeholder="Products, Sales skills, Systems…" list="cc-cats" /></label>
          <label class="cc-field">Company
            <select class="cc-select" [(ngModel)]="t.company"><option value="">All</option>@for (c of companies; track c) { <option [value]="c">{{ c }}</option> }</select></label>
          <label class="cc-field full">Link (or attach a file below)<input class="cc-input" [(ngModel)]="t.url" placeholder="https://…" /></label>
          <label class="cc-field full">File<input type="file" (change)="t.file = $any($event.target).files?.[0] ?? null" /></label>
          <label class="cc-field full">Description<textarea class="cc-textarea" [(ngModel)]="t.description"></textarea></label>
          <mat-checkbox [(ngModel)]="t.required">Every agent must do this</mat-checkbox>
          <div class="cc-row"><span class="cc-spacer"></span><button mat-button (click)="adding.set(false)">Cancel</button>
            <button mat-flat-button color="primary" (click)="addTraining()" [disabled]="!t.title.trim() || (!t.url.trim() && !t.file) || busy()">Save</button></div>
        </div>
      }
      <datalist id="cc-cats">@for (c of trainingCats(); track c) { <option [value]="c"></option> }</datalist>
      @if (!training().length) { <div class="cc-card cc-empty"><mat-icon>school</mat-icon>No training yet.</div> }
      <div class="cc-grid">
        @for (g of trainingGroups(); track g.cat) {
          <div class="cc-card">
            <h3><mat-icon>folder</mat-icon>{{ g.cat }}</h3>
            <div class="cc-list">
              @for (i of g.items; track i.id) {
                <div class="cc-item">
                  <mat-checkbox [checked]="i.completedByMe" (change)="complete(i, $event.checked)" [matTooltip]="i.completedByMe ? 'Done' : 'Mark as done'"></mat-checkbox>
                  <mat-icon class="k">{{ i.kind === 'video' ? 'smart_display' : i.kind === 'file' ? 'description' : 'link' }}</mat-icon>
                  <div class="main">
                    <div class="title">
                      @if (i.hasFile) { <button class="cc-link" (click)="openFile(i)">{{ i.title }}</button> }
                      @else { <a class="cc-link" [href]="i.url" target="_blank" rel="noopener">{{ i.title }}</a> }
                      @if (i.required) { <span class="cc-pill warn">required</span> }
                      @if (i.company) { <span class="cc-pill">{{ i.company }}</span> }
                    </div>
                    @if (i.description) { <div class="text">{{ i.description }}</div> }
                    @if (me.isSupervisor) { <div class="meta">{{ i.completedCount }} of {{ i.agentCount }} agents done</div> }
                  </div>
                  @if (me.isSupervisor) { <button mat-icon-button (click)="removeTraining(i)" matTooltip="Delete"><mat-icon>delete</mat-icon></button> }
                </div>
              }
            </div>
          </div>
        }
      </div>
    } @else {
      <div class="kb">
        <div class="cc-card list">
          <input class="cc-input" [(ngModel)]="kbQ" (keyup.enter)="loadArticles()" placeholder="Search scripts, FAQs…" aria-label="Search articles" />
          @for (a of articles(); track a.id) {
            <button class="art" [class.sel]="a.id === current()?.id" (click)="open(a)">
              <strong>{{ a.title }}</strong><span class="cc-muted">{{ a.category || 'General' }} @if (a.company) { · {{ a.company }} }</span>
            </button>
          }
          @if (!articles().length) { <div class="cc-muted">No articles.</div> }
        </div>
        <div class="cc-card">
          @if (editing()) {
            <div class="form">
              <label class="cc-field full">Title *<input class="cc-input" [(ngModel)]="art.title" /></label>
              <label class="cc-field">Category<input class="cc-input" [(ngModel)]="art.category" placeholder="Scripts, Objections, Products…" /></label>
              <label class="cc-field">Company
                <select class="cc-select" [(ngModel)]="art.company"><option value="">All</option>@for (c of companies; track c) { <option [value]="c">{{ c }}</option> }</select></label>
              <label class="cc-field full">Text *<textarea class="cc-textarea tall" [(ngModel)]="art.body"></textarea></label>
              <label class="cc-field full">Tags<input class="cc-input" [(ngModel)]="art.tags" placeholder="gloves, price, delivery" /></label>
              <div class="cc-row full"><span class="cc-muted">Saved articles also teach the intranet's AI assistant.</span><span class="cc-spacer"></span>
                <button mat-button (click)="editing.set(false)">Cancel</button>
                <button mat-flat-button color="primary" (click)="saveArticle()" [disabled]="!art.title.trim() || !art.body.trim() || busy()">Save</button></div>
            </div>
          } @else if (current()) { @let a = current()!;
            <div class="cc-row"><h2 class="a-title">{{ a.title }}</h2><span class="cc-spacer"></span>
              @if (me.isSupervisor) { <button mat-icon-button (click)="edit(a)" matTooltip="Edit"><mat-icon>edit</mat-icon></button>
                <button mat-icon-button (click)="removeArticle(a)" matTooltip="Delete"><mat-icon>delete</mat-icon></button> }</div>
            <div class="cc-muted">{{ a.category || 'General' }} · updated {{ a.updatedAt | date:'d MMM yyyy' }} @if (a.updatedByName) { by {{ a.updatedByName }} }</div>
            <div class="body">{{ a.body }}</div>
            @if (a.tags) { <div class="cc-row">@for (t of a.tags.split(','); track $index) { <span class="cc-pill">{{ t.trim() }}</span> }</div> }
          } @else { <div class="cc-empty"><mat-icon>menu_book</mat-icon>Pick an article.</div> }
        </div>
      </div>
    }
  `,
  styles: [`
    .form { display: grid; grid-template-columns: 1fr 1fr; gap: 10px; margin-bottom: 14px; }
    .form .full { grid-column: 1 / -1; }
    .k { color: var(--color-text-3); }
    .kb { display: grid; grid-template-columns: 300px 1fr; gap: 14px; align-items: start; }
    .list { display: grid; gap: 4px; }
    .art { text-align: left; display: grid; gap: 2px; border: 1px solid transparent; background: none; border-radius: var(--radius-sm); padding: 8px; cursor: pointer; font: inherit; color: var(--color-text); }
    .art:hover { background: var(--color-surface-2); } .art.sel { border-color: var(--color-primary); background: var(--color-primary-soft); }
    .a-title { margin: 0; font-size: var(--text-xl); }
    .body { white-space: pre-wrap; line-height: 1.55; margin: 12px 0; }
    .tall { min-height: 260px; }
    @media (max-width: 900px) { .kb { grid-template-columns: 1fr; } }
  `],
})
export class LearningComponent implements OnChanges {
  @Input({ required: true }) me!: CcMe;
  @Input() filters: CallCentreFilters = {};

  private api = inject(CallCentreService);
  private snack = inject(MatSnackBar);
  readonly companies = CC_COMPANIES;
  sub = signal<'training' | 'kb'>('training');
  training = signal<CcTraining[]>([]);
  articles = signal<CcArticle[]>([]);
  current = signal<CcArticle | null>(null);
  adding = signal(false); editing = signal(false); busy = signal(false);
  t = { title: '', category: '', company: '', url: '', description: '', required: false, file: null as File | null };
  art: { id?: number; title: string; category: string; company: string; body: string; tags: string } = { title: '', category: '', company: '', body: '', tags: '' };
  kbQ = '';

  trainingCats = computed(() => [...new Set(this.training().map(t => t.category).filter((c): c is string => !!c))]);
  trainingGroups = computed(() => {
    const m = new Map<string, CcTraining[]>();
    for (const i of this.training()) { const k = i.category || 'General'; m.set(k, [...(m.get(k) ?? []), i]); }
    return [...m.entries()].map(([cat, items]) => ({ cat, items }));
  });

  ngOnChanges(): void { this.loadTraining(); this.loadArticles(); }
  private fail = (e: any) => { this.busy.set(false); this.snack.open(errText(e), 'OK', { duration: 5000 }); };

  loadTraining(): void { this.api.training({ company: this.filters.company }).subscribe({ next: t => this.training.set(t), error: this.fail }); }
  loadArticles(): void {
    this.api.articles({ q: this.kbQ.trim() || undefined, company: this.filters.company }).subscribe({
      next: a => { this.articles.set(a); const c = this.current(); this.current.set(c ? a.find(x => x.id === c.id) ?? null : a[0] ?? null); }, error: this.fail,
    });
  }

  addTraining(): void {
    const fd = new FormData();
    fd.append('title', this.t.title.trim()); fd.append('required', String(this.t.required));
    if (this.t.category.trim()) fd.append('category', this.t.category.trim());
    if (this.t.company) fd.append('company', this.t.company);
    if (this.t.url.trim()) fd.append('url', this.t.url.trim());
    if (this.t.description.trim()) fd.append('description', this.t.description.trim());
    if (this.t.file) fd.append('file', this.t.file);
    this.busy.set(true);
    this.api.addTraining(fd).subscribe({
      next: () => { this.busy.set(false); this.adding.set(false); this.t = { title: '', category: '', company: '', url: '', description: '', required: false, file: null }; this.loadTraining(); },
      error: this.fail,
    });
  }
  removeTraining(i: CcTraining): void { if (confirm(`Delete "${i.title}"?`)) this.api.deleteTraining(i.id).subscribe({ next: () => this.loadTraining(), error: this.fail }); }
  complete(i: CcTraining, done: boolean): void { this.api.completeTraining(i.id, done).subscribe({ next: () => this.loadTraining(), error: this.fail }); }
  openFile(i: CcTraining): void {
    this.api.trainingFile(i.id).subscribe({
      next: b => { const u = URL.createObjectURL(b); const w = window.open(u, '_blank'); if (!w) { const a = document.createElement('a'); a.href = u; a.download = i.fileName || 'file'; a.click(); } setTimeout(() => URL.revokeObjectURL(u), 60000); },
      error: this.fail,
    });
  }

  open(a: CcArticle): void { this.current.set(a); this.editing.set(false); }
  newArticle(): void { this.art = { title: '', category: '', company: this.filters.company ?? '', body: '', tags: '' }; this.editing.set(true); }
  edit(a: CcArticle): void { this.art = { id: a.id, title: a.title, category: a.category ?? '', company: a.company ?? '', body: a.body, tags: a.tags ?? '' }; this.editing.set(true); }
  saveArticle(): void {
    this.busy.set(true);
    this.api.saveArticle({ ...this.art, company: this.art.company || null, category: this.art.category || null, tags: this.art.tags || null }).subscribe({
      next: r => { this.busy.set(false); this.editing.set(false); this.current.set({ id: r.id } as CcArticle); this.loadArticles(); },
      error: this.fail,
    });
  }
  removeArticle(a: CcArticle): void {
    if (confirm(`Delete "${a.title}"?`)) this.api.deleteArticle(a.id).subscribe({ next: () => { this.current.set(null); this.loadArticles(); }, error: this.fail });
  }
}
