export const blockedSiteLimit = 20;

const hostnameLabel = /^[a-z0-9](?:[a-z0-9-]{0,61}[a-z0-9])?$/;

export function normalizeBlockedHostname(input) {
  if (typeof input !== 'string') return null;
  const value = input.trim();
  if (!value || value.length > 2048 || /[\u0000-\u001f\u007f\\]/.test(value)) return null;

  try {
    const url = new URL(/^[a-z][a-z0-9+.-]*:\/\//i.test(value) ? value : `https://${value}`);
    if (!['http:', 'https:'].includes(url.protocol) || url.username || url.password) return null;
    const hostname = url.hostname.replace(/\.$/, '');
    const labels = hostname.split('.');
    if (hostname.length > 253 || labels.length < 2 || !/[a-z]/.test(labels.at(-1)) ||
        !labels.every((label) => hostnameLabel.test(label))) return null;
    return hostname;
  } catch {
    return null;
  }
}
