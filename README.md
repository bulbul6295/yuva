# Yuva

Yuva, Windows x64 bilgisayarlarda günlük kullanım süresi ve kısa ders tekrarları için bir ebeveyn kontrol prototipidir. Ebeveyn, Türkçe web panelinden birden fazla cihazı yönetebilir ve kendi soru bankasını oluşturabilir.

| Klasör | İçerik |
| --- | --- |
| `client-core` | C++ eşleştirme kodu, watchdog, GDI tek kare, Chromium geçmişi ve dosya meta verileri |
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

4. `dist\windows\Yuva.exe` dosyasını yönetmek istediğiniz Windows hesabında, paket dosyalarıyla aynı klasörden açın. Ekrandaki kurulumu onaylayın, yerel ebeveyn parolasını belirleyin ve kullanacağınız izinleri seçin. Yuva'yı bildirim alanından açın. Paneldeki **Cihaz eşleştir** penceresinde 15 dakikalık kodu elle girin veya QR kodunu telefon kamerasından ya da bir görselden tarayın.

### Var olan kurulumu güncelleme

Yuva’yı **Ebeveyn seçenekleri → Durdur** ile kapatın. Güvendiğiniz güncel paketi açın ve paket klasöründe şu PowerShell komutunu çalıştırın.

```powershell
.\Update-Yuva.ps1 -Sha256 ((Get-Content -LiteralPath .\Yuva.sha256 -Raw).Trim())
```

Betik yeni `Yuva.exe` dosyasını aynı Windows hesabının mevcut kurulumuna geçirir. Eşleştirme, parola ve cihaz ayarları korunur. Paketten `Yuva.exe` dosyasını tekrar açın ve yerel ebeveyn parolasıyla Yuva’yı başlatın.

QR taraması ebeveyn panelinde başlatılır. Görüntü tarayıcıda işlenir ve bulunan kod, onay için eşleştirme alanına doldurulur.

Yuva yalnız kurulumun onaylandığı Windows hesabıyla başlar. **Ders arası başlat**, cihazın sınıfına uygun bir soru açar. Doğru cevap erişimi açar. **Bilgisayarı kilitle** seçili cihazda ebeveyn kilidini açar. Erişimi paneldeki **Kilidi aç** düğmesiyle veya cihazdaki ebeveyn parolasıyla geri verebilirsiniz.

Sayaç, Windows oturumu açıkken ve son beş dakika içinde giriş etkinliği varken ilerler. Günlük sınırın %80'i kullanıldığında çocuk kalan süreyi gösteren bir uyarı alır ve çalışmaya devam edebilir. Günlük süre dolunca **Bugünkü süren doldu** ekranı açılır. Ebeveyn aynı gün erişimi açabilir. Yeni yerel takvim gününde günlük kilit kendiliğinden kalkar.

## Cihaz izinleri ve durdurma

- **Ebeveyn seçenekleri** yerel parolayla açılır. Tek kare ve yakın geçmiş için kurulumda veya cihazda ayrı ayrı izin verilebilir. İstekler bildirim alanında görünür.
- **Dosya yöneticisi** için kurulumda veya Windows’taki ebeveyn seçeneklerinde bir klasör seçin. Panel, bu klasörün içini ve alt klasörlerini gösterir. Desteklenen metin dosyaları için boyutu sınırlı bir önizleme açılabilir.
- **Mesaj gönder**, ebeveynin yazdığı metni açık Windows oturumunda kapatılabilir bir Yuva penceresinde gösterir. Teslim edildiğinde paneldeki **Son etkinlikler** bölümünde görünür.
- Ekran görüntüsü en fazla 120 KB JPEG olarak bir kez hazırlanır. Panel görüntülediğinde veya cihaz beş dakika sonunda sonucu temizler. Beş dakikadan eski bir sonuç, cihaz ağ dışındayken de Firebase kurallarından okunamaz. Geçmiş ve dosya listesi de geçici sonuç kullanır.
- **Durdur** başlangıç kaydını kaldırır, kilidi açar ve istemciyle watchdog'u kapatır. Bunun ardından ebeveyn parolasıyla `%APPDATA%\Yuva\app\Yuva.exe` yeniden başlatılabilir. **Kaldır** yerel uygulama dosyalarıyla ayarları da temizler. Panel, cihaz kaldırmayı bildirdiğinde eşleştirme kaydını kapatır. Durmuş veya çevrimdışı bir cihazın uzaktan komutu alması için istemcinin çalışıp bağlanması gerekir. Yerel durdurma ve kaldırma ağ olmadan çalışır.
- Paket içindeki `Yuva.exe`, mevcut kurulumu açabilir. İstemci çalışırken her 30 saniyede bir bağlantı bildirimi gönderir. Son bildirimden 90 saniye sonra panel cihazı çevrimdışı gösterir.
- **Windows oturumu açıldığında Yuva’yı başlat** seçeneği kurulumda ve yerel **Ebeveyn seçenekleri** ekranında bulunur. Watchdog kapatıldığında açık istemci çalışmaya devam eder. Ebeveyn istemciyi durdurabilir veya watchdog kapalıyken kaldırabilir.
- Quiz ve günlük süre ekranı Windows kullanıcı oturumunda tam ekran çalışır. Windows güvenli oturum açma ekranı ve sistem kurtarma kısayolları Windows'un denetimindedir.

## Windows site filtresi

Panelde **Cihaz ayarları** içinden bir kategori veya **Ek siteler** listesinden en fazla 20 alan adı kaydedin. Windows’ta panelden filtre yönetimine kurulum sırasında izin verebilir veya Yuva’nın **Site filtresi** menüsünden yerel ebeveyn parolasıyla onaylayabilirsiniz. Ardından **Cihaz ayarları** içindeki **Site filtresi** anahtarıyla filtreyi açıp kapatın. Anahtar, kategori ve site listesini korur. Windows’un bildirdiği uygulama durumu panelde ayrıca görünür.

Filtre, Windows’un sistem proxy ayarını kullanan Chrome ve Edge gibi tarayıcılarda seçili alan adlarını ve alt alan adlarını engeller. Tarayıcıdaki bir site için `ornek.com` yazmak `www.ornek.com` adresini de kapsar. Yuva, bu Windows hesabında yerel bir proxy otomatik yapılandırma dosyası (PAC) sunar ve HTTPS trafiğini çözmez. Windows’ta başka bir proxy veya yönetilen yapılandırma etkinse Yuva mevcut ayarı korur.

Yuva ebeveyn onayını bu Windows hesabında hatırlar. Panel anahtarı açıkken, kurallar değiştiğinde veya uygulama yeniden başladığında filtreyi otomatik uygular. Anahtar kapatılırsa, son kural kaldırılırsa veya uygulama kapatılırsa önceki Windows proxy ayarı geri yüklenir. Windows’taki **Site filtresi → Filtre iznini kaldır** panelin filtreyi yeniden açma yetkisini kaldırır.

## Kendi Firebase projeniz

Firebase Authentication'da **E-posta/Parola** ve **Anonim** sağlayıcılarını açın. Spark Realtime Database oluşturun ve `firebase/database.rules.json` kurallarını o projeye yükleyin. Panelin gerçek Firebase Web App yapılandırması için [panel kurulumuna](panel/README.md), Windows ayarları ve kuralların testleri için [Firebase sözleşmesine](firebase/README.md) bakın. Windows paketi için `Build-Windows.ps1 -ConfigPath <dosya>` kullanın. Canlı yapılandırmada `projectId`, `apiKey` ve HTTPS `databaseUrl` alanlarını girin ve `authEmulator` alanını çıkarın.

Spark kotası 100 eşzamanlı RTDB bağlantısı, 1 GB depolama ve ayda 10 GB indirmedir. Cihaz ve panel komutlarla ayarları olay üzerinden izler. [Firebase fiyatlandırması](https://firebase.google.com/pricing) · [Cloud Storage plan gereksinimleri](https://firebase.google.com/docs/storage/faqs-storage-changes-announced-sept-2024)
