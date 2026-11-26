export const presenceTimeoutMs = 90000;

export function devicePresence(state, serverNow, panelConnected) {
  if (state?.status === 'stopped') return { code: 'stopped', label: 'Durduruldu' };
  if (state?.status === 'removed') return { code: 'removed', label: 'Kaldırıldı' };
  if (state?.status !== 'active') return { code: 'pending', label: 'Durum bekleniyor' };

  const lastState = state.locked ? 'kilitli' : 'açık';
  const lastStateText = `Son bildirilen kilit durumu ${lastState}.`;
  if (!panelConnected) return { code: 'unverified', label: 'Durum doğrulanamıyor', detail: lastStateText };
  if (state.reportsPresence !== true || !Number.isFinite(state.updatedAt) || state.updatedAt <= 0) {
    return { code: 'legacy', label: 'Bağlantı durumu bilinmiyor', detail: lastStateText };
  }

  const expiresAt = state.updatedAt + presenceTimeoutMs;
  if (serverNow >= expiresAt) return { code: 'offline', label: 'Çevrimdışı', detail: lastStateText };
  return state.locked
    ? { code: 'locked', label: 'Kilitli', expiresAt }
    : { code: 'open', label: 'Açık', expiresAt };
}
