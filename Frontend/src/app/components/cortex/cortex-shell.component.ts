import { Component, computed, inject, signal } from '@angular/core';
import { NavigationEnd, Router, RouterOutlet } from '@angular/router';
import { toSignal } from '@angular/core/rxjs-interop';
import { filter, map } from 'rxjs';
import { MatTabsModule } from '@angular/material/tabs';
import { NavbarComponent } from '../shared/navbar/navbar.component';
import { PageHeaderComponent } from '../../ui/page-header/page-header.component';
import { SubNavComponent } from '../../ui/sub-nav/sub-nav.component';
import { SubPage } from '../../ui/sub-pages';

/** Cortex pages, in navigation order. Each answers one question, shown as its subtitle. */
export const CORTEX_PAGES: readonly SubPage[] = [
  { slug: '', label: 'Overview', icon: 'dashboard', hint: 'How well does the company run on the intranet?' },
  { slug: 'map', label: 'Map', icon: 'hub', hint: 'What connects to what?' },
  { slug: 'network', label: 'Network', icon: 'lan', hint: 'Every device that has ever connected to our network, and the internet speed.' },
  { slug: 'system-map', label: 'System map', icon: 'map', hint: 'Where is every page and button?' },
  { slug: 'findings', label: 'Findings', icon: 'inbox', hint: 'What Welly found: waiting for you, done by Welly, approved or declined.' },
  { slug: 'shadow', label: 'Shadow', icon: 'blur_on', hint: 'Learn tasks from how people work, so Welly or an agent can run them.' },
  { slug: 'lists', label: 'Work lists', icon: 'checklist', hint: 'Gaps, hand-offs and Welly\'s guesses as lists, until Gaps and Knowledge get their own pages.' },
];

/**
 * Oversight › Cortex: the company map, outside Flows. One page per question (Overview, Map, System map …),
 * each at its own address so it can be bookmarked and shared. Admins and directors only (cortexGuard).
 */
@Component({
  selector: 'app-cortex-shell',
  standalone: true,
  imports: [RouterOutlet, MatTabsModule, NavbarComponent, PageHeaderComponent, SubNavComponent],
  template: `
    <app-navbar></app-navbar>
    <div class="cortex">
      <app-page-header [crumbs]="['Admin settings', 'Cortex']" [title]="page().slug ? page().label : 'Cortex'" [subtitle]="page().hint" icon="hub">
        <app-sub-nav tabs [pages]="pages" base="/cortex" [active]="page().slug" [panel]="cortexPanel" label="Cortex pages"></app-sub-nav>
      </app-page-header>
      <mat-tab-nav-panel #cortexPanel>
        <router-outlet></router-outlet>
      </mat-tab-nav-panel>
    </div>
  `,
  styles: [`
    .cortex { padding: var(--space-6, 24px); max-width: var(--page-max); margin: 0 auto; }
    @media (max-width: 700px) { .cortex { padding: 16px; } }
  `]
})
export class CortexShellComponent {
  private router = inject(Router);
  readonly pages = CORTEX_PAGES;
  private url = toSignal(this.router.events.pipe(filter(e => e instanceof NavigationEnd), map(() => this.router.url)), { initialValue: this.router.url });
  page = computed(() => {
    const seg = this.url().split(/[?#]/)[0].replace(/^\/cortex\/?/, '').split('/')[0];
    return CORTEX_PAGES.find(p => p.slug === seg) ?? CORTEX_PAGES[0];
  });
}
