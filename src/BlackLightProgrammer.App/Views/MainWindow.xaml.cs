using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using BlackLightProgrammer.App.Services;
using BlackLightProgrammer.App.ViewModels;
using Microsoft.Win32;

namespace BlackLightProgrammer.App.Views;

public partial class MainWindow : Window
{
    private readonly MainViewModel _viewModel;
    private UsbDeviceMonitorService? _usbDeviceMonitor;
    private bool _initialized;

    public MainWindow(MainViewModel viewModel, AppSettings initialSettings)
    {
        InitializeComponent();
        _viewModel = viewModel ?? throw new ArgumentNullException(nameof(viewModel));
        DataContext = _viewModel;

        ApplyInitialSize(initialSettings);
        WireViewModelHandlers();

        Loaded += OnWindowLoaded;
        Closing += OnWindowClosing;
        StateChanged += OnWindowStateChanged;
        PreviewKeyDown += OnWindowPreviewKeyDown;
        UpdateWindowChromeState();
    }

    private void ApplyInitialSize(AppSettings settings)
    {
        var workArea = SystemParameters.WorkArea;
        var targetWidth = settings.WindowWidth > 0 ? settings.WindowWidth : 1280;
        var targetHeight = settings.WindowHeight > 0 ? settings.WindowHeight : 720;

        Width = Math.Clamp(targetWidth, MinWidth, Math.Max(MinWidth, workArea.Width));
        Height = Math.Clamp(targetHeight, MinHeight, Math.Max(MinHeight, workArea.Height));
    }

    private void WireViewModelHandlers()
    {
        _viewModel.ShowWriteDiffDialogHandler = dialogVm =>
        {
            var dialog = new WriteDiffDialog(dialogVm)
            {
                Owner = this
            };
            return dialog.ShowDialog();
        };

        _viewModel.IsShiftPressedHandler = () =>
            (Keyboard.Modifiers & ModifierKeys.Shift) == ModifierKeys.Shift;

        _viewModel.ShowModelDetailsHandler = editorVm =>
        {
            var dialog = new ModelDetailsDialog(editorVm)
            {
                Owner = this
            };
            dialog.ShowDialog();
        };

        _viewModel.PickImportFilePathHandler = extensions =>
        {
            var dialog = new OpenFileDialog
            {
                Title = AppStrings.Get("Str_DialogImportTitle"),
                Filter = BuildVendorFileFilter(extensions),
                CheckFileExists = true
            };
            return dialog.ShowDialog(this) == true ? dialog.FileName : null;
        };

        _viewModel.PickExportFilePathHandler = (extensions, suggestedModelId) =>
        {
            var defaultExt = extensions.FirstOrDefault() ?? ".json";
            var dialog = new SaveFileDialog
            {
                Title = AppStrings.Get("Str_DialogExportTitle"),
                Filter = BuildVendorFileFilter(extensions),
                FileName = $"{suggestedModelId}{defaultExt}",
                AddExtension = true
            };
            return dialog.ShowDialog(this) == true ? dialog.FileName : null;
        };

        _viewModel.PickSaveLogPathHandler = defaultFileName =>
        {
            var dialog = new SaveFileDialog
            {
                Title = AppStrings.Get("Str_DialogSaveLogTitle"),
                Filter = AppStrings.Get("Str_DialogLogFilter"),
                FileName = defaultFileName,
                AddExtension = true
            };
            return dialog.ShowDialog(this) == true ? dialog.FileName : null;
        };

        _viewModel.CopyTextToClipboardHandler = text =>
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            SetClipboardTextReliably(text, hwnd);
        };

        _viewModel.RequestShutdownForUpdateHandler = () =>
        {
            return Dispatcher.InvokeAsync(Close).Task;
        };

        _viewModel.ConfirmDiscardUnsavedChangesHandler = promptMessage => ConfirmDialog.Show(
            this,
            AppStrings.Get("Str_UnsavedChangesTitle"),
            promptMessage,
            AppStrings.Get("Str_UnsavedChangesConfirmBtn"),
            AppStrings.Get("Str_DialogBtnCancel"),
            ConfirmDialogTone.Warning);

        _viewModel.ShowSaveProfileDialogHandler = dialogVm =>
        {
            var dialog = new SaveProfileDialog(dialogVm)
            {
                Owner = this
            };
            return dialog.ShowDialog();
        };

        _viewModel.PickImportProfilePathHandler = () =>
        {
            var dialog = new OpenFileDialog
            {
                Title = AppStrings.Get("Str_ProfileBtnImport"),
                Filter = AppStrings.Get("Str_ProfileImportFilter"),
                CheckFileExists = true
            };
            return dialog.ShowDialog(this) == true ? dialog.FileName : null;
        };

        _viewModel.PickExportSingleProfilePathHandler = suggestedFileName =>
        {
            var dialog = new SaveFileDialog
            {
                Title = AppStrings.Get("Str_ProfileBtnExportSingle"),
                Filter = AppStrings.Get("Str_ProfileExportSingleFilter"),
                FileName = suggestedFileName,
                AddExtension = true
            };
            return dialog.ShowDialog(this) == true ? dialog.FileName : null;
        };

        _viewModel.PickExportProfilesZipPathHandler = defaultFileName =>
        {
            var dialog = new SaveFileDialog
            {
                Title = AppStrings.Get("Str_ProfileBtnExportZip"),
                Filter = AppStrings.Get("Str_ProfileExportZipFilter"),
                FileName = defaultFileName,
                AddExtension = true
            };
            return dialog.ShowDialog(this) == true ? dialog.FileName : null;
        };

        _viewModel.ConfirmDeleteProfileHandler = promptMessage => ConfirmDialog.Show(
            this,
            AppStrings.Get("Str_ProfileConfirmDeleteTitle"),
            promptMessage,
            AppStrings.Get("Str_ProfileConfirmDeleteBtn"),
            AppStrings.Get("Str_DialogBtnCancel"),
            ConfirmDialogTone.Danger);
    }

    internal static void SetClipboardTextReliably(string text, IntPtr ownerHwnd = default)
    {
        var safeText = text ?? string.Empty;
        COMException? lastComException = null;

        for (var attempt = 0; attempt < 10; attempt++)
        {
            try
            {
                Clipboard.SetDataObject(safeText, copy: true);
                return;
            }
            catch (COMException ex)
            {
                lastComException = ex;
                Thread.Sleep(25);
            }
        }

        if (TrySetClipboardTextWin32(safeText, ownerHwnd) ||
            (ownerHwnd != IntPtr.Zero && TrySetClipboardTextWin32(safeText, IntPtr.Zero)))
        {
            return;
        }

        if (lastComException is not null)
        {
            throw lastComException;
        }

        throw new ExternalException("Failed to open Windows clipboard.", unchecked((int)0x800401D0));
    }

    internal static bool TrySetClipboardTextWin32(string text, IntPtr ownerHwnd)
    {
        const uint gmemMoveable = 0x0002;
        const uint cfUnicodeText = 13;

        var opened = false;
        for (var attempt = 0; attempt < 10; attempt++)
        {
            if (OpenClipboard(ownerHwnd))
            {
                opened = true;
                break;
            }

            Thread.Sleep(25);
        }

        if (!opened)
        {
            return false;
        }

        var hGlobal = IntPtr.Zero;
        try
        {
            if (!EmptyClipboard())
            {
                return false;
            }

            if (text.Length == 0)
            {
                return true;
            }

            var bytes = Encoding.Unicode.GetBytes(text + "\0");
            hGlobal = GlobalAlloc(gmemMoveable, (UIntPtr)bytes.Length);
            if (hGlobal == IntPtr.Zero)
            {
                return false;
            }

            var lockedPtr = GlobalLock(hGlobal);
            if (lockedPtr == IntPtr.Zero)
            {
                return false;
            }

            try
            {
                Marshal.Copy(bytes, 0, lockedPtr, bytes.Length);
            }
            finally
            {
                GlobalUnlock(hGlobal);
            }

            if (SetClipboardData(cfUnicodeText, hGlobal) == IntPtr.Zero)
            {
                return false;
            }

            // Clipboard owns hGlobal once SetClipboardData succeeds.
            hGlobal = IntPtr.Zero;
            return true;
        }
        finally
        {
            if (hGlobal != IntPtr.Zero)
            {
                GlobalFree(hGlobal);
            }

            CloseClipboard();
        }
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool OpenClipboard(IntPtr hWndNewOwner);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool CloseClipboard();

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool EmptyClipboard();

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetClipboardData(uint uFormat, IntPtr hMem);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr GlobalAlloc(uint uFlags, UIntPtr dwBytes);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr GlobalFree(IntPtr hMem);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr GlobalLock(IntPtr hMem);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GlobalUnlock(IntPtr hMem);

    private async void OnWindowLoaded(object sender, RoutedEventArgs e)
    {
        if (_initialized)
        {
            return;
        }

        _initialized = true;
        _usbDeviceMonitor = new UsbDeviceMonitorService(
            Dispatcher,
            () => _ = _viewModel.HandleUsbTopologyChangedAsync());
        _usbDeviceMonitor.Attach(this);

        await _viewModel.InitializeAsync();
        _ = _viewModel.CheckForUpdatesSilentlyInBackgroundAsync();
    }

    private void OnWindowClosing(object? sender, CancelEventArgs e)
    {
        _viewModel.RequestCancelWaitRead();
        _usbDeviceMonitor?.Dispose();
        _usbDeviceMonitor = null;
        _viewModel.SaveCurrentSettings();
    }

    private void OnWindowPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && _viewModel.IsWaitingForDriverRead)
        {
            _viewModel.RequestCancelWaitRead();
            e.Handled = true;
        }
    }

    private void OnWindowStateChanged(object? sender, EventArgs e)
    {
        UpdateWindowChromeState();
    }

    private void UpdateWindowChromeState()
    {
        if (RootWindowBorder is null || MaximizeRestoreButton is null)
        {
            return;
        }

        if (WindowState == WindowState.Maximized)
        {
            RootWindowBorder.Margin = new Thickness(7);
            MaximizeRestoreIcon?.SetResourceReference(System.Windows.Shapes.Path.DataProperty, "Icon_WinRestore");
        }
        else
        {
            RootWindowBorder.Margin = new Thickness(0);
            MaximizeRestoreIcon?.SetResourceReference(System.Windows.Shapes.Path.DataProperty, "Icon_WinMaximize");
        }
    }

    private void OnMinimizeClick(object sender, RoutedEventArgs e)
    {
        WindowState = WindowState.Minimized;
    }

    private void OnMaximizeRestoreClick(object sender, RoutedEventArgs e)
    {
        WindowState = WindowState == WindowState.Maximized
            ? WindowState.Normal
            : WindowState.Maximized;
    }

    private void OnCloseClick(object sender, RoutedEventArgs e)
    {
        Close();
    }

    private void OnCatalogItemMouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (_viewModel.CanLoadCatalogModel && _viewModel.LoadCatalogModelCommand.CanExecute(null))
        {
            _viewModel.LoadCatalogModelCommand.Execute(null);
        }
    }

    private static string BuildVendorFileFilter(IReadOnlyList<string> extensions)
    {
        var allFilter = AppStrings.Get("Str_DialogAllFilesFilter");
        if (extensions.Count == 0)
        {
            return allFilter;
        }

        var patterns = string.Join(";", extensions.Select(ext =>
            ext.StartsWith('*') ? ext : $"*{ext}"));
        var prefix = AppStrings.Get("Str_DialogVendorFilterPrefix");
        return $"{prefix} ({patterns})|{patterns}|{allFilter}";
    }
}
