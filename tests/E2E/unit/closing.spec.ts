import { expect, test } from '@playwright/test';
import { createServer } from 'node:https';
import { connect, type AddressInfo } from 'node:net';
import { closer } from '../android/closing';

test('closes with a connection that has not finished its TLS handshake', async () => {
  const server = createServer(() => undefined);
  const close = closer(server);
  await new Promise<void>((resolve) => server.listen(0, '127.0.0.1', resolve));
  const accepted = new Promise((resolve) => server.once('connection', resolve));
  const phone = connect((server.address() as AddressInfo).port, '127.0.0.1');
  phone.on('error', () => undefined);
  try {
    await accepted;
    const outcome = await Promise.race([close().then(() => 'closed'), new Promise((resolve) => setTimeout(resolve, 3_000, 'still open'))]);
    expect(outcome).toBe('closed');
  } finally {
    phone.destroy();
  }
});
