import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { signal } from '@angular/core';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { ConnectivityService } from '../../../core/connectivity/connectivity.service';
import { Setting } from '../../../shared/api/settings-api';
import { AppDialogs } from '../../../shared/ui/app-dialogs';
import { settle, text } from '../../form-testing';
import { SettingsPage } from './settings-page';

const MiB = 1024 * 1024;

const setting = (key: string, kind: Setting['kind'], value: unknown, extra: Partial<Setting> = {}): Setting => ({
  key,
  module: key.split(':')[0],
  kind,
  value,
  defaultValue: value,
  source: 'Default',
  configuredValue: null,
  envDiffers: false,
  invalid: false,
  updatedAt: null,
  updatedBy: null,
  version: 1,
  schema: { min: null, max: null, nullable: false, fields: null },
  ...extra,
});

const trashDays = (extra: Partial<Setting> = {}) =>
  setting('Storage:DefaultTrashDays', 'Integer', 30, {
    source: 'Environment',
    configuredValue: 30,
    schema: { min: 1, max: 3650, nullable: false, fields: null },
    ...extra,
  });
const edited = (value: number, version: number) =>
  trashDays({ value, version, source: 'Edited', envDiffers: true, updatedAt: '2026-12-23T10:00:00Z', updatedBy: { id: 'u1', userName: 'jefa' } });
const patchBytes = () =>
  setting('Ingest:MaxPatchBytes', 'Bytes', 64 * MiB, { schema: { min: MiB, max: 512 * MiB, nullable: false, fields: null } });
const versioning = () =>
  setting('Storage:DefaultVersioning', 'Composite', { Enabled: true, MaxVersions: 10, MaxAgeDays: null }, {
    schema: {
      min: null,
      max: null,
      nullable: false,
      fields: [
        { name: 'Enabled', kind: 'Boolean', min: null, max: null, nullable: false },
        { name: 'MaxVersions', kind: 'Integer', min: 1, max: 1000, nullable: true },
        { name: 'MaxAgeDays', kind: 'Integer', min: 1, max: 3650, nullable: true },
      ],
    },
  });

describe('SettingsPage (/admin/settings, issue 0167)', () => {
  let backend: HttpTestingController;
  let fixture: ComponentFixture<SettingsPage>;
  const online = signal(true);
  const confirm = vi.fn(async () => true);

  beforeEach(() => {
    online.set(true);
    confirm.mockClear();
    TestBed.configureTestingModule({
      providers: [
        provideRouter([]),
        provideHttpClient(),
        provideHttpClientTesting(),
        { provide: ConnectivityService, useValue: { online } },
        { provide: AppDialogs, useValue: { confirm } },
      ],
    });
    backend = TestBed.inject(HttpTestingController);
  });

  afterEach(() => backend.verify());

  const root = () => fixture.nativeElement as HTMLElement;
  const row = (key: string) => root().querySelector<HTMLElement>(`[data-testid="setting-row"][data-key="${key}"]`)!;
  const part = (key: string, testid: string) => text(fixture, `[data-key="${key}"] [data-testid="${testid}"]`);
  const button = (key: string, label: string) =>
    Array.from(row(key)?.querySelectorAll('button') ?? []).find((b) => b.textContent?.trim() === label)!;
  const field = (key: string, label: string): HTMLInputElement & HTMLSelectElement => {
    const found = Array.from(row(key).querySelectorAll('label')).find((l) => l.textContent?.trim() === label);
    if (!found) throw new Error(`No field ${label}`);
    return root().querySelector(`#${found.htmlFor}`)!;
  };
  const write = (input: HTMLInputElement, value: string) => {
    input.value = value;
    input.dispatchEvent(new Event('input'));
  };
  const choose = (select: HTMLSelectElement, value: string) => {
    select.value = value;
    select.dispatchEvent(new Event('change'));
  };
  const list = () => backend.expectOne({ method: 'GET', url: '/api/admin/settings' });
  const problem = (status: number, code: string, extra: object = {}) => [{ code, ...extra }, { status, statusText: 'x' }] as const;

  async function open(...settings: Setting[]) {
    fixture = TestBed.createComponent(SettingsPage);
    fixture.detectChanges();
    list().flush(settings);
    await settle(fixture);
  }

  async function click(key: string, label: string) {
    button(key, label).click();
    await settle(fixture);
  }

  const trash = 'Storage:DefaultTrashDays';

  it('groups by module and shows name, description, value, default and origin', async () => {
    await open(trashDays(), patchBytes());
    expect(Array.from(root().querySelectorAll('h2')).map((h) => h.textContent?.trim())).toEqual(['Almacenamiento', 'Subidas']);
    expect(row(trash).querySelector('h3')?.textContent?.trim()).toBe('Días de papelera');
    expect(row(trash).textContent).toContain('papelera');
    expect(part(trash, 'setting-value')).toBe('30');
    expect(part(trash, 'setting-default')).toContain('30');
    expect(part(trash, 'setting-origin')).toContain('Valor del entorno');
    expect(part('Ingest:MaxPatchBytes', 'setting-value')).toBe('64 MB');
    expect(part('Ingest:MaxPatchBytes', 'setting-origin')).toContain('Valor por defecto');
    expect(row(trash).querySelector('[data-testid="setting-env-warning"]')).toBeNull();
  });

  it('says who edited it and when, and warns when the configuration differs or the stored value is invalid', async () => {
    await open(edited(14, 2), { ...patchBytes(), invalid: true });
    expect(part(trash, 'setting-origin')).toMatch(/editado por jefa el 23 dic 2026/i);
    expect(part(trash, 'setting-env-warning')).toContain('La configuración del servidor dice 30');
    expect(part('Ingest:MaxPatchBytes', 'setting-invalid')).toContain('no es válido');
  });

  it('shows a key it does not know with the key as name', async () => {
    await open(setting('Storage:Nueva', 'Integer', 5));
    expect(row('Storage:Nueva').querySelector('h3')?.textContent?.trim()).toBe('Storage:Nueva');
  });

  it('saves a new value with If-Match and shows the new origin (Gherkin: edit and see the origin)', async () => {
    await open(trashDays({ version: 4 }));
    await click(trash, 'Editar');
    expect(document.activeElement).toBe(field(trash, 'Días de papelera'));
    write(field(trash, 'Días de papelera'), '14');
    await click(trash, 'Guardar');
    const put = backend.expectOne({ method: 'PUT', url: '/api/admin/settings/Storage%3ADefaultTrashDays' });
    expect(put.request.body).toEqual({ value: 14 });
    expect(put.request.headers.get('If-Match')).toBe('"4"');
    put.flush({ version: 5 });
    await settle(fixture);
    list().flush([edited(14, 5)]);
    await settle(fixture);
    expect(part(trash, 'setting-value')).toBe('14');
    expect(part(trash, 'setting-origin')).toContain('editado por jefa');
    expect(root().querySelector('[role="status"]')?.textContent).toContain('guardado');
    expect(document.activeElement).toBe(button(trash, 'Editar'));
  });

  it('edits bytes with a unit and checks the range of the schema before sending', async () => {
    await open(patchBytes());
    const key = 'Ingest:MaxPatchBytes';
    await click(key, 'Editar');
    choose(field(key, 'Unidad'), 'GB');
    write(field(key, 'Tamaño de trozo'), '20');
    await click(key, 'Guardar');
    backend.expectNone({ method: 'PUT' });
    expect(part(key, 'setting-error')).toContain('entre 1 MB y 512 MB');
    expect(field(key, 'Tamaño de trozo').getAttribute('aria-invalid')).toBe('true');
    choose(field(key, 'Unidad'), 'MB');
    await click(key, 'Guardar');
    const put = backend.expectOne({ method: 'PUT' });
    expect(put.request.body).toEqual({ value: 20 * MiB });
    put.flush({ version: 2 });
    await settle(fixture);
    list().flush([patchBytes()]);
    await settle(fixture);
  });

  it('edits each field of a composite value, with «Sin límite» for the nullable ones', async () => {
    await open(versioning());
    const key = 'Storage:DefaultVersioning';
    expect(part(key, 'setting-value')).toContain('Máximo de Versiones: 10');
    await click(key, 'Editar');
    const enabled = field(key, 'Conservar Versiones');
    expect(enabled.getAttribute('role')).toBe('switch');
    enabled.click();
    const unlimited = row(key).querySelectorAll<HTMLInputElement>('input[data-testid="setting-none"]');
    expect(unlimited).toHaveLength(2);
    unlimited[0].click();
    unlimited[1].click();
    await settle(fixture);
    write(field(key, 'Antigüedad máxima en días'), '90');
    await click(key, 'Guardar');
    const put = backend.expectOne({ method: 'PUT' });
    expect(put.request.body).toEqual({ value: { Enabled: false, MaxVersions: null, MaxAgeDays: 90 } });
    put.flush({ version: 2 });
    await settle(fixture);
    list().flush([versioning()]);
    await settle(fixture);
  });

  it('names the broken rule next to the field and changes nothing (Gherkin: rule between settings)', async () => {
    await open(patchBytes());
    const key = 'Ingest:MaxPatchBytes';
    await click(key, 'Editar');
    write(field(key, 'Tamaño de trozo'), '128');
    await click(key, 'Guardar');
    backend.expectOne({ method: 'PUT' }).flush(
      ...problem(400, 'invalid_setting_value', {
        errors: [
          { rule: 'MaxPatchBytes ≤ MaxFileBytes', message: 'del servidor' },
          { rule: 'otra', message: 'Regla nueva del servidor.' },
        ],
      }),
    );
    await settle(fixture);
    expect(part(key, 'setting-error')).toContain('El tamaño de trozo no puede superar el tamaño máximo de fichero');
    expect(part(key, 'setting-error')).toContain('Regla nueva del servidor.');
    expect(field(key, 'Tamaño de trozo').value).toBe('128');
    expect(part(key, 'setting-value')).toBe('64 MB');
    expect(document.activeElement).not.toBe(document.body);
  });

  it('reloads value and version on 412 without losing what was typed (Gherkin: another superadmin)', async () => {
    await open(trashDays());
    await click(trash, 'Editar');
    write(field(trash, 'Días de papelera'), '14');
    await click(trash, 'Guardar');
    backend.expectOne({ method: 'PUT' }).flush(...problem(412, 'setting_version_mismatch', { current: 7 }));
    await settle(fixture);
    list().flush([edited(7, 2)]);
    await settle(fixture);
    expect(part(trash, 'setting-error')).toContain('Otra persona lo cambió; revisa los datos');
    expect(part(trash, 'setting-error')).toContain('Valor actual: 7');
    expect(field(trash, 'Días de papelera').value).toBe('14');
    await click(trash, 'Guardar');
    const retry = backend.expectOne({ method: 'PUT' });
    expect(retry.request.headers.get('If-Match')).toBe('"2"');
    retry.flush({ version: 3 });
    await settle(fixture);
    list().flush([edited(14, 3)]);
    await settle(fixture);
  });

  it('returns to the value of the environment after confirming it (Gherkin: reset)', async () => {
    await open(edited(14, 3));
    await click(trash, 'Volver al valor del entorno');
    expect(confirm).toHaveBeenCalledWith(expect.objectContaining({ message: expect.stringContaining('30') }));
    const reset = backend.expectOne({ method: 'POST', url: '/api/admin/settings/Storage%3ADefaultTrashDays/reset' });
    expect(reset.request.headers.get('If-Match')).toBe('"3"');
    reset.flush({ version: 4, value: 30, source: 'Environment' });
    await settle(fixture);
    list().flush([trashDays({ version: 4 })]);
    await settle(fixture);
    expect(part(trash, 'setting-value')).toBe('30');
    expect(part(trash, 'setting-origin')).toContain('Valor del entorno');
    expect(document.activeElement).toBe(button(trash, 'Editar'));
  });

  it('offers the default when the configuration has no value', async () => {
    await open(setting('Ingest:MaxOpenUploadsPerUser', 'Integer', 9, { source: 'Edited', defaultValue: 8 }));
    expect(button('Ingest:MaxOpenUploadsPerUser', 'Volver al valor por defecto')).toBeDefined();
  });

  it('reports a failed load and retries', async () => {
    fixture = TestBed.createComponent(SettingsPage);
    fixture.detectChanges();
    list().flush(...problem(403, 'superadmin_required'));
    await settle(fixture);
    expect(root().textContent).toContain('Solo un superadmin');
    Array.from(root().querySelectorAll('button')).find((b) => b.textContent?.trim() === 'Reintentar')!.click();
    list().flush([trashDays()]);
    await settle(fixture);
    expect(row(trash)).not.toBeNull();
  });

  it('disables the changes without a connection', async () => {
    await open(edited(14, 2));
    await click(trash, 'Editar');
    online.set(false);
    await settle(fixture);
    expect(button(trash, 'Guardar').disabled).toBe(true);
  });
});
