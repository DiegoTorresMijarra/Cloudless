import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { AppDialogs } from '../../../shared/ui/app-dialogs';
import { settle } from '../../form-testing';
import { ReassignSpacesPanel } from './reassign-spaces-panel';
import { space, users } from './space-testing';

describe('ReassignSpacesPanel (Espacios of a deactivated user)', () => {
  let fixture: ComponentFixture<ReassignSpacesPanel>;
  let backend: HttpTestingController;
  const confirm = vi.fn(async () => true);
  const two = [space({ ownerUserId: 'u3', name: 'Viajes' }), space({ id: 'sp2', ownerUserId: 'u3', name: 'Recetas' })];

  async function open(spaces = two) {
    TestBed.configureTestingModule({
      providers: [provideHttpClient(), provideHttpClientTesting(), { provide: AppDialogs, useValue: { confirm } }],
    });
    backend = TestBed.inject(HttpTestingController);
    fixture = TestBed.createComponent(ReassignSpacesPanel);
    fixture.componentRef.setInput('userId', 'u3');
    fixture.detectChanges();
    backend.expectOne('/api/spaces?ownerUserId=u3').flush(spaces);
    backend.expectOne('/api/admin/users?status=active').flush(users.slice(0, 2));
    await settle(fixture);
  }

  afterEach(() => backend.verify());

  const host = () => fixture.nativeElement as HTMLElement;

  it('reassigns the Spaces to an active user', async () => {
    await open();
    expect(Array.from(host().querySelectorAll('[data-testid="reassign-space"]')).map((e) => e.textContent?.trim())).toEqual(['Viajes', 'Recetas']);
    const target = host().querySelector<HTMLSelectElement>('#reassign-target')!;
    expect(Array.from(target.options).map((o) => o.value)).toEqual(['', 'u1', 'u2']);
    target.value = 'u1';
    target.dispatchEvent(new Event('change'));
    host().querySelector('form')!.dispatchEvent(new Event('submit'));
    await settle(fixture);
    const request = backend.expectOne('/api/admin/users/u3/spaces/reassign');
    expect(request.request.body).toEqual({ toUserId: 'u1' });
    request.flush({ reassignedSpaceIds: ['sp1', 'sp2'] });
    await settle(fixture);
    backend.expectOne('/api/spaces?ownerUserId=u3').flush([]);
    await settle(fixture);
    expect(host().querySelector('[role="status"]')?.textContent).toContain('Espacios reasignados a Lucía García: 2');
    expect(host().querySelector('form')).toBeNull();
  });

  it('says when there is nothing to reassign', async () => {
    await open([]);
    expect(host().textContent).toContain('No es propietario de ningún Espacio');
    expect(host().querySelector('form')).toBeNull();
  });

  it('shows the message of the refusal', async () => {
    await open();
    const target = host().querySelector<HTMLSelectElement>('#reassign-target')!;
    target.value = 'u1';
    target.dispatchEvent(new Event('change'));
    host().querySelector('form')!.dispatchEvent(new Event('submit'));
    await settle(fixture);
    backend.expectOne('/api/admin/users/u3/spaces/reassign').flush({ code: 'target_not_active' }, { status: 409, statusText: 'x' });
    await settle(fixture);
    expect(host().querySelector('[role="alert"]')?.textContent).toContain('La persona elegida no está activa');
  });
});
