import { readFileSync } from 'node:fs';
import type { IncomingMessage, ServerResponse } from 'node:http';
import { createServer, request } from 'node:https';
import { join } from 'node:path';

/** The paths on which the server asks for the protocol of a Device Session (ProtocolVersion.cs). */
const PROTOCOL_PATHS = /^\/(api\/backup\/(device|runs)|api\/uploads|uploads)(\/|\?|$)/;

export interface PhoneRequest {
  line: string;
  /** It says which protocol it speaks: the engine of the app, not its web. */
  engine: boolean;
  /** It carries no origin: it comes from the plugin or the engine, not from a web view. */
  native: boolean;
  refused: boolean;
  /** When it arrived, and when the server finished answering it. */
  at: number;
  answeredAt?: number;
}

/** One request caught on its way, so that a spec acts at that exact point of a Run instead of waiting a while. */
export interface Trap {
  /** `request`: it arrived and has not been sent on. `answer`: the server answered and the phone has nothing yet. */
  caught: Promise<void>;
  /** Sends a held request on; resolves when its answer has been delivered. */
  release(): Promise<void>;
}

export interface Proxy {
  port: number;
  requests: PhoneRequest[];
  /** From now on the protocol paths answer as a server whose minimum is `version`. */
  require(version: number): void;
  /**
   * Catches the next request of the engine that `matches`: held before the server sees it (`request`) or sent on with its
   * answer never delivered (`answer`). Only one at a time.
   */
  trap(point: 'request' | 'answer', matches: (line: string) => boolean): Trap;
  /**
   * The next request that `matches` still goes through; everything after it is dropped before the server sees it, until
   * `restore`. It is how a spec keeps a relaunched process from asking again while a grace of the server runs out.
   */
  cutAfter(matches: (request: PhoneRequest) => boolean): void;
  restore(): void;
  close(): Promise<void>;
}

/**
 * The server as seen by the phone, with TLS and the same certificate, able to ask for a newer protocol than the real one
 * speaks. Everything else goes through untouched.
 */
export async function startProxy(serverPort: number): Promise<Proxy> {
  const requests: PhoneRequest[] = [];
  let minimum = 1;
  let lastBefore: ((request: PhoneRequest) => boolean) | undefined;
  let cut = false;
  let armed: { point: 'request' | 'answer'; matches: (line: string) => boolean; caught(forward: () => Promise<void>): void } | undefined;

  const serve = (incoming: IncomingMessage, outgoing: ServerResponse) => {
    const spoken = incoming.headers['devicecloud-protocol'];
    const refused = spoken !== undefined && Number(spoken) < minimum && PROTOCOL_PATHS.test(incoming.url ?? '');
    const seen: PhoneRequest = { line: `${incoming.method} ${incoming.url?.split('?')[0]}`, engine: spoken !== undefined, native: incoming.headers.origin === undefined, refused, at: Date.now() };
    requests.push(seen);
    if (cut) {
      incoming.socket.destroy();
      return;
    }
    if (lastBefore?.(seen)) cut = true;
    if (refused) {
      incoming.resume();
      outgoing.writeHead(426, {
        'content-type': 'application/json',
        'devicecloud-protocol-min': String(minimum),
        'devicecloud-protocol-max': String(minimum),
        upgrade: `DeviceCloud-Protocol/${minimum}`,
      });
      outgoing.end(JSON.stringify({ code: 'protocol_unsupported', minimum, current: minimum }));
      return;
    }
    const trap = armed && seen.engine && armed.matches(seen.line) ? armed : undefined;
    if (trap) armed = undefined;
    const forward = (deliver: boolean) =>
      new Promise<void>((done) => {
        // Trusts the test authority through NODE_EXTRA_CA_CERTS (run.sh).
        const upstream = request(
          { host: 'localhost', port: serverPort, method: incoming.method, path: incoming.url, headers: incoming.headers },
          (answer) => {
            answer.on('end', () => (seen.answeredAt = Date.now()));
            if (!deliver) {
              answer.on('end', done).resume();
              return;
            }
            outgoing.writeHead(answer.statusCode!, answer.rawHeaders);
            // `close` also comes when the phone is gone and never takes it.
            outgoing.on('close', done);
            answer.pipe(outgoing);
          },
        );
        upstream.on('error', () => {
          outgoing.destroy();
          done();
        });
        incoming.pipe(upstream);
      });
    if (!trap) void forward(true);
    else if (trap.point === 'request') trap.caught(() => forward(true));
    else void forward(false).then(() => trap.caught(() => Promise.resolve()));
  };

  const pem = readFileSync(join(__dirname, '..', '.android', 'proxy.pem'));
  const server = createServer({ key: pem, cert: pem }, serve);
  // As Kestrel. The 5 s of Node close a connection the app still holds in its pool: its next request is lost.
  server.keepAliveTimeout = 130_000;
  server.headersTimeout = 135_000;
  await new Promise<void>((resolve) => server.listen(0, '127.0.0.1', resolve));
  const address = server.address();
  return {
    port: typeof address === 'object' && address ? address.port : 0,
    requests,
    require: (version) => (minimum = version),
    trap: (point, matches) => {
      let forward: () => Promise<void> = () => Promise.reject(new Error('nothing was caught'));
      const caught = new Promise<void>((resolve) => {
        armed = {
          point,
          matches,
          caught: (send) => {
            forward = send;
            resolve();
          },
        };
      });
      return { caught, release: () => forward() };
    },
    cutAfter: (matches) => (lastBefore = matches),
    restore: () => {
      lastBefore = undefined;
      cut = false;
    },
    close: () =>
      new Promise((resolve) => {
        server.close(() => resolve());
        server.closeAllConnections();
      }),
  };
}
