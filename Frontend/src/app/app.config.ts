import { ApplicationConfig, provideZoneChangeDetection, APP_INITIALIZER } from '@angular/core';
import { provideRouter, withPreloading, PreloadAllModules, TitleStrategy } from '@angular/router';
import { provideHttpClient, withInterceptors } from '@angular/common/http';

import { routes } from './app.routes';
import { provideAnimationsAsync } from '@angular/platform-browser/animations/async';
import { authInterceptor } from './interceptors/auth.interceptor';
import { errorInterceptor } from './interceptors/error.interceptor';
import { AppTitleStrategy } from './core/title.strategy';
import { BrandingService } from './services/branding.service';
import { MAT_SNACK_BAR_DEFAULT_OPTIONS } from '@angular/material/snack-bar';

export const appConfig: ApplicationConfig = {
  providers: [
    provideZoneChangeDetection({ eventCoalescing: true }),
    provideRouter(routes, withPreloading(PreloadAllModules)),
    { provide: TitleStrategy, useClass: AppTitleStrategy },
    provideAnimationsAsync(),
    // A snackbar opened without a duration used to stay up until dismissed (design review Dec 2026:
    // error toasts never went away). Calls that pass their own duration keep it.
    { provide: MAT_SNACK_BAR_DEFAULT_OPTIONS, useValue: { duration: 8000 } },
    provideHttpClient(withInterceptors([authInterceptor, errorInterceptor])),
    // Uploaded company logos (Admin settings › Company branding) so every screen prefers them over the built-in files.
    { provide: APP_INITIALIZER, multi: true, deps: [BrandingService], useFactory: (b: BrandingService) => () => b.load() }
  ]
};


