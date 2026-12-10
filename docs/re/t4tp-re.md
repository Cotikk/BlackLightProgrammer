# Inventronics Tuner4TRONIC 4 (T4TP) — Faz 2 İlk REA Keşif Raporu

**Tarih:** 2026-12-10  
**Hedef Dizin (Salt-Okunur):** `T4TP/` (`V4.6.7.331.txt`)  
**Durum:** İlk statik REA keşfi tamamlandı; uygulama koduna (`src/` / `tests/`) dokunulmadı.  

---

## 1. Hedef Paket Özeti & REA Kanıt Kaydı

Inventronics Tuner4TRONIC 4 (`T4TP/`) paketi iki net katmandan oluşuyor:
1. **Çevrimdışı Konfigürasyon & `.osrtup` Üretim Motoru (`T4TP/ISSetupPrerequisites/OnPremise/`):** Sisteme hiçbir kurulum yapılmadan tamamen açık klasör halinde duruyor (`.NET 8` servisleri + gömülü `Python 3.9` Flask dönüştürücü + şifresiz SQLite veritabanı + XML/FEA cihaz tanımları).
2. **Donanım Programlama & Okuma Motoru (`T4TP/T4T Install.exe`):** InstallShield bootstrapper içinde gömülü `Tuner4TRONIC 4.msi` üzerinden `T4T-CMD.exe`, `ProgrammingAPI.dll` ve FEIG/OT Programmer donanım sürücülerini barındırıyor.

### İncelenen Artefaktlar, SHA-256 ve REA Evidence Kimlikleri

| Artefakt | Boyut / Biçim | SHA-256 | REA Evidence ID (`ev_*`) |
| --- | --- | --- | --- |
| `T4TP/ISSetupPrerequisites/OnPremise/t4tapi/t4tapi.dll` | `990,208` B · `.NET 8.0` `AnyCPU` `IL-only` (`v1.19.2.0`) | `ffed66acec141b11fddef094e4985ffb7557017307f10ecd5d51a01434438bfe` | `ev_2f75300f23faed657ec2d121b1a0d95db6d04da8f76d8ff9a27271ec4f7009ac`, `ev_f189da72e50b5768b7a8c597f033132891d9a153cbf16a64986d2d0ab89b2df8`, `ev_082bbc167969c44969b355b5fe9f45a09030fba0c76905b032acbcd25d102d0b`, `ev_55b9a7344612079aaaf065d53dde80400fa3e72617c0d4a7f05e63eb68d15167` |
| `T4TP/ISSetupPrerequisites/OnPremise/ddstoreapi/DDStoreApi.dll` | `60,928` B · `.NET 8.0` `AnyCPU` `IL-only` (`v1.12.0.0`) | `e4513b0bb3e13eeef79491542beb34ee8af24e2463cca3c8b0b2706e24590a96` | `ev_2a6b699fe84fe132733c50828515b8470d1ea6ca02ed57859b819720b20de724`, `ev_570e5639761e758597c969e2683f26a988d3c31c866a6407bfbf087dc8c32711` |
| `T4TP/ISSetupPrerequisites/OnPremise/data/ddstoredatabase.db` | `344,064` B · Şifresiz SQLite 3 (`UTF-8`) | `03d7d9de078a961f3de7eb69dd00fc1d9154d8be56a9ee38abf4fc8f5e71f8db` | `ev_6b3d3b10adf796321abaf83cae527f65aa900e9e66d7baca4b15253f61442045`, `ev_4e2ed2ca0075f3cfc5433cedee6c0948f9f653dd9730fe451ad3124bbf7ebde2` |
| `T4TP/T4T Install.exe` | `193,908,968` B · PE32 (`x86`) InstallShield bootstrapper | `e330e8407542097d0ab17126f9d4a865ded9c88b033ee5e6a5cadb3bd4199a9c` | `ev_5fd8fd5178e25d2c16707cb30ee6ee612590d6400c0e614b891aaa35623ee832` |

### OnPremise Sürüm Dosyaları
- `T4TP/ISSetupPrerequisites/OnPremise/VERSION`:
  - `1.17.0`
  - `T4T API:1.19.2 DDStore DB:1.9.232 DDStore API:1.12.0 DD2Fea API:1.15.11 LED Module Store API:1.7.5`
- `T4TP/ISSetupPrerequisites/OnPremise/data/VERSION`: `1.9.231`

---

## 2. Çevrimdışı Konfigürasyon ve Üretim Dosyası Motoru (`OnPremise`)

Kullanıcı daha önce web portalından mA ayarlayıp `.osrtup` dosyasını indirerek T4T-P içinde açmak zorunda kaldığını belirtmişti. `OnPremise/` klasörü T4T Cloud/Development arka ucunun yerel kopyasını birebir içerdiği için web portalına gerek kalmayacak.

### 2.1 Veritabanı: `data/ddstoredatabase.db`
- **Tablo:** `Ecgs` (`26` sütun: `Id`, `BasicCode`, `Gtin`, `Naed`, `ModelId`, `Description`, `Serial`, `DeviceTypeName`, `HwVersion`, `FwVersion`, `InterfaceType`, `ECGType`, `PicRef`, `LEDSetVersion`, `InfoUrl`, `XmlRef`, `ScopePC`, `ScopeCloud`, `ScopeField`, `DriverType`, `BoxQuantity`, `IsLatestFW`, `Brand`, `AlternateGtin`, `AlternateBc`, `Json`), indeks: `IX_Ecgs_Gtin`.
- **Toplam Kayıt:** **1,275 LED sürücü modeli**
  - **Marka Dağılımı (`Brand`):**
    - `BRAND_OSRAM`: `1,193`
    - `BRAND_ENGBETA`: `32`
    - `BRAND_TCI`: `27`
    - `BRAND_VLSCH`: `21`
    - `BRAND_UNKNOWN`: `1`
    - `BRAND_INTERNAL`: `1`
  - **Arayüz Dağılımı (`InterfaceType`):**
    - `inv`: `538`, `dali`: `250`, `dali;nfc`: `233`, `nfc`: `203`, `dali;inv;nfc`: `24`, `otprog`: `21`, `inv;nfc`: `5`, `bt`: `1`
  - **Sürücü Tipi (`DriverType`):** `o` (`802`), `i` (`472`), boş (`1`)

### 2.2 Cihaz Tanım & Özellik Dosyaları (`data/fea/`, `data/xml/`, `data/devices.xml`)
- `data/fea/`: **1,243** adet önceden dönüştürülmüş `.fea` (`FeatureFile` XML) dosyası. Örnek (`145000.fea`):
  - `<MetaData>`: `GTIN`, `BasicCode`, `DeviceTypeName`, `FW_Major`, `HW_Major`, `Scope`
  - `<OperatingModes>`: Mod adı, açtığı özellikler (`Features="da:1,cur:1,clm:1,..."`) ve switch/memory eşlemeleri
  - `<Switches>`, `<Constants>` (`RatedMinNominalCurrent`, `RatedMaxNominalCurrent`, `MaxPower`, `NfcType`, `LEDSetVersion` vb.), `<Permissions>`
  - `<Features>` → `<Property Name="..." DName="..." Map="..." Api="1" Unit="mA|V|W|kh|%" PermW="...">` ve `<Scale Default="..." Min="..." Max="..." Off="..." Type="xsd:..." />`
- `data/xml/`: **1,275** adet kaynak Device Description (`.xml`) dosyası (`Ecgs.XmlRef` burayı işaret eder).
- `data/devices.xml`: Aile/nesil/GTIN uyumluluk matrisi (`Serial="119"`, `LastChange="2026-01-26"`).

### 2.3 Python Dönüştürücü (`ddf2ffconverter/`)
- İçinde gömülü `Python 3.9` çalışma zamanı (`python.exe`, `python39.dll`, `Lib/`, `DLLs/`) ve açık kaynak Flask servisi (`ddf2ffconverter/application.py`, `converter.py`, `rawconverter.py`, `genericFeatureHandler.py`, `midnight.py`, `converters/common.py`, `converters/mppt.py`) bulunuyor.
- Varsayılan port kurgusu (`application.py`): `localhost:5005` üzerinden `/ddf2ff?option=import|family|raw` çağrılarını alır, gerekirse `http://localhost:5002` üzerindeki `ddstoreapi` ile haberleşir.

### 2.4 `.NET 8` Konfigürasyon API'si (`t4tapi/` & `ddstoreapi/`)
- `t4tapi.dll` (`v1.19.2.0`, `t4tapi.xml` içinde `417` belgelenmiş üye) aşağıdaki tam çevrimdışı yaşam döngüsünü sağlar:
  1. **Sıfırdan Konfigürasyon & `.osrtup` Üretimi:** `ProjectsController.CreateProject` → `DriversController.AddDriverFromXmlRef` / `AddDriverFromModelId` → `GetOperatingModes` / `SetOperatingMode` → `GetFeatures` / `GetProperties` → `UpdateProperties` / `UpdatePropertiesByName` → `VerifyProject` → `GenerateProductionFile` → `DownloadProductionFile`.
  2. **Mevcut `.osrtup` / `.osrtur` Dosyalarını Açma ve Düzenleme:**
     - `ProjectsController.ImportProject(IFormFile, string)` (`.osrtup`, ham okuma veya device registry dosyasını projeye aktarır).
     - `ProjectsController.CopyFromDriver(IFormFile)` (cihazdan okunan ham `.osrtur` dosyasından düzenlenebilir proje + `.osrtup` üretir).
     - `FamilyController` (`GenerateFamilyProdFile`, `CheckFamilyProgramming`).
- `t4tapi` `#US` sabitleri (REA `ev_55b9a734...` / `inspect_analysis_view`): varsayılan iç URL `http://localhost:5006`, yapılandırma anahtarları `VARIANT`, `db_connection_string`, `LuminarieProductionV4.xml`, `ConfigLock not supportet mapping type`.

---

## 3. Donanım Programlama & Okuma Motoru (`T4T Install.exe` + `T4T-CMD`)

### 3.1 `T4T Install.exe` PE Overlay (`ISSetupStream`) Haritası
- PE bölümleri `.reloc` sonunda (`offset = 1,427,456`) biter; geri kalan `192,481,512` baytlık overlay `ISSetupStream` (`num_files = 18`, UTF-16LE akış adları, `flags = 0x6`) biçimindedir.
- Öne çıkan gömülü akışlar:
  - `[ 2]` `off=1432703` (`111,337,442` B): `{04413AE8-...}.dotnet-hosting-8.0.12-win.exe`
  - `[ 5]` `off=112771814` (`1,101,353` B): `{3A32AF5D-...}.setup.exe` (FEIG OBID USB sürücü kurulumu — ayrıca `ISSetupPrerequisites\{3A32AF5D-...}` altında `obidusb.sys`/`obidusb_x64.sys` açık halde duruyor)
  - `[ 8]` `off=113874990` (`4,974,452` B): `vcredist_x86.exe` (VC++ 2010 SP1 x86)
  - `[10]` `off=118850075` (`53,634,557` B): `{41F87B71-...}.windowsdesktop-runtime-8.0.12-win-x86.exe` (**`.NET 8 x86` masaüstü runtime** — `T4T-CMD`/`ProgrammingAPI.dll` hedef mimarisi için güçlü gösterge)
  - `[12]` `off=172485601` (`1,100,853` B): `{7B39C626-...}.setup.exe` (FEIG CPR sürücüsü — ayrıca `ISSetupPrerequisites\{7B39C626-...}` altında `feusbio.sys`/`feusbio_x64.sys` açık halde duruyor)
  - **`[16]` `off=173604712` (`20,290,355` B): `Tuner4TRONIC 4.msi`** (asıl programlama ikililerini taşır)
- **Kurulumsuz Açma Stratejisi:** Bootstrapper binary içinde UTF-16LE `extract_all` desteği doğrulanmıştır; Faz 2'de `T4T Install.exe /extract_all:<temp>` + `msiexec /a "Tuner4TRONIC 4.msi" /qb TARGETDIR=<staging>` ile ana sisteme kurulum yapmadan doğrudan `vendors/t4tp/` altına çıkarılabilir.

### 3.2 `User_Manual_T4T-CMD_4.pdf` & `ProgrammingAPI.dll` Bulguları
Kılavuza (05/2024, `T4T-CMD 4.2.1.0` / `ProgrammingAPI.dll 4.2.1.0`) göre kurulu dizinde şu bileşenler yer alır:
`T4T-CMD.exe`, `T4Tproduction.exe`, `ProgrammingAPI.dll`, `ProgrammingCommon.dll`, `ProgrammingEngines.dll`, `ReadbackEngines.dll`, `ResultsManager.dll`, `Rs232.dll`, `XmlData.dll`, `SimpleCurrent.exe`.

- **Dosya Uzantıları:**
  - `.osrtup`: Armatür üretim / programlama dosyası
  - `.osrtur`: Cihazdan geri okunan ham veri dosyası (`-r [-o dosya.osrtur]`)
- **Programlama Arayüzü (`-PI`) Seçicileri:**
  - `DALI:<DaliMagicName>` (DALI Magic — algılama zaman aşımı: `5 s`)
  - `NFC:<ReaderIdHex>` (FEIG `ISC.PRH101`, `CPR30`, `ISC.MR102`, `ISC.LR1002`, `ECCO Smart HF.BLE` — algılama zaman aşımı: `20 s`)
  - `OSRSER:COM<N>` (OT Programmer COM Box — tek OT Programmer bağlı olsa bile `-PI` **zorunlu**, zaman aşımı: `5 s`)
- **Temel Komutlar ve Bayraklar:**
  - `-interfaces`: Bağlı DALI ve NFC okuyucuları listeler (**OT Programmer'ı listelemez**; COM portları Windows port keşfinden gelmelidir).
  - `-ecginfo`: Bağlı sürücünün GTIN, FW/HW major revizyonu ve seri numarasını okur (yalnızca DALI/NFC; OT desteklemez).
  - `-r -o <path.osrtur>`: Tüm arayüzlerden (`DALI`, `NFC`, `OSRSER`) geri okuma yapar. OT sürücülerinde FW/HW boş döner, GTIN yerine `Model ID` döner.
  - `-PI "<Type>:<Name>" -nocloud -noupdateresults -verbose <path.osrtup>`: Bulut bağlantısı ve `.osrtup` dosya güncellemesi olmadan doğrudan programlar.
  - `-fp:off`: Family programming kapatılır; `.osrtup` içindeki EAN ve FW major birebir eşleşmezse yazmayı reddeder (`BlackLightProgrammer` güvenli yazma politikasıyla uyumlu).
  - `-nopowercheck`: Şebekeye bağlı NFC sürücülerde veri bozulmasını önleyen güç kontrolünü kapatır — **varsayılan olarak KESİNLİKLE KAPALI kalmalıdır**.
  - `-antennapwr <0..5>`, `-pod <sec>`, `-BP <count>` (yalnız `ISC.MR102` / `ISC.LR1002`).

### 3.3 Bilinen `T4T-CMD` / `ProgrammingAPI` Çıkış Kodları

| Kod | Adı | Anlamı |
| --- | --- | --- |
| `0` | `DeviceProgrammedSuccess` | İşlem (programlama / readback / ecginfo) başarılı |
| `-1` | `GeneralApplicationError` | Genel sözdizimi / parametre hatası |
| `4` | `ProgrammingValidationFailed` | Programlama sonrası doğrulama başarısız |
| `101` | `No_Invalid_ParameterPassed` | Üretim dosyası / zorunlu parametre geçersiz |
| `200`–`202` | `ParamFileNotExists_Readable` / `Invalid` / `IsEmpty` | `.osrtup` dosyası bulunamadı, bozuk veya boş |
| `500` | `NoDeviceConnected` | Sürücü bağlı değil, DALI enerjisiz, PROG+/PROG- ters veya NFC menzil dışı |
| `501` | `TooManyDeviceConnected` | Birden fazla sürücü algılandı |
| `502` | `WrongDeviceConnected` | Yanlış model veya farklı FW/HW sürümü bağlı |
| `503` | `WrongDeviceVersionConnected` | (Kullanılmıyor / sürüm uyuşmazlığı rezervi) |
| `700` | `HWProgrammerNotFound_CommunicationError` | Programlayıcı bulunamadı, çoklu PI seçilmedi veya başka yazılım portu tutuyor |
| `701` | `HWProgrammerFWVersionUnsupported` | Programlayıcı FW eski (örn. DALI Magic FW < 2.5) |
| `702` | `DALI_OP_HWProgrammerOverloaded` | DALI çıkışı aşırı yük veya kısa devre |
| `2005` | `DeviceProtected` | Sürücü OEM kodu ile yazma korumalı |
| `3000`–`3001` | `NFCDifferentEcgsInTheBox` / `UnlockPasswordNotMatchingEcgs` | Kutu programlamada farklı modeller veya farklı kilit şifreleri |
| `4000`–`4002` | `NoUpdatesAvailable` / `UpdateAvailable` / `UpdateCheckError` | Güncelleme denetimi sonuçları |

---

## 4. Faz 2 Uygulama Planı Öncesi Açık Kalan Noktalar (Bilinmeyenler)

1. **`Tuner4TRONIC 4.msi` İçeriğinin Çıkarılması & REA Analizi:**
   - Faz 2 başlangıcında `T4T Install.exe /extract_all` + `msiexec /a` ile geçici bir dizine açılıp `ProgrammingAPI.dll` ve `T4T-CMD.exe` üzerinde `inspect_managed_artifact` / `inspect_managed_members` çalıştırılacak.
   - `Adapter.T4TP` içinde doğrudan `ProgrammingAPI.dll` API çağrısı mı yoksa `T4T-CMD.exe` alt süreci sarmalamanın mı daha kararlı (ve `.NET 8 win-x86` mi `win-x64` mü) olduğu burada netleşecek.
2. **`T4TProgrammingAPI.chm` Konuları:**
   - Kılavuz içindeki API referans sayfaları Python/CHM ayrıştırıcı ile çıkarılıp `ProgrammingAPI.dll` metot imzalarıyla eşleştirilecek.
3. **`t4tapi.dll` + `ddf2ffconverter` Çevrimdışı Çalıştırma Yolu:**
   - `t4tapi` servislerini yerel Kestrel loopback olmadan doğrudan `ServiceProvider` / in-process çağırmanın mümkün olup olmadığı ve `DDStoreApi` / `ddf2ffconverter` bağımlılıklarının sadece `data/fea/*.fea` + `.xml` + `ProductionFileGeneratorService` ile sadeleştirilip sadeleştirilemeyeceği doğrulanacak.
4. **Canlı İşyeri Donanımı Doğrulaması:**
   - Gerçek `.osrtup` üretimi + DALI Magic / FEIG NFC / OT Programmer üzerinden `.osrtur` okuma ve doğrulamalı yazma testleri yapılacak.
