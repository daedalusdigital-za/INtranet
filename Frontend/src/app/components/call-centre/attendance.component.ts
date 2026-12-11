import { Component, Input, OnChanges, computed, inject, signal } from '@angular/core';
import { CommonModule } from '@angular/common';
import { MatIconModule } from '@angular/material/icon';
import { MatButtonModule } from '@angular/material/button';
import { MatTooltipModule } from '@angular/material/tooltip';
import { MatProgressSpinnerModule } from '@angular/material/progress-spinner';
import { MatDialog } from '@angular/material/dialog';
import { CallCentreService, CallCentreFilters, CcAttendance, CcMe, errText } from '../../services/call-centre.service';
import { LeaveRequestDialogComponent } from '../shared/leave-request-dialog/leave-request-dialog.component';

const STATE_LABEL: Record<string, string> = { in: 'In', late: 'Late', absent: 'Not in', leave: 'On leave', 'not-yet': 'Not yet', 'not-linked': 'Not linked' };

/** Today's clock-ins from the attendance device, the month per agent, and leave (applied for through the normal HR flow). */
@Component({
  selector: 'app-cc-attendance',
  standalone: true,
  imports: [CommonModule, MatIconModule, MatButtonModule, MatTooltipModule, MatProgressSpinnerModule],
  styleUrls: ['./cc-shared.scss'],
  template: `
    <div class="cc-toolbar">
      <button mat-icon-button (click)="shift(-1)" aria-label="Previous month"><mat-icon>chevron_left</mat-icon></button>
      <strong>{{ monthLabel() }}</strong>
      <button mat-icon-button (click)="shift(1)" [disabled]="isThisMonth()" aria-label="Next month"><mat-icon>chevron_right</mat-icon></button>
      @if (data()) { <span class="cc-muted">late after {{ data()!.lateAfter }}</span> }
      <span class="cc-spacer"></span>
      @if (loading()) { <mat-spinner diameter="20"></mat-spinner> }
      <button mat-flat-button color="primary" (click)="applyLeave()"><mat-icon>beach_access</mat-icon>Apply for leave</button>
    </div>
    @if (error()) { <div class="cc-card cc-empty"><mat-icon>error_outline</mat-icon>{{ error() }}</div> }
    @if (data(); as d) {
      <div class="cc-grid">
        @if (isThisMonth()) {
          <div class="cc-tiles">
            <div class="cc-tile"><span class="lbl">In on time</span><span class="val">{{ d.counts.in }}</span></div>
            <div class="cc-tile" [class.warn]="d.counts.late"><span class="lbl">Late</span><span class="val">{{ d.counts.late }}</span></div>
            <div class="cc-tile" [class.danger]="d.counts.absent"><span class="lbl">Not in</span><span class="val">{{ d.counts.absent }}</span></div>
            <div class="cc-tile"><span class="lbl">On leave</span><span class="val">{{ d.counts.leave }}</span></div>
            @if (d.counts.notLinked) { <div class="cc-tile"><span class="lbl">Not linked</span><span class="val">{{ d.counts.notLinked }}</span><span class="sub">no clock device ID on their employee record</span></div> }
          </div>
        }
        <div class="cc-card cc-scroll" style="padding:0">
          @if (!d.agents.length) { <div class="cc-empty"><mat-icon>group</mat-icon>No agents.</div> }
          @else {
          <table class="app-table cc-table">
            <thead><tr><th>Agent</th>@if (isThisMonth()) { <th>Today</th> }<th class="num">Days in</th><th class="num">Late</th>
              <th>Month</th></tr></thead>
            <tbody>
              @for (a of d.agents; track a.userId) {
                <tr>
                  <td><strong>{{ a.name }}</strong></td>
                  @if (isThisMonth()) {
                    <td><span class="cc-pill" [ngClass]="cls(a.state)">{{ label(a.state) }}</span>
                      <small>@if (a.clockIn) { {{ a.clockIn }}@if (a.clockOut) { – {{ a.clockOut }} } } @if (a.leaveType) { {{ a.leaveType }} }</small></td>
                  }
                  <td class="num">{{ a.presentDays }} / {{ a.workdays }}</td>
                  <td class="num">{{ a.lateDays }}</td>
                  <td>
                    <div class="days">
                      @for (day of monthDays(); track day) {
                        <span class="d" [ngClass]="dayCls(a, day)" [matTooltip]="dayTip(a, day)"></span>
                      }
                    </div>
                  </td>
                </tr>
              }
            </tbody>
          </table>
          }
        </div>
        <div class="cc-card">
          <h3><mat-icon>event</mat-icon>Leave this month</h3>
          @if (!d.leave.length) { <div class="cc-muted">Nobody has leave booked.</div> }
          <div class="cc-list">
            @for (l of d.leave; track l.leaveRequestId) {
              <div class="cc-item"><div class="main"><div class="title">{{ l.name }} <span class="cc-pill" [class.ok]="l.status === 'Approved'" [class.warn]="l.status !== 'Approved'">{{ l.status }}</span></div>
                <div class="meta">{{ l.leaveType }} · {{ l.startDate | date:'d MMM' }} – {{ l.endDate | date:'d MMM' }} · {{ l.daysRequested }} days</div></div></div>
            }
          </div>
        </div>
      </div>
    }
  `,
  styles: [`
    .days { display: flex; gap: 2px; flex-wrap: nowrap; }
    .d { width: 10px; height: 18px; border-radius: 2px; background: var(--color-surface-2); }
    .d.in { background: var(--color-ok); } .d.late { background: var(--color-warn); } .d.out { background: color-mix(in srgb, var(--color-danger) 40%, transparent); }
    .d.wknd { background: transparent; border: 1px dashed var(--color-line); } .d.future { opacity: .35; }
    .s-in { background: color-mix(in srgb, var(--color-ok) 15%, transparent); color: var(--color-ok); }
    .s-late { background: color-mix(in srgb, var(--color-warn) 18%, transparent); color: var(--color-warn); }
    .s-absent { background: color-mix(in srgb, var(--color-danger) 15%, transparent); color: var(--color-danger); }
    .s-leave { background: var(--color-primary-soft); color: var(--color-primary); }
  `],
})
export class AttendanceComponent implements OnChanges {
  @Input({ required: true }) me!: CcMe;
  @Input() filters: CallCentreFilters = {};

  private api = inject(CallCentreService);
  private dialog = inject(MatDialog);
  data = signal<CcAttendance | null>(null);
  loading = signal(false);
  error = signal<string | null>(null);
  month = signal(this.key(new Date()));

  monthLabel = computed(() => { const [y, m] = this.month().split('-').map(Number); return new Date(y, m - 1, 1).toLocaleDateString('en-ZA', { month: 'long', year: 'numeric' }); });
  isThisMonth = computed(() => this.month() === this.key(new Date()));
  monthDays = computed(() => {
    const [y, m] = this.month().split('-').map(Number); const n = new Date(y, m, 0).getDate();
    return Array.from({ length: n }, (_, i) => `${this.month()}-${String(i + 1).padStart(2, '0')}`);
  });

  private key(d: Date): string { return `${d.getFullYear()}-${String(d.getMonth() + 1).padStart(2, '0')}`; }
  ngOnChanges(): void { this.load(); }
  shift(n: number): void { const [y, m] = this.month().split('-').map(Number); this.month.set(this.key(new Date(y, m - 1 + n, 1))); this.load(); }

  load(): void {
    this.loading.set(true); this.error.set(null);
    this.api.attendance(this.month(), this.filters.agentId).subscribe({
      next: d => { this.data.set(d); this.loading.set(false); },
      error: e => { this.error.set(errText(e)); this.loading.set(false); },
    });
  }

  label(s: string): string { return STATE_LABEL[s] ?? s; }
  cls(s: string): string { return 's-' + s; }
  private rec(a: CcAttendance['agents'][number], day: string) { return a.days.find(x => (x.date ?? '').startsWith(day)); }
  dayCls(a: CcAttendance['agents'][number], day: string): string {
    const dt = new Date(day + 'T00:00:00'); const wd = dt.getDay();
    if (dt > new Date()) return 'future';
    const r = this.rec(a, day);
    if (r?.in) return r.late ? 'late' : 'in';
    if (wd === 0 || wd === 6) return 'wknd';
    return a.state === 'not-linked' ? '' : 'out';
  }
  dayTip(a: CcAttendance['agents'][number], day: string): string {
    const r = this.rec(a, day); const d = new Date(day + 'T00:00:00').toLocaleDateString('en-ZA', { weekday: 'short', day: 'numeric', month: 'short' });
    return r?.in ? `${d}: ${r.in}${r.out ? ' – ' + r.out : ''}${r.late ? ' (late)' : ''}` : `${d}: no clock-in`;
  }

  applyLeave(): void {
    this.dialog.open(LeaveRequestDialogComponent, { width: '900px', autoFocus: false, panelClass: 'no-scroll-dialog' })
      .afterClosed().subscribe(() => this.load());
  }
}
