import { readFileSync } from 'node:fs';
import type { IncomingMessage, ServerResponse } from 'node:http';
import { createServer, request } from 'node:https';
import { join } from 'node:path';

/**
 * A TLS proxy between the phone and the server that remembers the tokens the server hands out, so that the group «security»
 * can look for them in what the app keeps. They stay in this process: never written, logged or put in an assertion message.
 */
export interface TokenProxy {
  port: number;
  /** Tokens of the Device Session: the engine asks for them without an `Origin`. */
  device: Set<string>;
  /** Tokens of the session of the PWA: the WebView sends its `Origin`. */
  web: Set<string>;
  close(): Promise<void>;
}

export async function startTokenProxy(serverPort: number): Promise<TokenProxy> {
  const device = new Set<string>();
  const web = new Set<string>();

  const serve = (incoming: IncomingMessage, outgoing: ServerResponse) => {
    const grant = incoming.method === 'POST' && incoming.url?.split('?')[0] === '/connect/token';
    const headers = { ...incoming.headers };
    if (grant) delete headers['accept-encoding'];
    const upstream = request({ host: 'localhost', port: serverPort, method: incoming.method, path: incoming.url, headers }, (answer) => {
      outgoing.writeHead(answer.statusCode!, answer.rawHeaders);
      if (grant) {
        const chunks: Buffer[] = [];
        answer.on('data', (chunk: Buffer) => chunks.push(chunk));
        answer.on('end', () => {
          if (answer.statusCode !== 200) return;
          const body = JSON.parse(Buffer.concat(chunks).toString()) as { access_token?: string; refresh_token?: string };
          for (const token of [body.access_token, body.refresh_token]) if (token) (headers.origin ? web : device).add(token);
        });
      }
      answer.pipe(outgoing);
    });
    upstream.on('error', () => outgoing.destroy());
    incoming.pipe(upstream);
  };

  // The certificate of the server of the tests, trusted through NODE_EXTRA_CA_CERTS (run.sh).
  const pem = readFileSync(join(__dirname, '..', '.android', 'proxy.pem'));
  const server = createServer({ key: pem, cert: pem }, serve);
  // As Kestrel: Node closes an idle connection after 5 s, and the phone would send its next request on a dead one.
  server.keepAliveTimeout = 130_000;
  server.headersTimeout = 135_000;
  await new Promise<void>((resolve) => server.listen(0, '127.0.0.1', resolve));
  const address = server.address();
  return {
    port: typeof address === 'object' && address ? address.port : 0,
    device,
    web,
    close: () =>
      new Promise((resolve) => {
        server.close(() => resolve());
        server.closeAllConnections();
      }),
  };
}
