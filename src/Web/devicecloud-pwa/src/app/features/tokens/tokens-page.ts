import { DOCUMENT } from '@angular/common';
import { ChangeDetectionStrategy, Component, inject, signal } from '@angular/core';
import { FormArray, FormControl, NonNullableFormBuilder, ReactiveFormsModule } from '@angular/forms';
import { Observable, firstValueFrom } from 'rxjs';
import { ApiError, toApiError } from '../../core/http/api-error';
import { UserMessage, describeError } from '../../core/http/error-messages';
import { TOKEN_ACTIONS, TokenApi, TokenKind, TokenSummary } from '../../shared/api/token-api';
import { AppDialogs } from '../../shared/ui/app-dialogs';
import { FormError } from '../../shared/ui/form-error';
import { TokenList } from '../../shared/tokens/token-list';
import {
  TOKEN_ACTION_LABELS,
  TOKEN_DEFAULT_DAYS,
  TOKEN_KIND_LABELS,
  TOKEN_MAX_DAYS,
  TokenFormErrors,
  dateAfter,
  expiresAtOf,
  parseNodeIds,
  validateTokenForm,
} from '../../shared/tokens/token-form-rules';

/**
 * `/tokens`: the user's own Tokens (issue 0037). Issues one with a name, a kind, the actions of the catalog that a Token
 * may carry, the Nodes and a mandatory expiry; its secret goes straight from the response to a one-time dialog and is
 * never kept. Revokes after confirming.
 */
@Component({
  selector: 'app-tokens-page',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [ReactiveFormsModule, FormError, TokenList],
  template: `
    <h1 i18n>Tokens</h1>
    <p i18n class="dc-hint mt-1">Credenciales para scripts y asistentes de IA, limitadas a unos Nodos, unas acciones y una fecha de caducidad.</p>

    @if (status(); as status) {
      <p role="status" class="dc-status mt-4">{{ status }}</p>
    }

    <section class="dc-card mt-6" aria-labelledby="token-form-title">
      <h2 i18n id="token-form-title">Emitir un Token</h2>
      <form class="mt-4 flex max-w-xl flex-col gap-4" [formGroup]="form" (ngSubmit)="issue()" novalidate [attr.aria-busy]="busy()">
        <div class="dc-field">
          <label i18n class="dc-label" for="token-name">Nombre</label>
          <input
            class="dc-input"
            id="token-name"
            type="text"
            formControlName="name"
            maxlength="100"
            autocomplete="off"
            required
            [attr.aria-invalid]="errors().name ? true : null"
            [attr.aria-describedby]="errors().name ? 'token-name-error' : null"
          />
          @if (errors().name; as message) {
            <p class="dc-field-error" id="token-name-error">{{ message }}</p>
          }
        </div>

        <div class="dc-field">
          <label i18n class="dc-label" for="token-kind">Tipo</label>
          <select class="dc-input" id="token-kind" formControlName="kind">
            @for (kind of kinds; track kind) {
              <option [value]="kind">{{ kindLabels[kind] }}</option>
            }
          </select>
        </div>

        <fieldset
          class="dc-field"
          formArrayName="actions"
          [attr.aria-invalid]="errors().actions ? true : null"
          [attr.aria-describedby]="errors().actions ? 'token-actions-error' : null"
        >
          <legend i18n class="dc-label">Acciones permitidas</legend>
          <div class="mt-1 grid gap-2 sm:grid-cols-2">
            @for (action of actions; track action; let i = $index) {
              <label class="flex min-h-11 items-center gap-2">
                <input type="checkbox" class="size-5" [formControlName]="i" [attr.data-action]="action" />
                <span>{{ actionLabels[action] }} ({{ action }})</span>
              </label>
            }
          </div>
          @if (errors().actions; as message) {
            <p class="dc-field-error" id="token-actions-error">{{ message }}</p>
          }
        </fieldset>

        <div class="dc-field">
          <label i18n class="dc-label" for="token-node-ids">Identificadores de Nodo</label>
          <textarea
            class="dc-input font-mono text-sm"
            id="token-node-ids"
            rows="3"
            formControlName="nodeIds"
            spellcheck="false"
            autocapitalize="none"
            required
            [attr.aria-invalid]="errors().nodeIds ? true : null"
            [attr.aria-describedby]="errors().nodeIds ? 'token-node-ids-hint token-node-ids-error' : 'token-node-ids-hint'"
          ></textarea>
          <p i18n class="dc-hint" id="token-node-ids-hint">Uno por línea. El Token solo podrá actuar sobre esos Nodos y lo que contienen.</p>
          @if (errors().nodeIds; as message) {
            <p class="dc-field-error" id="token-node-ids-error">{{ message }}</p>
          }
        </div>

        <div class="dc-field">
          <label i18n class="dc-label" for="token-expires-on">Caduca el</label>
          <input
            class="dc-input self-start"
            id="token-expires-on"
            type="date"
            formControlName="expiresOn"
            required
            [min]="minDate()"
            [max]="maxDate()"
            [attr.aria-invalid]="errors().expiresOn ? true : null"
            [attr.aria-describedby]="errors().expiresOn ? 'token-expires-on-hint token-expires-on-error' : 'token-expires-on-hint'"
          />
          <p i18n class="dc-hint" id="token-expires-on-hint">Como mucho dentro de {{ maxDays }} días.</p>
          @if (errors().expiresOn; as message) {
            <p class="dc-field-error" id="token-expires-on-error">{{ message }}</p>
          }
        </div>

        <app-form-error [message]="error()" />
        <button i18n class="dc-button dc-button-primary self-start" type="submit" [disabled]="busy()">Emitir el Token</button>
      </form>
    </section>

    <section class="mt-6" aria-labelledby="tokens-list-title">
      <h2 i18n id="tokens-list-title">Tus Tokens</h2>
      <div class="mt-4">
        <app-token-list [tokens]="tokens()" [busy]="busy()" (revoke)="revoke($event)" />
      </div>
    </section>
  `,
})
export class TokensPage {
  private readonly api = inject(TokenApi);
  private readonly dialogs = inject(AppDialogs);
  private readonly forms = inject(NonNullableFormBuilder);
  private readonly document = inject(DOCUMENT);

  protected readonly kinds: readonly TokenKind[] = ['api_key', 'ai'];
  protected readonly kindLabels = TOKEN_KIND_LABELS;
  protected readonly actions = TOKEN_ACTIONS;
  protected readonly actionLabels = TOKEN_ACTION_LABELS;
  protected readonly maxDays = TOKEN_MAX_DAYS;

  protected readonly form = this.forms.group({
    name: '',
    kind: this.forms.control<TokenKind>('api_key'),
    actions: new FormArray(TOKEN_ACTIONS.map(() => new FormControl(false, { nonNullable: true }))),
    nodeIds: '',
    expiresOn: dateAfter(new Date(), TOKEN_DEFAULT_DAYS),
  });

  protected readonly tokens = signal<readonly TokenSummary[]>([]);
  protected readonly busy = signal(false);
  protected readonly status = signal<string | null>(null);
  protected readonly error = signal<UserMessage | null>(null);
  protected readonly errors = signal<TokenFormErrors>({});
  protected readonly minDate = signal(dateAfter(new Date(), 1));
  protected readonly maxDate = signal(dateAfter(new Date(), TOKEN_MAX_DAYS));

  constructor() {
    void this.load();
  }

  protected async issue(): Promise<void> {
    if (this.busy()) return;
    const raw = this.form.getRawValue();
    const value = {
      name: raw.name,
      kind: raw.kind,
      actions: TOKEN_ACTIONS.filter((_, i) => raw.actions[i]),
      nodeIds: raw.nodeIds,
      expiresOn: raw.expiresOn,
    };
    const now = new Date();
    const errors = validateTokenForm(value, now);
    this.errors.set(errors);
    if (Object.keys(errors).length > 0) {
      this.focusFirstInvalid(errors);
      return;
    }

    const result = await this.call(
      this.api.issue({
        name: value.name.trim(),
        kind: value.kind,
        scopeNodeIds: parseNodeIds(value.nodeIds),
        scopeActions: value.actions,
        expiresAt: expiresAtOf(value.expiresOn, now),
      }),
    );
    if (result === null) return;
    const issued = result.value;
    await this.dialogs.showOneTimeLink({
      title: $localize`Token «${issued.name}»`,
      label: $localize`Token`,
      url: issued.token,
      expiresAt: issued.expiresAt,
      notice: $localize`Copia el token y guárdalo en el programa que lo vaya a usar. No se volverá a mostrar: si lo pierdes, revócalo y emite otro.`,
      copyLabel: $localize`Copiar el token`,
      copiedText: $localize`Token copiado`,
    });
    this.resetForm();
    await this.reloadAnnouncing($localize`Token emitido`);
  }

  protected async revoke(token: TokenSummary): Promise<void> {
    const confirmed = await this.dialogs.confirm({
      title: $localize`¿Revocar el Token «${token.name}»?`,
      message: $localize`Dejará de funcionar en cuanto lo confirmes. No se puede deshacer.`,
      confirmLabel: $localize`Revocar`,
    });
    if (!confirmed) return;
    if ((await this.call(this.api.revoke(token.id))) === null) return;
    await this.reloadAnnouncing($localize`Token revocado`);
  }

  private resetForm(): void {
    this.form.reset({
      name: '',
      kind: 'api_key',
      actions: TOKEN_ACTIONS.map(() => false),
      nodeIds: '',
      expiresOn: dateAfter(new Date(), TOKEN_DEFAULT_DAYS),
    });
    this.errors.set({});
    this.minDate.set(dateAfter(new Date(), 1));
    this.maxDate.set(dateAfter(new Date(), TOKEN_MAX_DAYS));
  }

  private focusFirstInvalid(errors: TokenFormErrors): void {
    const id = errors.name
      ? 'token-name'
      : errors.actions
        ? null
        : errors.nodeIds
          ? 'token-node-ids'
          : 'token-expires-on';
    const target = id ? this.document.getElementById(id) : this.document.querySelector<HTMLInputElement>('input[data-action]');
    target?.focus();
  }

  private async reloadAnnouncing(done: string): Promise<void> {
    await this.load();
    if (this.error() === null) this.status.set(done);
  }

  private async call<T>(action: Observable<T>): Promise<{ value: T } | null> {
    if (this.busy()) return null;
    this.busy.set(true);
    this.status.set(null);
    this.error.set(null);
    let failure: ApiError | null = null;
    try {
      return { value: await firstValueFrom(action, { defaultValue: undefined as T }) };
    } catch (error) {
      failure = toApiError(error);
      this.error.set(describeError(failure));
      return null;
    } finally {
      this.busy.set(false);
      if (failure?.status === 404 || failure?.status === 409) await this.load();
    }
  }

  private async load(): Promise<void> {
    try {
      this.tokens.set(await firstValueFrom(this.api.list({ includeRevoked: true })));
    } catch (error) {
      this.error.set(describeError(toApiError(error)));
    }
  }
}
