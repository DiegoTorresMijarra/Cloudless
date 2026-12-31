import { ChangeDetectionStrategy, Component, DestroyRef, computed, effect, inject, input, signal, untracked } from '@angular/core';
import { AuthService } from '../../core/auth/auth.service';
import { AppDialogs } from './app-dialogs';
import { ApprovalDialog, DecisionData } from './approval-dialog';
import { untrustedText } from './untrusted-text';

interface Secret {
  readonly key: string;
  readonly label: string;
  /** Exactly as it came: it has to be copied byte by byte. Only ever bound to a read-only input. */
  readonly value: string;
  readonly copied: boolean;
}

const LABELS: Readonly<Record<string, string>> = {
  secret: $localize`Secreto`,
  url: $localize`Enlace`,
  link: $localize`Enlace`,
  expiresAt: $localize`Caduca`,
  clientId: $localize`Identificador (client_id)`,
  clientSecret: $localize`Secreto`,
};

/** Come with a secret but are not one: leaving without copying them loses nothing. */
const NOT_SECRET: ReadonlySet<string> = new Set(['expiresAt', 'clientId']);

/**
 * What is shown only once (the secret of a Token or of a confidential client, an invitation link). It lives in this component alone: no
 * store, storage, URL or log. Erased on close, on leaving the request, and when the person or the Session goes.
 */
@Component({
  selector: 'app-shown-once-panel',
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: { '(window:beforeunload)': 'warn($event)' },
  template: `
    @if (secrets().length) {
      <section class="dc-card mt-4" tabindex="-1" data-testid="shown-once" aria-labelledby="shown-once-title">
        <h2 i18n id="shown-once-title">Solo se muestra ahora</h2>
        <p class="mt-2">{{ notice() }}</p>
        @for (secret of secrets(); track secret.key; let index = $index) {
          <div class="dc-field mt-3">
            <label class="dc-label" [for]="'shown-once-' + index">{{ secret.label }}</label>
            <input
              class="dc-input font-mono text-sm"
              type="text"
              readonly
              autocomplete="off"
              [id]="'shown-once-' + index"
              [attr.data-testid]="'shown-once-' + secret.key"
              [value]="secret.value"
              (copy)="markCopied(secret.key)"
            />
            <button type="button" class="dc-button dc-button-secondary mt-2" [attr.data-testid]="'copy-' + secret.key" (click)="copy(secret)">
              <span i18n>Copiar</span>
              <span class="sr-only">{{ secret.label }}</span>
            </button>
          </div>
        }
        <div class="min-h-6 mt-2" role="status">{{ status() }}</div>
        <button i18n type="button" class="dc-button dc-button-primary mt-2" data-testid="close-secret" (click)="clear()">Cerrar</button>
      </section>
    }
  `,
})
export class ShownOncePanel {
  /** The request on screen: another one erases the panel. */
  readonly requestId = input('');
  readonly notice = input($localize`Cópialo antes de cerrar. No se volverá a mostrar, y la IA no lo ve.`);
  /** A secret may be on its way: leaving now would lose it too. */
  readonly awaiting = input(false);

  private readonly auth = inject(AuthService);
  private readonly dialogs = inject(AppDialogs);
  protected readonly secrets = signal<readonly Secret[]>([]);
  protected readonly status = signal('');
  readonly shown = computed(() => this.secrets().length > 0);

  constructor() {
    effect(() => {
      this.requestId();
      this.auth.user()?.id;
      untracked(() => this.clear());
    });
    const unregister = this.auth.onPersonGone(() => this.clear());
    inject(DestroyRef).onDestroy(() => {
      unregister();
      this.clear();
    });
  }

  show(value: unknown): void {
    if (value === null || value === undefined) return;
    const entries = typeof value === 'object' ? Object.entries(value) : [['secret', value] as const];
    this.status.set('');
    this.secrets.set(
      entries.map(([key, v]) => ({
        key,
        label: Object.hasOwn(LABELS, key) ? LABELS[key] : untrustedText(key, 60),
        value: typeof v === 'string' ? v : JSON.stringify(v),
        copied: NOT_SECRET.has(key),
      })),
    );
  }

  clear(): void {
    this.secrets.set([]);
    this.status.set('');
  }

  /** True when nothing would be lost by leaving, or the person accepts to lose it. */
  async canLeave(): Promise<boolean> {
    if (!this.atRisk()) return true;
    const data: DecisionData = {
      title: this.awaiting() ? $localize`¿Salir antes de que termine?` : $localize`¿Salir sin copiarlo?`,
      message: this.awaiting() ? $localize`El secreto que puede devolver no se podrá ver.` : $localize`No se volverá a mostrar.`,
      confirmLabel: $localize`Salir`,
      confirmId: 'leave',
      cancelLabel: $localize`Quedarme`,
      cancelId: 'stay',
    };
    const leave = await this.dialogs.open<boolean, DecisionData>(ApprovalDialog, { data, labelledBy: 'approval-dialog-title', role: 'alertdialog' });
    // Erased meanwhile (the Session went): there is nothing left to keep.
    return leave === true || !this.atRisk();
  }

  protected async copy(secret: Secret): Promise<void> {
    try {
      await navigator.clipboard.writeText(secret.value);
      this.markCopied(secret.key);
      this.status.set($localize`Copiado`);
    } catch {
      this.status.set($localize`No se ha podido copiar. Selecciona el texto y cópialo a mano.`);
    }
  }

  protected markCopied(key: string): void {
    this.secrets.update((all) => all.map((s) => (s.key === key ? { ...s, copied: true } : s)));
  }

  protected warn(event: Event): void {
    if (this.atRisk()) event.preventDefault();
  }

  private atRisk(): boolean {
    return this.auth.user() !== null && (this.awaiting() || this.secrets().some((s) => !s.copied));
  }
}
