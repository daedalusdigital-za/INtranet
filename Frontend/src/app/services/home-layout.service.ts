import { Injectable, inject, signal } from '@angular/core';
import { HttpClient } from '@angular/common/http';
import { Observable, catchError, map, of, tap } from 'rxjs';
import { environment } from '../../environments/environment';
import { AuthService } from './auth.service';
import { MODULES } from '../core/modules.config';

/**
 * Home page layouts (design review D-07 follow-up): Home is a grid of widgets and a strip of
 * shortcuts that each person can arrange. Widgets are described here as a registry so new ones
 * (including ones fed by Flows) can be added without touching the saving code.
 */

export type WidgetSize = 'sm' | 'md' | 'lg' | 'xl';

export type WidgetType =
  | 'waiting' | 'tasks' | 'today' | 'announcements' | 'deliveries' | 'around'
  | 'payment-tracker' | 'currency' | 'sales-graph' | 'sales-vs-stock' | 'early-birds' | 'late-birds'
  | 'flow-start' | 'flow-tasks' | 'flow-runs' | 'flow-kpi'
  | 'ai-findings' | 'ai-worker' | 'ai-queue'
  | 'links' | 'note'
  // Action widgets: one question, one number, five rows, one button (see widgets/action-widget.component.ts).
  | 'act-pod-missing' | 'act-fleet' | 'act-invoices-unplanned' | 'act-transfers' | 'act-debtors-risk' | 'act-remittances'
  | 'act-tenders-closing' | 'act-compliance' | 'act-contracts' | 'act-cases' | 'act-tickets' | 'act-welly-help' | 'act-welly-prepared'
  // AI insight widgets: action widgets with a line from the model. Hidden until an admin switches them on (AI models & tasks › AI insights).
  | 'ai-handoff-brief' | 'ai-overdue-plan' | 'ai-shadow-repeats';

export interface HomeWidget {
  /** Stable id for the instance (several flow widgets may exist for different flows). */
  id: string;
  type: WidgetType;
  size: WidgetSize;
  /** Per-type settings: flow ids, link lists, note text, custom title... */
  config?: Record<string, any>;
}

export interface HomeShortcut {
  id: string;
  label: string;
  icon: string;
  /** Internal route (starts with /) or absolute URL. */
  target: string;
  /** For 'flow' shortcuts: start this flow immediately instead of navigating. */
  flowId?: number;
}

export interface HomeLayout {
  version: 1;
  widgets: HomeWidget[];
  shortcuts: HomeShortcut[];
}

export interface WidgetMeta {
  type: WidgetType;
  name: string;
  icon: string;
  description: string;
  /** Module permission needed to use this widget (none = everyone; a list = any one of them). */
  permission?: string | string[];
  sizes: WidgetSize[];
  defaultSize: WidgetSize;
  /** Allows more than one on the page (flow widgets, links, notes). */
  multiple?: boolean;
  /** Needs the person to choose something when adding (e.g. a flow). */
  configurable?: boolean;
  group: WidgetGroup;
  /** AI insight widgets: offered only once an admin has switched this slug on. */
  aiSlug?: string;
}

export type WidgetGroup = 'Work' | 'Sales' | 'Logistics' | 'Stock' | 'Finance' | 'Tenders' | 'People' | 'IT' | 'Business' | 'Flows' | 'Personal';
export const WIDGET_GROUPS: WidgetGroup[] = ['Work', 'Sales', 'Logistics', 'Stock', 'Finance', 'Tenders', 'People', 'IT', 'Business', 'Flows', 'Personal'];

export const WIDGETS: WidgetMeta[] = [
  { type: 'waiting', name: 'Waiting for you', icon: 'pending_actions', description: 'Documents to sign, approvals, leave requests and task requests.', sizes: ['md', 'lg', 'xl'], defaultSize: 'lg', group: 'Work' },
  { type: 'tasks', name: 'Your tasks', icon: 'task_alt', description: 'Open to-do items with one-click done.', sizes: ['md', 'lg', 'xl'], defaultSize: 'lg', group: 'Work' },
  { type: 'today', name: 'Today', icon: 'event', description: 'Meetings and birthdays today.', sizes: ['sm', 'md', 'lg'], defaultSize: 'md', group: 'Work' },
  { type: 'announcements', name: 'Announcements', icon: 'campaign', description: 'The latest company announcements.', sizes: ['sm', 'md', 'lg'], defaultSize: 'md', group: 'Work' },
  { type: 'deliveries', name: 'Deliveries today', icon: 'local_shipping', description: "Today's loads: delivered, on the road, not left yet.", permission: 'logistics', sizes: ['md', 'lg'], defaultSize: 'md', group: 'Work' },
  { type: 'around', name: 'Around the company', icon: 'cake', description: 'Upcoming birthdays and new starters.', sizes: ['sm', 'md'], defaultSize: 'md', group: 'Work' },

  { type: 'act-invoices-unplanned', name: 'Which invoices are not on a trip sheet?', icon: 'receipt_long', description: 'Pending invoices with no load yet, by company, oldest first.', permission: ['sales', 'logistics'], sizes: ['sm', 'md', 'lg'], defaultSize: 'md', group: 'Sales' },

  { type: 'act-pod-missing', name: 'Which loads need a POD?', icon: 'assignment_late', description: "Delivered loads with no proof of delivery: what can't be billed and how long it has waited.", permission: 'logistics', sizes: ['sm', 'md', 'lg'], defaultSize: 'md', group: 'Logistics' },
  { type: 'act-fleet', name: 'Which vehicles need attention?', icon: 'car_repair', description: 'Maintenance past its date and tracked vehicles that have gone quiet for a day.', permission: 'logistics', sizes: ['sm', 'md', 'lg'], defaultSize: 'md', group: 'Logistics' },

  { type: 'act-transfers', name: 'What stock is between warehouses?', icon: 'swap_horiz', description: 'Internal transfers waiting to leave or on the road, oldest first.', permission: ['stock_management', 'logistics'], sizes: ['sm', 'md', 'lg'], defaultSize: 'md', group: 'Stock' },

  { type: 'act-debtors-risk', name: 'Which debtors are 60+ days late?', icon: 'running_with_errors', description: 'Customers with invoices over 60 days, split by whether we have the POD to chase with.', permission: 'finance', sizes: ['sm', 'md', 'lg'], defaultSize: 'md', group: 'Finance' },
  { type: 'act-remittances', name: 'Which remittances need allocating?', icon: 'price_check', description: 'Remittance advices not yet allocated, including short-payments.', permission: 'finance', sizes: ['sm', 'md', 'lg'], defaultSize: 'md', group: 'Finance' },

  { type: 'act-tenders-closing', name: 'Which tenders close soon?', icon: 'gavel', description: 'Open tenders closing in the next 14 days with a countdown. Yours first.', permission: 'tenders', sizes: ['sm', 'md', 'lg'], defaultSize: 'md', group: 'Tenders' },
  { type: 'act-compliance', name: 'Which compliance documents expire soon?', icon: 'verified_user', description: 'CSD, tax clearance, B-BBEE and other documents expiring in 60 days (or already expired).', permission: 'tenders', sizes: ['sm', 'md', 'lg'], defaultSize: 'md', group: 'Tenders' },

  { type: 'act-contracts', name: 'Whose contracts end soon?', icon: 'event_busy', description: 'Employee contracts ending in the next 60 days, and any that ended but are still active.', permission: 'human_resource', sizes: ['sm', 'md', 'lg'], defaultSize: 'md', group: 'People' },
  { type: 'act-cases', name: 'Which disciplinary cases are open?', icon: 'policy', description: 'Active warnings and suspensions, next review date first.', permission: 'human_resource', sizes: ['sm', 'md', 'lg'], defaultSize: 'md', group: 'People' },

  { type: 'act-tickets', name: 'Which tickets are open?', icon: 'support_agent', description: 'Open support tickets by priority and age. Yours first.', sizes: ['sm', 'md', 'lg'], defaultSize: 'md', group: 'IT' },
  { type: 'act-welly-help', name: 'Where did Welly need help?', icon: 'smart_toy', description: 'Recorded-task runs in the last two weeks where Welly stopped or a person had to finish steps.', sizes: ['sm', 'md', 'lg'], defaultSize: 'md', group: 'IT' },

  { type: 'payment-tracker', name: 'Payment tracker', icon: 'account_balance_wallet', description: 'Creditors pipeline as a stepper: received → auto-matched → approval queue → payment schedule → paid. Click a step to see what is in it.', permission: 'finance', sizes: ['md', 'lg', 'xl'], defaultSize: 'lg', group: 'Business' },
  { type: 'currency', name: 'Currency', icon: 'currency_exchange', description: 'What the rand is doing against the dollar, euro and pound today vs yesterday.', sizes: ['sm', 'md'], defaultSize: 'sm', multiple: true, configurable: true, group: 'Business' },
  { type: 'sales-graph', name: 'Sales graph', icon: 'show_chart', description: 'Daily sales for every company on one line graph (last 7 days).', permission: 'sales', sizes: ['md', 'lg', 'xl'], defaultSize: 'lg', configurable: true, group: 'Business' },
  { type: 'sales-vs-stock', name: 'Sales vs stock', icon: 'inventory_2', description: '30-day sales against stock on hand, with stock cover in days.', permission: 'sales', sizes: ['md', 'lg'], defaultSize: 'lg', group: 'Business' },
  { type: 'early-birds', name: 'Early birds', icon: 'wb_twilight', description: 'The first people to clock in at the main office today. Wider shows more.', sizes: ['sm', 'md', 'lg'], defaultSize: 'sm', group: 'Business' },
  { type: 'late-birds', name: 'Late birds', icon: 'schedule', description: 'The last people to clock in at the main office today. Wider shows more.', sizes: ['sm', 'md', 'lg'], defaultSize: 'sm', group: 'Business' },

  { type: 'flow-start', name: 'Start a flow', icon: 'play_circle', description: 'One-click buttons for the flows you start most.', sizes: ['sm', 'md', 'lg'], defaultSize: 'md', multiple: true, configurable: true, permission: 'flows-admin', group: 'Flows' },
  { type: 'flow-tasks', name: 'Flow tasks for you', icon: 'approval', description: 'Approvals and tasks that flows have handed to you.', sizes: ['md', 'lg', 'xl'], defaultSize: 'lg', group: 'Flows' },
  { type: 'flow-runs', name: 'Flow activity', icon: 'account_tree', description: 'Live runs of one flow (or all flows) with where they are.', sizes: ['md', 'lg', 'xl'], defaultSize: 'md', multiple: true, configurable: true, permission: 'flows-admin', group: 'Flows' },
  { type: 'flow-kpi', name: 'Flow number', icon: 'pin', description: 'A single figure: active, waiting, completed or failed runs of a flow.', sizes: ['sm'], defaultSize: 'sm', multiple: true, configurable: true, permission: 'flows-admin', group: 'Flows' },

  { type: 'act-welly-prepared', name: 'What did Welly prepare for me?', icon: 'inbox', description: 'Work the AI workers did or prepared for your approval: POD links, delivery addresses, collections calls, trip plans, pack fixes, your morning brief.', sizes: ['md', 'lg', 'xl'], defaultSize: 'md', group: 'Flows' },
  { type: 'ai-findings', name: 'Overnight findings', icon: 'bedtime', description: 'What the background AI worked out for you and your department while you were away. New results are marked.', sizes: ['md', 'lg', 'xl'], defaultSize: 'md', group: 'Flows' },
  { type: 'ai-queue', name: 'Ask Welly tonight', icon: 'bedtime_off', description: 'Type a job for the background model — it runs in the night window (or now) and the answer comes back as a finding.', sizes: ['md', 'lg'], defaultSize: 'md', group: 'Flows' },
  { type: 'ai-handoff-brief', name: 'What is stuck between departments?', icon: 'hub', description: 'AI insight: the Cortex hand-off problems (dispatch, PODs, Sage import, overdue deliveries, overdue flow tasks) with a short brief from the model on where to look first.', permission: 'admin', sizes: ['md', 'lg', 'xl'], defaultSize: 'lg', group: 'Flows', aiSlug: 'handoff-brief' },
  { type: 'ai-overdue-plan', name: 'Which overdue invoices should go out first?', icon: 'local_shipping', description: 'AI insight: customers with invoices past the 14-day deadline and on no trip sheet, ranked by age and value, with a one-line plan from the model.', permission: ['sales', 'logistics'], sizes: ['md', 'lg'], defaultSize: 'md', group: 'Flows', aiSlug: 'overdue-plan' },
  { type: 'ai-shadow-repeats', name: 'What do people keep doing by hand?', icon: 'repeat', description: 'AI insight: tasks Shadow saw people repeat, and the model’s pick of the one to automate first.', permission: 'admin', sizes: ['md', 'lg'], defaultSize: 'md', group: 'Flows', aiSlug: 'shadow-repeats' },
  { type: 'ai-worker', name: 'AI worker status', icon: 'memory', description: 'Is the overnight model online, is its window open, how many jobs are queued, done and failed today.', sizes: ['sm', 'md', 'lg'], defaultSize: 'md', permission: 'admin', group: 'IT' },

  { type: 'links', name: 'My links', icon: 'link', description: 'Your own list of pages and websites.', sizes: ['sm', 'md'], defaultSize: 'sm', multiple: true, configurable: true, group: 'Personal' },
  { type: 'note', name: 'Sticky note', icon: 'sticky_note_2', description: 'A note only you can see.', sizes: ['sm', 'md'], defaultSize: 'sm', multiple: true, group: 'Personal' },
];

export function widgetMeta(type: WidgetType): WidgetMeta {
  return WIDGETS.find(w => w.type === type)!;
}

export const SIZE_COLS: Record<WidgetSize, number> = { sm: 3, md: 4, lg: 6, xl: 12 };
export const SIZE_LABEL: Record<WidgetSize, string> = { sm: 'Small', md: 'Medium', lg: 'Wide', xl: 'Full width' };

/** Shortcut targets anyone may pick from (modules are filtered by permission at runtime). */
export interface ShortcutOption { label: string; icon: string; target: string; permission?: string; group: string }

export const SHORTCUT_OPTIONS: ShortcutOption[] = [
  { label: 'Apply for leave', icon: 'event_available', target: 'action:leave', group: 'Actions' },
  { label: 'My tasks', icon: 'add_task', target: 'action:todo', group: 'Actions' },
  { label: 'Company news', icon: 'campaign', target: '/welcome', group: 'Pages' },
  { label: 'Calendar', icon: 'calendar_month', target: '/calendar', group: 'Pages' },
  { label: 'My profile', icon: 'person', target: '/profile', group: 'Pages' },
  ...MODULES.filter(m => m.showInNavbar).map(m => ({ label: m.name, icon: m.icon, target: m.route, permission: m.requiresPermission ? m.key : undefined, group: 'Modules' })),
  ...MODULES.flatMap(m => (m.subRoutes ?? []).filter(s => s.path !== m.route).map(s => ({ label: `${m.name} · ${s.name}`, icon: s.icon || m.icon, target: s.path, permission: m.requiresPermission ? m.key : undefined, group: 'Module pages' }))),
];

const STORAGE_KEY = 'home.layout.v1';

@Injectable({ providedIn: 'root' })
export class HomeLayoutService {
  private readonly http = inject(HttpClient);
  private readonly auth = inject(AuthService);
  private readonly url = `${environment.apiUrl}/home/layout`;

  /** True when the person has saved a layout of their own (vs the default for their permissions). */
  readonly customised = signal(false);
  /** AI insight widgets an admin has switched on (slugs). Until loaded, none are offered. */
  readonly aiEnabled = signal<string[]>([]);
  private aiLoaded = false;

  /** Refresh which AI insight widgets are switched on (cheap; called when Home and the customise dialog open). */
  loadAiEnabled(): void {
    this.http.get<string[]>(`${environment.apiUrl}/ai-insights/enabled`).pipe(catchError(() => of([] as string[])))
      .subscribe(l => { this.aiEnabled.set(l ?? []); this.aiLoaded = true; });
  }

  private get cacheKey(): string { return `${STORAGE_KEY}.${this.auth.currentUserValue?.userId ?? 0}`; }

  can(permission?: string | string[]): boolean {
    if (!permission) return true;
    if (Array.isArray(permission)) return permission.some(p => this.can(p));
    // Starting flows and watching runs belong to the Flows module, which is admin-only.
    if (permission === 'flows-admin') return this.auth.canOpenFlows;
    if (permission === 'admin') return this.auth.isAdmin;
    return this.auth.hasModulePermission(permission as any);
  }

  /** Widgets this person may add. */
  availableWidgets(): WidgetMeta[] {
    if (!this.aiLoaded) this.loadAiEnabled();
    return WIDGETS.filter(w => this.can(w.permission) && (!w.aiSlug || this.aiEnabled().includes(w.aiSlug)));
  }

  availableShortcuts(): ShortcutOption[] {
    return SHORTCUT_OPTIONS.filter(s => this.can(s.permission));
  }

  /** The layout everyone gets before customising: a starter set for their role, filtered by permission. */
  defaultLayout(): HomeLayout {
    return { version: 1, widgets: this.starterWidgets(), shortcuts: this.defaultShortcuts() };
  }

  /**
   * Starter widgets by role: executives and admins see the business at a glance, finance staff the
   * payment pipeline, sales the sales graph, logistics today's deliveries, HR who is in. Everyone
   * gets what is waiting for them first. Widgets they may not open are dropped.
   */
  starterWidgets(): HomeWidget[] {
    const w = (type: WidgetType, size: WidgetSize): HomeWidget => ({ id: type, type, size });
    const role = (this.auth.currentUserValue?.role || '').toLowerCase().trim();
    let list: HomeWidget[];
    if (this.auth.isExecutive || this.auth.isAdmin) {
      list = [w('waiting', 'lg'), w('flow-tasks', 'lg'), w('payment-tracker', 'xl'), w('sales-graph', 'lg'),
              w('deliveries', 'md'), w('currency', 'sm'), w('announcements', 'md'), w('today', 'md'), w('ai-findings', 'md')];
    } else if (this.auth.isFinanceStaff || role.includes('finance') || role.includes('account')) {
      list = [w('waiting', 'lg'), w('tasks', 'lg'), w('payment-tracker', 'xl'), w('act-debtors-risk', 'md'), w('act-remittances', 'md'), w('flow-tasks', 'md'), w('today', 'md'), w('announcements', 'md')];
    } else if (role === 'hr' || role.includes('human')) {
      list = [w('waiting', 'lg'), w('tasks', 'lg'), w('early-birds', 'sm'), w('late-birds', 'sm'), w('act-contracts', 'md'), w('around', 'md'), w('today', 'md'), w('announcements', 'md')];
    } else if (this.can('sales') && !this.can('logistics')) {
      list = [w('waiting', 'lg'), w('tasks', 'lg'), w('sales-graph', 'lg'), w('sales-vs-stock', 'lg'), w('act-invoices-unplanned', 'md'), w('today', 'md'), w('announcements', 'md')];
    } else {
      list = [w('waiting', 'lg'), w('tasks', 'lg')];
      if (this.can('logistics')) list.push(w('deliveries', 'md'), w('act-pod-missing', 'md'));
      list.push(w('flow-tasks', this.can('logistics') ? 'lg' : 'md'), w('today', 'md'), w('announcements', 'md'), w('around', 'md'));
    }
    return list.filter(x => this.can(widgetMeta(x.type).permission));
  }

  private defaultShortcuts(): HomeShortcut[] {
    const shortcuts: HomeShortcut[] = [
      { id: 's-leave', label: 'Apply for leave', icon: 'event_available', target: 'action:leave' },
      { id: 's-todo', label: 'My tasks', icon: 'add_task', target: 'action:todo' },
      { id: 's-news', label: 'Company news', icon: 'campaign', target: '/welcome' },
    ];
    return shortcuts;
  }

  /** Cached copy first (instant paint), then the server's. */
  load(): Observable<HomeLayout> {
    return this.http.get<{ layout: HomeLayout | null }>(this.url).pipe(
      map(r => r.layout && Array.isArray(r.layout.widgets) ? this.sanitise(r.layout) : null),
      // A saved layout with no widgets left is an empty page, not a choice worth keeping: show the
      // starter widgets for the person's role (their shortcuts stay).
      map(l => l && l.widgets.length === 0 ? { ...l, widgets: this.starterWidgets() } : l),
      tap(l => { this.customised.set(!!l); if (l) localStorage.setItem(this.cacheKey, JSON.stringify(l)); else localStorage.removeItem(this.cacheKey); }),
      map(l => l ?? this.defaultLayout()),
      catchError(() => of(this.cached() ?? this.defaultLayout()))
    );
  }

  cached(): HomeLayout | null {
    try {
      const raw = localStorage.getItem(this.cacheKey);
      const l = raw ? JSON.parse(raw) as HomeLayout : null;
      if (l) this.customised.set(true);
      const s = l ? this.sanitise(l) : null;
      return s && s.widgets.length === 0 ? { ...s, widgets: this.starterWidgets() } : s;
    } catch { return null; }
  }

  save(layout: HomeLayout): Observable<void> {
    localStorage.setItem(this.cacheKey, JSON.stringify(layout));
    this.customised.set(true);
    return this.http.put<void>(this.url, layout).pipe(map(() => void 0));
  }

  reset(): Observable<void> {
    localStorage.removeItem(this.cacheKey);
    this.customised.set(false);
    return this.http.delete<void>(this.url).pipe(map(() => void 0), catchError(() => of(void 0)));
  }

  /** Drops widgets the person can no longer see (permissions change) and fixes bad sizes. */
  private sanitise(l: HomeLayout): HomeLayout {
    const widgets = (l.widgets ?? []).filter(w => {
      const meta = WIDGETS.find(m => m.type === w.type);
      return !!meta && this.can(meta.permission);
    }).map(w => {
      const meta = widgetMeta(w.type);
      return { ...w, size: meta.sizes.includes(w.size) ? w.size : meta.defaultSize };
    });
    const shortcuts = (l.shortcuts ?? []).filter(s => {
      const opt = SHORTCUT_OPTIONS.find(o => o.target === s.target);
      return s.flowId || !opt || this.can(opt.permission);
    }).map(s =>
      // Saved layouts store the label: carry the old default name over to the new one (custom names are left alone).
      s.target === 'action:todo' && s.label === 'Add a task' ? { ...s, label: 'My tasks' } : s
    );
    return { version: 1, widgets, shortcuts };
  }

  newId(prefix: string): string {
    return `${prefix}-${Date.now().toString(36)}${Math.random().toString(36).slice(2, 6)}`;
  }
}
