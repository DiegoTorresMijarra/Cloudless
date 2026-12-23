import { LiveAnnouncer } from '@angular/cdk/a11y';
import { DIALOG_DATA, DialogRef } from '@angular/cdk/dialog';
import { ChangeDetectionStrategy, Component, ElementRef, Injector, afterNextRender, inject, signal } from '@angular/core';
import { Observable, firstValueFrom, map } from 'rxjs';
import { ConnectivityService } from '../../core/connectivity/connectivity.service';
import { ApiError, toApiError } from '../../core/http/api-error';
import { describeError } from '../../core/http/error-messages';
import { PathSegment } from '../../shared/api/node-api';
import { FolderVersioning, StorageApi } from '../../shared/api/storage-api';
import { AppDialogs } from '../../shared/ui/app-dialogs';
import { Button } from '../../shared/ui/button';
import { VersioningFields } from '../../shared/ui/versioning-fields';
import { PolicyText, describePolicy, originText, policyText, readPolicy, shrinkConfirmation } from '../../shared/ui/versioning-policy';

export interface VersioningPanelData {
  readonly nodeId: string;
  readonly name: string;
  /** Path of the folder, itself included: the origin of an inherited policy is named from here. */
  readonly path: readonly PathSegment[];
}

/** «Política de versionado» of a folder (issue 0164): effective policy, its origin and the own one. */
@Component({
  selector: 'app-versioning-panel',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [Button, VersioningFields],
  template: `
    <div class="dc-dialog max-h-[90vh] overflow-y-auto">
      <h2 id="versioning-title" class="break-words" tabindex="-1" i18n>Política de versionado de {{ data.name }}</h2>
      @if (error(); as message) {
        <p class="dc-alert mt-3" role="alert">{{ message }}</p>
      }
      <p class="dc-status mt-3 empty:hidden" role="status">{{ status() }}</p>

      @if (policy(); as policy) {
        <dl class="mt-3 grid grid-cols-[auto_1fr] gap-x-4 gap-y-2">
          <dt class="font-medium" i18n>Política efectiva</dt>
          <dd data-testid="effective">{{ describe(policy.effective) }}</dd>
          <dt class="font-medium" i18n>Origen</dt>
          <dd class="break-words" data-testid="origin">{{ origin(policy) }}</dd>
        </dl>
        <p class="dc-hint mt-3" data-testid="own">
          @if (policy.override) {
            <ng-container i18n>Política propia, también para las subcarpetas</ng-container>
          } @else {
            <ng-container i18n>Esta carpeta no tiene política propia</ng-container>
          }
        </p>

        <form class="mt-3" (submit)="save($event)" novalidate>
          <app-versioning-fields prefix="folder" [(value)]="form" />
          <div class="mt-3 flex flex-wrap gap-3">
            <button dcButton type="submit" [disabled]="!online()" [attr.aria-disabled]="busy()" i18n>Guardar la política propia</button>
            @if (policy.override) {
              <button dcButton variant="secondary" type="button" [disabled]="!online()" [attr.aria-disabled]="busy()" (click)="remove()" i18n>Quitar la política propia</button>
            }
          </div>
        </form>
      }

      <div class="mt-4 flex justify-end">
        <button dcButton variant="secondary" type="button" [attr.aria-disabled]="busy()" (click)="close()" i18n>Cerrar</button>
      </div>
    </div>
  `,
})
export class VersioningPanel {
  protected readonly data = inject<VersioningPanelData>(DIALOG_DATA);
  protected readonly ref = inject(DialogRef);
  private readonly api = inject(StorageApi);
  private readonly dialogs = inject(AppDialogs);
  private readonly announcer = inject(LiveAnnouncer);
  private readonly host = inject<ElementRef<HTMLElement>>(ElementRef);
  private readonly injector = inject(Injector);
  protected readonly online = inject(ConnectivityService).online;
  protected readonly describe = describePolicy;

  protected readonly policy = signal<FolderVersioning | null>(null);
  protected readonly form = signal<PolicyText>({ enabled: true, maxVersions: '', maxAgeDays: '' });
  protected readonly busy = signal(false);
  protected readonly status = signal('');
  protected readonly error = signal<string | null>(null);

  constructor() {
    void this.load();
  }

  protected origin(policy: FolderVersioning): string {
    return originText(this.data.nodeId, policy.inheritedFromNodeId, policy.override !== null, this.data.path);
  }

  protected async save(event: Event): Promise<void> {
    event.preventDefault();
    const policy = readPolicy(this.form());
    if (!policy) {
      this.status.set('');
      this.error.set($localize`Escribe un número entero o deja el campo vacío`);
      return;
    }
    await this.write(
      (confirm) => this.api.setFolderVersioning(this.data.nodeId, policy, confirm),
      (error) => shrinkConfirmation(error.affectedVersions ?? 0),
      $localize`Política guardada`,
    );
  }

  protected async remove(): Promise<void> {
    const removed = await this.write(
      (confirm) => this.api.removeFolderVersioning(this.data.nodeId, confirm),
      (error) => ({ ...shrinkConfirmation(error.affectedVersions ?? 0), confirmLabel: $localize`Quitar` }),
      $localize`Política propia quitada`,
    );
    // The button that was pressed is gone.
    if (removed) afterNextRender(() => this.host.nativeElement.querySelector<HTMLElement>('#versioning-title')?.focus(), { injector: this.injector });
  }

  protected close(): void {
    if (!this.busy()) this.ref.close();
  }

  private async write(
    send: (confirm: boolean) => Observable<void>,
    ask: (error: ApiError) => ReturnType<typeof shrinkConfirmation>,
    done: string,
  ): Promise<boolean> {
    if (this.busy()) return false;
    this.busy.set(true);
    // While a change is on its way the dialog stays: its outcome has to be seen.
    this.ref.disableClose = true;
    this.status.set('');
    this.error.set(null);
    try {
      // `204` has no body: mapped so that null only means cancelled.
      if ((await this.dialogs.sendWithConfirmation((confirm) => send(confirm).pipe(map(() => true)), ask)) === null) return false;
      await this.load();
      this.status.set(done);
      void this.announcer.announce(done);
      return true;
    } catch (error) {
      this.error.set(describeError(toApiError(error)).text);
      return false;
    } finally {
      this.ref.disableClose = false;
      this.busy.set(false);
    }
  }

  private async load(): Promise<void> {
    try {
      const policy = await firstValueFrom(this.api.folderVersioning(this.data.nodeId));
      this.policy.set(policy);
      this.form.set(policyText(policy.override ?? policy.effective));
    } catch (error) {
      this.error.set(describeError(toApiError(error)).text);
    }
  }
}
