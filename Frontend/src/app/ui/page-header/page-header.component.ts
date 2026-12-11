import { Component, Input, inject } from '@angular/core';
import { Router, RouterLink } from '@angular/router';
import { AuthService } from '../../services/auth.service';
import { MatIconModule } from '@angular/material/icon';
import { moduleForUrl, ModuleKey } from '../module-accent';

/** Default page icon per module, shown on the accent tile when a page doesn't pass one. */
const MODULE_ICONS: Record<ModuleKey, string> = {
  home: 'home', docs: 'folder_open', projects: 'view_kanban', sales: 'trending_up', logistics: 'local_shipping',
  stock: 'inventory_2', tenders: 'gavel', people: 'groups', finance: 'account_balance', admin: 'settings', cortex: 'hub',
};

/** Pages that share a module colour but have their own icon (e.g. Messages is in the Home group). */
const PAGE_ICONS: Record<string, string> = {
  '/messages': 'forum', '/calendar': 'calendar_month', '/emails': 'mail', '/profile': 'person',
  '/paperless': 'draw', '/departments': 'view_kanban', '/board': 'view_kanban', '/company-projects': 'workspaces',
  '/customers': 'storefront', '/warehouse-3d': 'warehouse', '/asset-register': 'inventory', '/directors': 'workspace_premium',
  '/treasury': 'savings', '/call-centre': 'support_agent', '/flows': 'account_tree', '/support-ticket': 'support_agent',
  '/user-management': 'manage_accounts', '/documents': 'folder_open', '/docs': 'description', '/archives': 'archive',
};

/** Module pages and the Cortex map node each one opens ("See in Cortex"). */
const CORTEX_NODE_FOR: Array<[string, string]> = [
  ['/sales', 'sales'], ['/logistics', 'logistics'], ['/stock-management', 'stock'], ['/finance', 'finance'], ['/books', 'books'],
  ['/tenders', 'tenders'], ['/people', 'hr'], ['/company-projects', 'projects'], ['/asset-register', 'assets'],
  ['/support-ticket', 'tickets'], ['/flows', 'flows'], ['/call-centre', 'callcentre'],
];

/**
 * Compact page header (design review D-08): breadcrumb, title, one line of context,
 * and actions on the right. Visual refresh: the title sits beside an icon tile in the
 * module's accent colour.
 *
 *   <app-page-header [crumbs]="['Operations', 'Logistics']" title="Loads" icon="local_shipping" subtitle="Updated 1 minute ago">
 *     <button mat-stroked-button>Live map</button>
 *     <button mat-flat-button color="primary">New load</button>
 *     <nav tabs> ...sub-navigation links... </nav>
 *   </app-page-header>
 *
 * Buttons go in the default slot; an element with the `tabs` attribute renders below.
 * Pass icon="" to hide the tile.
 */
@Component({
  selector: 'app-page-header',
  standalone: true,
  imports: [MatIconModule, RouterLink],
  template: `
    <header class="ph">
      @if (crumbs.length || cortexNode) {
        <nav class="ph-crumbs" aria-label="Breadcrumb">
          @for (c of crumbs; track $index; let last = $last) {
            <span>{{ c }}</span>
            @if (!last) { <mat-icon aria-hidden="true">chevron_right</mat-icon> }
          }
          @if (cortexNode) {
            <a class="ph-cortex" routerLink="/cortex/map" [queryParams]="{ focus: cortexNode }" title="See this module on the company map"><mat-icon aria-hidden="true">hub</mat-icon>See in Cortex</a>
          }
        </nav>
      }
      <div class="ph-row">
        <div class="ph-text">
          @if (tileIcon) { <span class="icon-tile ph-tile" aria-hidden="true"><mat-icon>{{ tileIcon }}</mat-icon></span> }
          <div class="ph-words">
            <h1 class="ph-title">{{ title }}@if (section && section !== title) {<span class="ph-section"><span class="ph-sep" aria-hidden="true">›</span> {{ section }}</span>}</h1>
            @if (subtitle) { <p class="ph-sub">{{ subtitle }}</p> }
          </div>
        </div>
        <div class="ph-actions"><ng-content></ng-content></div>
      </div>
      <ng-content select="[tabs]"></ng-content>
    </header>
  `,
  styles: [`
    :host { display: block; }
    .ph { display: grid; gap: 6px; }
    .ph-crumbs { display: flex; align-items: center; gap: 4px; font-size: var(--text-xs); font-weight: 600; color: var(--color-text-3); }
    .ph-crumbs mat-icon { font-size: var(--text-lg); width: 16px; height: 16px; }
    .ph-cortex { margin-left: auto; display: inline-flex; align-items: center; gap: 4px; color: var(--color-text-3); text-decoration: none; font-weight: 600; }
    .ph-cortex:hover { color: var(--acc-cortex, #c026d3); }
    .ph-cortex mat-icon { font-size: 15px; width: 15px; height: 15px; }
    .ph-row { display: flex; align-items: center; justify-content: space-between; gap: 16px; flex-wrap: wrap; }
    .ph-text { min-width: 0; display: flex; align-items: center; gap: 14px; }
    .ph-tile { width: 44px; height: 44px; border-radius: 12px; box-shadow: inset 0 0 0 1px color-mix(in srgb, var(--accent) 14%, transparent); }
    .ph-tile mat-icon { font-size: 24px; width: 24px; height: 24px; }
    .ph-words { min-width: 0; }
    .ph-title { margin: 0; font-size: calc(28px * var(--text-scale)); line-height: 1.15; font-weight: 700; letter-spacing: -0.02em; color: var(--color-text); }
    .ph-section { display: inline-flex; align-items: center; font-weight: 600; color: var(--color-text-2); }
    .ph-sep { color: var(--color-text-3); font-weight: 400; margin: 0 8px 0 10px; }
    .ph-sub { margin: 3px 0 0; font-size: var(--text-sm); color: var(--color-text-3); }
    .ph-actions { display: flex; align-items: center; gap: 8px; flex-wrap: wrap; }
    .ph-actions:empty { display: none; }
  `]
})
export class PageHeaderComponent {
  private readonly router = inject(Router);
  private readonly auth = inject(AuthService);
  @Input() title = '';
  /** Sub-page of a module, shown after the title ("Sales › Incoming orders") so the title
   *  always matches the sidebar name. */
  @Input() section: string | null | undefined = null;
  @Input() subtitle = '';
  @Input() crumbs: string[] = [];
  /** Material icon for the accent tile; defaults to the module's icon. Pass '' for none. */
  @Input() icon: string | null = null;

  /** The Cortex node for this module page, for admins and directors only (others never see the link). */
  get cortexNode(): string | null {
    if (!this.auth.canOpenCortex) return null;
    const path = this.router.url.split(/[?#]/)[0].toLowerCase();
    return CORTEX_NODE_FOR.find(([p]) => path === p || path.startsWith(p + '/'))?.[1] ?? null;
  }

  get tileIcon(): string {
    if (this.icon != null) return this.icon;
    const path = this.router.url.split(/[?#]/)[0].toLowerCase();
    const page = Object.keys(PAGE_ICONS).find(p => path === p || path.startsWith(p + '/'));
    return page ? PAGE_ICONS[page] : MODULE_ICONS[moduleForUrl(this.router.url)];
  }
}
