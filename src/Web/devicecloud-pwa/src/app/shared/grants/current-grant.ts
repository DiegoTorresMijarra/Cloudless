import { ChangeDetectionStrategy, Component, computed, input } from '@angular/core';
import { untrustedText } from '../ui/untrusted-text';
import { GRANT_ACTION_GROUPS, GrantScope, sendableFolderIds } from './grant-scope';

/**
 * The grant in force after a `412` (consent and connection editor): what is granted today, marked with what saving the
 * chosen scope would remove, and the out of band approval when it differs from the chosen one.
 */
@Component({
  selector: 'dc-current-grant',
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: { class: 'dc-card block', role: 'region', 'aria-labelledby': 'current-grant-title' },
  template: `
    <h2 i18n class="text-base" id="current-grant-title" [attr.aria-level]="headingLevel()">Concesión vigente</h2>
    <ul class="mt-2 list-disc pl-5">
      @for (folder of folders(); track folder.id) {
        <li class="break-all" data-testid="current-grant-folder">
          @if (folder.path === null) {
            <span i18n>Ya no existe</span>
          } @else {
            {{ folder.path }}
          }
          @if (folder.removed) {
            <strong i18n>Se quitará</strong>
          }
        </li>
      }
    </ul>
    <ul class="mt-2 list-disc pl-5">
      @for (action of actions(); track action.label) {
        <li data-testid="current-grant-action">
          {{ action.label }}
          @if (action.removed) {
            <strong i18n>Se quitará</strong>
          }
        </li>
      }
    </ul>
    @if (grant().requireApproval) {
      <p i18n class="mt-2" data-testid="current-grant-approval">Las acciones destructivas exigen tu aprobación en Device Cloud.</p>
    } @else if (chosen().requireApproval) {
      <p i18n class="mt-2" data-testid="current-grant-approval">Hoy las acciones destructivas no exigen tu aprobación.</p>
    }
  `,
})
export class CurrentGrant {
  readonly grant = input.required<GrantScope>();
  readonly chosen = input.required<GrantScope>();
  readonly headingLevel = input(2);

  protected readonly folders = computed(() => {
    const kept = new Set(sendableFolderIds(this.chosen()));
    return this.grant().folders.map((folder) => ({
      id: folder.id,
      path: folder.path === null ? null : untrustedText(folder.path, 200),
      removed: !kept.has(folder.id),
    }));
  });

  protected readonly actions = computed(() =>
    GRANT_ACTION_GROUPS.filter((group) => group.actions.every((action) => this.grant().actions.includes(action))).map(
      (group) => ({
        label: group.label,
        removed: !group.actions.every((action) => this.chosen().actions.includes(action)),
      }),
    ),
  );
}
