import { ChangeDetectionStrategy, Component } from '@angular/core';
import { PathSegment } from '../../shared/api/node-api';

export interface VersioningPanelData {
  readonly nodeId: string;
  readonly name: string;
  /** Path of the folder, itself included: the origin of an inherited policy is named from here. */
  readonly path: readonly PathSegment[];
}

@Component({
  selector: 'app-versioning-panel',
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: ``,
})
export class VersioningPanel {}
