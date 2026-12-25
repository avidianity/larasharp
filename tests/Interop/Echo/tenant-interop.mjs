import assert from 'node:assert/strict';
import dns from 'node:dns';
import Echo from 'laravel-echo';
import Pusher from 'pusher-js';

const [portRaw, port2Raw, appKey, otherKey] = process.argv.slice(2);
if (!portRaw || !port2Raw || !appKey) {
  throw new Error('Usage: node tenant-interop.mjs <port> <port2> <appKey> | <port> <port2> <keyOfAa> <keyOfBb>');
}

// With a key for each tenant, all clients use the host that the tenants share.
const SHARED = otherKey ? 'api.example.com' : null;
const keys = { aa: appKey, bb: otherKey ?? appKey };

// Every hostname of the test is this computer. The client then sends the real hostname of each tenant.
dns.lookup = (hostname, options, callback) => {
  const done = typeof options === 'function' ? options : callback;
  if (options?.all) {
    process.nextTick(done, null, [{ address: '127.0.0.1', family: 4 }]);
  } else {
    process.nextTick(done, null, '127.0.0.1', 4);
  }
};

const ports = [Number(portRaw), Number(port2Raw)];
const CENTRAL = 'admin.example.com';
const TIMEOUT_MS = 10000;
const CHANNELS = ['orders', 'private-orders', 'private-encrypted-orders', 'presence-orders'];
const clients = [];
const completed = [];

const delay = (ms) => new Promise((resolve) => setTimeout(resolve, ms));

async function waitFor(condition, label) {
  const deadline = Date.now() + TIMEOUT_MS;
  while (!condition()) {
    if (Date.now() > deadline) throw new Error(`Timed out waiting for: ${label}`);
    await delay(20);
  }
}

async function post(host, path, port = ports[0]) {
  const response = await fetch(`http://${host}:${port}${path}`, { method: 'POST' });
  await response.text();
  return response.status;
}

const command = async (name, tenant) => assert.equal(await post(CENTRAL, `/central/command/${name}/${tenant}`), 200);

/** Connects a user of a tenant, and records everything that the client sees. */
function connect(tenant, user, port) {
  const host = `${tenant}.example.com`;
  const wsHost = SHARED ?? host;
  const echo = new Echo({
    broadcaster: 'reverb',
    Pusher,
    key: keys[tenant],
    wsHost,
    wsPort: port,
    wssPort: port,
    forceTLS: false,
    enabledTransports: ['ws', 'wss'],
    disableStats: true,
    authEndpoint: `http://${wsHost}:${port}/broadcasting/auth`,
    namespace: false,
    auth: { headers: { 'X-Test-User': user, ...(SHARED && { 'X-Tenant': tenant }) } },
  });
  const client = { tenant, user, port, host, echo, events: [], members: new Set(), codes: [], connections: 0, frames: [] };
  const { connection } = echo.connector.pusher;
  connection.bind('connected', () => { client.connections += 1; });
  connection.bind('error', (error) => client.codes.push(error?.data?.code ?? error?.error?.data?.code));
  connection.bind('message', (message) => client.frames.push(message));

  const listen = (channel) => channel.listen('.saved', (event) => client.events.push(event.value));
  listen(echo.channel('orders'));
  client.private = listen(echo.private('orders'));
  client.encrypted = listen(echo.encryptedPrivate('orders'));
  client.presence = echo.join('orders')
    .here((members) => { client.members = new Set(members.map((member) => member.name)); })
    .joining((member) => client.members.add(member.name))
    .leaving((member) => client.members.delete(member.name));
  listen(client.presence);
  client.presence.listenForWhisper('typing', (event) => client.events.push(event.value));
  client.private.listenForWhisper('typing', (event) => client.events.push(event.value));
  client.ready = () => CHANNELS.every((name) => echo.connector.pusher.channel(name)?.subscribed);
  clients.push(client);
  return client;
}

/** Sends an event to every kind of channel, and checks that only the clients of its place see it. */
async function broadcast(host, expected, label, port) {
  for (const client of clients) client.events = [];
  for (const channel of CHANNELS) {
    assert.equal(await post(host, `${host === CENTRAL ? '/central' : ''}/broadcast/${channel}/${label}-${channel}`, port), 200);
  }
  await waitFor(() => expected.every((client) => client.events.length >= CHANNELS.length), label);
  await delay(200);
  for (const client of clients) {
    const values = expected.includes(client) ? CHANNELS.map((channel) => `${label}-${channel}`) : [];
    assert.deepEqual(client.events.toSorted(), values.toSorted(), `${client.host}:${client.port} after ${label}`);
  }
}

let failed = false;
try {
  // The same user and the same channel names in both tenants, on both servers.
  const [a1, a2, b1, b2] = [connect('aa', '7', ports[0]), connect('aa', '8', ports[1]), connect('bb', '7', ports[0]), connect('bb', '9', ports[1])];
  const ofA = [a1, a2];
  const ofB = [b1, b2];
  await waitFor(() => clients.every((client) => client.ready()), 'subscriptions');
  await broadcast(a1.host, ofA, 'of-a', ports[0]);
  await broadcast(b1.host, ofB, 'of-b', ports[1]);
  await broadcast(CENTRAL, [], 'of-central', ports[0]);
  completed.push('events');

  const hasMembers = (client, ...names) => client.members.size === names.length && names.every((name) => client.members.has(name));
  await waitFor(() => ofA.every((client) => hasMembers(client, 'aa 7', 'aa 8')), 'members of aa');
  await waitFor(() => ofB.every((client) => hasMembers(client, 'bb 7', 'bb 9')), 'members of bb');
  b2.echo.leave('orders');
  await waitFor(() => hasMembers(b1, 'bb 7'), 'bb 9 leaves');
  assert.ok(ofA.every((client) => hasMembers(client, 'aa 7', 'aa 8')), 'a member who leaves bb must not leave aa');
  completed.push('presence');

  for (const client of clients) client.events = [];
  a1.presence.whisper('typing', { value: 'presence' });
  a1.private.whisper('typing', { value: 'private' });
  await waitFor(() => a2.events.length === 2, 'whispers in aa');
  await delay(200);
  assert.deepEqual([a1, b1, b2].map((client) => client.events.length), [0, 0, 0]);
  completed.push('whispers');

  const plain = new Set(CHANNELS);
  for (const client of clients) {
    for (const frame of client.frames) {
      assert.ok(frame.channel === undefined || plain.has(frame.channel), `The client sees the name ${frame.channel}`);
    }
  }
  completed.push('names');

  await command('pause', 'aa');
  await waitFor(() => ofA.every((client) => client.codes.includes(4101)), 'close code 4101');
  await delay(4000);
  // On the shared host the first server also counts the one handshake of its client of bb.
  const handshakes = await fetch(`http://${CENTRAL}:${ports[0]}/central/handshakes/${SHARED ? 'api' : 'aa'}`);
  const attempts = Number(await handshakes.text()) - (SHARED ? 1 : 0);
  assert.ok(attempts >= 3 && attempts <= 8, `A client of a paused tenant tries again each second, but it made ${attempts}`);
  assert.ok(ofB.every((client) => client.connections === 1), 'the pause of aa must not close bb');
  await command('resume', 'aa');
  await waitFor(() => ofA.every((client) => client.connections === 2 && client.ready()), 'reconnect after the pause');
  await broadcast(a1.host, ofA, 'resumed', ports[1]);
  completed.push('pause');

  await command('close', 'aa');
  await waitFor(() => ofA.every((client) => client.codes.includes(4003)), 'close code 4003');
  await delay(1500);
  for (const client of ofA) {
    assert.equal(client.echo.connector.pusher.connection.state, 'disconnected');
    assert.equal(client.connections, 2, 'a client of a closed tenant must not connect again');
  }
  b2.echo.disconnect();
  clients.splice(clients.indexOf(b2), 1);
  await broadcast(b1.host, [b1], 'after-close', ports[1]);
  completed.push('close');

  console.log(JSON.stringify({ scenarios: completed }));
} catch (error) {
  failed = true;
  console.error(`Completed: ${completed.join(', ')}`);
  console.error(clients.map(({ host, port, codes, connections, echo, members }) => `${host}:${port} ${echo.connector.pusher.connection.state} ${connections} ${codes} [${[...members]}]`).join('\n'));
  console.error(error);
} finally {
  for (const { echo } of clients) echo.disconnect();
  await delay(50);
  process.exit(failed ? 1 : 0);
}
