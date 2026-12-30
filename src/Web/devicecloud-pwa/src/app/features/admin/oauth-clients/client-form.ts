import { ChangeDetectionStrategy, Component, OnInit, input, output, signal } from '@angular/core';
import { FormControl, FormGroup, ReactiveFormsModule } from '@angular/forms';
import { CONFIDENTIAL_LOOPBACK_TEXT } from '../../../core/http/error-messages';
import { OAuthClientData, OAuthClientType } from '../../../shared/api/oauth-client-api';

/** Scopes checked in a new registration. */
const DEFAULT_SCOPES = ['openid', 'profile', 'offline_access', 'dc.api'] as const;

/** Scopes the server accepts when registering a client (identity.md sections 6.8 and 15.3). */
export const OAUTH_SCOPES = [...DEFAULT_SCOPES, 'dc.mcp'] as const;

const SCOPE_LABELS: ReadonlyMap<string, string> = new Map([
  ['openid', $localize`Identificar al usuario`],
  ['profile', $localize`Ver su perfil`],
  ['offline_access', $localize`Seguir conectada sin el usuario`],
  ['dc.api', $localize`Usar la API en su nombre`],
  ['dc.mcp', $localize`Usar Device Cloud como herramienta de una IA`],
]);

export interface ClientFieldErrors {
  readonly name?: string;
  readonly uris?: string;
  readonly scopes?: string;
  readonly type?: string;
}

/** The hosts a confidential client cannot use, whatever the scheme and the port (identity.md section 15.9). */
const LOOPBACK_HOSTS: ReadonlySet<string> = new Set(['127.0.0.1', '[::1]', 'localhost']);

function isLoopback(uri: string): boolean {
  try {
    return LOOPBACK_HOSTS.has(new URL(uri).hostname);
  } catch {
    // Not a URL: the server says so.
    return false;
  }
}

export function clientTypeName(type: OAuthClientType | undefined): string {
  return type === 'confidential' ? $localize`Confidencial` : $localize`Público`;
}

/** Fields of a third-party OAuth client, for the registration and the edit (issue 0038). The server validates them. */
@Component({
  selector: 'app-client-form',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [ReactiveFormsModule],
  template: `
    <form
      class="flex max-w-xl flex-col gap-4"
      [formGroup]="form"
      (ngSubmit)="send()"
      novalidate
      [attr.aria-busy]="busy()"
    >
      @if (initial()) {
        <div class="dc-field">
          <label i18n class="dc-label" [for]="idPrefix() + '-client-type'">Tipo de cliente</label>
          <input
            class="dc-input"
            type="text"
            readonly
            [id]="idPrefix() + '-client-type'"
            [value]="typeName(initial()?.clientType)"
            [attr.aria-invalid]="errors().type ? true : null"
            [attr.aria-describedby]="errors().type ? idPrefix() + '-client-type-error' : null"
          />
          @if (errors().type; as message) {
            <p class="dc-field-error" [id]="idPrefix() + '-client-type-error'">{{ message }}</p>
          }
        </div>
      } @else {
        <fieldset class="dc-field">
          <legend i18n class="dc-label">Tipo de cliente</legend>
          <label class="flex min-h-11 items-center gap-2">
            <input
              type="radio"
              class="size-5 shrink-0"
              formControlName="type"
              value="public"
              [id]="idPrefix() + '-client-type-public'"
            />
            <span i18n
              >Público (aplicaciones de escritorio o de línea de órdenes, sin secreto)</span
            >
          </label>
          <label class="flex min-h-11 items-center gap-2">
            <input
              type="radio"
              class="size-5 shrink-0"
              formControlName="type"
              value="confidential"
              [id]="idPrefix() + '-client-type-confidential'"
            />
            <span i18n
              >Confidencial (servicios web que guardan un secreto, como el conector de
              claude.ai)</span
            >
          </label>
        </fieldset>
      }

      <div class="dc-field">
        <label i18n class="dc-label" [for]="idPrefix() + '-client-name'">Nombre visible</label>
        <input
          class="dc-input"
          type="text"
          formControlName="name"
          autocomplete="off"
          required
          [id]="idPrefix() + '-client-name'"
          [attr.aria-invalid]="errors().name ? true : null"
          [attr.aria-describedby]="errors().name ? idPrefix() + '-client-name-error' : null"
        />
        @if (errors().name; as message) {
          <p class="dc-field-error" [id]="idPrefix() + '-client-name-error'">{{ message }}</p>
        }
      </div>

      <div class="dc-field">
        <label i18n class="dc-label" [for]="idPrefix() + '-client-uris'"
          >Direcciones de retorno</label
        >
        <textarea
          class="dc-input font-mono text-sm"
          rows="3"
          formControlName="uris"
          spellcheck="false"
          autocapitalize="none"
          required
          [id]="idPrefix() + '-client-uris'"
          [attr.aria-invalid]="urisError() ? true : null"
          [attr.aria-describedby]="
            idPrefix() +
            '-client-uris-hint' +
            (urisError() ? ' ' + idPrefix() + '-client-uris-error' : '')
          "
        ></textarea>
        <p class="dc-hint" [id]="idPrefix() + '-client-uris-hint'">
          @if (confidential()) {
            <ng-container i18n
              >Una por línea, siempre https: 127.0.0.1, [::1] y localhost no se
              admiten.</ng-container
            >
          } @else {
            <ng-container i18n
              >Una por línea: https, o http solo en 127.0.0.1 o localhost (sirve cualquier
              puerto).</ng-container
            >
          }
        </p>
        @if (urisError(); as message) {
          <p class="dc-field-error" [id]="idPrefix() + '-client-uris-error'">{{ message }}</p>
        }
      </div>

      <fieldset class="dc-field">
        <legend i18n class="dc-label">Alcances permitidos</legend>
        <div class="mt-1 grid gap-2 sm:grid-cols-2" formGroupName="scopes">
          @for (scope of scopes(); track scope) {
            <label class="flex min-h-11 items-center gap-2">
              <input
                type="checkbox"
                class="size-5"
                [formControlName]="scope"
                [id]="idPrefix() + '-client-scope-' + scope"
                [attr.aria-invalid]="scopesError() ? true : null"
                [attr.aria-describedby]="scopesError() ? idPrefix() + '-client-scopes-error' : null"
              />
              <span>{{ label(scope) }} ({{ scope }})</span>
            </label>
          }
        </div>
        @if (scopesError(); as message) {
          <p class="dc-field-error" [id]="idPrefix() + '-client-scopes-error'">{{ message }}</p>
        }
      </fieldset>

      <div class="flex flex-wrap gap-3">
        <button class="dc-button dc-button-primary" type="submit" [disabled]="busy()">
          {{ submitLabel() }}
        </button>
        <ng-content />
      </div>
    </form>
  `,
})
export class ClientForm implements OnInit {
  readonly idPrefix = input.required<string>();
  readonly submitLabel = input.required<string>();
  readonly initial = input<OAuthClientData | null>(null);
  readonly errors = input<ClientFieldErrors>({});
  readonly busy = input(false);
  readonly save = output<OAuthClientData>();

  protected readonly scopes = signal<readonly string[]>(OAUTH_SCOPES);
  protected readonly form = new FormGroup({
    type: new FormControl<OAuthClientType>('public', { nonNullable: true }),
    name: new FormControl('', { nonNullable: true }),
    uris: new FormControl('', { nonNullable: true }),
    scopes: new FormGroup<Record<string, FormControl<boolean>>>({}),
  });

  ngOnInit(): void {
    // A scope of the client that this screen does not know is kept: saving must not remove it silently.
    this.scopes.set([
      ...new Set<string>([...OAUTH_SCOPES, ...(this.initial()?.allowedScopes ?? [])]),
    ]);
    for (const scope of this.scopes())
      this.form.controls.scopes.addControl(scope, new FormControl(false, { nonNullable: true }));
    this.reset();
  }

  reset(): void {
    const initial = this.initial();
    const allowed: readonly string[] = initial?.allowedScopes ?? DEFAULT_SCOPES;
    this.form.setValue({
      type: initial?.clientType ?? 'public',
      name: initial?.displayName ?? '',
      uris: initial?.redirectUris.join('\n') ?? '',
      scopes: Object.fromEntries(this.scopes().map((scope) => [scope, allowed.includes(scope)])),
    });
  }

  protected label(scope: string): string {
    return SCOPE_LABELS.get(scope) ?? scope;
  }

  protected typeName(type: OAuthClientType | undefined): string {
    return clientTypeName(type);
  }

  protected confidential(): boolean {
    return (this.initial()?.clientType ?? this.form.controls.type.value) === 'confidential';
  }

  /** What is typed is checked before what the server answered to the last attempt. */
  protected urisError(): string | undefined {
    return this.confidential() && this.uris().some(isLoopback)
      ? CONFIDENTIAL_LOOPBACK_TEXT
      : this.errors().uris;
  }

  /** The server refuses both at once: it is said as soon as both are checked. */
  protected scopesError(): string | undefined {
    return this.apiAndMcp()
      ? $localize`dc.api y dc.mcp no pueden ir juntos: deja marcado solo uno`
      : this.errors().scopes;
  }

  private apiAndMcp(): boolean {
    const scopes = this.form.controls.scopes.value;
    return !!scopes['dc.api'] && !!scopes['dc.mcp'];
  }

  private uris(): string[] {
    return this.form.controls.uris.value
      .split('\n')
      .map((uri) => uri.trim())
      .filter((uri) => uri !== '');
  }

  protected send(): void {
    if (this.apiAndMcp() || (this.confidential() && this.uris().some(isLoopback))) return;
    const { type, name, scopes } = this.form.getRawValue();
    this.save.emit({
      ...(!this.initial() && type === 'confidential' ? { clientType: type } : {}),
      displayName: name.trim(),
      redirectUris: this.uris(),
      allowedScopes: this.scopes().filter((scope) => scopes[scope]),
    });
  }
}
