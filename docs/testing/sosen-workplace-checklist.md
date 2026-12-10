# Sosen İş Yeri Canlı Donanım Doğrulama Kontrol Listesi

Bu kontrol listesi, **BlackLightProgrammer** uygulamasının iş yerindeki 64-bit Windows (`win-x64`) HP bilgisayarlarda **önceden kurulu .NET runtime veya üretici yazılımı gerektirmeden** doğrudan bağımsız paket klasöründen (`dist/BlackLightProgrammer/`) Sosen programlayıcılar ve LED sürücülerle güvenli biçimde doğrulanması içindir.

> [!CAUTION]
> **Canlı Donanım Güvenliği:** Gerçek bir sürücüye yazma yapmadan önce mutlaka **Salt Okunur (`Read Driver`)** ve **`Dry-Run` Modu** adımlarını tamamlayın. İlk canlı yazma testini yalnızca yedek/test amaçlı bir Sosen LED sürücü üzerinde, küçük ve güvenli bir çıkış akımı (`mA`) değişikliğiyle gerçekleştirin.

---

## 1. Ön Hazırlık ve Bağımsızlık Doğrulaması

- [ ] **Bağımsız paketi kopyalayın:** Geliştirme makinesindeki `dist/BlackLightProgrammer/` klasörünü bütün alt klasörleriyle (`adapters/sosen/`, `adapters/mock/`, `vendors/sosen/`) iş yeri bilgisayarına (ör. `C:\Tools\BlackLightProgrammer\`) kopyalayın.
- [ ] **Klasör bütünlüğünü kontrol edin:** Hedef klasörde şu dosyaların bulunduğunu doğrulayın:
  - `BlackLightProgrammer.App.exe`
  - `adapters\sosen\BlackLightProgrammer.Adapter.Sosen.exe`
  - `adapters\mock\BlackLightProgrammer.Adapter.Mock.exe`
  - `vendors\sosen\Programmer3.dll`
  - `vendors\sosen\Config\CfgFeig.ini`
  - `vendors\sosen\DllExport\DBase\DBase_N1.db`
- [ ] **Sıfır kurulum bağımsızlığı:** Bilgisayarda `.NET 8 Desktop Runtime` (x64 veya x86) kurulu olmadan `BlackLightProgrammer.App.exe` dosyasını çift tıklayarak çalıştırın.
- [ ] **Başlangıç kontrolü:**
  - Üst çubukta `Brand:` açılır listesinin varsayılan olarak `sosen` seçili geldiğini ve `mock` seçeneğinin de mevcut olduğunu doğrulayın.
  - Alt durum çubuğunda `Adapter 'Sosen Programmer' ready (... models, ... ports).` mesajının belirdiğini ve sol taraftaki `Model Catalog` listesinin (~1.000+ model) yüklendiğini doğrulayın. *(Soğuk başlatmada eski HP bilgisayarlarda ilk katalog yüklemesi 15–30 saniye sürebilir; zaman aşımı sınırı 90 saniyedir.)*
- [ ] **Windows Aygıt Yöneticisi (Device Manager) sürücü kontrolü:**
  - **Seri/USB Programlayıcı:** `Ports (COM & LPT)` altında FTDI USB Serial Port (`COMx`) veya `Human Interface Devices` altında Sosen USB HID (`VID_5359&PID_0051`) cihazının hatasız göründüğünü doğrulayın.
  - **FEIG NFC Okuyucu (kullanılacaksa):** `Universal Serial Bus controllers` / FEIG OBID sürücüsünün (`VID_0AB1`) ünlem işareti olmadan yüklü olduğunu doğrulayın.

---

## 2. COM Port Keşfi ve Marka Eşleme (`Bind`)

- [ ] Sosen USB programlayıcıyı bilgisayara takın (henüz LED sürücüye yazma yapmayın).
- [ ] Üst çubukta **`Refresh`** düğmesine tıklayın.
  - *Beklenen:* Uygulama bilinmeyen COM portlarına kör yoklama (probe) göndermez; yalnızca pasif Windows PnP/WMI taraması ve Sosen `Programmer3.dll` port listesi birleştirilerek `Port / Transport:` listesi güncellenir.
  - Listede ilgili `[COM]`, `[NFC]` veya Sosen port kaydını seçin.
- [ ] Üst çubukta **`Options`** düğmesini açıp **`Bind`** düğmesine tıklayın.
  - *Beklenen:* Seçili portun yanında `[sosen]` etiketi görünür ve alt durum çubuğunda `Saved port binding: ... -> sosen.` mesajı gösterilir.
- [ ] İsteğe bağlı doğrulama: Uygulamayı kapatıp yeniden açtığınızda bağlı portun otomatik olarak `sosen` için tercih edildiğini doğrulayın. *(Eşlemeyi kaldırmak için yine **`Options`** altındaki **`Unbind`** düğmesi kullanılır.)*

---

## 3. Salt Okunur Sürücü Testi (`Read Driver`)

> [!IMPORTANT]
> Bu aşamada hiçbir yazma komutu gönderilmez. Amaç canlı okuma değerlerini orijinal üretici yazılımı ile birebir doğrulamaktır.

- [ ] `Model Catalog` arama kutusunu (`Filter by model, series, or description...`) kullanarak bağlı test Sosen sürücüsünün tam modelini seçin.
- [ ] Üst çubukta **`Dry-Run`** onay kutusunun **işaretsiz** olduğunu doğrulayın (durum rozeti `Disconnected`).
- [ ] Doğru Sosen portunu seçip **`Connect`** düğmesine tıklayın.
  - *Beklenen:* Durum rozeti yeşil renkte **`Connected`** olur ve sağ alt köşede `Lease: sosen | ...` kiralama bilgisi görünür.
- [ ] Alt bölümdeki **`Capture Console`** başlığını tıklayarak genişletin (varsayılan olarak kapalı açılır), yön filtresinin `All` olduğundan emin olun.
- [ ] Sağ alttaki **`Read Driver`** düğmesine tıklayın.
  - *Beklenen:*
    - Parametre başlığındaki temel bilgi etiketi `Baseline: Live Read (<Model>)` olarak güncellenir.
    - `Output`, `Dimming`, `Timer Dimming`, `Thermal Protection`, `SSA & ELA`, `CLO` ve `Device Info` sekmelerindeki değerler sürücüden okunan gerçek verilerle dolar.
    - `Capture Console` içinde Sosen `Callback1` olayları (`SsCommEvent_LedDriverReadSucceed` vb.) ve ham `TX`/`RX` çerçeveleri görünür.
- [ ] **Orijinal yazılımla karşılaştırma:** Aynı sürücüyü orijinal `SosenProgrammerV2` yazılımında okuyarak aşağıdaki değerlerin birebir eşleştiğini doğrulayın:
  - Çıkış akımı (`Output` sekmesi, `mA`)
  - Dimming modu, başlangıç/bitiş voltajı ve eğri noktaları (`Dimming` sekmesi)
  - Zamanlayıcı aşamaları / CCT (`Timer Dimming` sekmesi)
  - Termal koruma NTC/OTP değerleri (`Thermal Protection` sekmesi)
  - CLO durumu ve eğrisi (`CLO` sekmesi)
  - `Device Info` altındaki `Device Nick`, `Programmer Version`, `Driver Firmware Version`

---

## 4. Dry-Run Fark Önizleme Testi (`Dry-Run` Mode)

- [ ] Bağlıysanız **`Disconnect`** ile mevcut canlı bağlantıyı kapatın.
- [ ] Üst çubukta **`Dry-Run`** onay kutusunu **işaretleyin**.
- [ ] **`Connect`** düğmesine tıklayın.
  - *Beklenen:* Durum rozeti sarı renkte **`Connected (Dry-Run)`** olur.
- [ ] Parametre editöründe şu değişiklikleri yapın:
  1. `Output` sekmesinde çıkış akımını (`mA`) küçük bir miktar değiştirin.
  2. En az bir gelişmiş parametreyi değiştirin (`Dimming` eğrisi, `Timer Dimming` aşaması veya `Thermal Protection` NTC/OTP eşiği).
  - *Beklenen:* Değiştirilen parametrelerin yanında turuncu nokta ve üstte `2 modified` özeti görünür.
- [ ] **`Write Driver...`** düğmesine tıklayın.
- [ ] Açılan **`Write Preview & Safety Check — Driver`** (`Write Diff Dialog`) penceresinde:
  - Sarı uyarı bandını (`DRY-RUN MODE ACTIVE: Validation and preview only — no hardware write will occur.`) kontrol edin.
  - `Proposed Parameter Changes` tablosunda `Baseline` ve `Proposed` değerlerinin doğru listelendiğini doğrulayın.
  - **`Run Dry-Run Write`** düğmesine tıklayın.
  - *Beklenen:* `Dry-Run completed cleanly. No hardware memory was modified.` mesajı görünür ve `Capture Console` içinde `INFO` yönünde yerel bir Dry-Run önizleme/doğrulama özet satırı (`Dry-Run preview validated for ... — no hardware write sent.`) loglanır; `WriteSafetyCoordinator` / `WriteProgrammer` Dry-Run sırasında adaptöre ve donanıma hiçbir yazma komutu göndermez. *(Gerçek `TX`/`RX` hex çerçeveleri yalnızca canlı `Read Driver`, `Write Driver` ve `Read Programmer` işlemlerinde görünür.)*
- [ ] Pencereyi **`Close`** ile kapatıp **`Disconnect`** ve **`Dry-Run`** işaretini kaldırın. *(Bağlıyken `Dry-Run` ve Port seçimi kilitlidir; değiştirmek için önce **`Disconnect`** tıklanmalıdır.)*

---

## 5. Model Uyumsuzluğu Koruması ve Küçük `mA` Canlı Yazma + Otomatik Geri Okuma

- [ ] **Model uyumsuzluğu koruma testi (güvenlik kilidi):**
  1. Canlı porta bağlanıp gerçek sürücüyle **`Read Driver`** yapın (`Baseline: Live Read (<GerçekModel>)` olsun).
  2. Katalogdan **farklı** bir Sosen modeli seçin ve **`Write Driver...`** düğmesine tıklayın.
  3. *Beklenen:* Kırmızı **`HARDWARE MODEL MISMATCH`** uyarı bandı görünür ve **`Confirm Write`** düğmesi **`Force Override (Expert) — Proceed despite hardware model mismatch`** işaretlenmeden engellenir. **`Cancel`** ile çıkın.
- [ ] **Küçük/güvenli `mA` yazma + otomatik readback doğrulaması:**
  1. Katalogdan bağlı test sürücüsünün **gerçek** modelini seçip **`Read Driver`** ile güncel canlı veriyi okuyun.
  2. Çıkış akımını güvenli aralık içinde küçük bir değer (ör. `±10 mA` veya `±25 mA`) değiştirin.
  3. **`Write Driver...`** düğmesine tıklayın, fark tablosunu kontrol edin ve **`Confirm Write`** ile onaylayın.
  4. *Beklenen:*
     - Yazma sonrası uygulama otomatik olarak geri okuma (`Readback Verify`) çalıştırır.
     - Sonuç paneli yeşil renkte **`Write succeeded and was verified by automatic readback.`** gösterir.
     - **`Read Driver`** ile tekrar okuduğunuzda ve sürücü gücünü kapatıp açtıktan sonra değerin kalıcı olduğunu doğrulayın.
  5. Test bitiminde çıkış akımını eski orijinal değerine geri yazıp readback ile doğrulayın.

---

## 6. Programlayıcı Belleği (`Read Programmer` / `Write Programmer...`) ve `.dbo` / `.db` / `.ssl` / `.mdl` Dosya I/O

- [ ] **Programlayıcı belleği okuma/yazma:**
  - Üst çubukta `Prog Memory` yetenek rozetinin göründüğünü doğrulayın.
  - Sosen programlayıcı bağlıyken **`Read Programmer`** düğmesine tıklayın; başlığın `Baseline: Programmer (...)` olarak güncellendiğini ve parametrelerin dolduğunu doğrulayın.
  - Küçük, güvenli bir parametre değişikliği yapıp **`Write Programmer...`** → `Write Diff Dialog` → **`Confirm Write`** ile programlayıcı belleğine yazın ve otomatik readback sonucunu kontrol edin.
- [ ] **`.dbo` / `.db` / `.ssl` / `.mdl` dışa ve içe aktarma:**
  - **`Export File...`** düğmesine tıklayıp yapılandırmayı geçici bir `.dbo` (veya `.db` / `.ssl` / `.mdl`) dosyasına kaydedin.
  - **`Reset Defaults`** ile editör değerlerini fabrika varsayılanına sıfırlayın.
  - **`Import File...`** ile az önce kaydettiğiniz `.dbo` dosyasını seçin; başlığın `Baseline: File (...)` olarak değiştiğini ve dışa aktarılan parametrelerin birebir geri yüklendiğini doğrulayın.
  - Orijinal `SosenProgrammerV2` içinde üretilmiş mevcut bir `.dbo` (veya `.db` / `.ssl` / `.mdl`) dosyasını da **`Import File...`** ile doğrudan *Vendor Files* filtresinden açarak uyumluluğu doğrulayın.

---

## 7. FEIG NFC Programlayıcı Doğrulaması (ISO 15693)

- [ ] FEIG ISO 15693 NFC okuyucuyu USB ile bağlayın ve **`Refresh`** düğmesine tıklayın.
- [ ] `Port / Transport:` listesinde `[NFC]` etiketli FEIG portunun (`FEIG NFC (...)`) göründüğünü doğrulayın.
  - *Not:* NFC okuyucu açılış hatası verirse `vendors\sosen\Config\CfgFeig.ini` ve `vendors\sosen\Library\feusb.dll` dosyalarının paket klasöründe eksiksiz olduğunu ve başka bir FEIG/Sosen yazılımının açık olmadığını kontrol edin.
- [ ] NFC destekli Sosen LED sürücüyü okuyucu anteninin üzerine yerleştirip sabit tutun.
- [ ] **`Connect`** → **`Read Driver`** ile sürücü parametrelerini NFC üzerinden okuyun ve değerlerin doğru geldiğini kontrol edin.
- [ ] Küçük, güvenli bir `mA` değişikliği ile **`Write Driver...`** → **`Confirm Write`** uygulayın ve otomatik readback doğrulamasının (`Write succeeded and was verified by automatic readback.`) başarılı olduğunu doğrulayın.
- [ ] İşlem bitiminde orijinal değeri geri yükleyin ve **`Disconnect`** yapın.

---

## 8. Sosen DALI Sürücü Doğrulaması (`1001..1012`)

- [ ] Sol katalogdaki transport filtresinden **`DALI`** seçeneğini seçerek DALI destekli bir Sosen modeli (ör. `D4` / DALI serisi) seçin.
- [ ] Parametre sekmeleri arasında **`DALI`** sekmesinin göründüğünü ve aşağıdaki parametrelerin listelendiğini doğrulayın:
  - `Power-On Level` (`1001`), `System Failure Level` (`1002`), `Maximum Level` (`1003`), `Minimum Level` (`1004`)
  - `Minimum Level Increasing` (`1005`), `Minimum Level Decreasing` (`1006`), `Output Response Time Level` (`1007`)
  - `Address Mode` (`1008`), `Short Address (255 = Mask)` (`1009`), `DALI Dimming Curve` (`1010`)
  - Salt okunur kimlikler: `DALI Manufacturer ID (DMID)` (`1011`), `DALI Device ID (DDID)` (`1012`)
  - Genişletilmiş bayraklar: `DALI Extended Param 824`, `DALI Extended Param 825`, `DALI Extended Flag 826`
- [ ] Test edilecek DALI sürücüsüne bağlı port üzerinden **`Connect`** olun. *(Not: Sosen DALI sürücülerde sürücünün kendi DALI kısa adresi **`Options`** altındaki genel `DALI Addr:` kutusundan değil, **`DALI`** parametre sekmesindeki **`Short Address (255 = Mask)`** [`dali_short_address`, `paramId 1009`] alanı üzerinden okunur ve programlanır; çok kanallı modellerde kanal seçimi için **`Options`** altındaki `Ch:` indeksi kullanılır.)*
- [ ] **`Read Driver`** ile DALI parametrelerini (`1001..1012` ve `824..826`) okuyup orijinal `SosenProgrammerV2` değerleriyle karşılaştırın.
- [ ] Güvenli bir DALI parametresinde (ör. `Minimum Level Increasing` veya `Power-On Level`) küçük bir değişiklik yapıp **`Write Driver...`** → **`Confirm Write`** uygulayın ve otomatik readback doğrulamasını kontrol edin. Ardından test öncesi değere geri alın.

---

## 9. Sorun Giderme ve Yakalama Günlüğü Dışa Aktarma (`Save Log...`)

Herhangi bir hata, zaman aşımı, beklenmedik parametre değeri veya bilinmeyen `Callback1` olay kodu görülürse aşağıdaki adımları izleyin:

1. Alt bölümdeki **`Capture Console`** panelini açın ve yön filtresini **`All`** konumunda bırakın.
2. Arama kutusunu boşaltın ki hem `TX`, `RX`, `INFO` hem de `ERR` (kırmızı) satırlarının tamamı görünsün.
3. **`Save Log...`** düğmesine tıklayıp günlüğü `.log` dosyası olarak kaydedin *(veya **`Copy Log`** ile panoya kopyalayın)*.
4. Günlükle birlikte şu bilgileri not alın:
   - Seçili Sosen model kimliği (`ModelId`), kullanılan transport (`COM`, `NFC` veya `DALI`) ve port adı
   - Orijinal `SosenProgrammerV2` ile gözlenen değer farkı (varsa ekran görüntüsü)
   - `Capture Console` içindeki `Sosen Callback1: ...` veya `SsCommError_...` hata kodları

### Sık Karşılaşılan Durumlar

| Belirti | Olası Neden ve Çözüm |
|---|---|
| `Sosen runtime payload validation failed` | `vendors\sosen\` altından eksik dosya vardır veya uygulama kökünden taşınmıştır; tüm `dist\BlackLightProgrammer\` klasörünü eksiksiz kopyalayın. |
| `Connect` başarısız / `DeviceOpenFailed (9018)` / `AccessDenied (9023)` | Orijinal `SosenProgrammerV2` veya başka bir seri port monitörü portu açık tutuyor olabilir; diğer yazılımları kapatıp **`Refresh`** yapın. |
| FEIG NFC port görünmüyor veya bağlanmıyor | FEIG USB sürücüsünü ve `vendors\sosen\Config\CfgFeig.ini` dosyasını kontrol edin; okuyucuyu yeniden takıp **`Refresh`** yapın. |
| İşlem 20s / 90s zaman aşımına düşüyor | Kablo/programlayıcı bağlantısını ve sürücü beslemesini kontrol edin, `Save Log...` ile günlük alıp hata kodunu inceleyin. |
