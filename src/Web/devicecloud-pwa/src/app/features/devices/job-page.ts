import { ChangeDetectionStrategy, Component, ElementRef, Injector, afterNextRender, computed, inject, signal, viewChild } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { ActivatedRoute, RouterLink } from '@angular/router';
import { combineLatest, firstValueFrom } from 'rxjs';
import { ConnectivityService } from '../../core/connectivity/connectivity.service';
import { toApiError } from '../../core/http/api-error';
import { describeError } from '../../core/http/error-messages';
import { BackupApi, Job, RunSummary } from '../../shared/api/backup-api';
import { Button } from '../../shared/ui/button';
import { formatDateTime } from '../../shared/ui/format';
import { onRevisit } from '../../shared/ui/revisit';
import { runStateLabel } from '../../shared/ui/run-state';
import { RunAccess } from './run-access';
import { PendingDeletionSection } from './pending-deletion-section';
import { endReasonText } from './run-labels';
import { errorCount } from './run-stats';

/** Detail of a Job with its Runs, newest first (issue 0170). */
@Component({
  selector: 'app-job-page',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [Button, PendingDeletionSection, RouterLink],
  template: `
    <p>
      @if (job(); as job) {
        @if (owner() || userId()) {
          <a data-testid="job-back" [routerLink]="['/devices', job.deviceId, 'jobs']" [queryParams]="query()" i18n>Volver a las Copias</a>
        } @else {
          <a data-testid="job-back" routerLink="/devices" i18n>Volver a Dispositivos</a>
        }
      }
    </p>
    <h1 tabindex="-1" class="text-2xl font-semibold break-words">
      <ng-container i18n>Ejecuciones</ng-container>
      @if (job(); as job) {
        <span> · {{ job.name }}</span>
      }
    </h1>
    @if (loadError()) {
      <p class="dc-alert mt-4" role="alert">{{ loadError() }}</p>
    }
    @if (overdueSince(); as since) {
      <p class="dc-warning mt-2" data-testid="job-overdue">{{ overdueText(since) }}</p>
    }
    @if (deviceText()) {
      <p class="dc-hint mt-2" data-testid="job-device">{{ deviceText() }}</p>
    }
    @if (job(); as job) {
      @if (owner()) {
        <app-pending-deletion-section [jobId]="job.id" />
      }
    }

    @if (runs(); as runs) {
      @if (runs.length === 0) {
        <p class="dc-hint mt-4" data-testid="runs-empty" i18n>Este Job todavía no tiene Ejecuciones.</p>
      } @else {
        <ul class="mt-4 flex flex-col gap-3">
          @for (run of runs; track run.id) {
            <li class="dc-card" data-testid="run-row">
              <div class="flex flex-wrap items-center gap-3">
                <a class="font-semibold underline" [attr.data-focus]="'run-' + run.id" [routerLink]="['/runs', run.id]" [queryParams]="query()">{{ title(run) }}</a>
                <span class="dc-badge">{{ state(run) }}</span>
              </div>
              @if (run.endReason) {
                <p class="mt-1">{{ reasonText(run.endReason) }}</p>
              }
              @if (run.finishedAt) {
                <p class="dc-hint">{{ finishedText(run.finishedAt) }}</p>
              }
              <p class="dc-hint">{{ counters(run) }}</p>
            </li>
          }
        </ul>
      }
    }
    @if (moreError()) {
      <p class="dc-alert mt-3" role="alert">{{ moreError() }}</p>
    }
    @if (cursor()) {
      <button dcButton variant="secondary" type="button" class="mt-3" [attr.aria-disabled]="busy() || !online() ? 'true' : null" (click)="more()" i18n>Cargar más</button>
    }
  `,
})
export class JobPage {
  private readonly api = inject(BackupApi);
  private readonly access = inject(RunAccess);
  private readonly injector = inject(Injector);
  private readonly host = inject<ElementRef<HTMLElement>>(ElementRef);
  protected readonly online = inject(ConnectivityService).online;

  private readonly jobId = signal('');
  protected readonly userId = signal<string | null>(null);
  protected readonly query = computed(() => (this.userId() ? { userId: this.userId() } : {}));
  protected readonly job = signal<Job | null>(null);
  protected readonly owner = signal(false);
  protected readonly runs = signal<readonly RunSummary[] | null>(null);
  protected readonly cursor = signal<string | null>(null);
  protected readonly busy = signal(false);
  protected readonly loadError = signal<string | null>(null);
  protected readonly moreError = signal<string | null>(null);
  protected readonly overdueSince = signal<string | null>(null);
  protected readonly deviceText = signal('');
  private readonly deletions = viewChild(PendingDeletionSection);
  private generation = 0;
  /** Changes when the list is replaced: a page asked for with the old cursor no longer follows it. */
  private lists = 0;

  constructor() {
    const route = inject(ActivatedRoute);
    combineLatest([route.paramMap, route.queryParamMap])
      .pipe(takeUntilDestroyed())
      .subscribe(([params, query]) => {
        this.jobId.set(params.get('jobId') ?? '');
        this.userId.set(query.get('userId'));
        void this.load();
      });
    onRevisit(() => void this.reread());
  }

  protected state(run: RunSummary): string {
    return runStateLabel(run.state);
  }

  protected title(run: RunSummary): string {
    return $localize`Ejecución del ${formatDateTime(run.startedAt)}:date:`;
  }

  protected finishedText(at: string): string {
    return $localize`Terminó el ${formatDateTime(at)}:date:`;
  }

  protected reasonText(reason: string): string {
    return $localize`Motivo\: ${endReasonText(reason)}:reason:`;
  }

  protected overdueText(since: string): string {
    return $localize`Atrasado desde el ${formatDateTime(since)}:date:`;
  }

  protected counters({ stats }: RunSummary): string {
    return $localize`${stats.seen}:seen: vistos · ${stats.uploaded}:uploaded: subidos · ${stats.linked}:linked: enlazados · ${stats.deleted}:deleted: borrados · ${stats.deletionPending}:pending: pendientes de borrar · ${errorCount(stats)}:errors: errores`;
  }

  protected async more(): Promise<void> {
    const cursor = this.cursor();
    if (!cursor || this.busy() || !this.online()) return;
    const generation = this.generation;
    const lists = this.lists;
    this.busy.set(true);
    this.moreError.set(null);
    try {
      const page = await firstValueFrom(this.api.runs(this.jobId(), cursor));
      if (generation !== this.generation || lists !== this.lists) return;
      const known = new Set(this.runs()!.map((run) => run.id));
      const added = page.items.filter((run) => !known.has(run.id));
      this.runs.set([...this.runs()!, ...added]);
      this.cursor.set(page.nextCursor);
      // The button goes away with the last page: the focus goes to the first Run it brought.
      if (!page.nextCursor) this.focus(added.length ? `[data-focus="run-${added[0].id}"]` : 'h1');
    } catch (error) {
      if (generation === this.generation) this.moreError.set(describeError(toApiError(error)).text);
    } finally {
      if (generation === this.generation) this.busy.set(false);
    }
  }

  /**
   * Without blanking the screen: the Runs already loaded with «Cargar más» stay below the newest ones, unless the
   * newest page does not reach them: then it replaces them, so that no Runs are missing in between.
   */
  private async reread(): Promise<void> {
    if (!this.runs()) return this.loadError() ? this.load() : undefined;
    const generation = this.generation;
    try {
      const job = await firstValueFrom(this.api.job(this.jobId()));
      if (generation !== this.generation) return;
      this.job.set(job);
      void this.deletions()?.reread();
      void this.loadDevice(job, generation);
      const page = await firstValueFrom(this.api.runs(job.id));
      if (generation !== this.generation) return;
      const fresh = new Set(page.items.map((run) => run.id));
      const loaded = this.runs()!;
      let older = loaded.filter((run) => !fresh.has(run.id));
      if (older.length === loaded.length) {
        older = [];
        this.lists++;
      }
      // With nothing older on screen, this page says whether there is more.
      if (!older.length) this.cursor.set(page.nextCursor);
      this.runs.set([...page.items, ...older]);
    } catch {
      // What is on screen stays: the next visit reads it again.
    }
  }

  private async load(): Promise<void> {
    const generation = ++this.generation;
    this.job.set(null);
    this.runs.set(null);
    this.cursor.set(null);
    this.busy.set(false);
    this.loadError.set(null);
    this.moreError.set(null);
    this.overdueSince.set(null);
    this.deviceText.set('');
    try {
      const job = await firstValueFrom(this.api.job(this.jobId()));
      if (generation !== this.generation) return;
      const owner = await this.access.owns(job);
      if (generation !== this.generation) return;
      this.job.set(job);
      this.owner.set(owner);
      // The state of the Device is extra information: the Runs are listed even if it fails.
      void this.loadDevice(job, generation);
      const page = await firstValueFrom(this.api.runs(job.id));
      if (generation !== this.generation) return;
      this.runs.set(page.items);
      this.cursor.set(page.nextCursor);
    } catch (error) {
      if (generation === this.generation) this.loadError.set(describeError(toApiError(error)).text);
    }
  }

  private async loadDevice(job: Job, generation: number): Promise<void> {
    try {
      const status = await firstValueFrom(this.api.deviceStatus(job.deviceId));
      if (generation !== this.generation) return;
      this.overdueSince.set(status.jobs.find((j) => j.id === job.id)?.overdueSince ?? null);
      this.deviceText.set(
        status.lastContactAt
          ? $localize`Último contacto del Dispositivo\: ${formatDateTime(status.lastContactAt)}:date:`
          : $localize`El Dispositivo todavía no ha contactado`,
      );
    } catch {
      if (generation === this.generation) this.deviceText.set($localize`No se pudo consultar el estado del Dispositivo`);
    }
  }

  private focus(selector: string): void {
    afterNextRender(() => this.host.nativeElement.querySelector<HTMLElement>(selector)?.focus(), { injector: this.injector });
  }
}
