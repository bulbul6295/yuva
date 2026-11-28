export function tableCell(value, label) {
  const cell = document.createElement('td');
  cell.setAttribute('role', 'cell');
  if (label) {
    const hint = document.createElement('span');
    hint.className = 'mobile-cell-label';
    hint.setAttribute('aria-hidden', 'true');
    hint.textContent = label;
    cell.append(hint);
  }
  const valueText = document.createElement('span');
  if (value instanceof Node) valueText.append(value);
  else valueText.textContent = value;
  cell.append(valueText);
  return cell;
}

export function table(headers, rows, className = '') {
  const scroller = document.createElement('div');
  scroller.className = 'table-scroller';
  const resultTable = document.createElement('table');
  resultTable.className = ['result-table', className].filter(Boolean).join(' ');
  resultTable.setAttribute('role', 'table');
  const head = resultTable.createTHead();
  head.setAttribute('role', 'rowgroup');
  const header = head.insertRow();
  header.setAttribute('role', 'row');
  for (const label of headers) {
    const column = document.createElement('th');
    column.scope = 'col';
    column.setAttribute('role', 'columnheader');
    column.textContent = label;
    header.append(column);
  }
  const body = resultTable.createTBody();
  body.setAttribute('role', 'rowgroup');
  for (const row of rows) {
    const item = body.insertRow();
    item.setAttribute('role', 'row');
    item.append(...row.map((value, index) => tableCell(value, headers[index])));
  }
  scroller.append(resultTable);
  return scroller;
}

export function formatDate(formatter, timestamp) {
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
