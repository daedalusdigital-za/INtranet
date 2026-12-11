import { Injectable, inject } from '@angular/core';
import { HttpClient } from '@angular/common/http';
import { BehaviorSubject, Observable, tap, catchError, of } from 'rxjs';
import { Router } from '@angular/router';
import { LoginRequest, LoginResponse, User } from '../models/models';
import { environment } from '../../environments/environment';
import { MODULE_KEYS, ModuleKey, MODULES, getPermissionModules } from '../core/modules.config';
import { LoggingService } from './logging.service';
import { BrandingService } from './branding.service';

// Re-export module types for backward compatibility
export const MODULE_PERMISSIONS = MODULE_KEYS;
export type ModulePermission = ModuleKey;

// All modules list for admin UI - derived from centralized config
export const ALL_MODULES: { key: ModulePermission; name: string; icon: string }[] = 
  getPermissionModules().map(m => ({ key: m.key, name: m.name, icon: m.icon }));

/** Tolerance for the browser clock running slightly ahead of the API server. */
const TOKEN_EXPIRY_SKEW_SECONDS = 60;

/** Decodes a JWT's payload (base64url JSON). Returns null if the token is malformed. */
function decodeJwtPayload(token: string): Record<string, unknown> | null {
  const parts = token.split('.');
  if (parts.length !== 3 || !parts[1]) return null;
  try {
    let b64 = parts[1].replace(/-/g, '+').replace(/_/g, '/');
    const pad = b64.length % 4;
    if (pad === 1) return null;
    if (pad) b64 += '='.repeat(4 - pad);
    const binary = atob(b64);
    const bytes = Uint8Array.from(binary, c => c.charCodeAt(0));
    const payload = JSON.parse(new TextDecoder().decode(bytes));
    return payload && typeof payload === 'object' && !Array.isArray(payload) ? payload : null;
  } catch {
    return null;
  }
}

/** True if the token cannot be decoded or its `exp` claim has passed (with a small skew allowance). */
function isJwtExpired(token: string): boolean {
  const payload = decodeJwtPayload(token);
  if (!payload) return true;
  const exp = payload['exp'];
  if (typeof exp !== 'number' || !isFinite(exp)) return false; // no exp claim: let the API decide
  return Date.now() / 1000 >= exp + TOKEN_EXPIRY_SKEW_SECONDS;
}

@Injectable({
  providedIn: 'root'
})
export class AuthService {
  private apiUrl = environment.apiUrl;
  private currentUserSubject = new BehaviorSubject<User | null>(null);
  private branding = inject(BrandingService);
  public currentUser$ = this.currentUserSubject.asObservable();

  constructor(
    private http: HttpClient,
    private router: Router,
    private logger: LoggingService
  ) {
    // Load user from local storage on init
    const storedUser = localStorage.getItem('currentUser');
    if (storedUser) {
      try {
        const user = JSON.parse(storedUser);
        this.currentUserSubject.next(user);
        // Auto-refresh user data from server to get latest permissions
        this.refreshUserData(user.userId);
      } catch (e) {
        this.logger.error('AuthService', 'Failed to parse stored user', e);
        localStorage.removeItem('currentUser');
      }
    }
  }

  /**
   * Refresh user data from server to get latest permissions
   * This ensures permission changes take effect without requiring logout
   */
  refreshUserData(userId: number): void {
    if (!this.getToken()) return;
    
    this.http.get<any>(`${this.apiUrl}/profile/${userId}`).pipe(
      catchError(() => of(null))
    ).subscribe(profile => {
      if (profile) {
        const currentUser = this.currentUserValue;
        if (currentUser) {
          // Update user with fresh data from server
          const updatedUser: User = {
            ...currentUser,
            permissions: profile.permissions,
            role: profile.role,
            name: profile.name,
            surname: profile.surname,
            title: profile.title,
            departmentId: profile.departmentId,
            departmentName: profile.departmentName,
            profilePictureUrl: profile.profilePictureUrl
          };
          localStorage.setItem('currentUser', JSON.stringify(updatedUser));
          this.currentUserSubject.next(updatedUser);
        }
      }
    });
  }

  get currentUserValue(): User | null {
    return this.currentUserSubject.value;
  }

  /**
   * True only while a non-expired access token is stored. The web app does not use the
   * API's refresh-token endpoint (login keeps only the access token and there is no
   * refresh-on-401 interceptor), so an expired token means the user must sign in again.
   */
  get isAuthenticated(): boolean {
    const token = this.getToken();
    return !!token && !isJwtExpired(token);
  }

  get isAdmin(): boolean {
    const role = this.currentUserValue?.role?.toLowerCase();
    return role === 'admin' || role === 'super admin';
  }

  get isManager(): boolean {
    return this.currentUserValue?.role === 'Manager' || this.isAdmin;
  }

  /** Accountants and clerks: finance operations staff who prepare/approve packs but are not executives. */
  get isFinanceStaff(): boolean {
    const role = (this.currentUserValue?.role || '').toLowerCase().trim();
    return role === 'accountant' || role === 'clerk' || role === 'creditor clerk' || role === 'debtor clerk';
  }

  /**
   * May open the Executive section (Directors, Treasury): Directors, Treasurers, Admins, or anyone
   * explicitly granted exec.dashboard / cred.director / cred.bank. Accountants and clerks never qualify.
   */
  get isExecutive(): boolean {
    if (this.isAdmin) return true;
    if (this.isFinanceStaff) return false;
    const role = (this.currentUserValue?.role || '').toLowerCase().trim();
    if (role === 'director' || role === 'treasurer') return true;
    const perms = this.parsePermissions();
    return perms.includes('exec.dashboard') || perms.includes('cred.director') || perms.includes('cred.bank');
  }

  /** Cortex (the company map) is for admins only; it lives under Admin settings. */
  get canOpenCortex(): boolean { return this.isAdmin; }

  /** Flows is for admins only; it lives under Admin settings. People still act on flow tasks
   *  handed to them from Home ("Flow tasks for you"). */
  get canOpenFlows(): boolean { return this.isAdmin; }

  private parsePermissions(): string[] {
    const raw = this.currentUserValue?.permissions;
    if (!raw) return [];
    try {
      const parsed = JSON.parse(raw);
      if (Array.isArray(parsed)) return parsed.map((p: string) => String(p).toLowerCase().trim());
    } catch { /* comma-separated */ }
    return raw.toLowerCase().split(',').map(p => p.trim()).filter(Boolean);
  }

  /**
   * Check if the current user has permission to access a specific module
   * Admins and Super Admins have access to all modules
   */
  hasModulePermission(module: ModulePermission): boolean {
    const user = this.currentUserValue;
    if (!user) return false;
    
    // Admins have access to everything
    const role = user.role?.toLowerCase();
    if (role === 'admin' || role === 'super admin') {
      return true;
    }

    // Check if permissions string contains the module
    if (!user.permissions) return false;
    
    // Parse permissions - handle both JSON array format and comma-separated
    let permissions: string[] = [];
    try {
      // Try parsing as JSON array first (e.g., '["logistics","logistics.view"]')
      const parsed = JSON.parse(user.permissions);
      if (Array.isArray(parsed)) {
        permissions = parsed.map((p: string) => p.toLowerCase().trim());
      } else {
        permissions = user.permissions.toLowerCase().split(',').map(p => p.trim());
      }
    } catch {
      // Fallback to comma-separated format
      permissions = user.permissions.toLowerCase().split(',').map(p => p.trim());
    }
    
    return permissions.includes(module) || permissions.includes('all');
  }

  /**
   * Get all modules the current user has access to
   */
  getAccessibleModules(): ModulePermission[] {
    const user = this.currentUserValue;
    if (!user) return [];

    // Admins get all modules
    const role = user.role?.toLowerCase();
    if (role === 'admin' || role === 'super admin') {
      return Object.values(MODULE_PERMISSIONS);
    }

    if (!user.permissions) return [];
    
    // Parse permissions - handle both JSON array format and comma-separated
    let permissions: string[] = [];
    try {
      const parsed = JSON.parse(user.permissions);
      if (Array.isArray(parsed)) {
        permissions = parsed.map((p: string) => p.toLowerCase().trim());
      } else {
        permissions = user.permissions.toLowerCase().split(',').map(p => p.trim());
      }
    } catch {
      permissions = user.permissions.toLowerCase().split(',').map(p => p.trim());
    }
    
    if (permissions.includes('all')) {
      return Object.values(MODULE_PERMISSIONS);
    }

    return permissions.filter(p => 
      Object.values(MODULE_PERMISSIONS).includes(p as ModulePermission)
    ) as ModulePermission[];
  }

  login(credentials: LoginRequest): Observable<LoginResponse> {
    return this.http.post<LoginResponse>(`${this.apiUrl}/auth/login`, credentials)
      .pipe(
        tap(response => {
          localStorage.setItem('token', response.token);
          localStorage.setItem('currentUser', JSON.stringify(response.user));
          this.currentUserSubject.next(response.user);
          void this.branding.load(); // uploaded company logos (needs the token)
        })
      );
  }

  logout(): void {
    localStorage.removeItem('token');
    localStorage.removeItem('currentUser');
    this.currentUserSubject.next(null);
    this.router.navigate(['/login']);
  }

  getToken(): string | null {
    return localStorage.getItem('token');
  }
}


