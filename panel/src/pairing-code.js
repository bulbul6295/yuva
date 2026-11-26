export function normalizePairingCode(value) {
  if (typeof value !== 'string' || value.length > 64 || !/^[A-Za-z0-9\s-]+$/.test(value)) return null;
  const compact = value.toUpperCase().replace(/[\s-]/g, '');
  if (!/^YUVA[0-9A-HJKMNP-TV-Z]{16}$/.test(compact)) return null;
  return { compact, formatted: `YUVA-${compact.slice(4).match(/.{4}/g).join('-')}` };
}
