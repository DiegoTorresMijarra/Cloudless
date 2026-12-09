import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { settle, text } from '../../form-testing';
import { MyAssignmentsPage } from './my-assignments-page';

describe('MyAssignmentsPage (/admin/assignments, issue 0095)', () => {
  it('shows the own assignments read-only', async () => {
    TestBed.configureTestingModule({
      providers: [
        provideRouter([{ path: 'admin/assignments', component: MyAssignmentsPage }]),
        provideHttpClient(),
        provideHttpClientTesting(),
      ],
    });
    const backend = TestBed.inject(HttpTestingController);
    const harness = await RouterTestingHarness.create('/admin/assignments');
    backend.expectOne('/api/me/assignments').flush({
      spaces: [{ spaceId: 'sp1', name: 'Pablo', origin: 'manual', assignedAt: '2026-12-01T10:00:00Z' }],
      users: [{ userId: 'id-pablo', userName: 'pablo', origin: 'manual', assignedAt: '2026-12-01T10:00:00Z' }],
    });
    await settle(harness.fixture);
    expect(text(harness.fixture, 'h1')).toBe('Mis asignaciones');
    expect(text(harness.fixture, '[data-testid="assigned-user"]')).toContain('pablo');
    const root = harness.routeNativeElement as HTMLElement;
    expect(root.querySelector('form')).toBeNull();
    expect(root.querySelector('button')).toBeNull();
    backend.verify();
  });
});
