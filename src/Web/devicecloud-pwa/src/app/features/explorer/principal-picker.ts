import { ChangeDetectionStrategy, Component, DestroyRef, ElementRef, inject, output, signal } from '@angular/core';
import { firstValueFrom } from 'rxjs';
import { describeError } from '../../core/http/error-messages';
import { toApiError } from '../../core/http/api-error';
import { DirectoryApi, DirectoryPrincipal } from '../../shared/api/directory-api';
import { Field, FieldControl } from '../../shared/ui/field';

export const SEARCH_DEBOUNCE_MS = 300;

/** Directory selector of users and groups: searches from one character and ignores answers of older searches. */
@Component({
  selector: 'app-principal-picker',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [Field, FieldControl],
  template: `
    <dc-field label="Persona o grupo" i18n-label>
      <input dcControl class="dc-input" type="text" autocomplete="off" data-testid="principal-search" [value]="query()" (input)="search($event)" />
    </dc-field>
    <p class="dc-hint" role="status">
      @if (results()?.length === 0) {
        <ng-container i18n>No hay coincidencias</ng-container>
      }
    </p>
    @if (error(); as message) {
      <p class="dc-alert" role="alert">{{ message }}</p>
    }
    @if (results()?.length) {
      <ul class="mt-1 flex flex-col gap-1">
        @for (principal of results(); track principal.id) {
          <li>
            <button type="button" class="dc-button dc-button-secondary w-full justify-start break-words text-left" data-testid="principal-option" (click)="select(principal)">
              {{ principal.displayName ?? principal.name }}
              @if (principal.type === 'group') {
                <span class="dc-badge" i18n>Grupo</span>
              } @else {
                <span class="dc-hint">{{ principal.name }}</span>
              }
            </button>
          </li>
        }
      </ul>
    }
  `,
})
export class PrincipalPicker {
  readonly picked = output<DirectoryPrincipal>();
  private readonly directory = inject(DirectoryApi);
  private readonly host = inject<ElementRef<HTMLElement>>(ElementRef);
  protected readonly query = signal('');
  protected readonly results = signal<readonly DirectoryPrincipal[] | null>(null);
  protected readonly error = signal<string | null>(null);
  private timer: ReturnType<typeof setTimeout> | undefined;
  private latest = 0;

  constructor() {
    inject(DestroyRef).onDestroy(() => clearTimeout(this.timer));
  }

  protected search(event: Event): void {
    const value = (event.target as HTMLInputElement).value;
    this.query.set(value);
    this.error.set(null);
    clearTimeout(this.timer);
    const request = ++this.latest;
    const q = value.trim();
    if (!q) {
      this.results.set(null);
      return;
    }
    this.timer = setTimeout(() => void this.run(q, request), SEARCH_DEBOUNCE_MS);
  }

  protected select(principal: DirectoryPrincipal): void {
    clearTimeout(this.timer);
    this.latest++;
    this.query.set('');
    this.results.set(null);
    // The pressed button goes away with the list: without this the focus falls to the body.
    this.host.nativeElement.querySelector('input')?.focus();
    this.picked.emit(principal);
  }

  private async run(q: string, request: number): Promise<void> {
    try {
      const results = await firstValueFrom(this.directory.search(q));
      if (request === this.latest) this.results.set(results);
    } catch (error) {
      if (request === this.latest) this.error.set(describeError(toApiError(error)).text);
    }
  }
}
