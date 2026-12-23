import { ChangeDetectionStrategy, Component, ElementRef, Injector, afterNextRender, computed, inject, input, output, signal, viewChild } from '@angular/core';
import { firstValueFrom } from 'rxjs';
import { toApiError } from '../../../core/http/api-error';
import { UserMessage, describeError } from '../../../core/http/error-messages';
import { ConnectivityService } from '../../../core/connectivity/connectivity.service';
import { RuleViolation, Setting, SettingKind, SettingsApi, ValueSchema, ruleViolations } from '../../../shared/api/settings-api';
import { AppDialogs } from '../../../shared/ui/app-dialogs';
import { Button } from '../../../shared/ui/button';
import { formatDateTime } from '../../../shared/ui/format';
import { SETTING_TEXTS } from './setting-texts';
import { BYTE_UNITS, DURATION_UNITS, Draft, Unit, formatValue, parseDraft, toDraft } from './setting-values';
import { UnitField } from './unit-field';

/** A scalar value has one part (`name` null); a composite one has a part per field. */
interface Part {
  readonly name: string | null;
  readonly id: string;
  readonly label: string;
  readonly kind: SettingKind;
  readonly schema: ValueSchema;
  readonly toggle: boolean;
  /** Units of a size or a duration; null for the other kinds. */
  readonly units: readonly Unit[] | null;
}

function partOf(name: string | null, id: string, label: string, kind: SettingKind, schema: ValueSchema): Part {
  const units = kind === 'Bytes' ? BYTE_UNITS : kind === 'Duration' ? DURATION_UNITS : null;
  return { name, id, label, kind, schema, toggle: kind === 'Boolean', units };
}

const FIELD_LABELS: Readonly<Record<string, string>> = {
  Enabled: $localize`Conservar Versiones`,
  MaxVersions: $localize`Máximo de Versiones`,
  MaxAgeDays: $localize`Antigüedad máxima en días`,
};

/** Cross rules of the server (ids of its catalog), said with the names of this screen. */
const RULES: Readonly<Record<string, string>> = {
  'MaxPatchBytes ≤ MaxFileBytes': $localize`El tamaño de trozo no puede superar el tamaño máximo de fichero`,
  'MaxFileBytes ≤ MaxStagedBytesPerDevice': $localize`El tamaño máximo de fichero no puede superar el espacio temporal por Dispositivo`,
  'MaxFileBytes ≤ MaxStagedBytesPerUser': $localize`El tamaño máximo de fichero no puede superar el espacio temporal por usuario`,
};

/** One business setting: what it is worth and where that comes from, and its editor (issue 0167). */
@Component({
  selector: 'app-setting-card',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [Button, UnitField],
  host: {
    class: 'dc-card flex flex-col gap-3',
    'data-testid': 'setting-row',
    '[attr.data-key]': 'setting().key',
  },
  template: `
    <div>
      <h3 class="font-medium">{{ name() }}</h3>
      @if (description(); as description) {
        <p class="dc-hint">{{ description }}</p>
      }
      <p class="dc-hint break-all">{{ setting().key }}</p>
    </div>

    <dl class="grid grid-cols-[auto_1fr] gap-x-4 gap-y-1">
      <dt i18n class="dc-hint">Valor</dt>
      <dd data-testid="setting-value">
        @for (line of lines(setting().value); track $index) {
          <span class="block">{{ line }}</span>
        }
      </dd>
      <dt i18n class="dc-hint">Por defecto</dt>
      <dd data-testid="setting-default">
        @for (line of lines(setting().defaultValue); track $index) {
          <span class="block">{{ line }}</span>
        }
      </dd>
      <dt i18n class="dc-hint">Origen</dt>
      <dd data-testid="setting-origin">{{ origin() }}</dd>
    </dl>

    @if (setting().envDiffers) {
      <p class="dc-warning" data-testid="setting-env-warning">
        <ng-container i18n>La configuración del servidor dice {{ lines(setting().configuredValue).join('; ') }}</ng-container>
      </p>
    }
    @if (setting().invalid) {
      <p i18n class="dc-warning" data-testid="setting-invalid">El valor guardado no es válido y no se aplica: se usa el valor por defecto. Guarda uno nuevo.</p>
    }

    @if (drafts(); as drafts) {
      <form class="flex flex-col gap-3" novalidate (submit)="save($event)">
        @for (part of parts(); track part.id; let i = $index) {
          <div class="flex flex-col gap-1">
            @if (part.toggle) {
              <label class="flex items-center gap-2" [for]="part.id">
                <input
                  #control
                  type="checkbox"
                  role="switch"
                  [id]="part.id"
                  [checked]="drafts[i].checked"
                  [attr.aria-describedby]="error() ? errorId() : null"
                  (change)="change(i, { checked: $any($event.target).checked })"
                />{{ part.label }}</label>
            } @else if (part.units) {
              <app-unit-field
                #control
                [controlId]="part.id"
                [label]="part.label"
                [text]="drafts[i].text"
                [unit]="drafts[i].unit"
                [units]="part.units"
                [disabled]="drafts[i].none"
                [invalid]="invalidPart() === i"
                [describedBy]="error() ? errorId() : null"
                (textChange)="change(i, { text: $event })"
                (unitChange)="change(i, { unit: $event })"
              />
            } @else {
              <div class="dc-field">
                <label class="dc-label" [for]="part.id">{{ part.label }}</label>
                <input
                  #control
                  class="dc-input"
                  type="text"
                  inputmode="numeric"
                  autocomplete="off"
                  [id]="part.id"
                  [value]="drafts[i].text"
                  [disabled]="drafts[i].none"
                  [attr.aria-invalid]="invalidPart() === i ? 'true' : null"
                  [attr.aria-describedby]="error() ? errorId() : null"
                  (input)="change(i, { text: $any($event.target).value })"
                />
              </div>
            }
            @if (part.schema.nullable) {
              <label class="flex items-center gap-2">
                <input type="checkbox" data-testid="setting-none" [checked]="drafts[i].none" (change)="change(i, { none: $any($event.target).checked })" />
                <span><ng-container i18n>Sin límite</ng-container><span class="sr-only"> ({{ part.label }})</span></span>
              </label>
            }
          </div>
        }

        <div [id]="errorId()" data-testid="setting-error">
          @if (error(); as error) {
            <div role="alert" class="dc-alert">
              <p>{{ error.text }}</p>
              @for (detail of error.details; track $index) {
                <p>{{ detail }}</p>
              }
              @if (conflict()) {
                <p i18n>Valor actual: {{ lines(setting().value).join('; ') }}</p>
              }
            </div>
          }
        </div>

        <div class="flex flex-wrap gap-2">
          <button dcButton type="submit" [disabled]="!online()" [attr.aria-disabled]="busy() ? 'true' : null" i18n>Guardar</button>
          <button dcButton variant="secondary" type="button" (click)="cancel()" i18n>Cancelar</button>
        </div>
      </form>
    } @else {
      @if (error(); as error) {
        <div role="alert" class="dc-alert" data-testid="setting-error">
          <p>{{ error.text }}</p>
          @for (detail of error.details; track $index) {
            <p>{{ detail }}</p>
          }
        </div>
      }
      <div class="flex flex-wrap gap-2">
        <button #editButton dcButton variant="secondary" type="button" (click)="edit()" i18n>Editar</button>
        @if (setting().source === 'Edited' || setting().invalid) {
          <button dcButton variant="secondary" type="button" [disabled]="!online()" [attr.aria-disabled]="busy() ? 'true' : null" (click)="reset()">
            {{ resetLabel() }}
          </button>
        }
      </div>
    }
  `,
})
export class SettingCard {
  private readonly api = inject(SettingsApi);
  private readonly dialogs = inject(AppDialogs);
  private readonly injector = inject(Injector);
  protected readonly online = inject(ConnectivityService).online;

  readonly setting = input.required<Setting>();
  /** Reads the list again, so this card gets the new value and version. */
  readonly reload = input.required<() => Promise<void>>();
  readonly announce = output<string>();

  protected readonly name = computed(() => SETTING_TEXTS[this.setting().key]?.name ?? this.setting().key);
  protected readonly description = computed(() => SETTING_TEXTS[this.setting().key]?.description ?? null);
  private readonly htmlId = computed(() => `setting-${this.setting().key.replace(/\W/g, '-')}`);
  protected readonly errorId = computed(() => `${this.htmlId()}-error`);
  protected readonly parts = computed<Part[]>(() => {
    const { kind, schema } = this.setting();
    if (!schema.fields) return [partOf(null, this.htmlId(), this.name(), kind, schema)];
    return schema.fields.map((field) =>
      partOf(field.name, `${this.htmlId()}-${field.name}`, FIELD_LABELS[field.name] ?? field.name, field.kind, field),
    );
  });

  /** Null while the value is not being edited. */
  protected readonly drafts = signal<readonly Draft[] | null>(null);
  protected readonly error = signal<UserMessage | null>(null);
  protected readonly invalidPart = signal<number | null>(null);
  protected readonly conflict = signal(false);
  protected readonly busy = signal(false);

  private readonly control = viewChild<ElementRef<HTMLElement> | UnitField>('control');
  private readonly editButton = viewChild<string, ElementRef<HTMLButtonElement>>('editButton', { read: ElementRef });

  protected lines(value: unknown): string[] {
    const { kind, schema } = this.setting();
    if (!schema.fields || value === null) return [formatValue(kind, value)];
    const fields = value as Record<string, unknown>;
    return this.parts().map((part) => `${part.label}: ${formatValue(part.kind, fields[part.name!])}`);
  }

  protected origin(): string {
    const { source, updatedAt, updatedBy } = this.setting();
    if (source === 'Default') return $localize`Valor por defecto`;
    if (source === 'Environment') return $localize`Valor del entorno`;
    const date = updatedAt ? formatDateTime(updatedAt) : '';
    return updatedBy ? $localize`editado por ${updatedBy.userName}:user: el ${date}:date:` : $localize`editado el ${date}:date:`;
  }

  protected resetLabel(): string {
    return this.setting().configuredValue === null ? $localize`Volver al valor por defecto` : $localize`Volver al valor del entorno`;
  }

  protected edit(): void {
    const { value } = this.setting();
    this.clearError();
    this.drafts.set(this.parts().map((part) => toDraft(part.kind, this.partValue(value, part))));
    afterNextRender(
      () => {
        const control = this.control();
        if (control instanceof UnitField) control.focus();
        else control?.nativeElement.focus();
      },
      { injector: this.injector },
    );
  }

  protected cancel(): void {
    this.clearError();
    this.close();
  }

  protected change(index: number, changes: Partial<Draft>): void {
    this.drafts.update((drafts) => drafts!.map((draft, i) => (i === index ? { ...draft, ...changes } : draft)));
  }

  protected async save(event: Event): Promise<void> {
    event.preventDefault();
    const drafts = this.drafts();
    if (!drafts || this.busy() || !this.online()) return;
    this.clearError();

    const setting = this.setting();
    const fields: Record<string, unknown> = {};
    let value: unknown;
    for (const [i, part] of this.parts().entries()) {
      const parsed = parseDraft(part.kind, part.schema, drafts[i], this.partValue(setting.value, part));
      if (!parsed.ok) {
        this.invalidPart.set(i);
        this.error.set({ text: part.name ? `${part.label}: ${parsed.error}` : parsed.error, details: [] });
        return;
      }
      if (part.name) fields[part.name] = parsed.value;
      else value = parsed.value;
    }
    if (setting.schema.fields) value = fields;

    await this.send(async () => {
      await firstValueFrom(this.api.update(setting.key, value, setting.version));
      this.close();
      this.announce.emit($localize`Ajuste guardado: ${this.name()}:name:`);
    });
  }

  protected async reset(): Promise<void> {
    const setting = this.setting();
    if (this.busy() || !this.online()) return;
    const target = setting.configuredValue ?? setting.defaultValue;
    const confirmed = await this.dialogs.confirm({
      title: this.resetLabel(),
      message: $localize`«${this.name()}:name:» volverá a valer ${this.lines(target).join('; ')}:value:.`,
      confirmLabel: this.resetLabel(),
    });
    if (!confirmed) return;
    this.clearError();
    await this.send(async () => {
      await firstValueFrom(this.api.reset(setting.key, setting.version));
      this.announce.emit($localize`Ajuste guardado: ${this.name()}:name:`);
    });
    this.focusEditButton();
  }

  /** Runs a change and reads the list again, both when it works and on the 412 of a change made by someone else. */
  private async send(change: () => Promise<void>): Promise<void> {
    this.busy.set(true);
    try {
      await change();
      await this.reload()();
    } catch (failure) {
      const error = toApiError(failure);
      if (error.status === 412) {
        await this.reload()();
        this.conflict.set(true);
      }
      this.showFailure(failure);
    } finally {
      this.busy.set(false);
    }
  }

  private showFailure(failure: unknown): void {
    const error = toApiError(failure);
    const broken = error.code === 'invalid_setting_value' ? ruleViolations(failure) : [];
    if (broken.length === 0) {
      this.error.set(describeError(error));
      return;
    }
    if (!this.setting().schema.fields) this.invalidPart.set(0);
    const [first, ...rest] = broken.map((violation) => this.ruleText(violation));
    this.error.set({ text: first, details: rest });
  }

  private ruleText({ rule, message }: RuleViolation): string {
    return RULES[rule] ?? message;
  }

  private partValue(value: unknown, part: Part): unknown {
    if (!part.name) return value;
    return (value as Record<string, unknown> | null)?.[part.name] ?? null;
  }

  private clearError(): void {
    this.error.set(null);
    this.invalidPart.set(null);
    this.conflict.set(false);
  }

  private close(): void {
    this.drafts.set(null);
    this.focusEditButton();
  }

  private focusEditButton(): void {
    afterNextRender(() => this.editButton()?.nativeElement.focus(), { injector: this.injector });
  }
}
