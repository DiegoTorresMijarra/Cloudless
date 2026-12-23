import { HttpErrorResponse } from '@angular/common/http';
import { DestroyRef, Injectable, inject } from '@angular/core';
import { firstValueFrom } from 'rxjs';
import { NodeApi, PathLookup } from '../../shared/api/node-api';
import { AppDialogs } from '../../shared/ui/app-dialogs';
import { AuthService } from '../auth/auth.service';
import { toApiError } from '../http/api-error';
import { ConflictData, ConflictDialog } from './conflict-dialog';
import { ConflictStatus, Decision, applyToAll, policyOf } from './conflicts';
import { Selection } from './dropped-items';
import { UploadQueue, UploadRequest } from './upload-queue';

const LOOKUP_BATCH = 1000;
const BUSY_ATTEMPTS = 5;

type Folder = { readonly id: string } | { readonly code: string | null; readonly status: number };

/** From what the user chose to the upload queue: asks for conflicts and creates the empty folders. */
@Injectable({ providedIn: 'root' })
export class UploadIntake {
  private readonly nodes = inject(NodeApi);
  private readonly queue = inject(UploadQueue);
  private readonly dialogs = inject(AppDialogs);
  private readonly auth = inject(AuthService);
  private last: Promise<unknown> = Promise.resolve();
  /** How many times «Cancelar todo» was pressed: what began before the last one goes no further. */
  private cancellations = 0;
  /** Selections not yet in the queue: it only warns before leaving for what it has. */
  private analysing = 0;
  private readonly warn = (event: BeforeUnloadEvent) => {
    if (this.auth.user()) event.preventDefault();
  };

  constructor() {
    inject(DestroyRef).onDestroy(() => window.removeEventListener('beforeunload', this.warn));
    this.queue.cancellations.subscribe(() => this.cancellations++);
  }

  add(parentId: string, selection: Selection): Promise<void> {
    const chosen = this.cancellations;
    this.analysing++;
    window.addEventListener('beforeunload', this.warn);
    return this.inTurn(() => this.intake(parentId, selection, () => this.cancellations !== chosen)).finally(() => {
      if (--this.analysing === 0) window.removeEventListener('beforeunload', this.warn);
    });
  }

  /** Asks again about a file whose name was taken (`name_conflict`). */
  resolve(key: string): Promise<void> {
    return this.inTurn(() => this.askAgain(key));
  }

  /** One selection after another, so there is never more than one conflict dialog. */
  private inTurn(task: () => Promise<void>): Promise<void> {
    const user = this.auth.user()?.id;
    // Signed out (or another user) while waiting: nothing of it goes on.
    const run = this.last.then(() => (this.auth.user()?.id === user ? task() : undefined));
    this.last = run.catch(() => {});
    return run;
  }

  private async intake(parentId: string, selection: Selection, cancelled: () => boolean): Promise<void> {
    if (cancelled()) return;
    const user = this.auth.user()?.id;
    const signedOut = () => this.auth.user()?.id !== user;
    const gone = () => signedOut() || cancelled();
    for (const path of selection.unreadable) this.queue.fail(parentId, path.normalize('NFC'), null, 0, $localize`No se ha podido leer`);

    const files = selection.files.map(({ path, file }) => ({ path: path.normalize('NFC'), file }));
    const choice: ConflictData['choice'] = { all: null };
    let closed = false;
    for (let start = 0; start < files.length; start += LOOKUP_BATCH) {
      const batch = files.slice(start, start + LOOKUP_BATCH);
      const results = await this.lookup(parentId, batch.map((f) => f.path), gone);
      if (gone()) return;

      const conflicts: { path: string; status: ConflictStatus }[] = [];
      const conflictAt = new Map<number, number>();
      batch.forEach(({ path }, i) => {
        const status = results?.[i]?.status;
        if (!status || status === 'missing') return;
        conflictAt.set(i, conflicts.length);
        conflicts.push({ path, status });
      });
      const decisions = new Map<number, Decision>();
      if (choice.all) applyToAll(conflicts.map((c) => c.status), decisions, choice.all);
      // Once a dialog is closed without deciding, it does not come back for the rest of the selection.
      if (!closed && decisions.size < conflicts.length) {
        await this.ask({ conflicts, decisions, choice });
        if (gone()) return;
        closed = decisions.size < conflicts.length;
      }

      let left = 0;
      const requests = batch.flatMap(({ path, file }, i): UploadRequest[] => {
        const conflict = conflictAt.get(i);
        if (conflict === undefined) return [{ file, path, namePolicy: 'FailIfExists' }];
        const decision = decisions.get(conflict);
        if (decision === 'addVersion' || decision === 'keepBoth') return [{ file, path, namePolicy: policyOf(decision) }];
        left++;
        return [];
      });
      if (left > 0) this.queue.skip(left);
      this.queue.add(parentId, requests);
    }
    await this.createFolders(parentId, selection.emptyFolders.map((path) => path.normalize('NFC')), signedOut, gone);
  }

  private async askAgain(key: string): Promise<void> {
    const item = this.queue.items().find((i) => i.key === key);
    if (item?.state !== 'conflict') return;
    const status = (await this.lookup(item.parentId, [item.name]))?.[0]?.status;
    if (!status || status === 'missing') return this.queue.retry(key, 'FailIfExists');
    const decisions = new Map<number, Decision>();
    await this.ask({ conflicts: [{ path: item.name, status }], decisions, choice: { all: null } });
    const decision = decisions.get(0);
    if (decision === 'skip') this.queue.drop(key);
    else if (decision) this.queue.retry(key, policyOf(decision));
  }

  private async ask(data: ConflictData): Promise<void> {
    await this.dialogs.open(ConflictDialog, { data, labelledBy: 'conflict-title' });
  }

  /** Null when it cannot be asked: the files go on with `FailIfExists` and the server has the last word. */
  private async lookup(nodeId: string, paths: readonly string[], gone?: () => boolean): Promise<readonly PathLookup[] | null> {
    try {
      return (await this.whenAllowed(() => firstValueFrom(this.nodes.pathLookup(nodeId, paths)), gone)).results;
    } catch {
      return null;
    }
  }

  /** The empty folders and the ones above them, level by level. */
  private async createFolders(parentId: string, empty: readonly string[], signedOut: () => boolean, gone: () => boolean): Promise<void> {
    const paths = new Set(
      empty.flatMap((path) => {
        const names = path.split('/');
        return names.map((_, i) => names.slice(0, i + 1).join('/'));
      }),
    );
    const ids = new Map<string, string>([['', parentId]]);
    const errors = new Map<string, { code: string | null; status: number }>();
    for (const path of [...paths].sort((a, b) => a.split('/').length - b.split('/').length)) {
      const cut = path.lastIndexOf('/');
      const above = path.slice(0, Math.max(cut, 0));
      const aboveId = ids.get(above);
      if (aboveId === undefined) {
        errors.set(path, errors.get(above)!);
        continue;
      }
      if (gone()) break;
      const folder = await this.folder(aboveId, path.slice(cut + 1), gone);
      if (signedOut()) return;
      if ('id' in folder) ids.set(path, folder.id);
      else errors.set(path, folder);
    }
    for (const path of gone() ? [] : empty) {
      const error = errors.get(path);
      if (error) this.queue.fail(parentId, path, error.code, error.status);
    }
    if (ids.size > 1) this.queue.completed.next(parentId);
  }

  /** Creates a folder; one that is already there serves as well. */
  private async folder(parentId: string, name: string, gone: () => boolean): Promise<Folder> {
    try {
      return { id: (await this.whenAllowed(() => firstValueFrom(this.nodes.createFolder(parentId, name)), gone)).id };
    } catch (error) {
      const problem = toApiError(error as HttpErrorResponse);
      if (problem.code === 'name_conflict') {
        const found = (await this.lookup(parentId, [name], gone))?.[0];
        if (found?.status === 'folder' && found.nodeId) return { id: found.nodeId };
      }
      return { code: problem.code ?? null, status: problem.status };
    }
  }

  /** Repeats a request refused for the moment: a rate limit as long as it lasts, a busy server a few times. */
  private async whenAllowed<T>(request: () => Promise<T>, gone?: () => boolean): Promise<T> {
    for (let attempt = 1; ; attempt++) {
      try {
        return await request();
      } catch (error) {
        const problem = toApiError(error as HttpErrorResponse);
        if (problem.status !== 429 && (problem.status !== 503 || attempt >= BUSY_ATTEMPTS)) throw error;
        await new Promise((resolve) => setTimeout(resolve, (problem.retryAfterSeconds ?? 2) * 1000));
        if (gone?.()) throw error;
      }
    }
  }
}
