import { ChangeDetectionStrategy, Component, ElementRef, Injector, OnInit, afterNextRender, computed, inject, input, output, signal } from '@angular/core';
import { firstValueFrom } from 'rxjs';
import { ConnectivityService } from '../../core/connectivity/connectivity.service';
import { toApiError } from '../../core/http/api-error';
import { NETWORK_PATH_TEXT, PATH_FORMAT_TEXT, describeError } from '../../core/http/error-messages';
import { BackupApi, Job } from '../../shared/api/backup-api';
import { MissingPermission } from '../../shared/native/bridge';
import { DEVICE_CLOUD_BACKUP, SHELL } from '../../shared/native/shell';
import { AppDialogs } from '../../shared/ui/app-dialogs';
import { Button } from '../../shared/ui/button';
import { Field, FieldControl } from '../../shared/ui/field';
import { FolderDestination, FolderPicker, FolderPickerData } from '../../shared/ui/folder-picker';
import { GALLERY_URI, clientPathProblem, sourceLabel } from './client-path';
import { JobDraft, draftOf, emptyDraft, mergeDraft, requestOf } from './job-draft';
import { WEEKDAYS } from './job-labels';
import { ChosenSource, PhoneSources } from './phone-sources';
import { RegrantSource } from '../../shared/native/regrant-source';

type Errors = Readonly<Record<string, string>>;

const PATH_EXAMPLES: Readonly<Record<string, string>> = {
  windows: $localize`Por ejemplo C:\Users\nombre\Documentos. Una unidad de red con letra (Z:\…) no se detecta al guardar: el informe de la Ejecución la marcará como no admitida.`,
  linux: $localize`Ruta absoluta, por ejemplo /home/nombre/Documentos.`,
  android: $localize`Por ejemplo /storage/emulated/0/DCIM o una dirección content://.`,
};

/** Create or edit a Job (issue 0169). The server validates the schedule; paths are also checked here (Q100). */
@Component({
  selector: 'app-job-form',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [Button, Field, FieldControl, PhoneSources, RegrantSource],
  template: `
    <form class="dc-card flex flex-col gap-4" data-testid="job-form" aria-labelledby="job-form-title" (submit)="save($event)" novalidate>
      <h2 class="text-lg font-semibold" id="job-form-title">{{ original() ? editTitle : createTitle }}</h2>

      <dc-field i18n-label label="Nombre del Job" [error]="errors()['name'] ?? null">
        <input dcControl class="dc-input" type="text" autocomplete="off" data-focus="name" [value]="draft().name" (input)="patch({ name: value($event) }, 'name')" />
      </dc-field>

      <div class="flex flex-col items-start gap-2">
        <span class="dc-label" i18n>Carpeta de destino</span>
        <span class="break-words" data-testid="job-target">{{ draft().targetFolderName || noTarget }}</span>
        <button dcButton variant="secondary" type="button" data-focus="destination" [attr.aria-describedby]="errors()['destination'] ? 'job-destination-error' : null" (click)="pickFolder()" i18n>Elegir carpeta de destino</button>
        @if (errors()['destination']) {
          <p class="dc-field-error" role="alert" id="job-destination-error">{{ errors()['destination'] }}</p>
        }
      </div>

      <fieldset class="flex flex-col gap-3">
        <legend class="font-semibold" i18n>Carpetas de origen en el equipo</legend>
        @for (source of draft().sources; track $index) {
          <div class="flex flex-col gap-3 rounded-md border border-gray-300 p-3 dark:border-gray-700">
            <dc-field i18n-label label="Nombre de la carpeta de origen" [error]="errors()['source-name-' + $index] ?? null">
              <input dcControl class="dc-input" type="text" autocomplete="off" [attr.data-focus]="'source-name-' + $index" [value]="source.name" (input)="patchSource($index, 'name', value($event))" />
            </dc-field>
            @if (chosen(source.clientPath)) {
              <p class="break-words" tabindex="-1" [attr.data-focus]="'source-path-' + $index"><ng-container i18n>Origen elegido en este móvil:</ng-container> {{ label(source.clientPath) }}</p>
              @if (errors()['source-path-' + $index]; as problem) {
                <p class="dc-field-error" role="alert">{{ problem }}</p>
              }
              @if (stored(source.clientPath)) {
                <app-regrant-source [name]="source.name" [permissions]="needs(source.clientPath)" [clientPath]="source.clientPath" (granted)="regranted.set(source.clientPath)" />
                @if (regranted() === source.clientPath) {
                  <p role="status" class="dc-hint" i18n>Permiso concedido de nuevo.</p>
                }
              }
              <button dcButton variant="secondary" type="button" class="self-start" (click)="removeSource($index)" i18n>Quitar este origen</button>
            } @else {
              <dc-field i18n-label label="Ruta en el equipo" [hint]="pathHint()" [error]="errors()['source-path-' + $index] ?? null">
                <input dcControl class="dc-input" type="text" autocomplete="off" spellcheck="false" [attr.data-focus]="'source-path-' + $index" [value]="source.clientPath" (input)="patchSource($index, 'clientPath', value($event))" />
              </dc-field>
              @if (draft().sources.length > 1) {
                <button dcButton variant="secondary" type="button" class="self-start" (click)="removeSource($index)" i18n>Quitar esta carpeta de origen</button>
              }
            }
          </div>
        }
        <button dcButton variant="secondary" type="button" class="self-start" (click)="addSource()" i18n>Añadir otra carpeta de origen</button>
        @if (thisPhone()) {
          <app-phone-sources (added)="addChosen($event)" />
        }
      </fieldset>

      <fieldset class="flex flex-col gap-3">
        <legend class="font-semibold" i18n>Pauta</legend>
        <dc-field i18n-label label="Frecuencia">
          <select dcControl class="dc-input" (change)="patch({ frequency: frequencyOf($event) }, 'weekdays')">
            <option value="interval" [selected]="draft().frequency === 'interval'" i18n>Cada cierto número de minutos</option>
            <option value="daily" [selected]="draft().frequency === 'daily'" i18n>Cada día a una hora</option>
            <option value="weekly" [selected]="draft().frequency === 'weekly'" i18n>Algunos días de la semana</option>
            @if (hasCustom()) {
              <option value="custom" [selected]="draft().frequency === 'custom'" i18n>Expresión cron actual</option>
            }
          </select>
        </dc-field>
        @switch (draft().frequency) {
          @case ('interval') {
            <dc-field i18n-label label="Minutos entre copias" i18n-hint hint="Mínimo 15." [error]="errors()['interval'] ?? null">
              <input dcControl class="dc-input" type="number" min="15" max="43200" step="1" data-focus="interval" [value]="draft().intervalMinutes" (input)="patch({ intervalMinutes: number($event) ?? 0 }, 'interval')" />
            </dc-field>
          }
          @case ('custom') {
            <dc-field i18n-label label="Expresión cron" i18n-hint hint="Cinco campos. Se guarda tal cual si no la cambias." [error]="errors()['cron'] ?? null">
              <input dcControl class="dc-input" type="text" spellcheck="false" data-focus="cron" [value]="draft().cron" (input)="patch({ cron: value($event) }, 'cron')" />
            </dc-field>
          }
          @default {
            <dc-field i18n-label label="Hora" [error]="errors()['time'] ?? null">
              <input dcControl class="dc-input" type="time" data-focus="time" [value]="draft().time" (input)="patch({ time: value($event) }, 'time')" />
            </dc-field>
            @if (draft().frequency === 'weekly') {
              <fieldset [attr.aria-describedby]="errors()['weekdays'] ? 'job-weekdays-error' : null">
                <legend class="dc-label" i18n>Días</legend>
                <div class="flex flex-wrap gap-x-4">
                  @for (day of weekdays; track day.value) {
                    <label class="dc-touch flex items-center gap-2">
                      <input type="checkbox" [attr.data-focus]="day.value === 1 ? 'weekdays' : null" [checked]="draft().weekdays.includes(day.value)" (change)="toggleDay(day.value)" />
                      {{ day.label }}
                    </label>
                  }
                </div>
                @if (errors()['weekdays']) {
                  <p class="dc-field-error" role="alert" id="job-weekdays-error">{{ errors()['weekdays'] }}</p>
                }
              </fieldset>
            }
          }
        }
        <dc-field i18n-label label="Zona horaria" i18n-hint hint="Por ejemplo Europe/Madrid.">
          <input dcControl class="dc-input" type="text" spellcheck="false" [value]="draft().timeZone" (input)="patch({ timeZone: value($event) })" />
        </dc-field>
        <label class="dc-touch flex items-center gap-2">
          <input type="checkbox" [checked]="draft().wifiOnly" (change)="patch({ wifiOnly: checked($event) })" />
          <span i18n>Solo con Wi-Fi</span>
        </label>
        <label class="dc-touch flex items-center gap-2">
          <input type="checkbox" [checked]="draft().chargingOnly" (change)="patch({ chargingOnly: checked($event) })" />
          <span i18n>Solo mientras se carga</span>
        </label>
      </fieldset>

      <fieldset class="flex flex-col gap-3">
        <legend class="font-semibold" i18n>Filtros (opcionales)</legend>
        <dc-field i18n-label label="Incluir solo" i18n-hint hint="Un patrón por línea, por ejemplo *.jpg">
          <textarea dcControl class="dc-input" rows="2" [value]="draft().include" (input)="patch({ include: value($event) })"></textarea>
        </dc-field>
        <dc-field i18n-label label="Excluir" i18n-hint hint="Un patrón por línea, por ejemplo *.tmp">
          <textarea dcControl class="dc-input" rows="2" [value]="draft().exclude" (input)="patch({ exclude: value($event) })"></textarea>
        </dc-field>
        <dc-field i18n-label label="Tamaño máximo por fichero (MB)" [error]="errors()['maxSize'] ?? null">
          <input dcControl class="dc-input" type="number" min="0" step="any" data-focus="maxSize" [value]="draft().maxSizeMb ?? ''" (input)="patch({ maxSizeMb: number($event) }, 'maxSize')" />
        </dc-field>
        <label class="dc-touch flex items-center gap-2">
          <input type="checkbox" [checked]="draft().excludeHidden" (change)="patch({ excludeHidden: checked($event) })" />
          <span i18n>No copiar ficheros ocultos</span>
        </label>
      </fieldset>

      <fieldset class="flex flex-col gap-2">
        <legend class="font-semibold" i18n>Si borras algo en el equipo</legend>
        <label class="dc-touch flex items-start gap-2">
          <input type="radio" name="job-delete-mode" class="mt-1" [checked]="draft().deleteMode === 'keep'" (change)="patch({ deleteMode: 'keep' })" />
          <span i18n>Conservar: lo que borres en el equipo se queda en el servidor.</span>
        </label>
        <label class="dc-touch flex items-start gap-2">
          <input type="radio" name="job-delete-mode" class="mt-1" [checked]="draft().deleteMode === 'propagate'" (change)="patch({ deleteMode: 'propagate' })" />
          <span i18n>Propagar: los ficheros que borres en el equipo se mandan a la papelera del servidor. Si de golpe faltan muchos (borrado masivo), no se borran: quedan pendientes de tu aprobación.</span>
        </label>
      </fieldset>

      @if (keepProposed()) {
        <div role="status" class="dc-warning flex flex-col gap-2">
          <p i18n>Conviene «Conservar» para cámara y galería: con «Propagar», lo que borres del móvil con «Liberar espacio» de Google Fotos o con la papelera de la galería, aunque siga en el servidor, se mandaría también a la papelera del servidor.</p>
          <div class="flex flex-wrap gap-3">
            <button dcButton variant="secondary" type="button" (click)="patch({ deleteMode: 'keep' })" i18n>Cambiar a «Conservar»</button>
            <button dcButton variant="secondary" type="button" (click)="proposeKeep.set(false)" i18n>Mantener «Propagar»</button>
          </div>
        </div>
      }

      <label class="dc-touch flex items-center gap-2">
        <input type="checkbox" [checked]="draft().enabled" (change)="patch({ enabled: checked($event) })" />
        <span i18n>Job activo</span>
      </label>

      @if (failure()) {
        <p class="dc-alert" role="alert">{{ failure() }}</p>
      }
      <div class="flex flex-wrap gap-3">
        <button dcButton type="submit" data-focus="save" [attr.aria-disabled]="busy() || null" [disabled]="!online()" i18n>Guardar el Job</button>
        <button dcButton variant="secondary" type="button" (click)="cancelled.emit()" i18n>Cancelar</button>
      </div>
    </form>
  `,
})
export class JobForm implements OnInit {
  private readonly api = inject(BackupApi);
  private readonly dialogs = inject(AppDialogs);
  private readonly injector = inject(Injector);
  private readonly host = inject<ElementRef<HTMLElement>>(ElementRef);
  protected readonly online = inject(ConnectivityService).online;
  private readonly native = inject(SHELL).native;
  private readonly bridge = inject(DEVICE_CLOUD_BACKUP);

  readonly deviceId = input.required<string>();
  readonly platform = input.required<string>();
  readonly job = input<Job | null>(null);
  readonly saved = output<Job>();
  readonly cancelled = output<void>();

  protected readonly weekdays = WEEKDAYS;
  protected readonly createTitle = $localize`Nuevo Job`;
  protected readonly editTitle = $localize`Editar el Job`;
  protected readonly noTarget = $localize`Sin elegir`;
  protected readonly pathHint = computed(() => PATH_EXAMPLES[this.platform()] ?? null);

  /** The Job as last read from the server: its revision goes in `If-Match`. */
  protected readonly original = signal<Job | null>(null);
  protected readonly draft = signal<JobDraft>(emptyDraft(''));
  protected readonly errors = signal<Errors>({});
  protected readonly failure = signal<string | null>(null);
  protected readonly busy = signal(false);
  protected readonly hasCustom = computed(() => {
    const original = this.original();
    return this.draft().frequency === 'custom' || (!!original && draftOf(original).frequency === 'custom');
  });

  /** True when the Device of the Job is this phone: only then can its selectors be used. */
  protected readonly thisPhone = signal(false);
  protected readonly label = sourceLabel;
  /** Set when the gallery is added here, never on opening a Job that already has it. */
  protected readonly proposeKeep = signal(false);
  protected readonly keepProposed = computed(
    () => this.proposeKeep() && this.draft().deleteMode === 'propagate' && this.draft().sources.some((s) => s.clientPath === GALLERY_URI),
  );
  protected readonly regranted = signal<string | null>(null);

  ngOnInit(): void {
    const job = this.job();
    this.original.set(job);
    this.draft.set(job ? draftOf(job) : emptyDraft(Intl.DateTimeFormat().resolvedOptions().timeZone));
    this.focus('name');
    if (this.native) void this.findThisPhone();
  }

  protected chosen(clientPath: string): boolean {
    return this.thisPhone() && clientPath.startsWith('content://');
  }

  /** Only a saved source has a permission to lose. */
  protected stored(clientPath: string): boolean {
    return !!this.original()?.sources.some((s) => s.clientPath === clientPath);
  }

  protected needs(clientPath: string): readonly MissingPermission[] {
    return clientPath === GALLERY_URI ? ['media'] : ['folder_access'];
  }

  /** Fills the first row without a path, or adds one. */
  protected addChosen({ clientPath, name }: ChosenSource): void {
    const sources = this.draft().sources;
    const empty = sources.findIndex((s) => !s.clientPath);
    const index = empty < 0 ? sources.length : empty;
    const base = sources[index] ?? { name: '', filters: null };
    const row = { ...base, name: base.name.trim() ? base.name : name, clientPath };
    this.patch({ sources: empty < 0 ? [...sources, row] : sources.map((s, i) => (i === index ? row : s)) });
    this.errors.set({});
    if (clientPath === GALLERY_URI) this.proposeKeep.set(true);
    this.focus(`source-name-${index}`);
  }

  private async findThisPhone(): Promise<void> {
    // Without an answer the form stays as in the browser.
    const status = await this.bridge.getDeviceStatus().catch(() => null);
    this.thisPhone.set(status?.deviceId === this.deviceId());
  }

  protected value(event: Event): string {
    return (event.target as HTMLInputElement).value;
  }

  protected number(event: Event): number | null {
    const text = this.value(event).trim();
    return text === '' ? null : Number(text);
  }

  protected checked(event: Event): boolean {
    return (event.target as HTMLInputElement).checked;
  }

  protected frequencyOf(event: Event): JobDraft['frequency'] {
    return this.value(event) as JobDraft['frequency'];
  }

  protected patch(change: Partial<JobDraft>, field?: string): void {
    this.draft.update((d) => ({ ...d, ...change }));
    if (field) this.clearError(field);
  }

  protected patchSource(index: number, key: 'name' | 'clientPath', text: string): void {
    this.patch({ sources: this.draft().sources.map((s, i) => (i === index ? { ...s, [key]: text } : s)) }, `source-${key === 'name' ? 'name' : 'path'}-${index}`);
  }

  protected addSource(): void {
    this.patch({ sources: [...this.draft().sources, { name: '', clientPath: '', filters: null }] });
    this.focus(`source-name-${this.draft().sources.length - 1}`);
  }

  protected removeSource(index: number): void {
    const rest = this.draft().sources.filter((_, i) => i !== index);
    this.patch({ sources: rest.length ? rest : [{ name: '', clientPath: '', filters: null }] });
    this.errors.set({});
    this.focus('source-name-0');
  }

  protected toggleDay(day: number): void {
    const days = this.draft().weekdays;
    this.patch({ weekdays: days.includes(day) ? days.filter((d) => d !== day) : [...days, day].sort((a, b) => a - b) }, 'weekdays');
  }

  protected async pickFolder(): Promise<void> {
    const data: FolderPickerData = { title: $localize`Elegir carpeta de destino`, confirmLabel: $localize`Copiar aquí`, action: 'backup.manage' };
    const folder = await this.dialogs.open<FolderDestination, FolderPickerData>(FolderPicker, { data, labelledBy: 'folder-picker-title' });
    if (folder) this.patch({ targetFolderId: folder.nodeId, targetFolderName: folder.name }, 'destination');
  }

  protected async save(event: Event): Promise<void> {
    event.preventDefault();
    if (this.busy() || !this.online()) return;
    this.failure.set(null);
    const errors = this.validate();
    this.errors.set(errors);
    const first = Object.keys(errors)[0];
    if (first) {
      this.focus(first);
      return;
    }

    this.busy.set(true);
    const original = this.original();
    const request = requestOf(this.draft(), this.deviceId(), original);
    try {
      const job = await firstValueFrom(original ? this.api.update(original.id, original.revision, request) : this.api.create(request));
      this.saved.emit(job);
    } catch (error) {
      await this.explain(error);
    } finally {
      this.busy.set(false);
    }
  }

  private async explain(error: unknown): Promise<void> {
    const api = toApiError(error);
    const text = describeError(api).text;
    const original = this.original();
    if (api.status === 412 && original) {
      try {
        const fresh = await firstValueFrom(this.api.job(original.id));
        this.draft.set(mergeDraft(draftOf(original), this.draft(), draftOf(fresh)));
        this.original.set(fresh);
      } catch (reload) {
        this.fail(describeError(toApiError(reload)).text);
        return;
      }
    }
    const index = api.code === 'invalid_client_path' ? this.draft().sources.findIndex((s) => s.name.trim() === api.source) : -1;
    const field = index >= 0 ? `source-path-${index}` : api.code === 'job_name_taken' ? 'name' : null;
    if (field) {
      this.errors.set({ [field]: text });
      this.focus(field);
    } else {
      this.fail(text);
    }
  }

  private fail(text: string): void {
    this.failure.set(text);
    this.focus('save');
  }

  private validate(): Errors {
    const draft = this.draft();
    const errors: Record<string, string> = {};
    const required = $localize`Este campo es obligatorio`;
    if (!draft.name.trim()) errors['name'] = required;
    if (!draft.targetFolderId) errors['destination'] = $localize`Elige una carpeta de destino`;
    draft.sources.forEach((source, i) => {
      if (!source.name.trim()) errors[`source-name-${i}`] = required;
      const problem = source.clientPath ? clientPathProblem(source.clientPath, this.platform()) : null;
      if (!source.clientPath) errors[`source-path-${i}`] = required;
      else if (problem) errors[`source-path-${i}`] = problem === 'network_path_not_supported' ? NETWORK_PATH_TEXT : PATH_FORMAT_TEXT;
    });
    const interval = draft.intervalMinutes;
    if (draft.frequency === 'interval' && !(Number.isInteger(interval) && interval >= 15 && interval <= 43_200)) {
      errors['interval'] = $localize`Escribe un número entero de minutos entre 15 y 43200`;
    }
    if ((draft.frequency === 'daily' || draft.frequency === 'weekly') && !draft.time) errors['time'] = required;
    if (draft.frequency === 'weekly' && draft.weekdays.length === 0) errors['weekdays'] = $localize`Elige al menos un día`;
    if (draft.frequency === 'custom' && !draft.cron.trim()) errors['cron'] = required;
    if (draft.maxSizeMb !== null && !(draft.maxSizeMb > 0)) errors['maxSize'] = $localize`El tamaño debe ser mayor que cero`;
    return errors;
  }

  private clearError(field: string): void {
    if (!(field in this.errors())) return;
    const rest = { ...this.errors() };
    delete rest[field];
    this.errors.set(rest);
  }

  private focus(field: string): void {
    afterNextRender(() => this.host.nativeElement.querySelector<HTMLElement>(`[data-focus="${field}"]`)?.focus(), { injector: this.injector });
  }
}
