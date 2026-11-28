import assert from 'node:assert/strict';
import test from 'node:test';
import { blockedSiteLimit, normalizeBlockedHostname } from './src/blocked-sites.js';

test('URLs and international names produce only a lowercase canonical DNS hostname', () => {
  assert.equal(normalizeBlockedHostname(' https://WWW.Example.test:443/page?token=private#part '), 'www.example.test');
  assert.equal(normalizeBlockedHostname('Example.test.'), 'example.test');
  assert.equal(normalizeBlockedHostname('eğitim.example.test'), 'xn--eitim-k1a.example.test');
  assert.equal(blockedSiteLimit, 20);
});

test('IP, credentials, wildcards, unsupported protocols and malformed DNS labels are rejected', () => {
  for (const value of ['127.0.0.1', '[::1]', 'localhost', 'https://user:password@example.test', '*.example.test',
    'file://example.test', 'ftp://example.test/file', 'bad..example.test', '-bad.example.test',
    `${'a'.repeat(64)}.example.test`, 'fake.example.test\nother.example.test', 'example.test\\other.test']) {
    assert.equal(normalizeBlockedHostname(value), null);
  }
});
