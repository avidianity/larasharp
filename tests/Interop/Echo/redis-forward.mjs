import assert from 'node:assert/strict';
import Echo from 'laravel-echo';
import Pusher from 'pusher-js';

// Connects one client for each tenant to a small server that forwards what the redis driver published.
// Every client must read all channels, and only the events of its own tenant.
const [port, payloadsJson] = process.argv.slice(2);
if (!port || !payloadsJson) {
  throw new Error('Usage: node redis-forward.mjs <port> <payloads by tenant as JSON>');
}
const payloads = JSON.parse(payloadsJson);

const connect = (tenant) => new Echo({
  broadcaster: 'reverb',
  Pusher,
  key: tenant,
  wsHost: '127.0.0.1',
  wsPort: Number(port),
  wssPort: Number(port),
  forceTLS: false,
  enabledTransports: ['ws', 'wss'],
  disableStats: true,
  authEndpoint: `http://127.0.0.1:${port}/broadcasting/auth?tenant=${tenant}`,
});

const within = (promise, label) => Promise.race([
  promise,
  new Promise((_, reject) => { setTimeout(() => reject(new Error(`Timed out waiting for: ${label}`)), 10000).unref(); }),
]);

const clients = [];
let exitCode = 0;
try {
  const received = [];
  for (const tenant of Object.keys(payloads)) {
    const echo = connect(tenant);
    clients.push(echo);
    const channels = { public: echo.channel('orders'), private: echo.private('orders'), encrypted: echo.encryptedPrivate('orders') };
    await Promise.all(Object.entries(channels).map(([name, channel]) => within(new Promise((resolve, reject) => {
      channel.subscribed(resolve);
      channel.error((error) => reject(new Error(`${tenant} ${name}: ${JSON.stringify(error)}`)));
    }), `subscription of ${tenant} to ${name}`)));

    // The first event of each client is compared, so an event of a tenant that broadcast earlier fails the check.
    received.push(...Object.entries(channels).map(([name, channel]) => within(new Promise((resolve) => {
      channel.listen('.saved', (data) => resolve({ tenant, data }));
    }), `event of ${tenant} on ${name}`)));
  }

  for (const tenant of Object.keys(payloads)) {
    assert.equal((await fetch(`http://127.0.0.1:${port}/test/broadcast?tenant=${tenant}`, { method: 'POST' })).status, 200);
  }
  for (const { tenant, data } of await Promise.all(received)) {
    assert.deepEqual(data, payloads[tenant]);
  }
} catch (error) {
  exitCode = 1;
  console.error(error);
}
clients.forEach((echo) => echo.disconnect());
process.exit(exitCode);
