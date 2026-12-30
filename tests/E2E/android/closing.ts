import type { Server } from 'node:https';

/**
 * How to close `server` for good. `closeAllConnections` only knows the connections that have finished their TLS handshake:
 * one still in it completes it afterwards, and a client that keeps using it keeps the server from ever closing.
 */
export function closer(server: Server): () => Promise<void> {
  return () =>
    new Promise((resolve) => {
      server.close(() => resolve());
      server.closeAllConnections();
    });
}
