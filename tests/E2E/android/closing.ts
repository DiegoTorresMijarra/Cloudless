import type { Server } from 'node:https';
import type { Socket } from 'node:net';

/**
 * How to close `server` for good. `closeAllConnections` only knows the connections that have finished their TLS handshake:
 * one still in it completes it afterwards, and a client that keeps using it keeps the server from ever closing. So it follows the
 * connections from the moment they are accepted: call it before `listen`.
 */
export function closer(server: Server): () => Promise<void> {
  const open = new Set<Socket>();
  server.on('connection', (socket: Socket) => {
    open.add(socket);
    socket.on('close', () => open.delete(socket));
  });
  return () =>
    new Promise((resolve) => {
      server.close(() => resolve());
      for (const socket of open) socket.destroy();
    });
}
