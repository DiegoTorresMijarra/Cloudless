import { ChangeDetectionStrategy, Component, DestroyRef, ElementRef, Injector, afterNextRender, computed, inject, signal } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { ActivatedRoute, RouterLink } from '@angular/router';
import { combineLatest, firstValueFrom } from 'rxjs';
import { AuthService } from '../../core/auth/auth.service';
import { ConnectivityService } from '../../core/connectivity/connectivity.service';
import { toApiError } from '../../core/http/api-error';
import { describeError } from '../../core/http/error-messages';
import { BackupApi, Job, PendingDeletion } from '../../shared/api/backup-api';
import { DeviceApi, DeviceSummary } from '../../shared/api/device-api';
import { DEVICE_CLOUD_BACKUP, SHELL } from '../../shared/native/shell';
import { AppDialogs } from '../../shared/ui/app-dialogs';
import { Button } from '../../shared/ui/button';
import { formatDateTime } from '../../shared/ui/format';
import { AgentSection } from './agent-section';
import { BandwidthSection } from './bandwidth-section';
import { sourceLabel } from './client-path';
import { JobForm } from './job-form';
import { runStateLabel } from '../../shared/ui/run-state';
import { scheduleText } from './job-labels';
import { expiryText, pendingCountText } from './pending-deletion-labels';

/** Requests for pending deletions in flight at once, however many Jobs the Device has. */
const PENDING_CONCURRENCY = 4;

/** Jobs of one Device (issue 0169, Q74): the owner manages them; with `?userId=` of another user it is read only. */
@Component({
  selector: 'app-device-jobs-page',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [AgentSection, BandwidthSection, Button, JobForm, RouterLink],
  template: `
    <p>
      @if (owner()) {
        <a routerLink="/devices" i18n>Volver a Dispositivos</a>
      } @else {
        <a [routerLink]="['/admin/users', userId(), 'devices']" i18n>Volver a los Dispositivos del usuario</a>
      }
    </p>
    <h1 tabindex="-1" class="text-2xl font-semibold break-words">
      <ng-container i18n>Copias</ng-container>
      @if (device(); as device) {
        <span> · {{ device.name }}</span>
      }
    </h1>
    @if (!owner()) {
      <p class="dc-hint" i18n>Solo lectura: los Jobs los gestiona su propietario.</p>
    }

    @if (loadError()) {
      <p class="dc-alert mt-4" role="alert">{{ loadError() }}</p>
    }
    <p class="mt-2" role="status" data-testid="job-status">{{ status() }}</p>
    @if (rootWarning()) {
      <p class="dc-warning mt-2" data-testid="job-root-warning" role="status">{{ rootWarning() }}</p>
    }

    @if (device(); as device) {
      @if (owner()) {
        <button dcButton type="button" class="mt-3" data-focus="new" [disabled]="!online()" (click)="edit(null, $event)" i18n>Nuevo Job</button>
      }
      @for (form of forms(); track form.key) {
        <app-job-form class="mt-4 block" [deviceId]="device.id" [platform]="device.platform" [job]="form.job" (saved)="saved($event)" (cancelled)="close()" />
      }
    }

    @if (jobs(); as jobs) {
      @if (jobs.length === 0) {
        <p class="dc-hint mt-4" data-testid="jobs-empty" i18n>Este Dispositivo no tiene Jobs.</p>
      } @else {
        <ul class="mt-4 flex flex-col gap-4">
          @for (job of jobs; track job.id) {
            <li class="dc-card" data-testid="job-row">
              <div class="flex flex-wrap items-center gap-3">
                <h2 class="text-lg font-semibold break-words" [id]="'job-name-' + job.id">{{ job.name }}</h2>
                <span class="dc-badge">{{ job.enabled ? enabledLabel : disabledLabel }}</span>
                @if (job.overdueSince) {
                  <span class="dc-badge border-amber-600 text-amber-900 dark:border-amber-400 dark:text-amber-200">{{ overdueText(job.overdueSince) }}</span>
                }
              </div>
              <p class="dc-hint mt-2">{{ lastRunText(job) }}</p>
              <p class="dc-hint">{{ schedule(job) }}</p>
              <p class="dc-hint break-words"><ng-container i18n>Carpeta del Dispositivo:</ng-container> {{ job.deviceRootPath }}</p>
              <ul class="mt-2">
                @for (source of job.sources; track source.name) {
                  <li class="break-all">
                    <span class="font-medium">{{ source.name }}</span>
                    @if (owner() && source.clientPath) {
                      <span>: {{ label(source.clientPath) }}</span>
                    }
                  </li>
                }
              </ul>
              <p class="mt-2">
                <a class="underline" [routerLink]="['/jobs', job.id]" [queryParams]="owner() ? {} : { userId: userId() }" [attr.aria-describedby]="'job-name-' + job.id" i18n>Ver Ejecuciones</a>
              </p>
              @if (owner() && pendingMarks().get(job.id); as mark) {
                @if (mark === 'error') {
                  <p class="dc-hint mt-2" i18n>No se pudo comprobar si hay borrados pendientes.</p>
                } @else {
                  <p class="dc-warning mt-2" data-testid="job-pending">
                    <span>{{ pendingText(mark) }} </span>
                    <a class="underline" [routerLink]="['/jobs', job.id]" [attr.aria-describedby]="'job-name-' + job.id" i18n>Revisar el borrado</a>
                  </p>
                }
              }
              @if (owner()) {
                <div class="mt-3 flex flex-wrap gap-3">
                  <button dcButton variant="secondary" type="button" [disabled]="!online()" [attr.data-focus]="'edit-' + job.id" [attr.aria-describedby]="'job-name-' + job.id" (click)="edit(job, $event)" i18n>Editar</button>
                  <button dcButton variant="secondary" type="button" [disabled]="!online()" [attr.aria-describedby]="'job-name-' + job.id + ' run-now-help-' + job.id" (click)="runNow(job)" i18n>Ejecutar ahora</button>
                  <button dcButton variant="secondary" type="button" [disabled]="!online()" [attr.aria-describedby]="'job-name-' + job.id" (click)="toggle(job)">{{ job.enabled ? disableAction : enableAction }}</button>
                  <button dcButton variant="secondary" type="button" [disabled]="!online()" [attr.aria-describedby]="'job-name-' + job.id" (click)="remove(job)" i18n>Eliminar</button>
                </div>
                <p class="dc-hint mt-2" [id]="'run-now-help-' + job.id" i18n>El agente lo ejecuta aunque no se cumplan «solo Wi-Fi» y «solo cargando».</p>
                @if (actionError()?.jobId === job.id) {
                  <p class="dc-alert mt-2" role="alert">{{ actionError()!.text }}</p>
                }
              }
            </li>
          }
        </ul>
      }
    }

    @if (device(); as device) {
      <app-agent-section class="mt-6 block" [deviceId]="device.id" />
      <app-bandwidth-section class="mt-4 block" [deviceId]="device.id" [editable]="owner()" />
    }
  `,
})
export class DeviceJobsPage {
  private readonly api = inject(BackupApi);
  private readonly devices = inject(DeviceApi);
  private readonly dialogs = inject(AppDialogs);
  private readonly auth = inject(AuthService);
  private readonly injector = inject(Injector);
  private readonly host = inject<ElementRef<HTMLElement>>(ElementRef);
  protected readonly online = inject(ConnectivityService).online;
  private readonly native = inject(SHELL).native;
  private readonly bridge = inject(DEVICE_CLOUD_BACKUP);
  protected readonly label = sourceLabel;

  protected readonly enabledLabel = $localize`Activo`;
  protected readonly disabledLabel = $localize`Desactivado`;
  protected readonly enableAction = $localize`Activar`;
  protected readonly disableAction = $localize`Desactivar`;

  private readonly deviceId = signal('');
  protected readonly userId = signal<string | null>(null);
  protected readonly owner = computed(() => !this.userId() || this.userId() === this.auth.user()?.id);
  protected readonly device = signal<DeviceSummary | null>(null);
  protected readonly jobs = signal<readonly Job[] | null>(null);
  protected readonly loadError = signal<string | null>(null);
  protected readonly status = signal('');
  protected readonly rootWarning = signal('');
  protected readonly actionError = signal<{ jobId: string; text: string } | null>(null);
  /** By Job id; only the Jobs with something to say (issue 0171). */
  protected readonly pendingMarks = signal<ReadonlyMap<string, PendingDeletion | 'error'>>(new Map());
  private pendingRound = 0;
  /** At most one; a new key gives a fresh form. */
  protected readonly forms = signal<readonly { key: number; job: Job | null }[]>([]);
  private nextKey = 0;
  private trigger: HTMLElement | null = null;
  private generation = 0;

  constructor() {
    inject(DestroyRef).onDestroy(() => this.pendingRound++);
    const route = inject(ActivatedRoute);
    combineLatest([route.paramMap, route.queryParamMap])
      .pipe(takeUntilDestroyed())
      .subscribe(([params, query]) => {
        this.deviceId.set(params.get('deviceId') ?? '');
        this.userId.set(query.get('userId'));
        void this.load();
      });
  }

  protected schedule(job: Job): string {
    return scheduleText(job.schedule);
  }

  protected overdueText(since: string): string {
    return $localize`Atrasado desde el ${formatDateTime(since)}:date:`;
  }

  protected pendingText(pending: PendingDeletion): string {
    return `${pendingCountText(pending.fileCount)} ${expiryText(formatDateTime(pending.expiresAt))}.`;
  }

  protected lastRunText(job: Job): string {
    const run = job.lastRun;
    return run
      ? $localize`Última Ejecución: ${runStateLabel(run.state)}:state:, ${formatDateTime(run.startedAt)}:date:`
      : $localize`Todavía no se ha ejecutado`;
  }

  protected edit(job: Job | null, event: Event): void {
    this.trigger = event.target as HTMLElement;
    this.status.set('');
    this.rootWarning.set('');
    this.forms.set([{ key: this.nextKey++, job }]);
  }

  protected close(): void {
    this.forms.set([]);
    const trigger = this.trigger;
    afterNextRender(() => trigger?.focus(), { injector: this.injector });
  }

  protected async saved(job: Job): Promise<void> {
    const edited = this.forms()[0]?.job;
    this.forms.set([]);
    this.status.set($localize`Job «${job.name}:name:» guardado.`);
    if (job.deviceRootReused) {
      this.rootWarning.set(
        $localize`Ya existía una carpeta de este Dispositivo y se reutiliza: «${job.deviceRootPath}:path:».`,
      );
    }
    this.focus(edited ? `edit-${edited.id}` : 'new');
    void this.refreshPhone();
    await this.loadJobs(this.generation);
  }

  protected async runNow(job: Job): Promise<void> {
    await this.act(job, async () => {
      const { runRequestedAt } = await firstValueFrom(this.api.runNow(job.id));
      void this.refreshPhone();
      return $localize`El equipo lo recogerá en su próxima consulta (pedido el ${formatDateTime(runRequestedAt)}:date:).`;
    });
  }

  protected async toggle(job: Job): Promise<void> {
    await this.act(job, async () => {
      await firstValueFrom(this.api.setEnabled(job.id, !job.enabled));
      void this.refreshPhone();
      return job.enabled ? $localize`Job desactivado.` : $localize`Job activado.`;
    });
  }

  protected async remove(job: Job): Promise<void> {
    const confirmed = await this.dialogs.confirm({
      title: $localize`Eliminar el Job`,
      message: $localize`Se elimina el Job «${job.name}:name:». Lo ya copiado en el servidor no se borra.`,
      confirmLabel: $localize`Eliminar el Job`,
    });
    if (!confirmed) return;
    const done = await this.act(job, async () => {
      await firstValueFrom(this.api.delete(job.id));
      void this.refreshPhone();
      return $localize`Job eliminado.`;
    });
    if (done) {
      if (this.forms()[0]?.job?.id === job.id) this.forms.set([]);
      this.heading();
    }
  }

  /** In the app, the engine reads the Jobs now instead of at its next round; the server already has them. */
  private async refreshPhone(): Promise<void> {
    if (!this.native) return;
    const deviceId = this.deviceId();
    try {
      if ((await this.bridge.getDeviceStatus()).deviceId === deviceId) await this.bridge.refreshJobs();
    } catch {
      // The engine reads them at its next round.
    }
  }

  private async act(job: Job, run: () => Promise<string>): Promise<boolean> {
    this.actionError.set(null);
    this.status.set('');
    try {
      this.status.set(await run());
    } catch (error) {
      this.actionError.set({ jobId: job.id, text: describeError(toApiError(error)).text });
      return false;
    }
    await this.loadJobs(this.generation);
    return true;
  }

  private async load(): Promise<void> {
    const generation = ++this.generation;
    this.device.set(null);
    this.jobs.set(null);
    this.forms.set([]);
    this.pendingRound++;
    this.pendingMarks.set(new Map());
    this.loadError.set(null);
    this.status.set('');
    this.rootWarning.set('');
    const userId = this.owner() ? undefined : this.userId()!;
    try {
      const devices = await firstValueFrom(this.devices.list({ userId, includeRevoked: true }));
      if (generation !== this.generation) return;
      const device = devices.find((d) => d.id === this.deviceId());
      if (!device) {
        this.loadError.set($localize`No existe o no tienes acceso`);
        return;
      }
      this.device.set(device);
      await this.loadJobs(generation);
    } catch (error) {
      if (generation === this.generation) this.loadError.set(describeError(toApiError(error)).text);
    }
  }

  private async loadJobs(generation: number): Promise<void> {
    try {
      const jobs = await firstValueFrom(this.api.jobs(this.deviceId(), this.owner() ? undefined : this.userId()!));
      if (generation !== this.generation) return;
      this.jobs.set(jobs);
      this.loadError.set(null);
      // Only the owner may ask (Q83); the list does not wait for the answers.
      if (this.owner() && this.device()?.userId === this.auth.user()?.id) void this.loadPending(jobs);
    } catch (error) {
      if (generation === this.generation) this.loadError.set(describeError(toApiError(error)).text);
    }
  }

  private async loadPending(jobs: readonly Job[]): Promise<void> {
    const round = ++this.pendingRound;
    const queue = [...jobs];
    const worker = async (): Promise<void> => {
      for (let job = queue.shift(); job && round === this.pendingRound; job = queue.shift()) {
        let mark: PendingDeletion | 'error' | undefined;
        try {
          mark = (await firstValueFrom(this.api.pendingDeletions(job.id))).find((d) => d.state === 'pending');
        } catch {
          mark = 'error';
        }
        if (round !== this.pendingRound) return;
        const marks = new Map(this.pendingMarks());
        if (mark) marks.set(job.id, mark);
        else marks.delete(job.id);
        this.pendingMarks.set(marks);
      }
    };
    await Promise.all(Array.from({ length: PENDING_CONCURRENCY }, worker));
  }

  private heading(): void {
    afterNextRender(() => this.host.nativeElement.querySelector('h1')?.focus(), { injector: this.injector });
  }

  private focus(target: string): void {
    afterNextRender(() => this.host.nativeElement.querySelector<HTMLElement>(`[data-focus="${target}"]`)?.focus(), { injector: this.injector });
  }
}
