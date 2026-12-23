import { DIALOG_DATA, DialogRef } from '@angular/cdk/dialog';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { signal } from '@angular/core';
import { ConnectivityService } from '../../core/connectivity/connectivity.service';
import { settle, text } from '../../features/form-testing';
import { FolderPicker, FolderPickerData } from './folder-picker';

describe('folder picker (issue 0155)', () => {
  let backend: HttpTestingController;
  let fixture: ComponentFixture<FolderPicker>;
  const close = vi.fn();
  const online = signal(true);

  const space = (id: string, name: string) => ({
    id,
    name,
    kind: 'shared',
    ownerUserId: null,
    rootNodeId: `r-${id}`,
    usage: { usedBytes: 0, quotaBytes: null, percent: null, reservedBytes: 0 },
  });
  const node = (id: string, name: string, kind = 'folder') => ({ id, name, kind, deviceId: null, updatedAt: '2026-03-05T09:07:00Z', current: null });
  const shared = (nodeId: string, spaceId: string, name: string, kind = 'folder') => ({
    nodeId,
    spaceId,
    name,
    kind,
    via: { type: 'user', id: 'me', name: 'me' },
    actions: ['read'],
  });

  const root = () => fixture.nativeElement as HTMLElement;
  const places = () => [...root().querySelectorAll<HTMLButtonElement>('[data-testid="picker-folder"]')];
  const names = () => places().map((b) => b.querySelector('[data-testid="picker-name"]')?.textContent?.trim());
  const confirm = () => root().querySelector<HTMLButtonElement>('[data-testid="picker-confirm"]')!;
  const enter = async (name: string) => {
    places().find((b) => b.textContent?.includes(name))!.click();
    await settle(fixture);
  };

  async function open(data: Partial<FolderPickerData>, spaces = [space('a', 'Alfa'), space('b', 'Beta')], items: unknown[] = []) {
    TestBed.configureTestingModule({
      providers: [
        provideHttpClient(),
        provideHttpClientTesting(),
        { provide: DIALOG_DATA, useValue: { title: 'Mover', confirmLabel: 'Mover aquí', ...data } },
        { provide: DialogRef, useValue: { close } },
        { provide: ConnectivityService, useValue: { online } },
      ],
    });
    backend = TestBed.inject(HttpTestingController);
    fixture = TestBed.createComponent(FolderPicker);
    fixture.autoDetectChanges();
    backend.expectOne('/api/spaces').flush(spaces);
    await settle(fixture);
    backend.expectOne('/api/me/shared').flush({ items, nextCursor: null });
    await settle(fixture);
  }

  async function flushFolder(id: string, children: unknown[], actions = ['read', 'write']) {
    backend.expectOne(`/api/nodes/${id}/permissions/mine`).flush({ actions });
    backend.expectOne((r) => r.url === `/api/nodes/${id}/children`).flush({ items: children, nextCursor: null });
    await settle(fixture);
  }

  beforeEach(() => {
    close.mockClear();
    online.set(true);
  });

  it('lists the Spaces and the folders shared with the caller, without repeating a root', async () => {
    await open({}, undefined, [shared('r-a', 'a', 'Alfa'), shared('s1', 'c', 'Viajes'), shared('f1', 'c', 'x.txt', 'file')]);
    expect(names()).toEqual(['Alfa', 'Beta', 'Viajes']);
    expect(confirm().disabled).toBe(true);
  });

  it('goes into folders (not files) and back, and resolves with the chosen folder', async () => {
    await open({});
    await enter('Alfa');
    await flushFolder('r-a', [node('d1', 'Docs'), node('f1', 'a.txt', 'file')]);
    expect(names()).toEqual(['Docs']);
    expect(text(fixture, '[data-testid="picker-location"]')).toBe('Alfa');

    await enter('Docs');
    await flushFolder('d1', []);
    root().querySelector<HTMLButtonElement>('[data-testid="picker-back"]')!.click();
    await settle(fixture);
    await flushFolder('r-a', [node('d1', 'Docs')]);
    await enter('Docs');
    await flushFolder('d1', []);

    confirm().click();
    expect(close).toHaveBeenCalledWith({ nodeId: 'd1', name: 'Docs', spaceId: 'a' });
  });

  it('asks for every page of children', async () => {
    await open({});
    await enter('Alfa');
    backend.expectOne('/api/nodes/r-a/permissions/mine').flush({ actions: ['write'] });
    backend
      .expectOne((r) => r.url === '/api/nodes/r-a/children' && r.params.get('cursor') === null)
      .flush({ items: [node('f1', 'a.txt', 'file')], nextCursor: 'c' });
    await settle(fixture);
    backend
      .expectOne((r) => r.url === '/api/nodes/r-a/children' && r.params.get('cursor') === 'c')
      .flush({ items: [node('d1', 'Docs')], nextCursor: null });
    await settle(fixture);
    expect(names()).toEqual(['Docs']);
  });

  it('cannot choose a folder without the required action, and says why', async () => {
    await open({});
    await enter('Alfa');
    await flushFolder('r-a', [], ['read']);
    expect(confirm().disabled).toBe(true);
    expect(root().textContent).toContain('No puedes elegir esta carpeta');
  });

  it('asks for the action the caller of the picker needs', async () => {
    await open({ action: 'token.issue' });
    await enter('Alfa');
    await flushFolder('r-a', [], ['token.issue']);
    expect(confirm().disabled).toBe(false);
  });

  it('offers only what the caller accepts, and not the current folder', async () => {
    await open(
      { offers: (f) => f.spaceId === 'a' && f.kind !== 'deviceroot', disabledId: 'r-a' },
      undefined,
      [shared('s1', 'b', 'Viajes')],
    );
    expect(names()).toEqual(['Alfa']);
    await enter('Alfa');
    await flushFolder('r-a', [node('d1', 'Docs'), node('dr', 'Móvil', 'deviceroot')]);
    expect(names()).toEqual(['Docs']);
    expect(confirm().disabled).toBe(true);
  });

  it('cannot confirm without connection', async () => {
    await open({});
    await enter('Alfa');
    await flushFolder('r-a', []);
    expect(confirm().disabled).toBe(false);
    online.set(false);
    await settle(fixture);
    expect(confirm().disabled).toBe(true);
  });
});
