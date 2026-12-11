import { Component, OnDestroy, OnInit, computed, effect, inject, signal } from '@angular/core';
import { CommonModule } from '@angular/common';
import { FormsModule } from '@angular/forms';
import { MatIconModule } from '@angular/material/icon';
import { MatTooltipModule } from '@angular/material/tooltip';
import { SoftphoneService } from '../../services/softphone.service';
import { HttpClient } from '@angular/common/http';
import { environment } from '../../../environments/environment';

interface MonitorMe { monitored: boolean; extensions?: string[]; live?: boolean; mode?: string | null; showLive?: boolean; }

/**
 * The browser phone, bottom-left on every page — only for people an admin gave one (Settings → Phone system →
 * Browser phones). A dial pad, the call in progress (mute, hold, keypad, hang up) and incoming calls.
 */
@Component({
  selector: 'app-softphone',
  standalone: true,
  imports: [CommonModule, FormsModule, MatIconModule, MatTooltipModule],
  template: `
    @if (mon()?.monitored) {
      <div class="monlight" [class.live]="mon()!.live" role="status"
           [matTooltip]="mon()!.live ? 'A supervisor is ' + (mon()!.mode === 'whisper' ? 'listening and may talk to you (the caller cannot hear them)' : 'listening to this call') + ' for training.' : 'Calls on ext ' + mon()!.extensions!.join(', ') + ' may be listened to by a supervisor for training.'">
        <span class="lamp"></span>{{ mon()!.live ? (mon()!.mode === 'whisper' ? 'Supervisor on the line' : 'Supervisor listening') : 'Monitored line' }}
      </div>
    }
    @if (sp.assigned()) {
      @if (sp.call(); as c) {
        <div class="callcard" [class.ringing]="c.state === 'ringing'" role="dialog" [attr.aria-label]="c.direction === 'in' ? 'Incoming call' : 'Call'">
          <div class="who">
            <mat-icon>{{ c.direction === 'in' ? 'call_received' : 'call_made' }}</mat-icon>
            <div><b>{{ c.name || c.number }}</b>@if (c.name) { <small>{{ c.number }}</small> }
              <small>{{ label(c.state) }}@if (c.state === 'talking') { · {{ elapsed() }} }@if (c.held) { · on hold }</small></div>
          </div>
          @if (keypad()) {
            <div class="pad small">
              @for (k of keys; track k) { <button type="button" (click)="sp.dtmf(k)">{{ k }}</button> }
            </div>
          }
          <div class="ctl">
            @if (c.state === 'ringing' && c.direction === 'in') {
              <button type="button" class="go" (click)="sp.answer()" aria-label="Answer"><mat-icon>call</mat-icon></button>
            }
            @if (c.state === 'talking') {
              <button type="button" (click)="sp.toggleMute()" [class.on]="c.muted" [matTooltip]="c.muted ? 'Unmute' : 'Mute'" [attr.aria-label]="c.muted ? 'Unmute' : 'Mute'"><mat-icon>{{ c.muted ? 'mic_off' : 'mic' }}</mat-icon></button>
              <button type="button" (click)="sp.toggleHold()" [class.on]="c.held" [matTooltip]="c.held ? 'Resume' : 'Hold'" [attr.aria-label]="c.held ? 'Resume' : 'Hold'"><mat-icon>{{ c.held ? 'play_arrow' : 'pause' }}</mat-icon></button>
              <button type="button" (click)="keypad.set(!keypad())" [class.on]="keypad()" matTooltip="Keypad" aria-label="Keypad"><mat-icon>dialpad</mat-icon></button>
            }
            @if (c.state !== 'ended') { <button type="button" class="stop" (click)="sp.hangup()" aria-label="Hang up"><mat-icon>call_end</mat-icon></button> }
          </div>
        </div>
      } @else if (open()) {
        <div class="panel" role="dialog" aria-label="Browser phone">
          <header>
            <span class="dot" [attr.data-s]="sp.state()"></span>
            <b>Ext {{ sp.extension() }}</b>
            <small>{{ stateLabel() }}</small>
            <button type="button" class="x" (click)="open.set(false)" aria-label="Close"><mat-icon>close</mat-icon></button>
          </header>
          @if (sp.state() === 'failed') {
            <p class="err">{{ sp.error() }}</p>
            <p class="hint">First time on this computer? <a [href]="sp.certUrl()" target="_blank" rel="noopener">Open the phone system</a>, accept its certificate, then <a href="javascript:;" (click)="sp.connect()">try again</a>.</p>
          }
          <input [(ngModel)]="number" (keydown.enter)="dial()" placeholder="Number or extension" aria-label="Number to call" autocomplete="off" />
          <div class="pad">
            @for (k of keys; track k) { <button type="button" (click)="number = number + k">{{ k }}</button> }
          </div>
          <div class="ctl">
            <button type="button" (click)="number = number.slice(0, -1)" aria-label="Delete a digit"><mat-icon>backspace</mat-icon></button>
            <button type="button" class="go" (click)="dial()" [disabled]="!sp.ready() || !number.trim()" aria-label="Call"><mat-icon>call</mat-icon></button>
          </div>
        </div>
      } @else {
        <button type="button" class="fab" (click)="open.set(true)" [attr.data-s]="sp.state()" [matTooltip]="'Browser phone · ext ' + sp.extension() + ' · ' + stateLabel()" aria-label="Open the browser phone">
          <mat-icon>call</mat-icon>
        </button>
      }
    }
  `,
  styles: [`
    :host { position: fixed; left: 84px; bottom: 18px; z-index: 1200; font-size: 14px; display: flex; flex-direction: column; align-items: flex-start; gap: 8px; }
    .monlight { display: inline-flex; align-items: center; gap: 6px; padding: 4px 10px 4px 8px; border-radius: 999px; font-size: 12px; background: var(--color-surface, #fff); color: var(--color-text-muted, #64748b); border: 1px solid var(--color-line, #e5e7eb); box-shadow: 0 2px 8px rgba(0,0,0,.08); }
    .monlight .lamp { width: 9px; height: 9px; border-radius: 50%; background: #f59e0b; }
    .monlight.live { color: #fff; background: #dc2626; border-color: #dc2626; font-weight: 600; }
    .monlight.live .lamp { background: #fff; animation: blink 1.2s infinite; }
    @keyframes blink { 50% { opacity: .3; } }
    @media (prefers-reduced-motion: reduce) { .monlight.live .lamp { animation: none; } }
    .fab { width: 46px; height: 46px; border-radius: 50%; border: 0; background: #16a34a; color: #fff; box-shadow: 0 4px 14px rgba(0,0,0,.2); cursor: pointer; display: grid; place-items: center; }
    .fab[data-s="connecting"] { background: #ca8a04; } .fab[data-s="failed"], .fab[data-s="off"] { background: #94a3b8; }
    .panel, .callcard { width: 260px; background: var(--color-surface, #fff); color: var(--color-text, #111); border: 1px solid var(--color-line, #e5e7eb); border-radius: 14px; box-shadow: 0 10px 30px rgba(0,0,0,.18); padding: 12px; display: flex; flex-direction: column; gap: 10px; }
    header { display: flex; align-items: center; gap: 6px; } header small { color: var(--color-text-muted, #64748b); flex: 1; }
    .x { border: 0; background: none; cursor: pointer; color: inherit; padding: 0; display: grid; }
    .dot { width: 9px; height: 9px; border-radius: 50%; background: #94a3b8; } .dot[data-s="ready"] { background: #16a34a; } .dot[data-s="connecting"] { background: #ca8a04; } .dot[data-s="failed"] { background: #dc2626; }
    input { border: 1px solid var(--color-line, #e5e7eb); border-radius: 8px; padding: 8px 10px; font: inherit; font-size: 18px; text-align: center; background: transparent; color: inherit; }
    .pad { display: grid; grid-template-columns: repeat(3, 1fr); gap: 6px; }
    .pad button { border: 1px solid var(--color-line, #e5e7eb); background: var(--color-surface-2, #f8fafc); color: inherit; border-radius: 10px; padding: 9px 0; font-size: 17px; cursor: pointer; }
    .pad.small button { padding: 5px 0; font-size: 14px; }
    .ctl { display: flex; justify-content: center; gap: 10px; }
    .ctl button { width: 42px; height: 42px; border-radius: 50%; border: 1px solid var(--color-line, #e5e7eb); background: var(--color-surface-2, #f8fafc); color: inherit; cursor: pointer; display: grid; place-items: center; }
    .ctl button.on { background: #fef3c7; }
    .ctl .go { background: #16a34a; color: #fff; border: 0; } .ctl .go:disabled { opacity: .45; cursor: default; }
    .ctl .stop { background: #dc2626; color: #fff; border: 0; }
    .who { display: flex; gap: 10px; align-items: center; } .who div { display: flex; flex-direction: column; } .who small { color: var(--color-text-muted, #64748b); }
    .callcard.ringing { animation: pulse 1.2s ease-in-out infinite; }
    @keyframes pulse { 50% { box-shadow: 0 0 0 6px rgba(22,163,74,.25), 0 10px 30px rgba(0,0,0,.18); } }
    .err { color: #dc2626; margin: 0; font-size: 12px; } .hint { margin: 0; font-size: 12px; color: var(--color-text-muted, #64748b); }
    @media (prefers-reduced-motion: reduce) { .callcard.ringing { animation: none; } }
  `]
})
export class SoftphoneComponent implements OnInit, OnDestroy {
  readonly sp = inject(SoftphoneService);
  private readonly http = inject(HttpClient);
  readonly mon = signal<MonitorMe | null>(null);
  private monTick: ReturnType<typeof setInterval> | null = null;
  readonly open = signal(false);
  readonly keypad = signal(false);
  readonly keys = ['1', '2', '3', '4', '5', '6', '7', '8', '9', '*', '0', '#'];
  number = '';
  private readonly now = signal(Date.now());
  private tick: ReturnType<typeof setInterval> | null = null;

  readonly elapsed = computed(() => {
    const s = Math.max(0, Math.floor((this.now() - (this.sp.call()?.startedAt ?? this.now())) / 1000));
    return `${Math.floor(s / 60)}:${String(s % 60).padStart(2, '0')}`;
  });

  constructor() {
    effect(() => { if (!this.sp.call()) this.keypad.set(false); }, { allowSignalWrites: true });
  }

  ngOnInit(): void {
    this.sp.start();
    this.checkMonitor();
    this.monTick = setInterval(() => { if (!document.hidden) this.checkMonitor(); }, 15000);
    this.tick = setInterval(() => { if (this.sp.call()?.state === 'talking') this.now.set(Date.now()); }, 1000);
  }
  ngOnDestroy(): void { if (this.tick) clearInterval(this.tick); if (this.monTick) clearInterval(this.monTick); }

  private checkMonitor(): void {
    this.http.get<MonitorMe>(`${environment.apiUrl}/pbx/monitoring/me`).subscribe({
      next: r => { this.mon.set(r); if (!r.monitored && this.monTick) { clearInterval(this.monTick); this.monTick = setInterval(() => { if (!document.hidden) this.checkMonitor(); }, 120000); } },
      error: () => {}
    });
  }

  dial(): void { if (this.sp.dial(this.number)) this.number = ''; }

  stateLabel(): string {
    switch (this.sp.state()) { case 'ready': return 'ready'; case 'connecting': return 'connecting…'; case 'failed': return 'not connected'; default: return 'off'; }
  }
  label(s: string): string { return s === 'ringing' ? 'Incoming call' : s === 'calling' ? 'Calling…' : s === 'talking' ? 'On the call' : 'Call ended'; }
}
