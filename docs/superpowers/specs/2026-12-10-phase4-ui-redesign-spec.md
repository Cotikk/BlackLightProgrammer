# BlackLightProgrammer — Faz 4 Arayüz Yeniden Tasarım Spesifikasyonu

**Tarih:** 2026-12-10 *(Revizyon: 2026-12-13)*  
**Durum:** Arayüz kabuğu + Tembel Katalog + Otomatik Okuma uygulandı (Türkçe `tr-TR` dil paketi, toplu yazma ve profil klasörleri Faz 4'te eklenecek)  
**Referans Görsel:** [`./assets/phase4-ui-mockup.jpg`](./assets/phase4-ui-mockup.jpg)

![Faz 4 Hedef Arayüz Tasarımı](./assets/phase4-ui-mockup.jpg)

---

## 1. Kapsam ve Zamanlama

Bu doküman, kullanıcının paylaştığı hedef arayüz tasarımını (mockup) ve 2026-12-13 tarihinde onaylanan sadeleştirme revizyonunu kayıt altına alır:  
- Monokrom-modern 5 sekmeli görsel kabuk (`Programming`, `Model Catalog`, `Connection & Device`, `Logs`, `Settings`) ve **sol katalogsuz tam genişlikli `Programming` çalışma alanı** Sosen canlı testleri öncesi kullanıma alınmıştır.
- Açılış hızını korumak için 1.023+ modelli katalog uygulama başlangıcında yüklenmez; yalnızca `Model Catalog` sekmesine geçildiğinde tembel (on-demand) yüklenir. Canlı bağlantıda `Read Driver` / `Read Programmer` doğrudan sürücünün gerçek modelini otomatik tanıyıp editörü yükler.
- Faz 2 (**Inventronics T4TP**) ve Faz 3 (**Inventronics Multi Programmer**) adaptörleri Sosen donanım testleri onaylandıktan sonra eklenecektir; Türkçe yerelleştirme (`Strings.tr-TR.xaml`), `.blp.json` profil kitaplığı ve toplu yazma ise Faz 4 kapsamında tamamlanacaktır.

---

## 2. Görsel Dil ve Tema

- **Stil:** Monochrome-modern endüstriyel tasarım — yüksek okunabilirlik, sıfır gereksiz görsel gürültü.
- **Renk Paleti:**
  - Tuval arka planı: Açık gri (`#F8F9FA`)
  - Kart yüzeyleri: Saf beyaz (`#FFFFFF`)
  - Kenarlıklar ve ayırıcılar: İnce nötr gri (`#E2E8F0`)
  - Birincil metin & ana CTA vurgusu: Koyu kömür / siyah (`#18181B` / `#1E293B`)
  - Semantik durum renkleri (yalnızca küçük durum noktaları ve uyarı/hata durumlarında): Yeşil (bağlı/hazır), Sarı/Kehribar (`Dry-Run`), Kırmızı (hata / sınır dışı doğrulama).
- **Donanım & Performans Hedefi:** Eski HP 64-bit iş bilgisayarlarında (`1366×768` ve `1920×1080`) akıcı çalışacak şekilde hafif standart WPF şablonları, az görsel katman ve sanallaştırılmış katalog listesi kullanılacaktır.

---

## 3. Üst Pencere Çerçevesi ve 5 Sekmeli Gezinme

### 3.1 Özel Başlık Çubuğu (Custom Window Chrome)
- Sol üst: `app-wordmark.png` (`BL | BLACKLIGHT` wordmark) + dikey ayırıcı (`|`) + `LED Driver Configurator` başlığı + sürüm etiketi (`v1.0.0`, dinamik derleme/uygulama sürümü).
- Sağ üst: Sadeleştirilmiş standart pencere kontrolleri (Küçült, Büyült/Geri Yükle, Kapat).

### 3.2 5 Üst Gezinme Sekmesi
1. **`Programming`**: Ana sürücü yapılandırma çalışma alanı (katalog + parametre editörü + okuma/yazma aksiyonları).
2. **`Model Catalog`**: Geniş katalog görünümü; ayrıntılı teknik özellik sütunları, arama, protokol filtresi ve favori yönetimi.
3. **`Connection & Device`**: Pasif COM/USB port keşfi, `COM port → Marka` `Bind`/`Unbind` eşlemeleri, DALI kısa adres / kanal hedefleme ayarları ve aktif adaptör / taşıma kilidi (`TransportLeaseManager`) durumu.
4. **`Logs`**: Mevcut `Capture Console`'un tam sayfa görünümü — yön/metin filtresi, panoya kopyalama, dosyaya kaydetme, `Dry-Run` kayıtları ve ham TX/RX hex payload inceleme.
5. **`Settings`**: Uygulama dili seçimi (`en-US` / `tr-TR` — `Strings.tr-TR.xaml`), varsayılan marka / `Dry-Run` tercihi ve Faz 4 kayıtlı profil (`.blp.json`) klasör yolu.

---

## 4. `Programming` Sekmesi Düzeni

### 4.1 Üst Bağlantı ve İşlem Şeridi
- **Sol grup:**
  - `Brand / Interface` seçici (Sosen, Inventronics T4TP, Inventronics Multi Programmer, Mock vb.)
  - `Port` seçici (örn. `COM3`, `FEIG NFC`, `DALI`)
  - Yeşil noktalı bağlantı durumu (`Connected` / `Disconnected` / `Connected (Dry-Run)`)
  - İkonlu `Refresh`, `Connect` ve `Disconnect` butonları
- **Sağ grup:**
  - `Dry-Run (Test)` onay kutusu
  - İkonlu `Import File` ve `Export File` butonları
  - `... Options ▾` açılır menüsü (hızlı DALI Adres/Kanal erişimi vb.)

### 4.2 Sol Panel (`Model Catalog`)
- Üst başlık: `Model Catalog` + sağda canlı sayaç (`1023 Models`).
- İkonlu arama kutusu (`Search by model, series, or description...`) + gelişmiş filtre düğmesi.
- Tek tık hızlı filtre hapları: `All`, `CC`, `CV`, `DALI`, `NFC` (ve gerekirse favori filtresi).
- 2 satırlı kompakt model kartları:
  - Üst satır: Kalın model kodu (örn. `SS-680NP-M500M`) + sağda **Favori Yıldızı (`☆` / `★`)** (sık kullanılan modelleri, örn. `SS-240VH-E343B`, kalıcı olarak işaretleme ve üste sabitleme/filtreleme).
  - Alt satır: Tek satır teknik özet (`660 W · 350 – 7200 mA · 150 – 500 V`).

### 4.3 Sağ Panel (Parametre Editörü)
- **Model Başlığı:** Büyük model adı + tek satır güç/akım/gerilim özeti + sağda **`Model Details`** butonu (salt okunur teknik sınırları ve adaptör detaylarını açılır pencerede/yan çekmecede gösterir).
- **Alt Çizgili Özellik Sekmeleri:** `Output`, `Dimming`, `Timer Dimming`, `Thermal Protection`, `SSA & ELA`, `CLO`, `DALI`, `Device Info` (ve Faz 2–3'te T4TP / MultiProgrammer'ın ekleyeceği ilgili sekmeler).
- **Temiz Parametre Satırları:**
  - Sol: Parametre etiketi
  - Orta-sol: Sayısal değer kutusu + birim (`mA`, `V`, `%` vb.) — sınır dışı girişlerde kırmızı kenarlık/uyarı korunur
  - Orta-sağ: Kare başparmaklı koyu kaydırıcı (slider)
  - Sağ: `Min: ... | Max: ...` aralığı
  - Boolean seçenekler için sade onay kutusu satırları (örn. `Allow Voltage Editing`)
- **Alt Aksiyon Çubuğu:**
  - Sol: `Reset to Defaults`
  - Sağ: `Read from Driver`, `Read from Programmer`, `Write to Programmer` ve yüksek kontrastlı koyu birincil **`Write to Driver`** butonu (mevcut tüm yazma güvenlik kontrolleri — model uyuşmazlığı engeli, `WriteDiffDialog` önizleme ve readback doğrulama — birebir korunur).

### 4.4 Alt Durum Çubuğu
- Sol: Yeşil durum noktası + birleşik kısa durum özeti (`Programmer Ready | 1023 Models Loaded | Selected Model: ...`).
- Sağ: `Active Transfer: None` (aktif aktarım ve taşıma kilidi özeti).

---

## 5. Korunacak Mevcut Yetenekler ve Uyum Notları

1. **Çoklu Marka Seçimi:** Tasarımdaki `Interface` alanı mutlaka tüm adaptör markalarını (`Sosen`, `T4TP`, `MultiProgrammer`, `Mock`) seçilebilir tutacak veya yanında ayrı `Brand` seçici bulunduracaktır.
2. **Çift Yönlü Okuma/Yazma:** `Read from Driver` aksiyonu mockup'taki alt buton grubunda `Read from Programmer`, `Write to Programmer`, `Write to Driver` ile birlikte korunacak ve yalnızca aktif adaptörün `SupportsDriverReadWrite` / `SupportsProgrammerMemory` yeteneklerine göre etkinleştirilecektir.
3. **Tam Yerelleştirme:** Üst sekmeler, filtre hapları, yeni butonlar ve durum metinleri dahil hiçbir metin XAML/C# içine sabit gömülmeyecek; tümü `Strings.en-US.xaml` ve Faz 4'te eklenecek `Strings.tr-TR.xaml` kaynak sözlüklerinden okunacaktır.
4. **Hafif Eklentiler (Faz 4 Kapsamında):**
   - Favori modeller (`☆`/`★`) kullanıcı ayarlarında (`AppSettings`) kalıcı saklanacaktır.
   - `Print / Export` ve diğer Phase 4 özellikleri (`.blp.json` profiller ve toplu programlama modu) mevcut güvenlik mimarisini bozmadan entegre edilecektir.
