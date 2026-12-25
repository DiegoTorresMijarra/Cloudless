import { ApplicationRef } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { NavigationEnd, Router, provideRouter } from '@angular/router';
import { App } from '../../app';
import { authGuard } from '../../core/auth/guards';
import { AuthService } from '../../core/auth/auth.service';
import { DeviceCloudBackup, NavigateEvent } from './bridge';
import { BROWSER_SHELL, DEVICE_CLOUD_BACKUP, SHELL } from './shell';

const JOB = '0a9b8c7d-6e5f-4d3c-8b2a-1f0e9d8c7b6a';
const RUN = '1b0c9d8e-7f60-4e5d-9c3b-2a1f0e9d8c7b';

describe('the screen of a tapped notification', () => {
  let navigate: ((event: NavigateEvent) => void) | undefined;

  /** Who the phone copies for. */
  let owner: string | undefined;

  beforeEach(() => (owner = 'lucia'));

  async function start(native: boolean): Promise<Router> {
    navigate = undefined;
    const bridge = {
      addListener: vi.fn(async (event: string, listener: (e: NavigateEvent) => void) => {
        if (event === 'navigate') navigate = listener;
        return { remove: async () => undefined };
      }),
      getDeviceStatus: vi.fn(async () => ({ ownerUserName: owner })),
    } as unknown as DeviceCloudBackup;
    TestBed.configureTestingModule({
      imports: [App],
      providers: [
        provideRouter([{ path: '**', children: [] }]),
        { provide: SHELL, useValue: { ...BROWSER_SHELL, native } },
        { provide: DEVICE_CLOUD_BACKUP, useValue: bridge },
        { provide: AuthService, useValue: { ensureSession: async () => true, user: () => ({ userName: 'Lucia' }) } },
      ],
    });
    TestBed.createComponent(App);
    return TestBed.inject(Router);
  }

  async function urlAfter(event: NavigateEvent): Promise<string> {
    const router = await start(true);
    await router.navigateByUrl('/files');
    navigate!(event);
    await new Promise((done) => setTimeout(done));
    await TestBed.inject(ApplicationRef).whenStable();
    return router.url;
  }

  it.each<[string, NavigateEvent, string]>([
    ['the status of the Device', { route: 'device-status', params: {} }, '/this-device'],
    [
      'the report of the Run',
      { route: 'job-runs', params: { jobId: JOB, runId: RUN } },
      `/runs/${RUN}`,
    ],
    [
      'the Runs of a Job without a Run',
      { route: 'job-runs', params: { jobId: JOB } },
      `/jobs/${JOB}`,
    ],
    [
      'the deletions waiting',
      { route: 'pending-deletions', params: { jobId: JOB, runId: RUN } },
      `/jobs/${JOB}`,
    ],
    ['the link again', { route: 'relink', params: {} }, '/this-device/link'],
    ['the update of the app', { route: 'update', params: {} }, '/this-device'],
  ])('opens %s', async (_, event, url) => {
    expect(await urlAfter(event)).toBe(url);
  });

  it.each<[string, unknown]>([
    ['a route out of the list', { route: 'admin', params: {} }],
    ['an id that is not a UUID', { route: 'pending-deletions', params: { jobId: '../admin' } }],
    ['a route that needs a Job and has none', { route: 'pending-deletions', params: {} }],
  ])('stays where it was with %s', async (_, event) => {
    expect(await urlAfter(event as NavigateEvent)).toBe('/files');
  });

  it.each<[string, NavigateEvent]>([
    ['the report of a Run', { route: 'job-runs', params: { jobId: JOB, runId: RUN } }],
    ['the deletions waiting', { route: 'pending-deletions', params: { jobId: JOB } }],
  ])('opens «Este móvil» instead of %s when the phone copies for another account', async (_, event) => {
    owner = 'marta';
    expect(await urlAfter(event)).toBe('/this-device');
  });

  it('does not listen in the browser', async () => {
    await start(false);
    expect(navigate).toBeUndefined();
  });

  it('keeps the screen to go to while the user signs in', async () => {
    const auth = {
      ensureSession: vi.fn(async () => false),
      rememberReturnUrl: vi.fn(),
      user: () => null,
    };
    TestBed.configureTestingModule({
      imports: [App],
      providers: [
        provideRouter([
          { path: 'runs/:runId', canActivate: [authGuard], children: [] },
          { path: '**', children: [] },
        ]),
        { provide: AuthService, useValue: auth },
        { provide: SHELL, useValue: { ...BROWSER_SHELL, native: true } },
        {
          provide: DEVICE_CLOUD_BACKUP,
          useValue: {
            addListener: async (_: string, listener: (e: NavigateEvent) => void) =>
              void (navigate = listener),
          },
        },
      ],
    });
    TestBed.createComponent(App);
    navigate!({ route: 'job-runs', params: { runId: RUN } });

    await vi.waitFor(() => expect(auth.rememberReturnUrl).toHaveBeenCalledWith(`/runs/${RUN}`));
    expect(TestBed.inject(Router).url).toBe('/login');
  });

  it('navigates again to the screen it is already on, so that it is read again', async () => {
    const router = await start(true);
    await router.navigateByUrl(`/runs/${RUN}`);
    const ended: string[] = [];
    router.events.subscribe((e) => e instanceof NavigationEnd && ended.push(e.url));

    navigate!({ route: 'job-runs', params: { runId: RUN } });

    await vi.waitFor(() => expect(ended).toEqual([`/runs/${RUN}`]));
  });
});
