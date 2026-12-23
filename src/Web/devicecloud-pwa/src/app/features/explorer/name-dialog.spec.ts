import { DIALOG_DATA, DialogRef } from '@angular/cdk/dialog';
import { TestBed } from '@angular/core/testing';
import { settle, submit, text, type } from '../form-testing';
import { NameDialog } from './name-dialog';

describe('name dialog (issue 0155)', () => {
  const close = vi.fn();
  const save = vi.fn();

  async function open(initial = '') {
    close.mockClear();
    save.mockReset();
    TestBed.configureTestingModule({
      providers: [
        { provide: DIALOG_DATA, useValue: { title: 'Renombrar', confirmLabel: 'Guardar', initial, save } },
        { provide: DialogRef, useValue: { close } },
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
});
