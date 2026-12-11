import { Injectable, inject } from '@angular/core';
import { HttpClient, HttpEventType, HttpParams } from '@angular/common/http';
import { Observable, filter, map } from 'rxjs';
import { environment } from '../../environments/environment';

export interface CreditorCompany {
  id: number; code: string; name: string; activity?: string; isActive: boolean; sortOrder: number;
  accountantUserId?: number | null; accountantName?: string | null;
  backupApproverUserId?: number | null; backupApproverName?: string | null;
  directorUserId?: number | null; directorName?: string | null;
  delegateDirectorUserId?: number | null; delegateDirectorName?: string | null;
  /** Resolved from job role + Users › Companies (or the pinned override above). */
  approvers?: CompanyApprovers;
}
export interface Approver { userId: number; name: string; role: string; email?: string | null; pinned: boolean; }
export interface CompanyApprovers {
  accountants: Approver[]; directors: Approver[]; treasurers: Approver[]; clerks: Approver[];
  accountantsPinned: boolean; directorsPinned: boolean;
}
/** Compliance payment sub-kinds (mirrors CreditorComplianceKinds on the server). */
export type ComplianceKind = 'Invoice' | 'Licence' | 'CrossBorder' | 'Other';
export const COMPLIANCE_KINDS: { key: ComplianceKind; title: string }[] = [
  { key: 'Invoice', title: 'Invoice' }, { key: 'Licence', title: 'Licence' }, { key: 'CrossBorder', title: 'Cross-border payment' }, { key: 'Other', title: 'Other' },
];
/** "Licence, Cross-border payment" for a pack's distinct compliance kinds. */
export function complianceKindsLabel(keys?: (string | null)[] | null): string {
  return (keys ?? []).filter(Boolean).map(k => COMPLIANCE_KINDS.find(c => c.key === k)?.title ?? k).join(', ');
}
/** Distinct supplier names on a pack, in the order given (the server sends biggest payment first). */
export function packSuppliers(names?: (string | null)[] | null): string[] {
  const seen = new Set<string>(), out: string[] = [];
  for (const n of names ?? []) { const t = (n ?? '').trim(), k = t.toLowerCase(); if (t && !seen.has(k)) { seen.add(k); out.push(t); } }
  return out;
}
/** "Acme Ltd" · "Acme Ltd, Bolt Co" · "Acme Ltd, Bolt Co + 3 more" — who a pack pays, for lists and inboxes. */
export function packSuppliersLabel(names?: (string | null)[] | null, show = 2): string {
  const s = packSuppliers(names);
  if (!s.length) return 'No payments yet';
  return s.slice(0, show).join(', ') + (s.length > show ? ` + ${s.length - show} more` : '');
}
/** Supplier label from a pack's payment lines, biggest payment first. */
export function linesSuppliersLabel(lines?: { supplierName?: string | null; amount?: number | null }[] | null, show = 2): string {
  return packSuppliersLabel([...(lines ?? [])].sort((a, b) => (b.amount ?? 0) - (a.amount ?? 0)).map(l => l.supplierName ?? ''), show);
}
export interface DocRule { docType: string; required: boolean; afterDelivery: boolean; ifReturned: boolean; withRecon?: boolean; }
export interface CreditorMeta {
  companies: CreditorCompany[];
  paymentTypes: { key: string; title: string }[];
  complianceKinds?: { key: ComplianceKind; title: string }[];
  docTypes: { key: string; title: string; scope: 'batch' | 'item' }[];
  rules: Record<string, DocRule[]>;
  statuses: { key: string; title: string }[];
  roles: { key: string; title: string; description: string }[];
  me: { userId: number; isAdmin: boolean; clerk: boolean; accountant: boolean; director: boolean; bank: boolean; readOnly: boolean; hasSignature?: boolean };
}
export interface BatchRow {
  id: number; batchNumber: string; companyCode: string; paymentType: string; batchDate: string; status: string; statusTitle: string;
  totalAmount: number; items: number; documents: number; preparedByUserId: number; preparedByName?: string; createdAt: string; submittedAt?: string; updatedAt?: string; checksStatus?: string;
  accountantName?: string; accountantApprovedAt?: string; directorName?: string; directorSignedAt?: string; paidAt?: string; closedAt?: string;
  returnReason?: string; openPrepayments: number; approvedItems: number; queriedItems: number; rejectedItems: number;
  /** Compliance packs: the distinct sub-kinds of their payments. */
  complianceKinds?: string[];
  /** Supplier on every payment, biggest payment first (may repeat). */
  suppliers?: string[];
}
export interface RequiredDoc { docType: string; title: string; filled: boolean; }
export interface BatchDoc {
  id: number; itemId?: number | null; docType: string; title: string; suggestedDocType?: string; isNotApplicable: boolean; naReason?: string;
  originalFileName?: string; contentType?: string; size: number; pageCount: number; textMethod?: string; documentDate?: string; extractedAccountNumber?: string;
  extractedVatNumber?: string; extractedInvoiceNumber?: string; extractedAmount?: number; uploadedByName?: string; uploadedAt: string;
  version: number; supersedesDocumentId?: number; versionReason?: string; sha256?: string;
}
export interface BatchItem {
  id: number; supplierName: string; supplierVatNumber?: string; invoiceNumbers?: string; description?: string; amount: number;
  bankName?: string; accountNumber?: string; branchCode?: string; accountHolder?: string; paymentReference?: string; stockReturned: boolean;
  isUrgent: boolean; paymentMode: 'Normal' | 'PayAndClear'; paymentModeTitle?: string;
  /** Staff payments only: EFT (bank details) or EWallet (cellphone number in accountNumber). */
  payoutMethod?: 'EFT' | 'EWallet' | null;
  /** Compliance payments only. complianceTitle is "Licence" / "Other — {detail}". */
  complianceKind?: ComplianceKind | null; complianceDetail?: string | null; complianceTitle?: string | null;
  decisionStatus: 'Pending' | 'Approved' | 'Queried' | 'Rejected' | 'SentBack';
  /** The accountant's call on this payment (applied when they approve the pack): SentBack payments go back to the preparer. */
  accountantDecision?: 'Approved' | 'SentBack' | null; accountantDecisionComment?: string | null; accountantDecidedAt?: string | null; decisionComment?: string; decidedAt?: string; prepaymentOpen: boolean; paidAt?: string; sortOrder: number;
  /** Director's query on this payment and the preparer/accountant's answer. queriedFromBatchNumber: the pack it was split off. */
  queryQuestion?: string | null; queryAskedByName?: string | null; queryAskedAt?: string | null;
  queryResponse?: string | null; queryRespondedByName?: string | null; queryRespondedAt?: string | null; queriedFromBatchNumber?: string | null;
  /** Rejected by the director, then fixed and put on a new draft pack: that pack's number. */
  resubmittedAsBatchNumber?: string | null;
  required: RequiredDoc[]; recommended: RequiredDoc[]; documents: BatchDoc[];
}
/** One queried payment for the Queried payments tab. Open = waiting for an answer; WithDirector = answered and back for a decision. */
export interface QueryRow {
  itemId: number; batchId: number; batchNumber: string; companyCode: string; companyName: string;
  supplierName: string; invoiceNumbers?: string; description?: string; amount: number;
  question: string; askedBy?: string; askedAt?: string; answer?: string | null; answeredBy?: string | null; answeredAt?: string | null;
  fromBatch?: string | null; state: 'Open' | 'Answered' | 'WithDirector';
}
export interface CheckFinding { code: string; title: string; severity: 'PASS' | 'REVIEW' | 'FAIL'; detail?: string; supplier?: string; itemId?: number; }
export interface BatchDetail {
  id: number; batchNumber: string; companyCode: string; companyName: string; paymentType: string; paymentTypeTitle: string; batchDate: string;
  status: string; statusTitle: string; notes?: string; totalAmount: number; approvedAmount: number;
  preparedByUserId: number; preparedByName?: string; createdAt: string; submittedAt?: string; updatedAt?: string;
  checksRunAt?: string; checksStatus?: string; checks?: { status: string; pass: number; review: number; fail: number; findings: CheckFinding[] } | null;
  accountantUserId?: number; accountantName?: string; accountantApprovedAt?: string; accountantComment?: string;
  directorUserId?: number; directorName?: string; directorSignedAt?: string; directorComment?: string;
  lockedAt?: string; lockHash?: string; bankExportedAt?: string; paidAt?: string; closedAt?: string; returnReason?: string;
  responsible: { accountant?: number; backup?: number; director?: number; delegateDirector?: number; accountants?: { userId: number; name: string; role: string }[]; directors?: { userId: number; name: string; role: string }[] };
  requestedApproverIds?: number[]; requestedApproverNames?: string | null; requestedDirectorIds?: number[]; requestedDirectorNames?: string | null;
  items: BatchItem[]; batchDocuments: BatchDoc[]; requiredBatchDocs: RequiredDoc[]; readyToSubmit: boolean;
  events: { id: number; at: string; userName?: string; action: string; fromStatus?: string; toStatus?: string; comment?: string }[];
  signatures: { id: number; context: string; signerName: string; signerRole?: string; action: string; comment?: string; method: string; signedAtUtc: string; payloadHash?: string; hasImage: boolean }[];
  can: { edit: boolean; delete: boolean; submit: boolean; reopen: boolean; accountant: boolean; reassign?: boolean; recall?: boolean; direct: boolean; sign: boolean; bankFile: boolean; markLoaded: boolean; markPaid: boolean; close: boolean; reopenClosed?: boolean; uploadAfterLock: boolean; rerunChecks: boolean; directorConflict?: string | null };
}
export interface InboxRow {
  id: number; batchNumber: string; companyCode: string; companyName: string; paymentType: string; paymentTypeTitle: string; batchDate: string; status: string; statusTitle: string;
  totalAmount: number; notes?: string | null; items: number; pendingItems: number; preparedByName?: string; accountantName?: string | null; accountantComment?: string | null;
  waitingSince?: string | null; role: 'accountant' | 'director'; blocked?: string | null;
  complianceKinds?: string[];
  /** Distinct suppliers on the pack, biggest payment first. */
  suppliers?: string[];
}
export interface ApproverOption { userId: number; name: string; role: string; email?: string | null; }
export interface SignaturePayload { signatureImageBase64?: string; useSavedSignature: boolean; }
export interface BatchApprovers { accountants: ApproverOption[]; accountantsFallback: boolean; directors: ApproverOption[]; directorsFallback: boolean; }
export interface ItemInput {
  supplierName: string; supplierVatNumber?: string; invoiceNumbers?: string; description?: string; amount: number;
  bankName?: string; accountNumber?: string; branchCode?: string; accountHolder?: string; paymentReference?: string; stockReturned: boolean;
  isUrgent: boolean; paymentMode: 'Normal' | 'PayAndClear';
  payoutMethod?: 'EFT' | 'EWallet';
  complianceKind?: ComplianceKind | null; complianceDetail?: string;
}
/** Staff payment requisition filled in on the intranet (generated as a PDF on the server). */
export interface RequisitionFormInput {
  employeeName: string; employeeNumber?: string; department?: string; reason: string; amount: number;
  requestedBy?: string; authorisedBy?: string; date?: string; notes?: string;
}
export interface CreditorAlert { batchId: number; batchNumber: string; companyCode: string; status: string; code: string; title: string; severity: string; detail?: string; supplier?: string; }
export interface SupplierHit { name: string; vatNumber?: string; bankName?: string; accountNumber?: string; branchCode?: string; accountHolder?: string; paymentReference?: string; supplierAccount?: string; payments: number; invoices: number; lastUsed?: string; source: string; vendorCode?: string | null; agingBalance?: number | null; agingOverdue?: number | null; agingCompany?: string | null; }
export interface ScanPage { n: number; kind: string; itemId: number | null; newKey?: string | null; shareGroup?: string | null; startsNew: boolean; hasImage: boolean; faint: boolean; invoiceNumber?: string | null; amount?: number | null; date?: string | null; supplier?: string | null; snippet: string; }
export interface ScanKind { kind: string; title: string; docType: string | null; batchLevel: boolean; shared?: boolean; }
export interface ScanResult {
  scanId: string; fileName: string; method: string; pageCount: number; pages: ScanPage[]; kinds: ScanKind[];
  items: { id: number; supplierName: string; invoiceNumbers?: string | null; amount: number; group?: string }[]; proposals: { key: string; supplierName: string; group?: string; invoiceNumber?: string | null }[]; groups?: { key: string; name: string }[]; ocrAvailable: boolean;
}
export interface InvoiceRead { supplierName?: string; knownSupplier: boolean; supplier?: SupplierHit; amount?: number; vatAmount?: number; vatNumber?: string; invoiceNumber?: string; documentDate?: string; description?: string; orderNumber?: string; customerAccount?: string; bankName?: string; accountNumber?: string; branchCode?: string; accountHolder?: string; employeeName?: string; employeeNumber?: string; department?: string; reason?: string; suggestedType?: string; pages: number; method?: string; scanned: boolean; readable: boolean; }
export interface BooksInvoiceHit { id: number; supplierName: string; supplierAccount?: string; invoiceNumber?: string; invoiceDate?: string; total: number; vatAmount?: number; companyName?: string; departmentName?: string; description?: string; status: string; paymentDate?: string; hasPdf: boolean; fileName?: string; alreadyLinked: boolean; }

@Injectable({ providedIn: 'root' })
export class CreditorPacksService {
  private http = inject(HttpClient);
  private base = `${environment.apiUrl}/finance/creditors`;

  meta(): Observable<CreditorMeta> { return this.http.get<CreditorMeta>(`${this.base}/meta`); }
  users(search?: string): Observable<{ id: number; name: string; email: string; role: string; title?: string | null; department?: string | null; permissions?: string; effective?: string[] }[]> {
    return this.http.get<any[]>(`${this.base}/users`, { params: search ? { search } : {} });
  }
  toggleRole(userId: number, role: string, grant: boolean) { return this.http.post<{ id: number; permissions: string }>(`${this.base}/roles`, { userId, role, grant }); }
  updateCompany(id: number, dto: Partial<CreditorCompany>) { return this.http.put<CreditorCompany>(`${this.base}/companies/${id}`, dto); }
  addCompany(dto: Partial<CreditorCompany>) { return this.http.post<CreditorCompany>(`${this.base}/companies`, dto); }

  list(f: { company?: string; status?: string; type?: string } = {}): Observable<BatchRow[]> {
    let p = new HttpParams();
    if (f.company) p = p.set('company', f.company);
    if (f.status) p = p.set('status', f.status);
    if (f.type) p = p.set('type', f.type);
    return this.http.get<BatchRow[]>(`${this.base}/batches`, { params: p });
  }
  summary() { return this.http.get<{ byStatus: { status: string; count: number; amount: number }[]; openPrepayments: number }>(`${this.base}/summary`); }
  inbox() { return this.http.get<InboxRow[]>(`${this.base}/inbox`); }
  alerts() { return this.http.get<CreditorAlert[]>(`${this.base}/alerts`); }
  accountantDecide(id: number, itemId: number, decision: string, comment?: string) { return this.http.post<BatchDetail>(`${this.base}/batches/${id}/items/${itemId}/accountant-decision`, { decision, comment }); }
  resubmitRejected(id: number, itemId: number) { return this.http.post<BatchDetail>(`${this.base}/batches/${id}/items/${itemId}/resubmit`, {}); }
  queries() { return this.http.get<QueryRow[]>(`${this.base}/queries`); }
  answerQuery(id: number, itemId: number, answer: string) { return this.http.post<BatchDetail>(`${this.base}/batches/${id}/items/${itemId}/query-answer`, { answer }); }
  get(id: number) { return this.http.get<BatchDetail>(`${this.base}/batches/${id}`); }
  create(dto: { companyCode: string; paymentType: string; batchDate?: string; notes?: string }) { return this.http.post<BatchDetail>(`${this.base}/batches`, dto); }
  update(id: number, dto: { batchDate?: string; notes?: string; paymentType?: string }) { return this.http.put<BatchDetail>(`${this.base}/batches/${id}`, dto); }
  delete(id: number) { return this.http.delete(`${this.base}/batches/${id}`); }

  addItem(id: number, dto: ItemInput) { return this.http.post<BatchDetail>(`${this.base}/batches/${id}/items`, dto); }
  updateItem(id: number, itemId: number, dto: ItemInput) { return this.http.put<BatchDetail>(`${this.base}/batches/${id}/items/${itemId}`, dto); }
  deleteItem(id: number, itemId: number) { return this.http.delete<BatchDetail>(`${this.base}/batches/${id}/items/${itemId}`); }

  // ── Supplier directory / invoice auto-fill ──
  suppliers(q: string, take = 12, company?: string) { let p = new HttpParams().set('q', q).set('take', take); if (company) p = p.set('company', company); return this.http.get<SupplierHit[]>(`${this.base}/suppliers`, { params: p }); }

  // ── Creditors aging (Sage A/P aged payables per company) ──
  apAgingSnapshots() { return this.http.get<ApAgingIndex>(`${this.base}/aging/snapshots`); }
  apAging(id: number, search?: string, activeOnly = true) { let p = new HttpParams().set('activeOnly', activeOnly); if (search) p = p.set('search', search); return this.http.get<ApAging>(`${this.base}/aging/snapshots/${id}`, { params: p }); }
  apAgingDelete(id: number) { return this.http.delete(`${this.base}/aging/snapshots/${id}`); }
  apAgingExport(id: number, activeOnly = true) { return this.http.get(`${this.base}/aging/snapshots/${id}/export`, { params: { activeOnly }, responseType: 'blob' }); }
  apAgingHistory(company: string, code: string) { return this.http.get<ApAgingHistoryRow[]>(`${this.base}/aging/vendors/${company}/${encodeURIComponent(code)}/history`); }
  apAgingVendorDocs(snapshotId: number, code: string) { return this.http.get<ApAgingVendorDocs>(`${this.base}/aging/snapshots/${snapshotId}/vendors/${encodeURIComponent(code)}/documents`); }
  apAgingDocuments(snapshotId: number, f: { bucket?: number | null; type?: string; search?: string } = {}) { let p = new HttpParams(); if (f.bucket !== undefined && f.bucket !== null) p = p.set('bucket', f.bucket); if (f.type) p = p.set('type', f.type); if (f.search) p = p.set('search', f.search); return this.http.get<ApAgingDocument[]>(`${this.base}/aging/snapshots/${snapshotId}/documents`, { params: p }); }
  apAgingImport(file: File, company?: string, notes?: string) { const fd = new FormData(); fd.append('file', file); if (company) fd.append('company', company); if (notes) fd.append('notes', notes); return this.http.post<ApAgingSnapshot & { source?: 'sage' | 'claude'; warnings?: string[] }>(`${this.base}/aging/import`, fd); }
  /** Claude explains one aging snapshot: the position, what stands out, what to do next. */
  apAgingExplain(snapshotId: number) { return this.http.post<ApAgingExplanation>(`${this.base}/aging/snapshots/${snapshotId}/explain`, {}); }
  readInvoice(file: File, onProgress?: (pct: number) => void) { const fd = new FormData(); fd.append('file', file, file.name); return this.postProgress<InvoiceRead>(`${this.base}/read-invoice`, fd, onProgress); }
  readRecon(file: File, onProgress?: (pct: number) => void) { const fd = new FormData(); fd.append('file', file, file.name); return this.postProgress<InvoiceRead & { invoiceNumbers?: string[] }>(`${this.base}/read-recon`, fd, onProgress); }
  booksInvoices(q: string, company?: string, take = 20) { let p = new HttpParams().set('q', q).set('take', take); if (company) p = p.set('company', company); return this.http.get<BooksInvoiceHit[]>(`${this.base}/books-invoices`, { params: p }); }
  linkInvoice(id: number, itemId: number, bookInvoiceId: number) { return this.http.post<BatchDetail>(`${this.base}/batches/${id}/items/${itemId}/link-invoice`, { bookInvoiceId }); }

  /** POST multipart and report the upload percentage (0–100) as the bytes go up; resolves with the body once the server replies. */
  private postProgress<T>(url: string, fd: FormData, onProgress?: (pct: number) => void): Observable<T> {
    return this.http.post<T>(url, fd, { reportProgress: true, observe: 'events' }).pipe(
      map(ev => {
        if (ev.type === HttpEventType.UploadProgress && onProgress) onProgress(ev.total ? Math.min(100, Math.round(ev.loaded * 100 / ev.total)) : 0);
        return ev;
      }),
      filter(ev => ev.type === HttpEventType.Response),
      map(ev => (ev as any).body as T)
    );
  }

  upload(id: number, file: File, docType?: string, itemId?: number | null, supersedesDocumentId?: number, versionReason?: string, onProgress?: (pct: number) => void) {
    const fd = new FormData();
    fd.append('file', file, file.name);
    if (docType) fd.append('docType', docType);
    if (itemId) fd.append('itemId', String(itemId));
    if (supersedesDocumentId) fd.append('supersedesDocumentId', String(supersedesDocumentId));
    if (versionReason) fd.append('versionReason', versionReason);
    return this.postProgress<BatchDetail>(`${this.base}/batches/${id}/documents`, fd, onProgress);
  }
  // ── Batch scan: one scan holding many papers, split into documents page by page ──
  scanUpload(id: number, files: File[], itemId?: number | null, onProgress?: (pct: number) => void) {
    const fd = new FormData();
    for (const f of files) fd.append('files', f, f.name);
    if (itemId) fd.append('itemId', String(itemId));
    return this.postProgress<ScanResult>(`${this.base}/batches/${id}/scan`, fd, onProgress);
  }
  scanPageImage(id: number, scanId: string, n: number) { return this.http.get(`${this.base}/batches/${id}/scan/${scanId}/page/${n}/image`, { responseType: 'blob' }); }
  scanCommit(id: number, scanId: string, documents: { kind: string; itemId: number | null; newKey?: string | null; shareItemIds?: number[]; shareNewKeys?: string[]; pages: number[] }[], newPayments: { key: string; supplierName: string; amount: number | null; invoiceNumbers?: string | null }[] = []) {
    return this.http.post<{ saved: number; created: number; errors: string[]; scanKept: boolean; batch: BatchDetail }>(`${this.base}/batches/${id}/scan/${scanId}/commit`, { documents, newPayments });
  }
  scanDiscard(id: number, scanId: string) { return this.http.delete(`${this.base}/batches/${id}/scan/${scanId}`); }
  markNa(id: number, docType: string, itemId: number | null, reason: string) { return this.http.post<BatchDetail>(`${this.base}/batches/${id}/documents/na`, { docType, itemId, reason }); }
  updateDoc(id: number, docId: number, dto: { docType?: string; itemId?: number; documentDate?: string }) { return this.http.put<BatchDetail>(`${this.base}/batches/${id}/documents/${docId}`, dto); }
  /** Remove a document. On a signed pack only a proof of payment can be removed and a reason is required (kept in the history). */
  deleteDoc(id: number, docId: number, reason?: string) { return this.http.delete<BatchDetail>(`${this.base}/batches/${id}/documents/${docId}`, { params: reason ? { reason } : {} }); }
  fileUrl(id: number, docId: number, download = false) { return `${this.base}/batches/${id}/documents/${docId}/file${download ? '?download=true' : ''}`; }
  file(id: number, docId: number) { return this.http.get(this.fileUrl(id, docId), { responseType: 'blob' }); }
  /** Parsed grid + extracted facts for a spreadsheet document (recon / schedule). */
  sheetUrl(id: number, docId: number) { return `${this.base}/batches/${id}/documents/${docId}/sheet`; }
  /** Payment schedule generated from the batch's payments (not uploaded). */
  generatedSchedule(id: number) { return this.http.get<GeneratedSchedule>(`${this.base}/batches/${id}/schedule`); }
  generatedScheduleXlsx(id: number) { return this.http.get(`${this.base}/batches/${id}/schedule?format=xlsx`, { responseType: 'blob' }); }

  /** Staff payments: generate the requisition PDF from the form and attach it to the payment (replaces an earlier one). */
  fillRequisition(id: number, itemId: number, form: RequisitionFormInput) { return this.http.post<BatchDetail>(`${this.base}/batches/${id}/items/${itemId}/requisition`, form); }

  /** Move a pack still waiting for the accountant to different accountant(s). */
  reassignAccountant(id: number, approverUserIds: number[], note?: string) { return this.http.post<BatchDetail>(`${this.base}/batches/${id}/reassign-accountant`, { approverUserIds, note: note || null }); }
  /** Pull a pack still waiting for the accountant back to Draft. */
  recall(id: number, reason?: string) { return this.http.post<BatchDetail>(`${this.base}/batches/${id}/recall`, { reason: reason || null }); }
  submit(id: number, approverUserIds?: number[], sig?: SignaturePayload) { return this.http.post<BatchDetail>(`${this.base}/batches/${id}/submit`, { approverUserIds: approverUserIds ?? null, ...(sig ?? {}) }); }
  /** Signed approval sheet (schedule + signatures captured so far). */
  approvalSheet(id: number) { return this.http.get(`${this.base}/batches/${id}/approval-sheet.pdf`, { responseType: 'blob' }); }
  schedulePdf(id: number) { return this.http.get(`${this.base}/batches/${id}/schedule.pdf`, { responseType: 'blob' }); }
  /** Whole pack as one PDF with every document stamped — once the director has signed. */
  signedPack(id: number) { return this.http.get(`${this.base}/batches/${id}/signed-pack.pdf`, { responseType: 'blob' }); }
  reviewPackUrl(id: number) { return `${this.base}/batches/${id}/review-pack.pdf`; }
  /** One payment: approval sheet + every PDF attached to it. */
  itemReviewUrl(id: number, itemId: number) { return `${this.base}/batches/${id}/items/${itemId}/review.pdf`; }
  signatureImageUrl(id: number, sigId: number) { return `${this.base}/batches/${id}/signatures/${sigId}/image`; }
  /** Who the pack can be sent to at this step (company approvers, excluding me). `*Fallback` = company has nobody assigned, so everyone with the role is offered. */
  batchApprovers(id: number) { return this.http.get<BatchApprovers>(`${this.base}/batches/${id}/approvers`); }
  rerunChecks(id: number) { return this.http.post<BatchDetail>(`${this.base}/batches/${id}/checks`, {}); }
  accountant(id: number, decision: 'approve' | 'query', comment?: string, directorUserIds?: number[], sig?: SignaturePayload) { return this.http.post<BatchDetail>(`${this.base}/batches/${id}/accountant`, { decision, comment, directorUserIds: directorUserIds ?? null, ...(sig ?? {}) }); }
  decide(id: number, itemId: number, decision: string, comment?: string) { return this.http.post<BatchDetail>(`${this.base}/batches/${id}/items/${itemId}/decision`, { decision, comment }); }
  sign(id: number, typedName: string, comment?: string, signatureImageBase64?: string, useSavedSignature = true) { return this.http.post<BatchDetail>(`${this.base}/batches/${id}/sign`, { typedName, comment, signatureImageBase64, useSavedSignature }); }
  bankFile(id: number) { return this.http.get(`${this.base}/batches/${id}/bank-file`, { responseType: 'blob' }); }
  documentsZip(id: number) { return this.http.get(`${this.base}/batches/${id}/documents.zip`, { responseType: 'blob' }); }
  setStatus(id: number, decision: 'LoadedOnBank' | 'Paid' | 'Closed' | 'Draft' | 'ReopenPaid', comment?: string) { return this.http.post<BatchDetail>(`${this.base}/batches/${id}/status`, { decision, comment }); }
  /** Treasury: mark one approved payment paid (or un-mark it) when a pack is not released in one go. */
  setItemPaid(id: number, itemId: number, paid = true, comment?: string) { return this.http.post<BatchDetail>(`${this.base}/batches/${id}/items/${itemId}/paid`, { paid, comment }); }

  // ── Payment schedule (treasury) ──
  schedule() { return this.http.get<PaymentSchedule>(`${this.base}/schedule`); }
  reschedule(id: number, date: string, comment?: string) { return this.http.post<BatchDetail>(`${this.base}/batches/${id}/schedule`, { date, comment }); }

  // ── Executive (directors) ──
  executive() { return this.http.get<ExecutiveOverview>(`${this.base}/executive`); }

  // ── Group cashflow (template: Balance − Payments − Debit orders − Monthly = Closing) ──
  cashflow(asAt?: string) { return this.http.get<Cashflow>(`${this.base}/cashflow`, { params: asAt ? new HttpParams().set('asAt', asAt) : undefined }); }
  cashflowXlsx(asAt?: string) { return this.http.get(`${this.base}/cashflow/export`, { params: asAt ? new HttpParams().set('asAt', asAt) : undefined, responseType: 'blob' }); }
  setCashBalance(b: { companyCode: string; asAt: string; balance: number; note?: string }) { return this.http.put<Cashflow>(`${this.base}/cashflow/balance`, b); }
  cashBalanceHistory(code: string, take = 5) { return this.http.get<{ total: number; rows: CashCapture[] }>(`${this.base}/cashflow/balance/${code}/history`, { params: new HttpParams().set('take', take) }); }
  deleteCashCapture(id: number, reason: string) { return this.http.delete<Cashflow>(`${this.base}/cashflow/bank-balances/${id}`, { body: { reason } }); }
  parseStatements(files: File[], companyCode?: string) {
    const fd = new FormData(); files.forEach(f => fd.append('files', f, f.name)); if (companyCode) fd.append('companyCode', companyCode);
    return this.http.post<{ files: ParsedStatement[] }>(`${this.base}/cashflow/bank-statements/parse`, fd);
  }
  /** One statement for a fixed company + account; Claude reads the period and closing balance. Nothing is saved. */
  readStatement(file: File, companyCode: string, bankAccountId: number, kind: 'monthly' | 'daily', period: string) {
    const fd = new FormData(); fd.append('file', file, file.name); fd.append('companyCode', companyCode); fd.append('bankAccountId', String(bankAccountId)); fd.append('kind', kind); fd.append('period', period);
    return this.http.post<StatementRead>(`${this.base}/cashflow/bank-statements/read`, fd);
  }
  /** Bank reconciliation: the transaction lines read from one statement capture. */
  statementLines(captureId: number) { return this.http.get<StatementLines>(`${this.base}/cashflow/bank-balances/${captureId}/lines`); }
  /** Read (again) a statement's lines in the background. */
  reconcile(companyCode: string, status: 'open' | 'Matched' | 'Ignored' | 'all' = 'open') { return this.http.get<ReconcileView>(`${this.base}/cashflow/reconcile`, { params: new HttpParams().set('companyCode', companyCode).set('status', status) }); }
  reconcileCandidates(depositId: number, search = '') { return this.http.get<RemittanceRef[]>(`${this.base}/cashflow/reconcile/deposits/${depositId}/candidates`, { params: new HttpParams().set('search', search) }); }
  confirmMatch(id: number) { return this.http.post(`${this.base}/cashflow/reconcile/matches/${id}/confirm`, {}); }
  rejectMatch(id: number) { return this.http.post(`${this.base}/cashflow/reconcile/matches/${id}/reject`, {}); }
  undoMatch(id: number) { return this.http.post(`${this.base}/cashflow/reconcile/matches/${id}/undo`, {}); }
  linkDeposit(depositId: number, remittanceId: number) { return this.http.post(`${this.base}/cashflow/reconcile/deposits/${depositId}/link`, { remittanceId }); }
  ignoreDeposit(depositId: number, ignore: boolean) { return this.http.post(`${this.base}/cashflow/reconcile/deposits/${depositId}/ignore`, { ignore }); }
  runMatching(companyCode: string) { return this.http.post<{ added: number }>(`${this.base}/cashflow/reconcile/run`, {}, { params: new HttpParams().set('companyCode', companyCode) }); }
  rereadRemittances() { return this.http.post<{ started: boolean; count: number }>(`${this.base}/cashflow/reconcile/reread-remittances`, {}); }
  readStatementLines(captureId: number) { return this.http.post<{ id: number; linesStatus: LinesStatus }>(`${this.base}/cashflow/bank-balances/${captureId}/lines`, {}); }
  saveCaptures(items: CaptureInput[]) { return this.http.post<{ saved: number; results: CaptureResult[] }>(`${this.base}/cashflow/bank-balances`, items); }
  bankAccounts() { return this.http.get<BankAccount[]>(`${this.base}/cashflow/bank-accounts`); }
  addBankAccount(a: BankAccountInput) { return this.http.post<BankAccount>(`${this.base}/cashflow/bank-accounts`, a); }
  updateBankAccount(id: number, a: BankAccountInput) { return this.http.put<BankAccount>(`${this.base}/cashflow/bank-accounts/${id}`, a); }
  deleteBankAccount(id: number) { return this.http.delete(`${this.base}/cashflow/bank-accounts/${id}`); }
  cashflowSettings() { return this.http.get<CashflowSettings>(`${this.base}/cashflow/settings`); }
  saveCashflowSettings(s: { staleAmber: number; staleRed: number; permissions: Record<string, string[]> }) { return this.http.put<CashflowSettings>(`${this.base}/cashflow/settings`, s); }
  // ── Vault (bank statements) ──
  private get vault() { return `${environment.apiUrl}/finance/vault`; }
  vaultFiles(path?: string) { return this.http.get<VaultListing>(`${this.vault}/files`, { params: path ? new HttpParams().set('path', path) : undefined }); }
  vaultDownload(fileId: number) { return this.http.get<SignedDownload>(`${this.vault}/files/${fileId}/download`); }
  vaultZip(opts: { path?: string; month?: string }) { let p = new HttpParams(); if (opts.path) p = p.set('path', opts.path); if (opts.month) p = p.set('month', opts.month); return this.http.get<SignedDownload>(`${this.vault}/folders/download-zip`, { params: p }); }
  /** Inline preview (PDF/image as a blob; spreadsheets/CSV/OFX as JSON rows or text). Open to everyone who can view statements. */
  vaultPreview(fileId: number) { return this.http.get(`${this.vault}/files/${fileId}/preview`, { responseType: 'blob' }); }
  vaultDownloadLog(fileId: number) { return this.http.get<{ file: { id: number; originalName: string; folderPath: string; downloadCount: number }; rows: VaultDownloadRow[] }>(`${this.vault}/files/${fileId}/downloads`); }
  vaultShareLinks() { return this.http.get<VaultShareLink[]>(`${this.vault}/share-links`); }
  createShareLink(s: { folderPath: string; days: number; password?: string | null; label?: string | null }) { return this.http.post<VaultShareLink>(`${this.vault}/share-links`, s); }
  revokeShareLink(id: number) { return this.http.delete(`${this.vault}/share-links/${id}`); }
  addCashLine(l: CashLineInput) { return this.http.post<Cashflow>(`${this.base}/cashflow/lines`, l); }
  updateCashLine(id: number, l: CashLineInput) { return this.http.put<Cashflow>(`${this.base}/cashflow/lines/${id}`, l); }
  deleteCashLine(id: number) { return this.http.delete<Cashflow>(`${this.base}/cashflow/lines/${id}`); }

  // ── History (paid / closed) ──
  history(f: { from?: string; to?: string; company?: string; q?: string; supplier?: string } = {}) {
    let p = new HttpParams();
    Object.entries(f).forEach(([k, v]) => { if (v) p = p.set(k, v); });
    return this.http.get<PaymentHistory>(`${this.base}/history`, { params: p });
  }
}

export interface HistoryLine { id: number; supplierName: string; amount: number; invoiceNumbers?: string; description?: string; bankName?: string; accountNumber?: string; paymentReference?: string; paidAt?: string; popDocId?: number | null; complianceKind?: string | null; complianceTitle?: string | null; }
export interface HistoryBatch {
  id: number; batchNumber: string; companyCode: string; companyName: string; paymentType: string; paymentTypeTitle: string; status: string; statusTitle: string;
  scheduledPayDate?: string; directorName?: string; directorSignedAt?: string; accountantName?: string; accountantApprovedAt?: string; preparedByName?: string; bankExportedAt?: string; paidAt?: string; closedAt?: string;
  amount: number; items: number; popDone: number; popMissing: number; lines: HistoryLine[];
}
export interface PaymentHistory { count: number; total: number; popMissing: number; companies: { code: string; name: string }[]; batches: HistoryBatch[]; }

export interface ScheduleItem {
  id: number; supplierName: string; amount: number; invoiceNumbers?: string; description?: string; bankName?: string; accountNumber?: string; branchCode?: string;
  accountHolder?: string; paymentReference?: string; paidAt?: string; prepaymentOpen: boolean; hasPop: boolean; popDocId?: number | null;
  complianceKind?: string | null; complianceTitle?: string | null;
}
export interface ScheduleBatch {
  id: number; batchNumber: string; companyCode: string; companyName: string; paymentType: string; paymentTypeTitle: string; status: string; statusTitle: string;
  scheduledPayDate: string; overdue: boolean; directorName?: string; directorSignedAt?: string; accountantName?: string; preparedByName?: string; bankExportedAt?: string; paidAt?: string;
  approvedAmount: number; approvedItems: number; popDone: number; popMissing: number; paidItems: number; paidAmount: number; openPrepayments: number; items: ScheduleItem[];
  can: { bankFile: boolean; markLoaded: boolean; markPaid: boolean; markItemPaid: boolean; uploadPop: boolean; close: boolean; reopenClosed?: boolean; reschedule: boolean };
}
export interface GeneratedScheduleLine { no: number; itemId: number; supplier: string; invoiceDate?: string | null; documentNumber: string; description?: string | null; payableBy: string; amount: number; payable: number; bank?: string | null; accountNumber?: string | null; branchCode?: string | null; reference?: string | null; decision: string; hasInvoice: boolean; }
export interface GeneratedSchedule {
  head: { batchNumber: string; company: string; companyCode: string; paymentType: string; paymentRunDate: string; preparedBy: string; generatedAt: string; total: number; totalPayable: number; count: number; missingInvoiceDates: number; missingDocNumbers: number; };
  lines: GeneratedScheduleLine[];
}
/** A document already uploaded on a pack that is still in progress. */
export interface InProgressDoc { id: number; docType: string; title: string; originalFileName?: string; textMethod?: string | null; uploadedAt: string; uploadedByName?: string; }
/** A pack still being prepared or approved — shown read-only to Treasury. stage: 0 preparing, 1 accountant, 2 director. */
export interface InProgressBatch {
  id: number; batchNumber: string; companyCode: string; companyName: string; paymentType: string; paymentTypeTitle: string; status: string; statusTitle: string;
  stage: 0 | 1 | 2; sentBack: boolean; batchDate: string; createdAt: string; submittedAt?: string | null; preparedByName?: string | null;
  accountantName?: string | null; accountantApprovedAt?: string | null; checksStatus?: string | null; returnReason?: string | null;
  requestedApproverNames?: string | null; requestedDirectorNames?: string | null;
  amount: number; itemCount: number; documentCount: number; expectedPayDate: string;
  batchDocuments: InProgressDoc[];
  items: { id: number; supplierName: string; amount: number; invoiceNumbers?: string | null; description?: string | null; complianceKind?: string | null; complianceTitle?: string | null; decisionStatus: string; documents: InProgressDoc[] }[];
}
export interface PaymentSchedule {
  payDays: string[]; nextPayDay: string; me: { bank: boolean; clerk: boolean };
  totals: { toLoad: number; toLoadCount: number; loaded: number; loadedCount: number; awaitingPop: number; awaitingPopCount: number; overdue: number; inProgress?: number; inProgressCount?: number; closed?: number; closedCount?: number };
  batches: ScheduleBatch[];
  /** Older backends don't send it. */
  inProgress?: InProgressBatch[];
}
export interface ApAgingSnapshot { id: number; companyCode: string; reportCompany?: string | null; asOfDate: string; sourceFileName?: string | null; uploadedAt: string; uploadedByName?: string | null; vendorCount: number; activeVendorCount: number; totalCurrent: number; totalOverdue: number; totalPayables: number; notes?: string | null; hasDetail?: boolean; documentCount?: number; }
export interface ApAgingExplanation { headline: string; points: string[]; actions: string[]; }
export interface ApAgingIndex { companies: { code: string; name: string }[]; snapshots: ApAgingSnapshot[]; }
export interface ApAgingVendor { id: number; code: string; name: string; currency?: string | null; current: number; d30: number; d60: number; d90: number; over90: number; overdue: number; total: number; oldestBucket: number; inPacks: number; packs?: { batchId: number; batchNumber: string; status: string }[] | null; docCount?: number; }
export interface ApAgingDocument { id: number; vendorCode?: string; vendorName?: string; docType: string; typeLabel: string; docNumber: string; docDate?: string | null; dueDate?: string | null; current: number; d30: number; d60: number; d90: number; over90: number; overdue: number; total: number; bucket: number; daysOverdue: number; packs?: { batchId: number; batchNumber: string; status: string }[] | null; }
export interface ApAgingVendorDocs { snapshot: { id: number; companyCode: string; asOfDate: string; hasDetail: boolean }; documents: ApAgingDocument[]; totals: { current: number; d30: number; d60: number; d90: number; over90: number; overdue: number; total: number }; }
export interface ApAging { snapshot: ApAgingSnapshot; buckets: { index: number; label: string; amount: number; pct: number }[]; total: number; overdue: number; vendors: ApAgingVendor[]; }
export interface ApAgingHistoryRow { asOfDate: string; id: number; current: number; d30: number; d60: number; d90: number; over90: number; overdue: number; total: number; }
export type CashSection = 'DebitOrder' | 'Monthly';
export interface CashLineInput { companyCode: string; section: CashSection; payee: string; reference?: string | null; description?: string | null; frequency?: string | null; dueDay?: number | null; amount: number; isActive: boolean; }
export interface CashLine extends CashLineInput { id: number; sortOrder: number; updatedAt?: string | null; updatedByName?: string | null; }
export interface CashBalance { id: number; companyCode: string; asAt: string; balance: number; note?: string | null; updatedByName?: string | null; updatedAt: string; }
export interface CashBatchRef { id: number; batchNumber: string; status: string; paymentType: string; batchDate: string; amount: number; approved: boolean; }
export interface CashPaymentLine { no: number; supplier: string; invoiceDate?: string | null; documentNumber: string; description?: string | null; payableBy: string; amount: number; batchNumber: string; status: string; }
export interface BankAccount { id: number; companyCode: string; bankName: string; accountNumber?: string; masked: string; accountType?: string | null; branchCode?: string | null; isActive: boolean; }
export interface BankAccountInput { companyCode: string; bankName: string; accountNumber: string; accountType?: string | null; branchCode?: string | null; isActive: boolean; }
export interface CashCapture {
  id: number; companyCode: string; asAt: string; balance: number; source: 'Statement' | 'Manual'; note?: string | null; reason?: string | null; noProof: boolean;
  vaultFileId?: number | null; fileName?: string | null; fileSize?: number | null; downloadCount: number; bankAccount?: string | null;
  capturedBy?: string | null; capturedByRole?: string | null; capturedAt: string; extractedJson?: string | null;
  /** Statement lines (bank reconciliation): null = not read; Pending | Reading | Done | Mismatch | Failed. */
  hasAccount: boolean; linesStatus?: LinesStatus | null; linesNote?: string | null; linesRead?: number | null;
}
export interface ParsedStatement {
  token: string; fileName: string; size: number; sha256: string; duplicate: boolean; duplicateFolder?: string | null;
  bankName?: string | null; accountNumber?: string | null; accountMasked?: string | null; statementDate?: string | null; closingBalance?: number | null;
  format: string; succeeded: boolean; notes: string[]; snippet?: string | null;
  matchedCompanyCode?: string | null; matchedCompanyName?: string | null; matchedBankAccountId?: number | null; status: 'Matched' | 'Needs company' | 'Needs account' | 'Failed';
}
export type LinesStatus = 'Pending' | 'Reading' | 'Done' | 'Mismatch' | 'Failed';
export interface StatementLine { id: number; date: string; description: string; reference?: string | null; amount: number; balance?: number | null; fromThisStatement: boolean; matchStatus: string; }
export interface RemittanceRef { id: number; subject?: string | null; from?: string | null; receivedAt: string; paymentDate?: string | null; paymentReference?: string | null; payer?: string | null; total?: number | null; invoiceCount: number; readBy?: string | null; companyCode?: string | null; }
export interface DepositMatch { id: number; score: number; reasons?: string | null; status: 'Suggested' | 'Confirmed'; decidedBy?: string | null; decidedAt?: string | null; remittance: RemittanceRef; }
export interface Deposit { id: number; bankAccountId: number; date: string; description: string; reference?: string | null; amount: number; matchStatus: 'Unmatched' | 'Suggested' | 'Matched' | 'Ignored'; matches: DepositMatch[]; }
export interface ReconcileView { counts: { status: string; n: number; amount: number }[]; unmatchedRemittances: number; rereading: boolean; deposits: Deposit[]; }
export interface StatementLines {
  id: number; companyCode: string; bankAccount?: string | null; linesStatus?: LinesStatus | null; linesNote?: string | null; linesRead?: number | null; linesAdded?: number | null;
  linesAt?: string | null; linesFrom?: string | null; linesTo?: string | null; moneyIn: number; moneyOut: number; lines: StatementLine[];
}
export interface StatementRead {
  token: string; fileName: string; size: number; duplicate: boolean; duplicateFolder?: string | null;
  source: 'claude' | 'parser' | 'none'; statementType?: string | null; periodStart?: string | null; periodEnd?: string | null; balanceDate?: string | null; closingBalance?: number | null;
  bankName?: string | null; accountMasked?: string | null; accountMatches?: boolean | null; otherAccountId?: number | null; currency?: string | null; notes: string[];
}
export interface CaptureInput {
  companyCode: string; bankAccountId?: number | null; balance: number; balanceDate: string; source: 'Statement' | 'Manual';
  fileToken?: string | null; accountNumber?: string | null; reason?: string | null; note?: string | null; extracted?: string | null; acceptWarnings?: boolean;
}
export interface CaptureResult { index: number; saved: boolean; captureId?: number | null; warnings: string[]; error?: string | null; }
export interface CashGrants { view: boolean; capture: boolean; delete: boolean; download: boolean; log: boolean; share: boolean; settings: boolean; role: string; }
export interface CashflowSettings {
  staleAmber: number; staleRed: number; permissions: Record<string, string[]>; canEdit: boolean;
  actions: { key: string; title: string; hint: string }[]; roles: { key: string; title: string }[]; defaults: Record<string, string[]>;
}
export interface CashCompany {
  code: string; name: string; balance?: number | null; balanceAsAt?: string | null; balanceNote?: string | null;
  balanceSource?: string | null; balanceFileId?: number | null; balanceFileName?: string | null; balanceNoProof: boolean; balanceAgeDays?: number | null; balanceBank?: string | null; balanceCapturedBy?: string | null; balanceCapturedAt?: string | null;
  /** A bank statement was uploaded for this company today. */
  statementToday?: boolean;
  payments: number; paymentsApproved: number; batchCount: number; debitOrders: number; debitOrderCount: number; monthly: number; monthlyCount: number;
  outflows: number; coverage?: number | null; closing: number;
  batches: CashBatchRef[]; paymentLines: CashPaymentLine[]; lines: CashLine[]; bankAccounts: BankAccount[];
}
export interface CashSummary {
  groupClosing: number; shortCount: number; companyCount: number; balances: number; balancesCaptured: number; oldestBalanceDate?: string | null; oldestBalanceAgeDays?: number | null;
  packs: number; packCount: number; debitOrders: number; debitOrderCompanies: number; monthly: number; monthlyCompanies: number; notCapturedWithOutflows: number;
}
export interface Cashflow {
  asAt: string; generatedAt: string; companies: CashCompany[]; canEdit: boolean; grants: CashGrants; staleAmber: number; staleRed: number; summary: CashSummary;
  totals: { balance: number; payments: number; paymentsApproved: number; debitOrders: number; monthly: number; outflows: number; coverage?: number | null; closing: number };
}
export interface SignedDownload { url: string; expiresInSeconds: number; fileName: string; files?: number; }
export interface VaultFile { id: number; folderPath: string; name: string; mimeType?: string | null; size: number; uploadedAt: string; uploadedBy?: string | null; downloadCount: number; companyCode?: string | null; linked: boolean; }
export interface VaultFolder { path: string; companyCode?: string | null; companyName?: string | null; count: number; size: number; latest: string; }
export interface VaultListing { grants: { download: boolean; log: boolean; share: boolean }; folders: VaultFolder[]; files: VaultFile[]; }
export interface VaultDownloadRow { id: number; userId?: number | null; userName: string; role?: string | null; ipAddress?: string | null; downloadedAt: string; shareLink?: string | null; }
export interface VaultShareLink { id: number; folderPath: string; label?: string | null; createdAt?: string; createdByName?: string | null; expiresAt: string; revokedAt?: string | null; downloadCount?: number; hasPassword: boolean; active?: boolean; url: string; }
export interface ExecutiveAwaiting {
  id: number; batchNumber: string; companyCode: string; companyName: string; paymentType: string; paymentTypeTitle: string; totalAmount: number; items: number; decided: number;
  preparedByName?: string; submittedAt?: string; accountantName?: string; accountantApprovedAt?: string; checksStatus?: string; forMe: boolean; waitingDays: number;
  suppliers: { supplierName: string; amount: number }[];
}
export interface ExecutiveOverview {
  generatedAt: string; me: { userId: number; isDirector: boolean; isAdmin: boolean };
  awaiting: ExecutiveAwaiting[]; awaitingForMe: number; awaitingAmount: number;
  pipeline: { status: string; title: string; count: number; amount: number }[];
  schedule: { date: string; count: number; amount: number; paid: number; loaded: number }[];
  nextPayDay: string;
  paidByMonth: { month: string; label: string; total: number; byCompany: { code: string; amount: number }[] }[];
  spendByType: { type: string; title: string; amount: number; count: number }[];
  topSuppliers: { supplier: string; amount: number; payments: number; companies: number }[];
  perCompany: { code: string; name: string; activity?: string; directorName?: string; accountantName?: string; awaitingDirector: number; awaitingDirectorCount: number; inPreparation: number; onSchedule: number; paidThisMonth: number; paidLast90: number; awaitingPop: number }[];
  signedLast30: number; signedLast30Amount: number; paidThisMonth: number; awaitingPopAmount: number;
}
