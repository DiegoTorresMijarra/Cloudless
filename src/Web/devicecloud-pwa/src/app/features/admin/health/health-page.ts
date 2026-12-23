import { DOCUMENT } from '@angular/common';
import { ChangeDetectionStrategy, Component, DestroyRef, ElementRef, Injector, OnInit, afterNextRender, inject, signal } from '@angular/core';
import { RouterLink } from '@angular/router';
import { HealthApi } from '../../../shared/api/health-api';
import { Button } from '../../../shared/ui/button';
import { BytesPipe } from '../../../shared/ui/format';
import { HealthCard } from './health-card';
import { HealthDevices } from './health-devices';
import { HealthSource } from './health-source';

const RELOAD_MS = 60_000;

/** `/admin/health`: what is failing in the system, from three independent queries (issue 0168). */
@Component({
  selector: 'app-health-page',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [RouterLink, Button, BytesPipe, HealthCard, HealthDevices],
  template: `
    <p><a i18n routerLink="/admin">Volver a Administración</a></p>
    <h1 i18n class="mt-2">Salud</h1>
    <button i18n dcButton variant="secondary" type="button" class="mt-2" [attr.aria-disabled]="refreshing()" (click)="refresh()">
      Actualizar
    </button>
    <p role="status" class="dc-hint mt-2">{{ status() }}</p>

    <div class="mt-4 grid items-start gap-4 lg:grid-cols-2">
      <app-health-card
        i18n-heading
        heading="Almacén de Blobs"
        data-testid="health-storage"
        class="data-[warn=true]:border-2 data-[warn=true]:border-amber-500"
        [attr.data-warn]="storage.data()?.blobStore?.warn ?? false"
        [source]="storage"
        [maintenance]="storage.data()?.maintenance ?? null"
        (retry)="load(storage)"
      >
        @if (storage.data()?.blobStore; as store) {
          @if (store.totalBytes !== undefined && store.freeBytes !== undefined) {
            <p i18n class="mt-3">{{ store.freeBytes | dcBytes }} libres de {{ store.totalBytes | dcBytes }}</p>
          } @else {
            <p i18n class="mt-3">No disponible: el almacenamiento {{ store.provider }} no informa del espacio del disco</p>
          }
          @if (store.warn) {
            <p class="dc-warning mt-2"><span aria-hidden="true">⚠ </span><ng-container i18n>Queda poco espacio</ng-container></p>
          }
        }
      </app-health-card>

      <app-health-card
        i18n-heading
        heading="Staging de subidas"
        data-testid="health-staging"
        class="data-[warn=true]:border-2 data-[warn=true]:border-amber-500"
        [attr.data-warn]="ingest.data()?.staging?.warn ?? false"
        [source]="ingest"
        [maintenance]="ingest.data()?.maintenance ?? null"
        (retry)="load(ingest)"
      >
        @if (ingest.data()?.staging; as staging) {
          <p i18n class="mt-3">{{ staging.freeBytes | dcBytes }} libres de {{ staging.totalBytes | dcBytes }}</p>
          <p i18n>Comprometido por subidas en curso: {{ staging.committedBytes | dcBytes }}</p>
          @if (staging.warn) {
            <p class="dc-warning mt-2"><span aria-hidden="true">⚠ </span><ng-container i18n>Queda poco espacio</ng-container></p>
          }
        }
      </app-health-card>

      <app-health-card
        i18n-heading
        heading="Dispositivos"
        data-testid="health-devices"
        class="lg:col-span-2"
        [source]="backup"
        [maintenance]="backup.data()?.maintenance ?? null"
        (retry)="load(backup)"
      >
        @if (backup.data(); as health) {
          <app-health-devices [devices]="health.devices" />
        }
      </app-health-card>
    </div>
  `,
})
export class HealthPage implements OnInit {
  private readonly api = inject(HealthApi);
  private readonly document = inject(DOCUMENT);
  private readonly host = inject<ElementRef<HTMLElement>>(ElementRef).nativeElement;
  private readonly injector = inject(Injector);
  private readonly destroyRef = inject(DestroyRef);

  protected readonly storage = new HealthSource(() => this.api.storage());
  protected readonly ingest = new HealthSource(() => this.api.ingest());
  protected readonly backup = new HealthSource(() => this.api.backup());

  protected readonly status = signal('');
  protected readonly refreshing = signal(false);
  private lastLoadAt = 0;

  ngOnInit(): void {
    const reloadIfVisible = () => {
      if (this.document.visibilityState === 'visible' && Date.now() - this.lastLoadAt >= RELOAD_MS) void this.loadAll();
    };
    const timer = setInterval(() => {
      if (this.document.visibilityState === 'visible') void this.loadAll();
    }, RELOAD_MS);
    this.document.addEventListener('visibilitychange', reloadIfVisible);
    this.destroyRef.onDestroy(() => {
      clearInterval(timer);
      this.document.removeEventListener('visibilitychange', reloadIfVisible);
    });
    void this.loadAll();
  }

  protected async refresh(): Promise<void> {
    if (this.refreshing()) return;
    this.refreshing.set(true);
    this.status.set('');
    const loaded = await this.loadAll();
    this.status.set(loaded ? $localize`Panel actualizado` : $localize`No se pudo actualizar parte del panel`);
    this.refreshing.set(false);
  }

  private async loadAll(): Promise<boolean> {
    this.lastLoadAt = Date.now();
    const results = await Promise.all([this.load(this.storage), this.load(this.ingest), this.load(this.backup)]);
    return results.every(Boolean);
  }

  /** New data may move or remove what has the focus: it goes back to it, or to the title of its card. */
  protected async load(source: HealthSource<unknown>): Promise<boolean> {
    const loaded = await source.load();
    const focused = this.document.activeElement as HTMLElement | null;
    if (focused && this.host.contains(focused)) {
      const card = focused.closest('app-health-card');
      afterNextRender(
        () => {
          if (this.document.activeElement !== this.document.body) return;
          const target = focused.isConnected ? focused : card?.querySelector('h2');
          target?.focus({ preventScroll: true });
        },
        { injector: this.injector },
      );
    }
    return loaded;
  }
}
