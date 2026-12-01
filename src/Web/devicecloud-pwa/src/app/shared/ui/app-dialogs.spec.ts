import { DIALOG_DATA, DialogRef } from '@angular/cdk/dialog';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { settle, text } from '../../features/form-testing';
import { ConfirmDialog, OneTimeLinkDialog } from './app-dialogs';

const link = {
  title: 'Usuario creado',
  label: 'Enlace de invitación',
  url: 'https://nas.local/invitation#secret-token',
  expiresAt: '2026-12-08T10:00:00Z',
};

describe('OneTimeLinkDialog', () => {
  let fixture: ComponentFixture<OneTimeLinkDialog>;
  let ref: { close: ReturnType<typeof vi.fn> };
  let writeText: ReturnType<typeof vi.fn>;

  beforeEach(async () => {
    ref = { close: vi.fn() };
    writeText = vi.fn(async () => undefined);
    Object.defineProperty(navigator, 'clipboard', { value: { writeText }, configurable: true });
    TestBed.configureTestingModule({
      providers: [
        { provide: DIALOG_DATA, useValue: link },
        { provide: DialogRef, useValue: ref },
      ],
    });
    fixture = TestBed.createComponent(OneTimeLinkDialog);
    await settle(fixture);
  });

  const root = () => fixture.nativeElement as HTMLElement;
  const button = (label: string) => Array.from(root().querySelectorAll('button')).find((b) => b.textContent?.trim() === label);

  it('shows the link in a labelled read only field, with the one-time notice and the expiry', () => {
    expect(text(fixture, 'h2')).toBe('Usuario creado');
    const input = root().querySelector<HTMLInputElement>('#one-time-link')!;
    expect(input.readOnly).toBe(true);
    expect(input.value).toBe(link.url);
    expect(root().querySelector('label[for="one-time-link"]')?.textContent?.trim()).toBe('Enlace de invitación');
    expect(text(fixture, '[data-testid="one-time-link-notice"]')).toContain('No se volverá a mostrar');
    expect(text(fixture, '[data-testid="one-time-link-expiry"]')).toContain('Caduca el');
  });

  it('copies the link and announces it', async () => {
    button('Copiar el enlace')!.click();
    await settle(fixture);
    expect(writeText).toHaveBeenCalledWith(link.url);
    expect(text(fixture, '[role="status"]')).toBe('Enlace copiado');
  });

  it('asks to copy it by hand when the clipboard fails', async () => {
    writeText.mockRejectedValueOnce(new Error('denied'));
    button('Copiar el enlace')!.click();
    await settle(fixture);
    expect(text(fixture, '[role="status"]')).toBe('No se ha podido copiar. Selecciona el texto y cópialo a mano.');
  });

  it('closes', () => {
    button('Cerrar')!.click();
    expect(ref.close).toHaveBeenCalled();
  });
});

describe('ConfirmDialog', () => {
  let fixture: ComponentFixture<ConfirmDialog>;
  let ref: { close: ReturnType<typeof vi.fn> };

  beforeEach(async () => {
    ref = { close: vi.fn() };
    TestBed.configureTestingModule({
      providers: [
        { provide: DIALOG_DATA, useValue: { title: 'Desactivar a Lucía', message: 'Se revocarán sus Dispositivos.', confirmLabel: 'Desactivar' } },
        { provide: DialogRef, useValue: ref },
      ],
    });
    fixture = TestBed.createComponent(ConfirmDialog);
    await settle(fixture);
  });

  const button = (label: string) =>
    Array.from((fixture.nativeElement as HTMLElement).querySelectorAll('button')).find((b) => b.textContent?.trim() === label)!;

  it('shows the question', () => {
    expect(text(fixture, 'h2')).toBe('Desactivar a Lucía');
    expect(text(fixture, 'p')).toBe('Se revocarán sus Dispositivos.');
  });

  it('closes with true on confirm and false on cancel', () => {
    button('Desactivar').click();
    expect(ref.close).toHaveBeenLastCalledWith(true);
    button('Cancelar').click();
    expect(ref.close).toHaveBeenLastCalledWith(false);
  });
});
