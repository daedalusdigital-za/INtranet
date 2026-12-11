import { AfterViewInit, Component, ElementRef, Input, OnDestroy, ViewChild, inject, signal } from '@angular/core';
import { Params, RouterLink } from '@angular/router';
import { MatMenuModule } from '@angular/material/menu';
import { MatIconModule } from '@angular/material/icon';
import { MatTabNav, MatTabNavPanel, MatTabsModule } from '@angular/material/tabs';
import { SubPage } from '../sub-pages';

/**
 * Links to a module's sub-pages, shown under the page title (design review D-12). They are real
 * links: each sub-page has an address, Back moves between them, and middle-click opens a new tab.
 *
 *   <app-page-header ...>
 *     <app-sub-nav tabs [pages]="sections" base="/sales" [active]="section()" [panel]="salesPanel"
 *                  [queries]="sectionQuery()" [counts]="sectionCounts()" label="Sales sections"></app-sub-nav>
 *   </app-page-header>
 *   <mat-tab-nav-panel #salesPanel> ...the current sub-page... </mat-tab-nav-panel>
 */
@Component({
  selector: 'app-sub-nav',
  standalone: true,
  imports: [MatTabsModule, MatIconModule, MatMenuModule, RouterLink],
  template: `
    <div class="sn-row">
      <nav mat-tab-nav-bar mat-stretch-tabs="false" mat-align-tabs="start" [tabPanel]="panel" [attr.aria-label]="label">
        @for (p of pages; track p.slug) {
          @if (!hidden().has(p.slug)) {
            <a mat-tab-link [attr.data-slug]="p.slug" [routerLink]="p.slug ? [base, p.slug] : [base]" [queryParams]="queries[p.slug] ?? null" [active]="active === p.slug">
              <mat-icon aria-hidden="true">{{ p.icon }}</mat-icon>{{ p.label }}
              @if (counts[p.slug]) { <span class="sn-count">{{ counts[p.slug] }}</span> }
            </a>
          }
        }
      </nav>
      <!-- Sub-pages that don't fit go in a More menu instead of a scrolling strip (design review Dec 2026) -->
      @if (hidden().size) {
        <button type="button" class="sn-more" [matMenuTriggerFor]="moreMenu" [attr.aria-label]="'More ' + label">
          More <span class="sn-more-n">{{ hidden().size }}</span><mat-icon aria-hidden="true">expand_more</mat-icon>
        </button>
        <mat-menu #moreMenu="matMenu" xPosition="before">
          @for (p of pages; track p.slug) {
            @if (hidden().has(p.slug)) {
              <a mat-menu-item [routerLink]="p.slug ? [base, p.slug] : [base]" [queryParams]="queries[p.slug] ?? null">
                <mat-icon>{{ p.icon }}</mat-icon><span>{{ p.label }}</span>
                @if (counts[p.slug]) { <span class="sn-count">{{ counts[p.slug] }}</span> }
              </a>
            }
          }
        </mat-menu>
      }
    </div>
  `,
  styles: [`
    /* min-width: 0 lets the bar fit a narrow page header, where it scrolls with arrows. */
    :host { display: block; min-width: 0; margin-top: var(--space-3); }
    .sn-row { display: flex; align-items: stretch; min-width: 0; }
    .sn-row nav { flex: 1; min-width: 0; }
    .sn-more { flex: none; display: inline-flex; align-items: center; gap: 4px; padding: 0 var(--space-3); border: 0; background: transparent;
      color: var(--color-text-2); font: 600 var(--text-sm) var(--font-body); cursor: pointer; border-radius: var(--radius-control); }
    .sn-more:hover { color: var(--color-text); background: var(--color-surface-2); }
    .sn-more:focus-visible { outline: 2px solid var(--color-focus); outline-offset: -2px; }
    .sn-more mat-icon { font-size: 18px; width: 18px; height: 18px; }
    .sn-more-n { min-width: 18px; padding: 0 5px; border-radius: 999px; background: var(--color-surface-2); font-size: var(--text-xs); line-height: 18px; text-align: center; }
    /* Inactive links are quieter than the current one. */
    nav {
      --mat-tab-header-inactive-label-text-color: var(--color-text-2);
      --mat-tab-header-inactive-hover-label-text-color: var(--color-text);
      --mat-tab-header-inactive-focus-label-text-color: var(--color-text);
    }
    .mat-mdc-tab-link { flex-grow: 0; min-width: 0; padding: 0 var(--space-4); }
    .mat-mdc-tab-link mat-icon { font-size: var(--text-lg); width: 18px; height: 18px; margin-right: var(--space-2); }
    .sn-count {
      margin-left: var(--space-2); min-width: 20px; height: 20px; padding: 0 6px; border-radius: 999px;
      background: var(--color-surface-2); color: var(--color-text-2);
      font-size: var(--text-xs); font-weight: 700; line-height: 20px; text-align: center; font-variant-numeric: tabular-nums;
    }
    .mdc-tab--active .sn-count { background: var(--color-primary-soft); color: var(--color-primary); }
  `]
})
export class SubNavComponent implements AfterViewInit, OnDestroy {
  private readonly host = inject(ElementRef<HTMLElement>);
  /** Slugs moved into the More menu because they don't fit. */
  readonly hidden = signal<ReadonlySet<string>>(new Set());
  /** Each link's width, measured while every link is shown. */
  private widths = new Map<string, number>();
  private resize?: ResizeObserver;
  private lastActive = '';
  @Input({ required: true }) pages: readonly SubPage[] = [];
  /** The module's address, e.g. "/sales"; each link is base/slug. */
  @Input({ required: true }) base = '';
  @Input() active = '';
  /** Each sub-page's filters, so its link brings them back. */
  @Input() queries: Partial<Record<string, Params>> = {};
  /** A number shown after a link's label, e.g. back orders waiting. Zero or missing shows nothing. */
  @Input() counts: Partial<Record<string, number>> = {};
  @Input() panel?: MatTabNavPanel;
  @Input() label = 'Sections';

  @ViewChild(MatTabNav) private tabNav?: MatTabNav;

  ngOnDestroy(): void { this.resize?.disconnect(); }

  /** Measure every link once, then keep as many as fit (the current one always stays). */
  private fit(): void {
    const el = this.host.nativeElement as HTMLElement;
    const avail = el.clientWidth;
    if (!avail) return;
    el.querySelectorAll<HTMLElement>('a[mat-tab-link]').forEach(a => {
      const slug = a.dataset['slug'] ?? '';
      if (!this.widths.has(slug)) this.widths.set(slug, a.getBoundingClientRect().width);
    });
    if (this.pages.some(p => !this.widths.has(p.slug))) {
      // Some links are hidden and were never measured: show them all, then measure again.
      if (this.hidden().size) { this.hidden.set(new Set()); setTimeout(() => this.fit()); }
      return;
    }
    const total = this.pages.reduce((n, p) => n + (this.widths.get(p.slug) ?? 0), 0);
    if (total <= avail) { if (this.hidden().size) this.hidden.set(new Set()); return; }
    const MORE = 110;
    let used = (this.widths.get(this.active) ?? 0) + MORE;
    const keep = new Set<string>([this.active]);
    for (const p of this.pages) {
      if (p.slug === this.active) continue;
      const w = this.widths.get(p.slug) ?? 0;
      if (used + w > avail) break;
      used += w; keep.add(p.slug);
    }
    const next = new Set(this.pages.filter(p => !keep.has(p.slug)).map(p => p.slug));
    const cur = this.hidden();
    if (next.size !== cur.size || [...next].some(s => !cur.has(s))) this.hidden.set(next);
  }

  ngDoCheck(): void {
    if (this.active !== this.lastActive) { this.lastActive = this.active; setTimeout(() => this.fit()); }
  }

  ngAfterViewInit(): void {
    this.resize = new ResizeObserver(() => this.fit());
    this.resize.observe(this.host.nativeElement);
    setTimeout(() => this.fit(), 50);
    // Material doesn't bring the current link into view when the bar first appears, so on a
    // phone a later sub-page's link could start off-screen. Scroll to it once it's laid out.
    // _scrollToLabel works out the distance; updatePagination applies it.
    setTimeout(() => {
      const index = this.pages.findIndex(p => p.slug === this.active);
      if (!this.tabNav || index < 0) return;
      this.tabNav.updatePagination();
      this.tabNav._scrollToLabel(index);
      this.tabNav.updatePagination();
    });
  }
}
