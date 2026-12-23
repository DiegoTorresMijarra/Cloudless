import { ListRange } from '@angular/cdk/collections';
import { CdkFixedSizeVirtualScroll, CdkVirtualForOf, CdkVirtualScrollViewport } from '@angular/cdk/scrolling';
import { NgTemplateOutlet } from '@angular/common';
import {
  ChangeDetectionStrategy,
  Component,
  DestroyRef,
  Directive,
  ElementRef,
  OnChanges,
  SimpleChanges,
  TemplateRef,
  TrackByFunction,
  afterEveryRender,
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

/**
 * Long list that renders only the visible rows, all of `itemSize` px, in at most `maxHeight` px.
 * A row belongs to one element, told apart by `key`: when the items are read again, its menu, focus and state stay
 * with that element, and they go with the row if the element is gone. No view is ever reused for another one.
 */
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
        *cdkVirtualFor="let item of items(); let index = index; trackBy: trackBy; templateCacheSize: 0"
        [style.height.px]="itemSize()"
        [attr.aria-setsize]="items().length"
        [attr.aria-posinset]="index + 1"
      >
        <ng-container [ngTemplateOutlet]="row().template" [ngTemplateOutletContext]="{ $implicit: item, index: index }" />
      </div>
    </cdk-virtual-scroll-viewport>
  `,
})
export class VirtualList<T> implements OnChanges {
  readonly label = input.required<string>();
  readonly items = input.required<readonly T[]>();
  readonly itemSize = input.required<number>();
  /** What tells an element from the others, stable across readings of the list. */
  readonly key = input.required<(item: T) => string>();
  readonly maxHeight = input(384);
  /** Key of an element whose row stays drawn wherever the list is scrolled to, such as one being dragged. */
  readonly keep = input<string | null>(null);
  /** Rows rendered now (the visible ones and a small buffer); lists with pages load more from it. */
  readonly rangeChange = output<ListRange>();
  protected readonly row = contentChild.required(VirtualListItem);
  private readonly viewport = viewChild.required(CdkVirtualScrollViewport);

  protected readonly trackBy: TrackByFunction<T> = (_index, item) => this.key()(item);
  private readonly host = inject<ElementRef<HTMLElement>>(ElementRef).nativeElement;
  /** What had the focus in a row when the items changed. */
  private focused: HTMLElement | null = null;

  constructor() {
    afterEveryRender(() => this.giveFocusBack());
    const destroyed = inject(DestroyRef);
    afterNextRender(() =>
      this.viewport()
        .renderedRangeStream.pipe(takeUntilDestroyed(destroyed))
        .subscribe((range) => this.rangeChange.emit(range)),
    );
  }

  ngOnChanges(changes: SimpleChanges): void {
    const active = this.host.ownerDocument.activeElement;
    if (changes['items'] && active instanceof HTMLElement && this.host.contains(active)) this.focused = active;
  }

  /** A row that changes place is taken out of the document and put back, which drops its focus. */
  private giveFocusBack(): void {
    const { focused } = this;
    this.focused = null;
    const { activeElement, body } = this.host.ownerDocument;
    if (focused?.isConnected && (!activeElement || activeElement === body)) focused.focus({ preventScroll: true });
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
