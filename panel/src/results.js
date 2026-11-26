function table(headers, rows) {
  const scroller = document.createElement('div');
  scroller.className = 'table-scroller';
  const resultTable = document.createElement('table');
  const header = resultTable.createTHead().insertRow();
  for (const label of headers) {
    const column = document.createElement('th');
    column.scope = 'col';
    column.textContent = label;
    header.append(column);
  }
  const body = resultTable.createTBody();
  for (const row of rows) {
    const item = body.insertRow();
    for (const value of row) item.insertCell().textContent = value;
  }
  scroller.append(resultTable);
  return scroller;
}

function formatDate(formatter, timestamp) {
  return Number.isFinite(timestamp) && Math.abs(timestamp) <= 8640000000000000
    ? formatter.format(timestamp) : '—';
}

export function displayResult(kind, data, formatter) {
  if (kind === 'screenshot') {
    if (typeof data !== 'string' || data.length > 160000 || !/^\/9j\/[A-Za-z0-9+/]+={0,2}$/.test(data)) {
      throw new Error('Geçersiz JPEG verisi.');
    }
    const image = document.createElement('img');
    image.alt = 'Cihazdan istek üzerine alınan ekran görüntüsü';
    image.src = `data:image/jpeg;base64,${data}`;
    return image;
  }
  if (typeof data !== 'string' || data.length > 48000) throw new Error('Geçersiz liste verisi.');
  const entries = JSON.parse(data);
  if (!Array.isArray(entries)) throw new Error('Geçersiz liste.');
  if (entries.length === 0) {
    const empty = document.createElement('p');
    empty.className = 'empty-line';
    empty.textContent = 'Gösterilecek kayıt bulunamadı.';
    return empty;
  }
  if (kind === 'history') {
    return table(['Tarayıcı', 'Başlık', 'Adres', 'Ziyaret'], entries.map((entry) => [
      String(entry.browser || '—'), String(entry.title || '—'), String(entry.url || '—'), formatDate(formatter, entry.visitedAt),
    ]));
  }
  return table(['Ad', 'Tür', 'Boyut', 'Değiştirilme'], entries.map((entry) => [
    String(entry.name || '—'), entry.isDirectory ? 'Klasör' : 'Dosya',
    entry.isDirectory || !Number.isFinite(entry.size) ? '—' : `${entry.size.toLocaleString('tr-TR')} bayt`,
    formatDate(formatter, entry.modifiedAt),
  ]));
}
