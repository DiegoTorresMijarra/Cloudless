import { TestBed } from '@angular/core/testing';
import { SwUpdate } from '@angular/service-worker';
import { Subject } from 'rxjs';
import { BROWSER_LOCATION } from '../browser';
import { AppUpdate } from './app-update';

describe('AppUpdate (pwa.md section 10.1)', () => {
  it('reports a ready version and reloads only when asked', () => {
    const versionUpdates = new Subject<{ type: string }>();
    const reload = vi.fn();
    TestBed.configureTestingModule({
      providers: [
        { provide: SwUpdate, useValue: { versionUpdates, isEnabled: true } },
        { provide: BROWSER_LOCATION, useValue: { reload } },
      ],
    });
    const update = TestBed.inject(AppUpdate);

    versionUpdates.next({ type: 'VERSION_DETECTED' });
    expect(update.available()).toBe(false);
    versionUpdates.next({ type: 'VERSION_READY' });
    expect(update.available()).toBe(true);
    expect(reload).not.toHaveBeenCalled();

    update.reload();
    expect(reload).toHaveBeenCalled();
  });
});
