import assert from 'node:assert/strict';
import Echo from 'laravel-echo';
import Pusher from 'pusher-js';

const [baseUrl, wsHost, wsPortRaw, appKey, broadcaster, baseUrl2, wsHost2, wsPort2Raw] = process.argv.slice(2);
if (!baseUrl || !wsHost || !wsPortRaw || !appKey || !broadcaster) {
  throw new Error('Usage: node echo-interop.mjs <baseUrl> <wsHost> <wsPort> <appKey> <reverb|pusher> [baseUrl2 wsHost2 wsPort2]');
}

const wsPort = Number(wsPortRaw);
const wsPort2 = wsPort2Raw ? Number(wsPort2Raw) : null;
const TIMEOUT_MS = 8000;
const instances = [];

function withTimeout(promise, label, ms = TIMEOUT_MS) {
  let timer;
  const timeout = new Promise((_, reject) => {
    timer = setTimeout(() => reject(new Error(`Timed out after ${ms}ms waiting for: ${label}`)), ms);
  });
  return Promise.race([promise, timeout]).finally(() => clearTimeout(timer));
}

function deferred() {
  let resolve;
  let reject;
  const promise = new Promise((res, rej) => {
    resolve = res;
    reject = rej;
  });
  return { promise, resolve, reject };
}

function delay(ms) {
  return new Promise((resolve) => setTimeout(resolve, ms));
}

function createEcho({ key = appKey, bearerToken = 'token-alice', extraHeaders = {}, namespace = 'App.Events', authorizer = undefined, authEndpoint = `${baseUrl}/broadcasting/auth`, host = wsHost, port = wsPort } = {}) {
  const options = {
    broadcaster,
    Pusher,
    key,
    wsHost: host,
    wsPort: port,
    wssPort: port,
    forceTLS: false,
    enabledTransports: ['ws', 'wss'],
    disableStats: true,
    authEndpoint,
    bearerToken,
    namespace,
    auth: { headers: { ...extraHeaders } },
  };
  if (broadcaster === 'pusher') options.cluster = 'mt1';
  if (authorizer) options.authorizer = authorizer;
  const echo = new Echo(options);
  instances.push(echo);
  return echo;
}

function waitForConnected(echo, label) {
  const pusher = echo.connector.pusher;
  if (pusher.connection.state === 'connected' && echo.socketId()) {
    return Promise.resolve(echo.socketId());
  }
  const d = deferred();
  const onConnected = () => {
    pusher.connection.unbind('connected', onConnected);
    d.resolve(echo.socketId());
  };
  pusher.connection.bind('connected', onConnected);
  return withTimeout(d.promise, label);
}

function waitForSubscribed(channel, label) {
  const d = deferred();
  channel.subscribed(() => d.resolve());
  channel.error((err) => d.reject(new Error(`${label} failed: ${JSON.stringify(err)}`)));
  return withTimeout(d.promise, label);
}

function waitForRawMessage(echo, predicate, label) {
  const d = deferred();
  const pusher = echo.connector.pusher;
  const onMessage = (msg) => {
    if (predicate(msg)) {
      pusher.connection.unbind('message', onMessage);
      d.resolve(msg);
    }
  };
  pusher.connection.bind('message', onMessage);
  return withTimeout(d.promise, label);
}

async function postJson(path, body, headers = {}) {
  const response = await fetch(`${baseUrl}${path}`, {
    method: 'POST',
    headers: { 'Content-Type': 'application/json', ...headers },
    body: JSON.stringify(body),
  });
  assert.equal(response.status, 200, `POST ${path} returned HTTP ${response.status}`);
  return response.json();
}

async function getJson(path) {
  const response = await fetch(`${baseUrl}${path}`);
  assert.equal(response.status, 200, `GET ${path} returned HTTP ${response.status}`);
  return response.json();
}

async function broadcastAndReceive(channel, listenName, requestBody, label) {
  const received = deferred();
  channel.listen(listenName, (payload) => received.resolve(payload));
  await postJson('/test/broadcast', requestBody);
  return withTimeout(received.promise, label);
}

async function broadcastAndExpectOnly(receiverChannel, excludedChannel, listenName, requestBody, headers, label) {
  let excludedSawEvent = false;
  excludedChannel.listen(listenName, () => {
    excludedSawEvent = true;
  });
  const received = deferred();
  receiverChannel.listen(listenName, (payload) => received.resolve(payload));
  await postJson('/test/broadcast', requestBody, headers);
  const payload = await withTimeout(received.promise, label);
  await delay(250);
  assert.equal(excludedSawEvent, false, `excluded client must not receive ${label}`);
  return payload;
}

const completed = [];
let failed = false;

try {
  // 1. Public channel + Unicode + namespace handling.
  const alice = createEcho({ bearerToken: 'token-alice', extraHeaders: { 'X-Custom-Auth': 'expected-value' }, namespace: false });
  const bob = createEcho({ bearerToken: 'token-bob', namespace: 'App.Events' });

  const aliceSocketId = await waitForConnected(alice, 'alice connected');
  const bobSocketId = await waitForConnected(bob, 'bob connected');
  assert.notEqual(aliceSocketId, bobSocketId);

  const alicePublic = alice.channel('news');
  const bobPublic = bob.channel('news');
  await Promise.all([
    waitForSubscribed(alicePublic, 'alice public news'),
    waitForSubscribed(bobPublic, 'bob public news'),
  ]);

  const publicDotEvent = deferred();
  const publicDefaultNameEvent = deferred();
  bobPublic.listen('.breaking.news', (payload) => publicDotEvent.resolve(payload));
  alicePublic.listen('OrderShipped', (payload) => publicDefaultNameEvent.resolve(payload));

  await postJson('/test/broadcast', { channel: 'news', event: 'breaking.news', payload: { headline: 'héllo 世界 🚀' } });
  assert.equal((await withTimeout(publicDotEvent.promise, 'public .breaking.news')).headline, 'héllo 世界 🚀');

  await postJson('/test/broadcast', { channel: 'news', orderId: 'ORD-1', useEvent: true });
  assert.equal((await withTimeout(publicDefaultNameEvent.promise, 'public OrderShipped')).OrderId, 'ORD-1');
  completed.push('public');

  // 2. toOthers (X-Socket-ID exclusion).
  const othersPayload = await broadcastAndExpectOnly(
    bobPublic,
    alicePublic,
    '.others.ping',
    { channel: 'news', event: 'others.ping', payload: { from: 'alice' }, toOthers: true },
    { 'X-Socket-ID': aliceSocketId },
    'toOthers delivery to bob',
  );
  assert.equal(othersPayload.from, 'alice');
  completed.push('toOthers');

  // 3. Private channel with bearerToken + custom auth headers.
  const alicePrivate = alice.private('orders.42');
  const bobPrivate = bob.private('orders.42');
  const aliceHeaderPrivate = alice.private('header-check');
  await Promise.all([
    waitForSubscribed(alicePrivate, 'alice private orders.42'),
    waitForSubscribed(bobPrivate, 'bob private orders.42'),
    waitForSubscribed(aliceHeaderPrivate, 'alice private header-check'),
  ]);

  const orderUpdated = await broadcastAndReceive(
    alicePrivate,
    '.order.updated',
    { channel: 'private-orders.42', event: 'order.updated', payload: { status: 'paid' } },
    'private order.updated',
  );
  assert.equal(orderUpdated.status, 'paid');
  completed.push('private');

  // 4. Whisper on private channel.
  let aliceReceivedOwnWhisper = false;
  alicePrivate.listenForWhisper('typing', () => {
    aliceReceivedOwnWhisper = true;
  });
  const bobWhisper = deferred();
  bobPrivate.listenForWhisper('typing', (payload) => bobWhisper.resolve(payload));
  alicePrivate.whisper('typing', { name: 'Alice', note: 'typing...' });
  const whisperPayload = await withTimeout(bobWhisper.promise, 'whisper delivery to bob');
  assert.equal(whisperPayload.name, 'Alice');
  assert.equal(whisperPayload.note, 'typing...');
  await delay(200);
  assert.equal(aliceReceivedOwnWhisper, false, 'sender should not receive own whisper');
  completed.push('whisper');

  // 5. Encrypted private channel (tweetnacl decryption).
  const aliceEncrypted = alice.encryptedPrivate('vault.7');
  await waitForSubscribed(aliceEncrypted, 'alice encrypted vault.7');
  const decrypted = await broadcastAndReceive(
    aliceEncrypted,
    '.vault.secret',
    { channel: 'private-encrypted-vault.7', event: 'vault.secret', payload: { secret: 'sécure 秘密 🔐', amount: 42 } },
    'encrypted vault.secret',
  );
  assert.equal(decrypted.secret, 'sécure 秘密 🔐');
  assert.equal(decrypted.amount, 42);
  completed.push('private-encrypted');

  // 6. Presence channel: here, multiple tabs for same user, joining, leaving.
  const aliceHere = deferred();
  const aliceJoining = deferred();
  const aliceLeaving = deferred();
  let aliceJoiningCount = 0;

  alice.join('chat.lobby')
    .here((members) => aliceHere.resolve(members))
    .joining((member) => {
      aliceJoiningCount += 1;
      aliceJoining.resolve(member);
    })
    .leaving((member) => aliceLeaving.resolve(member));

  const initialMembers = await withTimeout(aliceHere.promise, 'alice presence here');
  assert.equal(initialMembers.length, 1);
  assert.equal(initialMembers[0].name, 'Alice');

  const aliceTab2 = createEcho({ bearerToken: 'token-alice' });
  await waitForConnected(aliceTab2, 'aliceTab2 connected');
  const aliceTab2Here = deferred();
  aliceTab2.join('chat.lobby').here((members) => aliceTab2Here.resolve(members));
  assert.equal((await withTimeout(aliceTab2Here.promise, 'aliceTab2 presence here')).length, 1);
  await delay(200);
  assert.equal(aliceJoiningCount, 0, 'second tab for same user must not fire joining');

  const bobHere = deferred();
  let bobSawAliceLeave = false;
  bob.join('chat.lobby')
    .here((members) => bobHere.resolve(members))
    .leaving(() => {
      bobSawAliceLeave = true;
    });
  assert.equal((await withTimeout(bobHere.promise, 'bob presence here')).length, 2);
  assert.equal((await withTimeout(aliceJoining.promise, 'alice sees bob joining')).name, 'Bob');

  aliceTab2.leave('chat.lobby');
  await delay(250);
  assert.equal(bobSawAliceLeave, false, 'closing one of two tabs must not emit leaving');

  // Presence whisper carries top-level user_id from server's authenticated member.
  const bobPresenceWhisper = deferred();
  const bobRawPresenceWhisper = waitForRawMessage(
    bob,
    (msg) => msg.channel === 'presence-chat.lobby' && msg.event === 'client-presence-typing',
    'raw presence whisper user_id',
  );
  bob.join('chat.lobby').listenForWhisper('presence-typing', (payload) => bobPresenceWhisper.resolve(payload));
  alice.join('chat.lobby').whisper('presence-typing', { text: 'hello presence' });
  assert.equal((await withTimeout(bobPresenceWhisper.promise, 'presence whisper delivery')).text, 'hello presence');
  assert.equal((await bobRawPresenceWhisper).user_id, '101');

  bob.leave('chat.lobby');
  assert.equal((await withTimeout(aliceLeaving.promise, 'alice sees bob leaving')).name, 'Bob');
  completed.push('presence');

  // 6a. Concurrent presence joins and leaves with real pusher-js.
  const concurrentCount = 16;
  const leavingCount = 4;
  const concurrentClients = [];
  for (let i = 0; i < concurrentCount; i += 1) {
    const id = String(1000 + i);
    concurrentClients.push({
      id,
      echo: createEcho({ bearerToken: `token-user-${id}` }),
      hereIds: null,
      members: new Set(),
      duplicateJoins: 0,
      hereDone: deferred(),
    });
  }
  await Promise.all(concurrentClients.map((c) => waitForConnected(c.echo, `concurrent ${c.id} connected`)));
  for (const c of concurrentClients) {
    c.echo.join('chat.concurrent')
      .here((members) => {
        c.hereIds = new Set(members.map((m) => String(m.id)));
        c.members = new Set(c.hereIds);
        c.hereDone.resolve();
      })
      .joining((member) => {
        const mid = String(member.id);
        if (c.members.has(mid)) c.duplicateJoins += 1;
        c.members.add(mid);
      })
      .leaving((member) => {
        c.members.delete(String(member.id));
      });
  }
  await Promise.all(concurrentClients.map((c) => withTimeout(c.hereDone.promise, `concurrent ${c.id} here`)));
  for (let i = 0; i < leavingCount; i += 1) {
    concurrentClients[i].echo.leave('chat.concurrent');
  }
  const expectedConcurrent = new Set(concurrentClients.slice(leavingCount).map((c) => c.id));
  const settleDeadline = Date.now() + 5000;
  while (Date.now() < settleDeadline) {
    const settled = concurrentClients.slice(leavingCount).every(
      (c) => c.members.size === expectedConcurrent.size && [...expectedConcurrent].every((id) => c.members.has(id)),
    );
    if (settled) break;
    await delay(25);
  }
  for (const c of concurrentClients.slice(leavingCount)) {
    assert.equal(c.duplicateJoins, 0, `client ${c.id} saw duplicate joining events`);
    const missing = [...expectedConcurrent].filter((id) => !c.members.has(id));
    const ghosts = [...c.members].filter((id) => !expectedConcurrent.has(id));
    assert.deepEqual(missing, [], `client ${c.id} missing members: ${missing.join(',')}`);
    assert.deepEqual(ghosts, [], `client ${c.id} ghost members: ${ghosts.join(',')}`);
  }
  for (const c of concurrentClients) {
    c.echo.disconnect();
  }
  completed.push('concurrent-presence');

  // 6b. Numeric presence IDs (user_id serialized as JSON number).
  const aliceNum = createEcho({ bearerToken: 'token-alice', authEndpoint: `${baseUrl}/test/numeric-presence-auth` });
  const bobNum = createEcho({ bearerToken: 'token-bob', authEndpoint: `${baseUrl}/test/numeric-presence-auth` });
  await Promise.all([
    waitForConnected(aliceNum, 'aliceNum connected'),
    waitForConnected(bobNum, 'bobNum connected'),
  ]);
  const aliceNumHere = deferred();
  const aliceNumJoining = deferred();
  const aliceNumLeaving = deferred();
  aliceNum.join('chat.numeric')
    .here((members) => aliceNumHere.resolve(members))
    .joining((member) => aliceNumJoining.resolve(member))
    .leaving((member) => aliceNumLeaving.resolve(member));
  const numInitial = await withTimeout(aliceNumHere.promise, 'aliceNum presence here');
  assert.equal(numInitial.length, 1);
  assert.equal(numInitial[0].id, 101);
  assert.equal(numInitial[0].name, 'Alice');

  const bobNumHere = deferred();
  bobNum.join('chat.numeric').here((members) => bobNumHere.resolve(members));
  assert.equal((await withTimeout(bobNumHere.promise, 'bobNum presence here')).length, 2);
  const joinedNum = await withTimeout(aliceNumJoining.promise, 'aliceNum sees bob joining');
  assert.equal(joinedNum.id, 202);
  assert.equal(joinedNum.name, 'Bob');

  const bobNumRawWhisper = waitForRawMessage(
    bobNum,
    (msg) => msg.channel === 'presence-chat.numeric' && msg.event === 'client-num-ping',
    'numeric presence whisper user_id',
  );
  aliceNum.join('chat.numeric').whisper('num-ping', { ok: true });
  assert.equal((await bobNumRawWhisper).user_id, '101');

  bobNum.leave('chat.numeric');
  assert.equal((await withTimeout(aliceNumLeaving.promise, 'aliceNum sees bob leaving')).id, 202);
  completed.push('numeric-presence');

  // 7. Auth failures: HTTP 403 and server-side pusher:subscription_error.
  const httpAuthErr = deferred();
  alice.private('orders.999').error((err) => httpAuthErr.resolve(err));
  const authErrorPayload = await withTimeout(httpAuthErr.promise, 'HTTP 403 auth error');
  assert.equal(authErrorPayload.type, 'AuthError');
  assert.equal(authErrorPayload.status, 403);

  const serverRejectClient = createEcho({
    bearerToken: 'token-alice',
    authorizer: () => ({
      authorize: (_socketId, callback) => {
        callback(null, { auth: `${appKey}:${'0'.repeat(64)}` });
      },
    }),
  });
  await waitForConnected(serverRejectClient, 'serverRejectClient connected');
  const serverSubErr = deferred();
  serverRejectClient.private('orders.42').error((err) => serverSubErr.resolve(err));
  const serverErrPayload = await withTimeout(serverSubErr.promise, 'server-side pusher:subscription_error');
  assert.equal(serverErrPayload.type, 'AuthError');
  assert.equal(serverErrPayload.code, 4009);
  completed.push('auth-failure');

  // 7b. Oversized presence auth (413) gives normal subscription error without reconnect loop;
  //     oversized WebSocket frame closes with 4301 (refused) without infinite retry.
  const oversizedAuthErr = deferred();
  alice.join('oversized.room').error((err) => oversizedAuthErr.resolve(err));
  const oversizedErrPayload = await withTimeout(oversizedAuthErr.promise, 'oversized presence 413 error');
  assert.equal(oversizedErrPayload.type, 'AuthError');
  assert.equal(oversizedErrPayload.status, 413);
  assert.equal(alice.socketId(), aliceSocketId, 'oversized auth error must not disconnect client');

  const oversizedClient = createEcho({ bearerToken: 'token-alice' });
  let oversizedConnectCount = 0;
  oversizedClient.connector.pusher.connection.bind('connected', () => {
    oversizedConnectCount += 1;
  });
  await waitForConnected(oversizedClient, 'oversizedClient connected');
  const oversizedPrivate = oversizedClient.private('orders.42');
  await waitForSubscribed(oversizedPrivate, 'oversizedClient subscribed private orders.42');
  const oversizedCloseCode = deferred();
  const oversizedDisconnected = deferred();
  oversizedClient.connector.pusher.connection.bind('error', (err) => {
    const code = err?.data?.code ?? err?.error?.data?.code;
    if (code === 4301) oversizedCloseCode.resolve(code);
  });
  oversizedClient.connector.pusher.connection.bind('disconnected', () => oversizedDisconnected.resolve());
  oversizedPrivate.whisper('too-big', { blob: 'x'.repeat(5000) });
  assert.equal(await withTimeout(oversizedCloseCode.promise, 'oversized frame 4301 close code'), 4301);
  await withTimeout(oversizedDisconnected.promise, 'oversized client disconnected');
  await delay(1500);
  assert.equal(oversizedClient.connector.pusher.connection.state, 'disconnected');
  assert.equal(oversizedConnectCount, 1, `oversized 4301 must not reconnect, saw ${oversizedConnectCount} connects`);
  completed.push('oversized-rejection');

  // 7c. Documented 4301 recovery snippet reconnects cleanly after disconnected fires.
  const recoveryClient = createEcho({ bearerToken: 'token-alice' });
  const recoveryInitialSocketId = await waitForConnected(recoveryClient, 'recoveryClient connected');
  const recoveryPrivate = recoveryClient.private('orders.42');
  await waitForSubscribed(recoveryPrivate, 'recoveryClient subscribed private orders.42');

  let reconnectAfter4301 = false;
  recoveryClient.connector.pusher.connection.bind('error', (err) => {
    const code = err?.data?.code ?? err?.error?.data?.code;
    if (code === 4301) {
      reconnectAfter4301 = true;
    }
  });
  recoveryClient.connector.pusher.connection.bind('disconnected', () => {
    if (reconnectAfter4301) {
      reconnectAfter4301 = false;
      setTimeout(() => recoveryClient.connector.pusher.connect(), 0);
    }
  });

  const recoveredSocket = deferred();
  const recoveryResubscribed = deferred();
  const onRecoveredConnect = () => {
    const nextId = recoveryClient.socketId();
    if (nextId && nextId !== recoveryInitialSocketId) {
      recoveryClient.connector.pusher.connection.unbind('connected', onRecoveredConnect);
      recoveredSocket.resolve(nextId);
    }
  };
  recoveryClient.connector.pusher.connection.bind('connected', onRecoveredConnect);
  recoveryPrivate.subscribed(() => recoveryResubscribed.resolve());

  recoveryPrivate.whisper('too-big', { blob: 'x'.repeat(5000) });
  assert.notEqual(await withTimeout(recoveredSocket.promise, '4301 recovery reconnected'), recoveryInitialSocketId);
  await withTimeout(recoveryResubscribed.promise, '4301 recovery resubscribed');
  const after4301 = await broadcastAndReceive(
    recoveryPrivate,
    '.after.4301',
    { channel: 'private-orders.42', event: 'after.4301', payload: { recovered: true } },
    'event after 4301 recovery',
  );
  assert.equal(after4301.recovered, true);
  completed.push('oversized-4301-recovery');

  // 8. Unknown app key (4001) disconnects and does NOT reconnect.
  const badKeyEcho = createEcho({ key: 'unknown-app-key' });
  const badKeyDisconnected = deferred();
  badKeyEcho.connector.pusher.connection.bind('disconnected', () => badKeyDisconnected.resolve());
  await withTimeout(badKeyDisconnected.promise, 'unknown key disconnected');
  await delay(1500);
  const stats = await getJson('/test/stats');
  assert.equal(stats.unknownKeyAttempts, 1, `Expected 1 unknown-key attempt, got ${stats.unknownKeyAttempts}`);
  assert.equal(badKeyEcho.connector.pusher.connection.state, 'disconnected');
  completed.push('unknown-key-no-reconnect');

  // 9. Reconnect with automatic resubscribe after server 4200 close.
  const unknownDropResponse = await fetch(`${baseUrl}/test/drop-socket`, {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify({ socketId: '999999.999999' }),
  });
  await unknownDropResponse.text();
  assert.equal(unknownDropResponse.status, 404, 'unknown socketId must return 404');

  const reconnected = deferred();
  const closeCode4200 = deferred();
  const alicePusher = alice.connector.pusher;
  const onCloseError = (err) => {
    const code = err?.data?.code ?? err?.error?.data?.code;
    if (code !== undefined) {
      alicePusher.connection.unbind('error', onCloseError);
      closeCode4200.resolve(code);
    }
  };
  alicePusher.connection.bind('error', onCloseError);
  const onReconnect = () => {
    const nextId = alice.socketId();
    if (nextId && nextId !== aliceSocketId) {
      alicePusher.connection.unbind('connected', onReconnect);
      reconnected.resolve(nextId);
    }
  };
  alicePusher.connection.bind('connected', onReconnect);

  const privateResubscribed = deferred();
  alicePrivate.subscribed(() => privateResubscribed.resolve());

  await postJson('/test/drop-socket', { socketId: aliceSocketId });
  assert.equal(await withTimeout(closeCode4200.promise, 'alice close code 4200'), 4200);
  assert.notEqual(await withTimeout(reconnected.promise, 'alice reconnected after 4200'), aliceSocketId);
  await withTimeout(privateResubscribed.promise, 'alice resubscribed private orders.42');

  const afterReconnect = await broadcastAndReceive(
    alicePrivate,
    '.after.reconnect',
    { channel: 'private-orders.42', event: 'after.reconnect', payload: { ok: true } },
    'event after reconnect',
  );
  assert.equal(afterReconnect.ok, true);
  completed.push('reconnect-resubscribe');

  // 10. Leave channel stops server-side event delivery (verified on raw connection frames).
  let aliceRawSawAfterLeave = false;
  const onAliceRawMessage = (msg) => {
    if (msg.channel === 'news' && msg.event === 'after.leave') {
      aliceRawSawAfterLeave = true;
    }
  };
  alicePusher.connection.bind('message', onAliceRawMessage);
  alice.leave('news');
  await delay(200);
  const bobAfterLeave = deferred();
  bobPublic.listen('.after.leave', (payload) => bobAfterLeave.resolve(payload));
  await postJson('/test/broadcast', { channel: 'news', event: 'after.leave', payload: { seq: 1 } });
  const afterLeavePayload = await withTimeout(bobAfterLeave.promise, 'bob receives after alice leave');
  await delay(250);
  alicePusher.connection.unbind('message', onAliceRawMessage);
  assert.equal(afterLeavePayload.seq, 1);
  assert.equal(aliceRawSawAfterLeave, false, 'server must not send channel frames after pusher:unsubscribe');
  completed.push('leave');

  // 11. Cluster-wide presence across two servers (when second server is provided).
  if (baseUrl2 && wsHost2 && wsPort2) {
    const clusterAlice1 = createEcho({ bearerToken: 'token-alice', authEndpoint: `${baseUrl}/broadcasting/auth`, host: wsHost, port: wsPort });
    const clusterBob2 = createEcho({ bearerToken: 'token-bob', authEndpoint: `${baseUrl2}/broadcasting/auth`, host: wsHost2, port: wsPort2 });
    const clusterAlice2 = createEcho({ bearerToken: 'token-alice', authEndpoint: `${baseUrl2}/broadcasting/auth`, host: wsHost2, port: wsPort2 });
    await Promise.all([
      waitForConnected(clusterAlice1, 'clusterAlice1 connected'),
      waitForConnected(clusterBob2, 'clusterBob2 connected'),
      waitForConnected(clusterAlice2, 'clusterAlice2 connected'),
    ]);

    const alice1Here = deferred();
    const alice1JoiningBob = deferred();
    clusterAlice1.join('chat.cluster')
      .here((members) => alice1Here.resolve(members))
      .joining((member) => {
        if (member.name === 'Bob') alice1JoiningBob.resolve(member);
      });
    assert.equal((await withTimeout(alice1Here.promise, 'clusterAlice1 here')).length, 1);
    await delay(150);

    const bob2Here = deferred();
    let bob2SawAliceLeaving = false;
    const bob2AliceLeft = deferred();
    clusterBob2.join('chat.cluster')
      .here((members) => bob2Here.resolve(members))
      .leaving((member) => {
        if (member.name === 'Alice') {
          bob2SawAliceLeaving = true;
          bob2AliceLeft.resolve(member);
        }
      });
    const bob2Members = await withTimeout(bob2Here.promise, 'clusterBob2 here');
    assert.equal(bob2Members.length, 2, `Expected cluster here to have 2 members, got ${JSON.stringify(bob2Members)}`);
    assert.equal((await withTimeout(alice1JoiningBob.promise, 'clusterAlice1 sees Bob joining')).name, 'Bob');

    // Second tab for Alice on server 2; leaving on server 1 must NOT emit leaving on server 2.
    const alice2Here = deferred();
    clusterAlice2.join('chat.cluster').here((members) => alice2Here.resolve(members));
    assert.equal((await withTimeout(alice2Here.promise, 'clusterAlice2 here')).length, 2);
    await delay(150);

    clusterAlice1.leave('chat.cluster');
    await delay(300);
    assert.equal(bob2SawAliceLeaving, false, 'leaving one of two tabs across servers must not emit leaving');

    clusterAlice2.leave('chat.cluster');
    assert.equal((await withTimeout(bob2AliceLeft.promise, 'clusterBob2 sees Alice leaving after last tab')).name, 'Alice');
    completed.push('cluster-presence');
  }

  console.log(JSON.stringify({ broadcaster, scenarios: completed }));
} catch (error) {
  failed = true;
  console.error(error);
} finally {
  for (const echo of instances) {
    try {
      echo.disconnect();
    } catch {
      // Ignore cleanup errors.
    }
  }
  await delay(50);
  process.exit(failed ? 1 : 0);
}
