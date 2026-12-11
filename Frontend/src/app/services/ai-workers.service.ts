import { Injectable, inject } from '@angular/core';
import { HttpClient, HttpParams } from '@angular/common/http';
import { Observable } from 'rxjs';
import { environment } from '../../environments/environment';

/** Sentinel the API treats as "keep the stored API key". */
export const AI_KEY_UNCHANGED = '••••••••';

export interface AiModel {
  id: number; name: string; provider: string; baseUrl: string; modelId: string; hasApiKey: boolean; roles: string; window: string | null;
  maxParallel: number; contextTokens: number; maxOutputTokens: number; timeoutSeconds: number; isEnabled: boolean; isBuiltIn: boolean; notes: string | null;
  lastCheckedAt: string | null; lastCheckOk: boolean | null; lastCheckMessage: string | null; lastLatencyMs: number | null; lastTokensPerSecond: number | null;
  inWindow: boolean; updatedAt: string; updatedBy: string | null;
}
export interface AiModelSave {
  name: string; provider: string; baseUrl: string; modelId: string; apiKey?: string | null; roles: string; window?: string | null;
  maxParallel: number; contextTokens: number; maxOutputTokens: number; timeoutSeconds: number; isEnabled: boolean; notes?: string | null;
}
export interface AiProbe { ok: boolean; message: string; latencyMs?: number | null; tokensPerSecond?: number | null; availableModels?: string[] | null; model?: AiModel }

export interface AiTaskRow {
  key: string; title: string; description: string; group: string; defaultRole: string; overnightable: boolean; flowId: number | null;
  modelId: number | null; fallbackModelId: number | null; runOvernight: boolean; isEnabled: boolean;
  done7d: number; failed7d: number; queued: number; lastRunAt: string | null;
}

export interface AiJobSummary {
  id: number; taskKey: string; title: string; status: 'queued' | 'running' | 'done' | 'failed' | 'cancelled'; when: string; priority: number;
  summary: string | null; error: string | null; ranOnModelName: string | null; source: string; department: string | null; requestedByName: string | null;
  createdAt: string; startedAt: string | null; finishedAt: string | null; durationMs: number | null; completionTokens: number | null; acknowledged: boolean;
  entityType: string | null; entityKey: string | null; flowRunId: number | null;
}
export interface AiJob extends AiJobSummary { prompt: string; systemPrompt: string | null; inputJson: string | null; resultText: string | null; resultJson: string | null; attempts: number }

export interface AiWorkerStatus {
  id: number; name: string; provider: string; modelId: string; window: string | null; enabled: boolean; inWindow: boolean; online: boolean | null;
  lastCheckMessage: string | null; lastCheckedAt: string | null; tokensPerSecond: number | null; queuedFor: number; windowOpensIn: string | null;
}
export interface AiQueueStatus {
  queued: number; running: number; doneToday: number; failedToday: number; runningJobId: number | null; runningTitle: string | null; runningSince: string | null;
  workers: AiWorkerStatus[]; nowLocal: string;
}
export interface AiEnqueue { taskKey?: string; title?: string; prompt: string; when: 'now' | 'overnight'; priority?: number; modelId?: number | null; department?: string | null; source?: string }
export interface AiEnqueued { id: number; status: string; when: string; model: string | null; window: string | null; willRun: string }

/** AI models, task assignments and the background job queue (api/ai). */
@Injectable({ providedIn: 'root' })
export class AiWorkersService {
  private readonly http = inject(HttpClient);
  private readonly api = `${environment.apiUrl}/ai`;

  models(): Observable<{ models: AiModel[]; providers: string[]; nowLocal: string }> { return this.http.get<{ models: AiModel[]; providers: string[]; nowLocal: string }>(`${this.api}/models`); }
  createModel(s: AiModelSave): Observable<AiModel> { return this.http.post<AiModel>(`${this.api}/models`, s); }
  updateModel(id: number, s: AiModelSave): Observable<AiModel> { return this.http.put<AiModel>(`${this.api}/models/${id}`, s); }
  deleteModel(id: number): Observable<void> { return this.http.delete<void>(`${this.api}/models/${id}`); }
  testModel(id: number, full = true): Observable<AiProbe> { return this.http.post<AiProbe>(`${this.api}/models/${id}/test?full=${full}`, {}); }
  discover(s: Partial<AiModelSave>): Observable<AiProbe> { return this.http.post<AiProbe>(`${this.api}/models/discover`, s); }

  tasks(): Observable<AiTaskRow[]> { return this.http.get<AiTaskRow[]>(`${this.api}/tasks`); }
  assign(key: string, d: { modelId: number | null; fallbackModelId: number | null; runOvernight: boolean; isEnabled: boolean }): Observable<unknown> {
    return this.http.put(`${this.api}/tasks/${encodeURIComponent(key)}`, d);
  }

  enqueue(d: AiEnqueue): Observable<AiEnqueued> { return this.http.post<AiEnqueued>(`${this.api}/jobs`, d); }
  jobs(q: { status?: string; department?: string; taskKey?: string; mine?: boolean; take?: number; since?: string } = {}): Observable<AiJobSummary[]> {
    let p = new HttpParams();
    for (const [k, v] of Object.entries(q)) if (v !== undefined && v !== null && v !== '') p = p.set(k, String(v));
    return this.http.get<AiJobSummary[]>(`${this.api}/jobs`, { params: p });
  }
  job(id: number): Observable<AiJob> { return this.http.get<AiJob>(`${this.api}/jobs/${id}`); }
  ack(id: number): Observable<void> { return this.http.post<void>(`${this.api}/jobs/${id}/ack`, {}); }
  cancel(id: number): Observable<void> { return this.http.post<void>(`${this.api}/jobs/${id}/cancel`, {}); }
  runNow(id: number): Observable<unknown> { return this.http.post(`${this.api}/jobs/${id}/run`, {}); }
  status(): Observable<AiQueueStatus> { return this.http.get<AiQueueStatus>(`${this.api}/status`); }
}
