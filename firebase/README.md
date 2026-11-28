# Yuva Firebase

Windows istemcisi Firebase Anonymous Authentication ile cihaz kimliğini, ebeveyn paneli ise Firebase e-posta ve parola oturumunu kullanır. Cihaz kimliği anonim hesabın UID'sidir. Realtime Database kuralları ebeveyn yetkisini bu UID için kaydedilmiş sahiplikten doğrular.

## Yerel geliştirme

Node.js 20+ ve Java 21+ ile bu klasörde emülatörleri başlatın.

```powershell
npx --yes firebase-tools@15.37.0 emulators:start --project demo-yuva --only auth,database
```

| Ayar | Değer |
| --- | --- |
| Auth proje kimliği | `demo-yuva` |
| Auth emülatörü | `http://127.0.0.1:9099` |
| Database emülatörü | `http://127.0.0.1:9000` |
| Database URL | `http://127.0.0.1:9000?ns=demo-yuva-default-rtdb` |
| Database namespace | `demo-yuva-default-rtdb` |

Firebase CLI kuralları `demo-yuva-default-rtdb` ad alanına yükler. Windows REST istemcisi namespace değerini `ns` sorgu parametresi olarak her Database çağrısında iletir. Auth REST çağrıları emülatörde `http://127.0.0.1:9099/identitytoolkit.googleapis.com/v1/` ve `http://127.0.0.1:9099/securetoken.googleapis.com/v1/` yollarını kullanır.

Çalışan emülatörleri durdurduktan sonra izolasyon testlerini çalıştırın.

```powershell
npx --yes firebase-tools@15.37.0 emulators:exec --project demo-yuva --only auth,database 'node --test rules.test.mjs'
```

Firebase konsolunda canlı proje için E-posta/Parola ve Anonim oturum açmayı etkinleştirin, bir Realtime Database oluşturun ve `database.rules.json` dosyasını ilgili projeye yayınlayın. Windows istemcisine proje API anahtarını ve Database URL'sini, panele Firebase Web App yapılandırmasını girin. Kullanıcı ve uygulama kimlik bilgileri kişisel çalışma ortamlarında saklanır.

## Eşleştirme

Cihaz 80 bit rastgele değer üretir ve Crockford Base32 ile `YUVA-XXXX-XXXX-XXXX-XXXX` biçiminde gösterir. Kodun tireleri kaldırılmış ve büyük harfe çevrilmiş UTF-8 metnini SHA-256 ile özetleyin. RTDB anahtarı 64 karakterli küçük harfli hex dizisidir.

Anonim cihaz kökte tek bir çok yollu güncelleme gönderir. Aşağıdaki `serverTimestamp()` gösterimi REST için `{ ".sv": "timestamp" }` değerine karşılık gelir.

```js
{
  [`devices/${deviceId}/identity`]: { name: deviceName, pairingHash: hash },
  [`pairing/${hash}`]: { deviceId, createdAt: serverTimestamp() }
}
```

Kodu yenilerken aynı güncellemeye varsa önceki hash'in kaydını `null` olarak ekleyin. Geçerlilik sunucu saatinden itibaren 15 dakikadır. Ebeveyn, kodla hesaplanan `/pairing/{hash}` yolunu noktasal olarak okur. Ardından sahiplik, cihaz indeksi ve davetin silinmesi tek bir kök güncellemesinde gerçekleşir.

```js
{
  [`devices/${deviceId}/ownership`]: { parentId, pairedAt: serverTimestamp() },
  [`parents/${parentId}/deviceIds/${deviceId}`]: true,
  [`pairing/${hash}`]: null
}
```

Ebeveyn aynı güncellemede `devices/{deviceId}/settings` yoluna ilk cihaz ayarlarını da yazabilir. Kurallar önceki sahiplik ve ayar kaydının boş olmasını ve yeni sahipliğin aynı ebeveyne verilmesini doğrular. Kullanılmış veya süresi dolmuş kodla sahiplik alınamaz. Cihaz değişmez anonim UID'sini koruyabilmek için Auth yenileme anahtarını yerelde Windows kullanıcı hesabına bağlı olarak saklar.

## Veri yolları

| Yol | Yazma ve okuma | Alanlar |
| --- | --- | --- |
| `/parents/{uid}/deviceIds` | Ebeveyn kendi indeksini okur | `{ deviceUid: true }` |
| `/devices/{id}/identity` | Cihaz eşleme sırasında yazar, cihaz ve sahibi okur | `name` 1–80, `pairingHash` |
| `/devices/{id}/ownership` | Ebeveyn atomik olarak oluşturur veya kaldırıldığını işaretler, cihaz ve sahibi okur | `parentId`, `pairedAt`, `revokedAt` (kaldırıldığında) |
| `/devices/{id}/settings` | Ebeveyn yazar, cihaz ve sahibi okur | `grade` 1–12, `dailyLimitMinutes` 0–1440, `blockedCategories` içinde `social`, `games`, `adult` boolean değerleri, isteğe bağlı `blockedSites` listesi ve boolean `siteFilterEnabled`. `0` günlük süre sınırını kapatır. |
| `/devices/{id}/state` | Cihaz yazar, cihaz ve sahibi okur | `status` (`active`, `stopped`, `removed`), `locked`, `usedMinutesToday` 0–1440, `updatedAt`, isteğe bağlı `reportsPresence: true`, `supportsDeviceLock: true`, `siteFilterControl: true`, boolean `filterActive`, `filterMode: "pac"` ve `filterPhase` |
| `/devices/{id}/commands/{commandId}` | Ebeveyn oluşturur, cihaz ve ebeveyn okur ve silebilir | `type`, `createdAt`, `message` (sadece `message` tipi, 1–500 karakter), `files` için isteğe bağlı `fileAction` ve `entryId` |
| `/devices/{id}/events/{eventId}` | Cihaz oluşturur, cihaz ve ebeveyn okur ve silebilir | `type`, `timestamp`, isteğe bağlı `detail` (en çok 500 karakter) |
| `/devices/{id}/results/{type}` | Cihaz üretir, ebeveyn okur, cihaz ve ebeveyn silebilir | `requestId`, `createdAt`, `data` |
| `/parents/{uid}/questions/{questionId}` | Ebeveyn kendi bankasını yönetir, bağlı cihaz sınıfına göre okur | `grade` 1–12, `subject` 1–80, `text` 1–500, sıralı `options` 2–4 seçenek (her biri 1–180 karakter), sıfır tabanlı `correctIndex` |

Komut tipleri `lock`, `lock_device`, `unlock`, `message`, `screenshot`, `history`, `files`, `stop` ve `remove` değerleridir. `lock` ders arası başlatır. `lock_device` ebeveynin açacağı kilidi başlatır ve yalnızca `supportsDeviceLock: true` rapor eden cihazlara gönderilir. Olay tipleri `locked`, `unlocked`, `quiz_correct`, `quiz_incorrect`, `started`, `stopped`, `removed`, `message`, `screenshot`, `history`, `files` ve `error` değerleridir. Komut ve olay kimlikleri için SDK `push()` anahtarı veya eşdeğer benzersiz URL uyumlu kimlik kullanılır.

`blockedSites` en çok 20 küçük harfli ASCII alan adını sıralı bir dizi olarak saklar. Her etiket 1–63, alan adı en çok 253 karakterdir. Uluslararası alan adları istemcide Punycode'a dönüştürülür. Yollar, bağlantı noktaları, joker karakterler, IP adresleri ve sonda kalan nokta kabul edilmez. Alan yoksa liste boştur. PAC destekleyen Windows istemcisi filtre kapalıyken de `filterMode: "pac"` bildirir. Güncel `filterActive` değeri filtrenin o sırada çalışıp çalışmadığını gösterir.

Ebeveyn `siteFilterEnabled` ile site filtresine izin verebilir veya filtreyi durdurabilir. Alanı içermeyen kayıtlar izin verilmiş olarak yorumlanır. Cihaz bu ayarı desteklediğini `siteFilterControl: true` ile bildirir. Yerel site filtresi onayı Windows’ta verilir.

Cihaz, `filterMode: "pac"` ve `filterActive: false` ile isteğe bağlı bir `filterPhase` bildirebilir. Geçerli değerler `waiting_rules`, `needs_approval`, `starting`, `proxy_conflict`, `managed_proxy`, `start_failed`, `restore_failed` ve `disabled_by_parent`.

`files` komutunda `fileAction` alanı `list` veya `preview` olabilir. `entryId` cihazın verdiği, 32 küçük harfli onaltılık karakterden oluşan kimliktir. Klasör gezintisi için isteğe bağlı, önizleme için zorunludur ve açıkça belirtilen bir eylemle birlikte gönderilir. Kimlik içermeyen `list` komutu cihazda izin verilen kök klasörü listeler. İki alanı da içermeyen eski komut kök klasörü listeler.

Toplu `devices/{id}` ve `parents/{uid}` okumaları kapalıdır. Panel gerekli alt yolları ayrı dinler ve olay listesi için en yeni 30 kaydı çeker. Cihaz, manuel kilit isteğinde soruları sınıfa göre okur. REST örneğinde `orderBy=%22grade%22&equalTo=4` yalnızca 4. sınıf sorularını alır.

Kaldırırken cihaz yerel kapatmayı tamamladıktan sonra `state.status` değerini `removed` olarak bildirir. Panel, onayı aldıktan sonra `devices/{id}/ownership/revokedAt` için sunucu zamanını ve `parents/{uid}/deviceIds/{id}` için `null` değerini tek güncellemede yazar. Durdurma cihazı listede tutar.

## Geçici sonuç ve veri kullanımı

Cihaz yalnızca sahibinin son beş dakika içinde oluşturduğu, mevcut ve uygun türdeki komut için sonuç kaydedebilir. Cihaz sonucu yazarken aynı atomik güncellemede komutu siler.

```js
{
  [`devices/${deviceId}/results/${type}`]: { requestId, createdAt: serverTimestamp(), data },
  [`devices/${deviceId}/commands/${requestId}`]: null
}
```

`screenshot` tek bir JPEG karesinin en çok 160.000 karakterlik Base64 verisidir. `history` ve `files` en çok 48.000 karakterlik JSON dizi metnidir. Her tür için son sonuç tutulur. Panel sonucu gördükten sonra siler ve görüntüleme verisini geçici bellekte tutar. Kurallar beş dakikadan eski sonuçların okunmasını engeller. Eski sonuçlar cihaz veya ebeveyn tarafından silinene ya da yenisi tarafından üzerine yazılana kadar veritabanında yer kaplar.

Spark planında Realtime Database 100 eşzamanlı bağlantı, 1 GB depolama ve ayda 10 GB indirme içerir. Ekran görüntüsü RTDB'de tek kare olarak tutulur. [Firebase fiyatlandırması](https://firebase.google.com/pricing) · [Cloud Storage plan koşulları](https://firebase.google.com/docs/storage/faqs-storage-changes-announced-sept-2024)
