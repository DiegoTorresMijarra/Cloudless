import { ChangeDetectionStrategy, Component, OnInit, input, output, signal } from '@angular/core';
import { FormControl, FormGroup, ReactiveFormsModule } from '@angular/forms';
import { OAuthClientData } from '../../../shared/api/oauth-client-api';

/** Scopes the server accepts when registering a client (identity.md section 6.8). */
export const OAUTH_SCOPES = ['openid', 'profile', 'offline_access', 'dc.api'] as const;

const SCOPE_LABELS: ReadonlyMap<string, string> = new Map([
  ['openid', $localize`Identificar al usuario`],
  ['profile', $localize`Ver su perfil`],
  ['offline_access', $localize`Seguir conectada sin el usuario`],
  ['dc.api', $localize`Usar la API en su nombre`],
]);

export interface ClientFieldErrors {
  readonly name?: string;
  readonly uris?: string;
  readonly scopes?: string;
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
          [attr.aria-invalid]="errors().uris ? true : null"
          [attr.aria-describedby]="
            idPrefix() +
            '-client-uris-hint' +
            (errors().uris ? ' ' + idPrefix() + '-client-uris-error' : '')
          "
        ></textarea>
        <p i18n class="dc-hint" [id]="idPrefix() + '-client-uris-hint'">
          Una por línea: https, o http solo en 127.0.0.1 o localhost (sirve cualquier puerto).
        </p>
        @if (errors().uris; as message) {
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
                [attr.aria-invalid]="errors().scopes ? true : null"
                [attr.aria-describedby]="
                  errors().scopes ? idPrefix() + '-client-scopes-error' : null
                "
              />
              <span>{{ label(scope) }} ({{ scope }})</span>
            </label>
          }
        </div>
        @if (errors().scopes; as message) {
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
    const allowed: readonly string[] = initial?.allowedScopes ?? OAUTH_SCOPES;
    this.form.setValue({
      name: initial?.displayName ?? '',
      uris: initial?.redirectUris.join('\n') ?? '',
      scopes: Object.fromEntries(this.scopes().map((scope) => [scope, allowed.includes(scope)])),
    });
  }

  protected label(scope: string): string {
    return SCOPE_LABELS.get(scope) ?? scope;
  }

  protected send(): void {
    const { name, uris, scopes } = this.form.getRawValue();
    this.save.emit({
      displayName: name.trim(),
      redirectUris: uris
        .split('\n')
        .map((uri) => uri.trim())
        .filter((uri) => uri !== ''),
      allowedScopes: this.scopes().filter((scope) => scopes[scope]),
    });
  }
}
