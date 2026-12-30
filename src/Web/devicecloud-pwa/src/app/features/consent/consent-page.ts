import { ChangeDetectionStrategy, Component, DestroyRef, computed, effect, inject, signal, untracked } from '@angular/core';
import { ActivatedRoute } from '@angular/router';
import { firstValueFrom } from 'rxjs';
import { AuthService } from '../../core/auth/auth.service';
import { BROWSER_LOCATION } from '../../core/browser';
import { ApiError, toApiError } from '../../core/http/api-error';
import { UserMessage, describeError } from '../../core/http/error-messages';
import { ConsentApi, ConsentRequest } from '../../shared/api/consent-api';
import { NodeApi } from '../../shared/api/node-api';
import { EMPTY_SCOPE, GrantFolder, GrantScope, checkGrantable, scopeOfGrant, scopeRejection, sendableFolderIds } from '../../shared/grants/grant-scope';
import { CurrentGrant } from '../../shared/grants/current-grant';
import { ScopeEditor } from '../../shared/grants/scope-editor';
import { AuthLayout } from '../../shared/ui/auth-layout';
import { FormError } from '../../shared/ui/form-error';
import { untrustedText } from '../../shared/ui/untrusted-text';
import { closeDialogsOnSignOut } from '../../shared/ui/close-dialogs-on-sign-out';
import { isSameOriginPath } from './safe-redirect';

const SCOPE_TEXTS: ReadonlyMap<string, string> = new Map([
  ['openid', $localize`Identificarte en Device Cloud`],
  ['profile', $localize`Ver tu nombre de usuario y tu perfil`],
  ['offline_access', $localize`Seguir conectada cuando no la estés usando`],
  ['dc.api', $localize`Usar Device Cloud en tu nombre, con tus permisos sobre Espacios y carpetas`],
  ['dc.mcp', $localize`Usar Device Cloud como herramienta de una IA, en las carpetas y con las acciones que elijas`],
]);

/** Request whose sign in of the PWA was already tried in this tab: it is not tried again on its own. */
const SIGN_IN_KEY = 'dc.consent.signin';
const NAME_GRAPHEMES = 64;
const DATE = new Intl.DateTimeFormat('es', { dateStyle: 'long' });

const INVALID_REQUEST = $localize`Esta solicitud de acceso no es válida, ha caducado o ya se ha respondido. Vuelve a la aplicación que pedía acceso y empieza de nuevo.`;
const LOGIN_EXPIRED = $localize`Tu inicio de sesión ha caducado: vuelve a la aplicación que pedía acceso y empieza de nuevo.`;
const UNSAFE_ADDRESS = $localize`El servidor ha respondido con una dirección no válida y no se ha abierto.`;

/**
 * `/consent?requestId=` (issues 0038 and 0293): a third-party application asks for access and the person chooses the
 * folders and actions. The request is read and answered with the cookie of the login alone; the folder picker needs a
 * Session of the PWA of that same person, which is started here if there is none. «Denegar» needs no Session. The answer
 * of the server is followed by a full navigation, so that `/connect/authorize` redirects to the application.
 */
@Component({
  selector: 'app-consent-page',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [AuthLayout, CurrentGrant, FormError, ScopeEditor],
  template: `
    <app-auth-layout>
      <h1 i18n>Autorizar una aplicación</h1>

      @if (fatal(); as fatal) {
        <p role="alert" class="dc-field-error mt-4" data-testid="consent-error">{{ fatal }}</p>
      } @else if (view(); as view) {
        <p i18n class="mt-4">Una aplicación quiere acceder a tu cuenta.</p>
        <p class="mt-2 font-semibold break-all" data-testid="consent-subject">
          @if (view.userName) {
            <ng-container i18n>Vas a dar acceso a la cuenta de {{ view.userName }}</ng-container>
          }
        </p>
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
        <p class="dc-hint mt-2 break-all" data-testid="consent-registered-by">
          @if (view.registeredBy) {
            <ng-container i18n>Registrado por {{ view.registeredBy }} el {{ view.registeredAt }}</ng-container>
          } @else {
            <ng-container i18n>Registrado el {{ view.registeredAt }}</ng-container>
          }
        </p>

        <h2 i18n class="mt-5 text-base" id="consent-scopes-title">Si la autorizas, podrá</h2>
        <ul class="mt-2 list-disc pl-5" aria-labelledby="consent-scopes-title">
          @for (scope of view.scopes; track $index) {
            <li class="break-all" data-testid="consent-scope">{{ scope }}</li>
          }
        </ul>
        <p class="mt-3 font-medium" data-testid="consent-notice">
          <ng-container i18n>Este cliente no podrá compartir, administrar, emitir Tokens, gestionar usuarios ni Jobs sin que lo apruebes aparte en la PWA</ng-container>
        </p>

        @switch (session()) {
          @case ('other') {
            <p class="dc-field-error mt-4" role="alert" data-testid="consent-session">
              <ng-container i18n>Este acceso lo pide la cuenta de {{ view.userName }}, pero en este navegador tienes abierta la Sesión de {{ otherUser() }}. Puedes denegarlo o volver a la aplicación y empezar de nuevo.</ng-container>
            </p>
          }
          @case ('none') {
            <div class="mt-4 flex flex-col items-start gap-3">
              <p class="dc-field-error" role="alert" data-testid="consent-session">
                <ng-container i18n>No se ha podido iniciar tu Sesión en Device Cloud, necesaria para elegir las carpetas. Puedes denegar el acceso o volver a intentarlo.</ng-container>
              </p>
              <button i18n type="button" class="dc-button dc-button-secondary" (click)="signIn()">Iniciar la Sesión</button>
            </div>
          }
          @case ('checking') {
            <p i18n role="status" class="mt-4">Comprobando tu Sesión…</p>
          }
        }

        @if (currentGrant(); as grant) {
          <dc-current-grant class="mt-5" data-testid="consent-current-grant" [grant]="grant" [chosen]="selection()" />
        }

        <!-- A new editor for each person: whatever the old one still awaits has nowhere to land. -->
        @for (current of [person()]; track current) {
          @if (session() !== 'other') {
            <dc-scope-editor
              class="mt-5 block"
              [value]="selection()"
              (valueChange)="choose($event)"
              [previous]="previous()"
              [canPick]="session() === 'ready'"
              [foldersError]="foldersError()"
              [actionsError]="actionsError()"
            />
          }
        }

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
              [disabled]="!canApprove()"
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
  private readonly auth = inject(AuthService);
  private readonly nodes = inject(NodeApi);

  private readonly request = signal<ConsentRequest | null>(null);
  protected readonly view = computed(() => {
    const request = this.request();
    if (request === null) return null;
    const by = request.client.registeredBy;
    const registeredAt = new Date(request.client.registeredAt);
    return {
      userName: untrustedText(request.user.userName, NAME_GRAPHEMES),
      registeredBy: by ? untrustedText(by.displayName || by.userName, NAME_GRAPHEMES) : '',
      registeredAt: Number.isNaN(registeredAt.getTime()) ? '' : DATE.format(registeredAt),
      name: untrustedText(request.client.displayName, NAME_GRAPHEMES),
      clientId: request.client.clientId,
      redirectHost: request.client.redirectHost,
      // An unknown scope is shown as it comes: what is being granted is never hidden.
      scopes: request.scopes.map((scope) => SCOPE_TEXTS.get(scope) ?? untrustedText(scope, 80)),
    };
  });
  protected readonly fatal = signal<string | null>(null);
  protected readonly error = signal<UserMessage | null>(null);
  protected readonly busy = signal(false);

  protected readonly selection = signal<GrantScope>(EMPTY_SCOPE);
  protected readonly previous = computed(() => {
    const grant = this.request()?.existingGrant;
    return grant ? scopeOfGrant(grant) : null;
  });
  /** Set after a `412`: the grant that changed under the person is shown next to what they chose. */
  private readonly stale = signal(false);
  protected readonly currentGrant = computed(() => (this.stale() ? this.previous() : null));
  protected readonly foldersError = signal<string | null>(null);
  protected readonly actionsError = signal<string | null>(null);

  /** Whether there is a Session of the PWA; whose it is comes from `AuthService`, which may change under us. */
  private readonly restored = signal<boolean | null>(null);
  protected readonly session = computed(() => {
    const restored = this.restored();
    if (restored === null) return 'checking';
    const user = this.auth.user();
    if (!restored || !user) return 'none';
    return user.id === this.request()?.user.id ? 'ready' : 'other';
  });
  protected readonly otherUser = computed(() => untrustedText(this.auth.user()?.userName ?? '', NAME_GRAPHEMES));
  protected readonly canApprove = computed(
    () =>
      !this.busy() &&
      this.session() === 'ready' &&
      sendableFolderIds(this.selection()).length > 0 &&
      this.selection().actions.length > 0,
  );

  /** Counts the people who have left: what was asked for one of them is dropped when it arrives. */
  protected readonly person = signal(0);
  private someoneLeft = false;

  constructor() {
    this.startOverForTheNextPerson();
    // Outside the shell, which does this for every other screen: the folder picker shows one person's folders.
    closeDialogsOnSignOut();
    void this.load();
  }

  /** The request of the application is nobody's; everything else goes with the person, before anyone else looks. */
  private startOverForTheNextPerson(): void {
    const forget = () => {
      this.person.update((n) => n + 1);
      this.someoneLeft = true;
      this.request.update((r) => r && { client: r.client, scopes: r.scopes, user: { id: '', userName: '' } });
      this.selection.set(EMPTY_SCOPE);
      this.stale.set(false);
      this.error.set(null);
      this.foldersError.set(null);
      this.actionsError.set(null);
      this.busy.set(false);
    };
    inject(DestroyRef).onDestroy(this.auth.onPersonGone(forget));
    const userId = computed(() => this.auth.user()?.id ?? null);
    effect(() => {
      if (userId() === null || !this.someoneLeft) return;
      untracked(() => {
        this.someoneLeft = false;
        this.request.set(null);
        void this.load();
      });
    });
  }

  /** Whether the request was read. */
  protected async load(): Promise<boolean> {
    if (!this.requestId) {
      this.fatal.set(INVALID_REQUEST);
      return false;
    }
    this.error.set(null);
    const person = this.person();
    try {
      const first = this.request() === null;
      const request = await firstValueFrom(this.api.get(this.requestId));
      if (person !== this.person()) return false;
      this.request.set(request);
      // A reload keeps what was chosen.
      if (!first) return true;
      this.selection.set(request.existingGrant ? scopeOfGrant(request.existingGrant) : EMPTY_SCOPE);
      void this.openSession();
      return true;
    } catch (error) {
      if (person === this.person()) this.fail(toApiError(error));
      return false;
    }
  }

  private async openSession(): Promise<void> {
    const person = this.person();
    const restored = await this.auth.ensureSession().catch(() => false);
    if (person !== this.person()) return;
    if (!restored) {
      if (sessionStorage.getItem(SIGN_IN_KEY) === this.requestId) this.restored.set(false);
      else this.signIn();
      return;
    }
    sessionStorage.removeItem(SIGN_IN_KEY);
    this.restored.set(true);
    if (this.session() !== 'ready') return;
    const checked = await checkGrantable(this.nodes, this.selection().folders);
    if (person !== this.person()) return;
    const problems = new Map(checked.map((folder) => [folder.id, folder.problem]));
    this.selection.update((scope) => ({
      ...scope,
      folders: scope.folders.map((folder) => this.marked(folder, problems.get(folder.id))),
    }));
  }

  /** The normal OIDC flow of the PWA, which comes back here; the login cookie spares the password. */
  protected signIn(): void {
    sessionStorage.setItem(SIGN_IN_KEY, this.requestId!);
    this.auth.rememberReturnUrl(`/consent?requestId=${encodeURIComponent(this.requestId!)}`);
    this.auth.beginAuthorize();
  }

  protected choose(scope: GrantScope): void {
    this.selection.set(scope);
    this.foldersError.set(null);
    this.actionsError.set(null);
  }

  private marked(folder: GrantFolder, problem: GrantFolder['problem']): GrantFolder {
    return problem ? { ...folder, problem } : folder;
  }

  protected async decide(approve: boolean): Promise<void> {
    if (this.busy() || !this.requestId || (approve && !this.canApprove())) return;
    this.busy.set(true);
    this.error.set(null);
    this.foldersError.set(null);
    this.actionsError.set(null);
    const scope = this.selection();
    const person = this.person();
    const version = this.request()?.existingGrant?.version;
    try {
      const { redirectUri } = await firstValueFrom(
        this.api.decide(
          approve
            ? {
                requestId: this.requestId,
                approve,
                scopeNodeIds: sendableFolderIds(scope),
                scopeActions: scope.actions,
                requireOutOfBandApproval: scope.requireApproval,
                ...(version === undefined ? {} : { ifMatch: version }),
              }
            : { requestId: this.requestId, approve, scopeNodeIds: [], scopeActions: [] },
        ),
      );
      if (person !== this.person()) return;
      // Stays busy: the page is being left.
      if (isSameOriginPath(redirectUri)) this.location.assign(redirectUri);
      else this.fatal.set(UNSAFE_ADDRESS);
    } catch (error) {
      if (person !== this.person()) return;
      await this.rejected(toApiError(error));
      this.busy.set(false);
    }
  }

  private async rejected(error: ApiError): Promise<void> {
    if (error.code === 'grant_version_mismatch') {
      // Without a fresh read, what is held is the grant that was replaced: it is not shown as current.
      const person = this.person();
      const reread = await this.load();
      if (person !== this.person()) return;
      this.stale.set(reread);
      this.error.set(
        reread
          ? describeError(error)
          : { text: $localize`El acceso de esta aplicación ha cambiado y no se ha podido volver a leer. Pulsa «Aprobar» para intentarlo otra vez.`, details: [] },
      );
      return;
    }
    const rejection = scopeRejection(error, this.selection());
    if (!rejection) return this.fail(error);
    this.selection.set(rejection.scope);
    this.foldersError.set(rejection.foldersError);
    this.actionsError.set(rejection.actionsError);
  }

  private fail(error: ApiError): void {
    if (error.status === 401) this.fatal.set(LOGIN_EXPIRED);
    else if (error.code === 'consent_request_invalid' || (error.status === 404 && error.code !== 'node_not_found'))
      this.fatal.set(INVALID_REQUEST);
    else this.error.set(describeError(error));
  }
}
