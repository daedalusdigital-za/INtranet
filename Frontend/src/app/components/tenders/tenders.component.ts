import { Component, OnInit, OnDestroy, ViewChild, ViewChildren, QueryList, ElementRef, AfterViewChecked } from '@angular/core';
import { CommonModule, CurrencyPipe, DatePipe, DecimalPipe, TitleCasePipe } from '@angular/common';
import { FormsModule, ReactiveFormsModule, FormBuilder, FormGroup, Validators } from '@angular/forms';
import { HttpClient } from '@angular/common/http';
import { MatCardModule } from '@angular/material/card';
import { MatTabsModule, MatTabGroup } from '@angular/material/tabs';
import { MatTableModule, MatTableDataSource } from '@angular/material/table';
import { MatPaginatorModule, MatPaginator } from '@angular/material/paginator';
import { MatSortModule, MatSort } from '@angular/material/sort';
import { MatButtonModule } from '@angular/material/button';
import { MatIconModule } from '@angular/material/icon';
import { MatMenuModule } from '@angular/material/menu';
import { MatFormFieldModule } from '@angular/material/form-field';
import { MatInputModule } from '@angular/material/input';
import { MatSelectModule } from '@angular/material/select';
import { MatDatepickerModule } from '@angular/material/datepicker';
import { MatNativeDateModule } from '@angular/material/core';
import { MatDialogModule, MatDialog } from '@angular/material/dialog';
import { MatProgressSpinnerModule } from '@angular/material/progress-spinner';
import { MatChipsModule } from '@angular/material/chips';
import { MatTooltipModule } from '@angular/material/tooltip';
import { MatBadgeModule } from '@angular/material/badge';
import { MatExpansionModule } from '@angular/material/expansion';
import { MatProgressBarModule } from '@angular/material/progress-bar';
import { MatDividerModule } from '@angular/material/divider';
import { MatSliderModule } from '@angular/material/slider';
import { DomSanitizer, SafeResourceUrl } from '@angular/platform-browser';
import { Subject, forkJoin, timeout } from 'rxjs';
import { takeUntil } from 'rxjs/operators';
import { TenderService, Tender, TenderStats, ComplianceDocument, ComplianceSummary, CalendarEvent, TenderBOQItem, TenderTeamMember, TenderDocument, TenderReminder } from '../../services/tender.service';
import { ArtworkService, ArtworkFile as ArtworkFileApi, ArtworkAnnotation as ArtworkAnnotationApi } from '../../services/artwork.service';
import { AuthService } from '../../services/auth.service';
import { ToastService } from '../../ui/toast.service';
import { TenderDetailDialogComponent } from './tender-detail-dialog.component';
import { ComplianceDialogComponent } from './compliance-dialog.component';
import { NavbarComponent } from '../shared/navbar/navbar.component';
import { ConfirmService } from '../../ui/confirm.service';
import { PageHeaderComponent } from '../../ui/page-header/page-header.component';
import { SkeletonRowsComponent } from '../../ui/skeleton-rows/skeleton-rows.component';
import { EmptyStateComponent } from '../../ui/empty-state/empty-state.component';
import { ChipTone, StatusChipComponent } from '../../ui/status-chip/status-chip.component';
import { confettiBurst } from '../../ui/confetti';
import { companyLogo } from '../../core/company-logos';

interface Company {
  code: string;
  name: string;
  color: string;
}

interface ArtworkAnnotation {
  id: number;
  type: 'note' | 'highlight' | 'arrow';
  x: number;
  y: number;
  text: string;
  color: string;
  createdAt: Date;
  createdBy?: string;
}

interface ArtworkFile {
  id: number;
  fileName: string;
  fileType: 'pdf' | 'image';
  fileSize: number;
  companyCode: string;
  category: string;
  tenderNumber?: string;
  tenderId?: number;
  notes?: string;
  uploadedAt: Date;
  uploadedBy?: string;
  annotations: ArtworkAnnotation[];
  sentToMarketing: boolean;
  sentToMarketingAt?: Date;
  safeUrl?: SafeResourceUrl;
  blobUrl?: string;
}

@Component({
  selector: 'app-tenders',
  standalone: true,
  imports: [
    CommonModule,
    FormsModule,
    ReactiveFormsModule,
    MatCardModule,
    MatTabsModule,
    MatTableModule,
    MatPaginatorModule,
    MatSortModule,
    MatButtonModule,
    MatIconModule,
    MatMenuModule,
    MatFormFieldModule,
    MatInputModule,
    MatSelectModule,
    MatDatepickerModule,
    MatNativeDateModule,
    MatDialogModule,
    MatProgressSpinnerModule,
    MatChipsModule,
    MatTooltipModule,
    MatBadgeModule,
    MatExpansionModule,
    MatProgressBarModule,
    MatDividerModule,
    MatSliderModule,
    CurrencyPipe,
    DatePipe,
    DecimalPipe,
    TitleCasePipe,
    NavbarComponent,
    PageHeaderComponent,
    SkeletonRowsComponent,
    EmptyStateComponent,
    StatusChipComponent
  ],
  template: `
    <app-navbar></app-navbar>
    <div class="tenders-container">
      <app-page-header class="tenders-page-header" [crumbs]="['Operations', 'Tenders']" title="Tenders"
                       [subtitle]="stats
                         ? 'Win rate ' + (stats.winRate || 0) + '% · ' + ((stats.totalValueAwarded || 0) | currency:'ZAR':'symbol':'1.0-0') + ' awarded'
                         : (loading ? 'Loading…' : '')">
        <button mat-flat-button color="primary" (click)="openCreateTender()">
          <mat-icon>add</mat-icon>Create tender
        </button>
      </app-page-header>

      <!-- Top Stats Widgets: only on the tenders list; the other tabs got the same six cards
           above their own content (design review Dec 2026) -->
      @if (selectedTab === 0) {
      <div class="stats-row">
        <mat-card class="stat-card active" (click)="filterByStatus(null)">
          <div class="stat-icon"><mat-icon>description</mat-icon></div>
          <div class="stat-content">
            <div class="stat-value">{{ stats?.activeTenders || 0 }}</div>
            <div class="stat-label">Active Tenders</div>
          </div>
        </mat-card>
        <mat-card class="stat-card closing" (click)="filterByClosingWeek()">
          <div class="stat-icon"><mat-icon>schedule</mat-icon></div>
          <div class="stat-content">
            <div class="stat-value">{{ stats?.closingThisWeek || 0 }}</div>
            <div class="stat-label">Closing This Week</div>
          </div>
        </mat-card>
        <mat-card class="stat-card compliance" (click)="selectedTab = 1">
          <div class="stat-icon"><mat-icon>warning</mat-icon></div>
          <div class="stat-content">
            <div class="stat-value">{{ stats?.complianceExpiring || 0 }}</div>
            <div class="stat-label">Compliance Expiring</div>
          </div>
        </mat-card>
        <mat-card class="stat-card awarded">
          <div class="stat-icon"><mat-icon>emoji_events</mat-icon></div>
          <div class="stat-content">
            <div class="stat-value">{{ stats?.awardedYTD || 0 }}</div>
            <div class="stat-label">Awarded YTD</div>
          </div>
        </mat-card>
        <mat-card class="stat-card lost">
          <div class="stat-icon"><mat-icon>thumb_down</mat-icon></div>
          <div class="stat-content">
            <div class="stat-value">{{ stats?.lostYTD || 0 }}</div>
            <div class="stat-label">Lost YTD</div>
          </div>
        </mat-card>
        <!-- Overdue: drafts whose closing date has passed (worked out here from the loaded list) -->
        <mat-card class="stat-card overdue" [class.has-overdue]="overdueCount > 0" (click)="filterOverdue()"
                  matTooltip="Tenders still being prepared whose closing date has passed">
          <div class="stat-icon"><mat-icon>event_busy</mat-icon></div>
          <div class="stat-content">
            <div class="stat-value">{{ overdueCount }}</div>
            <div class="stat-label">Expired, not submitted</div>
          </div>
        </mat-card>
      </div>
      }

      <!-- Main Tabs -->
      <mat-tab-group [(selectedIndex)]="selectedTab" animationDuration="200ms">
        <!-- Active Tenders Tab -->
        <mat-tab>
          <ng-template mat-tab-label>
            <mat-icon class="tab-icon">description</mat-icon>
            Active Tenders
          </ng-template>
          
          <div class="tab-content">
            <!-- Filters -->
            <mat-card class="filter-card">
              <div class="filter-row">
                <mat-form-field appearance="outline">
                  <mat-label>Search</mat-label>
                  <input matInput [(ngModel)]="searchTerm" placeholder="Tender # or Title" (keyup.enter)="applyFilters()">
                  <mat-icon matSuffix>search</mat-icon>
                </mat-form-field>
                <mat-form-field appearance="outline">
                  <mat-label>Company</mat-label>
                  <mat-select [(ngModel)]="selectedCompany" (selectionChange)="applyFilters()">
                    <mat-option value="">All Companies</mat-option>
                    @for (company of companies; track company.code) {
                      <mat-option [value]="company.code">
                        <span class="company-badge" [style.background-color]="company.color"></span>
                        {{ company.name }}
                      </mat-option>
                    }
                  </mat-select>
                </mat-form-field>
                <mat-form-field appearance="outline">
                  <mat-label>Province</mat-label>
                  <mat-select [(ngModel)]="selectedProvince" (selectionChange)="applyFilters()">
                    <mat-option value="">All Provinces</mat-option>
                    @for (prov of provinces; track prov) {
                      <mat-option [value]="prov">{{ prov }}</mat-option>
                    }
                  </mat-select>
                </mat-form-field>
                <mat-form-field appearance="outline">
                  <mat-label>Status</mat-label>
                  <mat-select [(ngModel)]="selectedStatus" (selectionChange)="applyFilters()">
                    <mat-option value="">All Statuses</mat-option>
                    @for (status of statuses; track status.value) {
                      <mat-option [value]="status.value">
                        <span class="status-dot" [style.background-color]="status.color"></span>
                        {{ status.label }}
                      </mat-option>
                    }
                  </mat-select>
                </mat-form-field>
                <mat-form-field appearance="outline">
                  <mat-label>Department</mat-label>
                  <mat-select [(ngModel)]="selectedDepartment" (selectionChange)="applyFilters()">
                    <mat-option value="">All Departments</mat-option>
                    @for (dept of departments; track dept) {
                      <mat-option [value]="dept">{{ dept }}</mat-option>
                    }
                  </mat-select>
                </mat-form-field>
                <button aria-label="Apply Filters" mat-icon-button color="primary" (click)="applyFilters()" matTooltip="Apply Filters">
                  <mat-icon>filter_list</mat-icon>
                </button>
                <button aria-label="Clear Filters" mat-icon-button (click)="clearFilters()" matTooltip="Clear Filters">
                  <mat-icon>clear</mat-icon>
                </button>
              </div>
            </mat-card>

            @if (overdueCount > 0 || showOverdueOnly) {
              <div class="quick-filter-row">
                <button type="button" class="quick-chip overdue" [class.on]="showOverdueOnly" (click)="showOverdueOnly ? clearFilters() : filterOverdue()">
                  <mat-icon>event_busy</mat-icon>
                  Expired
                  <span class="quick-count">{{ overdueCount }}</span>
                  @if (showOverdueOnly) { <mat-icon class="quick-x">close</mat-icon> }
                </button>
              </div>
            }

            <!-- Tenders Table -->
            @if (loading) {
              <mat-card class="table-card">
                <app-skeleton-rows [rows]="8" [avatar]="false"></app-skeleton-rows>
              </mat-card>
            } @else {
              <mat-card class="table-card">
                <table mat-table [dataSource]="tendersDataSource" matSort class="tenders-table">
                  <!-- Company Column -->
                  <ng-container matColumnDef="companyCode">
                    <th mat-header-cell *matHeaderCellDef mat-sort-header>Company</th>
                    <td mat-cell *matCellDef="let tender">
                      @if (hasCompanyLogo(tender.companyCode)) {
                        <span class="company-logo-chip" [matTooltip]="getCompanyName(tender.companyCode)">
                          <img [src]="logoFor(tender.companyCode)" [alt]="getCompanyName(tender.companyCode)" loading="lazy">
                        </span>
                      } @else {
                        <span class="company-chip" [style.background-color]="getCompanyColor(tender.companyCode)">
                          {{ tender.companyCode }}
                        </span>
                      }
                    </td>
                  </ng-container>

                  <!-- Tender Number Column -->
                  <ng-container matColumnDef="tenderNumber">
                    <th mat-header-cell *matHeaderCellDef mat-sort-header>Tender #</th>
                    <td mat-cell *matCellDef="let tender">
                      <a class="tender-link" (click)="openTenderDetail(tender)">{{ tender.tenderNumber }}</a>
                    </td>
                  </ng-container>

                  <!-- Title Column -->
                  <ng-container matColumnDef="title">
                    <th mat-header-cell *matHeaderCellDef mat-sort-header>Title</th>
                    <td mat-cell *matCellDef="let tender">
                      <div class="title-cell">
                        <span class="tender-title" [title]="tender.title">{{ tender.title }}</span>
                        <span class="tender-dept">{{ tender.issuingDepartment }}</span>
                      </div>
                    </td>
                  </ng-container>

                  <!-- Province Column -->
                  <ng-container matColumnDef="province">
                    <th mat-header-cell *matHeaderCellDef mat-sort-header>Province</th>
                    <td mat-cell *matCellDef="let tender">{{ tender.province || '-' }}</td>
                  </ng-container>

                  <!-- Clerk Column -->
                  <ng-container matColumnDef="clerk">
                    <th mat-header-cell *matHeaderCellDef mat-sort-header>Clerk</th>
                    <td mat-cell *matCellDef="let tender">{{ tender.contactPerson || '-' }}</td>
                  </ng-container>

                  <!-- Closing Date Column -->
                  <ng-container matColumnDef="closingDate">
                    <th mat-header-cell *matHeaderCellDef mat-sort-header>Closing</th>
                    <td mat-cell *matCellDef="let tender">
                      @let daysLeft = getDaysUntilClosing(tender.closingDate);
                      <div class="closing-wrap">
                        <svg viewBox="0 0 36 36" aria-hidden="true" [attr.class]="'countdown-ring ' + ringTone(daysLeft)">
                          <circle class="ring-track" cx="18" cy="18" r="15.9" />
                          <circle class="ring-fill" cx="18" cy="18" r="15.9" pathLength="100"
                                  [attr.stroke-dasharray]="ringFill(daysLeft) + ' 100'" />
                          <text x="18" y="18" class="ring-text" text-anchor="middle" dominant-baseline="central">{{ ringLabel(daysLeft) }}</text>
                        </svg>
                        <div class="closing-cell" [class.urgent]="daysLeft <= 7">
                          <span class="closing-date">{{ tender.closingDate | date:'dd MMM yyyy' }}</span>
                          <span class="days-left">{{ daysLabel(daysLeft) }}</span>
                        </div>
                      </div>
                    </td>
                  </ng-container>

                  <!-- Status Column -->
                  <ng-container matColumnDef="status">
                    <th mat-header-cell *matHeaderCellDef mat-sort-header>Status</th>
                    <td mat-cell *matCellDef="let tender">
                      @if (isOverdue(tender)) {
                        <app-status-chip status="Expired" tone="danger"
                                         [matTooltip]="'Closing date passed while still ' + tender.status + ' — never submitted'"></app-status-chip>
                      } @else {
                        <app-status-chip [status]="tender.status" [tone]="getStatusTone(tender.status)"></app-status-chip>
                      }
                    </td>
                  </ng-container>

                  <!-- Samples Column -->
                  <ng-container matColumnDef="samples">
                    <th mat-header-cell *matHeaderCellDef mat-sort-header>Samples</th>
                    <td mat-cell *matCellDef="let tender">
                      <app-status-chip [status]="tender.samplesStatus || 'Not Started'" [tone]="progressTone(tender.samplesStatus)"></app-status-chip>
                    </td>
                  </ng-container>

                  <!-- Artwork Column -->
                  <ng-container matColumnDef="artwork">
                    <th mat-header-cell *matHeaderCellDef mat-sort-header>Artwork</th>
                    <td mat-cell *matCellDef="let tender">
                      <app-status-chip [status]="tender.artworkStatus || 'Not Started'" [tone]="progressTone(tender.artworkStatus)"></app-status-chip>
                    </td>
                  </ng-container>

                  <!-- Actions Column -->
                  <ng-container matColumnDef="actions">
                    <th mat-header-cell *matHeaderCellDef>Actions</th>
                    <td mat-cell *matCellDef="let tender">
                      <button aria-label="Actions" mat-icon-button [matMenuTriggerFor]="tenderMenu" matTooltip="Actions">
                        <mat-icon>more_vert</mat-icon>
                      </button>
                      <mat-menu #tenderMenu="matMenu">
                        <button mat-menu-item (click)="openTenderDetail(tender)">
                          <mat-icon>visibility</mat-icon> View Details
                        </button>
                        <button mat-menu-item (click)="editTender(tender)">
                          <mat-icon>edit</mat-icon> Edit
                        </button>
                        <mat-divider></mat-divider>
                        <button mat-menu-item [matMenuTriggerFor]="statusMenu">
                          <mat-icon>swap_horiz</mat-icon> Change Status
                        </button>
                        <button mat-menu-item [matMenuTriggerFor]="workflowMenu">
                          <mat-icon>account_tree</mat-icon> Update Workflow
                        </button>
                        <mat-divider></mat-divider>
                        <button mat-menu-item (click)="openReminderDialog(tender)">
                          <mat-icon>notifications_active</mat-icon> Set Reminder
                        </button>
                        <mat-divider></mat-divider>
                        <button mat-menu-item (click)="deleteTender(tender)" class="delete-action">
                          <mat-icon>delete</mat-icon> Delete
                        </button>
                      </mat-menu>
                      <mat-menu #statusMenu="matMenu">
                        @for (status of statuses; track status.value) {
                          <button mat-menu-item (click)="updateTenderStatus(tender, status.value)">
                            <span class="status-dot" [style.background-color]="status.color"></span>
                            {{ status.label }}
                          </button>
                        }
                      </mat-menu>
                      <mat-menu #workflowMenu="matMenu">
                        @for (workflow of workflowStatuses; track workflow) {
                          <button mat-menu-item (click)="updateTenderWorkflow(tender, workflow)">
                            {{ workflow }}
                          </button>
                        }
                      </mat-menu>
                    </td>
                  </ng-container>

                  <tr mat-header-row *matHeaderRowDef="displayedColumns"></tr>
                  <tr mat-row *matRowDef="let row; columns: displayedColumns;" (click)="openTenderDetail(row)"></tr>
                  <tr class="mat-mdc-row" *matNoDataRow>
                    <td class="mat-mdc-cell" [attr.colspan]="displayedColumns.length">
                      @if (searchTerm || selectedCompany || selectedProvince || selectedStatus || selectedDepartment || showOverdueOnly) {
                        <app-empty-state icon="filter_alt_off" title="No tenders match these filters"
                                         message="Try another company, province, status or department, or clear the filters.">
                          <button mat-stroked-button (click)="clearFilters()">Clear the filters</button>
                        </app-empty-state>
                      } @else {
                        <app-empty-state icon="description" title="No tenders yet"
                                         message="Tenders you create show here with their closing dates and status.">
                          <button mat-stroked-button (click)="openCreateTender()"><mat-icon>add</mat-icon>Create tender</button>
                        </app-empty-state>
                      }
                    </td>
                  </tr>
                </table>
                <mat-paginator [pageSizeOptions]="[10, 25, 50]" showFirstLastButtons></mat-paginator>
              </mat-card>
            }
          </div>
        </mat-tab>

        <!-- Compliance Vault Tab -->
        <mat-tab>
          <ng-template mat-tab-label>
            <mat-icon class="tab-icon">verified_user</mat-icon>
            Compliance Vault
            @if (stats && stats.complianceExpiring) {
              <span class="badge warn">{{ stats.complianceExpiring }}</span>
            }
          </ng-template>
          
          <div class="tab-content">
            <!-- Compliance Summary Cards -->
            <div class="compliance-summary">
              <mat-card class="compliance-stat valid">
                <mat-icon>check_circle</mat-icon>
                <div class="value">{{ complianceSummary?.valid || 0 }}</div>
                <div class="label">Valid</div>
              </mat-card>
              <mat-card class="compliance-stat expiring">
                <mat-icon>schedule</mat-icon>
                <div class="value">{{ complianceSummary?.expiring || 0 }}</div>
                <div class="label">Expiring Soon</div>
              </mat-card>
              <mat-card class="compliance-stat warning">
                <mat-icon>warning</mat-icon>
                <div class="value">{{ complianceSummary?.warning || 0 }}</div>
                <div class="label">Warning</div>
              </mat-card>
              <mat-card class="compliance-stat expired">
                <mat-icon>error</mat-icon>
                <div class="value">{{ complianceSummary?.expired || 0 }}</div>
                <div class="label">Expired</div>
              </mat-card>
            </div>

            <div class="compliance-actions">
              <button mat-raised-button color="primary" (click)="openAddCompliance()">
                <mat-icon>add</mat-icon> Add Document
              </button>
              <button mat-stroked-button (click)="checkComplianceAlerts()">
                <mat-icon>notification_important</mat-icon> Check Alerts
              </button>
            </div>

            <!-- Compliance by Company -->
            <div class="compliance-grid">
              @for (company of companies; track company.code) {
                <mat-card class="company-compliance-card">
                  <mat-card-header>
                    <span class="company-indicator" [style.background-color]="company.color"></span>
                    <mat-card-title>{{ company.name }}</mat-card-title>
                  </mat-card-header>
                  <mat-card-content>
                    <div class="doc-types">
                      @for (docType of documentTypes; track docType.value) {
                        @if (getComplianceDoc(company.code, docType.value); as doc) {
                          <div class="doc-row" [class]="'status-' + doc.computedStatus.toLowerCase()">
                            <div class="doc-info">
                              <mat-icon>{{ docType.icon }}</mat-icon>
                              <span class="doc-name">{{ docType.label }}</span>
                            </div>
                            <div class="doc-status">
                              <span class="expiry">{{ doc.expiryDate | date:'dd MMM yyyy' }}</span>
                              <span class="days-badge" [class]="doc.computedStatus.toLowerCase()">
                                {{ doc.daysLeft >= 0 ? doc.daysLeft + ' days' : 'EXPIRED' }}
                              </span>
                            </div>
                            <button aria-label="More actions" mat-icon-button [matMenuTriggerFor]="docMenu" (click)="$event.stopPropagation()">
                              <mat-icon>more_vert</mat-icon>
                            </button>
                            <mat-menu #docMenu="matMenu">
                              <button mat-menu-item (click)="previewComplianceDoc(doc)" [disabled]="!isPdfFile(doc)">
                                <mat-icon>picture_as_pdf</mat-icon> Preview PDF
                              </button>
                              <button mat-menu-item (click)="viewComplianceDoc(doc)">
                                <mat-icon>visibility</mat-icon> View Details
                              </button>
                              <button mat-menu-item (click)="downloadComplianceDoc(doc)">
                                <mat-icon>download</mat-icon> Download
                              </button>
                              <button mat-menu-item (click)="editComplianceDoc(doc)">
                                <mat-icon>edit</mat-icon> Update
                              </button>
                            </mat-menu>
                          </div>
                        } @else {
                          <div class="doc-row missing">
                            <div class="doc-info">
                              <mat-icon>{{ docType.icon }}</mat-icon>
                              <span class="doc-name">{{ docType.label }}</span>
                            </div>
                            <span class="missing-badge">Not Uploaded</span>
                            <button aria-label="Add" mat-icon-button (click)="openAddCompliance(company.code, docType.value)">
                              <mat-icon>add_circle</mat-icon>
                            </button>
                          </div>
                        }
                      }
                    </div>
                  </mat-card-content>
                </mat-card>
              }
            </div>
          </div>
        </mat-tab>

        <!-- Calendar Tab -->
        <mat-tab>
          <ng-template mat-tab-label>
            <mat-icon class="tab-icon">calendar_month</mat-icon>
            Calendar
          </ng-template>
          
          <div class="tab-content">
            <mat-card class="calendar-card">
              <mat-card-header>
                <mat-card-title>
                  <button aria-label="Previous" mat-icon-button (click)="prevMonth()"><mat-icon>chevron_left</mat-icon></button>
                  {{ calendarMonth | date:'MMMM yyyy' }}
                  <button aria-label="Next" mat-icon-button (click)="nextMonth()"><mat-icon>chevron_right</mat-icon></button>
                </mat-card-title>
                <div class="calendar-legend">
                  <span class="legend-item closing"><span class="dot"></span> Closing</span>
                  <span class="legend-item briefing"><span class="dot"></span> Briefing</span>
                  <span class="legend-item site-visit"><span class="dot"></span> Site Visit</span>
                  <span class="legend-item clarification"><span class="dot"></span> Clarification</span>
                  <span class="legend-item evaluation"><span class="dot"></span> Evaluation</span>
                  <button mat-raised-button color="primary" class="create-reminder-btn" (click)="openReminderDialog()">
                    <mat-icon>notification_add</mat-icon> Create Reminder
                  </button>
                </div>
              </mat-card-header>
              <mat-card-content>
                <div class="calendar-grid">
                  <div class="day-header">Sun</div>
                  <div class="day-header">Mon</div>
                  <div class="day-header">Tue</div>
                  <div class="day-header">Wed</div>
                  <div class="day-header">Thu</div>
                  <div class="day-header">Fri</div>
                  <div class="day-header">Sat</div>
                  @for (day of calendarDays; track $index) {
                    <div class="calendar-day" [class.other-month]="!day.currentMonth" [class.today]="day.isToday">
                      <span class="day-number">{{ day.date.getDate() }}</span>
                      <div class="day-events">
                        @for (event of day.events; track event.id) {
                          <div class="event" [class]="'event-' + event.type" [matTooltip]="event.title" (click)="openTenderFromEvent(event)">
                            <span class="event-company" [style.background-color]="getCompanyColor(event.companyCode)"></span>
                            <span class="event-title">{{ event.title | slice:0:15 }}...</span>
                          </div>
                        }
                      </div>
                    </div>
                  }
                </div>
              </mat-card-content>
            </mat-card>

            <!-- Active Reminders Section -->
            <mat-card class="reminders-card" style="margin-top: 16px;">
              <mat-card-header>
                <mat-card-title>
                  <mat-icon style="vertical-align: middle; margin-right: 8px;">notifications</mat-icon>
                  Active Reminders
                  @if (reminders.length > 0) {
                    <span class="reminder-count-badge">{{ reminders.length }}</span>
                  }
                </mat-card-title>
                <div style="margin-left: auto; display: flex; gap: 8px;">
                  <button mat-stroked-button color="accent" (click)="checkReminders()" matTooltip="Check & send due reminders now">
                    <mat-icon>send</mat-icon> Check & Send Due
                  </button>
                </div>
              </mat-card-header>
              <mat-card-content>
                @if (reminders.length === 0) {
                  <app-empty-state icon="notifications_off" title="No active reminders"
                                   message="Create one here or from a tender's action menu.">
                    <button mat-stroked-button (click)="openReminderDialog()"><mat-icon>notification_add</mat-icon> Create Reminder</button>
                  </app-empty-state>
                } @else {
                  <div class="reminders-list">
                    @for (reminder of reminders; track reminder.id) {
                      <div class="reminder-item" [class.reminder-sent]="reminder.isSent" [class.reminder-due]="reminder.isDue">
                        <div class="reminder-left">
                          <mat-icon [class]="'reminder-type-icon event-type-' + reminder.eventType.toLowerCase()">
                            {{ getEventTypeIcon(reminder.eventType) }}
                          </mat-icon>
                          <div class="reminder-info">
                            <strong>{{ reminder.tenderTitle || 'Tender #' + reminder.tenderId }}</strong>
                            <span class="reminder-meta">
                              {{ getEventTypeLabel(reminder.eventType) }} • {{ reminder.eventDate | date:'dd MMM yyyy' }} • {{ reminder.daysBefore }} day{{ reminder.daysBefore !== 1 ? 's' : '' }} before
                            </span>
                            @if (reminder.emailRecipients) {
                              <span class="reminder-emails"><mat-icon style="font-size: 14px; width: 14px; height: 14px;">email</mat-icon> {{ reminder.emailRecipients }}</span>
                            }
                            @if (reminder.notes) {
                              <span class="reminder-notes">{{ reminder.notes }}</span>
                            }
                          </div>
                        </div>
                        <div class="reminder-actions">
                          @if (reminder.isSent) {
                            <app-status-chip [status]="'Sent ' + (reminder.sentAt | date:'dd MMM')" tone="ok"></app-status-chip>
                          } @else if (reminder.isDue) {
                            <app-status-chip status="Due Now" tone="warn"></app-status-chip>
                          }
                          <button aria-label="Send Now" mat-icon-button matTooltip="Send Now" (click)="sendReminderNow(reminder)" [disabled]="reminder.isSent">
                            <mat-icon>send</mat-icon>
                          </button>
                          <button aria-label="Delete Reminder" mat-icon-button matTooltip="Delete Reminder" (click)="deleteReminder(reminder)" color="warn">
                            <mat-icon>delete</mat-icon>
                          </button>
                        </div>
                      </div>
                    }
                  </div>
                }
              </mat-card-content>
            </mat-card>
          </div>
        </mat-tab>

        <!-- AI Document Analyzer Tab -->
        <mat-tab>
          <ng-template mat-tab-label>
            <mat-icon class="tab-icon">smart_toy</mat-icon>
            AI Analyzer
          </ng-template>
          
          <div class="tab-content">
            <div class="ai-analyzer-container">
              <!-- Document Upload Section -->
              <div class="upload-section">
                <div class="upload-header">
                  <mat-icon>description</mat-icon>
                  <h3>Tender Document Analyzer</h3>
                  <p>Upload a tender document (PDF) and ask AI questions about requirements, deadlines, and more</p>
                </div>
                
                <div class="drop-zone" 
                     [class.dragover]="isDragOver"
                     [class.has-file]="analyzerDocument"
                     (dragover)="onDragOver($event)"
                     (dragleave)="onDragLeave($event)"
                     (drop)="onFileDrop($event)"
                     (click)="analyzerFileInput.click()">
                  @if (!analyzerDocument) {
                    <mat-icon class="upload-icon">cloud_upload</mat-icon>
                    <p class="drop-text">Drag & drop a PDF here or click to browse</p>
                    <p class="drop-hint">Supports PDF files up to 50MB</p>
                  } @else {
                    <div class="file-info">
                      <mat-icon class="pdf-icon">picture_as_pdf</mat-icon>
                      <div class="file-details">
                        <span class="file-name">{{ analyzerDocument.name }}</span>
                        <span class="file-size">{{ formatFileSize(analyzerDocument.size) }}</span>
                      </div>
                      <button aria-label="Remove file" mat-icon-button (click)="removeAnalyzerDocument($event)" matTooltip="Remove file">
                        <mat-icon>close</mat-icon>
                      </button>
                    </div>
                  }
                </div>
                <input #analyzerFileInput type="file" hidden accept=".pdf" (change)="onFileSelected($event)">

                @if (analyzerDocument && !documentAnalyzed) {
                  <button mat-raised-button color="primary" class="analyze-btn" (click)="analyzeDocument()" [disabled]="analyzingDocument">
                    @if (analyzingDocument) {
                      <mat-spinner diameter="20"></mat-spinner>
                      <span>Analyzing...</span>
                    } @else {
                      <ng-container><mat-icon>psychology</mat-icon> <span>Analyze Document</span></ng-container>
                    }
                  </button>
                }

                @if (analyzingDocument) {
                  <div class="analyzer-progress">
                    <div class="analyzer-progress-header">
                      <mat-icon class="analyzer-pulse-icon">auto_awesome</mat-icon>
                      <span class="analyzer-progress-title">Welly is analyzing your document...</span>
                      <span class="analyzer-progress-timer">{{ analyzerElapsedTime }}</span>
                    </div>
                    <div class="analyzer-progress-track">
                      <div class="analyzer-progress-fill" [style.width.%]="analyzerProgressPercent"></div>
                    </div>
                    <div class="analyzer-progress-steps">
                      @for (step of analyzerProgressSteps; track step.label; let i = $index) {
                        <div class="analyzer-step" [class.active]="i === analyzerCurrentStep" [class.done]="i < analyzerCurrentStep">
                          <div class="analyzer-step-icon">
                            @if (i < analyzerCurrentStep) {
                              <mat-icon>check_circle</mat-icon>
                            } @else if (i === analyzerCurrentStep) {
                              <mat-spinner diameter="16"></mat-spinner>
                            } @else {
                              <mat-icon>radio_button_unchecked</mat-icon>
                            }
                          </div>
                          <span>{{ step.label }}</span>
                        </div>
                      }
                    </div>
                    <p class="analyzer-progress-msg">{{ analyzerProgressMessage }}</p>
                  </div>
                }
              </div>

              <!-- Chat Section -->
              @if (documentAnalyzed) {
                <div class="chat-section">
                  <div class="chat-header">
                    <mat-icon>chat</mat-icon>
                    <h4>Ask About This Document</h4>
                  </div>
                  
                  <div class="chat-messages" #chatContainer>
                    @for (message of analyzerMessages; track message.id) {
                      <div class="message" [class.user]="message.role === 'user'" [class.assistant]="message.role === 'assistant'">
                        <div class="message-avatar">
                          <mat-icon>{{ message.role === 'user' ? 'person' : 'smart_toy' }}</mat-icon>
                        </div>
                        <div class="message-content">
                          <div class="message-text" [innerHTML]="formatMessage(message.content)"></div>
                          <span class="message-time">{{ message.timestamp | date:'HH:mm' }}</span>
                        </div>
                      </div>
                    }
                    @if (aiThinking) {
                      <div class="message assistant">
                        <div class="message-avatar">
                          <mat-icon>smart_toy</mat-icon>
                        </div>
                        <div class="message-content">
                          <div class="typing-indicator">
                            <span></span><span></span><span></span>
                          </div>
                        </div>
                      </div>
                    }
                  </div>

                  <div class="quick-questions">
                    <span class="quick-label">Quick questions:</span>
                    <button mat-stroked-button (click)="askQuickQuestion('What documents are required for this tender?')">
                      Required Documents
                    </button>
                    <button mat-stroked-button (click)="askQuickQuestion('What is the closing date and time?')">
                      Closing Date
                    </button>
                    <button mat-stroked-button (click)="askQuickQuestion('What are the mandatory requirements?')">
                      Mandatory Requirements
                    </button>
                    <button mat-stroked-button (click)="askQuickQuestion('Summarize the key evaluation criteria')">
                      Evaluation Criteria
                    </button>
                  </div>

                  <div class="chat-input">
                    <mat-form-field appearance="outline" class="message-input">
                      <mat-label>Ask a question about the tender...</mat-label>
                      <input matInput [(ngModel)]="analyzerQuestion" 
                             (keyup.enter)="sendAnalyzerQuestion()"
                             [disabled]="aiThinking"
                             placeholder="e.g., What BBBEE level is required?">
                    </mat-form-field>
                    <button aria-label="Send" mat-fab color="primary" (click)="sendAnalyzerQuestion()" [disabled]="!analyzerQuestion || aiThinking">
                      <mat-icon>send</mat-icon>
                    </button>
                  </div>
                </div>
              }
            </div>
          </div>
        </mat-tab>

        <!-- Artwork Vault Tab -->
        <mat-tab>
          <ng-template mat-tab-label>
            <mat-icon class="tab-icon">palette</mat-icon>
            Artwork Vault
          </ng-template>

          <div class="tab-content">
            <!-- Artwork Header & Controls -->
            <div class="artwork-header">
              <div class="artwork-header-left">
                <h2><mat-icon>palette</mat-icon> Artwork Vault</h2>
                <p class="artwork-subtitle">Manage artwork for samples & tenders — upload files and link them to tenders</p>
              </div>
              <div class="artwork-header-actions">
                <mat-form-field appearance="outline" class="artwork-search">
                  <mat-label>Search artwork...</mat-label>
                  <input matInput [(ngModel)]="artworkSearchTerm" (ngModelChange)="filterArtwork()" placeholder="Search by name, tender, company...">
                  <mat-icon matSuffix>search</mat-icon>
                </mat-form-field>
                <mat-form-field appearance="outline" class="artwork-filter-field">
                  <mat-label>Company</mat-label>
                  <mat-select [(ngModel)]="artworkCompanyFilter" (selectionChange)="filterArtwork()">
                    <mat-option value="">All Companies</mat-option>
                    @for (company of companies; track company.code) {
                      <mat-option [value]="company.code">{{ company.name }}</mat-option>
                    }
                  </mat-select>
                </mat-form-field>
                <mat-form-field appearance="outline" class="artwork-filter-field">
                  <mat-label>Category</mat-label>
                  <mat-select [(ngModel)]="artworkCategoryFilter" (selectionChange)="filterArtwork()">
                    <mat-option value="">All Categories</mat-option>
                    @for (cat of artworkCategories; track cat.value) {
                      <mat-option [value]="cat.value">{{ cat.label }}</mat-option>
                    }
                  </mat-select>
                </mat-form-field>
                <button mat-flat-button color="primary" (click)="showArtworkUploadDialog = true">
                  <mat-icon>cloud_upload</mat-icon> Upload Artwork
                </button>
              </div>
            </div>

            <!-- Artwork Stats -->
            <div class="artwork-stats-row">
              <div class="artwork-stat-chip">
                <mat-icon>folder</mat-icon>
                <span>{{ artworkFiles.length }} Total Files</span>
              </div>
              <div class="artwork-stat-chip">
                <mat-icon>picture_as_pdf</mat-icon>
                <span>{{ getArtworkPdfCount() }} PDFs</span>
              </div>
              <div class="artwork-stat-chip">
                <mat-icon>image</mat-icon>
                <span>{{ getArtworkImageCount() }} Images</span>
              </div>
              <div class="artwork-stat-chip linked">
                <mat-icon>link</mat-icon>
                <span>{{ getArtworkLinkedCount() }} Linked to Tenders</span>
              </div>
            </div>

            <!-- Artwork Grid -->
            @if (filteredArtworkFiles.length > 0) {
              <div class="artwork-grid">
                @for (artwork of filteredArtworkFiles; track artwork.id) {
                  <mat-card class="artwork-card">
                    <div class="artwork-card-preview" (click)="openArtworkViewer(artwork)">
                      @if (artwork.fileType === 'pdf') {
                        <div class="artwork-pdf-thumb">
                          <mat-icon>picture_as_pdf</mat-icon>
                          <span>PDF</span>
                        </div>
                      } @else {
                        <div class="artwork-img-thumb">
                          <mat-icon>image</mat-icon>
                          <span>{{ artwork.fileName.split('.').pop()?.toUpperCase() }}</span>
                        </div>
                      }
                      <div class="artwork-card-overlay">
                        <mat-icon>open_in_full</mat-icon>
                        <span>View</span>
                      </div>
                      @if (artwork.tenderNumber) {
                        <div class="linked-badge">
                          <mat-icon>link</mat-icon>
                          Linked
                        </div>
                      }
                    </div>
                    <mat-card-content class="artwork-card-info">
                      <h4 class="artwork-card-title" [matTooltip]="artwork.fileName">{{ artwork.fileName }}</h4>
                      <div class="artwork-card-meta">
                        <span class="artwork-company-chip" [style.background]="getCompanyColor(artwork.companyCode) + '20'" [style.color]="getCompanyColor(artwork.companyCode)">{{ artwork.companyCode }}</span>
                        <span class="artwork-category-chip">{{ artwork.category }}</span>
                      </div>
                      <div class="artwork-card-details">
                        <span class="artwork-detail"><mat-icon>calendar_today</mat-icon> {{ artwork.uploadedAt | date:'dd MMM yyyy' }}</span>
                        <span class="artwork-detail"><mat-icon>straighten</mat-icon> {{ formatFileSize(artwork.fileSize) }}</span>
                      </div>
                      @if (artwork.tenderNumber) {
                        <div class="artwork-tender-link">
                          <mat-icon>link</mat-icon> {{ artwork.tenderNumber }}
                        </div>
                      }
                    </mat-card-content>
                    <mat-card-actions class="artwork-card-actions">
                      <button aria-label="View" mat-icon-button matTooltip="View" (click)="openArtworkViewer(artwork)">
                        <mat-icon>visibility</mat-icon>
                      </button>
                      <button [attr.aria-label]="artwork.tenderNumber ? 'Linked to ' + artwork.tenderNumber : 'Link to Tender'" mat-icon-button [matTooltip]="artwork.tenderNumber ? 'Linked to ' + artwork.tenderNumber : 'Link to Tender'" (click)="openLinkTenderDialog(artwork)">
                        <mat-icon [style.color]="artwork.tenderNumber ? 'var(--color-ok)' : ''">link</mat-icon>
                      </button>
                      <button aria-label="Download" mat-icon-button matTooltip="Download" (click)="downloadArtwork(artwork)">
                        <mat-icon>download</mat-icon>
                      </button>
                      <button aria-label="Delete" mat-icon-button matTooltip="Delete" (click)="deleteArtwork(artwork)" class="delete-btn">
                        <mat-icon>delete</mat-icon>
                      </button>
                    </mat-card-actions>
                  </mat-card>
                }
              </div>
            } @else {
              @if (artworkFiles.length > 0) {
                <app-empty-state icon="filter_alt_off" title="No artwork matches these filters"
                                 message="Try another search, company or category, or clear the filters.">
                  <button mat-stroked-button (click)="artworkSearchTerm = ''; artworkCompanyFilter = ''; artworkCategoryFilter = ''; filterArtwork()">Clear the filters</button>
                </app-empty-state>
              } @else {
                <app-empty-state icon="palette" title="No artwork yet"
                                 message="Upload artwork files (PDFs, images) to get started. You can link artwork to tenders and download files.">
                  <button mat-flat-button color="primary" (click)="showArtworkUploadDialog = true">
                    <mat-icon>cloud_upload</mat-icon> Upload Your First Artwork
                  </button>
                </app-empty-state>
              }
            }
          </div>
        </mat-tab>
      </mat-tab-group>
    </div>

    <!-- Artwork Upload Dialog -->
    @if (showArtworkUploadDialog) {
      <div class="artwork-overlay" (click)="showArtworkUploadDialog = false">
        <div class="artwork-upload-dialog" (click)="$event.stopPropagation()">
          <div class="artwork-dialog-header">
            <mat-icon>cloud_upload</mat-icon>
            <h2>Upload Artwork</h2>
            <button aria-label="Close" mat-icon-button (click)="showArtworkUploadDialog = false"><mat-icon>close</mat-icon></button>
          </div>
          <div class="artwork-dialog-body">
            <div class="artwork-drop-zone"
                 [class.dragover]="artworkDragOver"
                 (dragover)="onArtworkDragOver($event)"
                 (dragleave)="onArtworkDragLeave($event)"
                 (drop)="onArtworkDrop($event)"
                 (click)="artworkFileInput.click()">
              @if (!artworkUploadFile) {
                <mat-icon class="upload-icon">cloud_upload</mat-icon>
                <p class="drop-text">Drag & drop artwork here or click to browse</p>
                <p class="drop-hint">Supports PDF, PNG, JPG, TIFF, AI, PSD files</p>
              } @else {
                <div class="file-info">
                  <mat-icon class="pdf-icon">{{ artworkUploadFile.type.includes('pdf') ? 'picture_as_pdf' : 'image' }}</mat-icon>
                  <div class="file-details">
                    <span class="file-name">{{ artworkUploadFile.name }}</span>
                    <span class="file-size">{{ formatFileSize(artworkUploadFile.size) }}</span>
                  </div>
                  <button aria-label="Close" mat-icon-button (click)="artworkUploadFile = null; $event.stopPropagation()">
                    <mat-icon>close</mat-icon>
                  </button>
                </div>
              }
            </div>
            <input #artworkFileInput type="file" hidden accept=".pdf,.png,.jpg,.jpeg,.tiff,.tif,.ai,.psd,.svg,.eps" (change)="onArtworkFileSelected($event)">

            <mat-form-field appearance="outline" class="full-width">
              <mat-label>Company</mat-label>
              <mat-select [(ngModel)]="artworkUploadForm.companyCode" required>
                @for (company of companies; track company.code) {
                  <mat-option [value]="company.code">{{ company.name }}</mat-option>
                }
              </mat-select>
            </mat-form-field>

            <mat-form-field appearance="outline" class="full-width">
              <mat-label>Category</mat-label>
              <mat-select [(ngModel)]="artworkUploadForm.category" required>
                @for (cat of artworkCategories; track cat.value) {
                  <mat-option [value]="cat.value">{{ cat.label }}</mat-option>
                }
              </mat-select>
            </mat-form-field>

            <mat-form-field appearance="outline" class="full-width">
              <mat-label>Link to Tender (optional)</mat-label>
              <mat-select [(ngModel)]="artworkUploadForm.tenderId">
                <mat-option [value]="0">None</mat-option>
                @for (tender of tenders; track tender.id) {
                  <mat-option [value]="tender.id">{{ tender.tenderNumber }} - {{ tender.title | slice:0:40 }}</mat-option>
                }
              </mat-select>
            </mat-form-field>

            <mat-form-field appearance="outline" class="full-width">
              <mat-label>Notes</mat-label>
              <textarea matInput [(ngModel)]="artworkUploadForm.notes" rows="3" placeholder="Describe the artwork or any special instructions..."></textarea>
            </mat-form-field>
          </div>
          <div class="artwork-dialog-actions">
            <button mat-stroked-button (click)="showArtworkUploadDialog = false">Cancel</button>
            <button mat-raised-button color="primary" (click)="uploadArtwork()" [disabled]="!artworkUploadFile || !artworkUploadForm.companyCode || !artworkUploadForm.category || artworkUploading">
              @if (artworkUploading) {
                <mat-spinner diameter="20"></mat-spinner> Uploading...
              } @else {
                <mat-icon>cloud_upload</mat-icon> Upload
              }
            </button>
          </div>
        </div>
      </div>
    }

    <!-- Artwork Viewer (Simple) -->
    @if (showArtworkViewer && selectedArtwork) {
      <div class="artwork-viewer-overlay">
        <div class="artwork-viewer-container">
          <!-- Viewer Header -->
          <div class="artwork-viewer-header">
            <div class="viewer-header-left">
              <mat-icon>{{ selectedArtwork.fileType === 'pdf' ? 'picture_as_pdf' : 'image' }}</mat-icon>
              <h3>{{ selectedArtwork.fileName }}</h3>
              <span class="viewer-company-chip" [style.background]="getCompanyColor(selectedArtwork.companyCode) + '20'" [style.color]="getCompanyColor(selectedArtwork.companyCode)">{{ selectedArtwork.companyCode }}</span>
              @if (selectedArtwork.tenderNumber) {
                <span class="viewer-tender-chip"><mat-icon>link</mat-icon> {{ selectedArtwork.tenderNumber }}</span>
              }
            </div>
            <div class="viewer-header-right">
              <button mat-raised-button class="link-tender-viewer-btn" (click)="openLinkTenderDialog(selectedArtwork)">
                <mat-icon>link</mat-icon> {{ selectedArtwork.tenderNumber ? 'Change Tender' : 'Link to Tender' }}
              </button>
              <button aria-label="Download" mat-icon-button matTooltip="Download" (click)="downloadArtwork(selectedArtwork)">
                <mat-icon>download</mat-icon>
              </button>
              <button aria-label="Close" mat-icon-button matTooltip="Close" (click)="closeArtworkViewer()">
                <mat-icon>close</mat-icon>
              </button>
            </div>
          </div>

          <div class="artwork-viewer-body">
            <!-- PDF / Image Preview -->
            <div class="artwork-preview-area artwork-preview-full">
              <div class="artwork-scroll-content" #artworkScrollContent>
                @if (selectedArtwork.fileType === 'pdf') {
                  @for (page of pdfPages; track page.pageNum) {
                    <canvas #pdfCanvas class="pdf-page-canvas" [attr.data-page]="page.pageNum"></canvas>
                  }
                } @else {
                  <img [src]="selectedArtwork.safeUrl" class="artwork-image-preview" alt="Artwork preview">
                }
              </div>
            </div>
          </div>
        </div>
      </div>
    }

    <!-- Link to Tender Dialog -->
    @if (showLinkTenderDialog && linkTenderArtwork) {
      <div class="artwork-overlay" (click)="closeLinkTenderDialog()">
        <div class="link-tender-dialog" (click)="$event.stopPropagation()">
          <div class="artwork-dialog-header link-header">
            <mat-icon>link</mat-icon>
            <h2>Link Artwork to Tender</h2>
            <button aria-label="Close" mat-icon-button (click)="closeLinkTenderDialog()"><mat-icon>close</mat-icon></button>
          </div>
          <div class="artwork-dialog-body">
            <div class="send-summary-card">
              <div class="send-summary-info">
                <mat-icon>{{ linkTenderArtwork.fileType === 'pdf' ? 'picture_as_pdf' : 'image' }}</mat-icon>
                <div>
                  <strong>{{ linkTenderArtwork.fileName }}</strong>
                  <span>{{ linkTenderArtwork.companyCode }} &bull; {{ linkTenderArtwork.category }}</span>
                </div>
              </div>
            </div>

            @if (linkTenderArtwork.tenderNumber) {
              <div class="current-link-info">
                <mat-icon>info</mat-icon>
                <span>Currently linked to <strong>{{ linkTenderArtwork.tenderNumber }}</strong></span>
              </div>
            }

            <mat-form-field appearance="outline" class="full-width">
              <mat-label>Select Tender</mat-label>
              <mat-select [(ngModel)]="linkTenderSelectedId">
                <mat-option [value]="0">None (Unlink)</mat-option>
                @for (tender of tenders; track tender.id) {
                  <mat-option [value]="tender.id">{{ tender.tenderNumber }} - {{ tender.title | slice:0:50 }}</mat-option>
                }
              </mat-select>
            </mat-form-field>
          </div>
          <div class="artwork-dialog-actions">
            <button mat-stroked-button (click)="closeLinkTenderDialog()">Cancel</button>
            <button mat-raised-button color="primary" (click)="linkArtworkToTender()" [disabled]="linkingTender">
              @if (linkingTender) {
                <mat-spinner diameter="20"></mat-spinner> Saving...
              } @else {
                <mat-icon>link</mat-icon> {{ linkTenderSelectedId === 0 ? 'Unlink' : 'Link to Tender' }}
              }
            </button>
          </div>
        </div>
      </div>
    }

    <!-- Send to Marketing Dialog -->
    @if (showSendToMarketingDialog && sendToMarketingArtwork) {
      <div class="artwork-overlay" (click)="showSendToMarketingDialog = false">
        <div class="send-marketing-dialog" (click)="$event.stopPropagation()">
          <div class="artwork-dialog-header send-header">
            <mat-icon>send</mat-icon>
            <h2>Send to Marketing / Graphics</h2>
            <button aria-label="Close" mat-icon-button (click)="showSendToMarketingDialog = false"><mat-icon>close</mat-icon></button>
          </div>
          <div class="artwork-dialog-body">
            <div class="send-summary-card">
              <div class="send-summary-info">
                <mat-icon>{{ sendToMarketingArtwork.fileType === 'pdf' ? 'picture_as_pdf' : 'image' }}</mat-icon>
                <div>
                  <strong>{{ sendToMarketingArtwork.fileName }}</strong>
                  <span>{{ sendToMarketingArtwork.annotations.length }} annotation{{ sendToMarketingArtwork.annotations.length !== 1 ? 's' : '' }} to review</span>
                </div>
              </div>
            </div>

            <!-- Annotations Summary -->
            <div class="send-annotations-preview">
              <h4>Change Requests:</h4>
              @for (annotation of sendToMarketingArtwork.annotations; track annotation.id) {
                <div class="send-annotation-item" [style.borderLeftColor]="annotation.color">
                  <span class="send-ann-num" [style.background]="annotation.color">#{{ annotation.id }}</span>
                  <span class="send-ann-text">{{ annotation.text || '(No description)' }}</span>
                </div>
              }
            </div>

            <mat-form-field appearance="outline" class="full-width">
              <mat-label>Recipient Email(s)</mat-label>
              <input matInput [(ngModel)]="sendToMarketingForm.recipients" placeholder="graphics@promedtechnologies.co.za, marketing@promedtechnologies.co.za">
              <mat-hint>Comma-separated email addresses</mat-hint>
            </mat-form-field>

            <mat-form-field appearance="outline" class="full-width">
              <mat-label>Priority</mat-label>
              <mat-select [(ngModel)]="sendToMarketingForm.priority">
                <mat-option value="low">Low - No Rush</mat-option>
                <mat-option value="normal">Normal</mat-option>
                <mat-option value="high">High - Urgent</mat-option>
                <mat-option value="critical">Critical - Tender Deadline</mat-option>
              </mat-select>
            </mat-form-field>

            <mat-form-field appearance="outline" class="full-width">
              <mat-label>Additional Message</mat-label>
              <textarea matInput [(ngModel)]="sendToMarketingForm.message" rows="4" placeholder="Add any additional context or instructions for the graphics team..."></textarea>
            </mat-form-field>

            <mat-form-field appearance="outline" class="full-width">
              <mat-label>Requested By Date</mat-label>
              <input matInput [matDatepicker]="marketingDatePicker" [(ngModel)]="sendToMarketingForm.requestedByDate">
              <mat-datepicker-toggle matSuffix [for]="marketingDatePicker"></mat-datepicker-toggle>
              <mat-datepicker #marketingDatePicker></mat-datepicker>
            </mat-form-field>
          </div>
          @if (sendingToMarketing) {
            <div class="send-progress-section">
              <div class="send-progress-bar">
                <div class="send-progress-fill" [style.width.%]="sendToMarketingProgress"></div>
              </div>
              <div class="send-progress-info">
                <span class="send-progress-status">{{ sendToMarketingStatus }}</span>
                <span class="send-progress-percent">{{ sendToMarketingProgress }}%</span>
              </div>
            </div>
          } @else {
            <div class="artwork-dialog-actions">
              <button mat-stroked-button (click)="showSendToMarketingDialog = false">Cancel</button>
              <button mat-raised-button color="primary" (click)="sendToMarketing()" [disabled]="!sendToMarketingForm.recipients">
                <mat-icon>send</mat-icon> Send Change Request
              </button>
            </div>
          }
        </div>
      </div>
    }

    <!-- Reminder Dialog Overlay -->
    @if (showReminderDialog) {
      <div class="reminder-overlay" (click)="closeReminderDialog()">
        <div class="reminder-dialog" (click)="$event.stopPropagation()">
          <div class="reminder-dialog-header">
            <mat-icon>notification_add</mat-icon>
            <h2>Create Tender Reminder</h2>
            <button aria-label="Close" mat-icon-button (click)="closeReminderDialog()"><mat-icon>close</mat-icon></button>
          </div>
          <div class="reminder-dialog-body">
            <!-- Tender Selection -->
            <mat-form-field appearance="outline" class="full-width">
              <mat-label>Select Tender</mat-label>
              <mat-select [(ngModel)]="reminderForm.tenderId" (selectionChange)="onReminderTenderChange()">
                @for (tender of tenders; track tender.id) {
                  <mat-option [value]="tender.id">{{ tender.tenderNumber }} - {{ tender.title | slice:0:50 }}</mat-option>
                }
              </mat-select>
            </mat-form-field>

            <!-- Event Type -->
            <mat-form-field appearance="outline" class="full-width">
              <mat-label>Event Type</mat-label>
              <mat-select [(ngModel)]="reminderForm.eventType">
                @for (evt of reminderEventTypes; track evt.value) {
                  <mat-option [value]="evt.value" [disabled]="!isEventAvailable(evt.value)">
                    <mat-icon>{{ evt.icon }}</mat-icon> {{ evt.label }}
                    @if (!isEventAvailable(evt.value)) {
                      <span style="color: var(--color-text-3); font-size: var(--text-xs);"> (no date set)</span>
                    }
                  </mat-option>
                }
              </mat-select>
            </mat-form-field>

            <!-- Days Before -->
            <mat-form-field appearance="outline" class="full-width">
              <mat-label>Days Before Event to Send Reminder</mat-label>
              <mat-select [(ngModel)]="reminderForm.daysBefore">
                <mat-option [value]="1">1 day before</mat-option>
                <mat-option [value]="2">2 days before</mat-option>
                <mat-option [value]="3">3 days before</mat-option>
                <mat-option [value]="5">5 days before</mat-option>
                <mat-option [value]="7">1 week before</mat-option>
                <mat-option [value]="14">2 weeks before</mat-option>
                <mat-option [value]="30">1 month before</mat-option>
              </mat-select>
            </mat-form-field>

            <!-- Email Recipients -->
            <mat-form-field appearance="outline" class="full-width">
              <mat-label>Email Recipients (comma-separated)</mat-label>
              <input matInput [(ngModel)]="reminderForm.emailRecipients" placeholder="e.g., user1&#64;email.com, user2&#64;email.com">
              <mat-icon matSuffix>email</mat-icon>
              <mat-hint>Welly will send a professionally formatted email to these addresses</mat-hint>
            </mat-form-field>

            <!-- Notes -->
            <mat-form-field appearance="outline" class="full-width">
              <mat-label>Notes (optional)</mat-label>
              <textarea matInput [(ngModel)]="reminderForm.notes" rows="3" placeholder="Any additional notes for the reminder..."></textarea>
            </mat-form-field>

            @if (reminderForm.tenderId && reminderForm.eventType) {
              <div class="reminder-preview">
                <mat-icon>info</mat-icon>
                <span>Reminder will be emailed <strong>{{ reminderForm.daysBefore }} day{{ reminderForm.daysBefore !== 1 ? 's' : '' }}</strong> before the <strong>{{ getEventTypeLabel(reminderForm.eventType) }}</strong> event</span>
              </div>
            }
          </div>
          <div class="reminder-dialog-actions">
            <button mat-stroked-button (click)="closeReminderDialog()">Cancel</button>
            <button mat-raised-button color="primary" (click)="submitReminder()" [disabled]="!reminderForm.tenderId || !reminderForm.eventType || !reminderForm.emailRecipients">
              <mat-icon>notification_add</mat-icon> Create Reminder
            </button>
          </div>
        </div>
      </div>
    }
  `,
  styles: [`
    :host {
      display: block;
      min-height: 100vh;
      position: relative;
      background: var(--color-canvas);
      overflow-x: hidden;
    }

    .tenders-container {
      padding: 24px;
      padding-top: var(--space-5);
      padding-inline: var(--space-6); /* same side padding as every page */
      max-width: var(--page-max);
      margin: 0 auto;
      min-height: calc(100vh - 64px);
      position: relative;
    }

    /* Page header: inside the content container so it lines up with the cards below */
    .tenders-page-header {
      margin-bottom: var(--space-5);
    }

    /* Stats Row */
    .stats-row {
      display: grid;
      grid-template-columns: repeat(6, 1fr);
      gap: 16px;
      margin-bottom: 24px;
    }

    .stat-card {
      display: flex;
      align-items: center;
      padding: 20px;
      cursor: pointer;
      transition: all 0.3s ease;
      border-left: 4px solid transparent;
      background: var(--color-surface);
      border-radius: var(--radius-lg);
      box-shadow: var(--shadow-sm);
    }

    .stat-card:hover {
      transform: translateY(-4px);
      box-shadow: var(--shadow-md);
    }

    .stat-card.active { border-left-color: var(--color-line-strong); }
    .stat-card.active .stat-icon { color: var(--color-primary); }
    .stat-card.closing { border-left-color: var(--color-warn); }
    .stat-card.closing .stat-icon { color: var(--color-warn); }
    .stat-card.compliance { border-left-color: var(--color-warn); }
    .stat-card.compliance .stat-icon { color: var(--color-warn); }
    .stat-card.awarded { border-left-color: var(--color-ok); }
    .stat-card.awarded .stat-icon { color: var(--color-ok); }
    .stat-card.lost { border-left-color: var(--color-line-strong); }
    .stat-card.lost .stat-icon { color: var(--color-text-3); }
    .stat-card.overdue { border-left-color: var(--color-line-strong); }
    .stat-card.overdue .stat-icon { color: var(--color-text-3); }
    .stat-card.overdue.has-overdue { border-left-color: var(--color-danger); }
    .stat-card.overdue.has-overdue .stat-icon,
    .stat-card.overdue.has-overdue .stat-value { color: var(--color-danger); }

    /* Quick filter chip above the table (Overdue drafts) */
    .quick-filter-row { display: flex; flex-wrap: wrap; gap: 8px; margin: 0 0 12px; }
    .quick-chip {
      display: inline-flex; align-items: center; gap: 6px;
      padding: 6px 12px; border-radius: 999px; cursor: pointer;
      border: 1px solid var(--color-line); background: var(--color-surface);
      color: var(--color-text-2); font: inherit; font-size: 13px; font-weight: 600;
      transition: background var(--fast) var(--ease), color var(--fast) var(--ease), border-color var(--fast) var(--ease);
    }
    .quick-chip mat-icon { font-size: 18px; width: 18px; height: 18px; }
    .quick-chip .quick-count {
      min-width: 20px; padding: 0 6px; border-radius: 999px; text-align: center;
      background: var(--color-danger-soft); color: var(--color-danger); font-variant-numeric: tabular-nums;
    }
    .quick-chip.overdue:hover { border-color: var(--color-danger); color: var(--color-danger); }
    .quick-chip.overdue.on { background: var(--color-danger-soft); border-color: var(--color-danger); color: var(--color-danger); }
    .quick-chip.on .quick-count { background: var(--color-danger); color: var(--color-on-dark); }

    .stat-icon {
      font-size: 36px;
      margin-right: 16px;
    }
    .stat-icon mat-icon { font-size: 36px; width: 36px; height: 36px; }

    .stat-value {
      font-size: var(--text-4xl);
      font-weight: 700;
      line-height: 1;
      color: var(--color-text);
    }

    /* Big numbers shrink to fit their card instead of wrapping onto a second line (long rand
       values, narrow screens). 100cqi is the card's width; the px is its icon and padding. */
    .stats-row > .stat-card { container-type: inline-size; }
    .stats-row .stat-card .stat-value {
      white-space: nowrap;
      font-size: clamp(18px, calc((100cqi - 44px) / 8.5), 32px);
    }

    .stat-label {
      font-size: var(--text-md);
      color: var(--color-text-2);
      margin-top: 4px;
    }

    /* Tabs */
    :host ::ng-deep .mat-mdc-tab-group {
      background: var(--color-surface);
      border: 1px solid var(--color-line);
      border-radius: var(--radius-lg);
      box-shadow: var(--shadow-sm);
      overflow: hidden;
    }

    :host ::ng-deep .mat-mdc-tab-header {
      background: var(--color-surface);
      border-bottom: 1px solid var(--color-line);
    }

    :host ::ng-deep .mat-mdc-tab-labels {
      background: transparent;
    }

    :host ::ng-deep .mat-mdc-tab {
      font-weight: 500;
    }

    :host ::ng-deep .mat-mdc-tab-body-wrapper {
      padding: 24px;
    }

    .tab-icon { margin-right: 8px; }
    .badge {
      margin-left: 8px;
      padding: 2px 8px;
      border-radius: 12px;
      font-size: var(--text-xs);
    }
    .badge.warn { background: var(--color-danger); color: var(--color-on-primary); }

    .tab-content { padding: 0; }

    /* Filter Card */
    .filter-card {
      margin-bottom: 16px;
      padding: 20px;
      background: var(--color-surface);
      border-radius: var(--radius-lg);
      box-shadow: var(--shadow-sm);
      border: none;
    }

    .filter-row {
      display: flex;
      gap: 16px;
      align-items: center;
      flex-wrap: wrap;
    }

    .filter-row mat-form-field { flex: 1; min-width: 150px; }

    ::ng-deep .filter-card .mat-mdc-form-field-subscript-wrapper {
      display: none;
    }

    .company-badge {
      display: inline-block;
      width: 12px;
      height: 12px;
      border-radius: 50%;
      margin-right: 8px;
    }

    .status-dot {
      display: inline-block;
      width: 10px;
      height: 10px;
      border-radius: 50%;
      margin-right: 8px;
    }

    /* Table */
    .table-card { 
      overflow: hidden;
      border-radius: var(--radius-lg);
      box-shadow: var(--shadow-sm);
      border: none;
    }

    .tenders-table {
      width: 100%;
    }

    .tenders-table tr { cursor: pointer; }
    .tenders-table tr:hover { background: var(--color-canvas); }

    ::ng-deep .tenders-table .mat-mdc-header-row {
      background: var(--color-surface-2);
    }

    ::ng-deep .tenders-table .mat-mdc-header-cell {
      color: var(--color-text-2);
      font-weight: 600;
    }

    .company-logo-chip {
      display: inline-flex; align-items: center; justify-content: center;
      width: 32px; height: 32px; border-radius: 50%;
      background: var(--color-surface); box-shadow: 0 0 0 1px var(--color-line);
      overflow: hidden; vertical-align: middle;
    }
    .company-logo-chip img { width: 100%; height: 100%; object-fit: contain; display: block; }

    .company-chip {
      padding: 4px 10px;
      border-radius: 8px;
      color: var(--color-on-dark);
      font-weight: 500;
      font-size: var(--text-xs);
    }

    .tender-link {
      color: var(--color-primary);
      cursor: pointer;
      font-weight: 500;
    }
    .tender-link:hover { text-decoration: underline; }

    .title-cell {
      display: flex;
      flex-direction: column;
    }
    .tender-title {
      font-weight: 500;
      max-width: 280px;
      overflow: hidden;
      display: -webkit-box;
      -webkit-line-clamp: 2;
      line-clamp: 2;
      -webkit-box-orient: vertical;
      line-height: 1.35;
      white-space: normal;
      overflow-wrap: anywhere;
    }
    .tender-dept {
      font-size: var(--text-xs);
      color: var(--color-text-2);
    }

    .closing-cell {
      display: flex;
      flex-direction: column;
    }
    .closing-cell.urgent .closing-date { color: var(--color-danger); font-weight: 600; }
    .days-left { font-size: var(--text-xs); color: var(--color-text-2); white-space: nowrap; }

    /* Closing-date countdown ring: accent normally, amber inside 7 days, red at 2 days or overdue */
    .closing-wrap { display: flex; align-items: center; gap: 10px; }
    .countdown-ring { width: 34px; height: 34px; flex: 0 0 34px; }
    .countdown-ring .ring-track { fill: none; stroke: var(--color-line); stroke-width: 3.2; }
    .countdown-ring .ring-fill {
      fill: none; stroke: var(--accent); stroke-width: 3.2; stroke-linecap: round;
      transform: rotate(-90deg); transform-origin: 18px 18px;
      transition: stroke-dasharray var(--base) var(--ease);
    }
    .countdown-ring .ring-text { font-size: var(--text-xs); font-weight: 700; fill: var(--color-text); font-variant-numeric: tabular-nums; }
    .countdown-ring.warn .ring-fill { stroke: var(--color-warn); }
    .countdown-ring.warn .ring-text { fill: var(--color-warn); }
    .countdown-ring.danger .ring-fill { stroke: var(--color-danger); }
    .countdown-ring.danger .ring-text { fill: var(--color-danger); }
    .countdown-ring.danger .ring-track { stroke: var(--color-danger-soft); }


    .workflow-badge {
      padding: 4px 10px;
      border-radius: 8px;
      font-size: var(--text-xs);
      font-weight: 500;
      background: var(--color-line);
    }
    .workflow-draft { background: var(--color-primary-soft); color: var(--color-primary-hover); }
    .workflow-review { background: var(--color-warn-soft); color: var(--color-warn); }
    .workflow-director-signoff { background: var(--color-cat-purple-soft); color: var(--color-cat-purple); }
    .workflow-submission-ready { background: var(--color-ok-soft); color: var(--color-ok); }

    .priority-critical { color: var(--color-danger); }
    .priority-high { color: var(--color-warn); }
    .priority-medium { color: var(--color-cat-amber); }
    .priority-low { color: var(--color-text-3); }

    .delete-action { color: var(--color-danger) !important; }


    /* Compliance Tab */
    .compliance-summary {
      display: grid;
      grid-template-columns: repeat(4, 1fr);
      gap: 16px;
      margin-bottom: 24px;
    }

    .compliance-stat {
      display: flex;
      flex-direction: column;
      align-items: center;
      padding: 24px;
      text-align: center;
      background: var(--color-surface);
      border-radius: var(--radius-lg);
      box-shadow: var(--shadow-sm);
      transition: all 0.3s ease;
    }

    .compliance-stat:hover {
      transform: translateY(-4px);
      box-shadow: var(--shadow-md);
    }

    .compliance-stat mat-icon { font-size: 40px; width: 40px; height: 40px; }
    .compliance-stat .value { font-size: var(--text-4xl); font-weight: 700; margin: 8px 0; color: var(--color-text); }
    .compliance-stat .label { color: var(--color-text-2); }

    .compliance-stat.valid mat-icon { color: var(--color-ok); }
    .compliance-stat.expiring mat-icon { color: var(--color-warn); }
    .compliance-stat.warning mat-icon { color: var(--color-danger); }
    .compliance-stat.expired mat-icon { color: var(--color-text-3); }

    .compliance-actions {
      display: flex;
      gap: 12px;
      margin-bottom: 24px;
    }

    .compliance-grid {
      display: grid;
      grid-template-columns: repeat(4, 1fr);
      gap: 16px;
    }

    .company-compliance-card {
      border-top: 4px solid var(--color-line);
      border-radius: var(--radius-lg);
      box-shadow: var(--shadow-sm);
    }

    .company-indicator {
      width: 12px;
      height: 12px;
      border-radius: 50%;
      margin-right: 8px;
    }

    .doc-types { margin-top: 16px; }

    .doc-row {
      display: flex;
      align-items: center;
      padding: 12px;
      border-radius: 8px;
      margin-bottom: 8px;
      background: var(--color-canvas);
    }

    .doc-row.status-valid { background: var(--color-ok-soft); border-left: 3px solid var(--color-ok); }
    .doc-row.status-expiring { background: var(--color-warn-soft); border-left: 3px solid var(--color-warn); }
    .doc-row.status-warning { background: var(--color-danger-soft); border-left: 3px solid var(--color-danger); }
    .doc-row.status-expired { background: var(--color-canvas); border-left: 3px solid var(--color-line-strong); }
    .doc-row.missing { background: var(--color-surface); border: 1px dashed var(--color-line-strong); }

    .doc-info {
      display: flex;
      align-items: center;
      flex: 1;
    }
    .doc-info mat-icon { margin-right: 8px; color: var(--color-text-2); }
    .doc-name { font-weight: 500; }

    .doc-status {
      display: flex;
      flex-direction: column;
      align-items: flex-end;
      margin-right: 8px;
    }
    .expiry { font-size: var(--text-xs); color: var(--color-text-2); }

    .days-badge {
      padding: 2px 8px;
      border-radius: 10px;
      font-size: var(--text-xs);
      font-weight: 500;
    }
    .days-badge.valid { background: var(--color-ok-soft); color: var(--color-ok); }
    .days-badge.expiring { background: var(--color-warn-soft); color: var(--color-warn); }
    .days-badge.warning { background: var(--color-danger-soft); color: var(--color-danger); }
    .days-badge.expired { background: var(--color-surface-2); color: var(--color-text-2); }

    .missing-badge {
      padding: 4px 12px;
      background: var(--color-warn-soft);
      color: var(--color-warn);
      border-radius: 12px;
      font-size: var(--text-xs);
      margin-right: 8px;
    }

    /* Calendar Tab */
    .calendar-card {
      overflow: hidden;
      border-radius: var(--radius-lg);
      box-shadow: var(--shadow-sm);
    }

    .calendar-card mat-card-header {
      display: flex;
      justify-content: space-between;
      align-items: center;
      flex-wrap: wrap;
      gap: 16px;
      padding: 20px;
      background: var(--color-surface);
      color: var(--color-text);
      border-bottom: 1px solid var(--color-line);
    }

    .calendar-card mat-card-header mat-card-title {
      color: var(--color-text);
    }

    .calendar-legend {
      display: flex;
      gap: 16px;
      font-size: var(--text-xs);
    }

    .legend-item {
      display: flex;
      align-items: center;
      gap: 4px;
      color: var(--color-text-2);
    }
    .legend-item .dot {
      width: 10px;
      height: 10px;
      border-radius: 50%;
    }
    .legend-item.closing .dot { background: var(--color-danger); }
    .legend-item.briefing .dot { background: var(--color-info); }
    .legend-item.site-visit .dot { background: var(--color-ok); }
    .legend-item.clarification .dot { background: var(--color-warn); }
    .legend-item.evaluation .dot { background: var(--color-cat-purple); }

    .calendar-grid {
      display: grid;
      grid-template-columns: repeat(7, 1fr);
      gap: 1px;
      background: var(--color-line);
      border: 1px solid var(--color-line);
      border-radius: 0 0 16px 16px;
      overflow: hidden;
    }

    .day-header {
      background: var(--color-canvas);
      padding: 12px;
      text-align: center;
      font-weight: 600;
      color: var(--color-primary);
    }

    .calendar-day {
      background: var(--color-surface);
      min-height: 100px;
      padding: 8px;
      position: relative;
      transition: all 0.2s ease;
    }
    .calendar-day:hover { background: var(--color-canvas); }
    .calendar-day.other-month { background: var(--color-canvas); }
    .calendar-day.other-month .day-number { color: var(--color-text-3); }
    .calendar-day.today { background: var(--color-primary-soft); }
    .calendar-day.today .day-number { color: var(--color-primary); font-weight: 700; }

    .day-number {
      font-size: var(--text-md);
      font-weight: 500;
    }

    .day-events { margin-top: 4px; }

    .event {
      display: flex;
      align-items: center;
      padding: 2px 4px;
      border-radius: 3px;
      font-size: var(--text-xs);
      margin-bottom: 2px;
      cursor: pointer;
      white-space: nowrap;
      overflow: hidden;
    }
    .event:hover { opacity: 0.8; }

    .event-company {
      width: 6px;
      height: 6px;
      border-radius: 50%;
      margin-right: 4px;
      flex-shrink: 0;
    }

    .event-closing { background: var(--color-danger-soft); color: var(--color-danger); }
    .event-briefing { background: var(--color-primary-soft); color: var(--color-primary-hover); }
    .event-siteVisit { background: var(--color-ok-soft); color: var(--color-ok); }
    .event-clarification { background: var(--color-warn-soft); color: var(--color-warn); }
    .event-evaluation { background: var(--color-cat-purple-soft); color: var(--color-cat-purple); }

    /* Analytics Tab */
    .analytics-grid {
      display: grid;
      grid-template-columns: repeat(3, 1fr);
      gap: 16px;
    }

    .analytics-card { 
      padding: 20px;
      border-radius: var(--radius-lg);
      box-shadow: var(--shadow-sm);
      background: var(--color-surface);
    }

    ::ng-deep .analytics-card mat-card-header {
      border-bottom: 1px solid var(--color-line);
      padding-bottom: 12px;
      margin-bottom: 16px;
    }

    ::ng-deep .analytics-card mat-card-title {
      color: var(--color-text);
      font-size: var(--text-lg);
      font-weight: 600;
    }

    .big-stat {
      text-align: center;
      margin: 24px 0;
    }
    .big-stat .value {
      font-size: var(--text-4xl);
      font-weight: 700;
      color: var(--color-primary);
    }
    .big-stat mat-progress-bar { margin-top: 16px; border-radius: 8px; }

    ::ng-deep .big-stat .mat-mdc-progress-bar {
      height: 8px;
      border-radius: 8px;
    }

    ::ng-deep .big-stat .mdc-linear-progress__bar-inner {
      background: var(--color-primary);
    }

    .stat-breakdown {
      display: flex;
      justify-content: space-around;
      margin-top: 16px;
    }
    .breakdown-item { text-align: center; }
    .breakdown-item .label { display: block; font-size: var(--text-xs); color: var(--color-text-2); }
    .breakdown-item .value { font-size: var(--text-3xl); font-weight: 600; }
    .breakdown-item.won .value { color: var(--color-ok); }
    .breakdown-item.lost .value { color: var(--color-danger); }

    .value-row {
      display: flex;
      justify-content: space-between;
      padding: 12px 0;
      border-bottom: 1px solid var(--color-line);
    }
    .value-row .value { font-weight: 600; }
    .value-row .value.highlight { color: var(--color-ok); font-size: var(--text-xl); }

    .bar-row {
      display: flex;
      align-items: center;
      margin-bottom: 12px;
    }
    .bar-row .label { width: 60px; font-size: var(--text-xs); }
    .bar-container {
      flex: 1;
      height: 24px;
      background: var(--color-surface-2);
      border-radius: 12px;
      margin: 0 8px;
      overflow: hidden;
    }
    .bar {
      height: 100%;
      background: var(--color-primary);
      border-radius: 12px;
      transition: width 0.5s ease;
    }
    .bar-row .value { width: 30px; text-align: right; font-weight: 600; }

    .status-row, .company-row, .dept-row {
      display: flex;
      justify-content: space-between;
      align-items: center;
      padding: 10px 0;
      border-bottom: 1px solid var(--color-line);
    }
    .status-row .value, .company-row .value, .dept-row .value { font-weight: 600; }

    /* AI Document Analyzer Styles */
    .ai-analyzer-container {
      display: flex;
      flex-direction: column;
      gap: 24px;
      max-width: var(--page-max);
      margin: 0 auto;
    }

    .upload-section {
      background: var(--color-surface);
      border-radius: var(--radius-lg);
      padding: 32px;
      box-shadow: var(--shadow-sm);
    }

    .upload-header {
      text-align: center;
      margin-bottom: 24px;
    }

    .upload-header mat-icon {
      font-size: 48px;
      width: 48px;
      height: 48px;
      color: var(--color-primary);
    }

    .upload-header h3 {
      margin: 12px 0 8px 0;
      font-size: var(--text-3xl);
      color: var(--color-text);
    }

    .upload-header p {
      color: var(--color-text-2);
      margin: 0;
    }

    .drop-zone {
      border: 2px dashed var(--color-line-strong);
      border-radius: 16px;
      padding: 48px;
      text-align: center;
      cursor: pointer;
      transition: all 0.3s ease;
      background: var(--color-canvas);
    }

    .drop-zone:hover {
      border-color: var(--color-primary);
      background: var(--color-primary-soft);
    }

    .drop-zone.dragover {
      border-color: var(--color-primary);
      background: var(--color-primary-soft);
      transform: scale(1.02);
    }

    .drop-zone.has-file {
      border-style: solid;
      border-color: var(--color-ok);
      background: var(--color-ok-soft);
      padding: 24px;
    }

    .upload-icon {
      font-size: 64px;
      width: 64px;
      height: 64px;
      color: var(--color-text-3);
    }

    .drop-zone:hover .upload-icon {
      color: var(--color-primary);
    }

    .drop-text {
      font-size: var(--text-xl);
      color: var(--color-text-2);
      margin: 16px 0 8px 0;
    }

    .drop-hint {
      font-size: var(--text-sm);
      color: var(--color-text-3);
      margin: 0;
    }

    .file-info {
      display: flex;
      align-items: center;
      justify-content: center;
      gap: 16px;
    }

    .pdf-icon {
      font-size: 48px;
      width: 48px;
      height: 48px;
      color: var(--color-danger);
    }

    .file-details {
      text-align: left;
    }

    .file-name {
      display: block;
      font-weight: 600;
      color: var(--color-text);
      font-size: var(--text-lg);
    }

    .file-size {
      display: block;
      font-size: var(--text-sm);
      color: var(--color-text-2);
    }

    .analyze-btn {
      display: flex;
      align-items: center;
      justify-content: center;
      gap: 8px;
      margin: 24px auto 0;
      padding: 12px 32px;
      font-size: var(--text-lg);
    }

    .analyze-btn mat-spinner {
      margin-right: 8px;
    }

    /* ── Analyzer Progress Bar ── */
    .analyzer-progress {
      background: var(--color-surface);
      border-radius: 16px;
      padding: 24px;
      margin-top: 20px;
      box-shadow: var(--shadow-sm);
      border: 1px solid var(--color-line);
    }

    .analyzer-progress-header {
      display: flex;
      align-items: center;
      gap: 10px;
      margin-bottom: 16px;
    }

    .analyzer-pulse-icon {
      color: var(--color-cat-amber);
      font-size: 22px;
      width: 22px;
      height: 22px;
      animation: analyzerPulse 1.5s ease-in-out infinite;
    }

    @keyframes analyzerPulse {
      0%, 100% { opacity: 1; transform: scale(1); }
      50% { opacity: 0.6; transform: scale(1.15); }
    }

    .analyzer-progress-title {
      font-size: var(--text-md);
      font-weight: 700;
      color: var(--color-text);
      flex: 1;
    }

    .analyzer-progress-timer {
      font-family: var(--font-mono);
      font-size: var(--text-sm);
      font-weight: 700;
      color: var(--color-text-3);
      background: var(--color-surface-2);
      padding: 3px 10px;
      border-radius: 8px;
    }

    .analyzer-progress-track {
      width: 100%;
      height: 8px;
      background: var(--color-line);
      border-radius: 4px;
      overflow: hidden;
      margin-bottom: 16px;
    }

    .analyzer-progress-fill {
      height: 100%;
      background: var(--color-primary);
      border-radius: 4px;
      transition: width 0.8s cubic-bezier(0.4, 0, 0.2, 1);
      position: relative;
    }

    .analyzer-progress-steps {
      display: flex;
      flex-direction: column;
      gap: 10px;
      margin-bottom: 12px;
    }

    .analyzer-step {
      display: flex;
      align-items: center;
      gap: 10px;
      font-size: var(--text-sm);
      color: var(--color-text-3);
      transition: all 0.3s;
    }

    .analyzer-step.active {
      color: var(--color-primary);
      font-weight: 600;
    }

    .analyzer-step.done {
      color: var(--color-ok);
    }

    .analyzer-step-icon {
      width: 20px;
      height: 20px;
      display: flex;
      align-items: center;
      justify-content: center;
    }

    .analyzer-step-icon mat-icon {
      font-size: 18px;
      width: 18px;
      height: 18px;
    }

    .analyzer-step.done .analyzer-step-icon mat-icon { color: var(--color-ok); }
    .analyzer-step:not(.done):not(.active) .analyzer-step-icon mat-icon { color: var(--color-line-strong); }

    .analyzer-progress-msg {
      text-align: center;
      color: var(--color-text-3);
      font-size: var(--text-sm);
      margin: 8px 0 0;
      font-style: italic;
    }

    /* Chat Section */
    .chat-section {
      background: var(--color-surface);
      border-radius: var(--radius-lg);
      box-shadow: var(--shadow-sm);
      overflow: hidden;
      display: flex;
      flex-direction: column;
      height: 600px;
    }

    .chat-header {
      display: flex;
      align-items: center;
      gap: 12px;
      padding: 16px 24px;
      background: var(--color-surface);
      color: var(--color-text);
      border-bottom: 1px solid var(--color-line);
    }

    .chat-header mat-icon { color: var(--color-primary); }

    .chat-header h4 {
      margin: 0;
      font-size: var(--text-xl);
    }

    .chat-messages {
      flex: 1;
      overflow-y: auto;
      padding: 24px;
      display: flex;
      flex-direction: column;
      gap: 16px;
      background: var(--color-canvas);
    }

    .message {
      display: flex;
      gap: 12px;
      max-width: 80%;
    }

    .message.user {
      align-self: flex-end;
      flex-direction: row-reverse;
    }

    .message-avatar {
      width: 36px;
      height: 36px;
      border-radius: 50%;
      display: flex;
      align-items: center;
      justify-content: center;
      flex-shrink: 0;
    }

    .message.assistant .message-avatar {
      background: var(--color-primary-soft);
      color: var(--color-primary);
    }

    .message.user .message-avatar {
      background: var(--color-line);
      color: var(--color-text-2);
    }

    .message-content {
      background: var(--color-surface);
      padding: 12px 16px;
      border-radius: 16px;
      box-shadow: var(--shadow-sm);
    }

    .message.user .message-content {
      background: var(--color-primary);
      color: var(--color-on-primary);
    }

    .message-text {
      font-size: var(--text-md);
      line-height: 1.6;
    }

    .message-text ul, .message-text ol {
      margin: 8px 0;
      padding-left: 20px;
    }

    .message-text li {
      margin: 4px 0;
    }

    .message-time {
      display: block;
      font-size: var(--text-xs);
      color: var(--color-text-3);
      margin-top: 6px;
    }

    .message.user .message-time {
      color: var(--color-on-primary);
      opacity: 0.75;
    }

    .typing-indicator {
      display: flex;
      gap: 4px;
      padding: 8px 0;
    }

    .typing-indicator span {
      width: 8px;
      height: 8px;
      border-radius: 50%;
      background: var(--color-primary);
      animation: typing 1.4s infinite ease-in-out;
    }

    .typing-indicator span:nth-child(2) { animation-delay: 0.2s; }
    .typing-indicator span:nth-child(3) { animation-delay: 0.4s; }

    @keyframes typing {
      0%, 60%, 100% { transform: translateY(0); opacity: 0.4; }
      30% { transform: translateY(-8px); opacity: 1; }
    }

    .quick-questions {
      display: flex;
      flex-wrap: wrap;
      gap: 8px;
      padding: 12px 24px;
      background: var(--color-surface-2);
      border-top: 1px solid var(--color-line);
    }

    .quick-label {
      font-size: var(--text-xs);
      color: var(--color-text-2);
      align-self: center;
      margin-right: 8px;
    }

    .quick-questions button {
      font-size: var(--text-xs);
      padding: 4px 12px;
      border-radius: 16px;
    }

    .chat-input {
      display: flex;
      align-items: center;
      gap: 12px;
      padding: 16px 24px;
      background: var(--color-surface);
      border-top: 1px solid var(--color-line);
    }

    .message-input {
      flex: 1;
    }

    ::ng-deep .message-input .mat-mdc-form-field-subscript-wrapper {
      display: none;
    }

    @media (max-width: 1200px) {
      .stats-row { grid-template-columns: repeat(3, 1fr); }
      .compliance-grid { grid-template-columns: repeat(2, 1fr); }
    }

    @media (max-width: 768px) {
      .stats-row { grid-template-columns: repeat(2, 1fr); }
      .filter-row { flex-direction: column; }
      .compliance-summary { grid-template-columns: repeat(2, 1fr); }
      .compliance-grid { grid-template-columns: 1fr; }
      .analytics-grid { grid-template-columns: 1fr; }
    }

    @media (max-width: 480px) {
      .stats-row { grid-template-columns: 1fr; }
      .compliance-summary { grid-template-columns: 1fr; }
    }

    /* Create Reminder Button */
    .create-reminder-btn {
      margin-left: 16px;
      font-size: var(--text-xs);
      height: 32px;
      line-height: 32px;
    }
    .create-reminder-btn mat-icon {
      font-size: 18px;
      width: 18px;
      height: 18px;
      margin-right: 4px;
    }

    /* Reminders Card */
    .reminders-card {
      background: var(--color-surface);
      border-radius: 12px;
    }
    .reminder-count-badge {
      background: var(--color-primary);
      color: var(--color-on-primary);
      border-radius: 12px;
      padding: 2px 8px;
      font-size: var(--text-xs);
      margin-left: 8px;
      vertical-align: middle;
    }
    .reminders-list {
      display: flex;
      flex-direction: column;
      gap: 8px;
    }
    .reminder-item {
      display: flex;
      align-items: center;
      justify-content: space-between;
      padding: 12px 16px;
      border-radius: 8px;
      background: var(--color-canvas);
      border: 1px solid var(--color-line);
      transition: all 0.2s;
    }
    .reminder-item:hover {
      background: var(--color-surface-2);
      border-color: var(--color-line-strong);
    }
    .reminder-sent {
      opacity: 0.6;
      background: var(--color-surface-2);
      border-color: var(--color-line);
    }
    .reminder-due {
      background: var(--color-warn-soft);
      border-color: var(--color-warn);
      animation: pulse-border 2s infinite;
    }
    @keyframes pulse-border {
      0%, 100% { border-color: var(--color-line-strong); }
      50% { border-color: var(--color-warn); }
    }
    .reminder-left {
      display: flex;
      align-items: center;
      gap: 12px;
      flex: 1;
    }
    .reminder-type-icon {
      width: 40px;
      height: 40px;
      border-radius: 8px;
      display: flex;
      align-items: center;
      justify-content: center;
      font-size: 20px;
      color: var(--color-on-primary);
    }
    .event-type-closingdate { background: var(--color-danger); color: var(--color-on-primary); }
    .event-type-briefing { background: var(--color-primary); color: var(--color-on-primary); }
    .event-type-sitevisit { background: var(--color-ok); color: var(--color-on-primary); }
    .event-type-clarification { background: var(--color-warn); color: var(--color-on-primary); }
    .event-type-evaluation { background: var(--color-cat-purple); color: var(--color-on-primary); }
    .reminder-info {
      display: flex;
      flex-direction: column;
      gap: 2px;
    }
    .reminder-info strong {
      font-size: var(--text-md);
      color: var(--color-text);
    }
    .reminder-meta {
      font-size: var(--text-xs);
      color: var(--color-text-3);
    }
    .reminder-emails {
      font-size: var(--text-xs);
      color: var(--color-primary);
      display: flex;
      align-items: center;
      gap: 4px;
    }
    .reminder-notes {
      font-size: var(--text-xs);
      color: var(--color-text-3);
      font-style: italic;
    }
    .reminder-actions {
      display: flex;
      align-items: center;
      gap: 4px;
    }

    /* Reminder Dialog Overlay */
    .reminder-overlay {
      position: fixed;
      top: 0;
      left: 0;
      width: 100vw;
      height: 100vh;
      background: var(--color-scrim);
      z-index: 1100;
      display: flex;
      align-items: center;
      justify-content: center;
      backdrop-filter: blur(4px);
    }
    .reminder-dialog {
      background: var(--color-surface);
      border-radius: var(--radius-lg);
      width: 520px;
      max-width: 95vw;
      max-height: 90vh;
      overflow-y: auto;
      box-shadow: var(--shadow-lg);
      animation: dialog-in 0.25s ease-out;
    }
    @keyframes dialog-in {
      from { transform: scale(0.9); opacity: 0; }
      to { transform: scale(1); opacity: 1; }
    }
    .reminder-dialog-header {
      display: flex;
      align-items: center;
      gap: 12px;
      padding: 20px 24px;
      background: var(--color-surface);
      color: var(--color-text);
      border-bottom: 1px solid var(--color-line);
      border-radius: var(--radius-lg) var(--radius-lg) 0 0;
    }
    .reminder-dialog-header mat-icon { color: var(--color-primary); }
    .reminder-dialog-header h2 {
      margin: 0;
      font-size: var(--text-xl);
      flex: 1;
    }
    .reminder-dialog-header button {
      color: var(--color-text-2);
    }
    .reminder-dialog-body {
      padding: 24px;
      display: flex;
      flex-direction: column;
      gap: 12px;
    }
    .full-width {
      width: 100%;
    }
    .reminder-preview {
      display: flex;
      align-items: center;
      gap: 8px;
      padding: 12px 16px;
      background: var(--color-ok-soft);
      border-radius: 8px;
      font-size: var(--text-sm);
      color: var(--color-ok);
    }
    .reminder-preview mat-icon {
      font-size: 20px;
      color: var(--color-ok);
    }
    .reminder-dialog-actions {
      display: flex;
      justify-content: flex-end;
      gap: 12px;
      padding: 16px 24px;
      border-top: 1px solid var(--color-line);
    }

    /* ========== ARTWORK VAULT STYLES ========== */
    .artwork-header {
      display: flex;
      justify-content: space-between;
      align-items: flex-start;
      flex-wrap: wrap;
      gap: 16px;
      margin-bottom: 24px;
    }
    .artwork-header-left h2 {
      display: flex;
      align-items: center;
      gap: 10px;
      margin: 0;
      font-size: var(--text-3xl);
      font-weight: 700;
      color: var(--color-text);
    }
    .artwork-header-left h2 mat-icon { font-size: 28px; width: 28px; height: 28px; color: var(--color-cat-purple); }
    .artwork-subtitle { margin: 4px 0 0; color: var(--color-text-2); font-size: var(--text-md); }
    .artwork-header-actions {
      display: flex;
      gap: 12px;
      align-items: center;
      flex-wrap: wrap;
    }
    .artwork-search { width: 220px; }
    .artwork-filter-field { width: 160px; }
    .artwork-search .mat-mdc-form-field-subscript-wrapper,
    .artwork-filter-field .mat-mdc-form-field-subscript-wrapper { display: none; }

    .artwork-stats-row {
      display: flex;
      gap: 12px;
      margin-bottom: 24px;
      flex-wrap: wrap;
    }
    .artwork-stat-chip {
      display: flex;
      align-items: center;
      gap: 6px;
      background: var(--color-surface);
      padding: 8px 16px;
      border-radius: 20px;
      font-size: var(--text-sm);
      font-weight: 500;
      color: var(--color-text-2);
      border: 1px solid var(--color-line);
    }
    .artwork-stat-chip mat-icon { font-size: 18px; width: 18px; height: 18px; color: var(--color-cat-purple); }
    .artwork-stat-chip.pending { border-color: var(--color-warn); }
    .artwork-stat-chip.pending mat-icon { color: var(--color-warn); }
    .artwork-stat-chip.sent { border-color: var(--color-ok); }
    .artwork-stat-chip.sent mat-icon { color: var(--color-ok); }
    .artwork-stat-chip.linked { border-color: var(--color-primary); }
    .artwork-stat-chip.linked mat-icon { color: var(--color-primary); }

    .artwork-grid {
      display: grid;
      grid-template-columns: repeat(auto-fill, minmax(280px, 1fr));
      gap: 20px;
    }
    .artwork-card {
      border-radius: var(--radius-lg);
      overflow: hidden;
      transition: all 0.3s ease;
      border: 2px solid transparent;
    }
    .artwork-card:hover { transform: translateY(-4px); box-shadow: var(--shadow-md); }
    .artwork-card.has-annotations { border-color: var(--color-warn); }
    .artwork-card.sent-to-marketing { border-color: var(--color-ok); }

    .artwork-card-preview {
      position: relative;
      height: 180px;
      background: var(--color-surface-2);
      display: flex;
      align-items: center;
      justify-content: center;
      cursor: pointer;
      overflow: hidden;
    }
    .artwork-pdf-thumb, .artwork-img-thumb {
      display: flex;
      flex-direction: column;
      align-items: center;
      gap: 8px;
      color: var(--color-text-3);
    }
    .artwork-pdf-thumb mat-icon { font-size: 56px; width: 56px; height: 56px; color: var(--color-danger); }
    .artwork-img-thumb mat-icon { font-size: 56px; width: 56px; height: 56px; color: var(--color-primary); }
    .artwork-pdf-thumb span, .artwork-img-thumb span { font-size: var(--text-xs); font-weight: 700; letter-spacing: 1px; }

    .artwork-card-overlay {
      position: absolute;
      inset: 0;
      background: var(--color-scrim);
      display: flex;
      flex-direction: column;
      align-items: center;
      justify-content: center;
      color: var(--color-on-dark);
      opacity: 0;
      transition: opacity 0.3s ease;
      gap: 4px;
    }
    .artwork-card-preview:hover .artwork-card-overlay { opacity: 1; }
    .artwork-card-overlay mat-icon { font-size: 32px; width: 32px; height: 32px; }
    .artwork-card-overlay span { font-size: var(--text-sm); font-weight: 500; }

    .annotation-badge {
      position: absolute;
      top: 10px;
      right: 10px;
      background: var(--color-warn);
      color: var(--color-on-primary);
      border-radius: 20px;
      padding: 4px 10px;
      font-size: var(--text-xs);
      font-weight: 600;
      display: flex;
      align-items: center;
      gap: 4px;
      box-shadow: var(--shadow-sm);
    }
    .annotation-badge mat-icon { font-size: 14px; width: 14px; height: 14px; }
    .sent-badge {
      position: absolute;
      top: 10px;
      left: 10px;
      background: var(--color-ok);
      color: var(--color-on-primary);
      border-radius: 20px;
      padding: 4px 10px;
      font-size: var(--text-xs);
      font-weight: 600;
      display: flex;
      align-items: center;
      gap: 4px;
      box-shadow: var(--shadow-sm);
    }
    .sent-badge mat-icon { font-size: 14px; width: 14px; height: 14px; }

    .linked-badge {
      position: absolute;
      top: 10px;
      right: 10px;
      background: var(--color-primary);
      color: var(--color-on-primary);
      border-radius: 20px;
      padding: 4px 10px;
      font-size: var(--text-xs);
      font-weight: 600;
      display: flex;
      align-items: center;
      gap: 4px;
      box-shadow: var(--shadow-sm);
    }
    .linked-badge mat-icon { font-size: 14px; width: 14px; height: 14px; }

    .artwork-card-info { padding: 16px; }
    .artwork-card-title {
      margin: 0 0 8px;
      font-size: var(--text-md);
      font-weight: 600;
      color: var(--color-text);
      white-space: nowrap;
      overflow: hidden;
      text-overflow: ellipsis;
    }
    .artwork-card-meta {
      display: flex;
      gap: 8px;
      margin-bottom: 8px;
    }
    .artwork-company-chip, .artwork-category-chip {
      font-size: var(--text-xs);
      padding: 2px 8px;
      border-radius: 10px;
      font-weight: 600;
    }
    .artwork-category-chip { background: var(--color-cat-purple-soft); color: var(--color-cat-purple); }
    .artwork-card-details {
      display: flex;
      gap: 12px;
      font-size: var(--text-xs);
      color: var(--color-text-3);
    }
    .artwork-detail { display: flex; align-items: center; gap: 4px; }
    .artwork-detail mat-icon { font-size: 14px; width: 14px; height: 14px; }
    .artwork-tender-link {
      margin-top: 8px;
      display: flex;
      align-items: center;
      gap: 4px;
      font-size: var(--text-xs);
      color: var(--color-primary);
      font-weight: 500;
    }
    .artwork-tender-link mat-icon { font-size: 14px; width: 14px; height: 14px; }
    .artwork-card-actions { display: flex; justify-content: flex-end; padding: 4px 8px; }
    .artwork-card-actions .delete-btn { color: var(--color-danger); }


    /* Artwork Overlay Dialogs */
    .artwork-overlay {
      position: fixed;
      inset: 0;
      background: var(--color-scrim);
      z-index: 1002;
      display: flex;
      align-items: center;
      justify-content: center;
      backdrop-filter: blur(4px);
    }
    .artwork-upload-dialog, .send-marketing-dialog, .link-tender-dialog {
      background: var(--color-surface);
      border-radius: var(--radius-lg);
      width: 90%;
      max-width: 560px;
      max-height: 90vh;
      overflow-y: auto;
      box-shadow: var(--shadow-lg);
    }
    .artwork-dialog-header {
      display: flex;
      align-items: center;
      gap: 12px;
      padding: 20px 24px;
      border-bottom: 1px solid var(--color-line);
    }
    .artwork-dialog-header mat-icon { font-size: 28px; width: 28px; height: 28px; color: var(--color-cat-purple); }
    .artwork-dialog-header.send-header mat-icon { color: var(--color-ok); }
    .artwork-dialog-header.link-header mat-icon { color: var(--color-primary); }
    .artwork-dialog-header h2 { margin: 0; flex: 1; font-size: var(--text-2xl); font-weight: 700; }
    .artwork-dialog-body { padding: 24px; }
    .artwork-dialog-body .full-width { width: 100%; }
    .current-link-info {
      display: flex;
      align-items: center;
      gap: 10px;
      background: var(--color-primary-soft);
      color: var(--color-primary-hover);
      border-radius: 12px;
      padding: 12px 16px;
      margin-bottom: 20px;
      font-size: var(--text-sm);
      font-weight: 500;
    }
    .current-link-info mat-icon { font-size: 20px; width: 20px; height: 20px; }
    .artwork-dialog-actions {
      display: flex;
      justify-content: flex-end;
      gap: 12px;
      padding: 16px 24px;
      border-top: 1px solid var(--color-line);
    }
    .artwork-drop-zone {
      border: 2px dashed var(--color-line-strong);
      border-radius: 16px;
      padding: 40px 20px;
      text-align: center;
      cursor: pointer;
      transition: all 0.3s ease;
      margin-bottom: 20px;
      background: var(--color-canvas);
    }
    .artwork-drop-zone:hover, .artwork-drop-zone.dragover {
      border-color: var(--color-cat-purple);
      background: var(--color-cat-purple-soft);
    }

    /* Send to Marketing */
    .send-summary-card {
      background: var(--color-surface-2);
      border-radius: 12px;
      padding: 16px;
      margin-bottom: 20px;
    }
    .send-summary-info {
      display: flex;
      align-items: center;
      gap: 12px;
    }
    .send-summary-info mat-icon { font-size: 36px; width: 36px; height: 36px; color: var(--color-cat-purple); }
    .send-summary-info div { display: flex; flex-direction: column; }
    .send-summary-info strong { font-size: var(--text-md); }
    .send-summary-info span { font-size: var(--text-sm); color: var(--color-text-2); }

    .send-annotations-preview {
      margin-bottom: 20px;
      max-height: 200px;
      overflow-y: auto;
    }
    .send-annotations-preview h4 { margin: 0 0 12px; font-size: var(--text-md); color: var(--color-text); }
    .send-annotation-item {
      display: flex;
      align-items: flex-start;
      gap: 10px;
      padding: 8px 12px;
      border-left: 3px solid var(--color-line-strong);
      margin-bottom: 8px;
      background: var(--color-canvas);
      border-radius: 0 8px 8px 0;
    }
    .send-ann-num {
      color: var(--color-on-dark);
      border-radius: 50%;
      width: 24px;
      height: 24px;
      display: flex;
      align-items: center;
      justify-content: center;
      font-size: var(--text-xs);
      font-weight: 700;
      flex-shrink: 0;
    }
    .send-ann-text { font-size: var(--text-sm); color: var(--color-text-2); line-height: 1.4; }

    .send-progress-section {
      padding: 16px 24px 20px;
      border-top: 1px solid var(--color-line);
    }
    .send-progress-bar {
      height: 8px;
      background: var(--color-line);
      border-radius: 4px;
      overflow: hidden;
      margin-bottom: 10px;
    }
    .send-progress-fill {
      height: 100%;
      background: var(--color-cat-purple);
      border-radius: 4px;
      transition: width 0.4s ease;
    }
    .send-progress-info {
      display: flex;
      justify-content: space-between;
      align-items: center;
    }
    .send-progress-status {
      font-size: var(--text-sm);
      color: var(--color-text-2);
      font-weight: 500;
    }
    .send-progress-percent {
      font-size: var(--text-sm);
      color: var(--color-cat-purple);
      font-weight: 700;
    }

    /* Artwork Viewer */
    .artwork-viewer-overlay {
      position: fixed;
      inset: 0;
      background: var(--color-scrim);
      z-index: 1001;
      display: flex;
      flex-direction: column;
    }
    .artwork-viewer-container {
      display: flex;
      flex-direction: column;
      height: 100vh;
      width: 100vw;
    }
    .artwork-viewer-header {
      display: flex;
      justify-content: space-between;
      align-items: center;
      padding: 12px 20px;
      background: var(--color-surface);
      border-bottom: 1px solid var(--color-line);
      z-index: 10;
    }
    .viewer-header-left {
      display: flex;
      align-items: center;
      gap: 12px;
    }
    .viewer-header-left mat-icon { font-size: 24px; width: 24px; height: 24px; color: var(--color-cat-purple); }
    .viewer-header-left h3 { margin: 0; font-size: var(--text-lg); font-weight: 600; }
    .viewer-company-chip {
      font-size: var(--text-xs);
      padding: 2px 10px;
      border-radius: 10px;
      font-weight: 600;
    }
    .viewer-header-right { display: flex; gap: 4px; }

    .artwork-viewer-body {
      display: flex;
      flex: 1;
      overflow: hidden;
    }

    .annotation-toolbar {
      display: flex;
      align-items: center;
      gap: 12px;
      padding: 8px 16px;
      background: var(--color-surface-2);
      border-bottom: 1px solid var(--color-line);
      position: absolute;
      top: 0;
      left: 0;
      right: 320px;
      z-index: 5;
    }
    .tool-group { display: flex; gap: 4px; }
    .tool-group button.active { background: var(--color-cat-purple); color: var(--color-on-primary); border-radius: 8px; }
    .color-picker-field { width: 110px; }
    .color-picker-field .mat-mdc-form-field-subscript-wrapper { display: none; }
    .color-dot {
      display: inline-block;
      width: 12px;
      height: 12px;
      border-radius: 50%;
      margin-right: 6px;
      vertical-align: middle;
    }
    .annotation-count {
      margin-left: auto;
      display: flex;
      align-items: center;
      gap: 6px;
      font-size: var(--text-sm);
      font-weight: 500;
      color: var(--color-text-2);
    }
    .annotation-count mat-icon { font-size: 18px; width: 18px; height: 18px; }

    .artwork-preview-area {
      flex: 1;
      overflow: auto;
      background: var(--color-line);
      margin-top: 48px;
    }
    .artwork-preview-area.artwork-preview-full {
      margin-top: 0;
    }
    .viewer-tender-chip {
      display: inline-flex;
      align-items: center;
      gap: 6px;
      background: var(--color-primary-soft);
      color: var(--color-primary);
      padding: 4px 12px;
      border-radius: 16px;
      font-size: var(--text-sm);
      font-weight: 600;
    }
    .viewer-tender-chip mat-icon { font-size: 16px; width: 16px; height: 16px; }
    .artwork-scroll-content {
      position: relative;
      min-height: 100%;
      display: flex;
      flex-direction: column;
      align-items: center;
      padding: 16px 0;
      gap: 8px;
    }
    .pdf-page-canvas {
      display: block;
      background: var(--color-surface);
      box-shadow: var(--shadow-md);
      max-width: 100%;
    }
    .artwork-image-preview {
      max-width: 100%;
      max-height: 100%;
      object-fit: contain;
      display: block;
      margin: auto;
    }

    .toolbar-hint {
      display: flex;
      align-items: center;
      gap: 4px;
      font-size: var(--text-xs);
      color: var(--color-cat-purple);
      background: var(--color-cat-purple-soft);
      padding: 2px 10px;
      border-radius: 12px;
      font-weight: 500;
      white-space: nowrap;
    }
    .toolbar-hint mat-icon {
      font-size: 14px;
      width: 14px;
      height: 14px;
    }

    .annotations-layer {
      position: absolute;
      inset: 0;
      pointer-events: none;
      z-index: 2;
    }
    .annotation-pin {
      position: absolute;
      pointer-events: all;
      cursor: pointer;
      z-index: 2;
    }
    .annotation-marker {
      width: 32px;
      height: 32px;
      border-radius: 50%;
      display: flex;
      align-items: center;
      justify-content: center;
      color: var(--color-on-dark);
      box-shadow: var(--shadow-md);
      position: relative;
      transition: transform 0.2s ease;
    }
    .annotation-marker:hover { transform: scale(1.15); }
    .annotation-marker mat-icon { font-size: 16px; width: 16px; height: 16px; }
    .annotation-number {
      position: absolute;
      top: -6px;
      right: -6px;
      background: var(--color-surface);
      color: var(--color-text);
      border-radius: 50%;
      width: 18px;
      height: 18px;
      font-size: var(--text-xs);
      font-weight: 700;
      display: flex;
      align-items: center;
      justify-content: center;
      box-shadow: var(--shadow-sm);
    }

    .annotation-popup {
      position: absolute;
      top: 36px;
      left: -4px;
      width: 240px;
      background: var(--color-surface);
      border-radius: 12px;
      box-shadow: var(--shadow-lg);
      border: 2px solid var(--color-line-strong);
      overflow: hidden;
      z-index: 10;
    }
    .annotation-popup-header {
      display: flex;
      justify-content: space-between;
      align-items: center;
      padding: 6px 12px;
      color: var(--color-on-dark);
      font-size: var(--text-xs);
      font-weight: 600;
    }
    .annotation-popup-header button { color: var(--color-on-dark); transform: scale(0.7); }
    .annotation-text {
      width: 100%;
      border: none;
      padding: 10px 12px;
      font-size: var(--text-sm);
      font-family: inherit;
      resize: none;
      outline: none;
    }

    /* Annotations Side Panel */
    .annotations-panel {
      width: 320px;
      background: var(--color-surface);
      border-left: 1px solid var(--color-line);
      display: flex;
      flex-direction: column;
      overflow: hidden;
    }
    .annotations-panel-header {
      padding: 16px 20px;
      border-bottom: 1px solid var(--color-line);
    }
    .annotations-panel-header h4 {
      margin: 0;
      display: flex;
      align-items: center;
      gap: 8px;
      font-size: var(--text-lg);
      font-weight: 600;
    }
    .annotations-panel-header h4 mat-icon { font-size: 20px; width: 20px; height: 20px; color: var(--color-cat-purple); }
    .annotations-list {
      flex: 1;
      overflow-y: auto;
      padding: 12px;
    }
    .no-annotations {
      text-align: center;
      padding: 40px 20px;
      color: var(--color-text-3);
    }
    .no-annotations mat-icon { font-size: 40px; width: 40px; height: 40px; color: var(--color-line-strong); margin-bottom: 12px; }
    .no-annotations p { font-size: var(--text-sm); line-height: 1.6; }

    .annotation-list-item {
      border-left: 3px solid var(--color-line-strong);
      padding: 12px;
      margin-bottom: 12px;
      border-radius: 0 12px 12px 0;
      background: var(--color-canvas);
      transition: background 0.2s;
      cursor: pointer;
    }
    .annotation-list-item:hover { background: var(--color-surface-2); }
    .annotation-item-header {
      display: flex;
      align-items: center;
      gap: 8px;
      margin-bottom: 8px;
    }
    .annotation-item-number {
      color: var(--color-on-dark);
      border-radius: 50%;
      width: 24px;
      height: 24px;
      display: flex;
      align-items: center;
      justify-content: center;
      font-size: var(--text-xs);
      font-weight: 700;
    }
    .annotation-item-type { font-size: var(--text-xs); color: var(--color-text-3); flex: 1; }
    .annotation-item-text {
      width: 100%;
      border: 1px solid var(--color-line);
      border-radius: 8px;
      padding: 8px;
      font-size: var(--text-sm);
      font-family: inherit;
      resize: none;
      outline: none;
      background: var(--color-surface);
    }
    .annotation-item-text:focus { border-color: var(--color-cat-purple); }
    .annotation-item-time { font-size: var(--text-xs); color: var(--color-text-3); margin-top: 6px; display: block; }

    .annotations-panel-footer {
      padding: 16px;
      border-top: 1px solid var(--color-line);
    }
    .send-marketing-btn {
      width: 100%;
      background: var(--color-ok) !important;
      color: var(--color-on-primary) !important;
      border-radius: 12px !important;
      padding: 10px !important;
      font-weight: 600;
    }

    @media (max-width: 768px) {
      .artwork-header { flex-direction: column; }
      .artwork-header-actions { width: 100%; }
      .artwork-search { width: 100%; }
      .artwork-grid { grid-template-columns: 1fr; }
      .annotations-panel { width: 260px; }
    }
  `]
})
export class TendersComponent implements OnInit, OnDestroy, AfterViewChecked {
  @ViewChild(MatPaginator) paginator!: MatPaginator;
  @ViewChild(MatSort) sort!: MatSort;

  private destroy$ = new Subject<void>();
  
  // Data
  tenders: Tender[] = [];
  tendersDataSource = new MatTableDataSource<Tender>();
  stats: TenderStats | null = null;
  complianceDocs: ComplianceDocument[] = [];
  complianceSummary: ComplianceSummary | null = null;
  calendarEvents: CalendarEvent[] = [];
  calendarDays: { date: Date; currentMonth: boolean; isToday: boolean; events: CalendarEvent[] }[] = [];
  calendarMonth = new Date();

  // UI State
  loading = false;
  selectedTab = 0;
  searchTerm = '';
  selectedCompany = '';
  selectedProvince = '';
  selectedStatus = '';
  selectedDepartment = '';

  // Loading progress
  loadingProgress = 0;
  loadingStage = 0;
  loadingMessage = 'Initializing...';
  private progressInterval: any;
  readonly loadingSteps = [
    { icon: 'lock', label: 'Authenticating', detail: 'Securing connection...' },
    { icon: 'cloud_download', label: 'Fetching Tenders', detail: 'Loading tender records...' },
    { icon: 'verified', label: 'Compliance', detail: 'Checking compliance data...' },
    { icon: 'dashboard', label: 'Ready', detail: 'Building tender dashboard...' }
  ];

  // Display columns
  displayedColumns = ['companyCode', 'tenderNumber', 'title', 'province', 'clerk', 'closingDate', 'status', 'samples', 'artwork', 'actions'];

  // Reference data
  companies: Company[] = [
    { code: 'PMT', name: 'Promed Tech', color: '#1976D2' },
    { code: 'SBT', name: 'Sebenzani', color: '#4CAF50' },
    { code: 'ACM', name: 'Access Medical', color: '#9C27B0' },
    { code: 'PHT', name: 'Pharmatech', color: '#FF5722' },
    { code: 'SEY', name: 'SharpEye', color: '#E91E63' },
    { code: 'SAW', name: 'SA Wellness', color: '#00BCD4' },
    { code: 'PHC', name: 'Pharmacare', color: '#FF9800' },
    { code: 'JVT', name: 'Joint Venture', color: '#607D8B' }
  ];

  provinces = ['KZN', 'WC', 'EC', 'GP', 'FS', 'NC', 'NW', 'LP', 'MP'];

  statuses: { value: string; label: string; color: string; tone: ChipTone }[] = [
    { value: 'Draft', label: 'Draft', color: 'var(--color-warn)', tone: 'warn' },
    { value: 'Submitted', label: 'Submitted', color: 'var(--color-info)', tone: 'info' },
    { value: 'Clarification', label: 'Clarification', color: 'var(--color-warn)', tone: 'warn' },
    { value: 'Evaluation', label: 'Evaluation', color: 'var(--color-info)', tone: 'info' },
    { value: 'Awarded', label: 'Awarded', color: 'var(--color-ok)', tone: 'ok' },
    { value: 'Lost', label: 'Lost', color: 'var(--color-danger)', tone: 'danger' },
    { value: 'Cancelled', label: 'Cancelled', color: 'var(--color-text-3)', tone: 'neutral' }
  ];

  workflowStatuses = ['Draft', 'Review', 'Director Signoff', 'Submission Ready'];

  departments = ['Health', 'Education', 'Infrastructure', 'Transport', 'Social Development', 'Treasury', 'Other'];

  documentTypes = [
    { value: 'CSD', label: 'CSD Registration', icon: 'verified' },
    { value: 'TaxClearance', label: 'Tax Clearance', icon: 'receipt' },
    { value: 'BBBEE', label: 'B-BBEE Certificate', icon: 'workspace_premium' },
    { value: 'CIDB', label: 'CIDB Grading', icon: 'construction' },
    { value: 'CompanyRegistration', label: 'Company Registration', icon: 'business' },
    { value: 'BankConfirmation', label: 'Bank Confirmation', icon: 'account_balance' },
    { value: 'COIDA', label: 'COIDA Letter', icon: 'security' },
    { value: 'ISO', label: 'ISO Certification', icon: 'stars' }
  ];

  // AI Document Analyzer
  analyzerDocument: File | null = null;
  analyzerMessages: { id: number; role: 'user' | 'assistant'; content: string; timestamp: Date }[] = [];
  isDragOver = false;
  documentAnalyzed = false;
  analyzingDocument = false;
  aiThinking = false;
  analyzerQuestion = '';

  // Analyzer progress tracking
  analyzerProgressPercent = 0;
  analyzerCurrentStep = 0;
  analyzerElapsedTime = '0:00';
  analyzerProgressMessage = 'Uploading document...';
  analyzerProgressSteps = [
    { label: 'Uploading document to server' },
    { label: 'Extracting text from PDF' },
    { label: 'Analyzing content with AI' },
    { label: 'Generating summary' }
  ];
  private analyzerTimerInterval: any = null;
  private analyzerProgressTimeouts: any[] = [];
  private analyzerStartTime = 0;

  // Tender Reminders
  reminders: TenderReminder[] = [];
  showReminderDialog = false;
  reminderForm = {
    tenderId: 0,
    eventType: '',
    daysBefore: 3,
    emailRecipients: '',
    notes: ''
  };
  selectedReminderTender: Tender | null = null;
  reminderEventTypes = [
    { value: 'ClosingDate', label: 'Closing Date', icon: 'event_busy' },
    { value: 'Briefing', label: 'Compulsory Briefing', icon: 'groups' },
    { value: 'SiteVisit', label: 'Site Visit', icon: 'location_on' },
    { value: 'Clarification', label: 'Clarification Deadline', icon: 'help_outline' },
    { value: 'Evaluation', label: 'Evaluation Date', icon: 'rate_review' }
  ];

  // ==================== ARTWORK VAULT ====================
  artworkFiles: ArtworkFile[] = [];
  filteredArtworkFiles: ArtworkFile[] = [];
  selectedArtwork: ArtworkFile | null = null;
  showArtworkViewer = false;
  showArtworkUploadDialog = false;
  showSendToMarketingDialog = false;
  sendToMarketingArtwork: ArtworkFile | null = null;
  artworkSearchTerm = '';
  artworkCompanyFilter = '';
  artworkCategoryFilter = '';
  artworkDragOver = false;
  artworkUploadFile: File | null = null;
  artworkUploading = false;
  sendingToMarketing = false;
  sendToMarketingProgress = 0;
  sendToMarketingStatus = '';
  private marketingProgressTimer: any;
  annotationMode: 'note' | 'highlight' | 'arrow' = 'note';
  annotationColor = '#FF5722';
  editingAnnotation: ArtworkAnnotation | null = null;
  pdfPages: { pageNum: number; width: number; height: number; rendered: boolean }[] = [];
  private pdfPagesNeedRender = false;
  @ViewChildren('pdfCanvas') pdfCanvases!: QueryList<ElementRef<HTMLCanvasElement>>;

  // Link to Tender
  showLinkTenderDialog = false;
  linkTenderArtwork: ArtworkFile | null = null;
  linkTenderSelectedId = 0;
  linkingTender = false;

  artworkUploadForm = {
    companyCode: '',
    category: '',
    tenderId: 0,
    notes: ''
  };

  sendToMarketingForm = {
    recipients: 'graphics@promedtechnologies.co.za, mpilo@promedtechnologies.co.za',
    priority: 'normal',
    message: '',
    requestedByDate: null as Date | null
  };

  artworkCategories = [
    { value: 'Label', label: 'Product Label' },
    { value: 'Box', label: 'Box / Packaging' },
    { value: 'Insert', label: 'Package Insert' },
    { value: 'Brochure', label: 'Brochure' },
    { value: 'TenderDoc', label: 'Tender Document' },
    { value: 'SampleLabel', label: 'Sample Label' },
    { value: 'Certificate', label: 'Certificate' },
    { value: 'Marketing', label: 'Marketing Material' },
    { value: 'Logo', label: 'Logo / Branding' },
    { value: 'Other', label: 'Other' }
  ];

  constructor(
    private tenderService: TenderService,
    private artworkService: ArtworkService,
    private authService: AuthService,
    private dialog: MatDialog,
    private toast: ToastService,
    private http: HttpClient,
    private sanitizer: DomSanitizer,
    private readonly confirmDialog: ConfirmService
  ) {}

  ngOnInit(): void {
    this.loadData();
    this.loadArtworkFiles();
  }

  ngAfterViewInit(): void {
    this.tendersDataSource.paginator = this.paginator;
    this.tendersDataSource.sort = this.sort;
    this.tendersDataSource.sortingDataAccessor = (item: Tender, property: string) => {
      if (property === 'clerk') return item.contactPerson || '';
      if (property === 'samples') return item.samplesStatus || 'Not Started';
      if (property === 'artwork') return item.artworkStatus || 'Not Started';
      return (item as any)[property];
    };
  }

  ngAfterViewChecked(): void {
    if (this.pdfPagesNeedRender && this.pdfCanvases && this.pdfCanvases.length > 0) {
      this.pdfPagesNeedRender = false;
      this.renderPdfCanvases();
    }
  }

  ngOnDestroy(): void {
    this.destroy$.next();
    this.destroy$.complete();
    this.stopLoadingProgress();
  }

  loadData(): void {
    this.loading = true;
    this.startLoadingProgress();
    forkJoin({
      tenders: this.tenderService.getTenders(),
      stats: this.tenderService.getStats(),
      compliance: this.tenderService.getComplianceDocuments(),
      complianceSummary: this.tenderService.getComplianceSummary(),
      calendar: this.tenderService.getCalendarEvents()
    }).pipe(takeUntil(this.destroy$)).subscribe({
      next: (data) => {
        this.finishLoadingProgress(() => {
          this.tenders = data.tenders;
          this.tendersDataSource.data = data.tenders;
          this.stats = data.stats;
          this.complianceDocs = data.compliance;
          this.complianceSummary = data.complianceSummary;
          this.calendarEvents = data.calendar;
          this.buildCalendar();
          this.loading = false;
          this.loadReminders();
        });
      },
      error: (err) => {
        console.error('Error loading data:', err);
        this.stopLoadingProgress();
        this.loading = false;
        this.toast.error('Error loading tender data');
      }
    });
  }

  private startLoadingProgress(): void {
    this.loadingProgress = 0;
    this.loadingStage = 0;
    this.loadingMessage = this.loadingSteps[0].detail;
    this.progressInterval = setInterval(() => {
      const max = 88;
      if (this.loadingProgress < max) {
        const increment = Math.max(0.3, (max - this.loadingProgress) * 0.06);
        this.loadingProgress = Math.min(max, this.loadingProgress + increment);
      }
      const newStage = this.loadingProgress < 20 ? 0 : this.loadingProgress < 45 ? 1 : this.loadingProgress < 70 ? 2 : 3;
      if (newStage !== this.loadingStage) {
        this.loadingStage = newStage;
        this.loadingMessage = this.loadingSteps[newStage].detail;
      }
    }, 120);
  }

  private finishLoadingProgress(callback: () => void): void {
    clearInterval(this.progressInterval);
    this.loadingStage = 3;
    this.loadingMessage = 'Almost there...';
    const finish = setInterval(() => {
      this.loadingProgress = Math.min(100, this.loadingProgress + 4);
      if (this.loadingProgress >= 100) {
        clearInterval(finish);
        this.loadingMessage = 'Complete!';
        setTimeout(() => callback(), 300);
      }
    }, 30);
  }

  private stopLoadingProgress(): void {
    clearInterval(this.progressInterval);
    this.loadingProgress = 0;
    this.loadingStage = 0;
  }

  applyFilters(): void {
    this.showOverdueOnly = false;
    this.loading = true;
    this.tenderService.getTenders({
      status: this.selectedStatus || undefined,
      province: this.selectedProvince || undefined,
      department: this.selectedDepartment || undefined,
      companyCode: this.selectedCompany || undefined,
      search: this.searchTerm || undefined
    }).pipe(takeUntil(this.destroy$)).subscribe({
      next: (tenders) => {
        this.tendersDataSource.data = tenders;
        this.loading = false;
      },
      error: () => {
        this.loading = false;
        this.toast.error('Error filtering tenders');
      }
    });
  }

  clearFilters(): void {
    this.searchTerm = '';
    this.selectedCompany = '';
    this.selectedProvince = '';
    this.selectedStatus = '';
    this.selectedDepartment = '';
    this.showOverdueOnly = false;
    this.tendersDataSource.data = this.tenders;
  }

  /** Expired = still being prepared (Draft → Submission Ready) but the closing date has passed,
   *  so it can no longer be submitted. Mirrors the server, which leaves these out of Active Tenders. */
  showOverdueOnly = false;
  isOverdue(t: Tender): boolean {
    return this.workflowStatuses.includes(t.status) && !!t.closingDate && this.getDaysUntilClosing(t.closingDate) < 0;
  }
  get overdueCount(): number {
    return this.tenders.filter(t => this.isOverdue(t)).length;
  }
  filterOverdue(): void {
    this.searchTerm = '';
    this.selectedCompany = '';
    this.selectedProvince = '';
    this.selectedStatus = '';
    this.selectedDepartment = '';
    this.showOverdueOnly = true;
    this.selectedTab = 0;
    this.tendersDataSource.data = this.tenders.filter(t => this.isOverdue(t));
  }

  /** Countdown ring fill (out of 100) over a 30-day window; full red ring when overdue. */
  ringFill(days: number): number {
    if (days < 0) return 100;
    if (days === 0) return 0;
    return Math.max(4, Math.min(100, Math.round((days / 30) * 100)));
  }
  ringTone(days: number): 'danger' | 'warn' | 'ok' {
    return days <= 2 ? 'danger' : days <= 7 ? 'warn' : 'ok';
  }
  ringLabel(days: number): string {
    return days < 0 ? '!' : days > 99 ? '99+' : String(days);
  }
  daysLabel(days: number): string {
    const n = Math.abs(days);
    const unit = n === 1 ? 'day' : 'days';
    return days < 0 ? `${n} ${unit} overdue` : days === 0 ? 'Closes today' : `${n} ${unit} left`;
  }

  /** Round logo for companies that have one; the rest keep the coloured code chip. */
  logoFor(code: string): string { return companyLogo(code); }
  hasCompanyLogo(code: string): boolean { return !!code && !companyLogo(code).endsWith('/rocket-round.png'); }
  getCompanyName(code: string): string { return this.companies.find(c => c.code === code)?.name || code; }

  filterByStatus(status: string | null): void {
    this.selectedStatus = status || '';
    this.applyFilters();
  }

  filterByClosingWeek(): void {
    const now = new Date();
    const endOfWeek = new Date(now.getTime() + 7 * 24 * 60 * 60 * 1000);
    this.tenderService.getTenders({ fromDate: now, toDate: endOfWeek }).subscribe({
      next: (tenders) => {
        this.tendersDataSource.data = tenders;
      }
    });
  }

  getCompanyColor(code: string): string {
    return this.companies.find(c => c.code === code)?.color || '#666';
  }

  getStatusTone(status: string): ChipTone | undefined {
    return this.statuses.find(s => s.value === status)?.tone;
  }

  progressTone(status: string | undefined): ChipTone {
    const tones: { [key: string]: ChipTone } = {
      'In Progress': 'info',
      'Submitted': 'warn',
      'Approved': 'ok',
      'Rejected': 'danger'
    };
    return tones[status || 'Not Started'] || 'neutral';
  }

  getDaysUntilClosing(date: Date): number {
    const closing = new Date(date);
    const now = new Date();
    return Math.ceil((closing.getTime() - now.getTime()) / (1000 * 60 * 60 * 24));
  }

  getComplianceDoc(companyCode: string, docType: string): ComplianceDocument | undefined {
    return this.complianceDocs.find(d => d.companyCode === companyCode && d.documentType === docType);
  }

  // Calendar methods
  buildCalendar(): void {
    const year = this.calendarMonth.getFullYear();
    const month = this.calendarMonth.getMonth();
    const firstDay = new Date(year, month, 1);
    const lastDay = new Date(year, month + 1, 0);
    const startDate = new Date(firstDay);
    startDate.setDate(startDate.getDate() - startDate.getDay());
    
    const today = new Date();
    today.setHours(0, 0, 0, 0);
    
    this.calendarDays = [];
    const current = new Date(startDate);
    
    for (let i = 0; i < 42; i++) {
      const date = new Date(current);
      const events = this.calendarEvents.filter(e => {
        const eventDate = new Date(e.start);
        return eventDate.getFullYear() === date.getFullYear() &&
               eventDate.getMonth() === date.getMonth() &&
               eventDate.getDate() === date.getDate();
      });
      
      this.calendarDays.push({
        date,
        currentMonth: date.getMonth() === month,
        isToday: date.getTime() === today.getTime(),
        events
      });
      
      current.setDate(current.getDate() + 1);
    }
  }

  prevMonth(): void {
    this.calendarMonth = new Date(this.calendarMonth.getFullYear(), this.calendarMonth.getMonth() - 1, 1);
    this.loadCalendarEvents();
  }

  nextMonth(): void {
    this.calendarMonth = new Date(this.calendarMonth.getFullYear(), this.calendarMonth.getMonth() + 1, 1);
    this.loadCalendarEvents();
  }

  loadCalendarEvents(): void {
    const start = new Date(this.calendarMonth.getFullYear(), this.calendarMonth.getMonth() - 1, 1);
    const end = new Date(this.calendarMonth.getFullYear(), this.calendarMonth.getMonth() + 2, 0);
    this.tenderService.getCalendarEvents(start, end).subscribe({
      next: (events) => {
        this.calendarEvents = events;
        this.buildCalendar();
      }
    });
  }

  openTenderFromEvent(event: CalendarEvent): void {
    this.tenderService.getTender(event.tenderId).subscribe({
      next: (tender) => this.openTenderDetail(tender)
    });
  }

  // Analytics helpers
  getObjectEntries(obj: { [key: string]: number }): [string, number][] {
    return Object.entries(obj);
  }

  getTopEntries(obj: { [key: string]: number }, count: number): [string, number][] {
    return Object.entries(obj).sort((a, b) => b[1] - a[1]).slice(0, count);
  }

  getBarWidth(value: number, obj: { [key: string]: number }): number {
    const max = Math.max(...Object.values(obj));
    return max > 0 ? (value / max) * 100 : 0;
  }

  // Dialog methods
  openCreateTender(): void {
    const dialogRef = this.dialog.open(TenderDetailDialogComponent, {
      width: '95vw',
      maxWidth: '1600px',
      maxHeight: '95vh',
      panelClass: 'tender-dialog-panel',
      data: { mode: 'create', companies: this.companies, provinces: this.provinces, departments: this.departments }
    });

    dialogRef.afterClosed().subscribe(result => {
      if (result) this.loadData();
    });
  }

  openTenderDetail(tender: Tender): void {
    const dialogRef = this.dialog.open(TenderDetailDialogComponent, {
      width: '95vw',
      maxWidth: '1600px',
      maxHeight: '95vh',
      panelClass: 'tender-dialog-panel',
      data: { mode: 'view', tender, companies: this.companies, provinces: this.provinces, departments: this.departments }
    });

    dialogRef.afterClosed().subscribe(result => {
      if (result) this.loadData();
    });
  }

  editTender(tender: Tender): void {
    const dialogRef = this.dialog.open(TenderDetailDialogComponent, {
      width: '95vw',
      maxWidth: '1600px',
      maxHeight: '95vh',
      panelClass: 'tender-dialog-panel',
      data: { mode: 'edit', tender, companies: this.companies, provinces: this.provinces, departments: this.departments }
    });

    dialogRef.afterClosed().subscribe(result => {
      if (result) this.loadData();
    });
  }

  updateTenderStatus(tender: Tender, status: string): void {
    this.tenderService.updateStatus(tender.id, status).subscribe({
      next: () => {
        this.toast.done('Status updated');
        if (status === 'Awarded' && tender.status !== 'Awarded') confettiBurst();
        this.loadData();
      },
      error: () => this.toast.error('Error updating status')
    });
  }

  updateTenderWorkflow(tender: Tender, workflow: string): void {
    this.tenderService.updateWorkflow(tender.id, workflow).subscribe({
      next: () => {
        this.toast.done('Workflow updated');
        this.loadData();
      },
      error: () => this.toast.error('Error updating workflow')
    });
  }

  async deleteTender(tender: Tender): Promise<void> {
    if (await this.confirmDialog.ask({
      title: `Delete tender ${tender.tenderNumber}?`,
      message: 'The tender is deleted and removed from the list.',
      confirmText: 'Delete tender',
      danger: true
    })) {
      this.tenderService.deleteTender(tender.id).subscribe({
        next: () => {
          this.toast.done('Tender deleted');
          this.loadData();
        },
        error: () => this.toast.error('Error deleting tender')
      });
    }
  }

  // Compliance methods
  openAddCompliance(companyCode?: string, docType?: string): void {
    const dialogRef = this.dialog.open(ComplianceDialogComponent, {
      width: '600px',
      data: { mode: 'create', companies: this.companies, documentTypes: this.documentTypes, companyCode, docType }
    });

    dialogRef.afterClosed().subscribe(result => {
      if (result) this.loadData();
    });
  }

  viewComplianceDoc(doc: ComplianceDocument): void {
    const dialogRef = this.dialog.open(ComplianceDialogComponent, {
      width: '600px',
      data: { mode: 'view', document: doc, companies: this.companies, documentTypes: this.documentTypes }
    });

    dialogRef.afterClosed().subscribe(result => {
      if (result) this.loadData();
    });
  }

  previewComplianceDoc(doc: ComplianceDocument): void {
    if (!doc.fileName) {
      this.toast.warn('No file uploaded for this document');
      return;
    }

    this.tenderService.downloadComplianceDocument(doc.id).subscribe({
      next: (blob) => {
        // Create a blob URL and open in new tab
        const fileURL = window.URL.createObjectURL(blob);
        window.open(fileURL, '_blank');
      },
      error: () => this.toast.error('Error loading document preview')
    });
  }

  isPdfFile(doc: ComplianceDocument): boolean {
    if (!doc.fileName) return false;
    const ext = doc.fileName.toLowerCase();
    return ext.endsWith('.pdf') || doc.mimeType === 'application/pdf';
  }

  editComplianceDoc(doc: ComplianceDocument): void {
    const dialogRef = this.dialog.open(ComplianceDialogComponent, {
      width: '600px',
      data: { mode: 'edit', document: doc, companies: this.companies, documentTypes: this.documentTypes }
    });

    dialogRef.afterClosed().subscribe(result => {
      if (result) this.loadData();
    });
  }

  downloadComplianceDoc(doc: ComplianceDocument): void {
    this.tenderService.downloadComplianceDocument(doc.id).subscribe({
      next: (blob) => {
        const url = window.URL.createObjectURL(blob);
        const a = document.createElement('a');
        a.href = url;
        a.download = doc.fileName || 'document';
        a.click();
        window.URL.revokeObjectURL(url);
      },
      error: () => this.toast.error('Error downloading document')
    });
  }

  checkComplianceAlerts(): void {
    this.tenderService.checkAndSendAlerts().subscribe({
      next: (result) => {
        this.toast.done(`${result.alertsCreated} alerts generated`);
        this.loadData();
      },
      error: () => this.toast.error('Error checking alerts')
    });
  }

  // AI Document Analyzer Methods
  onDragOver(event: DragEvent): void {
    event.preventDefault();
    event.stopPropagation();
    this.isDragOver = true;
  }

  onDragLeave(event: DragEvent): void {
    event.preventDefault();
    event.stopPropagation();
    this.isDragOver = false;
  }

  onFileDrop(event: DragEvent): void {
    event.preventDefault();
    event.stopPropagation();
    this.isDragOver = false;

    const files = event.dataTransfer?.files;
    if (files && files.length > 0) {
      const file = files[0];
      if (file.type === 'application/pdf') {
        this.analyzerDocument = file;
        this.documentAnalyzed = false;
        this.analyzerMessages = [];
      } else {
        this.toast.warn('Please upload a PDF file');
      }
    }
  }

  onFileSelected(event: Event): void {
    const input = event.target as HTMLInputElement;
    if (input.files && input.files.length > 0) {
      const file = input.files[0];
      if (file.type === 'application/pdf') {
        this.analyzerDocument = file;
        this.documentAnalyzed = false;
        this.analyzerMessages = [];
      } else {
        this.toast.warn('Please upload a PDF file');
      }
    }
  }

  removeAnalyzerDocument(event: Event): void {
    event.stopPropagation();
    this.analyzerDocument = null;
    this.documentAnalyzed = false;
    this.analyzerMessages = [];
  }

  formatFileSize(bytes: number): string {
    if (bytes === 0) return '0 Bytes';
    const k = 1024;
    const sizes = ['Bytes', 'KB', 'MB', 'GB'];
    const i = Math.floor(Math.log(bytes) / Math.log(k));
    return parseFloat((bytes / Math.pow(k, i)).toFixed(2)) + ' ' + sizes[i];
  }

  analyzeDocument(): void {
    if (!this.analyzerDocument) return;

    this.analyzingDocument = true;
    this.startAnalyzerProgress();
    
    // Create FormData and send to AI service
    const formData = new FormData();
    formData.append('file', this.analyzerDocument);
    formData.append('prompt', 'Analyze this tender document and provide a summary including: 1) The tender title and reference number, 2) The issuing entity, 3) Key dates (closing date, validity period, briefing sessions), 4) Required documents and compliance requirements, 5) Estimated value or budget, 6) Key evaluation criteria. Format your response clearly with sections.');

    this.http.post<{ response: string }>('/api/aichat/analyze-document', formData).subscribe({
      next: (result) => {
        this.stopAnalyzerProgress();
        this.analyzerProgressPercent = 100;
        this.analyzerCurrentStep = this.analyzerProgressSteps.length;
        this.analyzingDocument = false;
        this.documentAnalyzed = true;
        this.analyzerMessages = [{
          id: 1,
          role: 'assistant',
          content: result.response,
          timestamp: new Date()
        }];
      },
      error: (err) => {
        console.error('Analysis error:', err);
        this.stopAnalyzerProgress();
        this.analyzingDocument = false;
        this.toast.error('Error analyzing document: ' + (err.error?.error || err.message || 'Unknown error'));
      }
    });
  }

  private startAnalyzerProgress(): void {
    this.analyzerStartTime = Date.now();
    this.analyzerProgressPercent = 0;
    this.analyzerCurrentStep = 0;
    this.analyzerElapsedTime = '0:00';
    this.analyzerProgressMessage = 'Uploading document...';

    this.analyzerTimerInterval = setInterval(() => {
      const elapsed = Math.floor((Date.now() - this.analyzerStartTime) / 1000);
      const min = Math.floor(elapsed / 60);
      const sec = elapsed % 60;
      this.analyzerElapsedTime = `${min}:${sec.toString().padStart(2, '0')}`;
    }, 1000);

    const stepTimings = [
      { delay: 0, step: 0, percent: 5, msg: 'Uploading document to server...' },
      { delay: 3000, step: 0, percent: 12, msg: 'Uploading document to server...' },
      { delay: 6000, step: 1, percent: 20, msg: 'Extracting text from your PDF...' },
      { delay: 12000, step: 1, percent: 28, msg: 'Text extraction in progress...' },
      { delay: 18000, step: 2, percent: 35, msg: 'Welly is reading the document...' },
      { delay: 30000, step: 2, percent: 42, msg: 'Analyzing requirements and dates...' },
      { delay: 50000, step: 2, percent: 50, msg: 'Reviewing compliance requirements...' },
      { delay: 75000, step: 2, percent: 58, msg: 'Evaluating pricing and criteria...' },
      { delay: 100000, step: 2, percent: 65, msg: 'Still thinking — complex document...' },
      { delay: 130000, step: 2, percent: 72, msg: 'Welly is thorough — almost done with analysis...' },
      { delay: 160000, step: 3, percent: 80, msg: 'Generating summary and insights...' },
      { delay: 200000, step: 3, percent: 85, msg: 'Polishing the final report...' },
      { delay: 240000, step: 3, percent: 88, msg: 'Wrapping up — just a moment...' },
      { delay: 280000, step: 3, percent: 91, msg: 'Finalizing analysis...' },
      { delay: 320000, step: 3, percent: 93, msg: 'Almost there...' },
    ];

    this.analyzerProgressTimeouts = stepTimings.map(t =>
      setTimeout(() => {
        if (this.analyzingDocument) {
          this.analyzerProgressPercent = t.percent;
          this.analyzerCurrentStep = t.step;
          this.analyzerProgressMessage = t.msg;
        }
      }, t.delay)
    );
  }

  private stopAnalyzerProgress(): void {
    if (this.analyzerTimerInterval) {
      clearInterval(this.analyzerTimerInterval);
      this.analyzerTimerInterval = null;
    }
    if (this.analyzerProgressTimeouts) {
      this.analyzerProgressTimeouts.forEach(t => clearTimeout(t));
      this.analyzerProgressTimeouts = [];
    }
  }

  sendAnalyzerQuestion(): void {
    if (!this.analyzerQuestion.trim() || !this.documentAnalyzed) return;

    const question = this.analyzerQuestion.trim();
    this.analyzerQuestion = '';

    // Add user message
    this.analyzerMessages.push({
      id: this.analyzerMessages.length + 1,
      role: 'user',
      content: question,
      timestamp: new Date()
    });

    this.aiThinking = true;

    // Send question to AI with document context
    const formData = new FormData();
    if (this.analyzerDocument) {
      formData.append('file', this.analyzerDocument);
    }
    formData.append('prompt', question);
    formData.append('context', JSON.stringify(this.analyzerMessages.slice(0, -1)));

    this.http.post<{ response: string }>('/api/aichat/analyze-document', formData).subscribe({
      next: (result) => {
        this.aiThinking = false;
        this.analyzerMessages.push({
          id: this.analyzerMessages.length + 1,
          role: 'assistant',
          content: result.response,
          timestamp: new Date()
        });
      },
      error: () => {
        this.aiThinking = false;
        this.toast.error('Error getting response. Please try again.');
      }
    });
  }

  askQuickQuestion(question: string): void {
    this.analyzerQuestion = question;
    this.sendAnalyzerQuestion();
  }

  formatMessage(content: string): string {
    // Convert markdown-like formatting to HTML
    return content
      .replace(/\*\*(.*?)\*\*/g, '<strong>$1</strong>')
      .replace(/\n- /g, '<br>• ')
      .replace(/\n\d+\. /g, (match) => '<br>' + match.trim() + ' ')
      .replace(/\n/g, '<br>');
  }

  // ==================== TENDER REMINDERS ====================

  loadReminders(): void {
    this.tenderService.getReminders().pipe(takeUntil(this.destroy$)).subscribe({
      next: (reminders) => {
        this.reminders = reminders;
      },
      error: (err) => {
        console.error('Error loading reminders:', err);
      }
    });
  }

  openReminderDialog(tender?: Tender): void {
    this.showReminderDialog = true;
    this.reminderForm = {
      tenderId: tender?.id || 0,
      eventType: '',
      daysBefore: 3,
      emailRecipients: '',
      notes: ''
    };
    if (tender) {
      this.selectedReminderTender = tender;
    } else {
      this.selectedReminderTender = null;
    }
  }

  closeReminderDialog(): void {
    this.showReminderDialog = false;
    this.selectedReminderTender = null;
  }

  onReminderTenderChange(): void {
    this.selectedReminderTender = this.tenders.find(t => t.id === this.reminderForm.tenderId) || null;
    this.reminderForm.eventType = '';
  }

  isEventAvailable(eventType: string): boolean {
    if (!this.selectedReminderTender) return false;
    const t = this.selectedReminderTender;
    switch (eventType) {
      case 'ClosingDate': return !!t.closingDate;
      case 'Briefing': return !!t.compulsoryBriefingDate;
      case 'SiteVisit': return !!t.siteVisitDate;
      case 'Clarification': return !!t.clarificationDeadline;
      case 'Evaluation': return !!t.evaluationDate;
      default: return false;
    }
  }

  getEventTypeLabel(eventType: string): string {
    const found = this.reminderEventTypes.find(e => e.value === eventType);
    return found ? found.label : eventType;
  }

  getEventTypeIcon(eventType: string): string {
    const found = this.reminderEventTypes.find(e => e.value === eventType);
    return found ? found.icon : 'notifications';
  }

  submitReminder(): void {
    if (!this.reminderForm.tenderId || !this.reminderForm.eventType || !this.reminderForm.emailRecipients) return;

    const user = this.authService.currentUserValue;
    this.tenderService.createReminder({
      tenderId: this.reminderForm.tenderId,
      eventType: this.reminderForm.eventType,
      daysBefore: this.reminderForm.daysBefore,
      emailRecipients: this.reminderForm.emailRecipients,
      notes: this.reminderForm.notes || undefined,
      createdByUserId: user?.userId || 0,
      createdByUserName: user ? `${user.name} ${user.surname || ''}`.trim() : 'Unknown'
    }).pipe(takeUntil(this.destroy$)).subscribe({
      next: () => {
        this.closeReminderDialog();
        this.loadReminders();
        this.toast.done('Reminder created successfully. Welly will send the email.');
      },
      error: (err) => {
        const msg = err.error || 'Failed to create reminder';
        this.toast.error('Error: ' + msg);
      }
    });
  }

  async deleteReminder(reminder: TenderReminder): Promise<void> {
    if (!(await this.confirmDialog.ask({
      title: `Delete this ${this.getEventTypeLabel(reminder.eventType)} reminder?`,
      message: 'The reminder is deleted.',
      confirmText: 'Delete reminder',
      danger: true
    }))) return;

    this.tenderService.deleteReminder(reminder.id).pipe(takeUntil(this.destroy$)).subscribe({
      next: () => {
        this.loadReminders();
        this.toast.done('Reminder deleted');
      },
      error: () => {
        this.toast.error('Error deleting reminder');
      }
    });
  }

  sendReminderNow(reminder: TenderReminder): void {
    this.tenderService.sendReminderNow(reminder.id).pipe(takeUntil(this.destroy$)).subscribe({
      next: (result) => {
        this.loadReminders();
        if (result.success) this.toast.done(result.message); else this.toast.error(result.message);
      },
      error: (err) => {
        this.toast.error('Failed to send reminder: ' + (err.error?.message || 'Unknown error'));
      }
    });
  }

  checkReminders(): void {
    this.tenderService.checkAndSendReminders().pipe(takeUntil(this.destroy$)).subscribe({
      next: (result) => {
        this.loadReminders();
        if (result.sent > 0) {
          this.toast.done(`Sent ${result.sent} of ${result.total} due reminders`);
        } else {
          this.toast.info('No reminders due at this time');
        }
      },
      error: () => {
        this.toast.error('Error checking reminders');
      }
    });
  }

  // ==================== ARTWORK VAULT METHODS ====================

  // Artwork stat helpers for template
  getArtworkPdfCount(): number { return this.artworkFiles.filter(f => f.fileType === 'pdf').length; }
  getArtworkImageCount(): number { return this.artworkFiles.filter(f => f.fileType === 'image').length; }
  getArtworkLinkedCount(): number { return this.artworkFiles.filter(f => !!f.tenderNumber).length; }

  loadArtworkFiles(): void {
    this.artworkService.getArtworkFiles().subscribe({
      next: (files) => {
        this.artworkFiles = files.map(f => ({
          ...f,
          uploadedAt: new Date(f.uploadedAt),
          sentToMarketingAt: f.sentToMarketingAt ? new Date(f.sentToMarketingAt) : undefined,
          annotations: (f.annotations || []).map((a: any) => ({
            ...a,
            createdAt: new Date(a.createdAt),
            createdBy: a.createdByUserName
          }))
        })) as any[];
        this.filterArtwork();
      },
      error: () => {
        this.artworkFiles = [];
        this.filterArtwork();
      }
    });
  }

  filterArtwork(): void {
    let filtered = [...this.artworkFiles];

    if (this.artworkSearchTerm) {
      const term = this.artworkSearchTerm.toLowerCase();
      filtered = filtered.filter(f =>
        f.fileName.toLowerCase().includes(term) ||
        f.companyCode.toLowerCase().includes(term) ||
        f.category.toLowerCase().includes(term) ||
        (f.tenderNumber || '').toLowerCase().includes(term) ||
        (f.notes || '').toLowerCase().includes(term)
      );
    }

    if (this.artworkCompanyFilter) {
      filtered = filtered.filter(f => f.companyCode === this.artworkCompanyFilter);
    }

    if (this.artworkCategoryFilter) {
      filtered = filtered.filter(f => f.category === this.artworkCategoryFilter);
    }

    this.filteredArtworkFiles = filtered;
  }

  // Artwork Upload Methods
  onArtworkDragOver(event: DragEvent): void {
    event.preventDefault();
    event.stopPropagation();
    this.artworkDragOver = true;
  }

  onArtworkDragLeave(event: DragEvent): void {
    event.preventDefault();
    event.stopPropagation();
    this.artworkDragOver = false;
  }

  onArtworkDrop(event: DragEvent): void {
    event.preventDefault();
    event.stopPropagation();
    this.artworkDragOver = false;
    const files = event.dataTransfer?.files;
    if (files && files.length > 0) {
      this.artworkUploadFile = files[0];
    }
  }

  onArtworkFileSelected(event: Event): void {
    const input = event.target as HTMLInputElement;
    if (input.files && input.files.length > 0) {
      this.artworkUploadFile = input.files[0];
    }
  }

  uploadArtwork(): void {
    if (!this.artworkUploadFile || !this.artworkUploadForm.companyCode || !this.artworkUploadForm.category) return;

    this.artworkUploading = true;
    const file = this.artworkUploadFile;
    const tender = this.artworkUploadForm.tenderId ? this.tenders.find(t => t.id === this.artworkUploadForm.tenderId) : null;
    const user = this.authService.currentUserValue;

    this.artworkService.uploadArtwork(
      file,
      this.artworkUploadForm.companyCode,
      this.artworkUploadForm.category,
      this.artworkUploadForm.tenderId || undefined,
      tender?.tenderNumber,
      this.artworkUploadForm.notes || undefined,
      user?.userId,
      user ? `${user.name} ${user.surname || ''}`.trim() : 'Unknown'
    ).subscribe({
      next: (newArtwork) => {
        const mapped: ArtworkFile = {
          ...newArtwork,
          uploadedAt: new Date(newArtwork.uploadedAt),
          uploadedBy: newArtwork.uploadedByUserName,
          annotations: [],
          sentToMarketing: false
        } as any;
        this.artworkFiles.unshift(mapped);
        this.filterArtwork();
        this.artworkUploading = false;
        this.showArtworkUploadDialog = false;
        this.artworkUploadFile = null;
        this.artworkUploadForm = { companyCode: '', category: '', tenderId: 0, notes: '' };
        this.toast.done('Artwork uploaded successfully');
      },
      error: (err) => {
        this.artworkUploading = false;
        this.toast.error('Failed to upload artwork: ' + (err.error?.message || err.message || 'Unknown error'));
      }
    });
  }

  // Artwork Viewer Methods
  openArtworkViewer(artwork: ArtworkFile): void {
    this.selectedArtwork = artwork;
    this.editingAnnotation = null;
    this.annotationMode = 'note';
    this.pdfPages = [];

    // Download file blob from API for preview
    this.artworkService.downloadArtwork(artwork.id).subscribe({
      next: async (blob) => {
        const url = URL.createObjectURL(blob);
        artwork.blobUrl = url;
        artwork.safeUrl = this.sanitizer.bypassSecurityTrustResourceUrl(url);

        if (artwork.fileType === 'pdf') {
          // Use pdf.js to render pages as canvases
          try {
            const pdfjsLib = await import('pdfjs-dist');
            pdfjsLib.GlobalWorkerOptions.workerSrc = '/pdf.worker.min.mjs';
            const pdf = await pdfjsLib.getDocument({ url, useSystemFonts: true }).promise;
            (artwork as any)._pdfDoc = pdf;

            const pages: { pageNum: number; width: number; height: number; rendered: boolean }[] = [];
            for (let i = 1; i <= pdf.numPages; i++) {
              const page = await pdf.getPage(i);
              const viewport = page.getViewport({ scale: 1.5 });
              pages.push({ pageNum: i, width: viewport.width, height: viewport.height, rendered: false });
            }
            this.pdfPages = pages;
            this.pdfPagesNeedRender = true;
          } catch (err) {
            console.error('PDF rendering failed:', err);
          }
        }

        this.showArtworkViewer = true;
        document.body.classList.add('artwork-viewer-open');
      },
      error: () => {
        this.toast.error('File not found on server — it may need to be re-uploaded');
      }
    });
  }

  private async renderPdfCanvases(): Promise<void> {
    if (!this.selectedArtwork || !this.pdfCanvases) return;
    const pdfDoc = (this.selectedArtwork as any)._pdfDoc;
    if (!pdfDoc) return;

    const canvases = this.pdfCanvases.toArray();
    for (let i = 0; i < canvases.length; i++) {
      const pageInfo = this.pdfPages[i];
      if (pageInfo.rendered) continue;

      const canvas = canvases[i].nativeElement;
      const page = await pdfDoc.getPage(pageInfo.pageNum);
      const viewport = page.getViewport({ scale: 1.5 });

      canvas.width = viewport.width;
      canvas.height = viewport.height;

      const ctx = canvas.getContext('2d');
      await page.render({ canvasContext: ctx!, viewport }).promise;
      pageInfo.rendered = true;
    }
  }

  closeArtworkViewer(): void {
    if (this.selectedArtwork?.blobUrl) {
      URL.revokeObjectURL(this.selectedArtwork.blobUrl);
      this.selectedArtwork.blobUrl = undefined;
      this.selectedArtwork.safeUrl = undefined;
    }
    const pdfDoc = (this.selectedArtwork as any)?._pdfDoc;
    if (pdfDoc) pdfDoc.destroy();
    this.pdfPages = [];
    this.showArtworkViewer = false;
    this.selectedArtwork = null;
    this.editingAnnotation = null;
    document.body.classList.remove('artwork-viewer-open');
  }

  setAnnotationMode(mode: 'note' | 'highlight' | 'arrow'): void {
    this.annotationMode = mode;
    this.editingAnnotation = null;
  }

  // Right-click to place annotation — position is relative to scroll content so it stays with pages
  onPreviewRightClick(event: MouseEvent): void {
    event.preventDefault();
    if (!this.selectedArtwork) return;

    // Find the scroll content container
    const previewArea = event.currentTarget as HTMLElement;
    const scrollContent = previewArea.querySelector('.artwork-scroll-content') as HTMLElement;
    if (!scrollContent) return;

    const contentRect = scrollContent.getBoundingClientRect();
    // getBoundingClientRect() already accounts for scroll position, so no need to add scrollTop
    const x = ((event.clientX - contentRect.left) / contentRect.width) * 100;
    const y = ((event.clientY - contentRect.top) / contentRect.height) * 100;

    const user = this.authService.currentUserValue;

    this.artworkService.addAnnotation(this.selectedArtwork.id, {
      type: this.annotationMode,
      x,
      y,
      text: '',
      color: this.annotationColor,
      createdByUserId: user?.userId,
      createdByUserName: user ? `${user.name}` : 'Unknown'
    }).subscribe({
      next: (savedAnnotation) => {
        const annotation: ArtworkAnnotation = {
          id: savedAnnotation.id,
          type: savedAnnotation.type as 'note' | 'highlight' | 'arrow',
          x: savedAnnotation.x,
          y: savedAnnotation.y,
          text: savedAnnotation.text || '',
          color: savedAnnotation.color,
          createdAt: new Date(savedAnnotation.createdAt),
          createdBy: savedAnnotation.createdByUserName
        };
        this.selectedArtwork!.annotations.push(annotation);
        this.editingAnnotation = annotation;
        this.filterArtwork();
      },
      error: () => {
        this.toast.error('Failed to save annotation');
      }
    });
  }

  selectAnnotation(annotation: ArtworkAnnotation, event: Event): void {
    event.stopPropagation();
    this.editingAnnotation = this.editingAnnotation?.id === annotation.id ? null : annotation;
  }

  saveAnnotationText(annotation: ArtworkAnnotation): void {
    this.artworkService.updateAnnotation(annotation.id, { text: annotation.text }).subscribe({
      error: () => {
        this.toast.error('Failed to save annotation text');
      }
    });
  }

  removeAnnotation(annotation: ArtworkAnnotation): void {
    if (!this.selectedArtwork) return;

    this.artworkService.deleteAnnotation(annotation.id).subscribe({
      next: () => {
        this.selectedArtwork!.annotations = this.selectedArtwork!.annotations.filter(a => a.id !== annotation.id);
        if (this.editingAnnotation?.id === annotation.id) {
          this.editingAnnotation = null;
        }
        this.filterArtwork();
      },
      error: () => {
        this.toast.error('Failed to delete annotation');
      }
    });
  }

  undoAnnotation(): void {
    if (!this.selectedArtwork || this.selectedArtwork.annotations.length === 0) return;
    const lastAnnotation = this.selectedArtwork.annotations[this.selectedArtwork.annotations.length - 1];
    this.removeAnnotation(lastAnnotation);
  }

  async clearAnnotations(): Promise<void> {
    if (!this.selectedArtwork) return;
    if (await this.confirmDialog.ask({
      title: `Clear all annotations from ${this.selectedArtwork.fileName}?`,
      message: `All ${this.selectedArtwork.annotations.length} annotation(s) on this artwork are removed.`,
      confirmText: 'Clear annotations',
      danger: true
    })) {
      this.artworkService.clearAnnotations(this.selectedArtwork.id).subscribe({
        next: () => {
          this.selectedArtwork!.annotations = [];
          this.editingAnnotation = null;
          this.filterArtwork();
        },
        error: () => {
          this.toast.error('Failed to clear annotations');
        }
      });
    }
  }

  // Link to Tender Methods
  openLinkTenderDialog(artwork: ArtworkFile): void {
    this.linkTenderArtwork = artwork;
    this.linkTenderSelectedId = artwork.tenderId || 0;
    this.showLinkTenderDialog = true;
  }

  closeLinkTenderDialog(): void {
    this.showLinkTenderDialog = false;
    this.linkTenderArtwork = null;
    this.linkingTender = false;
  }

  linkArtworkToTender(): void {
    if (!this.linkTenderArtwork) return;
    this.linkingTender = true;

    const artworkId = this.linkTenderArtwork.id;
    const tenderId = this.linkTenderSelectedId === 0 ? null : this.linkTenderSelectedId;
    const tender = tenderId ? this.tenders.find(t => t.id === tenderId) : null;
    const tenderNumber = tender ? tender.tenderNumber : null;

    this.artworkService.linkToTender(artworkId, tenderId, tenderNumber).subscribe({
      next: () => {
        // Update the local artwork object
        if (this.linkTenderArtwork) {
          this.linkTenderArtwork.tenderId = tenderId ?? undefined;
          this.linkTenderArtwork.tenderNumber = tenderNumber ?? undefined;
        }
        // Also update in the selected artwork if the viewer is open
        if (this.selectedArtwork?.id === artworkId) {
          this.selectedArtwork.tenderId = tenderId ?? undefined;
          this.selectedArtwork.tenderNumber = tenderNumber ?? undefined;
        }
        this.toast.done(tenderId ? `Linked to ${tenderNumber}` : 'Unlinked from tender');
        this.linkingTender = false;
        this.showLinkTenderDialog = false;
      },
      error: (err) => {
        this.linkingTender = false;
        this.toast.error('Failed to update tender link');
      }
    });
  }

  // Send to Marketing Methods
  openSendToMarketing(artwork: ArtworkFile): void {
    this.sendToMarketingArtwork = artwork;
    this.sendToMarketingForm = {
      recipients: 'graphics@promedtechnologies.co.za, mpilo@promedtechnologies.co.za',
      priority: 'normal',
      message: '',
      requestedByDate: null
    };
    this.showSendToMarketingDialog = true;
  }

  sendToMarketing(): void {
    if (!this.sendToMarketingArtwork || !this.sendToMarketingForm.recipients) return;

    this.sendingToMarketing = true;
    this.sendToMarketingProgress = 0;
    this.sendToMarketingStatus = 'Preparing change request...';
    const artwork = this.sendToMarketingArtwork;
    const user = this.authService.currentUserValue;

    // Simulate progress stages while waiting for the HTTP response
    const stages = [
      { delay: 800, progress: 15, status: 'Compiling annotations...' },
      { delay: 2000, progress: 30, status: 'Building email template...' },
      { delay: 3500, progress: 50, status: 'Connecting to mail server...' },
      { delay: 5500, progress: 65, status: 'Sending email to recipients...' },
      { delay: 8000, progress: 78, status: 'Waiting for confirmation...' },
      { delay: 12000, progress: 85, status: 'Still sending...' },
      { delay: 18000, progress: 90, status: 'Almost there...' },
    ];
    const timers: any[] = [];
    stages.forEach(s => {
      timers.push(setTimeout(() => {
        if (this.sendingToMarketing) {
          this.sendToMarketingProgress = s.progress;
          this.sendToMarketingStatus = s.status;
        }
      }, s.delay));
    });
    this.marketingProgressTimer = timers;

    this.artworkService.sendToMarketing(artwork.id, {
      recipients: this.sendToMarketingForm.recipients,
      priority: this.sendToMarketingForm.priority,
      message: this.sendToMarketingForm.message,
      requestedByDate: this.sendToMarketingForm.requestedByDate?.toISOString(),
      requestedByUser: user ? `${user.name} ${user.surname || ''}`.trim() : 'Unknown'
    }).pipe(
      timeout(60000)
    ).subscribe({
      next: (result) => {
        this.clearMarketingProgress();
        this.sendToMarketingProgress = 100;
        this.sendToMarketingStatus = 'Email sent successfully.';
        artwork.sentToMarketing = true;
        artwork.sentToMarketingAt = new Date();
        this.filterArtwork();
        setTimeout(() => {
          this.sendingToMarketing = false;
          this.sendToMarketingProgress = 0;
          this.showSendToMarketingDialog = false;
          this.sendToMarketingArtwork = null;
          this.toast.done(`${(result as any).message}`);
        }, 1200);
      },
      error: (err) => {
        this.clearMarketingProgress();
        this.sendingToMarketing = false;
        this.sendToMarketingProgress = 0;
        const msg = err.name === 'TimeoutError'
          ? 'Request timed out — the email may still be sending in the background'
          : (err.error?.message || err.message || 'Unknown error');
        this.toast.error('Failed to send change request: ' + msg);
      }
    });
  }

  private clearMarketingProgress(): void {
    if (this.marketingProgressTimer) {
      (this.marketingProgressTimer as any[]).forEach(t => clearTimeout(t));
      this.marketingProgressTimer = null;
    }
  }

  downloadArtwork(artwork: ArtworkFile): void {
    this.artworkService.downloadArtwork(artwork.id).subscribe({
      next: (blob) => {
        const url = URL.createObjectURL(blob);
        const a = document.createElement('a');
        a.href = url;
        a.download = artwork.fileName;
        a.click();
        URL.revokeObjectURL(url);
      },
      error: () => {
        this.toast.error('Error downloading file');
      }
    });
  }

  async deleteArtwork(artwork: ArtworkFile): Promise<void> {
    if (!(await this.confirmDialog.ask({
      title: `Delete artwork ${artwork.fileName}?`,
      message: 'The artwork file is deleted. This can\'t be undone.',
      confirmText: 'Delete artwork',
      danger: true
    }))) return;

    this.artworkService.deleteArtwork(artwork.id).subscribe({
      next: () => {
        this.artworkFiles = this.artworkFiles.filter(a => a.id !== artwork.id);
        this.filterArtwork();
        this.toast.done('Artwork deleted');
      },
      error: () => {
        this.toast.error('Failed to delete artwork');
      }
    });
  }
}
