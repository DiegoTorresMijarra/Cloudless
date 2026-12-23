import { ChangeDetectionStrategy, Component, inject } from '@angular/core';
import { NoticeService } from '../../core/notice/notice.service';

/**
 * Where the notice of `NoticeService` is shown; once per frame. The service announces it with `LiveAnnouncer`, so the
 * region itself is not live (it would be read twice).
 */
@Component({
  selector: 'dc-notice',
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: { class: 'block' },
  template: `
    <div role="status" aria-live="off">
      @if (notice(); as notice) {
        <div class="dc-status mt-4 flex items-center justify-between gap-4">
          <p>{{ notice }}</p>
          <button type="button" class="min-h-11 min-w-11" i18n-aria-label aria-label="Cerrar aviso" (click)="dismiss()">×</button>
        </div>
      }
    </div>
  `,
})
export class Notice {
  private readonly notices = inject(NoticeService);
  protected readonly notice = this.notices.message;

  protected dismiss(): void {
    this.notices.dismiss();
  }
}
