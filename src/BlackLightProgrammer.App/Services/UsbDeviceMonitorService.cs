using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;

namespace BlackLightProgrammer.App.Services;

/// <summary>
/// Listens for Windows WM_DEVICECHANGE notifications via HwndSource and raises a debounced
/// callback so MainViewModel can check passive port topology changes (ignoring mice, flash drives, etc.).
/// </summary>
public sealed class UsbDeviceMonitorService : IDisposable
{
    private const int WmDeviceChange = 0x0219;
    private const int DbtDeviceArrival = 0x8000;
    private const int DbtDeviceRemoveComplete = 0x8004;
    private const int DbtDevNodesChanged = 0x0007;

    private readonly Action _onDeviceChangeDebounced;
    private readonly DispatcherTimer _debounceTimer;
    private HwndSource? _hwndSource;
    private bool _disposed;

    public UsbDeviceMonitorService(Dispatcher dispatcher, Action onDeviceChangeDebounced, int debounceMs = 450)
    {
        ArgumentNullException.ThrowIfNull(dispatcher);
        _onDeviceChangeDebounced = onDeviceChangeDebounced ?? throw new ArgumentNullException(nameof(onDeviceChangeDebounced));

        _debounceTimer = new DispatcherTimer(DispatcherPriority.Background, dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(Math.Max(150, debounceMs))
        };
        _debounceTimer.Tick += OnDebounceTick;
    }

    public void Attach(Window window)
    {
        ArgumentNullException.ThrowIfNull(window);
        if (_disposed || _hwndSource is not null)
        {
            return;
        }

        var handle = new WindowInteropHelper(window).Handle;
        if (handle == IntPtr.Zero)
        {
            return;
        }

        _hwndSource = HwndSource.FromHwnd(handle);
        _hwndSource?.AddHook(WndProc);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _debounceTimer.Stop();
        _debounceTimer.Tick -= OnDebounceTick;
        _hwndSource?.RemoveHook(WndProc);
        _hwndSource = null;
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WmDeviceChange && !_disposed)
        {
            var eventType = wParam.ToInt32();
            if (eventType is DbtDeviceArrival or DbtDeviceRemoveComplete or DbtDevNodesChanged)
            {
                _debounceTimer.Stop();
                _debounceTimer.Start();
            }
        }

        return IntPtr.Zero;
    }

    private void OnDebounceTick(object? sender, EventArgs e)
    {
        _debounceTimer.Stop();
        if (!_disposed)
        {
            _onDeviceChangeDebounced();
        }
    }
}
