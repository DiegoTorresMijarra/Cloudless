import { LiveAnnouncer } from '@angular/cdk/a11y';
import { DIALOG_DATA, DialogRef } from '@angular/cdk/dialog';
import {
  ChangeDetectionStrategy,
  Component,
  ElementRef,
  computed,
  inject,
  signal,
  viewChild,
} from '@angular/core';
import { firstValueFrom } from 'rxjs';
import { ConnectivityService } from '../../core/connectivity/connectivity.service';
import { toApiError } from '../../core/http/api-error';
import { describeError } from '../../core/http/error-messages';
import { NodeAction, NodeApi, NodeChild, NodeChildPage, NodeKind } from '../api/node-api';
import { SharedItem, SharedPage, SpaceApi } from '../api/space-api';
import { Button } from './button';

/** A folder the picker may show. */
export interface PickableFolder {
  readonly nodeId: string;
  readonly spaceId: string;
  readonly kind: NodeKind;
}

export interface FolderDestination {
  readonly nodeId: string;
  readonly name: string;
  readonly spaceId: string;
  /** Names from the Space or shared folder down, joined by `/`; only with `withPath`. */
  readonly path?: string;
}

export interface FolderPickerData {
  readonly title: string;
  readonly confirmLabel: string;
  /** Action needed on the chosen folder; `write` by default. */
  readonly action?: NodeAction;
  /** A folder answering false is not shown, so neither is what it holds. */
  readonly offers?: (folder: PickableFolder) => boolean;
  /** A folder that can be crossed but not chosen (where the elements already are). */
  readonly disabledId?: string;
  readonly withPath?: boolean;
}

interface Place extends FolderDestination {
  readonly kind: NodeKind;
  readonly shared?: boolean;
}

const PAGE_SIZE = 100;

/**
 * Dialog to choose a folder: the Spaces and what is shared with the caller, then folder by folder. Resolves with a
 * `FolderDestination` or nothing.
 */
@Component({
  selector: 'dc-folder-picker',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [Button],
  template: `
    <div class="dc-dialog">
      <h2 id="folder-picker-title">{{ data.title }}</h2>
      <div class="mt-3 flex min-h-11 items-center gap-3">
        @if (current()) {
          <button dcButton variant="secondary" type="button" data-testid="picker-back" (click)="back()" i18n>Atrás</button>
        }
        <h3 #location tabindex="-1" class="min-w-0 break-words" data-testid="picker-location">
          {{ current()?.name ?? rootName }}
        </h3>
      </div>

      <ul class="mt-2 h-64 overflow-auto rounded-md border border-gray-300 dark:border-gray-700" [attr.aria-label]="listLabel">
        @for (place of places(); track place.nodeId) {
          <li>
            <button type="button" data-testid="picker-folder" class="dc-menu-item w-full gap-2 break-all" (click)="enter(place)">
              <span aria-hidden="true">📁</span>
              <span data-testid="picker-name">{{ place.name }}</span>
              @if (place.shared) {
                <span class="dc-hint" i18n>Compartido conmigo</span>
              }
            </button>
          </li>
        }
      </ul>

      <div class="mt-2 min-h-6" role="status">
        @if (loading()) {
          <span class="dc-hint" i18n>Cargando…</span>
        } @else if (failure()) {
          <span class="dc-field-error">{{ failure() }}</span>
        } @else if (current()?.nodeId === data.disabledId && current()) {
          <span class="dc-hint" i18n>Ya está en esta carpeta.</span>
        } @else if (current() && !allowed()) {
          <span class="dc-hint" i18n>No puedes elegir esta carpeta: no tienes el permiso necesario.</span>
        } @else if (places().length === 0) {
          <span class="dc-hint" i18n>No hay carpetas aquí.</span>
        }
      </div>

      <div class="mt-4 flex flex-wrap justify-end gap-3">
        <button dcButton variant="secondary" type="button" (click)="ref.close()" i18n>Cancelar</button>
        <button dcButton type="button" data-testid="picker-confirm" [disabled]="!canChoose()" (click)="choose()">
          {{ data.confirmLabel }}
        </button>
      </div>
    </div>
  `,
})
export class FolderPicker {
  protected readonly data = inject<FolderPickerData>(DIALOG_DATA);
  protected readonly ref = inject<DialogRef<FolderDestination>>(DialogRef);
  private readonly nodes = inject(NodeApi);
  private readonly spaces = inject(SpaceApi);
  private readonly announcer = inject(LiveAnnouncer);
  private readonly online = inject(ConnectivityService).online;
  private readonly location = viewChild<ElementRef<HTMLElement>>('location');

  protected readonly rootName = $localize`Espacios`;
  protected readonly listLabel = $localize`Carpetas`;

  /** The folders gone through, from a Space or a shared one; empty at the list of them. */
  private readonly trail = signal<readonly Place[]>([]);
  protected readonly current = computed(() => this.trail().at(-1));
  protected readonly places = signal<readonly Place[]>([]);
  protected readonly allowed = signal(false);
  protected readonly loading = signal(false);
  protected readonly failure = signal<string | null>(null);
  protected readonly canChoose = computed(() => {
    const current = this.current();
    return !!current && this.allowed() && current.nodeId !== this.data.disabledId && this.online();
  });

  private roots: readonly Place[] | null = null;
  private generation = 0;

  constructor() {
    void this.show();
  }

  protected enter(place: Place): void {
    this.trail.update((trail) => [...trail, place]);
    this.moved();
  }

  protected back(): void {
    this.trail.update((trail) => trail.slice(0, -1));
    this.moved();
  }

  protected choose(): void {
    const current = this.current();
    if (!current || !this.canChoose()) return;
    const path = this.trail().map((place) => place.name).join('/');
    this.ref.close({ nodeId: current.nodeId, name: current.name, spaceId: current.spaceId, ...(this.data.withPath ? { path } : {}) });
  }

  private moved(): void {
    // The button pressed goes away with the list: the focus stays on the name of where we are.
    this.location()?.nativeElement.focus();
    void this.announcer.announce(this.current()?.name ?? this.rootName);
    void this.show();
  }

  /** Loads what is under the current place; answers for an earlier one are dropped. */
  private async show(): Promise<void> {
    const generation = ++this.generation;
    const current = this.current();
    this.places.set([]);
    this.allowed.set(false);
    this.failure.set(null);
    this.loading.set(true);
    try {
      if (!current) {
        this.roots ??= await this.loadRoots();
        if (generation === this.generation) this.places.set(this.roots);
      } else {
        const action = this.data.action ?? 'write';
        const [{ actions }, children] = await Promise.all([
          firstValueFrom(this.nodes.myPermissions(current.nodeId)),
          this.loadChildren(current.nodeId, generation),
        ]);
        if (generation !== this.generation) return;
        this.allowed.set(actions.includes(action));
        this.places.set(
          this.offered(
            children
              .filter((child) => child.kind !== 'file')
              .map((child) => ({ nodeId: child.id, name: child.name, kind: child.kind, spaceId: current.spaceId })),
          ),
        );
      }
    } catch (error) {
      if (generation === this.generation) this.failure.set(describeError(toApiError(error)).text);
    }
    if (generation === this.generation) this.loading.set(false);
  }

  private async loadRoots(): Promise<Place[]> {
    const spaces = await firstValueFrom(this.spaces.list());
    const places: Place[] = spaces.map((s) => ({ nodeId: s.rootNodeId, name: s.name, kind: 'folder', spaceId: s.id }));
    const shared: SharedItem[] = [];
    let cursor: string | null = null;
    do {
      const page: SharedPage = await firstValueFrom(this.spaces.sharedWithMe(cursor));
      shared.push(...page.items);
      cursor = page.nextCursor;
    } while (cursor !== null);
    const known = new Set(places.map((p) => p.nodeId));
    for (const { nodeId, name, kind, spaceId } of shared) {
      if (kind !== 'file' && !known.has(nodeId)) places.push({ nodeId, name, kind, spaceId, shared: true });
    }
    return this.offered(places);
  }

  private async loadChildren(nodeId: string, generation: number): Promise<NodeChild[]> {
    const children: NodeChild[] = [];
    let cursor: string | null = null;
    do {
      const page: NodeChildPage = await firstValueFrom(this.nodes.children(nodeId, cursor, PAGE_SIZE));
      children.push(...page.items);
      cursor = page.nextCursor;
    } while (cursor !== null && generation === this.generation);
    return children;
  }

  private offered(places: Place[]): Place[] {
    const { offers } = this.data;
    return offers ? places.filter((place) => offers(place)) : places;
  }
}
