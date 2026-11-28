import { renderIcon } from './icons.js';
import { displayResult, formatDate, table } from './results.js';

const validEntryId = value => typeof value === 'string' && /^[0-9a-f]{32}$/.test(value);
const names = new Intl.Collator('tr', { numeric: true });
const sizes = new Intl.NumberFormat('tr', { maximumFractionDigits: 1 });

function node(tag, className, text) {
  const item = document.createElement(tag);
  if (className) item.className = className;
  if (text !== undefined) item.textContent = text;
  return item;
}

function icon(name, className) {
  const symbol = node('span', className);
  symbol.dataset.icon = name;
  return renderIcon(symbol, name);
}

function action(text, activate, className) {
  const button = node('button', className, text);
  button.type = 'button';
  button.dataset.fileAction = '';
  button.addEventListener('click', activate);
  return button;
}

function toolbarButton(text, glyph, activate) {
  const control = action(text, activate, 'button secondary');
  control.prepend(icon(glyph));
  return control;
}

function folderQuery(crumb, index) {
  if (validEntryId(crumb.entryId)) return { action: 'list', entryId: crumb.entryId };
  return index === 0 && crumb.entryId == null ? { action: 'list' } : null;
}

function renderToolbar(crumbs, navigation) {
  const toolbar = node('div', 'file-toolbar');
  const controls = node('div', 'file-toolbar-actions');
  if (navigation.back) controls.append(toolbarButton(crumbs ? 'Geri' : 'Klasöre dön', 'back', navigation.back));
  const up = crumbs?.length > 1 && folderQuery(crumbs.at(-2), crumbs.length - 2);
  if (up) controls.append(toolbarButton('Üst klasör', 'up', () => navigation.open(up)));
  if (controls.childElementCount) toolbar.append(controls);
  if (crumbs?.length) {
    const path = node('nav', 'file-breadcrumb');
    path.setAttribute('aria-label', 'Klasör yolu');
    const items = node('ol');
    crumbs.forEach((crumb, index) => {
      const segment = node('li');
      const current = index === crumbs.length - 1;
      const query = !current && folderQuery(crumb, index);
      const label = query
        ? action(crumb.name, () => navigation.open(query), 'text-button')
        : node('span', undefined, crumb.name);
      if (current) label.setAttribute('aria-current', 'location');
      segment.append(label);
      items.append(segment);
    });
    path.append(items);
    toolbar.append(path);
  }
  return toolbar;
}

function humanSize(size) {
  if (!Number.isFinite(size) || size < 0) return '—';
  if (size < 1024) return `${sizes.format(size)} bayt`;
  const unit = Math.min(3, Math.floor(Math.log(size) / Math.log(1024)));
  return `${sizes.format(size / 1024 ** unit)} ${['bayt', 'KB', 'MB', 'GB'][unit]}`;
}

function fileName(item, navigation) {
  const canOpen = (item.isDirectory || item.canPreview === true) && validEntryId(item.entryId);
  const activate = () => navigation.open({ action: item.isDirectory ? 'list' : 'preview', entryId: item.entryId });
  const name = node('span', 'file-entry-name', item.name);
  const content = canOpen ? action(undefined, activate, 'file-entry') : node('span', 'file-entry');
  if (canOpen) content.setAttribute('aria-label', `${item.isDirectory ? 'Klasörü aç' : 'Önizle'}: ${item.name}`);
  content.append(icon(item.isDirectory ? 'folder' : 'file', 'file-type-icon'), name);
  return content;
}

export function renderFileResult(data, formatter, navigation) {
  if (typeof data !== 'string' || data.length > 48000) throw new Error('Geçersiz dosya sonucu.');
  const results = JSON.parse(data);
  if (!Array.isArray(results)) throw new Error('Geçersiz dosya sonucu.');
  const result = results.length === 1 ? results[0] : null;
  const view = node('section', 'file-manager');
  if (!result || typeof result.kind !== 'string') {
    view.append(node('p', 'help-text', 'Bu sürüm dosya adlarını listeler. Klasörleri açmak ve önizlemek için Windows’taki Yuva uygulamasını güncelle.'),
      displayResult('files', data, formatter));
    return { view };
  }
  if (result.kind === 'error') {
    return { error: typeof result.message === 'string' && result.message.trim() ? result.message
      : 'Cihaz dosya isteğini tamamlayamadı. Windows’ta Yuva → Ebeveyn seçenekleri bölümünden izinli klasörü kontrol et.' };
  }
  if (result.kind === 'preview' && typeof result.name === 'string' && typeof result.text === 'string') {
    const heading = node('h3', 'file-preview-heading', result.name);
    const preview = node('pre', 'file-preview', result.text || 'Bu dosya boş.');
    preview.tabIndex = 0;
    view.append(renderToolbar(null, navigation), heading, preview);
    if (result.truncated === true) view.append(node('p', 'help-text', 'Dosyanın ilk bölümü gösteriliyor.'));
    return { view };
  }
  if (result.kind !== 'directory' || !Array.isArray(result.entries) ||
      !result.entries.every(item => typeof item?.name === 'string' && typeof item.isDirectory === 'boolean') ||
      !Array.isArray(result.breadcrumbs) || !result.breadcrumbs.every(crumb => typeof crumb?.name === 'string')) {
    throw new Error('Geçersiz dosya sonucu.');
  }
  const crumbs = result.breadcrumbs.length ? result.breadcrumbs : [{ name: result.name || 'İzinli klasör' }];
  view.append(renderToolbar(crumbs, navigation));
  const items = [...result.entries].sort((a, b) => Number(b.isDirectory) - Number(a.isDirectory) || names.compare(a.name, b.name));
  if (items.length) {
    view.append(table(['Ad', 'Boyut', 'Değiştirilme'], items.map(item => [
      fileName(item, navigation), item.isDirectory ? '—' : humanSize(item.size), formatDate(formatter, item.modifiedAt),
    ]), 'file-table'));
  } else {
    view.append(node('p', 'empty-line', 'Bu klasör boş.'));
  }
  if (result.truncated === true) view.append(node('p', 'help-text', 'Bu klasördeki ögelerin bir bölümü gösteriliyor.'));
  return { view };
}
