using System.Globalization;
using System.IO;
using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using BlackLightProgrammer.App.Services;
using BlackLightProgrammer.App.ViewModels;
using BlackLightProgrammer.App.Views;
using BlackLightProgrammer.Core.Models;
using BlackLightProgrammer.Core.Services;
using Xunit;

namespace BlackLightProgrammer.App.Tests;

public sealed class AppStartupAndLocalizationTests : IDisposable
{
    private readonly string _tempRoot;

    public AppStartupAndLocalizationTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), "blp-app-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempRoot);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempRoot))
            {
                Directory.Delete(_tempRoot, recursive: true);
            }
        }
        catch
        {
            // Ignore transient cleanup failure in temp root.
        }
    }

    [Fact]
    public void CaptureConsoleViewModel_ConstructsAndFiltersCleanly()
    {
        RunOnStaThread(() =>
        {
            EnsureWpfAppInitialized();

            var vm = new CaptureConsoleViewModel(action => action());
            vm.AppendDiagnostic("sosen", "info line", isError: false);
            vm.AppendDiagnostic("sosen", "error line", isError: true);

            Assert.Equal(2, vm.TotalCount);
            Assert.Equal(1, vm.ErrorCount);
            Assert.Equal(2, vm.FilteredCount);

            var errorFilter = vm.DirectionFilters.First(f => f.Direction == CaptureDirection.Error);
            vm.SelectedDirectionFilter = errorFilter;
            Assert.Equal(1, vm.FilteredCount);

            LocalizationService.ApplyLanguage(LocalizationService.TurkishCode);
            vm.RefreshLocalization();
            Assert.Equal(CaptureDirection.Error, vm.SelectedDirectionFilter?.Direction);

            LocalizationService.ApplyLanguage(LocalizationService.EnglishCode);
            vm.RefreshLocalization();
        });
    }

    [Fact]
    public void LocalizationService_TranslatesHybridGroupsAndParameters()
    {
        var originalCode = LocalizationService.CurrentLanguageCode;
        try
        {
            LocalizationService.ApplyLanguage(LocalizationService.TurkishCode);

            Assert.Equal("Çıkış", LocalizationService.TranslateGroupName("Output"));
            Assert.Equal("CLO", LocalizationService.TranslateGroupName("CLO"));
            Assert.Equal("DALI", LocalizationService.TranslateGroupName("DALI"));
            Assert.Equal("Çıkış Akımı", LocalizationService.TranslateParameterLabel("output_current_ma", "Output Current"));
            Assert.Equal("Kademe 3 Süre", LocalizationService.TranslateParameterLabel("timer_stage_3_hours", "Stage 3 Duration"));

            LocalizationService.ApplyLanguage(LocalizationService.EnglishCode);
            Assert.Equal("Output", LocalizationService.TranslateGroupName("Output"));
            Assert.Equal("Output Current", LocalizationService.TranslateParameterLabel("output_current_ma", "Output Current"));
        }
        finally
        {
            LocalizationService.ApplyLanguage(originalCode);
        }
    }

    [Fact]
    public void ParameterEditor_T4tpModeSwitchAndPartialProgramming_UpdatesVisibleGroupsAndSnapshot()
    {
        RunOnStaThread(() =>
        {
            EnsureWpfAppInitialized();
            LocalizationService.ApplyLanguage(LocalizationService.TurkishCode);

            try
            {
                var schema = new DriverSchema(
                    BrandId: "t4tp",
                    ModelId: "AM52320",
                    ModelName: "IT 0-10 150/100-277/1A05 P67 E",
                    SupportedTransports: [TransportKind.SerialCom],
                    Parameters:
                    [
                        new ParameterDescriptor("opmode", "Operating Mode", "Operating Mode", ParameterKind.Enum, null, null, null, null,
                            ["Adjustable Dimming", "PWM Dimming", "AstroDIM(Timer)+Override"], false, ParameterValue.FromEnum("Adjustable Dimming")),
                        new ParameterDescriptor("cur.0", "Current", "Output Current", ParameterKind.Numeric, "mA", 70, 1050, 1, null, false, ParameterValue.FromNumber(700)),
                        new ParameterDescriptor("cur.u0", "Voltage", "Output Current", ParameterKind.Numeric, "V", 72, 214, 0.1, null, false, ParameterValue.FromNumber(72)),
                        new ParameterDescriptor("clm.en", "Enable", "Constant Lumen", ParameterKind.Boolean, null, null, null, null, null, false, ParameterValue.FromBool(false)),
                        new ParameterDescriptor("ast.l1", "Output Level 1", "AstroDIM", ParameterKind.Numeric, "%", 10, 100, 1, null, false, ParameterValue.FromNumber(100)),
                        new ParameterDescriptor("ajdim.xv", "X Point Voltage", "Adjustable DIM", ParameterKind.Numeric, "V", 0, 10, 0.01, null, false, ParameterValue.FromNumber(1)),
                        new ParameterDescriptor("pwmdim.logic", "Dimming Logic", "PWM DIM", ParameterKind.Enum, null, null, null, null,
                            ["Negative", "Positive"], false, ParameterValue.FromEnum("Positive")),
                        new ParameterDescriptor("rated_power_w", "Rated Power", "Device Info", ParameterKind.ReadOnly, "W", null, null, null, null, true, ParameterValue.FromReadOnly("150"))
                    ])
                {
                    ModeControllerParameterKey = "opmode",
                    ModeControllerFeatureCode = "om",
                    ModeControllerSupportsPartialProgramming = true,
                    ModeControllerDefaultProgrammed = true,
                    ModeControllerLockProgramming = false,
                    ModeControllerDependentFeatureCodes = ["ajdim", "ast", "pwmdim"],
                    GroupMetadata =
                    [
                        new ParameterGroupMetadata("Output Current", "cur", false, ["Adjustable Dimming", "PWM Dimming", "AstroDIM(Timer)+Override"], true, true, false, null),
                        new ParameterGroupMetadata("Constant Lumen", "clm", false, ["Adjustable Dimming", "PWM Dimming", "AstroDIM(Timer)+Override"], true, true, false, null),
                        new ParameterGroupMetadata("AstroDIM", "ast", true, ["AstroDIM(Timer)+Override"], true, true, false, null),
                        new ParameterGroupMetadata("Adjustable DIM", "ajdim", true, ["Adjustable Dimming", "AstroDIM(Timer)+Override"], true, true, false, ["ajdim", "pwmdim"]),
                        new ParameterGroupMetadata("PWM DIM", "pwmdim", true, ["PWM Dimming"], true, true, false, ["ajdim", "pwmdim"]),
                        new ParameterGroupMetadata("Device Info", null, false, null, false, true, false, null)
                    ]
                };

                var editor = new ParameterEditorViewModel();
                editor.LoadSchema(schema);

                Assert.True(editor.HasPinnedModeController);
                Assert.True(editor.SupportsPartialProgramming);
                Assert.DoesNotContain(editor.Groups, g => g.GroupName == "Operating Mode");
                Assert.Equal(
                    ["Output Current", "Constant Lumen", "Adjustable DIM", "Device Info"],
                    editor.Groups.Select(g => g.GroupName).ToArray());
                Assert.Equal("Output Current", editor.SelectedGroup?.GroupName);
                Assert.Contains("150 W", editor.ModelSummaryText);
                Assert.Contains("70–1050 mA", editor.ModelSummaryText);
                Assert.Contains("72–214 V", editor.ModelSummaryText);

                // Select Adjustable DIM, then switch Operating Mode -> PWM Dimming: tab swaps to PWM DIM automatically.
                editor.SelectedGroup = editor.Groups.Single(g => g.GroupName == "Adjustable DIM");
                editor.ModeControllerParameter!.SelectedEnumOption = "PWM Dimming";
                Assert.Equal(
                    ["Output Current", "Constant Lumen", "PWM DIM", "Device Info"],
                    editor.Groups.Select(g => g.GroupName).ToArray());
                Assert.Equal("PWM DIM", editor.SelectedGroup?.GroupName);

                // Switch to AstroDIM(Timer)+Override: both AstroDIM and Adjustable DIM appear.
                editor.ModeControllerParameter.SelectedEnumOption = "AstroDIM(Timer)+Override";
                Assert.Equal(
                    ["Output Current", "Constant Lumen", "AstroDIM", "Adjustable DIM", "Device Info"],
                    editor.Groups.Select(g => g.GroupName).ToArray());

                // Unchecking Adjustable DIM also unchecks dependent Operating Mode (om) and enables partial programming.
                var ajdimGroup = editor.Groups.Single(g => g.GroupName == "Adjustable DIM");
                ajdimGroup.IsProgrammed = false;
                Assert.False(editor.IsModeControllerProgrammed);
                Assert.True(editor.IsPartialProgrammingActive);

                // Modifying a parameter inside an unchecked category does not inflate ModifiedCount.
                var beforeModCount = editor.ModifiedCount;
                ajdimGroup.Parameters.Single(p => p.Key == "ajdim.xv").NumberValue = 2.5;
                Assert.Equal(beforeModCount, editor.ModifiedCount);

                // Quick shortcut: Output Current Only.
                editor.SelectOnlyOutputCurrentCommand.Execute(null);
                Assert.Equal("Output Current", editor.SelectedGroup?.GroupName);
                var partialSnap = editor.BuildProposedSnapshot();
                Assert.NotNull(partialSnap.SelectedProgrammingFeatures);
                Assert.Equal(["cur"], partialSnap.SelectedProgrammingFeatures);

                // Select All restores full programming (SelectedProgrammingFeatures == null fast path).
                editor.SelectAllProgrammingFeaturesCommand.Execute(null);
                Assert.False(editor.IsPartialProgrammingActive);
                var fullSnap = editor.BuildProposedSnapshot();
                Assert.Null(fullSnap.SelectedProgrammingFeatures);

                // Importing a snapshot with partial programming restores checkbox states cleanly.
                var imported = fullSnap with { SelectedProgrammingFeatures = ["cur", "clm"] };
                editor.ApplySnapshot(imported, setAsLiveBaseline: false, baselineDescription: "import.osrtup");
                Assert.False(editor.IsModeControllerProgrammed);
                Assert.True(editor.Groups.Single(g => g.GroupName == "Output Current").IsProgrammed);
                Assert.True(editor.Groups.Single(g => g.GroupName == "Constant Lumen").IsProgrammed);
                Assert.False(editor.Groups.Single(g => g.GroupName == "AstroDIM").IsProgrammed);
                Assert.False(editor.Groups.Single(g => g.GroupName == "Adjustable DIM").IsProgrammed);
            }
            finally
            {
                LocalizationService.ApplyLanguage(LocalizationService.EnglishCode);
            }
        });
    }

    [Fact]
    public void MainViewModelAndMainWindow_ConstructInitializeAndSwitchLanguageOnStaThread()
    {
        RunOnStaThread(() =>
        {
            EnsureWpfAppInitialized();
            LocalizationService.ApplyLanguage(LocalizationService.TurkishCode);

            var settingsService = new AppSettingsService(_tempRoot);
            var initialSettings = settingsService.Load();
            var portBindingStore = new PortBindingStore(settingsService.PortBindingsFilePath);
            var leaseManager = new TransportLeaseManager();
            var portDiscoveryService = new WindowsPortDiscoveryService(portBindingStore);
            var adapterRegistry = new AdapterRegistry(leaseManager);
            var writeSafetyCoordinator = new WriteSafetyCoordinator();

            var vm = new MainViewModel(
                settingsService,
                portBindingStore,
                leaseManager,
                portDiscoveryService,
                adapterRegistry,
                writeSafetyCoordinator);

            vm.InitializeAsync().GetAwaiter().GetResult();

            var window = new MainWindow(vm, initialSettings);
            try
            {
                Assert.NotNull(vm.SelectedLanguage);
                Assert.Equal(LocalizationService.TurkishCode, LocalizationService.CurrentLanguageCode);

                // Verify monochrome vector icon resources resolve cleanly.
                Assert.NotNull(Application.Current.TryFindResource("Icon_Import"));
                Assert.NotNull(Application.Current.TryFindResource("Icon_Export"));
                Assert.NotNull(Application.Current.TryFindResource("Icon_Settings"));
                Assert.NotNull(Application.Current.TryFindResource("Icon_ReadDriver"));
                Assert.NotNull(Application.Current.TryFindResource("Icon_WriteDriver"));
                Assert.NotNull(Application.Current.TryFindResource("Icon_Verify"));
                Assert.NotNull(Application.Current.TryFindResource("Icon_CheckCircle"));
                Assert.NotNull(Application.Current.TryFindResource("Icon_AlertTriangle"));

                // Brand-less lazy startup: 0 adapter processes spawned, brand selector hidden by default.
                Assert.Equal(0, adapterRegistry.ActiveHostCount);
                Assert.False(vm.AllowManualBrandSelection);
                Assert.False(vm.DeviceBar.ShowBrandSelector);
                Assert.True(vm.AutoConnectSingleProgrammer);

                // Direct write is primary by default (ConfirmBeforeWrite = false, audio feedback = true).
                Assert.False(vm.ConfirmBeforeWrite);
                Assert.True(vm.PlaySoundOnWriteComplete);
                Assert.Equal("Sürücüye Yaz", vm.WriteDriverButtonText);

                // Verify layout measurement succeeds cleanly at minimum width (1024px) in Turkish.
                window.Measure(new Size(1024, 720));
                window.Arrange(new Rect(0, 0, 1024, 720));
                window.UpdateLayout();

                // Exercise live language switch both ways after MainWindow bindings are hooked.
                LocalizationService.ApplyLanguage(LocalizationService.EnglishCode);
                Assert.Equal("Write Driver", vm.WriteDriverButtonText);

                vm.ConfirmBeforeWrite = true;
                Assert.Equal("Write Driver...", vm.WriteDriverButtonText);

                LocalizationService.ApplyLanguage(LocalizationService.TurkishCode);
                Assert.Equal("Sürücüye Yaz...", vm.WriteDriverButtonText);

                vm.ConfirmBeforeWrite = false;
                Assert.Equal("Sürücüye Yaz", vm.WriteDriverButtonText);
            }
            finally
            {
                window.Close();
                vm.DisposeAsync().AsTask().GetAwaiter().GetResult();
                LocalizationService.ApplyLanguage(LocalizationService.EnglishCode);
            }
        });
    }

    [Fact]
    public async Task DeviceRouterService_ClassifiesProbedHardwareAndCachesSessionMatches()
    {
        var fakeProbe = new FakeSerialPortProbe(new Dictionary<string, ProgrammerHardwareKind>(StringComparer.OrdinalIgnoreCase)
        {
            ["COM4"] = ProgrammerHardwareKind.InventronicsPrgMul2,
            ["COM7"] = ProgrammerHardwareKind.SosenCom,
            ["COM1"] = ProgrammerHardwareKind.Unknown
        });

        var router = new DeviceRouterService(fakeProbe);
        var passive = new List<DevicePortInfo>
        {
            new("COM1", "Communications Port (COM1)", TransportKind.SerialCom, null, null, null),
            new("COM4", "USB Serial Port (COM4)", TransportKind.SerialCom, "VID_0403&PID_6001", null, null),
            new("COM7", "USB Serial Port (COM7)", TransportKind.SerialCom, "VID_0403&PID_6001", null, null),
            new("FEIG-USB-0", "FEIG OBID", TransportKind.FeigNfc, "VID_0AB1&PID_0002", null, null)
        };

        var probed = await router.DiscoverAndProbePortsAsync(passive, connectedPortId: null, forceReprobeUnconnected: true);

        Assert.Equal(4, probed.Count);
        Assert.False(probed.Single(p => p.Port.PortId == "COM1").IsConfirmedProgrammer);
        Assert.Equal(ProgrammerHardwareKind.InventronicsPrgMul2, probed.Single(p => p.Port.PortId == "COM4").HardwareKind);
        Assert.Equal(ProgrammerHardwareKind.SosenCom, probed.Single(p => p.Port.PortId == "COM7").HardwareKind);
        Assert.Equal(ProgrammerHardwareKind.FeigNfc, probed.Single(p => p.Port.PortId == "FEIG-USB-0").HardwareKind);
        Assert.Contains("tridonic", probed.Single(p => p.Port.PortId == "FEIG-USB-0").CandidateBrandIds);

        // Connected COM4 is not re-probed when hot-plug refresh runs.
        var beforeCalls = fakeProbe.ProbeCount;
        _ = await router.DiscoverAndProbePortsAsync(passive, connectedPortId: "COM4", forceReprobeUnconnected: false);
        Assert.Equal(beforeCalls, fakeProbe.ProbeCount);

        // Remembered brand moves to front of candidates on shared PRG-MUL2 port.
        router.RememberMatchedBrand("COM4", "t4tp");
        var ordered = router.GetOrderedCandidates(probed.Single(p => p.Port.PortId == "COM4"), ["sosen", "t4tp", "multiprog"]);
        Assert.Equal(["t4tp", "multiprog"], ordered);
    }

    [Fact]
    public void SerialProgrammerProbe_ValidatesPrgMul2AndSosenResponseFrames()
    {
        // Valid PRG-MUL2 response: 3A F1 00 01 A5 97 0D 0A (checksum = (0xF1+0x00+0x01+0xA5)&0xFF = 0x97)
        Assert.True(SerialProgrammerProbe.IsValidPrgMul2Response([0x3A, 0xF1, 0x00, 0x01, 0xA5, 0x97, 0x0D, 0x0A]));
        // Half-duplex echo followed by real PRG-MUL2 response
        Assert.True(SerialProgrammerProbe.IsValidPrgMul2Response([
            0x3A, 0xF0, 0x00, 0x01, 0xF0, 0xE1, 0x0D, 0x0A,
            0x3A, 0xF1, 0x00, 0x01, 0xA5, 0x97, 0x0D, 0x0A
        ]));
        // Echo alone must be rejected
        Assert.False(SerialProgrammerProbe.IsValidPrgMul2Response([0x3A, 0xF0, 0x00, 0x01, 0xF0, 0xE1, 0x0D, 0x0A]));
        // Bad checksum rejected
        Assert.False(SerialProgrammerProbe.IsValidPrgMul2Response([0x3A, 0xF1, 0x00, 0x01, 0xA5, 0x00, 0x0D, 0x0A]));

        // Valid Sosen ping responses: legacy FF 01 FF 20 ... and V11 FF 00 60 60 ...
        Assert.True(SerialProgrammerProbe.IsValidSosenResponse([0xFF, 0x01, 0xFF, 0x20, 0xD1, 0x24]));
        Assert.True(SerialProgrammerProbe.IsValidSosenResponse([0xFF, 0x00, 0x60, 0x60, 0xD1, 0x24]));
        Assert.False(SerialProgrammerProbe.IsValidSosenResponse([0x00, 0x01, 0x02, 0x03, 0x04, 0x05]));

        // Real hardware PRG-MUL2 version reply observed on COM5: 3A F0 00 01 A0 91 0D 0A
        Assert.True(SerialProgrammerProbe.IsValidPrgMul2Response([0x3A, 0xF0, 0x00, 0x01, 0xA0, 0x91, 0x0D, 0x0A]));
        // Real hardware PRG-MUL2 version reply preceded by half-duplex TX echo
        Assert.True(SerialProgrammerProbe.IsValidPrgMul2Response([
            0x3A, 0xF0, 0x00, 0x01, 0xF0, 0xE1, 0x0D, 0x0A,
            0x3A, 0xF0, 0x00, 0x01, 0xA0, 0x91, 0x0D, 0x0A
        ]));
        // PRG-MUL2 bus select (0x22) and Dx2 Bank 0 select (0x52) ACK frames
        Assert.True(SerialProgrammerProbe.IsValidPrgMul2AckFrame([0x3A, 0x22, 0x00, 0x01, 0x55, 0x78, 0x0D, 0x0A], 0x22));
        Assert.True(SerialProgrammerProbe.IsValidPrgMul2AckFrame([0x3A, 0x52, 0x00, 0x01, 0x55, 0xA8, 0x0D, 0x0A], 0x52));
        Assert.False(SerialProgrammerProbe.IsValidPrgMul2AckFrame([0x3A, 0x52, 0x00, 0x01, 0xAA, 0xFD, 0x0D, 0x0A], 0x52));

        // Stage 1 Dx2 hint routes T4TP first (skipping Sosen & MultiProg)
        var t4tpPrg = DeviceRouterService.BuildComResultFromHint(
            new DevicePortInfo("COM5", "COM5", TransportKind.SerialCom, null, null, null),
            ProgrammerHardwareKind.InventronicsPrgMul2T4tp);
        Assert.True(t4tpPrg.IsConfirmedProgrammer);
        Assert.Equal(["t4tp", "multiprog"], t4tpPrg.CandidateBrandIds);
        Assert.Equal("Inventronics Programmer (T4TP)", t4tpPrg.FriendlyProgrammerLabel);

        var genericInv = DeviceRouterService.BuildComResultFromHint(
            new DevicePortInfo("COM5", "COM5", TransportKind.SerialCom, null, null, null),
            ProgrammerHardwareKind.InventronicsPrgMul2);
        Assert.Equal("Inventronics Programmer", genericInv.FriendlyProgrammerLabel);

        // Unified active programmer badge formatting
        Assert.Equal("Sosen", VendorFileExtensionRouter.FormatActiveProgrammerBadge("sosen"));
        Assert.Equal("Inventronics", VendorFileExtensionRouter.FormatActiveProgrammerBadge(null, ProgrammerHardwareKind.InventronicsPrgMul2));
        Assert.Equal("Inventronics (T4TP)", VendorFileExtensionRouter.FormatActiveProgrammerBadge("t4tp"));
        Assert.Equal("Inventronics (Multi-Prog)", VendorFileExtensionRouter.FormatActiveProgrammerBadge("multiprog"));
        Assert.Equal("Tridonic", VendorFileExtensionRouter.FormatActiveProgrammerBadge("tridonic"));
    }

    [Fact]
    public void AdapterRegistry_RegistersTridonicAdapter()
    {
        var leaseManager = new TransportLeaseManager();
        var registry = new AdapterRegistry(leaseManager);
        Assert.Contains("tridonic", registry.RegisteredBrands);
    }

    [Fact]
    public void ConfirmDialog_RendersWarningAndDangerTones_InLightAndDarkThemes()
    {
        RunOnStaThread(() =>
        {
            EnsureWpfAppInitialized();
            var originalTheme = ThemeService.CurrentThemeMode;
            var originalLang = LocalizationService.CurrentLanguageCode;

            try
            {
                string GetString(string key) => Application.Current.TryFindResource(key) as string ?? string.Empty;

                foreach (var lang in new[] { LocalizationService.TurkishCode, LocalizationService.EnglishCode })
                {
                    LocalizationService.ApplyLanguage(lang);
                    Assert.False(string.IsNullOrWhiteSpace(GetString("Str_DialogBtnCancel")));
                    Assert.False(string.IsNullOrWhiteSpace(GetString("Str_UnsavedChangesConfirmBtn")));
                    Assert.False(string.IsNullOrWhiteSpace(GetString("Str_ProfileConfirmDeleteBtn")));
                }

                LocalizationService.ApplyLanguage(LocalizationService.TurkishCode);

                foreach (var theme in new[] { ThemeService.LightMode, ThemeService.DarkMode })
                {
                    ThemeService.ApplyTheme(theme);

                    var warningDialog = new ConfirmDialog(
                        GetString("Str_UnsavedChangesTitle"),
                        string.Format(GetString("Str_UnsavedChangesPromptFormat"), 3),
                        GetString("Str_UnsavedChangesConfirmBtn"),
                        GetString("Str_DialogBtnCancel"),
                        ConfirmDialogTone.Warning);
                    var warningContent = Assert.IsAssignableFrom<UIElement>(warningDialog.Content);
                    warningContent.Measure(new Size(440, 300));
                    warningContent.Arrange(new Rect(0, 0, 440, warningContent.DesiredSize.Height));
                    warningContent.UpdateLayout();
                    Assert.True(warningContent.DesiredSize.Height > 0);
                    warningDialog.Close();

                    var dangerDialog = new ConfirmDialog(
                        GetString("Str_ProfileConfirmDeleteTitle"),
                        string.Format(GetString("Str_ProfileConfirmDeletePromptFormat"), "BAHAM 150W"),
                        GetString("Str_ProfileConfirmDeleteBtn"),
                        GetString("Str_DialogBtnCancel"),
                        ConfirmDialogTone.Danger);
                    var dangerContent = Assert.IsAssignableFrom<UIElement>(dangerDialog.Content);
                    dangerContent.Measure(new Size(440, 300));
                    dangerContent.Arrange(new Rect(0, 0, 440, dangerContent.DesiredSize.Height));
                    dangerContent.UpdateLayout();
                    Assert.True(dangerContent.DesiredSize.Height > 0);
                    dangerDialog.Close();
                }
            }
            finally
            {
                ThemeService.ApplyTheme(originalTheme);
                LocalizationService.ApplyLanguage(originalLang);
            }
        });
    }

    [Fact]
    public void SaveProfileDialogViewModel_ParsesValidatesAndNamesColorTemperatureK()
    {
        RunOnStaThread(() =>
        {
            EnsureWpfAppInitialized();

            // Static parsing rules
            Assert.True(SaveProfileDialogViewModel.TryParseOptionalColorTemperatureK("", out var emptyK));
            Assert.Null(emptyK);
            Assert.True(SaveProfileDialogViewModel.TryParseOptionalColorTemperatureK("4000", out var k4000));
            Assert.Equal(4000, k4000);
            Assert.True(SaveProfileDialogViewModel.TryParseOptionalColorTemperatureK("6500K", out var k6500));
            Assert.Equal(6500, k6500);
            Assert.False(SaveProfileDialogViewModel.TryParseOptionalColorTemperatureK("abc", out _));
            Assert.False(SaveProfileDialogViewModel.TryParseOptionalColorTemperatureK("200", out _));

            var schema = new DriverSchema(
                BrandId: "t4tp",
                ModelId: "AM52320",
                ModelName: "IT 0-10 150/100-277/1A05 P67 E",
                SupportedTransports: [TransportKind.SerialCom],
                Parameters: []);

            var dialogVm = new SaveProfileDialogViewModel(schema, "700 mA", defaultChangesCount: 1)
            {
                LuminaireFamily = "BAHAM",
                TargetPowerText = "150",
                LedBoardSpec = "192L"
            };
            Assert.Equal("BAHAM 150W • 192L", dialogVm.ProfileName);

            dialogVm.SetColorTemperaturePreset(4000);
            Assert.Equal("BAHAM 150W • 4000K • 192L", dialogVm.ProfileName);
            dialogVm.SetVariantPreset("XL");
            Assert.Equal("BAHAM-XL 150W • 4000K • 192L", dialogVm.ProfileName);
            Assert.True(dialogVm.TryBuildMetadata(out _, out var outFamily, out var outVariant, out _, out _, out _, out var parsedK, out _));
            Assert.Equal("BAHAM", outFamily);
            Assert.Equal("XL", outVariant);
            Assert.Equal(4000, parsedK);

            dialogVm.SetVariantPreset(null);
            Assert.Equal("BAHAM 150W • 4000K • 192L", dialogVm.ProfileName);

            dialogVm.ColorTemperatureText = "150";
            Assert.False(dialogVm.TryBuildMetadata(out _, out _, out _, out _, out _, out _, out _, out _));
            Assert.True(dialogVm.HasValidationError);

            // ProfileCardViewModel badge and search support
            var seedProfile = new LuminaireProfile(
                SchemaVersion: LuminaireProfile.CurrentSchemaVersion,
                ProfileId: "baham-150w-4000k",
                ProfileName: "BAHAM 150W • 4000K • 192L",
                LuminaireFamily: "BAHAM",
                TargetPowerW: 150,
                MeasuredPowerW: 146,
                LedBoardSpec: "192L",
                Notes: null,
                DriverBinding: new LuminaireDriverBinding("t4tp", "AM52320", "IT 0-10 150"),
                Parameters: new Dictionary<string, ParameterValue>(),
                SelectedProgrammingFeatures: null,
                DefaultChangesSummary: [],
                CreatedAtUtc: DateTimeOffset.UtcNow,
                UpdatedAtUtc: DateTimeOffset.UtcNow)
            {
                ColorTemperatureK = 4000
            };
            var card = new ProfileCardViewModel(seedProfile);
            Assert.True(card.HasColorTemperature);
            Assert.Equal("4000K", card.ColorTemperatureText);
            Assert.True(card.MatchesSearch("4000"));
            Assert.True(card.MatchesSearch("4000k"));
            Assert.False(card.MatchesSearch("6500K"));

            // Re-opening an auto-named saved profile keeps auto-naming active
            var reopenedAuto = new SaveProfileDialogViewModel(schema, "700 mA", defaultChangesCount: 1, seedProfile);
            reopenedAuto.SetColorTemperaturePreset(6500);
            Assert.Equal("BAHAM 150W • 6500K • 192L", reopenedAuto.ProfileName);

            // Re-opening a custom manually-named profile preserves the custom name
            var customSeed = seedProfile with { ProfileName = "Müşteri Özel" };
            var reopenedCustom = new SaveProfileDialogViewModel(schema, "700 mA", defaultChangesCount: 1, customSeed);
            reopenedCustom.SetColorTemperaturePreset(6500);
            Assert.Equal("Müşteri Özel", reopenedCustom.ProfileName);

            // Family selector with "+ Other (New Category)..." option and case-insensitive dedup
            var familyDlg = new SaveProfileDialogViewModel(schema, "700 mA", defaultChangesCount: 1, seedProfile: null, existingFamilies: ["BAHAM"]);
            Assert.Equal(3, familyDlg.FamilyOptions.Count);
            Assert.Equal(ProfileFamilyOptionKind.None, familyDlg.FamilyOptions[0].Kind);
            Assert.Equal("BAHAM", familyDlg.FamilyOptions[1].Value);
            Assert.Equal(ProfileFamilyOptionKind.Custom, familyDlg.FamilyOptions[2].Kind);

            // Selecting "+ Other..." leaves LuminaireFamily empty (never "Diğer") and updates auto-name as user types
            familyDlg.SelectedFamilyOption = familyDlg.FamilyOptions[2];
            Assert.True(familyDlg.IsCustomFamilySelected);
            Assert.Equal(string.Empty, familyDlg.LuminaireFamily);

            familyDlg.CustomLuminaireFamily = "VEGA";
            Assert.Equal("VEGA", familyDlg.LuminaireFamily);
            Assert.Equal("VEGA", familyDlg.ProfileName);

            // Case-insensitive dedup merges "baham" -> "BAHAM"
            familyDlg.CustomLuminaireFamily = "baham";
            Assert.True(familyDlg.TryBuildMetadata(out _, out var dedupFamily, out _, out _, out _, out _, out _, out _));
            Assert.Equal("BAHAM", dedupFamily);

            // Selecting an existing family closes custom input
            familyDlg.SelectedFamilyOption = familyDlg.FamilyOptions[1];
            Assert.False(familyDlg.IsCustomFamilySelected);
            Assert.Equal("BAHAM", familyDlg.LuminaireFamily);
        });
    }

    [Fact]
    public void MainViewModel_ProfilesCategoryTree_GroupsVariantsAndFiltersByKelvin()
    {
        RunOnStaThread(() =>
        {
            EnsureWpfAppInitialized();
            var originalLang = LocalizationService.CurrentLanguageCode;
            var tempRoot = Path.Combine(Path.GetTempPath(), $"blp-cat-tree-test-{Guid.NewGuid():N}");
            Directory.CreateDirectory(tempRoot);

            var settingsService = new AppSettingsService(tempRoot);
            var portBindingStore = new PortBindingStore(settingsService.PortBindingsFilePath);
            var leaseManager = new TransportLeaseManager();
            var portDiscoveryService = new WindowsPortDiscoveryService(portBindingStore);
            var adapterRegistry = new AdapterRegistry(leaseManager);
            var writeSafetyCoordinator = new WriteSafetyCoordinator();
            var profileStore = new LuminaireProfileStore(settingsService.ProfilesDirectory);

            LocalizationService.ApplyLanguage(LocalizationService.TurkishCode);

            LuminaireProfile Make(string id, string family, string? variant, int? kelvin, string modelId = "AM52320") => new(
                SchemaVersion: 1,
                ProfileId: id,
                ProfileName: id,
                LuminaireFamily: family,
                TargetPowerW: 150,
                MeasuredPowerW: 146,
                LedBoardSpec: "192L",
                Notes: null,
                DriverBinding: new LuminaireDriverBinding("t4tp", modelId, modelId),
                Parameters: new Dictionary<string, ParameterValue>(),
                SelectedProgrammingFeatures: null,
                DefaultChangesSummary: [],
                CreatedAtUtc: DateTimeOffset.UtcNow,
                UpdatedAtUtc: DateTimeOffset.UtcNow)
            {
                LuminaireVariant = variant,
                ColorTemperatureK = kelvin
            };

            profileStore.Save(Make("baham-xl-4000", "BAHAM-XL", null, 4000)); // Legacy hyphenated family
            profileStore.Save(Make("baham-m-4500", "BAHAM", "M", 4500));
            profileStore.Save(Make("baham-std-6500", "BAHAM", null, 6500));
            profileStore.Save(Make("baham-s-4000", "BAHAM", "S", 4000, modelId: "AM52329"));
            profileStore.Save(Make("vega-4000", "VEGA", null, 4000));

            var vm = new MainViewModel(
                settingsService,
                portBindingStore,
                leaseManager,
                portDiscoveryService,
                adapterRegistry,
                writeSafetyCoordinator,
                profileStore: profileStore);

            try
            {
                vm.ReloadProfilesFromStore();

                // Tree: All(5), BAHAM(4 -> S, M, Standart, XL), VEGA(1 -> no children)
                Assert.Equal(3, vm.ProfileCategoryTree.Count);
                Assert.Equal(5, vm.ProfileCategoryTree[0].TotalCount);

                var bahamNode = vm.ProfileCategoryTree.Single(n => n.DisplayName == "BAHAM");
                Assert.Equal(4, bahamNode.TotalCount);
                Assert.Equal(["BAHAM-S", "BAHAM-M", "BAHAM (Standart)", "BAHAM-XL"], bahamNode.Children.Select(c => c.DisplayName).ToArray());

                var vegaNode = vm.ProfileCategoryTree.Single(n => n.DisplayName == "VEGA");
                Assert.False(vegaNode.HasChildren);

                // Select VEGA (only 1 Kelvin: 4000K) -> Kelvin filter row MUST be hidden
                vm.SelectProfileCategoryCommand.Execute(vegaNode);
                Assert.False(vm.ShowProfileKelvinFilter);
                Assert.Empty(vm.ProfileKelvinFilterOptions);

                // Select whole BAHAM family (3 distinct Kelvins: 4000K, 4500K, 6500K) -> dynamic filter shows exact values
                vm.SelectProfileCategoryCommand.Execute(bahamNode);
                Assert.Equal(4, vm.FilteredProfiles.Count);
                Assert.True(vm.ShowProfileKelvinFilter);
                Assert.Equal(["Tümü", "4000K", "4500K", "6500K"], vm.ProfileKelvinFilterOptions.Select(o => o.DisplayName).ToArray());

                // Filter by 4500K option object -> only baham-m-4500
                vm.SelectProfileKelvinFilterCommand.Execute(vm.ProfileKelvinFilterOptions.Single(o => o.KelvinValue == 4500));
                Assert.Single(vm.FilteredProfiles);
                Assert.Equal("baham-m-4500", vm.FilteredProfiles[0].ProfileId);

                // Switching to VEGA while 4500K is active automatically resets Kelvin filter to null and shows vega-4000
                vm.SelectProfileCategoryCommand.Execute(vm.ProfileCategoryTree.Single(n => n.DisplayName == "VEGA"));
                Assert.Null(vm.ProfileKelvinFilter);
                Assert.False(vm.ShowProfileKelvinFilter);
                Assert.Single(vm.FilteredProfiles);
                Assert.Equal("vega-4000", vm.FilteredProfiles[0].ProfileId);

                // Back to BAHAM + filter by 4000K -> S + XL (2 cards)
                vm.SelectProfileCategoryCommand.Execute(vm.ProfileCategoryTree.Single(n => n.DisplayName == "BAHAM"));
                vm.SelectProfileKelvinFilterCommand.Execute("4000");
                Assert.Equal(2, vm.FilteredProfiles.Count);

                // Select BAHAM-XL variant (only 1 Kelvin inside XL) -> Kelvin filter hides, 1 card shown
                vm.SelectProfileCategoryCommand.Execute(
                    vm.ProfileCategoryTree.Single(n => n.DisplayName == "BAHAM").Children.Single(c => c.DisplayName == "BAHAM-XL"));
                Assert.False(vm.ShowProfileKelvinFilter);
                Assert.Single(vm.FilteredProfiles);
                Assert.Equal("baham-xl-4000", vm.FilteredProfiles[0].ProfileId);

                // Reset filters and verify live driver compatible count badge on tree
                vm.SelectProfileKelvinFilterCommand.Execute("All");
                vm.SelectProfileCategoryCommand.Execute(vm.ProfileCategoryTree[0]);
                vm.ParameterEditor.LoadSchema(new DriverSchema("t4tp", "AM52320", "IT 150", [TransportKind.SerialCom], []));
                vm.ParameterEditor.ApplySnapshot(
                    new DriverSnapshot("t4tp", "AM52320", "AM52320", new Dictionary<string, ParameterValue>(), IsFromLiveRead: true),
                    setAsLiveBaseline: true,
                    "Live");
                Assert.Equal(3, vm.ProfileCategoryTree.Single(n => n.DisplayName == "BAHAM").CompatibleCount);
                Assert.Equal(1, vm.ProfileCategoryTree.Single(n => n.DisplayName == "VEGA").CompatibleCount);
                Assert.Equal(0, vm.ProfileCategoryTree.Single(n => n.DisplayName == "BAHAM").Children.Single(c => c.DisplayName == "BAHAM-S").CompatibleCount);
            }
            finally
            {
                vm.DisposeAsync().AsTask().GetAwaiter().GetResult();
                LocalizationService.ApplyLanguage(originalLang);
                try { Directory.Delete(tempRoot, recursive: true); } catch { }
            }
        });
    }

    [Fact]
    public void ThemeService_SwitchesLiveBetweenLightDarkAndSystemAndPersists()
    {
        RunOnStaThread(() =>
        {
            EnsureWpfAppInitialized();
            var originalTheme = ThemeService.CurrentThemeMode;
            var originalLang = LocalizationService.CurrentLanguageCode;

            var settingsService = new AppSettingsService(_tempRoot);
            var portBindingStore = new PortBindingStore(settingsService.PortBindingsFilePath);
            var leaseManager = new TransportLeaseManager();
            var portDiscoveryService = new WindowsPortDiscoveryService(portBindingStore);
            var adapterRegistry = new AdapterRegistry(leaseManager);
            var writeSafetyCoordinator = new WriteSafetyCoordinator();

            LocalizationService.ApplyLanguage(LocalizationService.TurkishCode);
            ThemeService.ApplyTheme(ThemeService.LightMode);

            var vm = new MainViewModel(
                settingsService,
                portBindingStore,
                leaseManager,
                portDiscoveryService,
                adapterRegistry,
                writeSafetyCoordinator);

            vm.InitializeAsync().GetAwaiter().GetResult();
            var window = new MainWindow(vm, settingsService.Load());
            try
            {
                // Switch explicitly to Light (Aluminum Gray) and check brushes + wordmark.
                vm.SelectedTheme = vm.AvailableThemes.Single(t => t.Mode == ThemeService.LightMode);
                Assert.False(ThemeService.IsDarkActive);
                var lightCanvas = Assert.IsType<SolidColorBrush>(Application.Current.TryFindResource("Brush_Canvas"));
                Assert.Equal(Color.FromRgb(0xEC, 0xEE, 0xF2), lightCanvas.Color);
                var lightWordmark = Assert.IsType<BitmapImage>(Application.Current.TryFindResource("AppWordmarkImage"));
                Assert.EndsWith("app-wordmark.png", lightWordmark.UriSource.OriginalString, StringComparison.OrdinalIgnoreCase);

                // Verify additional themes: WarmStone, TechBlue, DualTone.
                Assert.Equal(6, vm.AvailableThemes.Count);

                vm.SelectedTheme = vm.AvailableThemes.Single(t => t.Mode == ThemeService.WarmStoneMode);
                Assert.False(ThemeService.IsDarkActive);
                Assert.Equal(ThemeService.WarmStoneMode, settingsService.Load().ThemeMode);
                Assert.Equal(Color.FromRgb(0xF3, 0xF1, 0xEC), Assert.IsType<SolidColorBrush>(Application.Current.TryFindResource("Brush_Canvas")).Color);

                vm.SelectedTheme = vm.AvailableThemes.Single(t => t.Mode == ThemeService.TechBlueMode);
                Assert.False(ThemeService.IsDarkActive);
                Assert.Equal(ThemeService.TechBlueMode, settingsService.Load().ThemeMode);
                Assert.Equal(Color.FromRgb(0x1D, 0x4E, 0xD8), Assert.IsType<SolidColorBrush>(Application.Current.TryFindResource("Brush_Primary")).Color);

                vm.SelectedTheme = vm.AvailableThemes.Single(t => t.Mode == ThemeService.DualToneMode);
                Assert.False(ThemeService.IsDarkActive);
                Assert.Equal(ThemeService.DualToneMode, settingsService.Load().ThemeMode);
                Assert.Equal(Color.FromRgb(0x18, 0x18, 0x1B), Assert.IsType<SolidColorBrush>(Application.Current.TryFindResource("Brush_HeaderSurface")).Color);
                Assert.Equal(Color.FromRgb(0xEE, 0xF0, 0xF4), Assert.IsType<SolidColorBrush>(Application.Current.TryFindResource("Brush_Canvas")).Color);
                var dualHeaderWordmark = Assert.IsType<BitmapImage>(Application.Current.TryFindResource("AppHeaderWordmarkImage"));
                Assert.EndsWith("app-wordmark-dark.png", dualHeaderWordmark.UriSource.OriginalString, StringComparison.OrdinalIgnoreCase);
                var dualSplashWordmark = Assert.IsType<BitmapImage>(Application.Current.TryFindResource("AppWordmarkImage"));
                Assert.EndsWith("app-wordmark.png", dualSplashWordmark.UriSource.OriginalString, StringComparison.OrdinalIgnoreCase);

                window.Measure(new Size(1280, 740));
                window.Arrange(new Rect(0, 0, 1280, 740));
                window.UpdateLayout();

                // Switch live to Dark and verify inverted palette + white logos + persistence.
                var themeChangedRaised = 0;
                EventHandler onThemeChanged = (_, _) => themeChangedRaised++;
                ThemeService.ThemeChanged += onThemeChanged;
                try
                {
                    vm.SelectedTheme = vm.AvailableThemes.Single(t => t.Mode == ThemeService.DarkMode);
                }
                finally
                {
                    ThemeService.ThemeChanged -= onThemeChanged;
                }

                Assert.True(ThemeService.IsDarkActive);
                Assert.Equal(1, themeChangedRaised);
                Assert.Equal(ThemeService.DarkMode, settingsService.Load().ThemeMode);

                var darkCanvas = Assert.IsType<SolidColorBrush>(Application.Current.TryFindResource("Brush_Canvas"));
                var darkPrimary = Assert.IsType<SolidColorBrush>(Application.Current.TryFindResource("Brush_Primary"));
                var darkPrimaryFg = Assert.IsType<SolidColorBrush>(Application.Current.TryFindResource("Brush_PrimaryForeground"));
                Assert.Equal(Color.FromRgb(0x09, 0x09, 0x0B), darkCanvas.Color);
                Assert.Equal(Color.FromRgb(0xF4, 0xF4, 0xF5), darkPrimary.Color);
                Assert.Equal(Color.FromRgb(0x09, 0x09, 0x0B), darkPrimaryFg.Color);

                var darkWordmark = Assert.IsType<BitmapImage>(Application.Current.TryFindResource("AppWordmarkImage"));
                var darkLogo = Assert.IsType<BitmapImage>(Application.Current.TryFindResource("AppLogoImage"));
                Assert.EndsWith("app-wordmark-dark.png", darkWordmark.UriSource.OriginalString, StringComparison.OrdinalIgnoreCase);
                Assert.EndsWith("app-logo-dark.png", darkLogo.UriSource.OriginalString, StringComparison.OrdinalIgnoreCase);

                // Measure & arrange MainWindow in Dark Mode cleanly.
                window.Measure(new Size(1280, 740));
                window.Arrange(new Rect(0, 0, 1280, 740));
                window.UpdateLayout();

                // Language switch refreshes theme option labels while preserving Dark mode.
                Assert.Equal("Karanlık", vm.SelectedTheme?.DisplayName);
                LocalizationService.ApplyLanguage(LocalizationService.EnglishCode);
                Assert.Equal(ThemeService.DarkMode, vm.SelectedTheme?.Mode);
                Assert.Equal("Dark", vm.SelectedTheme?.DisplayName);
                Assert.Equal("Light — Aluminum", vm.AvailableThemes.Single(t => t.Mode == ThemeService.LightMode).DisplayName);
                Assert.Equal("Warm Stone", vm.AvailableThemes.Single(t => t.Mode == ThemeService.WarmStoneMode).DisplayName);
                Assert.Equal("Cobalt Light", vm.AvailableThemes.Single(t => t.Mode == ThemeService.TechBlueMode).DisplayName);
                Assert.Equal("Studio (Dual-Tone)", vm.AvailableThemes.Single(t => t.Mode == ThemeService.DualToneMode).DisplayName);

                // Switch back to Light and verify full restoration.
                vm.SelectedTheme = vm.AvailableThemes.Single(t => t.Mode == ThemeService.LightMode);
                Assert.False(ThemeService.IsDarkActive);
                var restoredCanvas = Assert.IsType<SolidColorBrush>(Application.Current.TryFindResource("Brush_Canvas"));
                Assert.Equal(Color.FromRgb(0xEC, 0xEE, 0xF2), restoredCanvas.Color);
            }
            finally
            {
                window.Close();
                vm.DisposeAsync().AsTask().GetAwaiter().GetResult();
                ThemeService.ApplyTheme(originalTheme);
                LocalizationService.ApplyLanguage(originalLang);
            }
        });
    }

    [Fact]
    public void MainViewModel_AutoMode_BatchTargetParsing_Localization_AndReset()
    {
        Assert.True(MainViewModel.TryParseAutoBatchTarget("", out var unlimitedEmpty));
        Assert.Null(unlimitedEmpty);
        Assert.True(MainViewModel.TryParseAutoBatchTarget("0", out var unlimitedZero));
        Assert.Null(unlimitedZero);
        Assert.True(MainViewModel.TryParseAutoBatchTarget("25", out var batch25));
        Assert.Equal(25, batch25);
        Assert.False(MainViewModel.TryParseAutoBatchTarget("-3", out _));
        Assert.False(MainViewModel.TryParseAutoBatchTarget("abc", out _));

        RunOnStaThread(() =>
        {
            EnsureWpfAppInitialized();

            var originalLang = LocalizationService.CurrentLanguageCode;
            var tempRoot = Path.Combine(Path.GetTempPath(), $"blp-auto-ui-test-{Guid.NewGuid():N}");
            Directory.CreateDirectory(tempRoot);

            var settingsService = new AppSettingsService(tempRoot);
            var portBindingStore = new PortBindingStore(settingsService.PortBindingsFilePath);
            var leaseManager = new TransportLeaseManager();
            var portDiscoveryService = new WindowsPortDiscoveryService(portBindingStore);
            var adapterRegistry = new AdapterRegistry(leaseManager);
            var writeSafetyCoordinator = new WriteSafetyCoordinator();

            LocalizationService.ApplyLanguage(LocalizationService.TurkishCode);

            var vm = new MainViewModel(
                settingsService,
                portBindingStore,
                leaseManager,
                portDiscoveryService,
                adapterRegistry,
                writeSafetyCoordinator);

            try
            {
                Assert.False(vm.IsAutoModeRunning);
                Assert.False(vm.ShowAutoModeBar);
                Assert.Equal("Auto Mode", vm.AutoModeButtonText);
                Assert.Equal("Auto Mode hazır", vm.AutoStatusHeadline);

                // Verify Stop command remains executable while Auto Mode is running (AllowConcurrentExecutions)
                vm.IsAutoModeRunning = true;
                Assert.True(vm.CanToggleAutoMode);
                Assert.True(vm.ToggleAutoModeCommand.CanExecute(null));
                Assert.Equal("Durdur", vm.AutoModeButtonText);
                vm.ToggleAutoModeCommand.Execute(null);
                Assert.Equal("Auto Mode durduruluyor...", vm.AutoStatusHeadline);
                vm.IsAutoModeRunning = false;

                // Simulate anonymous driver (no hardware SN, e.g. Sosen COM) badge behavior
                vm.IsAutoAnonymousDriver = true;
                Assert.True(vm.ShowAutoNoSerialBadge);

                // Simulate completed auto session state and verify bar + localized refresh + reset
                vm.IsAutoModeBarVisible = true;
                vm.AutoCompletedCount = 4;
                vm.AutoFailedCount = 1;
                vm.AutoModePhase = AutoProgrammingPhase.StoppedByUser;
                vm.AutoLastSerialText = "SN: SN-999";

                Assert.True(vm.ShowAutoModeBar);
                Assert.True(vm.HasAutoFailedCount);
                Assert.True(vm.HasAutoLastSerial);
                Assert.False(vm.ShowAutoNoSerialBadge);
                Assert.True(vm.CanResetAutoCounters);

                LocalizationService.ApplyLanguage(LocalizationService.EnglishCode);
                Assert.Equal("Auto Mode stopped.", vm.AutoStatusHeadline);

                vm.ResetAutoCountersCommand.Execute(null);
                Assert.Equal(0, vm.AutoCompletedCount);
                Assert.Equal(0, vm.AutoFailedCount);
                Assert.False(vm.HasAutoFailedCount);
                Assert.False(vm.HasAutoLastSerial);
                Assert.False(vm.IsAutoAnonymousDriver);
                Assert.False(vm.ShowAutoNoSerialBadge);
                Assert.Equal("Auto Mode ready", vm.AutoStatusHeadline);

                vm.DismissAutoModeBarCommand.Execute(null);
                Assert.False(vm.ShowAutoModeBar);
            }
            finally
            {
                vm.DisposeAsync().AsTask().GetAwaiter().GetResult();
                LocalizationService.ApplyLanguage(originalLang);
                try { Directory.Delete(tempRoot, recursive: true); } catch { }
            }
        });
    }

    [Fact]
    public void MainViewModel_ProfilesTab_SmartSorting_SameBrandTransfer_AndActiveProfileLifecycle()
    {
        RunOnStaThread(() =>
        {
            EnsureWpfAppInitialized();
            var originalLang = LocalizationService.CurrentLanguageCode;
            var tempRoot = Path.Combine(Path.GetTempPath(), $"blp-profiles-ui-test-{Guid.NewGuid():N}");
            Directory.CreateDirectory(tempRoot);

            var settingsService = new AppSettingsService(tempRoot);
            var portBindingStore = new PortBindingStore(settingsService.PortBindingsFilePath);
            var leaseManager = new TransportLeaseManager();
            var portDiscoveryService = new WindowsPortDiscoveryService(portBindingStore);
            var adapterRegistry = new AdapterRegistry(leaseManager);
            var writeSafetyCoordinator = new WriteSafetyCoordinator();
            var profileStore = new LuminaireProfileStore(settingsService.ProfilesDirectory);

            LocalizationService.ApplyLanguage(LocalizationService.TurkishCode);

            // Seed two profiles: one T4TP P67 E and one Sosen 100W
            var p67eProfile = profileStore.Save(new LuminaireProfile(
                SchemaVersion: 1,
                ProfileId: "baham-150w-p67e",
                ProfileName: "BAHAM 150W • 192L (P67 E)",
                LuminaireFamily: "BAHAM",
                TargetPowerW: 150,
                MeasuredPowerW: 146,
                LedBoardSpec: "192L",
                Notes: "Wattmetre 146W",
                DriverBinding: new LuminaireDriverBinding("t4tp", "AM52320", "IT 0-10 150/100-277/1A05 P67 E"),
                Parameters: new Dictionary<string, ParameterValue>(StringComparer.Ordinal)
                {
                    ["cur.0"] = ParameterValue.FromNumber(720),
                    ["clm.en"] = ParameterValue.FromBool(true)
                },
                SelectedProgrammingFeatures: ["cur", "clm"],
                DefaultChangesSummary:
                [
                    new LuminaireProfileChangeSummary("cur.0", "Current", "700 mA", "720 mA", "mA"),
                    new LuminaireProfileChangeSummary("clm.en", "Enable", "Off", "On")
                ],
                CreatedAtUtc: DateTimeOffset.UtcNow,
                UpdatedAtUtc: DateTimeOffset.UtcNow)
            {
                OutputCurrentDisplay = "720 mA"
            });

            profileStore.Save(new LuminaireProfile(
                SchemaVersion: 1,
                ProfileId: "baham-100w-sosen",
                ProfileName: "BAHAM 100W • 96L (Sosen)",
                LuminaireFamily: "BAHAM",
                TargetPowerW: 100,
                MeasuredPowerW: 97,
                LedBoardSpec: "96L",
                Notes: null,
                DriverBinding: new LuminaireDriverBinding("sosen", "SS-100VH-E95B", "SS-100VH-E95B"),
                Parameters: new Dictionary<string, ParameterValue>(StringComparer.Ordinal)
                {
                    ["output_current_ma"] = ParameterValue.FromNumber(680)
                },
                SelectedProgrammingFeatures: null,
                DefaultChangesSummary:
                [
                    new LuminaireProfileChangeSummary("output_current_ma", "Output Current", "700 mA", "680 mA", "mA")
                ],
                CreatedAtUtc: DateTimeOffset.UtcNow,
                UpdatedAtUtc: DateTimeOffset.UtcNow)
            {
                OutputCurrentDisplay = "680 mA"
            });

            var vm = new MainViewModel(
                settingsService,
                portBindingStore,
                leaseManager,
                portDiscoveryService,
                adapterRegistry,
                writeSafetyCoordinator,
                profileStore: profileStore);

            try
            {
                vm.ReloadProfilesFromStore();

                // Before reading any driver: all 2 profiles visible, zero adapters spawned, none dimmed
                Assert.Equal(0, adapterRegistry.ActiveHostCount);
                Assert.Equal(2, vm.FilteredProfiles.Count);
                Assert.False(vm.HasLiveDriverForProfiles);
                Assert.All(vm.FilteredProfiles, c => Assert.False(c.IsDimmed));

                // Simulate reading T4TP P67 G (different modelId AM52329, SAME brand t4tp)
                var p67gSchema = new DriverSchema(
                    BrandId: "t4tp",
                    ModelId: "AM52329",
                    ModelName: "IT 0-10 150/100-277/1A05 P67 G",
                    SupportedTransports: [TransportKind.SerialCom],
                    Parameters:
                    [
                        new ParameterDescriptor("cur.0", "Current", "Output Current", ParameterKind.Numeric, "mA", 70, 1050, 1, null, false, ParameterValue.FromNumber(700)),
                        new ParameterDescriptor("clm.en", "Enable", "Constant Lumen", ParameterKind.Boolean, null, null, null, null, null, false, ParameterValue.FromBool(false))
                    ]);
                vm.ParameterEditor.LoadSchema(p67gSchema);
                vm.ParameterEditor.ApplySnapshot(
                    new DriverSnapshot("t4tp", "AM52329", "AM52329", new Dictionary<string, ParameterValue>
                    {
                        ["cur.0"] = ParameterValue.FromNumber(700),
                        ["clm.en"] = ParameterValue.FromBool(false)
                    }, IsFromLiveRead: true),
                    setAsLiveBaseline: true,
                    "Live read");

                Assert.True(vm.HasLiveDriverForProfiles);
                Assert.Empty(vm.CompatibleProfiles);
                Assert.Equal(2, vm.OtherProfiles.Count);

                // P67 E (same brand t4tp) allows TransferSettings; Sosen (different brand) does NOT!
                var p67eCard = vm.OtherProfiles.Single(c => c.ProfileId == p67eProfile.ProfileId);
                var sosenCard = vm.OtherProfiles.Single(c => c.BrandId == "sosen");
                Assert.True(p67eCard.IsDimmed);
                Assert.True(p67eCard.CanTransferSettings);
                Assert.True(sosenCard.IsDimmed);
                Assert.False(sosenCard.CanTransferSettings);

                // Execute same-brand transfer -> updates editor values while keeping LiveReadBaseline intact!
                vm.TransferProfileSettingsCommand.Execute(p67eCard);
                Assert.NotNull(vm.ParameterEditor.LiveReadBaseline);
                Assert.Equal(720, vm.ParameterEditor.Parameters.Single(p => p.Key == "cur.0").NumberValue);
                Assert.True(vm.ParameterEditor.Parameters.Single(p => p.Key == "clm.en").BoolValue);

                // Save new profile for P67 G via automated dialog handler
                vm.ShowSaveProfileDialogHandler = dlg =>
                {
                    dlg.LuminaireFamily = "BAHAM";
                    dlg.TargetPowerText = "150";
                    dlg.MeasuredPowerText = "145.5";
                    dlg.LedBoardSpec = "192L";
                    return true;
                };
                vm.OpenSaveProfileDialogCommand.Execute(null);
                Assert.True(vm.HasActiveProfile);
                Assert.Equal("BAHAM 150W • 192L", vm.ActiveProfileName);
                Assert.False(vm.IsActiveProfileDirty);
                Assert.Single(vm.CompatibleProfiles);

                // Editing current flips ActiveProfileDirty -> UpdateActiveProfile saves & clears dirty!
                vm.ParameterEditor.Parameters.Single(p => p.Key == "cur.0").NumberValue = 715;
                Assert.True(vm.IsActiveProfileDirty);
                vm.UpdateActiveProfileCommand.Execute(null);
                Assert.False(vm.IsActiveProfileDirty);
                Assert.Equal("715 mA", vm.CompatibleProfiles[0].OutputCurrentText);
            }
            finally
            {
                vm.DisposeAsync().AsTask().GetAwaiter().GetResult();
                LocalizationService.ApplyLanguage(originalLang);
                try { Directory.Delete(tempRoot, recursive: true); } catch { }
            }
        });
    }

    private sealed class FakeSerialPortProbe(IReadOnlyDictionary<string, ProgrammerHardwareKind> map) : ISerialPortProbe
    {
        public int ProbeCount { get; private set; }

        public Task<ProgrammerHardwareKind> ProbeComPortAsync(string portName, CancellationToken ct = default)
        {
            ProbeCount++;
            return Task.FromResult(map.TryGetValue(portName, out var kind) ? kind : ProgrammerHardwareKind.Unknown);
        }
    }

    private static void EnsureWpfAppInitialized()
    {
        if (Application.Current is null)
        {
            var app = new BlackLightProgrammer.App.App();
            app.InitializeComponent();
        }
    }

    private static void RunOnStaThread(Action action)
    {
        Exception? captured = null;
        var thread = new Thread(() =>
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                captured = ex;
            }
        });

        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();

        if (captured is not null)
        {
            ExceptionDispatchInfo.Capture(captured).Throw();
        }
    }
}
