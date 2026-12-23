import { ChangeDetectionStrategy, Component } from '@angular/core';

export interface PreviewItem {
  readonly id: string;
  readonly name: string;
  readonly versionId: string;
}

export interface PreviewData {
  /** The loaded files of the folder, in the order on screen (the gallery goes through its images). */
  readonly items: readonly PreviewItem[];
  readonly id: string;
}

/** Preview of one file over the explorer (pwa.md section 7). */
@Component({
  selector: 'app-preview-panel',
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: ``,
})
export class PreviewPanel {}
