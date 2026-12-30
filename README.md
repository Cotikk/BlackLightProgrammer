<div align="center">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="src/BlackLightProgrammer.App/Assets/app-wordmark-dark.png" />
    <img src="src/BlackLightProgrammer.App/Assets/app-wordmark.png" alt="BlackLight Logo" width="280" />
  </picture>
  <h1>BlackLightProgrammer</h1>
  <p><strong>Windows için Çok Markalı Birleşik LED Sürücü Programlayıcı</strong></p>

  <p>
    <a href="https://github.com/Cotikk/BlackLightProgrammer/releases/tag/v0.7.8">
      <img src="https://img.shields.io/badge/Sürüm-v0.7.8-1D4ED8?style=flat-square" alt="Sürüm v0.7.8" />
    </a>
    <img src="https://img.shields.io/badge/.NET-8.0-512BD4?style=flat-square&logo=dotnet&logoColor=white" alt=".NET 8.0" />
    <img src="https://img.shields.io/badge/UI-WPF%20(win--x64)-18181B?style=flat-square" alt="WPF win-x64" />
    <img src="https://img.shields.io/badge/Adapters-x86%20Out--of--Process%20JSON--RPC-27272A?style=flat-square" alt="x86 Out-of-Process JSON-RPC" />
    <img src="https://img.shields.io/badge/Platform-Windows%2010%2F11%20x64-0078D6?style=flat-square&logo=windows&logoColor=white" alt="Windows 10/11 x64" />
    <img src="https://img.shields.io/badge/Markalar-Sosen%20%C2%B7%20T4TP%20%C2%B7%20Multi--Prog%20%C2%B7%20Tridonic-16A34A?style=flat-square" alt="4 Marka Desteği" />
  </p>
</div>

**BlackLightProgrammer**, farklı LED sürücü üreticilerinin ayrı programlama yazılımlarını (`Sosen Programmer V2`, `Inventronics T4TP` / `OSRAM DALI magic`, `Inventronics Multi Programmer`, `Tridonic companionSUITE`) tek bir taşınabilir 64-bit Windows masaüstü uygulamasında birleştirir. COM, FEIG NFC ve DALI-2 bağlantıları tek bir arayüzden yönetilir; **Armatür Profilleri**, **Wattmetre → mA Kalibrasyon Yardımcısı**, **Auto Mode** seri programlama, canlı **V–I Çalışma Penceresi** grafiği ve 6 hazır tema ile hızlı, güvenli ve tekrarlanabilir üretim sağlar.

---

<p align="center">
  <img src="docs/screenshots/hero-cobalt-vi-window.png" alt="BlackLightProgrammer v0.7.8 — Kobalt Açık Temada Canlı V–I Çalışma Penceresi" width="100%" />
</p>

## Ekran Görüntüleri

<table>
  <tr>
    <td width="50%" valign="top">
      <img src="docs/screenshots/programming-t4tp-profile.png" alt="T4TP Editör ve Aktif Profil Şeridi" width="100%" />
      <p align="center"><strong>T4TP Parametre Editörü ve Aktif Profil Şeridi</strong><br/><em>Tam Türkçe parametre etiketleri, kısmi programlama seçimleri ve tek satırda Profili Güncelle / Düzenle / Farklı Kaydet aksiyonları.</em></p>
    </td>
    <td width="50%" valign="top">
      <img src="docs/screenshots/watt-calibrator.png" alt="Canlı Wattmetre mA Kalibrasyon Yardımcısı" width="100%" />
      <p align="center"><strong>Canlı Wattmetre → mA Kalibrasyon Yardımcısı</strong><br/><em>Ölçülen ve hedeflenen gücü (W) girin; önerilen çıkış akımını formülüyle anında hesaplayıp editöre veya sürücüye uygulayın.</em></p>
    </td>
  </tr>
  <tr>
    <td width="50%" valign="top">
      <img src="docs/screenshots/profiles-cobalt.png" alt="Armatür Profilleri Kütüphanesi" width="100%" />
      <p align="center"><strong>Armatür Profilleri ve Dinamik Kelvin Filtresi</strong><br/><em>Aile/boy ağaç kategorileri (BAHAM, REGOR, VENÜS vb.), marka ve dinamik Kelvin hızlı filtreleri, `.blp.json` / `.zip` yedekleme.</em></p>
    </td>
    <td width="50%" valign="top">
      <img src="docs/screenshots/catalog-cobalt.png" alt="Birleşik Model Kataloğu — 3644 Model" width="100%" />
      <p align="center"><strong>3.644+ Modelli Birleşik Katalog</strong><br/><em>4 markadan tüm modeller tek sekmede; açılışı yavaşlatmadan yalnızca açıldığında yüklenir, tekil marka/taşıyıcı filtreleri ve ★ favoriler destekler.</em></p>
    </td>
  </tr>
</table>

---

## Tema Sistemi

`Ayarlar → Tema` üzerinden uygulama yeniden başlatılmadan anında geçiş yapılabilen 6 tema sunulur (özel ince kaydırma çubukları ve başlık logosu uyumu dahil):

* **Sistem (Windows)** — Windows açıkken **Açık — Alüminyum**, koyuyken **Karanlık** açılır.
* **Açık — Alüminyum** *(varsayılan açık tema)* · **Karanlık** · **Sıcak Taş** · **Kobalt Açık** · **Stüdyo (Çift Ton)**.

<table>
  <tr>
    <td width="50%" valign="top">
      <img src="docs/screenshots/theme-studio-dualtone.png" alt="Stüdyo Çift Ton Teması" width="100%" />
      <p align="center"><strong>Stüdyo (Çift Ton)</strong><br/><em>Koyu antrasit üst başlık/sekmeler + ferah açık çalışma alanı.</em></p>
    </td>
    <td width="50%" valign="top">
      <img src="docs/screenshots/theme-dark-profiles.png" alt="Karanlık Tema" width="100%" />
      <p align="center"><strong>Karanlık</strong><br/><em>Düşük ışıklı ortamlar için yüksek kontrastlı koyu endüstriyel palet.</em></p>
    </td>
  </tr>
  <tr>
    <td width="50%" valign="top">
      <img src="docs/screenshots/theme-aluminum-settings.png" alt="Açık Alüminyum Tema" width="100%" />
      <p align="center"><strong>Açık — Alüminyum</strong><br/><em>Varsayılan açık tema; net kart–zemin ayrımı ve düşük parlama.</em></p>
    </td>
    <td width="50%" valign="top">
      <img src="docs/screenshots/theme-warmstone-settings.png" alt="Sıcak Taş Tema" width="100%" />
      <p align="center"><strong>Sıcak Taş</strong><br/><em>Uzun atölye kullanımlarında göz yormayan mat kırık beyaz palet.</em></p>
    </td>
  </tr>
</table>

---

## Öne Çıkan Özellikler

- **Çoklu-Marka Otomatik Algılama ve Beklemeli Okuma (`Wait-for-Driver`):**
  - Bağlı donanımda model seçmeden doğrudan okuma yapılır; ortak FEIG NFC okuyucuda `tridonic → multiprog → t4tp → sosen` sıralı akıllı yoklama ile doğru adaptör otomatik eşleşir.
  - DALI ve NFC uçlarına sürücü temas ettirilene kadar beklenir, temas algılandığı anda okuma tamamlanır.
- **Armatür Profilleri Kütüphanesi:**
  - Aile/boy ağaç kategorileri, otomatik dinamik Kelvin (`2700K–6500K`) ve marka filtreleri, wattmetre/hedef güç alanları ve canlı çalışma sayacı (`ops.ti`) filtrelemesi.
  - Aynı markadaki farklı modeller arasında güvenli ayar aktarımı, tekli `.blp.json` içe/dışa aktarma ve `.zip` toplu yedekleme.
- **Wattmetre → mA Kalibrasyon Yardımcısı:**
  - **1-Nokta Orantılı** ve **2-Nokta Doğrusal** hesaplamayla hedef güce (W) ulaşmak için gereken akım değerini (mA) formülüyle hesaplar, tek tıkla editöre veya sürücüye uygular.
- **Auto Mode (Seri Üretim Programlama):**
  - Sürücü algılandığında otomatik yazma, geri okuma doğrulaması, sayaç ve sesli geri bildirimle yüksek hızlı üretim akışı.
- **3.644+ Modelli Tembel Birleşik Katalog & Favoriler:**
  - 4 markanın birleşik kataloğu yalnızca **Model Kataloğu** sekmesi açıldığında yüklenir; tekil seçimli marka (`Sosen`, `T4TP`, `Multi-Prog`, `Tridonic`) ve taşıyıcı (`COM`, `NFC`, `DALI`, `★ Favoriler`) filtreleri içerir.
- **Canlı Grafikler ve Donanım Güvenlik Kontrolleri:**
  - Sabit güç eğrili canlı **V–I Çalışma Penceresi**, **Dimming / Timer Dimming / CLO** önizlemeleri.
  - Voltaj düzenleme kilidi, yazma öncesi fark penceresi (`WriteDiffDialog`), geri okuma doğrulaması ve tek cihaz port kilidi (`TransportLeaseManager`).
- **Çift Dil (`Türkçe` / `English`) & Çoklu Tema:**
  - Ayarlar sekmesinden yeniden başlatma gerektirmeden anlık dil ve tema değişimi (alt durum çubuğu dahil).

---

## Marka ve İletişim Desteği

| Marka / Adaptör | Mimari | İletişim Kanalları | Üretici Dosyaları | Durum |
| :--- | :--- | :--- | :--- | :--- |
| **Sosen** (`sosen`) | `win-x86` paylaşılan çalışma zamanı (`Programmer3.dll`) | COM (`SerialCom`), FEIG NFC (`FeigNfc`), DALI (`DaliBus`) | `.dbo`, `.db`, `.ssl`, `.mdl` | **Uygulandı** *(donanım ile doğrulandı)* |
| **Inventronics T4TP** (`t4tp`) | `win-x86` paylaşılan çalışma zamanı (`ProgrammingAPI.dll`) | COM (`PRG-MUL2`), OSRAM `DALI magic`, FEIG NFC | `.osrtup`, `.osrtur` | **Uygulandı** *(donanım ile doğrulandı)* |
| **Inventronics Multi Programmer** (`multiprog`) | `win-x86` paylaşılan çalışma zamanı | COM (`PRG-MUL2`), FEIG NFC 1 KB / 2 KB (`DALI-2`) | `.ini` | **Uygulandı** *(donanım ile doğrulandı)* |
| **Tridonic** (`tridonic`) | `win-x86` paylaşılan çalışma zamanı (`companionSUITE`) | FEIG NFC (`FeigNfc`) | `.trgf` | **Uygulandı** *(donanım ile doğrulandı)* |

---

## Mimari

Üreticilerin yerel SDK'ları **32-bit (`x86`)** olduğu için **64-bit (`win-x64`)** WPF uygulamasına doğrudan yüklenemez. Her marka adaptörü kendi ayrı sürecinde izole edilir ve `stdin`/`stdout` üzerinden satır tabanlı **JSON-RPC** protokolüyle haberleşir:

```mermaid
flowchart LR
    UI["BlackLightProgrammer.App<br/>(WPF · win-x64 · 6 Tema · TR/EN)"] --> Host["AdapterProcessHost<br/>(stdio JSON-RPC)"]
    UI --> Core["BlackLightProgrammer.Core<br/>WriteSafetyCoordinator · TransportLeaseManager<br/>LuminaireProfileStore · AutoProgrammingEngine<br/>DriverReadWaitCoordinator"]

    Host -->|stdio JSON-RPC| Sosen["Adapter.Sosen (win-x86)<br/>Programmer3.dll · CRC-16"]
    Host -->|stdio JSON-RPC| T4TP["Adapter.T4TP (win-x86)<br/>ProgrammingAPI · OnPrem · DALI magic"]
    Host -->|stdio JSON-RPC| MultiProg["Adapter.MultiProg (win-x86)<br/>PRG-MUL2 · FEIG NFC 1KB/2KB"]
    Host -->|stdio JSON-RPC| Tridonic["Adapter.Tridonic (win-x86)<br/>companionSUITE · FEIG NFC"]
```

---

## Sıfırdan Derleme ve Çalıştırma (Windows)

### Gereksinimler

- **İşletim Sistemi:** Windows 10 veya Windows 11 (64-bit)
- **.NET 8.0 SDK (x64)** — çözümü ve `win-x64` WPF uygulamasını derlemek için zorunludur.
- **.NET 8.0 Desktop / Base Runtime (x86)** — yalnızca kaynak koddan `x86` adaptör süreçlerini veya yerel donanım testlerini çalıştırırken gerekir (`DOTNET_ROOT_X86`). *`dist\BlackLightProgrammer\` taşınabilir çıktısını veya `Setup.exe` kurulumunu kullanan son kullanıcı bilgisayarlarında hiçbir .NET kurulumu gerekmez.*

> **Kullanıcı dizinindeki .NET kurulumları için not:** `.NET 8` SDK ve x86 çalışma zamanı `%LOCALAPPDATA%\Microsoft\dotnet` altına kuruluysa PowerShell oturumunda şu ortam değişkenlerini ekleyin:
> ```powershell
> $env:PATH = "$env:LOCALAPPDATA\Microsoft\dotnet;$env:PATH"
> $env:DOTNET_ROOT_X86 = "$env:LOCALAPPDATA\Microsoft\dotnet-x86"
> ```

---

### 1. Klonlama ve Derleme *(Üretici Dosyaları Olmadan Çalışır)*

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

- **Tam test paketi (hazırlanmış üretici çalışma zamanları gerekir):**

  T4TP OnPrem (`5002`) ve Sosen `Programmer3.dll` çakışmalarını önlemek için testleri sıralı çalıştırın:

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

Üçüncü taraf üretici yazılımları (`SosenProgrammerV2_V02.261104/`, `T4TP/`, `Inventronics-Multi-Programmer-Setup-1-1/`, `Tridonic/`) [`.gitignore`](.gitignore) ile hariç tutulmuştur ve bu depoda dağıtılmaz.

Orijinal üretici kurulumlarını depo kök dizinine yerleştirdikten sonra:

1. **Yerel hata ayıklama/test için üretici çalışma dosyalarını kopyalayın:**

   ```powershell
   powershell -ExecutionPolicy Bypass -File scripts\stage-sosen-vendor.ps1
   powershell -ExecutionPolicy Bypass -File scripts\stage-t4tp-vendor.ps1
   powershell -ExecutionPolicy Bypass -File scripts\stage-multiprog-vendor.ps1
   powershell -ExecutionPolicy Bypass -File scripts\stage-tridonic-vendor.ps1
   ```

2. **Bağımsız taşınabilir (self-contained) paket üretin:**

   ```powershell
   powershell -ExecutionPolicy Bypass -File scripts\publish-standalone.ps1
   ```

   Hazır paket **`dist\BlackLightProgrammer\`** (`BlackLightProgrammer.App.exe` + paylaşılan `adapters\` x86 çalışma zamanı + `update-manifest.json`) içine oluşturulur.

---

### 5. Sürümleme, Delta Güncelleme ve GitHub Release Paketleme (`v0.7.8`)

- Sürüm numarası tek merkezden [`Directory.Build.props`](Directory.Build.props) üzerinden yönetilir ve sürüm notları [`CHANGELOG.md`](CHANGELOG.md) içinde tutulur.
- Sürüm paketlerini (`-Setup.exe`, `-WebSetup.exe`, `-app-update.zip`, `-win-x64-full.zip`, `update-manifest.json`, `release-notes.md`) oluşturmak için:

  ```powershell
  powershell -ExecutionPolicy Bypass -File scripts\release.ps1
  ```

  - **Çevrimdışı Kurulum (`BlackLightProgrammer-v<sürüm>-Setup.exe`):** Tek dosyada tüm uygulama ve üretici dosyalarını internet bağlantısı olmadan kurar.
  - **Online Kurulum (`BlackLightProgrammer-v<sürüm>-WebSetup.exe`):** ~135 KB hafif kurulum kabuğudur; en güncel paketi GitHub Releases'tan indirir.
  *(İsteğe bağlı `-PublishGitHubRelease` bayrağı, `gh` CLI veya `GITHUB_TOKEN` mevcutsa GitHub Release'i otomatik yayınlar.)*
- Uygulama içinden **Ayarlar → Güncellemeler ve Sürüm** üzerinden yeni sürümler kontrol edilebilir; çalışma zamanı ve üretici dosyaları değişmemişse yalnızca ~1 MB boyutundaki **delta paketi (`*-app-update.zip`)** indirilir.

---

## Proje Yapısı

```text
BlackLightProgrammer/
├── Directory.Build.props                  # Merkezi sürüm tanımı (v0.7.8)
├── CHANGELOG.md                           # Resmi sürüm notları
├── docs/
│   ├── re/                                # Tersine mühendislik notları (Sosen, T4TP, MultiProg)
│   ├── screenshots/                       # Güncel v0.7.8 uygulama ekran görüntüleri
│   ├── superpowers/specs/                 # Sistem mimarisi ve arayüz spesifikasyonları
│   └── testing/                           # İş yeri donanım doğrulama kontrol listeleri
├── scripts/
│   ├── build-setup.ps1                    # Özel monokrom Setup.exe (SFX) ve WebSetup.exe üretici betiği
│   ├── publish-standalone.ps1             # Win64 + x86 adaptör ve update-manifest.json paketleme betiği
│   ├── release.ps1                        # Delta + tam + Setup GitHub Release varlıklarını üreten betik
│   ├── stage-sosen-vendor.ps1             # Sosen çalışma dosyalarını kopyalama betiği
│   ├── stage-t4tp-vendor.ps1              # T4TP çalışma dosyalarını kopyalama betiği
│   ├── stage-multiprog-vendor.ps1         # Multi Programmer katalog + çalışma dosyası betiği
│   └── stage-tridonic-vendor.ps1          # Tridonic companionSUITE çalışma dosyası betiği
├── src/
│   ├── BlackLightProgrammer.App/                # WPF (.NET 8 win-x64) arayüz, 6 tema ve ViewModel'ler
│   ├── BlackLightProgrammer.Core/               # Sözleşmeler, JSON-RPC, güvenlik, profiller ve port keşfi
│   ├── BlackLightProgrammer.Setup/              # Çevrimdışı (SFX) & online (WebSetup) kurulum/kaldırma aracı
│   ├── BlackLightProgrammer.Adapter.Sosen/      # 32-bit x86 Sosen adaptörü
│   ├── BlackLightProgrammer.Adapter.T4TP/       # 32-bit x86 T4TP & DALI magic adaptörü
│   ├── BlackLightProgrammer.Adapter.MultiProg/  # 32-bit x86 Multi Programmer (PRG-MUL2 + FEIG NFC) adaptörü
│   └── BlackLightProgrammer.Adapter.Tridonic/   # 32-bit x86 Tridonic (companionSUITE + FEIG NFC) adaptörü
└── tests/
    ├── BlackLightProgrammer.Core.Tests/
    ├── BlackLightProgrammer.Core.Tests.TestAdapter/
    ├── BlackLightProgrammer.App.Tests/
    ├── BlackLightProgrammer.Setup.Tests/
    ├── BlackLightProgrammer.Adapter.Sosen.Tests/
    ├── BlackLightProgrammer.Adapter.T4TP.Tests/
    ├── BlackLightProgrammer.Adapter.MultiProg.Tests/
    └── BlackLightProgrammer.Adapter.Tridonic.Tests/
```

---

## Dokümantasyon

- [Sistem Tasarım Spesifikasyonu](docs/superpowers/specs/2026-12-09-blacklight-programmer-design.md)
- [Monokrom Arayüz Yenileme Spesifikasyonu](docs/superpowers/specs/2026-12-10-phase4-ui-redesign-spec.md)
- [Sosen `Programmer3.dll` Tersine Mühendislik Referansı](docs/re/sosen-programmer3-re.md)
- [Inventronics `T4TP` Tersine Mühendislik Notları](docs/re/t4tp-re.md)
- [Inventronics `Multi Programmer` Tersine Mühendislik Notları](docs/re/multiprog-re.md)
- [Sosen İş Yeri Donanım Test Kontrol Listesi](docs/testing/sosen-workplace-checklist.md)
- [T4TP İş Yeri Donanım Test Kontrol Listesi](docs/testing/t4tp-workplace-checklist.md)
- [Multi Programmer İş Yeri Donanım Test Kontrol Listesi](docs/testing/multiprog-workplace-checklist.md)
