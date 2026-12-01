import { Pipe, PipeTransform } from '@angular/core';

/**
 * One money format for the whole of Finance (review: amounts showed as "R 193K", "R 193 021" and
 * "R193,021", and some tables dropped the R). South African style: R, a space, digits grouped by
 * spaces, a decimal point; negatives with a real minus sign.
 *
 *   {{ 193021 | zar }}        → R 193 021
 *   {{ 193021.5 | zar:2 }}    → R 193 021.50
 *   {{ -1234 | zar }}         → −R 1 234
 *   {{ null | zar }}          → —
 *
 * Pair with the `.money` class (or any table cell already using tabular figures) so columns line up.
 */
export function formatZar(value: number | string | null | undefined, decimals = 0): string {
  if (value === null || value === undefined || value === '') return '—';
  const n = typeof value === 'number' ? value : Number(value);
  if (!isFinite(n)) return '—';
  const fixed = Math.abs(n).toFixed(decimals);
  const [whole, frac] = fixed.split('.');
  const grouped = whole.replace(/\B(?=(\d{3})+(?!\d))/g, ' '); // non-breaking space between groups
  const body = 'R ' + grouped + (frac ? '.' + frac : '');
  // Treat values that round to zero as zero, so "−R 0" never shows.
  return n < 0 && Number(fixed) !== 0 ? '−' + body : body;
}

@Pipe({ name: 'zar', standalone: true })
export class ZarPipe implements PipeTransform {
  transform(value: number | string | null | undefined, decimals = 0): string {
    return formatZar(value, decimals);
  }
}
