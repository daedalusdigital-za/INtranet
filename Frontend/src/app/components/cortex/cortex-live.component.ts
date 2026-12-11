import { AfterViewInit, Component, DestroyRef, ElementRef, HostListener, NgZone, OnInit, computed, effect, inject, signal, viewChild } from '@angular/core';
import { DecimalPipe, NgTemplateOutlet } from '@angular/common';
import { RouterLink } from '@angular/router';
import { MatIconModule } from '@angular/material/icon';
import { MatTooltipModule } from '@angular/material/tooltip';
import { TraceInvoice, TracePick, TraceStep, LiveInsight } from './cortex-live-data';
import { ChatService } from '../../services/chat.service';
import { Subscription } from 'rxjs';
import { CortexLiveDataService, DEPT_LABEL, LiveDept, LiveGraph, LiveHandoff, LiveNode, LiveProcess, LiveType, LiveWindow, WINDOW_LABEL, applyVolume, recordsIn, volumeIn, windowMinutes, VolumeResponse } from './cortex-live-data';
import { CortexLiveScene, Focus, Hover, LINE_STYLE, LineType, PALETTE } from './cortex-live-scene';
import { AppearanceService } from '../../ui/appearance.service';

const STORE = 'cortexLive.prefs.v1';
interface Prefs { railOpen?: boolean; window?: LiveWindow; reduceMotion?: boolean; autoRotate?: boolean; solids?: boolean; wellyLayer?: boolean; speed?: number; hidden?: LineType[]; }

/**
 * Cortex › Map, "Cortex Live": the company as a dark, turning 3D mission-control view. Welly in the centre,
 * modules on the middle ring by department, outside sources on the outer ring, and every hand-off drawn in its own
 * colour, line, marker and motion. The map is always dark; the page around it follows the theme.
 * Hover traces, click opens the drawer, the left rail lists everything for keyboard and screen-reader use.
 */
@Component({
  selector: 'app-cortex-live',
  standalone: true,
  imports: [RouterLink, MatIconModule, MatTooltipModule, DecimalPipe, NgTemplateOutlet],
  template: `
    <section class="live" [class.light]="light()" [class.drawer-open]="!!drawer()" aria-label="Cortex Live map">
      <canvas #stage class="stage" role="img" [attr.aria-label]="stageLabel()"></canvas>

      @if (loading()) { <div class="center-msg" role="status">Loading the map…</div> }
      @if (error()) { <div class="center-msg err" role="alert">{{ error() }} <button class="btn" (click)="load()">Try again</button></div> }

      @if (g(); as graph) {
      <!-- Left rail: brand, percent automatic, gaps, modules and processes -->
      @if (!railOpen()) {
        <button class="panel rail-open" (click)="setRail(true)" aria-label="Show the summary and module list" matTooltip="Show the summary and module list" matTooltipPosition="right">
          <span class="dot" aria-hidden="true"></span><mat-icon aria-hidden="true">left_panel_open</mat-icon>
        </button>
      }
      <aside class="panel rail" [class.closed]="!railOpen()" [attr.aria-hidden]="!railOpen()" [attr.inert]="railOpen() ? null : ''" aria-label="Cortex Live summary and list">
        <div class="brand"><span class="dot" aria-hidden="true"></span><span class="title">Cortex Live</span>
          <button class="tool hide-rail" (click)="setRail(false)" aria-label="Hide the summary and module list" matTooltip="Hide this panel"><mat-icon>left_panel_close</mat-icon></button></div>
        <div class="kpi">
          <div class="big">{{ pctAuto().pct }}<small>%</small></div>
          <div class="kpi-text">
            <b>automatic</b>
            <span>{{ pctAuto().auto }} of {{ pctAuto().steps }} process steps run by themselves</span>
          </div>
        </div>
        <a class="insight" routerLink="/cortex/lists">
          <mat-icon aria-hidden="true">report_problem</mat-icon>
          <span><b>{{ counts().gap }}</b> hand-off{{ counts().gap === 1 ? '' : 's' }} not built · <b>{{ graph.openServerGaps }}</b> open gaps in Work lists</span>
        </a>
        <div class="welly-count" [class.off]="!volumeAt()">
          <span class="dot" aria-hidden="true"></span>
          @if (volumeAt()) {
            <span><b>{{ windowFigure(records().total) }}</b> {{ window() === 'live' ? 'records a minute' : 'records' }} {{ windowPhrase() }} into Welly
              <small>Counted in {{ records().measured }} of {{ graph.handoffs.length }} hand-offs · updated {{ volumeAt() }}</small></span>
          } @else if (volumeError()) {
            <span>Volume could not be loaded. <button class="link" (click)="loadVolume()">Try again</button></span>
          } @else { <span>Counting records…</span> }
        </div>
        <h2 class="rail-h">Welly insights <span class="help" tabindex="0" role="note" matTooltip="Counted from records right now. No guesses or scores." aria-label="Insights are counted from records right now, with no guesses or scores.">?</span></h2>
        <ng-container *ngTemplateOutlet="insightList" />
        <button class="btn follow-btn" (click)="openPicker($event)" [attr.aria-expanded]="picker()"><mat-icon aria-hidden="true">route</mat-icon>Follow a record</button>

        <h2 class="rail-h">Modules <span class="help" tabindex="0" role="note" matTooltip="The number on each module is its hand-offs: work passing to or from another module." aria-label="Hand-offs: work passing from one module to another.">?</span></h2>
        <ul class="list">
          @for (d of depts; track d) {
            <li class="dept" [style.--dept]="pal().dept[d]">{{ deptLabel[d] }}</li>
            @for (n of modulesIn(d); track n.id) {
              <li><button class="item" [class.on]="isSel('node', n.id)" [class.match]="matchSet().has(n.id)" (click)="open({ kind: 'node', id: n.id }, $event)" (focus)="peek(n.id)" (blur)="peek(null)" [attr.aria-label]="itemLabel(n.id)">
                <span class="name">{{ n.name }}</span>
                <span class="meta">{{ handoffsOf(n.id).length }}@if (gapsOf(n.id)) { <span class="badge">{{ gapsOf(n.id) }}</span> }</span>
              </button></li>
            }
          }
          <li class="dept">Welly and outside sources</li>
          @for (n of others(); track n.id) {
            <li><button class="item" [class.on]="isSel('node', n.id)" [class.match]="matchSet().has(n.id)" (click)="open({ kind: 'node', id: n.id }, $event)" (focus)="peek(n.id)" (blur)="peek(null)" [attr.aria-label]="itemLabel(n.id)">
              <span class="name">{{ n.name }}</span><span class="meta">{{ handoffsOf(n.id).length }}</span>
            </button></li>
          }
        </ul>
        <h2 class="rail-h">Processes</h2>
        <ul class="list">
          @for (p of graph.processes; track p.id) {
            <li><button class="item" [class.on]="isSel('process', p.id)" [class.match]="matchSet().has('process:' + p.id)" (click)="open({ kind: 'process', id: p.id }, $event)" [attr.aria-label]="p.name + ', process, ' + p.pctAuto + '% automatic'">
              <span class="name">{{ p.name }}</span><span class="meta">{{ p.pctAuto }}%</span>
            </button></li>
          }
        </ul>
      </aside>

      <!-- Top centre: Flow / Health -->
      <div class="panel seg" role="group" aria-label="View and volume window">
        <span class="win" role="radiogroup" aria-label="View">
        <button role="radio" [attr.aria-checked]="!health()" [class.on]="!health()" (click)="setHealth(false)"><mat-icon aria-hidden="true">waves</mat-icon>Flow</button>
        <button role="radio" [attr.aria-checked]="health()" [class.on]="health()" (click)="setHealth(true)"><mat-icon aria-hidden="true">monitor_heart</mat-icon>Health</button>
        </span>
        <span class="sep" aria-hidden="true"></span>
        <span class="win" role="radiogroup" aria-label="Volume window">
          @for (w of windows; track w) {
            <button role="radio" [attr.aria-checked]="window() === w" [class.on]="window() === w" (click)="setWindow(w)">{{ windowLabel[w] }}</button>
          }
        </span>
      </div>

      <!-- Top right: search, reset, rotate, motion -->
      <div class="panel tools">
        <label class="search">
          <mat-icon aria-hidden="true">search</mat-icon>
          <input type="search" placeholder="Find a module or process" aria-label="Find a module or process" [value]="query()"
                 (input)="query.set($any($event.target).value)" (keydown.enter)="selectFirst()" (keydown.escape)="query.set('')">
          @if (query()) { <span class="found" aria-live="polite">{{ matchList().length }}</span> }
        </label>
        <button class="tool" (click)="reset()" matTooltip="Reset view" aria-label="Reset view"><mat-icon>center_focus_strong</mat-icon><span class="tl" aria-hidden="true">Reset</span></button>
        <button class="tool" [class.on]="autoRotate()" [attr.aria-pressed]="autoRotate()" (click)="toggle('autoRotate')" matTooltip="Turn by itself" aria-label="Turn by itself"><mat-icon>360</mat-icon><span class="tl" aria-hidden="true">Turn</span></button>
        <button class="tool" [class.on]="reduceMotion()" [attr.aria-pressed]="reduceMotion()" (click)="toggle('reduceMotion')" matTooltip="Reduce motion: stop turning, particles and the sweep" aria-label="Reduce motion"><mat-icon>motion_photos_paused</mat-icon><span class="tl" aria-hidden="true">Still</span></button>
        <button class="tool" [class.on]="solids()" [attr.aria-pressed]="solids()" (click)="toggle('solids')" matTooltip="Wireframe solids around Welly" aria-label="Wireframe solids around Welly"><mat-icon>deployed_code</mat-icon><span class="tl" aria-hidden="true">Solids</span></button>
        <button class="tool narrow-only" (click)="toggleInsights($event)" [attr.aria-expanded]="insightsOpen()" matTooltip="Welly insights" aria-label="Welly insights"><mat-icon>tips_and_updates</mat-icon><span class="tl" aria-hidden="true">Insights</span></button>
        <button class="tool" [class.on]="!!follow()" (click)="openPicker($event)" [attr.aria-expanded]="picker()" matTooltip="Follow a record" aria-label="Follow a record"><mat-icon>route</mat-icon><span class="tl" aria-hidden="true">Follow</span></button>
        <a class="tool" routerLink="/cortex/map" [queryParams]="{ view: 'flat' }" matTooltip="Flat map" aria-label="Flat map"><mat-icon>hub</mat-icon><span class="tl" aria-hidden="true">Flat map</span></a>
      </div>

      <!-- Bottom: legend filters and traffic speed -->
      <div class="panel legend" role="group" aria-label="Show or hide hand-off types">
        @for (t of types; track t) {
          <button class="chip" [class.off]="hidden().has(t)" [attr.aria-pressed]="!hidden().has(t)" (click)="toggleType(t)" [matTooltip]="style[t].help + ' ' + style[t].marker + '.'">
            <svg width="26" height="10" aria-hidden="true" viewBox="0 0 26 10"><line x1="1" y1="5" x2="25" y2="5" [attr.stroke]="lineColor(t)" stroke-width="2.2" stroke-linecap="round" [attr.stroke-dasharray]="dash[t]"/></svg>
            <span>{{ style[t].label }}</span><b>{{ countOf(t) }}</b>
          </button>
        }
        <label class="speed">
          <span>Traffic speed</span>
          <input type="range" min="0.25" max="2" step="0.25" [value]="speed()" (input)="setSpeed(+$any($event.target).value)" [disabled]="reduceMotion()" aria-label="Traffic speed">
        </label>
        <span class="note">Dots follow real volume ({{ windowLabel[window()] }}). <span class="hollow" aria-hidden="true"></span> Hollow dot: not measured.</span>
      </div>

      <ng-template #insightList>
        @if (insights(); as list) {
          <ul class="list insights">
            @for (i of list; track i.id) {
              <li class="ins" [class.warn]="i.tone === 'warn'">
                <b>{{ i.title }}</b>
                <span class="ins-detail">{{ i.detail }}@if (i.examples.length) { E.g. {{ i.examples.slice(0, 3).join(', ') }}. }</span>
                <span class="ins-act">
                  <button class="link" (click)="showInsight(i, $event)" [attr.aria-label]="'Show on map: ' + i.title">Show on map</button>
                  <button class="link" (click)="ask(insightQuestion(i), $event)" [attr.aria-label]="'Ask Welly: ' + i.title">Ask Welly</button>
                </span>
              </li>
            } @empty { <li class="muted-text">Nothing stuck right now.</li> }
          </ul>
        } @else if (insightsError()) {
          <p class="muted-text">Insights could not be loaded. <button class="link" (click)="loadInsights()">Try again</button></p>
        } @else { <p class="muted-text">Checking records…</p> }
      </ng-template>

      <!-- Welly insights on small screens (the rail is hidden below 900px) -->
      @if (insightsOpen()) {
        <div class="panel picker insp" role="dialog" aria-label="Welly insights" #insEl tabindex="-1">
          <header><h2>Welly insights</h2><button class="tool" (click)="toggleInsights()" aria-label="Close" matTooltip="Close (Esc)"><mat-icon>close</mat-icon></button></header>
          <ng-container *ngTemplateOutlet="insightList" />
        </div>
      }

      <!-- Ask Welly: the answer from the real Welly chat -->
      @if (askState(); as a) {
        <div class="panel picker askp" role="dialog" aria-label="Ask Welly" #askEl tabindex="-1">
          <header><h2>Ask Welly</h2><button class="tool" (click)="closeAsk()" aria-label="Close" matTooltip="Close (Esc)"><mat-icon>close</mat-icon></button></header>
          <p class="q">{{ a.question }}</p>
          <div class="answer" aria-live="polite" [attr.aria-busy]="a.busy">
            @if (a.answer) { {{ a.answer }} } @else if (a.error) { <span class="err">{{ a.error }}</span> } @else { <span class="muted-text">{{ a.status || 'Welly is thinking…' }}</span> }
          </div>
          @if (a.busy) { <button class="btn ghost" (click)="stopAsk()"><mat-icon aria-hidden="true">stop</mat-icon>Stop</button> }
          <form class="ask-box" (submit)="$event.preventDefault(); ask(more.value); more.value = ''">
            <label class="search wide"><mat-icon aria-hidden="true">auto_awesome</mat-icon>
              <input #more type="text" placeholder="Ask a follow-up" aria-label="Ask Welly a follow-up" [disabled]="a.busy"></label>
            <button class="btn" type="submit" [disabled]="a.busy">Ask</button>
          </form>
          <p class="muted-text">Welly reads live records with your access. Answers also appear in the Welly chat.</p>
        </div>
      }

      <!-- Follow a record: pick an invoice -->
      @if (picker()) {
        <div class="panel picker" role="dialog" aria-label="Follow a record" #pickerEl tabindex="-1">
          <header><h2>Follow an invoice</h2><button class="tool" (click)="closePicker()" aria-label="Close" matTooltip="Close (Esc)"><mat-icon>close</mat-icon></button></header>
          <p class="muted-text">A real Sage invoice, traced through the records each hand-off leaves.</p>
          <label class="search wide"><mat-icon aria-hidden="true">search</mat-icon>
            <input type="search" placeholder="Invoice number or customer" aria-label="Invoice number or customer" [value]="traceQuery()"
                   (input)="searchTraces($any($event.target).value)" (keydown.enter)="followFirst()"></label>
          <ul class="list picks">
            @for (r of traceList(); track r.number) {
              <li><button class="item" (click)="startFollow(r.number)">
                <span class="name"><b>{{ r.number }}</b> · {{ r.customer }}</span><span class="meta">{{ r.status }}</span>
              </button></li>
            } @empty { <li class="muted-text">{{ traceLoading() ? 'Loading…' : 'No invoices found.' }}</li> }
          </ul>
        </div>
      }

      <!-- Follow a record: captions and controls -->
      @if (follow(); as f) {
        <div class="panel follow" #followEl tabindex="-1" role="region" [attr.aria-label]="'Following invoice ' + f.number">
          <div class="f-head">
            <span class="token" aria-hidden="true"></span>
            <span><b>Invoice {{ f.number }}</b> · {{ f.customer }}</span>
            <span class="f-step">Step {{ f.index + 1 }} of {{ f.steps.length }}</span>
          </div>
          @if (f.steps[f.index]; as st) {
            <p class="f-title" [class.stuck]="st.state !== 'done'">{{ st.title }}</p>
            <p class="f-detail">{{ st.detail }}</p>
            <p class="f-meta">{{ nameOf(st.from) }} → {{ nameOf(st.to) }}@if (st.at) { · {{ when(st.at) }} }@if (gapText(f.index); as g) { · {{ g }} }@if (st.who) { · {{ st.who }} }</p>
          }
          <div class="f-ctrl">
            <button class="btn" (click)="stepFollow(-1)" [disabled]="f.index === 0"><mat-icon aria-hidden="true">skip_previous</mat-icon>Back</button>
            <button class="btn" (click)="togglePlay()" [disabled]="reduceMotion() || f.index === f.steps.length - 1" [attr.aria-pressed]="playing()">
              <mat-icon aria-hidden="true">{{ playing() ? 'pause' : 'play_arrow' }}</mat-icon>{{ playing() ? 'Pause' : 'Play' }}</button>
            <button class="btn" (click)="stepFollow(1)" [disabled]="f.index === f.steps.length - 1"><mat-icon aria-hidden="true">skip_next</mat-icon>Next</button>
            <button class="btn ghost" (click)="stopFollow()"><mat-icon aria-hidden="true">stop</mat-icon>Stop</button>
          </div>
        </div>
      }

      <!-- Hover tooltip -->
      @if (tip(); as t) {
        <div class="tip" [style.left.px]="t.x" [style.top.px]="t.y" role="tooltip">
          <b>{{ t.title }}</b>
          @if (t.kind) { <span class="kind" [style.color]="t.color">{{ t.kind }}</span> }
          <span>{{ t.text }}</span>
        </div>
      }

      <!-- Right: drawer -->
      @if (drawer(); as d) {
        <aside class="panel drawer" role="dialog" aria-modal="false" [attr.aria-label]="d.title" #drawerEl tabindex="-1">
          <header>
            <div>
              <span class="eyebrow">{{ d.eyebrow }}</span>
              <h2>{{ d.title }}</h2>
            </div>
            <button class="tool" (click)="close()" aria-label="Close" matTooltip="Close (Esc)"><mat-icon>close</mat-icon></button>
          </header>
          @if (d.description) { <p class="desc">{{ d.description }}</p> }
          @if (d.facts.length) {
            <dl class="facts">@for (f of d.facts; track f.k) { <dt>{{ f.k }}</dt><dd>{{ f.v }}</dd> }</dl>
          }
          @if (d.route) { <a class="btn" [routerLink]="d.route"><mat-icon aria-hidden="true">open_in_new</mat-icon>Open {{ d.title }}</a> }
          <form class="ask-box" (submit)="$event.preventDefault(); askAbout(d.title, askIn.value, $event); askIn.value = ''">
            <label class="search wide"><mat-icon aria-hidden="true">auto_awesome</mat-icon>
              <input #askIn type="text" [placeholder]="'Ask Welly about ' + d.title" [attr.aria-label]="'Ask Welly about ' + d.title"></label>
            <button class="btn" type="submit">Ask</button>
          </form>

          @if (d.steps.length) {
            <h3>Steps</h3>
            <ol class="steps">
              @for (s of d.steps; track $index) {
                <li>
                  <span class="type" [style.--c]="lineColor(s.type)"><span class="sw" aria-hidden="true"></span>{{ style[s.type].label }}</span>
                  <span class="what">{{ s.text }}</span>
                  <span class="where">{{ nameOf(s.node) }}@if (s.actor) { · {{ s.actor }} }</span>
                </li>
              }
            </ol>
          }

          @if (d.handoffs.length) {
            <h3>Hand-offs <span class="count">{{ d.handoffs.length }}</span></h3>
            <ul class="hand">
              @for (h of d.handoffs; track h.id) {
                <li [class.focus]="h.id === d.focusHandoff">
                  <div class="row1">
                    <span class="type" [style.--c]="lineColor(h.type)"><span class="sw" aria-hidden="true"></span>{{ style[h.type].label }}</span>
                    <span class="dir">{{ dirOf(h, d.nodeId) }}</span>
                  </div>
                  <p class="what">{{ h.label }}</p>
                  @if (h.actor) { <p class="sub"><mat-icon aria-hidden="true">person</mat-icon>{{ h.actor }}</p> }
                  @if (h.todo) { <p class="sub next"><mat-icon aria-hidden="true">flag</mat-icon><span><b>Next step:</b> {{ h.todo }}</span></p> }
                  @if (h.volume; as v) {
                    <p class="sub vol"><mat-icon aria-hidden="true">insights</mat-icon><span>
                      <b>{{ fmt(v.today) }}</b> today · <b>{{ fmt(v.d30) }}</b> in 30 days@if (v.live != null) { · <b>{{ fmt(v.live) }}</b>/min now } <span class="unit">{{ v.unit }}</span></span></p>
                    <p class="sub muted">Counted from {{ v.source }}@if (h.ref) { · <code>{{ h.ref }}</code> }</p>
                  } @else {
                    <p class="sub muted">Volume: not measured (this hand-off leaves no record of its own)@if (h.ref) { · <code>{{ h.ref }}</code> }</p>
                  }
                </li>
              }
            </ul>
          }

          @if (d.serverGaps.length) {
            <h3>Open gaps <span class="count">{{ d.serverGaps.length }}</span></h3>
            <ul class="gaps">@for (x of d.serverGaps; track x.key) { <li>{{ x.label }}</li> }</ul>
            <a class="btn ghost" routerLink="/cortex/lists">Open Work lists</a>
          }
        </aside>
      }

      <p class="sr-only" aria-live="polite">{{ caption() }}</p>
      }
    </section>
  `,
  styles: [`
    :host { display: block; padding-top: 14px; }
    .live { --stage: #050912; --panel: rgba(10,16,32,0.78); --line: rgba(160,185,255,0.18); --text: #E8EEFF; --muted: #9AA8CA; --desc: #CBD5F0; --focus: #FFE9A8;
            --hover: rgba(160,185,255,0.08); --on: rgba(160,185,255,0.16); --field: rgba(5,9,18,0.6); --card: rgba(5,9,18,0.45); --tip: rgba(10,16,32,0.94);
            --sel: rgba(255,233,168,0.12); --sel-line: rgba(255,233,168,0.55); --auto: #2EE6B6; --welly: #B48CFF; --amber: #FFB23E; --amber-text: #FFC56B; --warn: #FFD08A;
            --amber-tint: rgba(255,178,62,0.1); --amber-line: rgba(255,178,62,0.35); --shadow: none; --token: #FFD45C; color-scheme: dark; }
    .live.light { --stage: #EEF2FA; --panel: rgba(255,255,255,0.86); --line: rgba(30,50,110,0.16); --text: #0F1A33; --muted: #4A5878; --desc: #26324F; --focus: #1F6FD1;
            --hover: rgba(30,60,140,0.06); --on: rgba(30,60,140,0.1); --field: rgba(255,255,255,0.9); --card: rgba(244,247,253,0.9); --tip: rgba(255,255,255,0.97);
            --sel: rgba(154,100,0,0.08); --sel-line: rgba(154,100,0,0.5); --auto: #0B7F65; --welly: #7B4FD6; --amber: #F0A020; --amber-text: #8A5300; --warn: #8A5300;
            --amber-tint: rgba(240,160,32,0.1); --amber-line: rgba(194,116,0,0.4); --shadow: 0 6px 24px rgba(20,30,70,0.1); --token: #C98A00; color-scheme: light; }
    .live { position: relative; height: calc(100vh - 290px); min-height: 560px; border-radius: 14px; overflow: hidden; background: var(--stage);
            color: var(--text); font-family: Manrope, system-ui, sans-serif; isolation: isolate; }
    .stage { position: absolute; inset: 0; width: 100%; height: 100%; display: block; cursor: grab; touch-action: none; }
    .panel { position: absolute; background: var(--panel); border: 1px solid var(--line); border-radius: 14px; backdrop-filter: blur(14px); -webkit-backdrop-filter: blur(14px); box-shadow: var(--shadow); z-index: 2; }
    button, a, input { font: inherit; color: inherit; }
    :is(button, a, input, [tabindex]):focus-visible { outline: 2px solid var(--focus); outline-offset: 2px; }
    .center-msg { position: absolute; inset: 0; display: grid; place-items: center; color: var(--muted); font-weight: 600; z-index: 3; }
    .center-msg.err { color: var(--warn); gap: 10px; align-content: center; }
    .sr-only { position: absolute; width: 1px; height: 1px; overflow: hidden; clip: rect(0 0 0 0); white-space: nowrap; }

    /* left rail */
    .rail.closed { display: none; }
    .rail-open { left: 14px; top: 14px; display: inline-flex; align-items: center; gap: 8px; padding: 9px 12px; cursor: pointer; color: var(--text); }
    .rail-open .dot { width: 10px; height: 10px; border-radius: 50%; background: var(--welly); box-shadow: 0 0 10px var(--welly); }
    .rail-open mat-icon { font-size: 20px; width: 20px; height: 20px; color: var(--muted); }
    .rail-open:hover mat-icon { color: var(--text); }
    .hide-rail { margin-left: auto; width: 30px; height: 30px; }
    .rail { left: 14px; top: 14px; bottom: 84px; width: 288px; padding: 14px 10px 10px 14px; display: flex; flex-direction: column; gap: 10px; overflow: auto; scrollbar-width: thin; }
    .brand { display: flex; align-items: center; gap: 8px; }
    .brand .title { font-family: Sora, Manrope, sans-serif; font-weight: 700; font-size: 17px; letter-spacing: .2px; }
    .brand .dot { width: 10px; height: 10px; border-radius: 50%; background: var(--welly); box-shadow: 0 0 10px var(--welly); }
    .kpi { display: flex; gap: 10px; align-items: center; }
    .kpi .big { font-family: Sora, Manrope, sans-serif; font-weight: 700; font-size: 38px; line-height: 1; color: var(--auto); }
    .kpi .big small { font-size: 18px; }
    .kpi-text { display: flex; flex-direction: column; font-size: 12px; color: var(--muted); line-height: 1.35; }
    .kpi-text b { color: var(--text); font-size: 13px; }
    .insight { display: flex; gap: 8px; align-items: flex-start; font-size: 12.5px; line-height: 1.4; text-decoration: none; padding: 8px 10px; border-radius: 10px;
               background: var(--amber-tint); border: 1px solid var(--amber-line); }
    .insight mat-icon { color: var(--amber); font-size: 18px; width: 18px; height: 18px; flex: none; }
    .insight b { color: var(--amber-text); }
    .rail-note { margin: 0; font-size: 12px; color: var(--muted); }
    .follow-btn { align-self: stretch; justify-content: center; }
    .tools .narrow-only { display: none; }
    @media (max-width: 900px) { .tools .narrow-only { display: inline-grid; } }
    @media (min-width: 901px) { .insp { display: none; } }
    .insights { gap: 6px; }
    .ins { display: flex; flex-direction: column; gap: 3px; padding: 8px 10px; border-radius: 10px; border: 1px solid var(--line); background: var(--card); font-size: 12.5px; line-height: 1.4; }
    .ins.warn { border-color: var(--amber-line); background: var(--amber-tint); }
    .ins-detail { color: var(--desc); font-size: 12px; }
    .ins-act { display: flex; gap: 12px; }
    .ins-act .link { font-weight: 700; font-size: 12px; color: var(--text); text-underline-offset: 2px; }
    .ask-box { display: flex; gap: 6px; align-items: center; margin-top: 4px; }
    .ask-box .search { flex: 1; }
    .askp .q { margin: 0; font-weight: 700; font-size: 13.5px; }
    .askp .answer { font-size: 13px; line-height: 1.5; white-space: pre-wrap; color: var(--text); max-height: 46vh; overflow: auto; }
    .askp .err { color: var(--warn); }
    .follow-btn mat-icon { color: var(--token); }
    .muted-text { margin: 0; font-size: 12.5px; color: var(--muted); }
    .picker { left: 14px; top: 14px; width: 330px; max-height: calc(100% - 110px); overflow: auto; padding: 14px; display: flex; flex-direction: column; gap: 10px; z-index: 4; }
    .picker header { display: flex; justify-content: space-between; align-items: center; }
    .picker h2 { margin: 0; font: 700 17px Sora, Manrope, sans-serif; }
    .search.wide input { width: 100%; }
    .picks .item .name { overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
    .picks .item .meta { flex: none; font-family: Manrope, sans-serif; }
    .follow { left: 50%; transform: translateX(-50%); bottom: 72px; width: min(560px, calc(100% - 300px)); padding: 12px 14px; display: flex; flex-direction: column; gap: 6px; z-index: 3; }
    .f-head { display: flex; gap: 8px; align-items: center; font-size: 13px; }
    .f-head .token { width: 12px; height: 12px; border-radius: 50%; background: var(--token); box-shadow: 0 0 10px var(--token); flex: none; }
    .f-step { margin-left: auto; color: var(--muted); font-size: 12px; white-space: nowrap; }
    .f-title { margin: 0; font: 700 15px Sora, Manrope, sans-serif; }
    .f-title.stuck { color: var(--warn); }
    .f-detail { margin: 0; font-size: 13px; color: var(--desc); line-height: 1.45; }
    .f-meta { margin: 0; font-size: 12px; color: var(--muted); }
    .f-ctrl { display: flex; gap: 6px; flex-wrap: wrap; margin-top: 2px; }
    .btn:disabled { opacity: .5; cursor: default; }
    .welly-count { display: flex; gap: 8px; align-items: flex-start; font-size: 12.5px; line-height: 1.4; padding: 8px 10px; border-radius: 10px; border: 1px solid var(--line); background: var(--card); }
    .welly-count .dot { width: 8px; height: 8px; border-radius: 50%; background: var(--welly); margin-top: 5px; flex: none; }
    .welly-count b { font-family: Sora, Manrope, sans-serif; font-size: 15px; }
    .welly-count small { display: block; color: var(--muted); font-size: 11.5px; margin-top: 2px; }
    .link { background: none; border: 0; padding: 0; text-decoration: underline; cursor: pointer; }
    .seg .sep { width: 1px; align-self: stretch; background: var(--line); margin: 2px 2px; }
    .seg .win { display: flex; gap: 4px; }
    .note .hollow { display: inline-block; width: 8px; height: 8px; border-radius: 50%; border: 1.4px solid var(--muted); vertical-align: -1px; margin: 0 2px; }
    .sub.vol b { font-family: Sora, Manrope, sans-serif; }
    .sub.vol .unit { color: var(--muted); }
    .rail-h { margin: 6px 0 0; font: 800 11px Manrope, sans-serif; letter-spacing: .9px; text-transform: uppercase; color: var(--muted); display: flex; align-items: center; gap: 6px; }
    .help { display: inline-grid; place-items: center; width: 16px; height: 16px; border-radius: 50%; border: 1px solid var(--line); font-size: 10.5px; cursor: help; color: var(--text); text-transform: none; }
    .list { list-style: none; margin: 0; padding: 0; display: flex; flex-direction: column; gap: 1px; }
    .dept { font-size: 11.5px; font-weight: 700; color: rgb(var(--dept, 154,168,202)); margin: 6px 0 2px; }
    .item { width: 100%; display: flex; justify-content: space-between; align-items: center; gap: 8px; background: none; border: 0; border-radius: 8px; padding: 5px 8px; cursor: pointer; text-align: left; font-size: 13px; }
    .item:hover { background: var(--hover); }
    .item.on { background: var(--sel); box-shadow: inset 0 0 0 1px var(--sel-line); }
    .item.match { box-shadow: inset 0 0 0 1px var(--sel-line); outline: 1px dashed var(--sel-line); outline-offset: -3px; }
    .item .meta { color: var(--muted); font-family: Sora, Manrope, sans-serif; font-weight: 600; font-size: 12px; display: flex; gap: 5px; align-items: center; }
    .badge { background: var(--amber); color: #1A1000; border-radius: 9px; padding: 0 6px; font: 800 11px Manrope, sans-serif; line-height: 16px; }

    /* top centre */
    .seg { top: 14px; left: 50%; transform: translateX(-50%); display: flex; padding: 4px; gap: 4px; }
    .seg button { display: flex; align-items: center; gap: 6px; border: 0; background: none; padding: 6px 14px; border-radius: 10px; cursor: pointer; font-weight: 700; font-size: 13px; color: var(--muted); }
    .seg button.on { background: var(--on); color: var(--text); }
    .seg mat-icon { font-size: 18px; width: 18px; height: 18px; }

    /* top right */
    .tools { top: 14px; right: 14px; display: flex; gap: 4px; padding: 4px; align-items: center; }
    .search { display: flex; align-items: center; gap: 6px; padding: 0 8px; border-radius: 10px; background: var(--field); border: 1px solid var(--line); height: 34px; }
    .search mat-icon { font-size: 18px; width: 18px; height: 18px; color: var(--muted); }
    .search input { background: none; border: 0; outline: none; width: 170px; font-size: 13px; }
    .search input::placeholder { color: var(--muted); }
    .search:focus-within { outline: 2px solid var(--focus); outline-offset: 1px; }
    .found { font-size: 11.5px; color: var(--muted); }
    .tool { display: inline-grid; place-items: center; width: 34px; height: 34px; border-radius: 10px; border: 0; background: none; cursor: pointer; color: var(--muted); text-decoration: none; }
    .tool:hover { background: var(--hover); color: var(--text); }
    .tool.on { color: var(--text); background: var(--on); }
    .tool mat-icon { font-size: 20px; width: 20px; height: 20px; }
    /* short visible names under the toolbar icons (the tooltip says more) */
    .tools .tool { width: auto; min-width: 44px; height: 44px; padding: 3px 6px 2px; grid-auto-flow: row; gap: 1px; align-content: center; }
    .tools .tool .tl { font-size: 10.5px; font-weight: 700; line-height: 1.1; white-space: nowrap; }

    /* bottom */
    .legend { left: 50%; transform: translateX(-50%); bottom: 14px; display: flex; flex-wrap: wrap; justify-content: center; align-items: center; gap: 6px; padding: 6px 10px; max-width: calc(100% - 28px); }
    .chip { display: flex; align-items: center; gap: 7px; border: 1px solid var(--line); background: var(--field); padding: 5px 10px; border-radius: 999px; cursor: pointer; font-size: 12.5px; font-weight: 600; }
    .chip b { font-family: Sora, Manrope, sans-serif; font-weight: 700; }
    .chip.off { color: var(--muted); text-decoration: line-through; background: none; border-style: dashed; }
    .chip.off svg { opacity: .35; }
    .speed { display: flex; align-items: center; gap: 6px; font-size: 12px; color: var(--muted); margin-left: 6px; }
    .speed input { width: 90px; accent-color: var(--auto); }
    .note { font-size: 12px; color: var(--muted); }

    .tip { position: absolute; z-index: 4; transform: translate(14px, 14px); max-width: 300px; pointer-events: none; display: flex; flex-direction: column; gap: 3px;
           background: var(--tip); box-shadow: var(--shadow); border: 1px solid var(--line); border-radius: 10px; padding: 8px 10px; font-size: 12.5px; line-height: 1.4; }
    .tip .kind { font-weight: 800; font-size: 11.5px; }

    /* drawer */
    .drawer { right: 14px; top: 62px; bottom: 84px; width: 330px; padding: 14px 16px; overflow: auto; display: flex; flex-direction: column; gap: 10px; scrollbar-width: thin; z-index: 3; }
    .drawer header { display: flex; justify-content: space-between; gap: 8px; align-items: flex-start; }
    .drawer h2 { margin: 2px 0 0; font: 700 20px Sora, Manrope, sans-serif; }
    .eyebrow { font-size: 11px; font-weight: 800; letter-spacing: .8px; text-transform: uppercase; color: var(--muted); }
    .desc { margin: 0; font-size: 13px; line-height: 1.5; color: var(--desc); }
    .facts { display: grid; grid-template-columns: auto 1fr; gap: 4px 12px; margin: 0; font-size: 12.5px; }
    .facts dt { color: var(--muted); }
    .facts dd { margin: 0; }
    .drawer h3 { margin: 6px 0 0; font: 800 11px Manrope, sans-serif; letter-spacing: .9px; text-transform: uppercase; color: var(--muted); display: flex; gap: 6px; align-items: center; }
    .count { font-family: Sora, Manrope, sans-serif; color: var(--text); }
    .btn { display: inline-flex; align-items: center; gap: 6px; align-self: flex-start; padding: 6px 12px; border-radius: 10px; background: var(--on); border: 1px solid var(--line); text-decoration: none; font-weight: 700; font-size: 13px; cursor: pointer; }
    .btn mat-icon { font-size: 16px; width: 16px; height: 16px; }
    .btn.ghost { background: none; }
    .hand, .gaps, .steps { list-style: none; margin: 0; padding: 0; display: flex; flex-direction: column; gap: 8px; }
    .hand li, .steps li { border: 1px solid var(--line); border-radius: 10px; padding: 8px 10px; background: var(--card); display: flex; flex-direction: column; gap: 3px; }
    .hand li.focus { border-color: var(--sel-line); }
    .row1 { display: flex; justify-content: space-between; gap: 8px; align-items: center; }
    .type { display: inline-flex; align-items: center; gap: 6px; font-size: 11.5px; font-weight: 800; color: var(--c); }
    .type .sw { width: 14px; height: 3px; border-radius: 2px; background: var(--c); }
    .dir { font-size: 12px; color: var(--muted); text-align: right; }
    .what { margin: 0; font-size: 13px; line-height: 1.4; }
    .where { font-size: 12px; color: var(--muted); }
    .sub { margin: 0; font-size: 12px; line-height: 1.4; display: flex; gap: 5px; align-items: flex-start; color: var(--desc); }
    .sub mat-icon { font-size: 15px; width: 15px; height: 15px; flex: none; margin-top: 1px; }
    .sub.next { color: var(--warn); }
    .sub.muted { color: var(--muted); }
    .sub code { font-size: 11px; }
    .gaps li { font-size: 12.5px; color: var(--warn); }

    /* below 1700px the toolbar and the view switch no longer fit side by side: the toolbar takes the next row */
    @media (min-width: 901px) and (max-width: 1700px) { .tools { top: 66px; } .drawer { top: 120px; } }
    @media (max-width: 900px) {
      .rail, .rail-open { display: none; }
      .tools .tool { width: 34px; min-width: 34px; height: 34px; padding: 0; }
      .tools .tool .tl { display: none; }
      .drawer { left: 10px; right: 10px; top: auto; bottom: 10px; width: auto; max-height: 55%; }
      .live.drawer-open .legend { display: none; }
      .tools { right: 10px; top: 58px; max-width: calc(100% - 20px); }
      .seg { top: 10px; left: 10px; right: 10px; transform: none; overflow-x: auto; scrollbar-width: none; }
      .seg button { padding: 6px 10px; white-space: nowrap; }
      .legend { left: 10px; right: 10px; transform: none; max-width: none; flex-wrap: nowrap; justify-content: flex-start; overflow-x: auto; scrollbar-width: thin; }
      .chip { flex: none; white-space: nowrap; }
      .search input { width: 120px; }
    }
    @media (max-width: 900px) {
      .follow { left: 10px; right: 10px; transform: none; width: auto; bottom: 10px; }
      .live:has(.follow) .legend { display: none; }
      .picker { left: 10px; right: 10px; width: auto; top: 100px; }
    }
    @media (max-width: 600px) {
      .speed, .note { display: none; }
      .tools { left: 10px; overflow-x: auto; scrollbar-width: none; }
      .search input { width: 100%; min-width: 80px; }
      .search { flex: 1; }
    }
  `]
})
export class CortexLiveComponent implements OnInit, AfterViewInit {
  private api = inject(CortexLiveDataService);
  private appearance = inject(AppearanceService);
  /** The map follows the page theme: light stage in the Light theme, dark in Dark. */
  light = computed(() => !this.appearance.dark());
  pal = computed(() => PALETTE[this.light() ? 'light' : 'dark']);
  private zone = inject(NgZone);
  private destroyRef = inject(DestroyRef);
  private stage = viewChild<ElementRef<HTMLCanvasElement>>('stage');
  private drawerEl = viewChild<ElementRef<HTMLElement>>('drawerEl');
  private pickerEl = viewChild<ElementRef<HTMLElement>>('pickerEl');
  private followEl = viewChild<ElementRef<HTMLElement>>('followEl');
  /** Move focus to the follow panel once it is on screen (it renders after the trace arrives). */
  private focusFollow = false;
  private followFocusFx = effect(() => {
    const el = this.followEl();
    if (el && this.focusFollow) { this.focusFollow = false; el.nativeElement.focus(); }
  });
  private scene: CortexLiveScene | null = null;
  private opener: HTMLElement | null = null;

  readonly types: LineType[] = ['auto', 'human', 'read', 'gap', 'welly'];
  readonly style = LINE_STYLE;
  readonly dash: Record<LineType, string> = { auto: '', human: '5 4', read: '0.5 4', gap: '6 4', welly: '' };
  readonly depts: LiveDept[] = ['ops', 'money', 'people'];
  readonly deptLabel = DEPT_LABEL;

  g = signal<LiveGraph | null>(null);
  loading = signal(true);
  error = signal<string | null>(null);

  private prefs: Prefs = readPrefs();
  private media = window.matchMedia?.('(prefers-reduced-motion: reduce)');
  hidden = signal(new Set<LineType>(this.prefs.hidden ?? []));
  health = signal(false);
  reduceMotion = signal(this.prefs.reduceMotion ?? !!this.media?.matches);
  autoRotate = signal(this.prefs.autoRotate ?? true);
  solids = signal(this.prefs.solids ?? true);
  railOpen = signal(this.prefs.railOpen ?? true);
  speed = signal(this.prefs.speed ?? 1);
  query = signal('');
  readonly windows: LiveWindow[] = ['live', 'today', 'd30'];
  readonly windowLabel = WINDOW_LABEL;
  window = signal<LiveWindow>((this.prefs as { window?: LiveWindow }).window ?? 'today');
  /** Time of the last volume load (HH:mm), or null before the first. Bumps on every load so computed values refresh. */
  volumeAt = signal<string | null>(null);
  volumeError = signal(false);
  private volumeResp = signal<VolumeResponse | null>(null);
  private sceneReady = signal(0);

  // Welly insights and Ask Welly
  private chat = inject(ChatService);
  insights = signal<LiveInsight[] | null>(null);
  insightsError = signal(false);
  askState = signal<{ question: string; answer: string; busy: boolean; error: string | null; status: string | null } | null>(null);
  private askSub: Subscription | null = null;
  private askOpener: HTMLElement | null = null;
  private askEl = viewChild<ElementRef<HTMLElement>>('askEl');
  insightsOpen = signal(false);
  private insOpener: HTMLElement | null = null;
  private insEl = viewChild<ElementRef<HTMLElement>>('insEl');
  private insFocusFx = effect(() => { const el = this.insEl(); if (el) el.nativeElement.focus(); });
  toggleInsights(ev?: Event) {
    if (ev) this.insOpener = ev.currentTarget as HTMLElement;
    const open = !this.insightsOpen();
    this.insightsOpen.set(open);
    if (!open) this.insOpener?.focus();
  }
  private focusAsk = false;
  private askFocusFx = effect(() => {
    const el = this.askEl();
    if (el && this.focusAsk) { this.focusAsk = false; el.nativeElement.focus(); }
  });

  // Follow a record
  picker = signal(false);
  traceQuery = signal('');
  traceList = signal<TracePick[]>([]);
  traceLoading = signal(false);
  follow = signal<(TraceInvoice & { index: number }) | null>(null);
  playing = signal(false);
  private playTimer: ReturnType<typeof setInterval> | null = null;
  private pickerOpener: HTMLElement | null = null;
  private traceSearch: ReturnType<typeof setTimeout> | null = null;
  private volumeTimer: ReturnType<typeof setInterval> | null = null;
  private insightsTimer: ReturnType<typeof setInterval> | null = null;
  records = computed(() => { this.volumeAt(); const g = this.g(); return g ? recordsIn(g, this.window()) : { total: 0, measured: 0, perModule: new Map<string, number>() }; });
  selected = signal<Focus>(null);
  hover = signal<Hover | null>(null);
  caption = signal('');

  counts = computed(() => {
    const c: Record<LineType, number> = { auto: 0, human: 0, read: 0, gap: 0, welly: 0 };
    const g = this.g(); if (!g) return c;
    for (const h of g.handoffs) c[h.type]++;
    c.welly = g.wellyReads.length;
    return c;
  });
  pctAuto = computed(() => {
    const ps = this.g()?.processes ?? [];
    const steps = ps.reduce((s, p) => s + p.steps.length, 0), auto = ps.reduce((s, p) => s + p.auto, 0);
    return { steps, auto, pct: steps ? Math.round(100 * auto / steps) : 0 };
  });
  matchList = computed(() => {
    const q = this.query().trim().toLowerCase(), g = this.g();
    if (!q || !g) return [] as { kind: 'node' | 'process'; id: string }[];
    // names first, then descriptions
    const nodes = [...g.nodes.filter(n => n.name.toLowerCase().includes(q)), ...g.nodes.filter(n => !n.name.toLowerCase().includes(q) && n.description.toLowerCase().includes(q))]
      .map(n => ({ kind: 'node' as const, id: n.id }));
    const procs = g.processes.filter(p => p.name.toLowerCase().includes(q) || p.blurb.toLowerCase().includes(q)).map(p => ({ kind: 'process' as const, id: p.id }));
    return [...nodes, ...procs];
  });
  matchSet = computed(() => new Set(this.matchList().map(m => m.kind === 'process' ? 'process:' + m.id : m.id)));

  stageLabel = computed(() => {
    const g = this.g(); if (!g) return 'Cortex Live map';
    const c = this.counts();
    return `3D map of ${g.nodes.filter(n => n.kind === 'module').length} modules and ${g.nodes.filter(n => n.kind === 'source').length} outside sources around Welly: `
      + `${c.auto} automatic, ${c.human} someone acts, ${c.read} read only and ${c.gap} not built hand-offs. Use the list on the left to explore with the keyboard.`;
  });

  tip = computed(() => {
    const h = this.hover(), g = this.g(); if (!h || !g) return null;
    if (h.kind === 'node') {
      const n = g.nodes.find(x => x.id === h.id); if (!n) return null;
      const hs = this.handoffsOf(n.id), gaps = hs.filter(x => x.type === 'gap').length;
      const where = n.kind === 'module' ? DEPT_LABEL[n.department!] : n.kind === 'source' ? 'Outside source' : 'AI assistant';
      return { x: h.x, y: h.y, title: n.name, kind: where, color: n.department ? `rgb(${this.pal().dept[n.department]})` : this.pal().sourceText,
        text: `${hs.length} hand-off${hs.length === 1 ? '' : 's'}${gaps ? `, ${gaps} not built` : ''}. Click for details.` };
    }
    const e = g.handoffs.find(x => x.id === h.id); if (!e) return null;
    return { x: h.x, y: h.y, title: `${this.nameOf(e.from)} → ${this.nameOf(e.to)}`, kind: LINE_STYLE[e.type].label, color: this.lineColor(e.type),
      text: e.label + (e.actor ? ` · ${e.actor}` : '') + this.volumeText(e) };
  });

  drawer = computed(() => {
    const s = this.selected(), g = this.g(); if (!s || !g) return null;
    if (s.kind === 'process') {
      const p = g.processes.find(x => x.id === s.id); if (!p) return null;
      return { eyebrow: 'Process', title: p.name, description: p.blurb, nodeId: null as string | null, route: null as string | null, focusHandoff: null as string | null,
        facts: [{ k: 'Automatic', v: `${p.pctAuto}% (${p.auto} of ${p.steps.length} steps)` }, { k: 'Modules', v: p.nodes.map(n => this.nameOf(n)).join(', ') }],
        steps: p.steps, handoffs: p.handoffIds.map(id => g.handoffs.find(h => h.id === id)!).filter(Boolean), serverGaps: [] as { key: string; label: string }[] };
    }
    const nodeId = s.kind === 'node' ? s.id : g.handoffs.find(h => h.id === s.id)?.from;
    const n = g.nodes.find(x => x.id === nodeId); if (!n) return null;
    const hs = this.handoffsOf(n.id).slice().sort((a, b) => order(a.type) - order(b.type));
    const facts: { k: string; v: string }[] = [];
    facts.push({ k: 'Kind', v: n.kind === 'module' ? `Module · ${DEPT_LABEL[n.department!]}` : n.kind === 'source' ? 'Outside source' : 'AI assistant' });
    if (n.owner) facts.push({ k: 'Owner', v: n.owner });
    if (n.kind === 'source' && n.feeds.length) facts.push({ k: 'Feeds', v: n.feeds.map(f => this.nameOf(f)).join(', ') });
    if (n.kind === 'welly' && g.wellyReads.length) facts.push({ k: 'Reads', v: `${g.wellyReads.length} modules (agent registry)` });
    const auto = hs.filter(h => h.type === 'auto').length;
    if (hs.length) facts.push({ k: 'Automatic', v: `${Math.round(100 * auto / hs.length)}% of its hand-offs` });
    return { eyebrow: n.kind === 'module' ? 'Module' : n.kind === 'source' ? 'Outside source' : 'Welly', title: n.name, description: n.description, nodeId: n.id,
      route: n.route, focusHandoff: s.kind === 'edge' ? s.id : null, facts, steps: [], handoffs: hs, serverGaps: n.serverGaps };
  });

  constructor() {
    loadSora();
    // keep the scene in step with the controls
    effect(() => {
      const sc = this.scene; if (!sc) return;
      sc.hidden = this.hidden(); sc.health = this.health(); sc.reduceMotion = this.reduceMotion(); sc.autoRotate = this.autoRotate();
      sc.solids = this.solids(); sc.speed = this.speed(); sc.focus = this.selected(); sc.rightInset = this.selected() ? 344 : 0; sc.leftInset = this.railOpen() ? 316 : 0; sc.light = this.light(); sc.wellyLayer = !this.hidden().has('welly');
      sc.matches = new Set(this.matchList().filter(m => m.kind === 'node').map(m => m.id));
      const p = this.matchList().filter(m => m.kind === 'process').map(m => this.g()?.processes.find(x => x.id === m.id)).filter(Boolean) as LiveProcess[];
      p.forEach(x => x.nodes.forEach(n => sc.matches.add(n)));
    });
    // real volume into the scene whenever it, the window or the graph changes
    effect(() => {
      this.sceneReady(); const sc = this.scene, g = this.g(); this.volumeAt(); const w = this.window();
      if (!sc || !g) return;
      const resp = this.volumeResp();
      const mins = resp ? windowMinutes(resp, w) : 1;
      const perMin = (v: number | null) => v == null ? null : v / mins;
      const byHandoff = new Map<string, number | null>(g.handoffs.map(h => [h.id, perMin(volumeIn(h, w))]));
      const byModule = new Map<string, number>([...this.records().perModule].map(([k, v]) => [k, v / mins]));
      sc.setVolume(byHandoff, byModule);
    });
    effect(() => {
      writePrefs({ ...readPrefs(), autoRotate: this.autoRotate(), solids: this.solids(), speed: this.speed(), hidden: [...this.hidden()] });
    });
    const onMedia = (e: MediaQueryListEvent) => { if (readPrefs().reduceMotion == null) this.reduceMotion.set(e.matches); };
    this.media?.addEventListener?.('change', onMedia);
    this.destroyRef.onDestroy(() => { this.media?.removeEventListener?.('change', onMedia); this.scene?.destroy(); });
  }

  ngOnInit() {
    this.load();
    // poll every 60 s while the tab is visible; the server caches for 45 s
    this.volumeTimer = setInterval(() => { if (document.visibilityState === 'visible') this.loadVolume(); }, 60_000);
    this.insightsTimer = setInterval(() => { if (document.visibilityState === 'visible') this.loadInsights(); }, 300_000);
    this.destroyRef.onDestroy(() => { if (this.volumeTimer) clearInterval(this.volumeTimer); if (this.playTimer) clearInterval(this.playTimer); if (this.insightsTimer) clearInterval(this.insightsTimer); this.askSub?.unsubscribe(); });
  }

  loadVolume() {
    const g = this.g(); if (!g) return;
    this.api.volume().subscribe({
      next: v => {
        applyVolume(g, v);
        this.volumeResp.set(v);
        this.volumeError.set(false);
        this.volumeAt.set(new Date(v.generatedAt).toLocaleTimeString([], { hour: '2-digit', minute: '2-digit' }));
      },
      error: () => this.volumeError.set(true),
    });
  }

  setWindow(w: LiveWindow) {
    this.window.set(w);
    writePrefs({ ...readPrefs(), window: w } as Prefs);
    const r = this.records();
    this.caption.set(`${WINDOW_LABEL[w]}: ${this.windowFigure(r.total)} ${w === 'live' ? 'records a minute' : 'records'} across ${r.measured} measured hand-offs.`);
  }
  windowPhrase() { return { live: 'in the last 15 minutes', today: 'today', d30: 'in the last 30 days' }[this.window()]; }
  windowFigure(n: number) { return this.window() === 'live' ? this.fmt(n) : Math.round(n).toLocaleString(); }
  fmt(n: number | null) { return n == null ? '–' : Number.isInteger(n) ? n.toLocaleString() : n.toFixed(2); }

  ngAfterViewInit() { this.tryStartScene(); }

  load() {
    this.loading.set(true); this.error.set(null);
    this.api.load().subscribe({
      next: g => { this.g.set(g); this.loading.set(false); this.scene?.setData(g); queueMicrotask(() => this.tryStartScene()); this.loadVolume(); this.loadInsights(); },
      error: e => { this.loading.set(false); this.error.set(e?.status === 403 ? 'Cortex is for admins and directors.' : 'The map could not be loaded.'); }
    });
  }

  private tryStartScene() {
    const c = this.stage()?.nativeElement; if (!c || this.scene) { if (this.scene && this.g()) this.scene.setData(this.g()!); return; }
    this.zone.runOutsideAngular(() => {
      this.scene = new CortexLiveScene(c, {
        hover: h => this.zone.run(() => this.hover.set(h)),
        click: t => this.zone.run(() => { if (t) this.open(t); else this.close(false); }),
        dbl: id => this.zone.run(() => { this.open({ kind: 'node', id }); this.scene?.focusNode(id, true); }),
        rotating: () => {},
        lite: () => this.zone.run(() => this.caption.set("This device is drawing slowly, so the map now shows fewer moving dots and no floor grid or shapes.")),
      });
      if (this.g()) this.scene.setData(this.g()!);
      this.scene.start();
    });
    // push the current control values into the new scene
    this.hidden.set(new Set(this.hidden()));
    this.sceneReady.update(n => n + 1);
  }

  // ── list helpers ──────────────────────────────────────────────────────────
  modulesIn(d: LiveDept) { return (this.g()?.nodes ?? []).filter(n => n.kind === 'module' && n.department === d); }
  others() { const ns = this.g()?.nodes ?? []; return [...ns.filter(n => n.kind === 'welly'), ...ns.filter(n => n.kind === 'source')]; }
  handoffsOf(id: string): LiveHandoff[] { return (this.g()?.handoffs ?? []).filter(h => h.from === id || h.to === id); }
  gapsOf(id: string) { return this.handoffsOf(id).filter(h => h.type === 'gap').length; }
  nameOf(id: string) { return this.g()?.nodes.find(n => n.id === id)?.name ?? id; }
  dirOf(h: LiveHandoff, nodeId: string | null) {
    if (nodeId === h.from) return `to ${this.nameOf(h.to)}`;
    if (nodeId === h.to) return `from ${this.nameOf(h.from)}`;
    return `${this.nameOf(h.from)} → ${this.nameOf(h.to)}`;
  }
  volumeText(h: LiveHandoff) {
    const v = volumeIn(h, this.window());
    if (!h.volume) return ' · Volume not measured.';
    return ` · ${this.windowFigure(v ?? 0)} ${h.volume.unit}${this.window() === 'live' ? ' a minute' : ''} ${this.windowPhrase()}.`;
  }
  itemLabel(id: string) {
    const hs = this.handoffsOf(id), gaps = hs.filter(h => h.type === 'gap').length;
    return `${this.nameOf(id)}, ${hs.length} hand-off${hs.length === 1 ? '' : 's'}${gaps ? `, ${gaps} not built` : ''}`;
  }
  isSel(kind: string, id: string) { const s = this.selected(); return !!s && s.kind === kind && s.id === id; }
  countOf(t: LineType) { return this.counts()[t]; }
  lineColor(t: LineType) { return this.health() && t !== 'auto' && t !== 'gap' ? (this.light() ? '#5D6779' : '#7D879E') : this.textColor(t); }
  /** Line colours for text: the light theme's amber and green are darkened further to keep 4.5:1. */
  textColor(t: LineType) { return this.light() ? ({ auto: '#0B7F65', human: '#1A62BB', read: '#4E5A76', gap: '#8A5300', welly: '#6A3FC7' } as Record<LineType, string>)[t] : this.pal().lines[t]; }

  // ── actions ───────────────────────────────────────────────────────────────
  open(f: NonNullable<Focus>, ev?: Event) {
    this.opener = (ev?.currentTarget as HTMLElement) ?? (document.activeElement as HTMLElement);
    this.selected.set(f);
    const g = this.g()!;
    if (f.kind === 'node') {
      this.scene?.focusNode(f.id);
      const hs = this.handoffsOf(f.id), gaps = hs.filter(h => h.type === 'gap').length;
      this.caption.set(`${this.nameOf(f.id)} opened: ${hs.length} hand-offs${gaps ? `, ${gaps} not built` : ''}.`);
    } else if (f.kind === 'edge') {
      const h = g.handoffs.find(x => x.id === f.id);
      if (h) this.caption.set(`${LINE_STYLE[h.type].label}: ${this.nameOf(h.from)} to ${this.nameOf(h.to)}. ${h.label}`);
    } else {
      const p = g.processes.find(x => x.id === f.id);
      if (p) this.caption.set(`${p.name} opened: ${p.pctAuto}% automatic, ${p.steps.length} steps.`);
    }
    if (ev) setTimeout(() => this.drawerEl()?.nativeElement.focus(), 0);
  }

  close(restoreFocus = true) {
    if (!this.selected()) return;
    this.selected.set(null);
    this.caption.set('Details closed.');
    if (restoreFocus && this.opener?.isConnected) this.opener.focus();
  }

  // ── Welly insights and Ask Welly ──────────────────────────────────────────
  loadInsights() {
    this.insightsError.set(false);
    this.api.insights().subscribe({ next: r => this.insights.set(r.insights), error: () => this.insightsError.set(true) });
  }
  showInsight(i: LiveInsight, ev: Event) {
    if (this.insightsOpen()) { this.insightsOpen.set(false); ev = { currentTarget: this.insOpener } as unknown as Event; }
    const h = this.g()?.handoffs.find(x => x.from === i.from && x.to === i.to && x.label.toLowerCase().includes(i.match.toLowerCase()));
    if (h) this.open({ kind: 'edge', id: h.id }, ev);
    else this.open({ kind: 'node', id: i.to }, ev);
  }
  /** The insight's question with its definition and examples, so Welly can look the records up. */
  insightQuestion(i: LiveInsight) {
    return `${i.question} (${i.detail}${i.examples.length ? ` Examples: ${i.examples.join(', ')}.` : ''})`;
  }
  askAbout(title: string, q: string, ev: Event) {
    q = q.trim(); if (!q) return;
    this.ask(`About ${title} on the Cortex map: ${q}`, ev);
  }
  /** Send a question to the real Welly chat (same session and memory as the Welly panel) and stream the answer here. */
  ask(question: string, ev?: Event) {
    question = question.trim(); if (!question) return;
    if (ev) this.askOpener = ev.currentTarget as HTMLElement;
    if (this.insightsOpen()) { this.insightsOpen.set(false); this.askOpener = this.insOpener; }
    this.askSub?.unsubscribe();
    this.askState.set({ question, answer: '', busy: true, error: null, status: null });
    this.focusAsk = true;
    this.caption.set(`Asked Welly: ${question}`);
    const statusSub = this.chat.streamEvents$.subscribe(e => {
      if (e.type === 'status') this.askState.update(a => a && a.busy ? { ...a, status: e.text } : a);
    });
    this.askSub = this.chat.sendMessage(question).subscribe({
      next: t => this.askState.update(a => a ? { ...a, answer: a.answer + t } : a),
      error: e => { statusSub.unsubscribe(); this.askState.update(a => a ? { ...a, busy: false, error: typeof e === 'string' ? e : 'Welly could not be reached. Please try again.' } : a); },
      complete: () => {
        statusSub.unsubscribe();
        this.askState.update(a => a ? { ...a, busy: false, answer: this.plain(a.answer) } : a);
        this.caption.set('Welly answered.');
      },
    });
    this.askSub.add(statusSub);
  }
  stopAsk() { this.askSub?.unsubscribe(); this.askState.update(a => a ? { ...a, busy: false, answer: a.answer ? this.plain(a.answer) + ' …' : '', error: a.answer ? null : 'Stopped.' } : a); }
  closeAsk() { this.stopAsk(); this.askState.set(null); if (this.askOpener?.isConnected) this.askOpener.focus(); }
  /** Welly writes Markdown; the panel shows plain text. */
  private plain(t: string) { return t.replace(/\*\*(.+?)\*\*/g, '$1').replace(/^#{1,6}\s*/gm, '').replace(/^\s*[-*]\s+/gm, '• ').trim(); }

  @HostListener('keydown.escape')
  onEsc() {
    if (this.askState()) { this.closeAsk(); return; }
    if (this.insightsOpen()) { this.toggleInsights(); return; }
    if (this.picker()) { this.closePicker(); return; }
    if (this.selected()) { this.close(); return; }
    if (this.follow()) this.stopFollow();
  }

  // ── Follow a record ───────────────────────────────────────────────────────
  openPicker(ev: Event) {
    this.pickerOpener = ev.currentTarget as HTMLElement;
    this.picker.set(true);
    if (!this.traceList().length) this.searchTraces('');
    setTimeout(() => this.pickerEl()?.nativeElement.querySelector('input')?.focus(), 0);
  }
  closePicker() { this.picker.set(false); this.pickerOpener?.focus(); }
  searchTraces(q: string) {
    this.traceQuery.set(q);
    if (this.traceSearch) clearTimeout(this.traceSearch);
    this.traceSearch = setTimeout(() => {
      this.traceLoading.set(true);
      this.api.traceInvoices(q).subscribe({ next: r => { this.traceList.set(r); this.traceLoading.set(false); }, error: () => { this.traceList.set([]); this.traceLoading.set(false); } });
    }, q ? 300 : 0);
  }
  followFirst() { const r = this.traceList()[0]; if (r) this.startFollow(r.number); }

  startFollow(number: string) {
    this.api.traceInvoice(number).subscribe({
      next: t => {
        this.picker.set(false); this.close(false);
        this.follow.set({ ...t, index: 0 });
        this.showStep();
        if (!this.reduceMotion()) this.setPlaying(true);
        this.focusFollow = true;
        this.caption.set(`Following invoice ${t.number} for ${t.customer}: ${t.steps.length} steps. ${this.stepCaption()}`);
      },
      error: () => this.caption.set(`Invoice ${number} could not be traced.`),
    });
  }
  stepFollow(d: number) {
    const f = this.follow(); if (!f) return;
    const i = Math.max(0, Math.min(f.steps.length - 1, f.index + d));
    if (i === f.index) return;
    this.follow.set({ ...f, index: i });
    this.showStep();
    this.caption.set(this.stepCaption());
    if (i === f.steps.length - 1) this.setPlaying(false);
  }
  togglePlay() { this.setPlaying(!this.playing()); }
  private setPlaying(on: boolean) {
    this.playing.set(on);
    if (this.playTimer) { clearInterval(this.playTimer); this.playTimer = null; }
    if (on) this.playTimer = setInterval(() => this.stepFollow(1), 4200);
  }
  stopFollow() {
    this.setPlaying(false);
    this.follow.set(null);
    if (this.scene) { this.scene.trail = null; this.scene.setToken(null); this.scene.following = false; }
    this.caption.set('Stopped following.');
    setTimeout(() => (document.querySelector('.follow-btn') as HTMLElement | null)?.focus(), 0);
  }
  /** Light the trail so far, move the token and turn the camera to where the record is now. */
  private showStep() {
    const f = this.follow(), g = this.g(), sc = this.scene; if (!f || !g || !sc) return;
    const nodes = new Set<string>(), edges = new Set<string>();
    let current: { edgeId: string | null; nodeId: string; stuck: boolean } | null = null;
    f.steps.slice(0, f.index + 1).forEach((st, i) => {
      const h = this.handoffFor(st);
      nodes.add(st.from); nodes.add(st.to);
      if (h) edges.add(h.id);
      if (i === f.index) current = { edgeId: h?.id ?? null, nodeId: st.to, stuck: st.state !== 'done' };
    });
    sc.following = true;
    sc.trail = { nodes, edges };
    sc.setToken(current);
    const st = f.steps[f.index];
    sc.focusNode(st.state === 'done' ? st.to : st.from);
  }
  private handoffFor(st: TraceStep) {
    return this.g()?.handoffs.find(h => h.from === st.from && h.to === st.to && h.label.toLowerCase().includes(st.match.toLowerCase())) ?? null;
  }
  private stepCaption() {
    const f = this.follow(); if (!f) return '';
    const st = f.steps[f.index];
    return `Step ${f.index + 1} of ${f.steps.length}: ${st.title}. ${st.detail}${st.at ? ' ' + this.when(st.at) + '.' : ''}`;
  }
  when(at: string) { return new Date(at).toLocaleString([], { day: 'numeric', month: 'short', hour: '2-digit', minute: '2-digit' }); }
  /** Time since the previous step that happened, e.g. "2 days later". */
  gapText(i: number) {
    const f = this.follow(); if (!f || i === 0) return null;
    const cur = f.steps[i].at, prev = f.steps.slice(0, i).reverse().find(s => s.at)?.at;
    if (!cur || !prev) return null;
    const mins = (new Date(cur).getTime() - new Date(prev).getTime()) / 60000;
    if (mins < 0) return 'before the previous step';
    if (mins < 1) return 'at the same time';
    if (mins < 90) return `${Math.round(mins)} min later`;
    if (mins < 60 * 36) return `${Math.round(mins / 60)} h later`;
    return `${Math.round(mins / 1440)} days later`;
  }

  /** Keyboard focus on a list item traces it on the map, like hovering. */
  peek(id: string | null) { if (this.scene && !this.selected()) this.scene.matches = id ? new Set([id]) : new Set(); }

  selectFirst() {
    const m = this.matchList()[0]; if (!m) { this.caption.set('Nothing found.'); return; }
    this.open(m, undefined);
    setTimeout(() => this.drawerEl()?.nativeElement.focus(), 0);
  }

  setHealth(on: boolean) {
    this.health.set(on);
    this.caption.set(on ? 'Health view: each module shows the percent of its hand-offs that are automatic. Only automatic and not-built lines keep their colour.' : 'Flow view: each module shows its number of hand-offs.');
  }

  toggleType(t: LineType) {
    const s = new Set(this.hidden()); const was = s.has(t);
    was ? s.delete(t) : s.add(t); this.hidden.set(s);
    this.caption.set(`${LINE_STYLE[t].label} ${was ? 'shown' : 'hidden'}.`);
  }

  toggle(k: 'autoRotate' | 'reduceMotion' | 'solids') {
    const sig = this[k]; sig.set(!sig());
    if (k === 'reduceMotion') { writePrefs({ ...readPrefs(), reduceMotion: sig() }); if (sig()) this.setPlaying(false); }
    const words = { autoRotate: 'Turning by itself', reduceMotion: 'Reduce motion', solids: 'Wireframe solids' }[k];
    this.caption.set(`${words} ${sig() ? 'on' : 'off'}.`);
  }

  setSpeed(v: number) { this.speed.set(v); }

  setRail(open: boolean) {
    this.railOpen.set(open); writePrefs({ ...readPrefs(), railOpen: open });
    this.caption.set(open ? 'Summary panel shown.' : 'Summary panel hidden.');
  }

  reset() {
    this.scene?.resetView(); this.query.set(''); this.close(false);
    this.caption.set('View reset.');
  }
}

function order(t: LiveType) { return ['gap', 'human', 'auto', 'read'].indexOf(t); }
function readPrefs(): Prefs { try { return JSON.parse(localStorage.getItem(STORE) || '{}'); } catch { return {}; } }
function writePrefs(p: Prefs) { try { localStorage.setItem(STORE, JSON.stringify(p)); } catch { /* storage full or blocked */ } }
function loadSora() {
  if (document.getElementById('font-sora')) return;
  const l = document.createElement('link');
  l.id = 'font-sora'; l.rel = 'stylesheet';
  l.href = 'https://fonts.googleapis.com/css2?family=Sora:wght@600;700&display=swap';
  document.head.appendChild(l);
}

/** True when the browser can draw WebGL; without it the page shows the flat map instead. */
export function webglAvailable(): boolean {
  try { const c = document.createElement('canvas'); return !!(c.getContext('webgl2') || c.getContext('webgl')); } catch { return false; }
}
