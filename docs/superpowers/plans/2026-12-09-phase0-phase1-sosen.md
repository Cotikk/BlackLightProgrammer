# BlackLightProgrammer — Faz 0 (Temel Altyapı) ve Faz 1 (Sosen Dikey Dilimi) Uygulama Planı

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Hedef (Goal):** Bağımsız (standalone) 64-bit Windows WPF ana uygulamasını, marka-bağımsız JSON-RPC adapter mimarisini, yazma güvenliği / paket yakalama katmanını ve eksiksiz Sosen dikey dilimini (REA tersine mühendisliği + COM, FEIG NFC, Sosen DALI modelleri, model dosyası içe/dışa aktarma ve ham çerçeve yakalamayı kapsayan 32-bit `Programmer3.dll` adapter'ı) geliştirmek.

**Mimari (Architecture):** Hafif bir `win-x64` C#/.NET 8 WPF ana uygulaması (`BlackLightProgrammer.App`), izole süreç dışı (out-of-process) marka adapter'larını çerçeveli JSON-RPC 2.0 (`stdio`) üzerinden yönetir. Faz 0; ortak alan şemasını, tekil/münhasır aktarım kiralama yöneticisini (exclusive transport lease manager), yazma güvenliği koordinatörünü ve `Adapter.Mock` ile doğrulanan dinamik WPF arayüzünü kesinleştirir. Faz 1 ise Sosen'in `Programmer3.dll` ve `DBase` dosyalarını REA ile tersine mühendislikle analiz eder ve eski bir 64-bit HP bilgisayarda önceden kurulu hiçbir runtime veya üretici uygulaması olmadan kendi klasöründen çalışabilen self-contained `win-x86` `Adapter.Sosen` işçisini üretir.

**Teknoloji Yığını (Tech Stack):** C# / .NET 8, WPF (`net8.0-windows`, `CommunityToolkit.Mvvm`), `System.Text.Json`, `System.IO.Ports`, `System.Management`, xUnit, PowerShell hazırlama/yayınlama betikleri, REA MCP (`reverse-engineer-anything`).

**Tasarım Dokümanı (Spec):** [2026-12-09-blacklight-programmer-design.md](file:///c:/Users/aarda/OneDrive/Belgeler/CodeProjects/BlackLightProgrammer/docs/superpowers/specs/2026-12-09-blacklight-programmer-design.md)

> **Kapsam Notu (Aşamalı Planlar):** Tasarım dokümanındaki aşamalı mimari gereği bu plan **Faz 0 (Temel Altyapı ve Ana Uygulama Kabuğu)** ile **Faz 1 (Sosen Derin REA Analizi ve Adapter)** aşamalarını kapsar. **Faz 2 (T4TP)**, **Faz 3 (MultiProgrammer)** ve **Faz 4 (Profiller, Toplu Programlama, Türkçe Arayüz ve Saf Protokol Evrimi)** için uygulama planları, önceki kilometre taşı tamamlanıp ilgili InstallShield/Inno kurulum paketleri açılarak REA ile incelendikten sonra ayrı ayrı hazırlanacaktır.

---

## Genel Kısıtlar (Global Constraints)

- **Hedef İşletim Sistemi ve Donanım:** Eski, düşük donanımlı HP iş yeri bilgisayarlarında çalışan 64-bit Windows (`win-x64`); Electron/Chromium yok; düşük RAM kullanımı ve hızlı açılış.
- **Bağımsız (Standalone) Çalışma:** Önceden kurulu `.NET` runtime'ları veya önceden kurulu Sosen/T4TP/MultiProgrammer uygulamaları olmadan tamamen kendi klasöründen (`dist/BlackLightProgrammer/`) çalışabilmelidir (yalnızca standart işletim sistemi USB çekirdek sürücüleri FTDI/FEIG gereklidir).
- **Süreç İzolasyonu:** Ana uygulama `win-x64`, Sosen adapter'ı ayrı bir `win-x86` alt sürecidir (`Programmer3.dll` 32-bit PE'dir). Yönetilmeyen (unmanaged) DLL çökmeleri ana arayüzü asla çökertmemelidir.
- **Tek Aktif Oturum + Münhasır Kiralama (Exclusive Leasing):** Tek tıkla geçişle aynı anda yalnızca bir aktif marka/programlayıcı oturumu; aynı COM portuna veya FEIG NFC okuyucusuna asla aynı anda iki tutamaç (handle) açılmaz; bilinmeyen COM portlarına asla kör yoklama (blind probe) paketi gönderilmez.
- **Aktarım ve Özellik Kapsamı:** Şema ve aktarım sözleşmeleri `SerialCom`, `FeigNfc` ve `DaliBus` hedeflerini, tam sürücü parametrelerini (yalnızca temel dimleme değil) ve yerel üretici dosyası içe/dışa aktarımını (`ImportVendorFile`/`ExportVendorFile`) doğal olarak desteklemelidir.
- **Yazma Güvenliği:** Model uyuşmazlığı varsayılan olarak yazmayı kesinlikle engeller (açık Force Override onayı gerekir); önden okuma yapmadan doğrudan yazma (cold write) serbesttir (fark önizlemesi model varsayılanlarına göre hesaplanır); desteklendiğinde yazma sonrası otomatik geri okuyup doğrulama (readback-and-verify) yapılır; Dry-Run modu ve ham TX/RX yakalama günlüğü zorunludur.
- **Yerelleştirme:** İlk aşamada İngilizce arayüz (`Strings.en-US.xaml`), XAML/C# içinde kullanıcıya dönük sabit metin olmadan kurulur; böylece Faz 4'te Türkçe (`Strings.tr-TR.xaml`) temiz biçimde eklenebilir.
- **Kapsam Dışı:** Programlayıcı firmware güncelleme (`SsUpdate.dll`, `DaliMagicUpdater`), QR/barkod etiket basımı (`qrencode.dll`), çevrimiçi veritabanı güncelleyiciler ve her türlü şifre/kilit atlatma işlemi kapsam dışıdır.
- **Orijinal Üretici Klasörleri Salt Okunurdur:** `SosenProgrammerV2_V02.261104/`, `T4TP/` veya `Inventronics-Multi-Programmer-Setup-1-1/` içindeki hiçbir dosya değiştirilmez veya silinmez.

---

## İnceleme Odağı (Review Focus)

1. **RPC ortasında yönetilmeyen (unmanaged) adapter çökmesi veya beklenmedik stdout EOF durumu** — `AdapterProcessHost`, bekleyen tüm RPC görevlerini `AdapterCrashedException` ile temiz biçimde sonlandırmalı, aktif aktarım kiralamasını (lease) serbest bırakmalı ve arayüzü kilitlemeden temiz yeniden başlatmaya izin vermelidir. *(Görev 4'te sabitlendi)*
2. **Canlı yazma öncesinde Model ID uyuşmazlığı veya aralık dışı sayısal/eğri düzenlemesi** — `WriteSafetyCoordinator`, uyuşmazlık durumunda Force Override açıkça etkinleştirilmedikçe `writeDriver` çağrısından önce yazmayı kesin engellemeli ve aralık dışı değerleri her alan için hata detayıyla mutlaka reddetmelidir. *(Görev 3'te sabitlendi)*
3. **Marka değişiminde münhasır COM / FEIG NFC tutamaç (handle) çakışması** — `TransportLeaseManager`, bir sonraki adapter'ın `connect` çağrısına izin vermeden önce önceki adapter'ın `disconnect` işlemini tamamlayıp kiralamasını serbest bırakmalıdır. *(Görev 3'te sabitlendi)*
4. **Eksik üretici dosyaları veya Türkçe/Unicode klasör yolları (ör. `Belgeler\Örnek\`)** — `SosenPayloadLocator`, anlaşılmaz bir `DllNotFoundException` yerine eksik dosyaları açıkça listeleyen tanılama döndürmeli ve `SosenProgrammerV3InitW` fonksiyonuna tam UTF-16 yolu iletmelidir. *(Görev 7'de sabitlendi)*
5. **32-bit C++ DLL'lerinden sızan `printf` stdout çıktılarının stdio JSON-RPC akışını bozması** — `JsonRpcLineChannel` protokol satırlarını özel bir ön ekle (`BLP-RPC:`) çerçevelemeli ve bu ön eke sahip olmayan yerel stdout satırlarını RPC istek/yanıt eşleştirmesini bozmadan tanılama günlüklerine yönlendirmelidir. *(Görev 2'de sabitlendi)*

---

## Dosya Yapısı Haritası

```
BlackLightProgrammer/
├── .gitignore
├── BlackLightProgrammer.sln
├── docs/
│   ├── re/
│   │   └── sosen-programmer3-re.md              # REA kanıtlı Sosen binary/DB/API teknik dosyası
│   └── testing/
│       └── sosen-workplace-checklist.md         # Güvenli canlı donanım doğrulama kontrol listesi
├── scripts/
│   ├── stage-sosen-vendor.ps1                   # Asgari Sosen çalışma zamanı dosyalarını vendors/sosen/ altına kopyalar
│   └── publish-standalone.ps1                   # Self-contained win-x64 + win-x86 dağıtım paketini üretir
├── src/
│   ├── BlackLightProgrammer.Core/               # net8.0 — ortak sözleşmeler, RPC, güvenlik, kiralama
│   │   ├── BlackLightProgrammer.Core.csproj
│   │   ├── Models/
│   │   │   ├── TransportModels.cs               # TransportKind, DevicePortInfo, TargetAddress
│   │   │   ├── DriverSchemaModels.cs            # DriverSchema, ParameterGroup, ParameterDescriptor, ParameterValue, CurvePoint
│   │   │   ├── AdapterModels.cs                 # AdapterCapabilities, DriverModelSummary, ReadResult, WriteResult, VendorFileData
│   │   │   └── CaptureModels.cs                 # CaptureFrameEntry, CaptureDirection
│   │   ├── Rpc/
│   │   │   ├── JsonRpcMessages.cs               # JsonRpcRequest, JsonRpcResponse, JsonRpcNotification, JsonRpcError
│   │   │   ├── JsonRpcLineChannel.cs            # BLP-RPC: ön ekli NDJSON okuyucu/yazıcı + sızan stdout yakalayıcı
│   │   │   └── IAdapterClient.cs                # Tüm marka adapter'ları için tipli async sözleşme
│   │   ├── Services/
│   │   │   ├── TransportLeaseManager.cs         # Münhasır COM/FEIG NFC/DALI kiralama hakemi
│   │   │   ├── PortBindingStore.cs              # COM port -> Marka eşleştirmeleri için JSON kalıcılığı
│   │   │   ├── WriteSafetyCoordinator.cs        # Identify -> Preflight -> Diff -> Write -> Verify durum makinesi
│   │   │   └── AdapterProcessHost.cs            # Alt süreç yaşam döngüsü, RPC yönlendirme, çökme kurtarma
│   ├── BlackLightProgrammer.Adapter.Mock/       # net8.0 — referans süreç dışı JSON-RPC adapter'ı
│   │   ├── BlackLightProgrammer.Adapter.Mock.csproj
│   │   ├── MockDriverCatalog.cs                 # Zengin COM/NFC/DALI sahte modelleri + tam parametre şemaları
│   │   ├── MockAdapterServer.cs                 # JSON-RPC dağıtıcı + simüle edilmiş yakalama çerçeveleri + dosya G/Ç
│   │   └── Program.cs
│   ├── BlackLightProgrammer.Adapter.Sosen/      # net8.0 (win-x86) — bağımsız 32-bit Sosen işçisi
│   │   ├── BlackLightProgrammer.Adapter.Sosen.csproj
│   │   ├── Native/
│   │   │   ├── SosenErrorCodes.cs               # SosenProgrammerDef.h içinden Error 9000–9999 ve Event 8000–8999
│   │   │   ├── SosenPayloadLocator.cs           # vendors/sosen/ yerleşimini doğrular + UTF-16 yol hazırlığı
│   │   │   ├── SosenNativeMethods.cs            # Birebir [DllImport("Programmer3.dll")] stdcall bağlamaları
│   │   │   └── SosenNativeBridge.cs             # Yönetilen yaşam döngüsü, callback marshaling, yakalama kancası
│   │   ├── Mapping/
│   │   │   └── SosenSchemaMapper.cs             # Sosen modellerini/kanal parametrelerini -> Core.DriverSchema'ya eşler
│   │   ├── SosenAdapterServer.cs                # Tam JSON-RPC sunucusu + Dry-Run + Open/SaveModelFile
│   │   └── Program.cs
│   └── BlackLightProgrammer.App/                # net8.0-windows (WPF, win-x64)
│       ├── BlackLightProgrammer.App.csproj
│       ├── App.xaml / App.xaml.cs
│       ├── Resources/
│       │   └── Strings.en-US.xaml               # Tüm İngilizce arayüz metinleri (yerelleştirmeye hazır)
│       ├── Services/
│       │   ├── WindowsPortDiscoveryService.cs   # Pasif COM + USB VID/PID/FTDI + FEIG cihaz listeleme
│       │   ├── AdapterRegistry.cs               # Mock + Sosen (ve gelecekte T4TP/MultiProg) işçilerini yapılandırır
│       │   └── AppSettingsService.cs
│       ├── ViewModels/
│       │   ├── MainViewModel.cs                 # Aktif adapter, model seçimi, okuma/yazma/dosya G/Ç yönetimi
│       │   ├── DeviceBarViewModel.cs            # Port listesi, Marka eşleştirme, tek tıkla geçiş, Dry-Run anahtarı
│       │   ├── ParameterEditorViewModel.cs      # Dinamik gruplanmış parametre sekmeleri + eğri noktası düzenleme
│       │   ├── WriteDiffViewModel.cs            # Yazma öncesi fark önizlemesi + Model Uyuşmazlığı Force Override
│       │   └── CaptureConsoleViewModel.cs       # Zaman damgalı RPC + hex TX/RX günlüğü + dışa aktarma
│       └── Views/
│           ├── MainWindow.xaml / .cs
│           ├── DynamicParameterPanel.xaml / .cs
│           ├── CurvePreviewControl.xaml / .cs   # Yerel WPF Polyline dimleme/termal eğri çizicisi
│           ├── WriteDiffDialog.xaml / .cs
│           └── CaptureConsoleView.xaml / .cs
└── tests/
    ├── BlackLightProgrammer.Core.Tests/         # net8.0 (xUnit)
    └── BlackLightProgrammer.Adapter.Sosen.Tests/# net8.0 (PlatformTarget=x86, xUnit)
```

---

## Görevler (Tasks)

### Görev 1: Geliştirme Ortamı Kurulumu (`.NET 8 SDK`), Yerel Git Deposu ve Solution İskeleti

**Dosyalar:**
- Oluştur: `.gitignore`
- Oluştur: `BlackLightProgrammer.sln`
- Oluştur: `src/BlackLightProgrammer.Core/BlackLightProgrammer.Core.csproj`
- Oluştur: `src/BlackLightProgrammer.Adapter.Mock/BlackLightProgrammer.Adapter.Mock.csproj`
- Oluştur: `src/BlackLightProgrammer.Adapter.Sosen/BlackLightProgrammer.Adapter.Sosen.csproj`
- Oluştur: `src/BlackLightProgrammer.App/BlackLightProgrammer.App.csproj`
- Oluştur: `tests/BlackLightProgrammer.Core.Tests/BlackLightProgrammer.Core.Tests.csproj`
- Oluştur: `tests/BlackLightProgrammer.Adapter.Sosen.Tests/BlackLightProgrammer.Adapter.Sosen.Tests.csproj`

**Arayüzler:**
- Üretir: `Core` (`net8.0`), `Adapter.Mock` (`net8.0`), `Adapter.Sosen` (`net8.0`, `PlatformTarget=x86`), `App` (`net8.0-windows`, `UseWPF=true`, `PlatformTarget=x64`), `Core.Tests` (`net8.0`, xUnit) ve `Adapter.Sosen.Tests` (`net8.0`, `PlatformTarget=x86`, xUnit) projelerini içeren derlenebilir çok projeli `.NET 8` solution (`BlackLightProgrammer.sln`).

- [ ] **Adım 1: `.NET 8 SDK` kur (yoksa) ve CLI'ı doğrula**
  Microsoft `.NET 8 SDK` kur (`winget install --id Microsoft.DotNet.SDK.8 --exact --accept-source-agreements --accept-package-agreements` veya resmi `dotnet-install.ps1` yedeği) ve `dotnet --list-sdks` çıktısının `8.0.x` gösterdiğini doğrula.
  Çalıştır: `dotnet --list-sdks`
  Beklenen: En az bir `8.0.*` SDK listelenir.

- [ ] **Adım 2: Yerel Git deposunu başlat ve `.gitignore` oluştur**
  Git'i başlat (`git init`) ve şunları hariç tutan `.gitignore` dosyasını yaz:
  - Ham üretici klasörleri: `SosenProgrammerV2_V02.261104/`, `T4TP/`, `Inventronics-Multi-Programmer-Setup-1-1/`
  - Hazırlanan yükler ve derleme çıktıları: `vendors/`, `dist/`, `logs/`, `**/bin/`, `**/obj/`, `.vs/`
  `git status` komutunun büyük üretici klasörlerini takip edilmeyen (untracked) olarak listelemediğini doğrula.

- [ ] **Adım 3: Tüm 6 `.csproj` dosyasını ve `BlackLightProgrammer.sln` dosyasını oluştur**
  Solution ve projeleri tam hedef framework'ler, `Nullable=enable`, `ImplicitUsings=enable`, proje referansları (`App -> Core`, `Adapter.Mock -> Core`, `Adapter.Sosen -> Core`, `Core.Tests -> Core` + `Adapter.Mock`, `Adapter.Sosen.Tests -> Core` + `Adapter.Sosen`) ve NuGet paketleriyle oluştur:
  - `App`: `CommunityToolkit.Mvvm` (`8.4.0`), `System.IO.Ports` (`8.0.0`), `System.Management` (`8.0.0`).
  - `Core.Tests` ve `Adapter.Sosen.Tests`: `xunit`, `xunit.runner.visualstudio`, `Microsoft.NET.Test.Sdk`.
  - `Adapter.Sosen` ve `Adapter.Sosen.Tests` için `<PlatformTarget>x86</PlatformTarget>`, `App` için `<PlatformTarget>x64</PlatformTarget>` sabitle.

- [ ] **Adım 4: Temiz restore, derleme ve boş test koşumunu doğrula**
  Çalıştır: `dotnet build BlackLightProgrammer.sln -c Debug; dotnet test BlackLightProgrammer.sln --no-build`
  Beklenen: Derleme 0 hatayla tamamlanır; test çalıştırıcısı 0 hatayla temiz sonlanır.

- [ ] **Adım 5: Commit**
  Çalıştır: `git add .gitignore BlackLightProgrammer.sln docs/ src/ tests/; git commit -m "chore: scaffold .NET 8 solution and project structure"`

---

### Görev 2: Çekirdek Alan Modelleri ve Sızan-Stdout'a Dayanıklı JSON-RPC 2.0 Kanalı

**Dosyalar:**
- Oluştur: `src/BlackLightProgrammer.Core/Models/TransportModels.cs`
- Oluştur: `src/BlackLightProgrammer.Core/Models/DriverSchemaModels.cs`
- Oluştur: `src/BlackLightProgrammer.Core/Models/AdapterModels.cs`
- Oluştur: `src/BlackLightProgrammer.Core/Models/CaptureModels.cs`
- Oluştur: `src/BlackLightProgrammer.Core/Rpc/JsonRpcMessages.cs`
- Oluştur: `src/BlackLightProgrammer.Core/Rpc/JsonRpcLineChannel.cs`
- Oluştur: `src/BlackLightProgrammer.Core/Rpc/IAdapterClient.cs`
- Test: `tests/BlackLightProgrammer.Core.Tests/Rpc/JsonRpcTransportTests.cs`

**Arayüzler:**
- Üretir:
  - `TransportKind` enum: `SerialCom`, `FeigNfc`, `DaliBus`.
  - `DevicePortInfo(string PortId, string DisplayName, TransportKind Kind, string? VidPid, string? HardwareDescription, string? SuggestedBrandId)`.
  - `TargetAddress(string? DaliShortAddress, int? ChannelIndex)`.
  - `ParameterKind` enum: `Numeric`, `Enum`, `Boolean`, `Curve`, `Text`, `ReadOnly`.
  - `CurvePoint(double X, double Y)`.
  - `ParameterDescriptor(string Key, string Label, string Group, ParameterKind Kind, string? Unit, double? Min, double? Max, double? Step, IReadOnlyList<string>? EnumOptions, bool ReadOnly, ParameterValue DefaultValue)`.
  - `ParameterValue` ayrıştırılmış (discriminated) JSON-serileştirilebilir record (`NumberValue`, `StringValue`, `BoolValue`, `CurvePoints`).
  - `DriverSchema(string BrandId, string ModelId, string ModelName, IReadOnlyList<TransportKind> SupportedTransports, IReadOnlyList<ParameterDescriptor> Parameters)`.
  - `AdapterCapabilities(string BrandId, string DisplayName, IReadOnlyList<TransportKind> Transports, bool SupportsDriverReadWrite, bool SupportsProgrammerMemory, bool SupportsReadbackVerify, bool SupportsVendorFileImport, bool SupportsVendorFileExport, bool SupportsRawCapture, IReadOnlyList<string> VendorFileExtensions)`.
  - `DriverSnapshot(string BrandId, string ModelId, string? ReportedHardwareModelId, IReadOnlyDictionary<string, ParameterValue> Values, bool IsFromLiveRead)`.
  - `CaptureFrameEntry(DateTimeOffset TimestampUtc, string BrandId, CaptureDirection Direction, string Transport, string Summary, string? HexPayload)`.
  - `JsonRpcLineChannel`: `ProtocolPrefix = "BLP-RPC:"` sabiti, `WriteMessageAsync<T>(T message, CancellationToken ct)` ve `ReadNextMessageAsync(Action<string>? onStrayStdoutLine, CancellationToken ct)`.
  - `IAdapterClient` async arayüzü (`GetCapabilitiesAsync`, `ListPortsAsync`, `ListModelsAsync`, `GetModelSchemaAsync`, `ConnectAsync`, `DisconnectAsync`, `ReadDriverAsync`, `WriteDriverAsync`, `ReadProgrammerAsync`, `WriteProgrammerAsync`, `ImportVendorFileAsync`, `ExportVendorFileAsync`, ayrıca `event EventHandler<CaptureFrameEntry>? CaptureFrameReceived`).

- [ ] **Adım 1: `tests/BlackLightProgrammer.Core.Tests/Rpc/JsonRpcTransportTests.cs` içinde başarısız testleri yaz**
  Doğrula:
  - `RoundTrip_DriverSchemaWithCurvesAndDali_PreservesAllFields`: `Numeric`, `Enum`, `Boolean`, `Curve` (3 adet `CurvePoint` içeren), `DaliBus` aktarımı ve `DefaultValue` barındıran bir `DriverSchema` serileştirilip geri okunduğunda tüm alanlar birebir korunur.
  - `WriteAndReadMessage_UsesProtocolPrefix`: `JsonRpcLineChannel.WriteMessageAsync` satırı `"BLP-RPC:"` ile başlatır ve `ReadNextMessageAsync` bunu geri `JsonRpcRequest` olarak ayrıştırır.
  - `StrayNativeStdoutLines_DoNotBreakRpcParsing` *(İnceleme Odağı #5)*: `ReadNextMessageAsync` içine `"DEBUG: sqlite3mc init ok\n[Programmer3] port opened\nBLP-RPC:{\"jsonrpc\":\"2.0\",\"id\":\"7\",\"result\":{\"ok\":true}}\n"` beslendiğinde `onStrayStdoutLine` iki protokol dışı satırla iki kez çağrılır ve `Id == "7"` olan geçerli JSON-RPC yanıtı döndürülür.
  - `MalformedPrefixedJson_ThrowsJsonRpcProtocolException`: `"BLP-RPC:{broken"` ile başlayan bir satır sessizce null dönmek yerine `JsonRpcProtocolException` fırlatır.

- [ ] **Adım 2: Testlerin başarısız olduğunu doğrulamak için çalıştır**
  Çalıştır: `dotnet test tests/BlackLightProgrammer.Core.Tests --filter FullyQualifiedName~JsonRpcTransportTests`
  Beklenen: FAIL (eksik tipler/metotlar).

- [ ] **Adım 3: Alan modellerini, JSON-RPC mesajlarını, `JsonRpcLineChannel` ve `IAdapterClient` arayüzünü uygula**
  `src/BlackLightProgrammer.Core/Models/` ve `src/BlackLightProgrammer.Core/Rpc/` altındaki 7 dosyayı camelCase `System.Text.Json` ayarlarıyla (`JsonRpcSerializer.Options`), `StringEnumConverter` ve katı `"BLP-RPC:"` satır çerçevelemesiyle oluştur.

- [ ] **Adım 4: Testlerin geçtiğini doğrulamak için çalıştır**
  Çalıştır: `dotnet test tests/BlackLightProgrammer.Core.Tests --filter FullyQualifiedName~JsonRpcTransportTests`
  Beklenen: PASS (4/4).

- [ ] **Adım 5: Commit**
  Çalıştır: `git add src/BlackLightProgrammer.Core tests/BlackLightProgrammer.Core.Tests; git commit -m "feat(core): add unified driver schema models and stray-stdout-safe JSON-RPC channel"`

---

### Görev 3: Münhasır Aktarım Kiralama Yöneticisi, Port Eşleştirme Deposu ve Yazma Güvenliği Koordinatörü

**Dosyalar:**
- Oluştur: `src/BlackLightProgrammer.Core/Services/TransportLeaseManager.cs`
- Oluştur: `src/BlackLightProgrammer.Core/Services/PortBindingStore.cs`
- Oluştur: `src/BlackLightProgrammer.Core/Services/WriteSafetyCoordinator.cs`
- Test: `tests/BlackLightProgrammer.Core.Tests/Services/TransportLeaseManagerTests.cs`
- Test: `tests/BlackLightProgrammer.Core.Tests/Services/PortBindingStoreTests.cs`
- Test: `tests/BlackLightProgrammer.Core.Tests/Services/WriteSafetyCoordinatorTests.cs`

**Arayüzler:**
- Tüketir: `TransportKind`, `DriverSchema`, `DriverSnapshot`, `ParameterDescriptor`, `ParameterValue`, `IAdapterClient` (Görev 2).
- Üretir:
  - `TransportLease(string BrandId, string PortId, TransportKind Kind, DateTimeOffset AcquiredAtUtc)`.
  - `TransportLeaseManager`:
    - `TransportLease? ActiveLease { get; }`
    - `Task<TransportLease> AcquireAsync(string brandId, string portId, TransportKind kind, Func<CancellationToken, Task> disconnectActiveAsync, CancellationToken ct)`
    - `Task ReleaseAsync(string brandId, CancellationToken ct)`
    - `void ForceRelease(string brandId)` (adapter çökmesinde kullanılır).
  - `PortBindingStore(string filePath)`:
    - `IReadOnlyDictionary<string, string> LoadBindings()` (`PortId -> BrandId`)
    - `void SaveBinding(string portId, string brandId)`
    - `void RemoveBinding(string portId)`
    - `string? ResolveBrandForPort(string portId)`.
  - `ParameterDiffEntry(string Key, string Label, string? Unit, ParameterValue Baseline, ParameterValue Proposed)`.
  - `ValidationIssue(string Key, string Message)`.
  - `WritePreflightReport(bool IsValid, bool HasModelMismatch, string SelectedModelId, string? ReportedModelId, IReadOnlyList<ValidationIssue> ValidationIssues, IReadOnlyList<ParameterDiffEntry> Diffs, bool DiffBaselineIsLiveRead)`.
  - `WriteExecutionResult(bool Succeeded, bool WasDryRun, bool VerifiedByReadback, IReadOnlyList<ParameterDiffEntry> ReadbackMismatches, string? ErrorMessage)`.
  - `WriteSafetyCoordinator`:
    - `WritePreflightReport BuildPreflight(DriverSchema schema, DriverSnapshot proposed, DriverSnapshot? liveReadBaseline)`
    - `Task<WriteExecutionResult> ExecuteWriteAsync(IAdapterClient client, DriverSchema schema, DriverSnapshot proposed, DriverSnapshot? liveReadBaseline, bool dryRun, bool forceModelMismatchOverride, TargetAddress? target, CancellationToken ct)`.

- [ ] **Adım 1: Her üç servis için başarısız testleri yaz**
  `TransportLeaseManagerTests.cs` içinde:
  - `SwitchAdapter_DisconnectsPreviousBeforeAcquiringNewLease` *(İnceleme Odağı #3)*: Önce `("sosen", "FEIG-USB-0", TransportKind.FeigNfc)` kirala, ardından `("t4tp", "FEIG-USB-0", TransportKind.FeigNfc)` kirala ve yeni kiralama verilmeden ÖNCE `disconnectActiveAsync` işleminin tamamlandığını ve `ActiveLease.BrandId == "t4tp"` olduğunu doğrula.
  - `ForceRelease_ClearsLeaseAfterCrash`: `ForceRelease("sosen")` sonrasında `ActiveLease == null` olur.
  `PortBindingStoreTests.cs` içinde:
  - `SaveAndReload_PersistsComPortToBrandMapping`: Geçici bir JSON yoluna `("COM5", "sosen")` ve `("COM7", "t4tp")` kaydedip yeni bir `PortBindingStore` örneğinde yeniden yükleyince ikisinin de doğru çözüldüğünü doğrula.
  `WriteSafetyCoordinatorTests.cs` içinde:
  - `ModelMismatchWithoutOverride_HardBlocksWrite` *(İnceleme Odağı #2)*: `liveReadBaseline.ReportedHardwareModelId = "SS-150VA"` iken `proposed.ModelId = "SS-200VA"` ve `forceModelMismatchOverride = false` -> `Succeeded = false` döner ve `client.WriteDriverAsync` ASLA çağrılmaz.
  - `ModelMismatchWithForceOverride_ProceedsAndVerifiesReadback`: Aynı uyuşmazlıkta `forceModelMismatchOverride = true` iken -> `WriteDriverAsync` çağrılır, otomatik olarak `ReadDriverAsync` çağrılır, değerler eşleşiyorsa `VerifiedByReadback = true` döner, bir alan farklıysa `ReadbackMismatches` raporlanır.
  - `OutOfRangeValue_BlocksWriteWithDetails` *(İnceleme Odağı #2)*: `Max = 1400` iken sayısal `output_current_ma = 2500` -> `BuildPreflight` `IsValid = false` ve `output_current_ma` adını içeren `ValidationIssues` döner; `ExecuteWriteAsync`, `forceModelMismatchOverride = true` olsa bile yazmayı kesin engeller.
  - `ColdWrite_DiffsAgainstSchemaDefaults`: `liveReadBaseline == null` olduğunda `BuildPreflight`, `DiffBaselineIsLiveRead = false` ayarlar ve `proposed` değerlerini `ParameterDescriptor.DefaultValue` ile karşılaştırır.
  - `DryRun_ReturnsDiffWithoutCallingHardwareWrite`: `dryRun = true` iken `ExecuteWriteAsync` doğrular ve canlı yazma çağrısı yapmadan `Succeeded = true, WasDryRun = true` döner.

- [ ] **Adım 2: Testlerin başarısız olduğunu doğrulamak için çalıştır**
  Çalıştır: `dotnet test tests/BlackLightProgrammer.Core.Tests --filter "FullyQualifiedName~Services"`
  Beklenen: FAIL (eksik servis tipleri).

- [ ] **Adım 3: `TransportLeaseManager`, `PortBindingStore` ve `WriteSafetyCoordinator` sınıflarını uygula**
  Kiralama geçişlerini güvenli biçimde sıralamak için `TransportLeaseManager` içinde `SemaphoreSlim(1, 1)` kullan. `WriteSafetyCoordinator.BuildPreflight` içinde sayısal aralık/adım kontrolü ile eğri noktası monotonluk/sınır kontrolünü uygula.

- [ ] **Adım 4: Testlerin geçtiğini doğrulamak için çalıştır**
  Çalıştır: `dotnet test tests/BlackLightProgrammer.Core.Tests --filter "FullyQualifiedName~Services"`
  Beklenen: PASS (tüm testler yeşil).

- [ ] **Adım 5: Commit**
  Çalıştır: `git add src/BlackLightProgrammer.Core/Services tests/BlackLightProgrammer.Core.Tests/Services; git commit -m "feat(core): add exclusive transport leasing, port bindings, and write safety coordinator"`

---

### Görev 4: Süreç Dışı Adapter Sunucusu (Host) ve Referans `Adapter.Mock`

**Dosyalar:**
- Oluştur: `src/BlackLightProgrammer.Core/Services/AdapterProcessHost.cs`
- Oluştur: `src/BlackLightProgrammer.Adapter.Mock/MockDriverCatalog.cs`
- Oluştur: `src/BlackLightProgrammer.Adapter.Mock/MockAdapterServer.cs`
- Oluştur: `src/BlackLightProgrammer.Adapter.Mock/Program.cs`
- Test: `tests/BlackLightProgrammer.Core.Tests/Services/AdapterProcessHostTests.cs`

**Arayüzler:**
- Tüketir: `JsonRpcLineChannel`, `IAdapterClient`, `TransportLeaseManager`, tüm `Core.Models` (Görev 2–3).
- Üretir:
  - `AdapterLaunchSpec(string BrandId, string ExecutablePath, string Arguments, string? WorkingDirectory, IReadOnlyDictionary<string, string>? Environment)`.
  - `AdapterCrashedException : Exception`.
  - `AdapterProcessHost(AdapterLaunchSpec spec, TransportLeaseManager leaseManager, TimeSpan defaultTimeout) : IAdapterClient, IAsyncDisposable`:
    - `Task StartAsync(CancellationToken ct)`
    - `bool IsRunning { get; }`
    - `event EventHandler<string>? DiagnosticLineReceived` (stderr + sızan yerel stdout satırlarını alır)
    - `event EventHandler<CaptureFrameEntry>? CaptureFrameReceived` (asenkron `capture.frame` JSON-RPC bildirimlerini alır).
  - Her adapter işçisi (`Adapter.Mock`, `Adapter.Sosen`, gelecekteki `Adapter.T4TP`/`Adapter.MultiProg`) tarafından uygulanacak JSON-RPC metot sözleşmesi:
    - `adapter.getCapabilities` -> `AdapterCapabilities`
    - `adapter.listPorts` -> `IReadOnlyList<DevicePortInfo>`
    - `adapter.listModels` -> `IReadOnlyList<DriverModelSummary>`
    - `adapter.getModelSchema` (`{ modelId }`) -> `DriverSchema`
    - `adapter.connect` (`{ portId, transportKind, dryRun }`) -> `{ connected: true }`
    - `adapter.disconnect` -> `{ disconnected: true }`
    - `adapter.readDriver` (`{ modelId, target }`) -> `DriverSnapshot`
    - `adapter.writeDriver` (`{ snapshot, target, dryRun }`) -> `{ ok: true }`
    - `adapter.readProgrammer` (`{ modelId }`) -> `DriverSnapshot`
    - `adapter.writeProgrammer` (`{ snapshot, dryRun }`) -> `{ ok: true }`
    - `adapter.importVendorFile` (`{ path }`) -> `VendorFileData`
    - `adapter.exportVendorFile` (`{ path, snapshot }`) -> `{ ok: true, path }`
    - Bildirim: `capture.frame` (`CaptureFrameEntry`).

- [ ] **Adım 1: `tests/BlackLightProgrammer.Core.Tests/Services/AdapterProcessHostTests.cs` içinde başarısız entegrasyon testlerini yaz**
  Doğrula:
  - `MockAdapter_FullLifecycle_CapabilitiesModelsReadWriteAndCapture`: `dotnet` ile `BlackLightProgrammer.Adapter.Mock.dll` sürecini başlatır, yetenekleri (COM + FEIG NFC + DALI Bus) alır, modelleri listeler, şemayı yükler, bağlanır, sürücüyü okur, değiştirilmiş mA değerini yazar, `CaptureFrameReceived` üzerinden TX/RX hex bildirimlerini alır, doğrulanan değeri geri okur ve temiz biçimde bağlantıyı keser.
  - `MockAdapter_ImportAndExportVendorFile_RoundTripsParameters`: Bir anlık görüntüyü `ExportVendorFileAsync` ile geçici bir `.mockdrv.json` dosyasına dışa aktarır ve `ImportVendorFileAsync` ile geri içe aktararak model ID ve parametre değerlerinin birebir aynı olduğunu doğrular.
  - `ProcessCrash_FailsPendingCallAndReleasesLease` *(İnceleme Odağı #1)*: Kiralama aktifken mock adapter'ın yalnızca test amaçlı `debug.crash` komutunu tetikler (veya çağrı ortasında alt süreci sonlandırır), bekleyen RPC çağrısının 2 saniye içinde `AdapterCrashedException` fırlattığını, `leaseManager.ActiveLease == null` olduğunu ve `StartAsync` çağrısının işçiyi temiz biçimde yeniden başlattığını doğrular.

- [ ] **Adım 2: Testlerin başarısız olduğunu doğrulamak için çalıştır**
  Çalıştır: `dotnet test tests/BlackLightProgrammer.Core.Tests --filter FullyQualifiedName~AdapterProcessHostTests`
  Beklenen: FAIL (eksik `AdapterProcessHost` ve `Adapter.Mock`).

- [ ] **Adım 3: `AdapterProcessHost` ve `Adapter.Mock` sınıflarını uygula**
  - `AdapterProcessHost` içinde: alt süreci `RedirectStandardInput/Output/Error = true`, `UseShellExecute = false`, `CreateNoWindow = true` ile başlat; devam eden çağrılar için `ConcurrentDictionary<string, TaskCompletionSource<JsonRpcResponse>>` tut; `JsonRpcLineChannel` kullanan arka plan okuma döngüsüyle yanıtları eşleştir, `capture.frame` bildirimlerinde `CaptureFrameReceived` olayını tetikle ve EOF/süreç çıkışında bekleyen tüm TCS örneklerini `AdapterCrashedException` ile hataya düşürüp `leaseManager.ForceRelease(BrandId)` çağır.
  - `Adapter.Mock` içinde: tam parametre gruplarına sahip 3 gerçekçi sahte model (`MOCK-CC-150W` COM, `MOCK-NFC-75W` FEIG NFC, `MOCK-DALI2-100W` DALI Bus; Çıkış Akımı, 0-10V/DALI Dimleme Eğrisi, Zamanlayıcı Dimleme, NTC/OTP Termal Koruma, CLO, DALI Kısa Adresi) sun ve okuma/yazma sırasında gerçekçi TX/RX hex `capture.frame` bildirimleri üret.

- [ ] **Adım 4: Testlerin geçtiğini doğrulamak için çalıştır**
  Çalıştır: `dotnet test tests/BlackLightProgrammer.Core.Tests --filter FullyQualifiedName~AdapterProcessHostTests`
  Beklenen: PASS (3/3).

- [ ] **Adım 5: Commit**
  Çalıştır: `git add src/BlackLightProgrammer.Core/Services/AdapterProcessHost.cs src/BlackLightProgrammer.Adapter.Mock tests/BlackLightProgrammer.Core.Tests/Services/AdapterProcessHostTests.cs; git commit -m "feat(core,mock): add out-of-process JSON-RPC adapter host and reference mock adapter"`

---

### Görev 5: WPF Ana Uygulama Kabuğu (`BlackLightProgrammer.App` — İngilizce Arayüz, Dinamik Parametreler, Eğriler, Fark Önizleme ve Yakalama Konsolu)

**Dosyalar:**
- Oluştur: `src/BlackLightProgrammer.Core/Services/PortClassificationHelper.cs`
- Oluştur: `src/BlackLightProgrammer.App/Resources/Strings.en-US.xaml`
- Oluştur: `src/BlackLightProgrammer.App/Services/WindowsPortDiscoveryService.cs`
- Oluştur: `src/BlackLightProgrammer.App/Services/AdapterRegistry.cs`
- Oluştur: `src/BlackLightProgrammer.App/Services/AppSettingsService.cs`
- Oluştur: `src/BlackLightProgrammer.App/ViewModels/MainViewModel.cs`
- Oluştur: `src/BlackLightProgrammer.App/ViewModels/DeviceBarViewModel.cs`
- Oluştur: `src/BlackLightProgrammer.App/ViewModels/ParameterEditorViewModel.cs`
- Oluştur: `src/BlackLightProgrammer.App/ViewModels/WriteDiffViewModel.cs`
- Oluştur: `src/BlackLightProgrammer.App/ViewModels/CaptureConsoleViewModel.cs`
- Oluştur: `src/BlackLightProgrammer.App/Views/MainWindow.xaml` ve `.xaml.cs`
- Oluştur: `src/BlackLightProgrammer.App/Views/DynamicParameterPanel.xaml` ve `.xaml.cs`
- Oluştur: `src/BlackLightProgrammer.App/Views/CurvePreviewControl.xaml` ve `.xaml.cs`
- Oluştur: `src/BlackLightProgrammer.App/Views/WriteDiffDialog.xaml` ve `.xaml.cs`
- Oluştur: `src/BlackLightProgrammer.App/Views/CaptureConsoleView.xaml` ve `.xaml.cs`
- Değiştir: `src/BlackLightProgrammer.App/App.xaml` ve `App.xaml.cs`
- Test: `tests/BlackLightProgrammer.Core.Tests/Services/PortClassificationHelperTests.cs`

**Arayüzler:**
- Tüketir: `IAdapterClient`, `AdapterProcessHost`, `TransportLeaseManager`, `PortBindingStore`, `WriteSafetyCoordinator`, tüm `Core.Models` (Görev 2–4).
- Üretir:
  - `PortClassificationHelper.Classify(IReadOnlyList<RawUsbPortDescriptor> rawPorts, IReadOnlyDictionary<string, string> savedBindings)` -> `IReadOnlyList<DevicePortInfo>` (`Core` içinde saf pasif VID/PID + eşleştirme sınıflandırıcısı, sıfır donanım yoklaması).
  - `Adapter.Mock` kayıtlı biçimde temiz başlatılan derlenebilir `win-x64` WPF masaüstü uygulaması (Görev 9'da `Adapter.Sosen` kaydına hazır).
  - `AdapterRegistry.Register(AdapterLaunchSpec spec)` ve `GetOrStartAsync(string brandId)`.
  - `App.xaml` içinde birleştirilmiş, etiketlerin, düğmelerin, durumların ve uyarıların %100'ünü kapsayan `Strings.en-US.xaml` sözlüğü.

- [ ] **Adım 1: `tests/BlackLightProgrammer.Core.Tests/Services/PortClassificationHelperTests.cs` içinde başarısız testleri yaz**
  Doğrula:
  - `Classify_MatchesFtdiVidPidAndSavedBindingsWithoutOpeningPorts`: Sentetik PNP kayıtları (`COM5` üzerinde `VID_0403&PID_6001` FTDI, `VID_0AB1` FEIG OBID) ve kayıtlı `COM5 -> sosen` eşleştirmesi verildiğinde, `PortClassificationHelper.Classify(...)` seri donanıma hiç dokunmadan `COM5` için `TransportKind.SerialCom, SuggestedBrandId = "sosen"` ve FEIG cihazı için `TransportKind.FeigNfc` döndürür.
  - `Classify_UnknownGenericComPort_LeavesBrandNullWithoutProbing`: Kayıtlı eşleştirmesi olmayan genel bir `COM9` portu için `SuggestedBrandId = null` döner.

- [ ] **Adım 2: Testlerin başarısız olduğunu doğrulamak için çalıştır**
  Çalıştır: `dotnet test tests/BlackLightProgrammer.Core.Tests --filter FullyQualifiedName~PortClassificationHelperTests`
  Beklenen: FAIL.

- [ ] **Adım 3: `Strings.en-US.xaml`, servisler, ViewModel'ler ve WPF Görünümlerini uygula**
  - Eski HP `1366x768`+ ekranlara göre tasarlanmış yerleşim (kompakt, net, ağır animasyon yok):
    - **Üst Cihaz Çubuğu:** Aktif Marka açılır listesi (tek tıkla geçiş), Port/Aktarım seçici (COM / FEIG NFC / DALI Bus + kayıtlı Marka eşleştirme rozeti), Bağlan/Kes, Dry-Run anahtarı, Üretici Dosyası İçe Aktar / Dışa Aktar düğmeleri.
    - **Sol Panel:** Aranabilir Model Kataloğu (seri / aktarım rozetlerine göre gruplu).
    - **Orta Panel:** `DriverSchema.Parameters` içinden `Group` alanına göre dinamik üretilen özellik sekmeleri; Numeric (TextBox + Slider + Birim + Min/Max ipucu), Enum (ComboBox), Boolean (CheckBox), ReadOnly rozeti ve `CurvePreviewControl` (hafif yerel WPF `Canvas` + `Polyline` + düzenlenebilir nokta tablosu). Eylem çubuğu: Read Driver, Write Driver (`WriteDiffDialog` açar), Read Programmer, Write Programmer.
    - **Alt Açılır-Kapanır Panel:** Canlı Yakalama Konsolu (`CaptureConsoleView`) — zaman damgalı TX/RX hex çerçeveleri, RPC olayları ve sızan yerel tanılama çıktıları + Günlüğü Kopyala/Kaydet düğmesi.
    - **WriteDiffDialog:** Parametre değişikliklerini (temel değer vs önerilen değer), açık "Force Override (Expert)" onay kutusu işaretlenene kadar Yaz düğmesini devre dışı bırakan model uyuşmazlığı uyarısını, doğrulama hata listesini ve otomatik geri okuma (readback) doğrulama özetini gösterir.

- [ ] **Adım 4: Testleri çalıştır ve `win-x64` WPF derlemesini doğrula**
  Çalıştır: `dotnet build src/BlackLightProgrammer.App/BlackLightProgrammer.App.csproj -c Debug; dotnet test BlackLightProgrammer.sln`
  Beklenen: Derleme 0 hatayla tamamlanır ve tüm testler geçer.

- [ ] **Adım 5: Commit**
  Çalıştır: `git add src/BlackLightProgrammer.App src/BlackLightProgrammer.Core tests/; git commit -m "feat(app): build lightweight English WPF host with dynamic parameter UI, curve viewer, write diff, and capture console"`

---

### Görev 6: REA ile Sosen Derin Tersine Mühendislik Analizi (`docs/re/sosen-programmer3-re.md`)

**Dosyalar:**
- Oluştur: `docs/re/sosen-programmer3-re.md`

**Arayüzler:**
- Tüketir: `SosenProgrammerV2_V02.261104/` içindeki salt okunur yapılar (`SosenProgrammerV2.exe`, `DllExport/bin/Programmer3.dll`, `DllExport/include/SosenProgrammerCodec.h`, `DllExport/include/SosenProgrammerDef.h`, `DllExport/DBase/*`, `DllExport/NtcMappings/*`, `DllExport/OtpMappings/*`, `DllExport/TrMappings/*`, `Config/Config.ini`, `Config/Ffeig.ini`, `Library/CfgSerial.dll`, `Library/CommReadDrv.dll`, `Library/CommWriteDrv.dll`).
- Üretir: Şu bilgileri içeren eksiksiz REA kanıtlı teknik dosya (`docs/re/sosen-programmer3-re.md`):
  1. Gerekli her `Programmer3.dll` dışa aktarılmış fonksiyonu için kesin `stdcall` C/P/Invoke imzaları ve çağrı sırası (`InitW`, `SdkVersion`, `SetCallback1`, `SetCaptureCallback`, `EnumPorts`, `GetPortsCount`, `GetPortName`, `SetPortTypeIndex`, `GetPortTypeIndex`, `SelectPort`, `Connect`, `Disconnect`, `GuidsV3Size`, `GuidsV3GetMdlName`, `GuidsV3GetMdlDescribe`, `GuidsV3GetFileName`, `GuidsV3GetPowerNamed`, `SetModel`, `GetModel`, `GetModel2`, `GetChannelParameter`, `GetChannelParameterStr`, `GetChannelParameterU32`, `SetChannelParameter`, `ReadLedDriver`, `WriteLedDriver`, `ReadProgrammer`, `WriteProgrammer`, `OpenModelFileW`, `SaveModelFile`, `PickValidNtc*`, `PickValidOtp*`).
  2. Kesin parametre anahtarı/ID kataloğu (DALI, Dimming, Timer, NTC, OTP, CLO, Akım, Gerilim dahil `GetChannelParameter*`/`SetChannelParameter` tarafından kabul edilen tüm parametre metinleri/ID'leri).
  3. `SetCallback1` ve `SetCaptureCallback` için kesin geri çağırım (callback) imzaları (`SsCommEvent_*` / ham TX-RX tampon düzeni).
  4. `DBase\*.db` biçim ve şema bulguları (standart SQLite vs `sqlite3mc` şifreli durumu, REA `inspect_sqlite_database` ile okunabiliyorsa tablo adları, `NtcMappings`/`OtpMappings`/`TrMappings` eşleme dosya formatları).
  5. Açık **Gözlemler (REA Evidence ID'leriyle)** vs **Çıkarımlar** vs **Bilinmeyenler** tablosu.

- [ ] **Adım 1: `Programmer3.dll`, `SosenProgrammerV2.exe` ve `DllExport/DBase/*.db` üzerinde REA incelemelerini çalıştır**
  - REA `inspect_pe_imports`, `inspect_native_exports`, `inspect_pe_resources`, `inspect_sqlite_database` (`DBase_N1.db`, `DBase_DALI.db`, `DBase_VD4.db`, `Empty.db`, `log.db` üzerinde) araçlarını kullan.
  - String tablolarını, dışa aktarılan sembol üst verilerini, `DllExport/NtcMappings/*`, `OtpMappings/*`, `TrMappings/*`, `Config/Ffeig.ini` ve `SosenProgrammerV2.exe`'nin `Programmer3.dll` çağrı noktalarını incele (REA araçlarıyla ve eğer Ghidra kurulu değilse Python ile statik PE disassembly/string çıkarımıyla — güven düzeyini/kanıt türünü açıkça etiketleyerek!).
  - Statik olarak belirsiz kalan herhangi bir `Programmer3.dll` imzası veya struct düzeni varsa bunu Bilinmeyenler tablosuna açıkça işle ve Görev 7'deki kontrollü x86 test koşumları (`InitW` + `SdkVersion` + `GuidsV3Size` + `GetModel` + `GetChannelParameterStr`) üzerinden doğrudan doğrula.

- [ ] **Adım 2: `docs/re/sosen-programmer3-re.md` dokümanını yaz**
  Kesin C prototiplerini, P/Invoke C# imzalarını, port tipi indekslerini (COM vs FEIG NFC), parametre anahtarlarını, eşleme dosya formatlarını, REA Evidence ID'lerini ve açık bilinmeyenleri ekle.

- [ ] **Adım 3: Faz 1 gereksinimlerine göre eksiksizliği gözden geçir**
  COM, FEIG NFC, DALI modelleri, tam kanal parametreleri, model dosyaları (`OpenModelFileW`/`SaveModelFile`) ve yakalama (`SetCaptureCallback`) için gereken her dışa aktarımın belgelenmiş bir imzası ve doğrulama planı olduğunu kontrol et.

- [ ] **Adım 4: Commit**
  Çalıştır: `git add docs/re/sosen-programmer3-re.md; git commit -m "docs(re): document Sosen Programmer3.dll API, databases, and protocol findings via REA"`

---

### Görev 7: Bağımsız Sosen Yük Hazırlama ve 32-Bit P/Invoke Köprüsü (`Adapter.Sosen`)

**Dosyalar:**
- Oluştur: `scripts/stage-sosen-vendor.ps1`
- Oluştur: `src/BlackLightProgrammer.Adapter.Sosen/Native/SosenErrorCodes.cs`
- Oluştur: `src/BlackLightProgrammer.Adapter.Sosen/Native/SosenPayloadLocator.cs`
- Oluştur: `src/BlackLightProgrammer.Adapter.Sosen/Native/SosenNativeMethods.cs`
- Oluştur: `src/BlackLightProgrammer.Adapter.Sosen/Native/SosenNativeBridge.cs`
- Test: `tests/BlackLightProgrammer.Adapter.Sosen.Tests/Native/SosenPayloadLocatorTests.cs`
- Test: `tests/BlackLightProgrammer.Adapter.Sosen.Tests/Native/SosenNativeBridgeTests.cs`

**Arayüzler:**
- Tüketir: `docs/re/sosen-programmer3-re.md` (Görev 6), `SosenProgrammerDef.h` kesin hata/olay kodları, `Core.Models`.
- Üretir:
  - `scripts/stage-sosen-vendor.ps1`: kaynak klasörü değiştirmeden asgari Sosen çalışma zamanı yükünü (`DllExport/bin/*.dll`, `Library/feusb.dll`, `DllExport/DBase/*`, `DllExport/NtcMappings/*`, `DllExport/OtpMappings/*`, `DllExport/TrMappings/*`, `Config/Config.ini`, `Config/Ffeig.ini`, `Library/CfgSerial.dll`, `Library/CommReadDrv.dll`, `Library/CommWriteDrv.dll`) `vendors/sosen/` içine kopyalar.
  - `SosenErrorCodes.DescribeError(int code)` ve `DescribeEvent(int code)`: `9000–9999` ve `8000–8999` kodlarını kapsar.
  - `SosenPayloadLocator.Validate(string payloadRoot)`: `PayloadValidationResult(bool IsValid, string NormalizedRoot, IReadOnlyList<string> MissingFiles)` döndürür.
  - `SosenNativeBridge : IDisposable`:
    - `SosenInitResult Initialize(string payloadRoot)` (`SetDllDirectoryW` ile `payloadRoot` yolunu ayarlar, `SosenProgrammerV3InitW` çağırır, `SetCallback1` ve `SetCaptureCallback` delegelerini GC'ye sabitlenmiş biçimde kaydeder).
    - `string GetSdkVersion()`
    - `IReadOnlyList<SosenModelEntry> ListCatalogModels()`
    - `IReadOnlyList<SosenPortEntry> EnumeratePorts(int portTypeIndex)`
    - `bool SelectModel(string modelName)`
    - `string? GetParameterString(int channel, string key)` / `uint? GetParameterU32(int channel, string key)` / `int SetParameter(int channel, string key, string value)` (kesin imzalar Görev 6 RE dosyasına göre netleştirilir!).

- [ ] **Adım 1: `scripts/stage-sosen-vendor.ps1` betiğini yaz ve `vendors/sosen/` klasörünü oluşturmak için çalıştır**
  Çalıştır: `powershell -ExecutionPolicy Bypass -File scripts/stage-sosen-vendor.ps1`
  Beklenen: `vendors/sosen/Programmer3.dll`, `vendors/sosen/sqlite3mc.dll`, `vendors/sosen/DBase/` ve eşleme klasörleri oluşur; orijinal `SosenProgrammerV2_V02.261104/` klasörüne dokunulmaz.

- [ ] **Adım 2: `tests/BlackLightProgrammer.Adapter.Sosen.Tests/Native/` içinde başarısız x86 testlerini yaz**
  Doğrula:
  - `MissingRequiredDll_ReturnsActionableDiagnostics` *(İnceleme Odağı #4)*: Boş bir geçici klasörde `SosenPayloadLocator.Validate` çağrısı `IsValid = false` döner ve `MissingFiles` içinde `"Programmer3.dll"` ile `"sqlite3mc.dll"` dosyalarını listeler.
  - `UnicodePayloadPath_PreservesUtf16PathForInitW` *(İnceleme Odağı #4)*: Türkçe Unicode karakterler içeren bir klasör yolunu (ör. `Örnek_Şube`) doğrularken tam UTF-16 metni ANSI bozulması olmadan korur.
  - `ErrorCodes_MatchHeaderDefinitions`: `DescribeError(9007)` `"InvalidCrc"` içerir, `DescribeEvent(8013)` `"LedDriverReadSucceed"` içerir.
  - `LiveDllSmoke_InitAndLoadModelCatalog_WithoutHardware`: `SosenNativeBridge` sınıfını hazırlanmış `vendors/sosen/` üzerinde başlatır; `GetSdkVersion()` boş değildir, `ListCatalogModels().Count > 0` olur ve çökme veya istisna olmadan en az bir DALI/standart Sosen modeli içerir!

- [ ] **Adım 3: x86 testlerinin başarısız olduğunu doğrulamak için çalıştır**
  Çalıştır: `dotnet test tests/BlackLightProgrammer.Adapter.Sosen.Tests`
  Beklenen: FAIL (eksik yerel köprü sınıfları).

- [ ] **Adım 4: `SosenErrorCodes`, `SosenPayloadLocator`, `SosenNativeMethods` ve `SosenNativeBridge` sınıflarını uygula**
  `SetCallback1` veya `SetCaptureCallback` içine geçirilen delegelerin GC tarafından toplanmaması için yönetilmeyen callback delegelerini `SosenNativeBridge` örneğinin ömrü boyunca sınıf alanlarında sabit tut (`GC.KeepAlive` / alan referansı). `SetCaptureCallback` üzerinden gelen tüm paketleri yönetilen `event EventHandler<CaptureFrameEntry>? RawFrameCaptured` olayına yönlendir.

- [ ] **Adım 5: x86 testlerini çalıştır (gerçek `Programmer3.dll` çevrimdışı katalog duman testi dahil!)**
  Çalıştır: `dotnet test tests/BlackLightProgrammer.Adapter.Sosen.Tests`
  Beklenen: PASS (gerçek `Programmer3.dll` başlatma ve katalog listeleme dahil tüm testler yeşil!).

- [ ] **Adım 6: Commit**
  Çalıştır: `git add scripts/stage-sosen-vendor.ps1 src/BlackLightProgrammer.Adapter.Sosen/Native tests/BlackLightProgrammer.Adapter.Sosen.Tests/Native; git commit -m "feat(sosen): add standalone payload staging and verified 32-bit Programmer3.dll P/Invoke bridge"`

---

### Görev 8: Tam Özellikli Sosen JSON-RPC Adapter İşçisi (`Adapter.Sosen` — Tüm Özellikler, COM/NFC/DALI, Dosya G/Ç ve Yakalama)

**Dosyalar:**
- Oluştur: `src/BlackLightProgrammer.Adapter.Sosen/Mapping/SosenSchemaMapper.cs`
- Oluştur: `src/BlackLightProgrammer.Adapter.Sosen/SosenAdapterServer.cs`
- Oluştur: `src/BlackLightProgrammer.Adapter.Sosen/Program.cs`
- Test: `tests/BlackLightProgrammer.Adapter.Sosen.Tests/Mapping/SosenSchemaMapperTests.cs`
- Test: `tests/BlackLightProgrammer.Core.Tests/Integration/SosenAdapterIpcTests.cs`

**Arayüzler:**
- Tüketir: `SosenNativeBridge` (Görev 7), `JsonRpcLineChannel`, `Core.Models`, `AdapterProcessHost` (Görev 2–4).
- Üretir:
  - `SosenSchemaMapper.BuildSchemaForModel(SosenNativeBridge bridge, string modelName)` -> `DriverSchema`: o Sosen modeli tarafından desteklenen her parametreyi (Çıkış Akımı, Gerilim, Dimleme Eğrisi, Zamanlayıcı Dimleme, `PickValidNtc*`/`PickValidOtp*` kullanan NTC/OTP Termal Koruma, CLO, DALI serisi modellerde DALI parametreleri, Kanal sayısı, Salt-Okunur bilgiler) kapsar.
  - `SosenAdapterServer`: tam JSON-RPC metot sözleşmesini uygular (`adapter.getCapabilities`, hem COM hem FEIG NFC port tipleri için `listPorts`, `listModels`, `getModelSchema`, `connect`, `disconnect`, `readDriver`, `writeDriver`, `readProgrammer`, `writeProgrammer`, `OpenModelFileW` üzerinden `importVendorFile`, `SaveModelFile` üzerinden `exportVendorFile`, Dry-Run modu ve `SetCaptureCallback` kaynaklı canlı `capture.frame` bildirimleri).
  - `Program.cs`: yönetilen herhangi bir konsol çıktısını `stderr` akışına yönlendirirken C# `Console.Out` akışını yalnızca `JsonRpcLineChannel` üzerinden `"BLP-RPC:"` çerçeveleri yazacak şekilde izole eder.

- [ ] **Adım 1: Başarısız birim ve çapraz bit (`win-x64` host -> `win-x86` Sosen işçisi) IPC testlerini yaz**
  `SosenSchemaMapperTests.cs` içinde:
  - `BuildSchema_RealSosenModel_ExposesFullFeatureGroupsNotOnlyBasicDimming`: Hazırlanmış `vendors/sosen/` içinden gerçek bir Sosen modeli seçer ve dönen `DriverSchema.Parameters` listesinin geçerli min/max sınırlarıyla birlikte Çıkış Akımı + en az 2 gelişmiş özellik grubunu (ör. Dimming/Timer/Thermal/DALI) içerdiğini doğrular.
  - `SaveAndOpenModelFile_RoundTripsEditedCurrent`: Bellekte çıkış akımını düzenler, `SaveModelFile` ile geçici bir dosyaya kaydeder, `OpenModelFileW` ile geri yükler ve düzenlenen değerin korunduğunu doğrular.
  `SosenAdapterIpcTests.cs` içinde:
  - `Win64Host_To_Win86SosenWorker_LoadsCapabilitiesModelsAndDryRunWrite`: 64-bit `Core.Tests` çalıştırıcısından `AdapterProcessHost` aracılığıyla derlenmiş 32-bit `BlackLightProgrammer.Adapter.Sosen.exe` dosyasını başlatır, `GetCapabilitiesAsync()` (`BrandId == "sosen"`, `SerialCom` + `FeigNfc` + `DaliBus` destekli) yanıtını doğrular, gerçek modelleri (`Count > 0`) çeker, gerçek bir model şeması yükler ve sıfır donanımla `WriteSafetyCoordinator` üzerinden temiz bir Dry-Run yazma yürütür!

- [ ] **Adım 2: Testlerin başarısız olduğunu doğrulamak için çalıştır**
  Çalıştır: `dotnet test tests/BlackLightProgrammer.Adapter.Sosen.Tests --filter FullyQualifiedName~SosenSchemaMapperTests; dotnet test tests/BlackLightProgrammer.Core.Tests --filter FullyQualifiedName~SosenAdapterIpcTests`
  Beklenen: FAIL.

- [ ] **Adım 3: `SosenSchemaMapper`, `SosenAdapterServer` ve `Program.cs` dosyalarını uygula**
  Her `SetChannelParameter` / `WriteLedDriver` / `WriteProgrammer` çağrısının önce `dryRun` durumunu kontrol ettiğinden (Dry-Run modunda donanım yazma API'lerini çağırmadan simüle edilmiş `capture.frame` özet kayıtları ürettiğinden) ve tüm yerel çağrıları `SosenErrorCodes` kullanan temiz hata çevirisiyle sardığından emin ol.

- [ ] **Adım 4: Tam x86 + x64 süreçler arası test paketlerini çalıştır**
  Çalıştır: `dotnet build BlackLightProgrammer.sln; dotnet test BlackLightProgrammer.sln`
  Beklenen: PASS (tüm birim ve çapraz-bit IPC entegrasyon testleri yeşil!).

- [ ] **Adım 5: Commit**
  Çalıştır: `git add src/BlackLightProgrammer.Adapter.Sosen tests/; git commit -m "feat(sosen): implement full 32-bit JSON-RPC Sosen adapter with schema mapping, model file I/O, and capture"`

---

### Görev 9: Ana Uygulama Entegrasyonu, Bağımsız Self-Contained Paketleme ve İş Yeri Test Kontrol Listesi

**Dosyalar:**
- Değiştir: `src/BlackLightProgrammer.App/Services/AdapterRegistry.cs`
- Oluştur: `scripts/publish-standalone.ps1`
- Oluştur: `docs/testing/sosen-workplace-checklist.md`

**Arayüzler:**
- Tüketir: `BlackLightProgrammer.App` (Görev 5), `Adapter.Sosen` (Görev 8), `scripts/stage-sosen-vendor.ps1` (Görev 7).
- Üretir:
  - `AdapterRegistry`: hem `sosen` (`adapters/sosen/BlackLightProgrammer.Adapter.Sosen.exe` ve `vendors/sosen/` yüküne işaret eden) hem de `mock` (geliştirme/dry-run referans adapter'ı) kayıtlarını ekler.
  - `scripts/publish-standalone.ps1`: şunları içeren tamamen bağımsız `dist/BlackLightProgrammer/` klasörünü üretir:
    - Self-contained `win-x64` `BlackLightProgrammer.App.exe`
    - Self-contained `win-x86` `adapters/sosen/BlackLightProgrammer.Adapter.Sosen.exe`
    - Self-contained `win-x64` `adapters/mock/BlackLightProgrammer.Adapter.Mock.exe`
    - Hazırlanmış `vendors/sosen/` çalışma zamanı yükü (`SosenProgrammerV2_V02.261104/` içinden kopyalanmış).
  - `docs/testing/sosen-workplace-checklist.md`: iş yerindeki HP bilgisayar için adım adım canlı donanım doğrulama protokolü (COM port eşleştirme -> salt okunur sürücü testi -> yakalama günlüğü incelemesi -> Dry-Run fark kontrolü -> tek mA yazma + otomatik geri okuma doğrulaması -> NFC testi -> DALI sürücü testi).

- [ ] **Adım 1: Göreli yol çözümlemesiyle `AdapterRegistry.cs` içinde `Adapter.Sosen` kaydını ekle**
  Uygulamanın hem geliştirme hem de bağımsız `dist/` dağıtımında birebir aynı çalışması için `adapters/sosen/BlackLightProgrammer.Adapter.Sosen.exe` ve `vendors/sosen/` yollarını `AppContext.BaseDirectory` üzerinden çöz (`dotnet run` ile çalışırken solution derleme çıktısına düşen geliştirme yedeğiyle birlikte).

- [ ] **Adım 2: `scripts/publish-standalone.ps1` betiğini yaz ve tam bağımsız yayınlamayı (publish) çalıştır**
  `App` (`-r win-x64 --self-contained true`), `Adapter.Sosen` (`-r win-x86 --self-contained true`), `Adapter.Mock` (`-r win-x64 --self-contained true`) projelerini yayınla ve `vendors/sosen/` yükünü `dist/BlackLightProgrammer/` içine yerleştir.
  Çalıştır: `powershell -ExecutionPolicy Bypass -File scripts/publish-standalone.ps1`
  Beklenen: `dist/BlackLightProgrammer/BlackLightProgrammer.App.exe`, `dist/BlackLightProgrammer/adapters/sosen/BlackLightProgrammer.Adapter.Sosen.exe` ve `dist/BlackLightProgrammer/vendors/sosen/Programmer3.dll` dosyalarının tümü mevcuttur.

- [ ] **Adım 3: Yayınlanan bağımsız `Adapter.Sosen.exe` üzerinde duman testi yap ve tüm test paketini çalıştır**
  `dist/BlackLightProgrammer/adapters/sosen/BlackLightProgrammer.Adapter.Sosen.exe` (ortam değişkeni `SOSEN_VENDOR_ROOT=dist/BlackLightProgrammer/vendors/sosen`) içine `BLP-RPC:` `adapter.getCapabilities` + `adapter.listModels` JSON-RPC isteği yönlendirip geçerli JSON-RPC yanıtlarını ve çıkış kodu 0'ı doğrula; ardından `dotnet test BlackLightProgrammer.sln` çalıştır.
  Beklenen: Bağımsız işçi gerçek Sosen yeteneklerini ve modellerini döndürür; tüm `dotnet test` test paketleri geçer.

- [ ] **Adım 4: `docs/testing/sosen-workplace-checklist.md` dokümanını yaz**
  Herhangi bir parametre veya donanım modeli beklenmedik davranırsa Yakalama Konsolu günlüklerinin nasıl dışa aktarılacağı da dahil olmak üzere iş yerindeki eski 64-bit HP bilgisayarda uygulanacak kesin güvenli test sırasını belgele.

- [ ] **Adım 5: Commit**
  Çalıştır: `git add src/BlackLightProgrammer.App/Services/AdapterRegistry.cs scripts/publish-standalone.ps1 docs/testing/sosen-workplace-checklist.md; git commit -m "feat(dist): wire Sosen adapter into WPF host and add standalone win-x64/win-x86 publish pipeline"`
