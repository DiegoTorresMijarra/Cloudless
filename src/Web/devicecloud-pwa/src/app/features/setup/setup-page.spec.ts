import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { Component } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { Router, provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { SetupStatusService } from '../../core/auth/setup-status.service';
import { NoticeService } from '../../core/notice/notice.service';
import { settle, submit, text, type } from '../form-testing';
import { SetupPage } from './setup-page';

@Component({ template: '' })
class Blank {}

describe('SetupPage', () => {
  let backend: HttpTestingController;
  let status: { markCompleted: ReturnType<typeof vi.fn> };

  beforeEach(() => {
    status = { markCompleted: vi.fn() };
    TestBed.configureTestingModule({
      providers: [
        provideRouter([
          { path: 'setup', component: SetupPage },
          { path: 'login', component: Blank },
        ]),
        provideHttpClient(),
        provideHttpClientTesting(),
        { provide: SetupStatusService, useValue: status },
      ],
    });
    backend = TestBed.inject(HttpTestingController);
  });

  afterEach(() => backend.verify());

  async function fill(confirmation = 'una frase de paso larga') {
    const harness = await RouterTestingHarness.create('/setup');
    const fixture = harness.fixture;
    type(fixture, '#setup-code', 'ABCD-EFGH-JKMN');
    type(fixture, '#setup-username', 'admin');
    type(fixture, '#setup-display-name', 'Administración');
    type(fixture, '#setup-password', 'una frase de paso larga');
    type(fixture, '#setup-password-confirmation', confirmation);
    submit(fixture);
    return fixture;
  }

  it('creates the superadmin and goes to the login with a notice', async () => {
    const fixture = await fill();
    const request = backend.expectOne('/api/setup');
    expect(request.request.body).toEqual({
      installationCode: 'ABCD-EFGH-JKMN',
      userName: 'admin',
      displayName: 'Administración',
      password: 'una frase de paso larga',
    });
    request.flush({ userId: 'u1' }, { status: 201, statusText: 'Created' });
    await settle(fixture);
    expect(status.markCompleted).toHaveBeenCalled();
    expect(TestBed.inject(Router).url).toBe('/login');
    expect(TestBed.inject(NoticeService).message()).toBe('La instalación está lista. Inicia sesión con tu cuenta.');
  });

  it('shows «El código de instalación no es válido» and stays', async () => {
    const fixture = await fill();
    backend.expectOne('/api/setup').flush({ code: 'installation_code_invalid' }, { status: 403, statusText: 'Forbidden' });
    await settle(fixture);
    expect(text(fixture, '[role="alert"]')).toBe('El código de instalación no es válido');
    expect(status.markCompleted).not.toHaveBeenCalled();
    expect(TestBed.inject(Router).url).toBe('/setup');
  });

  it('lists the password rules that failed', async () => {
    const fixture = await fill();
    backend
      .expectOne('/api/setup')
      .flush({ code: 'password_policy_violation', reasons: ['common_password'] }, { status: 400, statusText: 'Bad Request' });
    await settle(fixture);
    expect(text(fixture, '[role="alert"]')).toBe('La contraseña no cumple la política Es una contraseña demasiado común.');
  });

  it('goes to the login when the first start was already completed', async () => {
    const fixture = await fill();
    backend.expectOne('/api/setup').flush({ code: 'setup_already_completed' }, { status: 409, statusText: 'Conflict' });
    await settle(fixture);
    expect(status.markCompleted).toHaveBeenCalled();
    expect(TestBed.inject(Router).url).toBe('/login');
  });

  it('does not send mismatched passwords', async () => {
    const fixture = await fill('otra frase distinta');
    await settle(fixture);
    backend.expectNone('/api/setup');
    expect(text(fixture, '[role="alert"]')).toBe('Las contraseñas no coinciden');
  });
});
