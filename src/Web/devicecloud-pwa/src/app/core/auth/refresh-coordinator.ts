import { RefreshState } from './security-storage';

/** The part of the Web Locks API that the coordinator uses. */
export interface LockManagerLike {
  request<T>(name: string, callback: () => Promise<T>): Promise<T>;
}

/** Runs the callback directly: within one tab the coordinator already shares the refresh in flight. */
export class InProcessLockManager implements LockManagerLike {
  request<T>(_name: string, callback: () => Promise<T>): Promise<T> {
    return callback();
  }
}

/** Web Locks when the browser has them (every supported browser); otherwise one tab at a time is not guaranteed. */
export function browserLocks(): LockManagerLike {
  const locks = typeof navigator !== 'undefined' ? navigator.locks : undefined;
  if (!locks) return new InProcessLockManager();
  return { request: (name, callback) => locks.request(name, { mode: 'exclusive' }, callback) };
}

const LOCK_NAME = 'dc-auth-refresh';

/**
 * Redeems the refresh token at most once across every tab (pwa.md section 4; `RefreshReuseLeeway` = 0 for Pwa
 * Sessions, so a second redemption of the same token would revoke the Session):
 * - calls of the same tab share the refresh in flight;
 * - tabs queue on a Web Lock; inside it, a tab that finds a token renewed by another tab uses it instead of
 *   redeeming the rotated refresh token again;
 * - before redeeming, a tab asks the others for their access token (`askOtherTabsMs`), because its localStorage can
 *   still hold the refresh token that another tab has just rotated.
 */
export class RefreshCoordinator {
  private inFlight: Promise<boolean> | null = null;

  constructor(
    private readonly state: RefreshState,
    private readonly locks: LockManagerLike,
    private readonly performRefresh: () => Promise<boolean>,
    private readonly waitForOtherTabMs = 2000,
    private readonly askOtherTabsMs = 150,
  ) {}

  refresh(): Promise<boolean> {
    this.inFlight ??= this.run().finally(() => (this.inFlight = null));
    return this.inFlight;
  }

  private async run(): Promise<boolean> {
    const accessBefore = this.state.accessToken()?.value ?? null;
    const refreshBefore = this.state.refreshToken();
    try {
      return await this.locks.request(LOCK_NAME, async () => {
        const current = this.state.accessToken();
        if (current && current.value !== accessBefore && current.expiresAt > Date.now()) return true;

        const refreshToken = this.state.refreshToken();
        if (!refreshToken) return false;
        if (refreshToken !== refreshBefore && (await this.state.waitForAccessToken(accessBefore, this.waitForOtherTabMs))) {
          return true;
        }
        // localStorage may not show yet a refresh token rotated by another tab (Chromium propagates it between tab
        // processes asynchronously): a tab that has just refreshed hands over its access token instead.
        if (await this.state.requestTokenFromOtherTabs(this.askOtherTabsMs)) return true;
        return await this.performRefresh();
      });
    } catch {
      return false;
    }
  }
}
