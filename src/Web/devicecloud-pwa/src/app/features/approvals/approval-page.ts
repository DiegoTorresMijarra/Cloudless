import { DOCUMENT } from '@angular/common';
import { ChangeDetectionStrategy, Component, DestroyRef, computed, effect, inject, signal, untracked, viewChild } from '@angular/core';
import { toSignal } from '@angular/core/rxjs-interop';
import { ActivatedRoute, RouterLink } from '@angular/router';
import { Subscription, firstValueFrom, map } from 'rxjs';
import { ApprovalCounter } from '../../core/approvals/approval-counter';
import { AuthService } from '../../core/auth/auth.service';
import { samePerson } from '../../core/auth/same-person';
import { isNoResponse, toApiError } from '../../core/http/api-error';
import { UserMessage, describeError } from '../../core/http/error-messages';
import { ApprovalDetail, ApprovalsApi } from '../../shared/api/approvals-api';
import { AppDialogs } from '../../shared/ui/app-dialogs';
import { injectFocus } from '../../shared/ui/focus';
import { formatDateTime } from '../../shared/ui/format';
import { FormError } from '../../shared/ui/form-error';
import { LongText } from '../../shared/ui/long-text';
import { quoted } from '../../shared/ui/untrusted-text';
import { onRevisit } from '../../shared/ui/revisit';
import { ApprovalDialog, DecisionData, DecisionResult } from '../../shared/ui/approval-dialog';
import { EXPIRED_TEXT, INTERRUPTED_TEXT, STATUS_LABELS, clean, failureText, needsCheck, requesterKind, UNSURE_CODES } from './approval-labels';
import { parseView } from './approval-view';
import { ApprovalViewSection } from './approval-view-section';
import { ShownOncePanel } from '../../shared/ui/shown-once-panel';

/** The longest wait `setTimeout` accepts. */
const MAX_TIMEOUT_MS = 2 ** 31 - 1;
/** Waits between reads of a request that is running: doubled up to the longest. */
const FIRST_POLL_MS = 2_000;
const LONGEST_POLL_MS = 30_000;
/** Operations whose approval may answer with something shown only once (`shownOnce`). */
const MAY_RETURN_SECRET = new Set(['identity.issue_token', 'identity.manage_user']);

/**
 * `/approvals/:id` (issue 0292). What is approved is exactly what is painted: version and hashes come from that detail,
 * and after anything that may have changed it, it is read again before any new decision.
 */
@Component({
  selector: 'app-approval-page',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [RouterLink, FormError, ApprovalViewSection, ShownOncePanel, LongText],
  template: `
    <p><a i18n routerLink="/approvals">Volver a Aprobaciones</a></p>
    <h1 i18n>Solicitud</h1>
    <div role="status">
      @if (notice()) {
        <p class="dc-warning mt-3" tabindex="-1" data-testid="notice">{{ notice() }}</p>
      }
    </div>
    <app-shown-once-panel #shownOnce [requestId]="id()" [awaiting]="awaiting()" />
    <app-form-error [message]="error()" />
    @if (error()) {
      <button i18n type="button" class="dc-button dc-button-secondary mt-3" (click)="retry()">Reintentar</button>
    }
    @if (notFound()) {
      <p i18n class="mt-3">No encontrada</p>
    }
    @if (detail(); as d) {
      <section class="dc-card mt-3">
        <app-long-text class="text-lg" data-testid="summary" i18n-label label="Resumen de la solicitud" [value]="text(d.summary)" />
        <p class="mt-2" tabindex="-1" data-testid="result"><span class="dc-badge">{{ statusLabel() }}</span></p>
        @if (finalName(); as name) {
          <p i18n class="break-all" data-testid="final-name">Nombre final: {{ name }}</p>
        }
        <p i18n class="break-words">Lo pide {{ text(d.requester.label) }} ({{ kind(d.requester.kind) }})</p>
        @if (d.requester.clientId) {
          <p i18n class="break-all">Cliente: {{ text(d.requester.clientId) }}</p>
        }
        @if (d.owner) {
          <p i18n class="break-words">Dueño: {{ text(d.owner.userName) }}</p>
        }
        <p i18n class="dc-hint">Pedida el {{ date(d.createdAt) }}. Caduca el {{ date(d.expiresAt) }}.</p>
        @if (d.similarInterrupted; as similar) {
          <p i18n class="dc-warning mt-3">Hay una petición igual que empezó el {{ date(similar.at) }} y no se sabe si llegó a completarse; revisa el resultado antes de aprobar otra vez</p>
          <p><a i18n class="dc-touch" data-testid="similar-link" [routerLink]="['/approvals', similar.id]">Ver la otra solicitud</a></p>
        }
        <app-approval-view [view]="d.view" />
        @if (aiText(); as ai) {
          <div class="mt-4 rounded border-2 border-dashed border-gray-400 p-3" data-testid="ai-text">
            <h2 i18n>Texto proporcionado por la IA</h2>
            @if (ai.entries; as entries) {
              <dl>
                @for (entry of entries; track $index) {
                  <dt class="font-semibold">{{ text(entry.label) }}</dt>
                  <dd><app-long-text [label]="text(entry.label)" [value]="text(entry.value)" /></dd>
                }
              </dl>
            } @else {
              <app-long-text class="font-mono text-sm" i18n-label label="Texto proporcionado por la IA" [value]="text(ai.raw)" />
            }
          </div>
        }
        @if (outcome(); as message) {
          <p class="dc-warning mt-4">{{ message }}</p>
        }
        @if (checkTokens()) {
          <p class="mt-2"><a i18n routerLink="/tokens" data-testid="check-tokens">Revisar Tokens</a></p>
        }
        @if (d.status === 'executing') {
          <p i18n class="dc-warning mt-4">En curso: puede tardar. Esta pantalla se actualiza sola.</p>
          @if (maySecret()) {
            <p i18n class="dc-warning mt-2">El secreto o el enlace que devuelva solo llega en la respuesta de la aprobación: si no aparece aquí, no se podrá ver.</p>
          }
        }
        @if (!shownOnce.shown()) {
          @if (lost(); as l) {
            <div class="dc-warning mt-4" data-testid="secret-lost">
              @if (l.userId) {
                <p i18n>El enlace de invitación ya no se puede ver: solo se muestra en la respuesta de la aprobación. Si no lo copiaste, genera otro enlace desde la ficha del usuario.</p>
                <p><a i18n [routerLink]="['/admin/users', l.userId]">Ir a la ficha del usuario</a></p>
              } @else {
                <p i18n>El secreto del Token ya no se puede ver: solo se muestra en la respuesta de la aprobación. Si no lo copiaste, revoca ese Token y pide otro.</p>
                <p><a i18n routerLink="/tokens">Ir a Tokens</a></p>
              }
            </div>
          }
        }
        @if (d.rejectedBySuperadmin) {
          <p class="dc-warning mt-4" data-testid="rejected-by">
            @if (rejecter(); as name) {
              <ng-container i18n>Rechazada por el superadmin {{ name }} el {{ date(d.decidedAt ?? '') }}</ng-container>
            } @else {
              <ng-container i18n>Rechazada por el superadmin</ng-container>
            }
          </p>
        }
        @if (undecided() || rejectable()) {
          <div class="mt-4 flex flex-wrap gap-3">
            @if (undecided()) {
              <button i18n type="button" class="dc-button dc-button-primary" data-testid="approve" [disabled]="busy()" (click)="approve()">Aprobar</button>
            }
            @if (rejectable()) {
              <button i18n type="button" class="dc-button dc-button-danger" data-testid="reject" [disabled]="busy()" (click)="reject()">Rechazar</button>
            }
          </div>
        }
      </section>
    } @else if (!notFound() && !error()) {
      <p i18n role="status">Cargando…</p>
    }
  `,
})
export class ApprovalPage {
  private readonly api = inject(ApprovalsApi);
  private readonly auth = inject(AuthService);
  private readonly counter = inject(ApprovalCounter);
  private readonly dialogs = inject(AppDialogs);
  private readonly panel = viewChild.required(ShownOncePanel);
  private readonly focus = injectFocus();

  protected readonly id = toSignal(inject(ActivatedRoute).paramMap.pipe(map((params) => params.get('id') ?? '')), { requireSync: true });
  protected readonly detail = signal<ApprovalDetail | null>(null);
  protected readonly notFound = signal(false);
  protected readonly error = signal<UserMessage | null>(null);
  protected readonly notice = signal('');
  protected readonly busy = signal(false);
  private readonly expired = signal(false);

  /** Changes with the request or the account on screen: an answer of an older one is dropped. */
  private context = 0;
  /** The context whose rejection was already acknowledged: once per visit. */
  private acknowledged = -1;
  private reading: Subscription | null = null;
  /** The view last read of this request: another one means it has to be reviewed again (Q154). */
  private seenView: string | null = null;
  /** The question is open and nothing has been sent: the request can still be read again under it. */
  private asking = false;
  private readonly document = inject(DOCUMENT);
  private poll: ReturnType<typeof setTimeout> | null = null;
  private pollWait = FIRST_POLL_MS;
  /** An approval that may answer with a secret is on its way. */
  protected readonly awaiting = signal(false);
  private settleRead: (() => void) | null = null;
  private expiry: ReturnType<typeof setTimeout> | null = null;

  protected readonly undecided = computed(() => {
    const d = this.detail();
    return d !== null && d.canDecide && d.status === 'pending' && !this.expired();
  });
  /** Apart from `undecided`: the superadmin can reject what only the owner can approve. */
  protected readonly rejectable = computed(() => {
    const d = this.detail();
    return d !== null && d.canReject && d.status === 'pending' && !this.expired();
  });
  protected readonly rejecter = computed(() => {
    const by = this.detail()?.decidedBy;
    const name = by ? clean(by.displayName || by.userName, Infinity) : '';
    return name ? quoted(name) : '';
  });
  protected readonly maySecret = computed(() => MAY_RETURN_SECRET.has(this.detail()?.operation ?? ''));
  /** Done (or maybe done) with a secret that is not on screen: whose it was, to say what to do. */
  protected readonly lost = computed(() => {
    const d = this.detail();
    if (!d || (d.status !== 'succeeded' && d.status !== 'interrupted')) return null;
    if (d.owner && d.owner.userName !== this.auth.user()?.userName) return null;
    if (d.operation === 'identity.issue_token') return { userId: null };
    const result = d.result as { operation?: unknown; userId?: unknown } | null | undefined;
    return d.operation === 'identity.manage_user' && result?.operation === 'create' && typeof result.userId === 'string' ? { userId: result.userId } : null;
  });
  protected readonly aiText = computed(() => readAiText(this.detail()?.aiText));
  protected readonly statusLabel = computed(() => {
    const d = this.detail();
    if (!d) return '';
    if (d.status === 'pending' && this.expired()) return STATUS_LABELS.expired;
    return STATUS_LABELS[d.status] ?? clean(d.status, 40);
  });
  /** What happened, when it needs more than the status. */
  protected readonly outcome = computed(() => {
    const d = this.detail();
    if (!d) return null;
    if (d.status === 'expired' || (d.status === 'pending' && this.expired())) return EXPIRED_TEXT;
    if (d.status === 'interrupted') return INTERRUPTED_TEXT;
    return d.status === 'failed' ? failureText(d.failureCode) : null;
  });
  /** A Token may have been issued, although nobody got its secret. */
  protected readonly checkTokens = computed(() => {
    const d = this.detail();
    return d?.status === 'failed' && d.operation === 'identity.issue_token' && UNSURE_CODES.includes(d.failureCode ?? '');
  });
  /** What is approved is shown whole, however long. */
  /** The only part of a result that is shown: the name the operation ended up giving. */
  protected readonly finalName = computed(() => {
    const name = (this.detail()?.result as { finalName?: unknown } | null | undefined)?.finalName;
    return typeof name === 'string' ? this.text(name) : '';
  });
  protected readonly text = (value: string | null | undefined) => clean(value, Infinity);
  protected readonly kind = requesterKind;
  protected readonly date = formatDateTime;

  constructor() {
    const userId = computed(() => this.auth.user()?.id ?? null);
    effect(() => {
      const user = userId();
      this.id();
      untracked(() => {
        this.context++;
        this.clear();
        this.notFound.set(false);
        this.error.set(null);
        this.notice.set('');
        this.busy.set(false);
        this.seenView = null;
        this.asking = false;
        this.pollWait = FIRST_POLL_MS;
        this.awaiting.set(false);
        if (user !== null) void this.load();
      });
    });
    onRevisit(() => {
      if ((!this.busy() || this.asking) && this.auth.user()) void this.load();
    });
    inject(DestroyRef).onDestroy(() => {
      this.context++;
      this.clear();
    });
  }

  /** The route guard: warns before losing what is shown once. */
  canLeave(): Promise<boolean> {
    return this.panel().canLeave();
  }

  protected retry(): void {
    void this.load();
  }

  protected async approve(): Promise<void> {
    await this.decide(
      this.undecided,
      (d) => ({
        title: $localize`¿Aprobar esta solicitud?`,
        message: clean(d.summary, Infinity),
        confirmLabel: $localize`Aprobar`,
        confirmId: 'confirm-approve',
        cancelLabel: $localize`Cancelar`,
        cancelId: 'cancel-decision',
        needsCheck: needsCheck(d.operation) || parsesUnknown(d),
      }),
      async (d, current, reauthProof) => {
        const body = { paramsHash: d.paramsHash, viewHash: d.viewHash, ...(reauthProof === undefined ? {} : { reauthProof }) };
        this.awaiting.set(MAY_RETURN_SECRET.has(d.operation));
        try {
          const outcome = await firstValueFrom(this.api.approve(d.id, d.version, body));
          if (current()) this.panel().show(outcome.shownOnce);
        } finally {
          if (current()) this.awaiting.set(false);
        }
      },
      (d) => d.requiresReauthentication,
    );
  }

  protected async reject(): Promise<void> {
    await this.decide(
      this.rejectable,
      (d) => ({
        title: $localize`¿Rechazar esta solicitud?`,
        message: d.canDecide
          ? clean(d.summary, Infinity)
          : $localize`Rechazar no ejecuta nada. El dueño verá que el superadmin rechazó su solicitud.`,
        confirmLabel: $localize`Rechazar`,
        confirmId: 'confirm-reject',
        cancelLabel: $localize`Cancelar`,
        cancelId: 'cancel-decision',
      }),
      (d) => firstValueFrom(this.api.reject(d.id, d.version)),
    );
  }

  /** One decision at a time, over the painted detail, and never sent again by itself. */
  private async decide(
    allowed: () => boolean,
    question: (d: ApprovalDetail) => DecisionData,
    send: (d: ApprovalDetail, current: () => boolean, proof?: string) => Promise<unknown>,
    asksPassword: (d: ApprovalDetail) => boolean = () => false,
  ): Promise<void> {
    const painted = this.detail();
    if (!painted || this.busy() || !allowed()) return;
    const context = this.context;
    const stillThere = samePerson(this.auth);
    const requestId = this.id();
    const current = () => context === this.context;
    // Signals first, so the dialog notices a change even before the effect of this page runs.
    const stillValid = () => stillThere() && this.id() === requestId && this.detail() === painted && allowed() && current();
    this.busy.set(true);
    this.notice.set('');
    let initialError: string | undefined;
    for (;;) {
      const data = { ...question(painted), stillValid };
      this.asking = true;
      const answer = await this.dialogs.open<DecisionResult, DecisionData>(ApprovalDialog, {
        data: asksPassword(painted)
          ? { ...data, password: { targetId: painted.id, stillValid, initialError, send: (proof) => send(painted, current, proof) } }
          : data,
        labelledBy: 'approval-dialog-title',
        describedBy: 'approval-dialog-message',
        role: 'alertdialog',
      });
      this.asking = false;
      if (!current()) return;
      let sent: Promise<unknown>;
      if (typeof answer === 'object' && 'sent' in answer) {
        sent = answer.sent;
      } else if (answer === true && stillValid()) {
        sent = send(painted, current);
      } else {
        // Cancelled, locked out, or expired while the question was open: what was asked about is no longer decided.
        if (typeof answer === 'object') this.notice.set(answer.notice);
        this.busy.set(false);
        // The CDK cannot give it back to the opener: it was disabled when the dialog closed.
        this.focus(`[data-testid="${data.confirmId === 'confirm-approve' ? 'approve' : 'reject'}"]`);
        return;
      }
      try {
        await sent;
      } catch (error) {
        if (!current()) return;
        const apiError = toApiError(error);
        // The request did not change: ask for the password again. The proof used is gone.
        const passwordRefused = apiError.code === 'reauthentication_invalid' || apiError.code === 'reauthentication_required';
        if (passwordRefused && asksPassword(painted) && stillValid()) {
          initialError = describeError(apiError).text;
          continue;
        }
        // Asked for a password the painted request did not require: asking again would loop, so it is read again.
        this.notice.set(
          apiError.code === 'reauthentication_required'
            ? $localize`Ahora el servidor pide tu contraseña para aprobar esto. Revisa la solicitud y vuelve a pulsar «Aprobar».`
            : decisionError(error),
        );
      }
      break;
    }
    if (!current()) return;
    this.counter.refresh();
    await this.load();
    if (!current()) return;
    this.busy.set(false);
    // To what came of it; focusing also scrolls it into view.
    const outcome = this.panel().shown() ? 'shown-once' : this.notice() ? 'notice' : 'result';
    this.focus(`[data-testid="${outcome}"]`);
  }

  /** The owner opening a rejection of the superadmin marks it as seen; if it fails, the next visit tries again. */
  private acknowledge(detail: ApprovalDetail): void {
    const own = !detail.owner || detail.owner.userName === this.auth.user()?.userName;
    if (!detail.rejectedBySuperadmin || !own || this.acknowledged === this.context) return;
    this.acknowledged = this.context;
    this.api.acknowledge(detail.id).subscribe({ next: () => this.counter.refresh(), error: () => undefined });
  }

  private clear(): void {
    this.reading?.unsubscribe();
    this.reading = null;
    this.settleRead?.();
    this.settleRead = null;
    this.stopExpiry();
    this.stopPoll();
    this.detail.set(null);
  }

  /** Reads the request again. Only the last read counts; a failed one leaves nothing that could be approved. */
  private load(): Promise<void> {
    this.reading?.unsubscribe();
    this.settleRead?.();
    this.error.set(null);
    this.stopPoll();
    return new Promise((resolve) => {
      this.settleRead = resolve;
      this.reading = this.api.get(this.id()).subscribe({
        next: (response) => {
          const served = Date.parse(response.headers.get('Date') ?? '');
          this.paint(response.body!, Number.isNaN(served) ? 0 : served - Date.now());
          resolve();
        },
        error: (error) => {
          const apiError = toApiError(error);
          this.stopExpiry();
          this.detail.set(null);
          if (apiError.status === 404) this.notFound.set(true);
          else this.error.set(describeError(apiError));
          resolve();
        },
      });
    });
  }

  private paint(read: ApprovalDetail, serverOffset: number): void {
    this.stopExpiry();
    this.notFound.set(false);
    // The same content keeps the same object, so an open question about it is left alone.
    const painted = this.detail();
    const detail = painted && JSON.stringify(painted) === JSON.stringify(read) ? painted : read;
    if (this.seenView !== null && this.seenView !== detail.viewHash && detail.status === 'pending') {
      this.notice.set($localize`Ha cambiado desde que la abriste; revísala otra vez`);
    }
    this.seenView = detail.viewHash;
    this.detail.set(detail);
    this.acknowledge(detail);
    this.watchRunning(detail);
    const at = Date.parse(detail.expiresAt);
    if (detail.status !== 'pending' || Number.isNaN(at)) return;
    const watch = () => {
      const left = at - (Date.now() + serverOffset);
      if (left <= 0) this.expired.set(true);
      else this.expiry = setTimeout(watch, Math.min(left, MAX_TIMEOUT_MS));
    };
    watch();
  }

  /** While it runs it is read again; a hidden tab stops, and coming back reads again. */
  private watchRunning(detail: ApprovalDetail): void {
    if (detail.status !== 'executing') {
      this.pollWait = FIRST_POLL_MS;
      return;
    }
    this.poll = setTimeout(() => {
      if (this.document.visibilityState === 'visible') void this.load();
    }, this.pollWait);
    this.pollWait = Math.min(this.pollWait * 2, LONGEST_POLL_MS);
  }

  private stopPoll(): void {
    if (this.poll !== null) clearTimeout(this.poll);
    this.poll = null;
  }

  private stopExpiry(): void {
    if (this.expiry !== null) clearTimeout(this.expiry);
    this.expiry = null;
    this.expired.set(false);
  }
}

/** `[{label, value}]` as agreed; anything else is shown as it came: the AI's text is never silently dropped. */
function readAiText(value: unknown): { entries: { label: string; value: string }[] | null; raw: string } | null {
  if (value === null || value === undefined || value === '' || (Array.isArray(value) && value.length === 0)) return null;
  const known = Array.isArray(value) && value.every((e) => typeof e?.label === 'string' && typeof e?.value === 'string');
  return { entries: known ? value : null, raw: typeof value === 'string' ? value : JSON.stringify(value) };
}

const parsesUnknown = (d: ApprovalDetail) => parseView(d.view).rest !== null;

/** Why a decision was not taken, or that nobody knows whether it was. */
function decisionError(error: unknown): string {
  const apiError = toApiError(error);
  switch (apiError.code) {
    case 'approval_expired':
      return EXPIRED_TEXT;
    case 'approval_not_pending':
    case 'approval_version_mismatch':
      return $localize`Ya se decidió en otro sitio`;
  }
  const status = apiError.status;
  // The server answered: nothing was decided.
  if (status === 503) return $localize`La solicitud sigue pendiente. Inténtalo de nuevo en un momento.`;
  if (status === 0 || status >= 500 || isNoResponse(status, (error as { error?: unknown }).error)) {
    return $localize`Se perdió la conexión al decidir. Este es el estado actual de la solicitud.`;
  }
  return describeError(apiError).text;
}
