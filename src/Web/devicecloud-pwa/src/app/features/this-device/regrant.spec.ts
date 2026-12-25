import { of } from 'rxjs';
import { JobStatus, MissingPermission } from '../../shared/native/bridge';
import { settle } from '../form-testing';
import { ThisDevicePage } from './this-device-page';
import { Fakes, bridgeFailure, button, click, content, device, fakes, linkedPhone, render } from './this-device-testing';

const SAF = 'content://com.android.externalstorage.documents';
const TREE = `${SAF}/tree/primary%3ADocumentos`;
const DOC = `${SAF}/document/primary%3Ainforme.pdf`;
const AGAIN = 'Volver a conceder';

function setup(missing: MissingPermission[], clientPath = TREE) {
  const job: JobStatus = { jobId: 'j1', name: 'Fotos', enabled: true, sources: [{ name: 'Docs', access: 'lost', missingPermissions: missing }] };
  const fake = fakes(linkedPhone({ jobs: [job] }), [device('d1', 'Pixel de Lucía')]);
  fake.backup.jobs.mockReturnValue(of([{ id: 'j1', sources: [{ name: 'Docs', clientPath, filters: null }] }] as never));
  const native = {
    pickFolder: vi.fn(async (_options?: object) => ({ clientPath, displayName: 'Docs', local: true })),
    pickDocument: vi.fn(async (_options?: object) => ({ clientPath, displayName: 'informe.pdf' })),
    requestMediaAccess: vi.fn(async () => ({ missingPermissions: [] as string[], blocked: false })),
    openAllFilesAccessSettings: vi.fn(async () => undefined),
    refreshJobs: vi.fn(async () => undefined),
  };
  Object.assign(fake.bridge, native);
  return { fake, native };
}

const view = (fake: Fakes) => render(ThisDevicePage, fake);

describe('«Este móvil»: volver a conceder (issue 0248)', () => {
  it.each([
    ['pickFolder' as const, TREE],
    ['pickDocument' as const, DOC],
  ])('reopens the selector (%s) on the same URI, and reads the phone again', async (method, uri) => {
    const { fake, native } = setup(['folder_access'], uri);
    const fixture = await view(fake);
    fake.bridge.getDeviceStatus.mockClear();
    await click(fixture, AGAIN);
    expect(native[method]).toHaveBeenCalledWith({ regrantFor: uri });
    expect(native.refreshJobs).toHaveBeenCalledTimes(1);
    expect(fake.bridge.getDeviceStatus).toHaveBeenCalled();
    expect(content(fixture)).toContain('Permiso concedido de nuevo');
    expect(content(fixture)).not.toContain('content://');
  });

  it('says so when another folder is chosen, and nothing changes', async () => {
    const { fake, native } = setup(['folder_access']);
    native.pickFolder.mockRejectedValue(bridgeFailure('regrant_mismatch'));
    const fixture = await view(fake);
    await click(fixture, AGAIN);
    expect(content(fixture)).toContain('no es la de este origen');
    expect(native.refreshJobs).not.toHaveBeenCalled();
  });

  it.each(['media', 'media_partial', 'media_location'] as const)('asks for the media permissions again (%s)', async (missing) => {
    const { fake, native } = setup([missing], 'content://media/external/file');
    const fixture = await view(fake);
    await click(fixture, AGAIN);
    expect(native.requestMediaAccess).toHaveBeenCalledTimes(1);
    expect(native.pickFolder).not.toHaveBeenCalled();
  });

  it('says where to grant it when Android no longer asks', async () => {
    const { fake, native } = setup(['media']);
    native.requestMediaAccess.mockResolvedValue({ missingPermissions: ['media'], blocked: true });
    const fixture = await view(fake);
    await click(fixture, AGAIN);
    expect(content(fixture)).toContain('Ajustes > Aplicaciones > Device Cloud > Permisos');
    expect(content(fixture)).not.toContain('Permiso concedido de nuevo');
  });

  it('opens the settings of all-files access', async () => {
    const { fake, native } = setup(['all_files'], '/storage/emulated/0/DCIM');
    const fixture = await view(fake);
    await click(fixture, AGAIN);
    expect(native.openAllFilesAccessSettings).toHaveBeenCalledTimes(1);
    await settle(fixture);
  });

  it('asks to update an app that cannot do it', async () => {
    const { fake, native } = setup(['folder_access']);
    native.pickFolder.mockRejectedValue(bridgeFailure('UNIMPLEMENTED'));
    const fixture = await view(fake);
    await click(fixture, AGAIN);
    expect(content(fixture)).toContain('actualiza la app');
  });

  it('offers no button for a source without missing permissions', async () => {
    const { fake } = setup([]);
    const fixture = await view(fake);
    expect(content(fixture)).toContain('«Docs»');
    expect(button(fixture, AGAIN)).toBeUndefined();
  });

  it('moves the focus to the title of the section once granted, as the button goes away', async () => {
    const { fake } = setup(['folder_access']);
    const fixture = await view(fake);
    await click(fixture, AGAIN);
    expect(document.activeElement?.textContent?.trim()).toBe('Copias');
  });
});
