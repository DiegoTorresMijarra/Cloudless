/// <reference types="vitest/globals" />
/* Fakes shared by the specs of «Este móvil». Not imported by application code. */
import { Type, signal } from '@angular/core';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { of } from 'rxjs';
import { AuthService } from '../../core/auth/auth.service';
import { ConnectivityService } from '../../core/connectivity/connectivity.service';
import { BackupApi } from '../../shared/api/backup-api';
import { DeviceApi, DeviceSummary, IssuedLinkCode } from '../../shared/api/device-api';
import { Me } from '../../shared/api/identity-api';
import { DeviceStatus, RunProgressEvent } from '../../shared/native/bridge';
import { BROWSER_SHELL, DEVICE_CLOUD_BACKUP, SHELL } from '../../shared/native/shell';
import { settle } from '../form-testing';

export const LUCIA: Me = { id: 'u-lucia', userName: 'lucia', displayName: 'Lucía', role: 'user', principalType: 'user' };

export function device(id: string, name: string, over: Partial<DeviceSummary> = {}): DeviceSummary {
  return {
    id,
    userId: LUCIA.id,
    name,
    platform: 'android',
    status: 'active',
    linkedAt: new Date(Date.now() - 3 * 24 * 3600_000).toISOString(),
    relinkedAt: null,
    lastSeenAt: null,
    revokedAt: null,
    ...over,
  };
}

export function phone(over: Partial<DeviceStatus> = {}): DeviceStatus {
  return { credentialState: 'none', jobs: [], notices: [], battery: {}, notificationsAllowed: true, ...over } as DeviceStatus;
}

/** A linked phone of Lucía. */
export function linkedPhone(over: Partial<DeviceStatus> = {}): DeviceStatus {
  return phone({ credentialState: 'active', deviceId: 'd1', deviceName: 'Pixel de Lucía', ownerUserName: 'lucia', ownerDisplayName: 'Lucía', ...over });
}

export function bridgeFailure(code: string | null, data?: Record<string, unknown>): Error {
  return Object.assign(new Error(code ?? 'failure'), { code, data });
}

export const issued = (code: string, deviceId: string | null = null): IssuedLinkCode => ({ code, deviceId, expiresAt: new Date().toISOString(), serverDate: null });

export interface Fakes {
  readonly bridge: {
    getDeviceStatus: ReturnType<typeof vi.fn>;
    link: ReturnType<typeof vi.fn>;
    unlink: ReturnType<typeof vi.fn>;
    addListener: ReturnType<typeof vi.fn>;
    checkForUpdate: ReturnType<typeof vi.fn>;
    downloadUpdate: ReturnType<typeof vi.fn>;
    installUpdate: ReturnType<typeof vi.fn>;
    runNow: ReturnType<typeof vi.fn>;
    stopRun: ReturnType<typeof vi.fn>;
    requestBatteryExemption: ReturnType<typeof vi.fn>;
    requestNotificationPermission: ReturnType<typeof vi.fn>;
    openNotificationSettings: ReturnType<typeof vi.fn>;
  };
  /** Jobs and Runs of the server, as `BackupApi` reads them. */
  readonly backup: { jobs: ReturnType<typeof vi.fn>; runs: ReturnType<typeof vi.fn> };
  /** Fires `runProgress`. */
  progress: (event: RunProgressEvent) => void;
  readonly api: { list: ReturnType<typeof vi.fn>; issueLinkCode: ReturnType<typeof vi.fn>; forceRelink: ReturnType<typeof vi.fn> };
  /** Fires `statusChanged`. */
  statusChanged: () => void;
  readonly user: ReturnType<typeof signal<Me | null>>;
  readonly online: ReturnType<typeof signal<boolean>>;
  /** Ends the Session, as a logout in another tab does. */
  personGone: () => void;
}

export function fakes(status: DeviceStatus = phone(), devices: DeviceSummary[] = []): Fakes {
  const listeners: { readonly event: string; readonly listener: (event?: unknown) => void }[] = [];
  const emit = (name: string, event?: unknown) => listeners.filter((l) => l.event === name).forEach((l) => l.listener(event));
  const gone = new Set<() => void>();
  let codes = 0;
  const user = signal<Me | null>(LUCIA);
  return {
    bridge: {
      getDeviceStatus: vi.fn(async () => status),
      link: vi.fn(async () => ({ deviceId: 'd1' })),
      checkForUpdate: vi.fn(async () => ({ installedVersion: '1.0.0', downloaded: false })),
      downloadUpdate: vi.fn(async () => ({ installedVersion: '1.0.0', downloaded: false })),
      installUpdate: vi.fn(async () => ({ installedVersion: '1.0.0', downloaded: false })),
      unlink: vi.fn(async () => undefined),
      addListener: vi.fn(async (event: string, listener: (event?: unknown) => void) => {
        const entry = { event, listener };
        listeners.push(entry);
        return { remove: async () => void listeners.splice(listeners.indexOf(entry), 1) };
      }),
      runNow: vi.fn(async () => undefined),
      stopRun: vi.fn(async () => undefined),
      requestBatteryExemption: vi.fn(async () => undefined),
      requestNotificationPermission: vi.fn(async () => undefined),
      openNotificationSettings: vi.fn(async () => undefined),
    },
    backup: { jobs: vi.fn(() => of([])), runs: vi.fn(() => of({ items: [], nextCursor: null })) },
    progress: (event) => emit('runProgress', event),
    api: {
      list: vi.fn(() => of(devices)),
      issueLinkCode: vi.fn((deviceId?: string) => of(issued(`CODE-${++codes}`, deviceId ?? null))),
      forceRelink: vi.fn(() => of(undefined)),
    },
    statusChanged: () => emit('statusChanged'),
    user,
    online: signal(true),
    personGone: () => {
      user.set(null);
      gone.forEach((listener) => listener());
    },
    ...{ gone },
  } as Fakes & { gone: Set<() => void> };
}

export async function render<T>(component: Type<T>, fake: Fakes): Promise<ComponentFixture<T>> {
  const { gone } = fake as Fakes & { gone: Set<() => void> };
  TestBed.configureTestingModule({
    providers: [
      provideRouter([]),
      { provide: SHELL, useValue: { ...BROWSER_SHELL, native: true } },
      { provide: DEVICE_CLOUD_BACKUP, useValue: fake.bridge },
      { provide: DeviceApi, useValue: fake.api },
      { provide: BackupApi, useValue: fake.backup },
      {
        provide: AuthService,
        useValue: { user: fake.user, onPersonGone: (listener: () => void) => (gone.add(listener), () => gone.delete(listener)) },
      },
      { provide: ConnectivityService, useValue: { online: fake.online } },
    ],
  });
  const fixture = TestBed.createComponent(component);
  await settle(fixture);
  return fixture;
}

export const host = (fixture: ComponentFixture<unknown>) => fixture.nativeElement as HTMLElement;
export const content = (fixture: ComponentFixture<unknown>) => host(fixture).textContent!.replace(/\s+/g, ' ');
export const button = (fixture: ComponentFixture<unknown>, name: string): HTMLButtonElement | undefined =>
  [...host(fixture).querySelectorAll('button')].find((b) => b.textContent!.trim() === name);
export const link = (fixture: ComponentFixture<unknown>, name: string): HTMLAnchorElement | undefined =>
  [...host(fixture).querySelectorAll('a')].find((a) => a.textContent!.trim() === name);

export async function click(fixture: ComponentFixture<unknown>, name: string): Promise<void> {
  const found = button(fixture, name);
  expect(found, `button «${name}» in: ${content(fixture)}`).toBeDefined();
  found!.click();
  await settle(fixture);
}

export async function choose(fixture: ComponentFixture<unknown>, value: string): Promise<void> {
  const radio = host(fixture).querySelector<HTMLInputElement>(`input[type="radio"][value="${value}"]`);
  expect(radio, `radio ${value} in: ${content(fixture)}`).not.toBeNull();
  radio!.click();
  await settle(fixture);
}
