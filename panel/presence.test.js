import assert from 'node:assert/strict';
import test from 'node:test';
import { devicePresence, presenceTimeoutMs } from './src/presence.js';

const startedAt = 1700000000000;
const active = { status: 'active', locked: false, reportsPresence: true, updatedAt: startedAt };

test('regular reports keep an idle device online and expire on the threshold', () => {
  const deadline = startedAt + presenceTimeoutMs;
  assert.deepEqual(devicePresence(active, deadline - 1, true), { code: 'open', label: 'Açık', expiresAt: deadline });
  assert.equal(devicePresence(active, deadline, true).code, 'offline');
  const refreshed = { ...active, updatedAt: deadline + 30000, locked: true };
  assert.equal(devicePresence(refreshed, refreshed.updatedAt, true).code, 'locked');
});

test('older clients and a disconnected panel do not imply a disconnected device', () => {
  const later = startedAt + presenceTimeoutMs * 10;
  assert.equal(devicePresence({ ...active, reportsPresence: undefined }, later, true).code, 'legacy');
  assert.equal(devicePresence(active, later, false).code, 'unverified');
  assert.equal(devicePresence(null, later, true).code, 'pending');
});

test('explicit stop and removal remain separate from a stale report', () => {
  const later = startedAt + presenceTimeoutMs * 10;
  for (const status of ['stopped', 'removed']) {
    assert.equal(devicePresence({ ...active, status }, later, true).code, status);
    assert.equal(devicePresence({ ...active, status }, later, false).code, status);
  }
});
