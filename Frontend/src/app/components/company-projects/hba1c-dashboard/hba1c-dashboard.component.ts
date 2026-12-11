import { Component, OnInit, OnDestroy, Output, EventEmitter, ViewChild, ElementRef, NgZone, inject } from '@angular/core';
import { GoogleMapsLoaderService } from '../../../services/google-maps-loader.service';
import { CommonModule } from '@angular/common';
import { MatCardModule } from '@angular/material/card';
import { MatButtonModule } from '@angular/material/button';
import { MatIconModule } from '@angular/material/icon';
import { MatTabsModule } from '@angular/material/tabs';
import { MatProgressBarModule } from '@angular/material/progress-bar';
import { MatProgressSpinnerModule } from '@angular/material/progress-spinner';
import { MatChipsModule } from '@angular/material/chips';
import { MatTooltipModule } from '@angular/material/tooltip';
import { MatTableModule } from '@angular/material/table';
import { MatSortModule } from '@angular/material/sort';
import { MatBadgeModule } from '@angular/material/badge';
import { MatDividerModule } from '@angular/material/divider';
import { MatFormFieldModule } from '@angular/material/form-field';
import { MatInputModule } from '@angular/material/input';
import { FormsModule } from '@angular/forms';
import { HttpClient } from '@angular/common/http';
import { Subject, takeUntil, timeout } from 'rxjs';
import { environment } from '../../../../environments/environment';
import { ConfirmService } from '../../../ui/confirm.service';
import { ToastService } from '../../../ui/toast.service';
import { SkeletonRowsComponent } from '../../../ui/skeleton-rows/skeleton-rows.component';
import { EmptyStateComponent } from '../../../ui/empty-state/empty-state.component';
import { StatusChipComponent } from '../../../ui/status-chip/status-chip.component';
import {
  HBA1CService,
  HBA1CProjectDashboard,
  HBA1CTrainingSession,
  HBA1CInventoryItem,
  HBA1CSale,
  HBA1CCreditNote,
  CreditNoteAttachment,
  TrainingAttachment,
  HBA1CProvincialSalesData,
  HBA1CTopProduct,
  HBA1CProvinceBreakdown,
  HBA1CEquipmentDistribution,
  HBA1CTrainer
} from '../../../services/hba1c.service';

@Component({
  selector: 'app-hba1c-dashboard',
  standalone: true,
  imports: [
    CommonModule,
    MatCardModule,
    MatButtonModule,
    MatIconModule,
    MatTabsModule,
    MatProgressBarModule,
    MatProgressSpinnerModule,
    MatChipsModule,
    MatTooltipModule,
    MatTableModule,
    MatSortModule,
    MatBadgeModule,
    MatDividerModule,
    MatFormFieldModule,
    MatInputModule,
    FormsModule,
    SkeletonRowsComponent,
    EmptyStateComponent,
    StatusChipComponent
  ],
  template: `
    <!-- Hero Header -->
    <div class="hero-header">
      <div class="hero-content">
        <button mat-stroked-button (click)="goBack.emit()" class="back-btn">
          <mat-icon>arrow_back</mat-icon> Back to Projects
        </button>
        <div class="hero-title-block">
          <div class="hero-icon-ring">
            <mat-icon>biotech</mat-icon>
          </div>
          <div class="hero-text">
            <h2>HBA1C Medical Management</h2>
            <p>National training, inventory & sales dashboard</p>
          </div>
        </div>
        <div class="hero-actions">
          <div class="connection-pill" [class.connected]="isConnected" [class.error]="!isConnected && !loading">
            <span class="conn-dot"></span>
            <span>{{ loading ? 'Connecting...' : isConnected ? 'Live' : 'Offline' }}</span>
          </div>
          @if (!loading && isConnected) {
            <button mat-flat-button color="primary" class="request-delivery-btn" (click)="showDeliveryPasswordPrompt()">
              <mat-icon>local_shipping</mat-icon> Request Delivery
            </button>
            <button mat-stroked-button class="refresh-btn" (click)="loadDashboard()" matTooltip="Refresh all data">
              <mat-icon>refresh</mat-icon> Refresh
            </button>
          }
        </div>
      </div>
    </div>

    @if (loading) {
      <div class="loading-state">
        <div class="loading-card">
          <div class="lc-icon-wrap pulse-ring">
            <mat-icon class="lc-icon">biotech</mat-icon>
          </div>
          <h3>Connecting to HBA1C API</h3>
          <p class="lc-subtitle">Fetching live data from the medical management system</p>
          @if (slowLoad) {
            <!-- Design review Dec 2026: the connection could spin forever with no way out -->
            <div class="lc-slow">
              <p>The HBA1C system is taking longer than usual to answer. It gives up after 25 seconds.</p>
              <button mat-stroked-button (click)="loadDashboard()"><mat-icon>refresh</mat-icon> Try again</button>
              @if (cachedAt) {
                <button mat-button (click)="showCached('Still waiting for the HBA1C system.')"><mat-icon>history</mat-icon> Show last data ({{ cachedAt | date:'d MMM, HH:mm' }})</button>
              }
            </div>
          }

          <!-- Progress bar -->
          <div class="lc-progress-wrap">
            <div class="lc-progress-track">
              <div class="lc-progress-fill" [style.width.%]="loadingProgress"></div>
            </div>
            <div class="lc-progress-info">
              <span class="lc-progress-message">{{ loadingMessage }}</span>
              <span class="lc-progress-pct">{{ loadingProgress | number:'1.0-0' }}%</span>
            </div>
          </div>

          <!-- Step indicators -->
          <div class="lc-steps">
            @for (step of loadingSteps; track step.label; let i = $index) {
              <div class="lc-step" [class.active]="loadingStage === i" [class.done]="loadingStage > i">
                <div class="lc-step-dot">
                  @if (loadingStage > i) {
                    <mat-icon>check</mat-icon>
                  } @else {
                    <mat-icon>{{ step.icon }}</mat-icon>
                  }
                </div>
                <span class="lc-step-label">{{ step.label }}</span>
              </div>
            }
          </div>
        </div>
      </div>
    } @else if (error) {
      <div class="error-state">
        <div class="error-card">
          <div class="error-icon-wrap">
            <mat-icon>cloud_off</mat-icon>
          </div>
          <h3>Unable to connect</h3>
          <p>{{ error }}</p>
          <button mat-flat-button color="primary" (click)="loadDashboard()">
            <mat-icon>refresh</mat-icon> Try Again
          </button>
        </div>
      </div>
    } @else {
      @if (staleReason) {
        <div class="stale-banner" role="status">
          <mat-icon>history</mat-icon>
          <span>Showing data from {{ cachedAt | date:'d MMM yyyy, HH:mm' }}. {{ staleReason }}</span>
          <button mat-stroked-button (click)="loadDashboard()"><mat-icon>refresh</mat-icon> Try again</button>
        </div>
      }
      <!-- KPI Cards -->
      <div class="kpi-grid">
        <div class="kpi-card kpi-blue clickable" (click)="openKpiDialog('training')">
          <div class="kpi-icon-wrap"><mat-icon>school</mat-icon></div>
          <div class="kpi-body">
            <span class="kpi-number">{{ dashboard?.trainingStats?.totalSessions || 0 | number }}</span>
            <span class="kpi-label">Training Sessions</span>
          </div>
          <span class="kpi-sub">{{ dashboard?.trainingStats?.completedSessions || 0 }} completed</span>
        </div>
        <div class="kpi-card kpi-green clickable" (click)="openKpiDialog('participants')">
          <div class="kpi-icon-wrap"><mat-icon>groups</mat-icon></div>
          <div class="kpi-body">
            <span class="kpi-number">{{ dashboard?.trainingStats?.totalParticipants || 0 | number }}</span>
            <span class="kpi-label">Participants</span>
          </div>
          <span class="kpi-sub">Across all provinces</span>
        </div>
        <div class="kpi-card kpi-orange clickable" (click)="openKpiDialog('trainers')">
          <div class="kpi-icon-wrap"><mat-icon>person</mat-icon></div>
          <div class="kpi-body">
            <span class="kpi-number">{{ dashboard?.nationalTotals?.totalTrainers || 0 | number }}</span>
            <span class="kpi-label">Trainers</span>
          </div>
          <span class="kpi-sub">Active trainers</span>
        </div>
        <div class="kpi-card kpi-purple clickable" (click)="openKpiDialog('deliveries')">
          <div class="kpi-icon-wrap"><mat-icon>local_shipping</mat-icon></div>
          <div class="kpi-body">
            <span class="kpi-number">{{ dashboard?.nationalTotals?.totalDeliveries || 0 | number }}</span>
            <span class="kpi-label">Deliveries</span>
          </div>
          <span class="kpi-sub">Equipment deliveries</span>
        </div>
        <div class="kpi-card kpi-teal clickable" (click)="openKpiDialog('revenue')">
          <div class="kpi-icon-wrap"><mat-icon>point_of_sale</mat-icon></div>
          <div class="kpi-body">
            <span class="kpi-number">R{{ dashboard?.salesStats?.totalRevenue || 0 | number:'1.0-0' }}</span>
            <span class="kpi-label">Total Revenue</span>
          </div>
          <span class="kpi-sub">{{ dashboard?.salesStats?.totalSales || 0 }} sales</span>
        </div>
        <div class="kpi-card kpi-red clickable" (click)="openKpiDialog('inventory')">
          <div class="kpi-icon-wrap"><mat-icon>inventory_2</mat-icon></div>
          <div class="kpi-body">
            <span class="kpi-number">{{ dashboard?.inventoryStats?.totalItems || 0 | number }}</span>
            <span class="kpi-label">Inventory Items</span>
          </div>
          <span class="kpi-sub">{{ dashboard?.inventoryStats?.lowStockItems || 0 }} low stock</span>
        </div>
      </div>

      <!-- ==================== KPI DETAIL DIALOG ==================== -->
      @if (activeDialog) {
        <div class="dialog-backdrop" (click)="closeDialog()"></div>
        <div class="dialog-panel" [class]="'dialog-' + activeDialog">
          <div class="dialog-header">
            <div class="dialog-title-group">
              <div class="dialog-icon-ring">
                @switch (activeDialog) {
                  @case ('training') { <mat-icon>school</mat-icon> }
                  @case ('participants') { <mat-icon>groups</mat-icon> }
                  @case ('trainers') { <mat-icon>person</mat-icon> }
                  @case ('deliveries') { <mat-icon>local_shipping</mat-icon> }
                  @case ('revenue') { <mat-icon>point_of_sale</mat-icon> }
                  @case ('inventory') { <mat-icon>inventory_2</mat-icon> }
                }
              </div>
              <div>
                <h2 class="dialog-title">
                  @switch (activeDialog) {
                    @case ('training') { Training Sessions }
                    @case ('participants') { Participants }
                    @case ('trainers') { Trainers }
                    @case ('deliveries') { Deliveries }
                    @case ('revenue') { Revenue Breakdown }
                    @case ('inventory') { Inventory Items }
                  }
                </h2>
                <p class="dialog-subtitle">
                  @switch (activeDialog) {
                    @case ('training') { Breakdown by province and status }
                    @case ('participants') { Participants across all provinces }
                    @case ('trainers') { Active trainers and their assignments }
                    @case ('deliveries') { Equipment delivery overview }
                    @case ('revenue') { Sales revenue analysis }
                    @case ('inventory') { Stock levels and categories }
                  }
                </p>
              </div>
            </div>
            <button mat-icon-button aria-label="Close" class="dialog-close" (click)="closeDialog()">
              <mat-icon>close</mat-icon>
            </button>
          </div>

          <div class="dialog-body">
            @if (dialogLoading) {
              <app-skeleton-rows [rows]="5" [avatar]="false"></app-skeleton-rows>
            } @else {

              <!-- ── Training Sessions Dialog ── -->
              @if (activeDialog === 'training') {
                <div class="dialog-stats-row">
                  <div class="dialog-stat blue">
                    <span class="ds-val">{{ dashboard?.trainingStats?.totalSessions || 0 }}</span>
                    <span class="ds-lbl">Total Sessions</span>
                  </div>
                  <div class="dialog-stat green">
                    <span class="ds-val">{{ dashboard?.trainingStats?.completedSessions || 0 }}</span>
                    <span class="ds-lbl">Completed</span>
                  </div>
                  <div class="dialog-stat orange">
                    <span class="ds-val">{{ dashboard?.trainingStats?.inProgressSessions || 0 }}</span>
                    <span class="ds-lbl">In Progress</span>
                  </div>
                  <div class="dialog-stat purple">
                    <span class="ds-val">{{ dashboard?.trainingStats?.completionRate || 0 | number:'1.1-1' }}%</span>
                    <span class="ds-lbl">Completion Rate</span>
                  </div>
                </div>
                <h4 class="dialog-section-title"><mat-icon>map</mat-icon> By Province</h4>
                <div class="dialog-table-wrap">
                  <table class="app-table">
                    <thead><tr><th>Province</th><th class="num">Sessions</th><th class="num">Participants</th><th class="num">Trainers</th></tr></thead>
                    <tbody>
                      @for (p of dashboard?.provinceStats || []; track p.province) {
                        <tr>
                          <td class="primary-cell">{{ p.province }}</td>
                          <td class="num">{{ p.sessions }}</td>
                          <td class="num">{{ p.participants | number }}</td>
                          <td class="num">{{ p.trainers }}</td>
                        </tr>
                      }
                    </tbody>
                    <tfoot>
                      <tr>
                        <td>Total</td>
                        <td class="num">{{ getTotalSessions() }}</td>
                        <td class="num">{{ getTotalParticipants() | number }}</td>
                        <td class="num">{{ dashboard?.nationalTotals?.totalTrainers || 0 }}</td>
                      </tr>
                    </tfoot>
                  </table>
                </div>
              }

              <!-- ── Participants Dialog ── -->
              @if (activeDialog === 'participants') {
                <div class="dialog-stats-row">
                  <div class="dialog-stat green">
                    <span class="ds-val">{{ dashboard?.trainingStats?.totalParticipants || 0 | number }}</span>
                    <span class="ds-lbl">Total Participants</span>
                  </div>
                  <div class="dialog-stat blue">
                    <span class="ds-val">{{ dashboard?.trainingStats?.totalSessions || 0 }}</span>
                    <span class="ds-lbl">Sessions</span>
                  </div>
                  <div class="dialog-stat purple">
                    <span class="ds-val">{{ getAvgParticipants() | number:'1.0-0' }}</span>
                    <span class="ds-lbl">Avg per Session</span>
                  </div>
                </div>
                <h4 class="dialog-section-title"><mat-icon>bar_chart</mat-icon> By Province</h4>
                <div class="dialog-province-bars">
                  @for (p of dashboard?.provinceStats || []; track p.province) {
                    <div class="bar-row">
                      <span class="bar-label">{{ p.province }}</span>
                      <div class="bar-track">
                        <div class="bar-fill green-fill" [style.width.%]="getParticipantPercent(p.participants)"></div>
                      </div>
                      <span class="bar-value">{{ p.participants | number }}</span>
                    </div>
                  }
                </div>
              }

              <!-- ── Trainers Dialog ── -->
              @if (activeDialog === 'trainers') {
                <div class="dialog-stats-row">
                  <div class="dialog-stat orange">
                    <span class="ds-val">{{ dialogTrainers.length || dashboard?.nationalTotals?.totalTrainers || 0 }}</span>
                    <span class="ds-lbl">Total Trainers</span>
                  </div>
                  <div class="dialog-stat blue">
                    <span class="ds-val">{{ dashboard?.trainingStats?.totalSessions || 0 }}</span>
                    <span class="ds-lbl">Total Sessions</span>
                  </div>
                  <div class="dialog-stat green">
                    <span class="ds-val">{{ getAvgSessionsPerTrainer() | number:'1.0-0' }}</span>
                    <span class="ds-lbl">Avg Sessions / Trainer</span>
                  </div>
                </div>
                @if (dialogTrainers.length) {
                  <h4 class="dialog-section-title"><mat-icon>badge</mat-icon> Trainer Directory</h4>
                  <div class="trainer-cards-grid">
                    @for (t of dialogTrainers; track t.id; let i = $index) {
                      <div class="trainer-card">
                        <div class="trainer-avatar" [class]="'ta-' + (i % 5)">
                          {{ (t.firstName || '?')[0] }}{{ (t.lastName || '?')[0] }}
                        </div>
                        <div class="trainer-info">
                          <span class="trainer-name">{{ t.firstName }} {{ t.lastName }}</span>
                          <span class="trainer-detail">{{ t.specialization || 'HBA1C Trainer' }}</span>
                          @if (t.email) { <span class="trainer-detail">{{ t.email }}</span> }
                          @if (t.phone) { <span class="trainer-detail">{{ t.phone }}</span> }
                        </div>
                        <app-status-chip [status]="t.isActive ? 'Active' : 'Inactive'" [tone]="t.isActive ? 'ok' : 'danger'"></app-status-chip>
                      </div>
                    }
                  </div>
                }
              }

              <!-- ── Deliveries Dialog ── -->
              @if (activeDialog === 'deliveries') {
                <div class="dialog-stats-row">
                  <div class="dialog-stat purple">
                    <span class="ds-val">{{ dashboard?.nationalTotals?.totalDeliveries || 0 | number }}</span>
                    <span class="ds-lbl">Total Deliveries</span>
                  </div>
                  <div class="dialog-stat blue">
                    <span class="ds-val">{{ dashboard?.nationalTotals?.totalSales || 0 | number }}</span>
                    <span class="ds-lbl">Total Orders</span>
                  </div>
                </div>
                @if (dashboard?.equipmentStats?.length) {
                  <h4 class="dialog-section-title"><mat-icon>precision_manufacturing</mat-icon> Equipment Order Summary</h4>
                  <div class="dialog-table-wrap">
                    <table class="app-table">
                      <thead><tr><th>Equipment</th><th class="num">Orders</th><th class="num">Qty</th><th class="num">Value</th></tr></thead>
                      <tbody>
                        @for (e of dashboard?.equipmentStats || []; track e.equipmentType) {
                          <tr>
                            <td class="primary-cell">{{ e.equipmentType }}</td>
                            <td class="num">{{ e.totalOrdered | number }}</td>
                            <td class="num">{{ getItemBreakdownTotal(e, 'qty') | number }}</td>
                            <td class="num">R{{ e.totalOrderValue | number:'1.0-0' }}</td>
                          </tr>
                        }
                      </tbody>
                    </table>
                  </div>
                } @else {
                  <app-empty-state icon="local_shipping" title="No equipment deliveries yet"
                                   message="Equipment orders show here once the HBA1C system records a delivery."></app-empty-state>
                }
              }

              <!-- ── Revenue Dialog ── -->
              @if (activeDialog === 'revenue') {
                <div class="dialog-stats-row">
                  <div class="dialog-stat teal">
                    <span class="ds-val">R{{ dashboard?.salesStats?.totalRevenue || 0 | number:'1.0-0' }}</span>
                    <span class="ds-lbl">Total Revenue</span>
                  </div>
                  <div class="dialog-stat blue">
                    <span class="ds-val">{{ dashboard?.salesStats?.totalSales || 0 | number }}</span>
                    <span class="ds-lbl">Total Sales</span>
                  </div>
                  <div class="dialog-stat green">
                    <span class="ds-val">R{{ dashboard?.salesStats?.averageOrderValue || 0 | number:'1.0-0' }}</span>
                    <span class="ds-lbl">Avg Order Value</span>
                  </div>
                  <div class="dialog-stat orange">
                    <span class="ds-val">R{{ dashboard?.salesStats?.monthlyRevenue || 0 | number:'1.0-0' }}</span>
                    <span class="ds-lbl">Monthly Revenue</span>
                  </div>
                </div>
                <div class="dialog-split">
                  <div class="dialog-split-half">
                    <h4 class="dialog-section-title"><mat-icon>emoji_events</mat-icon> Top Products</h4>
                    @for (tp of dashboard?.topProducts || []; track tp.productId; let i = $index) {
                      <div class="top-product-row">
                        <span class="tp-rank" [class]="'rank-' + (i < 3 ? i : 'rest')">{{ i + 1 }}</span>
                        <div class="tp-info">
                          <span class="tp-name">{{ tp.productName }}</span>
                          <span class="tp-sub">{{ tp.quantitySold | number }} units · {{ tp.orderCount }} orders</span>
                        </div>
                        <span class="tp-rev">R{{ tp.revenue | number:'1.0-0' }}</span>
                      </div>
                    }
                  </div>
                  <div class="dialog-split-half">
                    <h4 class="dialog-section-title"><mat-icon>pie_chart</mat-icon> Order Status</h4>
                    <div class="status-donut-row">
                      <div class="donut-stat">
                        <div class="donut-circle green-ring">{{ dashboard?.salesStats?.completedOrders || 0 }}</div>
                        <span>Completed</span>
                      </div>
                      <div class="donut-stat">
                        <div class="donut-circle orange-ring">{{ dashboard?.salesStats?.pendingOrders || 0 }}</div>
                        <span>Pending</span>
                      </div>
                    </div>
                  </div>
                </div>
              }

              <!-- ── Inventory Dialog ── -->
              @if (activeDialog === 'inventory') {
                <div class="dialog-stats-row">
                  <div class="dialog-stat red">
                    <span class="ds-val">{{ dashboard?.inventoryStats?.totalItems || 0 }}</span>
                    <span class="ds-lbl">Total Items</span>
                  </div>
                  <div class="dialog-stat green">
                    <span class="ds-val">{{ dashboard?.inventoryStats?.inStockItems || 0 }}</span>
                    <span class="ds-lbl">In Stock</span>
                  </div>
                  <div class="dialog-stat orange">
                    <span class="ds-val">{{ dashboard?.inventoryStats?.lowStockItems || 0 }}</span>
                    <span class="ds-lbl">Low Stock</span>
                  </div>
                  <div class="dialog-stat purple">
                    <span class="ds-val">R{{ dashboard?.inventoryStats?.totalValue || 0 | number:'1.0-0' }}</span>
                    <span class="ds-lbl">Total Value</span>
                  </div>
                </div>
                @if (dashboard?.inventoryStats?.categoryStats?.length) {
                  <h4 class="dialog-section-title"><mat-icon>category</mat-icon> By Category</h4>
                  <div class="dialog-table-wrap">
                    <table class="app-table">
                      <thead><tr><th>Category</th><th class="num">Items</th><th class="num">Value</th></tr></thead>
                      <tbody>
                        @for (c of dashboard?.inventoryStats?.categoryStats || []; track c.category) {
                          <tr>
                            <td class="primary-cell">{{ c.categoryName || 'Category ' + c.category }}</td>
                            <td class="num">{{ c.itemCount }}</td>
                            <td class="num">R{{ c.totalValue | number:'1.0-0' }}</td>
                          </tr>
                        }
                      </tbody>
                    </table>
                  </div>
                }
                @if (dashboard?.lowStockItems?.length) {
                  <h4 class="dialog-section-title warn-title"><mat-icon>warning</mat-icon> Low Stock Alerts</h4>
                  <div class="dialog-table-wrap">
                    <table class="app-table">
                      <thead><tr><th>Item</th><th>SKU</th><th class="num">Available</th><th class="num">Reorder Level</th></tr></thead>
                      <tbody>
                        @for (item of dashboard?.lowStockItems || []; track item.id) {
                          <tr>
                            <td class="primary-cell">{{ item.name }}</td>
                            <td class="ref">{{ item.sku }}</td>
                            <td class="num danger-val">{{ item.stockAvailable }}</td>
                            <td class="num">{{ item.reorderLevel }}</td>
                          </tr>
                        }
                      </tbody>
                    </table>
                  </div>
                }
              }
            }
          </div>
        </div>
      }

      <!-- ==================== DELIVERY PASSWORD DIALOG ==================== -->
      @if (showDeliveryPasswordDialog) {
        <div class="dlg-backdrop" (click)="cancelDeliveryPassword()"></div>
        <div class="pwd-dialog">
          <mat-icon class="pwd-lock-icon">lock</mat-icon>
          <h3>Password Required</h3>
          <p>Enter the delivery request password to continue</p>
          @if (deliveryPasswordError) {
            <div class="pwd-error">{{ deliveryPasswordError }}</div>
          }
          <mat-form-field appearance="outline" class="pwd-input">
            <mat-label>Password</mat-label>
            <input matInput type="password" [(ngModel)]="deliveryPasswordInput"
                   (keydown.enter)="verifyDeliveryPassword()"
                   placeholder="Enter password" autofocus>
          </mat-form-field>
          <div class="pwd-actions">
            <button mat-stroked-button (click)="cancelDeliveryPassword()">Cancel</button>
            <button mat-flat-button color="primary" (click)="verifyDeliveryPassword()">
              <mat-icon>lock_open</mat-icon> Verify
            </button>
          </div>
        </div>
      }

      <!-- ==================== REQUEST DELIVERY DIALOG ==================== -->
      @if (showDeliveryDialog) {
        <div class="dlg-backdrop" (click)="closeDeliveryDialog()"></div>
        <div class="dlg-panel">
          <div class="dlg-header">
            <div class="dlg-title-group">
              <div class="dlg-icon-ring">
                <mat-icon>local_shipping</mat-icon>
              </div>
              <div>
                <h2 class="dlg-title">Request Delivery</h2>
                <p class="dlg-subtitle">Submit a delivery request to logistics</p>
              </div>
            </div>
            <button mat-icon-button aria-label="Close" class="dlg-close" (click)="closeDeliveryDialog()">
              <mat-icon>close</mat-icon>
            </button>
          </div>

          <div class="dlg-body">
            @if (deliverySuccess) {
              <div class="dlg-success">
                <div class="dlg-success-icon"><mat-icon>check_circle</mat-icon></div>
                <h3>Delivery Request Submitted!</h3>
                <p>{{ deliverySuccessMsg }}</p>
                <div class="dlg-success-actions">
                  <button mat-flat-button color="primary" (click)="resetDeliveryForm()">
                    <mat-icon>add</mat-icon> Request Another
                  </button>
                  <button mat-stroked-button (click)="closeDeliveryDialog()">
                    <mat-icon>close</mat-icon> Close
                  </button>
                </div>
              </div>
            } @else {
              @if (deliveryError) {
                <div class="dlg-error">
                  <mat-icon>error_outline</mat-icon>
                  <span>{{ deliveryError }}</span>
                </div>
              }

              <div class="dlg-form">
                <div class="dlg-row two-col">
                  <div class="dlg-field">
                    <label class="dlg-label">Description <span class="req">*</span></label>
                    <input type="text" class="dlg-input" [(ngModel)]="deliveryForm.description" placeholder="e.g. HBA1C testing kits for Gauteng clinics">
                  </div>
                  <div class="dlg-field">
                    <label class="dlg-label">Priority</label>
                    <select class="dlg-select" [(ngModel)]="deliveryForm.priority">
                      <option value="Normal">Normal</option>
                      <option value="Urgent">Urgent</option>
                    </select>
                  </div>
                </div>

                <div class="dlg-row two-col">
                  <div class="dlg-field">
                    <label class="dlg-label">Quantity <span class="req">*</span></label>
                    <input type="number" class="dlg-input" [(ngModel)]="deliveryForm.quantity" placeholder="0" min="1">
                  </div>
                  <div class="dlg-field">
                    <label class="dlg-label">Unit of Measure</label>
                    <select class="dlg-select" [(ngModel)]="deliveryForm.unitOfMeasure">
                      <option value="BOXES">BOXES</option>
                      <option value="CASES">CASES</option>
                      <option value="UNITS">UNITS</option>
                      <option value="KITS">KITS</option>
                    </select>
                  </div>
                </div>

                <div class="dlg-row two-col">
                  <div class="dlg-field">
                    <label class="dlg-label">Invoice Number <span class="opt">(optional)</span></label>
                    <input type="text" class="dlg-input" [(ngModel)]="deliveryForm.invoiceNumber" placeholder="e.g. INV-001234">
                  </div>
                  <div class="dlg-field">
                    <label class="dlg-label">Reference <span class="opt">(optional)</span></label>
                    <input type="text" class="dlg-input" [(ngModel)]="deliveryForm.reference" placeholder="e.g. PO-2026-001">
                  </div>
                </div>

                <div class="dlg-row">
                  <div class="dlg-field">
                    <label class="dlg-label">Delivery Address <span class="opt">(optional)</span></label>
                    <div class="address-input-wrap">
                      <mat-icon class="address-loc-icon">location_on</mat-icon>
                      <input #deliveryAddressInput type="text" class="dlg-input address-input"
                             [(ngModel)]="deliveryForm.deliveryAddress"
                             placeholder="Start typing an address..." autocomplete="off">
                      @if (addressVerified) {
                        <mat-icon class="address-verified">verified</mat-icon>
                      }
                    </div>
                    @if (addressVerified) {
                      <span class="address-confirmed-text">Address verified via Google</span>
                    }
                  </div>
                </div>

                <div class="dlg-row">
                  <div class="dlg-field">
                    <label class="dlg-label">Notes <span class="opt">(optional)</span></label>
                    <input type="text" class="dlg-input" [(ngModel)]="deliveryForm.notes" placeholder="Any additional instructions...">
                  </div>
                </div>

                @if (deliveryForm.description && deliveryForm.quantity > 0) {
                  <div class="dlg-preview">
                    <mat-icon>local_shipping</mat-icon>
                    <span>
                      @if (deliveryForm.priority === 'Urgent') { <span class="urgent-tag">Urgent</span> }
                      <strong>{{ deliveryForm.quantity }} {{ deliveryForm.unitOfMeasure }}</strong> &mdash;
                      {{ deliveryForm.description }}
                      @if (deliveryForm.invoiceNumber) { ({{ deliveryForm.invoiceNumber }}) }
                    </span>
                  </div>
                }

                <div class="dlg-actions">
                  <button mat-stroked-button (click)="closeDeliveryDialog()" [disabled]="deliverySaving">Cancel</button>
                  <button mat-flat-button color="primary" (click)="submitDeliveryRequest()" [disabled]="deliverySaving || !isDeliveryFormValid()">
                    @if (deliverySaving) {
                      <mat-spinner diameter="18" strokeWidth="2"></mat-spinner>
                      Submitting...
                    } @else {
                      <mat-icon>send</mat-icon>
                      Submit Request
                    }
                  </button>
                </div>
              </div>
            }
          </div>
        </div>
      }

      <!-- Tabs -->
      <div class="tabs-wrapper">

      <!-- ==================== CRUD EDIT DIALOG ==================== -->
      @if (showEditDialog) {
        <div class="dlg-backdrop" (click)="closeEditDialog()"></div>
        <div class="dlg-panel crud-panel">
          <div class="dlg-header">
            <div class="dlg-title-group">
              <div class="dlg-icon-ring">
                @switch (editEntity) {
                  @case ('training') { <mat-icon>school</mat-icon> }
                  @case ('inventory') { <mat-icon>inventory_2</mat-icon> }
                  @case ('sale') { <mat-icon>point_of_sale</mat-icon> }
                  @case ('creditNote') { <mat-icon>receipt</mat-icon> }
                  @case ('carTrack') { <mat-icon>directions_car</mat-icon> }
                }
              </div>
              <div>
                <h2 class="dlg-title">{{ editMode === 'create' ? 'Add' : 'Edit' }}
                  @switch (editEntity) {
                    @case ('training') { Training Session }
                    @case ('inventory') { Inventory Item }
                    @case ('sale') { Sale }
                    @case ('creditNote') { Credit Note }
                    @case ('carTrack') { Car Track Entry }
                  }
                </h2>
                <p class="dlg-subtitle">{{ editMode === 'create' ? 'Create a new record' : 'Update existing record' }}</p>
              </div>
            </div>
            <button mat-icon-button aria-label="Close" class="dlg-close" (click)="closeEditDialog()"><mat-icon>close</mat-icon></button>
          </div>

          <div class="dlg-body">
            @if (editError) {
              <div class="dlg-error"><mat-icon>error_outline</mat-icon><span>{{ editError }}</span></div>
            }

            @if (editSuccess) {
              <div class="dlg-success">
                <div class="dlg-success-icon"><mat-icon>check_circle</mat-icon></div>
                <h3>{{ editMode === 'create' ? 'Created' : 'Updated' }} Successfully!</h3>
                <p>The record has been saved.</p>
                <div class="dlg-success-actions">
                  <button mat-flat-button color="primary" (click)="closeEditDialog()"><mat-icon>close</mat-icon> Close</button>
                </div>
              </div>
            } @else {
              <div class="dlg-form">

                <!-- ── Training Form ── -->
                @if (editEntity === 'training') {
                  <div class="dlg-row two-col">
                    <div class="dlg-field">
                      <label class="dlg-label">Training Name <span class="req">*</span></label>
                      <input type="text" class="dlg-input" [(ngModel)]="trainingForm.trainingName" placeholder="e.g. HBA1C Level 1 Training">
                    </div>
                    <div class="dlg-field">
                      <label class="dlg-label">Training Type <span class="req">*</span></label>
                      <select class="dlg-select" [(ngModel)]="trainingForm.trainingType">
                        <option value="">Select type...</option>
                        <option value="Initial">Initial</option>
                        <option value="Refresher">Refresher</option>
                        <option value="Advanced">Advanced</option>
                        <option value="Workshop">Workshop</option>
                      </select>
                    </div>
                  </div>
                  <div class="dlg-row two-col">
                    <div class="dlg-field">
                      <label class="dlg-label">Province <span class="req">*</span></label>
                      <select class="dlg-select" [(ngModel)]="trainingForm.provinceId">
                        <option [ngValue]="0">Select province...</option>
                        <option [ngValue]="1">Eastern Cape</option>
                        <option [ngValue]="2">Free State</option>
                        <option [ngValue]="3">Gauteng</option>
                        <option [ngValue]="4">KwaZulu-Natal</option>
                        <option [ngValue]="5">Limpopo</option>
                        <option [ngValue]="6">Mpumalanga</option>
                        <option [ngValue]="7">North West</option>
                        <option [ngValue]="8">Northern Cape</option>
                        <option [ngValue]="9">Western Cape</option>
                      </select>
                    </div>
                    <div class="dlg-field">
                      <label class="dlg-label">Start Date <span class="req">*</span></label>
                      <input type="date" class="dlg-input" [(ngModel)]="trainingForm.startDate">
                    </div>
                  </div>
                  <div class="dlg-row two-col">
                    <div class="dlg-field">
                      <label class="dlg-label">Venue</label>
                      <input type="text" class="dlg-input" [(ngModel)]="trainingForm.venue" placeholder="Training venue">
                    </div>
                    <div class="dlg-field">
                      <label class="dlg-label">Target Audience</label>
                      <input type="text" class="dlg-input" [(ngModel)]="trainingForm.targetAudience" placeholder="e.g. Healthcare Workers">
                    </div>
                  </div>
                  <div class="dlg-row two-col">
                    <div class="dlg-field">
                      <label class="dlg-label">Participants <span class="req">*</span></label>
                      <input type="number" class="dlg-input" [(ngModel)]="trainingForm.numberOfParticipants" min="1">
                    </div>
                    <div class="dlg-field">
                      <label class="dlg-label">Status</label>
                      <select class="dlg-select" [(ngModel)]="trainingForm.status">
                        <option [ngValue]="0">Scheduled</option>
                        <option [ngValue]="1">In Progress</option>
                        <option [ngValue]="2">Completed</option>
                        <option [ngValue]="3">Cancelled</option>
                      </select>
                    </div>
                  </div>
                }

                <!-- ── Inventory Form ── -->
                @if (editEntity === 'inventory') {
                  <div class="dlg-row two-col">
                    <div class="dlg-field">
                      <label class="dlg-label">Item Name <span class="req">*</span></label>
                      <input type="text" class="dlg-input" [(ngModel)]="inventoryForm.name" placeholder="e.g. HBA1C Test Strips">
                    </div>
                    <div class="dlg-field">
                      <label class="dlg-label">SKU</label>
                      <input type="text" class="dlg-input" [(ngModel)]="inventoryForm.sku" placeholder="e.g. HBA-TS-001">
                    </div>
                  </div>
                  <div class="dlg-row">
                    <div class="dlg-field">
                      <label class="dlg-label">Description</label>
                      <input type="text" class="dlg-input" [(ngModel)]="inventoryForm.description" placeholder="Item description">
                    </div>
                  </div>
                  <div class="dlg-row two-col">
                    <div class="dlg-field">
                      <label class="dlg-label">Category</label>
                      <select class="dlg-select" [(ngModel)]="inventoryForm.category">
                        <option [ngValue]="0">Select category...</option>
                        <option [ngValue]="1">HemoglobinTesting</option>
                        <option [ngValue]="2">GlucoseTesting</option>
                        <option [ngValue]="3">General</option>
                      </select>
                    </div>
                    <div class="dlg-field">
                      <label class="dlg-label">Unit of Measure</label>
                      <input type="text" class="dlg-input" [(ngModel)]="inventoryForm.unitOfMeasure" placeholder="e.g. BOX, UNIT">
                    </div>
                  </div>
                  <div class="dlg-row two-col">
                    <div class="dlg-field">
                      <label class="dlg-label">Unit Price <span class="req">*</span></label>
                      <input type="number" class="dlg-input" [(ngModel)]="inventoryForm.unitPrice" min="0" step="0.01">
                    </div>
                    <div class="dlg-field">
                      <label class="dlg-label">Stock Available <span class="req">*</span></label>
                      <input type="number" class="dlg-input" [(ngModel)]="inventoryForm.stockAvailable" min="0">
                    </div>
                  </div>
                  <div class="dlg-row two-col">
                    <div class="dlg-field">
                      <label class="dlg-label">Reorder Level</label>
                      <input type="number" class="dlg-input" [(ngModel)]="inventoryForm.reorderLevel" min="0">
                    </div>
                    <div class="dlg-field">
                      <label class="dlg-label">Supplier</label>
                      <input type="text" class="dlg-input" [(ngModel)]="inventoryForm.supplier" placeholder="Supplier name">
                    </div>
                  </div>
                  <div class="dlg-row two-col">
                    <div class="dlg-field">
                      <label class="dlg-label">Batch Number</label>
                      <input type="text" class="dlg-input" [(ngModel)]="inventoryForm.batchNumber" placeholder="Batch #">
                    </div>
                    <div class="dlg-field">
                      <label class="dlg-label">Expiry Date</label>
                      <input type="date" class="dlg-input" [(ngModel)]="inventoryForm.expiryDate">
                    </div>
                  </div>
                }

                <!-- ── Sale Form ── -->
                @if (editEntity === 'sale') {
                  <div class="dlg-row two-col">
                    <div class="dlg-field">
                      <label class="dlg-label">Sale Number</label>
                      <input type="text" class="dlg-input" [(ngModel)]="saleForm.saleNumber" placeholder="e.g. SALE-001">
                    </div>
                    <div class="dlg-field">
                      <label class="dlg-label">Sale Date <span class="req">*</span></label>
                      <input type="date" class="dlg-input" [(ngModel)]="saleForm.saleDate">
                    </div>
                  </div>
                  <div class="dlg-row two-col">
                    <div class="dlg-field">
                      <label class="dlg-label">Customer Name <span class="req">*</span></label>
                      <input type="text" class="dlg-input" [(ngModel)]="saleForm.customerName" placeholder="Customer name">
                    </div>
                    <div class="dlg-field">
                      <label class="dlg-label">Customer Phone</label>
                      <input type="text" class="dlg-input" [(ngModel)]="saleForm.customerPhone" placeholder="Phone number">
                    </div>
                  </div>
                  <div class="dlg-row two-col">
                    <div class="dlg-field">
                      <label class="dlg-label">Total <span class="req">*</span></label>
                      <input type="number" class="dlg-input" [(ngModel)]="saleForm.total" min="0" step="0.01">
                    </div>
                    <div class="dlg-field">
                      <label class="dlg-label">Notes</label>
                      <input type="text" class="dlg-input" [(ngModel)]="saleForm.notes" placeholder="Any notes...">
                    </div>
                  </div>
                }

                <!-- ── Credit Note Form ── -->
                @if (editEntity === 'creditNote') {
                  <div class="dlg-row two-col">
                    <div class="dlg-field">
                      <label class="dlg-label">Credit Note Number</label>
                      <input type="text" class="dlg-input" [(ngModel)]="creditNoteForm.creditNoteNumber" placeholder="e.g. CN-001">
                    </div>
                    <div class="dlg-field">
                      <label class="dlg-label">Invoice Number <span class="req">*</span></label>
                      <input type="text" class="dlg-input" [(ngModel)]="creditNoteForm.invoiceNumber" placeholder="Invoice #">
                    </div>
                  </div>
                  <div class="dlg-row two-col">
                    <div class="dlg-field">
                      <label class="dlg-label">Customer Name</label>
                      <input type="text" class="dlg-input" [(ngModel)]="creditNoteForm.customerName" placeholder="Customer name">
                    </div>
                    <div class="dlg-field">
                      <label class="dlg-label">Status</label>
                      <select class="dlg-select" [(ngModel)]="creditNoteForm.status">
                        <option value="Pending">Pending</option>
                        <option value="Approved">Approved</option>
                        <option value="Rejected">Rejected</option>
                      </select>
                    </div>
                  </div>
                  <div class="dlg-row two-col">
                    <div class="dlg-field">
                      <label class="dlg-label">Original Amount <span class="req">*</span></label>
                      <input type="number" class="dlg-input" [(ngModel)]="creditNoteForm.originalAmount" min="0" step="0.01">
                    </div>
                    <div class="dlg-field">
                      <label class="dlg-label">Credit Amount <span class="req">*</span></label>
                      <input type="number" class="dlg-input" [(ngModel)]="creditNoteForm.creditAmount" min="0" step="0.01">
                    </div>
                  </div>
                  <div class="dlg-row">
                    <div class="dlg-field">
                      <label class="dlg-label">Reason <span class="req">*</span></label>
                      <input type="text" class="dlg-input" [(ngModel)]="creditNoteForm.reason" placeholder="Reason for credit note">
                    </div>
                  </div>
                  <div class="dlg-row">
                    <div class="dlg-field">
                      <label class="dlg-label">Notes</label>
                      <input type="text" class="dlg-input" [(ngModel)]="creditNoteForm.notes" placeholder="Additional notes...">
                    </div>
                  </div>
                  <div class="dlg-row two-col">
                    <div class="dlg-field">
                      <label class="dlg-label checkbox-label">
                        <input type="checkbox" [(ngModel)]="creditNoteForm.reverseStock"> Reverse Stock
                      </label>
                    </div>
                    <div class="dlg-field">
                      <label class="dlg-label checkbox-label">
                        <input type="checkbox" [(ngModel)]="creditNoteForm.reverseSale"> Reverse Sale
                      </label>
                    </div>
                  </div>
                }

                <!-- ── Car Track Form ── -->
                @if (editEntity === 'carTrack') {
                  <div class="dlg-row two-col">
                    <div class="dlg-field">
                      <label class="dlg-label">Sales Rep / Trainer <span class="req">*</span></label>
                      <select class="dlg-select" [(ngModel)]="carTrackForm.salesRepName" (ngModelChange)="onCarTrackRepChange($event)">
                        <option value="">Select rep...</option>
                        @for (rep of carTrackReps; track rep.name) {
                          <option [value]="rep.name">{{ rep.name }}{{ rep.registration ? ' (' + rep.registration + ')' : '' }}</option>
                        }
                      </select>
                    </div>
                    <div class="dlg-field">
                      <label class="dlg-label">Vehicle Registration</label>
                      <input type="text" class="dlg-input" [(ngModel)]="carTrackForm.registrationNumber" placeholder="Auto-filled from rep" [readonly]="!!carTrackForm.registrationNumber">
                      @if (carTrackForm.registrationNumber) {
                        <span class="field-hint green"><mat-icon class="hint-icon">check_circle</mat-icon> Linked to CarTrack GPS</span>
                      }
                    </div>
                  </div>
                  <div class="dlg-row two-col">
                    <div class="dlg-field">
                      <label class="dlg-label">Venue / Location <span class="req">*</span></label>
                      <div class="venue-input-wrap">
                        <input #carTrackLocationInput type="text" class="dlg-input" [(ngModel)]="carTrackForm.location"
                          placeholder="Search Google Maps or select venue..." list="venuesList"
                          (input)="filterVenuesSuggestions($event)">
                        <datalist id="venuesList">
                          @for (v of filteredVenues; track v) {
                            <option [value]="v"></option>
                          }
                        </datalist>
                        @if (carTrackLocationVerified) {
                          <span class="field-hint green"><mat-icon class="hint-icon">place</mat-icon> Address verified</span>
                        }
                      </div>
                    </div>
                    <div class="dlg-field">
                      <label class="dlg-label">Province</label>
                      <select class="dlg-select" [(ngModel)]="carTrackForm.province">
                        <option value="">Select province...</option>
                        <option value="Eastern Cape">Eastern Cape</option>
                        <option value="Free State">Free State</option>
                        <option value="Gauteng">Gauteng</option>
                        <option value="KwaZulu-Natal">KwaZulu-Natal</option>
                        <option value="Limpopo">Limpopo</option>
                        <option value="Mpumalanga">Mpumalanga</option>
                        <option value="North West">North West</option>
                        <option value="Northern Cape">Northern Cape</option>
                        <option value="Western Cape">Western Cape</option>
                      </select>
                    </div>
                  </div>
                  <div class="dlg-row two-col">
                    <div class="dlg-field">
                      <label class="dlg-label">Client / Facility Visited</label>
                      <input type="text" class="dlg-input" [(ngModel)]="carTrackForm.clientVisited" placeholder="Client/facility name">
                    </div>
                    <div class="dlg-field">
                      <label class="dlg-label">Purpose of Visit</label>
                      <select class="dlg-select" [(ngModel)]="carTrackForm.purpose">
                        <option value="">Select purpose...</option>
                        <option value="NCD Awareness Training">NCD Awareness Training</option>
                        <option value="Diabetes Management Training">Diabetes Management Training</option>
                        <option value="Equipment Training">Equipment Training</option>
                        <option value="Product Demo">Product Demo</option>
                        <option value="Follow-up Visit">Follow-up Visit</option>
                        <option value="Client Meeting">Client Meeting</option>
                        <option value="Stock Delivery">Stock Delivery</option>
                        <option value="Sales Call">Sales Call</option>
                        <option value="Other">Other</option>
                      </select>
                    </div>
                  </div>
                  <div class="dlg-row two-col">
                    <div class="dlg-field">
                      <label class="dlg-label">Visit Date <span class="req">*</span></label>
                      <input type="date" class="dlg-input" [(ngModel)]="carTrackForm.visitDate">
                    </div>
                    <div class="dlg-field">
                      <label class="dlg-label">Status</label>
                      <select class="dlg-select" [(ngModel)]="carTrackForm.status">
                        <option value="Scheduled">Scheduled</option>
                        <option value="In Transit">In Transit</option>
                        <option value="Completed">Completed</option>
                      </select>
                    </div>
                  </div>
                  <div class="dlg-row two-col">
                    <div class="dlg-field">
                      <label class="dlg-label">Time Arrived</label>
                      <input type="time" class="dlg-input" [(ngModel)]="carTrackForm.timeArrived">
                    </div>
                    <div class="dlg-field">
                      <label class="dlg-label">Time Departed</label>
                      <input type="time" class="dlg-input" [(ngModel)]="carTrackForm.timeDeparted">
                    </div>
                  </div>
                  <div class="dlg-row two-col">
                    <div class="dlg-field">
                      <label class="dlg-label">Km Start</label>
                      <input type="number" class="dlg-input" [(ngModel)]="carTrackForm.kilometerStart" min="0" step="0.1" placeholder="Odometer start">
                    </div>
                    <div class="dlg-field">
                      <label class="dlg-label">Km End</label>
                      <input type="number" class="dlg-input" [(ngModel)]="carTrackForm.kilometerEnd" min="0" step="0.1" placeholder="Odometer end">
                    </div>
                  </div>
                  <div class="dlg-row">
                    <div class="dlg-field">
                      <label class="dlg-label">Notes</label>
                      <textarea class="dlg-input dlg-textarea" [(ngModel)]="carTrackForm.notes" placeholder="Additional notes..." rows="3"></textarea>
                    </div>
                  </div>
                }

                <div class="dlg-actions">
                  <button mat-stroked-button (click)="closeEditDialog()" [disabled]="editSaving">Cancel</button>
                  <button mat-flat-button color="primary" (click)="saveEditForm()" [disabled]="editSaving">
                    @if (editSaving) {
                      <mat-spinner diameter="18" strokeWidth="2"></mat-spinner> Saving...
                    } @else {
                      <mat-icon>save</mat-icon> {{ editMode === 'create' ? 'Create' : 'Save Changes' }}
                    }
                  </button>
                </div>
              </div>
            }
          </div>
        </div>
      }

      <!-- ==================== UPDATE STOCK DIALOG ==================== -->
      @if (showStockDialog) {
        <div class="dlg-backdrop" (click)="closeStockDialog()"></div>
        <div class="dlg-panel stock-panel">
          <div class="dlg-header">
            <div class="dlg-title-group">
              <div class="dlg-icon-ring"><mat-icon>sync</mat-icon></div>
              <div>
                <h2 class="dlg-title">Update Stock Levels</h2>
                <p class="dlg-subtitle">Adjust inventory quantities</p>
              </div>
            </div>
            <button mat-icon-button aria-label="Close" class="dlg-close" (click)="closeStockDialog()"><mat-icon>close</mat-icon></button>
          </div>
          <div class="dlg-body">
            @if (stockSuccess) {
              <div class="dlg-success">
                <div class="dlg-success-icon"><mat-icon>check_circle</mat-icon></div>
                <h3>Stock Updated!</h3>
                <p>{{ stockSuccessMsg }}</p>
                <div class="dlg-success-actions">
                  <button mat-flat-button color="primary" (click)="resetStockForm()"><mat-icon>sync</mat-icon> Update Another</button>
                  <button mat-stroked-button (click)="closeStockDialog()"><mat-icon>close</mat-icon> Close</button>
                </div>
              </div>
            } @else {
              @if (stockError) {
                <div class="dlg-error"><mat-icon>error_outline</mat-icon><span>{{ stockError }}</span></div>
              }
              <div class="dlg-form">
                <div class="dlg-field">
                  <label class="dlg-label">Select Item <span class="req">*</span></label>
                  <select class="dlg-select" [(ngModel)]="stockForm.itemId" (ngModelChange)="onStockItemChange()">
                    <option [ngValue]="0">-- Select an inventory item --</option>
                    @for (item of inventoryItems; track item.id) {
                      <option [ngValue]="item.id">{{ item.name }} ({{ item.sku }}) — Current: {{ item.stockAvailable }}</option>
                    }
                  </select>
                </div>
                @if (stockForm.itemId > 0) {
                  <div class="stock-current-info">
                    <div class="sci-item"><span class="sci-label">Item</span><span class="sci-value">{{ stockForm.itemName }}</span></div>
                    <div class="sci-item"><span class="sci-label">SKU</span><span class="sci-value sci-ref">{{ stockForm.itemSku }}</span></div>
                    <div class="sci-item"><span class="sci-label">Current Stock</span><span class="sci-value" [class.danger-val]="stockForm.currentStock <= stockForm.reorderLevel">{{ stockForm.currentStock }}</span></div>
                    <div class="sci-item"><span class="sci-label">Reorder Level</span><span class="sci-value">{{ stockForm.reorderLevel }}</span></div>
                  </div>
                  <div class="dlg-row two-col">
                    <div class="dlg-field">
                      <label class="dlg-label">Adjustment Type</label>
                      <select class="dlg-select" [(ngModel)]="stockForm.adjustType">
                        <option value="set">Set to exact value</option>
                        <option value="add">Add to current stock</option>
                        <option value="subtract">Subtract from stock</option>
                      </select>
                    </div>
                    <div class="dlg-field">
                      <label class="dlg-label">Quantity <span class="req">*</span></label>
                      <input type="number" class="dlg-input" [(ngModel)]="stockForm.quantity" min="0" placeholder="0">
                    </div>
                  </div>
                  @if (stockForm.quantity >= 0) {
                    <div class="stock-preview">
                      <mat-icon>inventory_2</mat-icon>
                      <span>
                        <strong>{{ stockForm.itemName }}</strong>: {{ stockForm.currentStock }}
                        <mat-icon class="stock-arrow">arrow_forward</mat-icon>
                        <strong [class.danger-val]="getNewStockValue() < stockForm.reorderLevel" [class.good-val]="getNewStockValue() >= stockForm.reorderLevel">
                          {{ getNewStockValue() }}
                        </strong>
                        ({{ getStockDiff() }})
                      </span>
                    </div>
                  }
                }
                <div class="dlg-actions">
                  <button mat-stroked-button (click)="closeStockDialog()" [disabled]="stockSaving">Cancel</button>
                  <button mat-flat-button color="primary" (click)="saveStockUpdate()" [disabled]="stockSaving || stockForm.itemId === 0">
                    @if (stockSaving) {
                      <mat-spinner diameter="18" strokeWidth="2"></mat-spinner> Saving...
                    } @else {
                      <mat-icon>save</mat-icon> Update Stock
                    }
                  </button>
                </div>
              </div>
            }
          </div>
        </div>
      }

      <!-- ==================== DELETE CONFIRMATION DIALOG ==================== -->
      @if (showDeleteDialog) {
        <div class="dlg-backdrop" (click)="closeDeleteDialog()"></div>
        <div class="dlg-panel delete-panel">
          <div class="dlg-header">
            <div class="dlg-title-group">
              <div class="dlg-icon-ring delete-icon-ring"><mat-icon>warning</mat-icon></div>
              <div>
                <h2 class="dlg-title">Confirm Delete</h2>
                <p class="dlg-subtitle">This action cannot be undone</p>
              </div>
            </div>
            <button mat-icon-button aria-label="Close" class="dlg-close" (click)="closeDeleteDialog()"><mat-icon>close</mat-icon></button>
          </div>
          <div class="dlg-body">
            <p class="delete-message">Are you sure you want to delete <strong>{{ deleteItemName }}</strong>?</p>
            @if (editError) {
              <div class="dlg-error"><mat-icon>error_outline</mat-icon><span>{{ editError }}</span></div>
            }
            <div class="dlg-actions">
              <button mat-stroked-button (click)="closeDeleteDialog()" [disabled]="editSaving">Cancel</button>
              <button mat-flat-button color="warn" (click)="confirmDelete()" [disabled]="editSaving">
                @if (editSaving) {
                  <mat-spinner diameter="18" strokeWidth="2"></mat-spinner> Deleting...
                } @else {
                  <mat-icon>delete</mat-icon> Delete
                }
              </button>
            </div>
          </div>
        </div>
      }
        <mat-tab-group class="dashboard-tabs" animationDuration="200ms" (selectedIndexChange)="onTabChange($event)">

          <!-- ==================== OVERVIEW TAB ==================== -->
          <mat-tab>
            <ng-template mat-tab-label>
              <mat-icon>dashboard</mat-icon>
              <span>Overview</span>
            </ng-template>

            <div class="tab-body">
              <!-- Provincial Breakdown -->
              <section class="panel">
                <div class="panel-header">
                  <div class="panel-title-group">
                    <div class="panel-icon blue"><mat-icon>map</mat-icon></div>
                    <div>
                      <h3>Provincial Breakdown</h3>
                      <p>Training activity across all 9 provinces</p>
                    </div>
                  </div>
                </div>
                <div class="province-grid">
                  @for (prov of dashboard?.provinceStats || []; track prov.province) {
                    <div class="province-card">
                      <div class="prov-header">
                        <mat-icon class="prov-map-icon">location_on</mat-icon>
                        <span class="province-name">{{ prov.province }}</span>
                      </div>
                      <div class="prov-metrics">
                        <div class="prov-metric">
                          <span class="prov-metric-val">{{ prov.sessions }}</span>
                          <span class="prov-metric-lbl">Sessions</span>
                        </div>
                        <div class="prov-metric">
                          <span class="prov-metric-val">{{ prov.participants | number }}</span>
                          <span class="prov-metric-lbl">Participants</span>
                        </div>
                        <div class="prov-metric">
                          <span class="prov-metric-val">{{ prov.trainers }}</span>
                          <span class="prov-metric-lbl">Trainers</span>
                        </div>
                        <div class="prov-metric">
                          <span class="prov-metric-val revenue">R{{ prov.revenue | number:'1.0-0' }}</span>
                          <span class="prov-metric-lbl">Revenue</span>
                        </div>
                      </div>
                    </div>
                  }
                  @if (!dashboard?.provinceStats?.length) {
                    <app-empty-state class="empty-placeholder" icon="map" title="No provincial figures yet"
                                     message="Province totals appear once training sessions are recorded."></app-empty-state>
                  }
                </div>
              </section>

              <!-- Equipment Distribution -->
              <section class="panel">
                <div class="panel-header">
                  <div class="panel-title-group">
                    <div class="panel-icon purple"><mat-icon>precision_manufacturing</mat-icon></div>
                    <div>
                      <h3>Equipment Distribution</h3>
                      <p>Delivery status, province breakdown &amp; item details</p>
                    </div>
                  </div>
                </div>

                <!-- Equipment Summary KPIs -->
                @if (dashboard?.equipmentStats?.length) {
                  <div class="equip-summary-strip">
                    <div class="ess-item">
                      <span class="ess-value">{{ dashboard!.equipmentTypesCount || dashboard!.equipmentStats!.length }}</span>
                      <span class="ess-label">Products</span>
                    </div>
                    <div class="ess-item">
                      <span class="ess-value">{{ (dashboard!.totalItemsOrdered || 0) | number }}</span>
                      <span class="ess-label">Total Orders</span>
                    </div>
                    <div class="ess-item">
                      <span class="ess-value">R{{ (dashboard!.totalEquipmentOrderValue || 0) | number:'1.0-0' }}</span>
                      <span class="ess-label">Total Value</span>
                    </div>
                  </div>
                }

                <div class="equip-grid">
                  @for (eq of dashboard?.equipmentStats || []; track eq.equipmentType; let i = $index) {
                    <div class="equip-card" [class.active]="expandedEquipment === eq.equipmentType" (click)="toggleEquipment(eq.equipmentType)">
                      <div class="ec-rank">{{ i + 1 }}</div>
                      <div class="ec-body">
                        <span class="ec-name" [title]="eq.equipmentType">{{ eq.equipmentType }}</span>
                        <div class="ec-metrics">
                          <span class="ec-metric"><mat-icon>shopping_cart</mat-icon> {{ eq.totalOrdered | number }}</span>
                          <span class="ec-metric ec-qty"><mat-icon>inventory_2</mat-icon> {{ getItemBreakdownTotal(eq, 'qty') | number }}</span>
                          <span class="ec-metric ec-val"><mat-icon>payments</mat-icon> R{{ eq.totalOrderValue | number:'1.0-0' }}</span>
                        </div>
                      </div>
                      @if (eq.category) {
                        <span class="ec-cat-dot" [title]="eq.category" [class.hemoglobin]="eq.category === 'HemoglobinTesting'" [class.glucose]="eq.category === 'GlucoseTesting'"></span>
                      }
                    </div>
                  }
                </div>

                <!-- Expanded Detail Panel (below grid) -->
                @if (expandedEquipment) {
                  @for (eq of dashboard?.equipmentStats || []; track eq.equipmentType) {
                    @if (expandedEquipment === eq.equipmentType) {
                      <div class="equip-detail-panel">
                        <div class="edp-header">
                          <mat-icon>precision_manufacturing</mat-icon>
                          <h4>{{ eq.equipmentType }}</h4>
                          @if (eq.category) {
                            <span class="equip-category-tag">{{ eq.category }}</span>
                          }
                          <button mat-icon-button aria-label="Close" class="edp-close" (click)="expandedEquipment = null; $event.stopPropagation()"><mat-icon>close</mat-icon></button>
                        </div>
                        <div class="edp-stats">
                          <div class="edp-stat">
                            <span class="edp-stat-val">{{ eq.totalOrdered | number }}</span>
                            <span class="edp-stat-lbl">Orders</span>
                          </div>
                          <div class="edp-stat">
                            <span class="edp-stat-val">{{ getItemBreakdownTotal(eq, 'qty') | number }}</span>
                            <span class="edp-stat-lbl">Units</span>
                          </div>
                          <div class="edp-stat">
                            <span class="edp-stat-val">R{{ eq.totalOrderValue | number:'1.0-0' }}</span>
                            <span class="edp-stat-lbl">Value</span>
                          </div>
                        </div>

                        <!-- Item Breakdown -->
                        @if (eq.itemBreakdown?.length) {
                          <div class="equip-detail-section">
                            <h5 class="eds-title"><mat-icon>category</mat-icon> Item Breakdown</h5>
                            <div class="item-breakdown-grid">
                              @for (item of eq.itemBreakdown; track item.itemType) {
                                <div class="ib-card">
                                  <div class="ib-icon"><mat-icon>widgets</mat-icon></div>
                                  <div class="ib-info">
                                    <span class="ib-name">{{ item.itemType }}</span>
                                    <span class="ib-meta">{{ item.quantity | number }} units</span>
                                  </div>
                                  <span class="ib-value">R{{ item.value | number:'1.0-0' }}</span>
                                </div>
                              }
                            </div>
                          </div>
                        }

                        <!-- Province Distribution -->
                        @if (eq.provinceDistribution?.length) {
                          <div class="equip-detail-section">
                            <h5 class="eds-title"><mat-icon>map</mat-icon> Province Distribution</h5>
                            <div class="prov-dist-table-wrap">
                              <table class="app-table">
                                <thead>
                                  <tr>
                                    <th>Province</th>
                                    <th class="num">Ordered</th>
                                    <th class="num">Delivered</th>
                                    <th class="num">Value</th>
                                    <th class="num">Rate</th>
                                  </tr>
                                </thead>
                                <tbody>
                                  @for (pd of eq.provinceDistribution; track pd.province) {
                                    <tr>
                                      <td class="primary-cell">{{ pd.province }}</td>
                                      <td class="num">{{ pd.ordered | number }}</td>
                                      <td class="num">{{ pd.delivered | number }}</td>
                                      <td class="num">{{ pd.orderValue > 0 ? 'R' + (pd.orderValue | number:'1.0-0') : '—' }}</td>
                                      <td class="num">
                                        <span class="rate-pill" [class.good]="pd.percentage >= 80" [class.mid]="pd.percentage >= 50 && pd.percentage < 80" [class.low]="pd.percentage < 50">
                                          {{ pd.percentage | number:'1.1-1' }}%
                                        </span>
                                      </td>
                                    </tr>
                                  }
                                </tbody>
                              </table>
                            </div>
                          </div>
                        }
                      </div>
                    }
                  }
                }
                  @if (!dashboard?.equipmentStats?.length) {
                    <app-empty-state icon="precision_manufacturing" title="No equipment orders yet"
                                     message="Equipment ordered through the HBA1C system shows here with its delivery status."></app-empty-state>
                  }
              </section>

              <!-- National Summary -->
              <section class="panel">
                <div class="panel-header">
                  <div class="panel-title-group">
                    <div class="panel-icon teal"><mat-icon>analytics</mat-icon></div>
                    <div>
                      <h3>National Summary</h3>
                      <p>Aggregate totals across the programme</p>
                    </div>
                  </div>
                </div>
                <div class="national-grid">
                  <div class="natl-card">
                    <div class="natl-icon blue"><mat-icon>school</mat-icon></div>
                    <span class="natl-val">{{ dashboard?.nationalTotals?.totalTrainingSessions || 0 | number }}</span>
                    <span class="natl-lbl">Training Sessions</span>
                  </div>
                  <div class="natl-card">
                    <div class="natl-icon green"><mat-icon>person</mat-icon></div>
                    <span class="natl-val">{{ dashboard?.nationalTotals?.totalTrainers || 0 | number }}</span>
                    <span class="natl-lbl">Trainers</span>
                  </div>
                  <div class="natl-card">
                    <div class="natl-icon orange"><mat-icon>groups</mat-icon></div>
                    <span class="natl-val">{{ dashboard?.nationalTotals?.totalParticipants || 0 | number }}</span>
                    <span class="natl-lbl">Participants</span>
                  </div>
                  <div class="natl-card">
                    <div class="natl-icon purple"><mat-icon>shopping_cart</mat-icon></div>
                    <span class="natl-val">{{ dashboard?.nationalTotals?.totalSales || 0 | number }}</span>
                    <span class="natl-lbl">Total Sales</span>
                  </div>
                  <div class="natl-card">
                    <div class="natl-icon teal"><mat-icon>attach_money</mat-icon></div>
                    <span class="natl-val">R{{ dashboard?.nationalTotals?.totalRevenue || 0 | number:'1.0-0' }}</span>
                    <span class="natl-lbl">Total Revenue</span>
                  </div>
                  <div class="natl-card">
                    <div class="natl-icon red"><mat-icon>local_shipping</mat-icon></div>
                    <span class="natl-val">{{ dashboard?.nationalTotals?.totalDeliveries || 0 | number }}</span>
                    <span class="natl-lbl">Deliveries</span>
                  </div>
                </div>
              </section>
            </div>
          </mat-tab>

          <!-- ==================== TRAINING TAB ==================== -->
          <mat-tab>
            <ng-template mat-tab-label>
              <mat-icon>school</mat-icon>
              <span>Training</span>
              @if (dashboard?.trainingStats?.totalSessions) {
                <span class="tab-count">{{ dashboard?.trainingStats?.totalSessions }}</span>
              }
            </ng-template>

            <div class="tab-body">
              <!-- Training Mini KPIs -->
              <div class="stat-bar">
                <div class="stat-chip blue">
                  <mat-icon>check_circle</mat-icon>
                  <div class="sc-text">
                    <span class="sc-val">{{ dashboard?.trainingStats?.completedSessions || 0 }}</span>
                    <span class="sc-lbl">Completed</span>
                  </div>
                </div>
                <div class="stat-chip orange">
                  <mat-icon>pending</mat-icon>
                  <div class="sc-text">
                    <span class="sc-val">{{ dashboard?.trainingStats?.inProgressSessions || 0 }}</span>
                    <span class="sc-lbl">In Progress</span>
                  </div>
                </div>
                <div class="stat-chip green">
                  <mat-icon>groups</mat-icon>
                  <div class="sc-text">
                    <span class="sc-val">{{ dashboard?.trainingStats?.totalParticipants || 0 | number }}</span>
                    <span class="sc-lbl">Total Participants</span>
                  </div>
                </div>
                <div class="stat-chip purple">
                  <mat-icon>speed</mat-icon>
                  <div class="sc-text">
                    <span class="sc-val">{{ dashboard?.trainingStats?.completionRate || 0 | number:'1.0-0' }}%</span>
                    <span class="sc-lbl">Completion Rate</span>
                  </div>
                </div>
              </div>

              <!-- Training Sessions Table -->
              <section class="panel">
                <div class="panel-header">
                  <div class="panel-title-group">
                    <div class="panel-icon blue"><mat-icon>list_alt</mat-icon></div>
                    <div>
                      <h3>Training Sessions</h3>
                      <p>{{ trainingSessions.length }} sessions loaded</p>
                    </div>
                  </div>
                  <button mat-stroked-button (click)="loadTraining()">
                    <mat-icon>refresh</mat-icon> Refresh
                  </button>
                  <button mat-flat-button color="primary" (click)="openCreateDialog('training')">
                    <mat-icon>add</mat-icon> Add Training
                  </button>
                </div>

                @if (trainingLoading) {
                  <app-skeleton-rows [rows]="5" [avatar]="false"></app-skeleton-rows>
                } @else {
                  <div class="table-wrap">
                    <table class="app-table">
                      <thead>
                        <tr>
                          <th>Training Name</th>
                          <th>Province</th>
                          <th>Venue</th>
                          <th>Trainer</th>
                          <th>Date</th>
                          <th class="center">Participants</th>
                          <th class="center">Status</th>
                          <th class="center">Files</th>
                          <th class="center">Actions</th>
                        </tr>
                      </thead>
                      <tbody>
                        @for (session of trainingSessions; track session.id) {
                          <tr>
                            <td class="primary-cell">{{ session.trainingName }}</td>
                            <td>
                              <span class="province-tag">{{ session.provinceName }}</span>
                            </td>
                            <td class="secondary-text">{{ session.venue }}</td>
                            <td class="secondary-text">{{ getTrainerName(session) }}</td>
                            <td class="mono-text">{{ session.startDate | date:'dd MMM yyyy' }}</td>
                            <td class="center">
                              <span class="num-badge blue">{{ session.numberOfParticipants }}</span>
                            </td>
                            <td class="center">
                              <app-status-chip [status]="session.statusText || 'Unknown'"></app-status-chip>
                            </td>
                            <td class="center">
                              <button aria-label="View / Upload Attachments" mat-icon-button class="action-attach" matTooltip="View / Upload Attachments" (click)="openTrainingAttachmentsPanel(session)">
                                <mat-icon>attach_file</mat-icon>
                              </button>
                              @if (trainingAttachmentCounts[session.id!]) {
                                <span class="attach-count-badge">{{ trainingAttachmentCounts[session.id!] }}</span>
                              }
                            </td>
                            <td class="center actions-cell">
                              <button aria-label="Edit" mat-icon-button class="action-edit" matTooltip="Edit" (click)="openEditDialog('training', session)">
                                <mat-icon>edit</mat-icon>
                              </button>
                              <button aria-label="Delete" mat-icon-button class="action-delete" matTooltip="Delete" (click)="openDeleteDialog('training', session.id!, session.trainingName)">
                                <mat-icon>delete</mat-icon>
                              </button>
                            </td>
                          </tr>
                        }
                        @if (!trainingSessions.length) {
                          <tr class="empty-row"><td colspan="9">
                            <app-empty-state icon="school" title="No training sessions yet"
                                             message="Sessions recorded in the HBA1C system show here.">
                              <button mat-stroked-button (click)="openCreateDialog('training')"><mat-icon>add</mat-icon> Add training</button>
                            </app-empty-state>
                          </td></tr>
                        }
                      </tbody>
                    </table>
                  </div>
                }

                <!-- Training Attachments Slide-out Panel -->
                @if (showTrainingAttachmentsPanel && trainingAttachmentsPanelSession) {
                  <div class="attachments-overlay" (click)="closeTrainingAttachmentsPanel()"></div>
                  <div class="attachments-panel">
                    <div class="attachments-panel-header">
                      <div class="attachments-panel-title">
                        <mat-icon>attach_file</mat-icon>
                        <div>
                          <h4>Attachments</h4>
                          <span class="attachments-panel-sub">{{ trainingAttachmentsPanelSession.trainingName }} — {{ trainingAttachmentsPanelSession.venue }}</span>
                        </div>
                      </div>
                      <button aria-label="Close" mat-icon-button (click)="closeTrainingAttachmentsPanel()" matTooltip="Close"><mat-icon>close</mat-icon></button>
                    </div>

                    <div class="attachments-panel-upload">
                      <label class="upload-drop-zone">
                        <mat-icon class="upload-icon">cloud_upload</mat-icon>
                        <span>Click to upload files</span>
                        <span class="upload-hint">PDF, Images, Word, Excel — up to 50 MB</span>
                        <input type="file" multiple hidden (change)="onTrainingAttachmentFileSelected($event)"
                               accept=".pdf,.doc,.docx,.xls,.xlsx,.png,.jpg,.jpeg,.gif,.bmp,.tiff,.csv,.txt">
                      </label>
                      @if (trainingAttachmentUploading) {
                        <div class="upload-progress"><span>Uploading...</span><mat-progress-bar mode="indeterminate"></mat-progress-bar></div>
                      }
                    </div>

                    <div class="attachments-panel-list">
                      @if (trainingAttachmentsLoading) {
                        <app-skeleton-rows [rows]="3" [avatar]="true"></app-skeleton-rows>
                      } @else if (!trainingAttachments.length) {
                        <app-empty-state icon="folder_open" title="No files attached yet"
                                         message="Upload attendance registers, photos or reports for this session above."></app-empty-state>
                      } @else {
                        @for (att of trainingAttachments; track att.id) {
                          <div class="attachment-item">
                            <div class="attachment-icon">
                              <mat-icon>{{ getFileIcon(att.contentType) }}</mat-icon>
                            </div>
                            <div class="attachment-info">
                              <span class="attachment-name">{{ att.fileName }}</span>
                              <span class="attachment-meta">{{ formatFileSize(att.fileSize) }} · {{ att.uploadedAt | date:'dd MMM yyyy HH:mm' }}</span>
                            </div>
                            <div class="attachment-actions">
                              <button aria-label="Download" mat-icon-button matTooltip="Download" (click)="downloadTrainingAttachment(att)">
                                <mat-icon>download</mat-icon>
                              </button>
                              <button aria-label="Delete" mat-icon-button matTooltip="Delete" class="action-delete" (click)="deleteTrainingAttachment(att)">
                                <mat-icon>delete</mat-icon>
                              </button>
                            </div>
                          </div>
                        }
                      }
                    </div>
                  </div>
                }
              </section>
            </div>
          </mat-tab>

          <!-- ==================== INVENTORY TAB ==================== -->
          <mat-tab>
            <ng-template mat-tab-label>
              <mat-icon>inventory_2</mat-icon>
              <span>Inventory</span>
              @if (dashboard?.inventoryStats?.lowStockItems) {
                <span class="tab-count warn">{{ dashboard?.inventoryStats?.lowStockItems }}</span>
              }
            </ng-template>

            <div class="tab-body">
              <!-- Inventory Stats -->
              <div class="stat-bar">
                <div class="stat-chip blue">
                  <mat-icon>category</mat-icon>
                  <div class="sc-text">
                    <span class="sc-val">{{ dashboard?.inventoryStats?.totalItems || 0 | number }}</span>
                    <span class="sc-lbl">Total Items</span>
                  </div>
                </div>
                <div class="stat-chip green">
                  <mat-icon>payments</mat-icon>
                  <div class="sc-text">
                    <span class="sc-val">R{{ dashboard?.inventoryStats?.totalValue || 0 | number:'1.0-0' }}</span>
                    <span class="sc-lbl">Total Value</span>
                  </div>
                </div>
                <div class="stat-chip orange">
                  <mat-icon>warning</mat-icon>
                  <div class="sc-text">
                    <span class="sc-val">{{ dashboard?.inventoryStats?.lowStockItems || 0 }}</span>
                    <span class="sc-lbl">Low Stock</span>
                  </div>
                </div>
                <div class="stat-chip red">
                  <mat-icon>error</mat-icon>
                  <div class="sc-text">
                    <span class="sc-val">{{ dashboard?.inventoryStats?.outOfStockItems || 0 }}</span>
                    <span class="sc-lbl">Out of Stock</span>
                  </div>
                </div>
              </div>

              <!-- Low Stock Alerts -->
              @if (dashboard?.lowStockItems?.length) {
                <section class="panel alert-panel">
                  <div class="panel-header">
                    <div class="panel-title-group">
                      <div class="panel-icon orange"><mat-icon>warning</mat-icon></div>
                      <div>
                        <h3>Low Stock Alerts</h3>
                        <p>{{ dashboard?.lowStockItems?.length }} items need attention</p>
                      </div>
                    </div>
                  </div>
                  <div class="alert-grid">
                    @for (item of dashboard?.lowStockItems || []; track item.id) {
                      <div class="alert-card">
                        <div class="alert-top">
                          <span class="alert-name">{{ item.name }}</span>
                          <app-status-chip status="Low Stock" tone="warn"></app-status-chip>
                        </div>
                        <div class="alert-meta">
                          <span>SKU: <strong>{{ item.sku }}</strong></span>
                          <span>Stock: <strong class="danger-val">{{ item.stockAvailable }}</strong> / Reorder: {{ item.reorderLevel }}</span>
                        </div>
                        <mat-progress-bar
                          mode="determinate"
                          [value]="item.reorderLevel > 0 ? (item.stockAvailable / item.reorderLevel) * 100 : 0"
                          color="warn"
                        ></mat-progress-bar>
                      </div>
                    }
                  </div>
                </section>
              }

              <!-- All Inventory -->
              <section class="panel">
                <div class="panel-header">
                  <div class="panel-title-group">
                    <div class="panel-icon purple"><mat-icon>list_alt</mat-icon></div>
                    <div>
                      <h3>All Inventory Items</h3>
                      <p>{{ inventoryItems.length }} items loaded</p>
                    </div>
                  </div>
                  <button mat-stroked-button (click)="loadInventory()">
                    <mat-icon>refresh</mat-icon> Refresh
                  </button>
                  <button mat-stroked-button (click)="openStockUpdateDialog()">
                    <mat-icon>sync</mat-icon> Update Stock
                  </button>
                  <button mat-flat-button color="primary" (click)="openCreateDialog('inventory')">
                    <mat-icon>add</mat-icon> Add Item
                  </button>
                </div>

                @if (inventoryLoading) {
                  <app-skeleton-rows [rows]="5" [avatar]="false"></app-skeleton-rows>
                } @else {
                  <div class="table-wrap">
                    <table class="app-table">
                      <thead>
                        <tr>
                          <th>Name</th>
                          <th>SKU</th>
                          <th>Category</th>
                          <th class="num">Stock</th>
                          <th class="num">Reorder</th>
                          <th class="num">Unit Price</th>
                          <th>Supplier</th>
                          <th class="center">Status</th>
                          <th class="center">Actions</th>
                        </tr>
                      </thead>
                      <tbody>
                        @for (item of inventoryItems; track item.id) {
                          <tr [class.alert-row]="item.stockAvailable <= item.reorderLevel">
                            <td class="primary-cell">{{ item.name }}</td>
                            <td class="ref">{{ item.sku }}</td>
                            <td><span class="category-tag">{{ item.categoryText }}</span></td>
                            <td class="num" [class.danger-val]="item.stockAvailable <= item.reorderLevel">
                              {{ item.stockAvailable | number }}
                            </td>
                            <td class="num secondary-text">{{ item.reorderLevel | number }}</td>
                            <td class="num money-val">R{{ item.unitPrice | number:'1.2-2' }}</td>
                            <td class="secondary-text">{{ item.supplier }}</td>
                            <td class="center">
                              <app-status-chip [status]="item.statusText || (item.stockAvailable <= item.reorderLevel ? 'Low Stock' : 'In Stock')"
                                               [tone]="item.stockAvailable <= item.reorderLevel ? 'warn' : 'ok'"></app-status-chip>
                            </td>
                            <td class="center actions-cell">
                              <button aria-label="Edit" mat-icon-button class="action-edit" matTooltip="Edit" (click)="openEditDialog('inventory', item)">
                                <mat-icon>edit</mat-icon>
                              </button>
                              <button aria-label="Delete" mat-icon-button class="action-delete" matTooltip="Delete" (click)="openDeleteDialog('inventory', item.id!, item.name)">
                                <mat-icon>delete</mat-icon>
                              </button>
                            </td>
                          </tr>
                        }
                        @if (!inventoryItems.length) {
                          <tr class="empty-row"><td colspan="9">
                            <app-empty-state icon="inventory_2" title="No inventory items yet"
                                             message="Items stocked for the HBA1C programme show here.">
                              <button mat-stroked-button (click)="openCreateDialog('inventory')"><mat-icon>add</mat-icon> Add item</button>
                            </app-empty-state>
                          </td></tr>
                        }
                      </tbody>
                    </table>
                  </div>
                }
              </section>
            </div>
          </mat-tab>

          <!-- ==================== SALES TAB ==================== -->
          <mat-tab>
            <ng-template mat-tab-label>
              <mat-icon>point_of_sale</mat-icon>
              <span>Sales</span>
            </ng-template>

            <div class="tab-body">
              <!-- Sales Stats -->
              <div class="stat-bar">
                <div class="stat-chip blue">
                  <mat-icon>receipt_long</mat-icon>
                  <div class="sc-text">
                    <span class="sc-val">{{ dashboard?.salesStats?.totalSales || 0 | number }}</span>
                    <span class="sc-lbl">Total Sales</span>
                  </div>
                </div>
                <div class="stat-chip green">
                  <mat-icon>trending_up</mat-icon>
                  <div class="sc-text">
                    <span class="sc-val">R{{ dashboard?.salesStats?.totalRevenue || 0 | number:'1.0-0' }}</span>
                    <span class="sc-lbl">Revenue</span>
                  </div>
                </div>
                <div class="stat-chip teal">
                  <mat-icon>shopping_bag</mat-icon>
                  <div class="sc-text">
                    <span class="sc-val">R{{ dashboard?.salesStats?.averageOrderValue || 0 | number:'1.0-0' }}</span>
                    <span class="sc-lbl">Avg Order</span>
                  </div>
                </div>
                <div class="stat-chip orange">
                  <mat-icon>hourglass_empty</mat-icon>
                  <div class="sc-text">
                    <span class="sc-val">{{ dashboard?.salesStats?.pendingOrders || 0 }}</span>
                    <span class="sc-lbl">Pending</span>
                  </div>
                </div>
              </div>

              <!-- Provincial Sales -->
              <section class="panel">
                <div class="panel-header">
                  <div class="panel-title-group">
                    <div class="panel-icon blue"><mat-icon>map</mat-icon></div>
                    <div>
                      <h3>Sales by Province</h3>
                      <p>Revenue & delivery performance per province</p>
                    </div>
                  </div>
                </div>
                <div class="prov-sales-grid">
                  @for (prov of dashboard?.provincialData || []; track prov.province) {
                    <div class="prov-sale-card">
                      <div class="psc-top">
                        <span class="psc-province">{{ prov.province }}</span>
                        <span class="psc-revenue">R{{ prov.revenue | number:'1.0-0' }}</span>
                      </div>
                      <div class="psc-meta">
                        <span>{{ prov.orderCount | number }} orders</span>
                        <span>{{ prov.totalDelivered }}/{{ prov.totalOrdered }} delivered</span>
                      </div>
                      <div class="psc-bar-wrap">
                        <mat-progress-bar mode="determinate" [value]="prov.deliveryRate"></mat-progress-bar>
                        <span class="psc-rate">{{ prov.deliveryRate | number:'1.0-0' }}%</span>
                      </div>
                    </div>
                  }
                  @if (!dashboard?.provincialData?.length) {
                    <app-empty-state class="empty-placeholder" icon="point_of_sale" title="No provincial sales yet"
                                     message="Revenue and delivery rates per province appear once sales are recorded."></app-empty-state>
                  }
                </div>
              </section>

              <!-- Top Products -->
              <section class="panel">
                <div class="panel-header">
                  <div class="panel-title-group">
                    <div class="panel-icon orange"><mat-icon>star</mat-icon></div>
                    <div>
                      <h3>Top Products</h3>
                      <p>Best selling products by revenue</p>
                    </div>
                  </div>
                </div>
                <div class="top-products">
                  @for (prod of dashboard?.topProducts || []; track prod.productName; let i = $index) {
                    <div class="tp-row">
                      <span class="tp-rank" [class]="'rank-' + (i < 3 ? i + 1 : 'other')">#{{ i + 1 }}</span>
                      <div class="tp-info">
                        <span class="tp-name">{{ prod.productName }}</span>
                        <span class="tp-meta">{{ prod.quantitySold | number }} units &middot; {{ prod.orderCount }} orders</span>
                      </div>
                      <span class="tp-revenue">R{{ prod.revenue | number:'1.0-0' }}</span>
                    </div>
                  }
                  @if (!dashboard?.topProducts?.length) {
                    <app-empty-state icon="star" title="No product sales yet" [compact]="true"
                                     message="Best sellers are ranked here once sales are recorded."></app-empty-state>
                  }
                </div>
              </section>

              <!-- Recent Sales Table -->
              <section class="panel">
                <div class="panel-header">
                  <div class="panel-title-group">
                    <div class="panel-icon green"><mat-icon>receipt_long</mat-icon></div>
                    <div>
                      <h3>Recent Sales</h3>
                      <p>{{ salesList.length }} sales loaded</p>
                    </div>
                  </div>
                  <button mat-stroked-button (click)="loadSales()">
                    <mat-icon>refresh</mat-icon> Refresh
                  </button>
                  <button mat-flat-button color="primary" (click)="openCreateDialog('sale')">
                    <mat-icon>add</mat-icon> Add Sale
                  </button>
                </div>

                @if (salesLoading) {
                  <app-skeleton-rows [rows]="5" [avatar]="false"></app-skeleton-rows>
                } @else {
                  <div class="table-wrap">
                    <table class="app-table">
                      <thead>
                        <tr>
                          <th>Sale #</th>
                          <th>Customer</th>
                          <th>Date</th>
                          <th class="center">Items</th>
                          <th class="num">Total</th>
                          <th class="center">Credit</th>
                          <th class="center">Actions</th>
                        </tr>
                      </thead>
                      <tbody>
                        @for (sale of salesList; track sale.id) {
                          <tr>
                            <td class="ref">{{ sale.saleNumber }}</td>
                            <td class="primary-cell">{{ sale.customerName }}</td>
                            <td class="mono-text">{{ sale.saleDate | date:'dd MMM yyyy' }}</td>
                            <td class="center">
                              <span class="num-badge subtle">{{ sale.saleItems?.length || 0 }}</span>
                            </td>
                            <td class="num money-val">R{{ sale.total | number:'1.2-2' }}</td>
                            <td class="center">
                              @if (sale.hasCreditNote) {
                                <app-status-chip [status]="'R' + (sale.creditedAmount || 0 | number:'1.2-2')" tone="warn"></app-status-chip>
                              } @else {
                                <app-status-chip status="OK" tone="ok"></app-status-chip>
                              }
                            </td>
                            <td class="center actions-cell">
                              <button aria-label="Edit" mat-icon-button class="action-edit" matTooltip="Edit" (click)="openEditDialog('sale', sale)">
                                <mat-icon>edit</mat-icon>
                              </button>
                              <button aria-label="Delete" mat-icon-button class="action-delete" matTooltip="Delete" (click)="openDeleteDialog('sale', sale.id!, sale.saleNumber)">
                                <mat-icon>delete</mat-icon>
                              </button>
                            </td>
                          </tr>
                        }
                        @if (!salesList.length) {
                          <tr class="empty-row"><td colspan="7">
                            <app-empty-state icon="receipt_long" title="No sales yet"
                                             message="Sales recorded in the HBA1C system show here.">
                              <button mat-stroked-button (click)="openCreateDialog('sale')"><mat-icon>add</mat-icon> Add sale</button>
                            </app-empty-state>
                          </td></tr>
                        }
                      </tbody>
                    </table>
                  </div>
                }
              </section>
            </div>
          </mat-tab>

          <!-- ==================== CREDIT NOTES TAB ==================== -->
          <mat-tab>
            <ng-template mat-tab-label>
              <mat-icon>receipt</mat-icon>
              <span>Credit Notes</span>
            </ng-template>

            <div class="tab-body">
              <section class="panel">
                <div class="panel-header">
                  <div class="panel-title-group">
                    <div class="panel-icon red"><mat-icon>receipt</mat-icon></div>
                    <div>
                      <h3>Credit Notes</h3>
                      <p>{{ creditNotes.length }} notes loaded</p>
                    </div>
                  </div>
                  <button mat-stroked-button (click)="loadCreditNotes()">
                    <mat-icon>refresh</mat-icon> Refresh
                  </button>
                  <button mat-flat-button color="primary" (click)="openCreateDialog('creditNote')">
                    <mat-icon>add</mat-icon> Add Credit Note
                  </button>
                </div>

                @if (creditNotesLoading) {
                  <app-skeleton-rows [rows]="5" [avatar]="false"></app-skeleton-rows>
                } @else {
                  <div class="table-wrap">
                    <table class="app-table">
                      <thead>
                        <tr>
                          <th>Credit Note #</th>
                          <th>Invoice #</th>
                          <th>Customer</th>
                          <th class="num">Original</th>
                          <th class="num">Credit</th>
                          <th>Reason</th>
                          <th>Created</th>
                          <th class="center">Status</th>
                          <th class="center">Files</th>
                          <th class="center">Actions</th>
                        </tr>
                      </thead>
                      <tbody>
                        @for (cn of creditNotes; track cn.id) {
                          <tr>
                            <td class="ref">{{ cn.creditNoteNumber }}</td>
                            <td class="ref">{{ cn.invoiceNumber }}</td>
                            <td class="primary-cell">{{ cn.customerName }}</td>
                            <td class="num money-val">R{{ cn.originalAmount | number:'1.2-2' }}</td>
                            <td class="num danger-val">-R{{ cn.creditAmount | number:'1.2-2' }}</td>
                            <td class="secondary-text reason-cell">{{ cn.reason }}</td>
                            <td class="mono-text">{{ cn.createdDate | date:'dd MMM yyyy' }}</td>
                            <td class="center">
                              <app-status-chip [status]="cn.status"></app-status-chip>
                            </td>
                            <td class="center">
                              <button aria-label="View / Upload Attachments" mat-icon-button class="action-attach" matTooltip="View / Upload Attachments" (click)="openAttachmentsPanel(cn)">
                                <mat-icon>attach_file</mat-icon>
                              </button>
                              @if (creditNoteAttachmentCounts[cn.id]) {
                                <span class="attach-count-badge">{{ creditNoteAttachmentCounts[cn.id] }}</span>
                              }
                            </td>
                            <td class="center actions-cell">
                              <button aria-label="Edit" mat-icon-button class="action-edit" matTooltip="Edit" (click)="openEditDialog('creditNote', cn)">
                                <mat-icon>edit</mat-icon>
                              </button>
                              <button aria-label="Delete" mat-icon-button class="action-delete" matTooltip="Delete" (click)="openDeleteDialog('creditNote', cn.id, cn.creditNoteNumber)">
                                <mat-icon>delete</mat-icon>
                              </button>
                            </td>
                          </tr>
                        }
                        @if (!creditNotes.length) {
                          <tr class="empty-row"><td colspan="10">
                            <app-empty-state icon="receipt" title="No credit notes yet"
                                             message="Credit notes raised against HBA1C invoices show here.">
                              <button mat-stroked-button (click)="openCreateDialog('creditNote')"><mat-icon>add</mat-icon> Add credit note</button>
                            </app-empty-state>
                          </td></tr>
                        }
                      </tbody>
                    </table>
                  </div>
                }

                <!-- Attachments Slide-out Panel -->
                @if (showAttachmentsPanel && attachmentsPanelCreditNote) {
                  <div class="attachments-overlay" (click)="closeAttachmentsPanel()"></div>
                  <div class="attachments-panel">
                    <div class="attachments-panel-header">
                      <div class="attachments-panel-title">
                        <mat-icon>attach_file</mat-icon>
                        <div>
                          <h4>Attachments</h4>
                          <span class="attachments-panel-sub">{{ attachmentsPanelCreditNote.creditNoteNumber }} — {{ attachmentsPanelCreditNote.customerName }}</span>
                        </div>
                      </div>
                      <button aria-label="Close" mat-icon-button (click)="closeAttachmentsPanel()" matTooltip="Close"><mat-icon>close</mat-icon></button>
                    </div>

                    <div class="attachments-panel-upload">
                      <label class="upload-drop-zone">
                        <mat-icon class="upload-icon">cloud_upload</mat-icon>
                        <span>Click to upload files</span>
                        <span class="upload-hint">PDF, Images, Word, Excel — up to 50 MB</span>
                        <input type="file" multiple hidden (change)="onAttachmentFileSelected($event)"
                               accept=".pdf,.doc,.docx,.xls,.xlsx,.png,.jpg,.jpeg,.gif,.bmp,.tiff,.csv,.txt">
                      </label>
                      @if (attachmentUploading) {
                        <div class="upload-progress"><span>Uploading...</span><mat-progress-bar mode="indeterminate"></mat-progress-bar></div>
                      }
                    </div>

                    <div class="attachments-panel-list">
                      @if (attachmentsLoading) {
                        <app-skeleton-rows [rows]="3" [avatar]="true"></app-skeleton-rows>
                      } @else if (!creditNoteAttachments.length) {
                        <app-empty-state icon="folder_open" title="No files attached yet"
                                         message="Upload the signed credit note or supporting documents above."></app-empty-state>
                      } @else {
                        @for (att of creditNoteAttachments; track att.id) {
                          <div class="attachment-item">
                            <div class="attachment-icon">
                              <mat-icon>{{ getFileIcon(att.contentType) }}</mat-icon>
                            </div>
                            <div class="attachment-info">
                              <span class="attachment-name">{{ att.fileName }}</span>
                              <span class="attachment-meta">{{ formatFileSize(att.fileSize) }} · {{ att.uploadedAt | date:'dd MMM yyyy HH:mm' }}</span>
                            </div>
                            <div class="attachment-actions">
                              <button aria-label="Download" mat-icon-button matTooltip="Download" (click)="downloadAttachment(att)">
                                <mat-icon>download</mat-icon>
                              </button>
                              <button aria-label="Delete" mat-icon-button matTooltip="Delete" class="action-delete" (click)="deleteAttachment(att)">
                                <mat-icon>delete</mat-icon>
                              </button>
                            </div>
                          </div>
                        }
                      }
                    </div>
                  </div>
                }
              </section>
            </div>
          </mat-tab>

          <!-- ==================== CAR TRACK TAB ==================== -->
          <mat-tab>
            <ng-template mat-tab-label>
              <mat-icon>directions_car</mat-icon>
              <span>Car Track</span>
              @if (carTrackEntries.length) {
                <span class="tab-count">{{ carTrackEntries.length }}</span>
              }
            </ng-template>

            <div class="tab-body">
              <!-- Stats Cards -->
              @if (carTrackStats) {
                <div class="car-track-stats-grid">
                  <div class="ct-stat-card">
                    <div class="ct-stat-icon blue"><mat-icon>people</mat-icon></div>
                    <div class="ct-stat-info">
                      <span class="ct-stat-val">{{ carTrackStats.totalReps }}</span>
                      <span class="ct-stat-lbl">Sales Reps</span>
                    </div>
                  </div>
                  <div class="ct-stat-card">
                    <div class="ct-stat-icon green"><mat-icon>place</mat-icon></div>
                    <div class="ct-stat-info">
                      <span class="ct-stat-val">{{ carTrackStats.totalEntries }}</span>
                      <span class="ct-stat-lbl">Total Visits</span>
                    </div>
                  </div>
                  <div class="ct-stat-card">
                    <div class="ct-stat-icon orange"><mat-icon>speed</mat-icon></div>
                    <div class="ct-stat-info">
                      <span class="ct-stat-val">{{ carTrackStats.totalKilometers | number:'1.0-0' }} km</span>
                      <span class="ct-stat-lbl">Total Distance</span>
                    </div>
                  </div>
                  <div class="ct-stat-card">
                    <div class="ct-stat-icon purple"><mat-icon>calendar_month</mat-icon></div>
                    <div class="ct-stat-info">
                      <span class="ct-stat-val">{{ carTrackStats.thisMonthVisits }}</span>
                      <span class="ct-stat-lbl">This Month</span>
                    </div>
                  </div>
                </div>
              }

              <!-- Live GPS Tracking Section -->
              <section class="panel live-tracking-panel">
                <div class="panel-header">
                  <div class="panel-title-group">
                    <div class="panel-icon green"><mat-icon>gps_fixed</mat-icon></div>
                    <div>
                      <h3>Live Vehicle Tracking</h3>
                      <p>Real-time GPS locations from CarTrack</p>
                    </div>
                  </div>
                  <div class="live-pulse-wrap">
                    @if (!liveTrackingLoading) {
                      <span class="live-dot"></span>
                      <span class="live-label">LIVE</span>
                    }
                  </div>
                  <button mat-stroked-button (click)="loadLiveLocations()" [disabled]="liveTrackingLoading">
                    @if (liveTrackingLoading) {
                      <mat-spinner diameter="16" strokeWidth="2"></mat-spinner>
                    } @else {
                      <mat-icon>refresh</mat-icon>
                    }
                    Refresh
                  </button>
                </div>

                @if (liveTrackingLoading && !liveVehicles.length) {
                  <app-skeleton-rows [rows]="4" [avatar]="true"></app-skeleton-rows>
                } @else {
                  <div class="live-vehicles-grid">
                    @for (v of liveVehicles; track v.registration) {
                      <div class="live-vehicle-card" [class.status-moving]="v.status === 'moving'" [class.status-idling]="v.status === 'idling'" [class.status-stopped]="v.status === 'stopped'" [class.status-offline]="v.status === 'offline' || v.status === 'not-found'">
                        <div class="lv-header">
                          <div class="lv-avatar-wrap">
                            <div class="lv-avatar">{{ v.driverName.charAt(0) }}</div>
                            <span class="lv-status-dot" [class]="'dot-' + v.status"></span>
                          </div>
                          <div class="lv-name-block">
                            <span class="lv-driver">{{ v.driverName }}</span>
                            <span class="lv-reg">{{ v.registration }}</span>
                          </div>
                          <app-status-chip [status]="v.status === 'moving' ? 'Moving' : v.status === 'idling' ? 'Idling' : v.status === 'stopped' ? 'Stopped' : 'Offline'"
                                           [tone]="v.status === 'moving' ? 'ok' : v.status === 'idling' ? 'warn' : v.status === 'stopped' ? 'info' : 'neutral'"></app-status-chip>
                        </div>
                        <div class="lv-body">
                          @if (v.location) {
                            <div class="lv-location">
                              <mat-icon class="lv-loc-icon">place</mat-icon>
                              <span>{{ v.location.address }}</span>
                            </div>
                            <div class="lv-meta-row">
                              <div class="lv-meta">
                                <mat-icon>speed</mat-icon>
                                <span>{{ v.speed | number:'1.0-0' }} km/h</span>
                              </div>
                              <div class="lv-meta">
                                <mat-icon>schedule</mat-icon>
                                <span>{{ getTimeAgo(v.lastUpdate) }}</span>
                              </div>
                              <div class="lv-meta">
                                <mat-icon>badge</mat-icon>
                                <span>{{ v.unitId }}</span>
                              </div>
                            </div>
                            <div class="lv-coords">
                              <a [href]="'https://www.google.com/maps?q=' + v.location.latitude + ',' + v.location.longitude" target="_blank" class="lv-map-link">
                                <mat-icon class="lv-map-icon">map</mat-icon>
                                {{ v.location.latitude | number:'1.5-5' }}, {{ v.location.longitude | number:'1.5-5' }}
                              </a>
                            </div>
                          } @else {
                            <div class="lv-no-signal">
                              <mat-icon>signal_wifi_off</mat-icon>
                              <span>No GPS signal available</span>
                            </div>
                          }
                          <div class="lv-actions">
                            <button mat-stroked-button class="lv-history-btn" (click)="loadTripHistory(v)" [disabled]="tripHistoryLoading">
                              <mat-icon>history</mat-icon>
                              @if (tripHistoryLoading && tripHistoryReg === v.registration && !historicalDatePickerReg) {
                                <mat-spinner diameter="14" strokeWidth="2"></mat-spinner>
                              } @else {
                                Today's Trips
                              }
                            </button>
                            <button mat-stroked-button class="lv-history-btn" (click)="toggleHistoricalDatePicker(v.registration)" [disabled]="tripHistoryLoading && tripHistoryReg !== v.registration">
                              <mat-icon>calendar_month</mat-icon>
                              @if (tripHistoryLoading && historicalDatePickerReg === v.registration) {
                                <mat-spinner diameter="14" strokeWidth="2"></mat-spinner>
                              } @else {
                                Historical Trips
                              }
                            </button>
                            @if (historicalDatePickerReg === v.registration) {
                              <div class="historical-date-picker">
                                <input type="date" class="historical-date-input" [(ngModel)]="historicalDateValue" [max]="getTodayDate()" />
                                <button mat-flat-button color="primary" (click)="loadHistoricalTrips(v)" [disabled]="!historicalDateValue || tripHistoryLoading">
                                  <mat-icon>search</mat-icon> View Trips
                                </button>
                                <button mat-icon-button aria-label="Close" (click)="historicalDatePickerReg = ''">
                                  <mat-icon>close</mat-icon>
                                </button>
                              </div>
                            }
                          </div>
                        </div>
                      </div>
                    }
                    @if (!liveVehicles.length && !liveTrackingLoading) {
                      <app-empty-state class="lv-empty" icon="directions_car" title="No vehicle locations loaded"
                                       message="Live positions come from CarTrack when you refresh.">
                        <button mat-stroked-button (click)="loadLiveLocations()"><mat-icon>refresh</mat-icon> Fetch locations</button>
                      </app-empty-state>
                    }
                  </div>

                  @if (tripHistoryData) {
                    <div class="trip-history-panel">
                      <div class="trip-history-header">
                        <div class="trip-history-title">
                          <mat-icon>route</mat-icon>
                          <div>
                            <h4>{{ tripHistoryData.driverName }} — {{ tripHistoryDateLabel || "Today's Trips" }}</h4>
                            <span class="trip-history-date">{{ tripHistoryData.date }}</span>
                          </div>
                        </div>
                        <div class="trip-header-actions">
                          <button mat-stroked-button (click)="exportTripHistoryToExcel()" matTooltip="Export to Excel">
                            <mat-icon>download</mat-icon> Export
                          </button>
                          <button aria-label="Close" mat-icon-button (click)="closeTripHistory()">
                            <mat-icon>close</mat-icon>
                          </button>
                        </div>
                      </div>

                      <div class="trip-summary-row">
                        <div class="trip-stat">
                          <mat-icon>straighten</mat-icon>
                          <div>
                            <span class="trip-stat-val">{{ tripHistoryData.summary.totalDistanceKm }} km</span>
                            <span class="trip-stat-lbl">Distance</span>
                          </div>
                        </div>
                        <div class="trip-stat">
                          <mat-icon>timer</mat-icon>
                          <div>
                            <span class="trip-stat-val">{{ tripHistoryData.summary.totalDuration }}</span>
                            <span class="trip-stat-lbl">Drive Time</span>
                          </div>
                        </div>
                        <div class="trip-stat">
                          <mat-icon>speed</mat-icon>
                          <div>
                            <span class="trip-stat-val">{{ tripHistoryData.summary.maxSpeed }} km/h</span>
                            <span class="trip-stat-lbl">Top Speed</span>
                          </div>
                        </div>
                        <div class="trip-stat">
                          <mat-icon>pin_drop</mat-icon>
                          <div>
                            <span class="trip-stat-val">{{ tripHistoryData.summary.tripCount }}</span>
                            <span class="trip-stat-lbl">Trips</span>
                          </div>
                        </div>
                        <div class="trip-stat">
                          <mat-icon>hourglass_empty</mat-icon>
                          <div>
                            <span class="trip-stat-val">{{ tripHistoryData.summary.totalIdleDuration }}</span>
                            <span class="trip-stat-lbl">Idle Time</span>
                          </div>
                        </div>
                        @if (tripHistoryData.summary.harshEvents > 0) {
                          <div class="trip-stat harsh">
                            <mat-icon>warning</mat-icon>
                            <div>
                              <span class="trip-stat-val">{{ tripHistoryData.summary.harshEvents }}</span>
                              <span class="trip-stat-lbl">Harsh Events</span>
                            </div>
                          </div>
                        }
                      </div>

                      <div #tripHistoryMap class="trip-history-map"></div>

                      <div class="trip-list">
                        @for (trip of tripHistoryData.trips; track trip.tripId; let i = $index) {
                          <div class="trip-item" [class.trip-zero]="trip.tripDistance === 0">
                            <div class="trip-num">{{ i + 1 }}</div>
                            <div class="trip-detail">
                              <div class="trip-route">
                                <span class="trip-from">{{ trip.startLocation || 'Unknown' }}</span>
                                <mat-icon class="trip-arrow">east</mat-icon>
                                <span class="trip-to">{{ trip.endLocation || 'Unknown' }}</span>
                              </div>
                              <div class="trip-meta">
                                <span><mat-icon>schedule</mat-icon> {{ formatTripTime(trip.startTimestamp) }} — {{ formatTripTime(trip.endTimestamp) }}</span>
                                <span><mat-icon>straighten</mat-icon> {{ (trip.tripDistance / 1000) | number:'1.1-1' }} km</span>
                                <span><mat-icon>timer</mat-icon> {{ trip.tripDuration }}</span>
                                @if (trip.maxSpeed > 0) {
                                  <span><mat-icon>speed</mat-icon> {{ trip.maxSpeed }} km/h</span>
                                }
                              </div>
                            </div>
                          </div>
                        }
                      </div>
                    </div>
                  }
                }
                @if (liveTrackingFetchedAt) {
                  <div class="lv-footer">
                    Last updated: {{ liveTrackingFetchedAt | date:'dd MMM yyyy, HH:mm:ss' }}
                  </div>
                }
              </section>

              <section class="panel">
                <div class="panel-header">
                  <div class="panel-title-group">
                    <div class="panel-icon teal"><mat-icon>directions_car</mat-icon></div>
                    <div>
                      <h3>Sales Rep Car Tracking</h3>
                      <p>{{ carTrackEntries.length }} visit{{ carTrackEntries.length !== 1 ? 's' : '' }} recorded</p>
                    </div>
                  </div>
                  <div class="car-track-filter-row">
                    <select class="ct-filter-select" [(ngModel)]="carTrackFilterRep" (ngModelChange)="filterCarTrackEntries()">
                      <option value="">All Reps</option>
                      @for (rep of carTrackReps; track rep.name) {
                        <option [value]="rep.name">{{ rep.name }}</option>
                      }
                      @for (rep of knownSalesReps; track rep) {
                        @if (!carTrackReps.length || !isRepInList(rep)) {
                          <option [value]="rep">{{ rep }}</option>
                        }
                      }
                    </select>
                    <select class="ct-filter-select" [(ngModel)]="carTrackFilterProvince" (ngModelChange)="filterCarTrackEntries()">
                      <option value="">All Provinces</option>
                      <option value="Eastern Cape">Eastern Cape</option>
                      <option value="Free State">Free State</option>
                      <option value="Gauteng">Gauteng</option>
                      <option value="KwaZulu-Natal">KwaZulu-Natal</option>
                      <option value="Limpopo">Limpopo</option>
                      <option value="Mpumalanga">Mpumalanga</option>
                      <option value="North West">North West</option>
                      <option value="Northern Cape">Northern Cape</option>
                      <option value="Western Cape">Western Cape</option>
                    </select>
                  </div>
                  <button mat-stroked-button (click)="loadCarTrack()">
                    <mat-icon>refresh</mat-icon> Refresh
                  </button>
                  <button mat-stroked-button (click)="openExportDialog()">
                    <mat-icon>file_download</mat-icon> Export Report
                  </button>
                  <button mat-flat-button color="primary" (click)="openCreateDialog('carTrack')">
                    <mat-icon>add</mat-icon> Log Visit
                  </button>
                </div>

                @if (carTrackLoading) {
                  <app-skeleton-rows [rows]="5" [avatar]="false"></app-skeleton-rows>
                } @else {
                  <div class="table-wrap">
                    <table class="app-table">
                      <thead>
                        <tr>
                          <th>Date</th>
                          <th>Sales Rep</th>
                          <th>Reg #</th>
                          <th>Location</th>
                          <th>Client</th>
                          <th>Province</th>
                          <th>Time</th>
                          <th class="num">Distance</th>
                          <th class="center">Status</th>
                          <th class="center">Actions</th>
                        </tr>
                      </thead>
                      <tbody>
                        @for (entry of filteredCarTrackEntries; track entry.id) {
                          <tr>
                            <td class="mono-text">{{ entry.visitDate | date:'dd MMM yyyy' }}</td>
                            <td class="primary-cell">
                              <div class="rep-cell">
                                <div class="rep-avatar">{{ getInitials(entry.salesRepName) }}</div>
                                <span>{{ entry.salesRepName }}</span>
                              </div>
                            </td>
                            <td class="ref">{{ entry.registrationNumber || '—' }}</td>
                            <td>
                              <div class="location-cell">
                                <mat-icon class="loc-pin">place</mat-icon>
                                <span>{{ entry.location }}</span>
                              </div>
                            </td>
                            <td class="secondary-text">{{ entry.clientVisited || '—' }}</td>
                            <td>
                              @if (entry.province) {
                                <span class="province-chip">{{ entry.province }}</span>
                              } @else {
                                <span class="secondary-text">—</span>
                              }
                            </td>
                            <td class="mono-text">
                              @if (entry.timeArrived) {
                                {{ entry.timeArrived.substring(0, 5) }}
                                @if (entry.timeDeparted) {
                                  – {{ entry.timeDeparted.substring(0, 5) }}
                                }
                              } @else {
                                —
                              }
                            </td>
                            <td class="num">
                              @if (entry.kilometerStart != null && entry.kilometerEnd != null) {
                                {{ (entry.kilometerEnd - entry.kilometerStart) | number:'1.1-1' }} km
                              } @else {
                                —
                              }
                            </td>
                            <td class="center">
                              <app-status-chip [status]="entry.status"></app-status-chip>
                            </td>
                            <td class="center actions-cell">
                              <button aria-label="Edit" mat-icon-button class="action-edit" matTooltip="Edit" (click)="openEditDialog('carTrack', entry)">
                                <mat-icon>edit</mat-icon>
                              </button>
                              <button aria-label="Delete" mat-icon-button class="action-delete" matTooltip="Delete" (click)="openDeleteDialog('carTrack', entry.id, entry.salesRepName + ' - ' + entry.location)">
                                <mat-icon>delete</mat-icon>
                              </button>
                            </td>
                          </tr>
                        }
                        @if (!filteredCarTrackEntries.length) {
                          <tr class="empty-row"><td colspan="10">
                            @if (carTrackFilterRep || carTrackFilterProvince) {
                              <app-empty-state icon="filter_alt_off" title="No visits match these filters"
                                               message="No visit is logged for the chosen rep and province.">
                                <button mat-stroked-button (click)="carTrackFilterRep = ''; carTrackFilterProvince = ''; filterCarTrackEntries()">Clear the filters</button>
                              </app-empty-state>
                            } @else {
                              <app-empty-state icon="directions_car" title="No visits logged yet"
                                               message="Log each rep's visits to build the Car Track report.">
                                <button mat-stroked-button (click)="openCreateDialog('carTrack')"><mat-icon>add</mat-icon> Log visit</button>
                              </app-empty-state>
                            }
                          </td></tr>
                        }
                      </tbody>
                    </table>
                  </div>
                }
              </section>

              <!-- Export Report Dialog -->
              @if (showExportDialog) {
                <div class="export-backdrop" (click)="closeExportDialog()"></div>
                <div class="export-dialog">
                  <div class="export-dialog-header">
                    <div class="export-title-group">
                      <div class="export-icon-ring"><mat-icon>file_download</mat-icon></div>
                      <div>
                        <h3>Export Car Track Report</h3>
                        <p>Select a date range to export visit log and trip history</p>
                      </div>
                    </div>
                    <button mat-icon-button aria-label="Close" (click)="closeExportDialog()">
                      <mat-icon>close</mat-icon>
                    </button>
                  </div>
                  <div class="export-dialog-body">
                    <div class="export-form-row">
                      <div class="export-field">
                        <label>From Date</label>
                        <input type="date" [(ngModel)]="exportFromDate" class="export-date-input" />
                      </div>
                      <div class="export-field">
                        <label>To Date</label>
                        <input type="date" [(ngModel)]="exportToDate" class="export-date-input" />
                      </div>
                    </div>
                    <div class="export-form-row">
                      <div class="export-field full">
                        <label>Sales Rep (optional)</label>
                        <select [(ngModel)]="exportSalesRep" class="export-select">
                          <option value="">All Reps</option>
                          @for (rep of carTrackReps; track rep.name) {
                            <option [value]="rep.name">{{ rep.name }}</option>
                          }
                          @for (rep of knownSalesReps; track rep) {
                            @if (!carTrackReps.length || !isRepInList(rep)) {
                              <option [value]="rep">{{ rep }}</option>
                            }
                          }
                        </select>
                      </div>
                    </div>
                    <div class="export-form-row">
                      <label class="export-checkbox-label">
                        <input type="checkbox" [(ngModel)]="exportIncludeTrips" />
                        Include live GPS trip history (from CarTrack API)
                      </label>
                    </div>
                    @if (exportIncludeTrips) {
                      <div class="export-info-note">
                        <mat-icon>info</mat-icon>
                        <span>Trip history is fetched from CarTrack's GPS API for each day in the range. Large date ranges may take longer to generate.</span>
                      </div>
                    }
                  </div>
                  <div class="export-dialog-footer">
                    <button mat-stroked-button (click)="closeExportDialog()">Cancel</button>
                    <button mat-flat-button color="primary"
                            (click)="downloadExportReport()"
                            [disabled]="!exportFromDate || !exportToDate || exportLoading">
                      @if (exportLoading) {
                        <mat-spinner diameter="16" strokeWidth="2"></mat-spinner>
                        Generating...
                      } @else {
                        <mat-icon>download</mat-icon>
                        Export to Excel
                      }
                    </button>
                  </div>
                </div>
              }
            </div>
          </mat-tab>
        </mat-tab-group>
      </div>
    }
  `,
  styles: [`
    /* ============================== */
    /*  VARIABLES & HOST              */
    /* ============================== */
    :host {
      display: block;
      --blue: var(--color-primary); --blue-soft: var(--color-primary-soft); --blue-mid: var(--color-primary-soft);
      --green: var(--color-ok); --green-soft: var(--color-ok-soft); --green-mid: var(--color-ok-soft);
      --orange: var(--color-warn); --orange-soft: var(--color-warn-soft); --orange-mid: var(--color-warn-soft);
      --purple: var(--color-cat-purple); --purple-soft: var(--color-cat-purple-soft); --purple-mid: var(--color-cat-purple-soft);
      --teal: var(--color-cat-teal); --teal-soft: var(--color-cat-teal-soft); --teal-mid: var(--color-cat-teal-soft);
      --red: var(--color-danger); --red-soft: var(--color-danger-soft); --red-mid: var(--color-danger-soft);
      --text-primary: var(--color-text);
      --text-secondary: var(--color-text-2);
      --text-muted: var(--color-text-3);
      --surface: var(--color-surface);
      --surface-hover: var(--color-canvas);
      --border: var(--color-line);
    }

    /* ============================== */
    /*  HEADER ROW                    */
    /* ============================== */
    .hero-header {
      margin: 0 0 var(--space-5);
    }
    .hero-content {
      display: flex;
      align-items: center;
      gap: var(--space-4);
      flex-wrap: wrap;
    }
    .hero-title-block {
      flex: 1;
      display: flex;
      align-items: center;
      gap: var(--space-3);
    }
    .hero-icon-ring {
      width: 48px;
      height: 48px;
      border-radius: var(--radius-md);
      background: var(--color-primary-soft);
      color: var(--color-primary);
      display: flex;
      align-items: center;
      justify-content: center;
      flex-shrink: 0;
    }
    .hero-icon-ring mat-icon {
      font-size: var(--text-3xl);
      width: 24px;
      height: 24px;
    }
    .hero-text h2 {
      margin: 0;
      font-size: var(--text-xl);
      font-weight: 700;
      color: var(--color-text);
      letter-spacing: -0.01em;
    }
    .hero-text p {
      margin: 4px 0 0;
      font-size: var(--text-md);
      color: var(--color-text-3);
    }
    .hero-actions {
      display: flex;
      align-items: center;
      flex-wrap: wrap;
      gap: var(--space-2);
    }

    .connection-pill {
      display: flex; align-items: center; gap: 7px;
      padding: 4px 12px; border-radius: 999px; font-size: var(--text-xs); font-weight: 600;
      background: var(--color-surface-2); color: var(--color-text-2);
      border: 1px solid var(--color-line);
    }
    .conn-dot {
      width: 8px; height: 8px; border-radius: 50%;
      background: var(--color-text-3); animation: pulse 2s infinite;
    }
    .connection-pill.connected { background: var(--color-ok-soft); border-color: var(--color-ok-soft); color: var(--color-ok); }
    .connection-pill.connected .conn-dot { background: var(--color-ok); }
    .connection-pill.error { background: var(--color-danger-soft); border-color: var(--color-danger-soft); color: var(--color-danger); }
    .connection-pill.error .conn-dot { background: var(--color-danger); animation: none; }

    @keyframes pulse {
      0%, 100% { opacity: 1; }
      50% { opacity: 0.4; }
    }

    /* ============================== */
    /*  LOADING / ERROR STATES        */
    /* ============================== */
    .loading-state, .error-state {
      display: flex; justify-content: center; padding: 80px 20px;
    }
    .loading-card, .error-card {
      background: var(--color-surface); border-radius: var(--radius-lg);
      padding: var(--space-6) var(--space-5); text-align: center;
      box-shadow: var(--shadow-sm);
      border: 1px solid var(--color-line);
      max-width: 520px; width: 100%; box-sizing: border-box;
    }
    .loading-card h3, .error-card h3 { color: var(--text-primary); margin: 16px 0 6px; font-size: var(--text-2xl); font-weight: 800; }
    .loading-card p, .error-card p { color: var(--text-secondary); margin: 0 0 20px; font-size: var(--text-md); line-height: 1.5; }

    /* Loading icon */
    .lc-icon-wrap {
      width: 72px; height: 72px; border-radius: var(--radius-lg); margin: 0 auto;
      background: var(--color-primary-soft);
      display: flex; align-items: center; justify-content: center;
    }
    .lc-icon-wrap.pulse-ring {
      animation: pulseRing 1.8s ease-in-out infinite;
    }
    @keyframes pulseRing {
      0%, 100% { opacity: 1; }
      50% { opacity: 0.6; }
    }
    .lc-icon { font-size: 36px; width: 36px; height: 36px; color: var(--color-primary); }
    .lc-slow { margin: 0 0 16px; display: flex; flex-wrap: wrap; gap: 8px; justify-content: center; align-items: center; }
    .lc-slow p { flex-basis: 100%; margin: 0 0 4px !important; color: var(--color-warn) !important; font-size: var(--text-sm) !important; }
    .stale-banner { display: flex; align-items: center; gap: 10px; margin: 0 0 16px; padding: 10px 14px; border-radius: 10px; background: var(--color-warn-soft); color: var(--color-warn); font-size: var(--text-sm); }
    .stale-banner span { flex: 1; }
    .loading-card .lc-subtitle { color: var(--text-muted); font-size: var(--text-sm); }

    /* Progress bar */
    .lc-progress-wrap { margin: 8px 0 24px; }
    .lc-progress-track {
      height: 8px; border-radius: 4px; background: var(--color-surface-2);
      overflow: hidden; position: relative;
    }
    .lc-progress-fill {
      height: 100%; border-radius: 4px;
      background: var(--color-primary);
      transition: width 0.15s ease-out;
    }
    .lc-progress-info {
      display: flex; justify-content: space-between; align-items: center;
      margin-top: 10px; font-size: var(--text-xs);
    }
    .lc-progress-message {
      color: var(--text-secondary); font-weight: 500;
      transition: opacity 0.3s ease;
    }
    .lc-progress-pct {
      color: var(--color-primary); font-weight: 700; font-size: var(--text-sm);
      font-variant-numeric: tabular-nums;
    }

    /* Step indicators */
    .lc-steps {
      display: flex; justify-content: space-between; gap: 4px;
      padding-top: 4px; border-top: 1px solid var(--color-line);
    }
    .lc-step {
      display: flex; flex-direction: column; align-items: center; gap: 6px;
      flex: 1; min-width: 0; padding-top: 16px; opacity: 0.35;
      transition: opacity 0.4s ease, transform 0.3s ease;
    }
    .lc-step.active { opacity: 1; transform: translateY(-2px); }
    .lc-step.done { opacity: 0.65; }
    .lc-step-dot {
      width: 32px; height: 32px; border-radius: 50%;
      background: var(--color-surface-2); display: flex; align-items: center; justify-content: center;
      transition: background 0.3s ease;
    }
    .lc-step-dot mat-icon { font-size: var(--text-lg); width: 16px; height: 16px; color: var(--color-text-3); transition: color 0.3s ease; }
    .lc-step.active .lc-step-dot { background: var(--color-primary); }
    .lc-step.active .lc-step-dot mat-icon { color: var(--color-on-primary); }
    .lc-step.done .lc-step-dot { background: var(--green-soft); }
    .lc-step.done .lc-step-dot mat-icon { color: var(--green); }
    .lc-step-label { font-size: var(--text-xs); font-weight: 600; color: var(--text-muted); text-align: center; }
    .lc-step.active .lc-step-label { color: var(--color-primary); }
    .lc-step.done .lc-step-label { color: var(--green); }
    .error-icon-wrap {
      width: 64px; height: 64px; border-radius: 50%; margin: 0 auto;
      background: var(--red-soft); display: flex; align-items: center; justify-content: center;
    }
    .error-icon-wrap mat-icon { font-size: var(--text-4xl); width: 32px; height: 32px; color: var(--red); }

    /* ============================== */
    /*  KPI CARDS                     */
    /* ============================== */
    .kpi-grid {
      display: grid;
      grid-template-columns: repeat(3, minmax(0, 1fr));
      gap: var(--space-4); margin-bottom: var(--space-5);
    }
    .kpi-card {
      background: var(--color-surface); border-radius: var(--radius-lg);
      padding: 24px; display: flex; flex-direction: column; gap: 14px;
      box-shadow: var(--shadow-sm); transition: box-shadow 0.2s ease, border-color 0.2s ease;
      border: 1px solid var(--color-line);
    }
    .kpi-card:hover { border-color: var(--color-line-strong); box-shadow: var(--shadow-md); }

    .kpi-icon-wrap {
      width: 48px; height: 48px; border-radius: var(--radius-md);
      display: flex; align-items: center; justify-content: center; flex-shrink: 0;
      background: var(--color-primary-soft); color: var(--color-primary);
    }
    .kpi-icon-wrap mat-icon { font-size: var(--text-3xl); width: 24px; height: 24px; }

    .kpi-body { display: flex; flex-direction: column; gap: 2px; min-width: 0; }
    .kpi-number { font-size: var(--text-3xl); font-weight: 800; color: var(--text-primary); line-height: 1.1; overflow-wrap: anywhere; font-variant-numeric: tabular-nums; }
    .kpi-label { font-size: var(--text-sm); color: var(--text-muted); text-transform: uppercase; letter-spacing: 0.3px; font-weight: 600; }
    .kpi-sub {
      font-size: var(--text-xs); color: var(--color-text-3); padding-top: 4px;
      border-top: 1px dashed var(--color-line);
    }

    /* ============================== */
    /*  TABS                          */
    /* ============================== */
    .tabs-wrapper {
      background: var(--color-surface); border-radius: var(--radius-lg);
      box-shadow: var(--shadow-sm); overflow: hidden;
      border: 1px solid var(--color-line);
    }
    .dashboard-tabs ::ng-deep .mat-mdc-tab-header { background: var(--color-surface); border-bottom: 1px solid var(--color-line); }
    .dashboard-tabs ::ng-deep .mat-mdc-tab { min-width: 140px; }
    .dashboard-tabs ::ng-deep .mat-mdc-tab .mdc-tab__text-label {
      display: flex; align-items: center; gap: 8px; font-weight: 600; font-size: var(--text-sm);
    }
    .tab-count {
      background: var(--color-surface-2); color: var(--color-text-2); font-size: var(--text-xs); font-weight: 700;
      padding: 2px 8px; border-radius: 10px; margin-left: 2px; line-height: 16px;
    }
    .tab-count.warn { background: var(--color-warn-soft); color: var(--color-warn); }
    .tab-body { padding: 28px; }

    /* ============================== */
    /*  STAT BAR (mini KPIs in tabs)  */
    /* ============================== */
    .stat-bar {
      display: flex; gap: 14px; margin-bottom: 28px; flex-wrap: wrap;
    }
    .stat-chip {
      flex: 1; min-width: 160px; display: flex; align-items: center; gap: 12px;
      padding: 16px 18px; border-radius: var(--radius-md);
      background: var(--color-surface); border: 1px solid var(--color-line);
    }
    .stat-chip mat-icon { font-size: 22px; width: 22px; height: 22px; }
    .stat-chip.blue mat-icon { color: var(--blue); }
    .stat-chip.green mat-icon { color: var(--green); }
    .stat-chip.orange mat-icon { color: var(--orange); }
    .stat-chip.purple mat-icon { color: var(--purple); }
    .stat-chip.teal mat-icon { color: var(--teal); }
    .stat-chip.red mat-icon { color: var(--red); }
    .sc-text { display: flex; flex-direction: column; }
    .sc-val { font-size: var(--text-2xl); font-weight: 800; color: var(--text-primary); line-height: 1.2; }
    .sc-lbl { font-size: var(--text-xs); color: var(--text-muted); text-transform: uppercase; letter-spacing: 0.4px; font-weight: 500; }

    /* ============================== */
    /*  PANEL (section wrapper)       */
    /* ============================== */
    .panel {
      background: var(--color-surface); border: 1px solid var(--color-line);
      border-radius: var(--radius-lg); margin-bottom: 24px;
      overflow: hidden; box-shadow: var(--shadow-sm);
    }
    .alert-panel { border-color: var(--orange-mid); background: var(--orange-soft); }

    .panel-header {
      display: flex; align-items: center; gap: var(--space-3); flex-wrap: wrap;
      padding: 20px 24px; border-bottom: 1px solid var(--border);
    }
    .alert-panel .panel-header { border-bottom-color: var(--orange-mid); }

    .panel-title-group { display: flex; align-items: center; gap: 14px; margin-right: auto; }
    .panel-icon {
      width: 40px; height: 40px; border-radius: var(--radius-sm);
      display: flex; align-items: center; justify-content: center; flex-shrink: 0;
    }
    .panel-icon mat-icon { font-size: var(--text-2xl); width: 20px; height: 20px; }
    .panel-icon.blue { background: var(--blue-soft); color: var(--blue); }
    .panel-icon.green { background: var(--green-soft); color: var(--green); }
    .panel-icon.orange { background: var(--orange-soft); color: var(--orange); }
    .panel-icon.purple { background: var(--purple-soft); color: var(--purple); }
    .panel-icon.teal { background: var(--teal-soft); color: var(--teal); }
    .panel-icon.red { background: var(--red-soft); color: var(--red); }
    .alert-panel .panel-icon.orange { background: var(--color-surface); }

    .panel-title-group h3 { font-size: var(--text-md); font-weight: 700; color: var(--text-primary); margin: 0; line-height: 1.2; }
    .panel-title-group p { font-size: var(--text-xs); color: var(--text-muted); margin: 3px 0 0; }

    /* ============================== */
    /*  PROVINCE GRID (Overview)      */
    /* ============================== */
    .province-grid {
      display: grid; grid-template-columns: repeat(3, minmax(0, 1fr));
      gap: 1px; background: var(--border);
    }
    .province-card {
      background: var(--surface); padding: 20px 24px;
      transition: background 0.2s, transform 0.2s;
    }
    .province-card:hover { background: var(--color-canvas); transform: translateY(-1px); }
    .prov-header { display: flex; align-items: center; gap: 8px; margin-bottom: 14px; }
    .prov-map-icon { font-size: var(--text-xl); width: 18px; height: 18px; color: var(--blue); }
    .province-name { font-size: var(--text-md); font-weight: 700; color: var(--text-primary); }
    .prov-metrics { display: grid; grid-template-columns: repeat(4, minmax(0, 1fr)); gap: 12px; }
    .prov-metric { display: flex; flex-direction: column; }
    .prov-metric-val { font-size: var(--text-xl); font-weight: 700; color: var(--blue); }
    .prov-metric-val.revenue { color: var(--green); }
    .prov-metric-lbl { font-size: var(--text-xs); color: var(--text-muted); text-transform: uppercase; letter-spacing: 0.3px; font-weight: 500; }

    /* ============================== */
    /*  EQUIPMENT DISTRIBUTION        */
    /* ============================== */
    .equip-grid {
      display: grid; grid-template-columns: repeat(auto-fill, minmax(260px, 1fr));
      gap: 10px; padding: 20px;
    }
    .equip-card {
      display: flex; align-items: stretch; gap: 0;
      background: var(--surface); border: 1px solid var(--border);
      border-radius: var(--radius-md); cursor: pointer; overflow: hidden;
      transition: border-color 0.15s ease, box-shadow 0.15s ease; position: relative;
    }
    .equip-card:hover { border-color: var(--color-line-strong); box-shadow: var(--shadow-md); }
    .equip-card.active { border-color: var(--color-primary); box-shadow: 0 0 0 2px var(--color-primary-soft); }

    .ec-rank {
      display: flex; align-items: center; justify-content: center;
      min-width: 36px; background: var(--purple-soft); color: var(--purple);
      font-size: var(--text-sm); font-weight: 800; flex-shrink: 0;
      font-family: 'SF Mono', 'Cascadia Code', monospace;
    }
    .ec-body {
      flex: 1; padding: 10px 12px; min-width: 0; display: flex; flex-direction: column; gap: 6px;
    }
    .ec-name {
      font-size: var(--text-xs); font-weight: 700; color: var(--text-primary);
      white-space: nowrap; overflow: hidden; text-overflow: ellipsis;
      line-height: 1.2;
    }
    .ec-metrics {
      display: flex; align-items: center; gap: 10px; flex-wrap: wrap;
    }
    .ec-metric {
      display: inline-flex; align-items: center; gap: 3px;
      font-size: var(--text-xs); font-weight: 600; color: var(--text-secondary);
    }
    .ec-metric mat-icon { font-size: var(--text-sm); width: 13px; height: 13px; color: var(--blue); }
    .ec-qty mat-icon { color: var(--purple); }
    .ec-val { color: var(--teal); font-family: 'SF Mono', 'Cascadia Code', monospace; }
    .ec-val mat-icon { color: var(--teal); }

    .ec-cat-dot {
      position: absolute; top: 6px; right: 6px;
      width: 8px; height: 8px; border-radius: 50%;
      background: var(--text-muted);
    }
    .ec-cat-dot.hemoglobin { background: var(--purple); }
    .ec-cat-dot.glucose { background: var(--blue); }

    /* Equipment Summary Strip */
    .equip-summary-strip {
      display: flex; flex-wrap: wrap; gap: 0; border-bottom: 1px solid var(--border);
      background: var(--color-surface-2);
    }
    .ess-item {
      flex: 1; min-width: 120px; padding: 16px 20px;
      display: flex; flex-direction: column; align-items: center; gap: 4px;
      border-right: 1px solid var(--border); text-align: center;
    }
    .ess-item:last-child { border-right: none; }
    .ess-value {
      font-size: var(--text-2xl); font-weight: 800; color: var(--text-primary);
      font-family: 'SF Mono', 'Cascadia Code', monospace;
    }
    .ess-value.good { color: var(--green); }
    .ess-value.mid { color: var(--orange); }
    .ess-value.low { color: var(--red); }
    .ess-label { font-size: var(--text-xs); font-weight: 600; color: var(--text-muted); text-transform: uppercase; letter-spacing: 0.3px; }

    /* Expanded Detail Panel (below grid) */
    .equip-detail-panel {
      margin: 0 20px 20px; padding: 20px;
      background: var(--color-canvas); border-radius: var(--radius-lg); border: 1px solid var(--border);
      animation: slideDown 0.25s ease;
    }
    .edp-header {
      display: flex; align-items: center; gap: 10px; margin-bottom: 16px;
    }
    .edp-header > mat-icon { font-size: 22px; width: 22px; height: 22px; color: var(--purple); }
    .edp-header h4 { font-size: var(--text-lg); font-weight: 700; color: var(--text-primary); margin: 0; flex: 1; }
    .edp-stats {
      display: flex; gap: 0; border-radius: 10px; overflow: hidden;
      border: 1px solid var(--border); margin-bottom: 16px;
    }
    .edp-stat {
      flex: 1; padding: 12px 16px; text-align: center;
      background: var(--surface); border-right: 1px solid var(--border);
      display: flex; flex-direction: column; gap: 2px;
    }
    .edp-stat:last-child { border-right: none; }
    .edp-stat-val { font-size: var(--text-xl); font-weight: 800; color: var(--text-primary); font-family: 'SF Mono', 'Cascadia Code', monospace; }
    .edp-stat-lbl { font-size: var(--text-xs); font-weight: 600; color: var(--text-muted); text-transform: uppercase; letter-spacing: 0.3px; }

    .equip-category-tag {
      display: inline-block; font-size: var(--text-xs); font-weight: 600;
      color: var(--purple); background: var(--purple-soft);
      padding: 2px 8px; border-radius: 10px;
      text-transform: uppercase; letter-spacing: 0.3px; width: fit-content;
    }

    .equip-detail-section {
      background: var(--surface); border-radius: 12px; padding: 16px 18px;
      margin-bottom: 12px; border: 1px solid var(--border);
    }
    .equip-detail-section:last-child { margin-bottom: 0; }

    .eds-title {
      display: flex; align-items: center; gap: 8px;
      font-size: var(--text-sm); font-weight: 700; color: var(--text-secondary);
      text-transform: uppercase; letter-spacing: 0.3px;
      margin: 0 0 14px;
    }
    .eds-title mat-icon { font-size: var(--text-lg); width: 16px; height: 16px; }

    .item-breakdown-grid {
      display: flex; flex-direction: column; gap: 8px;
    }
    .ib-card {
      display: flex; align-items: center; gap: 14px;
      padding: 12px 16px; background: var(--surface); border-radius: 10px;
      border: 1px solid var(--border);
    }
    .ib-icon {
      width: 36px; height: 36px; border-radius: 10px;
      background: var(--purple-soft); color: var(--purple);
      display: flex; align-items: center; justify-content: center; flex-shrink: 0;
    }
    .ib-icon mat-icon { font-size: var(--text-xl); width: 18px; height: 18px; }
    .ib-info { display: flex; flex-direction: column; flex: 1; min-width: 0; }
    .ib-name { font-size: var(--text-sm); font-weight: 600; color: var(--text-primary); }
    .ib-meta { font-size: var(--text-xs); color: var(--text-secondary); }
    .ib-value {
      font-size: var(--text-md); font-weight: 700; color: var(--teal);
      font-family: 'SF Mono', 'Cascadia Code', monospace; white-space: nowrap;
    }

    .ib-total-row {
      display: flex; align-items: center; justify-content: flex-end; gap: 24px;
      padding: 12px 16px 0; margin-top: 8px;
      border-top: 2px solid var(--border);
    }
    .ib-total-row span:first-child {
      margin-right: auto; font-size: var(--text-sm); font-weight: 700; color: var(--text-primary);
    }
    .ib-total-qty {
      font-size: var(--text-sm); font-weight: 700; color: var(--text-primary);
      font-family: 'SF Mono', 'Cascadia Code', monospace;
    }
    .ib-total-val {
      font-size: var(--text-md); font-weight: 800; color: var(--teal);
      font-family: 'SF Mono', 'Cascadia Code', monospace;
    }

    .prov-dist-table-wrap { overflow-x: auto; border-radius: 10px; border: 1px solid var(--border); }

    .equip-detail-empty {
      display: flex; align-items: center; gap: 10px;
      padding: 20px; color: var(--text-muted); font-size: var(--text-sm);
    }
    .equip-detail-empty mat-icon { font-size: var(--text-xl); width: 18px; height: 18px; opacity: 0.5; }

    /* ============================== */
    /*  NATIONAL GRID                 */
    /* ============================== */
    .national-grid {
      display: grid; grid-template-columns: repeat(auto-fill, minmax(180px, 1fr));
      gap: 1px; background: var(--border);
    }
    .natl-card {
      background: var(--surface); padding: 24px 20px;
      text-align: center; display: flex; flex-direction: column; align-items: center; gap: 6px;
    }
    .natl-icon {
      width: 44px; height: 44px; border-radius: 50%; display: flex;
      align-items: center; justify-content: center; margin-bottom: 4px;
    }
    .natl-icon mat-icon { font-size: 22px; width: 22px; height: 22px; }
    .natl-icon.blue { background: var(--blue-soft); color: var(--blue); }
    .natl-icon.green { background: var(--green-soft); color: var(--green); }
    .natl-icon.orange { background: var(--orange-soft); color: var(--orange); }
    .natl-icon.purple { background: var(--purple-soft); color: var(--purple); }
    .natl-icon.teal { background: var(--teal-soft); color: var(--teal); }
    .natl-icon.red { background: var(--red-soft); color: var(--red); }
    .natl-val { font-size: var(--text-3xl); font-weight: 800; color: var(--text-primary); line-height: 1.1; }
    .natl-lbl { font-size: var(--text-xs); color: var(--text-muted); text-transform: uppercase; letter-spacing: 0.3px; font-weight: 500; }

    /* ============================== */
    /*  PROVINCIAL SALES GRID         */
    /* ============================== */
    .prov-sales-grid {
      display: grid; grid-template-columns: repeat(auto-fill, minmax(320px, 1fr));
      gap: 1px; background: var(--border);
    }
    .prov-sale-card {
      background: var(--surface); padding: 20px 24px;
    }
    .psc-top { display: flex; justify-content: space-between; align-items: center; margin-bottom: 8px; }
    .psc-province { font-weight: 700; color: var(--text-primary); font-size: var(--text-md); }
    .psc-revenue { font-weight: 800; color: var(--green); font-size: var(--text-lg); }
    .psc-meta { display: flex; gap: 16px; font-size: var(--text-xs); color: var(--text-muted); margin-bottom: 12px; }
    .psc-bar-wrap { display: flex; align-items: center; gap: 10px; }
    .psc-bar-wrap mat-progress-bar { flex: 1; }
    .psc-rate { font-size: var(--text-xs); font-weight: 700; color: var(--text-secondary); min-width: 36px; text-align: right; }

    /* ============================== */
    /*  TOP PRODUCTS                  */
    /* ============================== */
    .top-products { display: flex; flex-direction: column; }
    .tp-row {
      display: flex; align-items: center; gap: 16px;
      padding: 14px 24px; border-bottom: 1px solid var(--border);
      transition: background 0.15s;
    }
    .tp-row:last-child { border-bottom: none; }
    .tp-row:hover { background: var(--surface-hover); }
    .tp-info { flex: 1; display: flex; flex-direction: column; min-width: 0; }
    .tp-name { font-weight: 600; color: var(--text-primary); font-size: var(--text-md); overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
    .tp-meta { font-size: var(--text-xs); color: var(--text-muted); }
    .tp-revenue { font-weight: 800; color: var(--green); font-size: var(--text-md); white-space: nowrap; }

    /* ============================== */
    /*  LOW STOCK ALERTS              */
    /* ============================== */
    .alert-grid {
      display: grid; grid-template-columns: repeat(auto-fill, minmax(320px, 1fr));
      gap: 12px; padding: 20px 24px;
    }
    .alert-card {
      background: var(--color-surface); border-radius: var(--radius-md); padding: 16px;
      border: 1px solid var(--orange-mid); box-shadow: var(--shadow-sm);
    }
    .alert-top { display: flex; justify-content: space-between; align-items: center; margin-bottom: 10px; }
    .alert-name { font-weight: 700; color: var(--text-primary); font-size: var(--text-md); }
    .alert-meta { display: flex; flex-direction: column; gap: 3px; font-size: var(--text-xs); color: var(--text-secondary); margin-bottom: 10px; }

    /* ============================== */
    /*  TABLES                        */
    /* ============================== */
    .table-wrap { overflow-x: auto; }
    .table-wrap .app-table { min-width: 700px; }

    .primary-cell { font-weight: 600; color: var(--text-primary); }
    .secondary-text { color: var(--text-secondary); }
    .mono-text { font-variant-numeric: tabular-nums; white-space: nowrap; color: var(--text-secondary); }
    .money-val { font-weight: 700; }
    .danger-val { color: var(--red); font-weight: 700; }
    .center { text-align: center; }
    .reason-cell { max-width: 220px; overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }

    .num-badge {
      display: inline-flex; align-items: center; justify-content: center;
      min-width: 28px; height: 24px; padding: 0 8px;
      border-radius: 999px; font-weight: 700; font-size: var(--text-xs);
    }
    .num-badge.blue { background: var(--blue-soft); color: var(--blue); }
    .num-badge.subtle { background: var(--color-surface-2); color: var(--text-secondary); }

    .province-tag {
      display: inline-block; padding: 3px 10px; border-radius: var(--radius-sm);
      background: var(--blue-soft); color: var(--blue); font-size: var(--text-xs); font-weight: 600;
    }
    .category-tag {
      display: inline-block; padding: 3px 10px; border-radius: var(--radius-sm);
      background: var(--purple-soft); color: var(--purple); font-size: var(--text-xs); font-weight: 600;
    }

    .alert-row td { background: var(--orange-soft); }
    .empty-row td { padding: 0; }
    .empty-row:hover td { background: transparent; }

    /* ============================== */
    /*  EMPTY STATES                  */
    /* ============================== */
    .empty-placeholder { grid-column: 1 / -1; background: var(--surface); }

    /* ============================== */
    /*  KPI DIALOG OVERLAY            */
    /* ============================== */
    .kpi-card.clickable { cursor: pointer; }

    .dialog-backdrop {
      position: fixed; inset: 0; background: var(--color-scrim);
      z-index: 1000;
      animation: fadeIn 0.2s ease;
    }
    .dialog-panel {
      position: fixed; top: 50%; left: 50%; transform: translate(-50%, -50%);
      width: 94vw; max-width: 720px; max-height: 85vh;
      background: var(--color-surface); border-radius: var(--radius-lg);
      border: 1px solid var(--color-line); box-shadow: var(--shadow-lg);
      z-index: 1001; display: flex; flex-direction: column;
      animation: dialogSlideIn 0.3s cubic-bezier(0.16, 1, 0.3, 1);
      overflow: hidden;
    }
    @keyframes fadeIn { from { opacity: 0; } to { opacity: 1; } }
    @keyframes dialogSlideIn {
      from { opacity: 0; transform: translate(-50%, -45%) scale(0.96); }
      to { opacity: 1; transform: translate(-50%, -50%) scale(1); }
    }

    .dialog-header {
      padding: 20px 24px 16px; display: flex; align-items: center; gap: var(--space-3);
      justify-content: space-between; border-bottom: 1px solid var(--border);
      flex-shrink: 0;
    }

    .dialog-title-group { display: flex; align-items: center; gap: 14px; min-width: 0; }
    .dialog-icon-ring {
      width: 44px; height: 44px; border-radius: var(--radius-md);
      display: flex; align-items: center; justify-content: center; flex-shrink: 0;
      background: var(--color-primary-soft); color: var(--color-primary);
    }
    .dialog-icon-ring mat-icon { font-size: var(--text-3xl); width: 24px; height: 24px; }

    .dialog-title { font-size: var(--text-xl); font-weight: 700; color: var(--text-primary); margin: 0; line-height: 1.2; }
    .dialog-subtitle { font-size: var(--text-xs); color: var(--text-secondary); margin: 3px 0 0; }

    .dialog-close { flex-shrink: 0; color: var(--text-secondary); }

    .dialog-body {
      padding: 24px; overflow-y: auto; flex: 1;
    }

    /* Dialog Stats Row */
    .dialog-stats-row {
      display: grid; grid-template-columns: repeat(auto-fit, minmax(140px, 1fr));
      gap: 12px; margin-bottom: 24px;
    }
    .dialog-stat {
      padding: 16px 18px; border-radius: var(--radius-md); text-align: center;
      display: flex; flex-direction: column; gap: 4px;
      background: var(--color-surface-2);
    }
    .ds-val { font-size: var(--text-2xl); font-weight: 800; color: var(--text-primary); line-height: 1.2; font-variant-numeric: tabular-nums; }
    .ds-lbl { font-size: var(--text-xs); color: var(--text-secondary); text-transform: uppercase; letter-spacing: 0.3px; font-weight: 600; }

    .dialog-section-title {
      display: flex; align-items: center; gap: 8px;
      font-size: var(--text-md); font-weight: 700; color: var(--text-primary);
      margin: 0 0 14px; padding-bottom: 10px; border-bottom: 1px solid var(--border);
    }
    .dialog-section-title mat-icon { font-size: var(--text-xl); width: 18px; height: 18px; color: var(--text-secondary); }
    .dialog-section-title.warn-title { color: var(--orange); margin-top: 24px; }
    .dialog-section-title.warn-title mat-icon { color: var(--orange); }

    /* Dialog Table */
    .dialog-table-wrap { overflow-x: auto; border-radius: var(--radius-md); border: 1px solid var(--border); }

    .rate-pill {
      display: inline-block; padding: 3px 10px; border-radius: 999px;
      font-size: var(--text-xs); font-weight: 700;
    }
    .rate-pill.good { background: var(--green-soft); color: var(--green); }
    .rate-pill.mid { background: var(--orange-soft); color: var(--orange); }
    .rate-pill.low { background: var(--red-soft); color: var(--red); }

    /* Participant Bars */
    .dialog-province-bars { display: flex; flex-direction: column; gap: 10px; }
    .bar-row { display: flex; align-items: center; gap: 12px; }
    .bar-label { width: 120px; font-size: var(--text-sm); font-weight: 600; color: var(--text-primary); text-align: right; flex-shrink: 0; }
    .bar-track { flex: 1; height: 26px; background: var(--color-surface-2); border-radius: var(--radius-control); overflow: hidden; }
    .bar-fill { height: 100%; border-radius: var(--radius-control); transition: width 0.6s cubic-bezier(0.16, 1, 0.3, 1); min-width: 4px; }
    .bar-fill.green-fill { background: var(--color-primary); }
    .bar-value { width: 60px; font-size: var(--text-sm); font-weight: 700; color: var(--text-primary); font-variant-numeric: tabular-nums; }

    /* Trainer Cards */
    .trainer-cards-grid { display: flex; flex-direction: column; gap: 10px; }
    .trainer-card {
      display: flex; align-items: center; gap: 14px;
      padding: 14px 18px; border-radius: var(--radius-md);
      border: 1px solid var(--border); background: var(--surface);
      transition: background 0.15s;
    }
    .trainer-card:hover { background: var(--surface-hover); }
    .trainer-avatar {
      width: 44px; height: 44px; border-radius: var(--radius-md);
      display: flex; align-items: center; justify-content: center;
      font-size: var(--text-md); font-weight: 800; flex-shrink: 0;
      letter-spacing: 0.5px;
    }
    .ta-0 { background: var(--color-primary-soft); color: var(--color-primary); }
    .ta-1 { background: var(--color-cat-teal-soft); color: var(--color-cat-teal); }
    .ta-2 { background: var(--color-cat-amber-soft); color: var(--color-cat-amber); }
    .ta-3 { background: var(--color-cat-purple-soft); color: var(--color-cat-purple); }
    .ta-4 { background: var(--color-cat-pink-soft); color: var(--color-cat-pink); }
    .trainer-info { display: flex; flex-direction: column; flex: 1; min-width: 0; }
    .trainer-name { font-size: var(--text-md); font-weight: 700; color: var(--text-primary); }
    .trainer-detail { font-size: var(--text-xs); color: var(--text-secondary); overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }

    /* Revenue Split Layout */
    .dialog-split { display: grid; grid-template-columns: 1fr 1fr; gap: 24px; }
    .top-product-row {
      display: flex; align-items: center; gap: 12px;
      padding: 10px 0; border-bottom: 1px solid var(--color-line);
    }
    .top-product-row:last-child { border-bottom: none; }
    .tp-rank {
      min-width: 28px; height: 28px; padding: 0 6px; box-sizing: border-box; border-radius: var(--radius-sm);
      display: flex; align-items: center; justify-content: center;
      font-size: var(--text-xs); font-weight: 800; flex-shrink: 0;
      background: var(--color-surface-2); color: var(--text-secondary);
    }
    .tp-rank.rank-0, .tp-rank.rank-1, .tp-rank.rank-2, .tp-rank.rank-3 { background: var(--color-primary-soft); color: var(--color-primary); }
    .tp-info { flex: 1; min-width: 0; display: flex; flex-direction: column; }
    .tp-name { font-size: var(--text-sm); font-weight: 600; color: var(--text-primary); overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
    .tp-sub { font-size: var(--text-xs); color: var(--text-muted); }
    .tp-rev { font-size: var(--text-sm); font-weight: 700; color: var(--text-primary); font-variant-numeric: tabular-nums; white-space: nowrap; }

    /* Order Status Donuts */
    .status-donut-row { display: flex; gap: 24px; justify-content: center; padding: 16px 0; }
    .donut-stat { display: flex; flex-direction: column; align-items: center; gap: 8px; }
    .donut-stat span { font-size: var(--text-xs); color: var(--text-secondary); font-weight: 600; }
    .donut-circle {
      width: 64px; height: 64px; border-radius: 50%; box-sizing: border-box;
      display: flex; align-items: center; justify-content: center;
      font-size: var(--text-xl); font-weight: 800; color: var(--text-primary);
      border: 4px solid var(--border);
    }
    .donut-circle.green-ring { border-color: var(--green); background: var(--green-soft); }
    .donut-circle.orange-ring { border-color: var(--orange); background: var(--orange-soft); }

    /* ============================== */
    /*  RESPONSIVE                    */
    /* ============================== */
    /* ============================== */
    /*  DELIVERY DIALOG                */
    /* ============================== */
    .dlg-backdrop {
      position: fixed; inset: 0;
      background: var(--color-scrim);
      z-index: 1000;
      animation: fadeIn 0.2s ease;
    }
    .dlg-panel {
      position: fixed; top: 50%; left: 50%;
      transform: translate(-50%, -50%);
      width: 94vw; max-width: 580px; max-height: 85vh;
      background: var(--color-surface); border-radius: var(--radius-lg);
      border: 1px solid var(--color-line); box-shadow: var(--shadow-lg);
      z-index: 1001;
      display: flex; flex-direction: column;
      animation: dialogSlideIn 0.3s cubic-bezier(0.16, 1, 0.3, 1);
      overflow: hidden;
    }
    .dlg-header {
      padding: 20px 24px 16px; gap: var(--space-3);
      border-bottom: 1px solid var(--color-line);
      display: flex; align-items: center; justify-content: space-between;
    }
    .dlg-title-group { display: flex; align-items: center; gap: 14px; min-width: 0; }
    .dlg-icon-ring {
      width: 44px; height: 44px; border-radius: var(--radius-md); flex-shrink: 0;
      background: var(--color-primary-soft); color: var(--color-primary);
      display: flex; align-items: center; justify-content: center;
    }
    .dlg-icon-ring mat-icon { font-size: var(--text-3xl); width: 24px; height: 24px; }
    .delete-panel .dlg-icon-ring { background: var(--color-danger-soft); color: var(--color-danger); }
    .dlg-title { font-size: var(--text-xl); font-weight: 700; color: var(--color-text); margin: 0; }
    .dlg-subtitle { font-size: var(--text-xs); color: var(--color-text-2); margin: 3px 0 0; }
    .dlg-close { flex-shrink: 0; color: var(--color-text-2); }

    .dlg-body { padding: 24px; overflow-y: auto; flex: 1; }

    .dlg-form { display: flex; flex-direction: column; gap: 18px; }
    .dlg-row { display: flex; gap: 16px; }
    .dlg-row.two-col { display: grid; grid-template-columns: 1fr 1fr; gap: 16px; }
    .dlg-field { display: flex; flex-direction: column; gap: 6px; min-width: 0; }
    .dlg-label {
      font-size: var(--text-xs); font-weight: 700; color: var(--text-secondary);
    }
    .dlg-label .req { color: var(--red); }
    .dlg-label .opt { color: var(--text-muted); font-weight: 500; }
    .dlg-input, .dlg-select {
      padding: 10px 14px; border: 1px solid var(--color-line-strong);
      border-radius: var(--radius-control); font-size: var(--text-md); color: var(--text-primary);
      background: var(--color-surface); outline: none; font-family: inherit;
      transition: border-color 0.2s, box-shadow 0.2s;
    }
    .dlg-input:focus, .dlg-select:focus {
      border-color: var(--color-primary);
      box-shadow: 0 0 0 3px var(--color-primary-soft);
    }
    .dlg-input::placeholder { color: var(--text-muted); }

    /* Address Autocomplete */
    .address-input-wrap {
      position: relative; display: flex; align-items: center;
    }
    .address-input-wrap .dlg-input { flex: 1; min-width: 0; }
    .address-loc-icon {
      position: absolute; left: 12px;
      font-size: var(--text-2xl); width: 20px; height: 20px;
      color: var(--color-text-3); z-index: 1; pointer-events: none;
    }
    .dlg-input.address-input {
      padding-left: 40px;
      padding-right: 40px;
    }
    .address-verified {
      position: absolute; right: 12px;
      font-size: var(--text-2xl); width: 20px; height: 20px;
      color: var(--color-ok);
      animation: addrPopIn 0.3s cubic-bezier(0.34, 1.56, 0.64, 1);
    }
    @keyframes addrPopIn {
      0% { transform: scale(0); opacity: 0; }
      100% { transform: scale(1); opacity: 1; }
    }
    .address-confirmed-text {
      display: block; font-size: var(--text-xs); color: var(--color-ok);
      font-weight: 600; margin-top: 4px; padding-left: 2px;
    }

    /* Preview */
    .dlg-preview {
      display: flex; align-items: center; gap: 10px;
      padding: 12px 16px; border-radius: var(--radius-md);
      background: var(--color-primary-soft);
      color: var(--text-primary); font-size: var(--text-sm);
    }
    .dlg-preview mat-icon { color: var(--color-primary); font-size: var(--text-2xl); width: 20px; height: 20px; flex-shrink: 0; }
    .urgent-tag {
      display: inline-block; margin-right: 6px; padding: 1px 8px; border-radius: 999px;
      background: var(--color-danger-soft); color: var(--color-danger);
      font-size: var(--text-xs); font-weight: 700;
    }

    /* Actions */
    .dlg-actions {
      display: flex; justify-content: flex-end; gap: 12px; padding-top: 8px;
    }

    /* Success */
    .dlg-success {
      display: flex; flex-direction: column; align-items: center;
      text-align: center; padding: 20px 0;
    }
    .dlg-success-icon {
      width: 64px; height: 64px; border-radius: 50%;
      background: var(--color-ok-soft); display: flex; align-items: center; justify-content: center;
      margin-bottom: 16px;
    }
    .dlg-success-icon mat-icon { font-size: 36px; width: 36px; height: 36px; color: var(--color-ok); }
    .dlg-success h3 { font-size: var(--text-xl); font-weight: 700; color: var(--text-primary); margin: 0 0 6px; }
    .dlg-success p { font-size: var(--text-md); color: var(--text-secondary); margin: 0 0 20px; }
    .dlg-success-actions { display: flex; gap: 12px; }

    /* Error */
    .dlg-error {
      display: flex; align-items: center; gap: 10px;
      padding: 12px 16px; border-radius: var(--radius-md);
      background: var(--color-danger-soft);
      color: var(--color-danger); font-size: var(--text-sm); font-weight: 600;
      margin-bottom: 16px;
    }
    .dlg-error mat-icon { font-size: var(--text-2xl); width: 20px; height: 20px; flex-shrink: 0; }

    /* ============================== */
    /*  CRUD EDIT DIALOG & ACTIONS    */
    /* ============================== */
    .actions-cell {
      white-space: nowrap;
    }
    .action-edit {
      color: var(--color-primary);
      width: 32px !important; height: 32px !important;
    }
    .action-edit mat-icon { font-size: var(--text-xl); width: 18px; height: 18px; }
    .action-delete {
      color: var(--color-danger);
      width: 32px !important; height: 32px !important;
    }
    .action-delete mat-icon { font-size: var(--text-xl); width: 18px; height: 18px; }

    /* ── Attachment badge & button ── */
    .action-attach {
      color: var(--color-text-2);
      width: 32px !important; height: 32px !important;
    }
    .action-attach mat-icon { font-size: var(--text-xl); width: 18px; height: 18px; }
    .attach-count-badge {
      display: inline-flex; align-items: center; justify-content: center;
      background: var(--color-primary-soft); color: var(--color-primary);
      font-size: var(--text-xs); font-weight: 700;
      min-width: 18px; height: 18px; border-radius: 9px;
      padding: 0 5px; margin-left: -4px; vertical-align: middle;
    }

    /* ── Attachments slide-out panel ── */
    .attachments-overlay {
      position: fixed; inset: 0; background: var(--color-scrim);
      z-index: 1000; animation: fadeIn 0.2s ease;
    }
    .attachments-panel {
      position: fixed; top: 0; right: 0; bottom: 0;
      width: 420px; max-width: 92vw;
      background: var(--color-surface); box-shadow: var(--shadow-lg);
      border-left: 1px solid var(--color-line);
      z-index: 1001; display: flex; flex-direction: column;
      animation: slideInRight 0.25s ease;
    }
    @keyframes slideInRight {
      from { transform: translateX(100%); }
      to { transform: translateX(0); }
    }
    .attachments-panel-header {
      display: flex; align-items: center; justify-content: space-between;
      padding: 16px 20px; border-bottom: 1px solid var(--color-line);
      background: var(--color-surface-2);
    }
    .attachments-panel-title {
      display: flex; align-items: center; gap: 12px;
    }
    .attachments-panel-title mat-icon {
      color: var(--color-primary); font-size: 28px; width: 28px; height: 28px;
    }
    .attachments-panel-title h4 {
      margin: 0; font-size: var(--text-lg); font-weight: 600; color: var(--color-text);
    }
    .attachments-panel-sub {
      font-size: var(--text-xs); color: var(--color-text-2);
    }

    /* Upload drop zone */
    .attachments-panel-upload {
      padding: 16px 20px; border-bottom: 1px solid var(--color-line);
    }
    .upload-drop-zone {
      display: flex; flex-direction: column; align-items: center; justify-content: center;
      gap: 4px; padding: 20px; border: 2px dashed var(--color-line-strong);
      border-radius: var(--radius-md); cursor: pointer; transition: border-color 0.2s, background 0.2s, color 0.2s;
      color: var(--color-text-2); text-align: center;
    }
    .upload-drop-zone:hover {
      border-color: var(--color-primary); background: var(--color-primary-soft);
      color: var(--color-primary);
    }
    .upload-icon { font-size: var(--text-4xl); width: 32px; height: 32px; opacity: 0.6; }
    .upload-drop-zone span { font-size: var(--text-sm); font-weight: 500; }
    .upload-drop-zone .upload-hint { font-size: var(--text-xs); font-weight: 400; opacity: 0.8; }
    .upload-progress {
      display: flex; flex-direction: column; gap: 6px;
      padding: 10px 0 0; font-size: var(--text-sm); color: var(--color-text-2);
    }

    /* Attachment list */
    .attachments-panel-list {
      flex: 1; overflow-y: auto; padding: 8px 0;
    }

    .attachment-item {
      display: flex; align-items: center; gap: 12px;
      padding: 10px 20px; transition: background 0.15s;
    }
    .attachment-item:hover { background: var(--color-surface-2); }
    .attachment-icon {
      width: 36px; height: 36px; border-radius: var(--radius-control);
      display: flex; align-items: center; justify-content: center;
      background: var(--color-primary-soft); color: var(--color-primary);
    }
    .attachment-icon mat-icon { font-size: var(--text-2xl); width: 20px; height: 20px; }
    .attachment-info { flex: 1; min-width: 0; display: flex; flex-direction: column; }
    .attachment-name {
      font-size: var(--text-sm); font-weight: 500; color: var(--color-text);
      overflow: hidden; text-overflow: ellipsis; white-space: nowrap;
    }
    .attachment-meta { font-size: var(--text-xs); color: var(--color-text-3); }
    .attachment-actions { display: flex; gap: 2px; }
    .attachment-actions button { width: 30px !important; height: 30px !important; }
    .attachment-actions mat-icon { font-size: var(--text-lg); width: 16px; height: 16px; }

    .crud-panel {
      max-width: 680px;
    }
    .delete-panel {
      max-width: 480px;
    }
    .delete-message {
      font-size: var(--text-md); color: var(--text-secondary);
      margin: 0 0 20px; line-height: 1.6;
    }
    .dlg-label.checkbox-label {
      display: flex; align-items: center; gap: 8px;
      cursor: pointer; font-weight: 500;
    }
    .checkbox-label input[type="checkbox"] {
      width: 18px; height: 18px; accent-color: var(--color-primary);
    }

    /* Update Stock dialog */
    .stock-panel { max-width: 600px; }
    .stock-current-info {
      display: grid; grid-template-columns: 1fr 1fr; gap: 10px;
      padding: 14px 16px; border-radius: var(--radius-md);
      background: var(--color-surface-2); border: 1px solid var(--color-line); margin-bottom: 16px;
    }
    .sci-item { display: flex; flex-direction: column; gap: 2px; }
    .sci-label { font-size: var(--text-xs); color: var(--text-muted); text-transform: uppercase; font-weight: 600; letter-spacing: 0.3px; }
    .sci-value { font-size: var(--text-md); font-weight: 700; color: var(--text-primary); }
    .sci-ref { font-family: var(--font-mono); }
    .stock-preview {
      display: flex; align-items: center; gap: 10px;
      padding: 12px 16px; border-radius: var(--radius-md);
      background: var(--color-primary-soft);
      color: var(--text-primary); font-size: var(--text-sm);
      margin-bottom: 8px;
    }
    .stock-preview > mat-icon { color: var(--color-primary); font-size: var(--text-2xl); width: 20px; height: 20px; flex-shrink: 0; }
    .stock-preview .stock-arrow { font-size: var(--text-lg); width: 16px; height: 16px; vertical-align: middle; color: var(--text-muted); margin: 0 4px; }
    .good-val { color: var(--green); }

    @media (max-width: 1100px) {
      .kpi-grid { grid-template-columns: repeat(2, 1fr); }
    }
    @media (max-width: 900px) {
      .kpi-grid { grid-template-columns: repeat(2, 1fr); gap: 12px; }
      .tab-body { padding: 20px; }
      .province-grid { grid-template-columns: repeat(2, 1fr); }
      .prov-sales-grid, .national-grid { grid-template-columns: 1fr; }
      .equip-grid { grid-template-columns: repeat(auto-fill, minmax(220px, 1fr)); gap: 8px; padding: 14px; }
      .equip-summary-strip { gap: 0; }
      .ess-item { min-width: 100px; padding: 12px 14px; }
      .ess-value { font-size: var(--text-lg); }
      .edp-stats { flex-wrap: wrap; }
      .prov-metrics { grid-template-columns: repeat(2, 1fr); }
      .stat-bar { gap: 10px; }
      .stat-chip { min-width: 130px; padding: 12px 14px; }
      .dialog-split { grid-template-columns: 1fr; }
      .dialog-panel { max-width: 95vw; }
    }
    @media (max-width: 600px) {
      .kpi-grid { grid-template-columns: 1fr 1fr; }
      .hero-text h2 { font-size: var(--text-2xl); }
      .dlg-panel { width: 100vw; max-height: 95vh; border-radius: 16px 16px 0 0;
        top: auto; bottom: 0; left: 0; transform: none; }
      .dlg-body { padding: 20px; }
      .dlg-row.two-col { grid-template-columns: 1fr; }
      .stat-bar { flex-direction: column; }
      .alert-grid { grid-template-columns: 1fr; }
      .province-grid { grid-template-columns: 1fr; }
      .dialog-panel { width: 100vw; max-height: 95vh; border-radius: 16px 16px 0 0;
        top: auto; bottom: 0; left: 0; transform: none; }
      .dialog-body { padding: 20px; }
      .dialog-header { padding: 18px 20px 16px; }
      .dialog-stats-row { grid-template-columns: repeat(2, 1fr); }
      .bar-label { width: 80px; font-size: var(--text-xs); }
      .dialog-split { grid-template-columns: 1fr; }
    }

    /* Delivery Password Dialog */
    .pwd-dialog {
      position: fixed; top: 50%; left: 50%; transform: translate(-50%, -50%);
      background: var(--color-surface); border-radius: 16px; padding: 32px; width: 380px; max-width: 90vw;
      text-align: center; box-shadow: var(--shadow-lg); z-index: 1200;
    }
    .pwd-lock-icon { font-size: 48px; width: 48px; height: 48px; color: var(--color-warn); margin-bottom: 12px; }
    .pwd-dialog h3 { margin: 0 0 8px 0; font-size: var(--text-2xl); color: var(--color-text); }
    .pwd-dialog p { margin: 0 0 20px 0; color: var(--color-text-2); font-size: var(--text-md); }
    .pwd-input { width: 100%; margin-bottom: 16px; }
    .pwd-actions { display: flex; gap: 12px; justify-content: center; }
    .pwd-error { color: var(--color-danger); font-size: var(--text-sm); margin: -8px 0 12px 0; }

    /* ============================== */
    /*  CAR TRACK TAB STYLES          */
    /* ============================== */
    .car-track-stats-grid {
      display: grid;
      grid-template-columns: repeat(4, minmax(0, 1fr));
      gap: 16px;
      margin-bottom: 24px;
    }
    .ct-stat-card {
      display: flex;
      align-items: center;
      gap: 14px;
      background: var(--surface);
      border: 1px solid var(--border);
      border-radius: var(--radius-md);
      padding: 18px 20px;
      box-shadow: var(--shadow-sm);
    }
    .ct-stat-icon {
      width: 44px; height: 44px;
      border-radius: 10px;
      display: flex; align-items: center; justify-content: center;
    }
    .ct-stat-icon.blue { background: var(--blue-soft); color: var(--blue); }
    .ct-stat-icon.green { background: var(--green-soft); color: var(--green); }
    .ct-stat-icon.orange { background: var(--orange-soft); color: var(--orange); }
    .ct-stat-icon.purple { background: var(--purple-soft); color: var(--purple); }
    .ct-stat-icon mat-icon { font-size: 22px; width: 22px; height: 22px; }
    .ct-stat-info { display: flex; flex-direction: column; }
    .ct-stat-val { font-size: var(--text-2xl); font-weight: 700; color: var(--text-primary); line-height: 1.1; }
    .ct-stat-lbl { font-size: var(--text-xs); color: var(--text-secondary); margin-top: 2px; }

    .car-track-filter-row {
      display: flex; gap: 8px; margin-left: auto; margin-right: 8px;
    }
    .ct-filter-select {
      padding: 6px 12px; border-radius: 8px;
      border: 1px solid var(--border);
      background: var(--surface);
      font-size: var(--text-sm); color: var(--text-primary);
      cursor: pointer;
    }
    .ct-filter-select:focus { outline: 2px solid var(--blue); outline-offset: -1px; }

    .rep-cell {
      display: flex; align-items: center; gap: 8px;
    }
    .rep-avatar {
      width: 28px; height: 28px; border-radius: 50%;
      background: var(--color-primary-soft);
      color: var(--color-primary); font-size: var(--text-xs); font-weight: 600;
      display: flex; align-items: center; justify-content: center;
      flex-shrink: 0;
    }
    .location-cell {
      display: flex; align-items: center; gap: 4px;
    }
    .loc-pin { font-size: var(--text-lg); width: 16px; height: 16px; color: var(--red); flex-shrink: 0; }
    .province-chip {
      display: inline-block;
      padding: 2px 10px;
      border-radius: 12px;
      background: var(--teal-soft);
      color: var(--teal);
      font-size: var(--text-xs);
      font-weight: 500;
    }
    .st-completed { background: var(--green-soft); color: var(--green); }
    .st-in-transit { background: var(--orange-soft); color: var(--orange); }
    .st-scheduled { background: var(--blue-soft); color: var(--blue); }

    /* ============================== */
    /*  LIVE TRACKING STYLES          */
    /* ============================== */
    .live-tracking-panel { margin-bottom: 24px; }
    .live-pulse-wrap {
      display: flex; align-items: center; gap: 6px; margin-left: auto; margin-right: 12px;
    }
    .live-dot {
      width: 8px; height: 8px; border-radius: 50%;
      background: var(--green);
      animation: livePulse 2s ease-in-out infinite;
    }
    @keyframes livePulse {
      0%, 100% { opacity: 1; box-shadow: 0 0 0 0 var(--color-ok); }
      50% { opacity: 0.8; box-shadow: 0 0 0 6px transparent; }
    }
    .live-label { font-size: var(--text-xs); font-weight: 700; color: var(--green); letter-spacing: 1px; }

    .live-vehicles-grid {
      display: grid;
      grid-template-columns: repeat(2, 1fr);
      gap: 16px;
      padding: 0 0 8px 0;
    }
    .live-vehicle-card {
      border: 1px solid var(--border);
      border-radius: var(--radius-md);
      overflow: hidden;
      background: var(--surface);
      transition: box-shadow 0.2s;
    }
    .live-vehicle-card:hover { box-shadow: var(--shadow-md); }
    .live-vehicle-card.status-moving { border-left: 4px solid var(--green); }
    .live-vehicle-card.status-idling { border-left: 4px solid var(--orange); }
    .live-vehicle-card.status-stopped { border-left: 4px solid var(--blue); }
    .live-vehicle-card.status-offline { border-left: 4px solid var(--text-muted); }

    .lv-header {
      display: flex; align-items: center; gap: 12px;
      padding: 14px 16px 10px;
    }
    .lv-avatar-wrap { position: relative; }
    .lv-avatar {
      width: 40px; height: 40px; border-radius: 50%;
      background: var(--color-cat-teal-soft);
      color: var(--color-cat-teal); font-size: var(--text-lg); font-weight: 700;
      display: flex; align-items: center; justify-content: center;
    }
    .lv-status-dot {
      position: absolute; bottom: -1px; right: -1px;
      width: 14px; height: 14px; border-radius: 50%;
      border: 2px solid var(--surface);
    }
    .dot-moving { background: var(--green); }
    .dot-idling { background: var(--orange); }
    .dot-stopped { background: var(--blue); }
    .dot-offline, .dot-not-found { background: var(--text-muted); }
    .lv-name-block { display: flex; flex-direction: column; flex: 1; }
    .lv-driver { font-size: var(--text-md); font-weight: 600; color: var(--text-primary); }
    .lv-reg { font-size: var(--text-xs); color: var(--text-secondary); font-family: 'Courier New', monospace; }
    .lv-status-badge {
      padding: 3px 10px; border-radius: 12px;
      font-size: var(--text-xs); font-weight: 600; text-transform: uppercase; letter-spacing: 0.5px;
    }
    .badge-moving { background: var(--green-soft); color: var(--green); }
    .badge-idling { background: var(--orange-soft); color: var(--orange); }
    .badge-stopped { background: var(--blue-soft); color: var(--blue); }
    .badge-offline, .badge-not-found { background: var(--color-surface-2); color: var(--text-muted); }

    .lv-body { padding: 0 16px 14px; }
    .lv-location {
      display: flex; align-items: flex-start; gap: 6px;
      font-size: var(--text-sm); color: var(--text-primary);
      margin-bottom: 10px; line-height: 1.4;
    }
    .lv-loc-icon { font-size: var(--text-lg); width: 16px; height: 16px; color: var(--red); margin-top: 1px; flex-shrink: 0; }
    .lv-meta-row {
      display: flex; gap: 16px; flex-wrap: wrap;
    }
    .lv-meta {
      display: flex; align-items: center; gap: 4px;
      font-size: var(--text-xs); color: var(--text-secondary);
    }
    .lv-meta mat-icon { font-size: var(--text-md); width: 14px; height: 14px; }
    .lv-coords {
      margin-top: 8px; font-size: var(--text-xs);
      color: var(--text-muted); font-family: 'Courier New', monospace;
    }
    .lv-map-link {
      color: var(--primary, var(--color-primary)); text-decoration: none;
      display: inline-flex; align-items: center; gap: 4px;
      transition: color 0.2s;
    }
    .lv-map-link:hover { color: var(--color-primary-hover); text-decoration: underline; }
    .lv-map-icon { font-size: var(--text-sm); width: 13px; height: 13px; }
    .field-hint {
      display: flex; align-items: center; gap: 4px;
      font-size: var(--text-xs); margin-top: 4px;
    }
    .field-hint.green { color: var(--color-ok); }
    .hint-icon { font-size: var(--text-md); width: 14px; height: 14px; }
    .venue-input-wrap { position: relative; }
    .dlg-textarea {
      resize: vertical; min-height: 60px;
      font-family: inherit; padding: 8px 12px;
    }
    .lv-no-signal {
      display: flex; align-items: center; gap: 8px;
      color: var(--text-muted); font-size: var(--text-sm);
      padding: 8px 0;
    }
    .lv-no-signal mat-icon { font-size: var(--text-2xl); width: 20px; height: 20px; }
    .lv-empty {
      grid-column: 1 / -1;
      text-align: center; padding: 40px 20px;
      color: var(--text-muted);
    }
    .lv-empty mat-icon { font-size: 48px; width: 48px; height: 48px; opacity: 0.4; }
    .lv-empty p { margin: 8px 0 0; font-size: var(--text-md); }
    .lv-footer {
      text-align: center; padding: 8px 16px 12px;
      font-size: var(--text-xs); color: var(--text-muted);
      border-top: 1px solid var(--border);
    }

    /* History button on vehicle card */
    .lv-actions {
      margin-top: 10px; padding-top: 10px;
      border-top: 1px solid var(--border);
      display: flex; flex-wrap: wrap; gap: 8px; align-items: flex-start;
    }
    .lv-history-btn {
      display: inline-flex; align-items: center; gap: 6px;
      padding: 5px 14px; border-radius: 6px;
      border: 1px solid var(--primary, var(--color-primary)); color: var(--primary, var(--color-primary));
      background: transparent; font-size: var(--text-xs); font-weight: 600;
      cursor: pointer; transition: all 0.2s;
    }
    .lv-history-btn:hover { background: var(--color-primary-soft); }
    .lv-history-btn:disabled { opacity: 0.5; cursor: not-allowed; }
    .lv-history-btn mat-icon { font-size: var(--text-lg); width: 16px; height: 16px; }
    .lv-historical-btn { border-color: var(--color-cat-purple) !important; color: var(--color-cat-purple) !important; }
    .lv-historical-btn:hover { background: var(--color-cat-purple-soft) !important; }

    .historical-date-picker {
      display: flex; align-items: center; gap: 8px;
      width: 100%; margin-top: 2px;
      animation: slideDown 0.2s ease;
    }
    .historical-date-input {
      flex: 1; padding: 6px 10px; border-radius: 6px;
      border: 1px solid var(--border, var(--color-line-strong)); font-size: var(--text-sm);
      background: var(--background, var(--color-canvas)); color: var(--text-primary, var(--color-text));
      outline: none; transition: border-color 0.2s;
    }
    .historical-date-input:focus { border-color: var(--color-cat-purple); box-shadow: 0 0 0 2px var(--color-cat-purple-soft); }
    .historical-go-btn {
      display: inline-flex; align-items: center; gap: 4px;
      padding: 6px 12px; border-radius: 6px; border: none;
      background: var(--color-cat-purple); color: var(--color-on-primary); font-size: var(--text-xs); font-weight: 600;
      cursor: pointer; transition: all 0.2s; white-space: nowrap;
    }
    .historical-go-btn:hover { opacity: 0.88; }
    .historical-go-btn:disabled { opacity: 0.5; cursor: not-allowed; }
    .historical-go-btn mat-icon { font-size: 15px; width: 15px; height: 15px; }
    .historical-cancel-btn {
      display: inline-flex; align-items: center; justify-content: center;
      width: 30px; height: 30px; border-radius: 50%; border: none;
      background: var(--background, var(--color-surface-2)); color: var(--text-secondary, var(--color-text-3));
      cursor: pointer; transition: all 0.2s; flex-shrink: 0;
    }
    .historical-cancel-btn:hover { background: var(--color-danger-soft); color: var(--color-danger); }
    .historical-cancel-btn mat-icon { font-size: var(--text-lg); width: 16px; height: 16px; }

    /* Trip History Panel */
    .trip-history-panel {
      margin-top: 16px; padding: 0;
      border: 1px solid var(--border); border-radius: var(--radius-md);
      background: var(--surface); overflow: hidden;
      animation: slideDown 0.3s ease;
    }
    @keyframes slideDown {
      from { opacity: 0; transform: translateY(-10px); }
      to { opacity: 1; transform: translateY(0); }
    }
    .trip-history-header {
      display: flex; align-items: center; justify-content: space-between; flex-wrap: wrap; gap: 8px 16px;
      padding: 14px 16px; background: var(--color-surface-2);
      border-bottom: 1px solid var(--color-line); color: var(--color-text);
    }
    .trip-history-title {
      display: flex; align-items: center; gap: 10px; min-width: 0;
    }
    .trip-history-title mat-icon { color: var(--color-primary); flex-shrink: 0; }
    .trip-history-title h4 { margin: 0; font-size: var(--text-md); font-weight: 600; overflow-wrap: anywhere; }
    .trip-history-date { font-size: var(--text-xs); color: var(--color-text-2); }
    .trip-header-actions {
      display: flex; align-items: center; gap: 8px;
    }

    .trip-summary-row {
      display: flex; gap: 12px; padding: 14px 16px; flex-wrap: wrap;
      border-bottom: 1px solid var(--border); background: var(--color-canvas);
    }
    .trip-stat {
      display: flex; align-items: center; gap: 8px;
      padding: 8px 12px; border-radius: 8px;
      background: var(--surface); border: 1px solid var(--border);
      min-width: 100px;
    }
    .trip-stat mat-icon { font-size: var(--text-2xl); width: 20px; height: 20px; color: var(--primary, var(--color-primary)); }
    .trip-stat.harsh mat-icon { color: var(--red, var(--color-danger)); }
    .trip-stat-val { font-size: var(--text-md); font-weight: 700; color: var(--text-primary); display: block; }
    .trip-stat-lbl { font-size: var(--text-xs); color: var(--text-secondary); }

    .trip-history-map {
      width: 100%; height: 360px;
      border-bottom: 1px solid var(--border);
    }

    .trip-list { padding: 8px 0; max-height: 400px; overflow-y: auto; }
    .trip-item {
      display: flex; gap: 12px; padding: 10px 16px;
      border-bottom: 1px solid var(--border);
      transition: background 0.15s;
    }
    .trip-item:last-child { border-bottom: none; }
    .trip-item:hover { background: var(--color-canvas); }
    .trip-item.trip-zero { opacity: 0.55; }
    .trip-num {
      width: 28px; height: 28px; border-radius: 50%;
      background: var(--primary, var(--color-primary)); color: var(--color-on-primary);
      display: flex; align-items: center; justify-content: center;
      font-size: var(--text-xs); font-weight: 700; flex-shrink: 0; margin-top: 2px;
    }
    .trip-detail { flex: 1; min-width: 0; }
    .trip-route {
      display: flex; align-items: center; gap: 6px;
      font-size: var(--text-sm); color: var(--text-primary); font-weight: 500;
      flex-wrap: wrap;
    }
    .trip-from, .trip-to { white-space: nowrap; overflow: hidden; text-overflow: ellipsis; max-width: 280px; }
    .trip-arrow { font-size: var(--text-lg); width: 16px; height: 16px; color: var(--text-muted); flex-shrink: 0; }
    .trip-meta {
      display: flex; gap: 14px; margin-top: 4px; flex-wrap: wrap;
      font-size: var(--text-xs); color: var(--text-secondary);
    }
    .trip-meta span {
      display: inline-flex; align-items: center; gap: 3px;
    }
    .trip-meta mat-icon { font-size: var(--text-sm); width: 13px; height: 13px; }

    @media (max-width: 900px) {
      .live-vehicles-grid { grid-template-columns: 1fr; }
      .car-track-stats-grid { grid-template-columns: repeat(2, 1fr); }
      .car-track-filter-row { flex-wrap: wrap; }
    }
    @media (max-width: 600px) {
      .car-track-stats-grid { grid-template-columns: 1fr; }
    }

    /* ============================== */
    /*  EXPORT REPORT DIALOG          */
    /* ============================== */
    .export-backdrop {
      position: fixed; inset: 0; z-index: 1000;
      background: var(--color-scrim);
      animation: fadeIn 0.2s ease;
    }
    .export-dialog {
      position: fixed; top: 50%; left: 50%;
      transform: translate(-50%, -50%);
      z-index: 1001; width: 520px; max-width: 95vw;
      background: var(--surface, var(--color-surface));
      border-radius: 16px;
      box-shadow: var(--shadow-lg);
      animation: slideUp 0.25s ease;
      overflow: hidden;
    }
    @keyframes slideUp {
      from { opacity: 0; transform: translate(-50%, -45%); }
      to   { opacity: 1; transform: translate(-50%, -50%); }
    }
    .export-dialog-header {
      display: flex; align-items: center; justify-content: space-between;
      padding: 20px 24px; gap: 16px;
      background: var(--color-surface);
      border-bottom: 1px solid var(--color-line);
      color: var(--color-text);
    }
    .export-title-group {
      display: flex; align-items: center; gap: 14px;
    }
    .export-icon-ring {
      width: 44px; height: 44px; border-radius: 12px;
      background: var(--color-primary-soft);
      display: flex; align-items: center; justify-content: center;
    }
    .export-icon-ring mat-icon { color: var(--color-primary); font-size: var(--text-2xl); }
    .export-title-group h3 { margin: 0; font-size: var(--text-lg); font-weight: 700; }
    .export-title-group p { margin: 2px 0 0; font-size: var(--text-xs); color: var(--color-text-2); }
    .export-dialog-body { padding: 24px; }
    .export-form-row {
      display: flex; gap: 16px; margin-bottom: 16px;
    }
    .export-field {
      flex: 1; display: flex; flex-direction: column; gap: 6px;
    }
    .export-field.full { flex: 1 1 100%; }
    .export-field label {
      font-size: var(--text-sm); font-weight: 600;
      color: var(--text-secondary, var(--color-text-2));
    }
    .export-date-input, .export-select {
      padding: 10px 14px; border-radius: 10px;
      border: 1px solid var(--border, var(--color-line));
      background: var(--background, var(--color-canvas));
      font-size: var(--text-md); color: var(--text-primary, var(--color-text));
      transition: border-color 0.2s, box-shadow 0.2s;
      outline: none;
    }
    .export-date-input:focus, .export-select:focus {
      border-color: var(--color-primary);
      box-shadow: 0 0 0 3px var(--color-primary-soft);
    }
    .export-checkbox-label {
      display: flex; align-items: center; gap: 10px;
      font-size: var(--text-md); color: var(--text-primary, var(--color-text));
      cursor: pointer;
    }
    .export-checkbox-label input[type="checkbox"] {
      width: 18px; height: 18px; accent-color: var(--color-primary);
    }
    .export-info-note {
      display: flex; align-items: flex-start; gap: 10px;
      padding: 12px 14px; border-radius: 10px;
      background: var(--color-warn-soft); border: 1px solid var(--color-warn);
      font-size: var(--text-sm); color: var(--color-warn);
      margin-bottom: 8px;
    }
    .export-info-note mat-icon {
      font-size: var(--text-xl); width: 18px; height: 18px;
      color: var(--color-warn); flex-shrink: 0; margin-top: 1px;
    }
    .export-dialog-footer {
      display: flex; justify-content: flex-end; gap: 12px;
      padding: 16px 24px; border-top: 1px solid var(--border, var(--color-line));
      background: var(--background, var(--color-canvas));
    }
  `]
})
export class HBA1CDashboardComponent implements OnInit, OnDestroy {
  @Output() goBack = new EventEmitter<void>();
  @ViewChild('deliveryAddressInput') deliveryAddressInputRef!: ElementRef<HTMLInputElement>;
  @ViewChild('carTrackLocationInput') carTrackLocationInputRef!: ElementRef<HTMLInputElement>;

  private destroy$ = new Subject<void>();

  dashboard: HBA1CProjectDashboard | null = null;
  loading = true;
  error: string | null = null;
  isConnected = false;

  // Delivery Request
  showDeliveryDialog = false;
  deliverySaving = false;
  deliveryError = '';
  deliverySuccess = false;
  deliverySuccessMsg = '';
  // Delivery password gate
  showDeliveryPasswordDialog = false;
  deliveryPasswordInput = '';
  deliveryPasswordError = '';
  private readonly DELIVERY_PASSWORD = '0000';
  addressVerified = false;
  private autocomplete: google.maps.places.Autocomplete | null = null;
  private readonly mapsLoader = inject(GoogleMapsLoaderService);
  private readonly confirmDialog = inject(ConfirmService);
  private readonly toast = inject(ToastService);
  deliveryForm = {
    description: '',
    priority: 'Normal',
    quantity: 0,
    unitOfMeasure: 'BOXES',
    invoiceNumber: '',
    reference: '',
    deliveryAddress: '',
    notes: ''
  };

  trainingSessions: HBA1CTrainingSession[] = [];
  trainingLoading = false;

  // Training Attachments
  trainingAttachmentCounts: { [key: number]: number } = {};
  showTrainingAttachmentsPanel = false;
  trainingAttachmentsPanelSession: HBA1CTrainingSession | null = null;
  trainingAttachments: TrainingAttachment[] = [];
  trainingAttachmentsLoading = false;
  trainingAttachmentUploading = false;

  inventoryItems: HBA1CInventoryItem[] = [];
  inventoryLoading = false;

  salesList: HBA1CSale[] = [];
  salesLoading = false;

  creditNotes: HBA1CCreditNote[] = [];
  creditNotesLoading = false;

  // Credit Note Attachments
  creditNoteAttachmentCounts: { [key: number]: number } = {};
  showAttachmentsPanel = false;
  attachmentsPanelCreditNote: HBA1CCreditNote | null = null;
  creditNoteAttachments: CreditNoteAttachment[] = [];
  attachmentsLoading = false;
  attachmentUploading = false;

  // Car Track state
  carTrackEntries: any[] = [];
  filteredCarTrackEntries: any[] = [];
  carTrackLoading = false;
  carTrackStats: any = null;
  knownSalesReps: string[] = [];
  carTrackFilterRep = '';
  carTrackFilterProvince = '';
  carTrackReps: any[] = [];
  carTrackVenues: string[] = [];
  filteredVenues: string[] = [];
  carTrackLocationVerified = false;
  private carTrackAutocomplete: google.maps.places.Autocomplete | null = null;

  // Live GPS tracking
  liveVehicles: any[] = [];
  liveTrackingLoading = false;
  liveTrackingFetchedAt: Date | null = null;

  // Trip history
  tripHistoryData: any = null;
  tripHistoryLoading = false;
  tripHistoryReg = '';
  tripHistoryDateLabel = '';
  historicalDatePickerReg = '';
  historicalDateValue = '';
  private tripHistoryMap: google.maps.Map | null = null;
  @ViewChild('tripHistoryMap') tripHistoryMapRef!: ElementRef;

  // Export report dialog state
  showExportDialog = false;
  exportFromDate = '';
  exportToDate = '';
  exportSalesRep = '';
  exportIncludeTrips = true;
  exportLoading = false;

  // Dialog state
  activeDialog: string | null = null;
  dialogLoading = false;
  dialogTrainers: HBA1CTrainer[] = [];

  // Loading progress state
  loadingProgress = 0;
  loadingStage = 0;
  loadingMessage = 'Initializing connection...';
  private progressInterval: any;
  readonly loadingSteps = [
    { icon: 'lock', label: 'Authenticating', detail: 'Securing API connection...' },
    { icon: 'cloud_download', label: 'Fetching Data', detail: 'Retrieving training & sales records...' },
    { icon: 'precision_manufacturing', label: 'Loading Equipment', detail: 'Processing inventory & orders...' },
    { icon: 'dashboard', label: 'Building Dashboard', detail: 'Assembling analytics & KPIs...' }
  ];

  // Equipment expand state
  expandedEquipment: string | null = null;

  // CRUD state
  showEditDialog = false;
  showDeleteDialog = false;
  editEntity: 'training' | 'inventory' | 'sale' | 'creditNote' | 'carTrack' = 'training';
  editMode: 'create' | 'edit' = 'create';
  editSaving = false;
  editError = '';
  editSuccess = false;
  editItemId: number | null = null;
  deleteItemName = '';

  trainingForm = {
    trainingName: '', trainingType: '', startDate: '', provinceId: 0,
    venue: '', targetAudience: '', numberOfParticipants: 0, status: 0
  };

  inventoryForm = {
    name: '', description: '', category: 0, sku: '', unitOfMeasure: '',
    unitPrice: 0, stockAvailable: 0, reorderLevel: 0, supplier: '',
    batchNumber: '', expiryDate: ''
  };

  saleForm = {
    saleNumber: '', saleDate: '', customerName: '', customerPhone: '',
    total: 0, notes: ''
  };

  creditNoteForm = {
    creditNoteNumber: '', invoiceNumber: '', customerName: '',
    originalAmount: 0, creditAmount: 0, reason: '', status: 'Pending',
    notes: '', reverseStock: false, reverseSale: false
  };

  carTrackForm = {
    salesRepName: '', registrationNumber: '', location: '', province: '',
    purpose: '', clientVisited: '', visitDate: '', status: 'Completed',
    timeArrived: '', timeDeparted: '', kilometerStart: null as number | null,
    kilometerEnd: null as number | null, notes: ''
  };

  // Stock update state
  showStockDialog = false;
  stockSaving = false;
  stockError = '';
  stockSuccess = false;
  stockSuccessMsg = '';
  stockForm = {
    itemId: 0, itemName: '', itemSku: '', currentStock: 0,
    reorderLevel: 0, adjustType: 'set' as 'set' | 'add' | 'subtract',
    quantity: 0
  };

  constructor(
    private hba1cService: HBA1CService,
    private http: HttpClient,
    private ngZone: NgZone
  ) {}

  ngOnInit(): void {
    this.loadDashboard();
  }

  ngOnDestroy(): void {
    clearTimeout(this.slowTimer);
    this.destroy$.next();
    this.destroy$.complete();
    this.stopLoadingProgress();
  }

  /** Last good dashboard, shown when the HBA1C system is slow or down (design review Dec 2026). */
  slowLoad = false;
  staleReason: string | null = null;
  cachedAt: Date | null = HBA1CDashboardCache.at();
  private slowTimer: any;

  showCached(reason: string): void {
    const cached = HBA1CDashboardCache.read();
    if (!cached) return;
    this.stopLoadingProgress();
    clearTimeout(this.slowTimer);
    this.slowLoad = false;
    this.dashboard = cached.data;
    if (cached.data?.recentTrainings) this.trainingSessions = cached.data.recentTrainings;
    if (cached.data?.recentSales) this.salesList = cached.data.recentSales;
    this.cachedAt = new Date(cached.at);
    this.staleReason = reason;
    this.error = null;
    this.loading = false;
  }

  loadDashboard(): void {
    this.loading = true;
    this.error = null;
    this.slowLoad = false;
    clearTimeout(this.slowTimer);
    this.slowTimer = setTimeout(() => { if (this.loading) this.slowLoad = true; }, 8000);
    this.startLoadingProgress();

    this.hba1cService.getDashboard()
      .pipe(timeout(25000), takeUntil(this.destroy$))
      .subscribe({
        next: (data) => {
          clearTimeout(this.slowTimer);
          this.slowLoad = false;
          this.staleReason = null;
          HBA1CDashboardCache.write(data);
          this.cachedAt = HBA1CDashboardCache.at();
          this.finishLoadingProgress(() => {
            this.dashboard = data;
            this.isConnected = true;
            this.loading = false;
            if (data.recentTrainings) {
              this.trainingSessions = data.recentTrainings;
            }
            if (data.recentSales) {
              this.salesList = data.recentSales;
            }
          });
        },
        error: (err) => {
          this.stopLoadingProgress();
          this.loading = false;
          this.isConnected = false;
          clearTimeout(this.slowTimer);
          this.slowLoad = false;
          const reason = err?.name === 'TimeoutError'
            ? 'The HBA1C system did not answer within 25 seconds.'
            : (err.error?.message || err.message || 'Failed to connect to HBA1C API.');
          if (HBA1CDashboardCache.read()) { this.showCached(reason + ' The live data could not be loaded.'); return; }
          this.error = reason;
          console.error('HBA1C Dashboard error:', err);
        }
      });
  }

  private startLoadingProgress(): void {
    this.loadingProgress = 0;
    this.loadingStage = 0;
    this.loadingMessage = this.loadingSteps[0].detail;
    let tick = 0;
    this.progressInterval = setInterval(() => {
      tick++;
      // Slow down as we get higher — never exceeds 88% until real data arrives
      const maxBeforeData = 88;
      if (this.loadingProgress < maxBeforeData) {
        const increment = Math.max(0.3, (maxBeforeData - this.loadingProgress) * 0.06);
        this.loadingProgress = Math.min(maxBeforeData, this.loadingProgress + increment);
      }
      // Update stage based on progress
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
    // Animate quickly to 100%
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

  onTabChange(index: number): void {
    switch (index) {
      case 1:
        if (!this.trainingSessions.length || this.trainingSessions.length <= 10) this.loadTraining();
        break;
      case 2:
        if (!this.inventoryItems.length) this.loadInventory();
        break;
      case 3:
        if (!this.salesList.length || this.salesList.length <= 10) this.loadSales();
        break;
      case 4:
        if (!this.creditNotes.length) this.loadCreditNotes();
        break;
      case 5:
        if (!this.carTrackEntries.length) this.loadCarTrack();
        break;
    }
  }

  loadTraining(): void {
    this.trainingLoading = true;
    this.hba1cService.getAllTraining()
      .pipe(takeUntil(this.destroy$))
      .subscribe({
        next: (data) => {
          this.trainingSessions = data || [];
          this.trainingLoading = false;
          // Load attachment counts for all training sessions
          const ids = this.trainingSessions.filter(s => s.id != null).map(s => s.id!);
          if (ids.length) {
            this.hba1cService.getTrainingAttachmentCounts(ids)
              .pipe(takeUntil(this.destroy$))
              .subscribe({
                next: (counts) => { this.trainingAttachmentCounts = counts || {}; },
                error: () => {}
              });
          }
        },
        error: () => { this.trainingLoading = false; }
      });
  }

  loadInventory(): void {
    this.inventoryLoading = true;
    this.hba1cService.getAllInventory()
      .pipe(takeUntil(this.destroy$))
      .subscribe({
        next: (data) => { this.inventoryItems = data || []; this.inventoryLoading = false; },
        error: () => { this.inventoryLoading = false; }
      });
  }

  loadSales(): void {
    this.salesLoading = true;
    this.hba1cService.getAllSales()
      .pipe(takeUntil(this.destroy$))
      .subscribe({
        next: (data) => { this.salesList = data || []; this.salesLoading = false; },
        error: () => { this.salesLoading = false; }
      });
  }

  loadCreditNotes(): void {
    this.creditNotesLoading = true;
    this.hba1cService.getCreditNotes()
      .pipe(takeUntil(this.destroy$))
      .subscribe({
        next: (data) => {
          this.creditNotes = data || [];
          this.creditNotesLoading = false;
          // Load attachment counts for all credit notes
          if (this.creditNotes.length) {
            const ids = this.creditNotes.map(cn => cn.id);
            this.hba1cService.getCreditNoteAttachmentCounts(ids)
              .pipe(takeUntil(this.destroy$))
              .subscribe({
                next: (counts) => { this.creditNoteAttachmentCounts = counts || {}; },
                error: () => {}
              });
          }
        },
        error: () => { this.creditNotesLoading = false; }
      });
  }

  // ── Credit Note Attachment Methods ──

  openAttachmentsPanel(cn: HBA1CCreditNote): void {
    this.attachmentsPanelCreditNote = cn;
    this.showAttachmentsPanel = true;
    this.loadAttachments(cn.id);
  }

  closeAttachmentsPanel(): void {
    this.showAttachmentsPanel = false;
    this.attachmentsPanelCreditNote = null;
    this.creditNoteAttachments = [];
  }

  loadAttachments(creditNoteId: number): void {
    this.attachmentsLoading = true;
    this.hba1cService.getCreditNoteAttachments(creditNoteId)
      .pipe(takeUntil(this.destroy$))
      .subscribe({
        next: (data) => { this.creditNoteAttachments = data || []; this.attachmentsLoading = false; },
        error: () => { this.attachmentsLoading = false; }
      });
  }

  onAttachmentFileSelected(event: Event): void {
    const input = event.target as HTMLInputElement;
    if (!input.files?.length || !this.attachmentsPanelCreditNote) return;
    const files = Array.from(input.files);
    const cn = this.attachmentsPanelCreditNote;

    this.attachmentUploading = true;
    this.hba1cService.uploadCreditNoteAttachments(cn.id, cn.creditNoteNumber, files)
      .pipe(takeUntil(this.destroy$))
      .subscribe({
        next: () => {
          this.attachmentUploading = false;
          this.loadAttachments(cn.id);
          // Update count
          this.creditNoteAttachmentCounts[cn.id] = (this.creditNoteAttachmentCounts[cn.id] || 0) + files.length;
        },
        error: () => { this.attachmentUploading = false; }
      });

    // Reset input so same file can be uploaded again
    input.value = '';
  }

  downloadAttachment(att: CreditNoteAttachment): void {
    const url = this.hba1cService.getCreditNoteAttachmentDownloadUrl(att.id);
    window.open(url, '_blank');
  }

  async deleteAttachment(att: CreditNoteAttachment): Promise<void> {
    if (!(await this.confirmDialog.ask({
      title: `Delete "${att.fileName}"?`,
      message: 'The file is removed from this credit note.',
      confirmText: 'Delete file',
      danger: true
    }))) return;
    this.hba1cService.deleteCreditNoteAttachment(att.id)
      .pipe(takeUntil(this.destroy$))
      .subscribe({
        next: () => {
          this.creditNoteAttachments = this.creditNoteAttachments.filter(a => a.id !== att.id);
          if (this.attachmentsPanelCreditNote) {
            const cnId = this.attachmentsPanelCreditNote.id;
            this.creditNoteAttachmentCounts[cnId] = Math.max(0, (this.creditNoteAttachmentCounts[cnId] || 1) - 1);
          }
        },
        error: () => {}
      });
  }

  formatFileSize(bytes: number): string {
    if (bytes < 1024) return bytes + ' B';
    if (bytes < 1048576) return (bytes / 1024).toFixed(1) + ' KB';
    return (bytes / 1048576).toFixed(1) + ' MB';
  }

  getFileIcon(contentType: string): string {
    if (contentType?.startsWith('image/')) return 'image';
    if (contentType === 'application/pdf') return 'picture_as_pdf';
    if (contentType?.includes('spreadsheet') || contentType?.includes('excel')) return 'table_chart';
    if (contentType?.includes('word') || contentType?.includes('document')) return 'description';
    return 'attach_file';
  }

  // ── Training Attachment Methods ──

  openTrainingAttachmentsPanel(session: HBA1CTrainingSession): void {
    this.trainingAttachmentsPanelSession = session;
    this.showTrainingAttachmentsPanel = true;
    this.loadTrainingAttachments(session.id!);
  }

  closeTrainingAttachmentsPanel(): void {
    this.showTrainingAttachmentsPanel = false;
    this.trainingAttachmentsPanelSession = null;
    this.trainingAttachments = [];
  }

  loadTrainingAttachments(trainingSessionId: number): void {
    this.trainingAttachmentsLoading = true;
    this.hba1cService.getTrainingAttachments(trainingSessionId)
      .pipe(takeUntil(this.destroy$))
      .subscribe({
        next: (data) => { this.trainingAttachments = data || []; this.trainingAttachmentsLoading = false; },
        error: () => { this.trainingAttachmentsLoading = false; }
      });
  }

  onTrainingAttachmentFileSelected(event: Event): void {
    const input = event.target as HTMLInputElement;
    if (!input.files?.length || !this.trainingAttachmentsPanelSession) return;
    const files = Array.from(input.files);
    const session = this.trainingAttachmentsPanelSession;

    this.trainingAttachmentUploading = true;
    this.hba1cService.uploadTrainingAttachments(session.id!, session.trainingName, files)
      .pipe(takeUntil(this.destroy$))
      .subscribe({
        next: () => {
          this.trainingAttachmentUploading = false;
          this.loadTrainingAttachments(session.id!);
          this.trainingAttachmentCounts[session.id!] = (this.trainingAttachmentCounts[session.id!] || 0) + files.length;
        },
        error: () => { this.trainingAttachmentUploading = false; }
      });

    input.value = '';
  }

  downloadTrainingAttachment(att: TrainingAttachment): void {
    const url = this.hba1cService.getTrainingAttachmentDownloadUrl(att.id);
    window.open(url, '_blank');
  }

  async deleteTrainingAttachment(att: TrainingAttachment): Promise<void> {
    if (!(await this.confirmDialog.ask({
      title: `Delete "${att.fileName}"?`,
      message: 'The file is removed from this training session.',
      confirmText: 'Delete file',
      danger: true
    }))) return;
    this.hba1cService.deleteTrainingAttachment(att.id)
      .pipe(takeUntil(this.destroy$))
      .subscribe({
        next: () => {
          this.trainingAttachments = this.trainingAttachments.filter(a => a.id !== att.id);
          if (this.trainingAttachmentsPanelSession) {
            const sId = this.trainingAttachmentsPanelSession.id!;
            this.trainingAttachmentCounts[sId] = Math.max(0, (this.trainingAttachmentCounts[sId] || 1) - 1);
          }
        },
        error: () => {}
      });
  }

  // ── Car Track Methods ──

  loadCarTrack(): void {
    this.carTrackLoading = true;
    const apiUrl = `${environment.apiUrl}/hba1c/car-track`;
    this.http.get<any[]>(apiUrl)
      .pipe(takeUntil(this.destroy$))
      .subscribe({
        next: (data) => {
          this.carTrackEntries = data || [];
          this.filteredCarTrackEntries = [...this.carTrackEntries];
          this.carTrackLoading = false;
        },
        error: () => { this.carTrackLoading = false; }
      });

    // Load stats
    this.http.get<any>(`${apiUrl}/stats`)
      .pipe(takeUntil(this.destroy$))
      .subscribe({
        next: (stats) => { this.carTrackStats = stats; },
        error: () => {}
      });

    // Load known sales reps for autocomplete
    this.http.get<string[]>(`${apiUrl}/sales-reps`)
      .pipe(takeUntil(this.destroy$))
      .subscribe({
        next: (reps) => { this.knownSalesReps = reps || []; },
        error: () => {}
      });

    // Load reps (trainers) and venues from external HBA1C API
    this.http.get<any>(`${apiUrl}/reps-and-venues`)
      .pipe(takeUntil(this.destroy$))
      .subscribe({
        next: (data) => {
          this.carTrackReps = data.reps || [];
          this.carTrackVenues = data.venues || [];
          this.filteredVenues = [...this.carTrackVenues];
        },
        error: () => {}
      });

    // Auto-load live GPS locations
    this.loadLiveLocations();
  }

  filterCarTrackEntries(): void {
    this.filteredCarTrackEntries = this.carTrackEntries.filter(e => {
      if (this.carTrackFilterRep && e.salesRepName !== this.carTrackFilterRep) return false;
      if (this.carTrackFilterProvince && e.province !== this.carTrackFilterProvince) return false;
      return true;
    });
  }

  loadLiveLocations(): void {
    this.liveTrackingLoading = true;
    const apiUrl = `${environment.apiUrl}/hba1c/car-track/live-locations`;
    this.http.get<any>(apiUrl)
      .pipe(takeUntil(this.destroy$))
      .subscribe({
        next: (data) => {
          this.liveVehicles = data.vehicles || [];
          this.liveTrackingFetchedAt = data.fetchedAt ? new Date(data.fetchedAt) : new Date();
          this.liveTrackingLoading = false;
        },
        error: () => { this.liveTrackingLoading = false; }
      });
  }

  getTimeAgo(dateStr: string | null): string {
    if (!dateStr) return 'Unknown';
    const date = new Date(dateStr);
    const now = new Date();
    const diffMs = now.getTime() - date.getTime();
    const diffMins = Math.floor(diffMs / 60000);
    if (diffMins < 1) return 'Just now';
    if (diffMins < 60) return `${diffMins}m ago`;
    const diffHours = Math.floor(diffMins / 60);
    if (diffHours < 24) return `${diffHours}h ago`;
    const diffDays = Math.floor(diffHours / 24);
    return `${diffDays}d ago`;
  }

  loadTripHistory(vehicle: any, date?: string): void {
    this.tripHistoryLoading = true;
    this.tripHistoryReg = vehicle.registration;
    const queryDate = date || new Date().toISOString().split('T')[0];
    if (!date) {
      this.tripHistoryDateLabel = "Today's Trips";
    } else {
      const d = new Date(date + 'T00:00:00');
      this.tripHistoryDateLabel = d.toLocaleDateString('en-ZA', { weekday: 'short', day: 'numeric', month: 'short', year: 'numeric' });
    }
    const apiUrl = `${environment.apiUrl}/hba1c/car-track/trip-history/${vehicle.registration}?date=${queryDate}`;
    this.http.get<any>(apiUrl)
      .pipe(takeUntil(this.destroy$))
      .subscribe({
        next: (data) => {
          this.tripHistoryData = data;
          this.tripHistoryLoading = false;
          this.historicalDatePickerReg = '';
          setTimeout(() => this.initTripHistoryMap(), 100);
        },
        error: () => {
          this.tripHistoryLoading = false;
          this.tripHistoryData = null;
          this.historicalDatePickerReg = '';
        }
      });
  }

  closeTripHistory(): void {
    this.tripHistoryData = null;
    this.tripHistoryMap = null;
    this.tripHistoryDateLabel = '';
  }

  toggleHistoricalDatePicker(registration: string): void {
    if (this.historicalDatePickerReg === registration) {
      this.historicalDatePickerReg = '';
    } else {
      this.historicalDatePickerReg = registration;
      this.historicalDateValue = '';
    }
  }

  loadHistoricalTrips(vehicle: any): void {
    if (!this.historicalDateValue) return;
    this.loadTripHistory(vehicle, this.historicalDateValue);
  }

  getTodayDate(): string {
    return new Date().toISOString().split('T')[0];
  }

  async exportTripHistoryToExcel(): Promise<void> {
    if (!this.tripHistoryData?.trips?.length) return;
    const XLSX = await import('xlsx');
    const data = this.tripHistoryData;

    // Build rows from the loaded trip data
    const rows = data.trips.map((t: any, i: number) => ({
      '#': i + 1,
      'Driver': data.driverName,
      'Registration': data.registration,
      'Start Time': this.formatTripTime(t.startTimestamp),
      'End Time': this.formatTripTime(t.endTimestamp),
      'Duration': t.tripDuration || '',
      'Start Location': t.startLocation || '',
      'End Location': t.endLocation || '',
      'Distance (km)': Math.round((t.tripDistance / 1000) * 10) / 10,
      'Max Speed (km/h)': t.maxSpeed || 0,
      'Harsh Braking': t.harshBrakingEvents || 0,
      'Harsh Cornering': t.harshCorneringEvents || 0,
      'Harsh Accel': t.harshAccelerationEvents || 0,
      'Idle Time (s)': t.idleTimeSeconds || 0
    }));

    // Add summary row
    rows.push({});
    rows.push({
      '#': 'TOTAL',
      'Driver': data.driverName,
      'Duration': data.summary.totalDuration,
      'Distance (km)': data.summary.totalDistanceKm,
      'Max Speed (km/h)': data.summary.maxSpeed,
      'Start Location': `${data.summary.tripCount} trips`,
      'Idle Time (s)': data.summary.totalIdleDuration
    });

    const ws = XLSX.utils.json_to_sheet(rows);

    // Set column widths
    ws['!cols'] = [
      { wch: 4 }, { wch: 18 }, { wch: 12 }, { wch: 10 }, { wch: 10 },
      { wch: 10 }, { wch: 35 }, { wch: 35 }, { wch: 12 }, { wch: 14 },
      { wch: 13 }, { wch: 14 }, { wch: 12 }, { wch: 12 }
    ];

    const wb = XLSX.utils.book_new();
    XLSX.utils.book_append_sheet(wb, ws, 'Trip History');

    const dateStr = data.date?.replace(/\s/g, '_') || this.getTodayDate();
    const regStr = data.registration || 'vehicle';
    XLSX.writeFile(wb, `TripHistory_${regStr}_${dateStr}.xlsx`);
  }

  // ── Export Report Dialog ─────────────────────────────────
  openExportDialog(): void {
    // Default to current month
    const now = new Date();
    const firstOfMonth = new Date(now.getFullYear(), now.getMonth(), 1);
    this.exportFromDate = firstOfMonth.toISOString().split('T')[0];
    this.exportToDate = now.toISOString().split('T')[0];
    this.exportSalesRep = '';
    this.exportIncludeTrips = true;
    this.exportLoading = false;
    this.showExportDialog = true;
  }

  closeExportDialog(): void {
    this.showExportDialog = false;
    this.exportLoading = false;
  }

  downloadExportReport(): void {
    if (!this.exportFromDate || !this.exportToDate) return;
    this.exportLoading = true;

    let url = `${environment.apiUrl}/hba1c/car-track/export?from=${this.exportFromDate}&to=${this.exportToDate}&includeTrips=${this.exportIncludeTrips}`;
    if (this.exportSalesRep) {
      url += `&salesRep=${encodeURIComponent(this.exportSalesRep)}`;
    }

    this.http.get(url, { responseType: 'blob' }).subscribe({
      next: (blob) => {
        const a = document.createElement('a');
        a.href = URL.createObjectURL(blob);
        a.download = `CarTrack_Report_${this.exportFromDate}_to_${this.exportToDate}.xlsx`;
        document.body.appendChild(a);
        a.click();
        document.body.removeChild(a);
        URL.revokeObjectURL(a.href);
        this.exportLoading = false;
        this.showExportDialog = false;
      },
      error: (err) => {
        console.error('Export failed', err);
        this.exportLoading = false;
        this.toast.error('The Car Track report could not be exported. Please try again.');
      }
    });
  }

  formatTripTime(ts: string | null): string {
    if (!ts) return '--:--';
    // Format: "2026-03-31 06:36:12+02" → "06:36"
    const match = ts.match(/(\d{2}:\d{2})/);
    return match ? match[1] : '--:--';
  }

  private async initTripHistoryMap(): Promise<void> {
    try { await this.mapsLoader.load(); } catch { return; } // key fetched from the API, script injected once
    if (!this.tripHistoryMapRef?.nativeElement || !this.tripHistoryData?.trips?.length) return;
    const trips = this.tripHistoryData.trips;
    const mapEl = this.tripHistoryMapRef.nativeElement;

    const map = new google.maps.Map(mapEl, {
      zoom: 10,
      mapTypeId: 'roadmap',
      styles: [{ featureType: 'poi', stylers: [{ visibility: 'off' }] }],
      mapTypeControl: false,
      streetViewControl: false,
      fullscreenControl: true
    });
    this.tripHistoryMap = map;

    const bounds = new google.maps.LatLngBounds();
    const colors = ['#4CAF50', '#2196F3', '#FF9800', '#9C27B0', '#F44336', '#00BCD4', '#FF5722', '#3F51B5', '#CDDC39', '#E91E63'];
    const directionsService = new google.maps.DirectionsService();

    // Place numbered markers for each trip start (and end if distance > 0)
    trips.forEach((trip: any, idx: number) => {
      const color = colors[idx % colors.length];
      const startPos = { lat: trip.startLatitude, lng: trip.startLongitude };
      const endPos = { lat: trip.endLatitude, lng: trip.endLongitude };

      if (trip.startLatitude && trip.startLongitude) {
        bounds.extend(startPos);
        new google.maps.Marker({
          position: startPos,
          map,
          label: { text: `${idx + 1}`, color: '#fff', fontSize: '11px', fontWeight: '700' },
          title: `Trip ${idx + 1} Start: ${trip.startLocation || 'Unknown'}`,
          icon: {
            path: google.maps.SymbolPath.CIRCLE,
            scale: 14,
            fillColor: color,
            fillOpacity: 1,
            strokeColor: '#fff',
            strokeWeight: 2
          },
          zIndex: 10
        });
      }

      if (trip.endLatitude && trip.endLongitude && trip.tripDistance > 0) {
        bounds.extend(endPos);
        new google.maps.Marker({
          position: endPos,
          map,
          icon: {
            path: google.maps.SymbolPath.CIRCLE,
            scale: 8,
            fillColor: color,
            fillOpacity: 0.6,
            strokeColor: '#fff',
            strokeWeight: 2
          },
          title: `Trip ${idx + 1} End: ${trip.endLocation || 'Unknown'}`,
          zIndex: 5
        });
      }
    });

    if (!bounds.isEmpty()) {
      map.fitBounds(bounds, 40);
    }

    // Request road-following directions for each trip (with staggered requests to avoid rate limits)
    const routeTrips = trips.filter((t: any) =>
      t.startLatitude && t.startLongitude && t.endLatitude && t.endLongitude && t.tripDistance > 0);

    routeTrips.forEach((trip: any, idx: number) => {
      const color = colors[trips.indexOf(trip) % colors.length];
      setTimeout(() => {
        directionsService.route({
          origin: { lat: trip.startLatitude, lng: trip.startLongitude },
          destination: { lat: trip.endLatitude, lng: trip.endLongitude },
          travelMode: google.maps.TravelMode.DRIVING
        }, (result, status) => {
          if (status === google.maps.DirectionsStatus.OK && result) {
            new google.maps.DirectionsRenderer({
              map,
              directions: result,
              suppressMarkers: true,
              preserveViewport: true,
              polylineOptions: {
                strokeColor: color,
                strokeOpacity: 0.85,
                strokeWeight: 4
              }
            });
          } else {
            // Fallback to straight line if directions fail
            new google.maps.Polyline({
              path: [
                { lat: trip.startLatitude, lng: trip.startLongitude },
                { lat: trip.endLatitude, lng: trip.endLongitude }
              ],
              map,
              strokeColor: color,
              strokeOpacity: 0.7,
              strokeWeight: 3,
              icons: [{ icon: { path: google.maps.SymbolPath.FORWARD_CLOSED_ARROW, scale: 3, strokeColor: color }, offset: '50%' }]
            });
          }
        });
      }, idx * 300); // stagger 300ms between each request
    });

    // Draw connecting dashed lines between consecutive trips (idle/stop gaps)
    for (let i = 0; i < trips.length - 1; i++) {
      const cur = trips[i];
      const next = trips[i + 1];
      if (cur.endLatitude && cur.endLongitude && next.startLatitude && next.startLongitude) {
        new google.maps.Polyline({
          path: [
            { lat: cur.endLatitude, lng: cur.endLongitude },
            { lat: next.startLatitude, lng: next.startLongitude }
          ],
          map,
          strokeColor: '#999',
          strokeOpacity: 0,
          icons: [{ icon: { path: 'M 0,-1 0,1', strokeOpacity: 0.4, strokeWeight: 2, scale: 3 }, offset: '0', repeat: '12px' }]
        });
      }
    }
  }

  onCarTrackRepChange(repName: string): void {
    const rep = this.carTrackReps.find((r: any) => r.name === repName);
    if (rep) {
      this.carTrackForm.registrationNumber = rep.registration || '';
    } else {
      this.carTrackForm.registrationNumber = '';
    }
  }

  filterVenuesSuggestions(event: Event): void {
    const val = (event.target as HTMLInputElement).value?.toLowerCase() || '';
    if (!val) {
      this.filteredVenues = [...this.carTrackVenues];
    } else {
      this.filteredVenues = this.carTrackVenues.filter(v => v.toLowerCase().includes(val));
    }
  }

  isRepInList(repName: string): boolean {
    return this.carTrackReps.some((r: any) => r.name === repName);
  }

  private async initCarTrackLocationAutocomplete(): Promise<void> {
    try { await this.mapsLoader.load(); } catch { return; } // key fetched from the API, script injected once
    if (!this.carTrackLocationInputRef?.nativeElement) return;
    if (typeof google === 'undefined' || !google.maps?.places) return;
    this.carTrackLocationVerified = false;
    this.carTrackAutocomplete = new google.maps.places.Autocomplete(
      this.carTrackLocationInputRef.nativeElement,
      { types: ['establishment', 'geocode'], componentRestrictions: { country: 'za' } }
    );
    this.carTrackAutocomplete.addListener('place_changed', () => {
      this.ngZone.run(() => {
        const place = this.carTrackAutocomplete!.getPlace();
        if (place?.formatted_address) {
          this.carTrackForm.location = place.formatted_address;
          this.carTrackLocationVerified = true;
          // Try to auto-detect province from address components
          const provincePart = place.address_components?.find(
            (c: any) => c.types.includes('administrative_area_level_1')
          );
          if (provincePart?.long_name) {
            const provinces: Record<string, string> = {
              'Eastern Cape': 'Eastern Cape', 'Free State': 'Free State',
              'Gauteng': 'Gauteng', 'KwaZulu-Natal': 'KwaZulu-Natal',
              'Limpopo': 'Limpopo', 'Mpumalanga': 'Mpumalanga',
              'North West': 'North West', 'Northern Cape': 'Northern Cape',
              'Western Cape': 'Western Cape'
            };
            const match = Object.keys(provinces).find(p =>
              provincePart.long_name.toLowerCase().includes(p.toLowerCase())
            );
            if (match) this.carTrackForm.province = provinces[match];
          }
        } else if (place?.name) {
          this.carTrackForm.location = place.name;
          this.carTrackLocationVerified = true;
        }
      });
    });
  }

  getInitials(name: string): string {
    if (!name) return '?';
    const parts = name.trim().split(/\s+/);
    return parts.length >= 2
      ? (parts[0][0] + parts[parts.length - 1][0]).toUpperCase()
      : name.substring(0, 2).toUpperCase();
  }

  getTrainerName(session: HBA1CTrainingSession): string {
    if (session.trainer) {
      return `${session.trainer.firstName || ''} ${session.trainer.lastName || ''}`.trim();
    }
    return 'N/A';
  }

  // ── KPI Dialog Methods ──

  openKpiDialog(type: string): void {
    this.activeDialog = type;
    this.dialogLoading = false;

    // Load extra data for trainers dialog
    if (type === 'trainers' && !this.dialogTrainers.length) {
      this.dialogLoading = true;
      this.hba1cService.getTrainers()
        .pipe(takeUntil(this.destroy$))
        .subscribe({
          next: (data) => { this.dialogTrainers = data || []; this.dialogLoading = false; },
          error: () => { this.dialogLoading = false; }
        });
    }
  }

  closeDialog(): void {
    this.activeDialog = null;
  }

  getTotalSessions(): number {
    return (this.dashboard?.provinceStats || []).reduce((sum, p) => sum + p.sessions, 0);
  }

  getTotalParticipants(): number {
    return this.dashboard?.trainingStats?.totalParticipants || 0;
  }

  getAvgParticipants(): number {
    const total = this.dashboard?.trainingStats?.totalParticipants || 0;
    const sessions = this.dashboard?.trainingStats?.totalSessions || 1;
    return total / sessions;
  }

  getParticipantPercent(participants: number): number {
    const max = Math.max(...(this.dashboard?.provinceStats || []).map(p => p.participants), 1);
    return (participants / max) * 100;
  }

  getAvgSessionsPerTrainer(): number {
    const sessions = this.dashboard?.trainingStats?.totalSessions || 0;
    const trainers = this.dashboard?.nationalTotals?.totalTrainers || 1;
    return sessions / trainers;
  }

  // ── Delivery Request Methods ──

  showDeliveryPasswordPrompt(): void {
    this.deliveryPasswordInput = '';
    this.deliveryPasswordError = '';
    this.showDeliveryPasswordDialog = true;
  }

  verifyDeliveryPassword(): void {
    if (this.deliveryPasswordInput === this.DELIVERY_PASSWORD) {
      this.showDeliveryPasswordDialog = false;
      this.deliveryPasswordInput = '';
      this.deliveryPasswordError = '';
      this.openDeliveryDialog();
    } else {
      this.deliveryPasswordError = 'Incorrect password. Please try again.';
      this.deliveryPasswordInput = '';
    }
  }

  cancelDeliveryPassword(): void {
    this.showDeliveryPasswordDialog = false;
    this.deliveryPasswordInput = '';
    this.deliveryPasswordError = '';
  }

  openDeliveryDialog(): void {
    this.resetDeliveryForm();
    this.showDeliveryDialog = true;
    setTimeout(() => this.initAddressAutocomplete(), 150);
  }

  closeDeliveryDialog(): void {
    this.showDeliveryDialog = false;
    this.deliveryError = '';
    this.deliverySuccess = false;
    this.autocomplete = null;
  }

  resetDeliveryForm(): void {
    this.deliveryForm = {
      description: '',
      priority: 'Normal',
      quantity: 0,
      unitOfMeasure: 'BOXES',
      invoiceNumber: '',
      reference: '',
      deliveryAddress: '',
      notes: ''
    };
    this.deliveryError = '';
    this.deliverySuccess = false;
    this.deliverySuccessMsg = '';
    this.deliverySaving = false;
    this.addressVerified = false;
    setTimeout(() => this.initAddressAutocomplete(), 150);
  }

  isDeliveryFormValid(): boolean {
    return !!(this.deliveryForm.description.trim() && this.deliveryForm.quantity > 0);
  }

  submitDeliveryRequest(): void {
    if (!this.isDeliveryFormValid()) return;
    this.deliverySaving = true;
    this.deliveryError = '';

    const payload = {
      department: 'HBA1C',
      description: this.deliveryForm.description.trim(),
      quantity: this.deliveryForm.quantity,
      uom: this.deliveryForm.unitOfMeasure || 'BOXES',
      invoiceNumber: this.deliveryForm.invoiceNumber?.trim() || null,
      batchCode: this.deliveryForm.reference?.trim() || null,
      deliveryAddress: this.deliveryForm.deliveryAddress?.trim() || null,
      notes: this.deliveryForm.notes?.trim() || null,
      priority: this.deliveryForm.priority || 'Normal'
    };

    this.http.post<any>(`${environment.apiUrl}/condomproject/delivery-requests`, payload).subscribe({
      next: (res) => {
        this.deliverySaving = false;
        this.deliverySuccess = true;
        this.deliverySuccessMsg = `Delivery request ${res.referenceNumber || ''} submitted to logistics.`;
      },
      error: (err) => {
        this.deliverySaving = false;
        this.deliveryError = err.error?.error || err.error?.message || 'Failed to submit delivery request. Please try again.';
      }
    });
  }

  private async initAddressAutocomplete(): Promise<void> {
    try { await this.mapsLoader.load(); } catch { return; } // key fetched from the API, script injected once
    if (!this.deliveryAddressInputRef?.nativeElement) return;
    if (typeof google === 'undefined' || !google.maps?.places) return;
    this.autocomplete = new google.maps.places.Autocomplete(
      this.deliveryAddressInputRef.nativeElement,
      { types: ['address'], componentRestrictions: { country: 'za' } }
    );
    this.autocomplete.addListener('place_changed', () => {
      this.ngZone.run(() => {
        const place = this.autocomplete!.getPlace();
        if (place?.formatted_address) {
          this.deliveryForm.deliveryAddress = place.formatted_address;
          this.addressVerified = true;
        } else if (place?.name) {
          this.deliveryForm.deliveryAddress = place.name;
          this.addressVerified = true;
        }
      });
    });
  }

  // ── Stock Update Methods ──

  openStockUpdateDialog(): void {
    this.resetStockForm();
    this.showStockDialog = true;
    // If inventory not loaded yet, load it
    if (!this.inventoryItems.length) this.loadInventory();
  }

  closeStockDialog(): void {
    this.showStockDialog = false;
    this.stockError = '';
    this.stockSuccess = false;
    this.stockSaving = false;
  }

  resetStockForm(): void {
    this.stockForm = {
      itemId: 0, itemName: '', itemSku: '', currentStock: 0,
      reorderLevel: 0, adjustType: 'set', quantity: 0
    };
    this.stockError = '';
    this.stockSuccess = false;
    this.stockSuccessMsg = '';
    this.stockSaving = false;
  }

  onStockItemChange(): void {
    const item = this.inventoryItems.find(i => i.id === this.stockForm.itemId);
    if (item) {
      this.stockForm.itemName = item.name;
      this.stockForm.itemSku = item.sku;
      this.stockForm.currentStock = item.stockAvailable;
      this.stockForm.reorderLevel = item.reorderLevel;
      this.stockForm.quantity = item.stockAvailable;
    }
  }

  getNewStockValue(): number {
    const { adjustType, quantity, currentStock } = this.stockForm;
    if (adjustType === 'set') return quantity;
    if (adjustType === 'add') return currentStock + quantity;
    return Math.max(0, currentStock - quantity);
  }

  getStockDiff(): string {
    const diff = this.getNewStockValue() - this.stockForm.currentStock;
    if (diff === 0) return 'no change';
    return diff > 0 ? `+${diff}` : `${diff}`;
  }

  saveStockUpdate(): void {
    if (this.stockForm.itemId === 0) return;
    this.stockSaving = true;
    this.stockError = '';

    const newStock = this.getNewStockValue();
    const item = this.inventoryItems.find(i => i.id === this.stockForm.itemId);
    if (!item) { this.stockSaving = false; this.stockError = 'Item not found'; return; }

    const payload: any = {
      name: item.name,
      description: item.description,
      category: item.category,
      sku: item.sku,
      unitOfMeasure: item.unitOfMeasure,
      unitPrice: item.unitPrice,
      stockAvailable: newStock,
      reorderLevel: item.reorderLevel,
      supplier: item.supplier,
      batchNumber: item.batchNumber,
      expiryDate: item.expiryDate
    };

    this.hba1cService.updateInventoryItem(this.stockForm.itemId, payload)
      .pipe(takeUntil(this.destroy$))
      .subscribe({
        next: () => {
          this.stockSaving = false;
          this.stockSuccess = true;
          const diff = newStock - this.stockForm.currentStock;
          const diffStr = diff >= 0 ? `+${diff}` : `${diff}`;
          this.stockSuccessMsg = `${this.stockForm.itemName}: ${this.stockForm.currentStock} → ${newStock} (${diffStr})`;
          this.loadInventory();
        },
        error: (err) => {
          this.stockSaving = false;
          this.stockError = err.error?.message || 'Failed to update stock level';
        }
      });
  }

  // ── Equipment Methods ──

  toggleEquipment(equipmentType: string): void {
    this.expandedEquipment = this.expandedEquipment === equipmentType ? null : equipmentType;
  }

  getEquipTotalOrdered(eq: HBA1CEquipmentDistribution): number {
    if (eq.totalOrdered > 0) return eq.totalOrdered;
    return (eq.itemBreakdown || []).reduce((sum, item) => sum + item.quantity, 0);
  }

  getEquipRate(eq: HBA1CEquipmentDistribution): number {
    if (eq.deliveryRate > 0) return eq.deliveryRate;
    const ordered = this.getEquipTotalOrdered(eq);
    if (ordered === 0) return 0;
    return (eq.totalDelivered / ordered) * 100;
  }

  getItemBreakdownTotal(eq: HBA1CEquipmentDistribution, type: 'qty' | 'val'): number {
    return (eq.itemBreakdown || []).reduce(
      (sum, item) => sum + (type === 'qty' ? item.quantity : item.value), 0
    );
  }

  // ── CRUD Methods ──

  openCreateDialog(entity: 'training' | 'inventory' | 'sale' | 'creditNote' | 'carTrack'): void {
    this.editEntity = entity;
    this.editMode = 'create';
    this.editItemId = null;
    this.editError = '';
    this.editSuccess = false;
    this.carTrackLocationVerified = false;
    this.resetEditForms();
    if (entity === 'carTrack') {
      this.carTrackForm.visitDate = new Date().toISOString().substring(0, 10);
      // Load reps/venues if not loaded yet
      if (!this.carTrackReps.length) {
        const apiUrl = `${environment.apiUrl}/hba1c/car-track`;
        this.http.get<any>(`${apiUrl}/reps-and-venues`).pipe(takeUntil(this.destroy$)).subscribe({
          next: (data) => {
            this.carTrackReps = data.reps || [];
            this.carTrackVenues = data.venues || [];
            this.filteredVenues = [...this.carTrackVenues];
          },
          error: () => {}
        });
      }
    }
    this.showEditDialog = true;
    if (entity === 'carTrack') {
      setTimeout(() => this.initCarTrackLocationAutocomplete(), 200);
    }
  }

  openEditDialog(entity: 'training' | 'inventory' | 'sale' | 'creditNote' | 'carTrack', item: any): void {
    this.editEntity = entity;
    this.editMode = 'edit';
    this.editError = '';
    this.editSuccess = false;
    this.carTrackLocationVerified = false;

    if (entity === 'training') {
      this.editItemId = item.id;
      this.trainingForm = {
        trainingName: item.trainingName || '',
        trainingType: item.trainingType || '',
        startDate: item.startDate ? item.startDate.substring(0, 10) : '',
        provinceId: item.provinceId || 0,
        venue: item.venue || '',
        targetAudience: item.targetAudience || '',
        numberOfParticipants: item.numberOfParticipants || 0,
        status: item.status ?? 0
      };
    } else if (entity === 'inventory') {
      this.editItemId = item.id;
      this.inventoryForm = {
        name: item.name || '',
        description: item.description || '',
        category: item.category || 0,
        sku: item.sku || '',
        unitOfMeasure: item.unitOfMeasure || '',
        unitPrice: item.unitPrice || 0,
        stockAvailable: item.stockAvailable || 0,
        reorderLevel: item.reorderLevel || 0,
        supplier: item.supplier || '',
        batchNumber: item.batchNumber || '',
        expiryDate: item.expiryDate ? item.expiryDate.substring(0, 10) : ''
      };
    } else if (entity === 'sale') {
      this.editItemId = item.id;
      this.saleForm = {
        saleNumber: item.saleNumber || '',
        saleDate: item.saleDate ? item.saleDate.substring(0, 10) : '',
        customerName: item.customerName || '',
        customerPhone: item.customerPhone || '',
        total: item.total || 0,
        notes: item.notes || ''
      };
    } else if (entity === 'creditNote') {
      this.editItemId = item.id;
      this.creditNoteForm = {
        creditNoteNumber: item.creditNoteNumber || '',
        invoiceNumber: item.invoiceNumber || '',
        customerName: item.customerName || '',
        originalAmount: item.originalAmount || 0,
        creditAmount: item.creditAmount || 0,
        reason: item.reason || '',
        status: item.status || 'Pending',
        notes: item.notes || '',
        reverseStock: item.reverseStock || false,
        reverseSale: item.reverseSale || false
      };
    } else if (entity === 'carTrack') {
      this.editItemId = item.id;
      this.carTrackForm = {
        salesRepName: item.salesRepName || '',
        registrationNumber: item.registrationNumber || '',
        location: item.location || '',
        province: item.province || '',
        purpose: item.purpose || '',
        clientVisited: item.clientVisited || '',
        visitDate: item.visitDate ? item.visitDate.substring(0, 10) : '',
        status: item.status || 'Completed',
        timeArrived: item.timeArrived ? item.timeArrived.substring(0, 5) : '',
        timeDeparted: item.timeDeparted ? item.timeDeparted.substring(0, 5) : '',
        kilometerStart: item.kilometerStart,
        kilometerEnd: item.kilometerEnd,
        notes: item.notes || ''
      };
    }

    this.showEditDialog = true;
    if (entity === 'carTrack') {
      setTimeout(() => this.initCarTrackLocationAutocomplete(), 200);
    }
  }

  closeEditDialog(): void {
    this.showEditDialog = false;
    this.editError = '';
    this.editSuccess = false;
    this.editSaving = false;
  }

  openDeleteDialog(entity: 'training' | 'inventory' | 'sale' | 'creditNote' | 'carTrack', id: number, name: string): void {
    this.editEntity = entity;
    this.editItemId = id;
    this.deleteItemName = name;
    this.editError = '';
    this.editSaving = false;
    this.showDeleteDialog = true;
  }

  closeDeleteDialog(): void {
    this.showDeleteDialog = false;
    this.editError = '';
    this.editSaving = false;
  }

  private resetEditForms(): void {
    this.trainingForm = {
      trainingName: '', trainingType: '', startDate: '', provinceId: 0,
      venue: '', targetAudience: '', numberOfParticipants: 0, status: 0
    };
    this.inventoryForm = {
      name: '', description: '', category: 0, sku: '', unitOfMeasure: '',
      unitPrice: 0, stockAvailable: 0, reorderLevel: 0, supplier: '',
      batchNumber: '', expiryDate: ''
    };
    this.saleForm = {
      saleNumber: '', saleDate: '', customerName: '', customerPhone: '',
      total: 0, notes: ''
    };
    this.creditNoteForm = {
      creditNoteNumber: '', invoiceNumber: '', customerName: '',
      originalAmount: 0, creditAmount: 0, reason: '', status: 'Pending',
      notes: '', reverseStock: false, reverseSale: false
    };
    this.carTrackForm = {
      salesRepName: '', registrationNumber: '', location: '', province: '',
      purpose: '', clientVisited: '', visitDate: '', status: 'Completed',
      timeArrived: '', timeDeparted: '', kilometerStart: null,
      kilometerEnd: null, notes: ''
    };
  }

  saveEditForm(): void {
    this.editSaving = true;
    this.editError = '';

    if (this.editEntity === 'training') {
      const payload: any = { ...this.trainingForm };
      if (this.editMode === 'create') {
        this.hba1cService.createTraining(payload).pipe(takeUntil(this.destroy$)).subscribe({
          next: () => { this.editSaving = false; this.editSuccess = true; this.loadTraining(); },
          error: (err) => { this.editSaving = false; this.editError = err.error?.message || 'Failed to create training session'; }
        });
      } else {
        this.hba1cService.updateTraining(this.editItemId!, payload).pipe(takeUntil(this.destroy$)).subscribe({
          next: () => { this.editSaving = false; this.editSuccess = true; this.loadTraining(); },
          error: (err) => { this.editSaving = false; this.editError = err.error?.message || 'Failed to update training session'; }
        });
      }
    } else if (this.editEntity === 'inventory') {
      const payload: any = { ...this.inventoryForm };
      if (payload.expiryDate === '') payload.expiryDate = null;
      if (this.editMode === 'create') {
        this.hba1cService.createInventoryItem(payload).pipe(takeUntil(this.destroy$)).subscribe({
          next: () => { this.editSaving = false; this.editSuccess = true; this.loadInventory(); },
          error: (err) => { this.editSaving = false; this.editError = err.error?.message || 'Failed to create inventory item'; }
        });
      } else {
        this.hba1cService.updateInventoryItem(this.editItemId!, payload).pipe(takeUntil(this.destroy$)).subscribe({
          next: () => { this.editSaving = false; this.editSuccess = true; this.loadInventory(); },
          error: (err) => { this.editSaving = false; this.editError = err.error?.message || 'Failed to update inventory item'; }
        });
      }
    } else if (this.editEntity === 'sale') {
      const payload: any = { ...this.saleForm };
      if (this.editMode === 'create') {
        this.hba1cService.createSale(payload).pipe(takeUntil(this.destroy$)).subscribe({
          next: () => { this.editSaving = false; this.editSuccess = true; this.loadSales(); },
          error: (err) => { this.editSaving = false; this.editError = err.error?.message || 'Failed to create sale'; }
        });
      } else {
        this.hba1cService.updateSale(this.editItemId!, payload).pipe(takeUntil(this.destroy$)).subscribe({
          next: () => { this.editSaving = false; this.editSuccess = true; this.loadSales(); },
          error: (err) => { this.editSaving = false; this.editError = err.error?.message || 'Failed to update sale'; }
        });
      }
    } else if (this.editEntity === 'creditNote') {
      const payload: any = { ...this.creditNoteForm };
      if (this.editMode === 'create') {
        this.hba1cService.createCreditNote(payload).pipe(takeUntil(this.destroy$)).subscribe({
          next: () => { this.editSaving = false; this.editSuccess = true; this.loadCreditNotes(); },
          error: (err) => { this.editSaving = false; this.editError = err.error?.message || 'Failed to create credit note'; }
        });
      } else {
        this.hba1cService.updateCreditNote(this.editItemId!, payload).pipe(takeUntil(this.destroy$)).subscribe({
          next: () => { this.editSaving = false; this.editSuccess = true; this.loadCreditNotes(); },
          error: (err) => { this.editSaving = false; this.editError = err.error?.message || 'Failed to update credit note'; }
        });
      }
    } else if (this.editEntity === 'carTrack') {
      const apiUrl = `${environment.apiUrl}/hba1c/car-track`;
      const payload: any = { ...this.carTrackForm };
      if (this.editMode === 'create') {
        this.http.post(apiUrl, payload).pipe(takeUntil(this.destroy$)).subscribe({
          next: () => { this.editSaving = false; this.editSuccess = true; this.loadCarTrack(); },
          error: (err: any) => { this.editSaving = false; this.editError = err.error?.message || 'Failed to log visit'; }
        });
      } else {
        this.http.put(`${apiUrl}/${this.editItemId}`, payload).pipe(takeUntil(this.destroy$)).subscribe({
          next: () => { this.editSaving = false; this.editSuccess = true; this.loadCarTrack(); },
          error: (err: any) => { this.editSaving = false; this.editError = err.error?.message || 'Failed to update visit'; }
        });
      }
    }
  }

  confirmDelete(): void {
    if (!this.editItemId) return;
    this.editSaving = true;
    this.editError = '';

    let obs;
    if (this.editEntity === 'training') {
      obs = this.hba1cService.deleteTraining(this.editItemId);
    } else if (this.editEntity === 'inventory') {
      obs = this.hba1cService.deleteInventoryItem(this.editItemId);
    } else if (this.editEntity === 'sale') {
      obs = this.hba1cService.deleteSale(this.editItemId);
    } else if (this.editEntity === 'carTrack') {
      obs = this.http.delete(`${environment.apiUrl}/hba1c/car-track/${this.editItemId}`);
    } else {
      obs = this.hba1cService.deleteCreditNote(this.editItemId);
    }

    obs.pipe(takeUntil(this.destroy$)).subscribe({
      next: () => {
        this.editSaving = false;
        this.closeDeleteDialog();
        if (this.editEntity === 'training') this.loadTraining();
        else if (this.editEntity === 'inventory') this.loadInventory();
        else if (this.editEntity === 'sale') this.loadSales();
        else if (this.editEntity === 'carTrack') this.loadCarTrack();
        else this.loadCreditNotes();
      },
      error: (err) => {
        this.editSaving = false;
        this.editError = err.error?.message || 'Failed to delete record';
      }
    });
  }
}

/** localStorage copy of the last dashboard that loaded. */
const HBA1CDashboardCache = {
  key: 'hba1c.dashboard.last',
  read(): { at: number; data: any } | null {
    try { const v = localStorage.getItem(this.key); return v ? JSON.parse(v) : null; } catch { return null; }
  },
  write(data: any): void {
    try { localStorage.setItem(this.key, JSON.stringify({ at: Date.now(), data })); } catch { /* storage full: skip */ }
  },
  at(): Date | null { const c = this.read(); return c ? new Date(c.at) : null; }
};
