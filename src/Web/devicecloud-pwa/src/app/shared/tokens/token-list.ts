import { ChangeDetectionStrategy, Component, input, output } from '@angular/core';
import { TokenSummary } from '../../shared/api/token-api';
import { TOKEN_ACTION_LABELS, TOKEN_KIND_LABELS } from './token-form-rules';

const dateFormat = new Intl.DateTimeFormat('es-ES', { dateStyle: 'medium', timeStyle: 'short' });

export type TokenState = string;

const VALID = $localize`Vigente`;

export function tokenState(token: TokenSummary, now: number = Date.now()): TokenState {
  if (token.revokedAt !== null) return $localize`Revocado`;
  return Date.parse(token.expiresAt) <= now ? $localize`Caducado` : VALID;
}

/** Visible part of a Token: `dc_ak_|dc_ai_` and its prefix. The secret never reaches the list (identity.md 6.7). */
export function tokenPrefix(token: TokenSummary): string {
  return `dc_${token.kind === 'ai' ? 'ai' : 'ak'}_${token.prefix}_…`;
}

/** Tokens of one user (issue 0037): only their prefix, scope, dates and state. Only a valid one can be revoked. */
@Component({
  selector: 'app-token-list',
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    @if (tokens().length === 0) {
      <p class="dc-hint" data-testid="tokens-empty">{{ emptyText() }}</p>
    } @else {
      <ul class="flex flex-col gap-4">
        @for (token of tokens(); track token.id) {
          <li class="dc-card" data-testid="token-row">
            <div class="flex flex-wrap items-center gap-3">
              <h3 class="text-lg font-semibold" [id]="'token-name-' + token.id">{{ token.name }}</h3>
              <span [class]="stateClass(token)" data-testid="token-status">{{ state(token) }}</span>
            </div>
            <dl class="dc-hint mt-2 grid grid-cols-[auto_1fr] gap-x-4 gap-y-1">
              <dt i18n>Tipo</dt>
              <dd>{{ kindLabels[token.kind] }}</dd>
              <dt i18n>Token</dt>
              <dd class="break-all font-mono" data-testid="token-prefix">{{ prefix(token) }}</dd>
              <dt i18n>Acciones</dt>
              <dd>{{ actions(token) }}</dd>
              <dt i18n>Nodos</dt>
              <dd>{{ token.scopeNodeIds.length }}</dd>
              <dt i18n>Emitido</dt>
              <dd>{{ format(token.createdAt) }}</dd>
              <dt i18n>Caduca</dt>
              <dd data-testid="token-expires">{{ format(token.expiresAt) }}</dd>
              <dt i18n>Último uso</dt>
              <dd>{{ token.lastUsedAt ? format(token.lastUsedAt) : never }}</dd>
              @if (token.revokedAt) {
                <dt i18n>Revocado</dt>
                <dd>{{ format(token.revokedAt) }}</dd>
              }
            </dl>
            @if (state(token) === 'Vigente') {
              <div class="mt-4">
                <button i18n class="dc-button dc-button-secondary" type="button" [disabled]="busy()" [attr.aria-describedby]="'token-name-' + token.id" (click)="revoke.emit(token)">Revocar</button>
              </div>
            }
          </li>
        }
      </ul>
    }
  `,
})
export class TokenList {
  protected readonly never = $localize`Nunca`;
  readonly tokens = input.required<readonly TokenSummary[]>();
  readonly busy = input(false);
  readonly emptyText = input($localize`Todavía no has emitido ningún Token.`);
  readonly revoke = output<TokenSummary>();

  protected readonly kindLabels = TOKEN_KIND_LABELS;
  protected readonly state = tokenState;
  protected readonly prefix = tokenPrefix;

  protected actions(token: TokenSummary): string {
    return token.scopeActions.map((a) => TOKEN_ACTION_LABELS[a] ?? a).join(', ');
  }

  protected format(value: string): string {
    return dateFormat.format(new Date(value));
  }

  protected stateClass(token: TokenSummary): string {
    const state = tokenState(token);
    const tone =
      state === VALID
        ? 'border-green-700 text-green-900 dark:border-green-400 dark:text-green-200'
        : 'border-gray-500 text-gray-700 dark:border-gray-400 dark:text-gray-300';
    return `dc-badge ${tone}`;
  }
}
