<div align="center">
  <img src="src/BlackLightProgrammer.App/Assets/app-wordmark.png" alt="BlackLight Logo" width="280" />
  <h1>BlackLightProgrammer</h1>
  <p><strong>Windows için Çok Markalı Birleşik LED Sürücü Programlayıcı</strong></p>

  <p>
    <img src="https://img.shields.io/badge/.NET-8.0-512BD4?style=flat-square&logo=dotnet&logoColor=white" alt=".NET 8.0" />
    <img src="https://img.shields.io/badge/UI-WPF%20(win--x64)-18181B?style=flat-square" alt="WPF win-x64" />
    <img src="https://img.shields.io/badge/Adapters-x86%20Out--of--Process%20JSON--RPC-27272A?style=flat-square" alt="x86 Out-of-Process JSON-RPC" />
    <img src="https://img.shields.io/badge/Platform-Windows%2010%2F11%20x64-0078D6?style=flat-square&logo=windows&logoColor=white" alt="Windows 10/11 x64" />
    <img src="https://img.shields.io/badge/Donanım-Sosen%20Hazır-16A34A?style=flat-square" alt="Sosen Hazır" />
  </p>
</div>

**BlackLightProgrammer**, farklı LED sürücü üreticilerinin ayrı programlama yazılımlarını (`Sosen Programmer V2`, `Inventronics T4TP`, `Inventronics Multi Programmer`) tek bir taşınabilir 64-bit Windows masaüstü uygulamasında birleştirir. COM, NFC ve DALI bağlantıları tek bir sade monokrom arayüzden yönetilir; yazma öncesi fark doğrulama (`WriteDiffDialog`), canlı V–I Çalışma Penceresi grafiği ve tek cihaz port kilidiyle güvenli programlama sağlar.

---

<p align="center">
  <img src="docs/screenshots/output-operating-window.png" alt="BlackLightProgrammer — Output Çalışma Penceresi ve Bölünmüş Düzen" width="100%" />
</p>

## Ekran Görüntüleri

<table>
  <tr>
    <td width="50%" valign="top">
      <img src="docs/screenshots/dimming-curve-preview.png" alt="Canlı Monokrom Dimming Eğrisi Önizlemesi" width="100%" />
      <p align="center"><strong>Canlı Eğri Önizlemesi ve Ayarlanabilir 58/42 Bölünmüş Düzen</strong><br/><em>Dimming, Timer Dimming ve CLO grafikleri sağ panelde sabit kalır; soldaki parametreler değiştikçe anlık güncellenir.</em></p>
    </td>
    <td width="50%" valign="top">
      <img src="docs/screenshots/programming-empty.png" alt="Hızlı Açılış ve Boş Durum Karşılama Ekranı" width="100%" />
      <p align="center"><strong>Hızlı Açılış ve Otomatik Algılamalı Canlı Okuma</strong><br/><em>Açılışta 1.000+ model yüklenmeden doğrudan donanımdan okuma yapılabilir; Model Kataloğu yalnızca istendiğinde yüklenir.</em></p>
    </td>
  </tr>
</table>

---

## Öne Çıkan Özellikler

- **Tak-ve-Oku İş Akışı (`Auto-Detect`):** Bağlı donanımda model seçimi yapmadan `Read Driver` veya `Read Programmer` çalıştırıldığında bağlı LED sürücünün modeli otomatik algılanır ve tüm parametre şeması yüklenir.
- **Tembel `Model Catalog` ve `★` Favoriler:** 1.023+ Sosen model kataloğu yalnızca **Model Catalog** sekmesi açıldığında yüklenir; böylece eski 64-bit iş bilgisayarlarında açılış hızlı kalır ve favori modeller yerelde saklanır.
- **Canlı Monokrom Grafikler (`58/42` Bölünmüş Panel):**
  - **Çalışma Penceresi (`Operating Window V–I`):** Pencere boyutuna göre otomatik orantılanır; $I_{\min}..I_{\max}$, $V_{\min}..V_{\max}$, sabit güç eğrisi ($V = P_{\text{rated}} / I$), aktif kılavuz eksen etiketleri, halo nokta işaretçisi ve `Pencere İçinde` / `Pencere Dışında` (`In Window` / `Out of Range`) durumunu gösterir.
  - **Dimming / Timer Dimming / CLO Eğrileri:** Sağ panelde kompakt nokta tablosuyla sabit durur; grafiği olmayan sekmeler (`Thermal Protection`, `SSA & ELA`, `DALI`, `Device Info`) otomatik olarak tam genişlikte tek sütun açılır.
- **Donanım Güvenlik Kontrolleri:**
  - **Voltaj Düzenleme Kilidi (`Allow Voltage Editing`):** Onay kutusu işaretlenmediği sürece `Output Voltage` alanı ve slider'ı kilitli kalır.
  - **Yazma Öncesi Fark Penceresi (`WriteDiffDialog`) & Geri Okuma Doğrulaması:** Donanıma yazmadan önce değişen her parametreyi (`Önce → Sonra`) gösterir ve desteklenen cihazlarda yazma sonrası geri okuma doğrulaması yapar.
  - **Tek Cihaz Port Kilidi (`TransportLeaseManager`):** Aynı porta birden fazla adaptörün eşzamanlı erişmesini engeller.
  - **Pasif COM / FTDI Tespiti ve El Sıkışma Doğrulaması:** Bilinmeyen portları körü körüne yoklamadan FTDI seri numaralarını (`[SN: ...]`) ayrıştırır ve Sosen CRC-16/CCITT-FALSE kimlik doğrulama paketini (`FE 01 FF 00`) kontrol eder.

---

## Marka ve İletişim Desteği

| Marka / Adaptör | Mimari | İletişim Kanalları | Üretici Dosyaları | Durum |
| :--- | :--- | :--- | :--- | :--- |
| **Sosen** (`sosen`) | `win-x86` paylaşılan çalışma zamanı (`Programmer3.dll`) | COM (`SerialCom`), FEIG NFC (`FeigNfc`), DALI (`DaliBus`) | `.dbo`, `.db`, `.ssl`, `.mdl` | **Uygulandı** *(donanım ile doğrulandı)* |
| **Inventronics T4TP** (`t4tp`) | `win-x86` paylaşılan çalışma zamanı (`ProgrammingAPI.dll`) | COM / DALI / FEIG NFC | `.osrtup`, `.osrtur` | **Uygulandı** *(donanım ile doğrulandı)* |
| **Inventronics Multi Programmer** (`multiprog`) | `win-x86` paylaşılan çalışma zamanı | COM (`SerialCom`), FEIG NFC (`FeigNfc`) | `.ini` | **Uygulandı** *(donanım ile doğrulandı)* |

---

## Mimari

Üreticilerin `Programmer3.dll` gibi yerel SDK'ları **32-bit (`x86`)** olduğu için **64-bit (`win-x64`)** WPF uygulamasına doğrudan yüklenemez. Bu nedenle her marka adaptörü kendi ayrı sürecinde izole edilir ve `stdin`/`stdout` üzerinden satır tabanlı **JSON-RPC** protokolüyle haberleşir:

```mermaid
flowchart LR
    UI["BlackLightProgrammer.App<br/>(WPF · win-x64)"] --> Host["AdapterProcessHost<br/>(stdio JSON-RPC)"]
    UI --> Core["BlackLightProgrammer.Core<br/>WriteSafetyCoordinator · TransportLeaseManager<br/>WindowsPortDiscoveryService"]

    Host -->|stdio JSON-RPC| Sosen["Adapter.Sosen (win-x86)<br/>SosenNativeBridge · Callback1 · CRC-16"]
    Host -->|stdio JSON-RPC| T4TP["Adapter.T4TP (win-x86)<br/>ProgrammingAPI · OnPrem · FEIG/DALI"]
    Host -->|stdio JSON-RPC| MultiProg["Adapter.MultiProg (win-x86)<br/>PRG-MUL2 Serial/DALI-2 · FEIG NFC"]

    Sosen -->|P/Invoke __stdcall| DLL["Programmer3.dll (x86)<br/>DBase · feusb.dll · COM/FTDI"]
```

---

## Sıfırdan Derleme ve Çalıştırma (Windows)

### Gereksinimler

- **İşletim Sistemi:** Windows 10 veya Windows 11 (64-bit)
- **.NET 8.0 SDK (x64)** — çözümü ve `win-x64` WPF uygulamasını derlemek için zorunludur.
- **.NET 8.0 Desktop / Base Runtime (x86)** — yalnızca kaynak koddan `BlackLightProgrammer.Adapter.Sosen` sürecini veya Sosen yerel testlerini çalıştırırken gerekir (`DOTNET_ROOT_X86`). *`dist\BlackLightProgrammer\` taşınabilir çıktısını kullanan son kullanıcı bilgisayarlarında hiçbir .NET kurulumu gerekmez.*

> **Kullanıcı dizinindeki .NET kurulumları için not:** `.NET 8` SDK ve x86 çalışma zamanı `%LOCALAPPDATA%\Microsoft\dotnet` altına kuruluysa PowerShell oturumunda şu ortam değişkenlerini ekleyin:
> ```powershell
> $env:PATH = "$env:LOCALAPPDATA\Microsoft\dotnet;$env:PATH"
> $env:DOTNET_ROOT_X86 = "$env:LOCALAPPDATA\Microsoft\dotnet-x86"
> ```

---

### 1. Klonlama ve Derleme *(Üretici Dosyaları Olmadan Çalışır)*

Tüm projeler (`Core`, `App`, `Adapter.Sosen`, `Adapter.T4TP`, `Adapter.MultiProg` ve test projeleri) GitHub'dan temiz klonlandıktan hemen sonra doğrudan derlenir:

```powershell
git clone https://github.com/Cotikk/BlackLightProgrammer.git
cd BlackLightProgrammer

dotnet build BlackLightProgrammer.sln
```

---

### 2. Testleri Çalıştırma

- **Core birim ve güvenlik testleri (üretici DLL gerektirmez):**

  ```powershell
  dotnet test tests\BlackLightProgrammer.Core.Tests\BlackLightProgrammer.Core.Tests.csproj --no-build
  ```

- **Tam test paketi (x86 Sosen yerel testleri dahil — hazırlanmış Sosen runtime gerektirir):**

  VSTest'in `Programmer3.dll` üzerinde paralel süreç çakışması yaşamaması için testleri `-m:1` ile sıralı çalıştırın:

  ```powershell
  dotnet test BlackLightProgrammer.sln --no-build -m:1
  ```

---

### 3. Yerelde Çalıştırma

```powershell
dotnet run --project src\BlackLightProgrammer.App\BlackLightProgrammer.App.csproj
```

---

### 4. Üretici Çalışma Zamanlarını Hazırlama ve Taşınabilir Paket Oluşturma

Üçüncü taraf üretici yazılımları (`SosenProgrammerV2_V02.261104/`, `T4TP/`, `Inventronics-Multi-Programmer-Setup-1-1/`) [`.gitignore`](.gitignore) ile hariç tutulmuştur ve bu depoda dağıtılmaz.

Orijinal üretici kurulumlarını depo kök dizinine yerleştirdikten sonra:

1. **Yerel hata ayıklama/test için üretici çalışma dosyalarını kopyalayın** (`stage-sosen-vendor.ps1`, `stage-t4tp-vendor.ps1`, `stage-multiprog-vendor.ps1` betikleri gerekli dosyaları `vendors\` altına aktarır):

   ```powershell
   powershell -ExecutionPolicy Bypass -File scripts\stage-sosen-vendor.ps1
   powershell -ExecutionPolicy Bypass -File scripts\stage-t4tp-vendor.ps1
   powershell -ExecutionPolicy Bypass -File scripts\stage-multiprog-vendor.ps1
   ```

2. **Bağımsız taşınabilir (self-contained) paket üretin** (`win-x64` App + `win-x86` `sosen` / `t4tp` / `multiprog` adaptörleri + üretici çalışma zamanları):

   ```powershell
   powershell -ExecutionPolicy Bypass -File scripts\publish-standalone.ps1
   ```

   Hazır paket **`dist\BlackLightProgrammer\`** (`BlackLightProgrammer.App.exe` + paylaşılan `adapters\` x86 çalışma zamanı + `update-manifest.json`) içine oluşturulur ve herhangi bir 64-bit Windows bilgisayara USB ile doğrudan kopyalanıp ek kurulum gerektirmeden çalıştırılabilir.

---

### 5. Sürümleme, Delta Güncelleme ve GitHub Release Paketleme (`v0.1.0`)

- Sürüm numarası tek merkezden [`Directory.Build.props`](Directory.Build.props) üzerinden yönetilir ve sürüm notları [`CHANGELOG.md`](CHANGELOG.md) içinde tutulur.
- Sürüm paketlerini (`-Setup.exe` çevrimdışı kurulum, `-WebSetup.exe` online kurulum, `-app-update.zip`, `-win-x64-full.zip`, `update-manifest.json`, `release-notes.md`) oluşturmak için:

  ```powershell
  powershell -ExecutionPolicy Bypass -File scripts\release.ps1
  ```

  - **Çevrimdışı Kurulum (`BlackLightProgrammer-v<sürüm>-Setup.exe`):** Özel BlackLight monokrom kurulum arayüzüyle tek dosyada tüm uygulama ve üretici dosyalarını internet bağlantısı olmadan kurar.
  - **Online Kurulum (`BlackLightProgrammer-v<sürüm>-WebSetup.exe`):** ~150 KB boyutunda hafif kurulum kabuğudur; en güncel paketi GitHub Releases'tan indirir. Her iki kurulum da Windows diline göre otomatik **Türkçe / İngilizce** açılır ve özel monokrom kaldırma (`Uninstall.exe`) aracı bırakır.
  *(İsteğe bağlı `-PublishGitHubRelease` bayrağı, `gh` CLI veya `GITHUB_TOKEN` mevcutsa GitHub Release'i otomatik yayınlar.)*
- Uygulama içinden **Settings → Updates & Version** üzerinden yeni sürümler kontrol edilebilir; çalışma zamanı (`runtimeFingerprint`) ve üretici dosyaları (`vendorsFingerprint`) değişmemişse yalnızca değişen uygulama dosyalarını içeren hafif **delta paketi (`*-app-update.zip`)** indirilir.

---

## Proje Yapısı

```text
BlackLightProgrammer/
├── Directory.Build.props                  # Merkezi sürüm tanımı (v0.1.0)
├── CHANGELOG.md                           # Gerçek sürüm/yama notları
├── docs/
│   ├── re/                                # Tersine mühendislik notları (Sosen, T4TP, MultiProg)
│   ├── screenshots/                       # Doğrulanmış uygulama ekran görüntüleri
│   ├── superpowers/specs/                 # Sistem mimarisi ve monokrom arayüz spesifikasyonları
│   └── testing/                           # İş yeri donanım doğrulama kontrol listesi
├── scripts/
│   ├── build-setup.ps1                    # Özel monokrom Setup.exe (SFX) ve WebSetup.exe üretici betiği
│   ├── publish-standalone.ps1             # Paylaşılan Win64 + x86 adaptör ve update-manifest.json paketleme betiği
│   ├── release.ps1                        # Delta + tam + Setup GitHub Release varlıklarını üreten betik
│   ├── stage-sosen-vendor.ps1             # Sosen çalışma dosyalarını kopyalama betiği
│   ├── stage-t4tp-vendor.ps1              # T4TP çalışma dosyalarını kopyalama betiği
│   └── stage-multiprog-vendor.ps1         # Multi Programmer katalog + çalışma dosyası betiği
├── src/
│   ├── BlackLightProgrammer.App/                # WPF (.NET 8 win-x64) masaüstü arayüzü, temalar ve ViewModel'ler
│   ├── BlackLightProgrammer.Core/               # Marka bağımsız sözleşmeler, JSON-RPC istemcisi, güvenlik ve port keşfi
│   ├── BlackLightProgrammer.Setup/              # Özel monokrom çevrimdışı (SFX) & online (WebSetup) kurulum/kaldırma aracı
│   ├── BlackLightProgrammer.Adapter.Sosen/      # 32-bit x86 Sosen yerel köprüsü, şema eşleyici ve CRC-16 doğrulayıcı
│   ├── BlackLightProgrammer.Adapter.T4TP/       # 32-bit x86 T4TP köprüsü ve OnPrem üretim motoru
│   └── BlackLightProgrammer.Adapter.MultiProg/  # 32-bit x86 Multi Programmer (PRG-MUL2 + FEIG NFC) adaptörü
└── tests/
    ├── BlackLightProgrammer.Core.Tests/
    ├── BlackLightProgrammer.Core.Tests.TestAdapter/
    ├── BlackLightProgrammer.Setup.Tests/
    ├── BlackLightProgrammer.Adapter.Sosen.Tests/
    ├── BlackLightProgrammer.Adapter.T4TP.Tests/
    └── BlackLightProgrammer.Adapter.MultiProg.Tests/
```

---

## Dokümantasyon

- [Sistem Tasarım Spesifikasyonu](docs/superpowers/specs/2026-12-09-blacklight-programmer-design.md)
- [Monokrom 5 Sekmeli Arayüz Yenileme Spesifikasyonu](docs/superpowers/specs/2026-12-10-phase4-ui-redesign-spec.md)
- [Sosen `Programmer3.dll` Tersine Mühendislik Referansı](docs/re/sosen-programmer3-re.md)
- [Inventronics `T4TP` Tersine Mühendislik Notları](docs/re/t4tp-re.md)
- [Inventronics `Multi Programmer` Tersine Mühendislik Notları](docs/re/multiprog-re.md)
- [Sosen İş Yeri Donanım Test Kontrol Listesi](docs/testing/sosen-workplace-checklist.md)
