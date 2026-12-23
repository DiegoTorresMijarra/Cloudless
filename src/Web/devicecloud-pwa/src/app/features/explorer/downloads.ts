import { DOCUMENT } from '@angular/common';
import { Injectable, inject } from '@angular/core';
import { firstValueFrom } from 'rxjs';
import { ApiError, toApiError } from '../../core/http/api-error';
import { ErrorNotifier } from '../../core/http/error-notifier';
import { ContentApi } from '../../shared/api/content-api';
import { AppDialogs } from '../../shared/ui/app-dialogs';
import { formatBytes } from '../../shared/ui/format';
import { MessageData, MessageDialog } from './message-dialog';

/**
 * Downloads of files and folders through single-use tickets (pwa.md section 7): a new one right before each
 * navigation, never kept.
 */
@Injectable({ providedIn: 'root' })
export class Downloads {
  private readonly api = inject(ContentApi);
  private readonly errors = inject(ErrorNotifier);
  private readonly dialogs = inject(AppDialogs);
  private readonly document = inject(DOCUMENT);

  async file(nodeId: string, versionId?: string): Promise<void> {
    void versionId;
    try {
      this.follow((await firstValueFrom(this.api.ticket(nodeId, 'attachment'))).url);
    } catch (error) {
      this.errors.notify(error);
    }
  }

  async zip(nodeId: string): Promise<void> {
    try {
      this.follow((await firstValueFrom(this.api.zipTicket(nodeId))).url);
    } catch (error) {
      const message = zipLimitMessage(toApiError(error));
      if (message === null) this.errors.notify(error);
      else {
        const data: MessageData = { title: $localize`No se puede descargar como ZIP`, message };
        void this.dialogs.open(MessageDialog, { data, labelledBy: 'message-title' });
      }
    }
  }

  private follow(url: string): void {
    const link = this.document.createElement('a');
    link.href = url;
    link.download = '';
    link.hidden = true;
    this.document.body.append(link);
    link.click();
    link.remove();
  }
}

function zipLimitMessage(error: ApiError): string | null {
  if (error.code === 'zip_scan_limit_exceeded') {
    return $localize`La carpeta es demasiado grande para revisarla; usa el export a disco.`;
  }
  const { fileCount, totalBytes, maxFiles, maxBytes } = error.limits ?? {};
  if (error.code !== 'zip_too_large' || fileCount === undefined || totalBytes === undefined || maxFiles === undefined || maxBytes === undefined) {
    return null;
  }
  return $localize`La carpeta tiene al menos ${fileCount}:files: ficheros y ${formatBytes(totalBytes)}:size:; el máximo para descargar en ZIP es ${maxFiles}:maxFiles: ficheros y ${formatBytes(maxBytes)}:maxSize:. Para copias grandes, usa el export a disco.`;
}
