import { ChangeDetectionStrategy, Component, computed, effect, inject, input, signal, untracked } from '@angular/core';
import { RouterLink } from '@angular/router';
import { firstValueFrom } from 'rxjs';
import { toApiError } from '../../core/http/api-error';
import { describeError } from '../../core/http/error-messages';
import { ANDROID_APP, PC_AGENT } from '../../shared/api/agent-release-api';
import { BackupApi, DeviceBackupAgent, DeviceStatus } from '../../shared/api/backup-api';
import { DateTimePipe } from '../../shared/ui/format';

const SYSTEMS: Readonly<Record<string, string>> = { windows: 'Windows', linux: 'Linux', android: 'Android' };

/**
 * «Agente» of a Device (issue 0210): what it last reported, for its owner, the superadmin and the managing admin alike
 * (read only for all of them). It never issues link codes.
 */
@Component({
  selector: 'app-agent-section',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [DateTimePipe, RouterLink],
  template: `
    <section class="dc-card" aria-labelledby="agent-title" data-testid="agent-section">
      <h2 id="agent-title" class="text-lg font-semibold" i18n>Agente</h2>
      @if (error()) {
        <p class="dc-alert mt-2" role="alert">{{ error() }}</p>
      }
      @if (status(); as status) {
        @if (rejected()) {
          <p class="dc-alert mt-2" role="alert" i18n>Este agente usa un protocolo que el servidor ya no admite: actualízalo</p>
        }
        @if (status.agent; as agent) {
          <dl class="mt-2 grid grid-cols-[auto_1fr] items-baseline gap-x-4 gap-y-1">
            <dt class="font-medium" i18n>Versión</dt>
            <dd class="break-all">{{ version(agent) }}</dd>
            <dt class="font-medium" i18n>Sistema</dt>
            <dd class="break-all">{{ system(agent) }}</dd>
            <dt class="font-medium" i18n>Informado</dt>
            <dd>{{ agent.reportedAt | dcDate }}</dd>
            <dt class="font-medium" i18n>Última conexión</dt>
            <dd>
              @if (status.lastContactAt) {
                {{ status.lastContactAt | dcDate }}
              } @else {
                <span i18n>Nunca</span>
              }
            </dd>
          </dl>
        } @else {
          <p class="dc-hint mt-2" i18n>Este Dispositivo todavía no ha informado de su agente.</p>
        }
        @if (newVersion(); as version) {
          <p class="mt-2">
            @if (status.agent?.product === pcAgent) {
              <a class="dc-badge underline" routerLink="/devices/install" i18n>Hay una versión nueva ({{ version }})</a>
            } @else {
              <span class="dc-badge" i18n>Hay una versión nueva ({{ version }})</span>
            }
          </p>
        }
      }
    </section>
  `,
})
export class AgentSection {
  private readonly api = inject(BackupApi);
  readonly deviceId = input.required<string>();
  protected readonly pcAgent = PC_AGENT;

  protected readonly status = signal<DeviceStatus | null>(null);
  protected readonly error = signal<string | null>(null);
  protected readonly newVersion = computed(() => {
    const status = this.status();
    return status?.updateAvailable ? status.latestAgentVersion : null;
  });
  /** A rejection older than the last accepted contact is history: the agent was already updated. */
  protected readonly rejected = computed(() => {
    const status = this.status();
    if (!status?.protocolRejectedAt) return false;
    return !status.lastContactAt || Date.parse(status.protocolRejectedAt) > Date.parse(status.lastContactAt);
  });

  private generation = 0;

  constructor() {
    effect(() => {
      const id = this.deviceId();
      untracked(() => void this.load(id));
    });
  }

  /** The Android app says which product it is, with its architecture (issue 0253). */
  protected version(agent: DeviceBackupAgent): string {
    return agent.product === ANDROID_APP ? `${agent.product} ${agent.version} (${agent.arch})` : agent.version;
  }

  protected system(agent: DeviceBackupAgent): string {
    return `${Object.hasOwn(SYSTEMS, agent.os) ? SYSTEMS[agent.os] : agent.os} (${agent.arch})`;
  }

  private async load(deviceId: string): Promise<void> {
    const generation = ++this.generation;
    this.status.set(null);
    this.error.set(null);
    try {
      const status = await firstValueFrom(this.api.deviceStatus(deviceId));
      if (generation === this.generation) this.status.set(status);
    } catch (error) {
      if (generation === this.generation) this.error.set(describeError(toApiError(error)).text);
    }
  }
}
