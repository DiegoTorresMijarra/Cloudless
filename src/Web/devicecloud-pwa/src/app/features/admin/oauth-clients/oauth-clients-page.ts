import { DOCUMENT } from '@angular/common';
import {
  ChangeDetectionStrategy,
  Component,
  DestroyRef,
  inject,
  signal,
  viewChild,
} from '@angular/core';
import { RouterLink } from '@angular/router';
import { firstValueFrom } from 'rxjs';
import { AuthService } from '../../../core/auth/auth.service';
import { samePerson } from '../../../core/auth/same-person';
import { ApiError, toApiError } from '../../../core/http/api-error';
import { UserMessage, describeError } from '../../../core/http/error-messages';
import { OAuthClient, OAuthClientApi, OAuthClientData } from '../../../shared/api/oauth-client-api';
import { AppDialogs } from '../../../shared/ui/app-dialogs';
import { injectFocus } from '../../../shared/ui/focus';
import { FormError } from '../../../shared/ui/form-error';
import { DateTimePipe } from '../../../shared/ui/format';
import { quoted, untrustedText } from '../../../shared/ui/untrusted-text';
import { ShownOncePanel } from '../../../shared/ui/shown-once-panel';
import { ClientFieldErrors, ClientForm, clientTypeName } from './client-form';

/** `/admin/oauth-clients` (issue 0038, superadmin): registers, edits and disables third-party OAuth clients. */
/** No answer from the server: what was asked may or may not be done. */
const unanswered = (error: ApiError) =>
  error.status === 0 || (error.status === 504 && error.code === null);

@Component({
  selector: 'app-oauth-clients-page',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [RouterLink, FormError, ClientForm, ShownOncePanel, DateTimePipe],
  template: `
    <p><a i18n routerLink="/admin">Volver a Administración</a></p>
    <h1 i18n class="mt-2">Clientes OAuth</h1>
    <p i18n class="dc-hint mt-1">
      Aplicaciones de terceros, como asistentes de IA, que pueden pedir a cada usuario acceso a su
      cuenta.
    </p>

    @if (status(); as status) {
      <p role="status" class="dc-status mt-4">{{ status }}</p>
    }

    <div class="mt-4"><app-form-error [message]="error()" /></div>

    <section class="dc-card mt-4" aria-labelledby="client-form-title">
      <h2 i18n id="client-form-title">Registrar un cliente</h2>
      <app-client-form
        #createForm
        class="mt-4 block"
        idPrefix="new"
        i18n-submitLabel
        submitLabel="Registrar el cliente"
        [busy]="busy()"
        [errors]="createErrors()"
        (save)="create($event)"
      />
    </section>

    <app-shown-once-panel
      i18n-notice
      notice="No se volverá a mostrar. Si lo pierdes, rota el secreto"
      [awaiting]="awaiting()"
    />

    @if (created(); as clientId) {
      <section
        class="dc-card mt-4"
        aria-labelledby="client-created-title"
        data-testid="oauth-client-created"
      >
        <h2 i18n id="client-created-title">Cliente registrado</h2>
        <p i18n class="mt-2">
          Escribe estos datos en la aplicación. No tiene secreto: usa el flujo de código de
          autorización con PKCE.
        </p>
        <dl class="mt-3">
          <dt i18n class="dc-hint">Identificador (client_id)</dt>
          <dd class="font-mono break-all" data-testid="oauth-client-id">{{ clientId }}</dd>
          <dt i18n class="dc-hint mt-2">
            Configuración del servidor (descubrimiento OpenID Connect)
          </dt>
          <dd class="font-mono break-all">{{ discoveryUrl }}</dd>
        </dl>
        <button
          i18n
          type="button"
          class="dc-button dc-button-secondary mt-3"
          (click)="copy(clientId)"
        >
          Copiar el client_id
        </button>
      </section>
    }

    <section class="mt-6" aria-labelledby="clients-list-title">
      <h2 i18n id="clients-list-title">Clientes registrados</h2>
      @if (clients(); as clients) {
        <ul class="mt-4 flex flex-col gap-3">
          @for (client of clients; track client.clientId; let i = $index) {
            <li class="dc-card" data-testid="oauth-client-row">
              <h3
                class="text-base font-semibold break-all"
                dir="auto"
                data-testid="oauth-client-name"
                [id]="'client-name-' + i"
              >
                {{ name(client) }}
              </h3>
              <p class="mt-1 flex flex-wrap gap-2">
                @if (client.kind !== 'third_party') {
                  <span i18n class="dc-badge">De Device Cloud</span>
                }
                @if (client.disabledAt) {
                  <span i18n class="dc-badge">Desactivado</span>
                }
              </p>
              <dl class="mt-2">
                <dt i18n class="dc-hint">Tipo de cliente</dt>
                <dd>{{ typeName(client) }}</dd>
                @if (client.clientType === 'confidential' && client.secretRotatedAt) {
                  <dt i18n class="dc-hint mt-2">Secreto creado o rotado</dt>
                  <dd data-testid="oauth-client-secret-date">
                    {{ client.secretRotatedAt | dcDate }}
                  </dd>
                }
                <dt i18n class="dc-hint mt-2">Identificador (client_id)</dt>
                <dd class="font-mono text-sm break-all">{{ client.clientId }}</dd>
                <dt i18n class="dc-hint mt-2">Direcciones de retorno</dt>
                @for (uri of client.redirectUris; track uri) {
                  <dd class="font-mono text-sm break-all">{{ uri }}</dd>
                }
                <dt i18n class="dc-hint mt-2">Alcances permitidos</dt>
                <dd class="font-mono text-sm break-all">{{ client.allowedScopes.join(' ') }}</dd>
              </dl>

              @if (client.kind === 'third_party' && !client.disabledAt) {
                <div class="mt-3 flex flex-wrap gap-3">
                  <button
                    i18n
                    type="button"
                    class="dc-button dc-button-secondary"
                    [attr.aria-describedby]="'client-name-' + i"
                    (click)="edit(client)"
                  >
                    Editar
                  </button>
                  @if (client.clientType === 'confidential') {
                    <button
                      i18n
                      type="button"
                      class="dc-button dc-button-secondary"
                      [attr.aria-describedby]="'client-name-' + i"
                      (click)="rotate(client)"
                    >
                      Rotar secreto
                    </button>
                  }
                  <button
                    i18n
                    type="button"
                    class="dc-button dc-button-danger"
                    [attr.aria-describedby]="'client-name-' + i"
                    (click)="disable(client)"
                  >
                    Desactivar
                  </button>
                </div>
                @if (editing() === client.clientId) {
                  <app-client-form
                    class="mt-4 block"
                    idPrefix="edit"
                    i18n-submitLabel
                    submitLabel="Guardar los cambios"
                    [initial]="client"
                    [busy]="busy()"
                    [errors]="editErrors()"
                    (save)="update(client.clientId, $event)"
                  >
                    <button
                      i18n
                      type="button"
                      class="dc-button dc-button-secondary"
                      (click)="editing.set(null)"
                    >
                      Cancelar
                    </button>
                  </app-client-form>
                }
              }
            </li>
          }
        </ul>
      }
    </section>
  `,
})
export class OAuthClientsPage {
  private readonly api = inject(OAuthClientApi);
  private readonly dialogs = inject(AppDialogs);
  private readonly createForm = viewChild.required<ClientForm>('createForm');
  private readonly panel = viewChild.required(ShownOncePanel);
  private readonly auth = inject(AuthService);
  private readonly destroyRef = inject(DestroyRef);
  private readonly focus = injectFocus();
  /** The secret of a confidential client may be on its way. */
  protected readonly awaiting = signal(false);
  protected readonly discoveryUrl = `${inject(DOCUMENT).location.origin}/.well-known/openid-configuration`;

  protected readonly clients = signal<readonly OAuthClient[] | null>(null);
  protected readonly busy = signal(false);
  protected readonly status = signal<string | null>(null);
  protected readonly error = signal<UserMessage | null>(null);
  protected readonly createErrors = signal<ClientFieldErrors>({});
  protected readonly editErrors = signal<ClientFieldErrors>({});
  protected readonly editing = signal<string | null>(null);
  protected readonly created = signal<string | null>(null);

  constructor() {
    void this.load();
  }

  protected name(client: OAuthClient): string {
    return untrustedText(client.displayName, 80);
  }

  /** The route guard: warns before losing the secret. */
  canLeave(): Promise<boolean> {
    return this.panel().canLeave();
  }

  protected typeName(client: OAuthClient): string {
    return clientTypeName(client.clientType);
  }

  protected edit(client: OAuthClient): void {
    this.editErrors.set({});
    this.editing.set(client.clientId);
  }

  protected create(data: OAuthClientData): Promise<void> {
    return this.run(this.createErrors, async (stillThere) => {
      const confidential = data.clientType === 'confidential';
      if (confidential) {
        // A secret not yet copied would be replaced by the new one.
        if (!(await this.panel().canLeave()) || !stillThere()) return;
        this.panel().clear();
      }
      this.created.set(null);
      this.awaiting.set(confidential);
      let answer: { clientId: string; clientSecret?: string };
      try {
        answer = await firstValueFrom(this.api.create(data));
      } catch (error) {
        const failure = toApiError(error);
        if (!confidential || !unanswered(failure) || !stillThere()) throw error;
        // It may have been registered, and then its secret is gone with the answer.
        await this.load();
        this.error.set({
          text: $localize`No se puede conectar con el servidor. Puede que se haya registrado: si aparece en la lista, su secreto se ha perdido; rota su secreto.`,
          details: [],
        });
        return;
      } finally {
        this.awaiting.set(false);
      }
      // A late answer is not for whoever came after; nor is there a screen for it once left.
      if (!stillThere() || this.destroyRef.destroyed) return;
      const { clientId, clientSecret } = answer;
      this.createForm().reset();
      if (clientSecret) {
        this.panel().show({ clientId, clientSecret });
        this.focus('[data-testid="shown-once"]');
      } else this.created.set(clientId);
      await this.load();
    });
  }

  protected update(clientId: string, data: OAuthClientData): Promise<void> {
    return this.run(this.editErrors, async () => {
      await firstValueFrom(this.api.update(clientId, data));
      this.editing.set(null);
      this.status.set($localize`Cambios guardados`);
      await this.load();
    });
  }

  protected async rotate(client: OAuthClient): Promise<void> {
    if (this.busy()) return;
    const samePersonAsAsked = samePerson(this.auth);
    const confirmed = await this.dialogs.confirm({
      title: $localize`Rotar el secreto`,
      message: $localize`${quoted(this.name(client))}:name:: El secreto anterior deja de valer al momento y se cierran todas las conexiones del cliente.`,
      confirmLabel: $localize`Rotar secreto`,
    });
    if (!confirmed || !samePersonAsAsked()) return;
    await this.run(null, async (stillThere) => {
      // A secret not yet copied would be replaced by the new one.
      if (!(await this.panel().canLeave()) || !stillThere()) return;
      this.panel().clear();
      this.created.set(null);
      this.editing.set(null);
      this.awaiting.set(true);
      let answer: { clientSecret: string };
      try {
        answer = await firstValueFrom(this.api.rotateSecret(client.clientId));
      } catch (error) {
        if (!unanswered(toApiError(error)) || !stillThere()) throw error;
        // It may have been rotated, and then the new secret is gone with the answer.
        await this.load();
        this.error.set({
          text: $localize`No se puede conectar con el servidor. Puede que el secreto anterior ya no valga: vuelve a rotarlo.`,
          details: [],
        });
        return;
      } finally {
        this.awaiting.set(false);
      }
      // A late answer is not for whoever came after; nor is there a screen for it once left.
      if (!stillThere() || this.destroyRef.destroyed) return;
      this.panel().show({ clientId: client.clientId, clientSecret: answer.clientSecret });
      this.focus('[data-testid="shown-once"]');
      await this.load();
    });
  }

  protected async disable(client: OAuthClient): Promise<void> {
    if (this.busy()) return;
    const confirmed = await this.dialogs.confirm({
      title: $localize`Desactivar el cliente`,
      message: $localize`${quoted(this.name(client))}:name: perderá el acceso de todos los usuarios que la autorizaron. No se puede volver a activar.`,
      confirmLabel: $localize`Desactivar`,
    });
    if (!confirmed) return;
    await this.run(null, async () => {
      await firstValueFrom(this.api.disable(client.clientId));
      this.editing.set(null);
      this.status.set($localize`Cliente desactivado`);
      await this.load();
    });
  }

  protected async copy(clientId: string): Promise<void> {
    try {
      await navigator.clipboard.writeText(clientId);
      this.status.set($localize`client_id copiado`);
    } catch {
      this.status.set($localize`No se pudo copiar: selecciona el texto y cópialo a mano`);
    }
  }

  /** One operation at a time; a failure of a field is shown next to it. */
  private async run(
    fields: { set(errors: ClientFieldErrors): void } | null,
    operation: (stillThere: () => boolean) => Promise<void>,
  ): Promise<void> {
    if (this.busy()) return;
    const stillThere = samePerson(this.auth);
    this.busy.set(true);
    this.status.set(null);
    this.error.set(null);
    fields?.set({});
    try {
      await operation(stillThere);
    } catch (error) {
      if (stillThere()) await this.fail(toApiError(error), fields);
    } finally {
      this.busy.set(false);
    }
  }

  private async fail(
    error: ApiError,
    fields: { set(errors: ClientFieldErrors): void } | null,
  ): Promise<void> {
    const message = describeError(error);
    if (fields && error.code === 'invalid_display_name') fields.set({ name: message.text });
    else if (fields && error.code === 'client_type_immutable') fields.set({ type: message.text });
    else if (fields && error.code === 'invalid_redirect_uri') fields.set({ uris: message.text });
    // The catalog text of `invalid_scope` is the one of the Tokens (Nodes and actions).
    else if (fields && error.code === 'invalid_scope')
      fields.set({ scopes: $localize`Elige al menos un alcance válido` });
    else {
      // The list no longer matches the server: read it again, keeping the reason on screen.
      if (
        error.code === 'concurrent_update' ||
        error.code === 'client_not_found' ||
        error.code === 'client_disabled' ||
        error.code === 'client_not_confidential' ||
        error.code === 'client_is_first_party'
      ) {
        this.editing.set(null);
        await this.load();
      }
      this.error.set(message);
    }
  }

  private async load(): Promise<void> {
    try {
      this.clients.set(await firstValueFrom(this.api.list()));
    } catch (error) {
      this.error.set(describeError(toApiError(error)));
    }
  }
}
