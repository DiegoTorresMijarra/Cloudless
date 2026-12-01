import { Component } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { Router, provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { AuthService } from '../../core/auth/auth.service';
import { settle, text } from '../form-testing';
import { AuthCallbackPage } from './auth-callback-page';

@Component({ template: '' })
class Blank {}

describe('AuthCallbackPage', () => {
  let auth: { completeCallback: ReturnType<typeof vi.fn> };

  beforeEach(() => {
    auth = { completeCallback: vi.fn(async () => '/account') };
    TestBed.configureTestingModule({
      providers: [
        provideRouter([
          { path: 'auth/callback', component: AuthCallbackPage },
          { path: 'account', component: Blank },
        ]),
        { provide: AuthService, useValue: auth },
      ],
    });
  });

  it('goes to the remembered route once signed in', async () => {
    const harness = await RouterTestingHarness.create('/auth/callback?code=x&state=y');
    await settle(harness.fixture);
    expect(TestBed.inject(Router).url).toBe('/account');
  });

  it('explains a failed sign in and links to the login', async () => {
    auth.completeCallback.mockResolvedValue(null);
    const harness = await RouterTestingHarness.create('/auth/callback?error=access_denied');
    await settle(harness.fixture);
    expect(text(harness.fixture, '[role="alert"]')).toBe('No se pudo iniciar sesión. Vuelve a intentarlo.');
    expect((harness.fixture.nativeElement as HTMLElement).querySelector('a[href="/login"]')).not.toBeNull();
  });
});
