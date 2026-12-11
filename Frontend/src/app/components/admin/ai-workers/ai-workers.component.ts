import { Component, OnDestroy, OnInit, computed, inject, signal } from '@angular/core';
import { DatePipe, DecimalPipe, NgTemplateOutlet } from '@angular/common';
import { FormsModule } from '@angular/forms';
import { ActivatedRoute } from '@angular/router';
import { MatButtonModule } from '@angular/material/button';
import { MatIconModule } from '@angular/material/icon';
import { MatFormFieldModule } from '@angular/material/form-field';
import { MatInputModule } from '@angular/material/input';
import { MatSelectModule } from '@angular/material/select';
import { MatSlideToggleModule } from '@angular/material/slide-toggle';
import { MatTooltipModule } from '@angular/material/tooltip';
import { MatProgressSpinnerModule } from '@angular/material/progress-spinner';
import { Subscription, interval } from 'rxjs';
import { ConfirmService } from '../../../ui/confirm.service';
import { ToastService } from '../../../ui/toast.service';
import { SkeletonRowsComponent } from '../../../ui/skeleton-rows/skeleton-rows.component';
import { EmptyStateComponent } from '../../../ui/empty-state/empty-state.component';
import { AiInsightsAdminComponent } from './ai-insights-admin.component';
import { AiAutomationsAdminComponent } from './ai-automations-admin.component';
import { AI_KEY_UNCHANGED, AiJob, AiJobSummary, AiModel, AiModelSave, AiProbe, AiQueueStatus, AiTaskRow, AiWorkersService } from '../../../services/ai-workers.service';

type Tab = 'models' | 'tasks' | 'workers' | 'insights' | 'jobs';

const PROVIDER_LABEL: Record<string, string> = { ollama: 'Ollama', 'llama-server': 'llama.cpp server / LM Studio', openai: 'OpenAI-compatible API', claude: 'Claude (Anthropic)' };
const PROVIDER_HINT: Record<string, string> = {
  ollama: 'URL of the PC running Ollama, e.g. http://192.168.10.60:11434. Model id as "ollama list" shows it.',
  'llama-server': 'URL of llama-server / LM Studio, e.g. http://192.168.10.60:8090. Model id can be anything the server accepts.',
  openai: 'Any OpenAI-compatible endpoint (vLLM, Groq, OpenAI). Paste the API key below.',
  claude: 'Uses the Claude key from Integrations. Only the model id is needed, e.g. claude-sonnet-4-5.'
};

/**
 * Admin settings → AI models & tasks.
 * Models: every language model the intranet can talk to (server Gemma, Claude, the overnight Qwen box…), with a
 * working window and a live test. Tasks: which named model does which kind of work, and whether it waits for the
 * night window. Jobs: the queue — what ran, what's waiting, what failed, and the answers.
 */
@Component({
  selector: 'app-ai-workers',
  standalone: true,
  imports: [AiInsightsAdminComponent, AiAutomationsAdminComponent, DatePipe, DecimalPipe, NgTemplateOutlet, FormsModule, MatButtonModule, MatIconModule, MatFormFieldModule, MatInputModule, MatSelectModule,
    MatSlideToggleModule, MatTooltipModule, MatProgressSpinnerModule, SkeletonRowsComponent, EmptyStateComponent],
  template: `
    <div class="aw">
      <div class="aw-intro">
        <mat-icon aria-hidden="true">psychology</mat-icon>
        <div>
          <strong>Welly can use more than one brain.</strong> Add each model here by name, give it a working window if it is a slow
          machine, then assign tasks to it. Anything marked "overnight" is queued and runs when that model's window opens; you get
          a notification and the result shows under <em>Overnight findings</em> on Home.
          @if (status(); as s) {
            <div class="aw-live">
              <span class="pill" [class.on]="s.running > 0"><mat-icon>{{ s.running ? 'autorenew' : 'bedtime' }}</mat-icon>{{ s.running ? ('Working on: ' + (s.runningTitle || 'a job')) : 'Idle' }}</span>
              <span class="pill">{{ s.queued }} queued</span>
              <span class="pill ok">{{ s.doneToday }} done today</span>
              @if (s.failedToday) { <span class="pill bad">{{ s.failedToday }} failed today</span> }
              <span class="pill muted">Server time {{ s.nowLocal | date:'HH:mm' }}</span>
            </div>
          }
        </div>
        <button mat-stroked-button type="button" (click)="reload()" [disabled]="loading()"><mat-icon>refresh</mat-icon> Refresh</button>
      </div>

      <nav class="aw-tabs" role="tablist">
        <button type="button" role="tab" [class.on]="tab() === 'models'" (click)="tab.set('models')"><mat-icon>memory</mat-icon> Models <span class="n">{{ models().length }}</span></button>
        <button type="button" role="tab" [class.on]="tab() === 'tasks'" (click)="tab.set('tasks')"><mat-icon>assignment_ind</mat-icon> Tasks <span class="n">{{ tasks().length }}</span></button>
        <button type="button" role="tab" [class.on]="tab() === 'workers'" (click)="tab.set('workers')"><mat-icon>precision_manufacturing</mat-icon> AI workers</button>
        <button type="button" role="tab" [class.on]="tab() === 'insights'" (click)="tab.set('insights')"><mat-icon>auto_awesome</mat-icon> AI insights</button>
        <button type="button" role="tab" [class.on]="tab() === 'jobs'" (click)="tab.set('jobs'); loadJobs()"><mat-icon>history</mat-icon> Jobs @if (status()?.queued) { <span class="n">{{ status()!.queued }}</span> }</button>
      </nav>

      @if (loading()) { <app-skeleton-rows [rows]="4"></app-skeleton-rows> }

      <!-- ───────────── Models ───────────── -->
      @if (!loading() && tab() === 'models') {
        <div class="aw-list">
          @for (m of models(); track m.id) {
            <section class="card" [class.open]="editId() === m.id" [class.off]="!m.isEnabled" [class.ok]="m.lastCheckOk === true" [class.bad]="m.lastCheckOk === false">
              <header class="head" (click)="edit(m)" role="button" tabindex="0" (keydown.enter)="edit(m)">
                <span class="tile"><mat-icon>{{ icon(m.provider) }}</mat-icon></span>
                <div class="title">
                  <h3>{{ m.name }} @if (m.isBuiltIn) { <small class="tag">built-in</small> } @if (!m.isEnabled) { <small class="tag off">disabled</small> }</h3>
                  <p>{{ label(m.provider) }} · <code>{{ m.modelId }}</code>@if (m.baseUrl) { · {{ m.baseUrl }} }</p>
                  <p class="meta">
                    Roles: {{ m.roles }}
                    @if (m.window) { · Window {{ m.window }} <b [class.good]="m.inWindow">{{ m.inWindow ? '(open now)' : '(closed)' }}</b> } @else { · Any time }
                    · Timeout {{ m.timeoutSeconds }}s
                    @if (m.lastTokensPerSecond) { · {{ m.lastTokensPerSecond | number:'1.0-1' }} tok/s }
                  </p>
                </div>
                <div class="status">
                  @if (m.lastCheckOk === true) { <span class="chip ok"><mat-icon>check_circle</mat-icon> Online</span> }
                  @else if (m.lastCheckOk === false) { <span class="chip bad" [matTooltip]="m.lastCheckMessage || ''"><mat-icon>error</mat-icon> Offline</span> }
                  @else { <span class="chip none"><mat-icon>radio_button_unchecked</mat-icon> Not tested</span> }
                  @if (m.lastCheckedAt) { <small>Checked {{ m.lastCheckedAt | date:'dd MMM HH:mm' }}@if (m.lastLatencyMs != null) { · {{ m.lastLatencyMs }} ms }</small> }
                </div>
                <button mat-stroked-button type="button" (click)="$event.stopPropagation(); test(m)" [disabled]="busy() === 'test:' + m.id">
                  @if (busy() === 'test:' + m.id) { <mat-spinner diameter="16"></mat-spinner> } @else { <mat-icon>network_check</mat-icon> } Test
                </button>
                <mat-icon class="chev">{{ editId() === m.id ? 'expand_less' : 'expand_more' }}</mat-icon>
              </header>
              @if (m.lastCheckMessage && editId() !== m.id) { <div class="probe" [class.ok]="m.lastCheckOk" [class.bad]="m.lastCheckOk === false">{{ m.lastCheckMessage }}</div> }
              @if (editId() === m.id) { <ng-container *ngTemplateOutlet="formTpl; context: { $implicit: m }"></ng-container> }
            </section>
          }
          @if (editId() === 0) {
            <section class="card open new"><ng-container *ngTemplateOutlet="formTpl; context: { $implicit: null }"></ng-container></section>
          } @else {
            <button mat-flat-button color="primary" class="add" type="button" (click)="edit(null)"><mat-icon>add</mat-icon> Add a model</button>
          }
        </div>
      }

      <ng-template #formTpl let-m>
        <div class="body">
          <h4>{{ m ? 'Edit ' + m.name : 'New model' }}</h4>
          <div class="fields">
            <mat-form-field appearance="outline" subscriptSizing="dynamic">
              <mat-label>Name (what Welly calls it)</mat-label>
              <input matInput [(ngModel)]="draft.name" placeholder="Qwen Night Worker" [disabled]="!!m?.isBuiltIn" />
            </mat-form-field>
            <mat-form-field appearance="outline" subscriptSizing="dynamic">
              <mat-label>Provider</mat-label>
              <mat-select [(ngModel)]="draft.provider" [disabled]="!!m?.isBuiltIn">
                @for (p of providers(); track p) { <mat-option [value]="p">{{ label(p) }}</mat-option> }
              </mat-select>
              <mat-hint>{{ hint(draft.provider) }}</mat-hint>
            </mat-form-field>
            @if (draft.provider !== 'claude') {
              <mat-form-field appearance="outline" subscriptSizing="dynamic" class="wide">
                <mat-label>Server URL</mat-label>
                <input matInput [(ngModel)]="draft.baseUrl" placeholder="http://192.168.10.60:11434" spellcheck="false" />
                <button matSuffix mat-icon-button type="button" matTooltip="Ask the server which models it has" (click)="discover()" [disabled]="busy() === 'discover'"><mat-icon>travel_explore</mat-icon></button>
              </mat-form-field>
            }
            <mat-form-field appearance="outline" subscriptSizing="dynamic" class="wide">
              <mat-label>Model id</mat-label>
              @if (found().length) {
                <mat-select [(ngModel)]="draft.modelId">
                  @for (f of found(); track f) { <mat-option [value]="f">{{ f }}</mat-option> }
                  @if (draft.modelId && !found().includes(draft.modelId)) { <mat-option [value]="draft.modelId">{{ draft.modelId }}</mat-option> }
                </mat-select>
              } @else {
                <input matInput [(ngModel)]="draft.modelId" placeholder="qwen2.5:14b-instruct-q4_K_M" spellcheck="false" />
              }
              @if (discoverMsg()) { <mat-hint>{{ discoverMsg() }}</mat-hint> }
            </mat-form-field>
            @if (draft.provider !== 'claude') {
              <mat-form-field appearance="outline" subscriptSizing="dynamic">
                <mat-label>API key (optional)</mat-label>
                <input matInput [(ngModel)]="draft.apiKey" type="password" autocomplete="off" (focus)="draft.apiKey === UNCHANGED ? draft.apiKey = '' : null" />
                <mat-hint>{{ m?.hasApiKey ? 'A key is stored — type to replace, leave blank to keep' : 'Only if the server was started with --api-key' }}</mat-hint>
              </mat-form-field>
            }
            <mat-form-field appearance="outline" subscriptSizing="dynamic">
              <mat-label>Roles</mat-label>
              <mat-select [(ngModel)]="roleList" multiple>
                <mat-option value="worker">worker — background jobs & flows</mat-option>
                <mat-option value="chat">chat — live Welly conversations</mat-option>
                <mat-option value="extract">extract — document reading</mat-option>
              </mat-select>
            </mat-form-field>
            <mat-form-field appearance="outline" subscriptSizing="dynamic">
              <mat-label>Working window (server local time)</mat-label>
              <input matInput [(ngModel)]="draft.window" placeholder="00:00-06:00" />
              <mat-hint>Blank = any time. Overnight jobs wait for this window; live chat ignores it.</mat-hint>
            </mat-form-field>
            <mat-form-field appearance="outline" subscriptSizing="dynamic">
              <mat-label>Timeout (seconds)</mat-label>
              <input matInput type="number" [(ngModel)]="draft.timeoutSeconds" min="30" max="3600" />
              <mat-hint>CPU-only boxes need 600+ for long reports</mat-hint>
            </mat-form-field>
            <mat-form-field appearance="outline" subscriptSizing="dynamic">
              <mat-label>Context tokens</mat-label>
              <input matInput type="number" [(ngModel)]="draft.contextTokens" min="1024" />
            </mat-form-field>
            <mat-form-field appearance="outline" subscriptSizing="dynamic">
              <mat-label>Max answer tokens</mat-label>
              <input matInput type="number" [(ngModel)]="draft.maxOutputTokens" min="128" />
            </mat-form-field>
            <mat-form-field appearance="outline" subscriptSizing="dynamic">
              <mat-label>Parallel requests</mat-label>
              <input matInput type="number" [(ngModel)]="draft.maxParallel" min="1" max="8" />
            </mat-form-field>
            <mat-form-field appearance="outline" subscriptSizing="dynamic" class="wide">
              <mat-label>Notes</mat-label>
              <input matInput [(ngModel)]="draft.notes" placeholder="i5 12th gen, 16 GB, in the server room — ask Stefan before rebooting" />
            </mat-form-field>
            <mat-slide-toggle [(ngModel)]="draft.isEnabled">Enabled</mat-slide-toggle>
          </div>
          @if (probe(); as p) {
            <div class="probe" [class.ok]="p.ok" [class.bad]="!p.ok"><mat-icon>{{ p.ok ? 'check_circle' : 'error' }}</mat-icon> {{ p.message }}
              @if (p.latencyMs != null) { <small>{{ p.latencyMs }} ms</small> }</div>
          }
          <div class="actions">
            <button mat-flat-button color="primary" type="button" (click)="save(m)" [disabled]="busy() === 'save'">
              @if (busy() === 'save') { <mat-spinner diameter="16"></mat-spinner> } Save
            </button>
            <button mat-stroked-button type="button" (click)="cancelEdit()">Cancel</button>
            <span class="spacer"></span>
            @if (m && !m.isBuiltIn) { <button mat-button color="warn" type="button" (click)="remove(m)"><mat-icon>delete</mat-icon> Delete</button> }
          </div>
        </div>
      </ng-template>

      <!-- ───────────── Tasks ───────────── -->
      @if (!loading() && tab() === 'tasks') {
        <div class="aw-tasks">
          @for (g of taskGroups(); track g.name) {
            <h4 class="grp">{{ g.name }}</h4>
            <div class="trow th"><span>Task</span><span>Model</span><span>Fallback</span><span>Overnight</span><span>On</span><span>Last 7 days</span></div>
            @for (t of g.rows; track t.key) {
              <div class="trow" [class.off]="!t.isEnabled">
                <div class="tt"><b>{{ t.title }}</b><small>{{ t.description }}</small></div>
                <mat-form-field appearance="outline" subscriptSizing="dynamic">
                  <mat-select [ngModel]="t.modelId" (ngModelChange)="t.modelId = $event; assign(t)">
                    <mat-option [value]="null"><em>Default ({{ t.defaultRole }} role)</em></mat-option>
                    @for (m of models(); track m.id) { <mat-option [value]="m.id" [disabled]="!m.isEnabled">{{ m.name }}@if (m.window) { · {{ m.window }} }</mat-option> }
                  </mat-select>
                </mat-form-field>
                <mat-form-field appearance="outline" subscriptSizing="dynamic">
                  <mat-select [ngModel]="t.fallbackModelId" (ngModelChange)="t.fallbackModelId = $event; assign(t)">
                    <mat-option [value]="null"><em>None</em></mat-option>
                    @for (m of models(); track m.id) { <mat-option [value]="m.id" [disabled]="!m.isEnabled || m.id === t.modelId">{{ m.name }}</mat-option> }
                  </mat-select>
                </mat-form-field>
                <mat-slide-toggle [ngModel]="t.runOvernight" (ngModelChange)="t.runOvernight = $event; assign(t)" [disabled]="!t.overnightable" [matTooltip]="t.overnightable ? 'Queue for the working window of the model instead of running now' : 'This task has to answer immediately'"></mat-slide-toggle>
                <mat-slide-toggle [ngModel]="t.isEnabled" (ngModelChange)="t.isEnabled = $event; assign(t)"></mat-slide-toggle>
                <div class="stats">
                  <span class="ok">{{ t.done7d }} done</span>@if (t.failed7d) { <span class="bad">{{ t.failed7d }} failed</span> }@if (t.queued) { <span>{{ t.queued }} queued</span> }
                  @if (t.lastRunAt) { <small>last {{ t.lastRunAt | date:'dd MMM HH:mm' }}</small> }
                </div>
              </div>
            }
          }
        </div>
      }

      <!-- ───────────── AI insights (flows + Home widgets, off by default) ───────────── -->
      @if (!loading() && tab() === 'workers') { <app-ai-automations-admin (openTasks)="tab.set('tasks')"></app-ai-automations-admin> }
      @if (!loading() && tab() === 'insights') { <app-ai-insights-admin (openTasks)="tab.set('tasks')"></app-ai-insights-admin> }

      <!-- ───────────── Jobs ───────────── -->
      @if (!loading() && tab() === 'jobs') {
        <div class="aw-jobs">
          <div class="jfilter">
            @for (s of ['', 'queued', 'running', 'done', 'failed']; track s) {
              <button type="button" class="pill" [class.on]="jobStatus() === s" (click)="jobStatus.set(s); loadJobs()">{{ s || 'All' }}</button>
            }
            <span class="spacer"></span>
            @if (status(); as st) {
              @for (w of st.workers; track w.id) {
                <span class="pill" [class.ok]="w.online" [class.bad]="w.online === false" [matTooltip]="w.lastCheckMessage || ''">
                  <mat-icon>{{ w.online ? 'cloud_done' : w.online === false ? 'cloud_off' : 'cloud_queue' }}</mat-icon>{{ w.name }}
                  @if (w.window) { · {{ w.inWindow ? 'window open' : ('opens in ' + (w.windowOpensIn || '?')) }} }
                  @if (w.queuedFor) { · {{ w.queuedFor }} waiting }
                </span>
              }
            }
          </div>
          @if (jobsLoading()) { <app-skeleton-rows [rows]="4"></app-skeleton-rows> }
          @for (j of jobs(); track j.id) {
            <section class="job" [class.open]="openJob()?.id === j.id" [attr.data-status]="j.status">
              <header (click)="toggleJob(j)" role="button" tabindex="0" (keydown.enter)="toggleJob(j)">
                <span class="dot"></span>
                <div class="jt">
                  <b>#{{ j.id }} {{ j.title }}</b>
                  <small>{{ j.taskKey }} · {{ j.source }}@if (j.department) { · {{ j.department }} }@if (j.requestedByName) { · by {{ j.requestedByName }} }
                    · {{ (j.finishedAt || j.createdAt) | date:'dd MMM HH:mm' }}@if (j.ranOnModelName) { · {{ j.ranOnModelName }} }@if (j.durationMs) { · {{ j.durationMs / 1000 | number:'1.0-0' }}s }</small>
                  @if (j.summary) { <p>{{ j.summary }}</p> } @if (j.error) { <p class="err">{{ j.error }}</p> }
                </div>
                <span class="chip" [class.ok]="j.status === 'done'" [class.bad]="j.status === 'failed'" [class.run]="j.status === 'running'">{{ j.status }}@if (j.status === 'queued' && j.when === 'overnight') { · overnight }</span>
                <div class="jacts" (click)="$event.stopPropagation()">
                  @if (j.status === 'queued' || j.status === 'failed') { <button mat-icon-button matTooltip="Run now" (click)="runNow(j)"><mat-icon>play_arrow</mat-icon></button> }
                  @if (j.status === 'queued') { <button mat-icon-button matTooltip="Cancel" (click)="cancelJob(j)"><mat-icon>close</mat-icon></button> }
                </div>
              </header>
              @if (openJob()?.id === j.id) {
                <div class="jbody">
                  @if (openJob(); as d) {
                    @if (d.resultText) { <h5>Answer</h5><pre class="res">{{ d.resultText }}</pre> }
                    @if (d.resultJson) { <h5>Structured result</h5><pre class="res">{{ pretty(d.resultJson) }}</pre> }
                    <details><summary>Instructions given to the model</summary><pre>{{ d.prompt }}</pre>@if (d.inputJson) { <pre>{{ pretty(d.inputJson) }}</pre> }</details>
                    <small class="muted">Attempts {{ d.attempts }} · Tokens out {{ d.completionTokens ?? '—' }}</small>
                  }
                </div>
              }
            </section>
          } @empty {
            @if (!jobsLoading()) { <app-empty-state compact icon="bedtime" title="No jobs yet" message="Queue one from the 'Ask Welly tonight' widget on Home, a flow's 'Queue for AI' step, or just tell Welly 'tonight, …'."></app-empty-state> }
          }
        </div>
      }
    </div>
  `,
  styles: [`
    .aw { display:flex; flex-direction:column; gap:16px; }
    .aw-intro { display:flex; gap:12px; align-items:flex-start; padding:12px 14px; border-radius:12px; background: color-mix(in srgb, var(--color-primary) 7%, transparent); border:1px solid color-mix(in srgb, var(--color-primary) 25%, transparent); font-size:var(--text-sm); color:var(--color-text-2);
      > mat-icon { color: var(--color-primary); } > div { flex:1; } strong { color: var(--color-text); } }
    .aw-live { display:flex; flex-wrap:wrap; gap:6px; margin-top:8px; }
    .pill { display:inline-flex; align-items:center; gap:4px; padding:3px 10px; border-radius:999px; font-size:var(--text-xs); font-weight:600; background: color-mix(in srgb, var(--color-text) 7%, transparent); color: var(--color-text-2); border:0; font-family:inherit; cursor:default;
      mat-icon { font-size:15px; width:15px; height:15px; }
      &.on { background: color-mix(in srgb, var(--color-primary) 14%, transparent); color: var(--color-primary); }
      &.ok { background: color-mix(in srgb, var(--color-success) 14%, transparent); color: var(--color-success); }
      &.bad { background: color-mix(in srgb, var(--color-danger) 12%, transparent); color: var(--color-danger); }
      &.muted { opacity:.7; } }
    .aw-tabs { display:flex; gap:4px; border-bottom:1px solid var(--color-line);
      button { display:inline-flex; align-items:center; gap:6px; padding:10px 14px; border:0; background:none; font:inherit; font-weight:600; color:var(--color-text-2); cursor:pointer; border-bottom:2px solid transparent; margin-bottom:-1px;
        &.on { color:var(--color-primary); border-bottom-color:var(--color-primary); }
        mat-icon { font-size:18px; width:18px; height:18px; }
        .n { font-size:var(--text-xs); background: color-mix(in srgb, var(--color-text) 8%, transparent); border-radius:999px; padding:1px 7px; } } }
    .aw-list { display:flex; flex-direction:column; gap:10px; }
    .card { border:1px solid var(--color-line); border-radius:14px; background: var(--color-surface); overflow:hidden; &.open { box-shadow: 0 6px 24px rgba(0,0,0,.08); } &.off { opacity:.65; } &.new { padding-top:4px; } }
    .head { display:grid; grid-template-columns: auto 1fr auto auto auto; gap:14px; align-items:center; padding:14px 16px; cursor:pointer; user-select:none; &:hover { background: color-mix(in srgb, var(--color-text) 3%, transparent); } }
    .tile { width:42px; height:42px; border-radius:12px; display:grid; place-items:center; background: color-mix(in srgb, var(--color-primary) 10%, transparent); color: var(--color-primary);
      .ok & { background: color-mix(in srgb, var(--color-success) 12%, transparent); color: var(--color-success); }
      .bad & { background: color-mix(in srgb, var(--color-danger) 12%, transparent); color: var(--color-danger); } }
    .title { min-width:0; h3 { margin:0; font-size:var(--text-md); font-weight:700; display:flex; gap:6px; align-items:center; } p { margin:2px 0 0; font-size:var(--text-sm); color: var(--color-text-2); overflow:hidden; text-overflow:ellipsis; white-space:nowrap; } .meta { font-size:var(--text-xs); color:var(--color-text-3); b { font-weight:600; &.good { color:var(--color-success); } } } code { font-size:.9em; } }
    .tag { font-size:10px; font-weight:700; text-transform:uppercase; letter-spacing:.04em; padding:1px 6px; border-radius:6px; background: color-mix(in srgb, var(--color-primary) 12%, transparent); color:var(--color-primary); &.off { background: color-mix(in srgb, var(--color-text) 10%, transparent); color:var(--color-text-2); } }
    .status { display:flex; flex-direction:column; align-items:flex-end; gap:3px; small { color: var(--color-text-3); font-size:var(--text-xs); white-space:nowrap; } }
    .chip { display:inline-flex; align-items:center; gap:4px; padding:3px 10px 3px 6px; border-radius:999px; font-size:var(--text-xs); font-weight:600; text-transform:capitalize;
      mat-icon { font-size:16px; width:16px; height:16px; }
      &.ok { background: color-mix(in srgb, var(--color-success) 14%, transparent); color: var(--color-success); }
      &.bad { background: color-mix(in srgb, var(--color-danger) 12%, transparent); color: var(--color-danger); }
      &.run { background: color-mix(in srgb, var(--color-primary) 14%, transparent); color: var(--color-primary); }
      &.none { background: color-mix(in srgb, var(--color-text) 7%, transparent); color: var(--color-text-2); } }
    .chev { color: var(--color-text-3); }
    .probe { margin:0 16px 12px; display:flex; align-items:center; gap:8px; padding:8px 12px; border-radius:10px; font-size:var(--text-sm); background: color-mix(in srgb, var(--color-text) 5%, transparent); color:var(--color-text-2);
      mat-icon { font-size:18px; width:18px; height:18px; } small { margin-left:auto; color:var(--color-text-3); }
      &.ok { background: color-mix(in srgb, var(--color-success) 10%, transparent); color: var(--color-success); }
      &.bad { background: color-mix(in srgb, var(--color-danger) 10%, transparent); color: var(--color-danger); } }
    .body { padding: 4px 16px 16px; border-top:1px solid var(--color-line); h4 { margin:12px 0 4px; font-size:var(--text-sm); color:var(--color-text-2); } .probe { margin:12px 0 0; } }
    .fields { display:grid; grid-template-columns: repeat(auto-fill, minmax(260px, 1fr)); gap:12px 16px; padding-top:10px; align-items:start; mat-form-field { width:100%; } .wide { grid-column: span 2; } }
    .actions { display:flex; gap:8px; align-items:center; margin-top:14px; .spacer { flex:1; } mat-spinner { display:inline-block; margin-right:6px; } }
    .add { align-self:flex-start; }
    .aw-tasks { display:flex; flex-direction:column; gap:6px; .grp { margin:14px 0 2px; font-size:var(--text-sm); text-transform:uppercase; letter-spacing:.05em; color:var(--color-text-3); } }
    .trow { display:grid; grid-template-columns: minmax(220px, 1.6fr) 1fr 1fr 80px 50px minmax(150px, .9fr); gap:10px; align-items:center; padding:8px 12px; border:1px solid var(--color-line); border-radius:12px; background:var(--color-surface);
      &.th { border:0; background:none; padding:0 12px; font-size:var(--text-xs); color:var(--color-text-3); font-weight:600; } &.off { opacity:.6; }
      mat-form-field { width:100%; } .tt { display:grid; gap:2px; b { font-size:var(--text-sm); } small { font-size:var(--text-xs); color:var(--color-text-3); } }
      .stats { display:flex; flex-wrap:wrap; gap:6px; font-size:var(--text-xs); .ok { color:var(--color-success); } .bad { color:var(--color-danger); } small { color:var(--color-text-3); width:100%; } } }
    .aw-jobs { display:flex; flex-direction:column; gap:8px; }
    .jfilter { display:flex; flex-wrap:wrap; gap:6px; align-items:center; .pill { cursor:pointer; &.on { background:var(--color-primary); color:#fff; } } .spacer { flex:1; } }
    .job { border:1px solid var(--color-line); border-radius:12px; background:var(--color-surface); overflow:hidden;
      header { display:flex; gap:12px; align-items:flex-start; padding:10px 14px; cursor:pointer; &:hover { background: color-mix(in srgb, var(--color-text) 3%, transparent); } }
      .dot { width:10px; height:10px; border-radius:50%; margin-top:6px; flex:none; background:var(--color-text-3); }
      &[data-status=done] .dot { background:var(--color-success); } &[data-status=failed] .dot { background:var(--color-danger); } &[data-status=running] .dot { background:var(--color-primary); animation:pulse 1.2s infinite; } &[data-status=queued] .dot { background:var(--color-warn, #d08a00); }
      .jt { flex:1; min-width:0; b { font-size:var(--text-sm); } small { display:block; font-size:var(--text-xs); color:var(--color-text-3); } p { margin:4px 0 0; font-size:var(--text-sm); color:var(--color-text-2); &.err { color:var(--color-danger); } } }
      .jacts { display:flex; }
      .jbody { border-top:1px solid var(--color-line); padding:10px 14px 14px; h5 { margin:8px 0 4px; font-size:var(--text-xs); text-transform:uppercase; color:var(--color-text-3); }
        pre { white-space:pre-wrap; word-break:break-word; font-size:var(--text-sm); margin:0; font-family: inherit; &.res { background: color-mix(in srgb, var(--color-text) 4%, transparent); padding:10px 12px; border-radius:10px; } }
        details { margin-top:10px; font-size:var(--text-sm); summary { cursor:pointer; color:var(--color-text-2); } pre { font-family: ui-monospace, monospace; font-size:var(--text-xs); margin-top:6px; color:var(--color-text-2); } }
        .muted { display:block; margin-top:8px; color:var(--color-text-3); font-size:var(--text-xs); } } }
    @keyframes pulse { 0%,100% { opacity:1; } 50% { opacity:.35; } }
    @media (max-width: 900px) { .head { grid-template-columns: auto 1fr auto; } .status, .head > button { display:none; } .trow { grid-template-columns: 1fr 1fr; } .trow.th { display:none; } .fields .wide { grid-column: span 1; } }
  `]
})
export class AiWorkersComponent implements OnInit, OnDestroy {
  private readonly api = inject(AiWorkersService);
  private readonly toast = inject(ToastService);
  private readonly confirm = inject(ConfirmService);
  private readonly route = inject(ActivatedRoute);
  readonly UNCHANGED = AI_KEY_UNCHANGED;

  readonly tab = signal<Tab>('models');
  readonly loading = signal(true);
  readonly busy = signal<string | null>(null);
  readonly models = signal<AiModel[]>([]);
  readonly providers = signal<string[]>(['ollama', 'llama-server', 'openai', 'claude']);
  readonly tasks = signal<AiTaskRow[]>([]);
  readonly status = signal<AiQueueStatus | null>(null);
  readonly editId = signal<number | null>(null);   // null = closed, 0 = new
  readonly probe = signal<AiProbe | null>(null);
  readonly found = signal<string[]>([]);
  readonly discoverMsg = signal<string | null>(null);
  readonly jobs = signal<AiJobSummary[]>([]);
  readonly jobsLoading = signal(false);
  readonly jobStatus = signal('');
  readonly openJob = signal<AiJob | null>(null);
  draft: AiModelSave = this.blank();
  roleList: string[] = ['worker'];
  private poll?: Subscription;

  readonly taskGroups = computed(() => {
    const groups: { name: string; rows: AiTaskRow[] }[] = [];
    for (const t of this.tasks()) { let g = groups.find(x => x.name === t.group); if (!g) groups.push(g = { name: t.group, rows: [] }); g.rows.push(t); }
    return groups;
  });

  ngOnInit(): void {
    this.reload();
    const jobId = Number(this.route.snapshot.queryParamMap.get('job'));
    if (jobId) { this.tab.set('jobs'); this.loadJobs(); this.api.job(jobId).subscribe({ next: j => this.openJob.set(j), error: () => {} }); }
    this.poll = interval(30000).subscribe(() => this.api.status().subscribe({ next: s => this.status.set(s), error: () => {} }));
  }
  ngOnDestroy(): void { this.poll?.unsubscribe(); }

  reload(): void {
    this.loading.set(true);
    this.api.models().subscribe({
      next: r => { this.models.set(r.models); this.providers.set(r.providers); this.loading.set(false); },
      error: e => { this.loading.set(false); this.toast.error(e?.error?.message || 'Could not load AI models'); }
    });
    this.api.tasks().subscribe({ next: t => this.tasks.set(t), error: () => {} });
    this.api.status().subscribe({ next: s => this.status.set(s), error: () => {} });
    if (this.tab() === 'jobs') this.loadJobs();
  }

  label(p: string): string { return PROVIDER_LABEL[p] || p; }
  hint(p: string): string { return PROVIDER_HINT[p] || ''; }
  icon(p: string): string { return p === 'claude' ? 'auto_awesome' : p === 'openai' ? 'cloud' : 'dns'; }
  pretty(json: string): string { try { return JSON.stringify(JSON.parse(json), null, 2); } catch { return json; } }

  private blank(): AiModelSave {
    return { name: '', provider: 'ollama', baseUrl: '', modelId: '', apiKey: '', roles: 'worker', window: '00:00-06:00', maxParallel: 1, contextTokens: 8192, maxOutputTokens: 2048, timeoutSeconds: 600, isEnabled: true, notes: '' };
  }

  edit(m: AiModel | null): void {
    if (m && this.editId() === m.id) { this.cancelEdit(); return; }
    this.probe.set(null); this.found.set([]); this.discoverMsg.set(null);
    if (!m) { this.draft = this.blank(); this.roleList = ['worker']; this.editId.set(0); return; }
    this.draft = { name: m.name, provider: m.provider, baseUrl: m.baseUrl, modelId: m.modelId, apiKey: m.hasApiKey ? AI_KEY_UNCHANGED : '', roles: m.roles, window: m.window ?? '',
      maxParallel: m.maxParallel, contextTokens: m.contextTokens, maxOutputTokens: m.maxOutputTokens, timeoutSeconds: m.timeoutSeconds, isEnabled: m.isEnabled, notes: m.notes ?? '' };
    this.roleList = m.roles.split(',').map(x => x.trim()).filter(Boolean);
    this.editId.set(m.id);
  }
  cancelEdit(): void { this.editId.set(null); this.probe.set(null); }

  discover(): void {
    this.busy.set('discover'); this.discoverMsg.set(null);
    this.api.discover({ provider: this.draft.provider, baseUrl: this.draft.baseUrl, modelId: this.draft.modelId, apiKey: this.draft.apiKey }).subscribe({
      next: r => {
        this.busy.set(null); this.found.set(r.availableModels ?? []);
        this.discoverMsg.set(r.ok ? `${r.availableModels?.length ?? 0} model(s) on that server${r.latencyMs != null ? ` · ${r.latencyMs} ms` : ''}` : r.message);
        if (r.ok && r.availableModels?.length && !this.draft.modelId) this.draft.modelId = r.availableModels[0];
      },
      error: e => { this.busy.set(null); this.discoverMsg.set(e?.error?.message || 'Could not reach the server'); }
    });
  }

  save(m: AiModel | null): void {
    const body: AiModelSave = { ...this.draft, roles: this.roleList.join(',') || 'worker', window: this.draft.window?.trim() || null, apiKey: this.draft.apiKey === '' && m?.hasApiKey ? AI_KEY_UNCHANGED : this.draft.apiKey };
    this.busy.set('save');
    (m ? this.api.updateModel(m.id, body) : this.api.createModel(body)).subscribe({
      next: saved => {
        this.busy.set(null);
        this.models.update(list => m ? list.map(x => x.id === saved.id ? saved : x) : [...list, saved]);
        this.editId.set(null);
        this.toast.done(`${saved.name} saved`);
        if (!m) this.test(saved);
        this.api.tasks().subscribe({ next: t => this.tasks.set(t), error: () => {} });
      },
      error: e => { this.busy.set(null); this.toast.error(e?.error?.message || 'Could not save the model'); }
    });
  }

  test(m: AiModel): void {
    this.busy.set('test:' + m.id);
    this.api.testModel(m.id, true).subscribe({
      next: r => {
        this.busy.set(null); this.probe.set(r);
        if (r.model) this.models.update(list => list.map(x => x.id === r.model!.id ? r.model! : x));
        r.ok ? this.toast.done(`${m.name}: ${r.message}`) : this.toast.error(`${m.name}: ${r.message}`);
      },
      error: e => { this.busy.set(null); this.toast.error(e?.error?.message || 'Test failed'); }
    });
  }

  async remove(m: AiModel): Promise<void> {
    if (!(await this.confirm.ask({ title: `Delete ${m.name}?`, message: 'Tasks assigned to it fall back to the default model. Past job results are kept.', confirmText: 'Delete', danger: true }))) return;
    this.api.deleteModel(m.id).subscribe({
      next: () => { this.models.update(l => l.filter(x => x.id !== m.id)); this.editId.set(null); this.toast.done(`${m.name} deleted`); },
      error: e => this.toast.error(e?.error?.message || 'Could not delete')
    });
  }

  assign(t: AiTaskRow): void {
    this.api.assign(t.key, { modelId: t.modelId, fallbackModelId: t.fallbackModelId, runOvernight: t.runOvernight, isEnabled: t.isEnabled }).subscribe({
      next: () => this.toast.done(`${t.title} → ${this.models().find(m => m.id === t.modelId)?.name || 'default model'}`),
      error: e => this.toast.error(e?.error?.message || 'Could not save the assignment')
    });
  }

  loadJobs(): void {
    this.jobsLoading.set(true);
    this.api.jobs({ status: this.jobStatus() || undefined, take: 100 }).subscribe({
      next: j => { this.jobs.set(j); this.jobsLoading.set(false); },
      error: () => this.jobsLoading.set(false)
    });
  }
  toggleJob(j: AiJobSummary): void {
    if (this.openJob()?.id === j.id) { this.openJob.set(null); return; }
    this.api.job(j.id).subscribe({ next: d => this.openJob.set(d), error: () => this.toast.error('Could not open the job') });
  }
  runNow(j: AiJobSummary): void {
    this.api.runNow(j.id).subscribe({ next: () => { this.toast.done(`#${j.id} started`); setTimeout(() => this.loadJobs(), 800); }, error: e => this.toast.error(e?.error?.message || 'Could not start') });
  }
  cancelJob(j: AiJobSummary): void {
    this.api.cancel(j.id).subscribe({ next: () => { this.toast.done(`#${j.id} cancelled`); this.loadJobs(); }, error: e => this.toast.error(e?.error?.message || 'Could not cancel') });
  }
}
