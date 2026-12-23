import { DIALOG_DATA, DialogRef } from '@angular/cdk/dialog';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { settle, text } from '../../form-testing';
import { CancelRunDialog } from './cancel-run-dialog';
import { reservation } from './quota-testing';

describe('CancelRunDialog', () => {
  const close = vi.fn();

  async function open() {
    close.mockReset();
    TestBed.configureTestingModule({
      providers: [provideRouter([{ path: '**', children: [] }]), { provide: DIALOG_DATA, useValue: reservation() }, { provide: DialogRef, useValue: { close } }],
    });
    const fixture = TestBed.createComponent(CancelRunDialog);
    await settle(fixture);
    return fixture;
  }

  it('reminds that the agent can open another Run and links to the quota and to revoking the Device', async () => {
    const fixture = await open();
    expect(text(fixture, '#cancel-run-message')).toContain('El agente puede abrir otra Ejecución y volver a reservar');
    const links = Array.from((fixture.nativeElement as HTMLElement).querySelectorAll('a')).map((a) => [a.textContent?.trim(), a.getAttribute('href')]);
    expect(links).toEqual([
      ['Ajustar la cuota del Espacio', '/admin/spaces/sp1'],
      ['Revocar el Dispositivo', '/admin/users/u1/devices'],
    ]);
  });

  it('closes without cancelling when a link is followed, and answers true only on confirmation', async () => {
    const fixture = await open();
    const host = fixture.nativeElement as HTMLElement;
    host.querySelector('a')?.click();
    expect(close).toHaveBeenLastCalledWith(false);
    Array.from(host.querySelectorAll('button')).find((b) => b.textContent?.trim() === 'Cancelar Ejecución')?.click();
    expect(close).toHaveBeenLastCalledWith(true);
  });
});
