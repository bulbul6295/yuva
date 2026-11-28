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
  const settingsPath = `${devicePath}/settings`;
  const defaults = { grade: 1, dailyLimitMinutes: 0, blockedCategories: { social: false, games: false, adult: false } };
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
    await deny('PUT', settingsPath, firstParent, defaults);
    await deny('PUT', settingsPath, firstParent, { ...defaults, siteFilterEnabled: false });
    await deny('DELETE', `pairing/${hash}`, firstParent);
    await deny('PATCH', '', device, claim(device, hash, firstParent));
    const claimWithSettings = (parent, settings = defaults) => ({
      ...claim(device, hash, parent),
      [settingsPath]: settings
    });
    await deny('PATCH', '', firstParent, {
      [`${devicePath}/ownership`]: { parentId: firstParent.uid, pairedAt: timestamp },
      [settingsPath]: defaults
    });
    await deny('PATCH', '', firstParent, claimWithSettings(firstParent, { ...defaults, grade: 0 }));
    await deny('PATCH', '', firstParent, claimWithSettings(firstParent, { ...defaults, siteFilterEnabled: 'false' }));
    const racers = [firstParent, secondParent];
    const attempts = await Promise.all(racers.map((parent) => database('PATCH', '', parent, claimWithSettings(parent))));
    assert.deepEqual(attempts.map(({ status }) => status).sort(), [200, 401]);
    const winner = attempts.findIndex(({ status }) => status === 200);
    owner = racers[winner];
    stranger = racers[1 - winner];
    assert.equal((await allow('GET', `${devicePath}/ownership`, device)).parentId, owner.uid);
    assert.deepEqual(await allow('GET', `parents/${owner.uid}/deviceIds`, owner), { [device.uid]: true });
    assert.deepEqual(await allow('GET', settingsPath, device), defaults);
    await deny('GET', `pairing/${hash}`, owner);
    await deny('PATCH', '', device, invitation(device, oldHash, hash));

    const custom = { ...defaults, dailyLimitMinutes: 45 };
    await allow('PUT', settingsPath, owner, custom);
    await deny('PATCH', '', stranger, claimWithSettings(stranger));
    assert.deepEqual(await allow('GET', settingsPath, device), custom);

    const legacyHash = randomBytes(32).toString('hex');
    const legacySettingsPath = `devices/${otherDevice.uid}/settings`;
    await allow('PATCH', '', otherDevice, invitation(otherDevice, legacyHash));
    await allow('PATCH', '', stranger, claim(otherDevice, legacyHash, stranger));
    assert.equal(await allow('GET', legacySettingsPath, stranger), null);
    await allow('PUT', legacySettingsPath, stranger, defaults);
    assert.deepEqual(await allow('GET', legacySettingsPath, otherDevice), defaults);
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

  await t.test('custom site settings accept only up to twenty canonical hostnames in dense order', async () => {
    const settings = await allow('GET', settingsPath, owner);
    const maxHostname = ['a'.repeat(63), 'b'.repeat(63), 'c'.repeat(63), 'd'.repeat(61)].join('.');
    const siteList = ['example.com', 'xn--bcher-kva.de', maxHostname];
    const custom = { ...settings, blockedSites: siteList };

    await deny('PUT', settingsPath, stranger, custom);
    await deny('PUT', settingsPath, device, custom);
    await allow('PUT', settingsPath, owner, custom);
    assert.deepEqual(await allow('GET', settingsPath, device), custom);
    await deny('DELETE', `${settingsPath}/blockedSites/1`, owner);

    const invalidHosts = [
      '', 'localhost', 'Example.com', 'example.com.', ' https.com', 'bücher.de',
      'https://example.com', 'example.com/path', 'example.com:443', '*.example.com',
      '-site.example', 'site-.example', 'site..example', 'site.123', '127.0.0.1', '0x7f.0.0.0x1', '::1',
      `${'a'.repeat(64)}.com`, `${maxHostname}d`
    ];
    for (const host of invalidHosts) {
      await deny('PUT', settingsPath, owner, { ...settings, blockedSites: [host] });
    }
    await deny('PUT', settingsPath, owner, { ...settings, blockedSites: ['example.com', null, 'other.example'] });
    await deny('PUT', settingsPath, owner, { ...settings, blockedSites: { first: 'example.com' } });
    await deny('PUT', settingsPath, owner, { ...settings, blockedSites: 'example.com' });
    const fullList = Array.from({ length: 20 }, (_, index) => `site-${index}.example`);
    await allow('PUT', settingsPath, owner, { ...settings, blockedSites: fullList });
    assert.deepEqual((await allow('GET', settingsPath, device)).blockedSites, fullList);
    await deny('PUT', settingsPath, owner, { ...settings, blockedSites: [...fullList, 'extra.example'] });
    await allow('PUT', settingsPath, owner, { ...settings, blockedSites: [] });
    assert.deepEqual(await allow('GET', settingsPath, device), settings);
  });

  await t.test('only the owning parent sets the optional boolean site filter switch', async () => {
    const settings = await allow('GET', settingsPath, owner);
    assert.equal(settings.siteFilterEnabled, undefined);
    const switchPath = `${settingsPath}/siteFilterEnabled`;
    await deny('PUT', switchPath, stranger, false);
    await deny('PUT', switchPath, device, false);
    for (const value of ['false', 0, { enabled: true }]) {
      await deny('PUT', switchPath, owner, value);
    }
    await allow('PUT', switchPath, owner, false);
    await allow('PATCH', settingsPath, owner, { dailyLimitMinutes: settings.dailyLimitMinutes });
    assert.equal((await allow('GET', settingsPath, device)).siteFilterEnabled, false);
    await allow('PUT', switchPath, owner, true);
    assert.equal((await allow('GET', settingsPath, device)).siteFilterEnabled, true);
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

  await t.test('owner can queue a direct lock, unlock, and bounded message for its device', async () => {
    const commands = `${devicePath}/commands`;
    const statePath = `${devicePath}/state`;
    const lockPath = `${commands}/lock1`;
    const unlockPath = `${commands}/unlock1`;
    const messagePath = `${commands}/message1`;
    const lock = { type: 'lock_device', createdAt: timestamp };
    const unlock = { type: 'unlock', createdAt: timestamp };
    const message = { type: 'message', createdAt: timestamp, message: 'Öğrenme arası bitti.' };
    const legacy = { status: 'active', locked: false, usedMinutesToday: 0, updatedAt: timestamp };
    const supported = { ...legacy, supportsDeviceLock: true };

    await allow('PUT', statePath, device, legacy);
    await deny('PUT', lockPath, owner, lock);
    await allow('PUT', lockPath, owner, { type: 'lock', createdAt: timestamp });
    await allow('PUT', unlockPath, owner, unlock);
    await allow('DELETE', lockPath, device);
    await allow('DELETE', unlockPath, device);
    await deny('PUT', statePath, device, { ...supported, supportsDeviceLock: false });
    await deny('PUT', statePath, device, { ...supported, supportsDeviceLock: 'true' });
    await allow('PUT', `${statePath}/supportsDeviceLock`, 'admin', false);
    await deny('PUT', lockPath, owner, lock);
    await deny('PUT', statePath, owner, supported);
    await allow('PUT', statePath, device, supported);

    await deny('PUT', lockPath, stranger, lock);
    await deny('PUT', lockPath, otherDevice, lock);
    await deny('PUT', lockPath, device, lock);
    await deny('PUT', lockPath, owner, { ...lock, createdAt: 1 });
    await deny('PUT', lockPath, owner, { ...lock, message: 'Ek alan' });
    await deny('PUT', messagePath, owner, { type: 'message', createdAt: timestamp });
    await deny('PUT', messagePath, owner, { ...message, message: 'x'.repeat(501) });
    await deny('PUT', messagePath, stranger, message);

    await allow('PUT', lockPath, owner, lock);
    await allow('PUT', unlockPath, owner, unlock);
    await allow('PUT', messagePath, owner, message);
    await deny('PUT', lockPath, owner, unlock);
    await deny('GET', commands, stranger);
    const queue = await allow('GET', commands, device);
    assert.equal(queue.lock1.type, 'lock_device');
    assert.equal(queue.unlock1.type, 'unlock');
    assert.equal(queue.message1.message, message.message);
    assert.ok(queue.lock1.createdAt <= queue.unlock1.createdAt);
    assert.ok(queue.unlock1.createdAt <= queue.message1.createdAt);
    await deny('DELETE', lockPath, otherDevice);
    await allow('DELETE', lockPath, device);
    await allow('DELETE', unlockPath, device);
    await allow('DELETE', messagePath, device);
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

  await t.test('file requests accept scoped opaque entry identifiers and rotate one bounded result', async () => {
    const commandPath = (id) => `${devicePath}/commands/${id}`;
    const resultPath = `${devicePath}/results/files`;
    const legacy = { type: 'files', createdAt: timestamp };
    const root = { ...legacy, fileAction: 'list' };
    const entryId = '0123456789abcdef'.repeat(2);
    const preview = { ...legacy, fileAction: 'preview', entryId };
    await deny('PUT', commandPath('invalid'), stranger, preview);
    await deny('PUT', commandPath('invalid'), device, preview);
    for (const command of [
      { ...legacy, entryId },
      { ...legacy, fileAction: 'preview' },
      { ...preview, fileAction: 'open' },
      { ...preview, type: 'history' },
      { ...preview, type: 'unknown' },
      { ...preview, entryId: '..\\report.txt' },
      { ...preview, entryId: entryId.toUpperCase() },
      { ...preview, entryId: entryId.slice(1) },
      { ...preview, path: 'report.txt' },
    ]) {
      await deny('PUT', commandPath('invalid'), owner, command);
    }
    for (const [id, command] of [
      ['legacy', legacy], ['root', root], ['folder', { ...root, entryId }], ['preview', preview]
    ]) {
      await allow('PUT', commandPath(id), owner, command);
      const queued = await allow('GET', commandPath(id), device);
      assert.equal(typeof queued.createdAt, 'number');
      assert.deepEqual({ ...queued, createdAt: timestamp }, command);
    }
    await deny('PATCH', commandPath('preview'), owner, { entryId: '0'.repeat(32) });
    await deny('PATCH', commandPath('preview'), device, { entryId: '0'.repeat(32) });
    await deny('PUT', `${commandPath('preview')}/entryId`, owner, '0'.repeat(32));
    const reply = (id, data) => ({
      [resultPath]: { requestId: id, createdAt: timestamp, data },
      [commandPath(id)]: null
    });
    await allow('PATCH', '', device, reply('legacy', '[]'));
    await allow('PATCH', '', device, reply('root', '[]'));
    assert.equal((await allow('GET', resultPath, owner)).requestId, 'root');
    await deny('PATCH', '', owner, reply('preview', '[]'));
    await deny('PATCH', '', device, reply('preview', '{"kind":"preview"}'));
    await deny('PATCH', '', device, reply('preview', `[${' '.repeat(47_999)}]`));
    const data = `[${' '.repeat(47_998)}]`;
    await allow('PATCH', '', device, reply('preview', data));
    assert.equal((await allow('GET', resultPath, owner)).data, data);
    await deny('GET', resultPath, stranger);
    await deny('PATCH', '', device, reply('root', '[]'));
    await allow('PUT', `${commandPath('folder')}/createdAt`, 'admin', Date.now() - 301_000);
    await deny('PATCH', '', device, reply('folder', '[]'));
    await allow('DELETE', commandPath('folder'), device);
    await allow('DELETE', resultPath, owner);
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

  await t.test('only the device reports boolean filter state and the optional PAC mode', async () => {
    const statePath = `${devicePath}/state`;
    const state = { status: 'active', locked: false, usedMinutesToday: 12, updatedAt: timestamp };
    await allow('PUT', statePath, device, state);
    assert.equal((await allow('GET', statePath, owner)).filterActive, undefined);
    await allow('PUT', statePath, device, { ...state, filterActive: false });
    assert.equal((await allow('GET', statePath, owner)).filterMode, undefined);

    const pac = { ...state, filterMode: 'pac', filterActive: true };
    await deny('PUT', statePath, owner, pac);
    await deny('PUT', statePath, otherDevice, pac);
    await deny('PUT', statePath, device, { ...pac, filterActive: 'false' });
    await deny('PUT', statePath, device, { ...pac, filterActive: 1 });
    for (const filterMode of ['wfp', 'PAC', '', true]) {
      await deny('PUT', statePath, device, { ...pac, filterMode });
    }
    await allow('PUT', statePath, device, pac);
    const active = await allow('GET', statePath, owner);
    assert.equal(active.filterMode, 'pac');
    assert.equal(active.filterActive, true);
    await allow('PUT', statePath, device, { ...pac, filterActive: false });
    const inactive = await allow('GET', statePath, owner);
    assert.equal(inactive.filterMode, 'pac');
    assert.equal(inactive.filterActive, false);
  });

  await t.test('PAC status details require an inactive filter and the device owner role cannot write them', async () => {
    const statePath = `${devicePath}/state`;
    const pac = { status: 'active', locked: false, usedMinutesToday: 12, updatedAt: timestamp, filterMode: 'pac', filterActive: false };
    const phases = ['waiting_rules', 'needs_approval', 'starting', 'proxy_conflict', 'managed_proxy', 'start_failed', 'restore_failed', 'disabled_by_parent'];
    for (const filterPhase of phases) {
      await allow('PUT', statePath, device, { ...pac, filterPhase });
      assert.equal((await allow('GET', statePath, owner)).filterPhase, filterPhase);
    }

    const report = { ...pac, filterPhase: 'disabled_by_parent', siteFilterControl: true };
    await deny('PUT', statePath, owner, report);
    await deny('PUT', statePath, otherDevice, report);
    for (const siteFilterControl of [false, 'true', 1]) {
      await deny('PUT', statePath, device, { ...report, siteFilterControl });
    }
    await allow('PUT', statePath, device, report);
    assert.equal((await allow('GET', statePath, owner)).siteFilterControl, true);
    for (const filterPhase of ['active', 'unknown', '', true, { value: 'needs_approval' }]) {
      await deny('PUT', statePath, device, { ...report, filterPhase });
    }
    await deny('PUT', statePath, device, { ...report, filterMode: null });
    await deny('PUT', statePath, device, { ...report, filterActive: null });
    await deny('PUT', statePath, device, { ...report, filterActive: true });
    await deny('PATCH', statePath, device, { updatedAt: timestamp, filterMode: null });
    await deny('PATCH', statePath, device, { updatedAt: timestamp, filterActive: true });
    await allow('PATCH', statePath, device, { updatedAt: timestamp, filterActive: true, filterPhase: null });
    const active = await allow('GET', statePath, owner);
    assert.equal(active.filterActive, true);
    assert.equal(active.filterPhase, undefined);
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
