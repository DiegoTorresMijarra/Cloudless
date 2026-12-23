import { ChangeDetectionStrategy, Component, InjectionToken } from '@angular/core';

export const SPACE_DELETION_POLL = new InjectionToken<{ readonly ms: number; readonly attempts: number }>('SPACE_DELETION_POLL', {
  providedIn: 'root',
  factory: () => ({ ms: 5000, attempts: 72 }),
});

@Component({ selector: 'app-space-detail-page', changeDetection: ChangeDetectionStrategy.OnPush, template: '' })
export class SpaceDetailPage {}
