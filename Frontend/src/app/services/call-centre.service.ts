import { Injectable, inject } from '@angular/core';
import { HttpClient, HttpParams } from '@angular/common/http';
import { Observable } from 'rxjs';
import { environment } from '../../environments/environment';
import { SoftphoneService } from './softphone.service';

/** Filters chosen in the Call Centre's left rail; every tab reads them. */
export interface CallCentreFilters { company?: string | null; province?: string | null; agentId?: number | null; }

export const CC_COMPANIES = ['PMT', 'ACM', 'PHT', 'SBT', 'LIA'];
export const CC_PROVINCES = ['KwaZulu-Natal', 'Gauteng', 'Eastern Cape', 'Western Cape', 'Free State', 'Limpopo', 'North West', 'Northern Cape', 'Mpumalanga'];
export const CC_STATUSES = ['Lead', 'Contacted', 'Interested', 'Customer', 'NotInterested', 'DoNotCall'];
export const CC_STATUS_LABEL: Record<string, string> = {
  Lead: 'Lead', Contacted: 'Contacted', Interested: 'Interested', Customer: 'Customer', NotInterested: 'Not interested', DoNotCall: 'Do not call',
};

export interface CcMe {
  userId: number; name: string; isAgent: boolean; isSupervisor: boolean; isAdmin: boolean;
  companies: string[]; provinces: string[]; target: number; extensions: string[];
}
export interface CcAgent {
  userId: number; name: string; email?: string; clockLinked: boolean; companies: string[]; provinces: string[];
  target: number; isSupervisor: boolean; isActive: boolean; erpRepCode?: string | null; extensions: string[];
}
export interface CcCandidate { userId: number; name: string; email?: string; department?: string | null; }
export interface CcSettings { slowWindowDays: number; slowCoverMonths: number; lateAfter?: string | null; }

export interface CcFollowUp {
  id: number; clientId?: number | null; clientName?: string | null; phone?: string | null; agentUserId?: number; agentName?: string;
  dueAt: string; note?: string | null; done?: boolean; doneAt?: string | null; source?: string; callRecordId?: number | null; overdue: boolean;
}
export interface CcRecentCall {
  id: number; start: string; direction: string; outside?: string | null; talkSec: number; hasRecording: boolean;
  clientId?: number | null; clientName?: string | null; summary?: string | null; mood?: string | null; followUp: boolean;
}
export interface CcMyDay {
  userId: number; name: string; isAgent: boolean; target: number; salesMonth: number; salesToday: number;
  callsToday: number; outboundToday: number; inboundToday: number; missedToday: number; talkSecondsToday: number;
  emailsToday?: number | null; whatsappUnread: number; whatsappUnassigned: number; overdueCount: number;
  followUpsDue: CcFollowUp[];
  hotLeads: { id: number; name: string; phone?: string; mobile?: string; town?: string; province?: string; lastContactAt?: string | null }[];
  pipeline: { status: string; n: number }[];
  recentCalls: CcRecentCall[];
}
export interface CcTeamRow {
  userId: number; name: string; extensions: string[]; companies: string[]; isSupervisor: boolean; target: number; sales: number;
  calls: number; outbound: number; talkSeconds: number; missed: number; emails: number; leadsAdded: number; conversions: number;
  clockLinked: boolean; clockIn?: string | null; late: boolean; onLeave: boolean; leaveType?: string | null;
}
export interface CcTeam {
  month: string; agents: CcTeamRow[];
  provinceGrid: { province: string; company: string; privateSales: number }[];
  split: { company: string; government: number; private: number }[];
  privateTotal: number; linkedPrivate: number; unlinkedPrivate: number; pendingCodes: number;
}

export interface CcCode { id: number; company: string; erpCode: string; status: string; creditFrom?: string | null; }
export interface CcClient {
  id: number; name: string; contactPerson?: string | null; phone?: string | null; mobile?: string | null; email?: string | null; whatsApp?: string | null;
  province?: string | null; town?: string | null; company?: string | null; type?: string | null; ownerUserId: number; ownerName?: string;
  status: string; source?: string | null; notes?: string | null; createdAt: string; lastContactAt?: string | null; codes: CcCode[];
  salesThisMonth?: number; openFollowUps?: number; nextFollowUp?: string | null;
}
export interface CcClientDetail { client: CcClient; ownerName?: string; codes: CcCode[]; salesThisMonth: number; salesThisYear: number; }
export type CcClientInput = Partial<Omit<CcClient, 'id' | 'codes' | 'createdAt' | 'ownerName' | 'ownerUserId'>> & { name: string; ownerUserId?: number | null };
export interface CcTimelineItem {
  kind: string; at: string; text?: string | null; by?: string | null;
  callId?: number; direction?: string; status?: string; talkSec?: number; extension?: string; hasRecording?: boolean;
  summary?: string | null; mood?: string | null; followUp?: boolean; tags?: string | null;
  company?: string; number?: string; net?: number; lines?: number; conversationId?: number; type?: string;
}
export interface CcPendingCode {
  id: number; clientId: number; clientName: string; company: string; erpCode: string; createdAt: string; requestedBy?: string;
  erpName?: string | null; last12Months: number;
}
export interface CcErpSuggestion { clientId: number; clientName: string; company: string; erpCode: string; erpName?: string; net90: number; why: string; }

export interface CcCall {
  id: number; start: string; direction: string; outside?: string | null; extension?: string; agentUserId: number; agentName?: string;
  clientId?: number | null; clientName?: string | null; talkSec: number; answered: boolean; missed: boolean; hasRecording: boolean;
  summary?: string | null; mood?: string | null; tags?: string | null; followUp: boolean;
}
export interface CcCalls { from: string; to: string; total: number; answered: number; missed: number; talkSeconds: number; calls: CcCall[]; }
export interface CcEmailDaily { connectedAgents: number; agents: number; days: { day: string; sent: number }[]; }
export interface CcEmailRecent {
  connected: boolean; message?: string; mailbox?: string;
  emails: { uid: number; date: string; subject: string; fromName?: string; fromEmail?: string; to: string[]; isRead: boolean; hasAttachments: boolean; clientId?: number | null; clientName?: string | null }[];
}

export interface CcCatalogueItem {
  company: string; itemCode: string; description: string; uom?: string; qtyAvailable: number; typicalPrice?: number | null;
  isSlow: boolean; coverMonths?: number | null; soldWindow: number; govSoldWindow: number; privateSoldWindow: number; lastSold?: string | null;
  imageId?: number | null; imageCount: number; note?: string | null; stockValueAtCost?: number | null;
}
export interface CcCatalogue {
  total: number; slowCount: number; page: number; pageSize: number; windowDays: number; coverMonths: number; stockAsAt?: string | null;
  items: CcCatalogueItem[];
}

export interface CcAttendanceAgent {
  userId: number; name: string; state: 'in' | 'late' | 'absent' | 'leave' | 'not-yet' | 'not-linked';
  clockIn?: string | null; clockOut?: string | null; leaveType?: string | null; presentDays: number; lateDays: number; workdays: number;
  days: { date: string; in?: string | null; out?: string | null; late: boolean }[];
}
export interface CcLeave { leaveRequestId: number; userId: number; name: string; leaveType: string; startDate: string; endDate: string; daysRequested: number; status: string; }
export interface CcAttendance {
  month: string; lateAfter: string;
  counts: { in: number; late: number; absent: number; leave: number; notYet: number; notLinked: number };
  agents: CcAttendanceAgent[]; leave: CcLeave[];
}

export interface CcTraining {
  id: number; title: string; category?: string | null; company?: string | null; kind: string; url?: string | null; fileName?: string | null;
  description?: string | null; required: boolean; createdAt: string; hasFile: boolean; completedByMe: boolean; completedCount: number; agentCount: number;
}
export interface CcArticle { id: number; title: string; category?: string | null; company?: string | null; body: string; tags?: string | null; updatedAt: string; updatedByName?: string | null; }

export interface WaStatus { configured: boolean; canSend: boolean; missing: string[]; webhookPath: string; conversations: number; }
export interface WaConversation {
  id: number; customerNumber: string; customerName?: string | null; clientId?: number | null; clientName?: string | null;
  assignedUserId?: number | null; assignedName?: string | null; lastMessageAt?: string | null; lastPreview?: string | null;
  unreadCount: number; status: string; windowOpen: boolean;
}
export interface WaMessage {
  id: number; direction: 'in' | 'out'; type: string; body?: string | null; mediaMime?: string | null; mediaFileName?: string | null;
  hasMedia: boolean; status: string; error?: string | null; sentByName?: string | null; at: string;
}
export interface WaThread {
  conversation: { id: number; customerNumber: string; customerName?: string | null; clientId?: number | null; assignedUserId?: number | null;
                  status: string; windowOpen: boolean; windowEndsAt?: string | null; canReply: boolean };
  messages: WaMessage[];
}
export interface WaTemplate { name: string; language: string; status: string; bodyText?: string | null; paramCount: number; }

function params(obj: Record<string, unknown>): HttpParams {
  let p = new HttpParams();
  for (const [k, v] of Object.entries(obj)) if (v !== null && v !== undefined && v !== '') p = p.set(k, String(v));
  return p;
}

@Injectable({ providedIn: 'root' })
export class CallCentreService {
  private http = inject(HttpClient);
  private base = `${environment.apiUrl}/call-centre`;
  private wa = `${environment.apiUrl}/whatsapp`;

  // People and settings
  me(): Observable<CcMe> { return this.http.get<CcMe>(`${this.base}/me`); }
  agents(): Observable<CcAgent[]> { return this.http.get<CcAgent[]>(`${this.base}/agents`); }
  candidates(): Observable<CcCandidate[]> { return this.http.get<CcCandidate[]>(`${this.base}/agents/candidates`); }
  saveAgent(userId: number, body: { companies: string[]; provinces: string[]; target: number; isSupervisor: boolean; erpRepCode?: string | null }) {
    return this.http.put(`${this.base}/agents/${userId}`, body);
  }
  removeAgent(userId: number) { return this.http.delete(`${this.base}/agents/${userId}`); }
  settings(): Observable<CcSettings> { return this.http.get<CcSettings>(`${this.base}/settings`); }
  saveSettings(s: CcSettings) { return this.http.put(`${this.base}/settings`, s); }

  // Dashboards
  myDay(agentId?: number | null): Observable<CcMyDay> { return this.http.get<CcMyDay>(`${this.base}/my-day`, { params: params({ agentId }) }); }
  team(f: CallCentreFilters, month?: string): Observable<CcTeam> {
    return this.http.get<CcTeam>(`${this.base}/team`, { params: params({ company: f.company, province: f.province, month }) });
  }

  // Clients
  clients(f: CallCentreFilters & { q?: string; status?: string }): Observable<CcClient[]> {
    return this.http.get<CcClient[]>(`${this.base}/clients`, { params: params({ ...f }) });
  }
  client(id: number): Observable<CcClientDetail> { return this.http.get<CcClientDetail>(`${this.base}/clients/${id}`); }
  createClient(c: CcClientInput): Observable<{ id: number }> { return this.http.post<{ id: number }>(`${this.base}/clients`, c); }
  updateClient(id: number, c: CcClientInput) { return this.http.put(`${this.base}/clients/${id}`, c); }
  addNote(id: number, text: string) { return this.http.post(`${this.base}/clients/${id}/notes`, { text }); }
  reassign(id: number, agentUserId: number) { return this.http.post(`${this.base}/clients/${id}/reassign`, { agentUserId }); }
  timeline(id: number): Observable<CcTimelineItem[]> { return this.http.get<CcTimelineItem[]>(`${this.base}/clients/${id}/timeline`); }
  addCode(id: number, company: string | null, erpCode: string): Observable<{ id: number; status: string }> {
    return this.http.post<{ id: number; status: string }>(`${this.base}/clients/${id}/codes`, { company, erpCode });
  }
  removeCode(id: number, codeId: number) { return this.http.delete(`${this.base}/clients/${id}/codes/${codeId}`); }
  pendingCodes(): Observable<CcPendingCode[]> { return this.http.get<CcPendingCode[]>(`${this.base}/clients/codes/pending`); }
  decideCode(codeId: number, approve: boolean) { return this.http.post(`${this.base}/clients/codes/${codeId}/${approve ? 'approve' : 'reject'}`, {}); }
  erpSuggestions(agentId?: number | null): Observable<CcErpSuggestion[]> {
    return this.http.get<CcErpSuggestion[]>(`${this.base}/clients/erp-suggestions`, { params: params({ agentId }) });
  }
  importClients(file: File, ownerUserId?: number | null): Observable<{ added: number; skipped: number; skippedNames: string[] }> {
    const fd = new FormData(); fd.append('file', file); if (ownerUserId) fd.append('ownerUserId', String(ownerUserId));
    return this.http.post<{ added: number; skipped: number; skippedNames: string[] }>(`${this.base}/clients/import`, fd);
  }

  // Follow-ups
  followUps(q: { due?: string; agentId?: number | null; clientId?: number | null; done?: boolean }): Observable<CcFollowUp[]> {
    return this.http.get<CcFollowUp[]>(`${this.base}/follow-ups`, { params: params(q) });
  }
  addFollowUp(b: { clientId?: number | null; dueAt: string; note?: string; agentUserId?: number | null }) { return this.http.post(`${this.base}/follow-ups`, b); }
  updateFollowUp(id: number, b: { dueAt?: string; note?: string; done?: boolean }) { return this.http.put(`${this.base}/follow-ups/${id}`, b); }
  deleteFollowUp(id: number) { return this.http.delete(`${this.base}/follow-ups/${id}`); }

  // Calls and email
  calls(q: { agentId?: number | null; from?: string; to?: string; direction?: string; q?: string; missedOnly?: boolean }): Observable<CcCalls> {
    return this.http.get<CcCalls>(`${this.base}/calls`, { params: params(q) });
  }
  recording(callId: number): Observable<Blob> { return this.http.get(`${this.base}/calls/${callId}/recording`, { responseType: 'blob' }); }
  emailsDaily(agentId?: number | null, days = 30): Observable<CcEmailDaily> {
    return this.http.get<CcEmailDaily>(`${this.base}/emails/daily`, { params: params({ agentId, days }) });
  }
  emailsRecent(folder: 'sent' | 'inbox', agentId?: number | null): Observable<CcEmailRecent> {
    return this.http.get<CcEmailRecent>(`${this.base}/emails/recent`, { params: params({ folder, agentId }) });
  }

  // Catalogue
  catalogue(q: { company?: string | null; q?: string; slowOnly?: boolean; page?: number; pageSize?: number }): Observable<CcCatalogue> {
    return this.http.get<CcCatalogue>(`${this.base}/catalogue`, { params: params(q) });
  }
  imageUrl(id: number): string { return `${this.base}/catalogue/images/${id}`; }
  itemImages(code: string): Observable<{ id: number; company?: string; isMain: boolean; uploadedAt: string }[]> {
    return this.http.get<{ id: number; company?: string; isMain: boolean; uploadedAt: string }[]>(`${this.base}/catalogue/${encodeURIComponent(code)}/images`);
  }
  uploadImage(code: string, file: File, company?: string | null) {
    const fd = new FormData(); fd.append('file', file); if (company) fd.append('company', company);
    return this.http.post(`${this.base}/catalogue/${encodeURIComponent(code)}/images`, fd);
  }
  setMainImage(id: number) { return this.http.post(`${this.base}/catalogue/images/${id}/main`, {}); }
  deleteImage(id: number) { return this.http.delete(`${this.base}/catalogue/images/${id}`); }
  saveItemNote(code: string, note: string) { return this.http.put(`${this.base}/catalogue/${encodeURIComponent(code)}/note`, { note }); }

  // Attendance and leave
  attendance(month?: string, agentId?: number | null): Observable<CcAttendance> {
    return this.http.get<CcAttendance>(`${this.base}/attendance`, { params: params({ month, agentId }) });
  }

  // Training and knowledge base
  training(f: { category?: string; company?: string | null }): Observable<CcTraining[]> {
    return this.http.get<CcTraining[]>(`${this.base}/training`, { params: params(f) });
  }
  addTraining(fd: FormData): Observable<{ id: number }> { return this.http.post<{ id: number }>(`${this.base}/training`, fd); }
  deleteTraining(id: number) { return this.http.delete(`${this.base}/training/${id}`); }
  trainingFile(id: number): Observable<Blob> { return this.http.get(`${this.base}/training/${id}/file`, { responseType: 'blob' }); }
  completeTraining(id: number, done: boolean) { return this.http.post(`${this.base}/training/${id}/complete`, {}, { params: params({ done }) }); }
  articles(f: { q?: string; category?: string; company?: string | null }): Observable<CcArticle[]> {
    return this.http.get<CcArticle[]>(`${this.base}/kb`, { params: params(f) });
  }
  saveArticle(a: { id?: number; title: string; category?: string | null; company?: string | null; body: string; tags?: string | null }): Observable<{ id: number }> {
    return a.id ? this.http.put<{ id: number }>(`${this.base}/kb/${a.id}`, a) : this.http.post<{ id: number }>(`${this.base}/kb`, a);
  }
  deleteArticle(id: number) { return this.http.delete(`${this.base}/kb/${id}`); }

  // WhatsApp
  waStatus(): Observable<WaStatus> { return this.http.get<WaStatus>(`${this.wa}/status`); }
  waConversations(filter: string, q?: string, closed = false): Observable<{ unassigned: number; conversations: WaConversation[] }> {
    return this.http.get<{ unassigned: number; conversations: WaConversation[] }>(`${this.wa}/conversations`, { params: params({ filter, q, closed }) });
  }
  waThread(id: number): Observable<WaThread> { return this.http.get<WaThread>(`${this.wa}/conversations/${id}/messages`); }
  waMedia(messageId: number): Observable<Blob> { return this.http.get(`${this.wa}/media/${messageId}`, { responseType: 'blob' }); }
  waClaim(id: number) { return this.http.post(`${this.wa}/conversations/${id}/claim`, {}); }
  waAssign(id: number, userId: number | null) { return this.http.post(`${this.wa}/conversations/${id}/assign`, { userId }); }
  waLink(id: number, clientId: number | null) { return this.http.post(`${this.wa}/conversations/${id}/link`, { clientId }); }
  waSetStatus(id: number, status: 'open' | 'closed') { return this.http.post(`${this.wa}/conversations/${id}/status`, { status }); }
  waSend(id: number, text: string) { return this.http.post(`${this.wa}/conversations/${id}/send`, { text }); }
  waTemplate(id: number, name: string, language: string, params: string[]) { return this.http.post(`${this.wa}/conversations/${id}/template`, { name, language, params }); }
  waStart(clientId: number, name: string, language: string, params: string[]): Observable<{ conversationId: number }> {
    return this.http.post<{ conversationId: number }>(`${this.wa}/start`, { clientId, name, language, params });
  }
  waTemplates(): Observable<WaTemplate[]> { return this.http.get<WaTemplate[]>(`${this.wa}/templates`); }
}

/** "R 12 345" — whole rands, South African spacing. */
export function rands(v: number | null | undefined): string {
  if (v === null || v === undefined) return '—';
  return 'R ' + Math.round(v).toLocaleString('en-ZA').replace(/,/g, ' ');
}
/** 3725 → "1h 02m", 95 → "1m 35s". */
export function talk(sec: number | null | undefined): string {
  const s = Math.max(0, Math.round(sec ?? 0));
  if (s >= 3600) return `${Math.floor(s / 3600)}h ${String(Math.floor((s % 3600) / 60)).padStart(2, '0')}m`;
  return `${Math.floor(s / 60)}m ${String(s % 60).padStart(2, '0')}s`;
}
/** Server error text for snackbars. */
export function errText(e: any, fallback = 'Something went wrong.'): string {
  return e?.error?.message || (typeof e?.error === 'string' ? e.error : null) || fallback;
}

/**
 * Calls a number for an agent: through the browser phone when it is switched on, otherwise click-to-call
 * (the agent's desk phone rings first, then the UCM dials the number).
 */
@Injectable({ providedIn: 'root' })
export class CcDialer {
  private http = inject(HttpClient);
  private phone = inject(SoftphoneService);

  dial(number: string | null | undefined): Observable<string> {
    return new Observable<string>(sub => {
      const n = (number ?? '').trim();
      if (!n) { sub.error({ error: { message: 'No number to call.' } }); return; }
      if (this.phone.ready() && this.phone.dial(n)) { sub.next('Calling ' + n + ' on the browser phone…'); sub.complete(); return; }
      const s = this.http.post<{ message: string }>(`${environment.apiUrl}/pbx/dial`, { to: n })
        .subscribe({ next: r => { sub.next(r.message); sub.complete(); }, error: e => sub.error(e) });
      return () => s.unsubscribe();
    });
  }
}
