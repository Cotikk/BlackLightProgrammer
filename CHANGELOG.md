# Changelog

Bu dosya BlackLightProgrammer projesinin tüm resmi sürüm ve dönüm noktası değişikliklerini takip eder.

## [v0.7.8] - 2026-12-30

**Yeni Tema Sistemi, P1/P2/P3 Denetim Düzeltmeleri ve Koyu Tema Kaydırma Çubukları:** Varsayılan açık tema kontrastı güçlendirilmiş **Açık — Alüminyum** paletine yükseltildi; **Sıcak Taş**, **Kobalt Açık** ve **Stüdyo (Çift Ton)** ek temaları eklendi. `v0.7.7` QA denetiminde tespit edilen tüm P1, P2 ve P3 hata ve UX iyileştirmeleri tamamlandı.

### Yenilikler
- **Yeni Çoklu Tema Sistemi (`ThemeService`, `Theme.Palette.*.xaml`):**
  - Varsayılan açık tema **Açık — Alüminyum** (`#ECEEF2` zemin, `#FFFFFF` kartlar, `#111827` vurgu) olarak güncellendi.
  - 3 yeni tema eklendi: **Sıcak Taş** (`WarmStone`), **Kobalt Açık** (`TechBlue`) ve koyu üst başlıklı **Stüdyo (Çift Ton)** (`DualTone`).
  - Üst başlık çubuğu ve sekme şeridi bağımsız `Brush_Header*` ve `AppHeaderWordmarkImage` kaynaklarına bağlanarak çift ton temada beyaz logo ve net sekme kontrastı sağlandı.
  - Tüm açık ve koyu temalara özel ince, yuvarlatılmış `ScrollBar` ve `ScrollViewer` köşe stilleri eklendi.

### Düzeltmeler ve İyileştirmeler
- **P1 — Filtre Hapları (`MainWindow.xaml`, `ProfilesView.xaml`, `MainViewModel`):** Model Kataloğu ve Profiller'deki tüm filtre hapları (`COM/NFC/DALI/Favoriler`, marka ve dinamik Kelvin) `ToggleButton` yerine tekil seçimli `RadioButton` (`Mode=TwoWay`) yapısına geçirildi.
- **P2 — Üst Sekme Senkronizasyonu ve Katalog:** Üst sekme `RadioButton`'larındaki mükerrer `Command` bağlaması kaldırıldı; yükleme sırasında sayaç `"Model kataloğu yükleniyor..."` olarak güncellendi; `BRAND_OSRAM` → `OSRAM` normalizasyonu yapıldı; Multi-Prog'daki birebir aynı `[DALI]` kopyaları katalogdan tekilleştirilip (3806 → 3644) alias çözümlemesi korundu; T4TP `Load Power` (`cur.lpw*`) için eksik `W` birimi tamamlandı.
- **P2 — Yerelleştirme ve Profil Kalitesi:** T4TP Türkçe parametre etiketleri (`Etkin`, `Akım`, `Gerilim`, `Güç`, `Yük Gücü`, `Min. Dim Seviyesi` vb.) ve özellik kodları (`om`, `cur`, `clm`, `ops`, `key`) eklendi; canlı çalışma sayacı `ops.ti` profil farklarından dışlandı; `Model Detayları` temizlendi (`T4TP`, `COM`, filtrelenmiş salt okunur kimlik bilgileri); profil kategorilerine 3 px sol vurgu çizgisi eklendi ve özellik listesi alt satıra sarıldı.
- **P3 — Arayüz Sadeleştirme ve Erişilebilirlik:** Aktif profil yüklüyken üst bardaki `Profil Kaydet...` gizlenip alttaki aktif profil şeridine **`Düzenle...`** eklendi; boş Programlama ekranındaki mükerrer `Dosyayı İçe Aktar...` kaldırıldı; `"Bağlı Sürücü:"` → `"Sürücü / Model:"` yapıldı; kısa profil kartlarındaki boş dikey esneme kaldırıldı; dil değişiminde alt durum çubuğu otomatik yenileniyor; pencere kontrol, sekme ve ikon butonlarına `AutomationProperties.Name` eklendi.

## [v0.7.7] - 2026-12-29

**FEIG NFC Çoklu-Marka Beklemeli Okuma, Yanıp Sönme ve Teşhis Düzeltmesi:** Ortak FEIG NFC okuyucuda `multiprog`'un `t4tp` arkasında kilitlenip hiç çalışmaması, tarama sırasında üst çubukta USB NFC'nin kopup geliyor gibi yanıp sönmesi ve sessiz kalan hata kayıtları giderildi.

### Düzeltmeler
- **FEIG NFC Marka Sıralaması (`DeviceRouterService`, `DeviceBarViewModel`):**
  - Çoklu-marka aday sırası `tridonic` → `multiprog` → `t4tp` → `sosen` olarak güncellendi; hızlı ve sıfır-EEPROM-yazımlı `multiprog` yoklaması `t4tp`'den önce çalıştırılarak Inventronics MultiProg sürücüleri `t4tp` OnPrem servisleri başlamadan algılanıp okunuyor.
- **Çoklu-Marka Bekleme Döngüsü ve Arayüz Kararlılığı (`MainViewModel`):**
  - `ConnectBrandToPortInternalAsync` ve `DisconnectActiveInternalAsync` içine `preserveAutoReadyUi` desteği eklendi; çoklu-marka bekleme taraması boyunca üst bağlantı çubuğu sabit **Bağlı (Otomatik)** / **FEIG NFC** durumunda kalıyor (kopup gelme görüntüsü giderildi) ve yalnızca gerçek bir sürücü başarıyla okunduğunda eşleşen markaya kilitleniyor.
  - Bir aday marka `IsPresent: true` döndürüp `ReadDriverAsync` başarısız olursa bir sonraki turda listenin sonuna itiliyor (`demotedBrand`), FEIG USB handle'ı hemen bırakılıyor ve `RememberMatchedBrand` yalnızca başarılı okumadan sonra güncelleniyor.
  - Aday yoklama/okuma hataları tekrar spam'i olmadan `Kayıtlar` sekmesine tekilleştirilmiş olarak yazılıyor.
- **T4TP ve MultiProg NFC Teşhisleri & Performans (`T4tpAdapterServer`, `MultiProgAdapterServer`):**
  - `T4tpAdapterServer`: Paylaşımlı `FeigNfc` bağlantısında 3 OnPrem servisi artık erken başlatılmıyor (PRG-MUL2 ve DALI magic için hızlı ön ısıtma korundu); tekilleştirilmiş NFC yoklama etiketi (`GTIN`, `resolvedModel`) ve `ReadDriver` hata kayıtları `Kayıtlar`'a ekleniyor.
  - `MultiProgAdapterServer`: `EnsureNfcBridgeAsync` bağlantı `try/catch` bloğu içine alınarak tüm FEIG NFC başlatma/bağlantı hatalarının `Kayıtlar`'a `[HATA]` olarak düşmesi garanti edildi.

## [v0.7.6] - 2026-12-29

**T4TP NFC Yanlış-Pozitif Eşleşme Düzeltmesi:** Ortak FEIG NFC okuyucuda T4TP kataloğunda bulunmayan etiketlerin (ör. Inventronics MultiProg `EUM-240S105BG`) T4TP tarafından sahiplenilip `multiprog` adaptörünün engellenmesi giderildi.

### Düzeltmeler
- **T4TP FEIG NFC Varlık Yoklaması (`T4tpAdapterServer`):**
  - `FeigNfc` yoklamasında ham EEPROM baytlarından okunan `GTIN` değeri T4TP kataloğunda bir modele eşleşmiyorsa (`resolvedModelId == null`), `IsPresent: false` döndürülüyor. Böylece çoklu-marka bekleme döngüsü T4TP'de takılı kalmadan doğrudan `multiprog` adaptörüne geçiyor.

## [v0.7.5] - 2026-12-29

**Inventronics MultiProg FEIG NFC Düzeltmesi ve Beklemeli Okuma Kararlılığı:** Resmi Inventronics Multi Programmer USB Wireshark yakalamasına (`EUM-240S105BG` / `EUM-240S105B(G/T/B)`) göre 1 KB NFC bellek düzeni ve `0x00C0` DALI-2 çıkış akımı adresi düzeltildi; FEIG USB tarama listesi, reset kaldırma ve çoklu-marka bekleme döngüsü handle sızıntısı giderildi.

### Düzeltmeler
- **MultiProg FEIG NFC Okuyucu Köprüsü (`MultiProgFeigNfcBridge`):**
  - Sentetik `FEIG-USB-*` portları okuyucunun HEX kimliğine otomatik çözümleniyor.
  - Okuyucuya `0x83 C0` / `0x63` reset atıp USB bağlantısını düşüren `SetFEIGReaderSpecificCfgCPR` / `SetFEIGReaderSpecificCfg` çağrıları kaldırıldı.
  - Her `FEIG_Scan()` öncesi `feusb.dll` tarama listesi (`ClearScanList`) temizlenerek `-1113` hatası önlendi ve tek atımlık `Connect()` akışına geçildi.
- **MultiProg NFC 1 KB / 2 KB ve DALI-2 `0x00C0` Protokolü (`MultiProgNfcProtocol`):**
  - `DaliConstantPower` (ör. `EUM-240S105B(G/T/B)`) ve `ConstantPower` sürücülerinde gerçek NFC bellek düzeni (`1024 B / 0x0200` ↔ `2048 B / 0x0400`) durum baytı ve `0x03C0` işaretçisiyle dinamik olarak tespit ediliyor.
  - `DaliConstantPower` NFC okuma ve yazma işlemlerinde çıkış akımı `0x0020` yerine resmi programdaki `0x00C0` adresinden okunup yazılıyor.
  - Journal commit sonrasında durum baytı (`0xCC`) yeniden doğrulanıp yedek alan (`backupAdr`) temizleniyor.
- **Beklemeli Okuma & Handle Güvenliği (`DriverReadWaitCoordinator`, `MainViewModel`, `MultiProgAdapterServer`):**
  - `DriverReadWaitCoordinator.WaitAndReadAsync` içindeki `.ConfigureAwait(false)` kaldırılarak UI iş parçacığı bağlamı korunuyor; bağlantı sonrası hatalarda ve çoklu-marka boş yoklama sonunda FEIG USB handle'ı serbest bırakılıyor.
  - `MultiProgAdapterServer` içine bağlantı hatası ve tekilleştirilmiş NFC yoklama teşhis kayıtları eklendi.

## [v0.7.4] - 2026-12-24

**T4TP FEIG NFC Desteği, Çoklu-Marka Yönlendirme ve `ops.ti` Düzeltmesi:** T4TP üzerinden FEIG USB NFC okuyucuyla sürücü algılama/okuma/yazma desteği eklendi, `MultiProg` yanlış pozitif NFC eşleşmesi ve `AM15161`/`AC15161` `ops.ti` doğrulama hatası giderildi, aktif profil şeridi üst başlığa taşındı.

### Yenilikler
- **T4TP FEIG NFC Keşfi ve HEX ReaderID Çözümleme (`T4tpHardwareBridge`, `T4tpAdapterServer`, `T4tpErrorCodes`):**
  - `MapDiscoveredInterfaces` içinde FEIG NFC okuyucular için ondalık `ID` yerine `ProgrammingAPI`'nin beklediği HEX `IDhex` değeri kullanılıyor.
  - Sentetik `FEIG-USB-*` portları gerçek HEX ReaderID'ye çözümlenip önbelleğe alınıyor; okuyucu kopması veya `200`–`206`/`ReaderID` hatalarında önbellek otomatik temizleniyor.
  - NFC hata kodları (`200`, `205`, `206`, `300`, `301`, `308`, `314`, `318`, `500`) ve `NfcException*` istisnaları için anlaşılır yönlendirme mesajları eklendi.
  - Çevrimdışı programlayıcı belleği (`readProgrammer`/`writeProgrammer`) `FeigNfc` için gizlendi ve sunucu tarafında engellendi.
- **Bloklamayan Hızlı T4TP NFC Varlık Algılama (`ProbeNfcPresenceAsync`):**
  - `ProgrammingAPI.ReadDriverInfo` etiket yokken sonsuz beklemeye girdiği için `NfcHw.dll` üzerinden tek seferlik `PerformInventory()` + `NFC2/NFC3/NFC1` kimlik okuma yapan hızlı yoklama eklendi; işlem sonunda `Disconnect()` ile FEIG USB handle'ı hemen serbest bırakılıyor.
  - T4TP GTIN/Model eşleşmesi olmayan etiketler `IsPresent: false` döndürür; NFC için `200 ms` poll / `2` debounce ayarlandı.
- **Kompakt Üst Başlık (`DynamicParameterPanel.xaml`):**
  - Ayrı satır olarak duran aktif profil şeridi kaldırılıp editörün üst başlık alanına kompakt satır olarak taşındı; yeşil yazma/doğrulama banner'ı korundu.

### Düzeltmeler
- **Çoklu-Marka `FEIG-USB-0` Yönlendirme (`MultiProgNfcProtocol`, `DeviceBarViewModel`, `DriverReadWaitCoordinator`):**
  - `MultiProgNfcProtocol.ProbeDriverPresenceAsync` artık katalogda eşleşmeyen ISO15693 etiketlerinde (T4TP/Tridonic) `IsPresent: false` döndürerek sürücüyü yanlışlıkla sahiplenmiyor.
  - `DeviceBarViewModel.SetPorts` fallback `FeigNfc` aday listesi `["tridonic", "t4tp", "multiprog", "sosen"]` olarak eşitlendi.
  - `DriverReadWaitCoordinator` içine `FEIG NFC reader not found` kritik hata token'ı eklendi.
- **T4TP Kesirli `Multiplier` Şema Düzeltmesi (`T4tpFeaSchemaMapper`):**
  - `AM15161`/`AC15161` ve benzeri `1.66666666e-05` çarpanlı `ops.ti` çalışma süresi sayaçlarında 6 haneye yuvarlama kaynaklı sahte adım-uyumsuzluğu doğrulama hatası giderildi.

## [v0.7.3] - 2026-12-23

**Beklemeli "Sürücüyü Oku" (Wait-for-Driver Read):** Orijinal T4TP'deki gibi **Sürücüyü Oku**'ya basıldığında sürücü bağlanana (ör. klemenssiz DALI pinlerine kablo değdirilene) kadar bekleyen, temas sağlandığında sesli uyarıyla otomatik okuyan ve temas koparsa yeniden beklemeye dönen akış eklendi.

### Yenilikler
- **`DriverReadWaitCoordinator` (`BlackLightProgrammer.Core`):**
  - Tüm markalarla (T4TP/DALI magic, PRG-MUL2, FEIG NFC, Sosen) uyumlu bekleme/algılama/iptal koordinatörü eklendi.
  - Sürücü zaten bağlıysa ilk yoklamada anında okur; bağlı değilse sürücü algılanana kadar bekler.
  - Okuma sırasında geçici temas kaybında (`300`, `308`, `500`, zaman aşımı vb.) otomatik olarak bekleme moduna döner (*"Temas koptu — tekrar bekleniyor..."*).
  - Programlayıcı kopması veya kritik arayüz hatalarında (`200`, `205`, `206`, `700`, `MagicDisconnected` vb.) döngüyü güvenli şekilde sonlandırır.
- **Arayüz ve Kontroller (`MainViewModel`, `MainWindow`, `DynamicParameterPanel`):**
  - **Sürücüyü Oku** butonu bekleme sırasında **`Aramayı İptal Et`** (kırmızı/durdur ikonlu) butonuna dönüşür; **`Esc`** tuşu veya programlayıcının USB'den çekilmesi de beklemeyi temiz şekilde iptal eder.
  - Canlı geçen süre sayacı ve programlayıcıya özel yönlendirme metinleri (DALI `DA+/DA-` + `220V`, NFC, COM) hem başlangıç ekranında hem editör alt çubuğunda (TR/EN) gösterilir.
  - Sürücü algılandığında kısa sesli uyarı çalıp *"uçları sabit tutun, okunuyor..."* mesajına geçer; okuma tamamlandığında başarı sesi çalar.

## [v0.7.2] - 2026-12-23

**OSRAM DALI magic Arayüz Keşfi Hotfix'i:** Gerçek donanım testinde ortaya çıkan *"No OSRAM DALI magic interface found (200)"* hatası giderildi.

### Düzeltmeler
- **`T4tpHardwareBridge.DiscoverInterfaces()` (`CommonHw.dll` → `InterfacesScan.scanEverything`):**
  - `ProgrammingAPI.GetInterfaceList()` metodu gerçekte `List<string>` döndürdüğü için önceki yansıma (`Type` özelliği) her zaman boş liste (`[]`) üretiyordu.
  - Doğrudan `CommonHw.dll` içindeki `InterfacesScan.scanEverything(InterfaceScanType.Dali)` çağrısına geçildi; gerçek `ProgrammingInterfaceBase` nesnelerinden `Type`, `ID`, `FormattedID`, `Name`, `Version`, `TypeString` alanları okunarak sentetik `DALI-USB-0` portu gerçek DALI magic `ID`'si ile eşleştiriliyor.
  - `daliPorts.Count == 0` durumunda keşfedilen toplam arayüz sayısı `Kayıtlar` sekmesine bilgi satırı olarak yazılıyor.
- **Türkçe Windows Ondalık Ayracı Koruması (`Adapter.T4TP/Program.cs`):**
  - `Adapter.T4TP` sürecinde `CurrentCulture` ve `DefaultThreadCurrentCulture` değerleri `CultureInfo.InvariantCulture` olarak sabitlendi; `ProgrammingAPI` içindeki `Single.Parse("2.5")` gibi sürücü DLL ayrıştırmalarının Türkçe yerel ayar nedeniyle hata vermesi engellendi.

## [v0.7.1] - 2026-12-23

**OSRAM DALI magic (USB HID) Desteği ve T4TP Ortak `<EnumValues Ref="..."/>` Çözümleme:** OSRAM DALI magic programlayıcısı için uçtan uca algılama, canlı tak-çıkar ve T4TP DALI okuma/yazma desteği eklendi; gerçek `.osrtup` doğrulaması sırasında yakalanan ve tüm DALI sürücülerini etkileyen ortak enum tablosu şema hatası giderildi.

### Yenilikler
- **OSRAM DALI magic (`VID_0681&PID_0049`) USB HID Otomatik Algılama (`PortClassificationHelper`, `WindowsPortDiscoveryService`, `DeviceRouterService`):**
  - Türkçe Windows Aygıt Yöneticisi'nde jenerik *"İAC uyumlu satıcı tarafından tanımlanan cihaz"* adıyla görünen USB-HID cihaz `TransportKind.DaliBus` / **`OSRAM DALI magic`** olarak otomatik tanınır.
  - Windows `Win32_PnPEntity`'nin aynı cihaz için döndürdüğü çift `USB\` ve `HID\` kayıtları USB seri numarası korunarak tek port halinde tekilleştirilir.
  - `UsbDeviceMonitorService` içine `GUID_DEVINTERFACE_HID` eklendi; DALI magic (ve FEIG NFC) takılıp çıkarıldığında port listesi anında güncellenir.
- **T4TP Adaptöründe Gerçek DALI Arayüz ID Çözümleme ve Auto Mode (`T4tpAdapterServer`, `T4tpHardwareBridge`, `T4tpErrorCodes`):**
  - Sentetik `DALI-USB-*` port ID'si donanım çağrılarından önce `ProgrammingAPI.GetInterfaceList()` üzerinden gerçek `pi.ID` değerine otomatik çözümlenir ve önbelleklenir; bağlantı/arayüz kopması (`200..206`, `Specified PI not found`, `MagicNotFound`, `MagicDisconnected`) durumunda önbellek sıfırlanıp yeniden keşfedilir.
  - Auto Mode için DALI HID hattını yormayacak poll/debounce dengesi (`400 ms / 2 / 2`) ayarlandı.
  - DALI hata kodları (`200`, `206`, `300`, `308`, `309`, `500`) ve `Magic*` istisnaları **`DA+/DA-` (`dim+/dim-`)** ve **`220V AC`** şebeke enerjisi kontrolünü açıkça belirten mesajlara dönüştürüldü.
- **Arayüz İyileştirmeleri (`DeviceBarViewModel`, `MainViewModel`, `DynamicParameterPanel`):**
  - Aktif cihaz rozeti **`OSRAM DALI magic (T4TP)`** olarak gösterilir.
  - Dahili offline hafızası olmayan DALI magic bağlıyken **Programlayıcıyı Oku / Yaz** butonları gizlenir ve komutlar devre dışı bırakılır.
  - Bağlantı ve eylem satırında **`220V + DA+/DA-`** bağlantı ipuçları (TR/EN) eklendi.

### Düzeltmeler
- **T4TP Ortak `<EnumValues Ref="..."/>` Tabloları (`T4tpFeaSchemaMapper`, `T4tpAdapterServer`):**
  - `am38509.fea` (`IT DALI 200/120-240/1A0 P7`) ve 1.000+ `.fea` dosyasındaki `<EnumValues Ref="faderate"|"extfade"|"daliaddr"|"astrodimfade".../>` tanımları artık `t4tapi.dll` içine gömülü 17 ortak `<EnumLists>` tablosundan çözümleniyor.
  - DALI sürücülerde **`da.fr` (Fade Rate `44.7 steps/s`)** gibi alanların yanlışlıkla sayısal (`1..15`) doğrulanıp yazmayı engellemesi giderildi; `dalimagic-f688rr.osrtup` import/export ve akım değiştirme (`200 mA → 250 mA`) uçtan uca doğrulandı.

## [v0.7.0] - 2026-12-22

**Wattmetre → mA Kalibrasyon Yardımcısı ve Kapsamlı Arayüz/UX İyileştirmeleri (Faz 1–4):** Programlama sekmesine 2 aşamalı canlı wattmetre kalibrasyon asistanı eklendi; tüm uygulama canlı incelemeden geçirilerek grafik, navigasyon, diyalog, çeviri ve boş durum hataları giderildi.

### Yenilikler
- **Wattmetre → mA Kalibrasyon Yardımcısı (`WattmeterCalibrator`, `WattmeterCalibratorViewModel`, `DynamicParameterPanel`):**
  - Tüm 4 marka (Sosen, T4TP, Multi-Prog, Tridonic) için marka bağımsız çıkış akımı algılama (`ParameterDefaultDiffBuilder.FindOutputCurrentDescriptor`) ile çalışan açılır/kapanır satır içi kalibrasyon paneli eklendi.
  - İlk ölçümde **1-Nokta Orantılı**, ikinci ölçümden itibaren **2-Nokta Doğrusal (Sekant)** hesaplamaya otomatik geçer; sürücü adımına (`Step`) yuvarlar, `Min/Max` sınırlarına taşarsa sarı uyarı ile sabitler ve `±0.5 W` toleransı içinde yeşil **Hedefe ulaşıldı!** bandı gösterir.
  - **Editöre Uygula**, **Uygula & Yaz** ve **Profil Kaydet'e Aktar** (Hedef W + Wattmetre W değerlerini `SaveProfileDialog` alanlarına otomatik doldurur) aksiyonları, kaydırılabilir deneme geçmişi ve Açık/Karanlık + TR/EN desteği eklendi.

### Düzeltmeler ve İyileştirmeler (Faz 1–4)
- **Grafikler ve Düzen:**
  - `CurvePreviewControl` ve `OutputOperatingWindowControl` sekme/tema değişiminde `DataContext` bağlantısını yeniden kurarak *"Tanımlı eğri noktası yok"* sorununu giderdi.
  - Sağ grafik sütununa dikey `ScrollViewer`, minimum yükseklik ve `ClipToBounds` eklenerek Watt Kalibrasyonu açıkken `Çalışma Aralığı (V–I)` legend çakışması giderildi; `Dimleme` eğrisi `(0,0)` eksen boşluğu açıldı.
  - `Bağlantı ve Cihaz` sekmesinde tüm başlığa yayılan `Yenile` butonu sağa yaslanıp kompaktlaştırıldı.
- **Navigasyon, Çeviri ve Tutarlılık:**
  - Üst sekme çubuğu `ToggleButton` yerine tekli seçimi garanti eden `RadioButton` (`GroupName="TopNavTabs"`) yapısına geçirildi.
  - `Model Kataloğu` yüklenirken yanlış *"model bulunamadı"* mesajı gizlendi (`ShowCatalogEmptyMessage`).
  - Sosen `Dimleme` sekmesindeki `Dijital Dimlemeyi Etkinleştir`, `Sabit Akım Çıkışı` ve `Gerilim / Direnç Modu` etiketleri Türkçeleştirildi.
  - Profil yüklüyken üst satırdaki tekrarlı `Profil: ...` rozeti kaldırıldı; başlangıç ekranına **Profillere Göz At...** kısayolu eklendi.
- **Diyaloglar ve Profil Deneyimi:**
  - `SaveProfileDialog` ve `ModelDetailsDialog`, Açık/Karanlık tema uyumlu özel markalı `BL` başlık çubuğu ve keskin kapatma butonuna geçirildi.
  - `SaveProfileDialog` hızlı Kelvin çiplerine `4500K` eklendi (`3000K / 4000K / 4500K / 5000K / 6500K`, tek satır).
  - `Profiller → Kategoriler` kenar çubuğundaki üst ve alt düğümler sola hizalandı; profil yüklenirken durum çubuğu `Profil yükleniyor: ...` gösteriyor; programlayıcı bağlı değilken `Auto Başlat` devre dışı ve açıklayıcı tooltip ile geliyor.
- **Boş Durumlar ve Ayarlar:**
  - `Port bulunamadı` placeholder'ı, `Seçenekler` boş-port açıklaması, `Bağlantı ve Cihaz` ve `Kayıtlar` boş tablo mesajları ile `Kayıtlar` arama kutusu placeholder'ı eklendi.
  - `Ayarlar` sekmesine **Klasörü Aç** butonu (`OpenAppDataFolderCommand`) ve daha dengeli `MaxWidth="900"` yerleşimi eklendi.

## [v0.6.1] - 2026-12-22

**Temalı Onay Penceresi, Profil Kategori Ağacı, Kelvin (K) Desteği ve Vektör Pencere İkonları:** Profil kütüphanesi büyük ürün aileleri için yeniden düzenlendi, uygulama içi Windows `MessageBox` onay kutuları marka temalı özel pencereyle değiştirildi ve pencere üst kontrol ikonları yenilendi.

### Yenilikler ve İyileştirmeler
- **Temalı Özel Onay Penceresi (`ConfirmDialog`):** Normal kullanımdaki Windows `MessageBox` çağrıları (Yazılmamış Değişiklikler ve Profil Silme) Açık/Karanlık tema uyumlu, `BL | BLACKLIGHT` başlıklı, yuvarlatılmış köşeli ve gölgeli özel pencereyle değiştirildi. Tek tırnak içindeki profil adları mesajda otomatik vurgulanır; klavyede güvenli varsayılan olarak `İptal` odaklanır.
- **2 Katmanlı Profil Kategori Ağacı (`ProfilesView`, `LuminaireProfileModels`):**
  - Sol tarafta daraltılabilir **`Aile → Gövde/Boy`** ağacı eklendi (`XS < S < M < Standart < L < XL < XXL`).
  - Eski `BAHAM-XL` biçimindeki profiller otomatik olarak `BAHAM → XL` altında ayrıştırılır; sürücü okutulduğunda uyumlu profil sayısı aile ve boyların yanında yeşil rozetle (`2 ✓`) gösterilir.
- **Kelvin (K) Renk Sıcaklığı ve Gelişmiş Profil Kaydetme (`SaveProfileDialog`):**
  - Geriye dönük uyumlu opsiyonel `ColorTemperatureK` ve `LuminaireVariant` alanları eklendi.
  - **`Armatür Ailesi`** açılır listesine **`+ Diğer (Yeni Kategori)...`** seçeneği eklendi; seçildiğinde altında otomatik odaklanan boş yeni kategori giriş kutusu açılır ve harf büyüklüğü farkları otomatik tekilleştirilir.
  - **`Gövde / Boy`** (`Standart`, `S`, `M`, `L`, `XL`) ve **`Kelvin (K)`** (`3000K`, `4000K`, `5000K`, `6500K`) hızlı seçim butonları eklendi.
  - Otomatik isimlendirilmiş kayıtlı profiller tekrar açılıp düzenlendiğinde profil adı artık üstteki bilgilere göre canlı güncellenmeye devam eder (elle özel isim verilmiş profiller korunur).
- **Kategoriye Göre Dinamik Kelvin Filtresi (`ProfilesView`, `MainViewModel`):** Sabit butonlar kaldırıldı; yalnızca seçili kategoride **en az 2 farklı Kelvin değeri** varsa gerçek değerler (`Tümü | 4000K | 4500K | 6500K`) listelenir, kategori değişiminde geçersiz filtre otomatik `Tümü`ne döner.
- **Vektörel Pencere Kontrol İkonları (`Icons.Monochrome`, `Theme.Monochrome`):** Başlık çubuğundaki Küçült / Büyüt / Geri Yükle / Kapat karakterleri `12×12` keskin vektörel `Path` ikonlarıyla değiştirildi ve tıklama alanları `46×36` olarak büyütüldü.

## [v0.6.0] - 2026-12-22

**Tridonic FEIG NFC Sürücü Desteği:** FEIG `ID CPR30-USB` NFC okuyucu üzerinden Tridonic LED sürücüleri için tam okuma/yazma, doğrulama, `.trgf` dosya içe/dışa aktarma, 606 modelli çevrimdışı katalog ve kategorili dinamik parametre paneli eklendi.

### Yenilikler
- **Tridonic x86 İzole Adaptör (`BlackLightProgrammer.Adapter.Tridonic`):**
  - `companionSUITE` v3.15.2 kurulumundan ayıklanan hafif çalışma zamanı DLL'leri (`scripts/stage-tridonic-vendor.ps1`) izole `AssemblyLoadContext` ile `.NET 8 win-x86` altında çalıştırılır.
  - **FEIG NFC (`ID CPR30-USB`):** `TridonicNfcServices` üzerinden okuyucu keşfi, `Setup_CPR30` RF yapılandırması, `Driver` / `DriverTag` etiket envanteri, 8 baytlık yazma blokları, zorunlu bayt-bayt geri okuma doğrulaması ve okuyucu sesli/LED geri bildirimi desteklenir.
- **606 Modelli Çevrimdışı Katalog ve Şema Çözümleme (`TridonicCatalogStore`):**
  - `DeviceServiceData.FileRepository.TridonicDevices.trif` üzerinden 606 Tridonic modeli GTIN-13 / sipariş numarası ile eşlenir.
  - Şemalar sırasıyla yerel `.trgf` önbelleğinden, `ProgramData\Tridonic\deviceCONFIGURATOR\DeviceData` dizininden veya gömülü 7 `.trdpf` şablonundan çözülür.
- **`.trgf` İçe/Dışa Aktarma (`TridonicTrgfCodec`, `VendorFileExtensionRouter`):**
  - `.trgf` dosyaları ZipCrypto ve `DataContractSerializer` ile kayıpsız okunur ve yazılır; sürükle-bırak ve dosya seçicide `.trgf` otomatik olarak **Tridonic** markasına yönlendirilir.
- **Kategorili Dinamik Parametre Paneli (`TridonicSchemaMapper`):**
  - Tüm desteklenen sürücü fonksiyonları kategori sekmeleri ve kategori bazlı kısmi programlama kutucuklarıyla gösterilir; LED akımı `output_current_ma` / `cur` kanonik anahtarıyla eşlenir ve salt okunur `Device Info` sekmesi eklenir.
- **Otomatik Keşif, Armatür Profilleri ve Auto Mode Entegrasyonu:**
  - `tridonic.com` NDEF imzası + GTIN ile Aşama 1/2 otomatik tanıma (`DeviceRouterService`), 8 baytlık ST25DV UID tekilleştirmeli Auto Mode (Faz D) ve **Tridonic** filtre rozetleri (`MainWindow`, `ProfilesView`) eklendi.
  - `HeaderBlockReader` ofseti (`1`) ve TransferBuffer TLV (`blockId=0x01`, little-endian) çözücüsü gerçek Wireshark yakalamasıyla bit düzeyinde doğrulandı (`01 01 4C 4D 03 15 04 04 01 F4 01 04 16 9A 13 00`).

## [v0.5.1] - 2026-12-21

**USB Tak/Çıkar Otomatik Bağlanma ve Birleşik `Inventronics` Etiket Düzeltmesi:** Sosen ↔ Inventronics programlayıcı geçişlerinde canlı USB algılama, otomatik bağlanma ve üst rozet güncellemesi düzeltildi.

### Düzeltmeler
- **Çalışma Sırasında USB Tak/Çıkar Otomatik Bağlanma (`UsbDeviceMonitorService`, `MainViewModel`):**
  - Windows `RegisterDeviceNotification` (`GUID_DEVINTERFACE_COMPORT`) eklenerek USB-UART COM portu hazır olduğu anda `DBT_DEVICEARRIVAL` / `DBT_DEVICEREMOVECOMPLETE` bildirimi kesin olarak yakalanır hale getirildi.
  - USB takıldıktan sonra MCU açılış süresi için bekleme `700 ms` yapıldı ve yeni takılan bir COM portu ilk yoklamada henüz uyanmamışsa (`Unknown`) önbelleğe takılmadan `850 ms` sonra otomatik 1 kez daha yoklanıp tek programlayıcıya otomatik bağlanması sağlandı.
- **Birleşik `Inventronics` Etiketi ve Sıcak Geçiş Rozeti (`VendorFileExtensionRouter`, `DeviceRouterService`, `MainViewModel`):**
  - Programlayıcı çıkarıldığında eski markaya ait üst rozet (`Sosen`) artık temizleniyor.
  - Inventronics `PRG-MUL2` bağlandığında (sürücü okunmadan önce) üst rozette doğrudan **`Inventronics`**, port listesinde **`Inventronics Programmer`** yazar; sürücü okunduktan sonra ailesine göre **`Inventronics (T4TP)`** veya **`Inventronics (Multi-Prog)`** olarak güncellenir.

## [v0.5.0] - 2026-12-21

**Faz C — Armatür Bazlı Profil Kütüphanesi (`Profiller` Sekmesi):** Tek PC atölye kullanımına özel, wattmetre kalibrasyonu destekli `.blp.json` profil kütüphanesi, akıllı sürücü eşleştirme/sıralama, marka içi varyant aktarımı ve yazma öncesi Model Uyumsuzluğu Kalkanı (Seçenek A) eklendi.

### Yenilikler
- **Dosya Bazlı Profil Deposu (`LuminaireProfileStore`):** Profiller `%LOCALAPPDATA%\BlackLightProgrammer\profiles\*.blp.json` altında atomik yazma ile saklanır; tekli `.blp.json` dışa/içe aktarma ve toplu `.zip` yedekleme desteklenir. Armatür ailesi, hedef güç (`W`), wattmetre ölçümü (`W`), LED kartı (`192L`), atölye notu, bağlı `(brandId, modelId)`, tam parametreler, T4TP kısmi programlama tikleri ve fabrika varsayılanından fark (`defaultChangesSummary`) önbelleği kayıpsız kaydedilir.
- **`Profiller` Sekmesi (2 Sütunlu Kartlar & Akıllı Sıralama):**
  - Açık/Karanlık tema ve TR/EN uyumlu; hiçbir x86 adaptör süreci başlatmadan (Lazy Adapter Loading korunarak) anında açılır.
  - Her kartta `Akım (mA) | Wattmetre (W) | Kart / Hedef` özeti ve **Varsayılandan Değişen Ayarlar** kıyaslama tablosu bulunur.
  - Sürücü okutulunca eşleşen profiller **en üst bölümde** yeşil `Uyumlu ✓` rozetiyle, diğer sürücüler altta silik olarak sıralanır.
  - Karttan tek tıkla **`Editöre Yükle`**, **`Auto Başlat`** (Faz D Auto Mode entegrasyonu), **`Çoğalt`**, **`Dışa Aktar`** ve **`Sil`** yapılabilir.
- **Marka İçi Varyant Aktarımı (`ParameterTransferHelper`):** Okunan sürücüyle **aynı markada farklı bir model** (ör. T4TP `P67 E` → `P67 G`) profili varsa kartta **`Ayarları Aktar`** butonu açılır; ortak parametreler ve T4TP tikleri hedef şemanın min/max/enum sınırlarına göre kontrol edilip güvenli şekilde aktarılır, sınır dışı/desteklenmeyenler net biçimde raporlanır. Farklı markalar arasında aktarım engellenir.
- **`Programlama` Sekmesi Entegrasyonu (`SaveProfileDialog` & Aktif Profil Şeridi):** Üst başlığa **`Profil Kaydet...`** eklendi; yüklü profilde değişiklik yapıldığında **`Değiştirildi`** rozeti ve **`Profili Güncelle`** / **`Farklı Kaydet...`** aksiyonları görünür. `Sürücüyü Oku` sonrası kayıtlı bir profille birebir eşleşme varsa otomatik *"Eşleşen Profil Bulundu"* bildirimi çıkar.
- **Model Uyumsuzluğu Kalkanı — Seçenek A (`WriteSafetyCoordinator`):** Profilden veya katalogdan yüklenip `Sürücüyü Oku` yapmadan doğrudan `Sürücüye Yaz` (`F5`) basıldığında, yazma öncesi hızlı kimlik yoklaması yapılır; farklı marka/model bağlıysa veya uyumlu sürücü yanıt vermiyorsa yazma otomatik engellenir.

## [v0.4.2] - 2026-12-21

**Otomatik Programlayıcı Algılama Düzeltmesi ve Arayüz Sadeleştirmesi:** `v0.4.1` ile oluşan COM programlayıcı algılama/otomatik bağlanma gerilemesi giderildi, `Kontrol Et` butonu kaldırıldı ve Sosen Auto Mode deneyimi iyileştirildi.

### Düzeltmeler ve İyileştirmeler
- **Otomatik Programlayıcı Algılama ve Etiketleme Geri Getirildi (`SerialProgrammerProbe`):** `v0.4.1`'de açılan `DtrEnable`/`RtsEnable` hatları USB-UART programlayıcılarda MCU/hat resetine yol açarak hem `Sosen Programmer` hem de `Inventronics PRG-MUL2` tespitini ve tek programlayıcı otomatik bağlantısını bozuyordu. `DtrEnable = false, RtsEnable = false` ve kanıtlanmış Sosen ping sırası (`FE 01 FF 00 18 8D` birincil, V11 `0x60` ikincil) geri getirildi; yarım-dupleks yankı (`echo`) koruması ve hızlı T4TP `SelectBank(0)` tespiti korundu.
- **`Kontrol Et` Seçeneği Kaldırıldı (`DynamicParameterPanel`, `MainWindow`):** Yazma işlemi zaten otomatik doğrulama yaptığı için alt işlem çubuğundaki `Kontrol Et` butonu ve `F6` kısayolu kaldırıldı.
- **Sosen Auto Mode Yoklama Aralığı ve `Seri No Yok` Rozeti (`SosenAdapterServer`, `MainViewModel`, `DynamicParameterPanel`):** Sosen COM yoklamaları arasındaki bekleme süresi `200 ms` → `900 ms` çıkarılarak programlayıcı hattının sürekli tetiklenmesi yumuşatıldı; donanımsal seri numarası taşımayan sürücülerde (Sosen 1-10V COM) Auto Mode çubuğunda açıklayıcı **`Seri No Yok`** uyarısı gösterilir.

## [v0.4.1] - 2026-12-21

**Canlı Donanım Test Düzeltmeleri (Auto Mode Durdurma, Sosen, T4TP 1-10V Geçiş ve Hızlı T4TP Keşfi):** İş yerinde yapılan gerçek donanım testlerindeki loglardan tespit edilen 4 temel sorun giderildi.

### Düzeltmeler
- **Auto Mode Durdurma (`MainViewModel`):** `ToggleAutoModeCommand` üzerinde `AllowConcurrentExecutions = true` etkinleştirildi; Auto Mode çalışırken **`Durdur`** (`F7`) butonu artık anında tepki verip *"Auto Mode durduruluyor..."* bildirimiyle döngüyü temizce durdurur.
- **Sosen Auto Mode Zaman Aşımı ve Çakışma Düzeltmesi (`SosenAdapterServer`):** Gerçek donanımda `ReadLedDriver` yanıtının 5,1–5,5 sn sürdüğü logdan doğrulandı; yoklama zaman aşımı `4 sn` → `10 sn` seviyesine çıkarıldı ve ardışık yoklamaların üst üste binmesini engelleyen `_nativeOpGate` kilidi eklendi.
- **Inventronics IT / T4TP 1-10V 2. Sürücü Geçişi (`T4tpHardwareBridge`):** 1-10V `PRG-MUL2` üzerinde tam okuma yapıp takılı kalan `ReadDriverInfo` yoklaması yerine doğrudan `OneToTenHWS` (`SelectBank(0)` + IEC 62386-102 Bank 0 `GTIN` ve 64-bit `SerialNumber`) ile ~100 ms'de dönen bloklamayan yoklama eklendi; 1. sürücü çıkarılıp 2. sürücü takıldığında geçiş kesintisiz çalışır.
- **Hızlı T4TP / PRG-MUL2 ve Sosen V11 Otomatik Keşfi (`SerialProgrammerProbe`, `DeviceRouterService`):** COM yoklamasında `DtrEnable`/`RtsEnable` açıldı, yarım-dupleks TX yankısı (`echo`) nedeniyle erken kesilme giderildi, Sosen V11 (`0x60`) ping yanıtı eklendi ve `PRG-MUL2` üzerinde ~90 ms'lik `SelectBank(0)` kontrolü ile T4TP Dx2 sürücü takılıysa Sosen (10 sn) ve Multi-Prog (4 sn) hiç denenmeden doğrudan T4TP'ye yönlenip arka planda ön-ısıtma başlatılması sağlandı.

## [v0.4.0] - 2026-12-20

**Faz D — Çoklu Marka Auto Mode (Seri Üretim Modu):** Sosen, T4TP ve Inventronics Multi-Prog için tek ortak motor üzerinde çalışan sürekli seri programlama modu eklendi.

### Yenilikler
- **Çoklu Marka Auto Mode Motoru (`AutoProgrammingEngine` & `AutoProgrammingSessionStore`):**
  - Sürücü takıldığında otomatik yazma ve doğrulama, çıkarıldığında bir sonraki sürücüye geçme döngüsü (`F7` kısayolu veya `Programlama` sekmesindeki `Auto Mode` butonu).
  - **Üretim Güvenliği (Seçenek B — T4TP `ResultsDB` uyumlu `SN`/`UID` tekilleştirme):** Daha önce başarıyla yazılan bir sürücü (`SN`/`UID`) tekrar takıldığında güncel ayarlarla yeniden yazılır ve doğrulanır; `Başarılı` sayacı çift sayılmaz ve operatöre bilgi verilir.
  - **`Hatalı → Başarılı` Akıllı Sayaç Geçişi & Kablo Kopması Koruması:** Yazım öncesi okunan sürücü kimliği önbelleğe alınır; kablo çıkması veya doğrulama hatasında ilgili `SN` `Hatalı` olarak işlenip Auto Mode otomatik durur (sesli ve görsel uyarı ile). Aynı sürücü sonradan düzeltilip başarıyla yazıldığında `Hatalı` 1 düşer, `Başarılı` 1 artar.
  - **Model Uyumsuzluğu Koruması & Hedef Adet (`Batch Size`):** Auto Mode sırasında farklı model bir sürücü bağlanırsa yazma başlamadan durur ve uyarı verir. İsteğe bağlı hedef adet girilebilir (boş/0 = sınırsız; hedefe ulaşınca otomatik durur).
  - **Seri Numarası Olmayan Sürücüler İçin Güvenli Fallback:** Benzersiz kimlik döndürmeyen eski seri sürücülerde güvenli `Anonymous` sayaç ve tak/çıkar bekleme modu otomatik devreye girer.
- **Hızlı & Sessiz Adaptör Yoklaması (`adapter.probeDriverPresence`):**
  - **T4TP:** `ReadDriverInfoAsync` ile hızlı 64-bit `SerialNumber` + `ModelId` yoklaması ve önbellekli `.osrtup` sayesinde 2. sürücüden itibaren sıfır derleme gecikmesi.
  - **Multi-Prog:** `1-10V`/`DALI-2` hafif kimlik yoklaması ve FEIG NFC'de 8-byte `Tag UID` (hızlı NFC hot-swap destekli).
  - **Sosen:** Logları kirletmeyen sessiz bağlantı yoklaması ve hız için optimize edilmiş tek onay eşiği.
- **Kompakt Auto Mode Oturum Çubuğu (Açık/Karanlık Tema + TR/EN):** `Programlama` sekmesinde canlı aşama bilgisi, `Başarılı` / `Hatalı` sayaç rozetleri, `Hedef` adet girişi, son `SN` göstergesi, sıfırlama ve USB çekildiğinde otomatik durdurma eklendi.

## [v0.3.1] - 2026-12-18

**Karanlık Tema (Açık / Karanlık / Sistem) ve Beyaz Ters Çevrilmiş Logolar:** BlackLightProgrammer arayüzünün tamamına yeniden başlatma gerektirmeden anlık geçiş yapan endüstriyel karanlık tema eklendi.

### Yenilikler ve Görsel İyileştirmeler
- **Anlık Tema Geçişi (`ThemeService` & `Ayarlar → Genel Tercihler → Tema`):** `Sistem (Windows)`, `Açık` ve `Karanlık` seçenekleriyle uygulama kapatılmadan tek tıkla tema değiştirilebilir; ilk açılışta Windows tema tercihine (`AppsUseLightTheme`) otomatik uyum sağlanır ve tercih kaydedilir.
- **Şeffaf Arka Planlı Beyaz Logolar (`app-wordmark-dark.png`, `app-logo-dark.png`):** Siyah BLACK LIGHT logoları alfa kanalı korunarak karanlık mod için saf beyaza ters çevrildi; üst başlık ve açılış (`Splash`) ekranı aktif temaya göre logoyu otomatik değiştirir.
- **Tam Dinamik Palet (`Theme.Palette.Light.xaml`, `Theme.Palette.Dark.xaml`, `Theme.Monochrome.xaml`):** Tüm pencereler, parametre kartları, durum/hata şeritleri, `WriteDiffDialog`, `ModelDetailsDialog`, `CaptureConsoleView`, açılış ekranı, `DataGrid`/`ListBox`/`ComboBox`/`CheckBox` stilleri ve özel çizimli `V–I Çalışma Aralığı` ile `Eğri Önizleme` grafikleri karanlık temada tam kontrastla anlık güncellenir.

## [v0.3.0] - 2026-12-18

**Faz B — Markasız Otomatik Keşif (`Device Router`):** Uygulama açılışında ve günlük kullanımda manuel marka seçimi kaldırıldı; 2 aşamalı donanım/sürücü otomatik yönlendirme, tek programlayıcıda otomatik bağlantı, akıllı USB sıcak algılama, hızlı açılış (Lazy Adapter Loading), birleşik Model Kataloğu ve uzantıdan otomatik dosya içe aktarma eklendi.

### Yenilikler
- **2 Aşamalı `Device Router` & Otomatik Yönlendirme (`DeviceRouterService`, `SerialProgrammerProbe`):**
  - *Aşama 1 (Donanım Tespiti):* COM portlarına hızlı, salt-okunur yoklama (`PRG-MUL2` `0x3A 0xF0` ve `Sosen` `FE 01 FF 00 18 8D`) + `VID_0AB1` (FEIG NFC) / `DALI` ayrımıyla port listesinde programlayıcı adı doğrudan gösterilir (`Sosen Programmer`, `Inventronics PRG-MUL2`, `FEIG NFC`).
  - *Aşama 2 (`Sürücüyü Oku` ile Aile Yönlendirme):* Tek tıkla bağlı sürücünün hangi marka/aileye (`sosen`, `t4tp`, `multiprog`) ait olduğu otomatik belirlenip ilgili ayar ekranı açılır; son eşleşen aile port bazında hatırlanır.
- **Tek Programlayıcıda Otomatik Bağlanma (`AutoConnectSingleProgrammer`):** Bilgisayarda tam 1 gerçek programlayıcı algılandığında (boş anakart/Bluetooth COM portları sayılmadan) otomatik seçilip bağlanır; 2+ programlayıcıda yanlış portu kilitlemez.
- **Akıllı USB Sıcak Tak/Çıkar Algılama (`UsbDeviceMonitorService` — `WM_DEVICECHANGE`):** Programlayıcı takılıp çıkarıldığında port listesi otomatik yenilenir ve çekilen aktif portun bağlantısı temizce kesilir; fare, klavye veya flash bellek gibi ilgisiz USB aygıtlarında port taraması tetiklenmez.
- **Hızlı Açılış (Lazy Adapter Loading):** Açılışta hiçbir x86 adaptör süreci peşinen başlatılmaz; adaptörler yalnızca ihtiyaç anında ayağa kaldırılır.
- **Birleşik `Model Kataloğu` & Uzantıdan Otomatik İçe Aktar (`VendorFileExtensionRouter`):** Tüm markaların modelleri tek katalogda marka rozeti ve marka filtreleriyle (`Tümü`, `Sosen`, `T4TP`, `Multi-Prog`) aranır. `Dosyayı İçe Aktar...` seçilen dosyanın uzantısından (`.ssl`/`.mdl` → Sosen, `.osrtup`/`.osrtux` → T4TP, `.ini` → Multi-Prog) doğru adaptörü otomatik açar.
- **Kaydedilmemiş Değişiklik Koruması & Manuel Kurtarma (`AllowManualBrandSelection`):** Yazılmamış değişiklik varken yeni sürücü/model/dosya yüklenirse onay istenir. Sahada tanınmayan yeni bir donanım için `Ayarlar → Genel Tercihler` altından *Manuel adaptör (marka) seçimi* tek tıkla geri açılabilir.

## [v0.2.6] - 2026-12-18

Uygulama genelindeki onay kutuları (`CheckBox`) Windows varsayılan görünümünden çıkarılıp monokrom endüstriyel temaya uyarlandı.

### Görsel İyileştirmeler
- **Özel Monokrom `CheckBox` Stili (`Theme.Monochrome.xaml`):** T4TP kısmi programlama tikleri, `Çalışma Modu` tiki, boolean parametreler ve Ayarlar ekranındaki tüm onay kutuları yuvarlatılmış kenarlı, `#18181B` dolgulu ve beyaz vektör tikli monokrom stile geçirildi (hover, seçili, belirsiz ve kilitli/devre dışı durumları dahil).

## [v0.2.5] - 2026-12-18

T4TP parametre menüsü orijinal T4T mantığına uyarlandı: üstte sabit **Çalışma Modu** çubuğu, seçili moda göre dinamik açılıp kapanan alta sarmalı sekmeler ve gerçek **Kısmi Programlama (`ProgrammingSelection`)** kategori tikleri eklendi.

### Düzeltmeler ve İyileştirmeler
- **Sabit `Çalışma Modu` Çubuğu ve Dinamik Mod Sekmeleri (1.243 `.fea` modeli):** `Operating Mode` ayrı bir sekme olmaktan çıkarılıp sekme şeridinin üstüne sabitlendi. Seçilen moda göre yalnızca o modun `.fea` tanımındaki aktif kategoriler görünür (`Adjustable Dimming` → `Ayarlanabilir Dim`, `PWM Dimming` → `PWM Dim`, `AstroDIM(Timer)` → `AstroDIM`, `AstroDIM(Timer)+Override` → her ikisi); ortak sekmeler başta, moda özel sekmeler sonda düzenli sıralanır.
- **Kısmi Programlama Tikleri (`t4tapi` `programmingselection`):** `Çalışma Modu` ve her T4TP özellik sekmesinin başına tıklanabilir programlama tiki eklendi; `Tümünü Seç` ve `Sadece Çıkış Akımı` kısayolları ile yalnızca işaretli kategorilerin sürücüye yazılması (veya `.osrtup` dosyasına dışa aktarılması) sağlandı. `.osrtup` içe aktarılırken dosyadaki kısmi programlama seçimi de okunur; bağımlı (`Dep`) ve kilitli (`LockProgramming`) özellikler `.fea` kurallarına göre senkronize edilir.
- **Boş `Çıkış` Sekmesinin Kaldırılması & Alta Sarmalı Sekmeler:** T4TP modellerinde boş açılan `Çıkış` (`Output`) sekmesi kaldırıldı; nominal güç/akım sabitleri `Cihaz Bilgisi` grubuna taşınarak en sona alındı, böylece sürücü açıldığında doğrudan `Çıkış Akımı` sekmesi açılır. Çok sekmeli DALI modelleri için sekme şeridi sabit sırayı koruyan `WrapPanel` yapısına geçirildi.
- **Değişiklik Sayacı, Doğrulama ve `Kontrol Et` (`F6`) Tutarlılığı:** Seçili modda gizli kalan veya kısmi programlama dışında bırakılan kategoriler değişiklik sayacı, yazma önizlemesi, doğrulama ve geri okuma kıyaslaması dışında bırakılır; hiçbir kategori seçili değilse boş yazma engellenir.

## [v0.2.4] - 2026-12-18

T4TP modellerinin Model Kataloğu listesinde `BasicCode` yerine gerçek sürücü model adıyla görünmesi sağlandı.

### Hata Düzeltmeleri
- **Model Kataloğu Görünümü (`MainWindow.xaml` & `CatalogModelItemViewModel`):** Katalog satırlarının ana başlığında artık `ModelId` yerine gerçek sürücü adı (`DisplayTitle` / `ModelName`) gösteriliyor; `ModelId` (`BasicCode`) farklıysa hemen yanında sade bir kod rozeti olarak yer alıyor ve aramalarda eşleşmeye devam ediyor.
- **T4TP Model Adı Temizliği (`T4tpCatalogStore` & `T4tpFeaSchemaMapper`):** `ModelName` başına tekrar eklenen `BasicCode — ` ön eki kaldırılarak doğrudan gerçek sürücü adı (`DeviceTypeName`) kullanılır hale getirildi.

## [v0.2.3] - 2026-12-18

Doğrudan (hızlı) yazma ana varsayılan mod haline getirildi; belirgin üst onay şeridi, canlı geçen süre, oturum yazım sayacı, sesli bildirim ve tek tuşla **`Kontrol Et` (`F6`)** doğrulama özelliği eklendi.

### Yenilikler ve İyileştirmeler
- **Doğrudan Yazma Ana Mod (`ConfirmBeforeWrite = false`):** `Sürücüye Yaz` (`F5`) ve `Programlayıcıya Yaz` artık varsayılan olarak onay penceresi açmadan doğrudan yazar; alt eylem çubuğundaki `Hızlı Yaz` kutucuğu kaldırılarak arayüz sadeleştirildi. Güvenlik kalkanı (aralık dışı değer, model uyuşmazlığı veya yazma/geri okuma hatası) her zaman devrede kalır; isteğe bağlı önizleme `Ayarlar -> Genel Tercihler` altından veya tek seferlik `Shift + Tık` / `Shift + F5` ile açılabilir.
- **Belirgin Üst Yazım/Kontrol Şeridi + Canlı Süre + Oturum Sayacı:** Yazma veya kontrol sonrası üstte yüksek kontrastlı yeşil/turuncu/kırmızı onay şeridi görünür (`YAZILDI VE DOĞRULANDI · Sürücü #4 · 5 sn önce · 19:28:05`), geçen süre her saniye canlı akar ve Ayarlar'dan açılıp kapatılabilen kısa sesli bildirim çalar.
- **Tek Tuşla `Kontrol Et` (`F6`) — "Bu Sürücü Zaten Ayarlı mı?":** Düzenleyicideki hedef parametreleri hiç bozmadan bağlı sürücüyü okuyup kıyaslar; birebir uyuşuyorsa **`BU SÜRÜCÜ ZATEN AYARLI`**, fark varsa **`BU SÜRÜCÜ HENÜZ YAZILMAMIŞ`** (değişen parametre özetiyle) şeridini gösterir.

## [v0.2.2] - 2026-12-18

Türkçe arayüz metin düzeltmesi, boş ekran buton kırpılma giderimi ve tüm sekmeler/butonlar için monokrom vektör ikon sistemi eklendi.

### Yenilikler ve Düzeltmeler
- **Monokrom Vektör İkonlar (`MonoIcon` + `Icons.Monochrome.xaml`):** Üst 5 sekme (*Programlama, Model Kataloğu, Bağlantı ve Cihaz, Kayıtlar, Ayarlar*), cihaz bağlantı çubuğu (*Yenile, Bağlan, Dosyayı İçe/Dışa Aktar, Seçenekler, Bağla/Kaldır*), sürücü/programlayıcı okuma-yazma butonları, kayıt konsolu ve güncelleme butonlarına tema rengini otomatik devralan yüksek DPI uyumlu vektör ikonlar eklendi.
- **Boş Ekran Buton Kırpılma Düzeltmesi:** `MainWindow` boş ekran panelindeki `MaxWidth="560"` kısıtının `Sürücüyü Oku` ve `Model Kataloğuna Göz At...` butonlarını yanlardan kesmesine yol açan yerleşim sorunu giderildi; buton satırı kırpılmayan `WrapPanel` yapısına alındı.
- **Türkçe Metin İyileştirmesi:** Boş ekran başlığı `Henüz Sürücü Yüklenmedi` yerine **`Henüz Sürücü Okunmadı`** olarak güncellendi.

## [v0.2.1] - 2026-12-18

`v0.2.0` açılışında görülen `NullReferenceException` başlatma hatası giderildi ve uygulama açılış test projesi eklendi.

### Hata Düzeltmeleri
- **Açılışta `CaptureConsoleViewModel` Başlatma Sırası Hatası Düzeltildi:** `CaptureConsoleViewModel` kurucusunda `RebuildDirectionFilters` çağrısının `FilteredEntries` oluşturulmadan önce `SelectedDirectionFilter` değişikliğini tetiklemesi nedeniyle oluşan `Object reference not set to an instance of an object` açılış hatası giderildi.
- **WPF Açılış ve Canlı Dil Değiştirme Testleri (`BlackLightProgrammer.App.Tests`):** `MainViewModel` + `MainWindow` başlatma ve canlı `tr-TR` ↔ `en-US` geçişini doğrulayan otomatik STA regresyon testleri çözüm test paketine eklendi.

## [v0.2.0] - 2026-12-17

**Faz E:** Yeniden başlatma gerektirmeyen **Türkçe (`tr-TR`) Hibrit Yerelleştirme** ve canlı arayüz dili değiştirme desteği eklendi.

### Yenilikler
- **Tam Türkçe ve İngilizce Arayüz Desteği (`Strings.tr-TR.xaml`):** Üst sekmeler, ayarlar, katalog, bağlantı/cihaz yönetimi, yazma önizleme, V–I Çalışma Aralığı grafiği (`Aralık İçinde` / `Aralık Dışında`), kayıt konsolu ve güncelleme ekranları tamamen Türkçeleştirildi.
- **Hibrit Teknik Parametre Çevirisi (`LocalizationService`):** Temel elektriksel kavramlar ve alt sekmeler (*Çıkış, Dimleme, Zamanlayıcı Dimleme, Termal Koruma, Çalışma Modu, Cihaz Bilgisi*) Türkçeleştirilirken `DALI`, `DT8`, `D4i`, `CLO`, `NTC`, `OTP`, `PWM`, `0–10V`, `COM`, `NFC`, `GTIN` gibi uluslararası teknik kısaltmalar ve birimler korundu.
- **Canlı Dil Değişimi ve Otomatik Algılama:** İlk açılışta Windows sistem diline göre otomatik dil seçimi yapılır; `Ayarlar -> Genel Tercihler` altındaki `Arayüz Dili` seçicisiyle uygulama yeniden başlatılmadan açılış ekranı dahil tüm arayüz anında geçiş yapar (`en-US` taban sözlüğüyle tam yedekleme korumalı).

## [v0.1.2] - 2026-12-17

Uygulama içi güncellemenin indirme sonrasında sessizce kapanıp dosyaları uygulamadan çıkmasına neden olan PowerShell argüman hatası giderildi.

### Hata Düzeltmeleri ve İyileştirmeler
- **Sondaki Ters Eğik Çizgi (`\`) Argüman Kaçış Hatası Düzeltildi:** `AppContext.BaseDirectory` yolunun sonundaki `\` karakterinin `CreateProcess` / `powershell.exe` komut satırında kapanış tırnağını bozarak `-RelaunchExe` ve `-CleanupDir` parametrelerini yutmasına neden olan hata giderildi. Dizin yolları artık normalize ediliyor ve `ProcessStartInfo.ArgumentList` ile güvenli şekilde aktarılıyor.
- **Güncelleyici Tanı Günlüğü ve Kayıt Defteri Senkronizasyonu:** Güncelleme betiği adımları `%LOCALAPPDATA%\BlackLightProgrammer\last-update.log` dosyasına kaydedilir hale getirildi; dosya kopyalama yeniden deneme sayısı artırıldı (20 × 300 ms) ve Windows Kaldır (`DisplayVersion`) sürümü güncelleme sonrası otomatik güncellenir yapıldı.

## [v0.1.1] - 2026-12-17

Seri programlama hızını artıran Hızlı Yazma modu ve kısayol iyileştirmeleri.

### Yenilikler
- **Hızlı Yazma Modu (`Quick Write`) + Akıllı Güvenlik Kalkanı:** Alt eylem çubuğuna ve `Settings -> General Preferences` altına kalıcı `Quick Write` seçeneği eklendi. Açıkken doğrulama hatası veya donanım model uyuşmazlığı yoksa onay penceresi atlanarak doğrudan sürücü/programlayıcı yazımı yapılır; aralık dışı değer, model uyuşmazlığı veya yazma/readback hatasında güvenlik penceresi otomatik açılır.
- **Anlık Yazım Rozeti ve Kısayollar:** Hızlı yazma sonucunda alt çubukta saat damgalı yeşil/kırmızı durum rozeti gösterilir. `F5` tuşu ile doğrudan `Write Driver` tetiklenebilir; `Shift + Tık` ile her zaman fark önizleme penceresi açılabilir.

## [v0.1.0] - 2026-12-17

İlk birleşik LED sürücü programlama sürümü (`win-x64` arayüz + izole `win-x86` donanım adaptörleri).

### Öne Çıkan Özellikler
- **Çoklu Marka Desteği (İzole x86 Süreç Mimarisi):**
  - **Sosen (`sosen`):** `Programmer3.dll` üzerinden Seri COM, FEIG NFC ve DALI haberleşmesi; `.dbo`, `.db`, `.ssl`, `.mdl` dosya içe/dışa aktarımı; tembel katalog yükleme, favori modeller ve donanım kimliği doğrulama (`CRC-16/CCITT-FALSE`).
  - **Inventronics T4TP (`t4tp`):** `ProgrammingAPI.dll` donanım köprüsü (DALI, FEIG NFC, Seri COM), `.fea` şema eşlemesi, `.osrtup`/`.osrtur` proje içe/dışa aktarımı ve hızlandırılmış OnPrem motoru.
  - **Inventronics Multi Programmer (`multiprog`):** 934 model kataloğu (`ConstantPower`, `DaliConstantPower`, `IntelligentDriver`), Seri COM ve FEIG NFC (`ID CPR30-USB` / `ID CPR30.xx`, `NFM-680S270GG` `4S` günlüklü protokolü dahil) desteği ile `.ini` içe/dışa aktarım.
- **Canlı Görselleştirme ve Güvenlik:**
  - `58/42` oranlı bölünmüş düzenleme panelinde canlı monokrom çalışma penceresi (`Operating Window V–I`) ve Dimming / Timer / CLO grafikleri.
  - `Allow Voltage Editing` koruma kilidi, yazma öncesi `WriteDiffDialog` fark onayı ve otomatik geri okuma (`readback`) doğrulaması.
  - FTDI seri numarası çözümleme ve port yinelenmesini (COM/DMX/FEIG) engelleyen port listesi.
- **Dağıtım ve Güncelleme Altyapısı:**
  - Geçici `Mock` adaptörü ve çevrimdışı `Dry-Run` modu üretim kodundan kaldırıldı.
  - Üç adaptör (`Sosen`, `T4TP`, `MultiProg`) tek paylaşılan `win-x86` çalışma zamanı klasöründe (`adapters\`) birleştirilerek dağıtım boyutu ve dosya sayısı önemli ölçüde azaltıldı.
  - GitHub Releases tabanlı güncelleme kontrolü (`Settings -> Updates & Version`) ve değişmeyen üretici paketlerini tekrar indirmeyen SHA-256 doğrulamalı **delta güncelleme** desteği (`app-update.zip` + `update-manifest.json`) eklendi.
  - BlackLight monokrom tasarımında **çevrimdışı tek-dosya SFX (`Setup.exe`)**, **online (`WebSetup.exe`)** kurulum ve özel **kaldırma (`Uninstall.exe`)** uygulaması eklendi (otomatik TR/EN dil desteği, yönetici izni gerektirmeden `%LOCALAPPDATA%\Programs\BlackLightProgrammer` kurulumu).
