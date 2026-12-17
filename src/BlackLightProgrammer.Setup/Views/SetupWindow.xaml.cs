using System;
using System.Windows;
using System.Windows.Forms;
using System.Windows.Input;
using BlackLightProgrammer.Setup.ViewModels;

namespace BlackLightProgrammer.Setup.Views;

public partial class SetupWindow : Window
{
    private readonly SetupViewModel _viewModel;
    private bool _initialized;

    public SetupWindow(SetupViewModel viewModel)
    {
        InitializeComponent();
        _viewModel = viewModel ?? throw new ArgumentNullException(nameof(viewModel));
        DataContext = _viewModel;

        _viewModel.PickInstallFolderHandler = currentPath =>
        {
            using var dialog = new FolderBrowserDialog
            {
                Description = _viewModel.Strings.BrowseDialogDescription,
                ShowNewFolderButton = true,
                SelectedPath = currentPath
            };

            return dialog.ShowDialog() == System.Windows.Forms.DialogResult.OK
                ? dialog.SelectedPath
                : null;
        };

        _viewModel.RequestCloseWindowHandler = Close;
        Loaded += OnWindowLoaded;
        Closed += (_, _) => _viewModel.OnWindowClosed();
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

    private void OnHeaderMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed)
        {
            DragMove();
        }
    }

    private void OnMinimizeClick(object sender, RoutedEventArgs e)
    {
        WindowState = WindowState.Minimized;
    }

    private void OnCloseClick(object sender, RoutedEventArgs e)
    {
        if (_viewModel.IsProgressPage)
        {
            _viewModel.CancelCommand.Execute(null);
            return;
        }

        Close();
    }
}
