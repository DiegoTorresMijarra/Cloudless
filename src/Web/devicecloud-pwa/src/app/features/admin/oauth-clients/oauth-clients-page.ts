import { DOCUMENT } from '@angular/common';
import { ChangeDetectionStrategy, Component, inject, signal, viewChild } from '@angular/core';
import { RouterLink } from '@angular/router';
import { firstValueFrom } from 'rxjs';
import { ApiError, toApiError } from '../../../core/http/api-error';
import { UserMessage, describeError } from '../../../core/http/error-messages';
import { OAuthClient, OAuthClientApi, OAuthClientData } from '../../../shared/api/oauth-client-api';
import { AppDialogs } from '../../../shared/ui/app-dialogs';
import { FormError } from '../../../shared/ui/form-error';
import { quoted, untrustedText } from '../../../shared/ui/untrusted-text';
import { ClientFieldErrors, ClientForm } from './client-form';

/** `/admin/oauth-clients` (issue 0038, superadmin): registers, edits and disables third-party OAuth clients. */
@Component({
  selector: 'app-oauth-clients-page',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [RouterLink, FormError, ClientForm],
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
                <dt i18n class="dc-hint">Identificador (client_id)</dt>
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

  protected edit(client: OAuthClient): void {
    this.editErrors.set({});
    this.editing.set(client.clientId);
  }

  protected create(data: OAuthClientData): Promise<void> {
    return this.run(this.createErrors, async () => {
      this.created.set(null);
      const { clientId } = await firstValueFrom(this.api.create(data));
      this.createForm().reset();
      this.created.set(clientId);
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
    operation: () => Promise<void>,
  ): Promise<void> {
    if (this.busy()) return;
    this.busy.set(true);
    this.status.set(null);
    this.error.set(null);
    fields?.set({});
    try {
      await operation();
    } catch (error) {
      await this.fail(toApiError(error), fields);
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
    else if (fields && error.code === 'invalid_redirect_uri') fields.set({ uris: message.text });
    // The catalog text of `invalid_scope` is the one of the Tokens (Nodes and actions).
    else if (fields && error.code === 'invalid_scope')
      fields.set({ scopes: $localize`Elige al menos un alcance válido` });
    else {
      // The list no longer matches the server: read it again, keeping the reason on screen.
      if (
        error.code === 'concurrent_update' ||
        error.code === 'client_not_found' ||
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
