import { DOCUMENT } from '@angular/common';
import { HttpErrorResponse, HttpEventType } from '@angular/common/http';
import { ChangeDetectionStrategy, Component, DestroyRef, inject, signal } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { RouterLink } from '@angular/router';
import { firstValueFrom } from 'rxjs';
import { ConnectivityService } from '../../core/connectivity/connectivity.service';
import { toApiError } from '../../core/http/api-error';
import { describeError } from '../../core/http/error-messages';
import { API_BASE_URL } from '../../shared/api/api-base-url';
import { AgentPackage, AgentReleaseApi, AgentReleaseCatalog, PC_AGENT } from '../../shared/api/agent-release-api';
import { DeviceApi, IssuedLinkCode } from '../../shared/api/device-api';
import { Button } from '../../shared/ui/button';
import { BytesPipe, DateTimePipe, formatBytes } from '../../shared/ui/format';
import { LinkCodePanel } from './link-code-panel';

/**
 * The key and the file name end up in a command that the user pastes in a terminal: only what a shell takes literally.
 * A minisign public key is 56 characters of base64.
 */
const PUBLIC_KEY = /^[A-Za-z0-9+/]{56}$/;
const FILE_NAME = /^[A-Za-z0-9._+~-]+$/;

interface Download {
  readonly loaded: number;
  readonly total: number | null;
}

/** «Instalar el agente» (issue 0210, pwa.md section 14): the packages of this server and how to verify and link them. */
@Component({
  selector: 'app-install-page',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [Button, BytesPipe, DateTimePipe, LinkCodePanel, RouterLink],
  template: `
    <p><a routerLink="/devices" i18n>Volver a Dispositivos</a></p>
    <h1 class="text-2xl font-semibold" i18n>Instalar el agente</h1>
    <p class="mt-2" i18n>El agente copia las carpetas de un equipo Windows o Linux en este servidor.</p>

    @if (loadError()) {
      <p class="dc-alert mt-4" role="alert">{{ loadError() }}</p>
    }

    @if (catalog(); as catalog) {
      @if (catalog.packages.length === 0) {
        <p class="dc-card mt-4" i18n>Este servidor no tiene paquetes del agente</p>
      } @else {
        <p class="dc-hint mt-4">
          <span><ng-container i18n>Versión disponible:</ng-container> {{ catalog.version }}</span>
          @if (catalog.publishedAt) {
            <span> ({{ catalog.publishedAt | dcDate }})</span>
          }
        </p>

        <section class="dc-card mt-4" aria-labelledby="signing-title">
          <h2 id="signing-title" class="text-lg font-semibold" i18n>Comprueba la firma antes de instalar</h2>
          @if (signingKey(); as key) {
            <p class="mt-2" i18n>Cada paquete va firmado con minisign. Clave pública que publica este servidor:</p>
            <p class="mt-2 break-all font-mono" data-testid="signing-key">{{ key }}</p>
            <div class="mt-2 flex flex-wrap items-center gap-3">
              <button dcButton variant="secondary" type="button" (click)="copy(key)" i18n>Copiar la clave</button>
              <span role="status">{{ copyStatus() }}</span>
            </div>
            <p class="dc-warning mt-3" i18n>Esta clave la sirve este mismo servidor. Si sospechas que está comprometido, compárala con la de la documentación antes de fiarte de ella.</p>
          } @else {
            <p class="dc-warning mt-2" data-testid="no-signing-key" i18n>Este servidor no publica una clave de firma válida. Verifica el paquete con la clave pública de la documentación antes de abrirlo.</p>
          }
          <p class="mt-2" i18n>Si minisign no dice que la firma es correcta, no instales el paquete. El SHA-256 solo detecta una descarga dañada: no demuestra quién hizo el paquete.</p>
          <p class="mt-2" i18n>El agente no se actualiza solo: cuando haya una versión nueva, descárgala e instálala desde esta página.</p>
        </section>

        <ul class="mt-4 flex flex-col gap-4">
          @for (pkg of catalog.packages; track pkg.fileName) {
            <li class="dc-card" data-testid="package-card">
              <h2 class="text-lg font-semibold">{{ label(pkg) }}</h2>
              <dl class="mt-2 grid grid-cols-[auto_1fr] items-baseline gap-x-4 gap-y-1">
                <dt class="font-medium" i18n>Fichero</dt>
                <dd class="break-all">{{ pkg.fileName }}</dd>
                <dt class="font-medium" i18n>Versión</dt>
                <dd>{{ catalog.version }}</dd>
                <dt class="font-medium" i18n>Tamaño</dt>
                <dd>{{ pkg.size | dcBytes }}</dd>
                <dt class="font-medium">{{ hashName }}</dt>
                <dd class="break-all font-mono text-sm">{{ hash(pkg) }}</dd>
              </dl>

              <div class="mt-3 flex flex-wrap gap-3">
                <button dcButton type="button" [attr.aria-disabled]="busy(pkg.downloadUrl) || !online() ? 'true' : null" (click)="download(pkg, false)">
                  <ng-container i18n>Descargar</ng-container><span class="sr-only" i18n> el paquete de {{ label(pkg) }}</span>
                </button>
                <button dcButton variant="secondary" type="button" [attr.aria-disabled]="busy(pkg.signatureUrl) || !online() ? 'true' : null" (click)="download(pkg, true)">
                  <ng-container i18n>Descargar la firma (.minisig)</ng-container><span class="sr-only" i18n> de {{ label(pkg) }}</span>
                </button>
              </div>
              @if (downloads().get(pkg.downloadUrl); as progress) {
                <p class="mt-2">
                  <label [for]="'progress-' + $index" i18n>Descargando {{ pkg.fileName }}</label>
                  <progress class="block w-full" [id]="'progress-' + $index" [max]="progress.total ?? pkg.size" [value]="progress.loaded"></progress>
                </p>
              }
              @if (errors().get(pkg.fileName); as error) {
                <p class="dc-alert mt-2" role="alert">{{ error }}</p>
              }

              <ol class="mt-4 flex list-decimal flex-col gap-2 pl-6">
                <li>
                  @if (verifyCommand(pkg); as command) {
                    <span i18n>Descarga el paquete y su firma en la misma carpeta y verifica la firma:</span>
                    <pre class="mt-1 whitespace-pre-wrap break-all font-mono text-sm"><code>{{ command }}</code></pre>
                  } @else {
                    <span i18n>Descarga el paquete y su firma en la misma carpeta y verifica la firma con minisign y la clave pública de la documentación.</span>
                  }
                </li>
                @switch (pkg.kind) {
                  @case ('msi') {
                    <li i18n>Con la firma correcta, abre el fichero .msi (o usa msiexec). Se instala solo para tu usuario, sin permisos de administrador. Abre después una terminal nueva.</li>
                  }
                  @case ('deb') {
                    <li>
                      <span i18n>Con la firma correcta, instálalo (pide permisos de administrador):</span>
                      <pre class="mt-1 whitespace-pre-wrap break-all font-mono text-sm"><code>{{ debCommand(pkg) }}</code></pre>
                    </li>
                  }
                  @case ('tar.gz') {
                    <li>
                      <span i18n>Con la firma correcta, extráelo e instálalo sin permisos de administrador:</span>
                      <pre class="mt-1 whitespace-pre-wrap break-all font-mono text-sm"><code>{{ tarCommands(pkg) }}</code></pre>
                    </li>
                  }
                }
                <li>
                  <span i18n>Arranca el agente con tu sesión:</span>
                  <pre class="mt-1 whitespace-pre-wrap break-all font-mono text-sm"><code>{{ startupCommand }}</code></pre>
                </li>
                <li>
                  <span i18n>Vincúlalo. Te pedirá por teclado un código de vinculación:</span>
                  <pre class="mt-1 whitespace-pre-wrap break-all font-mono text-sm"><code>{{ linkCommand }}</code></pre>
                </li>
              </ol>
            </li>
          }
        </ul>
      }

      <section class="mt-6" aria-labelledby="install-link-title">
        <h2 id="install-link-title" class="text-lg font-semibold" i18n>Vincular el agente</h2>
        <p class="mt-2"><ng-container i18n>Dirección del servidor:</ng-container> <span class="break-all font-mono">{{ serverUrl }}</span></p>
        <button dcButton type="button" class="mt-3" [disabled]="!online()" (click)="issueCode()" i18n>Generar código</button>
        @if (codeError()) {
          <p class="dc-alert mt-3" role="alert">{{ codeError() }}</p>
        }
        @if (code(); as issued) {
          <app-link-code-panel class="mt-4 block" [code]="issued" [agent]="true" (regenerate)="issueCode()" (dismiss)="code.set(null)" />
        }
      </section>
    }
  `,
})
export class InstallPage {
  private readonly api = inject(AgentReleaseApi);
  private readonly devices = inject(DeviceApi);
  private readonly document = inject(DOCUMENT);
  private readonly destroyRef = inject(DestroyRef);
  protected readonly online = inject(ConnectivityService).online;
  protected readonly serverUrl = inject(API_BASE_URL) || this.document.location.origin;
  // Commands and the name of the algorithm: the same in every language.
  protected readonly hashName = 'SHA-256';
  protected readonly startupCommand = 'devicecloud-agent startup enable';
  protected readonly linkCommand = `devicecloud-agent link ${this.serverUrl}`;

  protected readonly catalog = signal<AgentReleaseCatalog | null>(null);
  protected readonly loadError = signal<string | null>(null);
  protected readonly signingKey = signal<string | null>(null);
  protected readonly copyStatus = signal('');
  /** Downloads in flight, by URL. */
  protected readonly downloads = signal<ReadonlyMap<string, Download>>(new Map());
  /** Last failed download of each package, by file name. */
  protected readonly errors = signal<ReadonlyMap<string, string>>(new Map());
  protected readonly code = signal<IssuedLinkCode | null>(null);
  protected readonly codeError = signal<string | null>(null);

  constructor() {
    void this.load();
  }

  protected label(pkg: AgentPackage): string {
    const kind =
      pkg.kind === 'msi' ? 'Windows (MSI)' : pkg.kind === 'deb' ? 'Linux (.deb)' : pkg.kind === 'tar.gz' ? 'Linux (tar.gz)' : `${pkg.os} (${pkg.kind})`;
    return pkg.arch === 'x64' ? kind : `${kind}, ${pkg.arch}`;
  }

  protected hash(pkg: AgentPackage): string {
    return pkg.sha256.replace(/^sha256:/, '');
  }

  protected verifyCommand(pkg: AgentPackage): string | null {
    const key = this.signingKey();
    return key && FILE_NAME.test(pkg.fileName) ? `minisign -Vm ${pkg.fileName} -P ${key}` : null;
  }

  protected debCommand(pkg: AgentPackage): string {
    return `sudo apt install ./${pkg.fileName}`;
  }

  protected tarCommands(pkg: AgentPackage): string {
    return `mkdir devicecloud-agent\ntar -xzf ${pkg.fileName} -C devicecloud-agent\ncd devicecloud-agent\n./install.sh`;
  }

  protected busy(url: string): boolean {
    return this.downloads().has(url);
  }

  protected async copy(key: string): Promise<void> {
    this.copyStatus.set('');
    try {
      await navigator.clipboard.writeText(key);
      this.copyStatus.set($localize`Clave copiada`);
    } catch {
      this.copyStatus.set($localize`No se pudo copiar: selecciónala y cópiala a mano`);
    }
  }

  protected download(pkg: AgentPackage, signature: boolean): void {
    const url = signature ? pkg.signatureUrl : pkg.downloadUrl;
    if (this.busy(url) || !this.online()) return;
    this.setError(pkg, null);
    this.setDownload(url, { loaded: 0, total: null });
    this.api
      .download(url)
      .pipe(takeUntilDestroyed(this.destroyRef))
      .subscribe({
        next: (event) => {
          if (event.type === HttpEventType.DownloadProgress) {
            this.setDownload(url, { loaded: event.loaded, total: event.total ?? null });
          } else if (event.type === HttpEventType.Response) {
            this.setDownload(url, null);
            try {
              this.save(event.body!, signature ? `${pkg.fileName}.minisig` : pkg.fileName);
            } catch {
              this.setError(pkg, $localize`El navegador no pudo guardar el fichero. Prueba con otro navegador.`);
            }
          }
        },
        error: (error: HttpErrorResponse) => {
          this.setDownload(url, null);
          void this.failed(pkg, error);
        },
      });
  }

  protected async issueCode(): Promise<void> {
    this.codeError.set(null);
    this.code.set(null);
    try {
      this.code.set(await firstValueFrom(this.devices.issueLinkCode()));
    } catch (error) {
      this.codeError.set(describeError(toApiError(error)).text);
    }
  }

  private async load(): Promise<void> {
    try {
      const catalog = await firstValueFrom(this.api.catalog());
      const key = catalog.signingPublicKey?.trim() ?? '';
      this.signingKey.set(PUBLIC_KEY.test(key) ? key : null);
      this.catalog.set({ ...catalog, packages: catalog.packages.filter((p) => p.product === PC_AGENT) });
    } catch (error) {
      this.loadError.set(describeError(toApiError(error)).text);
    }
  }

  /** The URL lives only for the click: it is revoked also when saving fails. */
  private save(blob: Blob, fileName: string): void {
    const url = URL.createObjectURL(blob);
    const anchor = this.document.createElement('a');
    try {
      anchor.href = url;
      anchor.download = fileName;
      this.document.body.append(anchor);
      anchor.click();
    } finally {
      anchor.remove();
      setTimeout(() => URL.revokeObjectURL(url));
    }
  }

  /** With `responseType: 'blob'` the Problem Details also arrives as a Blob. */
  private async failed(pkg: AgentPackage, error: HttpErrorResponse): Promise<void> {
    if (error.status === 0) {
      this.setError(
        pkg,
        $localize`La descarga no se pudo completar. Comprueba la conexión y que el navegador tenga memoria y espacio para ${formatBytes(pkg.size)}:size:.`,
      );
      return;
    }
    const body = error.error instanceof Blob ? await error.error.text().catch(() => null) : error.error;
    const parsed = new HttpErrorResponse({ status: error.status, headers: error.headers, error: body });
    this.setError(pkg, describeError(toApiError(parsed)).text);
  }

  private setDownload(url: string, download: Download | null): void {
    const map = new Map(this.downloads());
    if (download) map.set(url, download);
    else map.delete(url);
    this.downloads.set(map);
  }

  private setError(pkg: AgentPackage, text: string | null): void {
    const map = new Map(this.errors());
    if (text) map.set(pkg.fileName, text);
    else map.delete(pkg.fileName);
    this.errors.set(map);
  }
}
