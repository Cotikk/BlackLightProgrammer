# Inventronics Multi Programmer — Faz 3 İlk REA Keşif Raporu

**Tarih:** 2026-12-10  
**Hedef Dizin (Salt-Okunur):** `Inventronics-Multi-Programmer-Setup-1-1/` (`Inventronics Multi Programmer Setup.exe`)  
**Durum:** İlk statik REA keşfi tamamlandı; uygulama koduna (`src/` / `tests/`) dokunulmadı.  

---

## 1. Hedef Paket Özeti & REA Kanıt Kaydı (`ev_*` ve SHA-256)

`Inventronics Multi Programmer Setup.exe` paketi **Inno Setup 5.5.7 Unicode** sarmalayıcısı içinde, ortak bir **.NET Framework 4.0 `x86`** (karartılmamış / şifrelenmemiş IL) mimarisini paylaşan 5 sürücü ailesi programlayıcısı içeriyor.

| Artefakt | Boyut / Biçim | SHA-256 | REA Evidence ID (`ev_*`) |
| --- | --- | --- | --- |
| `Inventronics-Multi-Programmer-Setup-1-1/Inventronics Multi Programmer Setup.exe` | `30,563,452` B · Inno Setup `5.5.7 (u)` (`165` `zlb\x1a`/LZMA1 akışı) | `53d8bea9bf0137bfb625980740e14badfcf0324e8889e0fa82413fa67d57def3` | `ev_961bd2586639c3fe00728d6403c4ea032d1b6411232218848d10a380b44ebe2b` |
| `CommonDB.dll` *(Constant Power Drivers alt uygulaması, çıkarılmış)* | `10,752` B · `.NET Framework 4.0` `x86` | `f474e13db46d53d8b0d9f09087e9f43dd4d2a0ce4c14a3d95b6a2ba53ba6b919` | `ev_adf1d58dba6c26b27c56c07bc57c100c6e69b8d8a5f7fbd42a1ced5761c39f51` |
| `CDCRegister.dll` *(Constant Power Drivers, çıkarılmış)* | `87,040` B · `v1.2.4.27` · `.NET Framework 4.0` `x86` `32-bit-required` `IL-only` | `b7d717dbbe15416bb308b4679f1bc65348220e4efd24324778c99c46d508a2ad` | `ev_9dd0f54647d074642c356eeb71f441ccdf98778fbfba033b9e2a465ad35d30b3`, `ev_007377e75c99b413abf235ac21849cbddf49c5c56d6d0b002a0ad0c575a234d4` |
| `Communication.dll` *(Constant Power Drivers, çıkarılmış)* | `45,568` B · `v1.2.8.33` · `.NET Framework 4.0` `x86` | `af439b038e32838cb20ce6ad45af38b1ca5f4d02f22c73f350af6d6a70233d1f` | `ev_a26bbd5616e87bc864685e22590b1a31834703c04814f9b994a6849b8e6c6bc0`, `ev_8df51aedfbe2621c083a0f01eccf3935add29818bffcadd35732b52628ac595c` |
| `Communication.dll` *(DALI Constant power drivers, çıkarılmış)* | `61,952` B · `v1.2.8.21` · `.NET Framework 4.0` `x86` (`metadata.status = complete`) | `789bcdc77102b7799c20985606c10c9132140e0be39b52ed58375d4301a21e7e` | `ev_3b7dd83802df6286517da154e385353630a857a94835aaa19eb112fef214bcf6`, `ev_d459da10454d1b2202555f9c00ae39ecb55065fa1b7c613c985bd27be79b22c6` |

> **Not:** `pe_011_Communication.dll` (Constant Power Drivers kopyası) Inno Setup x86 `E8`/`E9` BCJ çağrı-adresi filtresi henüz terslenmeden ham akıştan çıkarıldığı için REA metadata coverage `partial` (`invalid-heap-index` / `invalid-row` `#Blob`) raporlamıştır; DALI kopyası (`pe_049_Communication.dll`) `metadata.status = complete` ile çözümlenmiştir. Faz 3'te tam Inno Setup BCJ ters dönüşümlü çıkarıcı kullanılacaktır.

---

## 2. Paket Yapısı & Kurulumsuz Çıkarma (Inno Setup 5.5.7 Unicode)

- **Kurulum Başlıkları:** `Inno Setup Setup Data (5.5.7) (u)` imzası `offset = 30,146,763` konumunda yer alır:
  - `Header0`: `31,217` B sıkıştırılmış → `136,289` B açık (`195` hedef dosya/dizin girdisi)
  - `Header1`: `4,387` B sıkıştırılmış → `12,210` B açık (`TSetupFileLocationEntry` konum & dosya eşleme tablosu)
- **Veri Akışları:** `165` adet `zlb\x1a` işaretli ham **LZMA1** (`props = 0x5D`, `dict_size = 8 MiB`) sıkıştırılmış parça.
- **Faz 3 Staging Gereksinimi:** Inno Setup çalıştırılabilir dosyalara x86 `E8`/`E9` BCJ filtresi uyguladığı için `scripts/stage-multiprog-vendor.ps1` (veya yardımcı `innoextract` / tam Python Inno 5.5.7 ayrıştırıcısı) `Header1` konum tablosu + BCJ ters dönüşümü + SHA-1 doğrulamasıyla dosyaları byte-birebir `vendors/multiprog/` dizinine çıkarmalıdır.

---

## 3. 5 Alt-Programlayıcı Ailesi ve Ortak Mimari

Ana başlatıcı `Inventronics Multi Programmer.exe` (`.NET Framework 4.0`, `x86`), 5 ürün ailesi alt klasörünü yönetir:

1. **`ProductName\Constant Power Drivers\`**
   - `CDCMain.exe` / `CDC.exe`, `CDCConfig.db`, `CDCRegister.dll`, `Communication.dll` (`v1.2.8.33`), `CommonDB.dll`, `CommonTimerFun.dll`, `FTD2XX_NET.dll`, `OBIDISC4NET.dll` (+ FEIG yerli DLL'leri `fecom.dll`, `feusb.dll`, `feisc.dll`, `fefu.dll`, `fetcl.dll`, `fetcp.dll`).
2. **`ProductName\DALI Constant power drivers\`**
   - `DALI ProgrammerMain.exe` / `DALI Programmer.exe`, `CDCAxNzConfig.db`, `CDCRegister.dll`, `Communication.DLL` (`v1.2.8.21`), `CommonDB.dll`, `CommonTimerFun.dll`, `FTD2XX_NET.dll`, `OBIDISC4NET.dll` *(not: bu pakette `tr/` Türkçe kaynak klasörü de bulunuyor)*.
3. **`ProductName\Intelligent Driver\`**
   - `IntelligentProgrammer.exe`, `NxMConfig.db`, `CDCRegister.dll`, `Communication.dll`, `CommonDB.dll`, `CommonTimerFun.dll`, `FTD2XX_NET.dll`, `OBIDISC4NET.dll`.
4. **`ProductName\SDD-AAPNx\`**
   - `SDDAAPNMain.exe` / `SDDAAPN.exe`, `SDDAAPN.db`, `CommonDB.dll`, `Communication.dll`.
5. **`ProductName\TDD-ANPNx\`**
   - `TDDANPNMain.exe` / `TDD-ANPN.exe`, `TDDANPN.db`, `CommonDB.dll`, `Communication.dll`, `CommonTimerFun.dll`.

### Ortak Teknik Özellikler
- **Çalışma Zamanı:** Tüm `.exe.config` dosyaları `<supportedRuntime version="v4.0"/>` ve `useLegacyV2RuntimeActivationPolicy="true"` belirtir; çıkarılan tüm ikililer **`x86` (`0x014c`)** ve **karartılmamış (unobfuscated) C# IL** yapısındadır.
- **Satıcı Ayar Dosyası Formatı:** `CDCMain.exe`, `DALI ProgrammerMain.exe` ve `IntelligentProgrammer.exe` içindeki dosya diyalogu filtreleri **`*.ini`** (`(*.ini)|*.ini`) formatını kullanır.

---

## 4. Veritabanı & Donanım İletişim Yüzeyi

### 4.1 `CommonDB.dll` (REA `ev_adf1d58d...`)
- `CommonDB.SQLiteDBHelper` ve `CommonDB.CommonDBDao` sınıfları `System.Data.SQLite.dll` üzerinden şifreli SQLite veritabanlarını (`CDCConfig.db`, `CDCAxNzConfig.db`, `NxMConfig.db`, `SDDAAPN.db`, `TDDANPN.db`) açar.
- Gözlemlenen bağlantı dizesi biçimi `Data Source=...;Password=...` şeklindedir. Faz 3 adaptörü veritabanlarını üreticinin kendi `CommonDB.dll` / `System.Data.SQLite.dll` katmanı üzerinden standart yoldan okuyacaktır.

### 4.2 `Communication.dll` (REA `ev_3b7dd838...` — DALI Constant Power, `20` tip, `297` metot)
- **`communication.Comport` (`35` metot):** Seri/FTDI port açma ve kapama (`Open_port`, `Close_port`, `Setcom`), çerçeveleme (`Send`, `Receive`, `GetCS`, `EndFarme`, `EndCommandFarme`, `EndOffLineFarme` [çevrimdışı programlayıcı belleği]), `WritetoDriver`, `ReadfromDriver`.
- **`Communication.TranInterfaceWrapper` (`32` metot):** Birleşik taşıma sarmalayıcısı:
  - **FTDI / COM:** `GetFIDIDeviceList`, `OpenSerialNumber`, `GetCOMPortName`, `Setcom`, `ClosePort`.
  - **FEIG NFC (`OBIDISC4NET.dll`):** `FEIG_Scan`, `FrontConnect`, `FrontDisConnect`, `SetFEIGReaderSpecificCfg`, `GetSystemInformation`, `PresentPassword`, `WritePassword`, `ProgrammTransmit`, `ReadfromTransmit`.
  - **DMX512:** `DMX512_SendDimCmd`.
- **`Communication.DALIOptInterface` (`5` metot):** `ReadDriverInfo`, `WriteDriverInfo`, `EEPByteReadUserID`, `WriteMulCHESZbyte`, `ReadMULChESZByte`.
- **`Communication.NfcFEIGWrapper` (`3` metot):** `OBIDISC4NET.dll` ile FEIG NFC okuyucu yönetimi (Sosen ve T4TP ile aynı FEIG USB ailesi).
- **`Communication.ClassFuncationCom` (`17` metot):** Checksum ve durum yardımcıları (`GetCS`, `GetCSNFC`, `BackDataCheck`, `GetWriteErrStr`, `GetErrStr`).

---

## 5. Faz 3 Mimari Yönü ve Kalan Açık Noktalar

### Mimari Seçenekler (Faz 3 Başında Netleştirilecek)
1. **`.NET Framework 4.x win-x86` İzole Adaptör Süreci (`Adapter.MultiProg`):** Windows 10/11 üzerinde zaten kurulu olan `.NET Framework 4.8` üzerinde (veya `.NET 8 win-x86` uyumluluğu doğrulanırsa onunla) doğrudan `Communication.dll` + `CommonDB.dll` + `CDCRegister.dll` çağrılır; `BlackLightProgrammer.App` ile standart `BLP-RPC:` stdio JSON-RPC 2.0 üzerinden haberleşir.
2. **Saf C# Protokol Geçişi (İsteğe Bağlı İleri Adım):** `Communication.dll` ve `CDCRegister.dll` karartılmamış (unobfuscated) olduğu için canlı COM/NFC/DALI yakalamaları doğrulandıktan sonra tamamen `.NET 8` saf C# protokolüne geçiş için en elverişli adaydır.

### Faz 3 Başlangıcında Yapılacak Kısa Doğrulamalar
1. Inno Setup 5.5.7 `Header1` konum tablosu + BCJ ters dönüşümü + SHA-1 doğrulaması ile 5 alt-uygulamanın eksiksiz staging çıkarımı (`scripts/stage-multiprog-vendor.ps1`).
2. 5 `.db` dosyasının (`CDCConfig.db`, `CDCAxNzConfig.db`, `NxMConfig.db`, `SDDAAPN.db`, `TDDANPN.db`) model ve tablo sayılarının `CommonDB.dll` üzerinden dökümü.
3. `*.ini` ayar dosyası şemasının `CDCMain.exe` / `DALI ProgrammerMain.exe` üzerinden haritalanması ve işyeri donanımıyla canlı test.
