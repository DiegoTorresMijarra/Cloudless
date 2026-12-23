import { DIALOG_DATA, DialogRef } from '@angular/cdk/dialog';
import { TestBed } from '@angular/core/testing';
import { settle, submit, text, type } from '../form-testing';
import { NameDialog } from './name-dialog';

describe('name dialog (issue 0155)', () => {
  const close = vi.fn();
  const save = vi.fn();
  let ref: { close: typeof close; disableClose?: boolean };

  async function open(initial = '') {
    close.mockClear();
    save.mockReset();
    TestBed.configureTestingModule({
      providers: [
        { provide: DIALOG_DATA, useValue: { title: 'Renombrar', confirmLabel: 'Guardar', initial, save } },
        { provide: DialogRef, useValue: (ref = { close }) },
      ],
    });
    const fixture = TestBed.createComponent(NameDialog);
    fixture.autoDetectChanges();
    await settle(fixture);
    return fixture;
  }

  it('stays open with the error of the name and closes once it is accepted', async () => {
    const fixture = await open('a.txt');
    expect((fixture.nativeElement as HTMLElement).querySelector('input')?.value).toBe('a.txt');

    save.mockResolvedValueOnce('Ya existe un elemento con ese nombre');
    type(fixture, 'input', 'b.txt');
    submit(fixture);
    await settle(fixture);
    expect(save).toHaveBeenCalledWith('b.txt');
    expect(text(fixture, '[role="alert"]')).toBe('Ya existe un elemento con ese nombre');
    expect(close).not.toHaveBeenCalled();

    save.mockResolvedValueOnce(null);
    type(fixture, 'input', 'c.txt');
    submit(fixture);
    await settle(fixture);
    expect(close).toHaveBeenCalledWith(true);
  });

  it('asks for a name before sending anything', async () => {
    const fixture = await open();
    submit(fixture);
    await settle(fixture);
    expect(save).not.toHaveBeenCalled();
    expect(text(fixture, '[role="alert"]')).toBe('Escribe un nombre');
  });

  it('cannot be closed while it is being sent', async () => {
    const fixture = await open('a.txt');
    let answer!: (refusal: string | null) => void;
    save.mockReturnValueOnce(new Promise((resolve) => (answer = resolve)));
    submit(fixture);
    await settle(fixture);
    const cancel = [...(fixture.nativeElement as HTMLElement).querySelectorAll('button')].find((b) => b.textContent!.trim() === 'Cancelar')!;
    cancel.click();
    expect([ref.disableClose, cancel.getAttribute('aria-disabled'), close.mock.calls.length]).toEqual([true, 'true', 0]);
    answer('No');
    await settle(fixture);
    expect([ref.disableClose, cancel.getAttribute('aria-disabled')]).toEqual([false, 'false']);
  });
});
