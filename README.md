# Yuva

Yuva, Windows x64 bilgisayarlarda günlük kullanım süresi ve kısa ders tekrarları için bir ebeveyn kontrol prototipidir. Ebeveyn, Türkçe web panelinden birden fazla cihazı yönetebilir ve kendi soru bankasını oluşturabilir.

| Klasör | İçerik |
| --- | --- |
| `client-core` | C++ eşleştirme kodu, watchdog, GDI tek kare, Chromium geçmişi, dosya meta verileri ve WFP |
| `client-ui` | C# WinForms kurulum, bildirim alanı, günlük süre ekranı, quiz ve Firebase REST istemcisi |
| `panel` | Firebase SDK kullanan responsive ebeveyn paneli |
| `firebase` | Realtime Database kuralları, emülatör ayarları ve izolasyon testleri |

## Yerelde deneme

Windows 10/11 x64, .NET 10 SDK, Visual Studio C++ masaüstü araçları ve Windows SDK ile paketi derleyin. Yerel Firebase için Node.js 22.12+ ve Java 21+ kullanın.

1. `firebase` klasöründe Auth ve Realtime Database emülatörlerini başlatın.

   ```powershell
   npx --yes firebase-tools@15.37.0 emulators:start --project demo-yuva --only auth,database
   ```

2. Başka bir terminalde `panel` klasöründen web panelini çalıştırın.

   ```powershell
   npm.cmd ci
   npm.cmd run dev
   ```

   Terminalin yazdığı yerel adresi açın ve deneme için bir e-posta/parola hesabı oluşturun.

3. Proje kökünde Windows paketini oluşturun.

   ```powershell
   .\Build-Windows.ps1
   ```

4. `dist\windows\Yuva.exe` dosyasını izlemek istediğiniz Windows hesabında, paket dosyalarıyla aynı klasörden açın. Ekrandaki kurulumu onaylayın ve yerel ebeveyn parolasını belirleyin. Yuva'yı bildirim alanından açın. Paneldeki **Cihaz eşleştir** penceresinde 15 dakikalık kodu elle girin veya QR kodunu telefon kamerasından ya da bir görselden tarayın.

QR taraması ebeveyn panelinde başlatılır. Görüntü tarayıcıda işlenir ve bulunan kod, onay için eşleştirme alanına doldurulur.

Yuva yalnız kurulumun onaylandığı Windows hesabıyla başlar. Bir cihazın sınıfını ayarlayıp o sınıfa soru ekledikten sonra panelde **Kilitle** komutu bir öğrenme arası açar. Doğru cevap erişimi açar. Günlük süre dolunca **Bugünkü süren doldu** ekranı açılır. Ebeveyn erişimi o gün için açabilir. Yeni yerel takvim gününde günlük kilit kendiliğinden kalkar. Sayaç, Windows oturumu açıkken ve son beş dakika içinde giriş etkinliği varken ilerler.

## Cihaz izinleri ve durdurma

- **Ebeveyn seçenekleri** yerel parolayla açılır. Tek kare ve yakın geçmiş izinleri başlangıçta kapalıdır. Dosya listesi için bir yerel klasör seçmek gerekir. İstekler bildirim alanında görünür.
- Ekran görüntüsü en fazla 120 KB JPEG olarak bir kez hazırlanır. Panel görüntülediğinde veya cihaz beş dakika sonunda sonucu temizler. Beş dakikadan eski bir sonuç, cihaz ağ dışındayken de Firebase kurallarından okunamaz. Geçmiş ve dosya listesi de geçici sonuç kullanır.
- **Durdur** başlangıç kaydını kaldırır, kilidi açar ve istemciyle watchdog'u kapatır. Bunun ardından ebeveyn parolasıyla `%APPDATA%\Yuva\app\Yuva.exe` yeniden başlatılabilir. **Kaldır** yerel uygulama dosyalarıyla ayarları da temizler. Panel, cihaz kaldırmayı bildirdiğinde eşleştirme kaydını kapatır. Durmuş veya çevrimdışı bir cihazın uzaktan komutu alması için istemcinin çalışıp bağlanması gerekir. Yerel durdurma ve kaldırma ağ olmadan çalışır.
- Paket içindeki `Yuva.exe`, mevcut kurulumu açabilir. İstemci çalışırken her 30 saniyede bir bağlantı bildirimi gönderir. Son bildirimden 90 saniye sonra panel cihazı çevrimdışı gösterir.
- **Windows oturumu açıldığında Yuva’yı başlat** seçeneği kurulumda ve yerel **Ebeveyn seçenekleri** ekranında bulunur. Watchdog kapatıldığında açık istemci çalışmaya devam eder. Ebeveyn istemciyi durdurabilir veya watchdog kapalıyken kaldırabilir.
- Quiz ve günlük süre ekranı Windows kullanıcı oturumunda tam ekran çalışır. Windows güvenli oturum açma ekranı ve sistem kurtarma kısayolları Windows'un denetimindedir.

## WFP site filtresi

Site filtresi için paketle gelen `Yuva.Filter.exe` bileşenini güvenilir bir derlemeden yönetici olarak hazırlayın. `dist\windows\Set-WfpHelper.ps1` bileşeni `%ProgramFiles%\Yuva` altında yönetici yazma izinli dizine kurar. Güvendiğiniz SHA-256 değeriyle çalıştırın.

```powershell
.\Set-WfpHelper.ps1 -Source .\Yuva.Filter.exe -Sha256 '<güvenilen SHA-256 değeri>'
```

Yuva'da **Ebeveyn seçenekleri → Site filtresini başlat** düğmesini kullanın ve Windows yönetici iznini onaylayın. Paneldeki kategori seçimi, etkin yardımcıya iletilir. WFP bu bilgisayardaki IPv4/IPv6 web bağlantıları için kategori listelerinin DNS ile çözülen IP adreslerini kullanır. Paylaşılan bir IP üzerindeki farklı siteler de etkilenebilir. VPN, proxy ve DNS değişiklikleri filtre kapsamını etkileyebilir. İstemci durduğunda dinamik WFP kuralları kapanır. Yönetici bileşeninin dosyalarını kaldırmak için aynı betiği yönetici olarak `-Remove` ile çalıştırın.

## Kendi Firebase projeniz

Firebase Authentication'da **E-posta/Parola** ve **Anonim** sağlayıcılarını açın. Spark Realtime Database oluşturun ve `firebase/database.rules.json` kurallarını o projeye yükleyin. Panelin gerçek Firebase Web App yapılandırması için [panel kurulumuna](panel/README.md), Windows ayarları ve kuralların testleri için [Firebase sözleşmesine](firebase/README.md) bakın. Windows paketi için `Build-Windows.ps1 -ConfigPath <dosya>` kullanın. Canlı yapılandırmada `projectId`, `apiKey` ve HTTPS `databaseUrl` alanlarını girin ve `authEmulator` alanını çıkarın.

Spark kotası 100 eşzamanlı RTDB bağlantısı, 1 GB depolama ve ayda 10 GB indirmedir. Cihaz ve panel komutlarla ayarları olay üzerinden izler. [Firebase fiyatlandırması](https://firebase.google.com/pricing) · [Cloud Storage plan gereksinimleri](https://firebase.google.com/docs/storage/faqs-storage-changes-announced-sept-2024)
