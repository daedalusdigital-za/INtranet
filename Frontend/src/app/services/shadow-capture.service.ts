import { Injectable, NgZone, inject } from '@angular/core';
import { HttpClient } from '@angular/common/http';
import { NavigationEnd, Router } from '@angular/router';
import { filter } from 'rxjs';
import { environment } from '../../environments/environment';
import { AuthService } from './auth.service';

/**
 * Welly Shadow (silent): when an admin has turned Shadow on for the signed-in person, this quietly records which
 * pages they open and which buttons, fields and tabs they use, so Welly can group the steps into tasks it can learn
 * and later run. It shows nothing and asks nothing. It never records typed values — only which control was used —
 * and skips the Welly chat and anything marked as private. Turned on and reviewed in Cortex › Shadow.
 */
interface ShadowEvent { sessionKey: string; seq: number; kind: 'navigate' | 'click' | 'fill' | 'select' | 'check'; label: string; route?: string; target?: Record<string, string>; }

const INTERACTIVE = 'button, a[href], a[routerlink], [role=button], [role=tab], [role=menuitem], [role=option], [role=combobox], [role=switch], [role=link], mat-option, mat-select, input, textarea, select, [data-welly]';
const IGNORE = '[data-recorder-ui], app-chatbot, .welly-chat, .cdk-overlay-backdrop';
const SENSITIVE = /pass(word|code)?|\bpin\b|otp|one.?time|cvv|cvc|card.?(no|num)|secret|token|api.?key|iban|account.?(no|num)|id.?number/i;

@Injectable({ providedIn: 'root' })
export class ShadowCaptureService {
  private http = inject(HttpClient);
  private router = inject(Router);
  private zone = inject(NgZone);
  private auth = inject(AuthService);
  private base = `${environment.apiUrl}/welly/shadow`;

  private on = false;
  private started = false;
  private seq = 0;
  private buffer: ShadowEvent[] = [];
  private flushTimer: any = null;
  private sessionKey = '';
  private pendingSelect = false;

  private lastCheck = 0;
  private static readonly RECHECK_MS = 3 * 60_000;   // turning Shadow on/off in Cortex takes effect within this, no reload needed

  /** Call once at app start. Checks whether the current user is shadowed; attaches only if so, and keeps re-checking. */
  init() {
    if (this.started) return;
    this.started = true;
    this.auth.currentUser$.subscribe(() => this.refresh());
    this.router.events.pipe(filter(e => e instanceof NavigationEnd)).subscribe(() => this.onNavigated());
    this.zone.runOutsideAngular(() => {
      setInterval(() => this.zone.run(() => this.refresh()), ShadowCaptureService.RECHECK_MS);
      // coming back to the tab re-checks too (at most once a minute)
      document.addEventListener('visibilitychange', () => {
        if (document.visibilityState === 'visible' && Date.now() - this.lastCheck > 60_000) this.zone.run(() => this.refresh());
      });
    });
    this.refresh();
  }

  private refresh() {
    this.lastCheck = Date.now();
    if (!this.auth.isAuthenticated) { this.stop(); return; }
    this.http.get<{ on: boolean }>(`${this.base}/status`).subscribe({
      next: r => r.on ? this.attach() : this.stop(),
      error: () => { /* leave as is */ }
    });
  }

  private attach() {
    if (this.on) return;
    this.on = true;
    try { this.sessionKey = sessionStorage.getItem('welly_shadow_sk') || this.newKey(); sessionStorage.setItem('welly_shadow_sk', this.sessionKey); } catch { this.sessionKey = this.newKey(); }
    this.zone.runOutsideAngular(() => {
      document.addEventListener('click', this.onClick, true);
      document.addEventListener('change', this.onChange, true);
      document.addEventListener('visibilitychange', this.onHide, true);
    });
    this.add({ kind: 'navigate', label: this.pageName(this.router.url), route: this.router.url });
  }

  private stop() {
    if (!this.on) return;
    this.on = false;
    document.removeEventListener('click', this.onClick, true);
    document.removeEventListener('change', this.onChange, true);
    document.removeEventListener('visibilitychange', this.onHide, true);
    this.flush();
  }

  private newKey() { return Math.random().toString(36).slice(2, 10) + Date.now().toString(36); }

  private onNavigated() { if (this.on) this.add({ kind: 'navigate', label: this.pageName(this.router.url), route: this.router.url }); }

  private onClick = (ev: MouseEvent) => {
    if (!this.on || !ev.isTrusted) return;
    const raw = ev.target as Element | null;
    if (!raw || raw.closest(IGNORE)) return;
    const el = raw.closest(INTERACTIVE);
    if (!el) return;
    if (el.matches('input, textarea, select') || el.closest('mat-checkbox, mat-radio-button')) return;
    const option = el.closest('mat-option, [role=option]');
    if (option && this.pendingSelect) { this.pendingSelect = false; const t = this.describe(el); this.add({ kind: 'select', label: `Choose in ${this.fieldName(t)}`, target: t }); return; }
    const t = this.describe(el);
    if (el.matches('mat-select, [role=combobox]')) { this.pendingSelect = true; this.add({ kind: 'click', label: `Open ${this.fieldName(t)}`, target: t }); return; }
    if (t['type'] === 'file') return;
    const name = t['text'] || t['aria'] || t['label'] || t['welly'] || 'a control';
    const what = el.matches('[role=tab]') ? 'tab' : el.matches('a, [role=link]') ? 'link' : el.matches('[role=menuitem]') ? 'menu item' : '';
    this.add({ kind: 'click', label: `Click “${name}”${what ? ' ' + what : ''}`, target: t });
  };

  private onChange = (ev: Event) => {
    if (!this.on) return;
    const el = ev.target as HTMLInputElement | null;
    if (!el || !(el instanceof Element) || el.closest(IGNORE) || !el.matches('input, textarea, select')) return;
    const t = this.describe(el);
    const field = this.fieldName(t);
    const type = (el as HTMLInputElement).type;
    if (type === 'file') { this.add({ kind: 'click', label: `Choose a file for ${field}`, target: t }); return; }
    if (type === 'checkbox' || type === 'radio') { const name = this.labelFor(el) || field; this.add({ kind: 'check', label: type === 'radio' ? `Pick “${name}”` : `Tick “${name}”`, target: t }); return; }
    // never the value: only that this field was filled, and which field
    this.add({ kind: el instanceof HTMLSelectElement ? 'select' : 'fill', label: `${el instanceof HTMLSelectElement ? 'Choose in' : 'Fill'} ${field}`, target: t });
  };

  private onHide = () => { if (document.visibilityState === 'hidden') this.flush(true); };

  private add(e: Omit<ShadowEvent, 'sessionKey' | 'seq'>) {
    const label = SENSITIVE.test(e.label) ? '(private field)' : e.label;
    this.buffer.push({ sessionKey: this.sessionKey, seq: this.seq++, ...e, label });
    if (this.buffer.length >= 20) this.flush();
    else if (!this.flushTimer) this.flushTimer = setTimeout(() => this.flush(), 12000);
  }

  private flush(beacon = false) {
    if (this.flushTimer) { clearTimeout(this.flushTimer); this.flushTimer = null; }
    if (!this.buffer.length) return;
    const events = this.buffer.splice(0, this.buffer.length);
    const url = `${this.base}/events`;
    if (beacon && navigator.sendBeacon) {
      // page is going away: best-effort, with the auth cookie the API also accepts
      try { navigator.sendBeacon(url, new Blob([JSON.stringify({ events })], { type: 'application/json' })); return; } catch { }
    }
    this.http.post(url, { events }).subscribe({ error: () => { /* drop quietly */ } });
  }

  // ── describing a control (no values) ──
  private describe(el: Element): Record<string, string> {
    const t: Record<string, string> = { tag: el.tagName.toLowerCase() };
    const w = el.closest('[data-welly]')?.getAttribute('data-welly'); if (w) t['welly'] = w;
    const id = el.id; if (id && !/^(mat-|cdk-|mdc-|ng-)|\d{2,}/.test(id)) t['id'] = id;
    const aria = el.getAttribute('aria-label'); if (aria) t['aria'] = aria.trim();
    const name = el.getAttribute('name') || el.getAttribute('formcontrolname'); if (name) t['name'] = name;
    const role = el.getAttribute('role'); if (role) t['role'] = role;
    const type = el.getAttribute('type'); if (type) t['type'] = type;
    const label = this.fieldLabel(el); if (label) t['label'] = label;
    if (!el.matches('input, textarea, select, mat-select')) { const text = this.textOf(el); if (text) t['text'] = text; }
    t['css'] = this.cssPath(el);
    return t;
  }
  private fieldName(t: Record<string, string>) { return t['label'] || t['aria'] || t['name'] || 'a field'; }
  private fieldLabel(el: Element): string {
    const l = el.closest('mat-form-field')?.querySelector('mat-label, label') as HTMLElement | null;
    if (l?.innerText) return l.innerText.replace(/\*\s*$/, '').trim();
    if (el.id) { const lab = document.querySelector(`label[for="${CSS.escape(el.id)}"]`) as HTMLElement | null; if (lab?.innerText) return lab.innerText.trim(); }
    return '';
  }
  private labelFor(el: Element): string { const host = el.closest('mat-checkbox, mat-radio-button, mat-slide-toggle, label'); return host ? this.textOf(host) : ''; }
  private textOf(el: Element): string {
    const c = el.cloneNode(true) as Element;
    c.querySelectorAll('mat-icon, .mat-icon, .material-icons, .material-symbols-outlined, svg').forEach(x => x.remove());
    return (c.textContent || '').replace(/\s+/g, ' ').trim().slice(0, 80);
  }
  private cssPath(el: Element): string {
    const parts: string[] = []; let cur: Element | null = el;
    for (let i = 0; cur && i < 5 && cur !== document.body; i++, cur = cur.parentElement) {
      const tag = cur.tagName.toLowerCase(), parent: Element | null = cur.parentElement;
      const sibs = parent ? Array.from(parent.children).filter(c => c.tagName === cur!.tagName) : [];
      parts.unshift(sibs.length > 1 ? `${tag}:nth-of-type(${sibs.indexOf(cur) + 1})` : tag);
    }
    return parts.join(' > ');
  }
  private pageName(url: string) {
    const [path, q] = url.split('?');
    const parts = path.split('/').filter(Boolean).map(p => /^\d+$/.test(p) ? '#' + p : p.replace(/[-_]/g, ' '));
    const extra = new URLSearchParams(q || '').get('tab') || new URLSearchParams(q || '').get('side');
    return 'Open ' + (parts.join(' · ') || 'Home') + (extra ? ` · ${extra}` : '');
  }
}
