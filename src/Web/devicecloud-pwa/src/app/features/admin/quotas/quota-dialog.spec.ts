import { DIALOG_DATA, DialogRef } from '@angular/cdk/dialog';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { HttpErrorResponse } from '@angular/common/http';
import { of, throwError } from 'rxjs';
import { settle, submit, text, type } from '../../form-testing';
import { QuotaDialog, QuotaDialogData } from './quota-dialog';

describe('QuotaDialog', () => {
  let fixture: ComponentFixture<QuotaDialog>;
  const close = vi.fn();
  const save = vi.fn<QuotaDialogData['save']>();

  async function open(quotaBytes: number | null = null) {
    close.mockReset();
    save.mockReset().mockReturnValue(of(undefined));
    TestBed.configureTestingModule({
      providers: [
        { provide: DIALOG_DATA, useValue: { title: 'Cuota de pablo', hint: 'Sin cuota no hay límite.', quotaBytes, save } satisfies QuotaDialogData },
        { provide: DialogRef, useValue: { close } },
      ],
    });
    fixture = TestBed.createComponent(QuotaDialog);
    await settle(fixture);
  }

  const send = async () => {
    submit(fixture);
    await settle(fixture);
  };

  it('saves 20 GB as bytes of 1024 and closes', async () => {
    await open();
    type(fixture, '#edit-quota', '20');
    await send();
    expect(save).toHaveBeenCalledWith(21_474_836_480);
    expect(close).toHaveBeenCalledWith(true);
  });

  it('gives back the exact bytes of an untouched quota', async () => {
    await open(1_234_567_890);
    await send();
    expect(save).toHaveBeenCalledWith(1_234_567_890);
  });

  it('refuses -1 without sending it', async () => {
    await open();
    type(fixture, '#edit-quota', '-1');
    await send();
    expect(text(fixture, '[role="alert"]')).toContain('La cuota no es válida');
    expect(save).not.toHaveBeenCalled();
    expect(close).not.toHaveBeenCalled();
  });

  it('shows invalid_quota of the server and stays open', async () => {
    await open();
    save.mockReturnValue(throwError(() => new HttpErrorResponse({ status: 400, error: { code: 'invalid_quota' } })));
    type(fixture, '#edit-quota', '20');
    await send();
    expect(text(fixture, '[role="alert"]')).toContain('La cuota no es válida');
    expect(close).not.toHaveBeenCalled();
  });
});
