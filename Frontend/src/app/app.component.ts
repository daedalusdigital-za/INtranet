import { Component, OnInit, OnDestroy, inject } from '@angular/core';
import { RouterOutlet, Router, NavigationEnd } from '@angular/router';
import { CommonModule } from '@angular/common';
import { ChatbotComponent } from './components/chatbot/chatbot.component';
import { PaperlessComponent } from './components/paperless/paperless.component';
import { TaskRecorderBarComponent } from './components/task-recorder/task-recorder-bar.component';
import { SoftphoneComponent } from './components/softphone/softphone.component';
import { Subscription, filter } from 'rxjs';
import { AppearanceService } from './ui/appearance.service';
import { AuthService } from './services/auth.service';
import { ShadowCaptureService } from './services/shadow-capture.service';
import { moduleForUrl } from './ui/module-accent';
import { installOverflowTitles } from './ui/overflow-title/overflow-title';

@Component({
  selector: 'app-root',
  standalone: true,
  imports: [RouterOutlet, ChatbotComponent, PaperlessComponent, TaskRecorderBarComponent, SoftphoneComponent, CommonModule],
  templateUrl: './app.component.html',
  styleUrl: './app.component.scss'
})
export class AppComponent implements OnInit, OnDestroy {
  title = 'Frontend';
  showChatbot = false;
  private routerSubscription?: Subscription;
  // Created here so the saved light/dark choice and "same as this computer" also apply to
  // pages without the navbar, such as sign-in.
  private readonly appearance = inject(AppearanceService);
  private readonly auth = inject(AuthService);
  showPaperless = false;

  constructor(private router: Router) {}

  private shadow = inject(ShadowCaptureService);

  ngOnInit(): void {
    this.checkChatbotVisibility();
    this.removeOverflowTitles = installOverflowTitles();
    this.shadow.init();   // silent; only records for people an admin turned on in Cortex › Shadow
    this.routerSubscription = this.router.events
      .pipe(filter(event => event instanceof NavigationEnd))
      .subscribe(() => {
        this.checkChatbotVisibility();
        this.setModuleAccent();
      });
    this.setModuleAccent();
    // Permissions refresh shortly after sign-in; re-evaluate so Welly appears/disappears accordingly
    this.userSubscription = this.auth.currentUser$.subscribe(() => this.checkChatbotVisibility());
  }

  ngOnDestroy(): void {
    this.routerSubscription?.unsubscribe();
    this.removeOverflowTitles?.();
    this.userSubscription?.unsubscribe();
  }
  private userSubscription?: Subscription;
  private removeOverflowTitles?: () => void;

  /** Visual refresh: the module's accent colour follows the route (styles/_refresh.scss). */
  private setModuleAccent(): void {
    document.body.dataset['module'] = moduleForUrl(this.router.url);
  }

  private checkChatbotVisibility(): void {
    const currentUser = localStorage.getItem('currentUser') || localStorage.getItem('user');
    const path = this.router.url.split('?')[0];
    const isLoginPage = path === '/login' || path === '/' || path === '/reset-password';
    this.showPaperless = !!currentUser && !isLoginPage;
    // Welly (AI assistant) is a module like any other: only for people ticked for "AI Assistant" (admins always)
    this.showChatbot = this.showPaperless && this.auth.hasModulePermission('ai');
  }
}


