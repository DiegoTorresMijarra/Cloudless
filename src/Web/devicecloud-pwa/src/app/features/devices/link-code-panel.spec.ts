import { API_BASE_URL } from '../../shared/api/api-base-url';
import { DOCUMENT } from '@angular/common';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { IssuedLinkCode } from '../../shared/api/device-api';
import { text } from '../form-testing';
import { LinkCodePanel } from './link-code-panel';

describe('LinkCodePanel (countdown of the link code, issue 0037)', () => {
  let fixture: ComponentFixture<LinkCodePanel>;
  const start = new Date('2026-12-01T10:00:00Z');

  const code = (over: Partial<IssuedLinkCode> = {}): IssuedLinkCode => ({
    code: 'ABCD-EF12',
    expiresAt: '2026-12-01T10:10:00Z',
    deviceId: null,
    serverDate: start.toUTCString(),
    ...over,
  });

  beforeEach(() => {
    vi.useFakeTimers({ now: start });
    TestBed.configureTestingModule({});
    fixture = TestBed.createComponent(LinkCodePanel);
  });

  afterEach(() => vi.useRealTimers());

  const root = () => fixture.nativeElement as HTMLElement;
  const button = (label: string) => Array.from(root().querySelectorAll('button')).find((b) => b.textContent?.trim() === label);

  function show(value: IssuedLinkCode, deviceName: string | null = null): void {
    fixture.componentRef.setInput('code', value);
    fixture.componentRef.setInput('deviceName', deviceName);
    fixture.detectChanges();
  }

  function advance(ms: number): void {
    vi.advanceTimersByTime(ms);
    fixture.detectChanges();
  }

  it('shows the code, the server URL and the time left', () => {
    show(code());
    expect(text(fixture, 'h2')).toBe('Código de vinculación');
    expect(text(fixture, '[data-testid="link-code"]')).toBe('ABCD-EF12');
    expect(text(fixture, '[data-testid="link-server-url"]')).toBe(TestBed.inject(DOCUMENT).location.origin);
    expect(text(fixture, '[data-testid="link-code-countdown"]')).toContain('Caduca en 10:00');
  });

  it('in the Android app shows the address of the server, not the one of the page (issue 0244)', () => {
    TestBed.resetTestingModule();
    TestBed.configureTestingModule({ providers: [{ provide: API_BASE_URL, useValue: 'https://nas.local:8443' }] });
    fixture = TestBed.createComponent(LinkCodePanel);
    show(code());
    expect(text(fixture, '[data-testid="link-server-url"]')).toBe('https://nas.local:8443');
  });

  it('counts down every second', () => {
    show(code());
    advance(61_000);
    expect(text(fixture, '[data-testid="link-code-countdown"]')).toContain('Caduca en 8:59');
  });

  it('when it expires, hides the code, says so and offers another one', () => {
    show(code());
    const regenerate = vi.fn();
    fixture.componentInstance.regenerate.subscribe(regenerate);
    advance(10 * 60_000);
    expect(root().querySelector('[data-testid="link-code"]')).toBeNull();
    expect(root().textContent).not.toContain('ABCD-EF12');
    expect(text(fixture, '[data-testid="link-code-expired"]')).toBe('El código ha caducado. Genera otro si todavía no lo has usado.');
    button('Generar otro código')!.click();
    expect(regenerate).toHaveBeenCalledTimes(1);
  });

  it('restarts the countdown with a new code', () => {
    show(code());
    advance(10 * 60_000);
    show(code({ code: 'WXYZ-2345', expiresAt: '2026-12-01T10:20:00Z', serverDate: new Date(Date.now()).toUTCString() }));
    expect(text(fixture, '[data-testid="link-code"]')).toBe('WXYZ-2345');
    expect(text(fixture, '[data-testid="link-code-countdown"]')).toContain('Caduca en 10:00');
  });

  it('names the Device of a relink code (Q34)', () => {
    show(code({ deviceId: 'd1' }), 'Portátil');
    expect(text(fixture, 'h2')).toBe('Código para revincular «Portátil»');
  });

  it('can be hidden', () => {
    show(code());
    const dismiss = vi.fn();
    fixture.componentInstance.dismiss.subscribe(dismiss);
    button('Ocultar el código')!.click();
    expect(dismiss).toHaveBeenCalled();
  });
});
