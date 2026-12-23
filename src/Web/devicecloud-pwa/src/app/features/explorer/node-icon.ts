import { ChangeDetectionStrategy, Component, computed, input } from '@angular/core';
import { NodeKind } from '../../shared/api/node-api';

const PATHS: Record<NodeKind, string> = {
  folder: 'M3 6a2 2 0 0 1 2-2h4l2 2h8a2 2 0 0 1 2 2v10a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2z',
  file: 'M7 3h7l5 5v13H7zM14 3v5h5',
  deviceroot: 'M8 2h8a1 1 0 0 1 1 1v18a1 1 0 0 1-1 1H8a1 1 0 0 1-1-1V3a1 1 0 0 1 1-1zM11 19h2',
};

/** Generic icon of a node, with its kind as text for screen readers. */
@Component({
  selector: 'app-node-icon',
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: { class: 'flex size-10 shrink-0 items-center justify-center' },
  template: `
    <svg aria-hidden="true" viewBox="0 0 24 24" class="size-7" fill="none" stroke="currentColor" stroke-width="1.5">
      <path [attr.d]="path()" />
    </svg>
    <span class="sr-only">{{ kindName() }}</span>
  `,
})
export class NodeIcon {
  readonly kind = input.required<NodeKind>();
  protected readonly path = computed(() => PATHS[this.kind()]);
  protected readonly kindName = computed(
    () => ({ folder: $localize`Carpeta`, file: $localize`Archivo`, deviceroot: $localize`Carpeta de Dispositivo` })[this.kind()],
  );
}
