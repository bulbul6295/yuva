import assert from 'node:assert/strict';
import test from 'node:test';
import { normalizePairingCode } from './src/pairing-code.js';

test('the Windows QR payload and manually typed variants normalize to the same pairing code', () => {
  const expected = { compact: 'YUVA0123456789ABCDEF', formatted: 'YUVA-0123-4567-89AB-CDEF' };
  assert.deepEqual(normalizePairingCode(expected.formatted), expected);
  assert.deepEqual(normalizePairingCode(' yuva 0123-4567 89ab-cdef\n'), expected);
});

test('URLs, extra content, Unicode lookalikes and invalid Crockford characters are rejected', () => {
  for (const value of [
    'https://yuva.example/YUVA-0123-4567-89AB-CDEF',
    'YUVA-0123-4567-89AB-CDEF extra',
    'YUVA-0123-4567-89AB-CDEſ',
    'YUVA-0123-4567-89AB-CDEI',
    'YUVA-0123-4567-89AB-CDE',
  ]) assert.equal(normalizePairingCode(value), null);
});
