import { ChangeDetectionStrategy, Component, computed, input } from '@angular/core';
import { RouterLink } from '@angular/router';
import { HealthDevice } from '../../../shared/api/health-api';
import { DateTimePipe } from '../../../shared/ui/format';

const PLATFORMS: Readonly<Record<string, string>> = { android: 'Android', windows: 'Windows', linux: 'Linux' };

const RUN_STATES: Readonly<Record<string, string>> = {
  planning: $localize`Preparando`,
  uploading: $localize`Subiendo`,
  completed: $localize`Completada`,
  completed_with_errors: $localize`Completada con errores`,
  failed: $localize`Fallida`,
  cancelled: $localize`Cancelada`,
  abandoned: $localize`Abandonada`,
};

/** The oldest moment since a Job of the Device is overdue; empty when none is. ISO dates compare as text. */
const overdueSince = (device: HealthDevice): string =>
  device.jobs.map((job) => job.overdueSince ?? '').filter(Boolean).sort()[0] ?? '';

/** Most overdue first; then the longest without contact, never connected before anyone. */
function mostLate(a: HealthDevice, b: HealthDevice): number {
  const [since, other] = [overdueSince(a), overdueSince(b)];
  if (since !== other) {
    if (!since || !other) return since ? -1 : 1;
    return Date.parse(since) - Date.parse(other);
  }
  const contact = (device: HealthDevice) => (device.lastContactAt ? Date.parse(device.lastContactAt) : 0);
  return contact(a) - contact(b) || a.deviceName.localeCompare(b.deviceName, 'es');
}

/** The Devices of the health panel with the last run of each Job. */
@Component({
  selector: 'app-health-devices',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [RouterLink, DateTimePipe],
  template: `
    <ul class="mt-3 flex flex-col gap-3">
      @for (device of sorted(); track device.deviceId) {
        <li class="rounded-md border border-gray-200 p-3 dark:border-gray-800" data-testid="health-device">
          <h3 class="font-semibold">{{ device.deviceName }}</h3>
          <p class="dc-hint">{{ device.userName }} · {{ platform(device.platform) }}</p>
          @if (device.status === 'relink_required') {
            <p i18n class="font-medium">Pendiente de revincular</p>
          }
          @if (device.lastContactAt; as contact) {
            <p i18n>Último contacto: {{ contact | dcDate }}</p>
          } @else {
            <p i18n>Nunca se ha conectado</p>
          }
          <ul class="mt-2 flex flex-col gap-1">
            @for (job of device.jobs; track job.jobId) {
              <li>
                <span class="font-medium">{{ job.name }}</span>
                @if (!job.enabled) {
                  <span i18n class="dc-hint"> (pausado)</span>
                }
                @if (job.lastRun; as run) {
                  <span>: {{ runState(run.state) }} ({{ run.startedAt | dcDate }})</span>
                } @else {
                  <span i18n>: sin Ejecuciones</span>
                }
                @if (job.overdueSince; as since) {
                  <p class="dc-warning mt-1">
                    <span aria-hidden="true">⚠ </span><ng-container i18n>Atrasado desde {{ since | dcDate }}</ng-container>
                  </p>
                }
              </li>
            } @empty {
              <li i18n class="dc-hint">Sin Jobs</li>
            }
          </ul>
          <a i18n class="mt-2 inline-block py-2 underline" [routerLink]="['/devices', device.deviceId, 'jobs']" [queryParams]="{ userId: device.userId }"
            >Ver los Jobs de {{ device.deviceName }}</a
          >
        </li>
      } @empty {
        <li i18n class="dc-hint">No hay Dispositivos vinculados.</li>
      }
    </ul>
  `,
})
export class HealthDevices {
  readonly devices = input.required<readonly HealthDevice[]>();
  protected readonly sorted = computed(() => [...this.devices()].sort(mostLate));

  protected platform(platform: string): string {
    return PLATFORMS[platform] ?? platform;
  }

  protected runState(state: string): string {
    return RUN_STATES[state] ?? $localize`Estado desconocido`;
  }
}
