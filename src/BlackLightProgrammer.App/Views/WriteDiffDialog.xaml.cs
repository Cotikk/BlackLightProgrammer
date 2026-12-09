using System.ComponentModel;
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

    protected override void OnClosing(CancelEventArgs e)
    {
        if (DataContext is WriteDiffViewModel { IsExecuting: true })
        {
            e.Cancel = true;
            return;
        }

        base.OnClosing(e);
    }

    private void OnCloseClicked(object sender, RoutedEventArgs e)
    {
        if (DataContext is WriteDiffViewModel { IsExecuting: true })
        {
            return;
        }

        DialogResult = DataContext is WriteDiffViewModel { IsResultSuccess: true };
        Close();
    }
}
