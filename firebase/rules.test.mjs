import assert from 'node:assert/strict';
import { randomBytes, randomUUID } from 'node:crypto';
import { test } from 'node:test';

const project = process.env.GCLOUD_PROJECT ?? 'demo-yuva';
const databaseHost = process.env.FIREBASE_DATABASE_EMULATOR_HOST;
const authHost = process.env.FIREBASE_AUTH_EMULATOR_HOST;
const loopback = /^(127\.0\.0\.1|localhost):[0-9]+$/;
assert.match(project, /^demo-yuva(?:-[a-z0-9-]+)?$/, 'Use a local Yuva demo project');
assert.match(databaseHost ?? '', loopback, 'Run through Firebase emulators:exec');
assert.match(authHost ?? '', loopback, 'Run through Firebase emulators:exec');

const timestamp = { '.sv': 'timestamp' };

async function account(parent = false) {
  const credentials = parent ? {
    email: `parent-${randomUUID()}@example.test`,
    password: 'test-password-1'
  } : {};
  const response = await fetch(`http://${authHost}/identitytoolkit.googleapis.com/v1/accounts:signUp?key=demo-key`, {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify({ ...credentials, returnSecureToken: true })
  });
  const payload = await response.json();
  assert.equal(response.status, 200, JSON.stringify(payload));
  return { uid: payload.localId, token: payload.idToken };
}

async function database(method, path, actor, body, query = {}) {
  const url = new URL(`http://${databaseHost}/${path}.json`);
  url.search = new URLSearchParams({ ns: `${project}-default-rtdb`, ...query });
  if (actor && actor !== 'admin') url.searchParams.set('auth', actor.token);
  const headers = { 'Content-Type': 'application/json' };
  if (actor === 'admin') headers.Authorization = 'Bearer owner';
  const response = await fetch(url, { method, headers, body: JSON.stringify(body) });
  return { status: response.status, body: await response.json() };
}

async function allow(...args) {
  const result = await database(...args);
  assert.equal(result.status, 200, `${args[0]} ${args[1]}: ${JSON.stringify(result.body).slice(0, 300)}`);
  return result.body;
}

async function deny(...args) {
  const result = await database(...args);
  assert.equal(result.status, 401, `${args[0]} ${args[1]} should be denied`);
}

function invitation(device, hash, previousHash) {
  const write = {
    [`devices/${device.uid}/identity`]: { name: 'Deneme cihazı', pairingHash: hash },
    [`pairing/${hash}`]: { deviceId: device.uid, createdAt: timestamp }
  };
  if (previousHash) write[`pairing/${previousHash}`] = null;
  return write;
}

function claim(device, hash, parent) {
  return {
    [`devices/${device.uid}/ownership`]: { parentId: parent.uid, pairedAt: timestamp },
    [`parents/${parent.uid}/deviceIds/${device.uid}`]: true,
    [`pairing/${hash}`]: null
  };
}

test('Yuva Firebase authorization', async (t) => {
  const [device, otherDevice, firstParent, secondParent] = await Promise.all([
    account(), account(), account(true), account(true)
  ]);
  const devicePath = `devices/${device.uid}`;
  const oldHash = randomBytes(32).toString('hex');
  const hash = randomBytes(32).toString('hex');
  let owner;
  let stranger;

  await t.test('hash-addressed and expiring invitation, atomic once-only claim', async () => {
    await deny('PATCH', '', firstParent, invitation(device, oldHash));
    await deny('PATCH', '', otherDevice, invitation(device, oldHash));
    await deny('PUT', `${devicePath}/identity`, device, { name: 'Tek başına', pairingHash: oldHash });
    await allow('PATCH', '', device, invitation(device, oldHash));
    await deny('GET', 'pairing', firstParent);
    await deny('GET', `pairing/${oldHash}`);
    await deny('GET', `pairing/${oldHash}`, otherDevice);
    assert.equal((await allow('GET', `pairing/${oldHash}`, firstParent)).deviceId, device.uid);
    await deny('PATCH', '', device, invitation(device, hash));
    await allow('PUT', `pairing/${oldHash}/createdAt`, 'admin', Date.now() - 901_000);
    await deny('GET', `pairing/${oldHash}`, firstParent);
    await deny('PATCH', '', firstParent, claim(device, oldHash, firstParent));
    await allow('PATCH', '', device, invitation(device, hash, oldHash));
    await deny('PUT', `${devicePath}/ownership`, firstParent, { parentId: firstParent.uid, pairedAt: timestamp });
    await deny('PUT', `parents/${firstParent.uid}/deviceIds/${device.uid}`, firstParent, true);
    await deny('DELETE', `pairing/${hash}`, firstParent);
    await deny('PATCH', '', device, claim(device, hash, firstParent));
    const racers = [firstParent, secondParent];
    const attempts = await Promise.all(racers.map((parent) => database('PATCH', '', parent, claim(device, hash, parent))));
    assert.deepEqual(attempts.map(({ status }) => status).sort(), [200, 401]);
    const winner = attempts.findIndex(({ status }) => status === 200);
    owner = racers[winner];
    stranger = racers[1 - winner];
    assert.equal((await allow('GET', `${devicePath}/ownership`, device)).parentId, owner.uid);
    assert.deepEqual(await allow('GET', `parents/${owner.uid}/deviceIds`, owner), { [device.uid]: true });
    await deny('GET', `pairing/${hash}`, owner);
    await deny('PATCH', '', device, invitation(device, oldHash, hash));
  });

  await t.test('device settings and grade-filtered quiz reads are scoped to ownership', async () => {
    for (const path of ['identity', 'ownership', 'state', 'settings', 'events', 'commands', 'results/screenshot']) {
      await deny('GET', `${devicePath}/${path}`, stranger);
    }
    await deny('GET', devicePath, owner);
    await deny('GET', `parents/${owner.uid}/deviceIds`, stranger);
    const settings = { grade: 4, dailyLimitMinutes: 60, blockedCategories: { social: false, games: true, adult: false } };
    await deny('PUT', `${devicePath}/settings`, device, settings);
    await deny('PUT', `${devicePath}/settings`, stranger, settings);
    await deny('PUT', `${devicePath}/settings`, owner, { ...settings, grade: 4.5 });
    await allow('PUT', `${devicePath}/settings`, owner, settings);
    assert.deepEqual(await allow('GET', `${devicePath}/settings`, device), settings);

    const bank = `parents/${owner.uid}/questions`;
    const question = { grade: 4, subject: 'Matematik', text: '2 + 2 kaçtır?', options: ['3', '4'], correctIndex: 1 };
    await deny('PUT', `${bank}/q4`, device, question);
    await deny('PUT', `${bank}/q4`, stranger, question);
    await deny('PUT', `${bank}/q4`, owner, { ...question, correctIndex: 3 });
    await allow('PUT', `${bank}/q4`, owner, question);
    await allow('PUT', `${bank}/q5`, owner, { ...question, grade: 5 });
    await deny('GET', bank, device);
    await deny('GET', `${bank}/q4`, device);
    await deny('GET', bank, stranger);
    const query = { orderBy: '"grade"', equalTo: 4 };
    await deny('GET', bank, otherDevice, undefined, query);
    await deny('GET', bank, device, undefined, { ...query, equalTo: 5 });
    assert.deepEqual(await allow('GET', bank, device, undefined, query), { q4: question });
  });

  await t.test('bounded event reads require the device or its parent', async () => {
    const events = `${devicePath}/events`;
    await allow('PUT', `${events}/start`, device, { type: 'started', timestamp });
    await allow('PUT', `${events}/start/timestamp`, 'admin', Date.now() - 1_000);
    await allow('PUT', `${events}/lock`, device, { type: 'locked', timestamp });
    const recent = { orderBy: '"timestamp"', limitToLast: 1 };
    assert.deepEqual(Object.keys(await allow('GET', events, device, undefined, recent)), ['lock']);
    assert.deepEqual(Object.keys(await allow('GET', events, owner, undefined, recent)), ['lock']);
    await deny('GET', events, stranger, undefined, recent);
  });

  await t.test('one bounded result consumes exactly one owner request and expires', async () => {
    const command = { type: 'screenshot', createdAt: timestamp };
    const id = 'snapshot1';
    const commandPath = `${devicePath}/commands/${id}`;
    const resultPath = `${devicePath}/results/screenshot`;
    const result = { requestId: id, createdAt: timestamp, data: '/9j/2Q==' };
    await deny('PUT', commandPath, stranger, command);
    await deny('PUT', commandPath, device, command);
    await deny('PUT', commandPath, owner, { ...command, type: 'arbitraryExecutable' });
    await deny('PUT', resultPath, device, result);
    await allow('PUT', commandPath, owner, command);
    await deny('PUT', commandPath, owner, command);
    await deny('PUT', resultPath, device, result);
    const respond = (data) => ({ [resultPath]: { ...result, data }, [commandPath]: null });
    await deny('PATCH', '', device, respond('/9j/' + 'A'.repeat(160_000)));
    await deny('PATCH', '', device, respond('example.test/image.jpeg'));
    await deny('PATCH', '', owner, respond(result.data));
    await allow('PATCH', '', device, respond(result.data));
    assert.equal(await allow('GET', commandPath, device), null);
    assert.equal((await allow('GET', resultPath, owner)).data, result.data);
    await deny('GET', `${devicePath}/results`, owner);
    await deny('GET', resultPath, stranger);
    await deny('PATCH', '', device, respond(result.data));
    await allow('PUT', `${resultPath}/createdAt`, 'admin', Date.now() - 301_000);
    await deny('GET', resultPath, owner);
    await allow('DELETE', resultPath, owner);
    assert.equal(await allow('GET', resultPath, owner), null);
  });

  await t.test('presence marker is optional and only the device can report it with a current server timestamp', async () => {
    const statePath = `${devicePath}/state`;
    const legacyState = { status: 'active', locked: false, usedMinutesToday: 12, updatedAt: timestamp };
    const presenceState = { ...legacyState, reportsPresence: true };

    await allow('PUT', statePath, device, legacyState);
    await deny('PUT', statePath, owner, presenceState);
    await deny('PUT', statePath, otherDevice, presenceState);
    await deny('PUT', statePath, device, { ...presenceState, reportsPresence: false });
    await deny('PUT', statePath, device, { ...presenceState, reportsPresence: 'true' });
    await deny('PUT', statePath, device, { ...presenceState, updatedAt: 1 });
    await deny('PUT', statePath, device, { ...presenceState, updatedAt: null });
    await allow('PUT', statePath, device, presenceState);
    const reported = await allow('GET', statePath, owner);
    assert.equal(reported.reportsPresence, true);
    assert.equal(typeof reported.updatedAt, 'number');
    await allow('PUT', statePath, device, legacyState);
    assert.equal((await allow('GET', statePath, owner)).reportsPresence, undefined);
  });

  await t.test('owner removal is acknowledged and then revokes access atomically', async () => {
    const indexPath = `parents/${owner.uid}/deviceIds/${device.uid}`;
    const statePath = `${devicePath}/state`;
    const retire = { [`${devicePath}/ownership/revokedAt`]: timestamp, [indexPath]: null };
    const state = { status: 'stopped', locked: false, usedMinutesToday: 12, updatedAt: timestamp };
    await deny('PUT', statePath, owner, state);
    await allow('PUT', statePath, device, state);
    await deny('PATCH', '', owner, retire);
    await allow('PUT', `${devicePath}/commands/remove`, owner, { type: 'remove', createdAt: timestamp });
    await allow('PATCH', '', device, {
      [statePath]: { ...state, status: 'removed' },
      [`${devicePath}/commands/remove`]: null,
      [`${devicePath}/results/screenshot`]: null,
      [`${devicePath}/results/history`]: null,
      [`${devicePath}/results/files`]: null,
      [`${devicePath}/events/removed`]: { type: 'removed', timestamp }
    });
    await deny('DELETE', indexPath, owner);
    await deny('PUT', `${devicePath}/ownership/revokedAt`, owner, timestamp);
    await allow('PATCH', '', owner, retire);
    assert.equal(await allow('GET', indexPath, owner), null);
    await deny('GET', `${devicePath}/identity`, owner);
    await deny('GET', `${devicePath}/state`, owner);
    await deny('PUT', statePath, device, state);
    await deny('GET', `parents/${owner.uid}/questions`, device, undefined, { orderBy: '"grade"', equalTo: 4 });
  });
});
