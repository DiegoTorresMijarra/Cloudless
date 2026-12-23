import {
  ChangeDetectionStrategy,
  Component,
  ElementRef,
  Injector,
  afterNextRender,
  effect,
  inject,
  input,
  output,
  signal,
  viewChild,
} from '@angular/core';
import { FormControl, FormGroup, ReactiveFormsModule } from '@angular/forms';
import { RouterLink } from '@angular/router';
import { DeviceStatus, DeviceSummary } from '../../shared/api/device-api';
import { DEVICE_STATUS_LABELS, PLATFORM_LABELS, RELINK_THEFT_WARNING, canForceRelink, canRelink, canRename, canRevoke } from './device-rules';

const dateFormat = new Intl.DateTimeFormat('es-ES', { dateStyle: 'medium', timeStyle: 'short' });

export interface DeviceRename {
  readonly device: DeviceSummary;
  readonly name: string;
}

/**
 * Devices of one user (issue 0037). The owner (`/devices`) can relink, force a relink (0135), rename and revoke; an admin
 * (`/admin/users/:id/devices`) can only revoke: a relink code is only issued to the owner (identity.md 6.6).
 */
@Component({
  selector: 'app-device-list',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [ReactiveFormsModule, RouterLink],
  template: `
    @if (devices().length === 0) {
      <p class="dc-hint" data-testid="devices-empty">{{ emptyText() }}</p>
    } @else {
      <ul class="flex flex-col gap-4">
        @for (device of devices(); track device.id) {
          <li class="dc-card" data-testid="device-row">
            <div class="flex flex-wrap items-center gap-3">
              <h3 class="text-lg font-semibold" [id]="'device-name-' + device.id" data-testid="device-name">{{ device.name }}</h3>
              <span [class]="statusClass(device.status)" data-testid="device-status">{{ statusLabels[device.status] }}</span>
            </div>
            <dl class="dc-hint mt-2 grid grid-cols-[auto_1fr] gap-x-4 gap-y-1">
              <dt i18n>Plataforma</dt>
              <dd>{{ platformLabels[device.platform] ?? device.platform }}</dd>
              <dt i18n>Vinculado</dt>
              <dd>{{ format(device.relinkedAt ?? device.linkedAt) }}</dd>
              <dt i18n>Última conexión</dt>
              <dd>{{ device.lastSeenAt ? format(device.lastSeenAt) : never }}</dd>
              @if (device.revokedAt) {
                <dt i18n>Revocado</dt>
                <dd>{{ format(device.revokedAt) }}</dd>
              }
            </dl>

            @if (owner() && canRelink(device)) {
              <p class="dc-warning mt-4" data-testid="relink-warning">{{ relinkWarning }}</p>
            }

            @if (editingId() === device.id) {
              <form class="mt-4 flex flex-wrap items-end gap-3" [formGroup]="renameForm" (ngSubmit)="saveName(device)" novalidate>
                <div class="dc-field">
                  <label i18n class="dc-label" [for]="'device-rename-' + device.id">Nombre nuevo</label>
                  <input
                    #renameInput
                    class="dc-input"
                    type="text"
                    maxlength="64"
                    autocomplete="off"
                    [id]="'device-rename-' + device.id"
                    formControlName="name"
                  />
                </div>
                <button i18n class="dc-button dc-button-primary" type="submit" [disabled]="busy()">Guardar el nombre</button>
                <button i18n class="dc-button dc-button-secondary" type="button" (click)="editingId.set(null)">Cancelar</button>
              </form>
            } @else {
              <div class="mt-4 flex flex-wrap gap-3">
                <a i18n class="dc-button dc-button-secondary" [routerLink]="['/devices', device.id, 'jobs']" [queryParams]="owner() ? null : { userId: device.userId }" [attr.aria-describedby]="'device-name-' + device.id">Copias</a>
                @if (owner() && canRelink(device)) {
                  <button i18n class="dc-button dc-button-primary" type="button" [disabled]="busy()" [attr.aria-describedby]="'device-name-' + device.id" (click)="relink.emit(device)">Revincular</button>
                }
                @if (owner() && canForceRelink(device)) {
                  <button i18n class="dc-button dc-button-secondary" type="button" [disabled]="busy()" [attr.aria-describedby]="'device-name-' + device.id" (click)="forceRelink.emit(device)">Este equipo no llegó a conectarse</button>
                }
                @if (owner() && canRename(device)) {
                  <button i18n class="dc-button dc-button-secondary" type="button" [disabled]="busy()" [attr.aria-describedby]="'device-name-' + device.id" (click)="startRename(device)">Renombrar</button>
                }
                @if (canRevoke(device)) {
                  <button i18n class="dc-button dc-button-secondary" type="button" [disabled]="busy()" [attr.aria-describedby]="'device-name-' + device.id" (click)="revoke.emit(device)">Revocar</button>
                }
              </div>
            }
          </li>
        }
      </ul>
    }
  `,
})
export class DeviceList {
  protected readonly never = $localize`Nunca`;
  readonly devices = input.required<readonly DeviceSummary[]>();
  /** The owner's view; false for the admin view of another user's Devices. */
  readonly owner = input(true);
  readonly busy = input(false);
  readonly emptyText = input($localize`Todavía no tienes Dispositivos vinculados.`);

  readonly relink = output<DeviceSummary>();
  /** «Este equipo no llegó a conectarse» (issue 0135): owner only. */
  readonly forceRelink = output<DeviceSummary>();
  readonly revoke = output<DeviceSummary>();
  readonly rename = output<DeviceRename>();

  protected readonly statusLabels = DEVICE_STATUS_LABELS;
  protected readonly platformLabels = PLATFORM_LABELS;
  protected readonly relinkWarning = RELINK_THEFT_WARNING;
  protected readonly canRelink = canRelink;
  protected readonly canForceRelink = canForceRelink;
  protected readonly canRename = canRename;
  protected readonly canRevoke = canRevoke;

  protected readonly editingId = signal<string | null>(null);
  protected readonly renameForm = new FormGroup({ name: new FormControl('', { nonNullable: true }) });
  private readonly renameInput = viewChild<ElementRef<HTMLInputElement>>('renameInput');
  private readonly injector = inject(Injector);

  constructor() {
    // A reloaded list (after renaming, revoking or refreshing) closes the editor.
    effect(() => {
      this.devices();
      this.editingId.set(null);
    });
  }

  protected format(value: string): string {
    return dateFormat.format(new Date(value));
  }

  protected statusClass(status: DeviceStatus): string {
    const tone =
      status === 'active'
        ? 'border-green-700 text-green-900 dark:border-green-400 dark:text-green-200'
        : status === 'relink_required'
          ? 'border-amber-600 text-amber-900 dark:border-amber-400 dark:text-amber-200'
          : 'border-gray-500 text-gray-700 dark:border-gray-400 dark:text-gray-300';
    return `dc-badge ${tone}`;
  }

  protected startRename(device: DeviceSummary): void {
    this.renameForm.setValue({ name: device.name });
    this.editingId.set(device.id);
    afterNextRender(() => this.renameInput()?.nativeElement.focus(), { injector: this.injector });
  }

  protected saveName(device: DeviceSummary): void {
    this.rename.emit({ device, name: this.renameForm.getRawValue().name });
  }
}
