import { ChangeDetectionStrategy, Component } from '@angular/core';
import { Observable } from 'rxjs';

export interface QuotaDialogData {
  readonly title: string;
  readonly hint: string;
  readonly quotaBytes: number | null;
  readonly save: (quotaBytes: number | null) => Observable<void>;
}

@Component({
  selector: 'app-quota-dialog',
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: ``,
})
export class QuotaDialog {}
