import { DIALOG_DATA, DialogRef } from '@angular/cdk/dialog';
import { TestBed } from '@angular/core/testing';
import { ConflictData, ConflictDialog } from './conflict-dialog';

describe('ConflictDialog (issue 0159)', () => {
  let closed: number;

  async function render(conflicts: ConflictData['conflicts'], all: ConflictData['choice']['all'] = null) {
    closed = 0;
    const data: ConflictData = { conflicts, decisions: new Map(), choice: { all } };
    TestBed.configureTestingModule({
      providers: [
        { provide: DIALOG_DATA, useValue: data },
        { provide: DialogRef, useValue: { close: () => closed++ } },
      ],
    });
    const fixture = TestBed.createComponent(ConflictDialog);
    await fixture.whenStable();
    const host = fixture.nativeElement as HTMLElement;
    const options = () => [...host.querySelectorAll('label')].filter((l) => l.querySelector('input[type="radio"]')).map((l) => l.textContent!.trim());
    const choose = (label: string) => ([...host.querySelectorAll('label')].find((l) => l.textContent!.trim() === label)!.querySelector('input') as HTMLInputElement).click();
    const press = async (label: string) => {
      const button = [...host.querySelectorAll('button')].find((b) => b.textContent?.trim() === label)!;
      button.click();
      await fixture.whenStable();
    };
    return { data, host, options, choose, press };
  }

  it('asks one conflict at a time with "Nueva Versión" chosen', async () => {
    const d = await render([{ path: 'a.pdf', status: 'file' }, { path: 'notas', status: 'folder' }]);

    expect(d.host.textContent).toContain('a.pdf');
    expect(d.options()).toEqual(['Nueva Versión', 'Mantener ambos', 'Omitir']);
    expect((d.host.querySelector('input[type="radio"]') as HTMLInputElement).checked).toBe(true);
    await d.press('Continuar');

    expect(d.host.textContent).toContain('notas');
    expect(d.options()).toEqual(['Mantener ambos', 'Omitir']);
    expect(closed).toBe(0);
    await d.press('Continuar');
    expect([...d.data.decisions]).toEqual([[0, 'addVersion'], [1, 'keepBoth']]);
    expect(closed).toBe(1);
  });

  it('"Aplicar a todos" settles the rest, and keeps asking only where it is not admitted', async () => {
    const d = await render([{ path: 'a', status: 'file' }, { path: 'x', status: 'exists_hidden' }, { path: 'b', status: 'file' }]);
    const all = d.host.querySelector<HTMLInputElement>('input[type="checkbox"]');
    expect(all).not.toBeNull();
    all!.click();

    await d.press('Continuar');

    expect(d.host.textContent).toContain('x');
    expect(d.options()).toEqual(['Mantener ambos', 'Omitir']);
    d.choose('Omitir');
    await d.press('Continuar');
    expect([...d.data.decisions].sort()).toEqual([[0, 'addVersion'], [1, 'skip'], [2, 'addVersion']]);
    expect(d.data.choice.all).toBe('addVersion');
    expect(closed).toBe(1);
  });

  it('explains a blocked path and offers only "Omitir"', async () => {
    const d = await render([{ path: 'notas/a.txt', status: 'blocked' }]);

    expect(d.options()).toEqual(['Omitir']);
    expect(d.host.textContent).toContain('una carpeta de la ruta es un fichero');
  });

  it('cancelling leaves the rest undecided', async () => {
    const d = await render([{ path: 'a', status: 'file' }, { path: 'b', status: 'file' }]);
    expect(d.options()).toHaveLength(3);
    await d.press('Continuar');
    await d.press('Cancelar');

    expect([...d.data.decisions]).toEqual([[0, 'addVersion']]);
    expect(closed).toBe(1);
  });
});
