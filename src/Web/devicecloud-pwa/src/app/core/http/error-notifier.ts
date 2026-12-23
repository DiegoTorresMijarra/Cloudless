import { inject, Injectable } from '@angular/core';
import { NoticeService } from '../notice/notice.service';
import { toApiError } from './api-error';
import { describeError, UserMessage } from './error-messages';

/** Shows the catalog text of a failed operation in the notice region and announces it (pwa.md sections 6 and 10.2). */
@Injectable({ providedIn: 'root' })
export class ErrorNotifier {
  private readonly notices = inject(NoticeService);

  notify(error: unknown): UserMessage {
    const message = describeError(toApiError(error));
    this.notices.show(message.text, 'assertive');
    return message;
  }
}
