import assert from 'node:assert/strict';
import dns from 'node:dns';
import Echo from 'laravel-echo';
import Pusher from 'pusher-js';

// Connects from a page of one tenant with the key of another one. The client must stop and not connect again and again.
const [port, key, origin] = process.argv.slice(2);
if (!port || !key || !origin) {
  throw new Error('Usage: node tenant-conflict.mjs <port> <key> <origin>');
}

dns.lookup = (hostname, options, callback) => {
  const done = typeof options === 'function' ? options : callback;
  if (options?.all) {
    process.nextTick(done, null, [{ address: '127.0.0.1', family: 4 }]);
  } else {
    process.nextTick(done, null, '127.0.0.1', 4);
  }
};

// A browser sends the origin of the page. Node has no page, so the socket gets the header here.
let handshakes = 0;
const Socket = Pusher.Runtime.getWebSocketAPI();
Pusher.Runtime.createWebSocket = (url) => {
  handshakes += 1;
  return new Socket(url, [], { headers: { Origin: origin } });
};

const codes = [];
const echo = new Echo({
  broadcaster: 'reverb',
  Pusher,
  key,
  wsHost: 'api.example.com',
  wsPort: Number(port),
  wssPort: Number(port),
  forceTLS: false,
  enabledTransports: ['ws', 'wss'],
  disableStats: true,
});
const { connection } = echo.connector.pusher;
connection.bind('error', (error) => codes.push(error?.data?.code ?? error?.error?.data?.code));

const deadline = Date.now() + 10000;
while (connection.state !== 'disconnected' && handshakes < 3 && Date.now() < deadline) {
  await new Promise((resolve) => setTimeout(resolve, 20));
}

let exitCode = 0;
try {
  assert.deepEqual({ state: connection.state, handshakes, codes }, { state: 'disconnected', handshakes: 1, codes: [4001] });
} catch (error) {
  exitCode = 1;
  console.error(error);
}
echo.disconnect();
process.exit(exitCode);
