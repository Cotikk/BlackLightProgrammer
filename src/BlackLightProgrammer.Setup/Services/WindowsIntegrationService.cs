using System;
using System.IO;
using System.Reflection;
using Microsoft.Win32;

namespace BlackLightProgrammer.Setup.Services;

public interface IWindowsIntegrationService
{
    string GetDesktopShortcutPath();
    string GetStartMenuShortcutPath();
    void CreateShortcut(string shortcutPath, string targetPath, string workingDirectory, string description, string iconLocation);
    void DeleteFileIfExists(string path);
    void WriteUninstallRegistryEntry(string installDir, string version, long estimatedSizeKb);
    string? ReadInstalledLocationFromRegistry();
    void DeleteUninstallRegistryEntry();
}

public sealed class WindowsIntegrationService : IWindowsIntegrationService
{
    private const string UninstallSubKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\BlackLightProgrammer";

    public string GetDesktopShortcutPath() =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "BlackLightProgrammer.lnk");

    public string GetStartMenuShortcutPath() =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "BlackLightProgrammer.lnk");

    public void CreateShortcut(
        string shortcutPath,
        string targetPath,
        string workingDirectory,
        string description,
        string iconLocation)
    {
        var dir = Path.GetDirectoryName(Path.GetFullPath(shortcutPath));
        if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
        {
            Directory.CreateDirectory(dir);
        }

        var shellType = Type.GetTypeFromProgID("WScript.Shell");
        if (shellType == null)
        {
            return;
        }

        object? shell = null;
        object? shortcut = null;
        try
        {
            shell = Activator.CreateInstance(shellType);
            if (shell == null)
            {
                return;
            }

            shortcut = shellType.InvokeMember(
                "CreateShortcut",
                BindingFlags.InvokeMethod,
                null,
                shell,
                new object[] { shortcutPath });
            if (shortcut == null)
            {
                return;
            }

            var shortcutType = shortcut.GetType();
            shortcutType.InvokeMember("TargetPath", BindingFlags.SetProperty, null, shortcut, new object[] { targetPath });
            shortcutType.InvokeMember("WorkingDirectory", BindingFlags.SetProperty, null, shortcut, new object[] { workingDirectory });
            shortcutType.InvokeMember("Description", BindingFlags.SetProperty, null, shortcut, new object[] { description });
            shortcutType.InvokeMember("IconLocation", BindingFlags.SetProperty, null, shortcut, new object[] { iconLocation });
            shortcutType.InvokeMember("Save", BindingFlags.InvokeMethod, null, shortcut, null);
        }
        finally
        {
            if (shortcut != null && System.Runtime.InteropServices.Marshal.IsComObject(shortcut))
            {
                System.Runtime.InteropServices.Marshal.ReleaseComObject(shortcut);
            }

            if (shell != null && System.Runtime.InteropServices.Marshal.IsComObject(shell))
            {
                System.Runtime.InteropServices.Marshal.ReleaseComObject(shell);
            }
        }
    }

    public void DeleteFileIfExists(string path)
    {
        if (!string.IsNullOrWhiteSpace(path) && File.Exists(path))
        {
            File.Delete(path);
        }
    }

    public void WriteUninstallRegistryEntry(string installDir, string version, long estimatedSizeKb)
    {
        var fullInstallDir = Path.GetFullPath(installDir);
        var appExe = Path.Combine(fullInstallDir, "BlackLightProgrammer.App.exe");
        var uninstallerExe = Path.Combine(fullInstallDir, "Uninstall.exe");

        using var key = Registry.CurrentUser.CreateSubKey(UninstallSubKeyPath);
        if (key == null)
        {
            return;
        }

        key.SetValue("DisplayName", "BlackLightProgrammer", RegistryValueKind.String);
        key.SetValue("DisplayVersion", version, RegistryValueKind.String);
        key.SetValue("Publisher", "BlackLight", RegistryValueKind.String);
        key.SetValue("DisplayIcon", $"{appExe},0", RegistryValueKind.String);
        key.SetValue("InstallLocation", fullInstallDir, RegistryValueKind.String);
        key.SetValue("UninstallString", $"\"{uninstallerExe}\" --uninstall", RegistryValueKind.String);
        key.SetValue("QuietUninstallString", $"\"{uninstallerExe}\" --uninstall --quiet", RegistryValueKind.String);
        key.SetValue("EstimatedSize", (int)Math.Min(int.MaxValue, Math.Max(1, estimatedSizeKb)), RegistryValueKind.DWord);
        key.SetValue("NoModify", 1, RegistryValueKind.DWord);
        key.SetValue("NoRepair", 0, RegistryValueKind.DWord);
    }

    public string? ReadInstalledLocationFromRegistry()
    {
        using var key = Registry.CurrentUser.OpenSubKey(UninstallSubKeyPath, writable: false);
        var loc = key?.GetValue("InstallLocation") as string;
        return string.IsNullOrWhiteSpace(loc) ? null : loc;
    }

    public void DeleteUninstallRegistryEntry()
    {
        Registry.CurrentUser.DeleteSubKeyTree(UninstallSubKeyPath, throwOnMissingSubKey: false);
    }
}
