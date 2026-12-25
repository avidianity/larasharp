import assert from 'node:assert/strict';
import Echo from 'laravel-echo';
import Pusher from 'pusher-js';

// Connects to a small server that only forwards what the redis driver published. The real client must read every channel.
const [port, expectedJson] = process.argv.slice(2);
if (!port || !expectedJson) {
  throw new Error('Usage: node redis-forward.mjs <port> <expectedJson>');
}

const echo = new Echo({
  broadcaster: 'reverb',
  Pusher,
  key: 'own-server',
  wsHost: '127.0.0.1',
  wsPort: Number(port),
  wssPort: Number(port),
  forceTLS: false,
  enabledTransports: ['ws', 'wss'],
  disableStats: true,
  authEndpoint: `http://127.0.0.1:${port}/broadcasting/auth`,
});

const within = (promise, label) => Promise.race([
  promise,
  new Promise((_, reject) => { setTimeout(() => reject(new Error(`Timed out waiting for: ${label}`)), 10000).unref(); }),
]);

let exitCode = 0;
try {
  const channels = { public: echo.channel('orders'), private: echo.private('orders'), encrypted: echo.encryptedPrivate('orders') };
  await Promise.all(Object.entries(channels).map(([name, channel]) => within(new Promise((resolve, reject) => {
    channel.subscribed(resolve);
    channel.error((error) => reject(new Error(`${name}: ${JSON.stringify(error)}`)));
  }), `subscription to ${name}`)));

  const received = Object.entries(channels).map(([name, channel]) => within(new Promise((resolve) => {
    channel.listen('.saved', resolve);
  }), `event on ${name}`));
  assert.equal((await fetch(`http://127.0.0.1:${port}/test/broadcast`, { method: 'POST' })).status, 200);
  for (const data of await Promise.all(received)) {
    assert.deepEqual(data, JSON.parse(expectedJson));
  }
} catch (error) {
  exitCode = 1;
  console.error(error);
}
echo.disconnect();
process.exit(exitCode);
