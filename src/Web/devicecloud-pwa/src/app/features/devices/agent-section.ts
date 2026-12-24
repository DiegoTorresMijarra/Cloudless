import { ChangeDetectionStrategy, Component, input } from '@angular/core';

@Component({
  selector: 'app-agent-section',
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: ``,
})
export class AgentSection {
  readonly deviceId = input.required<string>();
}
