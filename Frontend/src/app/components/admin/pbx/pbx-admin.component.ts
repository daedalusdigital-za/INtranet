import { Component, OnDestroy, OnInit, computed, inject, signal } from '@angular/core';
import { CommonModule } from '@angular/common';
import { FormsModule } from '@angular/forms';
import { HttpClient } from '@angular/common/http';
import { RouterModule } from '@angular/router';
import { MatButtonModule } from '@angular/material/button';
import { MatIconModule } from '@angular/material/icon';
import { MatTooltipModule } from '@angular/material/tooltip';
import { environment } from '../../../../environments/environment';
import { ToastService } from '../../../ui/toast.service';
import { SkeletonRowsComponent } from '../../../ui/skeleton-rows/skeleton-rows.component';
import { PhoneService } from '../../../services/phone.service';
import { SoftphoneService } from '../../../services/softphone.service';

interface Ext {
  extension: string; name: string | null; userId: number | null; department: string | null; status: string; ip: string | null;
  accountType: string | null; phoneModel: string | null; mac: string | null; deviceId: number | null; switchIp: string | null; switchPort: number | null;
  poeWatts: number | null; callsToday: number; missedToday: number; talkToday: number; callsWeek: number; lastCall: string | null;
}
interface Outside { number: string; name: string | null; calls: number; inbound: number; outbound: number; missed: number; last: string; }
interface LiveCall { id: string; from: string; fromName: string | null; to: string; toName: string | null; state: string; since: string | null; direction: string; }
interface Overview {
  ucm: { configured: boolean; connected: boolean; error: string | null; address: string; model: string; extensions: number; online: number; lastSync: string | null; lastAdded: number };
  records: { total: number; first: string | null; last: string | null };
  today: { calls: number; inbound: number; missed: number; outbound: number; internal: number; talkSeconds: number };
  activeCalls: LiveCall[]; extensions: Ext[]; outside: Outside[];
  hours: { hour: number; inbound: number; outbound: number; internal: number }[];
  days: { date: string; calls: number; missed: number }[];
}
interface Cdr {
  callId: string; callerNumber: string; callerName: string; calleeNumber: string; calleeName: string; direction: string; startTime: string;
  answerTime: string; endTime: string; duration: number; durationFormatted: string; billableSeconds: number; disposition: string; trunkName: string;
  extension: string; extensionName: string; recordingUrl: string;
  summary?: string | null; tags?: string | null; followUp?: boolean; mood?: string | null;
}
interface Transcript { id: number; recordingFile: string; callStart: string; language: string | null; text: string | null; durationSec: number; summary: string | null; tags: string | null; followUp: boolean; mood: string | null; summaryModel: string | null; error: string | null; }
interface CdrResponse { records: Cdr[]; totalRecords: number; page: number; pageSize: number; totalPages: number; }
interface LiveExt { extension: string; name: string | null; department: string | null; status: string; other: string | null; otherName: string | null; seconds: number | null; callDirection: 'in' | 'out' | null; }
interface LiveCallRow { id: string; from: string; fromName: string | null; to: string; toName: string | null; state: string; direction: string; seconds: number; }
interface LiveBoard { ok: boolean; error: string | null; at: string; counts: { onCall: number; ringing: number; available: number; offline: number; calls: number; inbound: number; outbound: number; internalCalls: number }; calls: LiveCallRow[]; extensions: LiveExt[]; }
type Tab = 'live' | 'overview' | 'extensions' | 'calls' | 'numbers' | 'phones' | 'monitoring';
interface MonPolicy { extensions: string[]; listenCode: string; whisperCode: string; showLive: boolean; }
interface MonSession { id: number; agentExtension: string; agentName: string | null; mode: string; supervisorName: string | null; supervisorExtension: string | null; otherParty: string | null; startedAt: string; endedAt: string | null; notes: string | null; }
interface Softphones { wsUrl: string; phones: { userId: number; name: string | null; extension: string; hasPassword: boolean; updatedAt: string }[]; people: { id: number; name: string }[]; }

/**
 * Admin settings → Phone system: the Grandstream UCM, every extension (who, status, IP, where the phone plugs in,
 * calls today), the full call history with search and filters (open a call to see every leg), and the outside
 * numbers that call most. Data: api/pbx/overview, api/pbx/cdr, api/pbx/calls/{id}.
 */
@Component({
  selector: 'app-pbx-admin',
  standalone: true,
  imports: [CommonModule, FormsModule, RouterModule, MatButtonModule, MatIconModule, MatTooltipModule, SkeletonRowsComponent],
  template: `
    <div class="pbx">
      <header class="top">
        <div>
          @if (ov(); as o) {
            <p class="sub">
              <span class="dot" [class.ok]="o.ucm.connected" [class.bad]="o.ucm.configured && !o.ucm.connected"></span>
              @if (!o.ucm.configured) { The Grandstream UCM is not set up — add its API login under <a routerLink="/settings/integrations">Integrations & API keys</a>. }
              @else if (o.ucm.connected) { {{ o.ucm.model }} at {{ o.ucm.address }} · {{ o.ucm.online }} of {{ o.ucm.extensions }} extensions online }
              @else { Can't reach the UCM: {{ o.ucm.error }} }
              · {{ o.records.total | number }} calls on record@if (o.records.first) { since {{ o.records.first | date:'d MMM yyyy' }} }
              @if (o.ucm.lastSync) { · history pulled {{ o.ucm.lastSync | date:'HH:mm' }} }
            </p>
          }
        </div>
        <div class="acts">
          <button mat-flat-button color="primary" (click)="startCall()" [attr.aria-expanded]="mc.open"><mat-icon>call</mat-icon> Make a call</button>
          <button mat-stroked-button (click)="syncNow()" [disabled]="syncing()"><mat-icon>sync</mat-icon> {{ syncing() ? 'Pulling…' : 'Pull calls now' }}</button>
          <button mat-icon-button (click)="loadOverview()" matTooltip="Refresh" aria-label="Refresh"><mat-icon>refresh</mat-icon></button>
        </div>
      </header>

      <nav class="tabs" role="tablist">
        @for (t of tabs; track t.key) {
          <button type="button" role="tab" [class.on]="tab() === t.key" [attr.aria-selected]="tab() === t.key" (click)="setTab(t.key)">
            <mat-icon>{{ t.icon }}</mat-icon>{{ t.label }}
          </button>
        }
      </nav>

      @if (mc.open) {
        <section class="card makecall" aria-label="Make a call">
          <div class="mc-head"><h3><mat-icon>call</mat-icon> Make a call</h3><button mat-icon-button (click)="mc.open = false" aria-label="Close"><mat-icon>close</mat-icon></button></div>

          @if (softphone.call(); as c) {
            <div class="mc-live">
              <span class="live-dot"></span>
              <b>{{ c.state === 'talking' ? 'On the call with' : c.state === 'ringing' ? 'Incoming from' : c.state === 'ended' ? 'Call ended —' : 'Calling' }} {{ c.name || c.number }}</b>
              <span class="grow"></span>
              @if (c.state === 'talking') {
                <button mat-stroked-button (click)="softphone.toggleMute()"><mat-icon>{{ c.muted ? 'mic_off' : 'mic' }}</mat-icon> {{ c.muted ? 'Unmute' : 'Mute' }}</button>
                <button mat-stroked-button (click)="softphone.toggleHold()"><mat-icon>{{ c.held ? 'play_arrow' : 'pause' }}</mat-icon> {{ c.held ? 'Resume' : 'Hold' }}</button>
              }
              @if (c.state !== 'ended') { <button mat-flat-button color="warn" (click)="softphone.hangup()"><mat-icon>call_end</mat-icon> Hang up</button> }
            </div>
          } @else {
            <div class="mc-grid">
              <div class="mc-step">
                <span class="mc-n">1</span>
                <div class="mc-body">
                  <b>Call from</b>
                  <div class="seg" role="radiogroup" aria-label="Call from">
                    <button type="button" role="radio" [attr.aria-checked]="mc.via === 'browser'" [class.on]="mc.via === 'browser'" (click)="mc.via = 'browser'"><mat-icon>headset_mic</mat-icon> This browser</button>
                    <button type="button" role="radio" [attr.aria-checked]="mc.via === 'desk'" [class.on]="mc.via === 'desk'" (click)="mc.via = 'desk'"><mat-icon>deskphone</mat-icon> A desk phone</button>
                  </div>
                  @if (mc.via === 'browser') {
                    @if (!softphone.assigned()) {
                      <p class="muted small">You don't have a browser phone yet. Give yourself a spare extension on <a href="javascript:;" (click)="setTab('phones'); mc.open = false">Browser phones</a> — then you can call with your headset.</p>
                    } @else {
                      <p class="small"><span class="dot-s" [attr.data-s]="softphone.state()"></span> Extension <b>{{ softphone.extension() }}</b> ·
                        {{ softphone.state() === 'ready' ? 'ready — uses your microphone and speakers' : softphone.state() === 'connecting' ? 'connecting…' : 'not connected' }}
                        @if (softphone.state() === 'failed') { · <a href="javascript:;" (click)="softphone.connect()">try again</a> }</p>
                    }
                  } @else {
                    <select [(ngModel)]="mc.from" aria-label="Extension that rings first">
                      <option value="">Choose the extension that rings first…</option>
                      @for (e of fromChoices(); track e.extension) { <option [value]="e.extension">{{ e.extension }} · {{ e.name || 'no name' }} · {{ e.status }}</option> }
                    </select>
                    <p class="muted small">That phone rings first. Pick it up and the phone system dials the other side.</p>
                  }
                </div>
              </div>

              <div class="mc-step">
                <span class="mc-n">2</span>
                <div class="mc-body">
                  <b>Who to call</b>
                  <div class="seg" role="radiogroup" aria-label="Internal or external">
                    <button type="button" role="radio" [attr.aria-checked]="mc.kind === 'internal'" [class.on]="mc.kind === 'internal'" (click)="mc.kind = 'internal'"><mat-icon>apartment</mat-icon> Internal extension</button>
                    <button type="button" role="radio" [attr.aria-checked]="mc.kind === 'external'" [class.on]="mc.kind === 'external'" (click)="mc.kind = 'external'"><mat-icon>public</mat-icon> Outside number</button>
                  </div>
                  @if (mc.kind === 'internal') {
                    <input [(ngModel)]="mc.extQ" placeholder="Find a person or extension…" aria-label="Find an extension" />
                    <div class="mc-pick" role="listbox" aria-label="Extensions">
                      @for (e of toChoices(); track e.extension) {
                        <button type="button" role="option" [attr.aria-selected]="mc.to === e.extension" [class.on]="mc.to === e.extension" (click)="mc.to = e.extension">
                          <span class="dot-s" [attr.data-s]="e.status === 'Available' ? 'ready' : e.status === 'Offline' ? 'off' : 'busy'"></span>
                          <b class="mono">{{ e.extension }}</b> <span class="nm">{{ e.name || '—' }}</span> <small>{{ e.status }}</small>
                        </button>
                      }
                    </div>
                  } @else {
                    <input [(ngModel)]="mc.number" (keydown.enter)="placeCall()" placeholder="e.g. 082 123 4567 or 011 555 0000" aria-label="Outside number" inputmode="tel" />
                    <p class="muted small">Goes out on your normal lines with the company caller ID. +27 numbers are fine.</p>
                  }
                </div>
              </div>
            </div>
            <div class="mc-foot">
              <span class="muted">{{ summary() }}</span>
              <span class="grow"></span>
              <button mat-flat-button color="primary" (click)="placeCall()" [disabled]="!canCall() || !!phone.dialling()"><mat-icon>call</mat-icon> {{ phone.dialling() ? 'Calling…' : 'Call' }}</button>
            </div>
          }
        </section>
      }

      @if (!ov()) { <app-skeleton-rows [rows]="6" [avatar]="false"></app-skeleton-rows> }
      @else {
        @let o = ov()!;
        @switch (tab()) {
          @case ('live') {
            @if (live(); as L) {
              @if (!L.ok) { <p class="err-line"><mat-icon>error</mat-icon> {{ L.error }}</p> }
              @else {
                <div class="live-head">
                  <span class="pulse" aria-hidden="true"></span><b>Live</b>
                  <small class="muted">updates every 10 seconds · {{ liveAge() }}</small>
                  @if (L.error) { <small class="err-line">Calls: {{ L.error }}</small> }
                </div>
                <div class="kpis live-kpis">
                  <button class="k busy" [class.sel]="liveShow() === 'busy'" (click)="liveShow.set(liveShow() === 'busy' ? 'all' : 'busy')"><b>{{ L.counts.onCall }}</b><span>on a call</span></button>
                  <button class="k ring" [class.sel]="false" (click)="liveShow.set(liveShow() === 'busy' ? 'all' : 'busy')"><b>{{ L.counts.ringing }}</b><span>ringing</span></button>
                  <button class="k free" [class.sel]="liveShow() === 'free'" (click)="liveShow.set(liveShow() === 'free' ? 'all' : 'free')"><b>{{ L.counts.available }}</b><span>free</span></button>
                  <button class="k off" [class.sel]="liveShow() === 'offline'" (click)="liveShow.set(liveShow() === 'offline' ? 'all' : 'offline')"><b>{{ L.counts.offline }}</b><span>offline</span></button>
                  <div class="k"><b>{{ L.counts.calls }}</b><span>calls now · {{ L.counts.inbound }} in · {{ L.counts.outbound }} out · {{ L.counts.internalCalls }} internal</span></div>
                </div>

                @if (active(); as m) {
                  <section class="card coach">
                    <div class="coach-head">
                      <span class="live-dot"></span>
                      <b>{{ m.mode === 'whisper' ? 'Whispering to' : 'Listening to' }} {{ m.agentName || 'ext ' + m.agentExtension }}</b>
                      <small class="muted">ext {{ m.agentExtension }}@if (m.otherParty) { · with {{ m.otherParty }} } · {{ since(m.startedAt) }}</small>
                      <span class="grow"></span>
                      @if (m.mode === 'listen') { <button mat-stroked-button (click)="startMonitor(m.agentExtension, 'whisper')"><mat-icon>record_voice_over</mat-icon> Switch to whisper</button> }
                      @else { <button mat-stroked-button (click)="startMonitor(m.agentExtension, 'listen')"><mat-icon>hearing</mat-icon> Switch to listen</button> }
                      <button mat-flat-button color="warn" (click)="stopMonitor()"><mat-icon>stop</mat-icon> Stop</button>
                    </div>
                    <textarea [(ngModel)]="notes" rows="3" placeholder="Coaching notes — what went well, what to change…" aria-label="Coaching notes"></textarea>
                    <div class="pager"><button mat-stroked-button (click)="saveNotes(false)"><mat-icon>save</mat-icon> Save notes</button></div>
                  </section>
                }

                <section class="card">
                  <h3>Calls in progress <small>{{ L.calls.length }}</small></h3>
                  @if (!L.calls.length) { <p class="muted">Nobody is on a call right now.</p> }
                  <div class="call-list">
                    @for (c of L.calls; track c.id) {
                      <div class="call-row" [class.ringing]="c.state !== 'talking'">
                        <span class="badge" [attr.data-d]="c.direction">{{ c.direction === 'Inbound' ? 'In' : c.direction === 'Outbound' ? 'Out' : 'Internal' }}</span>
                        <span class="party"><b>{{ c.fromName || c.from }}</b>@if (c.fromName) { <small>{{ c.from }}</small> }</span>
                        <mat-icon class="arrow">{{ c.state === 'talking' ? 'sync_alt' : 'ring_volume' }}</mat-icon>
                        <span class="party"><b>{{ c.toName || c.to }}</b>@if (c.toName) { <small>{{ c.to }}</small> }</span>
                        <span class="timer">{{ c.state === 'talking' ? tickSecs(c.seconds) : 'ringing ' + tickSecs(c.seconds) }}</span>
                        <span class="acts-r">
                          @if (monAgent(c.from, c.to); as a) {
                            @if (c.state === 'talking') {
                              <button mat-stroked-button class="mon" (click)="startMonitor(a, 'listen')" [matTooltip]="'Hear the call on ext ' + a + ' (nobody hears you)'"><mat-icon>hearing</mat-icon> Listen</button>
                              <button mat-stroked-button class="mon" (click)="startMonitor(a, 'whisper')" [matTooltip]="'Talk to ext ' + a + ' only (the caller does not hear you)'"><mat-icon>record_voice_over</mat-icon> Whisper</button>
                            }
                          }
                        </span>
                      </div>
                    }
                  </div>
                </section>

                <section class="card">
                  <div class="wall-head">
                    <h3>Every extension</h3>
                    <input class="search" [ngModel]="liveQ()" (ngModelChange)="liveQ.set($event)" placeholder="Find a person, extension or number…" aria-label="Find an extension" />
                    <div class="seg" role="group" aria-label="Show">
                      @for (o of [['all','All'],['busy','On a call'],['free','Free'],['offline','Offline']]; track o[0]) {
                        <button type="button" [class.on]="liveShow() === o[0]" (click)="liveShow.set($any(o[0]))">{{ o[1] }}</button>
                      }
                    </div>
 @if (hasDepts()) {
                    <label class="chk"><input type="checkbox" [checked]="liveGroup()" (change)="liveGroup.set($any($event.target).checked)" /> By department</label> }
                  </div>
                  @for (g of liveGroups(); track g.name) {
                    @if (liveGroup() && liveGroups().length > 1) { <h4 class="grp">{{ g.name }} <small>{{ g.busy }} of {{ g.list.length }} on a call</small></h4> }
                    <div class="wall">
                      @for (e of g.list; track e.extension) {
                        <div class="tile" [ngClass]="stClass(e.status)" [attr.title]="e.status + (e.other ? ' with ' + (e.otherName || e.other) : '')">
                          <div class="t1"><span class="lamp"></span><b class="mono">{{ e.extension }}</b>
                            @if (monitored(e.extension)) { <mat-icon class="eye" matTooltip="Monitored line">hearing</mat-icon> }
                            <span class="grow"></span>@if (e.seconds != null) { <span class="timer">{{ tickSecs(e.seconds) }}</span> }</div>
                          <div class="t2">{{ e.name || '—' }}</div>
                          <div class="t3">
                            @if (e.other) { <mat-icon>{{ e.callDirection === 'in' ? 'call_received' : 'call_made' }}</mat-icon> {{ e.otherName || e.other }} }
                            @else { {{ e.status }} }
                          </div>
                        </div>
                      }
                    </div>
                  }
                  @if (!liveExts().length) { <p class="muted">No extensions match.</p> }
                </section>
              }
            } @else { <app-skeleton-rows [rows]="4" [avatar]="false"></app-skeleton-rows> }
          }

          @case ('overview') {
            <div class="kpis">
              <div class="k"><b>{{ o.today.calls }}</b><span>calls today</span></div>
              <div class="k"><b>{{ o.today.inbound }}</b><span>came in</span></div>
              <div class="k" [class.hot]="o.today.missed > 0"><b>{{ o.today.missed }}</b><span>incoming not answered</span></div>
              <div class="k"><b>{{ o.today.outbound }}</b><span>went out</span></div>
              <div class="k"><b>{{ o.today.internal }}</b><span>between extensions</span></div>
              <div class="k"><b>{{ dur(o.today.talkSeconds) }}</b><span>talk time today</span></div>
            </div>

            @if (active(); as m) {
              <section class="card coach">
                <div class="coach-head">
                  <span class="live"></span>
                  <b>{{ m.mode === 'whisper' ? 'Whispering to' : 'Listening to' }} {{ m.agentName || 'ext ' + m.agentExtension }}</b>
                  <small class="muted">ext {{ m.agentExtension }}@if (m.otherParty) { · with {{ m.otherParty }} } · {{ since(m.startedAt) }}</small>
                  <span class="grow"></span>
                  @if (m.mode === 'listen') { <button mat-stroked-button (click)="startMonitor(m.agentExtension, 'whisper')"><mat-icon>record_voice_over</mat-icon> Switch to whisper</button> }
                  @else { <button mat-stroked-button (click)="startMonitor(m.agentExtension, 'listen')"><mat-icon>hearing</mat-icon> Switch to listen</button> }
                  <button mat-flat-button color="warn" (click)="stopMonitor()"><mat-icon>stop</mat-icon> Stop</button>
                </div>
                <textarea [(ngModel)]="notes" rows="4" placeholder="Coaching notes — what went well, what to change…" aria-label="Coaching notes"></textarea>
                <div class="pager"><button mat-stroked-button (click)="saveNotes(false)"><mat-icon>save</mat-icon> Save notes</button></div>
              </section>
            }
            <section class="card">
              <h3>On the phone now <small>{{ o.activeCalls.length }}</small></h3>
              @if (!o.activeCalls.length) { <p class="muted">Nobody is on a call right now.</p> }
              @else {
                <table><thead><tr><th>From</th><th>To</th><th>Type</th><th>State</th><th>Since</th><th>Training</th></tr></thead><tbody>
                  @for (c of o.activeCalls; track c.id) {
                    <tr [class.sel]="active() && (active()!.agentExtension === c.from || active()!.agentExtension === c.to)">
                      <td>{{ who(c.from, c.fromName) }}</td><td>{{ who(c.to, c.toName) }}</td><td>{{ c.direction }}</td><td>{{ c.state }}</td><td>{{ c.since | date:'HH:mm:ss' }}</td>
                      <td>
                        @if (agentOf(c); as a) {
                          <button mat-stroked-button class="mon" (click)="startMonitor(a, 'listen')" [matTooltip]="'Hear the call on ext ' + a + ' (nobody hears you)'"><mat-icon>hearing</mat-icon> Listen</button>
                          <button mat-stroked-button class="mon" (click)="startMonitor(a, 'whisper')" [matTooltip]="'Talk to ext ' + a + ' only (the caller does not hear you)'"><mat-icon>record_voice_over</mat-icon> Whisper</button>
                        } @else { <small class="muted">not monitored</small> }
                      </td>
                    </tr>
                  }
                </tbody></table>
              }
            </section>

            <div class="two">
              <section class="card">
                <h3>Today by hour</h3>
                <div class="bars" role="img" [attr.aria-label]="'Calls per hour today'">
                  @for (h of o.hours; track h.hour) {
                    <div class="bar" [matTooltip]="h.hour + ':00 — ' + h.inbound + ' in, ' + h.outbound + ' out, ' + h.internal + ' internal'">
                      <div class="stack">
                        <i class="in" [style.height.%]="pct(h.inbound)"></i><i class="out" [style.height.%]="pct(h.outbound)"></i><i class="int" [style.height.%]="pct(h.internal)"></i>
                      </div>
                      <small>{{ h.hour }}</small>
                    </div>
                  }
                </div>
                <p class="legend"><i class="in"></i> in <i class="out"></i> out <i class="int"></i> internal</p>
              </section>
              <section class="card">
                <h3>Last 7 days</h3>
                <table><thead><tr><th>Day</th><th class="r">Calls</th><th class="r">Incoming not answered</th></tr></thead><tbody>
                  @for (d of o.days; track d.date) {
                    <tr class="click" (click)="openDay(d.date)"><td>{{ d.date | date:'EEE d MMM' }}</td><td class="r">{{ d.calls }}</td><td class="r" [class.warn]="d.missed > 0">{{ d.missed }}</td></tr>
                  }
                </tbody></table>
              </section>
            </div>
          }

          @case ('extensions') {
            <div class="bar-row">
              <input type="search" class="search" [ngModel]="extQ()" (ngModelChange)="extQ.set($event)" placeholder="Search extension, name, IP…" aria-label="Search extensions" />
              <select [ngModel]="extShow()" (ngModelChange)="extShow.set($event)" aria-label="Which extensions">
                <option value="all">All {{ o.extensions.length }}</option><option value="online">Online</option><option value="offline">Offline</option><option value="busy">On a call</option>
              </select>
            </div>
            <div class="table-wrap">
              <table>
                <thead><tr><th>Ext</th><th>Who</th><th>Status</th><th>Phone IP</th><th>Plugged into</th><th class="r">Calls today</th><th class="r">Not answered</th><th class="r">Talk today</th><th class="r">7 days</th><th>Last call</th></tr></thead>
                <tbody>
                  @for (e of extFiltered(); track e.extension) {
                    <tr class="click" (click)="openExtension(e)">
                      <td class="mono"><b>{{ e.extension }}</b> <button mat-icon-button class="cb" (click)="call(e.extension); $event.stopPropagation()" [matTooltip]="'Call ' + e.extension" [attr.aria-label]="'Call extension ' + e.extension"><mat-icon>call</mat-icon></button></td>
                      <td>{{ e.name || '—' }}@if (e.department) { <small class="muted">{{ e.department }}</small> }</td>
                      <td><span class="st" [attr.data-s]="e.status">{{ e.status }}</span></td>
                      <td class="mono">{{ e.ip || '—' }}@if (e.mac) { <small class="muted">{{ e.mac }}</small> }</td>
                      <td>@if (e.switchIp) { switch .{{ e.switchIp.split('.')[3] }} · port {{ e.switchPort }}@if (e.poeWatts) { · {{ e.poeWatts }} W } } @else { — }</td>
                      <td class="r">{{ e.callsToday || '' }}</td>
                      <td class="r" [class.warn]="e.missedToday > 0">{{ e.missedToday || '' }}</td>
                      <td class="r">{{ e.talkToday ? dur(e.talkToday) : '' }}</td>
                      <td class="r">{{ e.callsWeek || '' }}</td>
                      <td>{{ e.lastCall ? (e.lastCall | date:'d MMM HH:mm') : '—' }}</td>
                    </tr>
                  }
                </tbody>
              </table>
            </div>
          }

          @case ('calls') {
            @if (filing(); as fl) {
              <div class="filing">
                <mat-icon>storage</mat-icon>
                @if (!fl.configured) {
                  <span>Recordings are only on the phone system's USB stick. Set the phone system's Data Sync to copy them to the NAS, and <a routerLink="/settings/integrations">connect the Synology NAS</a> here.</span>
                } @else {
                  <span><b>{{ fl.filed | number }}</b> of {{ fl.withRecording | number }} recorded calls found on the NAS ({{ fl.folder }}, copied there by the phone system's Data Sync)
                    @if (fl.lastMessage) { · <small class="muted">{{ fl.running ? 'looking now…' : fl.lastMessage }}</small> }</span>
                  <span class="grow"></span>
                  <button mat-stroked-button (click)="fileNow()" [disabled]="fl.running"><mat-icon>search</mat-icon> Look now</button>
                }
              </div>
            }
            @if (ts(); as s) {
              <div class="filing">
                <mat-icon>record_voice_over</mat-icon>
                <span>Written out: <b>{{ s.transcribed | number }}</b> of {{ s.recorded | number }} recorded calls (last 30 days) · AI notes on {{ s.summarised | number }}
                  @if (s.on && s.lastMessage) { · <small class="muted">{{ s.running ? 'writing out now…' : s.lastMessage }}</small> }
                  @if (!s.summarised) { · <small class="muted">turn on “Call notes” under <a routerLink="/settings/ai-workers">AI models &amp; tasks</a> for summaries</small> }</span>
                <span class="grow"></span>
                <label class="chk"><input type="checkbox" [checked]="s.on" (change)="setTranscribe($any($event.target).checked)" /> Write out calls</label>
              </div>
            }
            <div class="filters">
              <input type="search" class="search" [(ngModel)]="f.q" (keydown.enter)="search()" placeholder="Number or name…" aria-label="Search calls" />
              <input [(ngModel)]="f.extension" (keydown.enter)="search()" placeholder="Extension" aria-label="Extension" class="short" />
              <label>From <input type="date" [(ngModel)]="f.from" (change)="search()" /></label>
              <label>To <input type="date" [(ngModel)]="f.to" (change)="search()" /></label>
              <select [(ngModel)]="f.direction" (change)="search()" aria-label="Call type">
                <option value="">All types</option><option value="Inbound">Incoming</option><option value="Outbound">Outgoing</option><option value="Internal">Internal</option>
              </select>
              <select [(ngModel)]="f.disposition" (change)="search()" aria-label="Result">
                <option value="">Any result</option><option value="ANSWERED">Answered</option><option value="NO ANSWER">No answer</option><option value="BUSY">Busy</option><option value="FAILED">Failed</option>
              </select>
              <label class="chk"><input type="checkbox" [(ngModel)]="f.legs" (change)="search()" /> Show every leg</label>
              <button mat-flat-button color="primary" (click)="search()"><mat-icon>search</mat-icon> Search</button>
              @if (filtersOn()) { <button mat-button (click)="clearFilters()">Clear</button> }
            </div>
            @if (cdr(); as c) {
              <p class="muted">{{ c.totalRecords | number }} calls · page {{ c.page }} of {{ c.totalPages || 1 }}</p>
              <div class="table-wrap">
                <table>
                  <thead><tr><th>When</th><th>Type</th><th>From</th><th>To</th><th>Result</th><th class="r">Rang</th><th class="r">Talked</th><th>Trunk</th></tr></thead>
                  <tbody>
                    @for (r of c.records; track r.callId + r.startTime + r.calleeNumber) {
                      <tr class="click" [class.sel]="openCall()?.callId === r.callId" (click)="openLegs(r)">
                        <td>{{ r.startTime | date:'d MMM HH:mm:ss' }}</td>
                        <td><span class="dir" [attr.data-d]="r.direction">{{ dirLabel(r.direction) }}</span></td>
                        <td>{{ who(r.callerNumber, r.callerName) }}</td>
                        <td>{{ who(r.calleeNumber, r.calleeName) }}
                          @if (r.summary) { <div class="note-line"><mat-icon>notes</mat-icon> {{ r.summary }}
                            @for (t of tagList(r.tags); track t) { <span class="tag">{{ t }}</span> }
                            @if (r.followUp) { <span class="tag fu">follow up</span> }
                            @if (r.mood === 'frustrated' || r.mood === 'angry') { <span class="tag mood">{{ r.mood }}</span> }</div> }
                        </td>
                        <td><span class="res" [attr.data-r]="r.disposition">{{ resLabel(r.disposition) }}</span>
                          @if (other(r); as num) { <button mat-icon-button class="cb" (click)="call(num); $event.stopPropagation()" [matTooltip]="'Call back ' + num" [attr.aria-label]="'Call back ' + num"><mat-icon>phone_callback</mat-icon></button> }</td>
                        <td class="r">{{ ring(r) }}</td>
                        <td class="r">{{ r.billableSeconds ? dur(r.billableSeconds) : '' }}
                          @if (r.recordingUrl) { <button mat-icon-button class="cb rec" (click)="playRec(r); $event.stopPropagation()" [matTooltip]="'Play the recording'" aria-label="Play the recording"><mat-icon>play_circle</mat-icon></button> }</td>
                        <td class="small">{{ r.trunkName }}</td>
                      </tr>
                      @if (openCall()?.callId === r.callId && legs(); as ls) {
                        <tr class="legs"><td colspan="8">
                          @if (r.recordingUrl) {
                            <div class="player">
                              @if (rec()?.callId === r.callId && rec()!.url) {
                                <audio [src]="rec()!.url" controls autoplay aria-label="Call recording"></audio>
                                <button mat-stroked-button (click)="downloadRec(r)"><mat-icon>download</mat-icon> Download</button>
                              } @else if (rec()?.callId === r.callId && rec()!.loading) { <span class="muted">Fetching the recording from the NAS…</span> }
                              @else if (rec()?.callId === r.callId && rec()!.error) { <span class="err-line"><mat-icon>error</mat-icon> {{ rec()!.error }}</span> }
                              @else { <button mat-flat-button color="primary" (click)="playRec(r)"><mat-icon>play_arrow</mat-icon> Play the recording</button> }
                              @if (rec()?.callId === r.callId && rec()!.plays.length) {
                                <small class="muted">Played {{ rec()!.plays.length }}× · last by {{ rec()!.plays[0].userName || 'someone' }} {{ rec()!.plays[0].at + 'Z' | date:'d MMM HH:mm' }}</small>
                              }
                            </div>
                          }
                          @if (r.recordingUrl) {
                            <div class="said">
                              <h4><mat-icon>record_voice_over</mat-icon> What was said</h4>
                              @if (tr() === null) { <span class="muted">Loading…</span> }
                              @else if (!tr()!.length) { <span class="muted">Not written out yet — calls are written out newest first, calls under 8 seconds are skipped.</span> }
                              @for (t of tr() ?? []; track t.id) {
                                @if (t.summary) {
                                  <p class="sum"><b>{{ t.summary }}</b>
                                    @for (g of tagList(t.tags); track g) { <span class="tag">{{ g }}</span> }
                                    @if (t.followUp) { <span class="tag fu">follow up</span> }
                                    @if (t.mood) { <span class="tag" [class.mood]="t.mood === 'frustrated' || t.mood === 'angry'">{{ t.mood }}</span> }
                                    <small class="muted"> · notes by {{ t.summaryModel || 'AI' }}</small></p>
                                }
                                @if (t.text) {
                                  <details [open]="(tr() ?? []).length === 1">
                                    <summary>Transcript · {{ dur(t.durationSec) }}@if (t.language && t.language !== 'en') { · {{ t.language }} }</summary>
                                    <pre class="transcript">{{ t.text }}</pre>
                                    <small class="muted">Written out by Whisper on this server — may contain mistakes.</small>
                                  </details>
                                } @else if (t.error) { <span class="muted small">Could not write out: {{ t.error }}</span> }
                              }
                            </div>
                          }
                          <b>{{ ls.length }} {{ ls.length === 1 ? 'leg' : 'legs' }} recorded by the UCM</b>
                          <table class="inner">
                            <thead><tr><th>Start</th><th>From</th><th>To</th><th>Answered by</th><th>Result</th><th class="r">Talk</th><th>Action</th><th>Channel</th><th>Trunk</th></tr></thead>
                            <tbody>
                              @for (l of ls; track l.id) {
                                <tr><td>{{ l.startTime | date:'HH:mm:ss' }}</td><td>{{ l.callerNumber }}@if (l.callerName && l.callerName !== l.callerNumber) { · {{ l.callerName }} }</td>
                                  <td>{{ l.calleeNumber }}</td><td>{{ l.answeredBy || '—' }}</td><td>{{ resLabel(l.callStatus) }}</td><td class="r">{{ l.talkTime ? dur(l.talkTime) : '' }}</td>
                                  <td>{{ l.actionType || l.lastApp }}</td><td class="mono small">{{ l.destChannel || l.sourceChannel }}</td><td class="small">{{ l.sourceTrunkName || l.destinationTrunkName }}</td></tr>
                              }
                            </tbody>
                          </table>
                          <small class="muted">Call id {{ r.callId }}</small>
                        </td></tr>
                      }
                    }
                    @if (!c.records.length) { <tr><td colspan="8" class="muted">No calls match.</td></tr> }
                  </tbody>
                </table>
              </div>
              <div class="pager">
                <button mat-stroked-button [disabled]="c.page <= 1" (click)="goPage(c.page - 1)"><mat-icon>chevron_left</mat-icon> Newer</button>
                <button mat-stroked-button [disabled]="c.page >= c.totalPages" (click)="goPage(c.page + 1)">Older <mat-icon>chevron_right</mat-icon></button>
              </div>
            } @else { <app-skeleton-rows [rows]="8" [avatar]="false"></app-skeleton-rows> }
          }

          @case ('monitoring') {
            <section class="card">
              <h3>Who can be monitored</h3>
              <p class="muted">Only admins choose this. People on these extensions always see a <b>“Monitored line”</b> light on the intranet, and — if switched on below — a red light while someone is listening.
                Supervisors can <b>Listen</b> (nobody hears them) or <b>Whisper</b> (only the agent hears them); there is no barge. On the UCM itself, these extensions must allow spying and the supervisors' extensions must be allowed to spy.</p>
              <div class="filters">
                <input class="search" [(ngModel)]="monQ" placeholder="Find an extension or person…" aria-label="Find an extension" />
                <button mat-button (click)="setAllMon(true)">Tick all shown</button>
                <button mat-button (click)="setAllMon(false)">Untick all</button>
              </div>
              <div class="mon-grid">
                @for (e of monExtensions(); track e.extension) {
                  <label class="mon-item" [class.on]="monForm.extensions.includes(e.extension)">
                    <input type="checkbox" [checked]="monForm.extensions.includes(e.extension)" (change)="toggleMon(e.extension, $any($event.target).checked)" />
                    <b class="mono">{{ e.extension }}</b> <span>{{ e.name || '—' }}</span>
                  </label>
                }
              </div>
              <div class="filters">
                <label>Listen code <input class="short" [(ngModel)]="monForm.listenCode" aria-label="Listen feature code" /></label>
                <label>Whisper code <input class="short" [(ngModel)]="monForm.whisperCode" aria-label="Whisper feature code" /></label>
                <label class="chk"><input type="checkbox" [(ngModel)]="monForm.showLive" /> Show agents a red light while someone is listening</label>
                <span class="grow"></span>
                <button mat-flat-button color="primary" (click)="saveMonitoring()"><mat-icon>save</mat-icon> Save — {{ monForm.extensions.length }} monitored</button>
              </div>
              <p class="muted small">The codes are the UCM's spy feature codes (Call Features → Feature Codes on the UCM). Check they match before the first use.</p>
            </section>
            <section class="card">
              <h3>Training sessions <small>{{ mon()?.sessions?.length ?? 0 }}</small></h3>
              <div class="table-wrap">
                <table>
                  <thead><tr><th>When</th><th>Agent</th><th>Mode</th><th>By</th><th>Caller</th><th class="r">Length</th><th>Notes</th></tr></thead>
                  <tbody>
                    @for (s of mon()?.sessions ?? []; track s.id) {
                      <tr class="click" (click)="sessionNotes(s)">
                        <td>{{ s.startedAt + 'Z' | date:'d MMM HH:mm' }}</td><td>{{ s.agentName || '—' }} <small class="muted">ext {{ s.agentExtension }}</small></td>
                        <td>{{ s.mode === 'whisper' ? 'Whisper' : 'Listen' }}</td><td>{{ s.supervisorName || '—' }}</td><td class="mono">{{ s.otherParty || '—' }}</td>
                        <td class="r">{{ s.endedAt ? dur(secondsBetween(s.startedAt, s.endedAt)) : 'live' }}</td>
                        <td class="note">{{ s.notes || 'add notes…' }}</td>
                      </tr>
                    }
                    @if (!(mon()?.sessions ?? []).length) { <tr><td colspan="7" class="muted">No training sessions yet.</td></tr> }
                  </tbody>
                </table>
              </div>
            </section>
          }

          @case ('phones') {
            <section class="card">
              <h3>Browser phones</h3>
              <p class="muted">Give a person an extension they can use from the intranet with a headset — handy for a spare number or someone without a desk phone.
                They get a phone button bottom-left on every page. Use an extension that is <b>not</b> registered on a desk phone, or both will ring.
                The SIP password is the extension's own password on the UCM (Extension/Trunk → Extensions → edit → SIP/IAX password), stored encrypted.</p>
              <div class="filters">
                <select [(ngModel)]="spForm.userId" aria-label="Person">
                  <option [ngValue]="0">Choose a person…</option>
                  @for (p of sps()?.people ?? []; track p.id) { <option [ngValue]="p.id">{{ p.name }}</option> }
                </select>
                <input class="short" [(ngModel)]="spForm.extension" placeholder="Extension" aria-label="Extension" />
                <input type="password" [(ngModel)]="spForm.password" placeholder="SIP password (leave empty to keep)" aria-label="SIP password" autocomplete="new-password" />
                <button mat-flat-button color="primary" (click)="savePhone()" [disabled]="!spForm.userId || !spForm.extension.trim()"><mat-icon>save</mat-icon> Save</button>
              </div>
            </section>
            <div class="table-wrap">
              <table>
                <thead><tr><th>Person</th><th>Extension</th><th>Status on the UCM</th><th>Password</th><th>Updated</th><th></th></tr></thead>
                <tbody>
                  @for (p of sps()?.phones ?? []; track p.userId) {
                    <tr>
                      <td>{{ p.name || ('User ' + p.userId) }}</td><td class="mono">{{ p.extension }}</td>
                      <td>{{ extStatus(p.extension) }}</td>
                      <td>{{ p.hasPassword ? 'saved' : 'missing' }}</td><td>{{ p.updatedAt | date:'d MMM HH:mm' }}</td>
                      <td class="r"><button mat-button (click)="editPhone(p)">Change</button><button mat-button color="warn" (click)="removePhone(p)">Remove</button></td>
                    </tr>
                  }
                  @if (!(sps()?.phones ?? []).length) { <tr><td colspan="6" class="muted">Nobody has a browser phone yet.</td></tr> }
                </tbody>
              </table>
            </div>
            <p class="muted small">Phones connect to {{ sps()?.wsUrl }}. On each computer, the first time, open <a [href]="ov()?.ucm?.address" target="_blank" rel="noopener">the phone system</a> once and accept its certificate.</p>
          }

          @case ('numbers') {
            <p class="muted">Outside numbers that called in or were called most in the last 30 days. Click one to see its calls.</p>
            <div class="table-wrap">
              <table>
                <thead><tr><th>Number</th><th>Name on the call</th><th class="r">Calls</th><th class="r">In</th><th class="r">Out</th><th class="r">Incoming not answered</th><th>Last</th></tr></thead>
                <tbody>
                  @for (n of o.outside; track n.number) {
                    <tr class="click" (click)="openNumber(n.number)">
                      <td class="mono"><b>{{ n.number }}</b>@if (n.number !== 'Restricted') { <button mat-icon-button class="cb" (click)="call(n.number); $event.stopPropagation()" [matTooltip]="'Call ' + n.number" [attr.aria-label]="'Call ' + n.number"><mat-icon>call</mat-icon></button> }</td><td>{{ n.name || '—' }}</td><td class="r">{{ n.calls }}</td><td class="r">{{ n.inbound }}</td>
                      <td class="r">{{ n.outbound }}</td><td class="r" [class.warn]="n.missed > 0">{{ n.missed || '' }}</td><td>{{ n.last | date:'d MMM HH:mm' }}</td>
                    </tr>
                  }
                </tbody>
              </table>
            </div>
          }
        }
      }
    </div>
  `,
  styles: [`
    .pbx { display: flex; flex-direction: column; gap: 14px; }
    .top { display: flex; justify-content: space-between; align-items: flex-start; gap: 12px; flex-wrap: wrap; }
    .top h2 { margin: 0; }
    .sub { margin: 4px 0 0; color: var(--color-text-muted); font-size: var(--text-sm); }
    .dot { display: inline-block; width: 9px; height: 9px; border-radius: 50%; background: var(--color-line); margin-right: 6px; }
    .dot.ok { background: #16a34a; } .dot.bad { background: #dc2626; }
    .acts { display: flex; gap: 8px; align-items: center; flex-wrap: wrap; }
    .acts button, .ring { white-space: nowrap; }
    .tabs { display: flex; gap: 4px; border-bottom: 1px solid var(--color-line); flex-wrap: wrap; }
    .tabs button { display: flex; align-items: center; gap: 6px; border: 0; background: none; padding: 8px 12px; font: inherit; cursor: pointer; color: var(--color-text-muted); border-bottom: 2px solid transparent; }
    .tabs button.on { color: var(--color-primary, #2563eb); border-bottom-color: currentColor; font-weight: 600; }
    .tabs mat-icon { font-size: 18px; width: 18px; height: 18px; }
    .kpis { display: grid; grid-template-columns: repeat(auto-fit, minmax(140px, 1fr)); gap: 10px; }
    .k { background: var(--color-surface); border: 1px solid var(--color-line); border-radius: var(--radius-lg); padding: 12px 14px; display: flex; flex-direction: column; }
    .k b { font-size: 1.5rem; } .k span { color: var(--color-text-muted); font-size: var(--text-xs); }
    .k.hot b { color: #dc2626; }
    .card { background: var(--color-surface); border: 1px solid var(--color-line); border-radius: var(--radius-lg); padding: 14px; }
    .card h3 { margin: 0 0 10px; font-size: var(--text-md, 1rem); } .card h3 small { color: var(--color-text-muted); font-weight: 400; }
    .two { display: grid; grid-template-columns: 3fr 2fr; gap: 14px; }
    @media (max-width: 900px) { .two { grid-template-columns: 1fr; } }
    .bars { display: flex; align-items: flex-end; gap: 4px; height: 160px; }
    .bar { flex: 1; display: flex; flex-direction: column; align-items: center; height: 100%; }
    .stack { flex: 1; width: 100%; display: flex; flex-direction: column-reverse; justify-content: flex-start; }
    .stack i, .legend i { display: block; }
    .in { background: #2563eb; } .out { background: #16a34a; } .int { background: #a855f7; }
    .stack i { width: 100%; border-radius: 2px; }
    .bar small { color: var(--color-text-muted); font-size: 10px; }
    .legend { font-size: var(--text-xs); color: var(--color-text-muted); display: flex; align-items: center; gap: 6px; margin: 8px 0 0; }
    .legend i { width: 10px; height: 10px; border-radius: 2px; display: inline-block; }
    .bar-row, .filters { display: flex; gap: 8px; flex-wrap: wrap; align-items: center; }
    .filters label { display: flex; align-items: center; gap: 4px; font-size: var(--text-sm); color: var(--color-text-muted); }
    .filters .chk { color: var(--color-text); }
    input, select { border: 1px solid var(--color-line); border-radius: 8px; padding: 7px 10px; font: inherit; background: var(--color-surface); color: var(--color-text); }
    .search { min-width: 220px; } .short { width: 100px; }
    .table-wrap { overflow: auto; border: 1px solid var(--color-line); border-radius: var(--radius-lg); background: var(--color-surface); }
    table { width: 100%; border-collapse: collapse; font-size: var(--text-sm); }
    th, td { text-align: left; padding: 7px 10px; border-bottom: 1px solid var(--color-line); white-space: nowrap; }
    th { font-size: var(--text-xs); color: var(--color-text-muted); font-weight: 600; position: sticky; top: 0; background: var(--color-surface); }
    td small { display: block; }
    .r { text-align: right; } .mono { font-family: var(--font-mono, monospace); } .small { font-size: var(--text-xs); }
    .muted { color: var(--color-text-muted); }
    .warn { color: #dc2626; font-weight: 600; }
    tr.click { cursor: pointer; } tr.click:hover, tr.sel { background: color-mix(in srgb, var(--color-primary, #2563eb) 6%, transparent); }
    .st { font-size: var(--text-xs); font-weight: 600; padding: 2px 8px; border-radius: 999px; background: var(--color-surface-2, #f1f5f9); }
    .st[data-s="Available"] { color: #15803d; background: #dcfce7; }
    .st[data-s="On a call"], .st[data-s="Ringing"] { color: #b45309; background: #fef3c7; }
    .st[data-s="Offline"] { color: var(--color-text-muted); }
    .dir[data-d="inbound"], .dir[data-d="Inbound"] { color: #2563eb; } .dir[data-d="outbound"], .dir[data-d="Outbound"] { color: #16a34a; } .dir[data-d="internal"], .dir[data-d="Internal"] { color: #a855f7; }
    .res[data-r="ANSWERED"] { color: #15803d; } .res[data-r="NO ANSWER"], .res[data-r="FAILED"], .res[data-r="BUSY"] { color: #dc2626; }
    tr.legs > td { background: var(--color-surface-2, #f8fafc); white-space: normal; }
    table.inner { margin: 8px 0; background: var(--color-surface); }
    .makecall { border-color: var(--module-accent, #2563eb); display: flex; flex-direction: column; gap: 12px; margin-bottom: 12px; }
    .mc-head { display: flex; align-items: center; justify-content: space-between; } .mc-head h3 { display: flex; align-items: center; gap: 6px; margin: 0; }
    .mc-grid { display: grid; grid-template-columns: repeat(auto-fit, minmax(300px, 1fr)); gap: 16px; }
    .mc-step { display: flex; gap: 10px; } .mc-body { display: flex; flex-direction: column; gap: 8px; flex: 1; min-width: 0; }
    .mc-n { width: 24px; height: 24px; border-radius: 50%; background: var(--module-accent, #2563eb); color: #fff; display: grid; place-items: center; font-size: 13px; font-weight: 600; flex: none; }
    .makecall .seg button { display: inline-flex; align-items: center; gap: 4px; } .makecall .seg mat-icon { font-size: 18px; width: 18px; height: 18px; }
    .makecall select, .makecall input { border: 1px solid var(--color-line); border-radius: 8px; padding: 7px 10px; font: inherit; background: var(--color-surface); color: var(--color-text); }
    .mc-pick { display: flex; flex-direction: column; max-height: 210px; overflow: auto; border: 1px solid var(--color-line); border-radius: 8px; }
    .mc-pick button { display: flex; align-items: center; gap: 8px; border: 0; border-bottom: 1px solid var(--color-line); background: none; padding: 6px 10px; text-align: left; cursor: pointer; font: inherit; color: inherit; }
    .mc-pick button.on { background: color-mix(in srgb, var(--module-accent, #2563eb) 12%, transparent); }
    .mc-pick .nm { flex: 1; overflow: hidden; text-overflow: ellipsis; white-space: nowrap; } .mc-pick small { color: var(--color-text-muted); }
    .dot-s { display: inline-block; width: 8px; height: 8px; border-radius: 50%; background: #94a3b8; flex: none; }
    .dot-s[data-s="ready"] { background: #16a34a; } .dot-s[data-s="connecting"] { background: #ca8a04; } .dot-s[data-s="busy"] { background: #dc2626; } .dot-s[data-s="failed"] { background: #dc2626; }
    .mc-foot { display: flex; align-items: center; gap: 10px; border-top: 1px solid var(--color-line); padding-top: 10px; }
    .filing { display: flex; align-items: center; gap: 8px; flex-wrap: wrap; padding: 8px 12px; border: 1px solid var(--color-line); border-radius: 10px; margin-bottom: 10px; font-size: var(--text-sm); }
    .filing > mat-icon { color: var(--color-text-muted); }
    .note-line { font-size: 12px; color: var(--color-text-muted); margin-top: 3px; white-space: normal; display: flex; flex-wrap: wrap; align-items: center; gap: 4px; max-width: 520px; }
    .note-line mat-icon { font-size: 14px; width: 14px; height: 14px; }
    .tag { font-size: 11px; padding: 1px 7px; border-radius: 999px; background: var(--color-surface-2, #f1f5f9); color: var(--color-text); }
    .tag.fu { background: #fef3c7; color: #92400e; } .tag.mood { background: #fee2e2; color: #991b1b; }
    .said { border: 1px solid var(--color-line); border-radius: 10px; padding: 10px 12px; margin-bottom: 12px; white-space: normal; }
    .said h4 { display: flex; align-items: center; gap: 6px; margin: 0 0 6px; font-size: 13px; } .said h4 mat-icon { font-size: 18px; width: 18px; height: 18px; }
    .said .sum { margin: 4px 0 8px; display: flex; flex-wrap: wrap; gap: 6px; align-items: center; }
    .said summary { cursor: pointer; font-size: 13px; color: var(--color-text-muted); }
    .transcript { white-space: pre-wrap; font: inherit; font-size: 13px; line-height: 1.55; max-height: 320px; overflow: auto; background: var(--color-surface-2, #f8fafc); padding: 10px; border-radius: 8px; margin: 6px 0; }
    .player { display: flex; align-items: center; gap: 10px; flex-wrap: wrap; margin-bottom: 10px; }
    .player audio { height: 36px; min-width: 280px; flex: 1; max-width: 520px; }
    .cb.rec mat-icon { color: var(--module-accent, #2563eb); }
    .mc-live { display: flex; align-items: center; gap: 8px; flex-wrap: wrap; }
    .ring { font-size: var(--text-xs); color: var(--color-text-muted); display: flex; align-items: center; gap: 4px; }
    .tiny { width: 70px; padding: 4px 8px; }
    .cb { width: 28px; height: 28px; padding: 2px; line-height: 1; vertical-align: middle; }
    .cb mat-icon { font-size: 16px; width: 16px; height: 16px; color: #16a34a; }
    .mon { min-height: 28px; height: 28px; padding: 0 8px; font-size: 12px; margin-right: 4px; }
    .mon mat-icon { font-size: 16px; width: 16px; height: 16px; }
    .coach { border-color: #dc2626; display: flex; flex-direction: column; gap: 8px; }
    .coach-head { display: flex; align-items: center; gap: 8px; flex-wrap: wrap; }
    .live { width: 10px; height: 10px; border-radius: 50%; background: #dc2626; animation: blink 1.2s infinite; }
    @keyframes blink { 50% { opacity: .3; } }
    @media (prefers-reduced-motion: reduce) { .live { animation: none; } }
    .grow { flex: 1; }
    textarea { border: 1px solid var(--color-line); border-radius: 8px; padding: 8px 10px; font: inherit; background: var(--color-surface); color: var(--color-text); resize: vertical; }
    .mon-grid { display: grid; grid-template-columns: repeat(auto-fill, minmax(210px, 1fr)); gap: 4px 10px; max-height: 340px; overflow: auto; margin: 10px 0; }
    .mon-item { display: flex; align-items: center; gap: 6px; font-size: var(--text-sm); padding: 4px 6px; border-radius: 6px; cursor: pointer; white-space: nowrap; overflow: hidden; text-overflow: ellipsis; }
    .mon-item.on { background: color-mix(in srgb, #dc2626 8%, transparent); }
    td.note { white-space: normal; max-width: 360px; color: var(--color-text-muted); }
    .live-head { display: flex; align-items: center; gap: 8px; margin: 4px 0 10px; }
    .pulse, .live-dot { width: 10px; height: 10px; border-radius: 50%; background: #16a34a; box-shadow: 0 0 0 0 rgba(22,163,74,.5); animation: pulse 2s infinite; }
    .live-dot { background: #dc2626; }
    @keyframes pulse { 70% { box-shadow: 0 0 0 8px rgba(22,163,74,0); } 100% { box-shadow: 0 0 0 0 rgba(22,163,74,0); } }
    @media (prefers-reduced-motion: reduce) { .pulse, .live-dot, .call-row.ringing { animation: none; } }
    .err-line { color: #dc2626; display: flex; gap: 6px; align-items: center; }
    .live-kpis button.k { font: inherit; text-align: left; cursor: pointer; color: inherit; display: flex; flex-direction: column; align-items: flex-start; }
    .live-kpis .k.sel { outline: 2px solid var(--module-accent, #2563eb); }
    .live-kpis .k.busy b { color: #dc2626; } .live-kpis .k.ring b { color: #d97706; } .live-kpis .k.free b { color: #16a34a; } .live-kpis .k.off b { color: var(--color-text-muted); }
    .call-list { display: flex; flex-direction: column; gap: 6px; }
    .call-row { display: grid; grid-template-columns: 70px minmax(0,1fr) 28px minmax(0,1fr) 90px auto; align-items: center; gap: 8px; padding: 8px 10px; border: 1px solid var(--color-line); border-left: 4px solid #dc2626; border-radius: 10px; }
    .call-row.ringing { border-left-color: #d97706; animation: blinkrow 1.6s infinite; }
    @keyframes blinkrow { 50% { background: color-mix(in srgb, #d97706 8%, transparent); } }
    .call-row .party { display: flex; flex-direction: column; min-width: 0; } .call-row .party b, .call-row .party small { overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
    .call-row .party small { color: var(--color-text-muted); }
    .call-row .arrow { color: var(--color-text-muted); }
    .timer { font-variant-numeric: tabular-nums; font-weight: 600; }
    .acts-r { display: flex; gap: 4px; justify-content: flex-end; }
    .badge { font-size: 11px; padding: 2px 8px; border-radius: 999px; background: var(--color-surface-2, #f1f5f9); text-align: center; }
    .badge[data-d="Inbound"] { background: #dbeafe; color: #1e40af; } .badge[data-d="Outbound"] { background: #dcfce7; color: #166534; }
    .wall-head { display: flex; align-items: center; gap: 10px; flex-wrap: wrap; margin-bottom: 8px; } .wall-head h3 { margin: 0; flex: 1; }
    .seg { display: inline-flex; border: 1px solid var(--color-line); border-radius: 8px; overflow: hidden; }
    .seg button { border: 0; background: none; padding: 5px 10px; font: inherit; font-size: 13px; cursor: pointer; color: inherit; } .seg button.on { background: var(--module-accent, #2563eb); color: #fff; }
    .grp { margin: 14px 0 6px; font-size: 13px; } .grp small { color: var(--color-text-muted); font-weight: normal; }
    .wall { display: grid; grid-template-columns: repeat(auto-fill, minmax(165px, 1fr)); gap: 8px; }
    .tile { border: 1px solid var(--color-line); border-radius: 10px; padding: 8px 10px; display: flex; flex-direction: column; gap: 2px; min-width: 0; border-left-width: 4px; }
    .tile .t1 { display: flex; align-items: center; gap: 6px; } .tile .t2 { font-size: 13px; overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
    .tile .t3 { font-size: 12px; color: var(--color-text-muted); display: flex; align-items: center; gap: 3px; overflow: hidden; white-space: nowrap; text-overflow: ellipsis; }
    .tile .t3 mat-icon, .tile .eye { font-size: 14px; width: 14px; height: 14px; } .tile .eye { color: #b45309; }
    .tile .lamp { width: 9px; height: 9px; border-radius: 50%; background: #94a3b8; flex: none; }
    .tile.busy { border-left-color: #dc2626; background: color-mix(in srgb, #dc2626 6%, transparent); } .tile.busy .lamp { background: #dc2626; }
    .tile.ring { border-left-color: #d97706; background: color-mix(in srgb, #d97706 8%, transparent); } .tile.ring .lamp { background: #d97706; }
    .tile.free { border-left-color: #16a34a; } .tile.free .lamp { background: #16a34a; }
    .tile.off { opacity: .6; }
    @media (max-width: 700px) { .call-row { grid-template-columns: 56px 1fr 1fr; } .call-row .arrow { display: none; } }
    .pager { display: flex; gap: 8px; justify-content: flex-end; }
  `]
})
export class PbxAdminComponent implements OnInit, OnDestroy {
  private readonly http = inject(HttpClient);
  private readonly toast = inject(ToastService);
  readonly phone = inject(PhoneService);
  readonly softphone = inject(SoftphoneService);
  private readonly url = `${environment.apiUrl}/pbx`;
  dialTo = '';
  private timer: ReturnType<typeof setInterval> | null = null;

  readonly tabs: { key: Tab; label: string; icon: string }[] = [
    { key: 'live', label: 'Live', icon: 'sensors' },
    { key: 'overview', label: 'Today', icon: 'insights' },
    { key: 'extensions', label: 'Extensions', icon: 'dialpad' },
    { key: 'calls', label: 'Call history', icon: 'history' },
    { key: 'numbers', label: 'Who calls most', icon: 'contact_phone' },
    { key: 'monitoring', label: 'Monitoring', icon: 'hearing' },
    { key: 'phones', label: 'Browser phones', icon: 'headset_mic' },
  ];
  readonly mon = signal<{ policy: MonPolicy; sessions: MonSession[] } | null>(null);
  readonly active = signal<MonSession | null>(null);
  monForm: MonPolicy = { extensions: [], listenCode: '*54', whisperCode: '*55', showLive: true };
  notes = '';
  monQ = '';
  openNotes: number | null = null;
  readonly sps = signal<Softphones | null>(null);
  spForm = { userId: 0, extension: '', password: '' };
  readonly tab = signal<Tab>('live');
  readonly live = signal<LiveBoard | null>(null);
  readonly liveAt = signal(0);
  readonly nowMs = signal(Date.now());
  readonly liveQ = signal('');
  readonly liveShow = signal<'all' | 'busy' | 'free' | 'offline'>('all');
  readonly liveGroup = signal(true);
  private liveTimer: ReturnType<typeof setInterval> | null = null;
  private clock: ReturnType<typeof setInterval> | null = null;
  private liveBusy = false;
  readonly liveExts = computed(() => {
    const q = this.liveQ().trim().toLowerCase(), show = this.liveShow();
    return (this.live()?.extensions ?? []).filter(e =>
      (show === 'all' || (show === 'busy' && (e.status === 'On a call' || e.status === 'Ringing')) || (show === 'free' && e.status === 'Available') || (show === 'offline' && e.status === 'Offline'))
      && (!q || [e.extension, e.name, e.department, e.other, e.otherName].some(v => v?.toLowerCase().includes(q))));
  });
  readonly liveGroups = computed(() => {
    const m = new Map<string, LiveExt[]>();
    for (const e of this.liveExts()) { const k = this.liveGroup() ? (e.department || 'No department') : 'All extensions'; (m.get(k) ?? m.set(k, []).get(k)!).push(e); }
    return [...m.entries()].map(([name, list]) => ({ name, list, busy: list.filter(e => e.status === 'On a call' || e.status === 'Ringing').length }))
      .sort((a, b) => (a.name === 'No department' ? 1 : 0) - (b.name === 'No department' ? 1 : 0) || a.name.localeCompare(b.name));
  });
  readonly ov = signal<Overview | null>(null);
  readonly cdr = signal<CdrResponse | null>(null);
  readonly openCall = signal<Cdr | null>(null);
  readonly legs = signal<any[] | null>(null);
  readonly syncing = signal(false);
  readonly extQ = signal('');
  readonly extShow = signal<'all' | 'online' | 'offline' | 'busy'>('all');
  f = { q: '', extension: '', from: '', to: '', direction: '', disposition: '', legs: false };
  private page = 1;

  readonly extFiltered = computed(() => {
    const q = this.extQ().trim().toLowerCase(), show = this.extShow();
    return (this.ov()?.extensions ?? []).filter(e =>
      (show === 'all' || (show === 'online' && e.status !== 'Offline' && e.status !== 'Not on the UCM') || (show === 'offline' && (e.status === 'Offline' || e.status === 'Not on the UCM'))
        || (show === 'busy' && (e.status === 'On a call' || e.status === 'Ringing'))) &&
      (!q || [e.extension, e.name, e.ip, e.mac, e.department].some(v => v?.toLowerCase().includes(q))));
  });
  private readonly maxHour = computed(() => Math.max(1, ...(this.ov()?.hours ?? []).map(h => h.inbound + h.outbound + h.internal)));

  ngOnInit(): void {
    this.loadOverview();
    this.phone.load();
    this.loadMonitoring();
    this.timer = setInterval(() => { if (this.tab() === 'overview' || this.tab() === 'extensions') this.loadOverview(true); }, 30000);
    this.loadLive();
    this.liveTimer = setInterval(() => { if (this.tab() === 'live' && !document.hidden) this.loadLive(); }, 10000);
    this.clock = setInterval(() => this.nowMs.set(Date.now()), 1000);
  }
  ngOnDestroy(): void { if (this.timer) clearInterval(this.timer); if (this.liveTimer) clearInterval(this.liveTimer); if (this.clock) clearInterval(this.clock); }

  loadLive(): void {
    if (this.liveBusy) return; this.liveBusy = true;
    this.http.get<LiveBoard>(`${this.url}/live`).subscribe({
      next: b => { this.live.set(b); this.liveAt.set(Date.now()); this.liveBusy = false; },
      error: () => { this.liveBusy = false; }
    });
  }
  /** Seconds on the call now: the UCM's count when it was read, plus the time since. */
  tickSecs(s: number | null | undefined): string {
    if (s == null) return '';
    const t = s + Math.max(0, Math.floor((this.nowMs() - this.liveAt()) / 1000));
    const h = Math.floor(t / 3600), m = Math.floor((t % 3600) / 60), x = t % 60;
    return (h ? h + ':' + String(m).padStart(2, '0') : m) + ':' + String(x).padStart(2, '0');
  }
  liveAge(): string { const a = Math.floor((this.nowMs() - this.liveAt()) / 1000); return this.liveAt() ? (a < 3 ? 'just now' : a + 's ago') : '…'; }
  hasDepts(): boolean { return (this.live()?.extensions ?? []).some(e => !!e.department); }
  monAgent(from: string, to: string): string | null { return this.monitored(from) ? from : this.monitored(to) ? to : null; }
  stClass(st: string): string { return st === 'On a call' ? 'busy' : st === 'Ringing' ? 'ring' : st === 'Available' ? 'free' : 'off'; }

  loadOverview(quiet = false): void {
    this.http.get<Overview>(`${this.url}/overview`).subscribe({
      next: o => this.ov.set(o),
      error: e => { if (!quiet) this.toast.error(e?.error?.error || 'Could not load the phone system'); }
    });
  }

  setTab(t: Tab): void {
    this.tab.set(t);
    if (t === 'calls' && !this.cdr()) this.search();
    if (t === 'calls') { this.loadFiling(); this.loadTs(); }
    if (t === 'phones') this.loadPhones();
    if (t === 'monitoring') this.loadMonitoring();
  }

  search(): void { this.page = 1; this.loadCalls(); }
  goPage(p: number): void { this.page = p; this.loadCalls(); }
  filtersOn(): boolean { const f = this.f; return !!(f.q || f.extension || f.from || f.to || f.direction || f.disposition); }
  clearFilters(): void { this.f = { q: '', extension: '', from: '', to: '', direction: '', disposition: '', legs: false }; this.search(); }

  private loadCalls(): void {
    const f = this.f;
    const params: Record<string, string> = { page: String(this.page), pageSize: '50', mainOnly: String(!f.legs) };
    if (f.q.trim()) params['q'] = f.q.trim();
    if (f.extension.trim()) params['extension'] = f.extension.trim();
    if (f.from) params['startDate'] = f.from + 'T00:00:00';
    if (f.to) params['endDate'] = f.to + 'T23:59:59';
    if (f.direction) params['direction'] = f.direction;
    if (f.disposition) params['disposition'] = f.disposition;
    this.openCall.set(null); this.legs.set(null);
    this.http.get<CdrResponse>(`${this.url}/cdr`, { params }).subscribe({
      next: r => this.cdr.set(r),
      error: e => this.toast.error(e?.error?.error || 'Could not load the call history')
    });
  }

  readonly filing = signal<{ configured: boolean; folder: string; withRecording: number; filed: number; missing: number; running: boolean; lastRunAt: string | null; lastMessage: string | null } | null>(null);
  loadFiling(): void { this.http.get<any>(`${this.url}/recordings/filing`).subscribe({ next: f => this.filing.set(f), error: () => {} }); }
  fileNow(): void {
    this.http.post<{ message: string }>(`${this.url}/recordings/filing/run`, {}).subscribe({
      next: r => { this.toast.done(r.message); setTimeout(() => this.loadFiling(), 4000); setTimeout(() => this.loadFiling(), 30000); },
      error: e => this.toast.error(e?.error?.message || 'Could not start it')
    });
  }
  /** The recording playing in Call history (fetched with the sign-in token, so it plays as a local blob). */
  readonly rec = signal<{ callId: string; url: string | null; loading: boolean; error: string | null; plays: { userName: string | null; at: string; kind: string }[] } | null>(null);
  private recUrl(r: Cdr): string { return `${environment.apiUrl}/${r.recordingUrl}`; }
  playRec(r: Cdr): void {
    if (this.openCall()?.callId !== r.callId) this.openLegs(r);
    this.freeRec();
    this.rec.set({ callId: r.callId, url: null, loading: true, error: null, plays: [] });
    this.http.get(this.recUrl(r), { responseType: 'blob' }).subscribe({
      next: b => {
        if (this.rec()?.callId !== r.callId) return;
        this.rec.set({ callId: r.callId, url: URL.createObjectURL(b), loading: false, error: null, plays: [] });
        this.http.get<any[]>(this.recUrl(r) + '/plays').subscribe({ next: p => { const c = this.rec(); if (c?.callId === r.callId) this.rec.set({ ...c, plays: p }); } });
      },
      error: async e => {
        let msg = 'Could not fetch the recording.';
        try { msg = JSON.parse(await (e.error as Blob).text()).message || msg; } catch { }
        if (this.rec()?.callId === r.callId) this.rec.set({ callId: r.callId, url: null, loading: false, error: msg, plays: [] });
      }
    });
  }
  downloadRec(r: Cdr): void {
    this.http.get(this.recUrl(r) + '?download=true', { responseType: 'blob' }).subscribe({
      next: b => { const a = document.createElement('a'); a.href = URL.createObjectURL(b); a.download = `call ${r.startTime.slice(0, 16).replace('T', ' ').replace(':', 'h')} ${r.callerNumber} to ${r.calleeNumber}.wav`; a.click(); setTimeout(() => URL.revokeObjectURL(a.href), 5000); },
      error: () => this.toast.error('Could not download the recording.')
    });
  }
  private freeRec(): void { const u = this.rec()?.url; if (u) URL.revokeObjectURL(u); this.rec.set(null); }

  readonly tr = signal<Transcript[] | null>(null);
  readonly ts = signal<{ on: boolean; recorded: number; transcribed: number; summarised: number; running: boolean; speed: number | null; lastMessage: string | null } | null>(null);
  tagList(t: string | null | undefined): string[] { return (t || '').split(',').map(x => x.trim()).filter(x => x && x !== 'other'); }
  loadTs(): void { this.http.get<any>(`${this.url}/transcripts/status`).subscribe({ next: s => this.ts.set(s), error: () => {} }); }
  setTranscribe(on: boolean): void {
    this.http.put<{ message: string }>(`${this.url}/transcripts/status`, { on }).subscribe({ next: r => { this.toast.done(r.message); this.loadTs(); } });
  }
  openLegs(r: Cdr): void {
    if (this.openCall()?.callId === r.callId) { this.openCall.set(null); this.legs.set(null); return; }
    this.openCall.set(r); this.legs.set(null); this.tr.set(null);
    const id = (r.recordingUrl || '').split('/').pop();
    if (id) this.http.get<{ transcripts: Transcript[] }>(`${this.url}/calls/${id}/transcript`).subscribe({ next: x => this.tr.set(x.transcripts), error: () => this.tr.set([]) });
    this.http.get<any[]>(`${this.url}/calls/${encodeURIComponent(r.callId)}`).subscribe({ next: l => this.legs.set(l), error: () => this.legs.set([]) });
  }

  openExtension(e: Ext): void { this.f = { ...this.f, q: '', extension: e.extension, from: '', to: '', direction: '', disposition: '' }; this.tab.set('calls'); this.search(); }
  openNumber(n: string): void { this.f = { ...this.f, q: n, extension: '', from: '', to: '', direction: '', disposition: '' }; this.tab.set('calls'); this.search(); }
  openDay(d: string): void { const day = d.slice(0, 10); this.f = { ...this.f, q: '', extension: '', from: day, to: day, direction: '', disposition: '' }; this.tab.set('calls'); this.search(); }

  syncNow(): void {
    this.syncing.set(true);
    this.http.post<{ success: boolean; message: string }>(`${this.url}/sync`, {}).subscribe({
      next: r => { this.syncing.set(false); r.success ? this.toast.done(r.message) : this.toast.error(r.message); this.loadOverview(true); if (this.cdr()) this.loadCalls(); },
      error: e => { this.syncing.set(false); this.toast.error(e?.error?.message || 'Could not pull the calls'); }
    });
  }

  loadMonitoring(): void {
    this.http.get<{ policy: MonPolicy; sessions: MonSession[] }>(`${this.url}/monitoring`).subscribe({
      next: r => { this.mon.set(r); this.monForm = { ...r.policy, extensions: [...r.policy.extensions] }; },
      error: () => {}
    });
  }
  monitored(ext: string | null | undefined): boolean { return !!ext && !!this.mon()?.policy.extensions.includes(ext); }
  /** The monitored agent extension on a live call (either side), if any. */
  agentOf(c: LiveCall): string | null { return this.monitored(c.from) ? c.from : this.monitored(c.to) ? c.to : null; }
  toggleMon(ext: string, on: boolean): void {
    const s = new Set(this.monForm.extensions); on ? s.add(ext) : s.delete(ext); this.monForm.extensions = [...s];
  }
  setAllMon(on: boolean): void { this.monForm.extensions = on ? this.monExtensions().map(e => e.extension) : []; }
  monExtensions(): Ext[] {
    const q = this.monQ.trim().toLowerCase();
    return (this.ov()?.extensions ?? []).filter(e => !q || [e.extension, e.name, e.department].some(v => v?.toLowerCase().includes(q)));
  }
  saveMonitoring(): void {
    this.http.put<{ policy: MonPolicy; message: string }>(`${this.url}/monitoring`, this.monForm).subscribe({
      next: r => { this.toast.done(r.message); this.loadMonitoring(); },
      error: e => this.toast.error(e?.error?.message || 'Could not save it')
    });
  }
  async startMonitor(ext: string, mode: 'listen' | 'whisper'): Promise<void> {
    if (this.active()) await this.stopMonitor(false);
    this.http.post<{ session: MonSession; dial: string }>(`${this.url}/monitoring/start`, { extension: ext, mode, via: this.phone.via() }).subscribe({
      next: async r => {
        const ok = await this.phone.dialCode(r.dial);
        if (!ok) { this.http.put(`${this.url}/monitoring/${r.session.id}`, { notes: null, stop: true }).subscribe(); return; }
        this.active.set(r.session); this.notes = '';
      },
      error: e => this.toast.error(e?.error?.message || 'Could not start it')
    });
  }
  saveNotes(stop: boolean): void {
    const s = this.active(); if (!s) return;
    this.http.put<MonSession>(`${this.url}/monitoring/${s.id}`, { notes: this.notes, stop }).subscribe({
      next: () => { this.toast.done(stop ? 'Stopped — notes saved.' : 'Notes saved.'); if (stop) { this.active.set(null); this.loadMonitoring(); } },
      error: e => this.toast.error(e?.error?.message || 'Could not save the notes')
    });
  }
  async stopMonitor(hangup = true): Promise<void> {
    if (hangup) this.softphone.hangup();
    this.saveNotes(true);
  }
  sessionNotes(s: MonSession): void {
    const n = prompt(`Notes for ${s.agentName || s.agentExtension} (${s.mode})`, s.notes ?? '');
    if (n === null) return;
    this.http.put(`${this.url}/monitoring/${s.id}`, { notes: n, stop: false }).subscribe({ next: () => this.loadMonitoring() });
  }
  since(iso: string): string {
    const s = Math.max(0, Math.floor((Date.now() - new Date(iso.endsWith('Z') ? iso : iso + 'Z').getTime()) / 1000));
    return `${Math.floor(s / 60)}:${String(s % 60).padStart(2, '0')}`;
  }

  loadPhones(): void {
    this.http.get<Softphones>(`${this.url}/softphones`).subscribe({ next: r => this.sps.set(r), error: e => this.toast.error(e?.error?.message || 'Could not load the browser phones') });
  }
  savePhone(): void {
    const f = this.spForm;
    this.http.put<{ message: string }>(`${this.url}/softphones`, { userId: +f.userId, extension: f.extension.trim(), password: f.password || null }).subscribe({
      next: r => { this.toast.done(r.message); this.spForm = { userId: 0, extension: '', password: '' }; this.loadPhones(); },
      error: e => this.toast.error(e?.error?.message || 'Could not save it')
    });
  }
  editPhone(p: { userId: number; extension: string }): void { this.spForm = { userId: p.userId, extension: p.extension, password: '' }; }
  removePhone(p: { userId: number; name: string | null; extension: string }): void {
    if (!confirm(`Remove ${p.name || 'this person'}'s browser phone (ext ${p.extension})?`)) return;
    this.http.delete<{ message: string }>(`${this.url}/softphones/${p.userId}`).subscribe({ next: r => { this.toast.done(r.message); this.loadPhones(); }, error: e => this.toast.error(e?.error?.message || 'Could not remove it') });
  }

  /** Make a call panel: from this browser or a desk phone, to an extension or an outside number. */
  mc = { open: false, via: 'desk' as 'browser' | 'desk', from: '', kind: 'internal' as 'internal' | 'external', to: '', number: '', extQ: '' };
  startCall(to?: string): void {
    const t = (to || '').trim();
    this.mc.open = true;
    this.mc.via = this.softphone.assigned() ? 'browser' : 'desk';
    if (!this.mc.from) this.mc.from = this.phone.me()?.extension || this.phone.ringFirst() || '';
    if (t) { if (/^\d{2,5}$/.test(t)) { this.mc.kind = 'internal'; this.mc.to = t; this.mc.extQ = ''; } else { this.mc.kind = 'external'; this.mc.number = t; } }
    setTimeout(() => document.querySelector('.makecall')?.scrollIntoView({ behavior: 'smooth', block: 'nearest' }));
  }
  private allExts(): { extension: string; name: string | null; status: string }[] {
    return (this.live()?.extensions ?? this.ov()?.extensions ?? []) as any[];
  }
  fromChoices() { return this.allExts().filter(e => e.status !== 'Offline' && e.status !== 'Not on the UCM'); }
  toChoices() {
    const q = this.mc.extQ.trim().toLowerCase();
    return this.allExts().filter(e => !q || e.extension.includes(q) || (e.name ?? '').toLowerCase().includes(q)).slice(0, 60);
  }
  target(): string { return this.mc.kind === 'internal' ? this.mc.to : this.mc.number.replace(/[^0-9+*#]/g, ''); }
  canCall(): boolean {
    const t = this.target();
    if (!t || (this.mc.kind === 'external' && t.replace(/\D/g, '').length < 7)) return false;
    return this.mc.via === 'browser' ? this.softphone.ready() : !!this.mc.from && this.mc.from !== t;
  }
  summary(): string {
    const t = this.target(); if (!t) return this.mc.kind === 'internal' ? 'Pick who to call.' : 'Type the number.';
    const who = this.mc.kind === 'internal' ? (this.allExts().find(e => e.extension === t)?.name || 'ext ' + t) : t;
    return this.mc.via === 'browser' ? `Calls ${who} from this browser (ext ${this.softphone.extension() ?? '—'}).`
      : this.mc.from ? `Ext ${this.mc.from} rings first, then it calls ${who}.` : 'Choose the extension that rings first.';
  }
  async placeCall(): Promise<void> {
    if (!this.canCall()) return;
    const t = this.target();
    if (this.mc.via === 'browser') { if (!this.softphone.dial(t)) this.toast.error('The browser phone is busy or not connected.'); return; }
    this.phone.setRingFirst(this.mc.from);
    if (await this.phone.dialFrom(this.mc.from, t)) { this.mc.number = ''; }
  }
  call(to: string): void { if (to?.trim()) this.startCall(to.trim()); }
  /** The outside party (or the other extension) of a call, to call back. */
  other(r: Cdr): string | null {
    const d = (r.direction || '').toLowerCase();
    const n = d === 'inbound' ? r.callerNumber : r.calleeNumber;
    return n && /^[0-9+*#]{2,}$/.test(n) ? n : null;
  }
  secondsBetween(a: string, b: string): number { return Math.max(0, Math.round((new Date(b + 'Z').getTime() - new Date(a + 'Z').getTime()) / 1000)); }
  extStatus(ext: string): string { const e = this.ov()?.extensions.find(x => x.extension === ext); return e ? e.status + (e.ip ? ' · ' + e.ip : '') : '—'; }
  pct(n: number): number { return (n / this.maxHour()) * 100; }
  dur(s: number): string {
    const h = Math.floor(s / 3600), m = Math.floor((s % 3600) / 60), sec = s % 60;
    return h ? `${h}h ${m}m` : m ? `${m}m ${sec.toString().padStart(2, '0')}s` : `${sec}s`;
  }
  ring(r: Cdr): string {
    if (!r.answerTime || r.answerTime.startsWith('0001')) return r.duration ? this.dur(r.duration) : '';
    const s = Math.max(0, Math.round((new Date(r.answerTime).getTime() - new Date(r.startTime).getTime()) / 1000));
    return s ? this.dur(s) : '';
  }
  who(num: string, name: string | null | undefined): string { return name && name !== num ? `${num} · ${name}` : num || '—'; }
  dirLabel(d: string): string { const x = (d || '').toLowerCase(); return x === 'inbound' ? 'Incoming' : x === 'outbound' ? 'Outgoing' : x === 'internal' ? 'Internal' : d || '—'; }
  resLabel(r: string): string { return r === 'ANSWERED' ? 'Answered' : r === 'NO ANSWER' ? 'No answer' : r === 'BUSY' ? 'Busy' : r === 'FAILED' ? 'Failed' : r || '—'; }
}
