import { ChangeDetectionStrategy, Component, input } from '@angular/core';

@Component({ selector: 'app-reassign-spaces-panel', changeDetection: ChangeDetectionStrategy.OnPush, template: '' })
export class ReassignSpacesPanel {
  readonly userId = input.required<string>();
}
