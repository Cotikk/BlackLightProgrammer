using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Shapes;

namespace BlackLightProgrammer.App.Views;

public enum ConfirmDialogTone
{
    Warning,
    Danger,
    Info
}

public partial class ConfirmDialog : Window
{
    public ConfirmDialog(
        string title,
        string message,
        string confirmText,
        string cancelText,
        ConfirmDialogTone tone = ConfirmDialogTone.Warning)
    {
        InitializeComponent();

        Title = title;
        TitleTextBlock.Text = title;
        PopulateFormattedMessage(message);
        ConfirmButton.Content = confirmText;
        CancelButton.Content = cancelText;

        ApplyTone(tone);
        Loaded += (_, _) => CancelButton.Focus();
    }

    public static bool Show(
        Window? owner,
        string title,
        string message,
        string confirmText,
        string cancelText,
        ConfirmDialogTone tone = ConfirmDialogTone.Warning)
    {
        var dialog = new ConfirmDialog(title, message, confirmText, cancelText, tone);
        if (owner is not null && owner.IsLoaded)
        {
            dialog.Owner = owner;
            dialog.WindowStartupLocation = WindowStartupLocation.CenterOwner;
        }
        else
        {
            dialog.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        }

        return dialog.ShowDialog() == true;
    }

    private void PopulateFormattedMessage(string message)
    {
        MessageTextBlock.Inlines.Clear();
        if (string.IsNullOrEmpty(message))
        {
            return;
        }

        var pos = 0;
        var foundQuoted = false;
        while (pos < message.Length)
        {
            var openIdx = message.IndexOf('\'', pos);
            if (openIdx < 0)
            {
                break;
            }

            var closeIdx = message.IndexOf('\'', openIdx + 1);
            if (closeIdx <= openIdx + 1)
            {
                break;
            }

            if (openIdx > pos)
            {
                MessageTextBlock.Inlines.Add(new Run(message[pos..openIdx]));
            }

            var quotedRun = new Run(message[openIdx..(closeIdx + 1)])
            {
                FontWeight = FontWeights.SemiBold
            };
            quotedRun.SetResourceReference(TextElement.ForegroundProperty, "Brush_TextPrimary");
            MessageTextBlock.Inlines.Add(quotedRun);

            pos = closeIdx + 1;
            foundQuoted = true;
        }

        if (!foundQuoted)
        {
            MessageTextBlock.Inlines.Add(new Run(message));
        }
        else if (pos < message.Length)
        {
            MessageTextBlock.Inlines.Add(new Run(message[pos..]));
        }
    }

    private void ApplyTone(ConfirmDialogTone tone)
    {
        switch (tone)
        {
            case ConfirmDialogTone.Danger:
                IconBadge.SetResourceReference(Border.BackgroundProperty, "Brush_ErrorSoft");
                IconPath.SetResourceReference(Path.DataProperty, "Icon_Clear");
                IconPath.SetResourceReference(Shape.StrokeProperty, "Brush_Error");
                ConfirmButton.SetResourceReference(StyleProperty, "DangerActionButtonStyle");
                break;

            case ConfirmDialogTone.Info:
                IconBadge.SetResourceReference(Border.BackgroundProperty, "Brush_SurfaceMuted");
                IconPath.SetResourceReference(Path.DataProperty, "Icon_Info");
                IconPath.SetResourceReference(Shape.StrokeProperty, "Brush_TextPrimary");
                ConfirmButton.SetResourceReference(StyleProperty, "PrimaryActionButtonStyle");
                break;

            default:
                IconBadge.SetResourceReference(Border.BackgroundProperty, "Brush_WarningSoft");
                IconPath.SetResourceReference(Path.DataProperty, "Icon_AlertTriangle");
                IconPath.SetResourceReference(Shape.StrokeProperty, "Brush_Warning");
                ConfirmButton.SetResourceReference(StyleProperty, "PrimaryActionButtonStyle");
                break;
        }
    }

    private void OnHeaderMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed)
        {
            DragMove();
        }
    }

    private void OnConfirmClick(object sender, RoutedEventArgs e)
    {
        DialogResult = true;
        Close();
    }

    private void OnCancelClick(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }
}
