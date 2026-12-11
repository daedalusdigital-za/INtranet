import { Component, HostListener, OnDestroy, OnInit, computed, effect, inject, signal } from '@angular/core';
import { DatePipe, DecimalPipe } from '@angular/common';
import { FormsModule } from '@angular/forms';
import { HttpClient } from '@angular/common/http';
import { Subscription } from 'rxjs';
import { MatButtonModule } from '@angular/material/button';
import { MatIconModule } from '@angular/material/icon';
import { MatTooltipModule } from '@angular/material/tooltip';
import { MatSlideToggleModule } from '@angular/material/slide-toggle';
import { environment } from '../../../environments/environment';
import { ToastService } from '../../ui/toast.service';
import { AuthService } from '../../services/auth.service';
import { ChatService } from '../../services/chat.service';
import { SkeletonRowsComponent } from '../../ui/skeleton-rows/skeleton-rows.component';

interface Device {
  id: number; ip: string; mac: string | null; hostname: string | null; netbiosName: string | null; workgroup: string | null; vendor: string | null;
  deviceType: string; typeSource: string; name: string | null; openPorts: string | null; httpTitle: string | null; aiNote: string | null; notes: string | null;
  isTrusted: boolean; isOnline: boolean; lastLatencyMs: number | null; timesSeen: number; firstSeenAt: string; lastSeenAt: string; isNew: boolean;
  ownerUserId: number | null; ownerName: string | null; location: string | null;
  /** First 3 bytes of the MAC (the maker), null for a private MAC; how many devices share it; the type taught for it. */
  makerPrefix: string | null; privateMac: boolean; sameMaker: number; makerRule: string | null;
  /** Where it plugs in, read from the Ruijie switches. */
  switchIp: string | null; switchPort: number | null; portSpeed: string | null; poeWatts: number | null; portShared: number | null; switchSeenAt: string | null;
}
interface SwPort { port: number; up: boolean; speed: string | null; poeWatts: number | null; devices: number; linkTo: string | null; }
interface SwInfo { ip: string; name: string | null; model: string | null; mac: string | null; error: string | null; poeTotalWatts: number | null; poeUsedWatts: number | null; parent: string | null; parentPort: number | null; ports: SwPort[]; }
interface SwitchesResponse { configured: boolean; running: boolean; lastMessage: string | null; progress?: { done: number; planned: number }; map: { at: string; devicesPlaced: number; devicesSearched: number; switches: SwInfo[] } | null; }
interface Person { id: number; name: string; title: string | null; }
interface Scan {
  id: number; startedAt: string; finishedAt: string | null; subnets: string; addressesScanned: number; devicesFound: number; newDevices: number; wentOffline: number;
  status: string; error: string | null; modelName: string | null; downloadMbps: number | null; uploadMbps: number | null; internetLatencyMs: number | null; publicIp: string | null; speedTestError: string | null;
}
interface DevicesResponse { running: boolean; scheduled: boolean; flowId: number | null; lastScan: Scan | null; lastDoneScan: Scan | null; devices: Device[]; }

const TYPES: { key: string; label: string; icon: string; color: string }[] = [
  { key: 'router', label: 'Routers', icon: 'router', color: '#0f766e' },
  { key: 'switch', label: 'Switches', icon: 'lan', color: '#0e7490' },
  { key: 'access_point', label: 'Wi-Fi points', icon: 'wifi', color: '#0284c7' },
  { key: 'server', label: 'Servers', icon: 'dns', color: '#4338ca' },
  { key: 'nas', label: 'NAS', icon: 'storage', color: '#6d28d9' },
  { key: 'pc', label: 'Office PCs', icon: 'desktop_windows', color: '#2563eb' },
  { key: 'laptop', label: 'Laptops', icon: 'laptop', color: '#7c3aed' },
  { key: 'printer', label: 'Printers', icon: 'print', color: '#b45309' },
  { key: 'camera', label: 'IP cameras', icon: 'videocam', color: '#be123c' },
  { key: 'nvr', label: 'NVRs', icon: 'video_settings', color: '#9f1239' },
  { key: 'voip_phone', label: 'Desk phones', icon: 'call', color: '#0d9488' },
  { key: 'phone', label: 'Mobile phones', icon: 'smartphone', color: '#15803d' },
  { key: 'tablet', label: 'Tablets', icon: 'tablet_android', color: '#16a34a' },
  { key: 'tv', label: 'TVs & screens', icon: 'tv', color: '#a21caf' },
  { key: 'iot', label: 'Smart devices', icon: 'sensors', color: '#65a30d' },
  { key: 'other', label: 'Other', icon: 'devices_other', color: '#78716c' },
  { key: 'unknown', label: 'Unknown', icon: 'help', color: '#64748b' },
];
const T = new Map(TYPES.map(t => [t.key, t]));

type View = 'switch' | 'type' | 'health';
type Win = 'now' | 'today' | '30d';
interface Group { key: string; zone: string; zoneLabel: string; label: string; short: string; icon: string; iconName: string; color: string; devices: Device[]; off: number; warn: string[]; isNew: boolean; x: number; y: number; }
interface Dot { d: Device; x: number; y: number; }
interface Zone { key: string; label: string; sub: string; color: string; warn: string[]; x: number; y: number; w: number; h: number; groups: Group[]; dots: Dot[]; dotsY: number; dotsLabel: string; more: number; }
interface Link { key: string; from: string; to: string; d: string; dashed: boolean; label: string; mx: number; my: number; }
interface Insight { key: string; icon: string; tone: 'bad' | 'warn' | 'info'; title: string; detail: string; ids: number[]; win?: Win; }

const HEALTH: { key: string; label: string; icon: string; color: string }[] = [
  { key: 'new', label: 'New', icon: 'fiber_new', color: '#dc2626' },
  { key: 'unknown', label: 'Not identified', icon: 'help', color: '#d97706' },
  { key: 'off', label: 'Not connected now', icon: 'cloud_off', color: '#94a3b8' },
  { key: 'ok', label: 'Fine', icon: 'check_circle', color: '#16a34a' },
];
const H = new Map(HEALTH.map(h => [h.key, h]));
/** Type view: device types gathered into four areas. */
const CATS: { key: string; label: string; color: string; types: string[] }[] = [
  { key: 'cat:net', label: 'Network and servers', color: '#0e7490', types: ['router', 'switch', 'access_point', 'server', 'nas'] },
  { key: 'cat:people', label: 'Computers and phones', color: '#2563eb', types: ['pc', 'laptop', 'phone', 'tablet'] },
  { key: 'cat:office', label: 'Office equipment', color: '#b45309', types: ['printer', 'voip_phone', 'camera', 'nvr', 'tv', 'iot'] },
  { key: 'cat:unknown', label: 'Not identified', color: '#64748b', types: ['other', 'unknown'] },
];
const W = 1200, PAD = 16, HEAD = 50, CW = 92, CH = 104, DOT = 28, MAX_DOTS = 180;
const hexPoints = (r: number) => Array.from({ length: 6 }, (_, k) => { const a = (Math.PI / 180) * (60 * k - 90); return `${(r * Math.cos(a)).toFixed(1)},${(r * Math.sin(a)).toFixed(1)}`; }).join(' ');
const UNKNOWN = new Set(['unknown', 'other']);

/**
 * Cortex › Network, in the same shape as Cortex › Map: insights on the left, a toolbar with search and modes,
 * the map in zones (one per switch, or per area) with one hexagon per device type that opens on click, a legend bar,
 * and the details on the right. Devices come from the network scan (AI worker, every 2 hours) and the Ruijie switches.
 */
@Component({
  selector: 'app-cortex-network',
  standalone: true,
  imports: [DatePipe, DecimalPipe, FormsModule, MatButtonModule, MatIconModule, MatTooltipModule, MatSlideToggleModule, SkeletonRowsComponent],
  template: `
    @if (loading()) { <app-skeleton-rows [rows]="8" [avatar]="false"></app-skeleton-rows> }
    @else {
      <div class="net" [class.rail-closed]="!railShown()" [class.with-drawer]="drawerOpen()">
        <!-- Left: headline, scan, insights (same building blocks as Cortex › Map) -->
        @if (railShown()) {
          <aside class="rail" aria-label="Network summary and insights">
            <div class="rail-top">
              <span class="brand"><span class="bdot" aria-hidden="true"></span>Network</span>
              <button type="button" class="tool lbl" (click)="railOpen.set(false)" aria-label="Hide the insights panel"><mat-icon>chevron_left</mat-icon>Hide</button>
            </div>
            <div class="kpi">
              <div class="big">{{ online().length }}</div>
              <div class="kpi-text"><b>connected now</b><span>{{ seen30() }} seen in the last 30 days · {{ devices().length }} ever</span></div>
            </div>
            <div class="scan">
              <span class="when">
                @if (running()) { <mat-icon class="spin">autorenew</mat-icon> Scanning the network… }
                @else { @if (data()?.lastScan; as l) { Last scan {{ l.startedAt | date:'d MMM HH:mm' }}@if (l.status !== 'done') { · {{ l.status }} } } @else { Never scanned yet } }
              </span>
              <div class="scan-row">
                <button mat-flat-button color="primary" (click)="scanNow()" [disabled]="running()"><mat-icon>radar</mat-icon> Scan now</button>
                @if (isAdmin) { <mat-slide-toggle [ngModel]="data()?.scheduled" (ngModelChange)="setScheduled($event)" matTooltip="AI worker: scan every 2 hours" aria-label="Scan every 2 hours">Every 2 h</mat-slide-toggle> }
              </div>
            </div>

            <h2 class="rail-h">Insights <span class="count">{{ insights().length }}</span></h2>
            @for (i of insights(); track i.key) {
              <div class="ins" [class.warn]="i.tone === 'warn'" [class.bad]="i.tone === 'bad'" [class.on]="highlight()?.key === i.key">
                <div class="ins-t"><mat-icon aria-hidden="true">{{ i.icon }}</mat-icon><b>{{ i.title }}</b></div>
                @if (i.detail) { <span class="ins-d">{{ i.detail }}</span> }
                <div class="ins-act">
                  @if (i.ids.length) { <button type="button" class="link" (click)="showOnMap(i)">{{ highlight()?.key === i.key ? 'Showing on map' : 'Show on map' }}</button> }
                  <button type="button" class="link" (click)="ask(i)">Ask Welly</button>
                </div>
              </div>
            } @empty { <p class="rail-note">Nothing needs a look right now.</p> }

            @if (history().length) {
              <h2 class="rail-h">Internet speed</h2>
              <div class="speed-card">
                @if (speed(); as s) { <div class="speed-now"><mat-icon>south</mat-icon><b>{{ s.downloadMbps ?? '–' }}</b> <mat-icon>north</mat-icon><b>{{ s.uploadMbps ?? '–' }}</b> <span>Mbit/s · {{ s.finishedAt | date:'d MMM HH:mm' }}</span></div> }
                <svg class="spark" viewBox="0 0 260 96" role="img" [attr.aria-label]="'Internet speed over the last ' + history().length + ' scans, highest ' + speedMax() + ' Mbit/s'">
                  <line x1="34" y1="8" x2="258" y2="8" class="grid" /><line x1="34" y1="40" x2="258" y2="40" class="grid" /><line x1="34" y1="72" x2="258" y2="72" class="axis" />
                  <text x="30" y="11" class="ax r">{{ speedMax() }}</text><text x="30" y="43" class="ax r">{{ speedMax() / 2 | number:'1.0-0' }}</text><text x="30" y="75" class="ax r">0</text>
                  @for (b of speedBars(); track b.id) {
                    <g><title>{{ b.at | date:'d MMM HH:mm' }}: ↓ {{ b.dn ?? '?' }} ↑ {{ b.up ?? '?' }} Mbit/s</title>
                      <rect [attr.x]="b.x" [attr.y]="72 - b.hd" [attr.width]="b.w" [attr.height]="b.hd" class="dn" />
                      <rect [attr.x]="b.x + b.w" [attr.y]="72 - b.hu" [attr.width]="b.w" [attr.height]="b.hu" class="up" /></g>
                  }
                  @if (speedBars().length) {
                    <text x="36" y="88" class="ax">{{ speedBars()[0].at | date:'d MMM HH:mm' }}</text>
                    <text x="258" y="88" class="ax r">{{ speedBars()[speedBars().length - 1].at | date:'d MMM HH:mm' }}</text>
                  }
                </svg>
                <small class="sk"><i class="dn"></i> download <i class="up"></i> upload · Mbit/s per scan</small>
              </div>
            }
          </aside>
        } @else {
          <button type="button" class="rail-open" (click)="openRail()" aria-label="Show the insights panel">
            <mat-icon>chevron_right</mat-icon><span>Insights</span>@if (warnCount()) { <b>{{ warnCount() }}</b> }
          </button>
        }

        <!-- Centre: toolbar, the map, legend bar -->
        <section class="stage" aria-label="Network map">
          <div class="toolbar">
            <label class="search">
              <mat-icon aria-hidden="true">search</mat-icon>
              <input type="search" placeholder="Find a device: name, IP, MAC, port" aria-label="Find a device on the map" [value]="mq()"
                     (input)="mq.set($any($event.target).value)" (keydown.enter)="selectFirstMatch()" (keydown.escape)="mq.set('')">
              @if (mq().trim()) { <span class="found" aria-live="polite">{{ matchIds()?.size ?? 0 }}</span> }
            </label>
            <span class="seg" role="radiogroup" aria-label="Group the map by">
              @for (v of views; track v.key) {
                <button type="button" role="radio" [attr.aria-checked]="view() === v.key" [class.on]="view() === v.key" (click)="setView(v.key)" [matTooltip]="v.help"><mat-icon aria-hidden="true">{{ v.icon }}</mat-icon>{{ v.label }}</button>
              }
            </span>
            <span class="seg" role="radiogroup" aria-label="Which devices">
              @for (w of wins; track w.key) {
                <button type="button" role="radio" [attr.aria-checked]="win() === w.key" [class.on]="win() === w.key" (click)="win.set(w.key)" [matTooltip]="w.help">{{ w.label }}</button>
              }
            </span>
            @if (highlight(); as h) {
              <span class="hl-chip"><mat-icon aria-hidden="true">filter_center_focus</mat-icon>{{ h.title }}<button type="button" (click)="highlight.set(null)" aria-label="Stop showing this on the map"><mat-icon>close</mat-icon></button></span>
            }
            <button type="button" class="tool lbl" (click)="resetMap()" matTooltip="Close open groups, clear the search and highlight"><mat-icon>unfold_less</mat-icon>Reset</button>
          </div>

          @if (!devices().length) {
            <div class="empty"><mat-icon>radar</mat-icon><b>No devices yet</b><span>Press <b>Scan now</b> to sweep {{ subnets() }}; it takes a minute or two.</span></div>
          } @else if (!visible().length) {
            <div class="empty"><mat-icon>filter_alt_off</mat-icon><b>Nothing to show</b><span>No devices match this time range and the types switched on below.</span></div>
          } @else {
            <div class="canvas">
              <svg [attr.viewBox]="'0 0 ' + W + ' ' + scene().h" role="img" [attr.aria-label]="'Network map grouped ' + viewLabel() + ': ' + visible().length + ' devices'">
                <!-- cables between switches: under the zones, faded unless related to what you point at -->
                @for (l of scene().links; track l.key) {
                  <path [attr.d]="l.d" class="link-line" [class.dashed]="l.dashed" [class.hot]="linkHot(l)" [class.faded]="linkFaded(l)" />
                }
                @for (z of scene().zones; track z.key) {
                  <g class="zone" [class.faded]="zoneFaded(z)" (mouseenter)="hoverZone.set(z.key)" (mouseleave)="hoverZone.set(null)">
                    <rect [attr.x]="z.x" [attr.y]="z.y" [attr.width]="z.w" [attr.height]="z.h" rx="16" class="zone-bg" [style.--zc]="z.color" />
                    <rect [attr.x]="z.x" [attr.y]="z.y" [attr.width]="z.w" height="5" rx="2.5" class="zone-strip" [attr.fill]="z.color" />
                    <text [attr.x]="z.x + 16" [attr.y]="z.y + 24" class="zone-label">{{ z.label }}</text>
                    <text [attr.x]="z.x + 16" [attr.y]="z.y + 39" class="zone-sub">{{ z.sub }}</text>
                    @if (z.warn.length) {
                      <g class="warnb" [attr.transform]="'translate(' + (z.x + z.w - 18) + ',' + (z.y + 20) + ')'" tabindex="0" role="note" [attr.aria-label]="z.label + ': ' + z.warn.join('; ')">
                        <title>{{ z.warn.join(' · ') }}</title><circle r="10" /><text>!</text>
                      </g>
                    }
                    @for (gp of z.groups; track gp.key) {
                      <g class="hex" [class.open]="expanded() === gp.key" [class.dim]="groupDim(gp)" [class.hit]="groupHit(gp)"
                         [attr.transform]="'translate(' + gp.x + ',' + gp.y + ')'" (click)="toggleGroup(gp)" (keydown.enter)="toggleGroup(gp)" (keydown.space)="toggleGroup(gp); $event.preventDefault()"
                         tabindex="0" role="button" [attr.aria-expanded]="expanded() === gp.key" [attr.aria-label]="gp.label + ', ' + gp.devices.length + ' devices in ' + z.label + (gp.warn.length ? '. ' + gp.warn.join('. ') : '')">
                        <title>{{ gp.label }} · {{ gp.devices.length }}@if (gp.off) { ({{ gp.off }} not connected now) } — click to {{ expanded() === gp.key ? 'close' : 'open' }}</title>
                        <polygon [attr.points]="hexPts" class="hex-shape" [attr.stroke]="gp.color" [style.--hc]="gp.color" />
                        <text class="ico" y="-9" [attr.fill]="gp.color">{{ gp.icon }}</text>
                        <text class="hex-n" y="14">{{ gp.devices.length }}</text>
                        <g class="plate"><rect x="-42" y="38" width="84" height="16" rx="8" /><text y="49.5">{{ gp.short }}</text></g>
                        @if (gp.warn.length) { <g class="warnb sm" transform="translate(24,-24)"><circle r="8" /><text>!</text></g> }
                        @if (gp.isNew) { <polygon [attr.points]="hexPtsOuter" class="new-ring" /> }
                      </g>
                    }
                    @if (z.dots.length) {
                      <text [attr.x]="z.x + 16" [attr.y]="z.dotsY - 8" class="zone-sub">{{ z.dotsLabel }}</text>
                      @for (n of z.dots; track n.d.id) {
                        <g class="dev" [class.off]="!n.d.isOnline" [class.sel]="selected()?.id === n.d.id" [class.dim]="devDim(n.d)"
                           [attr.transform]="'translate(' + n.x + ',' + n.y + ')'" (click)="select(n.d)" (keydown.enter)="select(n.d)" tabindex="0" role="button"
                           [attr.aria-label]="title(n.d) + ', ' + n.d.ip + (n.d.isOnline ? ', connected' : ', not connected now')">
                          <title>{{ title(n.d) }} · {{ n.d.ip }}{{ n.d.switchPort ? ' · port ' + n.d.switchPort : '' }}{{ n.d.isOnline ? '' : ' · last seen ' + (n.d.lastSeenAt | date:'d MMM HH:mm') }}</title>
                          @if (n.d.isNew) { <circle r="13" class="dev-new" /> }
                          <circle r="10" [attr.fill]="n.d.isOnline ? color(n.d.deviceType) : 'var(--color-surface)'" [attr.stroke]="color(n.d.deviceType)" stroke-width="2" />
                          <text class="ico" font-size="12" [attr.fill]="n.d.isOnline ? '#fff' : color(n.d.deviceType)">{{ icon(n.d.deviceType) }}</text>
                        </g>
                      }
                      @if (z.more) { <text [attr.x]="z.x + 16" [attr.y]="z.y + z.h - 12" class="zone-sub">+{{ z.more }} more — see the list on the right</text> }
                    }
                  </g>
                }
                @for (l of scene().links; track l.key) {
                  @if (l.label && linkHot(l)) { <g class="plate link-plate" [attr.transform]="'translate(' + l.mx + ',' + l.my + ')'"><rect x="-26" y="-9" width="52" height="18" rx="9" /><text y="4">{{ l.label }}</text></g> }
                }
              </svg>
            </div>
          }

          <div class="legend" role="group" aria-label="Show or hide device groups">
            @for (c of legendChips(); track c.key) {
              <button type="button" class="chip" [class.off]="hiddenKeys().has(c.key)" [attr.aria-pressed]="!hiddenKeys().has(c.key)" (click)="toggleHidden(c.key)" [style.--c]="c.color"
                      [matTooltip]="(hiddenKeys().has(c.key) ? 'Show ' : 'Hide ') + c.label.toLowerCase()">
                <span class="dot"></span>{{ c.label }}<b>{{ c.count }}</b>
              </button>
            }
            <span class="keys">
              @if (view() !== 'type' && scene().links.length) {
                <span class="key"><svg width="26" height="10" aria-hidden="true"><line x1="1" y1="5" x2="25" y2="5" class="k-solid" /></svg>cable between switches</span>
                <span class="key"><svg width="26" height="10" aria-hidden="true"><line x1="1" y1="5" x2="25" y2="5" class="k-dash" /></svg>to the router</span>
              }
              <span class="key"><span class="kb">!</span>needs a look</span>
              <span class="key"><span class="kring"></span>new</span>
              <span class="key muted">{{ visible().length }} {{ winPhrase() }}</span>
            </span>
          </div>
        </section>

        <!-- Right: what you picked (a device, a group) or Welly's answer -->
        @if (drawerOpen()) {
          <aside class="drawer" aria-label="Details">
            <button type="button" class="tool close" (click)="closeDrawer()" aria-label="Close the details panel" matTooltip="Close (Esc)"><mat-icon>close</mat-icon></button>
            @if (askState(); as a) {
              <section class="askp" aria-live="polite">
                <h3><mat-icon>auto_awesome</mat-icon> Ask Welly</h3>
                <p class="q">{{ a.question }}</p>
                @if (a.answer) { <p class="answer">{{ a.answer }}</p> }
                @if (a.busy) { <p class="muted"><mat-icon class="spin">autorenew</mat-icon> Welly is thinking…</p> }
                @if (a.error) { <p class="err">{{ a.error }}</p> }
                <div class="ins-act">@if (a.busy) { <button type="button" class="link" (click)="stopAsk()">Stop</button> } <button type="button" class="link" (click)="askState.set(null)">Close answer</button></div>
              </section>
            }
            @if (selected(); as d) {
              @if (openGroup(); as gp) { <button type="button" class="link back" (click)="selected.set(null)"><mat-icon>arrow_back</mat-icon> {{ gp.label }} ({{ gp.devices.length }})</button> }
              <header>
                <span class="badge" [style.background]="color(d.deviceType)"><mat-icon>{{ icon(d.deviceType) }}</mat-icon></span>
                <div><b>{{ title(d) }}</b><small>{{ typeLabel(d.deviceType) }}@if (d.typeSource === 'ai') { · AI's guess } @else if (d.typeSource === 'admin') { · set by a person }</small></div>
                <span class="pill" [class.on]="d.isOnline">{{ d.isOnline ? 'Connected' : 'Not connected' }}</span>
              </header>
              @if (d.aiNote) { <p class="ai"><mat-icon>smart_toy</mat-icon>{{ d.aiNote }}</p> }
              <dl>
                <dt>IP</dt><dd>{{ d.ip }}@if (d.lastLatencyMs) { · {{ d.lastLatencyMs }} ms }</dd>
                @if (d.ownerName) { <dt>Belongs to</dt><dd>{{ d.ownerName }}</dd> }
                @if (d.location) { <dt>Where</dt><dd>{{ d.location }}</dd> }
                @if (d.switchIp) {
                  <dt>Plugged into</dt>
                  <dd>{{ switchName(d.switchIp) }} · port {{ d.switchPort }}@if (d.portSpeed) { · {{ d.portSpeed }} }@if (d.poeWatts) { · {{ d.poeWatts }} W PoE }
                    @if ((d.portShared ?? 0) > 1) { <small class="loc">{{ d.portShared }} devices share this port — a small switch or Wi-Fi point is plugged in there</small> }</dd>
                }
                <dt>MAC</dt><dd>{{ d.mac || '—' }}@if (d.privateMac) { · <span matTooltip="Phones and some laptops show a random MAC instead of their real one">private</span> }</dd>
                <dt>Maker</dt><dd>{{ d.vendor || '—' }}@if (d.makerPrefix && d.sameMaker > 1) { · {{ d.sameMaker }} devices share {{ d.makerPrefix }} }</dd>
                <dt>Host name</dt><dd>{{ d.hostname || d.netbiosName || '—' }}@if (d.workgroup) { · {{ d.workgroup }} }</dd>
                <dt>Open ports</dt><dd>{{ d.openPorts || '—' }}</dd>
                <dt>Web page</dt><dd>{{ d.httpTitle || '—' }}</dd>
                <dt>First seen</dt><dd>{{ d.firstSeenAt | date:'d MMM yyyy HH:mm' }}</dd>
                <dt>Last connected</dt><dd>{{ d.lastSeenAt | date:'d MMM yyyy HH:mm' }} · seen {{ d.timesSeen }}×</dd>
              </dl>
              @if (isAdmin) {
                <div class="edit">
                  <label>Name <input [(ngModel)]="edit.name" placeholder="e.g. Thando's PC, Reception printer" /></label>
                  <label>Type
                    <select [(ngModel)]="edit.deviceType">@for (t of types; track t.key) { <option [value]="t.key">{{ typeLabel(t.key) }}</option> }</select>
                  </label>
                  @if (d.makerPrefix && d.sameMaker > 1 && edit.deviceType !== d.deviceType) {
                    <label class="chk"><input type="checkbox" [(ngModel)]="edit.applyToSameMaker" /> Also make the other {{ d.sameMaker - 1 }} from the same maker ({{ d.makerPrefix }}) {{ typeLabel(edit.deviceType) }}, and new ones too</label>
                  }
                  <label>Belongs to
                    <select [(ngModel)]="edit.owner">
                      <option [ngValue]="0">Nobody / shared</option>
                      <option [ngValue]="-1">Someone without a login…</option>
                      @for (p of people(); track p.id) { <option [ngValue]="p.id">{{ p.name }}@if (p.title) { · {{ p.title }} }</option> }
                    </select>
                  </label>
                  @if (edit.owner === -1) { <label>Name <input [(ngModel)]="edit.ownerName" placeholder="e.g. Front desk, Visitor Wi-Fi" /></label> }
                  <label>Where <input [(ngModel)]="edit.location" placeholder="e.g. Reception, Warehouse office" /></label>
                  <label class="chk"><input type="checkbox" [(ngModel)]="edit.isTrusted" /> Known, trusted device</label>
                  <label>Notes <textarea rows="2" [(ngModel)]="edit.notes"></textarea></label>
                  <button mat-stroked-button (click)="save(d)"><mat-icon>save</mat-icon> Save</button>
                </div>
              }
            } @else {
            @if (openGroup(); as gp) {
              <header class="g-head">
                <span class="badge" [style.background]="gp.color"><mat-icon>{{ gp.iconName }}</mat-icon></span>
                <div><b>{{ gp.label }}</b><small>{{ gp.devices.length }} in {{ gp.zoneLabel }}@if (gp.off) { · {{ gp.off }} not connected now }</small></div>
              </header>
              @for (w of gp.warn; track w) { <p class="warn-line"><mat-icon>report_problem</mat-icon>{{ w }}</p> }
              <ul class="g-list">
                @for (d of gp.devices; track d.id) {
                  <li><button type="button" (click)="select(d)" [class.dim]="devDim(d)">
                    <span class="sdot" [class.on]="d.isOnline"></span>
                    <span class="gl-name"><b>{{ title(d) }}</b><small>{{ d.ip }}@if (d.switchPort) { · port {{ d.switchPort }} }@if (!d.isOnline) { · {{ d.lastSeenAt | date:'d MMM HH:mm' }} }</small></span>
                    @if (d.isNew) { <em class="new">new</em> }
                  </button></li>
                }
              </ul>
            }
            }
          </aside>
        }
      </div>

      @if (sw(); as w) {
        @if (w.configured) {
          <section class="sw-card">
            <div class="grid-head">
              <h3>Switch ports <small>@if (w.map) { {{ w.map.devicesPlaced }} of {{ w.map.devicesSearched }} devices placed on a port · read {{ w.map.at | date:'d MMM HH:mm' }} } @else { not read yet }</small></h3>
              <span class="when">@if (w.running) { <mat-icon class="spin">autorenew</mat-icon> Reading the switches…@if (w.progress?.planned) { {{ w.progress!.done }} of up to {{ w.progress!.planned }} look-ups } }</span>
              @if (isAdmin) { <button mat-stroked-button (click)="readSwitches()" [disabled]="w.running"><mat-icon>lan</mat-icon> Read switches now</button> }
            </div>
            @if (w.map) {
              @for (s of orderedSwitches(); track s.sw.ip) {
                <div class="sw" [style.margin-left.px]="s.depth * 28">
                  <div class="sw-head">
                    <mat-icon>lan</mat-icon>
                    <b>{{ s.sw.name && s.sw.name.toLowerCase() !== 'ruijie' ? s.sw.name : 'Switch .' + s.sw.ip.split('.')[3] }}</b>
                    <small>{{ s.sw.model }} · {{ s.sw.ip }}
                      @if (s.sw.parent === 'router') { · to the router } @else if (s.sw.parent) { · plugged into {{ switchName(s.sw.parent) }} port {{ s.sw.parentPort }} }
                      @if (s.sw.poeTotalWatts) { · PoE {{ s.sw.poeUsedWatts ?? 0 }} of {{ s.sw.poeTotalWatts }} W }</small>
                    @if (s.sw.error) { <em class="err">{{ s.sw.error }}</em> }
                  </div>
                  <div class="ports">
                    @for (p of s.sw.ports; track p.port) {
                      <div class="port" [class.p-on]="p.up" [class.p-link]="!!p.linkTo" [matTooltip]="portTip(s.sw, p)">
                        <span class="pn">{{ p.port }}</span>
                        <span class="ps">{{ p.linkTo ? (p.linkTo === 'router' ? 'router' : '→ .' + p.linkTo.split('.')[3]) : shortSpeed(p.speed) }}</span>
                        @if (p.poeWatts) { <span class="pw">{{ p.poeWatts }} W</span> }
                        @for (d of portDevices(s.sw.ip, p.port); track d.id) {
                          <button type="button" class="pd" (click)="select(d)" [style.--c]="color(d.deviceType)"><mat-icon>{{ icon(d.deviceType) }}</mat-icon>{{ title(d) }}</button>
                        }
                      </div>
                    }
                  </div>
                </div>
              }
            } @else if (w.lastMessage) { <p class="small">{{ w.lastMessage }}</p> }
            @if (w.map && w.lastMessage && w.lastMessage.includes('Not read')) { <p class="small">{{ w.lastMessage }}</p> }
          </section>
        }
      }

      <section class="grid-card">
        <div class="grid-head">
          <h3>Every device <small>{{ filtered().length }} of {{ devices().length }}</small></h3>
          <input class="search" type="search" [ngModel]="q()" (ngModelChange)="q.set($event)" placeholder="Search name, IP, MAC, host…" aria-label="Search devices" />
          <select [ngModel]="show()" (ngModelChange)="show.set($event)" aria-label="Which devices">
            <option value="all">All</option><option value="online">Connected now</option><option value="offline">Not connected</option><option value="new">New</option>
          </select>
        </div>
        <div class="table-wrap">
          <table>
            <thead><tr><th></th><th>Device</th><th>Type</th><th>Belongs to</th><th>IP</th><th>MAC</th><th>Host name</th><th>Open ports</th><th>First seen</th><th>Last connected</th></tr></thead>
            <tbody>
              @for (d of filtered(); track d.id) {
                <tr [class.sel]="selected()?.id === d.id" (click)="select(d)">
                  <td><span class="sdot" [class.on]="d.isOnline" [matTooltip]="d.isOnline ? 'Connected in the last scan' : 'Not seen in the last scan'"></span></td>
                  <td><b>{{ title(d) }}</b>@if (d.isNew) { <em class="new">new</em> }@if (d.isTrusted) { <mat-icon class="trust" matTooltip="Known, trusted">verified</mat-icon> }</td>
                  <td><span class="tchip" [style.--c]="color(d.deviceType)"><mat-icon>{{ icon(d.deviceType) }}</mat-icon>{{ typeLabel(d.deviceType) }}</span></td>
                  <td>{{ d.ownerName || '—' }}@if (d.location) { <small class="loc">{{ d.location }}</small> }</td>
                  <td class="mono">{{ d.ip }}</td>
                  <td class="mono">{{ d.mac || '—' }}</td>
                  <td>{{ d.hostname || d.netbiosName || '—' }}</td>
                  <td class="mono small">{{ d.openPorts || '—' }}</td>
                  <td>{{ d.firstSeenAt | date:'d MMM HH:mm' }}</td>
                  <td>{{ d.isOnline ? 'Now' : (d.lastSeenAt | date:'d MMM yyyy HH:mm') }}</td>
                </tr>
              }
            </tbody>
          </table>
        </div>
        @if (isAdmin && settings(); as st) {
          <details class="settings">
            <summary>Scan settings</summary>
            <div class="srow">
              <label>Networks to scan <input [(ngModel)]="st.subnets" placeholder="192.168.10.0/23" /></label>
              <label>Gateway / main router <input [(ngModel)]="st.gateway" placeholder="192.168.10.1" /></label>
              <button mat-stroked-button (click)="saveSettings()">Save</button>
            </div>
            <p class="small">MAC addresses: Windows PCs, NAS and many printers give theirs to the scanner. For phones, cameras and the rest, run
              <code>tools/network/push-arp.ps1</code> on the server (it sends the server's ARP table here) with this key: <code>{{ st.arpKey }}</code></p>
          </details>
        }
      </section>
    }
  `,
  styles: [`
    :host { display: block; padding-top: 14px; }
    .net { display: grid; grid-template-columns: 290px minmax(0, 1fr); gap: 14px; align-items: start; }
    .net.with-drawer { grid-template-columns: 290px minmax(0, 1fr) 380px; }
    .net.rail-closed { grid-template-columns: 44px minmax(0, 1fr); }
    .net.rail-closed.with-drawer { grid-template-columns: 44px minmax(0, 1fr) 380px; }
    @media (max-width: 1250px) { .net, .net.with-drawer, .net.rail-closed.with-drawer { grid-template-columns: 1fr; } .net.rail-closed { grid-template-columns: 1fr; } .drawer { position: relative !important; } }
    .rail, .stage, .drawer { border: 1px solid var(--color-line); border-radius: var(--radius-md); background: var(--color-surface); }
    .rail { padding: 14px; display: flex; flex-direction: column; gap: 10px; }
    .rail-top { display: flex; align-items: center; justify-content: space-between; }
    .brand { display: flex; align-items: center; gap: 8px; font-weight: 800; font-size: 16px; }
    .bdot { width: 10px; height: 10px; border-radius: 50%; background: var(--color-primary, #2563eb); box-shadow: 0 0 8px var(--color-primary, #2563eb); }
    .kpi { display: flex; gap: 12px; align-items: center; }
    .kpi .big { font-weight: 800; font-size: 40px; line-height: 1; color: var(--color-ok, #16a34a); }
    .kpi-text { display: grid; font-size: 12px; color: var(--color-text-3); line-height: 1.35; } .kpi-text b { color: var(--color-text); font-size: 14px; }
    .scan { display: grid; gap: 6px; padding: 8px 10px; border: 1px solid var(--color-line); border-radius: 10px; }
    .scan-row { display: flex; align-items: center; gap: 10px; flex-wrap: wrap; }
    .when { display: flex; align-items: center; gap: 4px; font-size: var(--text-xs); color: var(--color-text-3); }
    .spin { animation: spin 1.2s linear infinite; font-size: 16px; width: 16px; height: 16px; vertical-align: -3px; }
    @keyframes spin { to { transform: rotate(360deg); } }
    .rail-h { margin: 6px 0 0; font-size: 11px; font-weight: 800; letter-spacing: .08em; text-transform: uppercase; color: var(--color-text-3); display: flex; align-items: center; gap: 6px; }
    .rail-h .count { background: var(--color-surface-2); border-radius: 999px; padding: 0 7px; font-size: 11px; color: var(--color-text-2); letter-spacing: 0; }
    .rail-note { margin: 0; font-size: 12.5px; color: var(--color-text-3); }
    .ins { display: grid; gap: 4px; padding: 9px 10px; border-radius: 10px; border: 1px solid var(--color-line); font-size: 12.5px; line-height: 1.4; }
    .ins.warn { border-color: color-mix(in srgb, #f59e0b 45%, var(--color-line)); background: color-mix(in srgb, #f59e0b 8%, transparent); }
    .ins.bad { border-color: color-mix(in srgb, #dc2626 45%, var(--color-line)); background: color-mix(in srgb, #dc2626 7%, transparent); }
    .ins.on { box-shadow: 0 0 0 2px var(--color-primary, #2563eb); }
    .ins-t { display: flex; gap: 6px; align-items: flex-start; } .ins-t mat-icon { font-size: 18px; width: 18px; height: 18px; flex: none; color: var(--color-text-3); }
    .ins.warn .ins-t mat-icon { color: #d97706; } .ins.bad .ins-t mat-icon { color: #dc2626; }
    .ins-d { color: var(--color-text-2); font-size: 12px; }
    .ins-act { display: flex; gap: 14px; }
    .link { border: 0; background: none; padding: 0; font: inherit; font-size: 12px; font-weight: 700; color: var(--color-primary, #2563eb); cursor: pointer; text-decoration: underline; text-underline-offset: 2px; }
    .speed-card { display: grid; gap: 4px; }
    .speed-now { display: flex; align-items: center; gap: 2px; font-size: 13px; } .speed-now mat-icon { font-size: 16px; width: 16px; height: 16px; color: var(--color-text-3); }
    .speed-now span { color: var(--color-text-3); font-size: 11.5px; margin-left: 6px; }
    .spark { width: 100%; height: auto; } .spark .grid { stroke: var(--color-line); stroke-dasharray: 3 3; } .spark .axis { stroke: var(--color-text-3); stroke-opacity: .5; }
    .spark .ax { font-size: 9.5px; fill: var(--color-text-3); } .spark .ax.r { text-anchor: end; }
    .spark rect.dn, .sk i.dn { fill: var(--color-primary, #2563eb); background: var(--color-primary, #2563eb); } .spark rect.up, .sk i.up { fill: #16a34a; background: #16a34a; }
    .sk { display: flex; align-items: center; gap: 4px; color: var(--color-text-3); font-size: 11px; } .sk i { width: 10px; height: 10px; border-radius: 2px; display: inline-block; }
    .rail-open { position: sticky; top: 8px; display: flex; flex-direction: column; align-items: center; gap: 8px; padding: 10px 0; border: 1px solid var(--color-line); border-radius: var(--radius-md); background: var(--color-surface); cursor: pointer; color: var(--color-text-2); font: inherit; font-size: 12px; font-weight: 700; }
    .rail-open span { writing-mode: vertical-rl; } .rail-open b { background: #d97706; color: #fff; border-radius: 999px; padding: 1px 6px; font-size: 11px; }
    .stage { display: flex; flex-direction: column; min-width: 0; }
    .toolbar { display: flex; flex-wrap: wrap; gap: 8px; align-items: center; padding: 8px; border-bottom: 1px solid var(--color-line); }
    .search { display: flex; align-items: center; gap: 6px; padding: 0 10px; border-radius: 10px; background: var(--color-surface-2); border: 1px solid var(--color-line); height: 36px; flex: 1 1 240px; min-width: 200px; }
    .search mat-icon { font-size: 18px; width: 18px; height: 18px; color: var(--color-text-3); }
    .search input { border: 0; background: none; outline: none; font: inherit; font-size: 13px; flex: 1; color: var(--color-text); min-width: 0; }
    .found { font-size: 11px; font-weight: 700; background: var(--color-primary, #2563eb); color: #fff; border-radius: 999px; padding: 1px 7px; }
    .seg { display: inline-flex; gap: 2px; padding: 3px; border-radius: 10px; background: var(--color-surface-2); border: 1px solid var(--color-line); }
    .seg button { display: inline-flex; align-items: center; gap: 5px; border: 0; background: none; padding: 5px 11px; border-radius: 8px; cursor: pointer; font: inherit; font-weight: 700; font-size: 12.5px; color: var(--color-text-3); }
    .seg button.on { background: var(--color-surface); color: var(--color-text); box-shadow: 0 1px 2px rgba(0,0,0,.12); }
    .seg mat-icon { font-size: 16px; width: 16px; height: 16px; }
    .tool { display: inline-flex; align-items: center; justify-content: center; gap: 4px; height: 32px; min-width: 32px; border-radius: 9px; border: 0; background: none; cursor: pointer; color: var(--color-text-2); font: inherit; font-size: 12.5px; font-weight: 700; }
    .tool.lbl { padding: 0 10px 0 6px; } .tool:hover { background: var(--color-surface-2); color: var(--color-text); }
    .tool mat-icon { font-size: 18px; width: 18px; height: 18px; }
    .hl-chip { display: inline-flex; align-items: center; gap: 4px; padding: 2px 4px 2px 10px; border-radius: 999px; background: color-mix(in srgb, var(--color-primary, #2563eb) 12%, transparent); color: var(--color-primary, #2563eb); font-size: 12px; font-weight: 700; }
    .hl-chip mat-icon { font-size: 16px; width: 16px; height: 16px; } .hl-chip button { border: 0; background: none; cursor: pointer; color: inherit; display: inline-grid; padding: 2px; }
    .canvas { padding: 6px; }
    svg { width: 100%; height: auto; display: block; }
    .zone { transition: opacity .15s; } .zone.faded { opacity: .45; }
    .zone-bg { fill: color-mix(in srgb, var(--zc) 5%, var(--color-surface)); stroke: color-mix(in srgb, var(--zc) 30%, var(--color-line)); stroke-width: 1.2; }
    .zone-label { font-size: 13.5px; font-weight: 800; fill: var(--color-text); letter-spacing: .02em; }
    .zone-sub { font-size: 11px; fill: var(--color-text-3); }
    .warnb circle { fill: #f59e0b; stroke: var(--color-surface); stroke-width: 2; } .warnb text { fill: #fff; font-weight: 900; font-size: 13px; text-anchor: middle; dominant-baseline: central; }
    .warnb.sm text { font-size: 11px; } .warnb { cursor: help; outline: none; }
    .hex { cursor: pointer; transition: opacity .15s; outline: none; }
    .hex-shape { fill: color-mix(in srgb, var(--hc) 9%, var(--color-surface)); stroke-width: 2; transition: stroke-width .12s; }
    .hex:hover .hex-shape, .hex:focus-visible .hex-shape { stroke-width: 3.5; }
    .hex.open .hex-shape { fill: color-mix(in srgb, var(--hc) 22%, var(--color-surface)); stroke-width: 3.5; }
    .hex.dim { opacity: .2; } .hex.hit .hex-shape { stroke-width: 4; filter: drop-shadow(0 0 6px var(--hc)); }
    .hex-n { font-size: 17px; font-weight: 800; text-anchor: middle; dominant-baseline: central; fill: var(--color-text); pointer-events: none; }
    .ico { font-family: 'Material Symbols Outlined', 'Material Icons'; text-anchor: middle; dominant-baseline: central; pointer-events: none; font-size: 20px; }
    .plate rect { fill: var(--color-surface); stroke: var(--color-line); } .plate text { font-size: 10.5px; font-weight: 700; fill: var(--color-text-2); text-anchor: middle; }
    .new-ring { fill: none; stroke: #dc2626; stroke-width: 2; animation: pulse 1.6s ease-out infinite; pointer-events: none; }
    @keyframes pulse { 0% { opacity: 1; } 100% { opacity: .15; } }
    .link-line { fill: none; stroke: var(--color-text-3); stroke-opacity: .45; stroke-width: 2; transition: stroke-opacity .15s; }
    .link-line.dashed { stroke-dasharray: 7 5; } .link-line.hot { stroke: var(--color-primary, #2563eb); stroke-opacity: .9; stroke-width: 2.6; } .link-line.faded { stroke-opacity: .1; }
    .dev { cursor: pointer; outline: none; transition: opacity .15s; } .dev.off { opacity: .8; } .dev.dim { opacity: .15; }
    .dev:hover circle, .dev:focus-visible circle { stroke-width: 3.5; } .dev.sel circle:last-of-type { stroke: var(--color-text); stroke-width: 3; }
    .dev-new { fill: none; stroke: #dc2626; stroke-width: 2; animation: pulse 1.6s ease-out infinite; }
    .legend { display: flex; flex-wrap: wrap; gap: 6px; align-items: center; padding: 8px 10px; border-top: 1px solid var(--color-line); }
    .chip { display: inline-flex; align-items: center; gap: 5px; border: 1px solid var(--color-line); background: var(--color-surface); border-radius: 999px; padding: 3px 10px; font: inherit; font-size: 12px; cursor: pointer; color: var(--color-text-2); }
    .chip .dot { width: 9px; height: 9px; border-radius: 50%; background: var(--c); } .chip b { color: var(--color-text); }
    .chip.off { opacity: .45; text-decoration: line-through; } .chip.off .dot { background: none; border: 1.5px solid var(--c); }
    .keys { display: inline-flex; flex-wrap: wrap; gap: 6px 14px; margin-left: auto; justify-content: flex-end; align-items: center; font-size: 11.5px; color: var(--color-text-3); }
    .key { display: inline-flex; align-items: center; gap: 5px; white-space: nowrap; } .key.muted { font-weight: 700; }
    .k-solid { stroke: var(--color-text-3); stroke-width: 2; } .k-dash { stroke: var(--color-text-3); stroke-width: 2; stroke-dasharray: 5 4; }
    .kb { display: inline-grid; place-items: center; width: 16px; height: 16px; border-radius: 50%; background: #f59e0b; color: #fff; font-weight: 900; font-size: 11px; }
    .kring { width: 12px; height: 12px; border-radius: 50%; border: 2px solid #dc2626; }
    .empty { display: grid; justify-items: center; gap: 6px; padding: 80px 20px; color: var(--color-text-2); text-align: center; }
    .empty mat-icon { font-size: 44px; width: 44px; height: 44px; color: var(--color-primary); }
    .drawer { padding: 16px 18px 18px; display: grid; gap: 14px; align-content: start; position: relative; }
    .drawer .close { position: absolute; right: 8px; top: 8px; }
    .drawer > header, .drawer > .g-head { padding-right: 30px; }
    .askp { display: grid; gap: 6px; padding: 10px; border-radius: 10px; border: 1px solid color-mix(in srgb, #7c3aed 35%, var(--color-line)); background: color-mix(in srgb, #7c3aed 6%, transparent); font-size: 13px; }
    .askp h3 { margin: 0; display: flex; align-items: center; gap: 6px; font-size: 13px; } .askp h3 mat-icon { font-size: 18px; width: 18px; height: 18px; color: #7c3aed; }
    .askp p { margin: 0; } .askp .q { color: var(--color-text-3); font-size: 12px; } .askp .answer { white-space: pre-wrap; line-height: 1.45; } .askp .err { color: var(--color-danger); }
    .muted { color: var(--color-text-3); }
    .back { display: inline-flex; align-items: center; gap: 4px; justify-self: start; } .back mat-icon { font-size: 16px; width: 16px; height: 16px; }
    .g-head { display: flex; gap: 10px; align-items: center; } .g-head div { display: grid; } .g-head small { color: var(--color-text-3); font-size: var(--text-xs); }
    .warn-line { display: flex; gap: 6px; margin: 0; font-size: 12.5px; color: #b45309; } .warn-line mat-icon { font-size: 16px; width: 16px; height: 16px; flex: none; }
    .g-list { list-style: none; margin: 0; padding: 0; display: grid; gap: 2px; }
    .g-list button { display: flex; align-items: center; gap: 8px; width: 100%; border: 0; background: none; padding: 6px; border-radius: 8px; cursor: pointer; text-align: left; font: inherit; color: var(--color-text); }
    .g-list button:hover { background: var(--color-surface-2); } .g-list button.dim { opacity: .45; }
    .gl-name { display: grid; flex: 1; min-width: 0; } .gl-name b { font-size: 13px; overflow: hidden; text-overflow: ellipsis; white-space: nowrap; } .gl-name small { font-size: 11.5px; color: var(--color-text-3); }
    .drawer header { display: flex; gap: 10px; align-items: center; }
    .drawer header div { flex: 1; display: grid; min-width: 0; }
    .drawer header small { color: var(--color-text-3); font-size: var(--text-xs); }
    .badge { width: 34px; height: 34px; border-radius: 50%; display: grid; place-items: center; color: #fff; flex: none; }
    .pill { font-size: 11px; padding: 2px 8px; border-radius: 999px; background: var(--color-surface-2); color: var(--color-text-3); }
    .pill.on { background: color-mix(in srgb, var(--color-ok) 18%, transparent); color: var(--color-ok); font-weight: 700; }
    .ai { display: flex; gap: 6px; margin: 0; font-size: var(--text-sm); color: var(--color-text-2); }
    .ai mat-icon { font-size: 16px; width: 16px; height: 16px; flex: none; }
    dl { display: grid; grid-template-columns: auto 1fr; gap: 7px 14px; margin: 0; font-size: var(--text-sm); line-height: 1.4; }
    dt { color: var(--color-text-3); } dd { margin: 0; word-break: break-word; }
    .edit { display: grid; gap: 12px; font-size: var(--text-sm); padding-top: 12px; border-top: 1px solid var(--color-line); }
    .edit input:not([type=checkbox]), .edit select, .edit textarea { width: 100%; box-sizing: border-box; padding: 8px 10px; }
    .edit .chk { display: flex; align-items: center; gap: 8px; font-weight: 500; color: var(--color-text-2); font-size: var(--text-sm); }
    .edit .chk input { width: 16px; height: 16px; margin: 0; flex: none; }
    .edit button { justify-self: start; }
    .edit label { display: grid; gap: 5px; color: var(--color-text-3); font-size: var(--text-xs); font-weight: 600; }
    .edit .chk { display: flex; align-items: center; gap: 6px; }
    .edit input, .edit select, .edit textarea, .grid-head input, .grid-head select, .srow input { font: inherit; font-size: var(--text-sm); padding: 6px 8px; border: 1px solid var(--color-line); border-radius: var(--radius-sm); background: var(--color-surface); color: var(--color-text); }
    .hint { display: flex; gap: 6px; margin: 0; color: var(--color-text-3); font-size: var(--text-sm); }
    h4 { margin: 6px 0 0; font-size: var(--text-xs); color: var(--color-text-2); text-transform: uppercase; letter-spacing: .05em; }
    .speed { display: flex; align-items: flex-end; gap: 4px; height: 90px; }
    .speed .bar { flex: 1; display: flex; align-items: flex-end; gap: 1px; height: 100%; }
    .speed i { display: block; flex: 1; border-radius: 2px 2px 0 0; }
    .dn { background: var(--color-primary, #2563eb); } .up { background: #16a34a; }
    .sk { display: flex; align-items: center; gap: 4px; color: var(--color-text-3); font-size: 11px; }
    .sk i { width: 10px; height: 10px; border-radius: 2px; display: inline-block; }
    .grid-card { margin-top: 14px; padding: 12px; }
    .grid-head { display: flex; align-items: center; gap: 10px; margin-bottom: 8px; flex-wrap: wrap; }
    .grid-head h3 { margin: 0; font-size: var(--text-md); flex: 1; }
    .grid-head h3 small { color: var(--color-text-3); font-weight: 400; margin-left: 6px; }
    .search { min-width: 240px; }
    .table-wrap { max-height: 520px; overflow: auto; }
    table { width: 100%; border-collapse: collapse; font-size: var(--text-sm); }
    th { position: sticky; top: 0; background: var(--color-surface); text-align: left; font-size: var(--text-xs); color: var(--color-text-3); padding: 6px 8px; border-bottom: 1px solid var(--color-line); }
    td { padding: 6px 8px; border-bottom: 1px solid var(--color-line); vertical-align: middle; }
    tr { cursor: pointer; } tr:hover td { background: var(--color-surface-2); } tr.sel td { background: color-mix(in srgb, var(--color-primary) 8%, transparent); }
    .mono { font-family: ui-monospace, Consolas, monospace; font-size: 12px; } .small { font-size: 11px; }
    .loc { display: block; font-size: 11px; color: var(--color-text-3); }
    .sdot { display: inline-block; width: 9px; height: 9px; border-radius: 50%; background: var(--color-line); }
    .sdot.on { background: var(--color-ok); box-shadow: 0 0 0 3px color-mix(in srgb, var(--color-ok) 20%, transparent); }
    .sw-card { margin-top: 16px; background: var(--color-surface); border: 1px solid var(--color-line); border-radius: var(--radius-lg); padding: 16px; }
    .sw { border-top: 1px solid var(--color-line); padding: 12px 0; }
    .sw-head { display: flex; align-items: center; gap: 8px; flex-wrap: wrap; margin-bottom: 8px; }
    .sw-head small { color: var(--color-text-muted); }
    .sw-head .err { color: var(--color-danger, #c62828); font-style: normal; font-size: var(--text-xs); }
    .ports { display: grid; grid-template-columns: repeat(auto-fill, minmax(150px, 1fr)); gap: 6px; align-items: start; }
    .port { border: 1px dashed var(--color-line); border-radius: 8px; padding: 6px; font-size: var(--text-xs); display: flex; flex-direction: column; gap: 3px; color: var(--color-text-muted); background: var(--color-surface); }
    .port.p-on { color: var(--color-text); border: 1px solid color-mix(in srgb, #16a34a 55%, var(--color-line)); box-shadow: inset 3px 0 0 #16a34a; }
    .port.p-link { background: color-mix(in srgb, var(--color-primary, #2563eb) 8%, transparent); border-color: color-mix(in srgb, var(--color-primary, #2563eb) 45%, var(--color-line)); }
    .port .pn { font-weight: 700; }
    .port .ps { color: var(--color-text-muted); }
    .port .pw { color: #b45309; font-weight: 600; }
    .port .pd { display: flex; align-items: center; gap: 3px; border: 0; background: none; padding: 0; color: var(--c); font: inherit; font-weight: 600; cursor: pointer; text-align: left; overflow: hidden; white-space: nowrap; text-overflow: ellipsis; }
    .port .pd mat-icon { font-size: 14px; width: 14px; height: 14px; flex: none; }
    .tchip { display: inline-flex; align-items: center; gap: 4px; color: var(--c); font-weight: 600; font-size: var(--text-xs); }
    .tchip mat-icon { font-size: 16px; width: 16px; height: 16px; }
    .new { margin-left: 6px; font-style: normal; font-size: 10px; font-weight: 700; color: #fff; background: var(--color-danger); padding: 1px 6px; border-radius: 999px; }
    .trust { font-size: 15px; width: 15px; height: 15px; color: var(--color-ok); vertical-align: -3px; margin-left: 4px; }
    .settings { margin-top: 12px; font-size: var(--text-sm); }
    .settings summary { cursor: pointer; color: var(--color-text-2); font-weight: 600; }
    .srow { display: flex; gap: 10px; align-items: flex-end; flex-wrap: wrap; margin: 8px 0; }
    .srow label { display: grid; gap: 3px; font-size: var(--text-xs); color: var(--color-text-3); }
    .settings code { font-size: 11px; background: var(--color-surface-2); padding: 1px 5px; border-radius: 4px; word-break: break-all; }
  `]
})
export class CortexNetworkComponent implements OnInit, OnDestroy {
  private readonly http = inject(HttpClient);
  private readonly toast = inject(ToastService);
  private readonly chat = inject(ChatService);
  private readonly url = `${environment.apiUrl}/network`;
  readonly W = W;
  readonly types = TYPES;
  readonly isAdmin = inject(AuthService).isAdmin;
  readonly hexPts = hexPoints(34);
  readonly hexPtsOuter = hexPoints(41);
  readonly views: { key: View; label: string; icon: string; help: string }[] = [
    { key: 'switch', label: 'Switch', icon: 'lan', help: 'One area per switch, devices grouped by type inside' },
    { key: 'type', label: 'Type', icon: 'category', help: 'Areas by kind of device' },
    { key: 'health', label: 'Health', icon: 'monitor_heart', help: 'Per switch: new, not identified, not connected, fine' },
  ];
  readonly wins: { key: Win; label: string; help: string }[] = [
    { key: 'now', label: 'Now', help: 'Connected in the last scan' },
    { key: 'today', label: 'Today', help: 'Connected at some point today' },
    { key: '30d', label: '30 days', help: 'Connected in the last 30 days' },
  ];

  readonly loading = signal(true);
  readonly data = signal<DevicesResponse | null>(null);
  readonly history = signal<Scan[]>([]);
  readonly settings = signal<{ subnets: string; gateway: string; arpKey: string } | null>(null);
  readonly selected = signal<Device | null>(null);
  readonly sw = signal<SwitchesResponse | null>(null);
  readonly people = signal<Person[]>([]);
  readonly typeFilter = signal<string | null>(null);
  readonly q = signal('');
  readonly show = signal<'all' | 'online' | 'offline' | 'new'>('all');
  readonly view = signal<View>(this.pref<View>('view', 'switch'));
  readonly win = signal<Win>('now');
  readonly railOpen = signal(this.pref<string>('rail', '1') === '1');
  readonly mq = signal('');
  readonly expanded = signal<string | null>(null);
  readonly hoverZone = signal<string | null>(null);
  readonly hidden = signal<Record<View, string[]>>({ switch: [], type: [], health: [] });
  readonly highlight = signal<{ key: string; title: string; ids: Set<number> } | null>(null);
  readonly askState = signal<{ question: string; answer: string; busy: boolean; error: string | null } | null>(null);
  private askSub: Subscription | null = null;
  /** owner: a user id, 0 = nobody, -1 = someone without a login (ownerName). */
  edit = { name: '', deviceType: 'unknown', notes: '', isTrusted: false, owner: 0, ownerName: '', location: '', applyToSameMaker: false };
  private timer: ReturnType<typeof setInterval> | null = null;
  private swTimer: ReturnType<typeof setInterval> | null = null;

  /** Switches as a tree: the one on the router first, each switch under the one it plugs into. */
  readonly orderedSwitches = computed(() => {
    const list = this.sw()?.map?.switches ?? [];
    const out: { sw: SwInfo; depth: number }[] = [];
    const seen = new Set<string>();
    const add = (s: SwInfo, depth: number) => {
      if (seen.has(s.ip)) return; seen.add(s.ip); out.push({ sw: s, depth });
      list.filter(c => c.parent === s.ip).sort((a, b) => (a.parentPort ?? 0) - (b.parentPort ?? 0)).forEach(c => add(c, depth + 1));
    };
    list.filter(s => !s.parent || s.parent === 'router' || !list.some(o => o.ip === s.parent)).forEach(s => add(s, 0));
    list.forEach(s => add(s, 0));
    return out;
  });

  readonly devices = computed(() => this.data()?.devices ?? []);
  readonly online = computed(() => this.devices().filter(d => d.isOnline));
  readonly offline = computed(() => this.devices().filter(d => !d.isOnline));
  readonly newCount = computed(() => this.devices().filter(d => d.isNew).length);
  readonly running = computed(() => !!this.data()?.running);
  readonly speed = computed(() => [...this.history()].reverse().find(s => s.downloadMbps != null || s.uploadMbps != null) ?? null);
  readonly subnets = computed(() => this.settings()?.subnets ?? 'the office network');
  readonly seen30 = computed(() => this.devices().filter(d => this.inWin(d, '30d')).length);

  readonly filtered = computed(() => {
    const q = this.q().trim().toLowerCase(), show = this.show(), tf = this.typeFilter();
    return this.devices().filter(d =>
      (show === 'all' || (show === 'online' && d.isOnline) || (show === 'offline' && !d.isOnline) || (show === 'new' && d.isNew)) &&
      (!tf || d.deviceType === tf) && (!q || this.matches(d, q)));
  });

  // ── What is on the map ─────────────────────────────────────────────────────
  private inWin(d: Device, w: Win): boolean {
    if (w === 'now') return d.isOnline;
    const t = new Date(d.lastSeenAt).getTime();
    if (w === 'today') { const m = new Date(); m.setHours(0, 0, 0, 0); return d.isOnline || t >= m.getTime(); }
    return d.isOnline || t >= Date.now() - 30 * 86400000;
  }
  private healthOf(d: Device): string { return d.isNew ? 'new' : UNKNOWN.has(d.deviceType) && !d.isTrusted ? 'unknown' : !d.isOnline ? 'off' : 'ok'; }
  private groupOf(d: Device, v: View): string { return v === 'health' ? this.healthOf(d) : d.deviceType; }
  private switchIps = computed(() => new Set((this.sw()?.map?.switches ?? []).map(s => s.ip)));
  private zoneOf(d: Device, v: View): string {
    if (v === 'type') return CATS.find(c => c.types.includes(d.deviceType))?.key ?? 'cat:unknown';
    if (d.deviceType === 'router') return 'router';
    return d.switchIp && this.switchIps().has(d.switchIp) ? 'sw:' + d.switchIp : 'none';
  }
  readonly hiddenKeys = computed(() => new Set(this.hidden()[this.view()]));
  /** In the time range, before the legend's hide switches. */
  private readonly inRange = computed(() => { const w = this.win(); return this.devices().filter(d => this.inWin(d, w)); });
  readonly visible = computed(() => { const v = this.view(), hid = this.hiddenKeys(); return this.inRange().filter(d => !hid.has(this.groupOf(d, v))); });

  readonly legendChips = computed(() => {
    const v = this.view(), all = this.inRange();
    const defs = v === 'health' ? HEALTH : TYPES;
    return defs.map(t => ({ key: t.key, label: t.label, color: t.color, count: all.filter(d => this.groupOf(d, v) === t.key).length })).filter(c => c.count > 0);
  });

  readonly matchIds = computed(() => { const q = this.mq().trim().toLowerCase(); return q ? new Set(this.devices().filter(d => this.matches(d, q)).map(d => d.id)) : null; });
  /** What the map points out: the search, else an insight's "Show on map". */
  readonly active = computed(() => this.matchIds() ?? this.highlight()?.ids ?? null);

  private zoneMeta(key: string): { label: string; sub: string; color: string; warn: string[] } {
    if (key.startsWith('cat:')) { const c = CATS.find(x => x.key === key)!; return { label: c.label, sub: '', color: c.color, warn: [] }; }
    if (key === 'router') return { label: 'Router and internet', sub: this.speed() ? `↓ ${this.speed()!.downloadMbps ?? '–'} ↑ ${this.speed()!.uploadMbps ?? '–'} Mbit/s` : '', color: '#0f766e', warn: [] };
    if (key === 'none') return { label: this.switchIps().size ? 'Not on a switch port' : 'Whole network', sub: this.switchIps().size ? 'Wi-Fi, or not placed on a port yet' : 'Read the switches to see where each device plugs in', color: '#64748b', warn: [] };
    const ip = key.slice(3), s = this.sw()?.map?.switches.find(x => x.ip === ip);
    const warn: string[] = [];
    if (s?.error) warn.push(s.error);
    if (s?.poeTotalWatts && (s.poeUsedWatts ?? 0) / s.poeTotalWatts >= 0.85) warn.push(`PoE nearly full: ${s.poeUsedWatts} of ${s.poeTotalWatts} W`);
    const up = s?.parent === 'router' ? 'to the router' : s?.parent ? `on ${this.switchName(s.parent)} port ${s.parentPort}` : '';
    return { label: this.switchName(ip), sub: [s?.model, ip, up].filter(Boolean).join(' · '), color: '#0e7490', warn };
  }

  readonly scene = computed(() => {
    const v = this.view(), vis = this.visible(), exp = this.expanded();
    // zone order: router, switches as a tree, then the rest
    const order = v === 'type' ? CATS.map(c => c.key) : ['router', ...this.orderedSwitches().map(s => 'sw:' + s.sw.ip), 'none'];
    const byZone = new Map<string, Device[]>();
    for (const d of vis) { const z = this.zoneOf(d, v); if (!byZone.has(z)) byZone.set(z, []); byZone.get(z)!.push(d); }
    const defs = v === 'health' ? HEALTH : TYPES;
    const zones: Zone[] = [];
    for (const key of order) {
      const ds = byZone.get(key); if (!ds?.length) continue;
      const meta = this.zoneMeta(key);
      const groups: Group[] = [];
      for (const t of defs) {
        const g = ds.filter(d => this.groupOf(d, v) === t.key); if (!g.length) continue;
        const nNew = g.filter(d => d.isNew).length, warn: string[] = [];
        if (v !== 'health') {
          if (nNew) warn.push(`${nNew} new since the last scan`);
          if (UNKNOWN.has(t.key)) warn.push('Not identified yet: open and name them');
        }
        const gkey = key + '|' + t.key;
        groups.push({ key: gkey, zone: key, zoneLabel: meta.label, label: t.label, short: t.label.length > 13 ? t.label.slice(0, 12) + '…' : t.label,
          icon: 'icon' in t ? t.icon : 'help', iconName: t.icon, color: t.color, devices: g.sort((a, b) => this.title(a).localeCompare(this.title(b))),
          off: g.filter(d => !d.isOnline).length, warn, isNew: nNew > 0, x: 0, y: 0 });
      }
      const nNew = ds.filter(d => d.isNew).length, nUnk = ds.filter(d => UNKNOWN.has(d.deviceType) && !d.isTrusted).length;
      const warn = [...meta.warn];
      if (nNew) warn.push(`${nNew} new device${nNew === 1 ? '' : 's'}`);
      if (nUnk && v !== 'type') warn.push(`${nUnk} not identified`);
      const open = groups.find(g => g.key === exp);
      const cols = Math.max(1, Math.min(groups.length, 6));
      const w = Math.max(250, PAD * 2 + cols * CW, open ? 380 : 0);
      const rows = Math.ceil(groups.length / cols);
      const dpr = Math.max(1, Math.floor((w - PAD * 2) / DOT));
      const shown = open ? open.devices.slice(0, MAX_DOTS) : [];
      const drows = Math.ceil(shown.length / dpr);
      const h = HEAD + rows * CH + (open ? 22 + drows * DOT + (open.devices.length > MAX_DOTS ? 20 : 0) : 0) + 10;
      const fit = (t: string, px: number) => { const n = Math.floor((w - 40 - (warn.length ? 24 : 0)) / px); return t.length > n ? t.slice(0, n - 1) + '…' : t; };
      zones.push({ key, ...meta, label: fit(meta.label, 8), sub: fit(meta.sub || `${ds.length} device${ds.length === 1 ? '' : 's'}`, 5.6), warn, x: 0, y: 0, w, h, groups, dots: [], dotsY: 0,
        dotsLabel: open ? `${open.label}: ${open.devices.length}` : '', more: open ? Math.max(0, open.devices.length - MAX_DOTS) : 0 });
      (zones[zones.length - 1] as any)._shown = shown; (zones[zones.length - 1] as any)._dpr = dpr; (zones[zones.length - 1] as any)._cols = cols; (zones[zones.length - 1] as any)._rows = rows;
    }
    // shelf-pack the zones into centred rows
    const GAP = 22; let y = 8; let row: Zone[] = []; let rowW = 0;
    const flush = () => {
      if (!row.length) return;
      let x = (W - (rowW - GAP)) / 2; const rh = Math.max(...row.map(z => z.h));
      for (const z of row) { z.x = x; z.y = y; x += z.w + GAP; }
      y += rh + GAP; row = []; rowW = 0;
    };
    for (const z of zones) { if (row.length && rowW + z.w > W) flush(); row.push(z); rowW += z.w + GAP; }
    flush();
    for (const z of zones) {
      const cols = (z as any)._cols as number, dpr = (z as any)._dpr as number, rows = (z as any)._rows as number, shown = (z as any)._shown as Device[];
      const inner = (z.w - PAD * 2 - cols * CW) / 2;
      z.groups.forEach((g, i) => { g.x = z.x + PAD + inner + (i % cols) * CW + CW / 2; g.y = z.y + HEAD + Math.floor(i / cols) * CH + 44; });
      z.dotsY = z.y + HEAD + rows * CH + 22;
      const dInner = (z.w - PAD * 2 - dpr * DOT) / 2;
      z.dots = shown.map((d, k) => ({ d, x: z.x + PAD + dInner + (k % dpr) * DOT + DOT / 2, y: z.dotsY + Math.floor(k / dpr) * DOT + DOT / 2 - 4 }));
    }
    // cables between switch areas
    const links: Link[] = [];
    if (v !== 'type') {
      const at = new Map(zones.map(z => [z.key, z]));
      for (const s of this.sw()?.map?.switches ?? []) {
        const child = at.get('sw:' + s.ip); if (!child || !s.parent) continue;
        const parent = at.get(s.parent === 'router' ? 'router' : 'sw:' + s.parent); if (!parent) continue;
        const [x1, y1, x2, y2] = this.edgePoints(parent, child);
        const mx = (x1 + x2) / 2, my = (y1 + y2) / 2;
        const vertical = Math.abs(y2 - y1) > Math.abs(x2 - x1);
        const d = vertical ? `M${x1},${y1} C${x1},${my} ${x2},${my} ${x2},${y2}` : `M${x1},${y1} C${mx},${y1} ${mx},${y2} ${x2},${y2}`;
        links.push({ key: parent.key + '>' + child.key, from: parent.key, to: child.key, d, dashed: s.parent === 'router', label: s.parentPort ? `port ${s.parentPort}` : '', mx, my });
      }
    }
    return { zones, links, h: Math.max(200, y) };
  });

  /** Where a cable leaves one area and enters the other: the facing edges. */
  private edgePoints(a: Zone, b: Zone): [number, number, number, number] {
    const acx = a.x + a.w / 2, bcx = b.x + b.w / 2;
    if (b.y >= a.y + a.h) return [acx, a.y + a.h, bcx, b.y];
    if (a.y >= b.y + b.h) return [acx, a.y, bcx, b.y + b.h];
    const acy = a.y + Math.min(a.h, 80) / 2 + 20, bcy = b.y + Math.min(b.h, 80) / 2 + 20;
    return bcx > acx ? [a.x + a.w, acy, b.x, bcy] : [a.x, acy, b.x + b.w, bcy];
  }

  readonly openGroup = computed(() => { const k = this.expanded(); if (!k) return null; for (const z of this.scene().zones) { const g = z.groups.find(x => x.key === k); if (g) return g; } return null; });
  readonly drawerOpen = computed(() => !!this.selected() || !!this.openGroup() || !!this.askState());
  /** While a device's details are open the insights fold to a strip, so the map keeps its room. */
  readonly railShown = computed(() => this.railOpen() && !this.selected());
  openRail(): void { this.railOpen.set(true); this.selected.set(null); }
  /** The area you point at or have open: its cables stand out, the others fade. */
  private readonly focusZone = computed(() => this.hoverZone() ?? this.openGroup()?.zone ?? (this.selected() ? this.zoneOf(this.selected()!, this.view()) : null));
  linkHot(l: Link): boolean { const f = this.focusZone(); return !!f && (l.from === f || l.to === f); }
  linkFaded(l: Link): boolean { const f = this.focusZone(); return !!f && l.from !== f && l.to !== f; }
  zoneFaded(z: Zone): boolean { const a = this.active(); return !!a && !z.groups.some(g => g.devices.some(d => a.has(d.id))); }
  groupDim(g: Group): boolean { const a = this.active(); return !!a && !g.devices.some(d => a.has(d.id)); }
  groupHit(g: Group): boolean { const a = this.active(); return !!a && g.devices.some(d => a.has(d.id)); }
  devDim(d: Device): boolean { const a = this.active(); return !!a && !a.has(d.id); }
  viewLabel(): string { return this.view() === 'type' ? 'by type' : this.view() === 'health' ? 'by health' : 'by switch'; }
  winPhrase(): string { return this.win() === 'now' ? 'connected in the last scan' : this.win() === 'today' ? 'connected today' : 'connected in the last 30 days'; }

  // ── Insights: counted from the scan and the switches, nothing guessed ─────────
  readonly insights = computed<Insight[]>(() => {
    const all = this.devices(), out: Insight[] = [];
    const ids = (l: Device[]) => l.map(d => d.id);
    const nw = all.filter(d => d.isNew);
    if (nw.length) out.push({ key: 'new', icon: 'fiber_new', tone: 'bad', title: `${nw.length} new device${nw.length === 1 ? '' : 's'} since the last scan`,
      detail: nw.slice(0, 3).map(d => `${this.title(d)} (${d.ip})`).join(', ') + (nw.length > 3 ? '…' : ''), ids: ids(nw) });
    for (const s of this.sw()?.map?.switches ?? []) if (s.error) out.push({ key: 'err:' + s.ip, icon: 'lan', tone: 'bad', title: `${this.switchName(s.ip)} could not be read`, detail: s.error, ids: ids(all.filter(d => d.ip === s.ip)) });
    const unk = all.filter(d => UNKNOWN.has(d.deviceType) && !d.isTrusted && d.isOnline);
    if (unk.length) out.push({ key: 'unknown', icon: 'help', tone: 'warn', title: `${unk.length} connected device${unk.length === 1 ? '' : 's'} not identified`, detail: 'Open one and give it a type and a name, or mark it trusted.', ids: ids(unk) });
    const onPort = unk.filter(d => d.switchIp && d.switchPort);
    for (const d of onPort.slice(0, 3)) out.push({ key: 'port:' + d.id, icon: 'settings_ethernet', tone: 'warn', title: `Port ${d.switchPort} on ${this.switchName(d.switchIp)} has an unknown device`, detail: `${d.ip}${d.vendor ? ' · ' + d.vendor : ''}${d.mac ? ' · ' + d.mac : ''}`, ids: [d.id] });
    if (onPort.length > 3) out.push({ key: 'port:more', icon: 'settings_ethernet', tone: 'warn', title: `${onPort.length - 3} more switch ports with an unknown device`, detail: '', ids: ids(onPort.slice(3)) });
    for (const s of this.sw()?.map?.switches ?? []) if (s.poeTotalWatts && (s.poeUsedWatts ?? 0) / s.poeTotalWatts >= 0.85)
      out.push({ key: 'poe:' + s.ip, icon: 'bolt', tone: 'warn', title: `${this.switchName(s.ip)} PoE nearly full`, detail: `${s.poeUsedWatts} of ${s.poeTotalWatts} W used. Another camera or phone may not power up.`, ids: ids(all.filter(d => d.switchIp === s.ip && d.poeWatts)) });
    const gone = all.filter(d => d.isTrusted && !d.isOnline && this.inWin(d, '30d'));
    if (gone.length) out.push({ key: 'gone', icon: 'cloud_off', tone: 'info', title: `${gone.length} known device${gone.length === 1 ? '' : 's'} not connected now`, detail: gone.slice(0, 3).map(d => this.title(d)).join(', ') + (gone.length > 3 ? '…' : ''), ids: ids(gone), win: '30d' });
    const shared = new Map<string, Device[]>();
    for (const d of all) if (d.isOnline && d.switchIp && d.switchPort && (d.portShared ?? 0) > 1) { const k = d.switchIp + ':' + d.switchPort; if (!shared.has(k)) shared.set(k, []); shared.get(k)!.push(d); }
    if (shared.size) out.push({ key: 'shared', icon: 'device_hub', tone: 'info', title: `${shared.size} port${shared.size === 1 ? '' : 's'} with several devices`, detail: 'A small switch or Wi-Fi point is plugged in there.', ids: [...shared.values()].flat().map(d => d.id) });
    const s = this.speed();
    if (s?.downloadMbps != null) {
      const prev = this.history().filter(x => x.downloadMbps != null && x.id !== s.id).map(x => x.downloadMbps!);
      const avg = prev.length ? prev.reduce((a, b) => a + b, 0) / prev.length : null;
      if (avg && s.downloadMbps < avg * 0.6) out.push({ key: 'slow', icon: 'speed', tone: 'warn', title: `Internet slower than usual: ↓ ${s.downloadMbps} Mbit/s`, detail: `The last scans averaged ${avg.toFixed(0)} Mbit/s.`, ids: [] });
    }
    return out;
  });
  readonly warnCount = computed(() => this.insights().filter(i => i.tone !== 'info').length);

  readonly speedMax = computed(() => { const m = Math.max(1, ...this.history().map(s => Math.max(s.downloadMbps ?? 0, s.uploadMbps ?? 0))); const step = m > 200 ? 100 : m > 50 ? 20 : 10; return Math.ceil(m / step) * step; });
  readonly speedBars = computed(() => {
    const list = this.history(), max = this.speedMax(), n = Math.max(1, list.length), slot = 222 / n, w = Math.max(1.5, slot * 0.4);
    return list.map((s, i) => ({ id: s.id, at: s.startedAt, dn: s.downloadMbps, up: s.uploadMbps, x: 36 + i * slot, w, hd: ((s.downloadMbps ?? 0) / max) * 64, hu: ((s.uploadMbps ?? 0) / max) * 64 }));
  });

  // ── Actions ─────────────────────────────────────────────────────────────────
  setView(v: View): void { this.view.set(v); this.expanded.set(null); this.savePref('view', v); }
  toggleHidden(k: string): void { const v = this.view(); this.hidden.update(h => ({ ...h, [v]: h[v].includes(k) ? h[v].filter(x => x !== k) : [...h[v], k] })); }
  toggleGroup(g: Group): void { this.selected.set(null); this.expanded.set(this.expanded() === g.key ? null : g.key); }
  resetMap(): void { this.expanded.set(null); this.mq.set(''); this.highlight.set(null); this.selected.set(null); this.hidden.set({ switch: [], type: [], health: [] }); }
  closeDrawer(): void { this.stopAsk(); this.askState.set(null); this.selected.set(null); this.expanded.set(null); }

  showOnMap(i: Insight): void {
    if (this.highlight()?.key === i.key) { this.highlight.set(null); return; }
    this.mq.set('');
    const set = new Set(i.ids);
    this.highlight.set({ key: i.key, title: i.title, ids: set });
    const hit = this.devices().filter(d => set.has(d.id));
    if (i.win || hit.some(d => !this.inWin(d, this.win()))) this.win.set(i.win ?? '30d');
    if (hit.some(d => this.hiddenKeys().has(this.groupOf(d, this.view())))) this.hidden.update(h => ({ ...h, [this.view()]: [] }));
    // all in one group: open it
    const keys = new Set(hit.map(d => this.zoneOf(d, this.view()) + '|' + this.groupOf(d, this.view())));
    this.expanded.set(keys.size === 1 ? [...keys][0] : null);
    if (hit.length === 1) this.select(hit[0]); else this.selected.set(null);
  }

  selectFirstMatch(): void {
    const m = this.matchIds(); if (!m?.size) return;
    const d = this.visible().find(x => m.has(x.id)) ?? this.devices().find(x => m.has(x.id));
    if (d) this.select(d);
  }

  ask(i: Insight): void {
    const q = `About our office network: ${i.title}.${i.detail ? ' ' + i.detail : ''} What should we check or do about it?`;
    this.askSub?.unsubscribe();
    this.askState.set({ question: q, answer: '', busy: true, error: null });
    this.askSub = this.chat.sendMessage(q).subscribe({
      next: t => this.askState.update(a => a ? { ...a, answer: a.answer + t } : a),
      error: e => this.askState.update(a => a ? { ...a, busy: false, error: typeof e === 'string' ? e : 'Welly could not be reached. Please try again.' } : a),
      complete: () => this.askState.update(a => a ? { ...a, busy: false, answer: this.plain(a.answer) } : a),
    });
  }
  stopAsk(): void { this.askSub?.unsubscribe(); this.askSub = null; this.askState.update(a => a && a.busy ? { ...a, busy: false, answer: this.plain(a.answer), error: a.answer ? null : 'Stopped.' } : a); }
  private plain(t: string): string { return t.replace(/\*\*(.+?)\*\*/g, '$1').replace(/^#{1,6}\s*/gm, '').replace(/^\s*[-*]\s+/gm, '• ').trim(); }

  @HostListener('keydown.escape')
  onEsc(): void { if (this.askState()) { this.stopAsk(); this.askState.set(null); } else if (this.selected()) this.selected.set(null); else if (this.expanded()) this.expanded.set(null); else if (this.highlight()) this.highlight.set(null); }

  private matches(d: Device, q: string): boolean {
    return [d.name, d.aiNote, d.ip, d.mac, d.hostname, d.netbiosName, d.httpTitle, d.ownerName, d.location, d.vendor, d.switchPort ? `port ${d.switchPort}` : null, this.title(d)].some(v => v?.toLowerCase().includes(q));
  }
  private pref<T extends string>(k: string, def: T): T { try { return (localStorage.getItem('cortex.net.' + k) as T) || def; } catch { return def; } }
  private savePref(k: string, v: string): void { try { localStorage.setItem('cortex.net.' + k, v); } catch { } }

  constructor() { effect(() => this.savePref('rail', this.railOpen() ? '1' : '0')); }

  ngOnInit(): void {
    this.load();
    this.loadSwitches();
    this.swTimer = setInterval(() => { if (this.sw()?.running) this.loadSwitches(); }, 15000);
    this.http.get<Scan[]>(`${this.url}/scans`, { params: { take: 24 } }).subscribe({ next: s => this.history.set(s.filter(x => x.status === 'done').reverse()) });
    if (this.isAdmin) this.http.get<{ subnets: string; gateway: string; arpKey: string }>(`${this.url}/settings`).subscribe({ next: s => this.settings.set(s), error: () => {} });
    this.timer = setInterval(() => { if (this.running()) this.load(true); }, 8000);
  }
  ngOnDestroy(): void { if (this.timer) clearInterval(this.timer); if (this.swTimer) clearInterval(this.swTimer); this.askSub?.unsubscribe(); }

  load(quiet = false): void {
    const wasRunning = this.running();
    this.http.get<DevicesResponse>(`${this.url}/devices`).subscribe({
      next: r => {
        this.data.set(r); this.loading.set(false);
        const sel = this.selected(); if (sel) this.selected.set(r.devices.find(d => d.id === sel.id) ?? null);
        if (wasRunning && !r.running) {
          this.toast.done(`Scan finished: ${r.devices.filter(d => d.isOnline).length} devices connected.`);
          this.http.get<Scan[]>(`${this.url}/scans`, { params: { take: 24 } }).subscribe({ next: s => this.history.set(s.filter(x => x.status === 'done').reverse()) });
        }
      },
      error: e => { this.loading.set(false); if (!quiet) this.toast.error(e?.error?.message || 'Could not load the network map'); }
    });
  }

  loadSwitches(): void {
    this.http.get<SwitchesResponse>(`${this.url}/switches`).subscribe({ next: r => this.sw.set(r), error: () => {} });
  }

  readSwitches(): void {
    this.http.post<{ started: boolean; message: string }>(`${this.url}/switches/read`, {}).subscribe({
      next: r => {
        if (!r.started) { this.toast.error(r.message); return; }
        this.toast.done(r.message); this.sw.update(w => w ? { ...w, running: true } : w);
        const t = setInterval(() => this.http.get<SwitchesResponse>(`${this.url}/switches`).subscribe({ next: x => {
          this.sw.set(x); if (!x.running) { clearInterval(t); this.load(true); this.toast.done(x.lastMessage || 'Switches read.'); }
        } }), 10000);
      },
      error: e => this.toast.error(e?.error?.message || 'Could not read the switches')
    });
  }

  switchName(ip: string | null): string {
    if (!ip) return '';
    const s = this.sw()?.map?.switches.find(x => x.ip === ip);
    const d = this.devices().find(x => x.ip === ip);
    return d?.name || (s?.name && s.name.toLowerCase() !== 'ruijie' ? s.name : null) || `switch .${ip.split('.')[3]}`;
  }
  portDevices(ip: string, port: number): Device[] { return this.devices().filter(d => d.switchIp === ip && d.switchPort === port); }
  shortSpeed(s: string | null): string { if (!s) return 'down'; const m = s.match(/(\d+)M/); return m ? (m[1] === '1000' ? '1 Gb' : m[1] + ' Mb') : s; }
  portTip(s: SwInfo, p: SwPort): string {
    const parts = [`Port ${p.port}`, p.up ? (p.speed ?? 'up') : 'nothing plugged in / down'];
    if (p.linkTo) parts.push(p.linkTo === 'router' ? 'leads to the router' : `link to ${this.switchName(p.linkTo)}`);
    if (p.poeWatts) parts.push(`${p.poeWatts} W PoE`);
    if (p.devices > 1) parts.push(`${p.devices} devices — a small switch or Wi-Fi point is plugged in here`);
    return parts.join(' · ');
  }

  scanNow(): void {
    this.http.post(`${this.url}/scan`, {}).subscribe({
      next: () => { this.toast.done('Scanning the network… this takes a minute or two, then the internet speed test runs.'); this.data.update(d => d ? { ...d, running: true } : d); },
      error: e => this.toast.error(e?.error?.message || 'Could not start the scan')
    });
  }

  setScheduled(on: boolean): void {
    this.http.put(`${environment.apiUrl}/ai-workers/automations/network-scan/enabled`, { enabled: on }).subscribe({
      next: () => { this.data.update(d => d ? { ...d, scheduled: on } : d); this.toast.done(on ? 'The network is scanned every 2 hours.' : 'Scheduled scans switched off.'); },
      error: e => this.toast.error(e?.error?.message || 'Could not change it')
    });
  }

  select(d: Device): void {
    this.selected.set(d);
    // open its group on the map, so the device is drawn
    if (this.inWin(d, this.win()) && !this.hiddenKeys().has(this.groupOf(d, this.view()))) this.expanded.set(this.zoneOf(d, this.view()) + '|' + this.groupOf(d, this.view()));
    this.edit = { name: d.name ?? '', deviceType: d.deviceType, notes: d.notes ?? '', isTrusted: d.isTrusted,
      owner: d.ownerUserId ?? (d.ownerName ? -1 : 0), ownerName: d.ownerUserId ? '' : (d.ownerName ?? ''), location: d.location ?? '', applyToSameMaker: false };
    if (this.isAdmin && !this.people().length) this.http.get<Person[]>(`${this.url}/people`).subscribe({ next: p => this.people.set(p), error: () => {} });
  }

  save(d: Device): void {
    const e = this.edit;
    const body = {
      name: e.name, notes: e.notes, isTrusted: e.isTrusted, location: e.location,
      deviceType: e.deviceType !== d.deviceType ? e.deviceType : null,
      ownerUserId: e.owner > 0 ? e.owner : 0, ownerName: e.owner === -1 ? e.ownerName : null,
      applyToSameMaker: e.applyToSameMaker && e.deviceType !== d.deviceType
    };
    this.http.put<{ alsoChanged: number }>(`${this.url}/devices/${d.id}`, body).subscribe({
      next: r => { this.toast.done(r?.alsoChanged ? `Saved, and ${r.alsoChanged} more from the same maker.` : 'Saved.'); this.load(true); },
      error: e => this.toast.error(e?.error?.message || 'Could not save')
    });
  }

  saveSettings(): void {
    const s = this.settings(); if (!s) return;
    this.http.put(`${this.url}/settings`, { subnets: s.subnets, gateway: s.gateway }).subscribe({
      next: () => this.toast.done('Scan settings saved.'), error: e => this.toast.error(e?.error?.message || 'Could not save')
    });
  }

  countOf(t: string): number { return this.devices().filter(d => d.deviceType === t).length; }
  color(t: string): string { return T.get(t)?.color ?? '#64748b'; }
  icon(t: string): string { return T.get(t)?.icon ?? 'help'; }
  typeLabel(t: string): string { const one: Record<string, string> = { pc: 'Office PC', switch: 'Switch', nas: 'NAS', iot: 'Smart device', unknown: 'Unknown', voip_phone: 'Desk phone (VoIP)', phone: 'Mobile phone', tv: 'TV / screen', other: 'Other' }; const x = T.get(t); return one[t] ?? (x ? x.label.replace(/s$/, '') : t); }
  /** "PC", "laptop", "desk phone (VoIP)", "NAS": how the type reads after a person's name. */
  ownedLabel(t: string): string { const l = this.typeLabel(t).replace(/^Office /, ''); return /^[A-Z]{2}/.test(l) ? l : l[0].toLowerCase() + l.slice(1); }
  title(d: Device): string { return d.name || (d.ownerName ? `${d.ownerName}'s ${this.ownedLabel(d.deviceType)}` : null) || d.aiNote?.split(/[.,;]/)[0] || d.netbiosName || d.hostname || d.ip; }
}
