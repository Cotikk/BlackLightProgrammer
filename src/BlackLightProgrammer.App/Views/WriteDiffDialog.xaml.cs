using System.Windows;
using BlackLightProgrammer.App.ViewModels;

namespace BlackLightProgrammer.App.Views;

public partial class WriteDiffDialog : Window
{
    public WriteDiffDialog(WriteDiffViewModel viewModel)
    {
        InitializeComponent();
        DataContext = viewModel ?? throw new ArgumentNullException(nameof(viewModel));
    }

    private void OnCloseClicked(object sender, RoutedEventArgs e)
    {
        if (DataContext is WriteDiffViewModel { IsResultSuccess: true })
        {
            DialogResult = true;
        }
        else
        {
            DialogResult = false;
        }

        Close();
    }
}
