import { LiveAnnouncer } from '@angular/cdk/a11y';
import { HttpErrorResponse } from '@angular/common/http';
import { TestBed } from '@angular/core/testing';
import { NoticeService } from '../notice/notice.service';
import { ErrorNotifier } from './error-notifier';

describe('ErrorNotifier', () => {
  it('shows the catalog text of a 409 name_conflict and announces it to screen readers', () => {
    const announce = vi.fn().mockResolvedValue(undefined);
    TestBed.configureTestingModule({ providers: [{ provide: LiveAnnouncer, useValue: { announce } }] });

    TestBed.inject(ErrorNotifier).notify(new HttpErrorResponse({ status: 409, error: { code: 'name_conflict' } }));

    const expected = 'Ya existe un elemento con ese nombre';
    expect(TestBed.inject(NoticeService).message()).toBe(expected);
    expect(announce).toHaveBeenCalledWith(expected, 'assertive');
  });
});
