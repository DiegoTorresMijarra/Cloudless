import { ChangeDetectionStrategy, Component, ElementRef, Injector, afterNextRender, computed, inject, signal } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { ActivatedRoute, RouterLink } from '@angular/router';
import { combineLatest, firstValueFrom } from 'rxjs';
import { ConnectivityService } from '../../core/connectivity/connectivity.service';
import { toApiError } from '../../core/http/api-error';
import { describeError } from '../../core/http/error-messages';
import { BackupApi, Job, RunDetail, RunIssue, RunIssues } from '../../shared/api/backup-api';
import { onRevisit } from '../../shared/ui/revisit';
import { AppDialogs } from '../../shared/ui/app-dialogs';
import { Button } from '../../shared/ui/button';
import { formatBytes, formatDateTime } from '../../shared/ui/format';
import { runStateLabel } from '../../shared/ui/run-state';
import { RunAccess } from './run-access';
import { endReasonText, issueHelp, issueText } from './run-labels';

/** Report of a Run and its cancellation (issue 0170, Q82). */
@Component({
  selector: 'app-run-page',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [Button, RouterLink],
  template: `
    <p>
      @if (run(); as run) {
        <a data-testid="run-back" [routerLink]="['/jobs', run.jobId]" [queryParams]="query()" i18n>Volver a las Ejecuciones</a>
      }
    </p>
    <h1 tabindex="-1" class="text-2xl font-semibold break-words">
      <ng-container i18n>Informe de la Ejecución</ng-container>
      @if (job(); as job) {
        <span> · {{ job.name }}</span>
      }
    </h1>
    @if (error()) {
      <p class="dc-alert mt-4" role="alert">{{ error() }}</p>
    }
    <p class="mt-2" role="status">{{ status() }}</p>

    @if (run(); as run) {
      <p class="mt-2"><span class="dc-badge" data-testid="run-state">{{ state(run) }}</span></p>
      @if (run.endReason) {
        <p class="mt-2" data-testid="run-reason">{{ reasonText(run.endReason) }}</p>
      }
      <p class="dc-hint mt-2">{{ startedText(run.startedAt) }}</p>
      @if (run.finishedAt) {
        <p class="dc-hint">{{ finishedText(run.finishedAt) }}</p>
      }

      @if (active()) {
        <div class="mt-3">
          <button
            dcButton
            variant="secondary"
            type="button"
            [attr.aria-disabled]="!allowed() || busy() || !online() ? 'true' : null"
            [attr.aria-describedby]="allowed() ? null : 'run-cancel-reason'"
            (click)="cancel()"
            i18n
          >Cancelar Ejecución</button>
          @if (!allowed()) {
            <p class="dc-hint mt-1" id="run-cancel-reason">{{ deniedText }}</p>
          }
        </div>
      }

      <h2 class="mt-6 text-lg font-semibold" i18n>Contadores</h2>
      <dl class="mt-2 grid grid-cols-[auto_1fr] gap-x-4 gap-y-1" data-testid="run-stats">
        @for (row of counters(); track row.label) {
          <dt>{{ row.label }} </dt>
          <dd>{{ row.value }}</dd>
        }
      </dl>
      @for (group of byCode(); track group.title) {
        <h2 class="mt-6 text-lg font-semibold">{{ group.title }}</h2>
        <ul class="mt-2" data-testid="run-codes">
          @for (entry of group.entries; track entry.code) {
            <li>{{ entry.text }}: {{ entry.count }}</li>
          }
        </ul>
      }

      @if (issues(); as issues) {
        <h2 class="mt-6 text-lg font-semibold" i18n>Incidencias</h2>
        @if (issues.items.length === 0) {
          <p class="dc-hint mt-2" data-testid="run-no-issues" i18n>Sin incidencias.</p>
        } @else {
          @if (issues.truncated) {
            <p class="dc-warning mt-2" data-testid="run-truncated" i18n>Solo se muestran las primeras incidencias; los contadores las incluyen todas.</p>
          }
          <ul class="mt-2 flex flex-col gap-2">
            @for (issue of issues.items; track $index) {
              <li class="dc-card" data-testid="run-issue">
                <p><span class="dc-badge">{{ severity(issue) }}</span> <span>{{ text(issue) }}</span></p>
                <p class="dc-hint break-all">{{ place(issue) }}</p>
              @if (help(issue.code); as help) {
                <p class="mt-1" data-testid="run-issue-help">{{ help }}</p>
              }
              </li>
            }
          </ul>
        }
      }
    }
  `,
})
export class RunPage {
  private readonly api = inject(BackupApi);
  private readonly access = inject(RunAccess);
  private readonly dialogs = inject(AppDialogs);
  private readonly injector = inject(Injector);
  private readonly host = inject<ElementRef<HTMLElement>>(ElementRef);
  protected readonly online = inject(ConnectivityService).online;

  protected readonly deniedText = $localize`Solo el propietario o el superadmin`;

  private readonly runId = signal('');
  protected readonly userId = signal<string | null>(null);
  protected readonly query = computed(() => (this.userId() ? { userId: this.userId() } : {}));
  protected readonly run = signal<RunDetail | null>(null);
  protected readonly job = signal<Job | null>(null);
  protected readonly issues = signal<RunIssues | null>(null);
  protected readonly allowed = signal(false);
  protected readonly busy = signal(false);
  protected readonly error = signal<string | null>(null);
  protected readonly status = signal('');
  protected readonly active = computed(() => this.run()?.state === 'planning' || this.run()?.state === 'uploading');
  protected readonly counters = computed(() => {
    const s = this.run()!.stats;
    const row = (label: string, value: string | number) => ({ label, value });
    return [
      row($localize`Vistos`, s.seen),
      row($localize`Sin cambios`, s.unchanged),
      row($localize`Enlazados`, s.linked),
      row($localize`Tamaño enlazado`, formatBytes(s.linkedBytes)),
      row($localize`Subidos`, s.uploaded),
      row($localize`Tamaño subido`, formatBytes(s.uploadedBytes)),
      row($localize`Enviados a la papelera`, s.deleted),
      row($localize`Pendientes de borrar`, s.deletionPending),
      row($localize`Borrados no encontrados`, s.deletionNotFound),
      row($localize`Cambiaron durante la copia`, s.skippedChanging),
      row($localize`Sin subir`, s.notUploaded),
      row($localize`Guardados después de terminar`, s.lateCommits),
    ];
  });
  protected readonly byCode = computed(() => {
    const s = this.run()!.stats;
    const group = (title: string, codes: Readonly<Record<string, number>>) => ({
      title,
      entries: Object.entries(codes).map(([code, count]) => ({ code, count, text: issueText(code, '') })),
    });
    return [group($localize`Errores por tipo`, s.errorsByCode), group($localize`Avisos por tipo`, s.warningsByCode)].filter((g) => g.entries.length > 0);
  });
  private generation = 0;
  /** Changes with each read and each action: the answer of a read that was in flight is dropped. */
  private reads = 0;

  constructor() {
    const route = inject(ActivatedRoute);
    combineLatest([route.paramMap, route.queryParamMap])
      .pipe(takeUntilDestroyed())
      .subscribe(([params, query]) => {
        this.runId.set(params.get('runId') ?? '');
        this.userId.set(query.get('userId'));
        void this.load();
      });
    onRevisit(() => void this.reread());
  }

  protected state(run: RunDetail): string {
    return runStateLabel(run.state);
  }

  protected reasonText(reason: string): string {
    return $localize`Motivo\: ${endReasonText(reason)}:reason:`;
  }

  protected startedText(at: string): string {
    return $localize`Empezó el ${formatDateTime(at)}:date:`;
  }

  protected finishedText(at: string): string {
    return $localize`Terminó el ${formatDateTime(at)}:date:`;
  }

  protected text(issue: RunIssue): string {
    return issueText(issue.code, issue.source);
  }

  protected severity(issue: RunIssue): string {
    return issue.severity === 'warning' ? $localize`Aviso` : $localize`Error`;
  }

  /** The path is relative to the origin; the server never gives the path on the computer. */
  protected readonly help = issueHelp;

  protected place(issue: RunIssue): string {
    return issue.path ? `${issue.source} / ${issue.path}` : issue.source;
  }

  protected async cancel(): Promise<void> {
    if (!this.allowed() || this.busy() || !this.online()) return;
    const generation = this.generation;
    const confirmed = await this.dialogs.confirm({
      title: $localize`Cancelar la Ejecución`,
      message: $localize`Se detiene la copia en curso. Lo que ya se haya copiado se conserva.`,
      confirmLabel: $localize`Cancelar la Ejecución`,
    });
    if (!confirmed || generation !== this.generation) return;
    this.reads++;
    this.busy.set(true);
    this.error.set(null);
    this.status.set('');
    let ended = true;
    try {
      await firstValueFrom(this.api.cancelRun(this.runId()));
      this.status.set($localize`Ejecución cancelada.`);
    } catch (error) {
      const apiError = toApiError(error);
      ended = apiError.code === 'run_not_active';
      this.error.set(describeError(apiError).text);
    }
    if (generation !== this.generation) return;
    if (ended) await this.reload(generation);
    this.busy.set(false);
  }

  /** Without blanking the screen or moving the focus; what failed to load is loaded from the start. */
  private async reread(): Promise<void> {
    if (!this.run()) return this.error() ? this.load() : undefined;
    if (this.busy()) return;
    const generation = this.generation;
    const read = ++this.reads;
    try {
      const run = await firstValueFrom(this.api.run(this.runId()));
      if (generation !== this.generation || read !== this.reads) return;
      this.run.set(run);
      await this.loadIssues(generation);
    } catch {
      // What is on screen stays: the next visit reads it again.
    }
  }

  /** After an end: the button goes away, so the focus moves to the heading. */
  private async reload(generation: number): Promise<void> {
    try {
      const run = await firstValueFrom(this.api.run(this.runId()));
      if (generation !== this.generation) return;
      this.run.set(run);
      if (!this.active()) this.heading();
      await this.loadIssues(generation);
    } catch (error) {
      if (generation === this.generation) this.error.set(describeError(toApiError(error)).text);
    }
  }

  private async load(): Promise<void> {
    const generation = ++this.generation;
    this.run.set(null);
    this.job.set(null);
    this.issues.set(null);
    this.allowed.set(false);
    this.busy.set(false);
    this.error.set(null);
    this.status.set('');
    try {
      const run = await firstValueFrom(this.api.run(this.runId()));
      if (generation !== this.generation) return;
      // Who may cancel is known before the button is shown. A deleted Job has no name and no owner to check.
      const job = await firstValueFrom(this.api.job(run.jobId)).catch(() => null);
      const owner = job ? await this.access.owns(job) : false;
      if (generation !== this.generation) return;
      this.job.set(job);
      this.allowed.set(owner || this.access.superadmin());
      this.run.set(run);
      await this.loadIssues(generation);
    } catch (error) {
      if (generation === this.generation) this.error.set(describeError(toApiError(error)).text);
    }
  }

  private async loadIssues(generation: number): Promise<void> {
    const issues = await firstValueFrom(this.api.runIssues(this.runId()));
    if (generation === this.generation) this.issues.set(issues);
  }

  private heading(): void {
    afterNextRender(() => this.host.nativeElement.querySelector('h1')?.focus(), { injector: this.injector });
  }
}
