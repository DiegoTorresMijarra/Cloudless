import { DIALOG_DATA, DialogRef } from '@angular/cdk/dialog';
import { ChangeDetectionStrategy, Component, DestroyRef, ElementRef, effect, inject, signal, untracked, viewChild } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { ApiError, toApiError } from '../../core/http/api-error';
import { describeError } from '../../core/http/error-messages';
import { ApprovalsApi } from '../../shared/api/approvals-api';
import { LongText } from '../../shared/ui/long-text';

export interface DecisionData {
  readonly title: string;
  /** Already sanitised. */
  readonly message: string;
  readonly confirmLabel: string;
  readonly confirmId: string;
  readonly cancelLabel: string;
  readonly cancelId: string;
  /** Asks for «Entiendo lo que se va a hacer» before confirming. */
  readonly needsCheck?: boolean;
  /** Reads signals: the question closes once what it is about is no longer what is on screen. */
  readonly stillValid?: () => boolean;
  /** Asks for the password before approving (issue 0306). */
  readonly password?: PasswordStep;
}

export interface PasswordStep {
  readonly targetId: string;
  /** Reads signals: false once the request, the account or the screen changed. */
  readonly stillValid: () => boolean;
  /** Sends the approval with the proof. */
  readonly send: (proof: string) => Promise<unknown>;
  /** Why it is being asked again. */
  readonly initialError?: string;
}

/** `true`/`false` without password; with it, the approval under way or why there is none. */
export type DecisionResult = boolean | { readonly sent: Promise<unknown> } | { readonly notice: string };

/**
 * Last question before approving, rejecting or leaving. The password and the proof live only here: the password stays in
 * its input until it is sent and the proof goes straight to `send`; neither is kept.
 */
@Component({
  selector: 'app-approval-dialog',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [LongText],
  template: `
    <div class="dc-dialog">
      <h2 id="approval-dialog-title">{{ data.title }}</h2>
      <app-long-text id="approval-dialog-message" class="mt-2" i18n-label label="Lo que se decide" [value]="data.message" />
      @if (data.needsCheck) {
        <label class="dc-touch mt-4 flex items-center gap-2">
          <input type="checkbox" data-testid="understood" [checked]="understood()" (change)="toggle($event)" />
          <span i18n>Entiendo lo que se va a hacer</span>
        </label>
      }
      <form (submit)="submit($event)">
        @if (data.password) {
          <div class="dc-field mt-4">
            <p i18n id="approval-password-hint">Para aprobar esta operación tienes que volver a escribir tu contraseña</p>
            <label i18n class="dc-label" for="approval-password">Contraseña</label>
            <input
              #password
              class="dc-input"
              id="approval-password"
              type="password"
              autocomplete="current-password"
              data-testid="password"
              [attr.aria-describedby]="error() ? 'approval-password-error approval-password-hint' : 'approval-password-hint'"
              [attr.aria-invalid]="error() ? true : null"
              (input)="typed()"
            />
            <div role="alert">
              @if (error()) {
                <p class="dc-warning mt-2" id="approval-password-error" data-testid="password-error">{{ error() }}</p>
              }
            </div>
          </div>
        }
        <div class="mt-6 flex flex-wrap justify-end gap-3">
          <button type="button" class="dc-button dc-button-secondary" [attr.data-testid]="data.cancelId" (click)="answer(false)">{{ data.cancelLabel }}</button>
          <button type="submit" class="dc-button dc-button-primary" [attr.data-testid]="data.confirmId" [disabled]="!ready()">
            {{ data.confirmLabel }}
          </button>
        </div>
      </form>
    </div>
  `,
})
export class ApprovalDialog {
  protected readonly data = inject<DecisionData>(DIALOG_DATA);
  private readonly ref = inject<DialogRef<DecisionResult>>(DialogRef);
  private readonly api = inject(ApprovalsApi);
  private readonly destroyRef = inject(DestroyRef);
  private readonly field = viewChild<ElementRef<HTMLInputElement>>('password');
  protected readonly understood = signal(false);
  private readonly filled = signal(false);
  private readonly busy = signal(false);
  protected readonly error = signal(this.data.password?.initialError ?? '');

  constructor() {
    // Also covers Escape, the backdrop and the Session being lost, which close every dialog.
    this.destroyRef.onDestroy(() => this.empty());
    effect(() => {
      const stillValid = this.data.stillValid ?? this.data.password?.stillValid;
      if (stillValid && !stillValid()) untracked(() => this.answer(false));
    });
  }

  protected ready(): boolean {
    return (!this.data.needsCheck || this.understood()) && (!this.data.password || (this.filled() && !this.busy()));
  }

  protected toggle(event: Event): void {
    this.understood.set((event.target as HTMLInputElement).checked);
  }

  protected typed(): void {
    this.filled.set((this.field()?.nativeElement.value ?? '') !== '');
  }

  protected answer(confirmed: boolean): void {
    this.empty();
    this.ref.close(confirmed);
  }

  protected submit(event: Event): void {
    event.preventDefault();
    if (!this.ready()) return;
    const step = this.data.password;
    if (!step) return this.answer(true);
    const password = this.field()!.nativeElement.value;
    this.empty();
    if (!step.stillValid()) return this.answer(false);
    this.busy.set(true);
    this.error.set('');
    this.api
      .reauthenticate(password, step.targetId)
      .pipe(takeUntilDestroyed(this.destroyRef))
      .subscribe({
        next: ({ reauthProof }) => {
          // Changed while the password was being checked: the approval is not sent.
          if (!step.stillValid()) return this.answer(false);
          this.ref.close({ sent: step.send(reauthProof) });
        },
        error: (error) => this.refused(toApiError(error)),
      });
  }

  private refused(error: ApiError): void {
    this.busy.set(false);
    if (error.code === 'account_locked') {
      this.ref.close({ notice: lockedText(error.retryAfterSeconds) });
      return;
    }
    this.error.set(error.code === 'invalid_current_password' ? $localize`Contraseña incorrecta` : describeError(error).text);
    this.field()?.nativeElement.focus();
  }

  private empty(): void {
    const input = this.field()?.nativeElement;
    if (input) input.value = '';
    this.filled.set(false);
  }
}

function lockedText(seconds: number | null): string {
  if (seconds === null) return $localize`Tu cuenta está bloqueada temporalmente; vuelve a intentarlo más tarde`;
  const minutes = Math.max(1, Math.ceil(seconds / 60));
  return minutes === 1
    ? $localize`Tu cuenta está bloqueada temporalmente; vuelve a intentarlo en 1 minuto`
    : $localize`Tu cuenta está bloqueada temporalmente; vuelve a intentarlo en ${minutes} minutos`;
}
