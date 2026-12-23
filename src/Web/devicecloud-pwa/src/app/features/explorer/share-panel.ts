import { DIALOG_DATA } from '@angular/cdk/dialog';
import { ChangeDetectionStrategy, Component, inject } from '@angular/core';
import { NodeAction } from '../../shared/api/node-api';

export interface SharePanelData {
  readonly nodeId: string;
  readonly name: string;
  readonly isFolder: boolean;
  readonly isRoot: boolean;
  /** Effective actions of the signed-in user on the Node. */
  readonly actions: ReadonlySet<NodeAction>;
}

@Component({
  selector: 'app-share-panel',
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `<div class="dc-dialog"><h2 id="share-title" tabindex="-1" i18n>Compartir {{ data.name }}</h2></div>`,
})
export class SharePanel {
  protected readonly data = inject<SharePanelData>(DIALOG_DATA);
}
