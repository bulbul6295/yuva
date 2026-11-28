import '@fontsource-variable/nunito';
import '@fontsource-variable/fraunces';
import './styles.css';
import { createUserWithEmailAndPassword, onAuthStateChanged, signInWithEmailAndPassword, signOut } from 'firebase/auth';
import { get, limitToLast, onValue, orderByChild, push, query, ref, runTransaction, serverTimestamp, set, update } from 'firebase/database';
import { blockedSiteLimit, normalizeBlockedHostname } from './blocked-sites.js';
import { renderFileResult } from './file-manager.js';
import { connectYuva } from './firebase.js';
import { renderIcon } from './icons.js';
import { normalizePairingCode } from './pairing-code.js';
import { bindPairingScanner } from './pairing-scan.js';
import { devicePresence, presenceTimeoutMs } from './presence.js';
import { displayResult, tableCell } from './results.js';

const $ = (selector, scope = document) => scope.querySelector(selector);
const $$ = (selector, scope = document) => [...scope.querySelectorAll(selector)];
const getDialog = (name) => $(`#${name}-dialog`);
const pointerIsCoarse = window.matchMedia('(pointer: coarse)');
const dateTime = new Intl.DateTimeFormat('tr-TR', { dateStyle: 'short', timeStyle: 'short' });
const defaultSettings = { grade: 1, dailyLimitMinutes: 0, blockedCategories: { social: false, games: false, adult: false } };
const pages = {
  cihazlar: ['Cihazlar', 'Cihaz durumunu ve öğrenme aralarını yönet.'],
  sorular: ['Soru bankası', 'Ders aralarında gösterilecek soruları hazırla.'],
  ayarlar: ['Cihaz ayarları', 'Sınıf düzeyini, günlük süreyi ve site kategorilerini belirle.'],
};
const activity = {
  locked: ['Kilit ekranı açıldı', 'lock'], unlocked: ['Kilit açıldı', 'unlock'],
  quiz_correct: ['Doğru cevap verildi', 'check'], quiz_incorrect: ['Bir cevap denendi', 'book'],
  started: ['Yuva çalışmaya başladı', 'monitor'], stopped: ['Yuva durduruldu', 'monitor'],
  removed: ['Yuva kaldırıldı', 'monitor'], message: ['Mesaj gösterildi', 'message'],
  screenshot: ['Ekran görüntüsü hazırlandı', 'image'], history: ['Tarayıcı geçmişi hazırlandı', 'history'],
  files: ['Dosya isteği tamamlandı', 'folder'], error: ['İşlem tamamlanamadı', 'info'],
};
const resultTitles = { screenshot: 'Ekran görüntüsü', history: 'Tarayıcı geçmişi', files: 'Dosya yöneticisi' };
const resultLifetime = 300000;
const commandNotices = {
  lock: 'Ders arası isteği cihaza gönderildi.',
  lock_device: 'Bilgisayarı kilitleme isteği cihaza gönderildi.',
  unlock: 'Kilidi açma isteği cihaza gönderildi.',
};
const filterPhases = {
  waiting_rules: ['pending', 'Kural bekleniyor', 'Filtreyi kullanmak için bir site ya da kategori seçip ayarları kaydet.'],
  needs_approval: ['closed', 'Ebeveyn onayı gerekli', 'Windows’ta Yuva’yı aç. Site filtresi düğmesine bas ve ebeveyn parolasıyla onayla.'],
  starting: ['pending', 'Filtre başlatılıyor', 'Windows’ta site filtresinin etkinleşmesi bekleniyor.'],
  proxy_conflict: ['closed', 'Başka bir proxy etkin', 'Yuva, Windows’taki mevcut proxy veya ağ ayarını korudu.'],
  managed_proxy: ['closed', 'Proxy ayarı yönetiliyor', 'Windows proxy ayarı bir ilkeyle yönetiliyor.'],
  start_failed: ['error', 'Filtre başlatılamadı', 'Ayrıntıyı Windows’ta Yuva → Site filtresi bölümünden kontrol et.'],
  restore_failed: ['error', 'Proxy ayarı geri yüklenemedi', 'Ayrıntıyı Windows’ta Yuva → Site filtresi bölümünden kontrol et.'],
  disabled_by_parent: ['closed', 'Panelden kapatıldı', 'Kaydedilen kurallar burada duruyor.'],
};
const invalidCredentials = new Set(['auth/invalid-credential', 'auth/user-not-found', 'auth/wrong-password']);
const errors = {
  'auth/email-already-in-use': 'Bu e-posta zaten bir hesaba bağlı. Giriş yapmayı dene.',
  'auth/invalid-email': 'Geçerli bir e-posta adresi gir.',
  'auth/network-request-failed': 'Kimlik doğrulama hizmetine bağlanılamadı.',
  'auth/too-many-requests': 'Çok fazla deneme yapıldı. Biraz sonra tekrar dene.',
  'auth/user-disabled': 'Bu hesap devre dışı bırakılmış.',
  'auth/weak-password': 'Şifre, hesap kurallarını karşılamıyor.',
  'auth/operation-not-allowed': 'Firebase e-posta/şifre oturumu etkinleştirilmemiş.',
  PERMISSION_DENIED: 'Bu işlem için erişim doğrulanamadı.',
};

const model = {
  user: null, userEpoch: 0, authMode: 'login', online: false, serverOffset: 0,
  page: 'cihazlar', ids: [], names: new Map(), selected: '', identity: null,
  settings: null, settingsSaved: false, settingsDirty: false, blockedSitesDraft: [], state: null, selectionEpoch: 0,
  pendingDefaultSettings: new Set(), pendingFilterToggles: new Set(), fileCancellations: new Map(),
  deviceListLoaded: false, revoking: new Set(), pendingRemovals: new Map(), questions: {}, questionsLoaded: false,
  accountSubscriptions: [], selectionSubscriptions: [], eventSubscription: null, resultSession: null, presenceTimer: null,
};

$$('[data-icon]').forEach((element) => renderIcon(element));
let firebase;
try {
  firebase = connectYuva(import.meta.env);
  $('#demo-note').hidden = !firebase.demo;
} catch {
  setError($('#auth-form'), 'Firebase ayarlarını kontrol et. Bağlantı başlatılamadı.');
  $('#auth-submit').disabled = true;
  $('#initial-screen').hidden = true;
  $('#auth-screen').hidden = false;
}

function databaseRef(path) {
  return path ? ref(firebase.database, path) : ref(firebase.database);
}

function deviceRef(id, path) {
  return databaseRef(`devices/${id}/${path}`);
}

function element(tag, text, className) {
  const node = document.createElement(tag);
  if (text !== undefined) node.textContent = text;
  if (className) node.className = className;
  return node;
}

function syncDialogViewport(dialog = $('dialog[open]')) {
  const viewport = window.visualViewport;
  if (!dialog || !viewport) return;
  const atDefaultScale = Math.abs(viewport.scale - 1) < .01;
  dialog.style.setProperty('--dialog-viewport-top', atDefaultScale ? `${viewport.offsetTop}px` : '');
  dialog.style.setProperty('--dialog-viewport-height', atDefaultScale ? `${viewport.height}px` : '');
}

function openDialog(dialog) {
  syncDialogViewport(dialog);
  dialog.showModal();
}

function notice(text = '', tone = 'success') {
  const node = $('#status-message');
  node.textContent = text;
  node.dataset.tone = tone;
  node.hidden = !text;
}

function setError(form, text = '') {
  const node = $('.error', form);
  node.textContent = text;
  node.hidden = !text;
}

function errorText(error) {
  if (invalidCredentials.has(error.code)) {
    return firebase?.demo && model.authMode === 'login'
      ? 'E-posta veya şifre hatalı. Bu yerel ortamda hesabın yoksa Hesap oluştur’u seç.'
      : 'E-posta veya şifre hatalı.';
  }
  return error.userMessage || errors[error.code] || 'İşlem tamamlanamadı. Bağlantıyı kontrol edip yeniden dene.';
}

function userError(text) {
  const error = new Error(text);
  error.userMessage = text;
  return error;
}

async function submitForm(form, work) {
  if (form.dataset.busy) return;
  const submit = $('button[type=submit]', form);
  const epoch = model.userEpoch;
  form.dataset.busy = 'true';
  submit.disabled = true;
  if ($('.error', form)) setError(form);
  try {
    await work();
  } catch (error) {
    if (model.userEpoch === epoch) {
      if ($('.error', form)) setError(form, errorText(error));
      else notice(errorText(error), 'error');
    }
  } finally {
    delete form.dataset.busy;
    submit.disabled = false;
  }
}

function setAuthMode(mode) {
  model.authMode = mode;
  const login = mode === 'login';
  $('#auth-title').textContent = login ? 'Ebeveyn girişi' : 'Ebeveyn hesabı oluştur';
  $('#auth-description').textContent = login ? 'Aile cihazlarını yönetmek için giriş yap.' : 'Cihazlarını bağlamak için bir e-posta ve şifre belirle.';
  $('#auth-submit').firstChild.nodeValue = login ? 'Giriş yap ' : 'Hesap oluştur ';
  $('#auth-prompt').textContent = login ? 'Bir hesabın yok mu?' : 'Zaten hesabın var mı?';
  $('#auth-mode').textContent = login ? 'Hesap oluştur' : 'Giriş yap';
  $('#password').autocomplete = login ? 'current-password' : 'new-password';
  setError($('#auth-form'));
}

function subscribe(pathOrQuery, change, error = (failure) => notice(errorText(failure), 'error')) {
  return onValue(typeof pathOrQuery === 'string' ? databaseRef(pathOrQuery) : pathOrQuery,
    (snapshot) => change(snapshot.val()), error);
}

function stopSubscriptions(list) {
  list.splice(0).forEach((unsubscribe) => unsubscribe());
}

function changeAccount(user) {
  pairingScanner.reset();
  model.userEpoch += 1;
  stopSubscriptions(model.accountSubscriptions);
  model.user = user;
  model.ids = [];
  model.names.clear();
  model.deviceListLoaded = false;
  model.revoking.clear();
  for (const id of model.pendingRemovals.keys()) stopPendingRemoval(id);
  model.questions = {};
  model.questionsLoaded = false;
  $$('dialog[open]').forEach((dialog) => dialog.close());
  stopResult();
  selectDevice('');
  renderQuestions();
  $('#auth-screen').hidden = Boolean(user);
  $('#app-screen').hidden = !user;
  $('#initial-screen').hidden = true;
  if (!user) {
    $('#auth-form').reset();
    setAuthMode('login');
    return;
  }

  $('#account-email').textContent = user.email;
  $('#account-email').title = user.email;
  $('#account-initial').textContent = (user.email || '?').slice(0, 1).toLocaleUpperCase('tr');
  const epoch = model.userEpoch;
  model.accountSubscriptions.push(
    subscribe(`parents/${user.uid}/deviceIds`, (ids) => {
      model.deviceListLoaded = true;
      model.ids = Object.keys(ids || {}).filter((id) => ids[id] === true).sort();
      selectDevice(model.ids.includes(model.selected) ? model.selected : (model.ids[0] || ''));
      renderDevicePicker();
      for (const id of model.ids) {
        if (model.names.has(id)) continue;
        get(deviceRef(id, 'identity')).then((snapshot) => {
          if (epoch === model.userEpoch && model.ids.includes(id)) {
            const name = snapshot.val()?.name;
            if (name) model.names.set(id, name);
            renderDevicePicker();
          }
        }).catch(() => {});
      }
    }),
    subscribe(`parents/${user.uid}/questions`, (questions) => {
      model.questions = questions || {};
      model.questionsLoaded = true;
      renderQuestions();
    }),
  );
  renderPage();
}

function renderPage() {
  const page = location.hash.slice(1);
  const nextPage = Object.hasOwn(pages, page) ? page : 'cihazlar';
  if (model.page !== nextPage) notice();
  model.page = nextPage;
  for (const link of $$('[data-page]')) {
    const selected = link.dataset.page === model.page;
    if (selected) link.setAttribute('aria-current', 'page');
    else link.removeAttribute('aria-current');
    $(`#page-${link.dataset.page}`).hidden = !selected;
  }
  const [title, subtitle] = pages[model.page];
  $('#page-title').textContent = title;
  $('#page-subtitle').textContent = subtitle;
  document.title = `Yuva · ${title}`;
  renderDevicePicker();
  subscribeEvents();
}

function renderDevicePicker() {
  $('#device-picker').hidden = !model.ids.length || model.page === 'sorular';
  const options = model.ids.map((id, index) => new Option(model.names.get(id) || `Cihaz ${index + 1}`, id));
  const selector = $('#device-select');
  selector.replaceChildren(...options);
  selector.value = model.selected;
}

function selectDevice(id) {
  if (id === model.selected && id) return;
  stopSubscriptions(model.selectionSubscriptions);
  model.selectionEpoch += 1;
  model.selected = id;
  model.identity = null;
  model.settings = null;
  model.settingsSaved = false;
  model.settingsDirty = false;
  model.state = null;
  notice();
  syncSettings();
  renderDevice();
  subscribeEvents();
  if (!id) return;

  const devicePath = `devices/${id}`;
  model.selectionSubscriptions.push(
    subscribe(`${devicePath}/identity`, (identity) => {
      model.identity = identity;
      if (identity?.name) model.names.set(id, identity.name);
      renderDevicePicker();
      renderDevice();
    }),
    subscribe(`${devicePath}/settings`, (settings) => {
      model.settings = settings || defaultSettings;
      model.settingsSaved = Boolean(settings);
      if (!model.settingsDirty) syncSettings();
      renderDevice();
      initializeMissingSettings();
    }),
    subscribe(`${devicePath}/state`, (state) => {
      const priorStatus = model.state?.status;
      model.state = state;
      renderDevice();
      if (state?.status === 'removed') finalizeRemoval(id);
      else if (state?.status !== priorStatus) initializeMissingSettings();
    }),
  );
}

function formatTime(minutes) {
  const hours = Math.floor(minutes / 60);
  const rest = minutes % 60;
  return hours ? `${hours} sa${rest ? ` ${rest} dk` : ''}` : `${rest} dk`;
}

function renderDevice() {
  const linked = Boolean(model.selected);
  $('#connection-message').hidden = model.online;
  $('#empty-device').hidden = linked;
  $('#device-overview').hidden = !linked;
  $('#settings-empty').hidden = linked;
  $('#settings-content').hidden = !linked;
  $('#empty-title').textContent = model.deviceListLoaded ? 'İlk cihazını eşleştir' : 'Cihazlar yükleniyor…';
  $('#empty-copy').textContent = model.deviceListLoaded ? 'Windows’ta Yuva’yı aç ve uygulamadaki eşleştirme kodunu bu panele gir.' : '';
  $('#device-name').textContent = model.identity?.name || (linked ? 'Cihaz' : '');
  $('#quiz-grade').textContent = !model.settings ? 'Cihazın sınıf ayarı yükleniyor…' : model.settingsSaved
    ? `Ders arası bu cihazın ${model.settings.grade}. sınıf sorularını kullanır.`
    : 'Ders arası başlatmak için Cihaz ayarları bölümünde sınıfı seçip kaydet.';
  const state = model.state;
  const badge = $('#device-status');
  const serverNow = Date.now() + model.serverOffset;
  const { code, label, detail, expiresAt } = devicePresence(state, serverNow, model.online);
  clearTimeout(model.presenceTimer);
  model.presenceTimer = expiresAt === undefined ? null
    : setTimeout(renderDevice, Math.min(presenceTimeoutMs, expiresAt - serverNow));
  badge.dataset.state = code;
  if (badge.textContent !== label) badge.textContent = label;
  const statusDetail = $('#device-status-detail');
  statusDetail.textContent = detail || '';
  statusDetail.hidden = !detail;
  const minutes = state?.usedMinutesToday;
  const limit = model.settings?.dailyLimitMinutes;
  $('#remaining-time').textContent = limit === 0 ? 'Sınır yok' : typeof minutes === 'number' && limit ? formatTime(Math.max(0, limit - minutes)) : '—';
  $('#used-time').textContent = typeof minutes === 'number' ? `Bugün ${formatTime(minutes)} kullanıldı` : '';
  $('#state-updated').textContent = state?.updatedAt ? `Son bildirim ${dateTime.format(state.updatedAt)}` : '';
  const progress = $('#daily-progress');
  progress.hidden = !limit || typeof minutes !== 'number';
  progress.max = limit || 1;
  progress.value = Math.min(minutes || 0, limit || 1);
  const supportsDirectLock = state?.supportsDeviceLock === true;
  $('#direct-lock-help').hidden = state?.status !== 'active' || supportsDirectLock;
  for (const button of $$('[data-command]')) {
    const command = button.dataset.command;
    const allowed = state?.status === 'active' && code !== 'offline' &&
      (command !== 'lock_device' || supportsDirectLock) &&
      (command !== 'remove' || !model.pendingRemovals.has(model.selected));
    const redundant = (command === 'lock' && state?.locked === true) || (command === 'unlock' && state?.locked === false);
    button.disabled = !linked || !model.online || !allowed || redundant;
  }
  const offlineCopy = 'Cihaz bağlantısı geri geldiğinde uzaktan kontroller açılır. Windows’ta Yuva’nın çalıştığını ve cihazın ağa bağlı olduğunu kontrol et.';
  $('#device-offline-copy').hidden = code !== 'offline';
  $('#device-offline-copy').textContent = code === 'offline' ? offlineCopy : '';
  const managementCopy = {
    stopped: 'Yuva bu cihazda kapalı. Windows uygulamasından kaldırabilir veya buradan kaldırmak için cihazda yeniden başlatabilirsin.',
    offline: offlineCopy,
  };
  $('#management-copy').textContent = managementCopy[code] || 'Yuva’yı bu cihazda durdur veya kaldır.';
  renderSiteFilter(state, code);
  $('#open-pair').disabled = !model.online;
  $('button[type=submit]', $('#device-settings')).disabled = !model.online || !model.settings || code === 'removed';
}

function renderSiteFilter(state, deviceStatus) {
  const categories = Object.values(model.settings?.blockedCategories || {}).filter(Boolean).length;
  const sites = model.settings?.blockedSites?.length || 0;
  const hasRules = categories + sites > 0;
  const savedRules = [categories && `${categories} kategori`, sites && `${sites} ek site`].filter(Boolean).join(' ve ');
  $('#filter-settings-status').textContent = model.settings && hasRules
    ? `${savedRules} panele kaydedildi.`
    : model.settings ? 'Kaydedilmiş site kuralı yok.' : '';

  let badge = ['pending', 'Filtre durumu bekleniyor', ''];
  if (deviceStatus === 'removed') {
    badge = ['closed', 'Cihaz kaldırıldı', ''];
  } else if (deviceStatus === 'stopped') {
    badge = ['closed', 'Yuva durduruldu', 'Filtreyi kullanmak için Windows’ta Yuva’yı yeniden aç.'];
  } else if (deviceStatus === 'offline') {
    badge = ['offline', 'Çevrimdışı', 'Cihaz bağlandığında filtre durumu güncellenir.'];
  } else if (deviceStatus === 'unverified' || !model.online) {
    badge = ['pending', 'Durum doğrulanamıyor', 'Panel bağlantısı bekleniyor.'];
  } else if (state && state.filterMode !== 'pac') {
    badge = ['update', 'Güncelleme gerekli', 'Yeni filtreyi kullanmak için Windows’taki Yuva uygulamasını güncelle.'];
  } else if (state?.status === 'active' && state.filterActive === true) {
    const detail = model.settings?.siteFilterEnabled === false
      ? 'Kapatma tercihi kaydedildi. Cihazın durum bildirmesi bekleniyor.'
      : 'Filtre, Windows sistem proxy ayarını kullanan tarayıcılarda çalışıyor.';
    badge = ['open', 'Filtre açık', detail];
  } else if (state?.filterPhase === 'waiting_rules' && hasRules) {
    badge = ['pending', 'Kurallar cihaza iletiliyor', 'Windows’un panelde kaydedilen kuralları alması bekleniyor.'];
  } else if (Object.hasOwn(filterPhases, state?.filterPhase)) {
    badge = filterPhases[state.filterPhase];
  } else if (state) {
    const tip = hasRules ? 'Windows’ta Yuva → Ebeveyn seçenekleri → Site filtresini başlat yolunu izle.'
      : 'Başlatmadan önce bir site ya da kategori seçip ayarları kaydet.';
    badge = ['closed', 'Başlatılmalı', tip];
  }
  const [code, label, detail] = badge;
  const filter = $('#filter-status');
  filter.dataset.state = code;
  if (filter.textContent !== label) filter.textContent = label;
  $('#filter-status-copy').textContent = detail;
  renderFilterToggle(state, deviceStatus);
}

function canToggleFilter() {
  return model.online && model.settingsSaved && model.state?.siteFilterControl === true &&
    model.state.status !== 'removed' && !model.pendingFilterToggles.has(model.selected);
}

function renderFilterToggle(state, deviceStatus) {
  const control = $('#filter-toggle');
  const enabled = model.settings?.siteFilterEnabled !== false;
  control.setAttribute('aria-checked', String(enabled));
  control.disabled = !canToggleFilter();
  $('#filter-toggle-value').textContent = enabled ? 'Açık' : 'Kapalı';
  $('#filter-control-copy').textContent = state && state.siteFilterControl !== true
    ? 'Panelden açıp kapatmak için Windows’taki Yuva uygulamasını güncelle.'
    : deviceStatus === 'offline' || deviceStatus === 'stopped'
      ? 'Değişiklik cihaz yeniden bağlandığında uygulanır.'
      : 'Windows’ta ebeveyn onayı verildikten sonra bu ayar cihazda uygulanır.';
}

async function toggleSiteFilter() {
  if (!canToggleFilter()) return;
  const { selected, selectionEpoch, pendingFilterToggles } = model;
  const enabled = model.settings.siteFilterEnabled === false;
  pendingFilterToggles.add(selected);
  renderDevice();
  try {
    await set(deviceRef(selected, 'settings/siteFilterEnabled'), enabled);
    if (model.selectionEpoch === selectionEpoch)
      notice(enabled ? 'Site filtresini açma tercihi kaydedildi.' : 'Site filtresini kapatma tercihi kaydedildi.');
  } catch (error) {
    if (model.selectionEpoch === selectionEpoch) notice(errorText(error), 'error');
  } finally {
    pendingFilterToggles.delete(selected);
    renderDevice();
  }
}

function subscribeEvents() {
  model.eventSubscription?.();
  model.eventSubscription = null;
  renderEvents(null);
  if (!model.selected || model.page !== 'cihazlar') return;
  const recent = query(deviceRef(model.selected, 'events'), orderByChild('timestamp'), limitToLast(30));
  model.eventSubscription = subscribe(recent, renderEvents);
}

function renderEvents(events) {
  const rows = Object.values(events || {}).sort((left, right) => right.timestamp - left.timestamp).map((event) => {
    const [label, icon] = activity[event.type] || ['Etkinlik', 'info'];
    const summary = element('div');
    summary.append(element('strong', label, 'event-title'));
    if (event.detail) summary.append(element('span', event.detail, 'event-note'));
    const item = element('li');
    const symbol = renderIcon(element('span', undefined, 'event-icon'), icon);
    symbol.dataset.icon = icon;
    const timestamp = element('time', dateTime.format(event.timestamp));
    timestamp.dateTime = new Date(event.timestamp).toISOString();
    item.append(symbol, summary, timestamp);
    return item;
  });
  $('#event-list').replaceChildren(...rows);
  $('#activity-empty').hidden = rows.length > 0;
}

function syncSettings() {
  const form = $('#device-settings');
  const settings = model.settings || defaultSettings;
  form.elements.grade.value = settings.grade;
  form.elements.minutes.value = settings.dailyLimitMinutes;
  for (const category of Object.keys(defaultSettings.blockedCategories)) {
    form.elements[category].checked = settings.blockedCategories[category] === true;
  }
  model.blockedSitesDraft = Array.isArray(settings.blockedSites) ? [...settings.blockedSites] : [];
  $('#blocked-site-input').value = '';
  blockedSiteFeedback();
  renderBlockedSites();
}

function blockedSiteFeedback(message = '', error = false) {
  const feedback = $('#blocked-site-feedback');
  feedback.textContent = message;
  feedback.hidden = !message;
  feedback.dataset.error = error;
}

function renderBlockedSites() {
  const list = $('#blocked-sites-list');
  list.replaceChildren(...model.blockedSitesDraft.map((hostname) => {
    const item = element('li');
    const remove = element('button', undefined, 'icon-button');
    remove.type = 'button';
    remove.setAttribute('aria-label', `${hostname} alan adını kaldır`);
    remove.dataset.blockedSite = hostname;
    remove.append(renderIcon(element('span'), 'x'));
    item.append(element('span', hostname), remove);
    return item;
  }));
  list.hidden = !model.blockedSitesDraft.length;
}

function addBlockedSite() {
  const input = $('#blocked-site-input');
  if (!input.value.trim()) return true;
  const hostname = normalizeBlockedHostname(input.value);
  if (!hostname) {
    blockedSiteFeedback('Geçerli bir alan adı veya HTTP/HTTPS bağlantısı gir.', true);
    input.focus();
    return false;
  }
  const duplicate = model.blockedSitesDraft.includes(hostname);
  if (!duplicate && model.blockedSitesDraft.length >= blockedSiteLimit) {
    blockedSiteFeedback('En fazla 20 site eklenebilir. Yeni bir site eklemek için bir alan adını kaldır.', true);
    input.focus();
    return false;
  }
  if (!duplicate) {
    model.blockedSitesDraft.push(hostname);
    model.settingsDirty = true;
    renderBlockedSites();
  }
  input.value = '';
  blockedSiteFeedback(duplicate ? 'Bu alan adı listede zaten var.' : 'Alan adı listeye eklendi. Uygulamak için ayarları kaydet.');
  return true;
}

async function initializeMissingSettings() {
  const { selected, selectionEpoch, pendingDefaultSettings } = model;
  const status = model.state?.status;
  if (!selected || !model.online || model.settings !== defaultSettings || model.settingsDirty ||
      (status !== 'active' && status !== 'stopped') || pendingDefaultSettings.has(selected)) return;
  pendingDefaultSettings.add(selected);
  try {
    await runTransaction(deviceRef(selected, 'settings'), (current) => current === null ? defaultSettings : undefined,
      { applyLocally: false });
  } catch {
    if (model.selectionEpoch === selectionEpoch && !model.settingsSaved && !model.settingsDirty) {
      notice('Başlangıç ayarları kaydedilemedi. Cihaz ayarları bölümünden tekrar kaydetmeyi dene.', 'error');
    }
  } finally {
    pendingDefaultSettings.delete(selected);
  }
}

function ensureOnline() {
  if (!model.online) throw userError('Veritabanı bağlantısı bekleniyor.');
}

function ensureDeviceAvailable(id) {
  ensureOnline();
  if (id !== model.selected || model.state?.status !== 'active') {
    throw userError('Cihaz şu anda komut alamıyor. Cihaz durumunu kontrol et.');
  }
  if (devicePresence(model.state, Date.now() + model.serverOffset, model.online).code === 'offline') {
    throw userError('Cihaz çevrimdışı. Cihaz bağlandığında tekrar dene.');
  }
}

async function pair(code) {
  ensureOnline();
  const normalized = normalizePairingCode(code);
  if (!normalized) {
    throw userError('Windows uygulamasındaki kodu eksiksiz gir.');
  }
  const { uid } = model.user;
  const digest = await crypto.subtle.digest('SHA-256', new TextEncoder().encode(normalized.compact));
  const hash = [...new Uint8Array(digest)].map((byte) => byte.toString(16).padStart(2, '0')).join('');
  try {
    const pairing = (await get(databaseRef(`pairing/${hash}`))).val();
    if (!pairing?.deviceId) throw userError('Kod bulunamadı. Windows uygulamasından yeni bir kod al.');
    await update(databaseRef(), {
      [`devices/${pairing.deviceId}/ownership`]: { parentId: uid, pairedAt: serverTimestamp() },
      [`devices/${pairing.deviceId}/settings`]: defaultSettings,
      [`parents/${uid}/deviceIds/${pairing.deviceId}`]: true,
      [`pairing/${hash}`]: null,
    });
    if (model.user?.uid === uid) {
      if (model.ids.includes(pairing.deviceId)) selectDevice(pairing.deviceId);
      renderDevicePicker();
      location.hash = '#cihazlar';
      renderPage();
      getDialog('pair').close();
      notice('Cihaz hesabına eklendi.');
    }
  } catch (error) {
    if (error.code === 'PERMISSION_DENIED' || error.code === 'permission-denied') {
      throw userError('Kodun süresi dolmuş veya cihaz eşleştirilmiş olabilir. Windows uygulamasını kontrol et.');
    }
    throw error;
  }
}

async function finalizeRemoval(id) {
  const { uid } = model.user;
  if (model.revoking.has(id)) return;
  model.revoking.add(id);
  try {
    await update(databaseRef(), {
      [`devices/${id}/ownership/revokedAt`]: serverTimestamp(),
      [`parents/${uid}/deviceIds/${id}`]: null,
    });
    stopPendingRemoval(id);
    if (model.user?.uid === uid) notice('Cihaz kaldırıldı.');
  } catch (error) {
    if (model.user?.uid === uid && model.ids.includes(id)) {
      notice(errorText(error), 'error');
    }
  } finally {
    model.revoking.delete(id);
  }
}

function stopPendingRemoval(id) {
  const pending = model.pendingRemovals.get(id);
  if (!pending) return;
  clearTimeout(pending.timer);
  pending.unsubscribe?.();
  model.pendingRemovals.delete(id);
}

function watchPendingRemoval(id) {
  stopPendingRemoval(id);
  const pending = {};
  model.pendingRemovals.set(id, pending);
  pending.timer = setTimeout(() => {
    stopPendingRemoval(id);
    renderDevice();
    if (model.selected === id) notice('Cihaz kaldırma isteğine henüz yanıt vermedi.', 'error');
  }, 300000);
  pending.unsubscribe = subscribe(deviceRef(id, 'state'), (state) => {
    if (state?.status === 'removed') finalizeRemoval(id);
  });
  renderDevice();
}

function renderQuestions() {
  const entries = Object.entries(model.questions);
  const subjects = [...new Set(entries.map(([, question]) => question.subject))].sort((a, b) => a.localeCompare(b, 'tr'));
  const subjectSelect = $('#filter-subject');
  const subject = subjects.includes(subjectSelect.value) ? subjectSelect.value : '';
  subjectSelect.replaceChildren(new Option('Tümü', ''), ...subjects.map((name) => new Option(name, name)));
  subjectSelect.value = subject;
  const grade = $('#filter-grade').value;
  const filtered = entries.filter(([, question]) => (!grade || Number(grade) === question.grade) && (!subject || subject === question.subject));
  filtered.sort(([, a], [, b]) => a.grade - b.grade || a.subject.localeCompare(b.subject, 'tr') || a.text.localeCompare(b.text, 'tr'));

  const rows = filtered.map(([id, question]) => {
    const row = element('tr');
    row.setAttribute('role', 'row');
    const actionsCell = element('td');
    actionsCell.setAttribute('role', 'cell');
    const actions = element('div', undefined, 'table-actions');
    actions.append(questionAction('edit', 'Soruyu düzenle', id), questionAction('delete', 'Soruyu sil', id));
    actionsCell.append(actions);
    const questionText = tableCell(question.text);
    questionText.classList.add('question-text');
    row.append(questionText, tableCell(`${question.grade}. sınıf`, 'Sınıf'), tableCell(question.subject, 'Ders'),
      tableCell(question.options[question.correctIndex], 'Doğru cevap'), actionsCell);
    return row;
  });
  $('#question-list').replaceChildren(...rows);
  $('#question-table').hidden = !rows.length;
  $('#question-empty').hidden = Boolean(rows.length);
  $('#question-empty').textContent = entries.length ? 'Bu filtrelere uygun soru yok.' : 'Henüz soru yok. İlk sorunu ekle.';
}

function questionAction(action, label, id) {
  const button = element('button', undefined, 'icon-button');
  button.type = 'button';
  button.dataset[`${action}Question`] = id;
  button.title = label;
  button.setAttribute('aria-label', label);
  button.append(renderIcon(element('span'), action === 'edit' ? 'edit' : 'trash'));
  return button;
}

function openQuestion(id = '') {
  const form = $('#question-form');
  const question = model.questions[id];
  form.reset();
  form.dataset.question = id;
  setError(form);
  $('#question-dialog-title').textContent = question ? 'Soruyu düzenle' : 'Soru ekle';
  form.elements.grade.value = question?.grade || Number($('#filter-grade').value) || model.settings?.grade || 1;
  form.elements.subject.value = question?.subject || $('#filter-subject').value;
  form.elements.text.value = question?.text || '';
  for (const [index, letter] of [...'abcd'].entries()) {
    form.elements[`option-${letter}`].value = question?.options[index] || '';
  }
  if (question) form.elements.correct.value = String(question.correctIndex);
  openDialog(getDialog('question'));
}

async function saveQuestion(form) {
  ensureOnline();
  const account = model.user.uid;
  const fields = new FormData(form);
  const id = form.dataset.question;
  const subject = fields.get('subject').trim();
  const text = fields.get('text').trim();
  const options = [...'abcd'].map((letter) => fields.get(`option-${letter}`).trim());
  while (options.length && !options.at(-1)) options.pop();
  const correctIndex = Number(fields.get('correct'));
  if (!subject || !text || options.length < 2 || options.some((option) => !option) || !options[correctIndex]) {
    throw userError('Soru, ders ve en az iki ardışık şık gir. Dolu bir şıkkı doğru cevap olarak seç.');
  }
  const questions = databaseRef(`parents/${account}/questions`);
  const target = id ? databaseRef(`parents/${account}/questions/${id}`) : push(questions);
  await set(target, { grade: Number(fields.get('grade')), subject, text, options, correctIndex });
  if (model.user?.uid === account) {
    getDialog('question').close();
    notice(id ? 'Soru güncellendi.' : 'Soru eklendi.');
  }
}

function askConfirm(title, copy, label, operation) {
  const form = $('#confirm-form');
  $('#confirm-title').textContent = title;
  $('#confirm-copy').textContent = copy;
  $('#confirm-action').textContent = label;
  setError(form);
  form.onsubmit = (event) => {
    event.preventDefault();
    submitForm(form, async () => {
      await operation();
      getDialog('confirm').close();
    });
  };
  openDialog(getDialog('confirm'));
}

function sendCommand(id, command, message, target = push(deviceRef(id, 'commands')), fileQuery) {
  ensureDeviceAvailable(id);
  if (command === 'lock_device' && model.state.supportsDeviceLock !== true) {
    throw userError('Bilgisayarı kilitle komutu için Windows’taki Yuva uygulamasını güncelle.');
  }
  const payload = { type: command, createdAt: serverTimestamp() };
  if (message !== undefined) payload.message = message;
  if (fileQuery?.entryId) {
    payload.fileAction = fileQuery.action;
    payload.entryId = fileQuery.entryId;
  }
  return set(target, payload);
}

function resultStatus(text = '', tone = '') {
  const status = $('#result-status');
  status.textContent = text;
  status.dataset.tone = tone;
}

function setResultLoading(busy) {
  const content = $('#result-content');
  content.setAttribute('aria-busy', String(busy));
  $$('[data-file-action]', content).forEach(button => { button.disabled = busy; });
}

function cancelFileCommand(session, request) {
  if (session.kind !== 'files' || !request?.queued) return;
  const cleanup = set(request.command, null)
    .then(() => true, () => false)
    .finally(() => model.fileCancellations.delete(session.deviceId));
  model.fileCancellations.set(session.deviceId, cleanup);
}

function stopResult() {
  const session = model.resultSession;
  model.resultSession = null;
  const request = session?.request;
  request?.unsubscribe?.();
  clearTimeout(request?.timer);
  clearTimeout(session?.expiry);
  if (session) cancelFileCommand(session, request);
  $('#result-content').replaceChildren();
  setResultLoading(false);
  resultStatus();
}

function requestResult(id, kind) {
  stopResult();
  const dialog = getDialog('result');
  const session = { deviceId: id, kind, history: [] };
  model.resultSession = session;
  $('#result-title').textContent = resultTitles[kind];
  openDialog(dialog);
  return loadResult(session, kind === 'files' ? { action: 'list' } : undefined);
}

async function loadResult(session, fileQuery, back = false) {
  if (model.resultSession !== session || session.request) return;
  const { deviceId, kind } = session;
  const result = deviceRef(deviceId, `results/${kind}`);
  const request = { command: push(deviceRef(deviceId, 'commands')) };
  session.request = request;
  resultStatus('Cihazdan yanıt bekleniyor…');
  setResultLoading(true);
  const current = () => model.resultSession === session && session.request === request;
  const finish = () => {
    if (!current()) return false;
    session.request = null;
    request.unsubscribe?.();
    clearTimeout(request.timer);
    setResultLoading(false);
    return true;
  };
  const fail = text => {
    if (!finish()) return;
    cancelFileCommand(session, request);
    resultStatus(text, 'error');
  };
  const expired = 'Sonucun görüntüleme süresi doldu.';
  request.timer = setTimeout(() => fail(kind === 'files'
    ? 'Cihaz yanıt vermedi. Windows’ta Yuva’nın çalıştığından ve ebeveyn seçeneklerinde izinli klasörün seçili olduğundan emin ol.'
    : 'Cihaz yanıt vermedi. Yuva’nın çalıştığından ve bu işlemin cihazda izinli olduğundan emin ol.'), resultLifetime);

  try {
    const cancellation = model.fileCancellations.get(deviceId);
    if (kind === 'files' && cancellation && !await cancellation) {
      throw userError('Önceki dosya isteği sonlandırılamadı. Yeniden dene.');
    }
    if (!current()) return;
    ensureDeviceAvailable(deviceId);
    try {
      await get(result);
    } catch (error) {
      if (error.code !== 'PERMISSION_DENIED' && error.code !== 'permission-denied') throw error;
      if (!current()) return;
      await set(result, null);
    }
    if (!current()) return;
    request.unsubscribe = onValue(result, (snapshot) => {
      const response = snapshot.val();
      if (response?.requestId !== request.command.key || !finish()) return;
      try {
        const remaining = response.createdAt + resultLifetime - (Date.now() + model.serverOffset);
        if (!(remaining > 0)) {
          resultStatus(expired, 'error');
          return;
        }
        const content = fileQuery ? fileResultView(session, fileQuery, back, response.data)
          : displayResult(kind, response.data, dateTime);
        if (!content) return;
        clearTimeout(session.expiry);
        $('#result-content').replaceChildren(content);
        resultStatus(`${dateTime.format(response.createdAt)} tarihinde alındı.`);
        if (fileQuery) {
          getDialog('result').scrollTop = 0;
          content.tabIndex = -1;
          content.focus({ preventScroll: true });
        }
        session.expiry = setTimeout(() => {
          if (model.resultSession !== session) return;
          $('#result-content').replaceChildren();
          if (!session.request) resultStatus(expired, 'error');
        }, remaining);
      } catch {
        resultStatus('Cihazın gönderdiği sonuç okunamadı.', 'error');
      } finally {
        runTransaction(result, (existing) => existing?.requestId === response.requestId ? null : undefined,
          { applyLocally: false }).catch(() => {});
      }
    }, (error) => fail(errorText(error)));
    if (!current()) {
      request.unsubscribe();
      return;
    }
    const sending = sendCommand(deviceId, kind, undefined, request.command, fileQuery);
    request.queued = true;
    await sending;
  } catch (error) {
    fail(errorText(error));
  }
}

function fileResultView(session, query, back, data) {
  const history = back ? session.history.slice(0, -1) : [...session.history];
  if (!back && session.fileQuery) history.push(session.fileQuery);
  const previous = history.at(-1);
  const { view, error } = renderFileResult(data, dateTime, {
    back: previous && (() => loadResult(session, previous, true)),
    open: next => loadResult(session, next),
  });
  if (error) {
    resultStatus(error, 'error');
    return null;
  }
  session.history = history;
  session.fileQuery = query;
  return view;
}

function handleCommand(command) {
  const id = model.selected;
  if (!id) return;
  if (command === 'lock') {
    if (!model.settingsSaved) {
      notice('Ders arası başlatmak için Cihaz ayarları bölümünde sınıfı seçip kaydet.', 'error');
      return;
    }
    const { grade } = model.settings;
    if (model.questionsLoaded && !Object.values(model.questions).some((question) => question.grade === grade)) {
      notice(`Bu cihaz ${grade}. sınıfa ayarlı. Soru bankasına ${grade}. sınıf sorusu ekle veya cihazın sınıfını güncelle.`, 'error');
      return;
    }
  }
  if (Object.hasOwn(resultTitles, command)) {
    requestResult(id, command);
  } else if (command === 'message') {
    const form = $('#message-form');
    form.reset();
    setError(form);
    form.onsubmit = (event) => {
      event.preventDefault();
      submitForm(form, async () => {
        const message = new FormData(form).get('message').trim();
        if (!message) throw userError('Göndermek için bir mesaj yaz.');
        await sendCommand(id, command, message);
        getDialog('message').close();
        notice('Mesaj sıraya alındı. Cihaz mesajı gösterdiğinde Son etkinlikler’de görünür.');
      });
    };
    openDialog(getDialog('message'));
  } else if (command === 'stop' || command === 'remove') {
    const removing = command === 'remove';
    const label = removing ? 'Cihazı kaldır' : 'Yuva’yı durdur';
    const copy = removing ? 'Yuva isteği aldığında Windows cihazından kaldırılır ve cihaz bu hesaptan ayrılır.'
      : 'Yuva isteği aldığında kapanır. Tekrar kullanmak için Windows cihazından başlat.';
    askConfirm(label, copy, removing ? 'Kaldır' : 'Durdur', async () => {
      await sendCommand(id, command);
      if (removing && model.ids.includes(id)) watchPendingRemoval(id);
      notice(removing ? 'Kaldırma isteği cihaza gönderildi.' : 'Durdurma isteği cihaza gönderildi.');
    });
  } else {
    try {
      sendCommand(id, command).then(() => {
        if (model.selected === id) notice(commandNotices[command]);
      }).catch((error) => notice(errorText(error), 'error'));
    } catch (error) {
      notice(errorText(error), 'error');
    }
  }
}

for (let grade = 1; grade <= 12; grade += 1) {
  for (const selector of ['#filter-grade', '#question-grade', '#device-grade']) {
    $(selector).append(new Option(`${grade}. sınıf`, String(grade)));
  }
}

const pairingScanner = bindPairingScanner(getDialog('pair'));
$$('dialog').forEach((dialog) => {
  dialog.addEventListener('cancel', (event) => {
    if ($('form[data-busy]', dialog)) event.preventDefault();
  });
  $$('[data-close]', dialog).forEach((button) => button.addEventListener('click', () => {
    if (!$('form[data-busy]', dialog)) dialog.close();
  }));
});
getDialog('result').addEventListener('close', stopResult);

if (firebase) {
  $('#auth-mode').addEventListener('click', () => setAuthMode(model.authMode === 'login' ? 'create' : 'login'));
  $('#auth-form').addEventListener('submit', (event) => {
    event.preventDefault();
    submitForm(event.currentTarget, async () => {
      const authMethod = model.authMode === 'login' ? signInWithEmailAndPassword : createUserWithEmailAndPassword;
      await authMethod(firebase.auth, $('#email').value.trim(), $('#password').value);
    });
  });
  $('#sign-out').addEventListener('click', () => signOut(firebase.auth).catch((error) => notice(errorText(error), 'error')));
  $('#open-pair').addEventListener('click', () => {
    const form = $('#pair-form');
    form.reset();
    pairingScanner.reset();
    setError(form);
    openDialog(getDialog('pair'));
    if (!pointerIsCoarse.matches) $('#pair-code').focus();
  });
  $('#pair-form').addEventListener('submit', (event) => {
    event.preventDefault();
    pairingScanner.reset();
    submitForm(event.currentTarget, () => pair($('#pair-code').value));
  });
  $('#device-select').addEventListener('change', (event) => selectDevice(event.currentTarget.value));
  $('#device-settings').addEventListener('input', () => { model.settingsDirty = true; });
  $('#filter-toggle').addEventListener('click', toggleSiteFilter);
  $('#add-blocked-site').addEventListener('click', addBlockedSite);
  $('#blocked-site-input').addEventListener('input', () => blockedSiteFeedback());
  $('#blocked-site-input').addEventListener('keydown', (event) => {
    if (event.key === 'Enter' && !event.isComposing) {
      event.preventDefault();
      addBlockedSite();
    }
  });
  $('#blocked-sites-list').addEventListener('click', (event) => {
    const button = event.target.closest('[data-blocked-site]');
    if (!button) return;
    model.blockedSitesDraft = model.blockedSitesDraft.filter((hostname) => hostname !== button.dataset.blockedSite);
    model.settingsDirty = true;
    blockedSiteFeedback();
    renderBlockedSites();
    $('#blocked-site-input').focus();
  });
  $('#device-settings').addEventListener('submit', (event) => {
    event.preventDefault();
    const { selected, selectionEpoch } = model;
    const form = event.currentTarget;
    submitForm(form, async () => {
      ensureOnline();
      if (!addBlockedSite()) return;
      const fields = new FormData(form);
      const settings = {
        grade: Number(fields.get('grade')),
        dailyLimitMinutes: Number(fields.get('minutes')),
        blockedCategories: Object.fromEntries(Object.keys(defaultSettings.blockedCategories).map((category) => [category, fields.has(category)])),
        blockedSites: model.blockedSitesDraft.length ? [...model.blockedSitesDraft] : null,
      };
      await update(deviceRef(selected, 'settings'), settings);
      if (model.selectionEpoch === selectionEpoch) {
        model.settingsDirty = false;
        syncSettings();
        notice('Cihaz ayarları kaydedildi.');
      }
    });
  });
  $('#add-question').addEventListener('click', () => openQuestion());
  $('#filter-grade').addEventListener('change', renderQuestions);
  $('#filter-subject').addEventListener('change', renderQuestions);
  $('#question-form').addEventListener('submit', (event) => {
    event.preventDefault();
    const form = event.currentTarget;
    submitForm(form, () => saveQuestion(form));
  });
  $('#question-list').addEventListener('click', (event) => {
    const button = event.target.closest('button');
    if (!button) return;
    const { editQuestion, deleteQuestion } = button.dataset;
    if (editQuestion) openQuestion(editQuestion);
    if (deleteQuestion) {
      const uid = model.user.uid;
      askConfirm('Soruyu sil', 'Bu soru, soru bankasından kaldırılacak.', 'Sil', async () => {
        ensureOnline();
        await set(databaseRef(`parents/${uid}/questions/${deleteQuestion}`), null);
        notice('Soru silindi.');
      });
    }
  });
  $$('[data-command]').forEach((button) => button.addEventListener('click', () => handleCommand(button.dataset.command)));
  window.addEventListener('hashchange', renderPage);
  window.addEventListener('pageshow', renderDevice);
  window.visualViewport?.addEventListener('resize', () => syncDialogViewport());
  window.visualViewport?.addEventListener('scroll', () => syncDialogViewport());
  document.addEventListener('visibilitychange', () => {
    if (!document.hidden) renderDevice();
  });
  subscribe('.info/connected', (online) => {
    model.online = online === true;
    renderDevice();
    initializeMissingSettings();
  });
  subscribe('.info/serverTimeOffset', (offset) => {
    model.serverOffset = Number(offset) || 0;
    renderDevice();
  });
  onAuthStateChanged(firebase.auth, changeAccount);
}
