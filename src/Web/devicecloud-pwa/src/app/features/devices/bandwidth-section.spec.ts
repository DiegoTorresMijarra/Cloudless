import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, TestRequest, provideHttpClientTesting } from '@angular/common/http/testing';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { settle, submit, text, type } from '../form-testing';
import { BandwidthSection } from './bandwidth-section';

const URL = '/api/backup/devices/d1/settings';

describe('BandwidthSection (issue 0211)', () => {
  let backend: HttpTestingController;
  let fixture: ComponentFixture<BandwidthSection>;

  beforeEach(() => {
    TestBed.configureTestingModule({ providers: [provideHttpClient(), provideHttpClientTesting()] });
    backend = TestBed.inject(HttpTestingController);
  });

  afterEach(() => backend.verify());

  const root = () => fixture.nativeElement as HTMLElement;
  const section = () => text(fixture, '[data-testid=bandwidth-section]') ?? '';
  const current = () => text(fixture, '[data-testid=bandwidth-current]') ?? '';
  const select = () => root().querySelector<HTMLSelectElement>('select')!;
  const other = () => root().querySelector<HTMLInputElement>('#bandwidth-other');
  const button = (name: string) => [...root().querySelectorAll('button')].find((b) => b.textContent!.trim() === name);
  const expectRequest = (method: string): TestRequest => backend.expectOne((r) => r.method === method && r.url === URL);

  async function open(limit: number | null, editable = true, version = 4): Promise<void> {
    fixture = TestBed.createComponent(BandwidthSection);
    fixture.componentRef.setInput('deviceId', 'd1');
    fixture.componentRef.setInput('editable', editable);
    await settle(fixture);
    expectRequest('GET').flush({ uploadBandwidthLimitBytesPerSecond: limit, version });
    await settle(fixture);
  }

  async function choose(value: string): Promise<void> {
    select().value = value;
    select().dispatchEvent(new Event('change'));
    await settle(fixture);
  }

  async function save(): Promise<void> {
    submit(fixture);
    await settle(fixture);
  }

  /** Accepts the PUT and answers the read that follows it. */
  async function accept(limit: number | null, version: number): Promise<TestRequest> {
    const put = expectRequest('PUT');
    put.flush(null, { status: 204, statusText: 'No Content' });
    await settle(fixture);
    expectRequest('GET').flush({ uploadBandwidthLimitBytesPerSecond: limit, version });
    await settle(fixture);
    return put;
  }

  async function reject(status: number, code: string): Promise<void> {
    expectRequest('PUT').flush({ code }, { status, statusText: 'Error' });
    await settle(fixture);
  }

  it('offers the presets and explains who applies the limit', async () => {
    await open(null);
    expect([...select().options].map((o) => o.textContent!.trim())).toEqual(
      ['Sin límite', '1 Mbit/s', '2 Mbit/s', '5 Mbit/s', '10 Mbit/s', '20 Mbit/s', '50 Mbit/s', 'Otro'],
    );
    expect(current()).toContain('Sin límite');
    expect(section()).toContain('El límite lo aplica solo el agente, para no saturar la conexión de casa.');
    expect(section()).toContain('El agente lo aplica en su siguiente consulta (unos minutos).');
  });

  it('sends 10 Mbit/s as 1250000 bytes per second with If-Match and shows it', async () => {
    await open(null);
    await choose('10');
    await save();
    const put = await accept(1250000, 5);
    expect(put.request.body).toEqual({ uploadBandwidthLimitBytesPerSecond: 1250000 });
    expect(put.request.headers.get('If-Match')).toBe('"4"');
    expect(current()).toContain('10 Mbit/s');
  });

  it('sends an own value and then no limit, each with the version last read', async () => {
    await open(1250000);
    expect(select().value).toBe('10');
    await choose('other');
    type(fixture, '#bandwidth-other', '3');
    await save();
    expect((await accept(375000, 5)).request.body).toEqual({ uploadBandwidthLimitBytesPerSecond: 375000 });
    expect(current()).toContain('3 Mbit/s');
    await choose('none');
    await save();
    const put = await accept(null, 6);
    expect(put.request.body).toEqual({ uploadBandwidthLimitBytesPerSecond: null });
    expect(put.request.headers.get('If-Match')).toBe('"5"');
    expect(current()).toContain('Sin límite');
  });

  it('shows a value that is not a preset in «Otro»', async () => {
    await open(65536);
    expect(select().value).toBe('other');
    expect(other()!.value).toBe('0,524288');
    expect(current()).toContain('0,524288 Mbit/s');
  });

  it.each([
    ['0,1', 'El mínimo es 0,524288 Mbit/s'],
    ['9000', 'El máximo es 8589,934592 Mbit/s'],
    ['mucho', 'Escribe un número de Mbit/s'],
  ])('sends nothing with %s and says why', async (typed, message) => {
    await open(null);
    await choose('other');
    type(fixture, '#bandwidth-other', typed);
    await save();
    expect(text(fixture, '[data-testid=bandwidth-invalid]')).toContain(message);
    expect(other()!.getAttribute('aria-invalid')).toBe('true');
  });

  it('keeps what was chosen after a 412 and saves it over the reloaded version only when asked', async () => {
    await open(null);
    await choose('other');
    type(fixture, '#bandwidth-other', '3');
    await save();
    await reject(412, 'revision_mismatch');
    expect(section()).toContain('Alguien lo cambió: recarga');
    expect(other()!.value).toBe('3');
    button('Recargar')!.click();
    await settle(fixture);
    expectRequest('GET').flush({ uploadBandwidthLimitBytesPerSecond: 2500000, version: 9 });
    await settle(fixture);
    expect(current()).toContain('20 Mbit/s');
    expect(other()!.value).toBe('3');
    expect(section()).toContain('tu elección sigue en el formulario');
    await save();
    expect((await accept(375000, 10)).request.headers.get('If-Match')).toBe('"9"');
  });

  it.each([
    [409, 'device_not_active', 'El Dispositivo ya no está activo'],
    [403, 'device_settings_not_manageable', 'Solo el propietario puede cambiar los ajustes'],
    [400, 'invalid_bandwidth_limit', 'fuera del rango admitido'],
  ])('shows the message of %s %s', async (status, code, message) => {
    await open(null);
    await choose('10');
    await save();
    await reject(status, code);
    expect(text(fixture, '[role=alert]')).toContain(message);
  });

  it('only shows the value to who cannot change it', async () => {
    await open(1250000, false);
    expect(current()).toContain('10 Mbit/s');
    expect(select()).toBeNull();
    expect(button('Guardar límite')).toBeUndefined();
    expect(section()).toContain('Solo el propietario puede cambiarlo');
  });
});
