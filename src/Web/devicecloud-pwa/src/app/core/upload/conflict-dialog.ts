import { ChangeDetectionStrategy, Component } from '@angular/core';
import { ConflictStatus, Decision } from './conflicts';

/** The dialog writes into `decisions` and `choice`, so closing it keeps what was already decided. */
export interface ConflictData {
  readonly conflicts: readonly { readonly path: string; readonly status: ConflictStatus }[];
  readonly decisions: Map<number, Decision>;
  /** What "Aplicar a todos los conflictos" left chosen, also for later batches of the same selection. */
  readonly choice: { all: Decision | null };
}

@Component({
  selector: 'app-conflict-dialog',
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: ``,
})
export class ConflictDialog {}
