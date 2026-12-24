import { DIALOG_DATA, DialogRef } from '@angular/cdk/dialog';
import { SHELL } from '../../shared/native/shell';
import {
  ChangeDetectionStrategy,
  Component,
  DestroyRef,
  ElementRef,
  Injector,
  afterNextRender,
  computed,
  inject,
  signal,
} from '@angular/core';
import { firstValueFrom } from 'rxjs';
import { ConnectivityService } from '../../core/connectivity/connectivity.service';
import { toApiError } from '../../core/http/api-error';
import { describeError } from '../../core/http/error-messages';
import { ContentApi, ContentTicket } from '../../shared/api/content-api';
import { NodeApi } from '../../shared/api/node-api';
import { Button } from '../../shared/ui/button';
import { Downloads } from './downloads';
import { NodeIcon } from './node-icon';
import { PreviewKind, previewKind } from './preview-kind';

export interface PreviewItem {
  readonly id: string;
  readonly name: string;
  readonly versionId: string;
}

export interface PreviewData {
  /** The loaded files of the folder, in the order on screen (the gallery goes through its images). */
  readonly items: readonly PreviewItem[];
  readonly id: string;
  /** The single item is an older Version: its tickets name it and there is no gallery. */
  readonly versioned?: boolean;
}

type View =
  | { readonly kind: 'loading' }
  | { readonly kind: 'image' | 'video' | 'audio' | 'pdf'; readonly src: string }
  | { readonly kind: 'download'; readonly message?: string }
  | { readonly kind: 'error'; readonly message: string };

/** Files looked at, at most, to find the previous or next image: each one costs a ticket. */
const MAX_SKIPPED = 20;
/** An inline ticket stops answering after 10 minutes without use (storage.md section 12.4). */
const RENEW_MS = 9 * 60 * 1000;
const SWIPE_PX = 50;

/** Preview of one file over the explorer (pwa.md section 7). Ticket URLs live only here. */
@Component({
  selector: 'app-preview-panel',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [Button, NodeIcon],
  host: { '(document:keydown)': 'onKey($event)' },
  template: `
    <div class="dc-dialog flex max-h-[calc(100dvh-2rem)] w-[min(60rem,calc(100vw-2rem))] flex-col gap-3 overflow-auto">
      <div class="flex items-start gap-3">
        <h2 id="preview-title" class="min-w-0 flex-1 break-words">{{ item().name }}</h2>
        <button dcButton variant="secondary" type="button" (click)="ref.close()" i18n>Cerrar</button>
      </div>

      @switch (view().kind) {
        @case ('loading') {
          <p class="dc-hint" role="status" i18n>Cargando…</p>
        }
        @case ('image') {
          <img
            crossorigin="anonymous"
            data-testid="preview-image"
            class="mx-auto max-h-[65dvh] max-w-full touch-pan-y object-contain"
            draggable="false"
            [src]="src()"
            [alt]="item().name"
            (pointerdown)="swipeFrom = $event.clientX"
            (pointerup)="swipeTo($event.clientX)"
          />
        }
        @case ('video') {
          <video
            crossorigin="anonymous"
            data-testid="preview-video"
            class="max-h-[65dvh] w-full"
            controls
            playsinline
            preload="metadata"
            [src]="src()"
            (error)="mediaFailed($event)"
            (loadedmetadata)="mediaLoaded($event)"
            (canplay)="retried = false"
            (play)="playing = true"
            (pause)="playing = false"
            (seeking)="keepPosition($event)"
            (timeupdate)="keepPosition($event)"
          ></video>
        }
        @case ('audio') {
          <audio
            crossorigin="anonymous"
            data-testid="preview-audio"
            class="w-full"
            controls
            preload="metadata"
            [src]="src()"
            (error)="mediaFailed($event)"
            (loadedmetadata)="mediaLoaded($event)"
            (canplay)="retried = false"
            (play)="playing = true"
            (pause)="playing = false"
            (seeking)="keepPosition($event)"
            (timeupdate)="keepPosition($event)"
          ></audio>
        }
        @case ('pdf') {
          <a data-testid="preview-pdf" class="dc-touch self-start" target="_blank" rel="noopener" [href]="src()" i18n>Abrir el PDF en una pestaña nueva</a>
        }
        @default {
          <div class="flex flex-col items-center gap-2 py-6">
            <app-node-icon kind="file" />
            <p role="status">{{ message() }}</p>
          </div>
        }
      }

      <div class="flex flex-wrap items-center justify-end gap-3">
        @if (gallery()) {
          <button dcButton variant="secondary" type="button" data-testid="preview-prev" [disabled]="previous() === null" (click)="go(previous(), $event)" i18n>Anterior</button>
          <button dcButton variant="secondary" type="button" data-testid="preview-next" class="me-auto" [disabled]="next() === null" (click)="go(next(), $event)" i18n>Siguiente</button>
        }
        <button dcButton type="button" data-testid="preview-download" [disabled]="!online()" (click)="download()">
          @if (gallery()) {
            <ng-container i18n>Descargar original</ng-container>
          } @else {
            <ng-container i18n>Descargar</ng-container>
          }
        </button>
      </div>
    </div>
  `,
})
export class PreviewPanel {
  private readonly data = inject<PreviewData>(DIALOG_DATA);
  protected readonly ref = inject(DialogRef);
  private readonly api = inject(ContentApi);
  private readonly nodes = inject(NodeApi);
  private readonly downloads = inject(Downloads);
  private readonly host = inject<ElementRef<HTMLElement>>(ElementRef);
  private readonly injector = inject(Injector);
  protected readonly online = inject(ConnectivityService).online;
  /** In the Android app a PDF opens in the system browser, whatever the WebView can show. */
  private readonly native = inject(SHELL).native;

  private readonly index = signal(Math.max(0, this.data.items.findIndex((item) => item.id === this.data.id)));
  protected readonly item = computed(() => this.data.items[this.index()]);
  protected readonly view = signal<View>({ kind: 'loading' });
  protected readonly src = computed(() => {
    const view = this.view();
    return 'src' in view ? view.src : null;
  });
  protected readonly message = computed(() => {
    const view = this.view();
    return 'message' in view ? view.message : null;
  });
  /** The file on screen is an image: there are «Anterior» and «Siguiente». */
  protected readonly gallery = signal(false);
  protected readonly previous = signal<number | null>(null);
  protected readonly next = signal<number | null>(null);

  private generation = 0;
  private destroyed = false;
  private readonly types = new Map<string, string>();
  /** Object URL of the M thumbnail by Version: only the one on screen and the next one. */
  private readonly urls = new Map<string, string>();
  private readonly pending = new Map<string, Promise<string | null>>();
  private wanted = new Set<string>();

  protected retried = false;
  protected playing = false;
  protected swipeFrom: number | null = null;
  private position = 0;
  private resume: { position: number; play: boolean } | null = null;
  private renewal: ReturnType<typeof setTimeout> | undefined;

  constructor() {
    inject(DestroyRef).onDestroy(() => {
      this.destroyed = true;
      this.generation++;
      clearTimeout(this.renewal);
      this.keep([]);
    });
    void this.show();
  }

  protected download(): void {
    void this.downloads.file(this.item().id, this.versionId(this.item()));
  }

  protected go(index: number | null, event?: Event): void {
    if (index === null) return;
    this.index.set(index);
    void this.show(event?.currentTarget as HTMLElement | undefined);
  }

  protected onKey(event: KeyboardEvent): void {
    if (!this.gallery()) return;
    if (event.key === 'ArrowLeft') this.go(this.previous());
    else if (event.key === 'ArrowRight') this.go(this.next());
  }

  protected swipeTo(x: number): void {
    const from = this.swipeFrom;
    this.swipeFrom = null;
    if (from === null || Math.abs(x - from) < SWIPE_PX) return;
    this.go(x > from ? this.previous() : this.next());
  }

  private async show(pressed?: HTMLElement): Promise<void> {
    const generation = ++this.generation;
    const item = this.item();
    const at = this.index();
    clearTimeout(this.renewal);
    this.previous.set(null);
    this.next.set(null);
    this.retried = false;
    this.playing = false;
    this.position = 0;
    this.resume = null;
    this.wanted = new Set([item.versionId]);

    let ticket: ContentTicket | undefined;
    let contentType = this.types.get(item.versionId);
    // An image shows its thumbnail, so a known one needs no other ticket.
    if (contentType === undefined || previewKind(contentType) !== 'image') {
      this.view.set({ kind: 'loading' });
      try {
        ticket = await this.ticket(item);
      } catch (error) {
        if (generation === this.generation) this.fail(error);
        return;
      }
      if (generation !== this.generation) return;
      contentType = ticket.contentType;
    }

    const kind: PreviewKind = previewKind(contentType);
    this.gallery.set(kind === 'image' && !this.data.versioned);
    if (kind === 'image') {
      await this.showImage(item, at, generation);
      if (generation === this.generation && pressed) this.refocus(pressed);
      return;
    }
    this.keep([]);
    if (kind === 'download' || (kind === 'pdf' && !this.native && navigator.pdfViewerEnabled === false)) {
      this.view.set({ kind: 'download', message: $localize`No hay vista previa de este fichero.` });
      return;
    }
    this.view.set({ kind, src: ticket!.url });
    if (kind === 'pdf') this.renewal = setTimeout(() => void this.show(), RENEW_MS);
  }

  private async showImage(item: PreviewItem, at: number, generation: number): Promise<void> {
    if (!this.urls.has(item.versionId)) this.view.set({ kind: 'loading' });
    const url = await this.thumbnail(item);
    if (generation !== this.generation) return;
    this.view.set(url ? { kind: 'image', src: url } : { kind: 'download', message: $localize`No hay miniatura de este fichero.` });
    this.keep([item.versionId]);

    const previous = await this.neighbour(at, -1, generation);
    const next = await this.neighbour(at, 1, generation);
    if (generation !== this.generation) return;
    this.previous.set(previous);
    this.next.set(next);
    if (next !== null) {
      const following = this.data.items[next];
      this.wanted.add(following.versionId);
      void this.thumbnail(following);
    }
  }

  private async neighbour(from: number, step: 1 | -1, generation: number): Promise<number | null> {
    for (let i = from + step, seen = 0; i >= 0 && i < this.data.items.length && seen < MAX_SKIPPED; i += step, seen++) {
      const item = this.data.items[i];
      let contentType = this.types.get(item.versionId);
      if (contentType === undefined) {
        try {
          contentType = (await this.ticket(item)).contentType;
        } catch {
          continue;
        }
      }
      if (generation !== this.generation) return null;
      if (previewKind(contentType) === 'image') return i;
    }
    return null;
  }

  /** Named in tickets only when it is not the current one. */
  private versionId(item: PreviewItem): string | undefined {
    return this.data.versioned ? item.versionId : undefined;
  }

  private async ticket(item: PreviewItem): Promise<ContentTicket> {
    const ticket = await firstValueFrom(this.api.ticket(item.id, 'inline', this.versionId(item)));
    this.types.set(item.versionId, ticket.contentType);
    return ticket;
  }

  private thumbnail(item: PreviewItem): Promise<string | null> {
    const { id, versionId } = item;
    const known = this.urls.get(versionId);
    if (known) return Promise.resolve(known);
    let request = this.pending.get(versionId);
    if (!request) {
      request = firstValueFrom(this.nodes.thumbnail(id, versionId, 'm'))
        .then((blob) => {
          // Only the thumbnail the server makes gets an object URL, never content as uploaded.
          if (this.destroyed || !this.wanted.has(versionId) || blob.type !== 'image/webp') return null;
          const url = URL.createObjectURL(blob);
          this.urls.set(versionId, url);
          return url;
        })
        .catch(() => null)
        .finally(() => this.pending.delete(versionId));
      this.pending.set(versionId, request);
    }
    return request;
  }

  /** Revokes the object URLs of every other Version. */
  private keep(versionIds: readonly string[]): void {
    for (const [versionId, url] of this.urls) {
      if (versionIds.includes(versionId)) continue;
      URL.revokeObjectURL(url);
      this.urls.delete(versionId);
    }
  }

  /** The button that was used may have been disabled meanwhile: the focus stays in the panel. */
  private refocus(pressed: HTMLElement): void {
    afterNextRender(
      () => {
        const root = this.host.nativeElement;
        const active = root.ownerDocument.activeElement;
        if (active && active !== root.ownerDocument.body && root.contains(active)) return;
        const target = (pressed as HTMLButtonElement).disabled ? root.querySelector<HTMLElement>('button:not(:disabled)') : pressed;
        target?.focus();
      },
      { injector: this.injector },
    );
  }

  protected keepPosition(event: Event): void {
    const { currentTime } = event.target as HTMLMediaElement;
    if (currentTime > 0 && !this.resume) this.position = currentTime;
  }

  protected mediaLoaded(event: Event): void {
    const resume = this.resume;
    if (!resume) return;
    this.resume = null;
    const media = event.target as HTMLMediaElement;
    media.currentTime = resume.position;
    if (resume.play) media.play()?.catch(() => undefined);
  }

  /**
   * The element says nothing about the HTTP status, so a `HEAD` of the same ticket tells the two failures apart:
   * 404, the ticket no longer serves and another one is asked for, once; an answer, the browser cannot play it.
   */
  protected async mediaFailed(event: Event): Promise<void> {
    const media = event.target as HTMLMediaElement;
    const view = this.view();
    if (view.kind !== 'video' && view.kind !== 'audio') return;
    const generation = this.generation;
    const position = this.resume?.position ?? (media.currentTime || this.position);
    const play = this.resume?.play ?? this.playing;
    try {
      await firstValueFrom(this.api.probe(view.src));
      if (generation === this.generation) {
        this.view.set({ kind: 'download', message: $localize`El navegador no puede reproducir este fichero.` });
      }
      return;
    } catch (error) {
      if (generation !== this.generation) return;
      if (toApiError(error).status !== 404 || this.retried) return this.fail(error);
    }
    this.retried = true;
    try {
      const ticket = await this.ticket(this.item());
      if (generation !== this.generation) return;
      this.resume = { position, play };
      this.view.set({ kind: view.kind, src: ticket.url });
    } catch (error) {
      if (generation === this.generation) this.fail(error);
    }
  }

  private fail(error: unknown): void {
    const apiError = toApiError(error);
    this.view.set({
      kind: 'error',
      message: apiError.status === 404 ? $localize`No existe o no tienes acceso` : describeError(apiError).text,
    });
  }
}
