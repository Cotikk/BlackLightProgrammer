using System;
using System.ComponentModel;
using System.Globalization;

namespace BlackLightProgrammer.Setup.Localization;

public sealed class SetupStrings : INotifyPropertyChanged
{
    private bool _isTurkish;

    public SetupStrings()
    {
        var uiLang = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName;
        _isTurkish = string.Equals(uiLang, "tr", StringComparison.OrdinalIgnoreCase);
    }

    public SetupStrings(bool isTurkish)
    {
        _isTurkish = isTurkish;
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public bool IsTurkish
    {
        get => _isTurkish;
        set
        {
            if (_isTurkish == value)
            {
                return;
            }

            _isTurkish = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
        }
    }

    public void ToggleLanguage() => IsTurkish = !IsTurkish;

    public string LanguageToggleLabel => IsTurkish ? "EN" : "TR";

    public string WindowTitle => IsTurkish
        ? "BlackLightProgrammer Kurulum"
        : "BlackLightProgrammer Setup";

    public string HeaderSubtitleInstall => IsTurkish
        ? "LED Sürücü Programlama Aracı Kurulumu"
        : "LED Driver Configurator Setup";

    public string HeaderSubtitleUninstall => IsTurkish
        ? "BlackLightProgrammer Kaldırma"
        : "Uninstall BlackLightProgrammer";

    public string OfflineBadgeText => IsTurkish
        ? "Çevrimdışı Kurulum"
        : "Offline Installer";

    public string OnlineBadgeText => IsTurkish
        ? "Online Kurulum (GitHub)"
        : "Online Web Installer";

    public string InstallLocationLabel => IsTurkish
        ? "Kurulum Konumu"
        : "Install Location";

    public string BrowseButtonText => IsTurkish
        ? "Değiştir..."
        : "Browse...";

    public string BrowseDialogDescription => IsTurkish
        ? "BlackLightProgrammer uygulamasının kurulacağı klasörü seçin"
        : "Select the installation folder for BlackLightProgrammer";

    public string DesktopShortcutLabel => IsTurkish
        ? "Masaüstü kısayolu oluştur"
        : "Create Desktop shortcut";

    public string StartMenuShortcutLabel => IsTurkish
        ? "Başlat Menüsü kısayolu oluştur"
        : "Create Start Menu shortcut";

    public string LaunchAfterInstallLabel => IsTurkish
        ? "Kurulumdan sonra BlackLightProgrammer uygulamasını başlat"
        : "Launch BlackLightProgrammer after setup";

    public string RemoveUserDataLabel => IsTurkish
        ? "Kullanıcı ayarlarını, port eşlemelerini ve favori modelleri de sil"
        : "Also delete user settings, port bindings, and favorite models";

    public string CancelButtonText => IsTurkish ? "İptal" : "Cancel";
    public string InstallButtonText => IsTurkish ? "Kur" : "Install";
    public string UpdateRepairButtonText => IsTurkish ? "Güncelle / Onar" : "Update / Reinstall";
    public string UninstallButtonText => IsTurkish ? "Kaldır" : "Uninstall";
    public string ConfirmUninstallButtonText => IsTurkish ? "Şimdi Kaldır" : "Uninstall Now";
    public string BackButtonText => IsTurkish ? "Geri" : "Back";
    public string FinishButtonText => IsTurkish ? "Bitir" : "Finish";
    public string RetryButtonText => IsTurkish ? "Tekrar Dene" : "Retry";
    public string CloseButtonText => IsTurkish ? "Kapat" : "Close";

    public string ExistingInstallFormat(string? version)
    {
        if (string.IsNullOrWhiteSpace(version))
        {
            return IsTurkish
                ? "Bu konumda mevcut bir kurulum algılandı."
                : "An existing installation was detected at this location.";
        }

        return IsTurkish
            ? $"Mevcut kurulum algılandı: v{version}"
            : $"Existing installation detected: v{version}";
    }

    public string DiskSpaceFormat(string availableText) => IsTurkish
        ? $"Gereken alan: ~610 MB · Kullanılabilir alan: {availableText}"
        : $"Required space: ~610 MB · Available space: {availableText}";

    public string OnlineFetchingText => IsTurkish
        ? "GitHub Releases üzerinden en güncel sürüm kontrol ediliyor..."
        : "Checking latest release on GitHub Releases...";

    public string OnlineReadyFormat(string version, string sizeText) => IsTurkish
        ? $"GitHub'dan indirilecek sürüm: v{version} ({sizeText})"
        : $"Ready to download from GitHub: v{version} ({sizeText})";

    public string OnlineFetchErrorFormat(string error) => IsTurkish
        ? $"GitHub sürüm bilgisi alınamadı: {error}"
        : $"Could not fetch GitHub release info: {error}";

    public string PhaseCheckingRelease => IsTurkish
        ? "En güncel sürüm bilgisi alınıyor..."
        : "Fetching latest release metadata...";

    public string PhaseDownloadingFormat(double receivedMb, double totalMb, double bytesPerSecond = 0)
    {
        var culture = IsTurkish ? CultureInfo.GetCultureInfo("tr-TR") : CultureInfo.InvariantCulture;
        var speedSuffix = bytesPerSecond > 0
            ? string.Format(culture, " · {0:0.0} MB/s", bytesPerSecond / (1024.0 * 1024.0))
            : string.Empty;

        return IsTurkish
            ? string.Format(culture, "Kurulum paketi indiriliyor... ({0:0.0} / {1:0.0} MB{2})", receivedMb, totalMb, speedSuffix)
            : string.Format(culture, "Downloading setup package... ({0:0.0} / {1:0.0} MB{2})", receivedMb, totalMb, speedSuffix);
    }

    public string PhaseDownloadingUnknownFormat(double receivedMb, double bytesPerSecond = 0)
    {
        var culture = IsTurkish ? CultureInfo.GetCultureInfo("tr-TR") : CultureInfo.InvariantCulture;
        var speedSuffix = bytesPerSecond > 0
            ? string.Format(culture, " · {0:0.0} MB/s", bytesPerSecond / (1024.0 * 1024.0))
            : string.Empty;

        return IsTurkish
            ? string.Format(culture, "Kurulum paketi indiriliyor... ({0:0.0} MB{1})", receivedMb, speedSuffix)
            : string.Format(culture, "Downloading setup package... ({0:0.0} MB{1})", receivedMb, speedSuffix);
    }

    public string PhaseClosingProcesses => IsTurkish
        ? "Çalışan BlackLightProgrammer süreçleri kapatılıyor..."
        : "Closing running BlackLightProgrammer processes...";

    public string PhaseExtractingApp => IsTurkish
        ? "Uygulama dosyaları çıkartılıyor..."
        : "Extracting application files...";

    public string PhaseExtractingAdapters => IsTurkish
        ? "x86 donanım adaptörleri kuruluyor..."
        : "Installing x86 hardware adapters...";

    public string PhaseExtractingVendors => IsTurkish
        ? "Üretici kütüphaneleri (Sosen / T4TP / MultiProg) kuruluyor..."
        : "Installing vendor libraries (Sosen / T4TP / MultiProg)...";

    public string PhaseRegisteringShortcuts => IsTurkish
        ? "Kısayollar ve Windows kaldırma kaydı oluşturuluyor..."
        : "Creating shortcuts and Windows uninstall entry...";

    public string PhaseFinalizing => IsTurkish
        ? "Kurulum tamamlanıyor..."
        : "Finalizing installation...";

    public string PhaseUninstalling => IsTurkish
        ? "Program dosyaları ve kısayollar kaldırılıyor..."
        : "Removing application files and shortcuts...";

    public string FileProgressFormat(int current, int total, string currentPath) => IsTurkish
        ? $"{current:N0} / {total:N0} dosya — {currentPath}"
        : $"{current:N0} / {total:N0} files — {currentPath}";

    public string CompletedTitle => IsTurkish
        ? "Kurulum Tamamlandı"
        : "Installation Complete";

    public string CompletedBodyFormat(string version, string installDir) => IsTurkish
        ? $"BlackLightProgrammer v{version} başarıyla şu konuma kuruldu:\n{installDir}"
        : $"BlackLightProgrammer v{version} has been installed to:\n{installDir}";

    public string UninstallConfirmTitle => IsTurkish
        ? "BlackLightProgrammer Kaldırılsın mı?"
        : "Uninstall BlackLightProgrammer?";

    public string UninstallConfirmBodyFormat(string installDir) => IsTurkish
        ? $"Program dosyaları, masaüstü/Başlat kısayolları ve Windows kayıtları aşağıdaki konumdan kaldırılacak:\n{installDir}"
        : $"Application files, Desktop/Start Menu shortcuts, and Windows registration will be removed from:\n{installDir}";

    public string UninstallCompletedTitle => IsTurkish
        ? "Kaldırma Tamamlandı"
        : "Uninstall Complete";

    public string UninstallCompletedBody => IsTurkish
        ? "BlackLightProgrammer bilgisayarınızdan başarıyla kaldırıldı."
        : "BlackLightProgrammer has been successfully removed from your computer.";

    public string ErrorTitle => IsTurkish
        ? "İşlem Tamamlanamadı"
        : "Operation Failed";

    public string ErrorInsufficientSpaceFormat(string availableText) => IsTurkish
        ? $"Hedef sürücüde yeterli boş disk alanı yok (gereken ~610 MB, mevcut {availableText})."
        : $"Not enough free disk space on the target drive (required ~610 MB, available {availableText}).";

    public string ErrorCancelled => IsTurkish
        ? "İşlem kullanıcı tarafından iptal edildi."
        : "Operation was cancelled by the user.";

    public string ErrorNoReleases => IsTurkish
        ? "GitHub üzerinde henüz yayınlanmış bir sürüm (Release) bulunamadı."
        : "No published GitHub Release was found yet.";

    public string ErrorNoFullZipAsset => IsTurkish
        ? "GitHub Release içinde indirilebilir tam kurulum paketi (*-win-x64-full.zip) bulunamadı."
        : "No full installer ZIP asset (*-win-x64-full.zip) was found in the latest GitHub Release.";

    public string FormatBytes(long bytes)
    {
        if (bytes < 0)
        {
            return "?";
        }

        var culture = IsTurkish
            ? CultureInfo.GetCultureInfo("tr-TR")
            : CultureInfo.InvariantCulture;

        if (bytes >= 1024L * 1024L * 1024L)
        {
            return string.Format(culture, "{0:0.0} GB", bytes / (1024.0 * 1024.0 * 1024.0));
        }

        if (bytes >= 1024L * 1024L)
        {
            return string.Format(culture, "{0:0.0} MB", bytes / (1024.0 * 1024.0));
        }

        return string.Format(culture, "{0:0.0} KB", Math.Max(1.0, bytes / 1024.0));
    }
}
