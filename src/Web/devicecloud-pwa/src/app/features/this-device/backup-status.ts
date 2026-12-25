import { HttpErrorResponse } from '@angular/common/http';
import { ChangeDetectionStrategy, Component, DestroyRef, PendingTasks, computed, effect, inject, input, signal, untracked } from '@angular/core';
import { RouterLink } from '@angular/router';
import { firstValueFrom } from 'rxjs';
import { isNoResponse } from '../../core/http/api-error';
import { BackupApi, Job } from '../../shared/api/backup-api';
import { DeviceStatus, JobStatus, RunProgressEvent } from '../../shared/native/bridge';
import { DEVICE_CLOUD_BACKUP } from '../../shared/native/shell';
import { Button } from '../../shared/ui/button';
import { endReasonText } from '../../shared/ui/end-reason';
import { injectFocus } from '../../shared/ui/focus';
import { formatBytes, formatDateTime } from '../../shared/ui/format';
import { RegrantSource } from '../../shared/native/regrant-source';
import { actionError } from '../../shared/native/action-error';
import { isTerminalPhase, noticeView, phaseText, sourceView } from './status-texts';
import { ThisPhone } from './this-phone';

/** After this long without progress a requested copy is no longer announced as about to start. */
const REQUEST_PATIENCE_MS = 30_000;

/** What the server says about the Jobs of this phone. */
interface ServerData {
  readonly reachable: boolean;
  /** The server answered with an error: it is not a matter of the connection. */
  readonly failed?: boolean;
  readonly overdue: ReadonlySet<string>;
  /** Per Job: the end of its last successful Run, or null when there is none. Jobs without the field are left out. */
  readonly lastSuccess: ReadonlyMap<string, string | null>;
}

/** What was heard of a Job since the phone was last read; it lapses once the phone reports another end of Run. */
interface Heard {
  readonly since: string | undefined;
  readonly event?: RunProgressEvent;
}

/**
 * State of the copies of this phone (issue 0249): what the plugin knows, completed with what only the server knows
 * (the last successful Run and whether a Job is overdue). Progress is live and only the phase is announced.
 */
@Component({
  selector: 'app-backup-status',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [RouterLink, Button, RegrantSource],
  template: `
    <section class="dc-card mt-6" aria-labelledby="backup-status-title">
      <h2 i18n id="backup-status-title" tabindex="-1" class="text-lg font-semibold">Copias</h2>
      @for (notice of notices(); track $index) {
        <p class="mt-2 break-words" [class]="notice.severity === 'error' ? 'dc-alert' : notice.severity === 'warning' ? 'dc-warning' : 'dc-hint'">
          {{ notice.text }}
        </p>
      }
      @if (views().length === 0) {
        <p i18n class="dc-hint mt-2">Este móvil todavía no tiene ninguna copia configurada.</p>
      } @else {
        <p i18n class="dc-hint mt-2">Copia ahora aunque no se cumplan las condiciones (Wi-Fi o cargando).</p>
      }
      <ul class="mt-2 space-y-4">
        @for (view of views(); track view.job.jobId) {
          <li class="break-words">
            <h3 class="font-semibold">{{ view.job.name }}</h3>
            @if (!view.job.enabled) {
              <p i18n class="dc-hint">Desactivado</p>
            }
            @if (view.lastSuccess; as success) {
              <p>{{ success }}</p>
            }
            @if (view.endReason; as reason) {
              <p class="dc-hint"><ng-container i18n>La última Ejecución terminó así:</ng-container> {{ reason }}</p>
            }
            @if (view.next; as next) {
              <p class="dc-hint">{{ next }}</p>
            }
            @if (view.quota) {
              @if (view.missing; as missing) {
                <p i18n class="dc-alert mt-1">No cabe: faltan {{ missing }} en el destino.</p>
              } @else {
                <p i18n class="dc-alert mt-1">No cabe: no hay cuota suficiente en el destino.</p>
              }
              <a class="dc-touch underline" [routerLink]="['/jobs', view.job.jobId]" i18n>Ver la copia «{{ view.job.name }}»</a>
            }
            @if (view.overdue) {
              <p i18n class="dc-warning mt-1">La copia «{{ view.job.name }}» va con retraso: quitar las restricciones de batería ayuda a que se haga a su hora.</p>
            }
            <ul class="mt-1">
              @for (source of view.sources; track $index) {
                <li>
                  {{ source.summary }}
                  @for (permission of source.permissions; track permission) {
                    <p class="dc-warning mt-1">{{ permission }}</p>
                  }
                  @if (source.permissions.length) {
                    <app-regrant-source class="mt-1 block" [name]="source.name" [permissions]="source.missing" [clientPath]="source.clientPath" (granted)="regranted()" />
                  }
                </li>
              }
            </ul>
            <div role="status" class="mt-2">
              @if (view.progress; as progress) {
                <p><ng-container i18n>Copia de «{{ view.job.name }}»:</ng-container> {{ phase(progress.phase) }}</p>
              } @else if (view.requested === 'offline') {
                <p i18n class="dc-hint">Se ha pedido la copia: empezará cuando vuelva la conexión.</p>
              } @else if (view.requested === 'late') {
                <p i18n class="dc-hint">La copia pedida todavía no ha empezado: Android decide el momento.</p>
              } @else if (view.requested === 'soon') {
                <p i18n class="dc-hint">Se ha pedido la copia: empezará en unos segundos.</p>
              }
            </div>
            @if (view.progress; as progress) {
              <progress class="w-full" [attr.aria-label]="progressLabel(view.job.name)"></progress>
              <p class="dc-hint">{{ counts(progress) }}</p>
            }
            @if (view.job.enabled) {
              <button dcButton class="mt-2" type="button" [disabled]="busy() || view.running" (click)="runNow(view.job.jobId)" i18n>Copiar ahora</button>
            }
          </li>
        }
      </ul>
      @if (running()) {
        <p i18n class="dc-hint mt-3">Detener para la copia en un punto seguro: lo ya subido se conserva y lo que falte se copiará en la siguiente hora programada.</p>
        <button dcButton variant="secondary" class="mt-2" type="button" [disabled]="busy()" (click)="stop()" i18n>Detener</button>
      }
      <p role="status" class="dc-hint mt-2">{{ granted() }}</p>
      @if (error(); as message) {
        <p role="alert" class="dc-alert mt-2">{{ message }}</p>
      }
    </section>
  `,
})
export class BackupStatus {
  private readonly bridge = inject(DEVICE_CLOUD_BACKUP);
  private readonly api = inject(BackupApi);
  private readonly phone = inject(ThisPhone);
  private readonly pending = inject(PendingTasks);
  private readonly focus = injectFocus();

  readonly status = input.required<DeviceStatus>();

  protected readonly busy = signal(false);
  protected readonly error = signal<string | null>(null);
  protected readonly granted = signal('');
  private readonly server = signal<ServerData | null>(null);
  private readonly live = signal<ReadonlyMap<string, Heard>>(new Map());
  private readonly requested = signal<ReadonlyMap<string, Heard>>(new Map());
  /** The requests that have waited too long. */
  private readonly late = signal<ReadonlySet<Heard>>(new Set());
  private readonly timers: ReturnType<typeof setTimeout>[] = [];
  /** Start of the Runs stopped here: the phone may go on reporting them as unfinished. */
  private readonly stopped = signal<ReadonlySet<string>>(new Set());
  private loads = 0;

  protected readonly views = computed(() => {
    const status = this.status();
    const server = this.server();
    const exempt = status.battery.optimizationExempt;
    return status.jobs.map((job) => {
      const progress = current(this.live().get(job.jobId), job)?.event ?? null;
      const run = job.lastRun;
      const unfinished = !!run && !run.finishedAt && !isTerminalPhase(run.phase) && !this.stopped().has(run.startedAt);
      const quota = status.notices.find((n) => n.key === `quota_exceeded:${job.jobId}`);
      const request = current(this.requested().get(job.jobId), job);
      return {
        job,
        progress,
        requested: request && (!this.phone.online() ? 'offline' : this.late().has(request) ? 'late' : 'soon'),
        running: !!progress || unfinished,
        lastSuccess: server ? successText(server, job.jobId) : null,
        endReason: run?.endReason ? endReasonText(run.endReason) : null,
        next: job.enabled && job.nextRunAt ? $localize`Próxima copia prevista hacia el ${formatDateTime(job.nextRunAt)}:date: (aproximada: Android decide el momento)` : null,
        quota: run?.endReason === 'quota_exceeded' || !!quota,
        missing: quota?.missingBytes ? formatBytes(quota.missingBytes) : null,
        overdue: !exempt && !!server?.overdue.has(job.jobId),
        sources: job.sources.map((source) => ({
          ...sourceView(source),
          name: source.name,
          missing: source.missingPermissions,
          clientPath: () => this.clientPathOf(job.jobId, source.name),
        })),
      };
    });
  });

  protected readonly running = computed(() => this.views().some((view) => view.running));

  /** Without those already said next to their Job or above, by the page. */
  protected readonly notices = computed(() => {
    const status = this.status();
    const said = new Set<string>(status.jobs.map((job) => `quota_exceeded:${job.jobId}`));
    if (status.credentialState === 'protocol_unsupported') said.add('protocolUnsupported');
    if (status.credentialState === 'credential_not_persisted') said.add('credential_not_persisted');
    return status.notices.filter((notice) => !said.has(notice.key)).map((notice) => noticeView(notice, status.jobs));
  });

  /** The server is read again when a Run ends, the Jobs change or the connection comes back. */
  private readonly serverKey = computed(() =>
    JSON.stringify([this.status().deviceId, this.phone.online(), this.status().jobs.map((j) => [j.jobId, j.lastRun?.finishedAt])]),
  );

  constructor() {
    effect(() => {
      this.serverKey();
      untracked(() => this.pending.run(() => this.load()));
    });
    const listener = this.bridge.addListener('runProgress', (event) => this.heard(event));
    inject(DestroyRef).onDestroy(() => {
      this.loads++;
      this.timers.forEach(clearTimeout);
      void listener.then((handle) => handle.remove()).catch(() => undefined);
    });
  }

  protected phase(phase: string): string {
    return phaseText(phase);
  }

  protected progressLabel(job: string): string {
    return $localize`Copia de «${job}:job:»`;
  }

  protected counts(event: RunProgressEvent): string {
    return $localize`${event.files}:files: ficheros · ${formatBytes(event.bytes)}:size:`;
  }

  protected runNow(jobId: string): Promise<void> {
    return this.act(async () => {
      await this.bridge.runNow({ jobId });
      if (!this.live().has(jobId)) this.waitFor(jobId);
    });
  }

  private waitFor(jobId: string): void {
    const request: Heard = { since: this.finishedAt(jobId) };
    this.requested.update((all) => new Map(all).set(jobId, request));
    this.timers.push(setTimeout(() => this.late.update((all) => new Set([...all, request])), REQUEST_PATIENCE_MS));
  }

  protected stop(): Promise<void> {
    return this.act(async () => {
      await this.bridge.stopRun();
      const unfinished = this.status().jobs.flatMap((job) => (job.lastRun && !job.lastRun.finishedAt ? [job.lastRun.startedAt] : []));
      this.stopped.update((all) => new Set([...all, ...unfinished]));
      this.live.set(new Map());
      this.requested.set(new Map());
    });
  }

  protected regranted(): void {
    this.granted.set($localize`Permiso concedido de nuevo.`);
    // The button goes away with the missing permission.
    this.focus('#backup-status-title');
    void this.phone.refresh();
  }

  /** The phone does not report the URI of a source: the server does. */
  private async clientPathOf(jobId: string, name: string): Promise<string | null> {
    const jobs = await firstValueFrom(this.api.jobs(this.status().deviceId!));
    return jobs.find((job) => job.id === jobId)?.sources.find((source) => source.name === name)?.clientPath ?? null;
  }

  private async act(operation: () => Promise<void>): Promise<void> {
    this.busy.set(true);
    this.error.set(null);
    try {
      await operation();
      await this.phone.refresh();
    } catch (failure) {
      this.error.set(actionError(failure));
    }
    this.busy.set(false);
  }

  private heard(event: RunProgressEvent): void {
    const { jobId } = event;
    this.requested.update((all) => without(all, jobId));
    if (isTerminalPhase(event.phase)) {
      this.live.update((all) => without(all, jobId));
      void this.phone.refresh();
    } else {
      this.live.update((all) => new Map(all).set(jobId, { since: this.finishedAt(jobId), event }));
    }
  }

  private finishedAt(jobId: string): string | undefined {
    return this.status().jobs.find((job) => job.jobId === jobId)?.lastRun?.finishedAt;
  }

  private async load(): Promise<void> {
    const load = ++this.loads;
    const { deviceId } = this.status();
    if (!deviceId) return;
    const data = await firstValueFrom(this.api.jobs(deviceId))
      .then((jobs) => serverData(jobs))
      .catch((error: unknown) => ({
        reachable: false,
        failed: error instanceof HttpErrorResponse && !isNoResponse(error.status, error.error),
        overdue: new Set<string>(),
        lastSuccess: new Map<string, string | null>(),
      }));
    if (load === this.loads) this.server.set(data);
  }
}

function current(heard: Heard | undefined, job: JobStatus): Heard | undefined {
  return heard && heard.since === job.lastRun?.finishedAt ? heard : undefined;
}

function without<T>(all: ReadonlyMap<string, T>, key: string): ReadonlyMap<string, T> {
  const next = new Map(all);
  next.delete(key);
  return next;
}

function serverData(jobs: readonly Job[]): ServerData {
  return {
    reachable: true,
    overdue: new Set(jobs.filter((job) => job.overdueSince).map((job) => job.id)),
    lastSuccess: new Map(jobs.flatMap((job) => (job.lastSuccessfulRunAt === undefined ? [] : [[job.id, job.lastSuccessfulRunAt] as const]))),
  };
}

/** Only the server knows it: what the phone reports of its last Run does not say whether it was a success. */
function successText(server: ServerData, jobId: string): string | null {
  if (server.failed) return $localize`Fecha de la última Ejecución correcta no disponible\: el servidor ha respondido con un error.`;
  if (!server.reachable) return $localize`Fecha de la última Ejecución correcta no disponible sin conexión con el servidor.`;
  const at = server.lastSuccess.get(jobId);
  if (at === undefined) return null;
  return at === null ? $localize`Todavía no hay ninguna Ejecución correcta.` : $localize`Última Ejecución correcta: ${formatDateTime(at)}:date:`;
}
