import { ChangeDetectionStrategy, Component } from '@angular/core';
import { NodeAction, NodeKind } from '../api/node-api';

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
}

@Component({
  selector: 'dc-folder-picker',
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: '',
})
export class FolderPicker {}
