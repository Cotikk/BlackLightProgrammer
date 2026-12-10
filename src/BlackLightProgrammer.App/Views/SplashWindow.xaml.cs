using System.Reflection;
using System.Windows;
using System.Windows.Media.Animation;

namespace BlackLightProgrammer.App.Views;

public partial class SplashWindow : Window
{
    public SplashWindow()
    {
        InitializeComponent();
        var version = Assembly.GetExecutingAssembly().GetName().Version;
        VersionTextBlock.Text = version is not null
            ? $"v{version.Major}.{version.Minor}"
            : "v1.0";
    }

    public void SetStatus(string statusText)
    {
        if (string.IsNullOrWhiteSpace(statusText))
        {
            return;
        }

        if (Dispatcher.CheckAccess())
        {
            StatusTextBlock.Text = statusText;
        }
        else
        {
            _ = Dispatcher.InvokeAsync(() => StatusTextBlock.Text = statusText);
        }
    }

    public Task FadeOutAndCloseAsync()
    {
        if (!IsLoaded)
        {
            Close();
            return Task.CompletedTask;
        }

        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var animation = new DoubleAnimation
        {
            From = Opacity,
            To = 0.0,
            Duration = TimeSpan.FromMilliseconds(180),
            FillBehavior = FillBehavior.Stop
        };

        animation.Completed += (_, _) =>
        {
            Opacity = 0.0;
            try
            {
                if (IsVisible)
                {
                    Close();
                }
            }
            finally
            {
                tcs.TrySetResult();
            }
        };

        BeginAnimation(OpacityProperty, animation);
        return tcs.Task;
    }
}
