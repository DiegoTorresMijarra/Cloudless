import { DIALOG_DATA, DialogRef } from '@angular/cdk/dialog';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { settle, type } from '../../form-testing';
import { DeleteSpaceDialog } from './delete-space-dialog';
import { space } from './space-testing';

describe('DeleteSpaceDialog', () => {
  let fixture: ComponentFixture<DeleteSpaceDialog>;
  let backend: HttpTestingController;
  const close = vi.fn();
  let ref: { close: typeof close; disableClose?: boolean };

  beforeEach(async () => {
    close.mockClear();
    TestBed.configureTestingModule({
      providers: [
        provideHttpClient(),
        provideHttpClientTesting(),
        { provide: DIALOG_DATA, useValue: space({ name: 'Pruebas' }) },
        { provide: DialogRef, useValue: (ref = { close }) },
      ],
    });
    backend = TestBed.inject(HttpTestingController);
    fixture = TestBed.createComponent(DeleteSpaceDialog);
    await settle(fixture);
  });

  afterEach(() => backend.verify());

  const confirm = () =>
    Array.from((fixture.nativeElement as HTMLElement).querySelectorAll('button')).find((b) => b.textContent?.trim() === 'Eliminar')!;

  it('enables «Eliminar» only with the exact name', async () => {
    for (const wrong of ['', 'Prueba', 'pruebas', 'Pruebas ']) {
      type(fixture, '#delete-space-name', wrong);
      await settle(fixture);
      expect(confirm().disabled, `«${wrong}»`).toBe(true);
    }
    type(fixture, '#delete-space-name', 'Pruebas');
    await settle(fixture);
    expect(confirm().disabled).toBe(false);
    confirm().click();
    const request = backend.expectOne('/api/spaces/sp1');
    expect(request.request.method).toBe('DELETE');
    expect(request.request.body).toEqual({ confirmName: 'Pruebas' });
    request.flush(null, { status: 202, statusText: 'Accepted' });
    await settle(fixture);
    expect(close).toHaveBeenCalledWith(true);
  });

  it('shows the message of the refusal inside the dialog', async () => {
    type(fixture, '#delete-space-name', 'Pruebas');
    await settle(fixture);
    confirm().click();
    backend.expectOne('/api/spaces/sp1').flush({ code: 'personal_space_in_use' }, { status: 409, statusText: 'x' });
    await settle(fixture);
    expect((fixture.nativeElement as HTMLElement).querySelector('[role="alert"]')?.textContent).toContain(
      'No se puede eliminar el Espacio personal de una cuenta activa',
    );
    expect(close).not.toHaveBeenCalled();
  });

  it('cannot be closed while it is being sent', async () => {
    type(fixture, '#delete-space-name', 'Pruebas');
    await settle(fixture);
    confirm().click();
    const request = backend.expectOne('/api/spaces/sp1');
    await settle(fixture);
    const cancel = [...(fixture.nativeElement as HTMLElement).querySelectorAll('button')].find((b) => b.textContent!.trim() === 'Cancelar')!;
    cancel.click();
    expect([ref.disableClose, close.mock.calls.length]).toEqual([true, 0]);
    request.flush({ code: 'personal_space_in_use' }, { status: 409, statusText: 'x' });
    await settle(fixture);
    expect(ref.disableClose).toBe(false);
  });
});
