/**
 * Intranet Module Configuration
 * 
 * This file centralizes all module definitions for the intranet.
 * Each feature is treated as a module with its own routes, permissions, and navigation.
 * 
 * To add a new module:
 * 1. Add it to MODULE_KEYS
 * 2. Add configuration to MODULES array
 * 3. Add routes to getModuleRoutes()
 * 4. Create components in components/{module-name}/
 */

import { Routes } from '@angular/router';
import { authGuard, moduleGuard, adminGuard, executiveGuard, flowsGuard, cortexGuard } from '../guards/auth.guard';
import { subPageRoutes } from '../ui/sub-pages';
import { LOGISTICS_SECTIONS } from '../components/logistics/logistics-sections';
import { SALES_SECTIONS } from '../components/sales/sales-sections';
import { STOCK_SECTIONS } from '../components/stock-management/stock-sections';
import { SETTINGS_SECTIONS } from '../components/settings/settings-sections';

// ============================================================================
// MODULE KEYS - All available module permission keys
// ============================================================================
export const MODULE_KEYS = {
  SALES: 'sales',
  LOGISTICS: 'logistics',
  TENDERS: 'tenders',
  PROJECT_MANAGEMENT: 'project_management',
  HUMAN_RESOURCE: 'human_resource',
  STOCK_MANAGEMENT: 'stock_management',
  COMPANY_PROJECTS: 'company_projects',
  DOCUMENTS: 'documents',
  SUPPORT_TICKETS: 'support_tickets',
  MESSAGING: 'messaging',
  AI: 'ai',
  CALENDAR: 'calendar',
  FINANCE: 'finance',
  CALL_CENTRE: 'call_centre',
  FLOWS: 'flows',
  SETTINGS: 'settings'
} as const;

export type ModuleKey = typeof MODULE_KEYS[keyof typeof MODULE_KEYS];

// ============================================================================
// MODULE CONFIGURATION - Defines each module's metadata
// ============================================================================
export interface ModuleConfig {
  key: ModuleKey;
  name: string;
  description: string;
  icon: string;
  route: string;
  color?: string;
  requiresPermission: boolean;
  showInNavbar: boolean;
  showInDashboard: boolean;
  subRoutes?: { path: string; name: string; icon?: string }[];
}

export const MODULES: ModuleConfig[] = [
  {
    key: 'sales',
    name: 'Sales',
    description: 'Sales reports, analytics, and customer management',
    icon: 'point_of_sale',
    route: '/sales',
    color: '#2196F3',
    requiresPermission: true,
    showInNavbar: true,
    showInDashboard: true
  },
  {
    key: 'logistics',
    name: 'Logistics',
    description: 'Fleet management, drivers, warehouses, and deliveries',
    icon: 'local_shipping',
    route: '/logistics',
    color: '#FF9800',
    requiresPermission: true,
    showInNavbar: true,
    showInDashboard: true
  },
  {
    key: 'tenders',
    name: 'Tenders',
    description: 'Tender management, compliance vault, BOQ builder, and analytics',
    icon: 'gavel',
    route: '/tenders',
    color: '#8E24AA',
    requiresPermission: true,
    showInNavbar: true,
    showInDashboard: true,
    subRoutes: [
      { path: '/tenders', name: 'Dashboard', icon: 'dashboard' },
      { path: '/tenders/compliance', name: 'Compliance Vault', icon: 'verified_user' },
      { path: '/tenders/calendar', name: 'Calendar', icon: 'calendar_month' },
      { path: '/tenders/analytics', name: 'Analytics', icon: 'analytics' }
    ]
  },
  {
    key: 'project_management',
    name: 'Project Management',
    description: 'Departments, boards, and task management',
    icon: 'business',
    route: '/departments',
    color: '#9C27B0',
    requiresPermission: true,
    showInNavbar: true,
    showInDashboard: true
  },
  {
    key: 'human_resource',
    name: 'Human Resource',
    description: 'Employee management, attendance, and HR functions',
    icon: 'people',
    route: '/people',
    color: '#E91E63',
    requiresPermission: true,
    showInNavbar: true,
    showInDashboard: true
  },
  {
    key: 'stock_management',
    name: 'Stock Management',
    description: 'Inventory tracking and stock control',
    icon: 'inventory',
    route: '/stock-management',
    color: '#795548',
    requiresPermission: true,
    showInNavbar: true,
    showInDashboard: true
  },
  {
    key: 'company_projects',
    name: 'Projects',
    description: 'Company projects and distribution initiatives',
    icon: 'assignment',
    route: '/company-projects',
    color: '#5C6BC0',
    requiresPermission: false,
    showInNavbar: true,
    showInDashboard: true
  },
  {
    key: 'documents',
    name: 'Portal',
    description: 'Portal management and file sharing',
    icon: 'folder',
    route: '/documents',
    color: '#607D8B',
    requiresPermission: true,
    showInNavbar: true,
    showInDashboard: true
  },
  {
    key: 'support_tickets',
    name: 'Support Tickets',
    description: 'IT support and issue tracking',
    icon: 'support_agent',
    route: '/support-ticket',
    color: '#00BCD4',
    requiresPermission: true,
    showInNavbar: true,
    showInDashboard: true
  },
  {
    key: 'messaging',
    name: 'Messaging',
    description: 'Internal messaging and communication',
    icon: 'mail',
    route: '/messages',
    color: '#3F51B5',
    requiresPermission: true,
    showInNavbar: false, // Shown in toolbar instead
    showInDashboard: true
  },
  {
    key: 'calendar',
    name: 'Calendar',
    description: 'Meetings, events, and scheduling',
    icon: 'calendar_month',
    route: '/calendar',
    color: '#673AB7',
    requiresPermission: false, // Available to all authenticated users
    showInNavbar: true,
    showInDashboard: false
  },
  {
    key: 'finance',
    name: 'Finance',
    description: 'Budgets, expenses, purchase orders, and payments',
    icon: 'account_balance',
    route: '/finance',
    color: '#4CAF50',
    requiresPermission: true,
    showInNavbar: true,
    showInDashboard: true,
    subRoutes: [
      { path: '/finance', name: 'Dashboard', icon: 'dashboard' },
      { path: '/finance/creditors', name: 'Creditors', icon: 'call_made' },
      { path: '/finance/debtors', name: 'Debtors', icon: 'call_received' },
      { path: '/finance/budgets', name: 'Budgets', icon: 'account_balance_wallet' },
      { path: '/finance/expenses', name: 'Expenses', icon: 'receipt' },
      { path: '/finance/purchase-orders', name: 'Purchase Orders', icon: 'shopping_cart' },
      { path: '/finance/payments', name: 'Payments', icon: 'payment' },
      { path: '/finance/commitments', name: 'Monthly Commitments', icon: 'event_repeat' },
      { path: '/finance/categories', name: 'Categories', icon: 'category' }
    ]
  },
  {
    key: 'ai',
    name: 'AI Assistant',
    description: 'AI-powered help and knowledge base',
    icon: 'smart_toy',
    route: '/ai',
    color: '#FF5722',
    requiresPermission: true,
    showInNavbar: false,
    showInDashboard: false
  },
  {
    key: 'call_centre',
    name: 'Call Centre',
    description: 'Private sales of slow-moving stock: clients, calls, WhatsApp, catalogue, targets and attendance',
    icon: 'headset_mic',
    route: '/call-centre',
    color: '#059669',
    requiresPermission: true,
    showInNavbar: true,
    showInDashboard: true
  },
  {
    key: 'flows',
    name: 'Flows',
    description: 'Automated business processes: triggers, Welly analysis, tasks, approvals and audit trails',
    icon: 'account_tree',
    route: '/flows',
    color: '#7c3aed',
    requiresPermission: true,
    showInNavbar: true,
    showInDashboard: true
  },
  {
    key: 'settings',
    name: 'Settings',
    description: 'User preferences and system settings',
    icon: 'settings',
    route: '/settings',
    color: '#9E9E9E',
    requiresPermission: false,
    showInNavbar: false,
    showInDashboard: false
  }
];

// ============================================================================
// HELPER FUNCTIONS
// ============================================================================

/**
 * Get module configuration by key
 */
export function getModule(key: ModuleKey): ModuleConfig | undefined {
  return MODULES.find(m => m.key === key);
}

/**
 * Get all modules that should appear in the navbar
 */
export function getNavbarModules(): ModuleConfig[] {
  return MODULES.filter(m => m.showInNavbar);
}

/**
 * Get all modules that should appear in the dashboard
 */
export function getDashboardModules(): ModuleConfig[] {
  return MODULES.filter(m => m.showInDashboard);
}

/**
 * Get modules that require permission
 */
export function getPermissionModules(): ModuleConfig[] {
  return MODULES.filter(m => m.requiresPermission);
}

// ============================================================================
// MODULE ROUTES - Lazy-loaded route definitions
// ============================================================================

/**
 * Get all module routes for the application
 * This consolidates route definitions with module metadata
 */
export function getModuleRoutes(): Routes {
  return [
    // Public routes
    { path: '', redirectTo: '/login', pathMatch: 'full' },
    { 
      path: 'login', 
      title: 'Sign in',
      loadComponent: () => import('../components/login/login.component').then(m => m.LoginComponent)
    },
    // Opened from the password-reset email an admin sends (Admin → Users → Email a reset link)
    {
      path: 'reset-password',
      title: 'Choose a new password',
      loadComponent: () => import('../components/reset-password/reset-password.component').then(m => m.ResetPasswordComponent)
    },
    // Public shipment tracking (QR code on the waybill) — no sign-in, no personal data shown
    {
      path: 't/:token',
      title: 'Track shipment',
      loadComponent: () => import('../components/public/public-tracking.component').then(m => m.PublicTrackingComponent)
    },
    
    // Home: the signed-in person's day
    { 
      path: 'dashboard', 
      title: 'Home',
      loadComponent: () => import('../components/home/home.component').then(m => m.HomeComponent),
      canActivate: [authGuard] 
    },

    // Company feed: news, birthdays, gallery (was the home page)
    { 
      path: 'welcome', 
      title: 'Company news',
      loadComponent: () => import('../components/projects/projects.component').then(m => m.ProjectsComponent),
      canActivate: [authGuard] 
    },
    
    // Sales Module
    { 
      path: 'sales', 
      title: 'Sales',
      loadComponent: () => import('../components/sales/sales-dashboard.component').then(m => m.SalesDashboardComponent),
      canActivate: [authGuard, moduleGuard], 
      data: { module: 'sales' },
      children: subPageRoutes(SALES_SECTIONS, 'Sales')
    },
    
    // Project Management Module
    { 
      path: 'departments', 
      title: 'Project boards',
      loadComponent: () => import('../components/dashboard/dashboard.component').then(m => m.DashboardComponent),
      canActivate: [authGuard, moduleGuard], 
      data: { module: 'project_management' } 
    },
    { 
      path: 'board/:id', 
      title: 'Project board',
      loadComponent: () => import('../components/board/board.component').then(m => m.BoardComponent),
      canActivate: [authGuard, moduleGuard], 
      data: { module: 'project_management' } 
    },
    
    // Calendar (available to all)
    { 
      path: 'calendar', 
      title: 'Calendar',
      loadComponent: () => import('../components/calendar/calendar.component').then(m => m.CalendarComponent),
      canActivate: [authGuard] 
    },
    { path: 'projects', redirectTo: '/dashboard', pathMatch: 'full' },

    // Asset Register (IT) — available to authenticated users
    { 
      path: 'asset-register', 
      title: 'Asset register',
      loadComponent: () => import('../components/asset-register/asset-register.component').then(m => m.AssetRegisterComponent),
      canActivate: [authGuard] 
    },
    
    // Human Resource Module
    { 
      path: 'people', 
      title: 'People',
      loadComponent: () => import('../components/people/people.component').then(m => m.PeopleComponent),
      canActivate: [authGuard, moduleGuard], 
      data: { module: 'human_resource' } 
    },
    
    // Stock Management Module
    { 
      path: 'stock-management', 
      title: 'Stock',
      loadComponent: () => import('../components/stock-management/stock-management.component').then(m => m.StockManagementComponent),
      canActivate: [authGuard, moduleGuard], 
      data: { module: 'stock_management' },
      children: subPageRoutes(STOCK_SECTIONS, 'Stock')
    },
    
    // Warehouse 3D View
    { 
      path: 'warehouse-3d', 
      title: 'Warehouse 3D',
      loadComponent: () => import('../components/warehouse-3d/warehouse-3d.component').then(m => m.Warehouse3DComponent),
      canActivate: [authGuard, moduleGuard], 
      data: { module: 'stock_management' } 
    },
    
    // Company Projects Module
    { 
      path: 'company-projects', 
      title: 'Company projects',
      loadComponent: () => import('../components/company-projects/company-projects.component').then(m => m.CompanyProjectsComponent),
      canActivate: [authGuard] 
    },
    
    // Support Tickets Module
    { 
      path: 'support-ticket', 
      title: 'Support',
      loadComponent: () => import('../components/support-ticket/support-ticket.component').then(m => m.SupportTicketComponent),
      canActivate: [authGuard, moduleGuard], 
      data: { module: 'support_tickets' } 
    },
    
    // Documents Module
    { 
      path: 'documents', 
      title: 'Documents',
      loadComponent: () => import('../components/documents/documents.component').then(m => m.DocumentsComponent),
      canActivate: [authGuard, moduleGuard], 
      data: { module: 'documents' } 
    },
    { 
      path: 'documents/shared', 
      title: 'Shared with me',
      loadComponent: () => import('../components/shared-with-me/shared-with-me.component').then(m => m.SharedWithMeComponent),
      canActivate: [authGuard, moduleGuard], 
      data: { module: 'documents' } 
    },
    { 
      path: 'documents/:department', 
      title: 'Department documents',
      loadComponent: () => import('../components/department-hub/department-hub.component').then(m => m.DepartmentHubComponent),
      canActivate: [authGuard, moduleGuard], 
      data: { module: 'documents' } 
    },
    
    // Logistics — standalone Open Map page (opened in its own tab from the map dialog)
    {
      path: 'logistics/open-map',
      title: 'Live map',
      loadComponent: () => import('../components/logistics/open-map-page.component').then(m => m.OpenMapPageComponent),
      canActivate: [authGuard, moduleGuard],
      data: { module: 'logistics' }
    },

    // Logistics Module
    {
      path: 'logistics/bookings',
      title: 'Client bookings',
      loadComponent: () => import('../components/logistics/client-bookings/client-bookings.component').then(m => m.ClientBookingsComponent),
      canActivate: [authGuard, moduleGuard],
      data: { module: 'logistics' }
    },
    { 
      path: 'logistics/scan', 
      title: 'Scan assets',
      loadComponent: () => import('../components/logistics/asset-tracking.component').then(m => m.AssetTrackingComponent),
      canActivate: [authGuard, moduleGuard], 
      data: { module: 'logistics' } 
    },
    // Each sub-page (/logistics/loads, /logistics/trip-sheets, …) is a child of one dashboard,
    // so moving between them keeps the data that's already loaded. The children have no
    // component of their own: the dashboard reads the section and item from the address.
    {
      path: 'logistics',
      title: 'Logistics',
      loadComponent: () => import('../components/logistics/logistics-dashboard.component').then(m => m.LogisticsDashboardComponent),
      canActivate: [authGuard, moduleGuard],
      data: { module: 'logistics' },
      children: subPageRoutes(LOGISTICS_SECTIONS, 'Logistics', true)
    },

    // Tenders Module
    { 
      path: 'tenders', 
      title: 'Tenders',
      loadComponent: () => import('../components/tenders/tenders.component').then(m => m.TendersComponent),
      canActivate: [authGuard, moduleGuard], 
      data: { module: 'tenders' } 
    },
    
    // Finance Module
    { 
      path: 'finance', 
      title: 'Finance',
      loadComponent: () => import('../components/finance/finance.component').then(m => m.FinanceComponent),
      canActivate: [authGuard, moduleGuard], 
      data: { module: 'finance' }
    },
    // Customer master + Customer 360 (Finance and Sales both use it)
    {
      path: 'customers',
      title: 'Customers',
      loadComponent: () => import('../components/customers/customers.component').then(m => m.CustomersComponent),
      canActivate: [authGuard]
    },
    {
      path: 'customers/:id',
      title: 'Customer 360',
      loadComponent: () => import('../components/customers/customer-360.component').then(m => m.Customer360Component),
      canActivate: [authGuard]
    },
    { 
      path: 'finance/creditors', 
      title: 'Creditors',
      loadComponent: () => import('../components/finance/creditors/creditors.component').then(m => m.CreditorsComponent),
      canActivate: [authGuard, moduleGuard], 
      data: { module: 'finance' }
    },
    { 
      path: 'finance/debtors', 
      title: 'Debtors',
      loadComponent: () => import('../components/finance/debtors/debtors.component').then(m => m.DebtorsComponent),
      canActivate: [authGuard, moduleGuard], 
      data: { module: 'finance' }
    },
    { 
      path: 'finance/budgets', 
      title: 'Budgets',
      loadComponent: () => import('../components/finance/budgets/budgets.component').then(m => m.BudgetsComponent),
      canActivate: [authGuard, moduleGuard], 
      data: { module: 'finance' }
    },
    { 
      path: 'finance/expenses', 
      title: 'Expenses',
      loadComponent: () => import('../components/finance/expenses/expenses.component').then(m => m.ExpensesComponent),
      canActivate: [authGuard, moduleGuard], 
      data: { module: 'finance' }
    },
    { 
      path: 'finance/purchase-orders', 
      title: 'Purchase orders',
      loadComponent: () => import('../components/finance/purchase-orders/purchase-orders.component').then(m => m.PurchaseOrdersComponent),
      canActivate: [authGuard, moduleGuard], 
      data: { module: 'finance' }
    },
    { 
      path: 'finance/payments', 
      title: 'Payments',
      loadComponent: () => import('../components/finance/payments/payments.component').then(m => m.PaymentsComponent),
      canActivate: [authGuard, moduleGuard], 
      data: { module: 'finance' }
    },
    { 
      path: 'finance/categories', 
      title: 'Finance categories',
      loadComponent: () => import('../components/finance/categories/categories.component').then(m => m.CategoriesComponent),
      canActivate: [authGuard, moduleGuard], 
      data: { module: 'finance' }
    },
    { 
      path: 'finance/commitments', 
      title: 'Monthly commitments',
      loadComponent: () => import('../components/finance/commitments/commitments.component').then(m => m.CommitmentsComponent),
      canActivate: [authGuard, moduleGuard], 
      data: { module: 'finance' }
    },
    
    // Books - Paid Invoice Management (managers)
    { 
      path: 'books', 
      title: 'Books',
      loadComponent: () => import('../components/books/books.component').then(m => m.BooksComponent),
      canActivate: [authGuard] 
    },
    
    // User Profile & Settings (available to all)
    { 
      path: 'profile', 
      title: 'Profile',
      loadComponent: () => import('../components/profile/profile.component').then(m => m.ProfileComponent),
      canActivate: [authGuard] 
    },
    { 
      path: 'user-management', 
      title: 'Users',
      loadComponent: () => import('../components/user-management/user-management.component').then(m => m.UserManagementComponent),
      canActivate: [authGuard, adminGuard] 
    },
    
    // Messaging Module
    { 
      path: 'messages', 
      title: 'Messages',
      loadComponent: () => import('../components/messages/messages.component').then(m => m.MessagesComponent),
      canActivate: [authGuard, moduleGuard], 
      data: { module: 'messaging' } 
    },

    // Email Viewer
    {
      path: 'emails',
      title: 'Email',
      loadComponent: () => import('../components/email-viewer/email-viewer.component').then(m => m.EmailViewerComponent),
      canActivate: [authGuard]
    },

    // Archives (NAS PST email archives)
    {
      path: 'archives',
      title: 'Email archives',
      loadComponent: () => import('../components/archives/archives.component').then(m => m.ArchivesComponent),
      canActivate: [authGuard]
    },
    // Admin: review Overseer's archive-to-owner links
    {
      path: 'archives/owners',
      title: 'Email archive owners',
      loadComponent: () => import('../components/archives/archive-owners.component').then(m => m.ArchiveOwnersComponent),
      canActivate: [authGuard, adminGuard]
    },
    
    // Settings
    { 
      path: 'settings', 
      title: 'Admin settings',
      loadComponent: () => import('../components/settings/settings.component').then(m => m.SettingsComponent),
      canActivate: [authGuard, adminGuard],
      children: subPageRoutes(SETTINGS_SECTIONS, 'Admin settings')
    },
    
    // Cortex: the company map (Overview, Map, System map, …), admins and directors only
    {
      path: 'cortex',
      title: 'Cortex',
      loadChildren: () => import('../components/cortex/cortex.routes').then(m => m.CORTEX_ROUTES),
      canActivate: [authGuard, cortexGuard]
    },

    // Call Centre — private sales of slow-moving stock (replaced the old read-only Management page)
    {
      path: 'call-centre',
      title: 'Call Centre',
      loadComponent: () => import('../components/call-centre/call-centre.component').then(m => m.CallCentreComponent),
      canActivate: [authGuard, moduleGuard],
      data: { module: 'call_centre' },
      // /call-centre/<tab>; the page picks each person's default tab, so the bare address has no redirect.
      children: [{ path: '', pathMatch: 'full', children: [] }, { path: ':section', title: 'Call Centre', children: [] }]
    },
    { path: 'management', redirectTo: 'call-centre', pathMatch: 'full' },

    // Flows — automated business processes. Open to staff (to see/complete tasks assigned to them)
    // except accountants and clerks; designing flows is gated server-side by the 'flows' permission.
    // Welly inbox: what the AI workers prepared for approval / did themselves (filtered by module server-side).
    {
      path: 'welly/prepared',
      title: 'Welly inbox',
      loadComponent: () => import('../components/welly-inbox/welly-inbox.component').then(m => m.WellyInboxComponent),
      canActivate: [authGuard]
    },
    {
      path: 'flows',
      title: 'Flows',
      loadComponent: () => import('../components/flows/flows.component').then(m => m.FlowsComponent),
      canActivate: [authGuard, flowsGuard]
    },

    // Executive section — Directors (sign payments, company insights) and Treasury (load/pay/POP).
    // Directors, Treasurers and admins only; accountants and clerks are redirected. Also role-gated server-side.
    {
      path: 'directors',
      title: 'Directors',
      loadComponent: () => import('../components/directors/directors.component').then(m => m.DirectorsComponent),
      canActivate: [authGuard, executiveGuard]
    },
    {
      path: 'treasury',
      title: 'Treasury',
      loadComponent: () => import('../components/treasury/treasury.component').then(m => m.TreasuryComponent),
      canActivate: [authGuard, executiveGuard]
    },
    { path: 'executive', redirectTo: 'directors' },

    // Collaborative Documents Module
    { 
      path: 'docs', 
      title: 'Docs',
      loadComponent: () => import('../components/collaborative-docs/collaborative-docs.component').then(m => m.CollaborativeDocsComponent),
      canActivate: [authGuard] 
    },
    { 
      path: 'docs/:id', 
      title: 'Document',
      loadComponent: () => import('../components/collaborative-docs/doc-editor/doc-editor.component').then(m => m.DocEditorComponent),
      canActivate: [authGuard] 
    },
    { 
      path: 'sheets/:id', 
      title: 'Sheet',
      loadComponent: () => import('../components/collaborative-docs/sheet-editor/sheet-editor.component').then(m => m.SheetEditorComponent),
      canActivate: [authGuard] 
    },
    
    // 404 Page - must be last
    { 
      path: '404', 
      title: 'Page not found',
      loadComponent: () => import('../components/not-found/not-found.component').then(m => m.NotFoundComponent) 
    },
    { 
      path: '**', 
      loadComponent: () => import('../components/not-found/not-found.component').then(m => m.NotFoundComponent) 
    }
  ];
}


