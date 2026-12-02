import { Injectable, signal } from '@angular/core';

/** What Welly searches an archive for: subject words and/or a sender (name or address). */
export interface ArchiveQuery { subject: string; from: string; }

/** One hit from GET /api/archives/search. folderPath + index open it with /api/archives/message. */
export interface ArchiveHit {
  folderPath: string; folderName: string; index: number;
  subject: string; from: string; fromEmail: string; to: string; date?: string; hasAttachments: boolean;
}
export interface ArchiveSearchResult {
  total: number; shown: number; scanned: number; timedOut: boolean; seconds: number; items: ArchiveHit[];
}

const EMAIL = /[\w.+'-]+@[\w-]+(?:\.[\w-]+)+/i;
const SUBJECT_CUE = /\b(?:about|subject(?:\s+line)?|titled|regarding|re|containing|mentioning|with subject|called)\s*[:\-]?\s+/i;
const FILLER = /\b(?:please|can|could|you|welly|find|search|look|looking|for|show|me|list|get|give|all|any|the|an|a|my|of|e-?mails?|mails?|messages?|in|this|that|archive|mailbox|pst|sent|received|by|which|are|is|there|that|with|was|were)\b/gi;

/**
 * Read "emails from john@acme.co.za about invoice 1234" style text into a subject and a sender.
 * An address anywhere is the sender; "from X" names one; quoted text or "about / subject X" is the subject.
 * Whatever is left after dropping filler words counts as the subject.
 */
export function parseArchiveQuery(text: string): ArchiveQuery {
  let t = ` ${(text || '').trim()} `;
  let subject = '';
  let from = '';

  const quoted = t.match(/["“']([^"”']{2,})["”']/);
  if (quoted) { subject = quoted[1].trim(); t = t.replace(quoted[0], ' '); }

  const addr = t.match(EMAIL);
  if (addr) { from = addr[0]; t = t.replace(addr[0], ' '); t = t.replace(/\b(?:from|sent by|by|sender)\b\s*:?/i, ' '); }

  if (!subject) {
    const cue = t.match(SUBJECT_CUE);
    if (cue && cue.index !== undefined) {
      const after = t.slice(cue.index + cue[0].length);
      const cut = after.search(/\bfrom\b/i);
      subject = (cut >= 0 ? after.slice(0, cut) : after).trim();
      t = t.slice(0, cue.index) + ' ' + (cut >= 0 ? after.slice(cut) : '');
    }
  }

  if (!from) {
    const f = t.match(/\b(?:from|sent by|by|sender(?:\s+is)?)\s+(.+?)(?=\s+(?:about|subject|titled|regarding|containing|mentioning|with|in|on|since|before|after)\b|[?.!,]|\s*$)/i);
    if (f) { from = f[1].trim(); t = t.replace(f[0], ' '); }
  }

  if (!subject) subject = t.replace(FILLER, ' ');
  const clean = (s: string) => s.replace(/[?!.,;:]+$/g, '').replace(/^[\s:,-]+/, '').replace(/\s+/g, ' ').trim();
  return { subject: clean(subject), from: clean(from).replace(/^(?:the|a)\s+/i, '') };
}

/** True when a chat line asks to find emails (so Welly searches the open archive instead of guessing). */
export function looksLikeArchiveSearch(text: string): boolean {
  const t = (text || '').toLowerCase();
  if (EMAIL.test(t) && /\b(find|search|show|look|list|get|any|e-?mails?|mails?|messages?|from)\b/.test(t)) return true;
  if (/\b(find|search|look\s+for|look\s+up)\b/.test(t)) return true;
  return /\b(e-?mails?|mails?|messages?)\b/.test(t) && /\b(show|list|get|any|from|sent by|about|subject|titled|regarding)\b/.test(t);
}

export interface ArchiveSearchOutcome { ok: boolean; summary: string; query: ArchiveQuery; result?: ArchiveSearchResult; }

/**
 * Links the Welly chat to the archive open on the Email archives page. The page registers a search
 * handler while an archive is open (it holds the archive password, so the gate stays the same);
 * the chat calls search() and the page shows the hits in its list.
 */
@Injectable({ providedIn: 'root' })
export class ArchiveWellyBridge {
  /** Label of the open archive, e.g. "SA Wellness · info@sawellness archive.pst"; null when none is open. */
  readonly openArchive = signal<string | null>(null);
  private handler: ((q: ArchiveQuery) => Promise<ArchiveSearchOutcome>) | null = null;

  register(label: string, handler: (q: ArchiveQuery) => Promise<ArchiveSearchOutcome>): void {
    this.handler = handler;
    this.openArchive.set(label);
  }

  unregister(): void { this.handler = null; this.openArchive.set(null); }

  search(text: string): Promise<ArchiveSearchOutcome> | null {
    if (!this.handler) return null;
    return this.handler(parseArchiveQuery(text));
  }
}
