import { Dialog } from '@angular/cdk/dialog';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { routes } from '../../app.routes';
import { ApprovalCounter } from '../../core/approvals/approval-counter';
import { AuthService } from '../../core/auth/auth.service';
import { formatBytes } from '../../shared/ui/format';
import { quoted, untrustedText } from '../../shared/ui/untrusted-text';
import { settle } from '../form-testing';
import { ViewContent, ViewPermissions, ViewPrincipal, ViewTarget } from './approval-view';

/**
 * The real shapes of the approval requests: the server writes them in `ApprovalShapeContractTests` (mcp.md section 5.5)
 * and this spec paints every one of them, in the detail and in the dialog, without losing a field.
 */
interface Entry {
  readonly label: string;
  readonly value: string;
}

interface Shape {
  readonly name: string;
  readonly operation: string;
  readonly summary: string;
  readonly aiText: readonly Entry[] | null;
  readonly view: {
    readonly targets?: readonly ViewTarget[];
    readonly principal?: ViewPrincipal;
    readonly permissions?: ViewPermissions;
    readonly content?: ViewContent;
    readonly newReaders?: readonly { userName: string; displayName?: string }[];
    readonly details?: readonly Entry[];
    readonly warnings?: readonly string[];
  };
}

/** Vitest runs in Node and the PWA has no Node typings, so `node:fs` is imported with a local shape. */
async function readShapes(): Promise<readonly Shape[]> {
  const module = 'node:fs';
  const fs = (await import(/* @vite-ignore */ module)) as { readFileSync(path: string, encoding: 'utf8'): string };
  const path = `${(globalThis as unknown as { process: { cwd(): string } }).process.cwd()}/../../../tests/Unit/Approvals/approval-shapes.json`;
  return (JSON.parse(fs.readFileSync(path, 'utf8').replace(/^\uFEFF/, '')) as { cases: Shape[] }).cases;
}

const shapes = await readShapes();

/** Operations whose screens were reviewed. A new one in the file has to be looked at before it is added here. */
const REVIEWED = new Set([
  'storage.move_node',
  'storage.trash_node',
  'storage.delete_version',
  'storage.purge_trashed_node',
  'storage.write_inline_file',
  'storage.restore_version',
  'identity.issue_token',
  'identity.manage_user',
  'backup.create_job',
  'backup.update_job',
  'backup.delete_job',
  'backup.cancel_run',
  'authorization.set_ace',
  'authorization.remove_ace',
]);
const ROLES: Readonly<Record<string, string>> = { target: 'Objetivo:', source: 'Origen:', destination: 'Destino de la operación:' };
const KINDS: Readonly<Record<string, string>> = { file: 'Archivo', folder: 'Carpeta' };
const PRINCIPALS: Readonly<Record<string, string>> = { user: 'Usuario', group: 'Grupo' };
const ACTIONS: Readonly<Record<string, string>> = { read: 'Leer', write: 'Escribir', share: 'Compartir', admin: 'Administrar' };

const tidy = (value: string | null | undefined) => (value ?? '').replace(/\s+/g, ' ').trim();
const safe = (value: string) => tidy(untrustedText(value, Infinity));
const read = (element: Element | null | undefined) => tidy(element?.textContent);

describe('Formas reales de las aprobaciones (approval-shapes.json)', () => {
  let harness: RouterTestingHarness;

  afterEach(() => TestBed.inject(Dialog).closeAll());

  async function open(shape: Shape) {
    const children = routes.find((route) => route.path === '' && route.children)!.children!;
    TestBed.configureTestingModule({
      providers: [
        provideRouter(children.filter((route) => route.path?.startsWith('approvals'))),
        provideHttpClient(),
        provideHttpClientTesting(),
        { provide: AuthService, useValue: { user: signal({ id: 'ana', userName: 'ana', role: 'user' }), onPersonGone: () => () => undefined } },
        { provide: ApprovalCounter, useValue: { pending: signal(0), rejectedBySuperadmin: signal(0), watch: () => undefined, refresh: () => undefined } },
      ],
    });
    harness = await RouterTestingHarness.create('/approvals/a1');
    TestBed.inject(HttpTestingController)
      .expectOne('/api/approvals/a1')
      .flush({
        id: 'a1',
        operation: shape.operation,
        status: 'pending',
        summary: shape.summary,
        aiText: shape.aiText,
        view: shape.view,
        requester: { kind: 'token', label: 'agente' },
        createdAt: '2026-11-01T10:00:00Z',
        expiresAt: new Date(Date.now() + 3_600_000).toISOString(),
        viewHash: 'v',
        paramsHash: 'p',
        version: 1,
        canDecide: true,
        canReject: true,
        requiresReauthentication: false,
      });
    await settle(harness.fixture);
    return harness.routeNativeElement!;
  }

  /** The elements under a heading of the view, up to the next heading or warning. */
  function section(page: Element, title: string): Element[] {
    const heading = [...page.querySelectorAll('app-approval-view h2')].find((h) => read(h) === title);
    const found: Element[] = [];
    for (let next = heading?.nextElementSibling; next && next.tagName !== 'H2' && !next.classList.contains('dc-warning'); next = next.nextElementSibling) found.push(next);
    return found;
  }

  const pairs = (list: Element | null) => [...(list?.querySelectorAll('dt') ?? [])].map((dt) => ({ label: read(dt), value: read(dt.nextElementSibling) }));
  const safePairs = (entries: readonly Entry[]) => entries.map((e) => ({ label: safe(e.label), value: safe(e.value) }));

  it('reads the file the server wrote', () => expect(shapes.length).toBeGreaterThan(0));

  it.each(shapes.map((s) => [s.name, s] as const))('%s: the detail paints every field', async (_, shape) => {
    expect(REVIEWED, `${shape.operation} is not reviewed in the PWA`).toContain(shape.operation);
    const page = await open(shape);
    const view = shape.view;

    expect(page.querySelector('[data-testid="unexplained"]')).toBeNull();
    expect(read(page.querySelector('[data-testid="summary"]'))).toBe(safe(shape.summary));

    const targets = section(page, 'Sobre qué actúa').flatMap((e) => [...e.querySelectorAll('li')]);
    expect(targets.length).toBe(view.targets?.length ?? 0);
    view.targets?.forEach((target, i) => {
      const expected = [
        ROLES[target.role!],
        KINDS[target.kind!],
        tidy(quoted(target.name!)),
        `— ${safe(target.path!)}`,
        ...(target.fileCount === undefined ? [] : [`(Archivos: ${target.fileCount})`]),
        ...(target.sizeBytes === undefined ? [] : [tidy(`(${formatBytes(target.sizeBytes)})`)]),
      ];
      expect(read(targets[i])).toBe(expected.join(' '));
    });

    const principal = section(page, 'A quién').map(read).join(' ');
    if (view.principal) {
      const p = view.principal;
      const after = !p.exists ? ' no existe' : p.displayName ? ` ${safe(p.displayName)}` : '';
      expect(principal).toBe(`${tidy(quoted(p.name))} (${PRINCIPALS[p.type]})${after}`);
    } else expect(principal).toBe('');

    const permissions = section(page, 'Permisos').map(read).join(' ');
    const list = (verb: string, actions?: readonly string[]) => (actions?.length ? [`${verb}: ${actions.map((a) => ACTIONS[a]).join(' ')}`] : []);
    expect(permissions).toBe([...list('Permite', view.permissions?.allow), ...list('Deniega', view.permissions?.deny)].join(' '));

    const content = section(page, 'Contenido que se escribirá').map(read).join(' ');
    if (view.content) {
      expect(content).toContain(`Tamaño: ${tidy(formatBytes(view.content.size!))}`);
      expect(content).toContain(`SHA-256: ${view.content.sha256}`);
      expect(content).toContain(safe(view.content.preview!));
      expect(content.includes('Es solo el principio')).toBe(view.content.previewTruncated);
    } else expect(content).toBe('');

    expect(section(page, 'Podrán leerlo además').flatMap((e) => [...e.querySelectorAll('li')]).map(read)).toEqual(
      (view.newReaders ?? []).map((r) => tidy(`${safe(r.userName)} ${safe(r.displayName ?? '')}`)),
    );
    expect(pairs(section(page, 'Detalles')[0] ?? null)).toEqual(safePairs(view.details ?? []));
    expect([...page.querySelectorAll('app-approval-view .dc-warning')].map(read)).toEqual((view.warnings ?? []).map(safe));

    const ai = page.querySelector('[data-testid="ai-text"]');
    expect(pairs(ai)).toEqual(safePairs(shape.aiText ?? []));
    expect(ai === null).toBe(!shape.aiText?.length);
  });

  it.each(shapes.map((s) => [s.name, s] as const))('%s: the dialog asks about its whole summary', async (_, shape) => {
    const page = await open(shape);
    page.querySelector<HTMLButtonElement>('[data-testid="approve"]')!.click();
    await settle(harness.fixture);

    expect(read(document.querySelector('#approval-dialog-message'))).toBe(safe(shape.summary));
    expect(document.querySelector('[data-testid="understood"]') !== null).toBe(shape.operation !== 'backup.create_job');
  });
});
