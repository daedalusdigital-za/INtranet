import { Pipe, PipeTransform } from '@angular/core';

/**
 * Hides things that look like secrets in one-line previews (message lists, notification
 * dropdowns): API keys and tokens, MAC addresses, and "password: …" style values.
 * The full text is still there when the person opens the conversation (design review Dec 2026).
 */
const PATTERNS: RegExp[] = [
  // "password: hunter2", "pwd=...", "secret: ...", "api key: ..."
  /\b(pass(?:word)?|pwd|secret|api[ _-]?key|token|pin)\b(\s*[:=]\s*|\s+is\s+)(\S+)/gi,
  // MAC addresses: 00:1A:2B:3C:4D:5E or 00-1A-2B-3C-4D-5E
  /\b(?:[0-9A-Fa-f]{2}[:-]){5}[0-9A-Fa-f]{2}\b/g,
  // Well-known key prefixes (Google, OpenAI/Anthropic, GitHub, Slack, AWS)
  /\b(?:AIza[0-9A-Za-z_-]{20,}|sk-[0-9A-Za-z_-]{16,}|gh[pousr]_[0-9A-Za-z]{20,}|xox[abprs]-[0-9A-Za-z-]{10,}|AKIA[0-9A-Z]{16})\b/g,
  // Long random-looking runs (24+ chars mixing letters and digits): keys, tokens, hashes
  /\b(?=[0-9A-Za-z_\-+/=]*\d)(?=[0-9A-Za-z_\-+/=]*[A-Za-z])[0-9A-Za-z_\-+/=]{24,}\b/g,
];

function hide(value: string): string {
  return value.length <= 4 ? '••••' : value.slice(0, 4) + '••••';
}

export function maskSecrets(text: string | null | undefined): string {
  if (!text) return text ?? '';
  let out = text;
  out = out.replace(PATTERNS[0], (_m, label: string, sep: string, value: string) => label + sep + '••••');
  for (const re of PATTERNS.slice(1)) out = out.replace(re, m => hide(m));
  return out;
}

@Pipe({ name: 'maskSecrets', standalone: true })
export class MaskSecretsPipe implements PipeTransform {
  transform(text: string | null | undefined): string { return maskSecrets(text); }
}
