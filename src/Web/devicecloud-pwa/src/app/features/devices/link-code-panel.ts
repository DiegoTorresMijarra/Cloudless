import { DOCUMENT } from '@angular/common';
import { ChangeDetectionStrategy, Component, DestroyRef, computed, effect, inject, input, output, signal, untracked } from '@angular/core';
import { API_BASE_URL } from '../../shared/api/api-base-url';
import { IssuedLinkCode } from '../../shared/api/device-api';
import { deadlineOf, formatRemaining } from '../../shared/devices/device-rules';

/**
 * A link or relink code with the server URL and a countdown (issue 0037, identity.md 6.6). The code lives only in the
 * input of this panel: never in a store, a URL or browser storage. When it expires it is no longer shown.
 */
@Component({
  selector: 'app-link-code-panel',
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <section class="dc-card" aria-labelledby="link-code-title">
      <h2 id="link-code-title">{{ title() }}</h2>
      @if (expired()) {
        <p i18n class="dc-warning mt-4" role="status" data-testid="link-code-expired">El código ha caducado. Genera otro si todavía no lo has usado.</p>
        <div class="mt-4 flex flex-wrap gap-3">
          <button i18n class="dc-button dc-button-primary" type="button" (click)="regenerate.emit()">Generar otro código</button>
          <button i18n class="dc-button dc-button-secondary" type="button" (click)="dismiss.emit()">Ocultar el código</button>
        </div>
      } @else {
        @if (agent()) {
          <p i18n class="mt-2">Escribe el código cuando el agente lo pida en la terminal. El código solo vale una vez.</p>
        } @else {
          <p i18n class="mt-2">Escribe el código y la dirección del servidor en la app de Device Cloud del Dispositivo. El código solo vale una vez.</p>
        }
        <dl class="mt-4 grid grid-cols-[auto_1fr] items-baseline gap-x-6 gap-y-2">
          <dt i18n class="font-medium">Código</dt>
          <dd class="font-mono text-3xl tracking-widest" data-testid="link-code">{{ code().code }}</dd>
          <dt i18n class="font-medium">Servidor</dt>
          <dd class="break-all font-mono" data-testid="link-server-url">{{ serverUrl }}</dd>
        </dl>
        <p i18n class="dc-hint mt-2" data-testid="link-code-countdown">Caduca en {{ remaining() }} (minutos y segundos).</p>
        <div class="mt-4">
          <button i18n class="dc-button dc-button-secondary" type="button" (click)="dismiss.emit()">Ocultar el código</button>
        </div>
      }
    </section>
  `,
})
export class LinkCodePanel {
  readonly code = input.required<IssuedLinkCode>();
  /** Name of the Device of a relink code; null for a new Device. */
  readonly deviceName = input<string | null>(null);
  /** The code is going to be typed in the agent of a PC. */
  readonly agent = input(false);
  readonly regenerate = output<void>();
  readonly dismiss = output<void>();

  /** The Host serves the PWA and the API on the same origin (Q30): it is the address the Device needs. */
  protected readonly serverUrl = inject(API_BASE_URL) || inject(DOCUMENT).location.origin;

  private readonly now = signal(Date.now());
  private readonly deadline = signal(0);

  protected readonly title = computed(() => {
    const name = this.deviceName();
    return name === null ? $localize`Código de vinculación` : $localize`Código para revincular «${name}»`;
  });
  protected readonly expired = computed(() => this.deadline() - this.now() <= 0);
  protected readonly remaining = computed(() => formatRemaining(this.deadline() - this.now()));

  constructor() {
    effect(() => {
      const code = this.code();
      untracked(() => {
        const now = Date.now();
        this.now.set(now);
        this.deadline.set(deadlineOf(code, now));
      });
    });
    const timer = setInterval(() => this.now.set(Date.now()), 1000);
    inject(DestroyRef).onDestroy(() => clearInterval(timer));
  }
}
