import { ChangeDetectionStrategy, Component, OnInit, inject, signal } from '@angular/core';
import { Router, RouterLink } from '@angular/router';
import { AuthService } from '../../core/auth/auth.service';
import { AuthLayout } from '../../shared/ui/auth-layout';

/** `/auth/callback`: redeems the authorization code and goes back to where the user was going. */
@Component({
  selector: 'app-auth-callback-page',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [AuthLayout, RouterLink],
  template: `
    <app-auth-layout>
      @if (failed()) {
        <h1 i18n>Iniciar sesión</h1>
        <p i18n role="alert" class="dc-alert mt-4">No se pudo iniciar sesión. Vuelve a intentarlo.</p>
        <p class="mt-4"><a i18n routerLink="/login">Volver a iniciar sesión</a></p>
      } @else {
        <h1 i18n>Iniciando sesión…</h1>
        <p i18n class="dc-hint mt-2" role="status">Un momento.</p>
      }
    </app-auth-layout>
  `,
})
export class AuthCallbackPage implements OnInit {
  private readonly auth = inject(AuthService);
  private readonly router = inject(Router);
  protected readonly failed = signal(false);

  async ngOnInit(): Promise<void> {
    const target = await this.auth.completeCallback();
    if (target === null) this.failed.set(true);
    else await this.router.navigateByUrl(target, { replaceUrl: true });
  }
}
