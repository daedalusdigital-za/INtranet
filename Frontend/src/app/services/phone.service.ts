import { Injectable, inject, signal } from '@angular/core';
import { HttpClient } from '@angular/common/http';
import { firstValueFrom } from 'rxjs';
import { environment } from '../../environments/environment';
import { ToastService } from '../ui/toast.service';
import { SoftphoneService } from './softphone.service';

export interface PhoneMe { configured: boolean; extension: string | null; extensions: string[]; canUseAny: boolean; }

/**
 * Click-to-call through the Grandstream UCM: your own phone rings first, pick it up and the UCM dials the number.
 * Admins without a linked extension choose which extension rings first (remembered in this browser).
 */
@Injectable({ providedIn: 'root' })
export class PhoneService {
  private readonly http = inject(HttpClient);
  private readonly toast = inject(ToastService);
  private readonly softphone = inject(SoftphoneService);
  private readonly url = `${environment.apiUrl}/pbx`;
  private static readonly RING_FIRST = 'pbx.ringFirst';

  readonly me = signal<PhoneMe | null>(null);
  readonly ringFirst = signal<string>(localStorage.getItem(PhoneService.RING_FIRST) ?? '');
  readonly dialling = signal<string | null>(null);

  async load(): Promise<PhoneMe | null> {
    if (this.me()) return this.me();
    try { const m = await firstValueFrom(this.http.get<PhoneMe>(`${this.url}/me`)); this.me.set(m); return m; } catch { return null; }
  }

  setRingFirst(ext: string): void {
    const v = (ext || '').trim();
    this.ringFirst.set(v);
    if (v) localStorage.setItem(PhoneService.RING_FIRST, v); else localStorage.removeItem(PhoneService.RING_FIRST);
  }

  /** The extension that rings first: the person's own, else the one they chose here. */
  from(): string | null { return this.me()?.extension || this.ringFirst() || null; }

  /** The extension a call from this person starts on: the browser phone when connected, else their desk phone. */
  via(): string | null { return this.softphone.ready() ? this.softphone.extension() : this.from(); }

  /** Dial a feature code such as *54104 (listen to 104) from the browser phone or the person's desk phone. */
  async dialCode(code: string): Promise<boolean> {
    if (this.softphone.ready() && !this.softphone.call()) return this.softphone.dial(code);
    const me = await this.load();
    const from = this.from();
    if (!me?.configured || !from) { this.toast.error('Choose the extension that rings first (top of this page), or use a browser phone.'); return false; }
    try {
      await firstValueFrom(this.http.post<{ message: string }>(`${this.url}/dial`, { to: code, from: this.me()?.extension ? null : from }));
      this.toast.done(`Extension ${from} is ringing — pick it up to join.`);
      return true;
    } catch (e: any) { this.toast.error(e?.error?.message || 'Could not start it.'); return false; }
  }

  /** Ring a chosen desk-phone extension first; when it is picked up the UCM calls {to}. */
  async dialFrom(from: string, to: string): Promise<boolean> {
    this.dialling.set(to);
    try {
      const r = await firstValueFrom(this.http.post<{ message: string }>(`${this.url}/dial`, { to, from }));
      this.toast.done(r.message); return true;
    } catch (e: any) {
      this.toast.error(e?.error?.message || 'The call could not be started.'); return false;
    } finally { this.dialling.set(null); }
  }

  async dial(to: string): Promise<void> {
    // A connected browser phone calls straight from this computer's headset.
    if (this.softphone.ready() && !this.softphone.call()) { if (this.softphone.dial(to)) return; }
    const me = await this.load();
    if (!me?.configured) { this.toast.error('The phone system is not connected.'); return; }
    let from = this.from();
    if (!from && me.canUseAny) {
      from = (window.prompt('Which extension should ring first? (your desk phone)') || '').trim();
      if (!from) return;
      this.setRingFirst(from);
    }
    if (!from) { this.toast.error('No extension is linked to your account — ask an admin to link one.'); return; }
    this.dialling.set(to);
    try {
      const r = await firstValueFrom(this.http.post<{ message: string }>(`${this.url}/dial`, { to, from: this.me()?.extension ? null : from }));
      this.toast.done(r.message);
    } catch (e: any) {
      this.toast.error(e?.error?.message || 'The call could not be started.');
    } finally { this.dialling.set(null); }
  }
}
