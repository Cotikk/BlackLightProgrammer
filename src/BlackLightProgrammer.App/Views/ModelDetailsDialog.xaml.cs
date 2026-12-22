using System.Windows;
using System.Windows.Input;
using BlackLightProgrammer.App.ViewModels;

namespace BlackLightProgrammer.App.Views;

public sealed record ModelDetailRow(string Property, string Value);

public partial class ModelDetailsDialog : Window
{
    public ModelDetailsDialog(ParameterEditorViewModel editor)
    {
        ArgumentNullException.ThrowIfNull(editor);
        InitializeComponent();

        TitleText.Text = editor.Schema?.ModelName ?? editor.Schema?.ModelId ?? string.Empty;
        SubtitleText.Text = editor.HasModelSummary ? editor.ModelSummaryText : (editor.Schema?.ModelId ?? string.Empty);

        var rows = editor.GetModelDetailsSummary()
            .Select(d => new ModelDetailRow(d.Key, d.Value))
            .ToArray();
        DetailsGrid.ItemsSource = rows;
    }

    private void OnHeaderMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed)
        {
            DragMove();
        }
    }

    private void OnCloseClick(object sender, RoutedEventArgs e)
    {
        Close();
    }
}
