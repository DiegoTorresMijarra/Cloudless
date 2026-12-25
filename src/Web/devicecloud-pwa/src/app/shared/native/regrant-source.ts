import { ChangeDetectionStrategy, Component, inject, input, output, signal } from '@angular/core';
import { MissingPermission, bridgeErrorCode } from './bridge';
import { DEVICE_CLOUD_BACKUP } from './shell';
import { Button } from '../ui/button';
import { actionError } from './action-error';
import { injectStillHere, mediaNotes } from './phone-answers';

/**
 * «Volver a conceder» for a source of this phone (issue 0248): the selector on the same URI, the media dialog or the
 * settings of all-files access, according to what is missing. The source itself never changes.
 */
@Component({
  selector: 'app-regrant-source',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [Button],
  template: `
    <button dcButton variant="secondary" type="button" [attr.aria-label]="label()" [attr.aria-disabled]="busy() || null" (click)="regrant()" i18n>Volver a conceder</button>
    @if (problems().length) {
      <div role="alert" class="dc-alert mt-2">
        @for (problem of problems(); track problem) {
          <p>{{ problem }}</p>
        }
      </div>
    }
  `,
})
export class RegrantSource {
  private readonly bridge = inject(DEVICE_CLOUD_BACKUP);
  private readonly stillHere = injectStillHere();

  readonly name = input.required<string>();
  readonly permissions = input.required<readonly MissingPermission[]>();
  /** The stored URI of the source, or how to read it when the selector needs it. */
  readonly clientPath = input.required<string | (() => Promise<string | null>)>();
  /** The person granted it through a dialog; the settings of all-files access do not say. */
  readonly granted = output<void>();

  protected readonly busy = signal(false);
  protected readonly problems = signal<readonly string[]>([]);

  protected label(): string {
    return $localize`Volver a conceder: «${this.name()}:source:»`;
  }

  protected async regrant(): Promise<void> {
    if (this.busy()) return;
    this.busy.set(true);
    this.problems.set([]);
    try {
      const problems = await this.ask();
      if (problems === null) return;
      if (problems.length === 0) {
        // The engine hears it even if the screen is already gone.
        void this.bridge.refreshJobs().catch(() => undefined);
        if (this.stillHere()) this.granted.emit();
      } else if (this.stillHere()) {
        this.problems.set(problems);
      }
    } catch (failure) {
      if (this.stillHere() && bridgeErrorCode(failure) !== 'cancelled_by_user') this.problems.set([actionError(failure)]);
    } finally {
      this.busy.set(false);
    }
  }

  /** What is still wrong (empty: granted), or null when there is no answer to give. */
  private async ask(): Promise<string[] | null> {
    const permissions = this.permissions();
    if (permissions.includes('folder_access')) {
      const source = this.clientPath();
      const uri = typeof source === 'string' ? source : await source().catch(() => null);
      if (!this.stillHere()) return null;
      if (!uri) return [$localize`No se pudo leer el origen de la copia: comprueba la conexión e inténtalo de nuevo.`];
      const options = { regrantFor: uri };
      const isDocument = uri.includes('/document/') && !uri.includes('/tree/');
      await (isDocument ? this.bridge.pickDocument(options) : this.bridge.pickFolder(options));
      return [];
    }
    if (permissions.some((permission) => permission.startsWith('media'))) return mediaNotes(await this.bridge.requestMediaAccess());
    await this.bridge.openAllFilesAccessSettings();
    return null;
  }
}
