import { ListRange } from '@angular/cdk/collections';
import { CdkFixedSizeVirtualScroll, CdkVirtualScrollRepeater, CdkVirtualScrollViewport } from '@angular/cdk/scrolling';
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
  afterEveryRender,
  computed,
  contentChild,
  inject,
  input,
  output,
  signal,
  viewChild,
  AfterViewInit,
} from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { ReplaySubject } from 'rxjs';

/** Template of one row: `<ng-template dcVirtualListItem let-item let-index="index">`. */
@Directive({ selector: 'ng-template[dcVirtualListItem]' })
export class VirtualListItem {
  readonly template = inject<TemplateRef<unknown>>(TemplateRef);
}

/**
 * Long list that renders only the visible rows, all of `itemSize` px, in at most `maxHeight` px.
 * A row belongs to one element, told apart by `key`: when the items are read again, its menu, focus and state stay
 * with that element, and they go with the row if the element is gone. No view is ever reused for another one.
 * It is its own repeater of the CDK viewport, instead of `cdkVirtualFor`: that one can only draw a contiguous range,
 * and the row of `keep` has to outlive the scroll.
 */
@Component({
  selector: 'dc-virtual-list',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [CdkVirtualScrollViewport, CdkFixedSizeVirtualScroll, NgTemplateOutlet],
  host: { class: 'block' },
  template: `
    <cdk-virtual-scroll-viewport
      role="list"
      tabindex="0"
      [attr.aria-label]="label()"
      [itemSize]="itemSize()"
      [style.height.px]="height()"
    >
      @for (entry of rows(); track entry.key) {
        <!-- A row kept outside the range is placed where it belongs, without moving the drawn ones. -->
        <div
          class="flex items-center overflow-hidden"
          role="listitem"
          [class.absolute]="entry.outside"
          [class.inset-x-0]="entry.outside"
          [style.top.px]="entry.outside ? (entry.index - range().start) * itemSize() : null"
          [style.height.px]="itemSize()"
          [attr.aria-setsize]="more() ? -1 : items().length"
          [attr.aria-posinset]="entry.index + 1"
        >
          <ng-container [ngTemplateOutlet]="row().template" [ngTemplateOutletContext]="{ $implicit: entry.item, index: entry.index }" />
        </div>
      }
    </cdk-virtual-scroll-viewport>
  `,
})
export class VirtualList<T> implements OnChanges, AfterViewInit, CdkVirtualScrollRepeater<T> {
  readonly label = input.required<string>();
  /** There are pages still to be read: the size of the list is not known. */
  readonly more = input(false);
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

  private readonly range = signal<ListRange>({ start: 0, end: 0 });
  protected readonly rows = computed(() => {
    const items = this.items();
    const { start, end } = this.range();
    const entry = (item: T, index: number, outside = false) => ({ item, index, outside, key: this.key()(item) });
    const rows = items.slice(start, end).map((item, offset) => entry(item, start + offset));
    const keep = this.keep();
    const index = keep === null ? -1 : items.findIndex((item) => this.key()(item) === keep);
    if (index >= 0 && index < start) rows.unshift(entry(items[index], index, true));
    else if (index >= end) rows.push(entry(items[index], index, true));
    return rows;
  });
  /** What the viewport reads to know how long the list is. */
  readonly dataStream = new ReplaySubject<readonly T[]>(1);
  private readonly destroyed = inject(DestroyRef);
  private readonly host = inject<ElementRef<HTMLElement>>(ElementRef).nativeElement;
  /** What had the focus in a row when the items changed. */
  private focused: HTMLElement | null = null;

  constructor() {
    afterEveryRender(() => this.giveFocusBack());
  }

  ngAfterViewInit(): void {
    const viewport = this.viewport();
    viewport.renderedRangeStream.pipe(takeUntilDestroyed(this.destroyed)).subscribe((range) => {
      this.range.set(range);
      this.rangeChange.emit(range);
    });
    viewport.attach(this);
  }

  ngOnChanges(changes: SimpleChanges): void {
    const active = this.host.ownerDocument.activeElement;
    if (changes['items']) {
      if (active instanceof HTMLElement && this.host.contains(active)) this.focused = active;
      this.dataStream.next(this.items());
    }
  }

  /** Only strategies that measure the rows ask for this; here all of them are `itemSize` px. */
  measureRangeSize({ start, end }: ListRange): number {
    return (end - start) * this.itemSize();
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
