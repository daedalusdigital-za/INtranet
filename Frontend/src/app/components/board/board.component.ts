import { Component, OnInit, OnDestroy } from '@angular/core';
import { CommonModule } from '@angular/common';
import { FormsModule } from '@angular/forms';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { MatCardModule } from '@angular/material/card';
import { MatButtonModule } from '@angular/material/button';
import { MatIconModule } from '@angular/material/icon';
import { MatDialogModule, MatDialog } from '@angular/material/dialog';
import { MatProgressBarModule } from '@angular/material/progress-bar';
import { MatCheckboxModule } from '@angular/material/checkbox';
import { MatMenuModule } from '@angular/material/menu';
import { MatInputModule } from '@angular/material/input';
import { MatFormFieldModule } from '@angular/material/form-field';
import { DragDropModule, CdkDragDrop, moveItemInArray, transferArrayItem } from '@angular/cdk/drag-drop';
import { ApiService } from '../../services/api.service';
import { SignalRService } from '../../services/signalr.service';
import { AuthService } from '../../services/auth.service';
import { Board, List, Card, BoardChecklistItem, BoardMember } from '../../models/models';
import { Subscription } from 'rxjs';
import { NavbarComponent } from '../shared/navbar/navbar.component';
import { MatDividerModule } from '@angular/material/divider';
import { MatTooltipModule } from '@angular/material/tooltip';
import { ConfirmService } from '../../ui/confirm.service';
import { ToastService } from '../../ui/toast.service';
import { StatusChipComponent } from '../../ui/status-chip/status-chip.component';
import { EmptyStateComponent } from '../../ui/empty-state/empty-state.component';
import { SkeletonRowsComponent } from '../../ui/skeleton-rows/skeleton-rows.component';
import { AvatarComponent } from '../../ui/avatar/avatar.component';

@Component({
  selector: 'app-board',
  standalone: true,
  imports: [
    CommonModule,
    FormsModule,
    RouterLink,
    MatCardModule,
    MatButtonModule,
    MatIconModule,
    MatDialogModule,
    MatProgressBarModule,
    MatCheckboxModule,
    MatMenuModule,
    MatInputModule,
    MatFormFieldModule,
    MatDividerModule,
    MatTooltipModule,
    DragDropModule,
    NavbarComponent,
    StatusChipComponent,
    EmptyStateComponent,
    SkeletonRowsComponent,
    AvatarComponent
  ],
  template: `
    <app-navbar></app-navbar>

    <div class="board-container">
      @if (board) {
        <div class="board-header">
          <div class="board-header-top">
            <div class="board-info">
              <nav class="board-crumbs" aria-label="Breadcrumb">
                <span>Workspace</span>
                <mat-icon aria-hidden="true">chevron_right</mat-icon>
                <a routerLink="/departments">Project boards</a>
              </nav>
              <h2>{{ board.title }}</h2>
              <p class="board-description">{{ board.description }}</p>
              <div class="board-meta">
                <span class="department-badge">
                  <mat-icon>business</mat-icon>
                  {{ board.departmentName }}
                </span>
                <span class="creator-badge">
                  <mat-icon>person</mat-icon>
                  Created by: {{ board.createdByName || 'Unknown' }}
                </span>
              </div>
            </div>
            
            <!-- Board Actions Menu -->
            <div class="board-actions">
              @if (canManage) {
                <button aria-label="Board Options" mat-icon-button [matMenuTriggerFor]="boardActionsMenu" class="board-menu-btn" matTooltip="Board Options">
                  <mat-icon>more_vert</mat-icon>
                </button>
                <mat-menu #boardActionsMenu="matMenu">
                  <!-- Edit Board / View Reports hidden until implemented -->
                  <button mat-menu-item (click)="editBoard()" style="display:none">
                    <mat-icon>edit</mat-icon>
                    <span>Edit Board</span>
                  </button>
                  <button mat-menu-item (click)="toggleInviteMember()">
                    <mat-icon>person_add</mat-icon>
                    <span>Manage Team</span>
                  </button>
                  <button mat-menu-item (click)="viewReports()" style="display:none">
                    <mat-icon>assessment</mat-icon>
                    <span>View Reports</span>
                  </button>
                  <mat-divider></mat-divider>
                  <button mat-menu-item class="delete-action" (click)="confirmDeleteBoard()">
                    <mat-icon color="warn">delete</mat-icon>
                    <span style="color: var(--color-danger);">Delete Board</span>
                  </button>
                </mat-menu>
              }
            </div>

            <div class="board-status-section">
              <app-status-chip [status]="board.status"></app-status-chip>
              @if (canManage) {
                <button aria-label="Change status" matTooltip="Change status" mat-icon-button [matMenuTriggerFor]="statusMenu" class="status-menu-btn">
                  <mat-icon>edit</mat-icon>
                </button>
                <mat-menu #statusMenu="matMenu">
                  <button mat-menu-item (click)="updateStatus('Planning')">
                    <mat-icon>schedule</mat-icon>
                    <span>Planning</span>
                  </button>
                  <button mat-menu-item (click)="updateStatus('In Progress')">
                    <mat-icon>trending_up</mat-icon>
                    <span>In Progress</span>
                  </button>
                  <button mat-menu-item (click)="updateStatus('Completed')">
                    <mat-icon>check_circle</mat-icon>
                    <span>Completed</span>
                  </button>
                  <button mat-menu-item (click)="updateStatus('On Hold')">
                    <mat-icon>pause_circle</mat-icon>
                    <span>On Hold</span>
                  </button>
                </mat-menu>
              }
            </div>
          </div>

          <!-- Progress Bar -->
          <div class="progress-section">
            <div class="progress-header">
              <span class="progress-label">Progress</span>
              <span class="progress-value">{{ board.progress }}%</span>
            </div>
            <mat-progress-bar mode="determinate" [value]="board.progress" class="board-progress"></mat-progress-bar>
            <span class="progress-detail">{{ board.completedChecklistItems }} of {{ board.totalChecklistItems }} tasks completed</span>
          </div>

          <!-- Checklist Section -->
          <div class="checklist-section">
            <div class="checklist-header">
              <h3><mat-icon>checklist</mat-icon> Board Checklist</h3>
              @if (canManage) {
                <button mat-stroked-button (click)="toggleAddChecklist()">
                  <mat-icon>add</mat-icon> Add Task
                </button>
              }
            </div>

            @if (showAddChecklist && canManage) {
              <div class="add-checklist-form">
                <mat-form-field appearance="outline" class="checklist-input">
                  <mat-label>New task</mat-label>
                  <input matInput [(ngModel)]="newChecklistTitle" placeholder="Enter task title" (keyup.enter)="addChecklistItem()">
                </mat-form-field>
                <button mat-raised-button color="primary" (click)="addChecklistItem()" [disabled]="!newChecklistTitle.trim()">
                  Add
                </button>
                <button mat-button (click)="toggleAddChecklist()">Cancel</button>
              </div>
            }

            <div class="checklist-items">
              @if (board.checklistItems.length === 0) {
                <app-empty-state [compact]="true" icon="checklist" title="No tasks on this board yet"
                  message="Tasks you add here drive the board's progress.">
                  @if (canManage && !showAddChecklist) {
                    <button mat-stroked-button (click)="toggleAddChecklist()"><mat-icon>add</mat-icon> Add Task</button>
                  }
                </app-empty-state>
              } @else {
                <!-- Outstanding Items -->
                @if (getOutstandingItems().length > 0) {
                  <div class="checklist-group">
                    <div class="checklist-group-header" (click)="checklistOutstandingCollapsed = !checklistOutstandingCollapsed">
                      <mat-icon class="fold-icon" [class.collapsed]="checklistOutstandingCollapsed">expand_more</mat-icon>
                      <span class="group-title outstanding-title">Outstanding</span>
                      <span class="group-count outstanding-count">{{ getOutstandingItems().length }}</span>
                    </div>
                    @if (!checklistOutstandingCollapsed) {
                      <div class="checklist-group-items">
                        @for (item of getOutstandingItems(); track item.checklistItemId) {
                          <div class="checklist-item">
                            <mat-checkbox 
                              [checked]="item.isCompleted" 
                              (change)="toggleChecklistItem(item)"
                              [disabled]="!canManage">
                              <span>{{ item.title }}</span>
                            </mat-checkbox>
                            @if (canManage) {
                              <button aria-label="Delete task" mat-icon-button class="delete-checklist-btn" (click)="deleteChecklistItem(item)">
                                <mat-icon>close</mat-icon>
                              </button>
                            }
                          </div>
                        }
                      </div>
                    }
                  </div>
                }

                <!-- Completed Items -->
                @if (getCompletedItems().length > 0) {
                  <div class="checklist-group">
                    <div class="checklist-group-header" (click)="checklistCompletedCollapsed = !checklistCompletedCollapsed">
                      <mat-icon class="fold-icon" [class.collapsed]="checklistCompletedCollapsed">expand_more</mat-icon>
                      <span class="group-title completed-title">Completed</span>
                      <span class="group-count completed-count">{{ getCompletedItems().length }}</span>
                    </div>
                    @if (!checklistCompletedCollapsed) {
                      <div class="checklist-group-items">
                        @for (item of getCompletedItems(); track item.checklistItemId) {
                          <div class="checklist-item completed">
                            <mat-checkbox 
                              [checked]="item.isCompleted" 
                              (change)="toggleChecklistItem(item)"
                              [disabled]="!canManage">
                              <span class="checked-text">{{ item.title }}</span>
                            </mat-checkbox>
                            @if (item.completedByName) {
                              <span class="completed-by">{{ item.completedByName }}</span>
                            }
                            @if (canManage) {
                              <button aria-label="Delete task" mat-icon-button class="delete-checklist-btn" (click)="deleteChecklistItem(item)">
                                <mat-icon>close</mat-icon>
                              </button>
                            }
                          </div>
                        }
                      </div>
                    }
                  </div>
                }
              }
            </div>
          </div>

          <!-- Board Members Section -->
          <div class="members-section">
            <div class="members-header">
              <h3><mat-icon>group</mat-icon> Board Members</h3>
              @if (canManage) {
                <button mat-stroked-button (click)="toggleInviteMember()">
                  <mat-icon>person_add</mat-icon> Invite Member
                </button>
              }
            </div>

            @if (showInviteMember && canManage) {
              <div class="invite-member-form">
                <mat-form-field appearance="outline" class="member-select">
                  <mat-label>Select user to invite</mat-label>
                  <select matNativeControl [(ngModel)]="selectedUserToInvite">
                    <option value="">Choose a user</option>
                    @for (user of availableUsers; track user.userId) {
                      <option [value]="user.userId">{{ user.displayName }} ({{ user.email }})</option>
                    }
                  </select>
                </mat-form-field>
                <button mat-raised-button color="primary" (click)="inviteMember()" [disabled]="!selectedUserToInvite">
                  Invite
                </button>
                <button mat-button (click)="toggleInviteMember()">Cancel</button>
              </div>
            }

            <div class="members-list">
              @for (member of board.members; track member.boardMemberId) {
                <div class="member-item">
                  <app-avatar class="member-avatar" [name]="member.userName" [photo]="member.profilePictureUrl || null" size="32"></app-avatar>
                  <div class="member-info">
                    <span class="member-name">{{ member.userName }}</span>
                    <span class="member-role" [class]="'role-' + member.role.toLowerCase()">{{ member.role }}</span>
                  </div>
                  @if (canManage && member.role !== 'Owner') {
                    <button aria-label="Remove member" mat-icon-button class="remove-member-btn" (click)="removeMember(member)">
                      <mat-icon>close</mat-icon>
                    </button>
                  }
                </div>
              }
              @if (!board.members || board.members.length === 0) {
                <app-empty-state class="no-members" [compact]="true" icon="group" title="No members yet"
                  message="Invite people so they can see and work on this board.">
                  @if (canManage && !showInviteMember) {
                    <button mat-stroked-button (click)="toggleInviteMember()"><mat-icon>person_add</mat-icon> Invite Member</button>
                  }
                </app-empty-state>
              }
            </div>
          </div>
        </div>

        <div class="lists-container" cdkDropListGroup>
          @for (list of board.lists; track list.listId; let li = $index) {
            <div class="list-column" [style.--col]="listColour(li)">
              <div class="list-header">
                <h3>{{ list.title }}</h3>
                <span class="card-count">{{ list.cards.length }}</span>
              </div>

              <div
                class="cards-container"
                cdkDropList
                [cdkDropListData]="list.cards"
                [id]="'list-' + list.listId"
                (cdkDropListDropped)="onCardDrop($event)">

                @for (card of list.cards; track card.cardId) {
                  <mat-card class="card" cdkDrag>
                    <mat-card-header>
                      <mat-card-title>{{ card.title }}</mat-card-title>
                    </mat-card-header>
                    <mat-card-content>
                      @if (card.description) {
                        <p class="card-description">{{ card.description }}</p>
                      }
                      @if (card.createdByName) {
                        <div class="card-meta created-by">
                          <mat-icon>edit</mat-icon>
                          <span>Created by: {{ card.createdByName }}</span>
                        </div>
                      }
                      @if (card.assignedToName || card.dueDate) {
                        <div class="card-people-row">
                          @if (card.assignedToName) {
                            <span class="card-assignee" [matTooltip]="'Assigned to ' + card.assignedToName">
                              <app-avatar [name]="card.assignedToName" size="24"></app-avatar>
                              <span>{{ card.assignedToName }}</span>
                            </span>
                          }
                          @if (card.dueDate) {
                            <span class="due-chip" [class]="'due-chip due-' + dueState(card.dueDate)"
                                  [matTooltip]="dueState(card.dueDate) === 'overdue' ? 'Overdue' : dueState(card.dueDate) === 'soon' ? 'Due soon' : 'Due date'">
                              <mat-icon>{{ dueState(card.dueDate) === 'overdue' ? 'error' : 'event' }}</mat-icon>
                              {{ card.dueDate | date:'d MMM' }}
                            </span>
                          }
                        </div>
                      }
                      <div class="card-footer">
                        @if (card.commentCount > 0) {
                          <div class="card-badge">
                            <mat-icon>comment</mat-icon>
                            <span>{{ card.commentCount }}</span>
                          </div>
                        }
                        @if (card.attachmentCount > 0) {
                          <div class="card-badge">
                            <mat-icon>attach_file</mat-icon>
                            <span>{{ card.attachmentCount }}</span>
                          </div>
                        }
                      </div>
                    </mat-card-content>
                  </mat-card>
                }
              </div>

              <button mat-stroked-button class="add-card-btn" (click)="addCard(list.listId)">
                <mat-icon>add</mat-icon> Add Card
              </button>
            </div>
          }
        </div>
      } @else {
        <div class="board-loading">
          <app-skeleton-rows [rows]="6" [avatar]="false"></app-skeleton-rows>
        </div>
      }
    </div>
  `,
  styles: [`
    .board-container {
      padding: var(--space-5) var(--space-6) var(--space-8);
      min-height: calc(100vh - 64px);
      background: var(--color-canvas);
    }

    .board-header {
      margin-bottom: 24px;
      background: var(--color-surface);
      border: 1px solid var(--color-line);
      padding: 20px;
      border-radius: var(--radius-lg);
      box-shadow: var(--shadow-sm);
    }

    .board-loading {
      background: var(--color-surface);
      border: 1px solid var(--color-line);
      border-radius: var(--radius-lg);
      overflow: hidden;
    }

    .board-header-top {
      display: flex;
      justify-content: space-between;
      align-items: flex-start;
      margin-bottom: 16px;
      overflow: hidden;
    }

    .board-info {
      flex: 1;
      min-width: 0;
    }

    .board-info h2 {
      margin: 0 0 8px 0;
      color: var(--color-text);
      font-weight: 600;
    }

    .board-description {
      margin: 0 0 12px 0;
      color: var(--color-text-2);
      word-wrap: break-word;
      overflow-wrap: break-word;
      white-space: normal;
    }

    .board-meta {
      display: flex;
      gap: 16px;
      flex-wrap: wrap;
    }

    .department-badge, .creator-badge {
      display: flex;
      align-items: center;
      gap: 6px;
      font-size: var(--text-md);
      color: var(--color-text-2);
      background: var(--color-surface-2);
      padding: 6px 12px;
      border-radius: 20px;
    }

    .department-badge mat-icon, .creator-badge mat-icon {
      font-size: var(--text-xl);
      width: 18px;
      height: 18px;
      color: var(--color-primary);
    }

    .board-status-section {
      display: flex;
      align-items: center;
      gap: 8px;
    }

    .status-menu-btn {
      color: var(--color-primary);
    }

    .progress-section {
      margin: 16px 0;
      padding: 16px;
      background: var(--color-canvas);
      border-radius: var(--radius-control);
    }

    .progress-header {
      display: flex;
      justify-content: space-between;
      margin-bottom: 8px;
    }

    .progress-label {
      font-weight: 600;
      color: var(--color-text);
    }

    .progress-value {
      font-weight: 700;
      color: var(--color-primary);
    }

    .board-progress {
      height: 10px;
      border-radius: 5px;
    }

    .progress-detail {
      font-size: var(--text-xs);
      color: var(--color-text-2);
      margin-top: 4px;
      display: block;
    }

    .checklist-section {
      margin-top: 16px;
      padding: 16px;
      background: var(--color-canvas);
      border-radius: 8px;
    }

    .checklist-header {
      display: flex;
      justify-content: space-between;
      align-items: center;
      margin-bottom: 12px;
    }

    .checklist-header h3 {
      display: flex;
      align-items: center;
      gap: 8px;
      margin: 0;
      font-size: var(--text-lg);
      color: var(--color-text);
    }

    .checklist-header h3 mat-icon {
      color: var(--color-primary);
    }

    .add-checklist-form {
      display: flex;
      gap: 8px;
      align-items: center;
      margin-bottom: 12px;
    }

    .checklist-input {
      flex: 1;
    }

    .checklist-items {
      display: flex;
      flex-direction: column;
      gap: 8px;
    }

    .checklist-item {
      display: flex;
      align-items: center;
      padding: 8px 12px;
      background: var(--color-surface);
      border-radius: 6px;
      transition: all 0.2s;
    }

    .checklist-item:hover {
      box-shadow: var(--shadow-sm);
    }

    .checklist-item.completed {
      background: var(--color-ok-soft);
    }

    .checked-text {
      text-decoration: line-through;
      color: var(--color-text-3);
    }

    .completed-by {
      font-size: var(--text-xs);
      color: var(--color-ok);
      margin-left: auto;
      margin-right: 8px;
    }

    .delete-checklist-btn {
      color: var(--color-danger);
      transform: scale(0.8);
    }

    .checklist-group {
      margin-bottom: 8px;
      border: 1px solid var(--color-line);
      border-radius: 8px;
      overflow: hidden;
    }

    .checklist-group-header {
      display: flex;
      align-items: center;
      gap: 8px;
      padding: 10px 14px;
      background: var(--color-surface);
      cursor: pointer;
      user-select: none;
      transition: background 0.2s;
    }

    .checklist-group-header:hover {
      background: var(--color-surface-2);
    }

    .fold-icon {
      transition: transform 0.25s ease;
      color: var(--color-text-2);
      font-size: var(--text-2xl);
    }

    .fold-icon.collapsed {
      transform: rotate(-90deg);
    }

    .group-title {
      font-weight: 600;
      font-size: var(--text-md);
    }

    .outstanding-title {
      color: var(--color-warn);
    }

    .completed-title {
      color: var(--color-ok);
    }

    .group-count {
      font-size: var(--text-xs);
      font-weight: 600;
      padding: 2px 10px;
      border-radius: 12px;
      margin-left: auto;
    }

    .outstanding-count {
      background: var(--color-warn-soft);
      color: var(--color-warn);
    }

    .completed-count {
      background: var(--color-ok-soft);
      color: var(--color-ok);
    }

    .checklist-group-items {
      border-top: 1px solid var(--color-line);
      padding: 4px 0;
    }

    /* Members Section Styles */
    .members-section {
      margin-top: 16px;
      padding: 16px;
      background: var(--color-canvas);
      border-radius: 8px;
    }

    .members-header {
      display: flex;
      justify-content: space-between;
      align-items: center;
      margin-bottom: 12px;
    }

    .members-header h3 {
      display: flex;
      align-items: center;
      gap: 8px;
      margin: 0;
      font-size: var(--text-lg);
      color: var(--color-text);
    }

    .members-header h3 mat-icon {
      color: var(--color-primary);
    }

    .invite-member-form {
      display: flex;
      gap: 8px;
      align-items: center;
      margin-bottom: 12px;
    }

    .member-select {
      flex: 1;
    }

    .members-list {
      display: flex;
      flex-wrap: wrap;
      gap: 12px;
    }

    .member-item {
      display: flex;
      align-items: center;
      gap: 8px;
      padding: 8px 12px;
      background: var(--color-surface);
      border: 1px solid var(--color-line);
      border-radius: 24px;
      transition: all 0.2s;
    }

    .member-item:hover {
      box-shadow: var(--shadow-sm);
    }

    .member-avatar {
      flex-shrink: 0;
    }

    .board-crumbs {
      display: flex;
      align-items: center;
      gap: 4px;
      margin-bottom: 4px;
      font-size: var(--text-xs);
      font-weight: 600;
      color: var(--color-text-3);
    }

    .board-crumbs mat-icon {
      font-size: var(--text-lg);
      width: 16px;
      height: 16px;
    }

    .board-crumbs a {
      color: inherit;
      text-decoration: none;
    }

    .board-crumbs a:hover {
      color: var(--accent);
      text-decoration: underline;
    }

    .member-info {
      display: flex;
      flex-direction: column;
    }

    .member-name {
      font-weight: 500;
      font-size: var(--text-md);
      color: var(--color-text);
    }

    .member-role {
      font-size: var(--text-xs);
      padding: 2px 8px;
      border-radius: 10px;
    }

    .role-owner {
      background: var(--color-cat-amber-soft);
      color: var(--color-cat-amber);
    }

    .role-admin {
      background: var(--color-primary-soft);
      color: var(--color-primary);
    }

    .role-member {
      background: var(--color-surface-2);
      color: var(--color-text-2);
    }

    .remove-member-btn {
      color: var(--color-danger);
      transform: scale(0.7);
    }

    .no-members {
      width: 100%;
    }

    /* Card Created By Styling */
    .card-meta.created-by {
      background: var(--color-primary-soft);
      padding: 4px 8px;
      border-radius: 4px;
      margin-bottom: 4px;
    }

    .card-meta.created-by mat-icon {
      color: var(--color-primary);
    }

    .lists-container {
      display: flex;
      gap: 20px;
      overflow-x: auto;
      padding-bottom: 16px;
    }

    .list-column {
      flex: 0 0 320px;
      background: var(--color-surface);
      border: 1px solid var(--color-line);
      border-radius: var(--radius-lg);
      padding: 16px;
      max-height: calc(100vh - 200px);
      display: flex;
      flex-direction: column;
      box-shadow: var(--shadow-sm);
      transition: transform 0.2s;
    }

    .list-column:hover {
      transform: translateY(-4px);
      box-shadow: var(--shadow-md);
    }

    .list-header {
      display: flex;
      justify-content: space-between;
      align-items: center;
      margin: -16px -16px 16px;
      padding: 14px 16px 12px;
      border-top: 4px solid var(--col, var(--accent));
      border-bottom: 1px solid var(--color-line);
      background: color-mix(in srgb, var(--col, var(--accent)) 8%, transparent);
      border-radius: var(--radius-lg) var(--radius-lg) 0 0;
    }

    .list-header h3 {
      margin: 0;
      font-size: var(--text-xl);
      font-weight: 700;
      color: var(--color-text);
      text-transform: uppercase;
      letter-spacing: 0.5px;
    }

    .card-count {
      background: color-mix(in srgb, var(--col, var(--accent)) 16%, transparent);
      color: var(--col, var(--accent));
      padding: 4px 12px;
      border-radius: 20px;
      font-size: var(--text-xs);
      font-weight: 600;
    }

    .cards-container {
      flex: 1;
      overflow-y: auto;
      min-height: 100px;
      padding: 4px;
    }

    /* Cover strip in the list colour along the top of each card */
    .card {
      position: relative;
      margin-bottom: 12px;
      padding-top: 6px;
      cursor: pointer;
      transition: transform var(--fast) var(--ease), box-shadow var(--fast) var(--ease);
      background: var(--color-surface);
      box-shadow: var(--shadow-card);
      overflow: hidden;
    }

    .card::before {
      content: '';
      position: absolute;
      top: 0;
      left: 0;
      right: 0;
      height: 6px;
      background: linear-gradient(90deg, var(--col, var(--accent)), color-mix(in srgb, var(--col, var(--accent)) 55%, transparent));
    }

    .card-people-row {
      display: flex;
      align-items: center;
      justify-content: space-between;
      gap: 8px;
      flex-wrap: wrap;
      margin: 8px 0 4px;
    }

    .card-assignee {
      display: inline-flex;
      align-items: center;
      gap: 6px;
      min-width: 0;
      font-size: var(--text-xs);
      font-weight: 600;
      color: var(--color-text-2);
    }

    .card-assignee > span {
      overflow: hidden;
      text-overflow: ellipsis;
      white-space: nowrap;
    }

    .due-chip {
      display: inline-flex;
      align-items: center;
      gap: 4px;
      padding: 3px 8px;
      border-radius: 999px;
      font-size: var(--text-xs);
      font-weight: 600;
      background: var(--color-surface-2);
      color: var(--color-text-2);
      white-space: nowrap;
    }

    .due-chip mat-icon {
      font-size: 14px;
      width: 14px;
      height: 14px;
    }

    .due-chip.due-soon {
      background: var(--color-warn-soft);
      color: var(--color-warn);
    }

    .due-chip.due-overdue {
      background: var(--color-danger-soft);
      color: var(--color-danger);
    }

    .card :deep(.mat-mdc-card-header) {
      overflow: hidden;
    }

    .card :deep(.mat-mdc-card-title) {
      font-size: var(--text-md);
      white-space: normal;
      word-wrap: break-word;
      overflow-wrap: break-word;
      overflow: hidden;
    }

    .card :deep(.mdc-card__content),
    .card :deep(mat-card-content) {
      overflow: hidden;
    }

    .card:hover {
      transform: translateY(-2px);
      box-shadow: var(--shadow-hover);
    }

    .card.cdk-drag-animating {
      transition: transform 250ms cubic-bezier(0, 0, 0.2, 1);
    }

    .cdk-drag-placeholder {
      opacity: 0.4;
      border: 2px dashed var(--color-primary);
      background: var(--color-primary-soft);
    }

    .card-description {
      font-size: var(--text-sm);
      color: var(--color-text-2);
      margin: 8px 0;
      display: -webkit-box;
      -webkit-line-clamp: 3;
      -webkit-box-orient: vertical;
      overflow: hidden;
      text-overflow: ellipsis;
      word-wrap: break-word;
      overflow-wrap: break-word;
      line-height: 1.4;
    }

    .card-meta {
      display: flex;
      align-items: center;
      gap: 4px;
      font-size: var(--text-xs);
      color: var(--color-text-2);
      margin: 4px 0;
      font-weight: 500;
    }

    .card-meta mat-icon {
      font-size: var(--text-lg);
      width: 16px;
      height: 16px;
      color: var(--color-primary);
    }

    .card-footer {
      display: flex;
      gap: 12px;
      margin-top: 12px;
      padding-top: 8px;
      border-top: 1px solid var(--color-line);
    }

    .card-badge {
      display: flex;
      align-items: center;
      gap: 4px;
      font-size: var(--text-xs);
      color: var(--color-text-2);
      background: var(--color-surface-2);
      padding: 4px 8px;
      border-radius: 12px;
    }

    .card-badge mat-icon {
      font-size: var(--text-md);
      width: 14px;
      height: 14px;
      color: var(--color-primary);
    }

    .add-card-btn {
      width: 100%;
      margin-top: 8px;
      font-weight: 600;
    }

    /* Board Actions Menu */
    .board-actions {
      margin-left: auto;
      margin-right: 16px;
    }

    .board-menu-btn {
      background: var(--color-surface-2);
    }
  `]
})
export class BoardComponent implements OnInit, OnDestroy {
  /** Column header strip / card cover colours, cycled by list position. */
  private static readonly listPalette = ['var(--accent)', 'var(--color-cat-teal)', 'var(--color-cat-amber)',
    'var(--color-cat-pink)', 'var(--color-cat-purple)', 'var(--acc-stock)', 'var(--acc-logistics)'];

  listColour(index: number): string {
    return BoardComponent.listPalette[index % BoardComponent.listPalette.length];
  }

  /** 'overdue' before today, 'soon' within the next 3 days, else 'ok'. */
  dueState(due: Date | string | null | undefined): 'overdue' | 'soon' | 'ok' {
    if (!due) return 'ok';
    const d = new Date(due);
    if (isNaN(d.getTime())) return 'ok';
    const today = new Date();
    today.setHours(0, 0, 0, 0);
    d.setHours(0, 0, 0, 0);
    const days = Math.round((d.getTime() - today.getTime()) / 86400000);
    if (days < 0) return 'overdue';
    if (days <= 3) return 'soon';
    return 'ok';
  }

  board?: Board;
  boardId: number = 0;
  currentUser: any;
  isCreator: boolean = false;
  canManage: boolean = false; // Creator, Admin, or Super Admin can manage
  showAddChecklist: boolean = false;
  newChecklistTitle: string = '';
  checklistOutstandingCollapsed: boolean = false;
  checklistCompletedCollapsed: boolean = true;
  showInviteMember: boolean = false;
  selectedUserToInvite: string = '';
  availableUsers: any[] = [];
  private subscriptions: Subscription[] = [];

  constructor(
    private route: ActivatedRoute,
    private router: Router,
    private apiService: ApiService,
    private signalRService: SignalRService,
    private authService: AuthService,
    private dialog: MatDialog,
    private readonly confirmDialog: ConfirmService,
    private readonly toast: ToastService
  ) {
    this.currentUser = this.authService.currentUserValue;
  }

  ngOnInit(): void {
    this.boardId = Number(this.route.snapshot.paramMap.get('id'));
    this.loadBoard();
    this.setupSignalR();
  }

  ngOnDestroy(): void {
    this.subscriptions.forEach(sub => sub.unsubscribe());
    if (this.board) {
      this.signalRService.leaveBoard(this.board.boardId.toString());
    }
  }

  loadBoard(): void {
    this.apiService.getBoard(this.boardId).subscribe({
      next: (board) => {
        if (board) {
          this.board = board;
          // Initialize arrays if undefined
          if (!this.board.checklistItems) {
            this.board.checklistItems = [];
          }
          if (!this.board.lists) {
            this.board.lists = [];
          }
          if (!this.board.members) {
            this.board.members = [];
          }
          // Check if current user is the creator
          this.isCreator = this.currentUser?.userId === board.createdByUserId;
          
          // Can manage: Creator, Admin, Super Admin, or board member with Admin role
          const userRole = this.currentUser?.role;
          const isAdminRole = userRole === 'Admin' || userRole === 'Super Admin';
          const isBoardAdmin = this.board.members?.some(m => 
            m.userId === this.currentUser?.userId && (m.role === 'Owner' || m.role === 'Admin')
          );
          this.canManage = this.isCreator || isAdminRole || isBoardAdmin;

          // Load available users for invites
          this.loadAvailableUsers();

          // Join SignalR board
          const token = this.authService.getToken();
          if (token) {
            this.signalRService.startConnection(token).then(() => {
              if (this.board) {
                this.signalRService.joinBoard(this.board.boardId.toString());
              }
            });
          }
        } else {
          // Board not found, redirect to 404
          this.router.navigate(['/404']);
        }
      },
      error: (error) => {
        console.error('Error loading board:', error);
        // Redirect to 404 on error
        this.router.navigate(['/404']);
      }
    });
  }

  updateStatus(status: string): void {
    if (!this.board) return;
    this.apiService.updateBoardStatus(this.board.boardId, { status }).subscribe({
      next: () => {
        if (this.board) {
          this.board.status = status;
        }
      },
      error: (error) => console.error('Error updating status:', error)
    });
  }

  toggleAddChecklist(): void {
    this.showAddChecklist = !this.showAddChecklist;
    if (!this.showAddChecklist) {
      this.newChecklistTitle = '';
    }
  }

  getOutstandingItems(): BoardChecklistItem[] {
    return this.board?.checklistItems?.filter(i => !i.isCompleted) || [];
  }

  getCompletedItems(): BoardChecklistItem[] {
    return this.board?.checklistItems?.filter(i => i.isCompleted) || [];
  }

  addChecklistItem(): void {
    if (!this.board || !this.newChecklistTitle.trim()) return;

    const position = this.board.checklistItems.length;
    this.apiService.addChecklistItem(this.board.boardId, {
      title: this.newChecklistTitle.trim(),
      position
    }).subscribe({
      next: (item) => {
        if (this.board) {
          this.board.checklistItems.push(item);
          this.board.totalChecklistItems++;
          this.updateProgress();
        }
        this.newChecklistTitle = '';
        this.showAddChecklist = false;
      },
      error: (error) => console.error('Error adding checklist item:', error)
    });
  }

  toggleChecklistItem(item: BoardChecklistItem): void {
    if (!this.board) return;

    const newCompleted = !item.isCompleted;
    this.apiService.updateChecklistItem(this.board.boardId, item.checklistItemId, {
      isCompleted: newCompleted,
      completedByUserId: newCompleted ? this.currentUser?.userId : undefined
    }).subscribe({
      next: () => {
        item.isCompleted = newCompleted;
        if (newCompleted) {
          item.completedByName = this.currentUser?.name || 'Unknown';
          item.completedAt = new Date();
          if (this.board) this.board.completedChecklistItems++;
        } else {
          item.completedByName = undefined;
          item.completedAt = undefined;
          if (this.board) this.board.completedChecklistItems--;
        }
        this.updateProgress();
      },
      error: (error) => console.error('Error updating checklist item:', error)
    });
  }

  deleteChecklistItem(item: BoardChecklistItem): void {
    if (!this.board) return;

    this.apiService.deleteChecklistItem(this.board.boardId, item.checklistItemId).subscribe({
      next: () => {
        if (this.board) {
          const index = this.board.checklistItems.findIndex(i => i.checklistItemId === item.checklistItemId);
          if (index > -1) {
            this.board.checklistItems.splice(index, 1);
            this.board.totalChecklistItems--;
            if (item.isCompleted) {
              this.board.completedChecklistItems--;
            }
            this.updateProgress();
          }
        }
      },
      error: (error) => console.error('Error deleting checklist item:', error)
    });
  }

  updateProgress(): void {
    if (!this.board) return;
    if (this.board.totalChecklistItems === 0) {
      this.board.progress = 0;
    } else {
      this.board.progress = Math.round((this.board.completedChecklistItems / this.board.totalChecklistItems) * 100);
    }
  }

  setupSignalR(): void {
    const sub1 = this.signalRService.cardMoved$.subscribe(() => {
      this.loadBoard();
    });

    const sub2 = this.signalRService.cardCreated$.subscribe(() => {
      this.loadBoard();
    });

    const sub3 = this.signalRService.cardUpdated$.subscribe(() => {
      this.loadBoard();
    });

    const sub4 = this.signalRService.cardDeleted$.subscribe(() => {
      this.loadBoard();
    });

    this.subscriptions.push(sub1, sub2, sub3, sub4);
  }

  onCardDrop(event: CdkDragDrop<Card[]>): void {
    if (event.previousContainer === event.container) {
      // Same list - just reorder
      moveItemInArray(event.container.data, event.previousIndex, event.currentIndex);
    } else {
      // Different list - move card
      const card = event.previousContainer.data[event.previousIndex];
      const targetListId = Number(event.container.id.replace('list-', ''));

      transferArrayItem(
        event.previousContainer.data,
        event.container.data,
        event.previousIndex,
        event.currentIndex
      );

      // Update card position via API
      this.apiService.moveCard(card.cardId, {
        targetListId: targetListId,
        position: event.currentIndex
      }).subscribe({
        error: (error) => {
          console.error('Error moving card:', error);
          // Revert on error
          this.loadBoard();
        }
      });
    }
  }

  addCard(listId: number): void {
    // This would open a dialog to add a new card
  }

  // Board Members methods
  loadAvailableUsers(): void {
    // Load users from the Users table (has userId, name, surname, email)
    this.apiService.getUsers().subscribe({
      next: (users) => {
        // Filter out users who are already members and only show active users
        const memberIds = this.board?.members?.map(m => m.userId) || [];
        this.availableUsers = users
          .filter(u => u.isActive && !memberIds.includes(u.userId))
          .map(u => ({ ...u, displayName: `${u.name} ${u.surname}`.trim() }));
      },
      error: (error) => console.error('Error loading users:', error)
    });
  }

  toggleInviteMember(): void {
    this.showInviteMember = !this.showInviteMember;
    this.selectedUserToInvite = '';
  }

  inviteMember(): void {
    if (!this.selectedUserToInvite || !this.board) return;

    const userId = parseInt(this.selectedUserToInvite, 10);
    this.apiService.inviteBoardMember(this.board.boardId, {
      userId: userId,
      role: 'Member',
      invitedByUserId: this.currentUser?.userId
    }).subscribe({
      next: (member) => {
        if (this.board) {
          if (!this.board.members) {
            this.board.members = [];
          }
          this.board.members.push(member);
          this.loadAvailableUsers(); // Refresh available users
        }
        this.showInviteMember = false;
        this.selectedUserToInvite = '';
      },
      error: (error) => console.error('Error inviting member:', error)
    });
  }

  async removeMember(member: any): Promise<void> {
    if (!this.board) return;

    if (await this.confirmDialog.ask({
      title: `Remove ${member.userName} from ${this.board.title}?`,
      message: 'They will no longer be a member of this board.',
      confirmText: 'Remove member',
      danger: true
    })) {
      this.apiService.removeBoardMember(this.board.boardId, member.boardMemberId).subscribe({
        next: () => {
          if (this.board && this.board.members) {
            const index = this.board.members.findIndex(m => m.boardMemberId === member.boardMemberId);
            if (index > -1) {
              this.board.members.splice(index, 1);
              this.loadAvailableUsers(); // Refresh available users
            }
          }
        },
        error: (error) => console.error('Error removing member:', error)
      });
    }
  }

  // Board management methods
  editBoard(): void {
    if (!this.board) return;
    // For now, show a snackbar - can be expanded to open an edit dialog
    this.toast.info('Board editing is coming soon.');
  }

  viewReports(): void {
    if (!this.board) return;
    // Navigate to reports or show a report dialog
    this.toast.info('Board reports are coming soon.');
  }

  async confirmDeleteBoard(): Promise<void> {
    if (!this.board) return;
    if (await this.confirmDialog.ask({
      title: `Delete board ${this.board.title}?`,
      message: 'All its lists, cards and data are deleted permanently. This can\'t be undone.',
      confirmText: 'Delete board',
      danger: true
    })) {
      this.deleteBoard();
    }
  }

  deleteBoard(): void {
    if (!this.board) return;

    this.apiService.deleteBoard(this.board.boardId).subscribe({
      next: () => {
        this.toast.done('Board deleted.');
        this.router.navigate(['/dashboard']);
      },
      error: (error) => {
        console.error('Error deleting board:', error);
        this.toast.error('Failed to delete board: ' + (error.message || 'Unknown error'));
      }
    });
  }

  notificationCount = 3;

  goBack(): void {
    this.router.navigate(['/dashboard']);
  }

  logout(): void {
    this.authService.logout();
    this.router.navigate(['/login']);
  }
}


