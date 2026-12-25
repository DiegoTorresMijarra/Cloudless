import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { DeviceStatus } from '../../shared/api/backup-api';
import { settle, text } from '../form-testing';
import { AgentSection } from './agent-section';

const status = (extra: Partial<DeviceStatus> = {}): DeviceStatus => ({
  lastContactAt: '2026-12-02T10:00:00Z',
  jobs: [],
  agent: { product: 'devicecloud-agent-pc', version: '1.4.2', os: 'windows', arch: 'x64', reportedAt: '2026-12-02T10:00:00Z' },
  protocolRejectedAt: null,
  latestAgentVersion: '1.5.0',
  updateAvailable: false,
  ...extra,
});

const REJECTED = 'Este agente usa un protocolo que el servidor ya no admite: actualízalo';

describe('AgentSection (issue 0210)', () => {
  let backend: HttpTestingController;
  let fixture: ComponentFixture<AgentSection>;

  beforeEach(() => {
    TestBed.configureTestingModule({ providers: [provideRouter([]), provideHttpClient(), provideHttpClientTesting()] });
    backend = TestBed.inject(HttpTestingController);
  });

  afterEach(() => backend.verify());

  async function open(body: DeviceStatus): Promise<void> {
    fixture = TestBed.createComponent(AgentSection);
    fixture.componentRef.setInput('deviceId', 'd1');
    await settle(fixture);
    backend.expectOne('/api/backup/devices/d1/status').flush(body);
    await settle(fixture);
  }

  const section = () => text(fixture, '[data-testid=agent-section]') ?? '';
  const newVersion = () => (fixture.nativeElement as HTMLElement).querySelector('a[href="/devices/install"]');

  it('shows the version, the system and when it was reported, without an update badge', async () => {
    await open(status());
    expect(section()).toContain('1.4.2');
    expect(section()).toContain('Windows (x64)');
    expect(section()).toContain('2026');
    expect(newVersion()).toBeNull();
    expect(section()).not.toContain(REJECTED);
  });

  it('links a newer version to the install page', async () => {
    await open(status({ updateAvailable: true }));
    expect(newVersion()!.textContent!.trim()).toBe('Hay una versión nueva (1.5.0)');
  });

  it.each([
    ['2026-12-03T10:00:00Z', '2026-12-02T10:00:00Z', true],
    ['2026-12-03T10:00:00Z', null, true],
    ['2026-12-01T10:00:00Z', '2026-12-02T10:00:00Z', false],
  ])('warns of a protocol rejected at %s with the last contact at %s: %s', async (protocolRejectedAt, lastContactAt, warns) => {
    await open(status({ protocolRejectedAt, lastContactAt }));
    expect(section().includes(REJECTED)).toBe(warns);
  });

  it('says when the Device never reported an agent', async () => {
    await open(status({ agent: null, lastContactAt: null }));
    expect(section()).toContain('todavía no ha informado de su agente');
  });

  it('shows why the status could not be read', async () => {
    fixture = TestBed.createComponent(AgentSection);
    fixture.componentRef.setInput('deviceId', 'd1');
    await settle(fixture);
    backend.expectOne('/api/backup/devices/d1/status').flush({ code: 'device_not_found' }, { status: 404, statusText: 'Not Found' });
    await settle(fixture);
    expect(section()).toContain('No existe o no tienes acceso');
  });

  it('names the product and the architecture of the Android app, and its newer version', async () => {
    await open(
      status({
        agent: { product: 'devicecloud-android', version: '1.0.0', os: 'android', arch: 'arm64', reportedAt: '2026-12-02T10:00:00Z' },
        latestAgentVersion: '1.1.0',
        updateAvailable: true,
      }),
    );
    expect(section()).toContain('devicecloud-android 1.0.0 (arm64)');
    expect(section()).toContain('Hay una versión nueva (1.1.0)');
    expect(newVersion()).toBeNull();
  });
});
