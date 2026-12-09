using System.Windows;
using System.Windows.Controls;
using BlackLightProgrammer.App.ViewModels;

namespace BlackLightProgrammer.App.Views;

public partial class CaptureConsoleView : UserControl
{
    private CaptureConsoleViewModel? _consoleVm;

    public CaptureConsoleView()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
        Unloaded += OnUnloaded;
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        DetachConsole();
    }

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        DetachConsole();

        if (e.NewValue is MainViewModel mainVm)
        {
            _consoleVm = mainVm.CaptureConsole;
        }
        else if (e.NewValue is CaptureConsoleViewModel consoleVm)
        {
            _consoleVm = consoleVm;
        }

        if (_consoleVm is not null)
        {
            _consoleVm.EntryAdded += OnConsoleEntryAdded;
        }
    }

    private void DetachConsole()
    {
        if (_consoleVm is not null)
        {
            _consoleVm.EntryAdded -= OnConsoleEntryAdded;
            _consoleVm = null;
        }
    }

    private void OnConsoleEntryAdded(object? sender, EventArgs e)
    {
        if (_consoleVm is not { AutoScroll: true, IsExpanded: true } || CaptureGrid.Items.Count == 0)
        {
            return;
        }

        var lastItem = CaptureGrid.Items[^1];
        CaptureGrid.ScrollIntoView(lastItem);
    }
}
