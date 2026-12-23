import { DIALOG_DATA } from '@angular/cdk/dialog';
import { ChangeDetectionStrategy, Component, inject } from '@angular/core';
import { NodeAction } from '../../shared/api/node-api';

export interface VersionsData {
  readonly nodeId: string;
  readonly name: string;
  readonly actions: readonly NodeAction[];
  /** A Version was restored or deleted: what is behind the panel is stale. */
  readonly changed: () => void;
}

@Component({
  selector: 'app-versions-panel',
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `<div class="dc-dialog"><h2 id="versions-title">{{ data.name }}</h2></div>`,
})
export class VersionsPanel {
  protected readonly data = inject<VersionsData>(DIALOG_DATA);
}
