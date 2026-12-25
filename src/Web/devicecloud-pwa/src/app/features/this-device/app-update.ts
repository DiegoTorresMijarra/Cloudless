import { DOCUMENT } from '@angular/common';
import { ChangeDetectionStrategy, Component, DestroyRef, computed, effect, inject, input, signal, untracked } from '@angular/core';
import { ConnectivityService } from '../../core/connectivity/connectivity.service';
import { describeBridgeError } from '../../core/http/error-messages';
import { UpdateFailure, UpdateStatus, bridgeErrorCode, bridgeErrorData } from '../../shared/native/bridge';
import { DEVICE_CLOUD_BACKUP, SHELL } from '../../shared/native/shell';
import { Button } from '../../shared/ui/button';
import { injectFocus } from '../../shared/ui/focus';
import { formatBytes } from '../../shared/ui/format';

/** The bridge code each `failure` of a resolved status stands for; `disk_full` has no code. */
const FAILURE_CODES: Record<Exclude<UpdateFailure, 'disk_full'>, string> = {
  integrity: 'update_hash_mismatch',
  signature: 'update_signature_mismatch',
  package_name: 'update_signature_mismatch',
  version_code: 'update_signature_mismatch',
  min_sdk: 'update_signature_mismatch',
  unreadable: 'update_signature_mismatch',
  network: 'network',
};

/**
 * «Versión de la app» of «Este móvil» (issue 0251; app-android.md section 11): the plugin checks, downloads,
 * verifies and installs; the explanation of the permission and the confirmation are native. Only the plugin decides
 * whether there is a new version: it is asked again when the connection returns, when its status announces one and when
 * the app comes back to the front.
 */
@Component({
  selector: 'app-app-update',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [Button],
  template: `
    <section class="dc-card mt-6" aria-labelledby="app-update-title">
      <h2 i18n id="app-update-title" tabindex="-1" class="text-lg font-semibold">Versión de la app</h2>
      @if (installed(); as version) {
        <p class="dc-hint mt-1"><ng-container i18n>Versión instalada:</ng-container> {{ version }}</p>
      }
      @if (unsupported()) {
        <p class="dc-warning mt-3 break-words">
          <ng-container i18n>Esta versión de la app no puede actualizarse sola. Para instalar la más reciente, abre esta página en el navegador: {{ installPage }}</ng-container>
        </p>
        <p i18n class="dc-hint mt-2">Si ya tienes la más reciente, actualiza «Android System WebView» (o Chrome) en el móvil.</p>
      } @else {
        @if (status(); as s) {
          @if (s.available; as offer) {
            <p class="mt-3"><ng-container i18n>Hay una versión nueva:</ng-container> {{ offer.version }} ({{ size() }})</p>
            @if (s.downloaded) {
              <p i18n class="dc-hint mt-1" tabindex="-1" data-focus="downloaded">La actualización está descargada y comprobada.</p>
            }
          } @else if (!s.failure && !error() && !announced()) {
            <p i18n class="mt-3">La app está al día.</p>
          }
        }
        <div role="status" class="mt-2">
          @switch (activity()) {
            @case ('checking') {
              <p i18n class="dc-hint">Buscando actualizaciones…</p>
            }
            @case ('downloading') {
              <p i18n class="dc-hint">Descargando la actualización…</p>
              <progress class="w-full" i18n-aria-label aria-label="Descarga de la actualización"></progress>
            }
            @default {
              @if (notInstalled()) {
                <p i18n class="dc-hint">No se ha instalado nada. La descarga se conserva.</p>
              }
            }
          }
        </div>
        @if (error(); as message) {
          <p role="alert" class="dc-alert mt-2">{{ message }}</p>
        }
        <div class="mt-3 flex flex-wrap gap-3">
          @if (status(); as s) {
            @if (s.available) {
              @if (s.downloaded) {
                <button dcButton type="button" [disabled]="activity() !== null" (click)="install()" i18n>Instalar</button>
              } @else {
                <button dcButton type="button" [disabled]="activity() !== null || !online()" (click)="download()" i18n>Descargar</button>
              }
            }
          }
          <button dcButton variant="secondary" type="button" [disabled]="activity() !== null || !online()" (click)="check()" i18n>Buscar actualizaciones</button>
        </div>
      }
    </section>
  `,
})
export class AppUpdate {
  private readonly bridge = inject(DEVICE_CLOUD_BACKUP);
  private readonly shell = inject(SHELL);
  private readonly focus = injectFocus();
  /** The status of the phone carries the notice of a new version. */
  readonly announced = input(false);
  protected readonly online = inject(ConnectivityService).online;
  protected readonly installPage = `${this.shell.apiBaseUrl || inject(DOCUMENT).location.origin}/devices/install`;

  protected readonly status = signal<UpdateStatus | null>(null);
  protected readonly activity = signal<'checking' | 'downloading' | 'installing' | null>(null);
  protected readonly error = signal<string | null>(null);
  /** The user said no, or did not allow installing: not an error. */
  protected readonly notInstalled = signal(false);
  /** The APK is older than this PWA and lacks the update methods. */
  protected readonly unsupported = signal(false);

  protected readonly installed = computed(() => this.status()?.installedVersion ?? this.shell.appVersion);
  protected readonly size = computed(() => formatBytes(this.status()?.available?.sizeBytes ?? 0));

  constructor() {
    const document = inject(DOCUMENT);
    effect(() => {
      this.announced();
      if (this.online()) untracked(() => void this.recheck());
    });
    const onVisible = () => {
      if (document.visibilityState === 'visible' && this.online()) void this.recheck();
    };
    document.addEventListener('visibilitychange', onVisible);
    inject(DestroyRef).onDestroy(() => document.removeEventListener('visibilitychange', onVisible));
  }

  /** A check nobody asked for: what was said of the last installation stays. */
  private recheck(): Promise<void> | undefined {
    if (this.unsupported()) return;
    return this.run('checking', () => this.bridge.checkForUpdate(), true);
  }

  protected check(): Promise<void> {
    return this.run('checking', () => this.bridge.checkForUpdate());
  }

  protected async download(): Promise<void> {
    await this.run('downloading', () => this.bridge.downloadUpdate());
    // «Descargar» was disabled meanwhile and may be gone: the result, or the title of the section.
    this.focus(this.status()?.downloaded ? '[data-focus="downloaded"]' : '#app-update-title');
  }

  protected install(): Promise<void> {
    return this.run('installing', () => this.bridge.installUpdate());
  }

  private async run(activity: 'checking' | 'downloading' | 'installing', call: () => Promise<UpdateStatus>, unasked = false): Promise<void> {
    if (this.activity() !== null) return;
    this.activity.set(activity);
    this.error.set(null);
    if (!unasked) this.notInstalled.set(false);
    try {
      const status = await call();
      this.status.set(status);
      if (status.failure) this.error.set(this.describeFailure(status));
    } catch (error) {
      this.refuse(error);
    } finally {
      this.activity.set(null);
    }
  }

  private describeFailure({ failure, available }: UpdateStatus): string {
    if (failure !== 'disk_full') return describeBridgeError(FAILURE_CODES[failure!], { failure: failure! });
    const full = $localize`No hay espacio suficiente para la actualización: libera espacio en el móvil y vuelve a intentarlo.`;
    return available ? `${full} ${$localize`La descarga ocupa ${formatBytes(available.sizeBytes)}:size:.`}` : full;
  }

  private refuse(error: unknown): void {
    const code = bridgeErrorCode(error);
    switch (code) {
      // Capacitor rejects with UNIMPLEMENTED a method the APK does not have.
      case 'UNIMPLEMENTED':
      case 'bridge_unsupported':
        this.unsupported.set(true);
        return;
      case 'cancelled_by_user':
      case 'unknown_sources_not_allowed':
        this.notInstalled.set(true);
        return;
      // The plugin deletes a file that does not pass the checks.
      case 'update_hash_mismatch':
      case 'update_signature_mismatch':
        this.status.update((s) => s && { ...s, downloaded: false });
        break;
    }
    this.error.set(describeBridgeError(code, bridgeErrorData(error)));
  }
}
