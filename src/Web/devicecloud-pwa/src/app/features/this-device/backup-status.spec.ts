import { HttpErrorResponse } from '@angular/common/http';
import { of, throwError } from 'rxjs';
import { JobStatus, MissingPermission, RunProgressEvent } from '../../shared/native/bridge';
import { formatDateTime } from '../../shared/ui/format';
import { settle } from '../form-testing';
import { ThisDevicePage } from './this-device-page';
import { Fakes, bridgeFailure, button, click, content, device, fakes, host, link, linkedPhone, render } from './this-device-testing';

const HOUR = 3600_000;
const ago = (hours: number) => new Date(Date.now() - hours * HOUR).toISOString();

function job(over: Partial<JobStatus> = {}): JobStatus {
  return { jobId: 'j1', name: 'Fotos', enabled: true, sources: [], ...over };
}

function linked(jobs: JobStatus[], over: Parameters<typeof linkedPhone>[0] = {}): Fakes {
  return fakes(linkedPhone({ jobs, battery: { optimizationExempt: false, powerSaveOrIdle: false }, ...over }), [device('d1', 'Pixel de Lucía')]);
}

const serverRun = (state: string, finishedAt: string) => ({ id: 'r', state, startedAt: finishedAt, finishedAt, endReason: null });
const progress = (over: Partial<RunProgressEvent> = {}): RunProgressEvent => ({ jobId: 'j1', phase: 'uploading', files: 3, bytes: 1536, ...over });
const view = (fake: Fakes) => render(ThisDevicePage, fake);
const statusRegion = (fixture: Awaited<ReturnType<typeof view>>) =>
  [...host(fixture).querySelectorAll('[role="status"]')].map((e) => e.textContent!.replace(/\s+/g, ' ').trim()).join('|');

describe('«Este móvil»: estado de las copias (issue 0249)', () => {
  it('shows the date of the last successful Run that the server keeps for the Job', async () => {
    const fake = linked([job({ lastRun: { startedAt: ago(1), finishedAt: ago(1), phase: 'done' } })]);
    const good = ago(30);
    fake.backup.jobs.mockReturnValue(of([{ id: 'j1', lastSuccessfulRunAt: good }]));
    // A newer Run that ended with errors is not a success.
    fake.backup.runs.mockReturnValue(of({ items: [serverRun('completed_with_errors', ago(1))], nextCursor: null }));
    const fixture = await view(fake);
    expect(content(fixture)).toContain(`Última Ejecución correcta: ${formatDateTime(good)}`);
  });

  it('says there is no successful Run yet when the server says so', async () => {
    const fake = linked([job()]);
    fake.backup.jobs.mockReturnValue(of([{ id: 'j1', lastSuccessfulRunAt: null }]));
    fake.backup.runs.mockReturnValue(of({ items: [serverRun('completed', ago(1))], nextCursor: null }));
    expect(content(await view(fake))).toContain('Todavía no hay ninguna Ejecución correcta.');
  });

  it('claims nothing when the server does not give the field', async () => {
    const fake = linked([job({ lastRun: { startedAt: ago(1), finishedAt: ago(1), phase: 'done' } })]);
    fake.backup.jobs.mockReturnValue(of([{ id: 'j1' }]));
    fake.backup.runs.mockReturnValue(of({ items: [serverRun('completed', ago(1))], nextCursor: null }));
    const fixture = await view(fake);
    expect(content(fixture)).toContain('Fotos');
    expect(content(fixture)).not.toContain('Ejecución correcta');
  });

  it('says it does not know without the server, whatever the phone did', async () => {
    const fake = linked([job({ lastRun: { startedAt: ago(2), finishedAt: ago(2), phase: 'done' } })]);
    fake.backup.jobs.mockReturnValue(throwError(() => new Error('offline')));
    const fixture = await view(fake);
    expect(content(fixture)).toContain('Fecha de la última Ejecución correcta no disponible sin conexión con el servidor.');
    expect(content(fixture)).not.toContain('Última Ejecución correcta:');
  });

  it.each([403, 500])('does not blame the connection when the server answers %i', async (status) => {
    const fake = linked([job()]);
    fake.backup.jobs.mockReturnValue(throwError(() => new HttpErrorResponse({ status, error: {} })));
    const fixture = await view(fake);
    expect(content(fixture)).toContain('Fecha de la última Ejecución correcta no disponible: el servidor ha respondido con un error.');
    expect(content(fixture)).not.toContain('sin conexión con el servidor');
  });

  it('shows the next time as approximate, a disabled Job and why the last Run ended', async () => {
    const next = ago(-1);
    const fixture = await view(
      linked([
        job({ nextRunAt: next, lastRun: { startedAt: ago(1), finishedAt: ago(1), phase: 'cancelled', endReason: 'user_stopped' } }),
        job({ jobId: 'j2', name: 'Docs', enabled: false }),
      ]),
    );
    expect(content(fixture)).toContain(`Próxima copia prevista hacia el ${formatDateTime(next)} (aproximada: Android decide el momento)`);
    expect(content(fixture)).toContain('cancelada por el usuario');
    expect(content(fixture)).toContain('Desactivado');
  });

  it('says how each source is', async () => {
    const source = (name: string, over: object = {}) => ({ name, probe: 'ok', access: 'ok', missingPermissions: [] as MissingPermission[], ...over });
    const fixture = await view(
      linked([job({ sources: [source('Cámara'), source('Descargas', { probe: 'suspiciousEmpty' }), source('SD', { probe: 'notFound', access: 'lost' })] })]),
    );
    expect(content(fixture)).toContain('«Cámara»: correcto');
    expect(content(fixture)).toContain('apareció vacío: no se aplica ningún borrado');
    expect(content(fixture)).toContain('no se encontró');
    expect(content(fixture)).toContain('sin acceso');
  });

  it.each([
    ['media', 'Falta el permiso para ver las fotos y los vídeos.'],
    ['media_partial', 'Solo se ha dado acceso a algunas fotos y vídeos: las demás no se copian.'],
    ['media_location', 'sin él, Android no deja leer los originales y «Cámara y galería» no se copia.'],
    ['all_files', 'Falta el permiso de acceso a todos los archivos.'],
    ['folder_access', 'Se perdió el acceso a la carpeta: hay que volver a elegirla.'],
    ['something_new', 'Falta un permiso.'],
  ])('explains the missing permission %s of a source', async (permission, text) => {
    const source = { name: 'Cámara', missingPermissions: [permission as MissingPermission] };
    const fixture = await view(linked([job({ sources: [source] })]));
    expect(content(fixture)).toContain(text);
    expect(content(fixture)).not.toContain(permission);
  });

  it.each([
    ['updateAvailable', 'Hay una versión nueva de la app'],
    ['protocolUnsupported', 'no es compatible con el servidor'],
    ['clockSkew', 'El reloj del móvil está desajustado'],
    ['credential_not_persisted', 'No se pudo guardar la credencial'],
    ['source_suspicious_empty:j1:Cámara', 'En «Fotos», el origen «Cámara» apareció vacío: no se ha aplicado ningún borrado.'],
    ['quota_exceeded:j9', 'no hay cuota suficiente'],
    ['brand_new_key:j1', 'Hay un aviso de la copia que no se puede mostrar aquí.'],
  ])('puts the notice %s in words', async (key, text) => {
    const fixture = await view(linked([job()], { notices: [{ key, severity: 'warning', at: ago(1) }] }));
    expect(content(fixture)).toContain(text);
    expect(content(fixture)).not.toContain(key);
  });

  it('says a Job does not fit and links to it', async () => {
    const fixture = await view(linked([job({ lastRun: { startedAt: ago(1), finishedAt: ago(1), phase: 'failed', endReason: 'quota_exceeded' } })]));
    expect(content(fixture)).toContain('No cabe: no hay cuota suficiente en el destino.');
    expect(link(fixture, 'Ver la copia «Fotos»')?.getAttribute('href')).toBe('/jobs/j1');
  });

  it('says how much is missing when a Job does not fit', async () => {
    const notice = { key: 'quota_exceeded:j1', severity: 'error' as const, at: ago(1), missingBytes: 2 * 1024 ** 3 };
    const fixture = await view(linked([job()], { notices: [notice] }));
    expect(content(fixture)).toContain('No cabe: faltan 2 GB en el destino.');
    expect(content(fixture)).not.toContain('no hay cuota suficiente');
  });

  describe('retraso', () => {
    const overdue = [{ id: 'j1', overdueSince: ago(1) }];

    it('warns and suggests removing the battery restrictions', async () => {
      const fake = linked([job()]);
      fake.backup.jobs.mockReturnValue(of(overdue));
      const fixture = await view(fake);
      expect(content(fixture)).toContain('La copia «Fotos» va con retraso: quitar las restricciones de batería ayuda a que se haga a su hora.');
      expect(fake.backup.jobs).toHaveBeenCalledWith('d1');
    });

    it('says nothing with the exemption, or without delay', async () => {
      const fake = linked([job()], { battery: { optimizationExempt: true, powerSaveOrIdle: false } });
      fake.backup.jobs.mockReturnValue(of(overdue));
      expect(content(await view(fake))).not.toContain('va con retraso');
    });

    it('says nothing when the server does not report it', async () => {
      const fake = linked([job()]);
      fake.backup.jobs.mockReturnValue(of([{ id: 'j1', overdueSince: null }]));
      const fixture = await view(fake);
      expect(content(fixture)).toContain('Fotos');
      expect(content(fixture)).not.toContain('va con retraso');
    });
  });

  describe('«Copiar ahora» y «Detener»', () => {
    it('launches a manual Run and shows its progress', async () => {
      const fake = linked([job()]);
      const fixture = await view(fake);
      expect(content(fixture)).toContain('Copia ahora aunque no se cumplan las condiciones (Wi-Fi o cargando).');
      await click(fixture, 'Copiar ahora');
      expect(fake.bridge.runNow).toHaveBeenCalledWith({ jobId: 'j1' });
      expect(statusRegion(fixture)).toContain('Se ha pedido la copia: empezará en unos segundos.');

      fake.progress(progress());
      await settle(fixture);
      expect(host(fixture).querySelector('progress')?.getAttribute('aria-label')).toBe('Copia de «Fotos»');
      expect(content(fixture)).toContain('3 ficheros · 1,5 KB');
      expect(statusRegion(fixture)).toContain('Copia de «Fotos»: subiendo');
      // The counts change all the time: a screen reader only hears the phase.
      expect(statusRegion(fixture)).not.toContain('1,5 KB');
    });

    it('does not keep promising a few seconds once they have passed', async () => {
      const fake = linked([job()]);
      const fixture = await view(fake);
      vi.useFakeTimers({ toFake: ['setTimeout', 'clearTimeout'] });
      try {
        button(fixture, 'Copiar ahora')!.click();
        await vi.advanceTimersByTimeAsync(30_000);
        fixture.detectChanges();
        expect(statusRegion(fixture)).toContain('La copia pedida todavía no ha empezado: Android decide el momento.');
        expect(statusRegion(fixture)).not.toContain('en unos segundos');
      } finally {
        vi.useRealTimers();
      }
    });

    it('says the requested copy waits for the connection while there is none', async () => {
      const fake = linked([job()]);
      const fixture = await view(fake);
      await click(fixture, 'Copiar ahora');
      fake.online.set(false);
      await settle(fixture);
      expect(statusRegion(fixture)).toContain('Se ha pedido la copia: empezará cuando vuelva la conexión.');
      expect(statusRegion(fixture)).not.toContain('en unos segundos');
    });

    it('stops it and says when it goes on', async () => {
      const fake = linked([job()]);
      const fixture = await view(fake);
      expect(button(fixture, 'Detener')).toBeUndefined();
      fake.progress(progress());
      await settle(fixture);
      expect(content(fixture)).toContain('lo que falte se copiará en la siguiente hora programada');
      await click(fixture, 'Detener');
      expect(fake.bridge.stopRun).toHaveBeenCalledTimes(1);
      expect(host(fixture).querySelector('progress')).toBeNull();
      expect(button(fixture, 'Detener')).toBeUndefined();
    });

    it('offers «Detener» for a Run that is already going on', async () => {
      const fixture = await view(linked([job({ lastRun: { startedAt: ago(0), phase: 'uploading' } })]));
      expect(button(fixture, 'Detener')).toBeDefined();
    });

    it('drops the progress and reads the phone again when the Run ends', async () => {
      const fake = linked([job()]);
      const fixture = await view(fake);
      fake.progress(progress());
      await settle(fixture);
      const reads = fake.bridge.getDeviceStatus.mock.calls.length;
      fake.progress(progress({ phase: 'done' }));
      await settle(fixture);
      expect(host(fixture).querySelector('progress')).toBeNull();
      expect(fake.bridge.getDeviceStatus.mock.calls.length).toBeGreaterThan(reads);
    });

    it('says so when the app cannot do it', async () => {
      const fake = linked([job()]);
      fake.bridge.runNow.mockRejectedValue(bridgeFailure('UNIMPLEMENTED'));
      const fixture = await view(fake);
      await click(fixture, 'Copiar ahora');
      expect(content(fixture)).toContain('Esta versión de la app no puede hacerlo: actualiza la app.');
    });

    it('does not offer it for a disabled Job', async () => {
      const fixture = await view(linked([job({ enabled: false })]));
      expect(content(fixture)).toContain('Fotos');
      expect(button(fixture, 'Copiar ahora')).toBeUndefined();
    });
  });
});
