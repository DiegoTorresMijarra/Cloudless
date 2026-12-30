import { ChangeDetectionStrategy, Component, computed, inject, signal } from '@angular/core';
import { ActivatedRoute } from '@angular/router';
import { firstValueFrom } from 'rxjs';
import { BROWSER_LOCATION } from '../../core/browser';
import { ApiError, toApiError } from '../../core/http/api-error';
import { UserMessage, describeError } from '../../core/http/error-messages';
import { ConsentApi, ConsentRequest } from '../../shared/api/consent-api';
import { AuthLayout } from '../../shared/ui/auth-layout';
import { FormError } from '../../shared/ui/form-error';
import { untrustedText } from '../../shared/ui/untrusted-text';
import { isSameOriginPath } from './safe-redirect';

const SCOPE_TEXTS: ReadonlyMap<string, string> = new Map([
  ['openid', $localize`Identificarte en Device Cloud`],
  ['profile', $localize`Ver tu nombre de usuario y tu perfil`],
  ['offline_access', $localize`Seguir conectada cuando no la estés usando`],
  ['dc.api', $localize`Usar Device Cloud en tu nombre, con tus permisos sobre Espacios y carpetas`],
]);

const INVALID_REQUEST = $localize`Esta solicitud de acceso no es válida o ha caducado. Vuelve a la aplicación que pedía acceso y empieza de nuevo.`;
const LOGIN_EXPIRED = $localize`Tu inicio de sesión ha caducado: vuelve a la aplicación que pedía acceso y empieza de nuevo.`;
const UNSAFE_ADDRESS = $localize`El servidor ha respondido con una dirección no válida y no se ha abierto.`;

/**
 * `/consent?requestId=` (issue 0038): a third-party application asks for access. It works with the cookie of the login
 * alone, with or without a Session of the PWA in this tab, and never starts nor refreshes one. The answer of the server
 * is followed by a full navigation, so that `/connect/authorize` redirects to the application.
 */
@Component({
  selector: 'app-consent-page',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [AuthLayout, FormError],
  template: `
    <app-auth-layout>
      <h1 i18n>Autorizar una aplicación</h1>

      @if (fatal(); as fatal) {
        <p role="alert" class="dc-field-error mt-4" data-testid="consent-error">{{ fatal }}</p>
      } @else if (view(); as view) {
        <p i18n class="mt-4">Una aplicación quiere acceder a tu cuenta.</p>
        <dl class="mt-3 rounded-md border border-gray-300 p-3 dark:border-gray-600">
          <dt i18n class="dc-hint">Nombre que declara la aplicación</dt>
          <dd class="text-lg font-semibold break-all" dir="auto" data-testid="consent-client-name">
            {{ view.name }}
          </dd>
          <dt i18n class="dc-hint mt-2">Identificador (client_id)</dt>
          <dd class="font-mono text-sm break-all" data-testid="consent-client-id">
            {{ view.clientId }}
          </dd>
          <dt i18n class="dc-hint mt-2">Al responder volverás a</dt>
          <dd class="font-mono text-sm break-all" dir="ltr" data-testid="consent-redirect-host">
            {{ view.redirectHost }}
          </dd>
        </dl>

        <h2 i18n class="mt-5 text-base" id="consent-scopes-title">Si la autorizas, podrá</h2>
        <ul class="mt-2 list-disc pl-5" aria-labelledby="consent-scopes-title">
          @for (scope of view.scopes; track $index) {
            <li class="break-all" data-testid="consent-scope">{{ scope }}</li>
          }
        </ul>
        <p i18n class="dc-hint mt-3">
          Aunque la autorices, no podrá compartir, administrar, emitir Tokens ni gestionar usuarios.
        </p>

        <div class="mt-4" [attr.aria-busy]="busy()">
          <app-form-error [message]="error()" />
          <div class="mt-2 flex flex-wrap justify-end gap-3">
            <button
              i18n
              type="button"
              class="dc-button dc-button-secondary"
              data-testid="consent-deny"
              [disabled]="busy()"
              (click)="decide(false)"
            >
              Denegar
            </button>
            <button
              i18n
              type="button"
              class="dc-button dc-button-primary"
              data-testid="consent-approve"
              [disabled]="busy()"
              (click)="decide(true)"
            >
              Aprobar
            </button>
          </div>
        </div>
      } @else if (error()) {
        <div class="mt-4 flex flex-col items-start gap-3">
          <app-form-error [message]="error()" />
          <button i18n type="button" class="dc-button dc-button-secondary" (click)="load()">
            Reintentar
          </button>
        </div>
      } @else {
        <p i18n role="status" class="mt-4">Cargando la solicitud…</p>
      }
    </app-auth-layout>
  `,
})
export class ConsentPage {
  private readonly api = inject(ConsentApi);
  private readonly location = inject(BROWSER_LOCATION);
  private readonly requestId = inject(ActivatedRoute).snapshot.queryParamMap.get('requestId');

  private readonly request = signal<ConsentRequest | null>(null);
  protected readonly view = computed(() => {
    const request = this.request();
    if (request === null) return null;
    return {
      name: untrustedText(request.client.displayName, 80),
      clientId: request.client.clientId,
      redirectHost: request.client.redirectHost,
      // An unknown scope is shown as it comes: what is being granted is never hidden.
      scopes: request.scopes.map((scope) => SCOPE_TEXTS.get(scope) ?? untrustedText(scope, 80)),
    };
  });
  protected readonly fatal = signal<string | null>(null);
  protected readonly error = signal<UserMessage | null>(null);
  protected readonly busy = signal(false);

  constructor() {
    void this.load();
  }

  protected async load(): Promise<void> {
    if (!this.requestId) {
      this.fatal.set(INVALID_REQUEST);
      return;
    }
    this.error.set(null);
    try {
      this.request.set(await firstValueFrom(this.api.get(this.requestId)));
    } catch (error) {
      this.fail(toApiError(error));
    }
  }

  protected async decide(approve: boolean): Promise<void> {
    if (this.busy() || !this.requestId) return;
    this.busy.set(true);
    this.error.set(null);
    try {
      const { redirectUri } = await firstValueFrom(this.api.decide(this.requestId, approve));
      // Stays busy: the page is being left.
      if (isSameOriginPath(redirectUri)) this.location.assign(redirectUri);
      else this.fatal.set(UNSAFE_ADDRESS);
    } catch (error) {
      this.fail(toApiError(error));
      this.busy.set(false);
    }
  }

  private fail(error: ApiError): void {
    if (error.status === 401) this.fatal.set(LOGIN_EXPIRED);
    else if (error.status === 404 || error.code === 'consent_request_invalid')
      this.fatal.set(INVALID_REQUEST);
    else this.error.set(describeError(error));
  }
}
