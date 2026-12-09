using System.ComponentModel;
using System.Windows;
using BlackLightProgrammer.App.Services;
using BlackLightProgrammer.App.ViewModels;
using Microsoft.Win32;

namespace BlackLightProgrammer.App.Views;

public partial class MainWindow : Window
{
    private readonly MainViewModel _viewModel;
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
            Clipboard.SetText(text);
        };
    }

    private async void OnWindowLoaded(object sender, RoutedEventArgs e)
    {
        if (_initialized)
        {
            return;
        }

        _initialized = true;
        await _viewModel.InitializeAsync();
    }

    private void OnWindowClosing(object? sender, CancelEventArgs e)
    {
        _viewModel.SaveCurrentSettings();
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
