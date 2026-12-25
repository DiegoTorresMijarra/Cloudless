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
  refused: boolean;
}

export interface Proxy {
  port: number;
  requests: PhoneRequest[];
  /** From now on the protocol paths answer as a server whose minimum is `version`. */
  require(version: number): void;
  close(): Promise<void>;
}

/**
 * The server as seen by the phone, with TLS and the same certificate, able to ask for a newer protocol than the real one
 * speaks. Everything else goes through untouched.
 */
export async function startProxy(serverPort: number): Promise<Proxy> {
  const requests: PhoneRequest[] = [];
  let minimum = 1;

  const serve = (incoming: IncomingMessage, outgoing: ServerResponse) => {
    const spoken = incoming.headers['devicecloud-protocol'];
    const refused = spoken !== undefined && Number(spoken) < minimum && PROTOCOL_PATHS.test(incoming.url ?? '');
    requests.push({ line: `${incoming.method} ${incoming.url?.split('?')[0]}`, engine: spoken !== undefined, refused });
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
    // Trusts the test authority through NODE_EXTRA_CA_CERTS (run.sh).
    const upstream = request(
      { host: 'localhost', port: serverPort, method: incoming.method, path: incoming.url, headers: incoming.headers },
      (answer) => {
        outgoing.writeHead(answer.statusCode!, answer.rawHeaders);
        answer.pipe(outgoing);
      },
    );
    upstream.on('error', () => outgoing.destroy());
    incoming.pipe(upstream);
  };

  const pem = readFileSync(join(__dirname, '..', '.android', 'proxy.pem'));
  const server = createServer({ key: pem, cert: pem }, serve);
  await new Promise<void>((resolve) => server.listen(0, '127.0.0.1', resolve));
  const address = server.address();
  return {
    port: typeof address === 'object' && address ? address.port : 0,
    requests,
    require: (version) => (minimum = version),
    close: () =>
      new Promise((resolve) => {
        server.close(() => resolve());
        server.closeAllConnections();
      }),
  };
}
