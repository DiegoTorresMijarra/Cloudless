import { ChangeDetectionStrategy, Component, computed, input } from '@angular/core';
import { formatBytes } from '../../../shared/ui/format';
import { usageView } from './quota-usage';

/** Figures and bar of one Space or user. The warnings are words: the colour of the bar only repeats them. */
@Component({
  selector: 'app-quota-usage',
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <div class="mt-2 flex flex-wrap gap-x-6 gap-y-1">
      <p i18n>Usado: {{ used() }}</p>
      <p i18n>Reservado: {{ reserved() }}</p>
      <p i18n>Cuota: {{ quota() }}</p>
    </div>
    @if (view().percent !== null) {
      <progress
        class="mt-2 h-3 w-full"
        max="100"
        [class.accent-amber-600]="view().level === 'warning'"
        [class.accent-red-600]="view().level === 'full'"
        [value]="bar()"
        [attr.aria-label]="barLabel()"
      ></progress>
      <p>
        {{ summary() }}
        @if (warning(); as warning) {
          <strong class="ms-2">{{ warning }}</strong>
        }
      </p>
    }
  `,
})
export class QuotaUsage {
  readonly name = input.required<string>();
  readonly usedBytes = input.required<number>();
  readonly reservedBytes = input.required<number>();
  readonly quotaBytes = input.required<number | null>();

  protected readonly view = computed(() => usageView(this.usedBytes(), this.reservedBytes(), this.quotaBytes()));
  protected readonly used = computed(() => formatBytes(this.usedBytes()));
  protected readonly reserved = computed(() => formatBytes(this.reservedBytes()));
  protected readonly quota = computed(() => {
    const bytes = this.quotaBytes();
    return bytes === null ? $localize`sin límite` : formatBytes(bytes);
  });
  protected readonly bar = computed(() => Math.min(this.view().percent ?? 0, 100));
  protected readonly warning = computed(() => {
    const level = this.view().level;
    return level === 'full' ? $localize`Cuota completa` : level === 'warning' ? $localize`Cerca del límite` : null;
  });
  protected readonly summary = computed(() => {
    const { percent, committedPercent } = this.view();
    return percent === committedPercent
      ? $localize`${percent}:percent: % usado`
      : $localize`${percent}:percent: % usado (${committedPercent}:committed: % con lo reservado)`;
  });
  protected readonly barLabel = computed(() => {
    const label = $localize`${this.name()}:name:\: ${this.view().percent}:percent: % de la cuota usado`;
    const warning = this.warning();
    return warning ? `${label}. ${warning}` : label;
  });
}
