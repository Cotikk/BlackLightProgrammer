using System.Windows;
using System.Windows.Input;
using BlackLightProgrammer.App.ViewModels;

namespace BlackLightProgrammer.App.Views;

public partial class SaveProfileDialog : Window
{
    private readonly SaveProfileDialogViewModel _viewModel;

    public SaveProfileDialog(SaveProfileDialogViewModel viewModel)
    {
        InitializeComponent();
        _viewModel = viewModel ?? throw new ArgumentNullException(nameof(viewModel));
        DataContext = _viewModel;
    }

    private void OnProfileNameUserInput(object sender, TextCompositionEventArgs e)
    {
        _viewModel.MarkProfileNameManuallyEdited();
    }

    private void OnFamilySelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        if (_viewModel.IsCustomFamilySelected)
        {
            Dispatcher.BeginInvoke(() => CustomFamilyTextBox.Focus());
        }
    }

    private void OnVariantPresetClick(object sender, RoutedEventArgs e)
    {
        if (sender is System.Windows.Controls.Button { Tag: string variant })
        {
            _viewModel.SetVariantPreset(variant);
        }
    }

    private void OnKelvinPresetClick(object sender, RoutedEventArgs e)
    {
        if (sender is System.Windows.Controls.Button { Tag: string raw } && int.TryParse(raw, out var kelvin))
        {
            _viewModel.SetColorTemperaturePreset(kelvin);
        }
    }

    private void OnSaveClick(object sender, RoutedEventArgs e)
    {
        if (_viewModel.TryBuildMetadata(out _, out _, out _, out _, out _, out _, out _, out _))
        {
            DialogResult = true;
            Close();
        }
    }

    private void OnHeaderMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed)
        {
            DragMove();
        }
    }

    private void OnCancelClick(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }
}
