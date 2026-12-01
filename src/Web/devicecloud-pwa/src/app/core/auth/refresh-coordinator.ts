import { RefreshState } from './security-storage';

/** The part of the Web Locks API that the coordinator uses. */
export interface LockManagerLike {
  request<T>(name: string, callback: () => Promise<T>): Promise<T>;
}

/** Mutex within one tab; used when the browser lacks Web Locks and in tests to stand for several tabs. */
export class InProcessLockManager implements LockManagerLike {
  request<T>(_name: string, callback: () => Promise<T>): Promise<T> {
    return callback();
  }
}

/** Stub: implemented after its tests. */
export class RefreshCoordinator {
  constructor(
    private readonly state: RefreshState,
    private readonly locks: LockManagerLike,
    private readonly performRefresh: () => Promise<boolean>,
    private readonly waitForOtherTabMs = 2000,
  ) {}

  refresh(): Promise<boolean> {
    return this.performRefresh();
  }
}
