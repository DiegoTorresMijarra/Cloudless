/** Messages exchanged between the tabs of the PWA about the session (never the refresh token). */
export type AuthTabMessage =
  | { readonly type: 'token'; readonly accessToken: string; readonly expiresAt: number }
  | { readonly type: 'token-request' }
  | { readonly type: 'signed-out' };

/** Same-origin channel between tabs. A tab never receives its own messages. */
export interface AuthTabChannel {
  post(message: AuthTabMessage): void;
  subscribe(listener: (message: AuthTabMessage) => void): void;
}

const CHANNEL_NAME = 'dc-auth';

/** `BroadcastChannel` when the browser has it; otherwise a channel that never reaches another tab. */
export function createBroadcastTabChannel(): AuthTabChannel {
  if (typeof BroadcastChannel === 'undefined') {
    return { post: () => undefined, subscribe: () => undefined };
  }
  const channel = new BroadcastChannel(CHANNEL_NAME);
  return {
    post: (message) => channel.postMessage(message),
    subscribe: (listener) => channel.addEventListener('message', (event: MessageEvent<AuthTabMessage>) => listener(event.data)),
  };
}
