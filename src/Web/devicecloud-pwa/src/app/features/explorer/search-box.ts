import {
  ChangeDetectionStrategy,
  Component,
  DestroyRef,
  ElementRef,
  afterNextRender,
  booleanAttribute,
  computed,
  effect,
  inject,
  input,
  output,
  signal,
  untracked,
  viewChild,
} from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { StorageApi } from '../../shared/api/storage-api';

export const DEBOUNCE_MS = 300;

/** Search field of the folder bar: reports a term once it is long enough and typing stopped. */
@Component({
  selector: 'app-search-box',
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <form role="search" class="dc-field" (submit)="$event.preventDefault(); report()">
      <label class="dc-label" for="search-term" i18n>Buscar en esta carpeta</label>
      <input #field id="search-term" class="dc-input w-full max-w-md" type="search" maxlength="100" autocomplete="off" [value]="value()" (input)="type(field.value)" />
      <p class="dc-hint min-h-5" role="status">
        @if (tooShort()) {
          <span i18n>Escribe al menos {{ min() }} caracteres</span>
        }
      </p>
    </form>
  `,
})
export class SearchBox {
  readonly initial = input('');
  readonly autofocus = input(false, { transform: booleanAttribute });
  readonly term = output<string>();

  private readonly field = viewChild.required<ElementRef<HTMLInputElement>>('field');
  protected readonly value = signal('');
  protected readonly min = signal<number | null>(null);
  protected readonly tooShort = computed(() => {
    const length = this.value().trim().length;
    return length > 0 && length < (this.min() ?? 0);
  });
  private reported = '';
  private timer: ReturnType<typeof setTimeout> | undefined;

  constructor() {
    inject(StorageApi)
      .limits()
      .pipe(takeUntilDestroyed())
      .subscribe({
        next: (limits) => {
          this.min.set(limits.searchMinChars);
          if (this.value() !== this.reported && this.timer === undefined) this.report();
        },
        // Without the limits the server still refuses a term that is too short.
        error: () => this.min.set(1),
      });
    effect(() => {
      const initial = this.initial();
      untracked(() => {
        if (initial === this.reported) return;
        this.reported = initial;
        this.value.set(initial);
      });
    });
    afterNextRender(() => {
      if (this.autofocus()) this.field().nativeElement.focus();
    });
    inject(DestroyRef).onDestroy(() => clearTimeout(this.timer));
  }

  protected type(value: string): void {
    this.value.set(value);
    clearTimeout(this.timer);
    this.timer = setTimeout(() => this.report(), DEBOUNCE_MS);
  }

  protected report(): void {
    clearTimeout(this.timer);
    this.timer = undefined;
    const term = this.value().trim();
    const min = this.min();
    if (min === null || term === this.reported || (term.length > 0 && term.length < min)) return;
    this.reported = term;
    this.term.emit(term);
  }
}
