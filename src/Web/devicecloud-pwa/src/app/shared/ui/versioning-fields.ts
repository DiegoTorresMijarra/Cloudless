import { ChangeDetectionStrategy, Component, input, model } from '@angular/core';
import { MAX_DAYS, MAX_VERSIONS, PolicyText, outOfRange } from './versioning-policy';

/** Fields of a versioning policy, shared by the Space and the folder forms. */
@Component({
  selector: 'app-versioning-fields',
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: { class: 'flex w-full flex-wrap gap-4' },
  template: `
    <label class="dc-touch flex w-full items-center gap-2">
      <input type="checkbox" [id]="prefix() + '-versioning-enabled'" [checked]="value().enabled" (change)="setEnabled($event)" />
      <span i18n>Conservar Versiones anteriores</span>
    </label>
    @for (field of fields; track field.key) {
      <div class="dc-field">
        <label class="dc-label" [for]="prefix() + field.id">{{ field.label }}</label>
        <input
          class="dc-input w-32"
          type="text"
          inputmode="numeric"
          autocomplete="off"
          [id]="prefix() + field.id"
          [value]="value()[field.key]"
          [attr.aria-invalid]="invalid(field.key, field.max)"
          [attr.aria-describedby]="prefix() + field.id + '-hint'"
          (input)="setLimit(field.key, $event)"
        />
        <p class="dc-hint" [class.dc-warning]="invalid(field.key, field.max)" [id]="prefix() + field.id + '-hint'" [attr.data-testid]="prefix() + field.id + '-hint'">
          @if (invalid(field.key, field.max)) {
            <ng-container i18n>Fuera del intervalo: de 1 a {{ field.max }}</ng-container>
          } @else {
            <ng-container i18n>De 1 a {{ field.max }}; vacío, sin límite</ng-container>
          }
        </p>
      </div>
    }
  `,
})
export class VersioningFields {
  /** Prefix of the ids, unique in the page. */
  readonly prefix = input.required<string>();
  readonly value = model.required<PolicyText>();

  protected readonly fields = [
    { key: 'maxVersions', id: '-max-versions', label: $localize`Máximo de Versiones`, max: MAX_VERSIONS },
    { key: 'maxAgeDays', id: '-max-age-days', label: $localize`Máximo de días`, max: MAX_DAYS },
  ] as const;

  protected invalid(key: 'maxVersions' | 'maxAgeDays', max: number): boolean {
    return outOfRange(this.value()[key], max);
  }

  protected setEnabled(event: Event): void {
    const enabled = (event.target as HTMLInputElement).checked;
    this.value.update((value) => ({ ...value, enabled }));
  }

  protected setLimit(key: 'maxVersions' | 'maxAgeDays', event: Event): void {
    const text = (event.target as HTMLInputElement).value;
    this.value.update((value) => ({ ...value, [key]: text }));
  }
}
