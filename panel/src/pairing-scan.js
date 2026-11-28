import { imageDimensionsFromStream } from 'image-dimensions';
import { normalizePairingCode } from './pairing-code.js';

const allowedImages = new Set(['png', 'jpeg', 'webp']);
const maxFileSize = 10 * 1024 * 1024;
const maxImagePixels = 24_000_000;

export function bindPairingScanner(dialog) {
  const codeInput = dialog.querySelector('#pair-code');
  const cameraButton = dialog.querySelector('#pair-camera');
  const stopButton = dialog.querySelector('#pair-camera-stop');
  const imageButton = dialog.querySelector('#pair-image');
  const fileInput = dialog.querySelector('#pair-image-file');
  const video = dialog.querySelector('#pair-video');
  const feedback = dialog.querySelector('#pair-scan-status');
  const canvas = document.createElement('canvas');
  const context = canvas.getContext('2d', { willReadFrequently: true });
  let operation = 0;
  let stream = null;
  let frameTimer = null;

  function status(message = '', error = false) {
    if (feedback.textContent !== message) feedback.textContent = message;
    feedback.hidden = !message;
    feedback.dataset.tone = error ? 'error' : 'info';
  }

  function stop() {
    operation += 1;
    clearTimeout(frameTimer);
    const previousStream = stream;
    stream = null;
    previousStream?.getTracks().forEach((track) => track.stop());
    if (video.srcObject) {
      video.pause();
      video.srcObject = null;
    }
    video.hidden = true;
    stopButton.hidden = true;
    cameraButton.hidden = false;
    canvas.width = 0;
    canvas.height = 0;
  }

  function reset() {
    stop();
    fileInput.value = '';
    status();
  }

  function isCurrent(id) {
    return id === operation && dialog.open && !document.hidden;
  }

  function decode(decoder, source, width, height, maxSide, inversionAttempts) {
    const scale = Math.min(1, maxSide / Math.max(width, height));
    const displayWidth = Math.max(1, Math.round(width * scale));
    const displayHeight = Math.max(1, Math.round(height * scale));
    if (canvas.width !== displayWidth || canvas.height !== displayHeight) {
      canvas.width = displayWidth;
      canvas.height = displayHeight;
    }
    context.clearRect(0, 0, displayWidth, displayHeight);
    context.fillStyle = '#fff';
    context.fillRect(0, 0, displayWidth, displayHeight);
    context.drawImage(source, 0, 0, displayWidth, displayHeight);
    const frame = context.getImageData(0, 0, displayWidth, displayHeight);
    return decoder(frame.data, displayWidth, displayHeight, { inversionAttempts })?.data;
  }

  function acceptCode(contents) {
    const code = normalizePairingCode(contents);
    if (!code) return false;
    stop();
    codeInput.value = code.formatted;
    status('Yuva kodu okundu. Devam etmek için Eşleştir’e bas.');
    dialog.querySelector('button[type=submit]').focus({ preventScroll: true });
    return true;
  }

  function readVideo(decoder, id) {
    if (!isCurrent(id)) return;
    if (video.readyState >= 2 && video.videoWidth && video.videoHeight) {
      try {
        const contents = decode(decoder, video, video.videoWidth, video.videoHeight, 960, 'dontInvert');
        if (contents !== undefined) {
          if (acceptCode(contents)) return;
          status('Bu QR kodu bir Yuva eşleştirme kodu içermiyor.', true);
        }
      } catch {
        stop();
        status('Kamera görüntüsü okunamadı. Görsel seçebilir veya kodu yazabilirsin.', true);
        return;
      }
    }
    frameTimer = setTimeout(() => readVideo(decoder, id), 180);
  }

  async function startCamera() {
    reset();
    if (!window.isSecureContext || !navigator.mediaDevices?.getUserMedia || !context) {
      status('Kamera bu tarayıcıda kullanılamıyor. Görsel seçebilir veya kodu yazabilirsin.', true);
      return;
    }
    const id = operation;
    cameraButton.hidden = true;
    stopButton.hidden = false;
    stopButton.focus();
    status('Kamerayı açmak için tarayıcı izni bekleniyor…');
    try {
      const acquired = await navigator.mediaDevices.getUserMedia({
        video: { facingMode: { ideal: 'environment' }, width: { ideal: 1280 }, height: { ideal: 720 } },
        audio: false,
      });
      if (!isCurrent(id)) {
        acquired.getTracks().forEach((track) => track.stop());
        return;
      }
      stream = acquired;
      for (const track of acquired.getVideoTracks()) {
        track.addEventListener('ended', () => {
          if (!isCurrent(id)) return;
          stop();
          status('Kamera bağlantısı kesildi. Görsel seçebilir veya kodu yazabilirsin.', true);
        }, { once: true });
      }
      video.srcObject = stream;
      video.hidden = false;
      const [{ default: decoder }] = await Promise.all([import('jsqr'), video.play()]);
      if (!isCurrent(id)) return;
      status('Windows uygulamasındaki QR kodunu kameraya göster.');
      readVideo(decoder, id);
    } catch (error) {
      if (!isCurrent(id)) return;
      stop();
      const cause = error?.name === 'NotAllowedError' ? 'Kamera izni verilmedi.'
        : error?.name === 'NotFoundError' ? 'Kamera bulunamadı.' : 'Kamera başlatılamadı.';
      status(`${cause} Görsel seçebilir veya kodu yazabilirsin.`, true);
    }
  }

  async function scanImage(file) {
    reset();
    const id = operation;
    if (!file || file.size === 0 || file.size > maxFileSize) {
      status('En fazla 10 MB boyutunda bir PNG, JPEG veya WebP görseli seç.', true);
      return;
    }
    status('Görselde Yuva kodu aranıyor…');
    let bitmap;
    try {
      const dimensions = await imageDimensionsFromStream(file.stream());
      if (!isCurrent(id)) return;
      if (!allowedImages.has(dimensions?.type)) {
        status('PNG, JPEG veya WebP biçiminde bir görsel seç.', true);
        return;
      }
      if (dimensions.width * dimensions.height > maxImagePixels) {
        status('Görsel çok büyük. QR kodunu kırpıp tekrar dene.', true);
        return;
      }
      if (!context || typeof createImageBitmap !== 'function') throw new Error('Image decoding unavailable');
      const { default: decoder } = await import('jsqr');
      if (!isCurrent(id)) return;
      bitmap = await createImageBitmap(file);
      if (!isCurrent(id)) return;
      const contents = decode(decoder, bitmap, bitmap.width, bitmap.height, 1600, 'attemptBoth');
      if (contents !== undefined && acceptCode(contents)) return;
      const message = contents === undefined ? 'Görselde QR kodu bulunamadı. Daha net bir görsel seç veya kodu yaz.'
        : 'Bu QR kodu bir Yuva eşleştirme kodu içermiyor.';
      status(message, true);
    } catch {
      if (isCurrent(id)) status('Görsel okunamadı. Başka bir görsel seçebilir veya kodu yazabilirsin.', true);
    } finally {
      bitmap?.close();
      if (isCurrent(id)) {
        canvas.width = 0;
        canvas.height = 0;
      }
    }
  }

  function interrupt() {
    if (stopButton.hidden) {
      reset();
    } else {
      stop();
      status('Kamera kapatıldı. Yeniden tarayabilir veya kodu yazabilirsin.');
    }
  }

  cameraButton.addEventListener('click', startCamera);
  stopButton.addEventListener('click', () => {
    interrupt();
    cameraButton.focus();
  });
  imageButton.addEventListener('click', () => {
    reset();
    fileInput.click();
  });
  fileInput.addEventListener('change', () => {
    const file = fileInput.files?.[0];
    if (file) scanImage(file);
  });
  dialog.addEventListener('cancel', reset);
  dialog.addEventListener('close', () => {
    if (!dialog.open) {
      reset();
      codeInput.value = '';
    }
  });
  document.addEventListener('visibilitychange', () => {
    if (document.hidden && dialog.open) interrupt();
  });
  window.addEventListener('pagehide', reset);
  return { reset };
}
