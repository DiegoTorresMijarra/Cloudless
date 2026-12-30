import { ChangeDetectionStrategy, Component, DOCUMENT, OnInit, computed, inject, signal } from '@angular/core';
import { RouterLink } from '@angular/router';
import { firstValueFrom } from 'rxjs';
import { toApiError } from '../../core/http/api-error';
import { UserMessage, describeError } from '../../core/http/error-messages';
import { API_BASE_URL } from '../../shared/api/api-base-url';
import { Connection, ConnectionsApi } from '../../shared/api/connections-api';
import { GRANT_ACTION_GROUPS, scopeOfGrant } from '../../shared/grants/grant-scope';
import { AppDialogs } from '../../shared/ui/app-dialogs';
import { FormError } from '../../shared/ui/form-error';
import { formatDateTime } from '../../shared/ui/format';
import { untrustedText } from '../../shared/ui/untrusted-text';
import { EditConnectionData, EditConnectionDialog, EditConnectionResult } from './edit-connection-dialog';

const GONE = $localize`Esta conexión ya no existe`;

/** `/account/connections` (issue 0294): what each AI client was granted, and how to connect one. */
@Component({
  selector: 'app-connections-page',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [RouterLink, FormError],
  template: `
    <h1 i18n>Conexiones de IA</h1>

    <div role="status" class="mt-2">{{ status() }}</div>
    <app-form-error [message]="error()" />
    @if (loadFailed()) {
      <button i18n type="button" class="dc-button dc-button-secondary mt-2" data-testid="connections-retry" (click)="load()">Reintentar</button>
    }

    @if (connections()) {
      <ul class="mt-4 flex flex-col gap-4">
        @for (item of views(); track item.connection.grantId) {
          <li class="dc-card" data-testid="connection">
            <h2 class="break-all">{{ item.name }}</h2>
            @if (item.redirectHost) {
              <p class="dc-hint break-all">{{ item.redirectHost }}</p>
            }
            @if (item.clientId) {
              <p class="dc-hint break-all"><span i18n>Identificador del cliente:</span> {{ item.clientId }}</p>
            }
            <h3 i18n class="mt-3 font-medium">Carpetas</h3>
            <ul>
              @for (folder of item.folders; track folder.id) {
                <li class="break-all">
                  @if (folder.path === null) {
                    <span i18n>Ya no existe</span>
                  } @else {
                    {{ folder.path }}
                  }
                </li>
              }
            </ul>
            <h3 i18n class="mt-3 font-medium">Puede</h3>
            <ul>
              @for (label of item.actions; track label) {
                <li>{{ label }}</li>
              }
            </ul>
            @if (item.connection.requireOutOfBandApproval) {
              <p i18n class="mt-3">Las acciones destructivas exigen tu aprobación en Device Cloud.</p>
            }
            <p class="dc-hint mt-3">
              @if (item.lastUsed) {
                <ng-container i18n>Último uso el {{ item.lastUsed }}</ng-container>
              } @else {
                <ng-container i18n>Sin usar todavía</ng-container>
              }
            </p>
            <p i18n class="dc-hint">Sesiones activas: {{ item.connection.activeSessions }}</p>
            <div class="mt-3 flex flex-wrap gap-3">
              <button type="button" class="dc-button dc-button-secondary" data-testid="connection-edit" [disabled]="busy()" (click)="edit(item.connection, item.label)">
                <span i18n>Editar</span> <span class="sr-only">{{ item.label }}</span>
              </button>
              <button type="button" class="dc-button dc-button-secondary" data-testid="connection-revoke" [disabled]="busy()" (click)="revoke(item.connection, item.label)">
                <span i18n>Revocar</span> <span class="sr-only">{{ item.label }}</span>
              </button>
            </div>
          </li>
        } @empty {
          <li i18n>No has dado acceso a ninguna aplicación de IA.</li>
        }
      </ul>
    } @else if (!error()) {
      <p i18n class="dc-hint mt-4">Cargando…</p>
    }

    <section class="dc-card mt-6" aria-labelledby="connect-title">
      <h2 i18n id="connect-title">Cómo conectar</h2>
      <p i18n class="mt-2">Dirección del servidor MCP:</p>
      <p class="mt-1 font-mono break-all" data-testid="mcp-url">{{ mcpUrl }}</p>
      <button i18n type="button" class="dc-button dc-button-secondary mt-2" data-testid="mcp-copy" (click)="copy()">Copiar</button>
      <div class="min-h-6 mt-1" role="status">{{ copied() }}</div>
      <p i18n class="mt-2">Puedes conectar de dos formas: con un cliente OAuth que registre el superadmin, o con un Token de IA que creas tú.</p>
      <p class="mt-2"><a i18n class="dc-touch" routerLink="/tokens">Ir a Tokens</a></p>
      <p i18n class="dc-hint mt-2">Pregunta al superadmin solo si necesitas usar otra dirección distinta de esta.</p>
    </section>
  `,
})
export class ConnectionsPage implements OnInit {
  private readonly api = inject(ConnectionsApi);
  private readonly dialogs = inject(AppDialogs);

  /** The server of the Android app, or the origin that serves the PWA. */
  protected readonly mcpUrl = `${inject(API_BASE_URL) || inject(DOCUMENT).location.origin}/mcp`;

  protected readonly connections = signal<Connection[] | null>(null);
  protected readonly error = signal<UserMessage | null>(null);
  protected readonly status = signal('');
  protected readonly copied = signal('');
  protected readonly busy = signal(false);

  protected readonly loadFailed = signal(false);

  protected readonly views = computed(() => {
    const all = this.connections() ?? [];
    // What a person tells them apart by: anyone can register a client with another's name.
    const key = ({ client }: Connection) => JSON.stringify([untrustedText(client.displayName, 64), client.redirectHost]);
    return all.map((connection) => {
      const scope = scopeOfGrant(connection);
      const name = untrustedText(connection.client.displayName, 64);
      const clientId = all.some((other) => other !== connection && key(other) === key(connection))
        ? untrustedText(connection.client.clientId, Infinity)
        : null;
      return {
        connection,
        name,
        clientId,
        label: clientId ? `${name} (${clientId})` : name,
        redirectHost: untrustedText(connection.client.redirectHost, 200),
        folders: scope.folders.map((folder) => ({
          id: folder.id,
          path: folder.path === null ? null : untrustedText(folder.path, 200),
        })),
        actions: GRANT_ACTION_GROUPS.filter((group) => group.actions.every((action) => scope.actions.includes(action))).map(
          (group) => group.label,
        ),
        lastUsed: connection.lastUsedAt ? formatDateTime(connection.lastUsedAt) : null,
      };
    });
  });

  ngOnInit(): void {
    void this.load();
  }

  protected async load(): Promise<void> {
    this.error.set(null);
    this.loadFailed.set(false);
    try {
      this.connections.set(await firstValueFrom(this.api.list()));
    } catch (error) {
      this.error.set(describeError(toApiError(error)));
      this.loadFailed.set(true);
    }
  }

  protected async edit(connection: Connection, name: string): Promise<void> {
    this.status.set('');
    let conflicted = false;
    const result = await this.dialogs.open<EditConnectionResult, EditConnectionData>(EditConnectionDialog, {
      data: { connection, name, conflicted: () => (conflicted = true) },
      labelledBy: 'edit-connection-title',
    });
    if (result === 'gone') this.remove(connection.grantId, GONE);
    else if (result === 'saved') this.status.set($localize`Cambios guardados`);
    else if (!conflicted) return;
    await this.load();
  }

  protected async revoke(connection: Connection, name: string): Promise<void> {
    this.status.set('');
    const confirmed = await this.dialogs.confirm({
      title: $localize`Revocar la conexión`,
      message: $localize`${name}:client: tendrá que pedir acceso de nuevo y sus solicitudes pendientes se cancelarán.`,
      confirmLabel: $localize`Revocar`,
    });
    if (!confirmed) return;
    this.busy.set(true);
    this.error.set(null);
    try {
      await firstValueFrom(this.api.revoke(connection.grantId));
      this.remove(connection.grantId, $localize`Conexión revocada`);
    } catch (cause) {
      const error = toApiError(cause);
      if (error.code === 'grant_not_found') this.remove(connection.grantId, GONE);
      else this.error.set(describeError(error));
    } finally {
      this.busy.set(false);
    }
  }

  private remove(grantId: string, status: string): void {
    this.connections.update((all) => all?.filter((connection) => connection.grantId !== grantId) ?? null);
    this.status.set(status);
  }

  protected async copy(): Promise<void> {
    try {
      await navigator.clipboard.writeText(this.mcpUrl);
      this.copied.set($localize`Dirección copiada`);
    } catch {
      this.copied.set($localize`No se pudo copiar: selecciona el texto y cópialo a mano`);
    }
  }
}
