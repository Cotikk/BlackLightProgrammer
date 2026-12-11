# Inventronics Tuner4TRONIC 4 (T4TP) — Faz 2 İlk REA Keşif Raporu

**Tarih:** 2026-12-10  
**Hedef Dizin (Salt-Okunur):** `T4TP/` (`V4.6.7.331.txt`)  
**Durum:** Derin REA keşfi tamamlandı (`OnPremise` + `Tuner4TRONIC 4.msi` + `ProgrammingAPI.dll` + `T4TProgrammingAPI.chm` + `onprem-runner.dll`); uygulama koduna (`src/` / `tests/`) dokunulmadı.  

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
| `Tuner4TRONIC 4.msi` *(Stream `#16` içinden çıkarıldı)* | `23,606,272` B · MSI / OLE2 (`d0cf11e0a1b11ae1`) | — *(geçici scratch açımı)* | — |
| `ProgrammingAPI.dll` *(MSI içinden)* | `46,592` B · `.NET Standard 2.0` `x86` `32-bit-required` `IL-only` (`v4.6.7.331`) | `d083d86dc75256300a5f823fabc8a2864ec4077872a2a81d8582bee63f0a1e1c` | `ev_e84eb31a0f8de3af072388541035632e7d2bb572ca893491a9641824dad36b6f`, `ev_b7b3654ed2faaf3e05eb99c1786bf3b2f16c9967943c5b0283686cb98068aee2`, `ev_f77962e2a0f1f4cada2752ec20a682c5cb34e1d055316b420d791ca9232f9a54`, `ev_69811b8c02bcc5542a56d2589e1656795b5bbfeddd37c05f434e50eb9f267816` |
| `T4T-cmd.dll` *(MSI içinden)* | `406,016` B · `.NET 8.0` `x86` `32-bit-required` `IL-only` (`v4.6.7.331`) | `b5326fc5e3c9fc5cba96862204256edfddf3878b44a2e9bc5aec00c0ec5dd582` | `ev_4e84bf5b1be15060dec5355344148c800f458b737b934b3809f8b8d2682cebda`, `ev_791088d1425395c8d9264e43de390707203182b5958256079ecc2633f6d7e31b` |
| `onprem-runner.dll` *(MSI içinden)* | `9,728` B · Managed PE/CLI (`onprem_runner.ServiceRunner`) | — *(MSI staging içinden REA tarandı)* | `ev_c9ccbb82ac5fbe00b448ee9119b17f815186e2011c9a2f865f66cab573c741d8` |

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

### 2.5 `onprem-runner.dll` Resmi Yerel Başlatma Komutları (`onprem=True`)
`Tuner4TRONIC 4.msi` içindeki `onprem-runner.dll` (REA `ev_c9ccbb82...`) incelendiğinde, yerel arka uç servislerinin harici IIS veya veritabanı olmadan doğrudan şu argümanlarla ayağa kaldırıldığı doğrulandı:

| Servis / İkili | Başlatma Argümanı & Port |
| --- | --- |
| `t4tapi\t4tapi.dll` | `--server.urls=http://localhost:5001/ onprem=True` |
| `ddstoreapi\DDStoreApi.dll` | `--server.urls=http://localhost:5002/ onprem=True` |
| `ledmodulestoreapi\LedModuleStoreApi.dll` | `--urls=http://localhost:5003/ onprem=True` |
| `ddf2ffconverter\python.exe` | `ddf2ffconverter\ddf2ffconverter\application.py localhost 5005` |
| `t4ttranslation\T4TTranslationService.dll` | `--urls=http://localhost:5006/ onprem=True` |
| `t4tfe\t4tfe-local.exe` | *(T4T'nin yerel web ön yüzü — `BlackLightProgrammer.App` kendi WPF arayüzünü kullandığı için başlatılması gerekmiyor)* |

- `Startup.ConfigureServices` & `ProductionFileGeneratorService..ctor` (14 DI bağımlılığı; REA `ev_55b9a734...`, `ev_43df5c4d...`) bulgusu: `onprem=True` parametresi servisleri EF Core `InMemory` + yerel `ddstoredatabase.db` SQLite moduna geçirir; ayrıca harici SQL/PostgreSQL sunucusu gerektirmez.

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
- **Kurulumsuz Açma Stratejisi (UAC / Yönetici Yetkisi Olmadan Doğrulandı):**
  - Bootstrapper (`T4T Install.exe /extract_all`) UAC manifesti gerektirdiği için doğrudan başlatılamaz.
  - Bunun yerine `ISSetupStream` akışı doğrudan Python/C# ile çözülüp açılabilir (**doğrulanmış şifre çözme formülü**):
    - `SEED = [0xEC, 0xCA, 0x79, 0xF8]`
    - `k[i] = filename_ascii[i] ^ SEED[i % 4]`
    - Her bayt için `(((b >> 4) | (b << 4)) & 0xFF) ^ k[i % len(k)]`, ardından `zlib.decompress` → `Tuner4TRONIC 4.msi` (`23,606,272` B, `d0cf11e0a1b11ae1`).
  - Ardından `msiexec /a "Tuner4TRONIC 4.msi" /qn TARGETDIR="<staging>"` komutu **`ExitCode = 0`** ile Windows'a hiçbir kurulum veya kayıt defteri değişikliği yapmadan tüm dosyaları `vendors/t4tp/` altına çıkarır.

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

### 3.4 `Tuner4TRONIC 4.msi` İçeriği & `ProgrammingAPI.dll` Yüzeyi
- **Tüm donanım ikilileri `x86` (`0x014c`) mimarisindedir:** `T4T-CMD.exe`, `T4Tproduction.exe`, `ProgrammingAPI.dll`, `DaliHw.dll`, `NfcHw.dll`, `OTProgrammerHw.dll`, `OneToTenHWS.dll`, `ProgrammingEngines.dll`, `ReadbackEngines.dll`, `fedm.dll` (+ `fedm-funit.dll`, `fedm-service.dll`), `feusb.dll`, `fecom.dll`, `feble.dll`, `HidSharp.dll` (DALI Magic USB HID).
- **`.NET 8.0` x86 Runtime Hedefi:** `T4T-cmd.runtimeconfig.json` `net8.0` + `Microsoft.WindowsDesktop.App 8.0.0` kullanır.
- **`ProgrammingAPI.dll` Doğrudan In-Process API Yüzeyi (`v4.6.7.331`, `.NET Standard 2.0`, `94` metot, `5` event + `T4TProgrammingAPI.chm` `127` TOC başlığı):**
  - Ana metotlar: `LoadProductionFile`, `GetInterfaceList`, `GetInterfaceBasedOnDeviceId`, `ReadDriverInfo`, `QueryDeviceInfo`, `Program` / `ProgramAsync` / `ProgramBlocking`, `EcgReadback` / `EcgReadbackAsync` / `EcgReadbackBlocking`, `Abort`, `SetCloudEnable(false)`, `ConfigureFamilyProgramming`, `GenerateDaliCommandStreamAsCSV`.
  - Eventler / veri modelleri: `ParameterStatusEventArgs`, `DeviceInfoReceivedEventArgs`, `DriverInfo`, `ECGInfo`, `LuminaireConfigurationInfo`, `ApplicationConstants.ReturnCode` & `ProgInterfaceType`.
- **Faz 2 Mimari Karar Önerisi (`BlackLightProgrammer.Adapter.T4TP`):**
  - **`net8.0`, `win-x86` self-contained izole çocuk süreç** (`Adapter.Sosen` ile aynı JSON-RPC 2.0 mimarisi):
    - **Donanım katmanı:** Doğrudan `ProgrammingAPI.dll` in-process çağrısı (canlı yüzde ilerleme eventleri, `Abort()`, `SetCloudEnable(false)`, `T4T-CMD` çıkış kodu uyumluluğu).
    - **Çevrimdışı dosya üretme/düzenleme katmanı:** `vendors/t4tp/onprem/` altında `ddstoredatabase.db` + `data/fea/*.fea` üzerinden anlık katalog/şema yükleme; `.osrtup` üretimi ve `.osrtup` / `.osrtur` içe aktarma için `t4tapi` (`onprem=True`) + `ddstoreapi` + (raw readback için) `ddf2ffconverter`.

---

## 4. Faz 2 Uygulama Planı Öncesi Durum Özeti

**Tamamlanan / Kesinleşen Maddeler:**
- `Tuner4TRONIC 4.msi` UAC/kurulumsuz çıkarım formülü ve `msiexec /a` adımı doğrulandı.
- Tüm donanım DLL'lerinin `win-x86` (`.NET 8`) olduğu, `ProgrammingAPI.dll` ve `T4TProgrammingAPI.chm` yüzeyi doğrulandı.
- `onprem-runner.dll` üzerinden yerel sıfır-veritabanı servis portları/argümanları (`onprem=True`) doğrulandı.

**2026-12-11 Canlı Doğrulama (gerçek `vendors/samples/t4tp/600mA.osrtup`, `AM52320` / `IT 0-10 150/100-277/1A05 P67 E`, `InterfaceType=inv`):**
- 3 yerel servis birlikte gerekli: `DDStoreApi` (`5002`, ~63 MB), `t4tapi` (`5001`, ~65 MB), `ddf2ffconverter` (`127.0.0.1 5005`, ~20 MB). `ddf2ffconverter` yoksa import `500` (`localhost:5005` reddedildi) döner.
- Doğrulanan REST rotaları (`t4tapi`, taban `/t4t/api/v1`):
  - `POST /projects?name=X` → proje id · `POST /projects/import?projectName=X` (multipart `file`) → proje id
  - `GET /drivers?projectId=P` → `[{driverId, gtin, basicCode, ...}]`
  - `POST /drivers/xmlref?projectId=P&xmlRef=am52320.xml` → driverId (sıfırdan proje)
  - `GET /drivers/{D}/properties?projectId=P` → 53 özellik (`{id, value, valueMeta{default,min,max,off}, info{name,displayName,unit}}`)
  - `GET /drivers/{D}/opmodes?projectId=P`, `GET /drivers/{D}/opmodes/selected?projectId=P`
  - `PATCH /drivers/{D}/namedproperties?projectId=P` body `[{"name":"cur.0","value":"650"}]` → `isValid:true`
  - `GET /projects/{P}/generate` → downloadId · `GET /projects/{P}/productionfile?downloadId=N` → yeni `.osrtup` (ZIP)
- Sonuç: `600 mA` → `650 mA` düzenlenip yeni `.osrtup` üretildi; `report.rpt` içinde `Current Value="650"` doğrulandı.
- `ProgrammingAPI.Helper.InterfaceType`: `None=0, DALI=1, OSRSER=2, NFC=4, NFC_Com=5, NFC_Ip/NFC_Bt=6, PRG_MUL2_Dali=7, PRG_MUL2_1to10=8, PRG_MUL2_1to10_Offline=9`. İş yerindeki 2× FTDI (`COM5`, `COM7`) muhtemelen PRG-MUL2 / OT Programmer.
- Ana çağrılar: `LoadProductionFile(string, InterfaceType, string)`, `ProgramAsync(int,int,bool,bool)`, `EcgReadbackAsync(InterfaceType,string)`, `ReadDriverInfo(ref DriverInfo, InterfaceType, string)`, `SetCloudEnable(bool)`, `SetUpdateResultsEnable(bool)`, `ConfigureFamilyProgramming(bool)`, `Abort()`.

**Sıradaki adım:** Bu bulgularla `docs/superpowers/plans/2026-12-11-phase2-t4tp.md` Türkçe uygulama planını yazmak (henüz yazılmadı).

**Faz 2 Başlangıcına Kalan 2 Kısa Teknik Adım:**
1. **`t4tapi` Başlatma Modeli Seçimi & Benchmark:** `t4tapi` katmanının `TestServer`/in-process DI ile mi yoksa dinamik loopback portlu `onprem=True` süreçleriyle mi eski HP PC'de daha düşük RAM ve hızlı açılış sağladığının ölçülmesi.
2. **Canlı İşyeri Donanımı Doğrulaması:** Gerçek `.osrtup` üretimi + DALI Magic / FEIG NFC / OT Programmer üzerinden `.osrtur` okuma ve doğrulamalı yazma testlerinin yapılması.
