import { ChangeDetectionStrategy, Component, computed, effect, inject, signal, untracked } from '@angular/core';
import { RouterLink } from '@angular/router';
import { UnlinkMode } from '../../shared/native/bridge';
import { DEVICE_CLOUD_BACKUP } from '../../shared/native/shell';
import { Button } from '../../shared/ui/button';
import { FormError } from '../../shared/ui/form-error';
import { injectFocus } from '../../shared/ui/focus';
import { PhoneUnavailable } from './phone-unavailable';
import { ThisPhone } from './this-phone';

const MODES: readonly { readonly value: UnlinkMode; readonly label: string; readonly hint: string }[] = [
  {
    value: 'relink',
    label: $localize`Revincular más tarde`,
    hint: $localize`El Dispositivo queda pendiente de revincular y conserva sus copias.`,
  },
  { value: 'revoke', label: $localize`Revocar`, hint: $localize`El Dispositivo se revoca en el servidor.` },
  {
    value: 'local',
    label: $localize`Solo en este móvil`,
    hint: $localize`Borra la credencial de este móvil sin avisar al servidor. Funciona sin conexión.`,
  },
];

/** «Desvincular este móvil» (`/this-device/unlink`, issue 0247). The confirmation is native: there is none here. */
@Component({
  selector: 'app-unlink-device-page',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [RouterLink, Button, FormError, PhoneUnavailable],
  providers: [ThisPhone],
  template: `
    <h1 i18n tabindex="-1">Desvincular este móvil</h1>
    <div role="status">
      @if (done(); as done) {
        <p i18n class="mt-4">Este móvil ya no está vinculado.</p>
        @if (done === 'local') {
          <p i18n class="mt-2">El servidor no se entera: si sigue en «Dispositivos», revócalo allí.</p>
        }
      }
    </div>
    <app-form-error class="mt-4 block" [message]="message()" />
    @let s = phone.situation();
    @if (done()) {
      <a i18n class="dc-touch mt-4 underline" routerLink="/this-device">Volver a «Este móvil»</a>
    } @else {
      @switch (s.kind) {
        @case ('none') {
          <p i18n class="mt-4">Este móvil no está vinculado.</p>
          <a i18n class="dc-touch mt-2 underline" routerLink="/this-device">Volver a «Este móvil»</a>
        }
        @case ('loading') {
          <app-phone-unavailable [situation]="s" />
        }
        @case ('bridge_error') {
          <app-phone-unavailable [situation]="s" />
        }
        @case ('other_account') {
          <app-phone-unavailable [situation]="s" />
        }
        @case ('unverified') {
          <app-phone-unavailable [situation]="s" />
        }
        @default {
          <fieldset class="mt-4 flex flex-col gap-2">
            <legend i18n class="dc-label">Qué hacer con el Dispositivo</legend>
            @for (option of modes; track option.value) {
              <label class="dc-card dc-touch flex items-start gap-3">
                <input type="radio" name="mode" [value]="option.value" [checked]="mode() === option.value" (change)="mode.set(option.value)" />
                <span>
                  <span class="font-semibold">{{ option.label }}</span>
                  <span class="dc-hint block">{{ option.hint }}</span>
                </span>
              </label>
            }
          </fieldset>
          @if (phone.problem()?.revokeInWeb) {
            <a i18n class="dc-touch mt-2 underline" routerLink="/devices">Revocarlo en «Dispositivos»</a>
          }
          <div class="mt-4 flex flex-wrap gap-3">
            <button i18n dcButton type="button" [disabled]="phone.busy()" (click)="unlink(mode())">Desvincular</button>
            @if (offersLocal()) {
              <button i18n dcButton variant="secondary" type="button" [disabled]="phone.busy()" (click)="unlink('local')">
                Desvincular solo en este móvil
              </button>
            }
          </div>
        }
      }
    }
  `,
})
export class UnlinkDevicePage {
  protected readonly phone = inject(ThisPhone);
  private readonly bridge = inject(DEVICE_CLOUD_BACKUP);

  protected readonly modes = MODES;
  protected readonly mode = signal<UnlinkMode>('relink');
  protected readonly done = signal<UnlinkMode | null>(null);
  /** The server could not be reached or no longer takes the credential: only the local way is left. */
  protected readonly offersLocal = computed(() => {
    const problem = this.phone.problem();
    return problem !== null && (problem.code === 'network' || problem.deadCredential);
  });
  protected readonly message = computed(() => {
    const problem = this.phone.problem();
    if (problem?.code !== 'network') return problem?.message ?? null;
    return { ...problem.message, details: [$localize`El servidor no se entera: si sigue en «Dispositivos», revócalo allí.`] };
  });

  constructor() {
    const focus = injectFocus();
    // The form goes away with what was pressed in it.
    effect(() => {
      if (this.done()) focus('h1');
    });
    effect(() => {
      this.phone.session();
      untracked(() => {
        this.done.set(null);
        this.mode.set('relink');
      });
    });
  }

  protected unlink(mode: UnlinkMode): void {
    void this.phone.run(async (alive) => {
      await this.bridge.unlink({ mode });
      if (alive()) this.done.set(mode);
    });
  }
}
