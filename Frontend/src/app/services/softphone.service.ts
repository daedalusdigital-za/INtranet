import { Injectable, inject, signal, computed } from '@angular/core';
import { HttpClient } from '@angular/common/http';
import { firstValueFrom } from 'rxjs';
import { environment } from '../../environments/environment';

interface SoftphoneMe { assigned: boolean; wsUrl?: string; domain?: string; extension?: string; password?: string; displayName?: string; certUrl?: string; }
export type PhoneState = 'off' | 'connecting' | 'ready' | 'failed';
export interface PhoneCall { number: string; name: string | null; direction: 'in' | 'out'; state: 'ringing' | 'calling' | 'talking' | 'ended'; startedAt: number | null; muted: boolean; held: boolean; }

/**
 * Browser phone: signs in to the Grandstream UCM as the person's assigned extension over WebRTC (JsSIP, loaded only
 * for people who have one), so calls use the computer's headset. Settings → Phone system → Browser phones assigns them.
 * The UCM's certificate is self-signed: the first time, the browser must open {certUrl} once and accept it.
 */
@Injectable({ providedIn: 'root' })
export class SoftphoneService {
  private readonly http = inject(HttpClient);
  private ua: any = null;
  private session: any = null;
  private audio: HTMLAudioElement | null = null;
  private ringer: { stop: () => void } | null = null;
  private cfg: SoftphoneMe | null = null;

  readonly assigned = signal(false);
  readonly state = signal<PhoneState>('off');
  readonly error = signal<string | null>(null);
  readonly extension = signal<string | null>(null);
  readonly certUrl = signal<string | null>(null);
  readonly call = signal<PhoneCall | null>(null);
  readonly ready = computed(() => this.state() === 'ready');

  /** Load the person's browser phone and sign in (no-op when they have none). */
  async start(): Promise<void> {
    if (this.ua) return;
    try { this.cfg = await firstValueFrom(this.http.get<SoftphoneMe>(`${environment.apiUrl}/pbx/softphone/me`)); } catch { return; }
    if (!this.cfg?.assigned) { this.assigned.set(false); return; }
    this.assigned.set(true); this.extension.set(this.cfg.extension ?? null); this.certUrl.set(this.cfg.certUrl ?? null);
    await this.connect();
  }

  async connect(): Promise<void> {
    const c = this.cfg; if (!c?.assigned) return;
    this.state.set('connecting'); this.error.set(null);
    try {
      const JsSIP: any = (await import('jssip')).default ?? (await import('jssip'));
      JsSIP.debug?.disable?.('JsSIP:*');
      if (this.ua) { try { this.ua.stop(); } catch { } }
      const socket = new JsSIP.WebSocketInterface(c.wsUrl);
      const ua = new JsSIP.UA({
        sockets: [socket], uri: `sip:${c.extension}@${c.domain}`, password: c.password, display_name: c.displayName || c.extension,
        register: true, session_timers: false, connection_recovery_min_interval: 4, connection_recovery_max_interval: 60,
      });
      ua.on('registered', () => { this.state.set('ready'); this.error.set(null); });
      ua.on('unregistered', () => { if (this.state() === 'ready') this.state.set('connecting'); });
      ua.on('registrationFailed', (e: any) => { this.state.set('failed'); this.error.set(e?.cause === 'Authentication Error' ? 'The UCM refused the extension\'s SIP password.' : `Could not sign in to the phone system (${e?.cause || 'no answer'}).`); });
      ua.on('disconnected', () => {
        if (this.state() !== 'ready') { this.state.set('failed'); this.error.set('Could not reach the phone system. If this is the first time on this computer, open the UCM page once and accept its certificate.'); }
        else this.state.set('connecting');
      });
      ua.on('newRTCSession', (e: any) => this.onSession(e.session, e.originator));
      this.ua = ua;
      ua.start();
    } catch (err: any) {
      this.state.set('failed'); this.error.set('The browser phone could not start: ' + (err?.message || err));
    }
  }

  stop(): void { try { this.session?.terminate(); } catch { } try { this.ua?.stop(); } catch { } this.ua = null; this.state.set('off'); }

  /** Call an extension or number from the browser. */
  dial(number: string): boolean {
    const to = (number || '').replace(/[^0-9*#+]/g, '').replace(/^\+27/, '0');
    if (!this.ua || !this.ready() || !to || this.session) return false;
    const s = this.ua.call(`sip:${to}@${this.cfg!.domain}`, {
      mediaConstraints: { audio: true, video: false },
      rtcOfferConstraints: { offerToReceiveAudio: true, offerToReceiveVideo: false },
      pcConfig: { iceServers: [] },
    });
    this.call.set({ number: to, name: null, direction: 'out', state: 'calling', startedAt: null, muted: false, held: false });
    if (s?.connection) this.attachAudio(s.connection);
    return true;
  }

  answer(): void {
    if (!this.session || this.call()?.direction !== 'in') return;
    this.stopRing();
    this.session.answer({ mediaConstraints: { audio: true, video: false }, pcConfig: { iceServers: [] } });
  }

  hangup(): void { this.stopRing(); try { this.session?.terminate(); } catch { } }

  toggleMute(): void {
    const c = this.call(); if (!this.session || !c) return;
    if (c.muted) this.session.unmute({ audio: true }); else this.session.mute({ audio: true });
    this.call.set({ ...c, muted: !c.muted });
  }

  toggleHold(): void {
    const c = this.call(); if (!this.session || !c) return;
    if (c.held) this.session.unhold(); else this.session.hold();
    this.call.set({ ...c, held: !c.held });
  }

  dtmf(tone: string): void { try { this.session?.sendDTMF(tone); } catch { } }

  // ── internals ──

  private onSession(session: any, originator: 'local' | 'remote'): void {
    if (originator === 'remote' && this.session) { session.terminate({ status_code: 486, reason_phrase: 'Busy Here' }); return; }
    this.session = session;
    if (originator === 'remote') {
      const from = session.remote_identity;
      this.call.set({ number: from?.uri?.user ?? 'Unknown', name: from?.display_name || null, direction: 'in', state: 'ringing', startedAt: null, muted: false, held: false });
      session.on('peerconnection', (e: any) => this.attachAudio(e.peerconnection));
      this.startRing();
      try { if (document.hidden && 'Notification' in window && Notification.permission === 'granted') new Notification('Incoming call', { body: (from?.display_name ? from.display_name + ' · ' : '') + (from?.uri?.user ?? '') }); } catch { }
    }
    session.on('progress', () => { const c = this.call(); if (c && c.direction === 'out') this.call.set({ ...c, state: 'calling' }); });
    session.on('confirmed', () => { this.stopRing(); const c = this.call(); if (c) this.call.set({ ...c, state: 'talking', startedAt: Date.now() }); });
    const end = () => {
      this.stopRing(); this.session = null;
      const c = this.call(); if (c) this.call.set({ ...c, state: 'ended' });
      setTimeout(() => { if (this.call()?.state === 'ended') this.call.set(null); }, 2500);
      if (this.audio) this.audio.srcObject = null;
    };
    session.on('ended', end); session.on('failed', end);
  }

  private attachAudio(pc: RTCPeerConnection): void {
    if (!this.audio) { this.audio = new Audio(); this.audio.autoplay = true; }
    pc.addEventListener('track', (ev: RTCTrackEvent) => { this.audio!.srcObject = ev.streams[0] ?? new MediaStream([ev.track]); this.audio!.play().catch(() => { }); });
  }

  /** A soft two-tone ring from the speakers while a call comes in. */
  private startRing(): void {
    this.stopRing();
    try {
      const ctx = new AudioContext();
      let stopped = false;
      const burst = () => {
        if (stopped) return;
        [0, 0.45].forEach(t0 => {
          const o = ctx.createOscillator(), g = ctx.createGain();
          o.frequency.value = 440; o.connect(g); g.connect(ctx.destination);
          const o2 = ctx.createOscillator(); o2.frequency.value = 480; o2.connect(g);
          g.gain.setValueAtTime(0.08, ctx.currentTime + t0); g.gain.setValueAtTime(0, ctx.currentTime + t0 + 0.4);
          o.start(ctx.currentTime + t0); o.stop(ctx.currentTime + t0 + 0.4); o2.start(ctx.currentTime + t0); o2.stop(ctx.currentTime + t0 + 0.4);
        });
      };
      burst(); const t = setInterval(burst, 3000);
      this.ringer = { stop: () => { stopped = true; clearInterval(t); ctx.close().catch(() => { }); } };
    } catch { }
  }
  private stopRing(): void { this.ringer?.stop(); this.ringer = null; }
}
