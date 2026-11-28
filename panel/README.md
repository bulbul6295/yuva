# Yuva ebeveyn paneli

Node.js 22.12 veya üstüyle `panel` klasöründe çalıştır.

```powershell
npm.cmd ci
npm.cmd run dev
```

Firebase emülatörlerini [Firebase kurulum adımlarına](../firebase/README.md) göre başlat. Panel, yapılandırma girilmediğinde yalnızca `127.0.0.1` adresindeki Auth ve Realtime Database emülatörlerine bağlanır. Windows istemcisiyle birlikte denemek için `demo-yuva` projesini ve `demo-yuva-default-rtdb` ad alanını kullan.

İlk denemede **Hesap oluştur** seçeneğiyle yerel bir hesap aç. Deneme hesabı için Yuva’ya özel bir şifre belirle.

Canlı proje için `.env.example` dosyasını `.env.local` olarak kopyala, Firebase Console’daki web uygulaması bilgilerini gir ve `npm.cmd run build` çalıştır. Statik panel `dist` klasörüne yazılır ve HTTPS üzerinden sunulabilir. Hesap oluşturma için Firebase Authentication’da E-posta/Şifre sağlayıcısının etkin olması gerekir.

Düzenli bağlantı bildirimi gönderen bir cihazdan 90 saniye boyunca haber gelmezse panel cihazı çevrimdışı gösterir ve uzaktan komutları kapatır. Eski istemciler için bağlantı durumu bilinmiyor olarak gösterilir. Durum hesaplama testlerini `node --test presence.test.js` ile çalıştır.

Eşleştirme penceresinde Windows uygulamasındaki QR kodunu kamerayla tara, PNG/JPEG/WebP görselini seç veya kodu yaz. Kamera için HTTPS ya da yerel geliştirme adresi ve tarayıcı izni gerekir. Kamera ve dosya taraması tarayıcıda yapılır ve yalnızca Yuva kodu alana yazılır. Eşleştirmeyi tamamlamak için **Eşleştir** düğmesine bas.

**Cihaz ayarları → Ek siteler** bölümüne 20 adede kadar alan adı ekleyebilirsin. Bağlantı yapıştırıldığında listede yalnızca standart alan adı gösterilir ve kaydedilir. Panel, kaydedilen kuralları ve Windows’tan bildirilen filtre durumunu ayrı gösterir. Site filtresi için Windows’ta **Yuva → Ebeveyn seçenekleri → Site filtresini başlat** yolunu izle. Filtre, Windows sistem proxy ayarlarını kullanan tarayıcılarda çalışır.
