import { ListRange } from '@angular/cdk/collections';
import { CdkFixedSizeVirtualScroll, CdkVirtualForOf, CdkVirtualScrollViewport } from '@angular/cdk/scrolling';
import { NgTemplateOutlet } from '@angular/common';
import {
  ChangeDetectionStrategy,
  Component,
  DestroyRef,
  Directive,
  TemplateRef,
  contentChild,
  inject,
  input,
  output,
  viewChild,
  afterNextRender,
} from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';

/** Template of one row: `<ng-template dcVirtualListItem let-item let-index="index">`. */
@Directive({ selector: 'ng-template[dcVirtualListItem]' })
export class VirtualListItem {
  readonly template = inject<TemplateRef<unknown>>(TemplateRef);
}

/** Long list that renders only the visible rows, all of `itemSize` px, in at most `maxHeight` px. */
@Component({
  selector: 'dc-virtual-list',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [CdkVirtualScrollViewport, CdkFixedSizeVirtualScroll, CdkVirtualForOf, NgTemplateOutlet],
  host: { class: 'block' },
  template: `
    <cdk-virtual-scroll-viewport
      role="list"
      tabindex="0"
      [attr.aria-label]="label()"
      [itemSize]="itemSize()"
      [style.height.px]="height()"
    >
      <div
        class="flex items-center overflow-hidden"
        role="listitem"
        *cdkVirtualFor="let item of items(); let index = index"
        [style.height.px]="itemSize()"
        [attr.aria-setsize]="items().length"
        [attr.aria-posinset]="index + 1"
      >
        <ng-container [ngTemplateOutlet]="row().template" [ngTemplateOutletContext]="{ $implicit: item, index: index }" />
      </div>
    </cdk-virtual-scroll-viewport>
  `,
})
export class VirtualList<T> {
  readonly label = input.required<string>();
  readonly items = input.required<readonly T[]>();
  readonly itemSize = input.required<number>();
  readonly key = input<(item: T) => string>();
  readonly maxHeight = input(384);
  /** Rows rendered now (the visible ones and a small buffer); lists with pages load more from it. */
  readonly rangeChange = output<ListRange>();
  protected readonly row = contentChild.required(VirtualListItem);
  private readonly viewport = viewChild.required(CdkVirtualScrollViewport);

  constructor() {
    const destroyed = inject(DestroyRef);
    afterNextRender(() =>
      this.viewport()
        .renderedRangeStream.pipe(takeUntilDestroyed(destroyed))
        .subscribe((range) => this.rangeChange.emit(range)),
    );
  }

  /** Brings the row at `index` into view. */
  scrollTo(index: number): void {
    this.viewport().checkViewportSize();
    this.viewport().scrollToIndex(index);
  }

  protected height(): number {
    return Math.min(this.items().length * this.itemSize(), this.maxHeight());
  }
}
