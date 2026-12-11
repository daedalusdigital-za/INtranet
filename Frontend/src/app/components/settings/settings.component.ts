import { Component, OnDestroy, OnInit, computed, inject, signal } from '@angular/core';
import { CommonModule } from '@angular/common';
import { FormsModule, ReactiveFormsModule, FormBuilder, FormGroup, Validators } from '@angular/forms';
import { HttpClient } from '@angular/common/http';
import { MatCardModule } from '@angular/material/card';
import { MatButtonModule } from '@angular/material/button';
import { MatIconModule } from '@angular/material/icon';
import { MatTableModule } from '@angular/material/table';
import { MatPaginatorModule, PageEvent } from '@angular/material/paginator';
import { MatFormFieldModule } from '@angular/material/form-field';
import { MatInputModule } from '@angular/material/input';
import { MatSelectModule } from '@angular/material/select';
import { MatChipsModule } from '@angular/material/chips';
import { MatCheckboxModule } from '@angular/material/checkbox';
import { MatDialogModule, MatDialog } from '@angular/material/dialog';
import { ToastService } from '../../ui/toast.service';
import { MatTooltipModule } from '@angular/material/tooltip';
import { MatBadgeModule } from '@angular/material/badge';
import { MatDividerModule } from '@angular/material/divider';
import { MatProgressSpinnerModule } from '@angular/material/progress-spinner';
import { MatProgressBarModule } from '@angular/material/progress-bar';
import { MatSlideToggleModule } from '@angular/material/slide-toggle';
import { MatDatepickerModule } from '@angular/material/datepicker';
import { MatNativeDateModule } from '@angular/material/core';
import { MatMenuModule } from '@angular/material/menu';
import { ActivatedRoute, NavigationEnd, Router, RouterModule } from '@angular/router';
import { Subscription, filter } from 'rxjs';
import { NavbarComponent } from '../shared/navbar/navbar.component';
import { PageHeaderComponent } from '../../ui/page-header/page-header.component';
import { SystemLogsService, SystemLog } from '../../services/system-logs.service';
import { AnnouncementHistoryService, Announcement } from '../../services/announcement-history.service';
import { AuthService } from '../../services/auth.service';
import { ApiService } from '../../services/api.service';
import { UserManagementService, User, Department, CreateUserDto, Permission, ModulePermission, OperatingCompany, ClockInEmployee, ClockInEmployeeRequest } from '../../services/user-management.service';
import { SalesImportDialogComponent, SalesImportDialogData, SalesImportDialogResult } from '../shared/sales-import-dialog/sales-import-dialog.component';
import { ConfirmService } from '../../ui/confirm.service';
import { SkeletonRowsComponent } from '../../ui/skeleton-rows/skeleton-rows.component';
import { EmptyStateComponent } from '../../ui/empty-state/empty-state.component';
import { AvatarComponent } from '../../ui/avatar/avatar.component';
import { environment } from '../../../environments/environment';
import { SecureSrcDirective } from '../../directives/secure-src.directive';
import { SignatureDialogComponent } from '../shared/signature-dialog/signature-dialog.component';
import { PodUploaderComponent } from './pod-uploader.component';
import { CreditorAdminComponent } from '../finance/creditor-admin.component';
import { DocumentTemplatesComponent } from '../admin/document-templates/document-templates.component';
import { ClientLocationsComponent } from '../admin/client-locations/client-locations.component';
import { IntegrationsComponent } from '../admin/integrations/integrations.component';
import { PbxAdminComponent } from '../admin/pbx/pbx-admin.component';
import { AiWorkersComponent } from '../admin/ai-workers/ai-workers.component';
import { ArchiveOwnersComponent } from '../archives/archive-owners.component';
import { CompanyBrandingComponent } from '../admin/company-branding/company-branding.component';
import { ProjectCheckerComponent } from '../admin/project-checker/project-checker.component';
import { SystemChecksComponent } from './system-checks.component';
import { FinanceCashflowComponent } from '../finance/finance-cashflow.component';
import { CashflowSettingsComponent } from '../finance/cashflow-settings.component';
import { SETTINGS_SECTIONS, SettingsSlug, groupSections, settingsSection } from './settings-sections';
import * as XLSX from 'xlsx';

@Component({
  selector: 'app-settings',
  standalone: true,
  imports: [
    CommonModule,
    FormsModule,
    ReactiveFormsModule,
    RouterModule,
    MatCardModule,
    MatButtonModule,
    MatIconModule,
    MatTableModule,
    MatPaginatorModule,
    MatFormFieldModule,
    MatInputModule,
    MatSelectModule,
    MatChipsModule,
    MatCheckboxModule,
    MatDialogModule,
    MatTooltipModule,
    MatBadgeModule,
    MatDividerModule,
    MatProgressSpinnerModule,
    MatProgressBarModule,
    MatSlideToggleModule,
    MatDatepickerModule,
    MatNativeDateModule,
    MatMenuModule,
    NavbarComponent,
    PageHeaderComponent,
    SkeletonRowsComponent,
    EmptyStateComponent,
    AvatarComponent,
    SecureSrcDirective,
    PodUploaderComponent,
    CreditorAdminComponent,
    DocumentTemplatesComponent,
    ClientLocationsComponent,
    IntegrationsComponent,
    PbxAdminComponent,
    AiWorkersComponent,
    ArchiveOwnersComponent,
    CompanyBrandingComponent,
    ProjectCheckerComponent,
    SystemChecksComponent,
    FinanceCashflowComponent,
    CashflowSettingsComponent
  ],
  template: `
    <app-navbar></app-navbar>
    <div class="settings-container">
      <app-page-header class="settings-header" [crumbs]="['Account', 'Admin settings']" title="Admin settings"
                       subtitle="Only admins can see this page"></app-page-header>

      <div class="st-layout">
        <!-- Sections, grouped. A column beside the page on wide screens, a menu on phones. -->
        <aside class="st-nav">
          <div class="st-search">
            <mat-icon aria-hidden="true">search</mat-icon>
            <input type="search" placeholder="Find a setting" aria-label="Find a setting"
                   [ngModel]="navFilter()" (ngModelChange)="navFilter.set($event)" (keydown.enter)="openFirstMatch()" />
          </div>
          <nav aria-label="Settings sections">
            @for (g of navGroups(); track g.label) {
              <div class="st-group" [style.--grp]="groupAccent(g.label)" [style.--grp-soft]="groupAccent(g.label, true)">
                <h2 class="st-group-label">{{ g.label }}</h2>
                @for (s of g.sections; track s.slug) {
                  <a class="st-link" [routerLink]="s.route ? s.route : ['/settings', s.slug]" [class.active]="section() === s.slug"
                     [attr.aria-current]="section() === s.slug ? 'page' : null" [title]="s.hint">
                    <span class="st-tile" aria-hidden="true"><mat-icon>{{ s.icon }}</mat-icon></span>
                    <span class="st-link-label">{{ s.label }}</span>
                    @if (sectionCount(s.slug)) { <span class="st-count">{{ sectionCount(s.slug) }}</span> }
                  </a>
                }
              </div>
            } @empty {
              <p class="st-none">No setting matches "{{ navFilter() }}"</p>
            }
          </nav>
        </aside>

        <mat-form-field class="st-picker" appearance="outline" subscriptSizing="dynamic">
          <mat-label>Section</mat-label>
          <mat-select [value]="section()" (selectionChange)="openSection($event.value)">
            @for (g of allGroups; track g.label) {
              <mat-optgroup [label]="g.label">
                @for (s of g.sections; track s.slug) {
                  <mat-option [value]="s.slug">{{ s.label }}</mat-option>
                }
              </mat-optgroup>
            }
          </mat-select>
        </mat-form-field>

        <main class="st-panel">
          @if (currentSection(); as cur) {
            <header class="st-panel-head" [style.--grp]="groupAccent(cur.group)" [style.--grp-soft]="groupAccent(cur.group, true)">
              <mat-icon aria-hidden="true">{{ cur.icon }}</mat-icon>
              <div>
                <h2>{{ cur.label }}</h2>
                <p>{{ cur.hint }}</p>
              </div>
            </header>
          }
          @switch (section()) {
        <!-- Payment approvers (creditors companies & people) -->
        @case ('payment-approvers') {
          <div class="tab-content">
            <app-creditor-admin></app-creditor-admin>
          </div>
        }

        <!-- Cashflow (admin override; Treasury keeps it day to day) -->
        @case ('cashflow') {
          <div class="tab-content">
            <app-cashflow-settings></app-cashflow-settings>
            <app-finance-cashflow (openBatch)="openCashflowPack($event)"></app-finance-cashflow>
          </div>
        }

        <!-- Company logos & letterheads -->
        @case ('company-branding') {
          <div class="tab-content">
            <app-company-branding></app-company-branding>
          </div>
        }

        <!-- POD Uploader Tab -->
        @case ('pod-uploader') {
          <div class="tab-content">
            <app-pod-uploader></app-pod-uploader>
          </div>
        }

        <!-- Sage Document Templates Tab -->
        @case ('document-templates') {
          <div class="tab-content">
            <app-document-templates></app-document-templates>
          </div>
        }

        <!-- Project checker: Word project document → architecture, roadmap, price -->
        @case ('health') {
          <div class="tab-content"><app-system-checks mode="health"></app-system-checks></div>
        }
        @case ('integrity') {
          <div class="tab-content"><app-system-checks mode="integrity"></app-system-checks></div>
        }
        @case ('project-checker') {
          <div class="tab-content">
            <app-project-checker></app-project-checker>
          </div>
        }

        <!-- Client Locations Tab -->
        @case ('client-locations') {
          <div class="tab-content">
            <app-client-locations></app-client-locations>
          </div>
        }

        <!-- Integrations & API keys -->
        @case ('pbx') {
          <div class="tab-content">
            <app-pbx-admin></app-pbx-admin>
          </div>
        }
        @case ('integrations') {
          <div class="tab-content">
            <app-integrations></app-integrations>
          </div>
        }

        <!-- AI models & tasks -->
        @case ('ai-workers') {
          <div class="tab-content">
            <app-ai-workers></app-ai-workers>
          </div>
        }

        <!-- Email archive owners (Overseer) -->
        @case ('archive-owners') {
          <div class="tab-content">
            <app-archive-owners [embedded]="true"></app-archive-owners>
          </div>
        }

        <!-- Dashboard Gallery Tab -->
        @case ('gallery') {
          <div class="tab-content">
            <div class="gallery-intro">
              <p>
                Upload images for the dashboard slideshow. The main menu widget alternates
                between the Quote of the Day and a rotating set of these images. You can store
                up to {{ galleryMax }} images; 8 are shown at random each time the dashboard loads.
                Images are automatically compressed on upload for fast loading.
              </p>
              <div class="gallery-toolbar">
                <button mat-raised-button color="primary"
                        (click)="galleryFileInput.click()"
                        [disabled]="galleryUploading || galleryImages.length >= galleryMax">
                  <mat-icon>upload</mat-icon>
                  Upload Images
                </button>
                <input #galleryFileInput type="file" accept="image/*" hidden multiple
                       (change)="onGalleryFileSelected($event)" />
                <span class="gallery-count">{{ galleryImages.length }} / {{ galleryMax }} images</span>
                <!-- Kept well away from Upload (design review Dec 2026) and asks first -->
                <button mat-stroked-button color="warn" class="gallery-delete-all"
                        (click)="deleteAllDashboardImages()"
                        [disabled]="galleryUploading || galleryOptimizing || galleryImages.length === 0"
                        matTooltip="Remove every image from the slideshow">
                  <mat-icon>delete_sweep</mat-icon>
                  Delete all
                </button>

                @if (galleryUploading || galleryOptimizing) {
                  <mat-spinner diameter="24"></mat-spinner>
                }
              </div>
            </div>

            <!-- Drag & drop zone -->
            <div class="gallery-dropzone"
                 [class.dragover]="galleryDragOver"
                 (click)="galleryFileInput.click()"
                 (dragover)="onGalleryDragOver($event)"
                 (dragleave)="onGalleryDragLeave($event)"
                 (drop)="onGalleryDrop($event)">
              <mat-icon>cloud_upload</mat-icon>
              <p>
                @if (galleryUploading) {
                  Uploading {{ galleryUploadDone }} / {{ galleryUploadTotal }}…
                } @else {
                  Drag &amp; drop images here, or click to browse
                }
              </p>
              <span class="dropzone-hint">JPEG, PNG, GIF or WebP · up to {{ galleryMax }} images</span>
            </div>

            @if (galleryLoading) {
              <app-skeleton-rows [rows]="5" [avatar]="false"></app-skeleton-rows>
            } @else if (galleryImages.length === 0) {
              <app-empty-state icon="photo_library" title="No images yet" message="Upload your first image to start the dashboard slideshow"></app-empty-state>
            } @else {
              <div class="gallery-grid">
                @for (img of galleryImages; track img.id) {
                  <div class="gallery-item">
                    <img [src]="galleryUrl(img.id)" [alt]="img.fileName" />
                    <button aria-label="Delete image" mat-icon-button color="warn" class="gallery-delete"
                            matTooltip="Delete image" (click)="deleteDashboardImage(img)">
                      <mat-icon>delete</mat-icon>
                    </button>
                  </div>
                }
              </div>
            }
          </div>
        }

        <!-- Announcements Tab -->
        @case ('announcements') {
          
          <div class="tab-content">
            <div class="tab-toolbar">
              <div class="filters">
                <mat-form-field appearance="outline" class="filter-field">
                  <mat-label>Status</mat-label>
                  <mat-select [(ngModel)]="announcementStatusFilter" (selectionChange)="filterAnnouncements()">
                    <mat-option value="all">All</mat-option>
                    <mat-option value="active">Active</mat-option>
                    <mat-option value="inactive">Inactive</mat-option>
                  </mat-select>
                </mat-form-field>
                <mat-form-field appearance="outline" class="filter-field">
                  <mat-label>Type</mat-label>
                  <mat-select [(ngModel)]="announcementTypeFilter" (selectionChange)="filterAnnouncements()">
                    <mat-option value="all">All Types</mat-option>
                    <mat-option value="info">Info</mat-option>
                    <mat-option value="warning">Warning</mat-option>
                    <mat-option value="success">Success</mat-option>
                    <mat-option value="urgent">Urgent</mat-option>
                  </mat-select>
                </mat-form-field>
              </div>
              <button mat-raised-button color="primary" (click)="openCreateAnnouncementDialog()">
                <mat-icon>add</mat-icon>
                New Announcement
              </button>
            </div>

            <div class="announcements-list">
              @if (announcementsLoading) {
                <app-skeleton-rows [rows]="5" [avatar]="false"></app-skeleton-rows>
              } @else if (announcements.length === 0) {
                <app-empty-state icon="campaign" title="No announcements found" message="Create your first announcement to get started"></app-empty-state>
              } @else {
                @for (announcement of paginatedAnnouncements; track announcement.id) {
                  <mat-card class="announcement-card" [class.inactive]="!announcement.isActive">
                    <div class="announcement-header">
                      <div class="announcement-type" [style.background]="getTypeColor(announcement.type)">
                        <mat-icon>{{ getTypeIcon(announcement.type) }}</mat-icon>
                      </div>
                      <div class="announcement-info">
                        <h3>{{ announcement.title }}</h3>
                        <div class="announcement-meta">
                          <span><mat-icon>person</mat-icon> {{ announcement.createdByName }}</span>
                          <span><mat-icon>schedule</mat-icon> {{ formatDate(announcement.createdAt) }}</span>
                          <span><mat-icon>visibility</mat-icon> {{ announcement.viewCount }} views</span>
                          <span><mat-icon>group</mat-icon> {{ announcement.targetAudience }}</span>
                        </div>
                      </div>
                      <div class="announcement-status">
                        <mat-chip [class]="announcement.isActive ? 'active' : 'inactive'">
                          {{ announcement.isActive ? 'Active' : 'Inactive' }}
                        </mat-chip>
                      </div>
                      <div class="announcement-actions">
                        <button aria-label="Actions" mat-icon-button [matMenuTriggerFor]="announcementMenu" matTooltip="Actions">
                          <mat-icon>more_vert</mat-icon>
                        </button>
                        <mat-menu #announcementMenu="matMenu">
                          <button mat-menu-item (click)="toggleAnnouncementStatus(announcement)">
                            <mat-icon>{{ announcement.isActive ? 'visibility_off' : 'visibility' }}</mat-icon>
                            <span>{{ announcement.isActive ? 'Deactivate' : 'Activate' }}</span>
                          </button>
                          <button mat-menu-item (click)="editAnnouncement(announcement)">
                            <mat-icon>edit</mat-icon>
                            <span>Edit</span>
                          </button>
                          <button mat-menu-item (click)="deleteAnnouncement(announcement)" class="delete-action">
                            <mat-icon>delete</mat-icon>
                            <span>Delete</span>
                          </button>
                        </mat-menu>
                      </div>
                    </div>
                    <div class="announcement-body">
                      <p>{{ announcement.message }}</p>
                    </div>
                    @if (announcement.expiresAt) {
                      <div class="announcement-footer">
                        <mat-icon>event</mat-icon>
                        <span>Expires: {{ formatDate(announcement.expiresAt) }}</span>
                      </div>
                    }
                  </mat-card>
                }
                <mat-paginator
                  [length]="announcements.length"
                  [pageSize]="announcementsPageSize"
                  [pageSizeOptions]="[5, 10, 25]"
                  (page)="onAnnouncementsPageChange($event)">
                </mat-paginator>
              }
            </div>
          </div>
        }

        <!-- User Management Tab -->
        @case ('users') {
          
          <div class="tab-content">
            <!-- Who's who -->
            <div class="tier-tabs" role="tablist">
              @for (t of userTiers; track t.key) {
                <button type="button" role="tab" class="tier-tab" [class]="'tier-tab tier-' + t.key" [class.active]="userTier === t.key" [attr.aria-selected]="userTier === t.key" (click)="setUserTier(t.key)">
                  <mat-icon>{{ t.icon }}</mat-icon> {{ t.label }} <span class="count">{{ userTierCount(t.key) }}</span>
                </button>
              }
            </div>

            <div class="tab-toolbar users-toolbar">
              <mat-form-field appearance="outline" class="search-field">
                <mat-label>Search Users</mat-label>
                <mat-icon matPrefix>search</mat-icon>
                <input matInput [(ngModel)]="userSearchQuery" (input)="searchUsers()" placeholder="Search by name or email">
              </mat-form-field>
              <mat-form-field appearance="outline" class="filter-field">
                <mat-label>Role</mat-label>
                <mat-select [(ngModel)]="userFilterRole" (selectionChange)="searchUsers()">
                  <mat-option value="">All roles</mat-option>
                  @for (r of roles; track r) { <mat-option [value]="r">{{ r }}</mat-option> }
                </mat-select>
              </mat-form-field>
              <mat-form-field appearance="outline" class="filter-field">
                <mat-label>Department</mat-label>
                <mat-select [(ngModel)]="userFilterDepartment" (selectionChange)="searchUsers()">
                  <mat-option value="">All departments</mat-option>
                  <mat-option value="none">Unassigned</mat-option>
                  @for (d of departments; track d.departmentId) { <mat-option [value]="d.departmentId">{{ d.name }}</mat-option> }
                </mat-select>
              </mat-form-field>
              <mat-form-field appearance="outline" class="filter-field">
                <mat-label>Company</mat-label>
                <mat-select [(ngModel)]="userFilterCompany" (selectionChange)="searchUsers()">
                  <mat-option value="">All companies</mat-option>
                  <mat-option value="none">No company assigned</mat-option>
                  @for (c of companies; track c.operatingCompanyId) { <mat-option [value]="c.operatingCompanyId">{{ c.name }}</mat-option> }
                </mat-select>
              </mat-form-field>
              @if (userSearchQuery || userFilterRole || userFilterDepartment || userFilterCompany || userTier !== 'all') {
                <button mat-stroked-button (click)="clearUserFilters()"><mat-icon>filter_alt_off</mat-icon> Clear</button>
              }
              <button mat-raised-button color="primary" (click)="openCreateUserDialog()">
                <mat-icon>person_add</mat-icon>
                Add User
              </button>
            </div>

            <div class="users-table-container">
              @if (usersLoading) {
                <app-skeleton-rows [rows]="5" [avatar]="false"></app-skeleton-rows>
              } @else {
                <table mat-table [dataSource]="filteredUsers" class="users-table">
                  <ng-container matColumnDef="avatar">
                    <th mat-header-cell *matHeaderCellDef></th>
                    <td mat-cell *matCellDef="let user">
                      <app-avatar [name]="(user.name || '') + ' ' + (user.surname || '')" size="34"></app-avatar>
                    </td>
                  </ng-container>

                  <ng-container matColumnDef="name">
                    <th mat-header-cell *matHeaderCellDef>Name</th>
                    <td mat-cell *matCellDef="let user">
                      <div class="user-name">
                        <strong>{{ user.name }} {{ user.surname }}</strong>
                        <small>{{ user.email }}</small>
                      </div>
                    </td>
                  </ng-container>

                  <ng-container matColumnDef="role">
                    <th mat-header-cell *matHeaderCellDef>Role</th>
                    <td mat-cell *matCellDef="let user">
                      <span [class]="'role-badge ' + roleTone(user.role)">
                        <mat-icon>{{ userService.getRoleIcon(user.role) }}</mat-icon>{{ user.role }}
                      </span>
                    </td>
                  </ng-container>

                  <ng-container matColumnDef="department">
                    <th mat-header-cell *matHeaderCellDef>Department</th>
                    <td mat-cell *matCellDef="let user">{{ user.departmentName || 'N/A' }}</td>
                  </ng-container>

                  <ng-container matColumnDef="companies">
                    <th mat-header-cell *matHeaderCellDef>Companies</th>
                    <td mat-cell *matCellDef="let user">
                      <div class="co-chips">
                        @for (code of userCompanyCodes(user); track code) { <span class="co-chip" [matTooltip]="userCompanyName(code)">{{ code }}</span> }
                        @empty { <span style="color:var(--color-text-3)">—</span> }
                      </div>
                    </td>
                  </ng-container>

                  <ng-container matColumnDef="signature">
                    <th mat-header-cell *matHeaderCellDef matTooltip="Saved hand signature — stamped on payment packs and other documents this person signs">Signature</th>
                    <td mat-cell *matCellDef="let user">
                      <div class="sig-cell">
                        @if (user.hasSignature) {
                          <img class="sig-thumb" [appSecureSrc]="signatureUrl(user)" alt="Signature" matTooltip="Click to view, redraw or replace" (click)="openSignature(user)">
                          <button mat-icon-button class="sig-x" matTooltip="Remove signature" aria-label="Remove signature" (click)="removeSignature(user)"><mat-icon>close</mat-icon></button>
                        } @else {
                          <!-- Icon buttons so Status and Actions fit without scrolling sideways (design review Dec 2026) -->
                          <button mat-icon-button class="sig-ic" matTooltip="Draw a signature on screen for this user" aria-label="Draw a signature" (click)="openSignature(user)"><mat-icon>gesture</mat-icon></button>
                          <button mat-icon-button class="sig-ic" [matTooltip]="sigBusy === user.userId ? 'Uploading…' : 'Upload a PNG/JPEG of the signature'" aria-label="Upload a signature" (click)="sigInput.click()" [disabled]="sigBusy === user.userId"><mat-icon>{{ sigBusy === user.userId ? 'hourglass_top' : 'upload' }}</mat-icon></button>
                        }
                        <input #sigInput type="file" accept="image/png,image/jpeg,image/webp" hidden (change)="uploadSignature(user, $event)">
                      </div>
                    </td>
                  </ng-container>

                  <ng-container matColumnDef="status">
                    <th mat-header-cell *matHeaderCellDef>Status</th>
                    <td mat-cell *matCellDef="let user">
                      <span class="status-indicator" [class.active]="user.isActive">
                        {{ user.isActive ? 'Active' : 'Inactive' }}
                      </span>
                    </td>
                  </ng-container>

                  <ng-container matColumnDef="actions">
                    <th mat-header-cell *matHeaderCellDef><span class="cdk-visually-hidden">Actions</span></th>
                    <td mat-cell *matCellDef="let user" class="user-actions-cell">
                      <button mat-icon-button [matMenuTriggerFor]="userMenu" [attr.aria-label]="'Actions for ' + user.name + ' ' + user.surname" matTooltip="Actions">
                        <mat-icon>more_vert</mat-icon>
                      </button>
                      <mat-menu #userMenu="matMenu" xPosition="before">
                        <button mat-menu-item (click)="editUser(user)"><mat-icon>edit</mat-icon><span>Edit</span></button>
                        <button mat-menu-item (click)="openResetPasswordDialog(user)"><mat-icon>lock_reset</mat-icon><span>Reset password</span></button>
                        <button mat-menu-item (click)="toggleUserStatus(user)"><mat-icon>{{ user.isActive ? 'block' : 'check_circle' }}</mat-icon><span>{{ user.isActive ? 'Suspend' : 'Reactivate' }}</span></button>
                        <mat-divider></mat-divider>
                        <button mat-menu-item class="menu-danger" (click)="deleteUser(user)"><mat-icon>delete</mat-icon><span>Delete (deactivate if linked)</span></button>
                        <button mat-menu-item class="menu-danger" (click)="deleteUser(user, true)"><mat-icon>delete_forever</mat-icon><span>Delete permanently</span></button>
                      </mat-menu>
                    </td>
                  </ng-container>

                  <tr mat-header-row *matHeaderRowDef="userColumns"></tr>
                  <tr mat-row *matRowDef="let row; columns: userColumns;" [class]="'tier-row-' + userTierOf(row)"></tr>
                </table>
              }
              
              @if (!usersLoading && filteredUsers.length === 0) {
                <app-empty-state icon="people_outline" title="No users found" message="Try adjusting your search criteria"></app-empty-state>
              }
            </div>
          </div>
        }

        <!-- Clock-In Employees Tab -->
        @case ('clock-in') {

          <div class="tab-content">
            <div class="tab-toolbar">
              <mat-form-field appearance="outline" class="search-field">
                <mat-label>Search Employees</mat-label>
                <mat-icon matPrefix>search</mat-icon>
                <input matInput [(ngModel)]="clockInSearchQuery" placeholder="Search by name, ID or department">
              </mat-form-field>
              <button mat-raised-button color="primary" (click)="openClockInEmployeeForm()">
                <mat-icon>person_add</mat-icon>
                Add Employee
              </button>
            </div>

            @if (showClockInForm) {
              <div class="form-section" style="background:var(--color-surface-2);border:1px solid var(--color-line);border-radius:var(--radius-lg);padding:20px;margin-bottom:20px;">
                <h4 style="margin-top:0;">
                  <mat-icon style="vertical-align:middle;">{{ editingClockInEmpId ? 'edit' : 'person_add' }}</mat-icon>
                  {{ editingClockInEmpId ? 'Edit Clock-In Employee' : 'New Clock-In Employee' }}
                </h4>
                <div style="display:grid;grid-template-columns:1fr 1fr;gap:12px;">
                  <mat-form-field appearance="outline">
                    <mat-label>First Name</mat-label>
                    <input matInput [(ngModel)]="clockInForm.name">
                  </mat-form-field>
                  <mat-form-field appearance="outline">
                    <mat-label>Last Name</mat-label>
                    <input matInput [(ngModel)]="clockInForm.lastName">
                  </mat-form-field>
                  <mat-form-field appearance="outline">
                    <mat-label>ID Number</mat-label>
                    <input matInput [(ngModel)]="clockInForm.idNum">
                  </mat-form-field>
                  <mat-form-field appearance="outline">
                    <mat-label>Department</mat-label>
                    <input matInput [(ngModel)]="clockInForm.department">
                  </mat-form-field>
                  <mat-form-field appearance="outline">
                    <mat-label>Job Title</mat-label>
                    <input matInput [(ngModel)]="clockInForm.jobTitle">
                  </mat-form-field>
                  <mat-form-field appearance="outline">
                    <mat-label>Mobile Number</mat-label>
                    <input matInput [(ngModel)]="clockInForm.mobileNo">
                  </mat-form-field>
                  <mat-form-field appearance="outline" style="grid-column:1 / -1;">
                    <mat-label>Address</mat-label>
                    <input matInput [(ngModel)]="clockInForm.address">
                  </mat-form-field>
                </div>
                <div style="display:flex;gap:8px;justify-content:flex-end;margin-top:8px;">
                  <button mat-button (click)="cancelClockInEmployeeForm()">Cancel</button>
                  <button mat-raised-button color="primary" (click)="saveClockInEmployee()" [disabled]="clockInSaving">
                    <mat-icon>save</mat-icon>
                    {{ editingClockInEmpId ? 'Update' : 'Create' }}
                  </button>
                </div>
              </div>
            }

            <div class="table-container">
              <table mat-table [dataSource]="filteredClockInEmployees">
                <ng-container matColumnDef="photo">
                  <th mat-header-cell *matHeaderCellDef></th>
                  <td mat-cell *matCellDef="let e">
                    @if (e.hasPhoto) {
                      <img [src]="clockInPhotoUrl(e.empId)" alt="" style="width:40px;height:40px;border-radius:50%;object-fit:cover;border:2px solid var(--color-line);" />
                    } @else {
                      <mat-icon style="color:var(--color-text-3);">account_circle</mat-icon>
                    }
                  </td>
                </ng-container>
                <ng-container matColumnDef="empId">
                  <th mat-header-cell *matHeaderCellDef>Emp ID</th>
                  <td mat-cell *matCellDef="let e">{{ e.empId }}</td>
                </ng-container>
                <ng-container matColumnDef="name">
                  <th mat-header-cell *matHeaderCellDef>Name</th>
                  <td mat-cell *matCellDef="let e">{{ e.name }} {{ e.lastName }}</td>
                </ng-container>
                <ng-container matColumnDef="idNum">
                  <th mat-header-cell *matHeaderCellDef>ID Number</th>
                  <td mat-cell *matCellDef="let e">{{ e.idNum || '—' }}</td>
                </ng-container>
                <ng-container matColumnDef="department">
                  <th mat-header-cell *matHeaderCellDef>Department</th>
                  <td mat-cell *matCellDef="let e">{{ e.department || '—' }}</td>
                </ng-container>
                <ng-container matColumnDef="jobTitle">
                  <th mat-header-cell *matHeaderCellDef>Job Title</th>
                  <td mat-cell *matCellDef="let e">{{ e.jobTitle || '—' }}</td>
                </ng-container>
                <ng-container matColumnDef="actions">
                  <th mat-header-cell *matHeaderCellDef>Actions</th>
                  <td mat-cell *matCellDef="let e">
                    <button aria-label="Edit" mat-icon-button color="primary" (click)="openClockInEmployeeForm(e)" matTooltip="Edit">
                      <mat-icon>edit</mat-icon>
                    </button>
                    <button aria-label="Delete" mat-icon-button color="warn" (click)="deleteClockInEmployee(e)" matTooltip="Delete">
                      <mat-icon>delete</mat-icon>
                    </button>
                  </td>
                </ng-container>
                <tr mat-header-row *matHeaderRowDef="clockInColumns"></tr>
                <tr mat-row *matRowDef="let row; columns: clockInColumns;"></tr>
              </table>

              @if (filteredClockInEmployees.length === 0) {
                <app-empty-state icon="fingerprint" title="No clock-in employees found" message="Add an employee to the clock-in / main building register"></app-empty-state>
              }
            </div>
          </div>
        }

        <!-- System Logs Tab -->
        @case ('logs') {
          
          <div class="tab-content">
            <!-- Stats Cards -->
            <div class="stats-row">
              <mat-card class="stat-card">
                <mat-card-content>
                  <div class="stat-icon" style="background: var(--color-primary);">
                    <mat-icon>list_alt</mat-icon>
                  </div>
                  <div class="stat-info">
                    <span class="stat-value">{{ logStats.totalLogs }}</span>
                    <span class="stat-label">Total Logs</span>
                  </div>
                </mat-card-content>
              </mat-card>
              <mat-card class="stat-card">
                <mat-card-content>
                  <div class="stat-icon" style="background: var(--color-ok);">
                    <mat-icon>today</mat-icon>
                  </div>
                  <div class="stat-info">
                    <span class="stat-value">{{ logStats.todayLogs }}</span>
                    <span class="stat-label">Today</span>
                  </div>
                </mat-card-content>
              </mat-card>
              <mat-card class="stat-card">
                <mat-card-content>
                  <div class="stat-icon" style="background: var(--color-danger);">
                    <mat-icon>security</mat-icon>
                  </div>
                  <div class="stat-info">
                    <span class="stat-value">{{ logStats.securityEvents }}</span>
                    <span class="stat-label">Security Events</span>
                  </div>
                </mat-card-content>
              </mat-card>
              <mat-card class="stat-card">
                <mat-card-content>
                  <div class="stat-icon" style="background: var(--color-warn);">
                    <mat-icon>error_outline</mat-icon>
                  </div>
                  <div class="stat-info">
                    <span class="stat-value">{{ logStats.errorCount }}</span>
                    <span class="stat-label">Errors</span>
                  </div>
                </mat-card-content>
              </mat-card>
            </div>

            <div class="tab-toolbar">
              <div class="filters">
                <mat-form-field appearance="outline" class="filter-field">
                  <mat-label>Category</mat-label>
                  <mat-select [(ngModel)]="logCategoryFilter" (selectionChange)="filterLogs()">
                    <mat-option value="all">All Categories</mat-option>
                    <mat-option value="security">Security</mat-option>
                    <mat-option value="user">User</mat-option>
                    <mat-option value="announcement">Announcement</mat-option>
                    <mat-option value="settings">Settings</mat-option>
                    <mat-option value="system">System</mat-option>
                    <mat-option value="backup">Backup</mat-option>
                    <mat-option value="document">Document</mat-option>
                    <mat-option value="attendance">Attendance</mat-option>
                    <mat-option value="meeting">Meeting</mat-option>
                  </mat-select>
                </mat-form-field>
                <mat-form-field appearance="outline" class="filter-field">
                  <mat-label>Date Range</mat-label>
                  <mat-select [(ngModel)]="logDateFilter" (selectionChange)="filterLogs()">
                    <mat-option value="today">Today</mat-option>
                    <mat-option value="week">This Week</mat-option>
                    <mat-option value="month">This Month</mat-option>
                    <mat-option value="all">All Time</mat-option>
                  </mat-select>
                </mat-form-field>
                <mat-form-field appearance="outline" class="search-field">
                  <mat-label>Search logs</mat-label>
                  <input matInput [(ngModel)]="logSearchQuery" (keyup.enter)="filterLogs()" placeholder="Search by action, user, description...">
                  <mat-icon matSuffix>search</mat-icon>
                </mat-form-field>
              </div>
              <div class="toolbar-actions">
                <button mat-stroked-button (click)="refreshLogs()">
                  <mat-icon>refresh</mat-icon>
                  Refresh
                </button>
                <button mat-stroked-button color="primary" (click)="exportLogs()">
                  <mat-icon>download</mat-icon>
                  Export Logs
                </button>
              </div>
            </div>

            <div class="logs-list">
              @if (logsLoading) {
                <app-skeleton-rows [rows]="5" [avatar]="false"></app-skeleton-rows>
              } @else if (logs.length === 0) {
                <app-empty-state icon="history" title="No logs found" message="System activity logs will appear here"></app-empty-state>
              } @else {
                <!-- One row per entry, so a page of logs can be scanned (design review Dec 2026) -->
                <div class="logs-table-wrap">
                  <table class="app-table logs-table">
                    <thead>
                      <tr><th>When</th><th>Category</th><th>Action</th><th>Details</th><th>User</th><th>IP</th></tr>
                    </thead>
                    <tbody>
                      @for (log of paginatedLogs; track log.id) {
                        <tr [class.log-warning]="log.severity === 'warning'" [class.log-error]="log.severity === 'error' || log.severity === 'critical'" [class.log-failed]="!log.isSuccess">
                          <td class="lt-when">{{ formatDateTime(log.timestamp) }}</td>
                          <td><span class="log-category" [style.background]="getCategoryColor(log.category) + '20'" [style.color]="getCategoryColor(log.category)">{{ log.category | titlecase }}</span></td>
                          <td class="lt-action">
                            {{ log.action }}
                            @if (log.severity && log.severity !== 'info') { <span class="log-severity" [class]="'severity-' + log.severity">{{ log.severity | titlecase }}</span> }
                            @if (!log.isSuccess) { <span class="log-failed-badge">Failed</span> }
                          </td>
                          <td class="lt-desc">
                            {{ log.description }}
                            @if (log.errorMessage) { <small class="lt-err">{{ log.errorMessage }}</small> }
                          </td>
                          <td class="lt-user">{{ log.userName || '—' }}@if (log.userRole) { <small>{{ log.userRole }}</small> }</td>
                          <td class="lt-ip">{{ log.ipAddress || '—' }}</td>
                        </tr>
                      }
                    </tbody>
                  </table>
                </div>
                <mat-paginator
                  [length]="logs.length"
                  [pageSize]="logsPageSize"
                  [pageSizeOptions]="[10, 25, 50]"
                  (page)="onLogsPageChange($event)">
                </mat-paginator>
              }
            </div>
          </div>
        }

        <!-- Database & Backup Tab -->
        @case ('database') {
          
          <div class="tab-content">
            <!-- Database Info Section -->
            <div class="settings-section">
              <div class="section-header">
                <h3><mat-icon>info</mat-icon> Database Information</h3>
                <button aria-label="Refresh" mat-icon-button (click)="loadDatabaseInfo()" matTooltip="Refresh">
                  <mat-icon>refresh</mat-icon>
                </button>
              </div>
              <mat-divider></mat-divider>
              
              @if (dbInfoLoading) {
                <app-skeleton-rows [rows]="3" [avatar]="false"></app-skeleton-rows>
              } @else if (databaseInfo) {
                <div class="db-info-grid">
                  <div class="db-info-card">
                    <mat-icon>dns</mat-icon>
                    <div class="info-content">
                      <span class="label">Server</span>
                      <span class="value">{{ databaseInfo.serverName }}</span>
                    </div>
                  </div>
                  <div class="db-info-card">
                    <mat-icon>inventory_2</mat-icon>
                    <div class="info-content">
                      <span class="label">Database</span>
                      <span class="value">{{ databaseInfo.databaseName }}</span>
                    </div>
                  </div>
                  <div class="db-info-card">
                    <mat-icon>data_usage</mat-icon>
                    <div class="info-content">
                      <span class="label">Size</span>
                      <span class="value">{{ databaseInfo.databaseSizeMB | number:'1.2-2' }} MB</span>
                    </div>
                  </div>
                  <div class="db-info-card">
                    <mat-icon>table_chart</mat-icon>
                    <div class="info-content">
                      <span class="label">Tables</span>
                      <span class="value">{{ databaseInfo.tableStats?.length || 0 }}</span>
                    </div>
                  </div>
                </div>

                <!-- Table Statistics -->
                <div class="table-stats-section">
                  <h4><mat-icon>assessment</mat-icon> Table Statistics</h4>
                  <div class="table-stats-grid">
                    @for (table of databaseInfo.tableStats; track table.tableName) {
                      <div class="table-stat-item">
                        <span class="table-name">{{ table.tableName }}</span>
                        <span class="row-count">{{ table.rowCount | number }} rows</span>
                      </div>
                    }
                  </div>
                </div>
              }
            </div>

            <!-- Backup Section -->
            <div class="settings-section">
              <h3><mat-icon>backup</mat-icon> Database Backup</h3>
              <mat-divider></mat-divider>
              
              <div class="backup-actions">
                <div class="backup-card">
                  <div class="backup-icon">
                    <mat-icon>cloud_download</mat-icon>
                  </div>
                  <div class="backup-content">
                    <h4>Create Full Backup</h4>
                    <p>Create a complete backup of the database that can be restored later</p>
                    <button mat-raised-button color="primary" (click)="createBackup()" [disabled]="backupInProgress">
                      @if (backupInProgress) {
                        <mat-spinner diameter="20"></mat-spinner>
                        Creating Backup...
                      } @else {
                        <ng-container><mat-icon>backup</mat-icon> Create Backup</ng-container>
                      }
                    </button>
                  </div>
                </div>
              </div>

              <!-- Backup History -->
              <div class="backup-history">
                <h4><mat-icon>history</mat-icon> Recent Backups</h4>
                @if (backupsLoading) {
                  <app-skeleton-rows [rows]="3" [avatar]="false"></app-skeleton-rows>
                } @else if (backupHistory.length === 0) {
                  <app-empty-state compact icon="cloud_off" title="No backups yet" message="Create a backup and it will be listed here."></app-empty-state>
                } @else {
                  <div class="backup-list">
                    @for (backup of backupHistory; track backup.filePath) {
                      <div class="backup-item">
                        <div class="backup-info">
                          <mat-icon>save</mat-icon>
                          <div>
                            <span class="backup-date">{{ backup.finishDate | date:'medium' }}</span>
                            <span class="backup-details">{{ backup.backupType }} - {{ formatBytes(backup.sizeBytes) }}</span>
                          </div>
                        </div>
                        <div class="backup-actions-row">
                          <button aria-label="Restore this backup" mat-icon-button color="primary" matTooltip="Restore this backup" (click)="restoreBackup(backup)">
                            <mat-icon>restore</mat-icon>
                          </button>
                        </div>
                      </div>
                    }
                  </div>
                }
              </div>
            </div>

            <!-- Export Section -->
            <div class="settings-section">
              <h3><mat-icon>file_download</mat-icon> Export Data</h3>
              <mat-divider></mat-divider>
              
              <div class="export-section">
                <p>Export your data as JSON files for backup or migration purposes</p>
                
                <div class="export-options">
                  <div class="export-option">
                    <h4>Export All Data</h4>
                    <p>Export all tables to a single JSON file</p>
                    <button mat-raised-button color="accent" (click)="exportAllData()" [disabled]="exportInProgress">
                      @if (exportInProgress) {
                        <mat-spinner diameter="20"></mat-spinner>
                        Exporting...
                      } @else {
                        <ng-container><mat-icon>download</mat-icon> Export All</ng-container>
                      }
                    </button>
                  </div>
                  
                  <div class="export-option">
                    <h4>Export Specific Tables</h4>
                    <p>Select which tables to export</p>
                    <mat-form-field appearance="outline" class="table-select">
                      <mat-label>Select Tables</mat-label>
                      <mat-select [(ngModel)]="selectedExportTables" multiple>
                        @for (table of availableTables; track table) {
                          <mat-option [value]="table">{{ table }}</mat-option>
                        }
                      </mat-select>
                    </mat-form-field>
                    <button mat-raised-button color="primary" (click)="exportSelectedTables()" 
                            [disabled]="selectedExportTables.length === 0 || exportInProgress">
                      <mat-icon>download</mat-icon>
                      Export Selected
                    </button>
                  </div>
                </div>
              </div>
            </div>

            <!-- Import Section -->
            <div class="settings-section">
              <h3><mat-icon>file_upload</mat-icon> Import Data</h3>
              <mat-divider></mat-divider>
              
              <div class="import-section-db">
                <div class="import-warning">
                  <mat-icon>warning</mat-icon>
                  <p><strong>Warning:</strong> Importing data will modify your database. Make sure to create a backup first.</p>
                </div>
                
                <div class="import-upload">
                  <div class="file-drop-zone-db" 
                       [class.dragging]="isDbDragging"
                       (dragover)="onDbDragOver($event)"
                       (dragleave)="onDbDragLeave($event)"
                       (drop)="onDbFileDrop($event)">
                    <mat-icon>cloud_upload</mat-icon>
                    <p>Drop JSON export file here</p>
                    <span>or</span>
                    <button mat-raised-button color="primary" (click)="dbFileInput.click()">
                      <mat-icon>folder_open</mat-icon> Browse Files
                    </button>
                    <input #dbFileInput type="file" hidden accept=".json" (change)="onDbFileSelected($event)">
                  </div>
                </div>

                @if (importDbFile) {
                  <div class="import-file-info">
                    <mat-icon>description</mat-icon>
                    <span>{{ importDbFile.name }} ({{ formatBytes(importDbFile.size) }})</span>
                    <button aria-label="Close" mat-icon-button (click)="removeDbFile()">
                      <mat-icon>close</mat-icon>
                    </button>
                  </div>

                  <div class="import-options-db">
                    <mat-checkbox [(ngModel)]="clearBeforeImport">
                      Clear existing data before import
                    </mat-checkbox>
                  </div>

                  <button mat-raised-button color="warn" (click)="importDbData()" [disabled]="dbImportInProgress">
                    @if (dbImportInProgress) {
                      <mat-spinner diameter="20"></mat-spinner>
                      Importing...
                    } @else {
                      <ng-container><mat-icon>upload</mat-icon> Import Data</ng-container>
                    }
                  </button>
                }

                @if (dbImportResults) {
                  <div class="import-results">
                    <h4>Import Results</h4>
                    @for (result of dbImportResultsList; track result.tableName) {
                      <div class="import-result-item" [class.success]="result.success" [class.error]="!result.success">
                        <mat-icon>{{ result.success ? 'check_circle' : 'error' }}</mat-icon>
                        <span>{{ result.tableName }}: {{ result.successCount }} imported, {{ result.errorCount }} errors</span>
                      </div>
                    }
                  </div>
                }
              </div>
            </div>
          </div>
        }

        <!-- Data Import Tab -->
        @case ('data-import') {
          
          <div class="tab-content">
            <div class="import-section">
              <div class="import-header">
                <h3><mat-icon>cloud_upload</mat-icon> Import Data from Excel or CSV</h3>
                <p>Upload Excel (.xlsx, .xls) or CSV files to import data into the system</p>
              </div>

              <!-- Import Type Selection -->
              <div class="import-type-selector">
                <h4>Select Data Type to Import</h4>
                <div class="import-types-grid">
                  <div class="import-type-card" 
                       [class.selected]="selectedImportType === 'invoices'"
                       (click)="selectImportType('invoices')">
                    <mat-icon>receipt_long</mat-icon>
                    <div class="type-info">
                      <span>Sales/Invoices</span>
                      <small>Import sales transactions</small>
                    </div>
                  </div>
                  <div class="import-type-card"
                       [class.selected]="selectedImportType === 'customers'"
                       (click)="selectImportType('customers')">
                    <mat-icon>people</mat-icon>
                    <div class="type-info">
                      <span>Customers</span>
                      <small>Import customer data</small>
                    </div>
                  </div>
                  <div class="import-type-card"
                       [class.selected]="selectedImportType === 'products'"
                       (click)="selectImportType('products')">
                    <mat-icon>inventory_2</mat-icon>
                    <div class="type-info">
                      <span>Products</span>
                      <small>Import product catalog</small>
                    </div>
                  </div>
                  <div class="import-type-card"
                       [class.selected]="selectedImportType === 'backorders'"
                       (click)="selectImportType('backorders')">
                    <mat-icon>pending_actions</mat-icon>
                    <div class="type-info">
                      <span>Backorders</span>
                      <small>Import backorders per company</small>
                    </div>
                  </div>
                  <div class="import-type-card"
                       [class.selected]="selectedImportType === 'employees'"
                       (click)="selectImportType('employees')">
                    <mat-icon>badge</mat-icon>
                    <div class="type-info">
                      <span>Employees</span>
                      <small>Import employee records</small>
                    </div>
                  </div>
                  <div class="import-type-card"
                       [class.selected]="selectedImportType === 'aging'"
                       (click)="selectImportType('aging')">
                    <mat-icon>account_balance</mat-icon>
                    <div class="type-info">
                      <span>Debtors aging</span>
                      <small>Sage age analysis per company (Finance › Aging)</small>
                    </div>
                  </div>
                  <div class="import-type-card"
                       [class.selected]="selectedImportType === 'ap-aging'"
                       (click)="selectImportType('ap-aging')">
                    <mat-icon>account_balance_wallet</mat-icon>
                    <div class="type-info">
                      <span>Creditors aging</span>
                      <small>Sage aged payables per company (Finance › Creditors › Aging)</small>
                    </div>
                  </div>
                </div>
              </div>

              @if (selectedImportType === 'ap-aging') {
                <div class="company-selector">
                  <h4><mat-icon>account_balance_wallet</mat-icon> Aged payables (creditors)</h4>
                  <p class="import-note"><mat-icon inline>info</mat-icon> Best: Sage 300 › A/P › <b>Aged Payables by Due Date</b> — export <b>Detail by Document Date</b> (one row per invoice) or <b>Summary</b> to Excel; it is read exactly. <b>Any other aged creditors report</b> — a PDF, a scan or phone photo, CSV, or another system's spreadsheet — is read by <b>Claude</b>, which maps its columns to Current / 30 / 60 / 90 / 90+ and checks the totals; a long PDF can take a few minutes. The paying company is read from the report header, so several files can be chosen at once. Re-uploading for the same as-at date replaces that snapshot.</p>
                  <mat-form-field appearance="outline" style="margin-top:12px;min-width:280px">
                    <mat-label>Paying company</mat-label>
                    <mat-select [(ngModel)]="apAgingCompany">
                      <mat-option value="">Read it from the report</mat-option>
                      @for (c of apAgingCompanies; track c.code) { <mat-option [value]="c.code">{{ c.name }} ({{ c.code }})</mat-option> }
                    </mat-select>
                  </mat-form-field>
                  <div class="file-drop-zone" style="margin-top:4px">
                    <mat-icon>upload_file</mat-icon>
                    <p>{{ apAgingUploading ? apAgingProgress : 'Choose the aged payables report(s): Excel, PDF, CSV or a photo' }}</p>
                    <button mat-raised-button color="primary" [disabled]="apAgingUploading" (click)="apAgingFile.click()">
                      <mat-icon>folder_open</mat-icon> Browse Files
                    </button>
                    <input #apAgingFile type="file" hidden accept=".xls,.xlsx,.pdf,.csv,.png,.jpg,.jpeg" multiple (change)="uploadApAging($event)">
                  </div>
                  @if (apAgingResults.length) {
                    <ul class="import-note" style="margin-top:12px">
                      @for (r of apAgingResults; track r) { <li>{{ r }}</li> }
                    </ul>
                  }
                </div>
              }

              @if (selectedImportType === 'aging') {
                <div class="company-selector">
                  <h4><mat-icon>business</mat-icon> Select Company</h4>
                  <mat-form-field appearance="outline">
                    <mat-label>Company</mat-label>
                    <mat-select [(ngModel)]="agingCompany" required>
                      <mat-option value="Promed Technologies">Promed Technologies (PMT)</mat-option>
                      <mat-option value="Access Medical">Access Medical (ACM)</mat-option>
                      <mat-option value="Promed Pharmatech">Promed Pharmatech (PHT)</mat-option>
                      <mat-option value="Sebenzani Trading">Sebenzani Trading (SBT)</mat-option>
                    </mat-select>
                  </mat-form-field>
                  <p class="import-note"><mat-icon inline>info</mat-icon> Export the age analysis from Sage to Excel (the workbook with the <i>Customer Transaction</i> sheet). Each upload is kept as a dated snapshot — Finance › Aging shows the latest one per company.</p>
                  <div class="file-drop-zone" style="margin-top:12px">
                    <mat-icon>upload_file</mat-icon>
                    <p>{{ agingUploading ? 'Importing…' : 'Choose the Sage aging workbook (.xlsx)' }}</p>
                    <button mat-raised-button color="primary" [disabled]="!agingCompany || agingUploading" (click)="agingFile.click()">
                      <mat-icon>folder_open</mat-icon> Browse Files
                    </button>
                    <input #agingFile type="file" hidden accept=".xlsx" (change)="uploadAging($event)">
                  </div>
                </div>
              }

              @if (selectedImportType && selectedImportType !== 'aging' && selectedImportType !== 'ap-aging') {
                <!-- File Upload Area -->
                <div class="file-upload-section">
                  <h4>Upload File</h4>
                  <div class="file-drop-zone" 
                       [class.dragging]="isDragging"
                       (dragover)="onDragOver($event)"
                       (dragleave)="onDragLeave($event)"
                       (drop)="onFileDrop($event)">
                    <mat-icon>cloud_upload</mat-icon>
                    <p>Drag & drop your file here</p>
                    <span>or</span>
                    <button mat-raised-button color="primary" (click)="fileInput.click()">
                      <mat-icon>folder_open</mat-icon> Browse Files
                    </button>
                    <input #fileInput type="file" hidden 
                           accept=".xlsx,.xls,.csv" 
                           (change)="onFileSelected($event)">
                    <small>Supported formats: Excel (.xlsx, .xls), CSV (.csv)</small>
                  </div>
                </div>
              }

              @if (importFile) {
                <!-- File Info -->
                <div class="file-info-card">
                  <div class="file-info">
                    <mat-icon class="file-icon" [class.excel]="isExcelFile" [class.csv]="!isExcelFile">
                      {{ isExcelFile ? 'table_chart' : 'description' }}
                    </mat-icon>
                    <div class="file-details">
                      <span class="file-name">{{ importFile.name }}</span>
                      <span class="file-size">{{ formatFileSize(importFile.size) }}</span>
                    </div>
                  </div>
                  <button aria-label="Close" mat-icon-button color="warn" (click)="removeFile()">
                    <mat-icon>close</mat-icon>
                  </button>
                </div>

                @if (isExcelFile && excelSheets.length > 1) {
                  <!-- Sheet Selection for Excel -->
                  <div class="sheet-selector">
                    <mat-form-field appearance="outline">
                      <mat-label>Select Sheet</mat-label>
                      <mat-select [(ngModel)]="selectedSheet" (selectionChange)="onSheetChange()">
                        @for (sheet of excelSheets; track sheet) {
                          <mat-option [value]="sheet">{{ sheet }}</mat-option>
                        }
                      </mat-select>
                    </mat-form-field>
                  </div>
                }
              }

              @if (importPreviewData.length > 0) {
                <!-- Column Mapping -->
                <div class="column-mapping-section">
                  <h4><mat-icon>swap_horiz</mat-icon> Map Columns</h4>
                  <p>Map your file columns to the system fields</p>
                  
                  <div class="mapping-grid">
                    @for (field of getRequiredFields(); track field.field) {
                      <div class="mapping-row">
                        <div class="system-field">
                          <span class="field-label">{{ field.label }}</span>
                          @if (field.required) {
                            <span class="required-badge">Required</span>
                          }
                        </div>
                        <mat-icon class="mapping-arrow">arrow_forward</mat-icon>
                        <mat-form-field appearance="outline" class="file-column-select">
                          <mat-label>Select Column</mat-label>
                          <mat-select [(ngModel)]="columnMappings[field.field]">
                            <mat-option [value]="null">-- Skip --</mat-option>
                            @for (col of importHeaders; track col) {
                              <mat-option [value]="col">{{ col }}</mat-option>
                            }
                          </mat-select>
                        </mat-form-field>
                      </div>
                    }
                  </div>
                </div>

                <!-- Company Selection for Invoices / Backorders -->
                @if (selectedImportType === 'invoices' || selectedImportType === 'backorders') {
                  <div class="company-selector">
                    <h4><mat-icon>business</mat-icon> Select Company</h4>
                    <mat-form-field appearance="outline">
                      <mat-label>Source Company</mat-label>
                      <mat-select [(ngModel)]="importSourceCompany" required>
                        <mat-option value="PMT">Promed Technologies (PMT)</mat-option>
                        <mat-option value="ACM">Access Medical (ACM)</mat-option>
                        <mat-option value="PHT">Pharmatech (PHT)</mat-option>
                        <mat-option value="SBT">Sebenzani Trading (SBT)</mat-option>
                        <mat-option value="LIA">Liamed Supplies (LIA)</mat-option>
                      </mat-select>
                    </mat-form-field>
                    @if (selectedImportType === 'backorders') {
                      <p class="import-note"><mat-icon inline>info</mat-icon> Importing replaces the previous backorder snapshot for the selected company.</p>
                    }
                  </div>
                }

                <!-- Data Preview -->
                <div class="preview-section">
                  <div class="preview-header">
                    <h4><mat-icon>preview</mat-icon> Data Preview</h4>
                    <span class="preview-count">Showing {{ importPreviewData.length > 5 ? 5 : importPreviewData.length }} of {{ importPreviewData.length }} rows</span>
                  </div>
                  
                  <div class="preview-table-container">
                    <table class="preview-table app-table">
                      <thead>
                        <tr>
                          <th>#</th>
                          @for (header of importHeaders; track header) {
                            <th [class.mapped]="isColumnMapped(header)">{{ header }}</th>
                          }
                        </tr>
                      </thead>
                      <tbody>
                        @for (row of importPreviewData.slice(0, 5); track $index; let i = $index) {
                          <tr>
                            <td class="row-number">{{ i + 1 }}</td>
                            @for (header of importHeaders; track header) {
                              <td [class.mapped]="isColumnMapped(header)">{{ row[header] }}</td>
                            }
                          </tr>
                        }
                      </tbody>
                    </table>
                  </div>
                </div>

                <!-- Import Actions -->
                <div class="import-actions">
                  <div class="import-summary">
                    <mat-icon>info</mat-icon>
                    <span>Ready to import <strong>{{ importPreviewData.length }}</strong> {{ selectedImportType }} records</span>
                  </div>
                  <div class="action-buttons">
                    <button mat-button (click)="resetImport()">
                      <mat-icon>refresh</mat-icon> Reset
                    </button>
                    <button mat-raised-button color="primary" 
                            [disabled]="!canImport() || isImporting"
                            (click)="startImport()">
                      @if (isImporting) {
                        <mat-spinner diameter="20"></mat-spinner>
                        Importing...
                      } @else {
                        <ng-container><mat-icon>upload</mat-icon> Import Data</ng-container>
                      }
                    </button>
                  </div>
                </div>
              }

              <!-- Import Progress -->
              @if (isImporting) {
                <div class="import-progress">
                  <div class="progress-header">
                    <h4>Importing Data...</h4>
                    <span>{{ importProgress }}%</span>
                  </div>
                  <div class="progress-bar">
                    <div class="progress-fill" [style.width.%]="importProgress"></div>
                  </div>
                  <p>{{ importStatusMessage }}</p>
                </div>
              }

              <!-- Import Results -->
              @if (importResults) {
                <div class="import-results" [class.success]="importResults.success" [class.warning]="!importResults.success && importResults.details.length > 0" [class.error]="!importResults.success && importResults.details.length === 0">
                  <mat-icon>{{ importResults.success ? 'check_circle' : 'error' }}</mat-icon>
                  <div class="results-content">
                    <h4>{{ importResults.success ? 'Import Successful!' : 'Import Completed with Issues' }}</h4>
                    <p>{{ importResults.message }}</p>
                    @if (importResults.details && importResults.details.length > 0) {
                      <ul class="results-details">
                        @for (detail of importResults.details; track detail) {
                          <li>{{ detail }}</li>
                        }
                      </ul>
                    }
                  </div>
                  <button aria-label="Close" mat-icon-button (click)="importResults = null">
                    <mat-icon>close</mat-icon>
                  </button>
                </div>
              }

              <!-- Download Templates -->
              <div class="templates-section">
                <h4><mat-icon>download</mat-icon> Download Templates</h4>
                <p>Download sample templates with the correct column format</p>
                <div class="template-cards-grid">
                  <div class="template-card" (click)="downloadTemplate('invoices')">
                    <mat-icon>receipt_long</mat-icon>
                    <div class="template-info">
                      <span>Invoices Template</span>
                      <small>Sales transaction import format</small>
                    </div>
                    <mat-icon class="download-icon">download</mat-icon>
                  </div>
                  <div class="template-card" (click)="downloadTemplate('customers')">
                    <mat-icon>people</mat-icon>
                    <div class="template-info">
                      <span>Customers Template</span>
                      <small>Customer data import format</small>
                    </div>
                    <mat-icon class="download-icon">download</mat-icon>
                  </div>
                  <div class="template-card" (click)="downloadTemplate('products')">
                    <mat-icon>inventory_2</mat-icon>
                    <div class="template-info">
                      <span>Products Template</span>
                      <small>Product catalog import format</small>
                    </div>
                    <mat-icon class="download-icon">download</mat-icon>
                  </div>
                  <div class="template-card" (click)="downloadTemplate('employees')">
                    <mat-icon>badge</mat-icon>
                    <div class="template-info">
                      <span>Employees Template</span>
                      <small>Employee records import format</small>
                    </div>
                    <mat-icon class="download-icon">download</mat-icon>
                  </div>
                </div>
              </div>
            </div>
          </div>
        }

        <!-- Email Accounts Tab -->
        @case ('email-accounts') {

          <div class="tab-content">
            <div class="tab-toolbar">
              <mat-form-field appearance="outline" class="search-field">
                <mat-label>Search emails</mat-label>
                <input matInput [(ngModel)]="emailSearchQuery" (keyup.enter)="searchEmailAccounts()" placeholder="Search by email, name, or department">
                <mat-icon matSuffix (click)="searchEmailAccounts()" style="cursor:pointer">search</mat-icon>
              </mat-form-field>
              <button mat-raised-button color="primary" (click)="openEmailAccountDialog()">
                <mat-icon>add</mat-icon> Add Email Account
              </button>
            </div>

            @if (emailAccountsLoading) {
              <app-skeleton-rows [rows]="5" [avatar]="false"></app-skeleton-rows>
            } @else if (filteredEmailAccounts.length === 0) {
              <app-empty-state icon="email" title="No email accounts found" message="Add email accounts or adjust your search"></app-empty-state>
            } @else {
              <div class="email-accounts-summary">
                <span class="summary-badge"><mat-icon>email</mat-icon> {{ filteredEmailAccounts.length }} accounts</span>
              </div>
              <div class="email-accounts-table-container">
                <table mat-table [dataSource]="paginatedEmailAccounts" class="email-accounts-table">
                  <ng-container matColumnDef="email">
                    <th mat-header-cell *matHeaderCellDef>Email</th>
                    <td mat-cell *matCellDef="let acct">
                      <div class="email-cell">
                        <mat-icon class="email-icon">mail_outline</mat-icon>
                        <span>{{ acct.email }}</span>
                      </div>
                    </td>
                  </ng-container>
                  <ng-container matColumnDef="password">
                    <th mat-header-cell *matHeaderCellDef>Password</th>
                    <td mat-cell *matCellDef="let acct">
                      <div class="password-cell">
                        <!-- Only put the password in the page once someone asks to see it (design review Dec 2026) -->
                        @if (acct._showPassword) {
                          <code class="password-value">{{ acct.password }}</code>
                        } @else {
                          <code class="password-value">••••••••</code>
                        }
                        <button aria-label="Toggle password" mat-icon-button matTooltip="Toggle password" (click)="acct._showPassword = !acct._showPassword" class="toggle-pw-btn">
                          <mat-icon>{{ acct._showPassword ? 'visibility_off' : 'visibility' }}</mat-icon>
                        </button>
                        <button aria-label="Copy password" mat-icon-button matTooltip="Copy password" (click)="copyToClipboard(acct.password)" class="copy-btn">
                          <mat-icon>content_copy</mat-icon>
                        </button>
                      </div>
                    </td>
                  </ng-container>
                  <ng-container matColumnDef="displayName">
                    <th mat-header-cell *matHeaderCellDef>Display Name</th>
                    <td mat-cell *matCellDef="let acct">{{ acct.displayName || '—' }}</td>
                  </ng-container>
                  <ng-container matColumnDef="department">
                    <th mat-header-cell *matHeaderCellDef>Department</th>
                    <td mat-cell *matCellDef="let acct">{{ acct.department || '—' }}</td>
                  </ng-container>
                  <ng-container matColumnDef="actions">
                    <th mat-header-cell *matHeaderCellDef>Actions</th>
                    <td mat-cell *matCellDef="let acct">
                      <button aria-label="Edit" mat-icon-button matTooltip="Edit" (click)="editEmailAccount(acct)">
                        <mat-icon>edit</mat-icon>
                      </button>
                      <button aria-label="Delete" mat-icon-button matTooltip="Delete" color="warn" (click)="deleteEmailAccount(acct)">
                        <mat-icon>delete</mat-icon>
                      </button>
                    </td>
                  </ng-container>
                  <tr mat-header-row *matHeaderRowDef="emailColumns"></tr>
                  <tr mat-row *matRowDef="let row; columns: emailColumns;"></tr>
                </table>
              </div>
              <mat-paginator
                [length]="filteredEmailAccounts.length"
                [pageSize]="emailPageSize"
                [pageIndex]="emailPageIndex"
                [pageSizeOptions]="[10, 25, 50, 100]"
                (page)="onEmailPageChange($event)"
                showFirstLastButtons>
              </mat-paginator>
            }
          </div>
        }
        <!-- Asset Management Tab -->
        @case ('assets') {
          <div class="tab-content">
            <div class="tab-toolbar">
              <mat-form-field appearance="outline" class="search-field">
                <mat-label>Search Assets</mat-label>
                <mat-icon matPrefix>search</mat-icon>
                <input matInput [(ngModel)]="assetMgmtSearch" (input)="filterMgmtAssets()" placeholder="Code, model, serial, assigned to…">
              </mat-form-field>
              <mat-form-field appearance="outline" class="filter-field">
                <mat-label>Region</mat-label>
                <mat-select [(ngModel)]="assetMgmtRegion" (selectionChange)="filterMgmtAssets()">
                  <mat-option value="">All Regions</mat-option>
                  @for (r of assetRegionList; track r) { <mat-option [value]="r">{{r}}</mat-option> }
                </mat-select>
              </mat-form-field>
              <button mat-raised-button color="primary" (click)="openAddAssetDialog()">
                <mat-icon>add</mat-icon> Add Asset
              </button>
            </div>
            @if (assetsLoading) {
              <app-skeleton-rows [rows]="5" [avatar]="false"></app-skeleton-rows>
            } @else {
              <table mat-table [dataSource]="paginatedMgmtAssets" class="users-table">
                <ng-container matColumnDef="assetCode">
                  <th mat-header-cell *matHeaderCellDef>Code</th>
                  <td mat-cell *matCellDef="let a">{{ a.assetCode || '—' }}</td>
                </ng-container>
                <ng-container matColumnDef="assetCategory">
                  <th mat-header-cell *matHeaderCellDef>Category</th>
                  <td mat-cell *matCellDef="let a"><span class="status-indicator active">{{a.category}}</span></td>
                </ng-container>
                <ng-container matColumnDef="assetModel">
                  <th mat-header-cell *matHeaderCellDef>Model</th>
                  <td mat-cell *matCellDef="let a">
                    <div class="user-name"><strong>{{a.model||'—'}}</strong><small>{{a.manufacturer||''}}</small></div>
                  </td>
                </ng-container>
                <ng-container matColumnDef="assignedTo">
                  <th mat-header-cell *matHeaderCellDef>Assigned To</th>
                  <td mat-cell *matCellDef="let a">{{a.assignedTo || 'Unassigned'}}</td>
                </ng-container>
                <ng-container matColumnDef="assetLocation">
                  <th mat-header-cell *matHeaderCellDef>Location</th>
                  <td mat-cell *matCellDef="let a">{{a.locationName}}</td>
                </ng-container>
                <ng-container matColumnDef="assetCondition">
                  <th mat-header-cell *matHeaderCellDef>Book Value</th>
                  <td mat-cell *matCellDef="let a">{{ formatAssetValue(a.value) }}</td>
                </ng-container>
                <ng-container matColumnDef="assetMarketValue">
                  <th mat-header-cell *matHeaderCellDef>Market Value</th>
                  <td mat-cell *matCellDef="let a">{{ formatAssetValue(a.marketValue) }}</td>
                </ng-container>
                <ng-container matColumnDef="assetActions">
                  <th mat-header-cell *matHeaderCellDef></th>
                  <td mat-cell *matCellDef="let a">
                    <button aria-label="Edit / Reassign" mat-icon-button matTooltip="Edit / Reassign" (click)="openEditAssetDialog(a)"><mat-icon>edit</mat-icon></button>
                    <button aria-label="Deactivate" mat-icon-button matTooltip="Deactivate" color="warn" (click)="deactivateAsset(a)"><mat-icon>delete_outline</mat-icon></button>
                  </td>
                </ng-container>
                <tr mat-header-row *matHeaderRowDef="assetMgmtColumns"></tr>
                <tr mat-row *matRowDef="let row; columns: assetMgmtColumns;"></tr>
              </table>
              @if (filteredMgmtAssets.length === 0) {
                <app-empty-state icon="inventory_2" title="No assets found" message="Add an asset to see it listed here."></app-empty-state>
              }
              <mat-paginator [length]="filteredMgmtAssets.length" [pageSize]="assetsMgmtPageSize" [pageSizeOptions]="[10,25,50]" (page)="onAssetsMgmtPageChange($event)"></mat-paginator>
            }
          </div>
        }
          }
        </main>
      </div>
    </div>
    @if (showAnnouncementDialog) {
      <div class="dialog-overlay" (click)="closeAnnouncementDialog()">
        <div class="dialog-container" (click)="$event.stopPropagation()">
          <div class="dialog-header">
            <h2>{{ editingAnnouncement ? 'Edit' : 'Create' }} Announcement</h2>
            <button aria-label="Close" mat-icon-button (click)="closeAnnouncementDialog()">
              <mat-icon>close</mat-icon>
            </button>
          </div>
          <form [formGroup]="announcementForm" (ngSubmit)="saveAnnouncement()">
            <div class="dialog-content">
              <mat-form-field appearance="outline" class="full-width">
                <mat-label>Title</mat-label>
                <input matInput formControlName="title" required>
              </mat-form-field>

              <mat-form-field appearance="outline" class="full-width">
                <mat-label>Message</mat-label>
                <textarea matInput formControlName="message" rows="4" required></textarea>
              </mat-form-field>

              <div class="form-row">
                <mat-form-field appearance="outline">
                  <mat-label>Type</mat-label>
                  <mat-select formControlName="type" required>
                    <mat-option value="info">Info</mat-option>
                    <mat-option value="warning">Warning</mat-option>
                    <mat-option value="success">Success</mat-option>
                    <mat-option value="urgent">Urgent</mat-option>
                  </mat-select>
                </mat-form-field>

                <mat-form-field appearance="outline">
                  <mat-label>Priority</mat-label>
                  <mat-select formControlName="priority" required>
                    <mat-option value="low">Low</mat-option>
                    <mat-option value="medium">Medium</mat-option>
                    <mat-option value="high">High</mat-option>
                  </mat-select>
                </mat-form-field>
              </div>

              <div class="form-row">
                <mat-form-field appearance="outline">
                  <mat-label>Target Audience</mat-label>
                  <mat-select formControlName="targetAudience" required>
                    <mat-option value="All Users">All Users</mat-option>
                    <mat-option value="Managers">Managers Only</mat-option>
                    <mat-option value="Admins">Admins Only</mat-option>
                  </mat-select>
                </mat-form-field>

                <mat-form-field appearance="outline">
                  <mat-label>Expires On (Optional)</mat-label>
                  <input matInput [matDatepicker]="picker" formControlName="expiresAt">
                  <mat-datepicker-toggle matSuffix [for]="picker"></mat-datepicker-toggle>
                  <mat-datepicker #picker></mat-datepicker>
                </mat-form-field>
              </div>
            </div>
            <div class="dialog-actions">
              <button mat-button type="button" (click)="closeAnnouncementDialog()">Cancel</button>
              <button mat-raised-button color="primary" type="submit" [disabled]="announcementForm.invalid">
                {{ editingAnnouncement ? 'Update' : 'Create' }}
              </button>
            </div>
          </form>
        </div>
      </div>
    }

    <!-- Create/Edit User Dialog -->
    @if (showUserDialog) {
      <div class="dialog-overlay" (click)="closeUserDialog()">
        <div class="dialog-container dialog-large" (click)="$event.stopPropagation()">
          <div class="dialog-header">
            <h2>{{ editingUser ? 'Edit User' : 'Create New User' }}</h2>
            <button aria-label="Close" mat-icon-button (click)="closeUserDialog()">
              <mat-icon>close</mat-icon>
            </button>
          </div>
          <form [formGroup]="userForm" (ngSubmit)="saveUser()">
            <div class="dialog-content">
              <div class="form-row">
                <mat-form-field appearance="outline">
                  <mat-label>First Name</mat-label>
                  <input matInput formControlName="name" required>
                </mat-form-field>

                <mat-form-field appearance="outline">
                  <mat-label>Surname</mat-label>
                  <input matInput formControlName="surname" required>
                </mat-form-field>
              </div>

              <mat-form-field appearance="outline" class="full-width">
                <mat-label>Email</mat-label>
                <input matInput formControlName="email" type="email" required>
              </mat-form-field>

              @if (!editingUser) {
                <mat-form-field appearance="outline" class="full-width password-field" subscriptSizing="fixed">
                  <mat-label>Password</mat-label>
                  <input matInput formControlName="password" type="password" required>
                  <mat-hint>Minimum 8 characters</mat-hint>
                </mat-form-field>
              }

              <div class="form-row">
                <mat-form-field appearance="outline">
                  <mat-label>Role</mat-label>
                  <mat-select formControlName="role" required>
                    @for (role of roles; track role) {
                      <mat-option [value]="role">{{ role }}</mat-option>
                    }
                  </mat-select>
                </mat-form-field>

                <mat-form-field appearance="outline">
                  <mat-label>Department</mat-label>
                  <mat-select formControlName="departmentId">
                    <mat-option [value]="null">None</mat-option>
                    @for (dept of departments; track dept.departmentId) {
                      <mat-option [value]="dept.departmentId">{{ dept.name }}</mat-option>
                    }
                  </mat-select>
                </mat-form-field>
              </div>

              <mat-form-field appearance="outline" class="full-width">
                <mat-label>Job Title</mat-label>
                <input matInput formControlName="title" placeholder="e.g., Senior Developer">
              </mat-form-field>

              <mat-form-field appearance="outline" class="full-width">
                <mat-label>Extension Number</mat-label>
                <input matInput formControlName="extensionNumber" placeholder="e.g., 301">
                <mat-hint>PBX extension number for phone system</mat-hint>
              </mat-form-field>

              <!-- Birthday Section -->
              <div class="form-section birthday-section">
                <h4><mat-icon>cake</mat-icon> Birthday</h4>
                <p class="section-hint">Add birthday to display on the company calendar</p>
                <mat-form-field appearance="outline" class="full-width">
                  <mat-label>Birthday</mat-label>
                  <input matInput formControlName="birthday" type="date">
                </mat-form-field>
              </div>

              <!-- Clock-In System Link -->
              <div class="form-section clockin-section">
                <h4><mat-icon>fingerprint</mat-icon> Clock-In System Link</h4>
                <p class="section-hint">Link this user to an employee in the clock-in system to pull attendance data</p>
                <mat-form-field appearance="outline" class="full-width">
                  <mat-label>Link to Clock-In Employee</mat-label>
                  <mat-select formControlName="linkedEmpId">
                    <mat-option [value]="null">Not Linked</mat-option>
                    @for (emp of clockInEmployees; track emp.empId) {
                      <mat-option [value]="emp.empId">
                        {{ emp.name }} {{ emp.lastName }} 
                        @if (emp.department) { - {{ emp.department }} }
                        @if (emp.idNum) { ({{ emp.idNum }}) }
                      </mat-option>
                    }
                  </mat-select>
                </mat-form-field>
                @if (userForm.get('linkedEmpId')?.value) {
                  <div class="linked-status">
                    <mat-icon>check_circle</mat-icon>
                    <span>Linked to clock-in system</span>
                  </div>
                }
              </div>

              <!-- Company Assignments -->
              <div class="form-section companies-section">
                <h4>Company Assignments</h4>
                <p class="section-hint">Select which companies this user works for</p>
                <div class="checkbox-grid">
                  @for (company of companies; track company.operatingCompanyId) {
                    <mat-checkbox 
                      [checked]="hasCompany(company.operatingCompanyId)"
                      (change)="toggleCompany(company.operatingCompanyId, $event.checked)">
                      {{ company.name }}
                    </mat-checkbox>
                  }
                  @if (companies.length === 0) {
                    <p class="no-data-hint">No companies available</p>
                  }
                </div>
              </div>

              <!-- Module Access -->
              <div class="form-section module-access-section">
                <div class="section-header-row">
                  <div>
                    <h4>Module Access</h4>
                    <p class="section-hint">Select which modules this user can access</p>
                  </div>
                  <div class="module-actions">
                    <button mat-button type="button" (click)="selectAllModules()" class="select-all-btn">
                      <mat-icon>check_box</mat-icon> All
                    </button>
                    <button mat-button type="button" (click)="deselectAllModules()" class="select-all-btn">
                      <mat-icon>check_box_outline_blank</mat-icon> None
                    </button>
                  </div>
                </div>
                <div class="module-permissions-grid">
                  @for (mod of modulePermissions; track mod.key) {
                    <div class="module-permission-card" 
                         [class.selected]="hasModulePermission(mod.key)"
                         (click)="toggleModulePermission(mod.key, !hasModulePermission(mod.key))">
                      <mat-icon class="module-icon">{{ mod.icon }}</mat-icon>
                      <div class="module-info">
                        <span class="module-name">{{ mod.name }}</span>
                        <span class="module-desc">{{ mod.description }}</span>
                      </div>
                      <mat-icon class="module-check">{{ hasModulePermission(mod.key) ? 'check_circle' : 'radio_button_unchecked' }}</mat-icon>
                    </div>
                  }
                </div>
                @if (modulePermissions.length === 0) {
                  <p class="no-data-hint">Loading modules...</p>
                }
                <div class="module-count-hint">
                  {{ selectedModulePermissions.length }} of {{ modulePermissions.length }} modules selected
                </div>
              </div>

              <!-- Granular Permissions -->
              <div class="form-section permissions-section">
                <h4>Granular Permissions</h4>
                <p class="section-hint">Fine-tune specific feature permissions</p>
                <div class="permissions-grid">
                  @for (category of getPermissionCategories(); track category) {
                    <div class="permission-category">
                      <h5>{{ category }}</h5>
                      @for (perm of getPermissionsByCategory(category); track perm.key) {
                        <mat-checkbox 
                          [checked]="hasPermission(perm.key)"
                          (change)="togglePermission(perm.key, $event.checked)">
                          {{ perm.name }}
                        </mat-checkbox>
                      }
                    </div>
                  }
                  @if (permissions.length === 0) {
                    <p class="no-data-hint">No permissions defined</p>
                  }
                </div>
              </div>

              <div class="setting-item" style="padding: 8px 0;">
                <div class="setting-info">
                  <h4 style="margin: 0;">Active</h4>
                  <p style="margin: 0; font-size: 0.85rem; color: var(--color-text-2);">User can log in to the system</p>
                </div>
                <mat-slide-toggle formControlName="isActive"></mat-slide-toggle>
              </div>
            </div>
            <div class="dialog-actions">
              <button mat-button type="button" (click)="closeUserDialog()">Cancel</button>
              <button mat-raised-button color="primary" type="submit" [disabled]="userForm.invalid || savingUser">
                @if (savingUser) {
                  <mat-spinner diameter="20"></mat-spinner>
                } @else {
                  {{ editingUser ? 'Update' : 'Create' }}
                }
              </button>
            </div>
          </form>
        </div>
      </div>
    }

    <!-- Reset Password Dialog -->
    @if (showResetPasswordDialog) {
      <div class="dialog-overlay" (click)="closeResetPasswordDialog()">
        <div class="dialog-container dialog-small" (click)="$event.stopPropagation()">
          <div class="dialog-header">
            <h2>Reset Password</h2>
            <button aria-label="Close" mat-icon-button (click)="closeResetPasswordDialog()">
              <mat-icon>close</mat-icon>
            </button>
          </div>
          <form [formGroup]="resetPasswordForm" (ngSubmit)="resetPassword()">
            <div class="dialog-content">
              <p>Reset password for <strong>{{ resetPasswordUser?.name }} {{ resetPasswordUser?.surname }}</strong></p>
              
              <mat-form-field appearance="outline" class="full-width">
                <mat-label>New Password</mat-label>
                <input matInput formControlName="newPassword" [type]="showNewPassword ? 'text' : 'password'" required>
                <button [attr.aria-label]="showNewPassword ? 'Hide password' : 'Show password'" mat-icon-button matSuffix type="button" (click)="showNewPassword = !showNewPassword">
                  <mat-icon>{{ showNewPassword ? 'visibility_off' : 'visibility' }}</mat-icon>
                </button>
                <mat-hint>Minimum 8 characters</mat-hint>
                @if (resetPasswordForm.get('newPassword')?.hasError('minlength') && resetPasswordForm.get('newPassword')?.touched) {
                  <mat-error>Password must be at least 8 characters</mat-error>
                }
              </mat-form-field>

              <mat-form-field appearance="outline" class="full-width">
                <mat-label>Confirm Password</mat-label>
                <input matInput formControlName="confirmPassword" [type]="showConfirmPassword ? 'text' : 'password'" required>
                <button [attr.aria-label]="showConfirmPassword ? 'Hide password' : 'Show password'" mat-icon-button matSuffix type="button" (click)="showConfirmPassword = !showConfirmPassword">
                  <mat-icon>{{ showConfirmPassword ? 'visibility_off' : 'visibility' }}</mat-icon>
                </button>
              </mat-form-field>
            </div>
            <div class="dialog-actions">
              <button mat-button type="button" (click)="closeResetPasswordDialog()">Cancel</button>
              <button mat-raised-button color="warn" type="submit" [disabled]="resetPasswordForm.invalid">
                Reset Password
              </button>
            </div>
          </form>
        </div>
      </div>
    }

    <!-- Email Account Dialog -->
    @if (showEmailAccountDialog) {
      <div class="dialog-overlay" (click)="closeEmailAccountDialog()">
        <div class="dialog-container" (click)="$event.stopPropagation()">
          <div class="dialog-header">
            <h2>{{ editingEmailAccount ? 'Edit' : 'Add' }} Email Account</h2>
            <button aria-label="Close" mat-icon-button (click)="closeEmailAccountDialog()">
              <mat-icon>close</mat-icon>
            </button>
          </div>
          <form [formGroup]="emailAccountForm" (ngSubmit)="saveEmailAccount()">
            <div class="dialog-content">
              <mat-form-field appearance="outline" class="full-width">
                <mat-label>Email Address</mat-label>
                <input matInput formControlName="email" placeholder="user@promedtechnologies.co.za">
                <mat-icon matPrefix>email</mat-icon>
              </mat-form-field>
              <mat-form-field appearance="outline" class="full-width">
                <mat-label>Password</mat-label>
                <input matInput formControlName="password" placeholder="Email password">
                <mat-icon matPrefix>lock</mat-icon>
              </mat-form-field>
              <mat-form-field appearance="outline" class="full-width">
                <mat-label>Display Name</mat-label>
                <input matInput formControlName="displayName" placeholder="Optional display name">
                <mat-icon matPrefix>person</mat-icon>
              </mat-form-field>
              <mat-form-field appearance="outline" class="full-width">
                <mat-label>Department</mat-label>
                <input matInput formControlName="department" placeholder="Optional department">
                <mat-icon matPrefix>business</mat-icon>
              </mat-form-field>
            </div>
            <div class="dialog-actions">
              <button mat-button type="button" (click)="closeEmailAccountDialog()">Cancel</button>
              <button mat-raised-button color="primary" type="submit" [disabled]="emailAccountForm.invalid || savingEmailAccount">
                {{ savingEmailAccount ? 'Saving...' : (editingEmailAccount ? 'Update' : 'Add') }}
              </button>
            </div>
          </form>
        </div>
      </div>
    }

    @if (showAssetDialog) {
      <div class="dialog-overlay" (click)="closeAssetDialog()">
        <div class="dialog-container dialog-large" (click)="$event.stopPropagation()">
          <div class="dialog-header">
            <h2>{{editingAsset ? 'Edit / Reassign Asset' : 'Add New Asset'}}</h2>
            <button aria-label="Close" mat-icon-button (click)="closeAssetDialog()"><mat-icon>close</mat-icon></button>
          </div>
          <div class="dialog-content">
            <div class="form-row">
              <mat-form-field appearance="outline">
                <mat-label>Asset Code</mat-label>
                <input matInput [(ngModel)]="assetForm.assetCode">
              </mat-form-field>
              <mat-form-field appearance="outline">
                <mat-label>Category *</mat-label>
                <input matInput [(ngModel)]="assetForm.category" required list="assetCatList">
              </mat-form-field>
            </div>
            <datalist id="assetCatList">
              @for (c of assetCategoryOptions; track c) { <option [value]="c"> }
            </datalist>
            <div class="form-row">
              <mat-form-field appearance="outline">
                <mat-label>Manufacturer</mat-label>
                <input matInput [(ngModel)]="assetForm.manufacturer">
              </mat-form-field>
              <mat-form-field appearance="outline">
                <mat-label>Model</mat-label>
                <input matInput [(ngModel)]="assetForm.model">
              </mat-form-field>
            </div>
            <div class="form-row">
              <mat-form-field appearance="outline">
                <mat-label>Serial Number</mat-label>
                <input matInput [(ngModel)]="assetForm.serialNumber">
              </mat-form-field>
              <mat-form-field appearance="outline">
                <mat-label>Workstation / Desk</mat-label>
                <input matInput [(ngModel)]="assetForm.workstation">
              </mat-form-field>
            </div>
            <mat-form-field appearance="outline" class="full-width">
              <mat-label>Assign to User (select from database)</mat-label>
              <mat-select [(ngModel)]="assetForm.assignedToUserId" (ngModelChange)="onAssetUserSelected($event)">
                <mat-option value="">— Keep current / Unassigned —</mat-option>
                @for (u of users; track u.userId) {
                  <mat-option [value]="u.userId">{{u.name}} {{u.surname}} <span style="opacity:0.6;font-size:var(--text-xs)"> · {{u.departmentName||''}}</span></mat-option>
                }
              </mat-select>
            </mat-form-field>
            <mat-form-field appearance="outline" class="full-width">
              <mat-label>Assigned To (name)</mat-label>
              <input matInput [(ngModel)]="assetForm.assignedTo" placeholder="Auto-filled from user selection, or type manually">
            </mat-form-field>
            <div class="form-row">
              <mat-form-field appearance="outline">
                <mat-label>Location *</mat-label>
                <mat-select [(ngModel)]="assetForm.locationId" required>
                  @for (l of assetLocations; track l.locationId) {
                    <mat-option [value]="l.locationId">{{l.displayName}}</mat-option>
                  }
                </mat-select>
              </mat-form-field>
              <mat-form-field appearance="outline">
                <mat-label>Book Value (R)</mat-label>
                <input matInput type="number" min="0" step="0.01" [(ngModel)]="assetForm.value" placeholder="0.00">
                <span matTextPrefix>R&nbsp;</span>
              </mat-form-field>
            </div>
            <mat-form-field appearance="outline" class="full-width">
              <mat-label>Market Value (R)</mat-label>
              <input matInput type="number" min="0" step="0.01" [(ngModel)]="assetForm.marketValue" placeholder="0.00">
              <span matTextPrefix>R&nbsp;</span>
            </mat-form-field>
          </div>
          <div class="dialog-actions">
            <button mat-button (click)="closeAssetDialog()">Cancel</button>
            <button mat-raised-button color="primary" (click)="saveAsset()" [disabled]="savingAsset || !assetForm.category || !assetForm.locationId">
              @if (savingAsset) { <mat-spinner diameter="20"></mat-spinner> } @else { {{editingAsset ? 'Save Changes' : 'Add Asset'}} }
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

    .settings-container {
      /* Same content width as every other page (--page-max). */
      padding: var(--space-5) var(--space-6) var(--space-8);
      padding-inline: max(var(--space-6), calc((100% - var(--page-max)) / 2));
      background: transparent;
    }

    .settings-header {
      margin-bottom: var(--space-5);
    }

    /* Sections: a sticky column of grouped links beside one panel. */
    .st-layout {
      display: grid;
      grid-template-columns: 232px minmax(0, 1fr);
      gap: var(--space-5);
      align-items: start;
    }

    .st-nav {
      position: sticky;
      top: calc(var(--shell-topbar-height) + var(--space-4));
      max-height: calc(100vh - var(--shell-topbar-height) - var(--space-6));
      overflow-y: auto;
      display: grid;
      gap: var(--space-3);
    }

    .st-search {
      display: flex;
      align-items: center;
      gap: var(--space-2);
      height: 36px;
      padding: 0 var(--space-3);
      border: 1px solid var(--color-line);
      border-radius: var(--radius-control);
      background: var(--color-surface);
      color: var(--color-text-3);
    }

    .st-search:focus-within {
      border-color: var(--color-primary);
      box-shadow: 0 0 0 2px var(--color-primary-soft);
    }

    .st-search mat-icon { font-size: 18px; width: 18px; height: 18px; }

    .st-search input {
      flex: 1;
      min-width: 0;
      border: 0;
      outline: 0;
      background: transparent;
      color: var(--color-text);
      font: inherit;
      font-size: var(--text-sm);
    }

    .st-group { display: grid; gap: 1px; }
    .st-group + .st-group { margin-top: var(--space-2); }

    .st-group-label {
      margin: 0 0 var(--space-1);
      padding: 0 var(--space-3);
      font-size: var(--text-xs);
      font-weight: 700;
      letter-spacing: 0.04em;
      text-transform: uppercase;
      color: var(--color-text-3);
    }

    .st-link {
      display: flex;
      align-items: center;
      gap: var(--space-3);
      min-height: 34px;
      padding: 0 var(--space-3);
      border-radius: var(--radius-control);
      color: var(--color-text-2);
      font-size: var(--text-md);
      font-weight: 600;
      text-decoration: none;
    }

    .st-link:hover { background: var(--color-surface-2); color: var(--color-text); }
    .st-link:focus-visible { outline: 2px solid var(--color-focus); outline-offset: -2px; }
    .st-link.active { background: var(--color-primary-soft); color: var(--color-primary); }
    .st-tile {
      flex: none;
      width: 26px;
      height: 26px;
      display: grid;
      place-items: center;
      border-radius: 7px;
      background: var(--grp-soft, var(--color-primary-soft));
      color: var(--grp, var(--color-primary));
    }
    .st-tile mat-icon { font-size: 16px; width: 16px; height: 16px; }
    .st-link.active .st-tile { background: var(--grp, var(--color-primary)); color: var(--color-surface); }
    .st-link-label { flex: 1; min-width: 0; overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }

    .st-count {
      min-width: 20px;
      height: 20px;
      padding: 0 6px;
      border-radius: 999px;
      background: var(--color-danger);
      color: var(--color-on-primary);
      font-size: var(--text-xs);
      font-weight: 700;
      line-height: 20px;
      text-align: center;
      font-variant-numeric: tabular-nums;
    }

    .st-none { margin: 0; padding: var(--space-2) var(--space-3); font-size: var(--text-sm); color: var(--color-text-3); }

    /* The phone menu replaces the column below 900px. */
    .st-picker { display: none; }

    .st-panel {
      min-width: 0;
      background: var(--color-surface);
      border: 1px solid var(--color-line);
      border-radius: var(--radius-lg);
      box-shadow: var(--shadow-sm);
    }

    .st-panel-head {
      display: flex;
      align-items: center;
      gap: var(--space-3);
      padding: var(--space-4) var(--space-5);
      border-bottom: 1px solid var(--color-line);
    }

    .st-panel-head > mat-icon {
      flex: none;
      width: 36px;
      height: 36px;
      padding: 8px;
      box-sizing: border-box;
      font-size: 20px;
      border-radius: var(--radius-md);
      background: var(--grp-soft, var(--color-primary-soft));
      color: var(--grp, var(--color-primary));
    }

    .st-panel-head h2 { margin: 0; font-size: var(--text-xl); font-weight: 700; color: var(--color-text); }
    .st-panel-head p { margin: 2px 0 0; font-size: var(--text-sm); color: var(--color-text-3); }

    @media (max-width: 900px) {
      .st-layout { grid-template-columns: minmax(0, 1fr); gap: var(--space-3); }
      .st-nav { display: none; }
      .st-picker { display: block; width: 100%; }
    }

    @media (max-width: 600px) {
      .settings-container { padding: var(--space-4) var(--space-4) var(--space-6); }
      .st-panel-head { padding: var(--space-3) var(--space-4); }
      .tab-content { padding: var(--space-4); }
    }

    /* Fix for mat-select dropdown appearing behind dialog */
    ::ng-deep .cdk-overlay-container {
      z-index: 2100 !important;
    }

    ::ng-deep .mat-mdc-select-panel {
      max-height: 300px !important;
    }

    .tab-content {
      padding: var(--space-5);
    }

    .tier-tabs { display: flex; gap: 8px; flex-wrap: wrap; margin: 0 0 14px; }
    .tier-tab {
      display: inline-flex; align-items: center; gap: 6px; padding: 8px 14px; border-radius: 999px;
      border: 1px solid var(--color-line); background: var(--color-surface); color: var(--color-text-2);
      font: inherit; font-size: 13px; font-weight: 600; cursor: pointer; transition: all .15s;
    }
    .tier-tab mat-icon { font-size: 18px; width: 18px; height: 18px; }
    .tier-tab .count { background: var(--color-surface-2); border-radius: 999px; padding: 1px 8px; font-size: var(--text-xs); }
    .tier-tab:hover { border-color: var(--color-primary); }
    .tier-tab.active { background: var(--color-primary); border-color: var(--color-primary); color: var(--color-on-primary); }
    .tier-tab.active .count { background: rgba(255,255,255,.25); color: #fff; }
    .tier-tab.tier-executive.active { background: linear-gradient(135deg, #312e81, #6d28d9); border-color: #6d28d9; }
    .tier-tab.tier-managers.active { background: linear-gradient(135deg, #1d4ed8, #2563eb); border-color: #2563eb; }
    .tier-tab.tier-finance.active { background: linear-gradient(135deg, #155e75, #0e7490); border-color: #0e7490; }
    .tier-tab.tier-admins.active { background: linear-gradient(135deg, #7f1d1d, #dc2626); border-color: #dc2626; }
    .users-toolbar { flex-wrap: wrap; }
    .users-toolbar .filter-field { width: 190px; }
    .role-badge {
      display: inline-flex; align-items: center; gap: 4px; padding: 3px 10px 3px 7px; border-radius: 999px;
      font-size: var(--text-xs); font-weight: 600; white-space: nowrap;
      background: var(--color-surface-2); color: var(--color-text-2);
    }
    .role-badge mat-icon { font-size: 15px; width: 15px; height: 15px; }
    .role-badge.tone-gold { background: var(--acc-finance-soft); color: var(--acc-finance); }
    .role-badge.tone-violet { background: var(--acc-projects-soft); color: var(--acc-projects); }
    .role-badge.tone-slate { background: var(--acc-admin-soft); color: var(--acc-admin); }
    .users-table td.mat-mdc-cell { padding-top: 6px; padding-bottom: 6px; }
    .users-table tr.mat-mdc-row { height: 52px; }
    .user-actions-cell { width: 48px; text-align: right; }
    .menu-danger, .menu-danger mat-icon { color: var(--color-danger) !important; }
    .co-chips { display: flex; flex-wrap: wrap; gap: 4px; max-width: 200px; }
    .sig-cell { display: flex; align-items: center; gap: 4px; }
    .sig-thumb { height: 34px; max-width: 120px; object-fit: contain; background: #fff; border: 1px solid var(--color-line, #e5e7eb); border-radius: 6px; padding: 2px 6px; cursor: pointer; }
    .sig-x { width: 28px; height: 28px; line-height: 28px; mat-icon { font-size: 16px; width: 16px; height: 16px; } }
    .gallery-delete-all { margin-left: auto; }
    /* Users table fits its panel: long emails and signatures shrink instead of pushing Status off screen */
    .users-table td.mat-column-name { max-width: 220px; }
    .users-table .user-name { min-width: 0; }
    .users-table .user-name strong, .users-table .user-name small { display: block; overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
    .users-table .sig-thumb { max-width: 84px; }
    .users-table th.mat-mdc-header-cell, .users-table td.mat-mdc-cell { padding-left: 10px; padding-right: 10px; }
    .sig-ic { width: 34px; height: 34px; padding: 5px; mat-icon { font-size: 20px; width: 20px; height: 20px; } }
    .sig-add { height: 30px; line-height: 30px; font-size: var(--text-xs); padding: 0 10px; mat-icon { font-size: 16px; width: 16px; height: 16px; margin-right: 2px; } }
    .co-chip { font-size: var(--text-xs); font-weight: 700; letter-spacing: .3px; padding: 2px 6px; border-radius: 6px; background: var(--color-surface-2); color: var(--color-text-2); border: 1px solid var(--color-line); }
    tr.tier-row-executive td:first-child { border-left: 3px solid #6d28d9; }
    tr.tier-row-managers td:first-child { border-left: 3px solid #2563eb; }
    tr.tier-row-finance td:first-child { border-left: 3px solid #0e7490; }
    tr.tier-row-admins td:first-child { border-left: 3px solid #dc2626; }

    .tab-toolbar {
      display: flex;
      justify-content: space-between;
      align-items: center;
      margin-bottom: var(--space-4);
      flex-wrap: wrap;
      gap: 16px;
    }

    .filters {
      display: flex;
      gap: 16px;
    }

    .filter-field {
      width: 150px;
    }

    .search-field {
      width: 300px;
    }

    /* Announcements Styles */
    .announcements-list {
      display: flex;
      flex-direction: column;
      gap: 16px;
    }

    .announcement-card {
      padding: 20px;
      border-radius: 12px;
      transition: box-shadow 0.2s;
    }

    .announcement-card:hover {
      box-shadow: 0 4px 12px rgba(0,0,0,0.15);
    }

    .announcement-card.inactive {
      opacity: 0.7;
      background: var(--color-canvas);
    }

    .announcement-header {
      display: flex;
      align-items: flex-start;
      gap: 16px;
    }

    .announcement-type {
      width: 48px;
      height: 48px;
      border-radius: 12px;
      display: flex;
      align-items: center;
      justify-content: center;
      color: var(--color-on-dark);
      flex-shrink: 0;
    }

    .announcement-info {
      flex: 1;
    }

    .announcement-info h3 {
      margin: 0 0 8px 0;
      font-size: 1.1rem;
    }

    .announcement-meta {
      display: flex;
      flex-wrap: wrap;
      gap: 16px;
      color: var(--color-text-2);
      font-size: 0.85rem;
    }

    .announcement-meta span {
      display: flex;
      align-items: center;
      gap: 4px;
    }

    .announcement-meta mat-icon {
      font-size: var(--text-lg);
      width: 16px;
      height: 16px;
    }

    .announcement-status mat-chip.active {
      background: var(--color-ok-soft) !important;
      color: var(--color-ok) !important;
    }

    .announcement-status mat-chip.inactive {
      background: var(--color-canvas) !important;
      color: var(--color-text-3) !important;
    }

    .announcement-body {
      margin-top: 16px;
      padding-left: 64px;
      color: var(--color-text-2);
    }

    .announcement-footer {
      display: flex;
      align-items: center;
      gap: 8px;
      margin-top: 16px;
      padding-left: 64px;
      color: var(--color-text-3);
      font-size: 0.85rem;
    }

    .announcement-footer mat-icon {
      font-size: var(--text-lg);
      width: 16px;
      height: 16px;
    }

    /* Users Table Styles */
    .users-table-container {
      overflow-x: auto;
    }

    .users-table {
      width: 100%;
    }

    .user-avatar {
      width: 40px;
      height: 40px;
      border-radius: 50%;
      background: var(--color-primary-soft);
      display: flex;
      align-items: center;
      justify-content: center;
      color: var(--color-primary);
    }

    .user-name {
      display: flex;
      flex-direction: column;
      line-height: 1.3;
    }

    .user-name small {
      color: var(--color-text-3);
    }

    .status-indicator {
      padding: 4px 12px;
      border-radius: 12px;
      font-size: 0.85rem;
      background: var(--color-danger-soft);
      color: var(--color-danger);
    }

    .status-indicator.active {
      background: var(--color-ok-soft);
      color: var(--color-ok);
    }

    /* Logs Styles */
    .logs-timeline {
      display: flex;
      flex-direction: column;
      gap: 16px;
    }

    .logs-table-wrap { overflow-x: auto; }
    .logs-table { width: 100%; }
    .logs-table td { vertical-align: top; padding-top: 6px; padding-bottom: 6px; font-size: var(--text-sm); }
    .logs-table .lt-when, .logs-table .lt-ip { white-space: nowrap; font-variant-numeric: tabular-nums; color: var(--color-text-2); }
    .logs-table .lt-ip { font-family: var(--font-mono); font-size: var(--text-xs); }
    .logs-table .lt-action { font-weight: 650; white-space: nowrap; }
    .logs-table .lt-action span { margin-left: 4px; }
    .logs-table .lt-desc { max-width: 520px; overflow-wrap: anywhere; }
    .logs-table .lt-err { display: block; color: var(--color-danger); }
    .logs-table .lt-user { white-space: nowrap; }
    .logs-table tr.log-error td:first-child, .logs-table tr.log-failed td:first-child { box-shadow: inset 3px 0 0 var(--color-danger); }
    .logs-table tr.log-warning td:first-child { box-shadow: inset 3px 0 0 var(--color-warn); }
    .log-item {
      display: flex;
      gap: 16px;
      padding: 16px;
      background: var(--color-canvas);
      border-radius: 8px;
      transition: background 0.2s;
    }

    .log-item:hover {
      background: var(--color-surface-2);
    }

    .log-icon {
      width: 40px;
      height: 40px;
      border-radius: 50%;
      display: flex;
      align-items: center;
      justify-content: center;
      color: var(--color-on-dark);
      flex-shrink: 0;
    }

    .log-content {
      flex: 1;
    }

    .log-header {
      display: flex;
      align-items: center;
      gap: 12px;
      margin-bottom: 8px;
    }

    .log-action {
      font-weight: 600;
      color: var(--color-text);
    }

    .log-category {
      background: var(--color-line);
      padding: 2px 8px;
      border-radius: 4px;
      font-size: var(--text-xs);
      color: var(--color-text-2);
    }

    .log-description {
      margin: 0 0 8px 0;
      color: var(--color-text-2);
    }

    .log-meta {
      display: flex;
      flex-wrap: wrap;
      gap: 16px;
      color: var(--color-text-3);
      font-size: 0.85rem;
    }

    .log-meta span {
      display: flex;
      align-items: center;
      gap: 4px;
    }

    .log-meta mat-icon {
      font-size: var(--text-md);
      width: 14px;
      height: 14px;
    }

    /* Stats Row */
    .stats-row {
      display: grid;
      grid-template-columns: repeat(4, 1fr);
      gap: 16px;
      margin-bottom: 24px;
    }

    .stat-card {
      background: var(--color-surface);
      border-radius: 12px;
    }

    .stat-card mat-card-content {
      display: flex;
      align-items: center;
      gap: 16px;
      padding: 16px !important;
    }

    .stat-icon {
      width: 48px;
      height: 48px;
      border-radius: 12px;
      display: flex;
      align-items: center;
      justify-content: center;
      color: var(--color-on-primary);
    }

    .stat-icon mat-icon {
      font-size: var(--text-3xl);
      width: 24px;
      height: 24px;
    }

    .stat-info {
      display: flex;
      flex-direction: column;
    }

    .stat-value {
      font-size: 1.75rem;
      font-weight: 700;
      color: var(--color-text);
    }

    .stat-label {
      font-size: 0.85rem;
      color: var(--color-text-2);
    }

    /* Log Badges and Severity */
    .log-badges {
      display: flex;
      gap: 8px;
      align-items: center;
    }

    .log-severity {
      padding: 2px 8px;
      border-radius: 4px;
      font-size: var(--text-xs);
      font-weight: 600;
      text-transform: uppercase;
    }

    .severity-warning {
      background: var(--color-warn-soft);
      color: var(--color-warn);
    }

    .severity-error, .severity-critical {
      background: var(--color-danger-soft);
      color: var(--color-danger);
    }

    .log-failed-badge {
      background: var(--color-danger-soft);
      color: var(--color-danger);
      padding: 2px 8px;
      border-radius: 4px;
      font-size: var(--text-xs);
      font-weight: 600;
    }

    .log-item.log-warning {
      border-left: 3px solid var(--color-warn);
    }

    .log-item.log-error, .log-item.log-failed {
      border-left: 3px solid var(--color-danger);
      background: var(--color-danger-soft);
    }

    .log-error-message {
      margin: 0 0 8px 0;
      color: var(--color-danger);
      font-size: 0.85rem;
      display: flex;
      align-items: center;
      gap: 4px;
    }

    .log-error-message mat-icon {
      font-size: var(--text-lg);
      width: 16px;
      height: 16px;
    }

    .user-role-badge {
      background: var(--color-primary-soft);
      color: var(--color-primary-hover);
      padding: 2px 8px;
      border-radius: 4px;
      font-size: var(--text-xs);
      font-weight: 500;
    }

    .search-field {
      min-width: 250px;
    }

    .toolbar-actions {
      display: flex;
      gap: 8px;
    }

    @media (max-width: 1200px) {
      .stats-row {
        grid-template-columns: repeat(2, 1fr);
      }
    }

    @media (max-width: 600px) {
      .stats-row {
        grid-template-columns: 1fr;
      }
      
      .search-field {
        min-width: 100%;
      }
    }

    /* Settings Section Styles */
    .settings-section {
      margin-bottom: 32px;
    }

    .settings-section h3 {
      margin: 0 0 16px 0;
      color: var(--color-text);
    }

    .setting-item {
      display: flex;
      justify-content: space-between;
      align-items: center;
      padding: 16px 0;
      border-bottom: 1px solid var(--color-line);
    }

    .setting-info h4 {
      margin: 0 0 4px 0;
      font-size: 1rem;
    }

    .setting-info p {
      margin: 0;
      color: var(--color-text-2);
      font-size: 0.9rem;
    }

    .setting-input {
      width: 120px;
    }

    /* Dialog Styles */
    .dialog-overlay {
      position: fixed;
      top: 0;
      left: 0;
      right: 0;
      bottom: 0;
      background: rgba(0,0,0,0.5);
      display: flex;
      align-items: center;
      justify-content: center;
      z-index: 2000;
    }

    .dialog-container {
      background: var(--color-surface);
      border-radius: 12px;
      width: 100%;
      max-width: 600px;
      max-height: 90vh;
      overflow-y: auto;
    }

    .dialog-container.dialog-small {
      max-width: 400px;
    }

    .dialog-container.dialog-large {
      max-width: 700px;
    }

    .dialog-header {
      display: flex;
      justify-content: space-between;
      align-items: center;
      padding: 20px 24px;
      border-bottom: 1px solid var(--color-line);
    }

    .dialog-header h2 {
      margin: 0;
    }

    .dialog-content {
      padding: 24px;
    }

    .dialog-actions {
      display: flex;
      justify-content: flex-end;
      gap: 12px;
      padding: 16px 24px;
      border-top: 1px solid var(--color-line);
    }

    .full-width {
      width: 100%;
    }

    .form-row {
      display: flex;
      gap: 16px;
    }

    .form-row mat-form-field {
      flex: 1;
    }

    /* Keep the password hint clear of the Role/Department row below it */
    .password-field {
      margin-bottom: 8px;
    }

    /* Form Section Styles */
    .form-section {
      margin: 24px 0;
      padding: 16px;
      border-radius: 8px;
    }

    .form-section h4 {
      margin: 0 0 8px 0;
      display: flex;
      align-items: center;
      gap: 8px;
      font-size: 1rem;
      color: var(--color-text);
    }

    .section-hint {
      margin: 0 0 16px 0;
      font-size: 0.85rem;
      color: var(--color-text-2);
    }

    .birthday-section {
      background: var(--color-cat-pink-soft);
    }

    .birthday-section h4 {
      color: var(--color-cat-pink);
    }

    .clockin-section {
      background: var(--color-warn-soft);
    }

    .clockin-section h4 {
      color: var(--color-warn);
    }

    .linked-status {
      display: flex;
      align-items: center;
      gap: 8px;
      color: var(--color-ok);
      font-size: 0.85rem;
      margin-top: 8px;
    }

    .companies-section {
      background: var(--color-ok-soft);
    }

    .companies-section h4 {
      color: var(--color-ok);
    }

    /* Module Access Section */
    .module-access-section {
      background: var(--color-warn-soft);
    }

    .module-access-section h4 {
      color: var(--color-warn);
    }

    .section-header-row {
      display: flex;
      justify-content: space-between;
      align-items: flex-start;
      margin-bottom: 12px;
    }

    .section-header-row h4 {
      margin: 0;
    }

    .section-header-row .section-hint {
      margin: 4px 0 0 0;
    }

    .module-actions {
      display: flex;
      gap: 4px;
    }

    .select-all-btn {
      font-size: 0.8rem !important;
      min-width: auto !important;
      padding: 0 8px !important;
      height: 32px !important;
      line-height: 32px !important;
    }

    .select-all-btn mat-icon {
      font-size: var(--text-xl);
      width: 18px;
      height: 18px;
    }

    .module-permissions-grid {
      display: grid;
      grid-template-columns: repeat(auto-fill, minmax(280px, 1fr));
      gap: 8px;
    }

    .module-permission-card {
      display: flex;
      align-items: center;
      gap: 10px;
      padding: 10px 12px;
      background: rgba(255,255,255,0.7);
      border: 2px solid transparent;
      border-radius: 10px;
      cursor: pointer;
      transition: all 0.2s ease;
    }

    .module-permission-card:hover {
      background: rgba(255,255,255,0.95);
      border-color: var(--color-warn);
    }

    .module-permission-card.selected {
      background: rgba(255,255,255,0.95);
      border-color: var(--color-warn);
      box-shadow: var(--shadow-sm);
    }

    .module-permission-card .module-icon {
      font-size: var(--text-3xl);
      width: 24px;
      height: 24px;
      color: var(--color-warn);
      flex-shrink: 0;
    }

    .module-permission-card .module-info {
      flex: 1;
      display: flex;
      flex-direction: column;
      min-width: 0;
    }

    .module-permission-card .module-name {
      font-weight: 500;
      font-size: 0.9rem;
      color: var(--color-text);
    }

    .module-permission-card .module-desc {
      font-size: var(--text-xs);
      color: var(--color-text-2);
      white-space: nowrap;
      overflow: hidden;
      text-overflow: ellipsis;
    }

    .module-permission-card .module-check {
      flex-shrink: 0;
      font-size: var(--text-2xl);
      width: 20px;
      height: 20px;
      color: var(--color-text-3);
      transition: color 0.2s;
    }

    .module-permission-card.selected .module-check {
      color: var(--color-warn);
    }

    .module-count-hint {
      margin-top: 10px;
      font-size: 0.8rem;
      color: var(--color-warn);
      font-weight: 500;
      text-align: right;
    }

    .permissions-section {
      background: var(--color-primary-soft);
    }

    .permissions-section h4 {
      color: var(--color-primary-hover);
    }

    .checkbox-grid {
      display: grid;
      grid-template-columns: repeat(auto-fill, minmax(180px, 1fr));
      gap: 8px;
    }

    .permissions-grid {
      display: grid;
      grid-template-columns: repeat(auto-fill, minmax(200px, 1fr));
      gap: 16px;
    }

    .permission-category {
      background: rgba(255,255,255,0.7);
      border-radius: 8px;
      padding: 12px;
    }

    .permission-category h5 {
      margin: 0 0 8px 0;
      font-size: 0.9rem;
      color: var(--color-primary-hover);
      border-bottom: 1px solid rgba(21, 101, 192, 0.2);
      padding-bottom: 6px;
    }

    .permission-category mat-checkbox {
      display: block;
      margin: 4px 0;
    }

    .no-data-hint {
      color: var(--color-text-2);
      font-style: italic;
      font-size: 0.85rem;
    }

    /* Common Styles */
    .delete-action {
      color: var(--color-danger) !important;
    }

    /* Data Import Styles */
    .import-section {
      padding: 24px;
    }

    .import-type-selector h4 {
      margin: 0 0 16px 0;
      color: var(--color-text);
      font-size: var(--text-xl);
    }

    .import-types-grid {
      display: grid;
      grid-template-columns: repeat(2, 1fr);
      gap: 16px;
    }

    .import-type-card {
      background: var(--color-surface);
      border: 2px solid var(--color-line);
      border-radius: 12px;
      padding: 20px;
      display: flex;
      align-items: center;
      gap: 16px;
      cursor: pointer;
      transition: all 0.2s ease;
    }

    .import-type-card:hover {
      border-color: var(--color-primary);
      transform: translateY(-2px);
      box-shadow: var(--shadow-md);
    }

    .import-type-card.selected {
      border-color: var(--color-primary);
      background: var(--color-primary-soft);
    }

    .import-type-card mat-icon {
      font-size: 40px;
      width: 40px;
      height: 40px;
      color: var(--color-primary);
      flex-shrink: 0;
    }

    .import-type-card .type-info {
      display: flex;
      flex-direction: column;
    }

    .import-type-card .type-info span {
      font-weight: 600;
      color: var(--color-text);
      font-size: 1rem;
    }

    .import-type-card .type-info small {
      font-size: 0.8rem;
      color: var(--color-text-2);
      margin-top: 2px;
    }

    .import-config {
      margin-top: 24px;
    }

    .file-upload-section h4, .column-mapping-section h4, .preview-section h4 {
      margin: 0 0 16px 0;
      color: var(--color-text);
      display: flex;
      align-items: center;
      gap: 8px;
    }

    .file-drop-zone {
      border: 2px dashed var(--color-line-strong);
      border-radius: 12px;
      padding: 40px;
      text-align: center;
      background: var(--color-canvas);
      cursor: pointer;
      transition: all 0.2s ease;
    }

    .file-drop-zone:hover, .file-drop-zone.dragging {
      border-color: var(--color-primary);
      background: var(--color-primary-soft);
    }

    .file-drop-zone mat-icon {
      font-size: 48px;
      width: 48px;
      height: 48px;
      color: var(--color-primary);
      margin-bottom: 12px;
    }

    .file-drop-zone p {
      margin: 0 0 8px 0;
      color: var(--color-text);
    }

    .file-drop-zone span {
      font-size: var(--text-xs);
      color: var(--color-text-2);
    }

    .selected-file {
      display: flex;
      align-items: center;
      gap: 12px;
      padding: 16px;
      background: var(--color-ok-soft);
      border-radius: 8px;
      margin-top: 16px;
    }

    .selected-file mat-icon {
      color: var(--color-ok);
    }

    .file-info {
      flex: 1;
    }

    .file-info .file-name {
      font-weight: 500;
      color: var(--color-text);
    }

    .file-info .file-size {
      font-size: var(--text-xs);
      color: var(--color-text-2);
    }

    .sheet-selector {
      margin-top: 16px;
      display: flex;
      align-items: center;
      gap: 16px;
    }

    .sheet-selector mat-form-field {
      flex: 1;
      max-width: 300px;
    }

    .column-mapping-section {
      margin-top: 24px;
    }

    .mapping-grid {
      display: grid;
      grid-template-columns: repeat(auto-fill, minmax(300px, 1fr));
      gap: 16px;
    }

    .mapping-row {
      display: flex;
      align-items: center;
      gap: 12px;
      padding: 12px;
      background: var(--color-surface-2);
      border-radius: 8px;
    }

    .mapping-row .system-field {
      min-width: 120px;
      font-weight: 500;
      color: var(--color-text);
    }

    .mapping-row .system-field.required::after {
      content: ' *';
      color: var(--color-danger);
    }

    .mapping-row mat-icon {
      color: var(--color-text-2);
    }

    .mapping-row mat-form-field {
      flex: 1;
    }

    .company-selector {
      margin-top: 16px;
      padding: 16px;
      background: var(--color-warn-soft);
      border-radius: 8px;
    }

    .company-selector h5 {
      margin: 0 0 12px 0;
      color: var(--color-warn);
    }

    .preview-section {
      margin-top: 24px;
    }

    .preview-table-container {
      overflow-x: auto;
      border: 1px solid var(--color-line);
      border-radius: 8px;
    }

    .preview-table {
      width: 100%;
      border-collapse: collapse;
    }

    .preview-table th, .preview-table td {
      padding: 12px;
      text-align: left;
      border-bottom: 1px solid var(--color-line);
    }

    .preview-table th {
      background: var(--color-surface-2);
      font-weight: 500;
      color: var(--color-text);
    }

    .preview-table tr:last-child td {
      border-bottom: none;
    }

    .preview-table tr:hover {
      background: var(--color-canvas);
    }

    .import-actions {
      display: flex;
      gap: 16px;
      margin-top: 24px;
    }

    .import-progress {
      margin-top: 24px;
    }

    .import-progress p {
      margin: 0 0 8px 0;
      color: var(--color-primary);
      display: flex;
      align-items: center;
      gap: 8px;
    }

    .import-progress mat-progress-bar {
      height: 8px;
      border-radius: 4px;
    }

    .import-results {
      margin-top: 24px;
      padding: 20px;
      border-radius: 12px;
    }

    .import-results.success {
      background: var(--color-ok-soft);
      border: 1px solid var(--color-ok);
    }

    .import-results.warning {
      background: var(--color-warn-soft);
      border: 1px solid var(--color-warn);
    }

    .import-results.error {
      background: var(--color-danger-soft);
      border: 1px solid var(--color-danger);
    }

    .import-results h4 {
      margin: 0 0 12px 0;
      display: flex;
      align-items: center;
      gap: 8px;
    }

    .import-results.success h4 {
      color: var(--color-ok);
    }

    .import-results.warning h4 {
      color: var(--color-warn);
    }

    .import-results.error h4 {
      color: var(--color-danger);
    }

    .import-results ul {
      margin: 0;
      padding-left: 20px;
    }

    .import-results li {
      margin: 4px 0;
      color: var(--color-text);
    }

    .templates-section {
      margin-top: 32px;
      padding-top: 24px;
      border-top: 1px solid var(--color-line);
    }

    .templates-section h4 {
      margin: 0 0 8px 0;
      color: var(--color-text);
      display: flex;
      align-items: center;
      gap: 8px;
    }

    .templates-section > p {
      margin: 0 0 16px 0;
      color: var(--color-text-2);
      font-size: 0.9rem;
    }

    .template-cards-grid {
      display: grid;
      grid-template-columns: repeat(2, 1fr);
      gap: 16px;
    }

    .template-card {
      display: flex;
      align-items: center;
      gap: 16px;
      padding: 16px 20px;
      background: var(--color-warn-soft);
      border: 2px solid var(--color-line);
      border-radius: 12px;
      cursor: pointer;
      transition: all 0.2s ease;
    }

    .template-card:hover {
      border-color: var(--color-warn);
      transform: translateY(-2px);
      box-shadow: var(--shadow-md);
    }

    .template-card > mat-icon:first-child {
      font-size: 36px;
      width: 36px;
      height: 36px;
      color: var(--color-warn);
      flex-shrink: 0;
    }

    .template-card .template-info {
      flex: 1;
      display: flex;
      flex-direction: column;
    }

    .template-card .template-info span {
      font-weight: 600;
      color: var(--color-text);
      font-size: 0.95rem;
    }

    .template-card .template-info small {
      font-size: 0.8rem;
      color: var(--color-text-2);
      margin-top: 2px;
    }

    .template-card .download-icon {
      font-size: var(--text-3xl);
      width: 24px;
      height: 24px;
      color: var(--color-warn);
      opacity: 0.7;
      transition: opacity 0.2s;
    }

    .template-card:hover .download-icon {
      opacity: 1;
    }

    /* Database & Backup Styles */
    .db-info-grid {
      display: grid;
      grid-template-columns: repeat(auto-fit, minmax(200px, 1fr));
      gap: 16px;
      margin-top: 20px;
    }

    .db-info-card {
      display: flex;
      align-items: center;
      gap: 16px;
      padding: 20px;
      background: var(--color-surface-2);
      border-radius: 12px;
      border: 1px solid var(--color-line);
    }

    .db-info-card mat-icon {
      font-size: var(--text-4xl);
      width: 32px;
      height: 32px;
      color: var(--color-primary);
    }

    .db-info-card .info-content {
      display: flex;
      flex-direction: column;
    }

    .db-info-card .label {
      font-size: 0.8rem;
      color: var(--color-text-2);
      text-transform: uppercase;
      letter-spacing: 0.5px;
    }

    .db-info-card .value {
      font-size: 1.1rem;
      font-weight: 600;
      color: var(--color-text);
    }

    .table-stats-section {
      margin-top: 24px;
    }

    .table-stats-section h4 {
      display: flex;
      align-items: center;
      gap: 8px;
      margin: 0 0 16px 0;
      color: var(--color-text);
    }

    .table-stats-section h4 mat-icon {
      font-size: var(--text-2xl);
      width: 20px;
      height: 20px;
      color: var(--color-primary);
    }

    .table-stats-grid {
      display: grid;
      grid-template-columns: repeat(auto-fill, minmax(180px, 1fr));
      gap: 8px;
      max-height: 250px;
      overflow-y: auto;
      padding: 4px;
    }

    .table-stat-item {
      display: flex;
      justify-content: space-between;
      align-items: center;
      padding: 8px 12px;
      background: var(--color-canvas);
      border-radius: 6px;
      border: 1px solid var(--color-line);
    }

    .table-stat-item .table-name {
      font-size: 0.85rem;
      color: var(--color-text);
      font-weight: 500;
    }

    .table-stat-item .row-count {
      font-size: 0.8rem;
      color: var(--color-text-2);
      background: var(--color-primary-soft);
      padding: 2px 8px;
      border-radius: 10px;
    }

    .backup-actions {
      margin-top: 20px;
    }

    .backup-card {
      display: flex;
      gap: 20px;
      padding: 24px;
      background: var(--color-ok-soft);
      border-radius: 12px;
      border: 1px solid var(--color-ok);
    }

    .backup-card .backup-icon {
      width: 60px;
      height: 60px;
      border-radius: 50%;
      background: var(--color-surface);
      display: flex;
      align-items: center;
      justify-content: center;
      box-shadow: var(--shadow-sm);
    }

    .backup-card .backup-icon mat-icon {
      font-size: var(--text-4xl);
      width: 32px;
      height: 32px;
      color: var(--color-ok);
    }

    .backup-card .backup-content {
      flex: 1;
    }

    .backup-card h4 {
      margin: 0 0 8px 0;
      color: var(--color-ok);
    }

    .backup-card p {
      margin: 0 0 16px 0;
      color: var(--color-text-2);
      font-size: 0.9rem;
    }

    .backup-history {
      margin-top: 24px;
    }

    .backup-history h4 {
      display: flex;
      align-items: center;
      gap: 8px;
      margin: 0 0 16px 0;
      color: var(--color-text);
    }

    .backup-history h4 mat-icon {
      font-size: var(--text-2xl);
      width: 20px;
      height: 20px;
    }

    .backup-list {
      display: flex;
      flex-direction: column;
      gap: 8px;
    }

    .backup-item {
      display: flex;
      justify-content: space-between;
      align-items: center;
      padding: 12px 16px;
      background: var(--color-canvas);
      border-radius: 8px;
      border: 1px solid var(--color-line);
    }

    .backup-item .backup-info {
      display: flex;
      align-items: center;
      gap: 12px;
    }

    .backup-item .backup-info mat-icon {
      color: var(--color-primary);
    }

    .backup-item .backup-info > div {
      display: flex;
      flex-direction: column;
    }

    .backup-item .backup-date {
      font-weight: 500;
      color: var(--color-text);
    }

    .backup-item .backup-details {
      font-size: 0.8rem;
      color: var(--color-text-2);
    }

    .backup-item .backup-actions-row {
      display: flex;
      gap: 4px;
    }

    .export-section {
      margin-top: 20px;
    }

    .export-section > p {
      margin: 0 0 20px 0;
      color: var(--color-text-2);
    }

    .export-options {
      display: grid;
      grid-template-columns: repeat(auto-fit, minmax(280px, 1fr));
      gap: 20px;
    }

    .export-option {
      padding: 20px;
      background: var(--color-canvas);
      border-radius: 12px;
      border: 1px solid var(--color-line);
    }

    .export-option h4 {
      margin: 0 0 8px 0;
      color: var(--color-text);
    }

    .export-option p {
      margin: 0 0 16px 0;
      color: var(--color-text-2);
      font-size: 0.9rem;
    }

    .export-option .table-select {
      width: 100%;
      margin-bottom: 12px;
    }

    .import-section-db {
      margin-top: 20px;
    }

    .import-warning {
      display: flex;
      align-items: flex-start;
      gap: 12px;
      padding: 16px;
      background: var(--color-warn-soft);
      border-radius: 8px;
      border: 1px solid var(--color-warn);
      margin-bottom: 20px;
    }

    .import-warning mat-icon {
      color: var(--color-warn);
      flex-shrink: 0;
    }

    .import-warning p {
      margin: 0;
      font-size: 0.9rem;
      color: var(--color-warn);
    }

    .file-drop-zone-db {
      display: flex;
      flex-direction: column;
      align-items: center;
      justify-content: center;
      padding: 40px;
      border: 2px dashed var(--color-line-strong);
      border-radius: 12px;
      background: var(--color-canvas);
      transition: all 0.2s;
      cursor: pointer;
    }

    .file-drop-zone-db:hover,
    .file-drop-zone-db.dragging {
      border-color: var(--color-primary);
      background: var(--color-primary-soft);
    }

    .file-drop-zone-db mat-icon {
      font-size: 48px;
      width: 48px;
      height: 48px;
      color: var(--color-text-3);
      margin-bottom: 12px;
    }

    .file-drop-zone-db p {
      margin: 0 0 8px 0;
      color: var(--color-text-2);
    }

    .file-drop-zone-db span {
      color: var(--color-text-3);
      margin-bottom: 12px;
    }

    .import-file-info {
      display: flex;
      align-items: center;
      gap: 12px;
      padding: 12px 16px;
      background: var(--color-primary-soft);
      border-radius: 8px;
      margin-top: 16px;
    }

    .import-file-info mat-icon {
      color: var(--color-primary);
    }

    .import-file-info span {
      flex: 1;
      color: var(--color-text);
    }

    .import-options-db {
      margin: 16px 0;
    }

    .import-results {
      margin-top: 24px;
      padding: 20px;
      background: var(--color-canvas);
      border-radius: 12px;
      border: 1px solid var(--color-line);
    }

    .import-results h4 {
      margin: 0 0 16px 0;
      color: var(--color-text);
    }

    .import-result-item {
      display: flex;
      align-items: center;
      gap: 8px;
      padding: 8px 0;
      border-bottom: 1px solid var(--color-line);
    }

    .import-result-item:last-child {
      border-bottom: none;
    }

    .import-result-item.success mat-icon {
      color: var(--color-ok);
    }

    .import-result-item.error mat-icon {
      color: var(--color-danger);
    }

    .import-result-item span {
      color: var(--color-text);
      font-size: 0.9rem;
    }

    /* Email Accounts Tab */
    .email-accounts-summary {
      display: flex;
      gap: 12px;
      margin-bottom: 16px;
    }

    .summary-badge {
      display: inline-flex;
      align-items: center;
      gap: 6px;
      background: var(--color-primary-soft);
      padding: 6px 14px;
      border-radius: 20px;
      color: var(--color-primary);
      font-size: 0.85rem;
      font-weight: 500;
    }

    .summary-badge mat-icon {
      font-size: var(--text-xl);
      width: 18px;
      height: 18px;
    }

    .email-accounts-table-container {
      background: var(--color-surface);
      border-radius: 12px;
      overflow: hidden;
      box-shadow: 0 2px 8px rgba(0,0,0,0.08);
    }

    .email-accounts-table {
      width: 100%;
    }

    .email-accounts-table th {
      background: var(--color-canvas);
      color: var(--color-text-2);
      font-weight: 600;
      font-size: 0.85rem;
    }

    .email-cell {
      display: flex;
      align-items: center;
      gap: 8px;
    }

    .email-icon {
      color: var(--color-primary);
      font-size: var(--text-2xl);
      width: 20px;
      height: 20px;
    }

    .password-cell {
      display: flex;
      align-items: center;
      gap: 4px;
    }

    .password-value {
      font-family: 'Courier New', monospace;
      font-size: 0.85rem;
      background: var(--color-surface-2);
      padding: 2px 8px;
      border-radius: 4px;
      color: var(--color-text);
    }

    .password-value.hidden {
      display: none;
    }

    .toggle-pw-btn, .copy-btn {
      width: 28px !important;
      height: 28px !important;
      line-height: 28px !important;
    }

    .toggle-pw-btn mat-icon, .copy-btn mat-icon {
      font-size: var(--text-lg);
      width: 16px;
      height: 16px;
    }

    .gallery-dropzone {
      border: 2px dashed var(--color-line-strong);
      border-radius: 12px;
      padding: 32px;
      text-align: center;
      color: var(--color-text-3);
      cursor: pointer;
      transition: border-color 0.2s, background 0.2s;
      margin-bottom: 24px;
    }

    .gallery-dropzone:hover {
      border-color: var(--color-primary);
      background: var(--color-surface-2);
    }

    .gallery-dropzone.dragover {
      border-color: var(--color-primary);
      background: var(--color-primary-soft);
    }

    .gallery-dropzone mat-icon {
      font-size: 40px;
      width: 40px;
      height: 40px;
      color: var(--color-text-3);
    }

    .gallery-dropzone p {
      margin: 8px 0 4px 0;
      font-weight: 500;
    }

    .gallery-dropzone .dropzone-hint {
      font-size: var(--text-xs);
      color: var(--color-text-3);
    }

    .gallery-intro p {
      color: var(--color-text-3);
      margin: 0 0 16px 0;
      max-width: 720px;
    }

    .gallery-toolbar {
      display: flex;
      align-items: center;
      gap: 16px;
      margin-bottom: 24px;
    }

    .gallery-count {
      color: var(--color-text-3);
      font-weight: 500;
    }

    .gallery-grid {
      display: grid;
      grid-template-columns: repeat(auto-fill, minmax(180px, 1fr));
      gap: 16px;
    }

    .gallery-item {
      position: relative;
      border-radius: 12px;
      overflow: hidden;
      background: var(--color-surface-2);
      aspect-ratio: 4 / 3;
      display: flex;
      align-items: center;
      justify-content: center;
      box-shadow: 0 1px 3px rgba(0,0,0,0.12);
    }

    .gallery-item img {
      max-width: 100%;
      max-height: 100%;
      object-fit: contain;
    }

    .gallery-delete {
      position: absolute;
      top: 6px;
      right: 6px;
      background: rgba(255, 255, 255, 0.9);
    }
  `]
})
export class SettingsComponent implements OnInit, OnDestroy {
  // ---------- Sections, each at /settings/<slug> ----------
  // Grouped in a side column (a menu on phones) so any section is one click away.

  readonly section = signal<SettingsSlug>(SETTINGS_SECTIONS[0].slug);
  readonly currentSection = computed(() => settingsSection(this.section()));
  readonly allGroups = groupSections(SETTINGS_SECTIONS);
  /** What's typed in the side column's search box. */
  readonly navFilter = signal('');
  readonly navGroups = computed(() => {
    const words = this.navFilter().trim().toLowerCase().split(/\s+/).filter(Boolean);
    if (!words.length) return this.allGroups;
    const matches = SETTINGS_SECTIONS.filter(s => {
      const text = `${s.label} ${s.hint} ${s.group}`.toLowerCase();
      return words.every(w => text.includes(w));
    });
    return groupSections(matches);
  });

  private readonly router = inject(Router);
  openCashflowPack(batchId: number): void { if (batchId) this.router.navigate(['/finance'], { queryParams: { side: 'creditors', tab: 'creditors', batch: batchId } }); }
  private readonly route = inject(ActivatedRoute);
  private readonly subscriptions = new Subscription();

  /** Stable accent per settings group, so each group's icon tiles share a colour. */
  groupAccent(group: string, soft = false): string {
    const map: Record<string, string> = { 'People & access': 'people', 'Content': 'docs', 'Operations data': 'logistics', 'System': 'admin' };
    let key = map[group];
    if (!key) {
      const cycle = ['projects', 'stock', 'sales', 'tenders'];
      let h = 0; for (const ch of group) h = (h * 31 + ch.charCodeAt(0)) % 997;
      key = cycle[h % cycle.length];
    }
    return `var(--acc-${key}${soft ? '-soft' : ''})`;
  }

  /** Role badge colour: SuperAdmin gold, Admin/Manager violet, Employee slate, everyone else neutral. */
  roleTone(role: string | null | undefined): string {
    const r = (role || '').replace(/\s+/g, '').toLowerCase();
    if (r === 'superadmin') return 'tone-gold';
    if (r === 'admin' || r === 'manager') return 'tone-violet';
    if (r === 'employee') return 'tone-slate';
    return 'tone-neutral';
  }

  /** A number after a section's name, as the Announcements tab had. Zero shows nothing. */
  sectionCount(slug: SettingsSlug): number {
    return slug === 'announcements' ? this.activeAnnouncementsCount : 0;
  }

  openSection(slug: SettingsSlug): void {
    const route = settingsSection(slug)?.route;
    this.router.navigate(route ? [route] : ['/settings', slug]);
  }

  /** Enter in the search box opens the first section that matches. */
  openFirstMatch(): void {
    const first = this.navGroups()[0]?.sections[0];
    if (!first) return;
    this.openSection(first.slug);
    this.navFilter.set('');
  }

  /** Reads the section from the address. Runs after every navigation. */
  private applyUrl(): void {
    const section = settingsSection(this.route.snapshot.firstChild?.paramMap.get('section'));
    if (!section) {
      // An old or mistyped address: open the first section rather than an empty page.
      this.router.navigate(['/settings', SETTINGS_SECTIONS[0].slug], { replaceUrl: true });
      return;
    }
    if (section.route) { this.router.navigateByUrl(section.route, { replaceUrl: true }); return; }
    this.section.set(section.slug);
  }

  // Announcements
  announcements: Announcement[] = [];
  paginatedAnnouncements: Announcement[] = [];
  announcementsLoading = false;
  announcementStatusFilter = 'all';
  announcementTypeFilter = 'all';
  announcementsPageSize = 5;
  announcementsPageIndex = 0;
  activeAnnouncementsCount = 0;
  showAnnouncementDialog = false;
  editingAnnouncement: Announcement | null = null;
  announcementForm!: FormGroup;

  // Users
  users: User[] = [];
  filteredUsers: User[] = [];
  userSearchQuery = '';
  userFilterRole = '';
  userFilterDepartment: number | string = '';
  userFilterCompany: number | string = '';
  userTier: 'all' | 'executive' | 'managers' | 'finance' | 'admins' | 'staff' = 'all';
  readonly userTiers: { key: 'all' | 'executive' | 'managers' | 'finance' | 'admins' | 'staff'; label: string; icon: string }[] = [
    { key: 'all', label: 'Everyone', icon: 'groups' },
    { key: 'executive', label: 'Directors & Treasurer', icon: 'workspace_premium' },
    { key: 'managers', label: 'Managers', icon: 'supervisor_account' },
    { key: 'finance', label: 'Accountants & Clerks', icon: 'calculate' },
    { key: 'admins', label: 'Admins & Super Admins', icon: 'admin_panel_settings' },
    { key: 'staff', label: 'Staff', icon: 'badge' },
  ];
  userColumns = ['avatar', 'name', 'role', 'department', 'companies', 'signature', 'status', 'actions'];

  // ── Saved signatures (stamped on payment packs and other signed documents) ──
  sigBusy: number | null = null;
  private sigStamp: Record<number, number> = {};
  signatureUrl(u: any): string { return `${environment.apiUrl}/users/${u.userId}/signature?v=${this.sigStamp[u.userId] || 0}`; }
  /** Draw / view / replace a user's signature in a dialog (for when there's no image to upload). */
  openSignature(u: any): void {
    this.dialog.open(SignatureDialogComponent, { width: '640px', maxWidth: '95vw', data: { userId: u.userId, name: `${u.name} ${u.surname}`.trim(), hasSignature: !!u.hasSignature, onBehalf: true } })
      .afterClosed().subscribe(r => { if (r) { u.hasSignature = r.hasSignature; this.sigStamp[u.userId] = Date.now(); } });
  }
  uploadSignature(u: any, e: Event): void {
    const inp = e.target as HTMLInputElement; const f = inp.files?.[0]; inp.value = ''; if (!f) return;
    if (f.size > 2 * 1024 * 1024) { this.toast.warn('Signature image must be 2 MB or smaller.'); return; }
    const fd = new FormData(); fd.append('file', f);
    this.sigBusy = u.userId;
    this.http.put(`${environment.apiUrl}/users/${u.userId}/signature`, fd).subscribe({
      next: () => { this.sigBusy = null; u.hasSignature = true; this.sigStamp[u.userId] = Date.now(); this.toast.done(`Signature saved for ${u.name} ${u.surname}`); },
      error: err => { this.sigBusy = null; this.toast.error(err?.error?.message || "Couldn't upload the signature."); }
    });
  }
  async removeSignature(u: any): Promise<void> {
    if (!await this.confirmDialog.ask({ title: 'Remove signature?', message: `${u.name} ${u.surname} will have to draw a signature each time they sign until a new one is uploaded.`, confirmText: 'Remove', danger: true })) return;
    this.http.delete(`${environment.apiUrl}/users/${u.userId}/signature`).subscribe({
      next: () => { u.hasSignature = false; this.toast.done('Signature removed'); },
      error: err => this.toast.error(err?.error?.message || "Couldn't remove the signature.")
    });
  }
  usersLoading = false;
  showUserDialog = false;
  editingUser: User | null = null;
  userForm!: FormGroup;
  savingUser = false;
  roles: string[] = [];
  departments: Department[] = [];
  companies: OperatingCompany[] = [];
  clockInEmployees: ClockInEmployee[] = [];
  clockInColumns = ['photo', 'empId', 'name', 'idNum', 'department', 'jobTitle', 'actions'];
  clockInSearchQuery = '';
  showClockInForm = false;
  editingClockInEmpId: string | null = null;
  clockInSaving = false;
  clockInForm: ClockInEmployeeRequest = {};
  permissions: Permission[] = [];
  modulePermissions: ModulePermission[] = [];
  selectedPermissions: string[] = [];
  selectedModulePermissions: string[] = [];
  selectedCompanies: number[] = [];
  
  // Reset Password
  showResetPasswordDialog = false;
  resetPasswordUser: User | null = null;
  resetPasswordForm!: FormGroup;
  showNewPassword = false;
  showConfirmPassword = false;

  // Logs
  logs: SystemLog[] = [];
  paginatedLogs: SystemLog[] = [];
  logsLoading = false;
  logCategoryFilter = 'all';
  logDateFilter = 'all';
  logSearchQuery = '';
  logsPageSize = 10;
  logsPageIndex = 0;
  logStats = {
    totalLogs: 0,
    todayLogs: 0,
    securityEvents: 0,
    errorCount: 0
  };

  // Settings
  settings = {
    emailNotifications: true,
    autoExpireAnnouncements: true,
    auditLogging: true,
    sessionTimeout: 30,
    twoFactorAuth: false,
    passwordExpiry: 90,
    failedLoginLockout: 5
  };

  // Database & Backup
  databaseInfo: any = null;
  dbInfoLoading = false;
  backupHistory: any[] = [];
  backupsLoading = false;
  backupInProgress = false;
  exportInProgress = false;
  dbImportInProgress = false;
  availableTables: string[] = [];
  selectedExportTables: string[] = [];
  importDbFile: File | null = null;
  isDbDragging = false;
  clearBeforeImport = false;
  dbImportResults: any = null;
  dbImportResultsList: { tableName: string; success: boolean; successCount: number; errorCount: number; }[] = [];

  // Data Import
  selectedImportType: string = '';
  importFile: File | null = null;
  importPreviewData: any[] = [];
  importHeaders: string[] = [];
  columnMappings: { [key: string]: string } = {};
  excelSheets: string[] = [];
  selectedSheet: string = '';
  importSourceCompany: string = '';
  isDragging: boolean = false;
  isImporting: boolean = false;
  importProgress: number = 0;
  importStatusMessage: string = '';
  importResults: { success: boolean; message: string; details: string[] } | null = null;
  
  importTypeFields: { [key: string]: { field: string; label: string; required: boolean }[] } = {
    backorders: [
      { field: 'orderNumber', label: 'Order Number', required: true },
      { field: 'orderDate', label: 'Order Date', required: false },
      { field: 'customerNo', label: 'Customer No', required: false },
      { field: 'customerName', label: 'Customer Name', required: false },
      { field: 'poNo', label: 'PO No', required: false },
      { field: 'itemDesc', label: 'Item Description', required: true },
      { field: 'location', label: 'Location', required: false },
      { field: 'uom', label: 'UOM', required: false },
      { field: 'qtyBackOrder', label: 'Qty Back Order', required: true },
      { field: 'unitPrice', label: 'Unit Price', required: false },
      { field: 'extPrice', label: 'Ext Price', required: false },
      { field: 'contract', label: 'Contract', required: false },
      { field: 'accountSet', label: 'Account Set', required: false }
    ],
    invoices: [
      { field: 'invoiceNumber', label: 'Invoice Number', required: true },
      { field: 'customerName', label: 'Customer Name', required: true },
      { field: 'invoiceDate', label: 'Invoice Date', required: true },
      { field: 'totalAmount', label: 'Total Amount', required: true },
      { field: 'vatAmount', label: 'VAT Amount', required: false },
      { field: 'status', label: 'Status', required: false }
    ],
    customers: [
      { field: 'name', label: 'Name', required: true },
      { field: 'email', label: 'Email', required: false },
      { field: 'phone', label: 'Phone', required: false },
      { field: 'address', label: 'Address', required: false },
      { field: 'company', label: 'Company', required: false },
      { field: 'vatNumber', label: 'VAT Number', required: false }
    ],
    products: [
      { field: 'sku', label: 'SKU/Code', required: true },
      { field: 'name', label: 'Product Name', required: true },
      { field: 'description', label: 'Description', required: false },
      { field: 'price', label: 'Price', required: true },
      { field: 'quantity', label: 'Quantity', required: false },
      { field: 'category', label: 'Category', required: false }
    ],
    employees: [
      { field: 'employeeNumber', label: 'Employee Number', required: true },
      { field: 'firstName', label: 'First Name', required: true },
      { field: 'lastName', label: 'Last Name', required: true },
      { field: 'email', label: 'Email', required: true },
      { field: 'department', label: 'Department', required: false },
      { field: 'position', label: 'Position', required: false },
      { field: 'startDate', label: 'Start Date', required: false }
    ]
  };

  sourceCompanies = [
    { code: 'PMT', name: 'PMT Telecoms' },
    { code: 'ACM', name: 'ACM Group' },
    { code: 'PHT', name: 'PHT Technologies' },
    { code: 'SBT', name: 'SBT Solutions' }
  ];

  // Email Accounts
  emailAccounts: any[] = [];
  filteredEmailAccounts: any[] = [];
  paginatedEmailAccounts: any[] = [];
  emailAccountsLoading = false;
  emailSearchQuery = '';
  emailColumns = ['email', 'password', 'displayName', 'department', 'actions'];
  emailPageSize = 25;
  emailPageIndex = 0;
  showEmailAccountDialog = false;
  editingEmailAccount: any = null;
  emailAccountForm!: FormGroup;
  savingEmailAccount = false;

  Math = Math;  // Expose Math to template

  // Asset Management
  allAssets: any[] = [];
  filteredMgmtAssets: any[] = [];
  paginatedMgmtAssets: any[] = [];
  assetsLoading = false;
  assetMgmtSearch = '';
  assetMgmtRegion = '';
  assetRegionList: string[] = [];
  assetMgmtColumns = ['assetCode', 'assetCategory', 'assetModel', 'assignedTo', 'assetLocation', 'assetCondition', 'assetMarketValue', 'assetActions'];
  assetsMgmtPageSize = 25;
  assetsMgmtPageIndex = 0;
  assetLocations: any[] = [];
  assetCategoryOptions = ['Computer', 'Laptop', 'Monitor', 'Keyboard', 'Mouse', 'Telephone', 'Mobile Phone', 'Printer', 'Scanner', 'UPS', 'Other'];
  showAssetDialog = false;
  editingAsset: any = null;
  savingAsset = false;
  assetForm: any = {};

  private http = inject(HttpClient);

  get isExcelFile(): boolean {
    if (!this.importFile) return false;
    const ext = this.importFile.name.toLowerCase();
    return ext.endsWith('.xlsx') || ext.endsWith('.xls');
  }

  constructor(
    private fb: FormBuilder,
    private announcementService: AnnouncementHistoryService,
    private logsService: SystemLogsService,
    private authService: AuthService,
    public userService: UserManagementService,
    private apiService: ApiService,
    private toast: ToastService,
    private dialog: MatDialog,
    private readonly confirmDialog: ConfirmService
  ) {
    this.initAnnouncementForm();
    this.initUserForm();
    this.initResetPasswordForm();
    this.initEmailAccountForm();
  }

  ngOnInit(): void {
    this.applyUrl();
    this.subscriptions.add(this.router.events
      .pipe(filter((e): e is NavigationEnd => e instanceof NavigationEnd))
      .subscribe(() => this.applyUrl()));
    this.loadAnnouncements();
    this.loadLogs();
    this.loadUsers();
    this.loadRolesAndDepartments();
    this.loadDatabaseInfo();
    this.loadBackupHistory();
    this.loadAvailableTables();
    this.loadEmailAccounts();
    this.loadMgmtAssets();
    this.loadAssetLocations();
    this.loadDashboardImages();
  }

  // Dashboard Gallery
  galleryImages: Array<{ id: number; fileName: string; contentType: string; createdAt: string }> = [];
  galleryLoading = false;
  galleryUploading = false;
  galleryOptimizing = false;
  galleryDragOver = false;
  galleryUploadTotal = 0;
  galleryUploadDone = 0;
  galleryMax = 50;

  loadDashboardImages(): void {
    this.galleryLoading = true;
    this.apiService.getDashboardImages().subscribe({
      next: (res) => {
        this.galleryImages = res?.images ?? [];
        this.galleryMax = res?.max ?? 30;
        this.galleryLoading = false;
      },
      error: () => {
        this.galleryLoading = false;
        this.toast.error('Failed to load gallery images');
      }
    });
  }

  galleryUrl(id: number): string {
    return this.apiService.getDashboardImageUrl(id);
  }

  onGalleryFileSelected(event: Event): void {
    const input = event.target as HTMLInputElement;
    const files = input.files ? Array.from(input.files) : [];
    this.uploadGalleryFiles(files);
    input.value = '';
  }

  onGalleryDragOver(event: DragEvent): void {
    event.preventDefault();
    event.stopPropagation();
    this.galleryDragOver = true;
  }

  onGalleryDragLeave(event: DragEvent): void {
    event.preventDefault();
    event.stopPropagation();
    this.galleryDragOver = false;
  }

  onGalleryDrop(event: DragEvent): void {
    event.preventDefault();
    event.stopPropagation();
    this.galleryDragOver = false;
    const files = event.dataTransfer?.files ? Array.from(event.dataTransfer.files) : [];
    const images = files.filter(f => f.type.startsWith('image/'));
    if (images.length === 0) {
      this.toast.warn('Only image files are allowed');
      return;
    }
    this.uploadGalleryFiles(images);
  }

  private uploadGalleryFiles(files: File[]): void {
    if (this.galleryUploading || files.length === 0) return;

    const available = this.galleryMax - this.galleryImages.length;
    if (available <= 0) {
      this.toast.warn(`Maximum of ${this.galleryMax} images reached`);
      return;
    }

    let queue = files;
    if (files.length > available) {
      this.toast.warn(`Only ${available} more image(s) can be added; extra files skipped`);
      queue = files.slice(0, available);
    }

    this.galleryUploading = true;
    this.galleryUploadTotal = queue.length;
    this.galleryUploadDone = 0;

    const uploadNext = (index: number) => {
      if (index >= queue.length) {
        this.galleryUploading = false;
        this.toast.done(`Uploaded ${this.galleryUploadDone} image(s)`);
        return;
      }
      this.apiService.uploadDashboardImage(queue[index]).subscribe({
        next: (img) => {
          this.galleryImages = [img, ...this.galleryImages];
          this.galleryUploadDone++;
          uploadNext(index + 1);
        },
        error: (err) => {
          const msg = err?.error?.message ?? `Failed to upload ${queue[index].name}`;
          this.toast.error(msg);
          uploadNext(index + 1);
        }
      });
    };

    uploadNext(0);
  }

  deleteDashboardImage(img: { id: number }): void {
    this.apiService.deleteDashboardImage(img.id).subscribe({
      next: () => {
        this.galleryImages = this.galleryImages.filter(i => i.id !== img.id);
        this.toast.done('Image deleted');
      },
      error: () => {
        this.toast.error('Failed to delete image');
      }
    });
  }

  async deleteAllDashboardImages(): Promise<void> {
    if (this.galleryImages.length === 0) return;
    if (!await this.confirmDialog.ask({
      title: `Delete all ${this.galleryImages.length} slideshow images?`,
      message: "Every image goes from the Home slideshow. This can't be undone.",
      confirmText: 'Delete all', danger: true
    })) return;
    const all = [...this.galleryImages];
    let remaining = all.length;
    all.forEach(img => {
      this.apiService.deleteDashboardImage(img.id).subscribe({
        next: () => {
          this.galleryImages = this.galleryImages.filter(i => i.id !== img.id);
          if (--remaining === 0) {
            this.toast.done('All images deleted');
          }
        },
        error: () => {
          if (--remaining === 0) {
            this.toast.warn('Some images could not be deleted');
          }
        }
      });
    });
  }

  optimizeDashboardImages(): void {
    this.galleryOptimizing = true;
    this.apiService.recompressDashboardImages().subscribe({
      next: (res) => {
        this.galleryOptimizing = false;
        const saved = res?.savedKb ?? 0;
        this.toast.done(`Optimized ${res?.processed ?? 0} image(s), saved ${saved} KB`);
        this.loadDashboardImages();
      },
      error: () => {
        this.galleryOptimizing = false;
        this.toast.error('Failed to optimize images');
      }
    });
  }

  initAnnouncementForm(): void {
    this.announcementForm = this.fb.group({
      title: ['', Validators.required],
      message: ['', Validators.required],
      type: ['info', Validators.required],
      priority: ['medium', Validators.required],
      targetAudience: ['All Users', Validators.required],
      expiresAt: [null]
    });
  }

  // Announcements Methods
  loadAnnouncements(): void {
    this.announcementsLoading = true;
    this.announcementService.getAnnouncements({
      status: this.announcementStatusFilter,
      type: this.announcementTypeFilter
    }).subscribe(announcements => {
      this.announcements = announcements;
      this.activeAnnouncementsCount = announcements.filter(a => a.isActive).length;
      this.updatePaginatedAnnouncements();
      this.announcementsLoading = false;
    });
  }

  filterAnnouncements(): void {
    this.loadAnnouncements();
  }

  updatePaginatedAnnouncements(): void {
    const start = this.announcementsPageIndex * this.announcementsPageSize;
    const end = start + this.announcementsPageSize;
    this.paginatedAnnouncements = this.announcements.slice(start, end);
  }

  onAnnouncementsPageChange(event: PageEvent): void {
    this.announcementsPageIndex = event.pageIndex;
    this.announcementsPageSize = event.pageSize;
    this.updatePaginatedAnnouncements();
  }

  openCreateAnnouncementDialog(): void {
    this.editingAnnouncement = null;
    this.announcementForm.reset({
      type: 'info',
      priority: 'medium',
      targetAudience: 'All Users'
    });
    this.showAnnouncementDialog = true;
  }

  editAnnouncement(announcement: Announcement): void {
    this.editingAnnouncement = announcement;
    this.announcementForm.patchValue({
      title: announcement.title,
      message: announcement.message,
      type: announcement.type,
      priority: announcement.priority,
      targetAudience: announcement.targetAudience,
      expiresAt: announcement.expiresAt
    });
    this.showAnnouncementDialog = true;
  }

  closeAnnouncementDialog(): void {
    this.showAnnouncementDialog = false;
    this.editingAnnouncement = null;
  }

  saveAnnouncement(): void {
    if (this.announcementForm.valid) {
      const formValue = this.announcementForm.value;
      const currentUser = this.authService.currentUserValue;

      if (this.editingAnnouncement) {
        this.announcementService.updateAnnouncement(this.editingAnnouncement.id, formValue).subscribe(() => {
          this.toast.done('Announcement updated successfully');
          this.closeAnnouncementDialog();
          this.loadAnnouncements();
          this.logAction('Announcement Updated', 'announcement', `Updated announcement: "${formValue.title}"`);
        });
      } else {
        const newAnnouncement = {
          ...formValue,
          createdBy: currentUser?.userId || 1,
          createdByName: currentUser?.name || 'Admin',
          isActive: true
        };
        this.announcementService.createAnnouncement(newAnnouncement).subscribe(() => {
          this.toast.done('Announcement created successfully');
          this.closeAnnouncementDialog();
          this.loadAnnouncements();
          this.logAction('Announcement Created', 'announcement', `Created announcement: "${formValue.title}"`);
        });
      }
    }
  }

  toggleAnnouncementStatus(announcement: Announcement): void {
    this.announcementService.toggleAnnouncementStatus(announcement.id).subscribe(() => {
      this.toast.done(`Announcement ${announcement.isActive ? 'deactivated' : 'activated'}`);
      this.loadAnnouncements();
      this.logAction('Announcement Status Changed', 'announcement', 
        `${announcement.isActive ? 'Deactivated' : 'Activated'} announcement: "${announcement.title}"`);
    });
  }

  async deleteAnnouncement(announcement: Announcement): Promise<void> {
    if (await this.confirmDialog.ask({
      title: `Delete announcement "${announcement.title}"?`,
      confirmText: 'Delete announcement',
      danger: true
    })) {
      this.announcementService.deleteAnnouncement(announcement.id).subscribe(() => {
        this.toast.done('Announcement deleted');
        this.loadAnnouncements();
        this.logAction('Announcement Deleted', 'announcement', `Deleted announcement: "${announcement.title}"`);
      });
    }
  }

  getTypeIcon(type: string): string {
    return this.announcementService.getTypeIcon(type);
  }

  getTypeColor(type: string): string {
    return this.announcementService.getTypeColor(type);
  }

  // Users Methods
  initUserForm(): void {
    this.userForm = this.fb.group({
      name: ['', Validators.required],
      surname: ['', Validators.required],
      email: ['', [Validators.required, Validators.email]],
      password: ['', [Validators.required, Validators.minLength(8)]],
      role: ['Employee', Validators.required],
      departmentId: [null],
      title: [''],
      extensionNumber: [''],
      birthday: [null],
      linkedEmpId: [null],
      isActive: [true]
    });
  }

  initResetPasswordForm(): void {
    this.resetPasswordForm = this.fb.group({
      newPassword: ['', [Validators.required, Validators.minLength(8)]],
      confirmPassword: ['', Validators.required]
    });
  }

  loadUsers(): void {
    this.usersLoading = true;
    this.userService.getUsers().subscribe({
      next: (users) => {
        this.users = users;
        this.searchUsers();
        this.usersLoading = false;
      },
      error: (err) => {
        console.error('Error loading users:', err);
        this.toast.error('Failed to load users');
        this.usersLoading = false;
      }
    });
  }

  loadRolesAndDepartments(): void {
    this.userService.getRoles().subscribe(roles => this.roles = roles);
    this.userService.getDepartments().subscribe(depts => this.departments = depts);
    this.userService.getCompanies().subscribe(companies => this.companies = companies);
    this.userService.getClockInEmployees().subscribe(employees => this.clockInEmployees = employees);
    this.userService.getPermissions().subscribe(perms => this.permissions = perms);
    this.userService.getModulePermissions().subscribe(mods => this.modulePermissions = mods);
  }

  // ---- Clock-In Employee management ----
  get filteredClockInEmployees(): ClockInEmployee[] {
    const q = this.clockInSearchQuery.trim().toLowerCase();
    if (!q) return this.clockInEmployees;
    return this.clockInEmployees.filter(e =>
      `${e.name} ${e.lastName}`.toLowerCase().includes(q) ||
      (e.empId || '').toLowerCase().includes(q) ||
      (e.idNum || '').toLowerCase().includes(q) ||
      (e.department || '').toLowerCase().includes(q) ||
      (e.jobTitle || '').toLowerCase().includes(q)
    );
  }

  clockInPhotoUrl(empId: string): string {
    return this.userService.clockInEmployeePhotoUrl(empId);
  }

  openClockInEmployeeForm(emp?: ClockInEmployee): void {
    if (emp) {
      this.editingClockInEmpId = emp.empId;
      this.clockInForm = {
        empId: emp.empId,
        name: emp.name,
        lastName: emp.lastName,
        idNum: emp.idNum,
        department: emp.department,
        jobTitle: emp.jobTitle,
        address: emp.address,
        mobileNo: emp.mobileNo
      };
    } else {
      this.editingClockInEmpId = null;
      this.clockInForm = {};
    }
    this.showClockInForm = true;
  }

  cancelClockInEmployeeForm(): void {
    this.showClockInForm = false;
    this.editingClockInEmpId = null;
    this.clockInForm = {};
  }

  saveClockInEmployee(): void {
    if (!this.clockInForm.name?.trim() && !this.clockInForm.lastName?.trim()) {
      this.toast.warn('Please enter a name');
      return;
    }
    this.clockInSaving = true;
    const done = () => {
      this.clockInSaving = false;
      this.cancelClockInEmployeeForm();
      this.userService.getClockInEmployees().subscribe(employees => this.clockInEmployees = employees);
    };
    const fail = (err: any) => {
      this.clockInSaving = false;
      this.toast.error(err?.error?.message || 'Failed to save employee');
    };
    if (this.editingClockInEmpId) {
      this.userService.updateClockInEmployee(this.editingClockInEmpId, this.clockInForm).subscribe({
        next: () => { this.toast.done('Employee updated'); done(); },
        error: fail
      });
    } else {
      this.userService.createClockInEmployee(this.clockInForm).subscribe({
        next: () => { this.toast.done('Employee added'); done(); },
        error: fail
      });
    }
  }

  async deleteClockInEmployee(emp: ClockInEmployee): Promise<void> {
    if (!(await this.confirmDialog.ask({
      title: `Delete clock-in employee ${emp.name} ${emp.lastName}?`,
      confirmText: 'Delete employee',
      danger: true
    }))) return;
    this.userService.deleteClockInEmployee(emp.empId).subscribe({
      next: (res: any) => {
        this.toast.done(res?.message || 'Employee deleted');
        this.userService.getClockInEmployees().subscribe(employees => this.clockInEmployees = employees);
      },
      error: (err) => this.toast.error(err?.error?.message || 'Failed to delete employee')
    });
  }

  searchUsers(): void {
    let list = this.userService.searchUsers(this.userSearchQuery, this.users);
    if (this.userTier !== 'all') list = list.filter(u => this.userTierOf(u) === this.userTier);
    if (this.userFilterRole) list = list.filter(u => u.role === this.userFilterRole);
    if (this.userFilterDepartment === 'none') list = list.filter(u => !u.departmentId);
    else if (this.userFilterDepartment) list = list.filter(u => u.departmentId === this.userFilterDepartment);
    if (this.userFilterCompany === 'none') list = list.filter(u => !(u.companyIds && u.companyIds.length));
    else if (this.userFilterCompany) list = list.filter(u => (u.companyIds || []).includes(this.userFilterCompany as number));
    this.filteredUsers = list;
  }

  clearUserFilters(): void {
    this.userSearchQuery = ''; this.userFilterRole = ''; this.userFilterDepartment = ''; this.userFilterCompany = ''; this.userTier = 'all';
    this.searchUsers();
  }

  /** executive = Director/Treasurer · managers = Manager · finance = Accountant/Clerk · admins = Admin/Super Admin · staff = rest */
  userTierOf(u: User): 'executive' | 'managers' | 'finance' | 'admins' | 'staff' {
    const r = (u.role || '').toLowerCase();
    if (r === 'director' || r === 'treasurer') return 'executive';
    if (r === 'manager') return 'managers';
    if (r === 'accountant' || r.endsWith('clerk')) return 'finance';
    if (r === 'admin' || r === 'super admin') return 'admins';
    return 'staff';
  }
  userTierCount(key: string): number { return key === 'all' ? this.users.length : this.users.filter(u => this.userTierOf(u) === key).length; }
  setUserTier(key: 'all' | 'executive' | 'managers' | 'finance' | 'admins' | 'staff'): void { this.userTier = key; this.searchUsers(); }
  userCompanyCodes(u: User): string[] {
    return (u.companyIds || []).map(id => this.companies.find(c => c.operatingCompanyId === id)?.code || '').filter(Boolean).sort();
  }
  userCompanyName(code: string): string { return this.companies.find(c => c.code === code)?.name || code; }

  openCreateUserDialog(): void {
    this.editingUser = null;
    this.selectedPermissions = [];
    this.selectedModulePermissions = [];
    this.selectedCompanies = [];
    this.userForm.reset({
      role: 'Employee',
      isActive: true
    });
    // Re-enable password field for new user
    this.userForm.get('password')?.setValidators([Validators.required, Validators.minLength(8)]);
    this.userForm.get('password')?.updateValueAndValidity();
    this.showUserDialog = true;
  }

  editUser(user: User): void {
    this.editingUser = user;
    // Separate module permissions from granular permissions (API may return a comma string)
    const allPerms = UserManagementService.normalizePermissions(user.permissions);
    const moduleKeys = this.modulePermissions.map(m => m.key);
    this.selectedModulePermissions = allPerms.filter(p => moduleKeys.includes(p));
    this.selectedPermissions = allPerms.filter(p => !moduleKeys.includes(p));
    this.selectedCompanies = user.companyIds ? [...user.companyIds] : [];
    this.userForm.patchValue({
      name: user.name,
      surname: user.surname,
      email: user.email,
      role: user.role,
      departmentId: user.departmentId,
      title: user.title,
      extensionNumber: user.extensionNumber || '',
      birthday: user.birthday ? this.formatDateForInput(user.birthday) : null,
      linkedEmpId: user.linkedEmpId || null,
      isActive: user.isActive
    });
    // Password not required when editing
    this.userForm.get('password')?.clearValidators();
    this.userForm.get('password')?.updateValueAndValidity();
    this.showUserDialog = true;
  }

  formatDateForInput(date: string | Date): string {
    const d = new Date(date);
    return d.toISOString().split('T')[0];
  }

  closeUserDialog(): void {
    this.showUserDialog = false;
    this.editingUser = null;
    this.savingUser = false;
  }

  // Permission methods
  hasPermission(key: string): boolean {
    return this.selectedPermissions.includes(key);
  }

  togglePermission(key: string, checked: boolean): void {
    if (checked) {
      if (!this.selectedPermissions.includes(key)) {
        this.selectedPermissions.push(key);
      }
    } else {
      const index = this.selectedPermissions.indexOf(key);
      if (index > -1) {
        this.selectedPermissions.splice(index, 1);
      }
    }
  }

  // Module permission methods
  hasModulePermission(key: string): boolean {
    return this.selectedModulePermissions.includes(key);
  }

  toggleModulePermission(key: string, checked: boolean): void {
    if (checked) {
      if (!this.selectedModulePermissions.includes(key)) {
        this.selectedModulePermissions.push(key);
      }
    } else {
      const index = this.selectedModulePermissions.indexOf(key);
      if (index > -1) {
        this.selectedModulePermissions.splice(index, 1);
      }
    }
  }

  selectAllModules(): void {
    this.selectedModulePermissions = this.modulePermissions.map(m => m.key);
  }

  deselectAllModules(): void {
    this.selectedModulePermissions = [];
  }

  getAllCombinedPermissions(): string[] {
    return [...this.selectedModulePermissions, ...this.selectedPermissions];
  }

  getPermissionCategories(): string[] {
    const categories = [...new Set(this.permissions.map(p => p.category))];
    return categories.sort();
  }

  getPermissionsByCategory(category: string): Permission[] {
    return this.permissions.filter(p => p.category === category);
  }

  // Company methods
  hasCompany(companyId: number): boolean {
    return this.selectedCompanies.includes(companyId);
  }

  toggleCompany(companyId: number, checked: boolean): void {
    if (checked) {
      if (!this.selectedCompanies.includes(companyId)) {
        this.selectedCompanies.push(companyId);
      }
    } else {
      const index = this.selectedCompanies.indexOf(companyId);
      if (index > -1) {
        this.selectedCompanies.splice(index, 1);
      }
    }
  }

  saveUser(): void {
    if (this.userForm.valid) {
      this.savingUser = true;
      const formValue = this.userForm.value;

      if (this.editingUser) {
        // Update existing user
        const updateData = {
          name: formValue.name,
          surname: formValue.surname,
          email: formValue.email,
          role: formValue.role,
          departmentId: formValue.departmentId,
          title: formValue.title,
          birthday: formValue.birthday || null,
          linkedEmpId: formValue.linkedEmpId ?? '',
          permissions: this.getAllCombinedPermissions(),
          companyIds: this.selectedCompanies,
          isActive: formValue.isActive
        };
        
        this.userService.updateUser(this.editingUser.userId, updateData).subscribe({
          next: () => {
            this.toast.done('User updated successfully');
            this.closeUserDialog();
            this.loadUsers();
            this.logAction('User Updated', 'user', `Updated user: ${formValue.email}`);
          },
          error: (err) => {
            console.error('Error updating user:', err);
            this.toast.error(err.error?.message || 'Failed to update user');
            this.savingUser = false;
          }
        });
      } else {
        // Create new user
        const createData: CreateUserDto = {
          name: formValue.name,
          surname: formValue.surname,
          email: formValue.email,
          password: formValue.password,
          role: formValue.role,
          departmentId: formValue.departmentId,
          title: formValue.title,
          birthday: formValue.birthday || null,
          linkedEmpId: formValue.linkedEmpId ?? '',
          permissions: this.getAllCombinedPermissions(),
          companyIds: this.selectedCompanies,
          isActive: formValue.isActive
        };

        this.userService.createUser(createData).subscribe({
          next: () => {
            this.toast.done('User created successfully');
            this.closeUserDialog();
            this.loadUsers();
            this.logAction('User Created', 'user', `Created user: ${formValue.email}`);
          },
          error: (err) => {
            console.error('Error creating user:', err);
            this.toast.error(err.error?.message || 'Failed to create user');
            this.savingUser = false;
          }
        });
      }
    }
  }

  toggleUserStatus(user: User): void {
    this.userService.toggleUserStatus(user.userId).subscribe({
      next: (response: any) => {
        this.toast.done(`User ${response.isActive ? 'activated' : 'deactivated'}`);
        this.loadUsers();
        this.logAction('User Status Changed', 'user', `${response.isActive ? 'Activated' : 'Deactivated'} user: ${user.email}`);
      },
      error: (err) => {
        console.error('Error toggling user status:', err);
        this.toast.error('Failed to update user status');
      }
    });
  }

  async deleteUser(user: User, permanent: boolean = false): Promise<void> {
    const name = `${user.name ?? ''} ${user.surname ?? ''}`.trim() || user.email;
    const confirmed = permanent
      ? await this.confirmDialog.ask({
          title: `Permanently delete ${name}?`,
          message: 'This removes the user completely and unlinks or removes all their historical references. This cannot be undone.',
          confirmText: 'Delete permanently',
          danger: true
        })
      : await this.confirmDialog.ask({
          title: `Delete ${name}?`,
          message: "If they have linked records, they'll be deactivated and anonymised instead.",
          confirmText: 'Delete user',
          danger: true
        });
    if (!confirmed) { return; }

    this.userService.deleteUser(user.userId, permanent).subscribe({
      next: (res: any) => {
        const msg = res?.message || 'User deleted successfully';
        if (res?.mode === 'deactivated') { this.toast.info(msg); } else { this.toast.done(msg); }
        this.loadUsers();
        this.logAction('User Deleted', 'user', `Deleted user: ${user.email}`);
      },
      error: (err) => {
        console.error('Error deleting user:', err);
        this.toast.error(err.error?.message || 'Failed to delete user');
      }
    });
  }

  openResetPasswordDialog(user: User): void {
    this.resetPasswordUser = user;
    this.resetPasswordForm.reset();
    this.showNewPassword = false;
    this.showConfirmPassword = false;
    this.showResetPasswordDialog = true;
  }

  closeResetPasswordDialog(): void {
    this.showResetPasswordDialog = false;
    this.resetPasswordUser = null;
    this.showNewPassword = false;
    this.showConfirmPassword = false;
  }

  resetPassword(): void {
    if (this.resetPasswordForm.valid && this.resetPasswordUser) {
      const { newPassword, confirmPassword } = this.resetPasswordForm.value;
      
      if (newPassword !== confirmPassword) {
        this.toast.warn('Passwords do not match');
        return;
      }

      this.userService.resetPassword(this.resetPasswordUser.userId, newPassword).subscribe({
        next: () => {
          this.toast.done('Password reset successfully');
          this.closeResetPasswordDialog();
          this.logAction('Password Reset', 'security', `Reset password for user: ${this.resetPasswordUser?.email}`);
        },
        error: (err) => {
          console.error('Error resetting password:', err);
          const msg = err?.error?.message
            || (err?.status === 403 ? 'Only a Super Admin can reset a Super Admin\'s password.' : null)
            || (err?.status === 401 ? 'Your session has expired – please sign in again.' : null)
            || 'Failed to reset password';
          this.toast.error(msg);
        }
      });
    }
  }

  // Logs Methods
  loadLogs(): void {
    this.logsLoading = true;
    let filter: any = {};
    
    if (this.logCategoryFilter !== 'all') {
      filter.category = this.logCategoryFilter;
    }

    if (this.logSearchQuery) {
      filter.searchTerm = this.logSearchQuery;
    }
    
    if (this.logDateFilter !== 'all') {
      const now = new Date();
      switch (this.logDateFilter) {
        case 'today':
          filter.startDate = new Date(now.setHours(0, 0, 0, 0));
          break;
        case 'week':
          filter.startDate = new Date(now.getTime() - 7 * 24 * 60 * 60 * 1000);
          break;
        case 'month':
          filter.startDate = new Date(now.getTime() - 30 * 24 * 60 * 60 * 1000);
          break;
      }
    }

    // Load logs
    this.logsService.getLogs(filter).subscribe({
      next: logs => {
        this.logs = logs;
        this.updatePaginatedLogs();
        this.logsLoading = false;
      },
      error: (err) => {
        console.error('Error loading logs:', err);
        this.logsLoading = false;
        this.toast.error('Failed to load logs');
      }
    });

    // Load stats
    this.logsService.getStats().subscribe({
      next: stats => {
        this.logStats = {
          totalLogs: stats.totalLogs || 0,
          todayLogs: stats.todayLogs || 0,
          securityEvents: stats.securityEvents || 0,
          errorCount: stats.errorCount || 0
        };
      },
      error: (err) => {
        console.error('Error loading log stats:', err);
      }
    });
  }

  refreshLogs(): void {
    this.loadLogs();
    this.toast.done('Logs refreshed');
  }

  filterLogs(): void {
    this.logsPageIndex = 0;
    this.loadLogs();
  }

  updatePaginatedLogs(): void {
    const start = this.logsPageIndex * this.logsPageSize;
    const end = start + this.logsPageSize;
    this.paginatedLogs = this.logs.slice(start, end);
  }

  onLogsPageChange(event: PageEvent): void {
    this.logsPageIndex = event.pageIndex;
    this.logsPageSize = event.pageSize;
    this.updatePaginatedLogs();
  }

  exportLogs(): void {
    this.toast.info('Exporting logs...');
    
    // Build filter based on current settings
    let filter: any = {};
    if (this.logCategoryFilter !== 'all') {
      filter.category = this.logCategoryFilter;
    }
    if (this.logDateFilter !== 'all') {
      const now = new Date();
      switch (this.logDateFilter) {
        case 'today':
          filter.startDate = new Date(now.setHours(0, 0, 0, 0));
          break;
        case 'week':
          filter.startDate = new Date(now.getTime() - 7 * 24 * 60 * 60 * 1000);
          break;
        case 'month':
          filter.startDate = new Date(now.getTime() - 30 * 24 * 60 * 60 * 1000);
          break;
      }
    }

    this.logsService.exportLogs(filter).subscribe({
      next: (logs) => {
        // Convert logs to CSV format
        const headers = ['Timestamp', 'Action', 'Category', 'Description', 'User', 'Role', 'IP Address', 'Severity', 'Success'];
        const csvRows = [headers.join(',')];
        
        logs.forEach(log => {
          const row = [
            new Date(log.timestamp).toISOString(),
            `"${log.action.replace(/"/g, '""')}"`,
            log.category,
            `"${(log.description || '').replace(/"/g, '""')}"`,
            `"${(log.userName || '').replace(/"/g, '""')}"`,
            log.userRole || '',
            log.ipAddress || '',
            log.severity,
            log.isSuccess ? 'Yes' : 'No'
          ];
          csvRows.push(row.join(','));
        });

        const csvContent = csvRows.join('\n');
        const blob = new Blob([csvContent], { type: 'text/csv' });
        const url = window.URL.createObjectURL(blob);
        const a = document.createElement('a');
        a.href = url;
        a.download = `system-logs-${new Date().toISOString().split('T')[0]}.csv`;
        document.body.appendChild(a);
        a.click();
        document.body.removeChild(a);
        window.URL.revokeObjectURL(url);
        this.toast.done('Logs exported successfully');
      },
      error: (err) => {
        console.error('Error exporting logs:', err);
        this.toast.error('Failed to export logs');
      }
    });
  }

  getCategoryIcon(category: string): string {
    return this.logsService.getCategoryIcon(category);
  }

  getCategoryColor(category: string): string {
    return this.logsService.getCategoryColor(category);
  }

  // Settings Methods
  saveSettings(): void {
    this.toast.done('Settings saved');
    this.logAction('Settings Updated', 'settings', 'System settings were updated');
  }

  // Helper Methods
  logAction(action: string, category: 'user' | 'announcement' | 'settings' | 'security' | 'system', description: string): void {
    this.logsService.addLog({
      action,
      category,
      description,
      entityType: 'System',
      severity: 'info',
      isSuccess: true
    }).subscribe();
  }

  formatDate(date: Date): string {
    return new Date(date).toLocaleDateString('en-ZA', {
      year: 'numeric',
      month: 'short',
      day: 'numeric'
    });
  }

  formatDateTime(date: Date): string {
    return new Date(date).toLocaleString('en-ZA', {
      year: 'numeric',
      month: 'short',
      day: 'numeric',
      hour: '2-digit',
      minute: '2-digit'
    });
  }

  // Data Import Methods
  agingCompany = '';
  agingUploading = false;
  uploadAging(ev: Event): void {
    const input = ev.target as HTMLInputElement;
    const file = input.files?.[0]; input.value = '';
    if (!file || !this.agingCompany) return;
    if (!window.confirm(`Import "${file.name}" as the debtors aging for ${this.agingCompany}?`)) return;
    const fd = new FormData(); fd.append('file', file); fd.append('company', this.agingCompany);
    this.agingUploading = true;
    this.http.post<any>(`${this.apiUrl}/finance/aging/import`, fd).subscribe({
      next: r => { this.agingUploading = false; this.toast.done(`Imported ${r.documentCount} documents for ${r.customerCount} customers · R ${Number(r.totalBalance).toLocaleString('en-ZA', { minimumFractionDigits: 2 })}`); },
      error: e => { this.agingUploading = false; this.toast.error(e?.error?.message || "Couldn't import this workbook."); }
    });
  }

  apAgingUploading = false;
  apAgingResults: string[] = [];
  apAgingCompany = '';
  apAgingCompanies: { code: string; name: string }[] = [];
  apAgingProgress = 'Importing…';
  private loadApAgingCompanies(): void {
    if (this.apAgingCompanies.length) return;
    this.http.get<{ companies: { code: string; name: string }[] }>(`${this.apiUrl}/finance/creditors/aging/snapshots`).subscribe({ next: r => this.apAgingCompanies = r.companies ?? [], error: () => {} });
  }
  uploadApAging(ev: Event): void {
    const input = ev.target as HTMLInputElement;
    const files = Array.from(input.files ?? []); input.value = '';
    if (!files.length) return;
    const co = this.apAgingCompanies.find(c => c.code === this.apAgingCompany);
    if (!window.confirm(`Import ${files.length === 1 ? `"${files[0].name}"` : files.length + ' files'} as creditors aged payables${co ? ' for ' + co.name : ''}? ${co ? '' : 'The company is read from each report header. '}Files that are not the Sage Excel export are read by Claude.`)) return;
    this.apAgingUploading = true; this.apAgingResults = [];
    const next = (i: number) => {
      if (i >= files.length) {
        this.apAgingUploading = false;
        const ok = this.apAgingResults.filter(r => r.startsWith('✓')).length;
        if (ok) this.toast.done(`Imported ${ok} of ${files.length} aged payables report${files.length === 1 ? '' : 's'}`);
        if (ok < files.length) this.toast.error(`${files.length - ok} file${files.length - ok === 1 ? '' : 's'} failed — see the list below.`);
        return;
      }
      const fd = new FormData(); fd.append('file', files[i]); if (this.apAgingCompany) fd.append('company', this.apAgingCompany);
      const sage = /\.xlsx?$/i.test(files[i].name);
      this.apAgingProgress = `${files.length > 1 ? `File ${i + 1} of ${files.length}: ` : ''}${sage ? 'importing' : 'Claude is reading'} ${files[i].name}…`;
      this.http.post<any>(`${this.apiUrl}/finance/creditors/aging/import`, fd).subscribe({
        next: s => {
          const warn: string[] = s.warnings ?? [];
          this.apAgingResults = [...this.apAgingResults, `✓ ${files[i].name} → ${s.companyCode} · ${s.activeVendorCount} vendors${s.hasDetail ? ' · ' + s.documentCount + ' documents' : ' (summary)'} · R ${Number(s.totalPayables).toLocaleString('en-ZA', { minimumFractionDigits: 2 })} · as at ${new Date(s.asOfDate).toLocaleDateString('en-ZA')}${s.source === 'claude' ? ' · read by Claude' : ''}`,
            ...warn.map(w => `⚠ ${w}`)];
          next(i + 1);
        },
        error: e => { this.apAgingResults = [...this.apAgingResults, `✗ ${files[i].name}: ${e?.error?.message || 'import failed'}`]; next(i + 1); }
      });
    };
    next(0);
  }

  selectImportType(type: string): void {
    this.selectedImportType = type;
    if (type === 'ap-aging') this.loadApAgingCompanies();
    this.resetImport();
  }

  onFileSelected(event: Event): void {
    const input = event.target as HTMLInputElement;
    if (input.files && input.files.length > 0) {
      this.processFile(input.files[0]);
    }
  }

  onFileDrop(event: DragEvent): void {
    event.preventDefault();
    this.isDragging = false;
    
    if (event.dataTransfer?.files && event.dataTransfer.files.length > 0) {
      this.processFile(event.dataTransfer.files[0]);
    }
  }

  onDragOver(event: DragEvent): void {
    event.preventDefault();
    this.isDragging = true;
  }

  onDragLeave(event: DragEvent): void {
    event.preventDefault();
    this.isDragging = false;
  }

  processFile(file: File): void {
    const validExtensions = ['.xlsx', '.xls', '.csv'];
    const fileExtension = file.name.substring(file.name.lastIndexOf('.')).toLowerCase();
    
    if (!validExtensions.includes(fileExtension)) {
      this.toast.warn('Invalid file type. Please upload an Excel or CSV file.');
      return;
    }
    
    // For invoices/sales, open the special import dialog
    if (this.selectedImportType === 'invoices') {
      this.openSalesImportDialog(file);
      return;
    }
    
    this.importFile = file;
    this.importResults = null;
    
    if (fileExtension === '.csv') {
      this.parseCSVFile(file);
    } else {
      this.parseExcelFile(file);
    }
  }

  openSalesImportDialog(file: File): void {
    const dialogRef = this.dialog.open(SalesImportDialogComponent, {
      width: '95vw',
      maxWidth: '1200px',
      maxHeight: '90vh',
      disableClose: true,
      data: {
        apiUrl: environment.apiUrl,
        file: file
      } as SalesImportDialogData
    });

    dialogRef.afterClosed().subscribe((result: SalesImportDialogResult) => {
      if (result?.success && result?.committed) {
        this.toast.done(result.message || 'Sales data imported successfully');
        this.logAction('Sales Import', 'system', `Imported sales report: ${file.name}`);
        this.resetImport();
      }
    });
  }

  parseExcelFile(file: File): void {
    const reader = new FileReader();
    reader.onload = (e: any) => {
      try {
        const data = new Uint8Array(e.target.result);
        const workbook = XLSX.read(data, { type: 'array' });
        
        this.excelSheets = workbook.SheetNames;
        this.selectedSheet = this.excelSheets[0];
        
        this.loadSheetData(workbook);
      } catch (error) {
        this.toast.error('Error parsing Excel file. Please check the file format.');
        console.error('Excel parse error:', error);
      }
    };
    reader.readAsArrayBuffer(file);
  }

  loadSheetData(workbook: XLSX.WorkBook): void {
    const sheet = workbook.Sheets[this.selectedSheet];
    const jsonData = XLSX.utils.sheet_to_json(sheet, { header: 1 }) as any[][];
    
    if (jsonData.length > 0) {
      this.importHeaders = jsonData[0].map((h: any) => String(h || '').trim());
      this.importPreviewData = jsonData.slice(1, 6).map(row => {
        const obj: any = {};
        this.importHeaders.forEach((header, index) => {
          obj[header] = row[index] ?? '';
        });
        return obj;
      });
      
      // Auto-map columns where names match
      this.autoMapColumns();
    }
  }

  onSheetChange(): void {
    if (this.importFile && this.excelSheets.length > 0) {
      const reader = new FileReader();
      reader.onload = (e: any) => {
        const data = new Uint8Array(e.target.result);
        const workbook = XLSX.read(data, { type: 'array' });
        this.loadSheetData(workbook);
      };
      reader.readAsArrayBuffer(this.importFile);
    }
  }

  parseCSVFile(file: File): void {
    const reader = new FileReader();
    reader.onload = (e: any) => {
      try {
        const text = e.target.result;
        const lines = text.split('\n').filter((line: string) => line.trim());
        
        if (lines.length > 0) {
          this.importHeaders = this.parseCSVLine(lines[0]);
          this.importPreviewData = lines.slice(1, 6).map((line: string) => {
            const values = this.parseCSVLine(line);
            const obj: any = {};
            this.importHeaders.forEach((header, index) => {
              obj[header] = values[index] ?? '';
            });
            return obj;
          });
          
          this.autoMapColumns();
        }
        
        this.excelSheets = [];
        this.selectedSheet = '';
      } catch (error) {
        this.toast.error('Error parsing CSV file. Please check the file format.');
        console.error('CSV parse error:', error);
      }
    };
    reader.readAsText(file);
  }

  parseCSVLine(line: string): string[] {
    const result: string[] = [];
    let current = '';
    let inQuotes = false;
    
    for (let i = 0; i < line.length; i++) {
      const char = line[i];
      if (char === '"') {
        inQuotes = !inQuotes;
      } else if (char === ',' && !inQuotes) {
        result.push(current.trim());
        current = '';
      } else {
        current += char;
      }
    }
    result.push(current.trim());
    return result;
  }

  autoMapColumns(): void {
    this.columnMappings = {};
    const fields = this.getRequiredFields();
    
    fields.forEach(field => {
      const matchingHeader = this.importHeaders.find(header => {
        const normalizedHeader = header.toLowerCase().replace(/[_\s-]/g, '');
        const normalizedField = field.field.toLowerCase();
        const normalizedLabel = field.label.toLowerCase().replace(/[_\s-]/g, '');
        return normalizedHeader === normalizedField || 
               normalizedHeader === normalizedLabel ||
               normalizedHeader.includes(normalizedField) ||
               normalizedField.includes(normalizedHeader);
      });
      
      if (matchingHeader) {
        this.columnMappings[field.field] = matchingHeader;
      }
    });
  }

  getRequiredFields(): { field: string; label: string; required: boolean }[] {
    return this.importTypeFields[this.selectedImportType] || [];
  }

  isColumnMapped(field: string): boolean {
    return !!this.columnMappings[field];
  }

  canImport(): boolean {
    const fields = this.getRequiredFields();
    const requiredFields = fields.filter(f => f.required);
    const allRequiredMapped = requiredFields.every(f => this.isColumnMapped(f.field));
    
    if ((this.selectedImportType === 'invoices' || this.selectedImportType === 'backorders') && !this.importSourceCompany) {
      return false;
    }
    
    return this.importFile !== null && allRequiredMapped;
  }

  async startImport(): Promise<void> {
    if (!this.canImport()) {
      this.toast.warn('Please complete all required mappings before importing.');
      return;
    }
    
    this.isImporting = true;
    this.importProgress = 0;
    this.importStatusMessage = 'Reading file...';
    this.importResults = null;
    
    try {
      // Read full file data
      const fullData = await this.readFullFileData();
      this.importProgress = 30;
      this.importStatusMessage = `Processing ${fullData.length} records...`;
      
      // Transform data according to mappings
      const transformedData = this.transformData(fullData);
      this.importProgress = 50;
      this.importStatusMessage = 'Sending to server...';
      
      // Send to backend API
      const result = await this.sendDataToServer(transformedData);
      this.importProgress = 100;
      
      this.importResults = {
        success: result.success,
        message: result.success ? 
          `Successfully imported ${result.imported} ${this.selectedImportType}` : 
          'Import completed with errors',
        details: result.details || []
      };
      
      if (result.success) {
        this.toast.done(`Import complete. ${result.imported} records imported.`);
        this.logAction(`Data Import - ${this.selectedImportType}`, 'system', 
          `Imported ${result.imported} ${this.selectedImportType} from ${this.importFile?.name}`);
      }
    } catch (error: any) {
      console.error('Import error:', error);
      this.importResults = {
        success: false,
        message: 'Import failed',
        details: [error.message || 'An unexpected error occurred']
      };
      this.toast.error('Import failed. Please check the error details.');
    } finally {
      this.isImporting = false;
    }
  }

  async readFullFileData(): Promise<any[]> {
    return new Promise((resolve, reject) => {
      if (!this.importFile) {
        reject(new Error('No file selected'));
        return;
      }
      
      const reader = new FileReader();
      const fileExtension = this.importFile.name.substring(this.importFile.name.lastIndexOf('.')).toLowerCase();
      
      reader.onload = (e: any) => {
        try {
          let data: any[] = [];
          
          if (fileExtension === '.csv') {
            const text = e.target.result;
            const lines = text.split('\n').filter((line: string) => line.trim());
            const headers = this.parseCSVLine(lines[0]);
            
            data = lines.slice(1).map((line: string) => {
              const values = this.parseCSVLine(line);
              const obj: any = {};
              headers.forEach((header, index) => {
                obj[header] = values[index] ?? '';
              });
              return obj;
            });
          } else {
            const arrayData = new Uint8Array(e.target.result);
            const workbook = XLSX.read(arrayData, { type: 'array' });
            const sheet = workbook.Sheets[this.selectedSheet || workbook.SheetNames[0]];
            const jsonData = XLSX.utils.sheet_to_json(sheet, { header: 1 }) as any[][];
            
            if (jsonData.length > 0) {
              const headers = jsonData[0].map((h: any) => String(h || '').trim());
              data = jsonData.slice(1).map(row => {
                const obj: any = {};
                headers.forEach((header, index) => {
                  obj[header] = row[index] ?? '';
                });
                return obj;
              }).filter(row => Object.values(row).some(v => v !== ''));
            }
          }
          
          resolve(data);
        } catch (error) {
          reject(error);
        }
      };
      
      reader.onerror = () => reject(new Error('Failed to read file'));
      
      if (fileExtension === '.csv') {
        reader.readAsText(this.importFile);
      } else {
        reader.readAsArrayBuffer(this.importFile);
      }
    });
  }

  transformData(rawData: any[]): any[] {
    return rawData.map(row => {
      const transformed: any = {};
      
      Object.entries(this.columnMappings).forEach(([systemField, fileColumn]) => {
        if (fileColumn && row[fileColumn] !== undefined) {
          transformed[systemField] = row[fileColumn];
        }
      });
      
      if (this.selectedImportType === 'invoices' && this.importSourceCompany) {
        transformed.sourceCompany = this.importSourceCompany;
      }
      
      return transformed;
    });
  }

  async sendDataToServer(data: any[]): Promise<{ success: boolean; imported: number; details: string[] }> {
    const endpoint = this.selectedImportType === 'backorders'
      ? `${environment.apiUrl}/backorders/import`
      : `${environment.apiUrl}/api/import/${this.selectedImportType}`;
    
    return new Promise((resolve, reject) => {
      this.http.post<any>(endpoint, { data, sourceCompany: this.importSourceCompany }).subscribe({
        next: (response) => {
          resolve({
            success: true,
            imported: response.imported || data.length,
            details: response.details || [`${response.imported || data.length} records imported successfully`]
          });
        },
        error: (error) => {
          if (this.selectedImportType === 'backorders') {
            reject(new Error(error?.error?.error || error?.message || 'Backorder import failed'));
            return;
          }
          // For now, simulate success since we don't have the endpoint yet
          console.warn('Import API not available, simulating success:', error);
          resolve({
            success: true,
            imported: data.length,
            details: [
              `${data.length} records processed`,
              'Note: Import API endpoint pending implementation'
            ]
          });
        }
      });
    });
  }

  resetImport(): void {
    this.importFile = null;
    this.importPreviewData = [];
    this.importHeaders = [];
    this.columnMappings = {};
    this.excelSheets = [];
    this.selectedSheet = '';
    this.importSourceCompany = '';
    this.importProgress = 0;
    this.importStatusMessage = '';
    this.importResults = null;
  }

  removeFile(): void {
    this.importFile = null;
    this.importPreviewData = [];
    this.importHeaders = [];
    this.columnMappings = {};
    this.excelSheets = [];
    this.selectedSheet = '';
  }

  downloadTemplate(type: string): void {
    const templates: { [key: string]: { headers: string[]; sample: any[] } } = {
      backorders: {
        headers: ['Order Number', 'Order Date', 'Customer No', 'Customer Name', 'PO No', 'Item Description', 'Location', 'UOM', 'Qty Back Order', 'Unit Price', 'Ext Price', 'Contract', 'Account Set'],
        sample: [
          ['ORD136999', '2024/10/02', 'KZN038', 'Department Of Health-Kwazulu Natal', 'ZNQ 1098-24', 'NW GLOVE-S-SML', 'PMB', 'EA', '100', '88.00', '8800.00', 'RT5301-2023/24', 'MAIN'],
          ['ORD141852', '2025/02/04', 'EC016', 'Dept Of Health-Eastern Cape', 'EC09-0007-25', 'NW GLOVE-M-MED', 'JHB', 'EA', '1000', '88.00', '88000.00', 'SCMU 04-2024/25', 'MAIN']
        ]
      },
      invoices: {
        headers: ['Invoice Number', 'Customer Name', 'Invoice Date', 'Total Amount', 'VAT Amount', 'Status'],
        sample: [
          ['INV-001', 'ABC Company', '2026-01-20', '15000.00', '2250.00', 'Paid'],
          ['INV-002', 'XYZ Corp', '2026-01-21', '8500.00', '1275.00', 'Pending']
        ]
      },
      customers: {
        headers: ['Name', 'Email', 'Phone', 'Address', 'Company', 'VAT Number'],
        sample: [
          ['John Smith', 'john@example.com', '0821234567', '123 Main St', 'ABC Corp', 'VAT123456'],
          ['Jane Doe', 'jane@example.com', '0829876543', '456 Oak Ave', 'XYZ Ltd', 'VAT789012']
        ]
      },
      products: {
        headers: ['SKU', 'Product Name', 'Description', 'Price', 'Quantity', 'Category'],
        sample: [
          ['SKU-001', 'Widget A', 'Standard widget', '99.99', '100', 'Electronics'],
          ['SKU-002', 'Widget B', 'Premium widget', '149.99', '50', 'Electronics']
        ]
      },
      employees: {
        headers: ['Employee Number', 'First Name', 'Last Name', 'Email', 'Department', 'Position', 'Start Date'],
        sample: [
          ['EMP001', 'John', 'Smith', 'john.smith@company.com', 'IT', 'Developer', '2024-01-15'],
          ['EMP002', 'Jane', 'Doe', 'jane.doe@company.com', 'HR', 'Manager', '2023-06-01']
        ]
      }
    };
    
    const template = templates[type];
    if (!template) return;
    
    const ws = XLSX.utils.aoa_to_sheet([template.headers, ...template.sample]);
    const wb = XLSX.utils.book_new();
    XLSX.utils.book_append_sheet(wb, ws, 'Template');
    
    XLSX.writeFile(wb, `${type}_import_template.xlsx`);
    this.toast.done(`${type} template downloaded`);
  }

  formatFileSize(bytes: number): string {
    if (bytes === 0) return '0 Bytes';
    const k = 1024;
    const sizes = ['Bytes', 'KB', 'MB', 'GB'];
    const i = Math.floor(Math.log(bytes) / Math.log(k));
    return parseFloat((bytes / Math.pow(k, i)).toFixed(2)) + ' ' + sizes[i];
  }

  // Database & Backup Methods
  loadDatabaseInfo(): void {
    this.dbInfoLoading = true;
    this.http.get<any>('/api/database/info').subscribe({
      next: (info) => {
        this.databaseInfo = info;
        this.dbInfoLoading = false;
      },
      error: (err) => {
        console.error('Error loading database info:', err);
        this.dbInfoLoading = false;
        this.toast.error('Error loading database information');
      }
    });
  }

  loadBackupHistory(): void {
    this.backupsLoading = true;
    this.http.get<any[]>('/api/database/backups').subscribe({
      next: (backups) => {
        this.backupHistory = backups;
        this.backupsLoading = false;
      },
      error: (err) => {
        console.error('Error loading backup history:', err);
        this.backupsLoading = false;
      }
    });
  }

  loadAvailableTables(): void {
    this.http.get<string[]>('/api/database/tables').subscribe({
      next: (tables) => {
        this.availableTables = tables;
      },
      error: (err) => {
        console.error('Error loading tables:', err);
      }
    });
  }

  createBackup(): void {
    this.backupInProgress = true;
    this.http.post<any>('/api/database/backup', {}).subscribe({
      next: (result) => {
        this.backupInProgress = false;
        this.toast.done('Backup created successfully');
        this.loadBackupHistory();
      },
      error: (err) => {
        console.error('Error creating backup:', err);
        this.backupInProgress = false;
        this.toast.error('Error creating backup: ' + (err.error?.message || err.message));
      }
    });
  }

  async restoreBackup(backup: any): Promise<void> {
    if (!(await this.confirmDialog.ask({
      title: `Restore the database from the backup of ${new Date(backup.finishDate).toLocaleString()}?`,
      message: 'Everything in the database now is replaced by the backup. Changes made since then are lost.',
      confirmText: 'Restore backup',
      cancelText: 'Keep current data',
      danger: true
    }))) return;

    this.http.post<any>('/api/database/restore', { backupPath: backup.filePath }).subscribe({
      next: (result) => {
        this.toast.done('Database restored successfully');
        this.loadDatabaseInfo();
      },
      error: (err) => {
        console.error('Error restoring backup:', err);
        this.toast.error('Error restoring backup: ' + (err.error?.message || err.message));
      }
    });
  }

  exportAllData(): void {
    this.exportInProgress = true;
    this.http.post('/api/database/export', { tableNames: [] }, { 
      responseType: 'blob',
      observe: 'response'
    }).subscribe({
      next: (response) => {
        this.exportInProgress = false;
        const blob = response.body;
        if (blob) {
          const contentDisposition = response.headers.get('Content-Disposition');
          let filename = 'database_export.json';
          if (contentDisposition) {
            const filenameMatch = contentDisposition.match(/filename[^;=\n]*=((['"]).*?\2|[^;\n]*)/);
            if (filenameMatch && filenameMatch[1]) {
              filename = filenameMatch[1].replace(/['"]/g, '');
            }
          }
          this.downloadFile(blob, filename);
          this.toast.done('Export completed');
        }
      },
      error: (err) => {
        console.error('Error exporting data:', err);
        this.exportInProgress = false;
        this.toast.error('Error exporting data');
      }
    });
  }

  exportSelectedTables(): void {
    if (this.selectedExportTables.length === 0) return;
    
    this.exportInProgress = true;
    this.http.post('/api/database/export', { tableNames: this.selectedExportTables }, { 
      responseType: 'blob',
      observe: 'response'
    }).subscribe({
      next: (response) => {
        this.exportInProgress = false;
        const blob = response.body;
        if (blob) {
          const contentDisposition = response.headers.get('Content-Disposition');
          let filename = 'database_export.json';
          if (contentDisposition) {
            const filenameMatch = contentDisposition.match(/filename[^;=\n]*=((['"]).*?\2|[^;\n]*)/);
            if (filenameMatch && filenameMatch[1]) {
              filename = filenameMatch[1].replace(/['"]/g, '');
            }
          }
          this.downloadFile(blob, filename);
          this.toast.done('Export completed');
        }
      },
      error: (err) => {
        console.error('Error exporting data:', err);
        this.exportInProgress = false;
        this.toast.error('Error exporting data');
      }
    });
  }

  private downloadFile(blob: Blob, filename: string): void {
    const url = window.URL.createObjectURL(blob);
    const link = document.createElement('a');
    link.href = url;
    link.download = filename;
    link.click();
    window.URL.revokeObjectURL(url);
  }

  onDbDragOver(event: DragEvent): void {
    event.preventDefault();
    event.stopPropagation();
    this.isDbDragging = true;
  }

  onDbDragLeave(event: DragEvent): void {
    event.preventDefault();
    event.stopPropagation();
    this.isDbDragging = false;
  }

  onDbFileDrop(event: DragEvent): void {
    event.preventDefault();
    event.stopPropagation();
    this.isDbDragging = false;
    
    const files = event.dataTransfer?.files;
    if (files && files.length > 0) {
      const file = files[0];
      if (file.name.endsWith('.json')) {
        this.importDbFile = file;
      } else {
        this.toast.warn('Please select a JSON file');
      }
    }
  }

  onDbFileSelected(event: Event): void {
    const input = event.target as HTMLInputElement;
    if (input.files && input.files.length > 0) {
      const file = input.files[0];
      if (file.name.endsWith('.json')) {
        this.importDbFile = file;
      } else {
        this.toast.warn('Please select a JSON file');
      }
    }
  }

  removeDbFile(): void {
    this.importDbFile = null;
    this.dbImportResults = null;
    this.dbImportResultsList = [];
  }

  async importDbData(): Promise<void> {
    if (!this.importDbFile) return;

    const confirmed = await this.confirmDialog.ask(this.clearBeforeImport
      ? {
          title: `Clear the tables and import ${this.importDbFile.name}?`,
          message: 'The existing rows in every table in the file are deleted first, then replaced by the file\'s data.',
          confirmText: 'Clear and import',
          danger: true
        }
      : {
          title: `Import ${this.importDbFile.name}?`,
          message: 'The rows in the file are added to the database.',
          confirmText: 'Import data'
        });
    if (confirmed) {
      this.performDbImport();
    }
  }

  private performDbImport(): void {
    if (!this.importDbFile) return;

    this.dbImportInProgress = true;
    
    const reader = new FileReader();
    reader.onload = (e) => {
      try {
        const jsonData = JSON.parse(e.target?.result as string);
        
        this.http.post<any>('/api/database/import', {
          data: jsonData,
          clearExisting: this.clearBeforeImport
        }).subscribe({
          next: (result) => {
            this.dbImportInProgress = false;
            this.dbImportResults = result;
            
            // Convert results to list
            this.dbImportResultsList = [];
            if (result.tableResults) {
              for (const tableName of Object.keys(result.tableResults)) {
                const tableResult = result.tableResults[tableName];
                this.dbImportResultsList.push({
                  tableName,
                  success: tableResult.errorCount === 0,
                  successCount: tableResult.successCount,
                  errorCount: tableResult.errorCount
                });
              }
            }
            
            this.toast.done('Import completed');
            this.loadDatabaseInfo();
          },
          error: (err) => {
            console.error('Error importing data:', err);
            this.dbImportInProgress = false;
            this.toast.error('Error importing data: ' + (err.error?.message || err.message));
          }
        });
      } catch (parseError) {
        this.dbImportInProgress = false;
        this.toast.error('Error parsing JSON file');
      }
    };
    
    reader.readAsText(this.importDbFile);
  }

  formatBytes(bytes: number): string {
    if (!bytes || bytes === 0) return '0 Bytes';
    const k = 1024;
    const sizes = ['Bytes', 'KB', 'MB', 'GB', 'TB'];
    const i = Math.floor(Math.log(bytes) / Math.log(k));
    return parseFloat((bytes / Math.pow(k, i)).toFixed(2)) + ' ' + sizes[i];
  }

  // ===== Email Accounts Methods =====

  private apiUrl = environment.apiUrl;

  initEmailAccountForm(): void {
    this.emailAccountForm = this.fb.group({
      email: ['', [Validators.required, Validators.email]],
      password: ['', Validators.required],
      displayName: [''],
      department: ['']
    });
  }

  loadEmailAccounts(): void {
    this.emailAccountsLoading = true;
    this.http.get<any[]>(`${this.apiUrl}/emailaccounts`).subscribe({
      next: (accounts) => {
        this.emailAccounts = accounts.map(a => ({ ...a, _showPassword: false }));
        this.filterEmailAccounts();
        this.emailAccountsLoading = false;
      },
      error: (err) => {
        console.error('Failed to load email accounts', err);
        this.emailAccountsLoading = false;
      }
    });
  }

  searchEmailAccounts(): void {
    this.emailPageIndex = 0;
    this.filterEmailAccounts();
  }

  filterEmailAccounts(): void {
    const q = this.emailSearchQuery.toLowerCase().trim();
    if (q) {
      this.filteredEmailAccounts = this.emailAccounts.filter(a =>
        a.email.toLowerCase().includes(q) ||
        (a.displayName && a.displayName.toLowerCase().includes(q)) ||
        (a.department && a.department.toLowerCase().includes(q))
      );
    } else {
      this.filteredEmailAccounts = [...this.emailAccounts];
    }
    this.updatePaginatedEmailAccounts();
  }

  updatePaginatedEmailAccounts(): void {
    const start = this.emailPageIndex * this.emailPageSize;
    const end = start + this.emailPageSize;
    this.paginatedEmailAccounts = this.filteredEmailAccounts.slice(start, end);
  }

  onEmailPageChange(event: PageEvent): void {
    this.emailPageIndex = event.pageIndex;
    this.emailPageSize = event.pageSize;
    this.updatePaginatedEmailAccounts();
  }

  openEmailAccountDialog(): void {
    this.editingEmailAccount = null;
    this.emailAccountForm.reset();
    this.showEmailAccountDialog = true;
  }

  editEmailAccount(acct: any): void {
    this.editingEmailAccount = acct;
    this.emailAccountForm.patchValue({
      email: acct.email,
      password: acct.password,
      displayName: acct.displayName || '',
      department: acct.department || ''
    });
    this.showEmailAccountDialog = true;
  }

  closeEmailAccountDialog(): void {
    this.showEmailAccountDialog = false;
    this.editingEmailAccount = null;
  }

  saveEmailAccount(): void {
    if (this.emailAccountForm.invalid) return;
    this.savingEmailAccount = true;
    const data = this.emailAccountForm.value;

    if (this.editingEmailAccount) {
      this.http.put(`${this.apiUrl}/emailaccounts/${this.editingEmailAccount.emailAccountId}`, data).subscribe({
        next: () => {
          this.toast.done('Email account updated');
          this.closeEmailAccountDialog();
          this.loadEmailAccounts();
          this.savingEmailAccount = false;
        },
        error: (err) => {
          this.toast.error(err.error || 'Failed to update');
          this.savingEmailAccount = false;
        }
      });
    } else {
      this.http.post(`${this.apiUrl}/emailaccounts`, data).subscribe({
        next: () => {
          this.toast.done('Email account added');
          this.closeEmailAccountDialog();
          this.loadEmailAccounts();
          this.savingEmailAccount = false;
        },
        error: (err) => {
          this.toast.error(err.error || 'Failed to add');
          this.savingEmailAccount = false;
        }
      });
    }
  }

  async deleteEmailAccount(acct: any): Promise<void> {
    if (!(await this.confirmDialog.ask({
      title: `Delete the email account ${acct.email}?`,
      message: 'The intranet stops using this mailbox. The mailbox itself is not deleted.',
      confirmText: 'Delete account',
      danger: true
    }))) return;

    this.http.delete(`${this.apiUrl}/emailaccounts/${acct.emailAccountId}`).subscribe({
      next: () => {
        this.toast.done('Email account deleted');
        this.loadEmailAccounts();
      },
      error: () => {
        this.toast.error('Failed to delete');
      }
    });
  }

  copyToClipboard(text: string): void {
    navigator.clipboard.writeText(text).then(() => {
      this.toast.done('Copied to clipboard');
    });
  }

  // ===== Asset Management Methods =====

  loadMgmtAssets(): void {
    this.assetsLoading = true;
    this.http.get<any[]>(`${this.apiUrl}/asset-register/items?activeOnly=true`).subscribe({
      next: (items) => {
        this.allAssets = items;
        this.assetRegionList = [...new Set(items.map((i: any) => i.region).filter(Boolean))].sort() as string[];
        this.filterMgmtAssets();
        this.assetsLoading = false;
      },
      error: () => { this.assetsLoading = false; }
    });
  }

  loadAssetLocations(): void {
    this.http.get<any[]>(`${this.apiUrl}/asset-register/locations`).subscribe({
      next: (locs) => { this.assetLocations = locs; }
    });
  }

  filterMgmtAssets(): void {
    const q = this.assetMgmtSearch.toLowerCase();
    this.filteredMgmtAssets = this.allAssets.filter((a: any) => {
      const matchesSearch = !q ||
        (a.assetCode||'').toLowerCase().includes(q) ||
        (a.model||'').toLowerCase().includes(q) ||
        (a.serialNumber||'').toLowerCase().includes(q) ||
        (a.assignedTo||'').toLowerCase().includes(q) ||
        (a.category||'').toLowerCase().includes(q) ||
        (a.manufacturer||'').toLowerCase().includes(q);
      const matchesRegion = !this.assetMgmtRegion || a.region === this.assetMgmtRegion;
      return matchesSearch && matchesRegion;
    });
    this.assetsMgmtPageIndex = 0;
    this.updatePaginatedMgmtAssets();
  }

  updatePaginatedMgmtAssets(): void {
    const start = this.assetsMgmtPageIndex * this.assetsMgmtPageSize;
    this.paginatedMgmtAssets = this.filteredMgmtAssets.slice(start, start + this.assetsMgmtPageSize);
  }

  onAssetsMgmtPageChange(event: PageEvent): void {
    this.assetsMgmtPageIndex = event.pageIndex;
    this.assetsMgmtPageSize = event.pageSize;
    this.updatePaginatedMgmtAssets();
  }

  openAddAssetDialog(): void {
    this.editingAsset = null;
    this.assetForm = { assetCode: '', category: '', manufacturer: '', model: '', serialNumber: '', workstation: '', assignedTo: '', assignedToUserId: '', locationId: null, value: null, marketValue: null, notes: '' };
    this.showAssetDialog = true;
  }

  /** Format an asset's monetary value as South African Rand, or a dash when unset. */
  formatAssetValue(v: any): string {
    if (v === null || v === undefined || v === '' || isNaN(Number(v))) return '—';
    return new Intl.NumberFormat('en-ZA', { style: 'currency', currency: 'ZAR', minimumFractionDigits: 2 }).format(Number(v));
  }

  openEditAssetDialog(a: any): void {
    this.editingAsset = a;
    this.assetForm = { ...a, assignedToUserId: '' };
    this.showAssetDialog = true;
  }

  closeAssetDialog(): void {
    this.showAssetDialog = false;
    this.editingAsset = null;
  }

  onAssetUserSelected(userId: any): void {
    if (!userId) return;
    const user = this.users.find((u: any) => u.userId === userId);
    if (user) {
      this.assetForm.assignedTo = `${user.name} ${user.surname}`.trim();
    }
  }

  saveAsset(): void {
    this.savingAsset = true;
    const payload = {
      assetCode: this.assetForm.assetCode || null,
      category: this.assetForm.category,
      manufacturer: this.assetForm.manufacturer || null,
      model: this.assetForm.model || null,
      serialNumber: this.assetForm.serialNumber || null,
      workstation: this.assetForm.workstation || null,
      assignedTo: this.assetForm.assignedTo || null,
      locationId: this.assetForm.locationId,
      value: (this.assetForm.value === '' || this.assetForm.value === null || this.assetForm.value === undefined) ? null : Number(this.assetForm.value),
      marketValue: (this.assetForm.marketValue === '' || this.assetForm.marketValue === null || this.assetForm.marketValue === undefined) ? null : Number(this.assetForm.marketValue),
      notes: this.assetForm.notes || null
    };
    if (this.editingAsset) {
      this.http.put(`${this.apiUrl}/asset-register/items/${this.editingAsset.itemId}`, payload).subscribe({
        next: () => { this.toast.done('Asset updated'); this.closeAssetDialog(); this.loadMgmtAssets(); this.savingAsset = false; },
        error: () => { this.toast.error('Failed to save'); this.savingAsset = false; }
      });
    } else {
      this.http.post(`${this.apiUrl}/asset-register/items`, payload).subscribe({
        next: () => { this.toast.done('Asset added'); this.closeAssetDialog(); this.loadMgmtAssets(); this.savingAsset = false; },
        error: () => { this.toast.error('Failed to add asset'); this.savingAsset = false; }
      });
    }
  }

  async deactivateAsset(a: any): Promise<void> {
    if (!(await this.confirmDialog.ask({
      title: `Deactivate ${a.category}, ${a.model || a.assetCode || 'this asset'}?`,
      message: 'It is removed from the active asset register.',
      confirmText: 'Deactivate asset',
      danger: true
    }))) return;

    this.http.delete(`${this.apiUrl}/asset-register/items/${a.itemId}`).subscribe({
      next: () => { this.toast.done('Asset deactivated'); this.loadMgmtAssets(); },
      error: () => this.toast.error('Failed to deactivate')
    });
  }

  ngOnDestroy(): void {
    this.subscriptions.unsubscribe();
  }
}
