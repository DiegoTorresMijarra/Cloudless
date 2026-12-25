import { ChangeDetectionStrategy, Component, DestroyRef, OnInit, inject, output, signal } from '@angular/core';
import { bridgeErrorCode } from '../../shared/native/bridge';
import { DEVICE_CLOUD_BACKUP } from '../../shared/native/shell';
import { Button } from '../../shared/ui/button';
import { actionError } from '../../shared/native/action-error';
import { GALLERY_URI } from './client-path';
import { injectStillHere, mediaNotes } from '../../shared/native/phone-answers';

export interface ChosenSource {
  /** Stored byte for byte as the phone gives it. */
  readonly clientPath: string;
  readonly name: string;
}

/** Chooses sources with the selectors of this phone (issue 0248). Only shown for the Device of this phone. */
@Component({
  selector: 'app-phone-sources',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [Button],
  template: `
    <div class="flex flex-wrap gap-3">
      <button dcButton variant="secondary" type="button" [attr.aria-disabled]="busy() || null" (click)="folder()" i18n>Elegir carpeta…</button>
      <button dcButton variant="secondary" type="button" [attr.aria-disabled]="busy() || null" (click)="file()" i18n>Elegir fichero…</button>
      <button dcButton variant="secondary" type="button" [attr.aria-disabled]="busy() || null" (click)="gallery()" i18n>Cámara y galería</button>
      @if (access()?.available) {
        <button dcButton variant="secondary" type="button" [attr.aria-disabled]="busy() || null" (click)="route()" i18n>Ruta (acceso a todos los archivos)</button>
      }
    </div>
    @if (routeShown()) {
      <div role="status" class="mt-3">
        @if (access()?.granted) {
          <p class="dc-hint" i18n>Con acceso a todos los archivos, lo que elijas se guarda como ruta.</p>
          <div class="mt-2 flex flex-wrap gap-3">
            <button dcButton variant="secondary" type="button" [attr.aria-disabled]="busy() || null" (click)="folder()" i18n>Carpeta por su ruta…</button>
            <button dcButton variant="secondary" type="button" [attr.aria-disabled]="busy() || null" (click)="file()" i18n>Fichero por su ruta…</button>
          </div>
        } @else {
          <p class="dc-warning" i18n>Con el acceso a todos los archivos, la app puede copiar carpetas por su ruta. Concédelo en la pantalla de Android que se abre y vuelve aquí.</p>
        }
      </div>
    }
    @if (notes().length) {
      <div role="status" class="dc-warning mt-3">
        @for (note of notes(); track note) {
          <p>{{ note }}</p>
        }
      </div>
    }
    @if (error(); as message) {
      <p role="alert" class="dc-alert mt-3">{{ message }}</p>
    }
  `,
})
export class PhoneSources implements OnInit {
  private readonly bridge = inject(DEVICE_CLOUD_BACKUP);
  private readonly stillHere = injectStillHere();

  readonly added = output<ChosenSource>();

  protected readonly busy = signal(false);
  protected readonly error = signal<string | null>(null);
  protected readonly notes = signal<readonly string[]>([]);
  protected readonly routeShown = signal(false);
  protected readonly access = signal<{ granted: boolean; available: boolean } | null>(null);

  constructor() {
    // The settings of Android do not answer: ask again when the person comes back.
    const returned = () => {
      if (document.visibilityState === 'visible') void this.readAccess();
    };
    document.addEventListener('visibilitychange', returned);
    inject(DestroyRef).onDestroy(() => document.removeEventListener('visibilitychange', returned));
  }

  ngOnInit(): void {
    void this.readAccess();
  }

  protected folder(): Promise<void> {
    return this.choose(async () => {
      const { clientPath, displayName } = await this.bridge.pickFolder();
      return { clientPath, name: displayName };
    });
  }

  protected file(): Promise<void> {
    return this.choose(
      async () => {
        const { clientPath, displayName } = await this.bridge.pickDocument();
        return { clientPath, name: displayName };
      },
      $localize`Ese fichero no se puede copiar: elígelo desde el almacenamiento interno del móvil, no desde «Descargas» ni desde otra app.`,
    );
  }

  protected gallery(): Promise<void> {
    return this.choose(async () => {
      const result = await this.bridge.requestMediaAccess();
      if (!this.stillHere()) return null;
      this.notes.set(mediaNotes(result));
      return result.missingPermissions.includes('media') ? null : { clientPath: GALLERY_URI, name: $localize`Cámara y galería` };
    });
  }

  protected route(): Promise<void> {
    return this.choose(async () => {
      this.routeShown.set(true);
      if (!this.access()?.granted) await this.bridge.openAllFilesAccessSettings();
      return null;
    });
  }

  private async readAccess(): Promise<void> {
    // An app without the method does not offer «Ruta».
    const access = await this.bridge.getAllFilesAccess().catch(() => null);
    if (this.stillHere()) this.access.set(access);
  }

  /** One selector at a time; what arrives after the form is closed or the person leaves is dropped. */
  private async choose(ask: () => Promise<ChosenSource | null>, unsupported?: string): Promise<void> {
    if (this.busy()) return;
    this.busy.set(true);
    this.error.set(null);
    this.notes.set([]);
    try {
      const chosen = await ask();
      if (chosen && this.stillHere()) this.added.emit(chosen);
    } catch (failure) {
      const code = bridgeErrorCode(failure);
      if (this.stillHere() && code !== 'cancelled_by_user') {
        this.error.set(code === 'unsupported_provider' && unsupported ? unsupported : actionError(failure));
      }
    }
    this.busy.set(false);
  }
}
