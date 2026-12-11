import { Injectable, inject } from '@angular/core';
import { HttpClient } from '@angular/common/http';
import { Observable } from 'rxjs';
import { environment } from '../../../environments/environment';

export interface ShadowSubject { userId: number; name: string; role: string; title?: string | null; dept?: string | null; on: boolean; note?: string | null; lastEventAt?: string | null; events: number; }
/** Welly's verdict on a grouped task (Analyse). */
export interface ShadowWelly { isWorkflow?: boolean; taskName?: string; workflow?: string; module?: string; description?: string; reason?: string; keepSteps?: number[]; confidence?: number; seen?: number; seenBy?: string[]; duplicateOf?: number; analyzedAt?: string; }
export interface ShadowSegment { id: number; title: string; category: string; module?: string | null; userName?: string | null; stepCount: number; startedAt: string; endedAt: string; status: string; recordedTaskId?: number | null; welly?: ShadowWelly | null; }
export interface ShadowAnalysis { running: boolean; total: number; done: number; suggested: number; skipped: number; merged: number; error?: string | null; startedBy?: string | null; startedAt?: string | null; finishedAt?: string | null; }
export interface ShadowStep { kind: string; label: string; url?: string; target?: Record<string, string>; }
export interface ShadowOverview {
  watching: number; events: number; ungrouped: number; newSegments: number; madeTasks: number; suggested?: number; skipped?: number; oldestEvent?: string | null;
  categories: { key: string; label: string; count: number }[];
}

@Injectable({ providedIn: 'root' })
export class ShadowService {
  private http = inject(HttpClient);
  private base = `${environment.apiUrl}/welly/shadow`;

  overview(): Observable<ShadowOverview> { return this.http.get<ShadowOverview>(`${this.base}/overview`); }
  subjects(): Observable<ShadowSubject[]> { return this.http.get<ShadowSubject[]>(`${this.base}/subjects`); }
  setSubject(userId: number, enabled: boolean, note?: string): Observable<unknown> { return this.http.put(`${this.base}/subjects/${userId}`, { enabled, note }); }
  categorize(): Observable<{ created: number }> { return this.http.post<{ created: number }>(`${this.base}/categorize`, {}); }
  segments(opts?: { status?: string; category?: string }): Observable<ShadowSegment[]> {
    const params: Record<string, string> = {};
    if (opts?.status) params['status'] = opts.status; if (opts?.category) params['category'] = opts.category;
    return this.http.get<ShadowSegment[]>(`${this.base}/segments`, { params });
  }
  analyze(): Observable<ShadowAnalysis> { return this.http.post<ShadowAnalysis>(`${this.base}/analyze`, {}); }
  analysis(): Observable<ShadowAnalysis> { return this.http.get<ShadowAnalysis>(`${this.base}/analyze`); }
  segment(id: number): Observable<{ id: number; title: string; category: string; steps: ShadowStep[]; userName?: string; stepCount: number; startedAt: string; endedAt: string; status: string; recordedTaskId?: number; welly?: ShadowWelly | null }> {
    return this.http.get<any>(`${this.base}/segments/${id}`);
  }
  patch(id: number, body: { title?: string; category?: string; status?: string }): Observable<ShadowSegment> { return this.http.put<ShadowSegment>(`${this.base}/segments/${id}`, body); }
  makeTask(id: number, body?: { title?: string; description?: string; visibility?: string; steps?: unknown[] }): Observable<{ recordedTaskId: number; name: string }> {
    return this.http.post<{ recordedTaskId: number; name: string }>(`${this.base}/segments/${id}/make-task`, body ?? {});
  }
}
