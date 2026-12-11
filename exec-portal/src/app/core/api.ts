import { HttpClient, HttpParams } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import { environment } from '../../environments/environment';

/** "Acme Ltd, Bolt Co + 3 more": who a pack pays. People ask about the supplier, not the batch number. */
export function suppliersLabel(names?: (string | null | undefined)[] | null, show = 2): string {
  const seen = new Set<string>(), s: string[] = [];
  for (const n of names ?? []) { const t = (n ?? '').trim(), k = t.toLowerCase(); if (t && !seen.has(k)) { seen.add(k); s.push(t); } }
  if (!s.length) return '';
  return s.slice(0, show).join(', ') + (s.length > show ? ` + ${s.length - show} more` : '');
}
/** Supplier label from a pack's payment lines, biggest payment first. */
export function linesSuppliersLabel(lines?: { supplierName?: string | null; amount?: number | null }[] | null, show = 2): string {
  return suppliersLabel([...(lines ?? [])].sort((a, b) => (b.amount ?? 0) - (a.amount ?? 0)).map(l => l.supplierName), show);
}
export interface InboxRow {
  id: number; batchNumber: string; companyCode: string; companyName: string; paymentType: string; paymentTypeTitle: string;
  batchDate: string; status: string; statusTitle: string; totalAmount: number; notes?: string; items: number; pendingItems: number;
  preparedByName: string; accountantName?: string; accountantComment?: string; waitingSince?: string; role: 'accountant' | 'director'; blocked?: string;
  /** Distinct suppliers on the pack, biggest payment first. */
  suppliers?: string[];
}
export interface Doc { id: number; docType: string; title?: string; docTypeTitle?: string; isNotApplicable?: boolean; naReason?: string; originalFileName?: string; fileName: string; contentType?: string; size?: number; version?: number; }
export interface Item {
  id: number; supplierName: string; invoiceNumbers?: string; description?: string; amount: number; bankName?: string; accountNumber?: string; accountHolder?: string; paymentReference?: string;
  isUrgent?: boolean; paymentModeTitle?: string; payoutMethod?: 'EFT' | 'EWallet' | null; decisionStatus: 'Pending' | 'Approved' | 'Queried' | 'Rejected' | 'SentBack'; decisionComment?: string;
  complianceTitle?: string | null;
  /** Accountant's call per payment (applied when they approve): SentBack payments return to the preparer. */
  accountantDecision?: 'Approved' | 'SentBack' | null; accountantDecisionComment?: string | null;
  /** Director's query and the preparer / accountant's answer. */
  queryQuestion?: string | null; queryAskedByName?: string | null; queryAskedAt?: string | null; queryResponse?: string | null; queryRespondedByName?: string | null; queryRespondedAt?: string | null; queriedFromBatchNumber?: string | null;
  resubmittedAsBatchNumber?: string | null;
  required: { key: string; title: string; filled: boolean }[]; documents: Doc[];
}
export interface Batch {
  id: number; batchNumber: string; companyCode: string; companyName: string; paymentType?: string; paymentTypeTitle: string; batchDate: string; status: string; statusTitle: string; notes?: string;
  totalAmount: number; approvedAmount: number; preparedByName: string; submittedAt?: string; checksStatus?: string;
  accountantName?: string; accountantApprovedAt?: string; accountantComment?: string; directorName?: string; directorSignedAt?: string; lockedAt?: string; returnReason?: string;
  requestedDirectorNames?: string; items: Item[]; batchDocuments: Doc[];
  events: { id: number; at: string; userName: string; action: string; comment?: string }[];
  can: { accountant: boolean; direct: boolean; sign: boolean; directorConflict?: string | null; reopenClosed?: boolean };
}
export interface Executive {
  awaitingForMe: number; awaitingAmount: number; nextPayDay: string; paidThisMonth: number; awaitingPopAmount: number; signedLast30: number; signedLast30Amount: number;
  awaiting: { id: number; batchNumber: string; companyName: string; paymentTypeTitle: string; totalAmount: number; items: number; forMe: boolean; waitingDays: number; suppliers?: { supplierName: string; amount: number }[]; supplierNames?: string[] }[];
  pipeline: { status: string; title: string; count: number; amount: number }[];
  schedule: { date: string; count: number; amount: number; paid: number; loaded: number }[];
  paidByMonth: { label: string; total: number }[];
  topSuppliers: { supplier: string; amount: number; payments: number }[];
  perCompany: { code: string; name: string; awaitingDirector: number; awaitingDirectorCount: number; onSchedule: number; paidThisMonth: number; awaitingPop: number }[];
}
export interface PayLine { id: number; supplierName: string; amount: number; invoiceNumbers?: string; description?: string; bankName?: string; accountNumber?: string; paymentReference?: string; paidAt?: string; hasPop?: boolean; popDocId?: number | null; }
export interface PayBatch {
  id: number; batchNumber: string; companyName: string; paymentTypeTitle: string; status: string; statusTitle: string; scheduledPayDate: string; overdue: boolean;
  directorName?: string; directorSignedAt?: string; paidAt?: string; bankExportedAt?: string | null; approvedAmount: number; approvedItems: number; popDone: number; popMissing: number; openPrepayments?: number; items: PayLine[];
  /** What this user may do on the pack (the server checks every action again). */
  can?: { bankFile: boolean; markLoaded: boolean; markPaid: boolean; uploadPop: boolean; close: boolean; reopenClosed?: boolean; reschedule: boolean };
}
export interface IpDoc { id: number; docType: string; title: string; originalFileName?: string; uploadedAt: string; uploadedByName?: string; }
/** A pack still being prepared or approved — read-only for Treasury. stage: 0 preparing, 1 accountant, 2 director. */
export interface IpBatch {
  id: number; batchNumber: string; companyName: string; paymentTypeTitle: string; status: string; statusTitle: string; stage: 0 | 1 | 2; sentBack: boolean;
  preparedByName?: string | null; accountantName?: string | null; returnReason?: string | null; requestedApproverNames?: string | null; requestedDirectorNames?: string | null;
  amount: number; itemCount: number; documentCount: number; expectedPayDate: string; batchDocuments: IpDoc[];
  items: { id: number; supplierName: string; amount: number; invoiceNumbers?: string | null; documents: IpDoc[] }[];
}
export interface PaySchedule {
  nextPayDay: string; totals: { toLoad: number; toLoadCount: number; loaded: number; loadedCount: number; awaitingPop: number; awaitingPopCount: number; overdue: number; inProgress?: number; inProgressCount?: number; closed?: number; closedCount?: number };
  batches: PayBatch[]; inProgress?: IpBatch[]; me?: { bank: boolean; clerk: boolean };
}
/** A payment the director queried: Open = needs an answer; WithDirector = answered and back with the director. */
export interface QueryRow {
  itemId: number; batchId: number; batchNumber: string; companyName: string; supplierName: string; invoiceNumbers?: string; amount: number;
  question: string; askedBy?: string; askedAt?: string; answer?: string | null; answeredBy?: string | null; answeredAt?: string | null; fromBatch?: string | null; state: 'Open' | 'Answered' | 'WithDirector';
}
export interface HistoryBatch {
  id: number; batchNumber: string; companyName: string; paymentTypeTitle: string; status: string; statusTitle: string; directorName?: string; paidAt?: string; closedAt?: string;
  amount: number; items: number; popDone: number; popMissing: number; lines: PayLine[];
}
export interface History { count: number; total: number; popMissing: number; companies: { code: string; name: string }[]; batches: HistoryBatch[]; }
export interface Meta { me: { isAdmin: boolean; clerk: boolean; accountant: boolean; director: boolean; bank: boolean; hasSignature: boolean } }

@Injectable({ providedIn: 'root' })
export class Api {
  private http = inject(HttpClient);
  readonly base = environment.apiBase.replace(/\/$/, '');
  private cr = `${this.base}/api/finance/creditors`;

  login(email: string, password: string) { return this.http.post<any>(`${this.base}/api/exec/auth/login`, { email, password }); }
  verify(challenge: string, code: string) { return this.http.post<any>(`${this.base}/api/exec/auth/verify`, { challenge, code }); }

  meta() { return this.http.get<Meta>(`${this.cr}/meta`); }
  inbox() { return this.http.get<InboxRow[]>(`${this.cr}/inbox`); }
  batch(id: number) { return this.http.get<Batch>(`${this.cr}/batches/${id}`); }
  decide(id: number, itemId: number, decision: string, comment?: string) { return this.http.post<Batch>(`${this.cr}/batches/${id}/items/${itemId}/decision`, { decision, comment }); }
  sign(id: number, body: { typedName: string; comment?: string; signatureImageBase64?: string; useSavedSignature: boolean }) { return this.http.post<Batch>(`${this.cr}/batches/${id}/sign`, body); }
  accountantDecide(id: number, itemId: number, decision: string, comment?: string) { return this.http.post<Batch>(`${this.cr}/batches/${id}/items/${itemId}/accountant-decision`, { decision, comment }); }
  queries() { return this.http.get<QueryRow[]>(`${this.cr}/queries`); }
  answerQuery(id: number, itemId: number, answer: string) { return this.http.post<Batch>(`${this.cr}/batches/${id}/items/${itemId}/query-answer`, { answer }); }
  accountant(id: number, body: { decision: 'approve' | 'query'; comment?: string; directorUserIds?: number[]; signatureImageBase64?: string; useSavedSignature: boolean }) { return this.http.post<Batch>(`${this.cr}/batches/${id}/accountant`, body); }

  // Read-only director views
  executive() { return this.http.get<Executive>(`${this.cr}/executive`); }
  schedule() { return this.http.get<PaySchedule>(`${this.cr}/schedule`); }
  // Treasury
  setStatus(id: number, decision: 'LoadedOnBank' | 'Paid' | 'Closed' | 'ReopenPaid', comment?: string) { return this.http.post<unknown>(`${this.cr}/batches/${id}/status`, { decision, comment }); }
  uploadPop(id: number, itemId: number, file: File, replaceDocId?: number, reason?: string) {
    const fd = new FormData(); fd.append('file', file, file.name); fd.append('docType', 'ProofOfPayment'); fd.append('itemId', String(itemId));
    if (replaceDocId) { fd.append('supersedesDocumentId', String(replaceDocId)); fd.append('versionReason', reason || ''); }
    return this.http.post<unknown>(`${this.cr}/batches/${id}/documents`, fd);
  }
  /** Take a wrong proof of payment off a payment (reason is kept in the pack's history). */
  removePop(id: number, docId: number, reason: string) { return this.http.delete<unknown>(`${this.cr}/batches/${id}/documents/${docId}`, { params: { reason } }); }
  bankFileUrl(id: number) { return `${this.cr}/batches/${id}/bank-file`; }

  history(f: { from?: string; to?: string; company?: string; q?: string }) {
    let params = new HttpParams().set('take', 300);
    for (const [k, v] of Object.entries(f)) if (v) params = params.set(k, v);
    return this.http.get<History>(`${this.cr}/history`, { params });
  }

  blob(url: string) { return this.http.get(url, { responseType: 'blob' }); }
  /** Fetch a PDF with the exec token and open it in a new tab (falls back to the same tab on phones that block pop-ups). */
  openPdf(url: string, done?: (ok: boolean) => void) {
    const w = window.open('', '_blank');
    if (w) { try { w.document.title = 'Opening…'; w.document.body.style.font = '16px system-ui, sans-serif'; w.document.body.textContent = 'Opening the document…'; } catch { } }
    this.blob(url).subscribe({
      next: bl => {
        const u = URL.createObjectURL(bl);
        if (w && !w.closed) w.location.href = u;
        else { const a = document.createElement('a'); a.href = u; a.target = '_blank'; a.rel = 'noopener'; document.body.appendChild(a); a.click(); a.remove(); }
        setTimeout(() => URL.revokeObjectURL(u), 5 * 60_000);
        done?.(true);
      },
      error: async e => { try { w?.close(); } catch { } done?.(false); alert(await Api.errorText(e, "Couldn't open the document.")); }
    });
  }
  /** The server's message from a failed request, including blob (file) requests. */
  static async errorText(e: any, fallback: string): Promise<string> {
    if (e?.name === 'TimeoutError') return 'The server took too long. Try again.';
    if (e?.status === 0) return 'Could not reach the server. Check your connection.';
    let body = e?.error;
    if (body instanceof Blob) { try { body = JSON.parse(await body.text()); } catch { body = null; } }
    return body?.message ?? (e?.status === 403 ? "You don't have access to that." : e?.status === 404 ? 'Not found — it may have moved on. Refresh.' : fallback);
  }
  reviewPdfUrl(id: number) { return `${this.cr}/batches/${id}/review-pack.pdf`; }
  approvalSheetUrl(id: number) { return `${this.cr}/batches/${id}/approval-sheet.pdf`; }
  signedPackUrl(id: number) { return `${this.cr}/batches/${id}/signed-pack.pdf`; }
  schedulePdfUrl(id: number) { return `${this.cr}/batches/${id}/schedule.pdf`; }
  documentsZipUrl(id: number) { return `${this.cr}/batches/${id}/documents.zip`; }
  /** Fetch a file with the exec token and save it under a name (ZIP / PDF downloads). */
  download(url: string, name: string, done?: (ok: boolean) => void) {
    this.blob(url).subscribe({
      next: bl => { const a = document.createElement('a'); a.href = URL.createObjectURL(bl); a.download = name; document.body.appendChild(a); a.click(); a.remove(); setTimeout(() => URL.revokeObjectURL(a.href), 60_000); done?.(true); },
      error: async e => { done?.(false); alert(await Api.errorText(e, "Couldn't download that.")); }
    });
  }
  /** One payment: approval sheet + every PDF attached to it. */
  itemReviewUrl(id: number, itemId: number) { return `${this.cr}/batches/${id}/items/${itemId}/review.pdf`; }
  fileUrl(id: number, docId: number) { return `${this.cr}/batches/${id}/documents/${docId}/file`; }
  signatureUrl() { return `${this.base}/api/users/me/signature`; }

  // ─── Quotation requests: the director chooses one quote (or rejects all) ───
  private qr = `${this.base}/api/quotation-requests`;
  /** Requests waiting for the signed-in user (only the director step can be acted on here). */
  quotesForMe() { return this.http.get<QuoteReq[]>(`${this.qr}?status=forme`); }
  quote(id: number) { return this.http.get<QuoteReq>(`${this.qr}/${id}`); }
  quoteFileUrl(id: number, fileId: number) { return `${this.qr}/${id}/files/${fileId}`; }
  quoteSheetUrl(id: number) { return `${this.qr}/${id}/approval-sheet.pdf`; }
  quoteDirector(id: number, body: { decision: 'select' | 'reject'; fileId?: number | null; comment?: string; signatureImageBase64?: string; useSavedSignature: boolean }) {
    return this.http.post<QuoteReq>(`${this.qr}/${id}/director`, body);
  }
}

export interface QuoteFile { id: number; fileName: string; contentType: string; size: number; quoteNumber: number; supplier?: string | null; amount?: number | null; }
export interface QuoteReq {
  id: number; number: string; requestedBy: string; department?: string; company?: string; companyCode?: string | null;
  subject: string; details?: string; priority: string; estimatedAmount?: number | null; fewerQuotesReason?: string | null;
  status: string; statusTitle: string; submittedAt: string; preparedByName?: string | null; preparedAt?: string | null;
  accountantName?: string | null; accountantApprovedAt?: string | null; accountantComment?: string | null;
  directorName?: string | null; directorDecidedAt?: string | null; directorComment?: string | null; selectedFileId?: number | null;
  history: { at: string; by: string; action: string; note?: string | null }[];
  files: QuoteFile[];
  can?: { director: boolean } | null;
}
