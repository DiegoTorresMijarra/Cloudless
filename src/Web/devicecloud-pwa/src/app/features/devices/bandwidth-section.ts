import { ChangeDetectionStrategy, Component, computed, effect, inject, input, signal, untracked } from '@angular/core';
import { firstValueFrom } from 'rxjs';
import { ConnectivityService } from '../../core/connectivity/connectivity.service';
import { toApiError } from '../../core/http/api-error';
import { describeError } from '../../core/http/error-messages';
import { BackupApi, DeviceSettings } from '../../shared/api/backup-api';
import { Button } from '../../shared/ui/button';
import { MAX_BYTES_PER_SECOND, MIN_BYTES_PER_SECOND, PRESETS, mbitText, parseMbit } from './bandwidth';

const NONE = 'none';
const OTHER = 'other';

/**
 * «Límite de subida» of a Device (issue 0211). Only its owner changes it; the superadmin and the managing admin read
 * it. The form keeps what the user chose when saving fails, also after reloading the value changed by someone else.
 */
@Component({
  selector: 'app-bandwidth-section',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [Button],
  template: `
    <section class="dc-card" aria-labelledby="bandwidth-title" data-testid="bandwidth-section">
      <h2 id="bandwidth-title" class="text-lg font-semibold" i18n>Límite de subida</h2>
      <p class="dc-hint mt-1" i18n>El límite lo aplica solo el agente, para no saturar la conexión de casa.</p>
      <p class="dc-hint" i18n>El agente lo aplica en su siguiente consulta (unos minutos).</p>
      @if (loadError()) {
        <p class="dc-alert mt-2" role="alert">{{ loadError() }}</p>
      }
      @if (settings()) {
        <p class="mt-2" data-testid="bandwidth-current"><ng-container i18n>Límite actual:</ng-container> {{ currentText() }}</p>
        @if (editable()) {
          <form class="mt-3 flex flex-col items-start gap-3" novalidate (submit)="save($event)">
            <label class="flex flex-col gap-1">
              <span class="font-medium" i18n>Límite</span>
              <select class="dc-input" (change)="choose($event)">
                <option value="none" [selected]="choice() === 'none'" i18n>Sin límite</option>
                @for (preset of presets; track preset) {
                  <option [value]="preset" [selected]="choice() === '' + preset">{{ preset }} {{ unit }}</option>
                }
                <option value="other" [selected]="choice() === 'other'" i18n>Otro</option>
              </select>
            </label>
            @if (choice() === 'other') {
              <div class="flex flex-col gap-1">
                <label class="font-medium" for="bandwidth-other">{{ unit }}</label>
                <input
                  id="bandwidth-other"
                  class="dc-input"
                  type="text"
                  inputmode="decimal"
                  autocomplete="off"
                  [value]="typed()"
                  [attr.aria-invalid]="invalid() ? 'true' : null"
                  [attr.aria-describedby]="invalid() ? 'bandwidth-invalid' : null"
                  (input)="type($event)"
                />
                @if (invalid()) {
                  <p class="dc-alert" id="bandwidth-invalid" data-testid="bandwidth-invalid" role="alert">{{ invalid() }}</p>
                }
              </div>
            }
            <button dcButton type="submit" [disabled]="!online()" [attr.aria-disabled]="busy() ? 'true' : null" i18n>Guardar límite</button>
          </form>
          @if (saveError()) {
            <p class="dc-alert mt-2" role="alert">{{ saveError() }}</p>
          }
          @if (conflict()) {
            <button dcButton variant="secondary" type="button" class="mt-2" (click)="reload()" i18n>Recargar</button>
          }
          <p class="mt-2" role="status">{{ status() }}</p>
        } @else {
          <p class="dc-hint mt-1" i18n>Solo el propietario puede cambiarlo.</p>
        }
      }
    </section>
  `,
})
export class BandwidthSection {
  private readonly api = inject(BackupApi);
  protected readonly online = inject(ConnectivityService).online;
  readonly deviceId = input.required<string>();
  readonly editable = input(false);
  protected readonly presets = PRESETS;
  /** A unit symbol: not translated. */
  protected readonly unit = 'Mbit/s';

  protected readonly settings = signal<DeviceSettings | null>(null);
  protected readonly choice = signal(NONE);
  protected readonly typed = signal('');
  protected readonly busy = signal(false);
  protected readonly loadError = signal<string | null>(null);
  protected readonly invalid = signal<string | null>(null);
  protected readonly saveError = signal<string | null>(null);
  protected readonly conflict = signal(false);
  protected readonly status = signal('');
  protected readonly currentText = computed(() => {
    const limit = this.settings()?.uploadBandwidthLimitBytesPerSecond ?? null;
    return limit === null ? $localize`Sin límite` : `${mbitText(limit)} Mbit/s`;
  });

  /** Changes with the Device: answers of the previous one are dropped. */
  private generation = 0;

  constructor() {
    effect(() => {
      this.deviceId();
      untracked(() => void this.start());
    });
  }

  protected choose(event: Event): void {
    this.choice.set((event.target as HTMLSelectElement).value);
    this.clear();
  }

  protected type(event: Event): void {
    this.typed.set((event.target as HTMLInputElement).value);
    this.invalid.set(null);
  }

  protected async save(event: Event): Promise<void> {
    event.preventDefault();
    const settings = this.settings();
    if (!settings || !this.editable() || !this.online() || this.busy()) return;
    this.clear();
    let limit: number | null = null;
    if (this.choice() !== NONE) {
      const parsed = parseMbit(this.choice() === OTHER ? this.typed() : this.choice());
      if ('error' in parsed) {
        this.invalid.set(invalidText(parsed.error));
        return;
      }
      limit = parsed.bytes;
    }
    const generation = this.generation;
    this.busy.set(true);
    try {
      await firstValueFrom(this.api.updateDeviceSettings(this.deviceId(), limit, settings.version));
      if (generation !== this.generation) return;
      this.status.set($localize`Límite guardado.`);
      // The answer has no body: the new version is read.
      await this.read(generation);
    } catch (error) {
      if (generation !== this.generation) return;
      const apiError = toApiError(error);
      this.conflict.set(apiError.status === 412);
      this.saveError.set(apiError.status === 412 ? $localize`Alguien lo cambió: recarga` : describeError(apiError).text);
    } finally {
      if (generation === this.generation) this.busy.set(false);
    }
  }

  /** Reads the value changed elsewhere without touching the form. */
  protected async reload(): Promise<void> {
    this.clear();
    const generation = this.generation;
    if (await this.read(generation)) {
      this.status.set($localize`Se ha recargado el valor actual; tu elección sigue en el formulario: guarda para aplicarla.`);
    }
  }

  private async start(): Promise<void> {
    const generation = ++this.generation;
    this.settings.set(null);
    this.choice.set(NONE);
    this.typed.set('');
    this.busy.set(false);
    this.clear();
    if (!(await this.read(generation))) return;
    const limit = this.settings()!.uploadBandwidthLimitBytesPerSecond;
    if (limit === null) return;
    const text = mbitText(limit);
    if (PRESETS.includes(Number(text))) {
      this.choice.set(text);
    } else {
      this.choice.set(OTHER);
      this.typed.set(text);
    }
  }

  private async read(generation: number): Promise<boolean> {
    this.loadError.set(null);
    try {
      const settings = await firstValueFrom(this.api.deviceSettings(this.deviceId()));
      if (generation !== this.generation) return false;
      this.settings.set(settings);
      return true;
    } catch (error) {
      if (generation === this.generation) this.loadError.set(describeError(toApiError(error)).text);
      return false;
    }
  }

  private clear(): void {
    this.invalid.set(null);
    this.saveError.set(null);
    this.conflict.set(false);
    this.status.set('');
  }
}

function invalidText(error: 'format' | 'below' | 'above'): string {
  if (error === 'below') return $localize`El mínimo es ${mbitText(MIN_BYTES_PER_SECOND)}:min: Mbit/s`;
  if (error === 'above') return $localize`El máximo es ${mbitText(MAX_BYTES_PER_SECOND)}:max: Mbit/s`;
  return $localize`Escribe un número de Mbit/s, por ejemplo 2,5`;
}
