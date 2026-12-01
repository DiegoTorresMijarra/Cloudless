/* Test doubles shared by the auth specs. Not imported by application code. */
import { AuthTabChannel, AuthTabMessage } from './tab-channel';

export class MemoryStorage implements Storage {
  private readonly items = new Map<string, string>();

  get length(): number {
    return this.items.size;
  }

  clear(): void {
    this.items.clear();
  }

  getItem(key: string): string | null {
    return this.items.get(key) ?? null;
  }

  key(index: number): string | null {
    return [...this.items.keys()][index] ?? null;
  }

  removeItem(key: string): void {
    this.items.delete(key);
  }

  setItem(key: string, value: string): void {
    this.items.set(key, String(value));
  }

  /** Everything stored, to assert that no access token ever reaches it. */
  dump(): string {
    return JSON.stringify([...this.items.entries()]);
  }
}

/** Connects fake tabs like a `BroadcastChannel`: asynchronous delivery, never to the sender. */
export class FakeChannelHub {
  private readonly listeners = new Map<number, ((message: AuthTabMessage) => void)[]>();
  private next = 0;
  readonly sent: AuthTabMessage[] = [];

  /** `delayMs`: how late each message reaches the other tabs. */
  constructor(private readonly delayMs = 0) {}

  channel(): AuthTabChannel {
    const id = this.next++;
    this.listeners.set(id, []);
    return {
      post: (message) => {
        this.sent.push(message);
        const copy = structuredClone(message);
        for (const [other, listeners] of this.listeners) {
          if (other === id) continue;
          for (const listener of listeners) setTimeout(() => listener(copy), this.delayMs);
        }
      },
      subscribe: (listener) => this.listeners.get(id)!.push(listener),
    };
  }
}

export const flush = (ms = 0): Promise<void> => new Promise((resolve) => setTimeout(resolve, ms));
