import { Dialog, DialogRef, DIALOG_DATA } from '@angular/cdk/dialog';
import { ChangeDetectionStrategy, Component, Injectable, inject } from '@angular/core';

export interface OneTimeLinkData {
  readonly title: string;
  readonly label: string;
  readonly url: string;
  readonly expiresAt: string;
}

export interface ConfirmData {
  readonly title: string;
  readonly message: string;
  readonly confirmLabel: string;
}

@Component({
  selector: 'app-one-time-link-dialog',
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: ``,
})
export class OneTimeLinkDialog {
  protected readonly data = inject<OneTimeLinkData>(DIALOG_DATA);
  private readonly ref = inject(DialogRef);
  void = this.ref;
}

@Component({
  selector: 'app-confirm-dialog',
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: ``,
})
export class ConfirmDialog {
  protected readonly data = inject<ConfirmData>(DIALOG_DATA);
  private readonly ref = inject<DialogRef<boolean>>(DialogRef);
  void = this.ref;
}

@Injectable({ providedIn: 'root' })
export class AdminDialogs {
  private readonly dialog = inject(Dialog);

  async showOneTimeLink(_data: OneTimeLinkData): Promise<void> {
    void this.dialog;
  }

  async confirm(_data: ConfirmData): Promise<boolean> {
    return false;
  }
}
