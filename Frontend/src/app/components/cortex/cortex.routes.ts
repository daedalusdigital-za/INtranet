import { Routes } from '@angular/router';

/** Cortex pages, each at its own address under /cortex (loaded with the Cortex module). */
export const CORTEX_ROUTES: Routes = [
  {
    path: '',
    loadComponent: () => import('./cortex-shell.component').then(m => m.CortexShellComponent),
    children: [
      { path: '', title: 'Cortex', loadComponent: () => import('./cortex-overview.component').then(m => m.CortexOverviewComponent) },
      { path: 'map', title: 'Cortex map', loadComponent: () => import('./cortex-map.component').then(m => m.CortexMapComponent) },
      { path: 'network', title: 'Network', loadComponent: () => import('./cortex-network.component').then(m => m.CortexNetworkComponent) },
      { path: 'system-map', title: 'System map', loadComponent: () => import('./cortex-system-map.component').then(m => m.CortexSystemMapComponent) },
      { path: 'findings', title: 'Cortex findings', loadComponent: () => import('./cortex-findings.component').then(m => m.CortexFindingsComponent) },
      { path: 'shadow', title: 'Shadow', loadComponent: () => import('./cortex-shadow.component').then(m => m.CortexShadowComponent) },
      { path: 'lists', title: 'Cortex work lists', loadComponent: () => import('./cortex-map.component').then(m => m.CortexListsComponent) },
    ]
  }
];
