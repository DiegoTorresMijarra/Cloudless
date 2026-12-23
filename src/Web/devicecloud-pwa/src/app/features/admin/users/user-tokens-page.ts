import { ChangeDetectionStrategy, Component, DestroyRef, inject, signal } from '@angular/core';
import { ActivatedRoute, RouterLink } from '@angular/router';
import { firstValueFrom } from 'rxjs';
import { ApiError, toApiError } from '../../../core/http/api-error';
import { UserMessage, describeError } from '../../../core/http/error-messages';
import { TokenApi, TokenSummary } from '../../../shared/api/token-api';
import { UserAdminApi } from '../../../shared/api/user-admin-api';
import { AppDialogs } from '../../../shared/ui/app-dialogs';
import { FormError } from '../../../shared/ui/form-error';
import { TokenList } from '../../../shared/tokens/token-list';

/**
 * `/admin/users/:id/tokens`: the Tokens of a user for admin and superadmin (issue 0037, Q19). They can only be revoked:
 * a Token is issued by its owner. The server decides who is manageable.
 */
@Component({
  selector: 'app-user-tokens-page',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [RouterLink, FormError, TokenList],
  template: `
    <p><a i18n [routerLink]="['/admin/users', id()]">Volver a {{ displayName() ?? accountFallback }}</a></p>
    <h1 class="mt-2">{{ title() }}</h1>

    @if (status(); as status) {
      <p role="status" class="dc-status mt-4">{{ status }}</p>
    }
    <div class="mt-4">
      <app-form-error [message]="error()" />
    </div>

    @if (tokens(); as tokens) {
      <section class="mt-6" aria-labelledby="user-tokens-title">
        <h2 i18n id="user-tokens-title">Tokens emitidos</h2>
        <div class="mt-4">
          <app-token-list [tokens]="tokens" [busy]="busy()" emptyText="Esta cuenta no ha emitido ningún Token." (revoke)="revoke($event)" />
        </div>
      </section>
    }
  `,
})
export class UserTokensPage {
  protected readonly accountFallback = $localize`la cuenta`;
  private readonly api = inject(TokenApi);
  private readonly users = inject(UserAdminApi);
  private readonly dialogs = inject(AppDialogs);

  protected readonly id = signal('');
  protected readonly displayName = signal<string | null>(null);
  protected readonly title = signal($localize`Tokens`);
  protected readonly tokens = signal<readonly TokenSummary[] | null>(null);
  protected readonly busy = signal(false);
  protected readonly status = signal<string | null>(null);
  protected readonly error = signal<UserMessage | null>(null);

  constructor() {
    const subscription = inject(ActivatedRoute).paramMap.subscribe((params) => {
      this.id.set(params.get('id') ?? '');
      this.tokens.set(null);
      this.status.set(null);
      this.error.set(null);
      void this.loadUser();
      void this.load();
    });
    inject(DestroyRef).onDestroy(() => subscription.unsubscribe());
  }

  protected async revoke(token: TokenSummary): Promise<void> {
    if (this.busy()) return;
    const confirmed = await this.dialogs.confirm({
      title: $localize`¿Revocar el Token «${token.name}»?`,
      message: $localize`Dejará de funcionar en cuanto lo confirmes. No se puede deshacer.`,
      confirmLabel: $localize`Revocar`,
    });
    if (!confirmed) return;
    this.busy.set(true);
    this.status.set(null);
    this.error.set(null);
    let failure: ApiError | null = null;
    try {
      await firstValueFrom(this.api.revoke(token.id), { defaultValue: undefined });
    } catch (error) {
      failure = toApiError(error);
      this.error.set(describeError(failure));
    } finally {
      this.busy.set(false);
    }
    if (failure !== null && failure.status !== 404 && failure.status !== 409) return;
    await this.load();
    if (failure === null && this.error() === null) this.status.set($localize`Token revocado`);
  }

  private async loadUser(): Promise<void> {
    try {
      const user = await firstValueFrom(this.users.get(this.id()));
      this.displayName.set(user.displayName);
      this.title.set($localize`Tokens de ${user.displayName}`);
    } catch (error) {
      this.error.set(describeError(toApiError(error)));
    }
  }

  private async load(): Promise<void> {
    try {
      this.tokens.set(await firstValueFrom(this.api.list({ ownerId: this.id(), includeRevoked: true })));
    } catch (error) {
      this.error.set(describeError(toApiError(error)));
    }
  }
}
