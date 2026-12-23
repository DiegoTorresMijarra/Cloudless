import { CdkFixedSizeVirtualScroll, CdkVirtualForOf, CdkVirtualScrollViewport } from '@angular/cdk/scrolling';
import { ChangeDetectionStrategy, Component, TrackByFunction, input } from '@angular/core';

export interface TableColumn<T> {
  readonly id: string;
  readonly header: string;
  /** Text of the cell, always interpolated. */
  readonly text: (row: T) => string;
}

/**
 * Long table that renders only the visible rows, all of `rowHeight` px, in at most `maxHeight` px.
 * Rows are told apart by `key`, and no view is reused for another element (as in `dc-virtual-list`).
 */
@Component({
  selector: 'dc-virtual-table',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [CdkVirtualScrollViewport, CdkFixedSizeVirtualScroll, CdkVirtualForOf],
  host: { class: 'block' },
  template: `
    <div role="table" [attr.aria-label]="label()" [attr.aria-rowcount]="rows().length + 1">
      <div class="dc-row font-semibold" role="row" aria-rowindex="1" [style.grid-template-columns]="template()">
        @for (column of columns(); track column.id) {
          <span class="truncate" role="columnheader">{{ column.header }}</span>
        }
      </div>
      <cdk-virtual-scroll-viewport role="rowgroup" tabindex="0" [itemSize]="rowHeight()" [style.height.px]="height()">
        <div
          class="dc-row"
          role="row"
          *cdkVirtualFor="let row of rows(); let index = index; trackBy: trackBy; templateCacheSize: 0"
          [attr.aria-rowindex]="index + 2"
          [style.height.px]="rowHeight()"
          [style.grid-template-columns]="template()"
        >
          @for (column of columns(); track column.id) {
            <span class="truncate" role="cell">{{ column.text(row) }}</span>
          }
        </div>
      </cdk-virtual-scroll-viewport>
    </div>
  `,
})
export class VirtualTable<T> {
  readonly label = input.required<string>();
  readonly columns = input.required<readonly TableColumn<T>[]>();
  readonly rows = input.required<readonly T[]>();
  readonly rowHeight = input.required<number>();
  readonly key = input.required<(item: T) => string>();
  readonly maxHeight = input(384);
  protected readonly trackBy: TrackByFunction<T> = (_index, row) => this.key()(row);

  protected template(): string {
    return `repeat(${this.columns().length}, minmax(0, 1fr))`;
  }

  protected height(): number {
    return Math.min(this.rows().length * this.rowHeight(), this.maxHeight());
  }
}
