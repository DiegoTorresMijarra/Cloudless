import { LiveAnnouncer } from '@angular/cdk/a11y';
import { DIALOG_DATA, DialogRef } from '@angular/cdk/dialog';
import { ChangeDetectionStrategy, Component, ElementRef, Injector, afterNextRender, inject, signal } from '@angular/core';
import { firstValueFrom } from 'rxjs';
import { ConnectivityService } from '../../core/connectivity/connectivity.service';
import { toApiError } from '../../core/http/api-error';
import { describeError } from '../../core/http/error-messages';
import { ContentApi, Version } from '../../shared/api/content-api';
import { NodeAction } from '../../shared/api/node-api';
import { AppDialogs } from '../../shared/ui/app-dialogs';
import { Button } from '../../shared/ui/button';
import { BytesPipe, DateTimePipe, formatDateTime } from '../../shared/ui/format';
import { AuthorNames, Authors, authorLabel } from './authors';
import { Downloads } from './downloads';
import type { PreviewData } from './preview-panel';

export interface VersionsData {
  readonly nodeId: string;
  readonly name: string;
  readonly actions: readonly NodeAction[];
  /** A Version was restored or deleted: what is behind the panel is stale. */
  readonly changed: () => void;
}

/** Refusals that say the list on screen is old. */
const STALE = ['node_in_trash', 'version_not_found', 'version_already_current', 'cannot_delete_current_version'];

const NO_NAMES: AuthorNames = { users: new Map(), devices: new Map(), tokens: new Map() };

/** The Versions of a File, newest first (storage.md section 2.4), over the explorer. */
@Component({
  selector: 'app-versions-panel',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [Button, BytesPipe, DateTimePipe],
  template: `
    <div class="dc-dialog">
      <h2 id="versions-title" tabindex="-1" class="break-words" i18n>Versiones de {{ data.name }}</h2>
      <div class="min-h-6 mt-2 text-red-700 dark:text-red-300" role="alert">{{ error() }}</div>
      @if (versions(); as list) {
        <ul class="mt-2 max-h-[60vh] overflow-y-auto">
          @for (version of list; track version.id) {
            <li class="border-t border-slate-300 py-3 dark:border-slate-700" tabindex="-1" data-testid="version">
              <p class="flex flex-wrap gap-x-3">
                <strong>{{ version.uploadedAt | dcDate }}</strong>
                <span>{{ version.size | dcBytes }}</span>
                @if (version.isCurrent) {
                  <span class="rounded border border-current px-1 text-sm" i18n>Actual</span>
                }
              </p>
              <p class="dc-hint">{{ author(version) }}</p>
              @if (version.sourceMTime) {
                <p class="dc-hint" i18n>Modificado el {{ version.sourceMTime | dcDate }}</p>
              }
              @if (version.restoredFromVersionId) {
                <p class="dc-hint">{{ restoredFrom(version.restoredFromVersionId) }}</p>
              }
              <div class="mt-2 flex flex-wrap gap-2">
                <button dcButton variant="secondary" type="button" data-testid="version-preview" [attr.aria-label]="labels.preview(version)" [disabled]="!online()" (click)="preview(version)" i18n>Vista previa</button>
                <button dcButton variant="secondary" type="button" data-testid="version-download" [attr.aria-label]="labels.download(version)" [disabled]="!online()" (click)="download(version)" i18n>Descargar</button>
                @if (!version.isCurrent && can('restore')) {
                  <button dcButton variant="secondary" type="button" data-testid="version-restore" [attr.aria-label]="labels.restore(version)" [disabled]="busy() || !online()" (click)="restore(version)" i18n>Restaurar</button>
                }
                @if (!version.isCurrent && can('delete') && can('history')) {
                  <button dcButton variant="secondary" type="button" data-testid="version-delete" [attr.aria-label]="labels.remove(version)" [disabled]="busy() || !online()" (click)="remove(version)" i18n>Borrar</button>
                }
              </div>
            </li>
          }
        </ul>
      } @else if (!error()) {
        <p role="status" i18n>Cargando…</p>
      }
      <div class="mt-4 flex justify-end">
        <button dcButton type="button" [attr.aria-disabled]="busy()" (click)="close()" i18n>Cerrar</button>
      </div>
    </div>
  `,
})
export class VersionsPanel {
  protected readonly data = inject<VersionsData>(DIALOG_DATA);
  protected readonly ref = inject<DialogRef<void>>(DialogRef);
  protected readonly online = inject(ConnectivityService).online;
  private readonly api = inject(ContentApi);
  private readonly authors = inject(Authors);
  private readonly dialogs = inject(AppDialogs);
  private readonly downloads = inject(Downloads);
  private readonly announcer = inject(LiveAnnouncer);
  private readonly injector = inject(Injector);
  private readonly host = inject<ElementRef<HTMLElement>>(ElementRef);

  protected readonly versions = signal<readonly Version[] | null>(null);
  protected readonly error = signal('');
  protected readonly busy = signal(false);
  private readonly names = signal(NO_NAMES);

  /** Each starts with the visible text of its button and says which Version (WCAG 2.5.3). */
  protected readonly labels = {
    preview: (v: Version) => $localize`Vista previa de la Versión del ${formatDateTime(v.uploadedAt)}:date:`,
    download: (v: Version) => $localize`Descargar la Versión del ${formatDateTime(v.uploadedAt)}:date:`,
    restore: (v: Version) => $localize`Restaurar la Versión del ${formatDateTime(v.uploadedAt)}:date:`,
    remove: (v: Version) => $localize`Borrar la Versión del ${formatDateTime(v.uploadedAt)}:date:`,
  };

  constructor() {
    void this.authors.names().then((names) => this.names.set(names));
    void this.load();
  }

  protected can(action: NodeAction): boolean {
    return this.data.actions.includes(action);
  }

  protected author(version: Version): string {
    return authorLabel(version.uploadedBy, this.names());
  }

  protected restoredFrom(versionId: string): string {
    const from = this.versions()?.find((version) => version.id === versionId);
    return from
      ? $localize`Restaurada de la Versión del ${formatDateTime(from.uploadedAt)}:date:`
      : $localize`Restaurada de una Versión anterior`;
  }

  protected download(version: Version): void {
    void this.downloads.file(this.data.nodeId, version.id);
  }

  protected async preview(version: Version): Promise<void> {
    const data: PreviewData = {
      id: this.data.nodeId,
      versioned: true,
      items: [{ id: this.data.nodeId, name: this.data.name, versionId: version.id }],
    };
    const { PreviewPanel } = await import('./preview-panel');
    await this.dialogs.open(PreviewPanel, { data, labelledBy: 'preview-title' });
  }

  protected async restore(version: Version): Promise<void> {
    await this.change(
      () => this.api.restoreVersion(this.data.nodeId, version.id),
      $localize`Versión restaurada`,
      0,
    );
  }

  protected async remove(version: Version): Promise<void> {
    const date = formatDateTime(version.uploadedAt);
    const confirmed = await this.dialogs.confirm({
      title: $localize`Borrar la Versión`,
      message: $localize`Se borrará la Versión del ${date}:date: de «${this.data.name}:name:». No se puede deshacer.`,
      confirmLabel: $localize`Borrar`,
    });
    if (!confirmed) return;
    const index = this.versions()?.indexOf(version) ?? 0;
    await this.change(() => this.api.deleteVersion(this.data.nodeId, version.id), $localize`Versión borrada`, index);
  }

  private async load(): Promise<void> {
    try {
      this.versions.set(await firstValueFrom(this.api.versions(this.data.nodeId)));
    } catch (error) {
      this.error.set(describeError(toApiError(error)).text);
    }
  }

  protected close(): void {
    if (!this.busy()) this.ref.close();
  }

  /** While a change is on its way the dialog stays: its outcome has to be seen. */
  private setBusy(busy: boolean): void {
    this.busy.set(busy);
    this.ref.disableClose = busy;
  }

  /** Runs a change and reads the list again, leaving the focus on the row at `focus`. */
  private async change(operation: () => ReturnType<ContentApi['restoreVersion']> | ReturnType<ContentApi['deleteVersion']>, done: string, focus: number): Promise<void> {
    if (this.busy()) return;
    this.setBusy(true);
    this.error.set('');
    try {
      await firstValueFrom<unknown>(operation());
    } catch (error) {
      const apiError = toApiError(error);
      this.error.set(describeError(apiError).text);
      if (STALE.includes(apiError.code ?? '')) {
        this.data.changed();
        await this.load();
      }
      this.setBusy(false);
      return;
    }
    this.data.changed();
    await this.load();
    this.setBusy(false);
    void this.announcer.announce(done);
    afterNextRender(
      () => {
        const rows = this.host.nativeElement.querySelectorAll<HTMLElement>('[data-testid="version"]');
        (rows[Math.min(focus, rows.length - 1)] ?? this.host.nativeElement.querySelector<HTMLElement>('h2'))?.focus();
      },
      { injector: this.injector },
    );
  }
}
