using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;

namespace BlackLightProgrammer.App.Services;

/// <summary>
/// Listens for Windows WM_DEVICECHANGE notifications (including explicit GUID_DEVINTERFACE_COMPORT
/// arrival/removal via RegisterDeviceNotification) and raises a debounced callback so MainViewModel
/// can detect programmer plug/unplug events reliably while ignoring unrelated USB devices.
/// </summary>
public sealed class UsbDeviceMonitorService : IDisposable
{
    private const int WmDeviceChange = 0x0219;
    private const int DbtDeviceArrival = 0x8000;
    private const int DbtDeviceRemoveComplete = 0x8004;
    private const int DbtDevNodesChanged = 0x0007;
    private const int DbtDevTypDeviceInterface = 0x0005;
    private const int DeviceNotifyWindowHandle = 0x00000000;

    // GUID_DEVINTERFACE_COMPORT: guarantees DBT_DEVICEARRIVAL fires once a USB-UART VCP COM port is ready.
    private static readonly Guid GuidDevInterfaceComPort = new("86E0D1E0-8089-11D0-9CE4-08003E301F73");
    // GUID_DEVINTERFACE_HID: guarantees arrival/removal fires for USB-HID programmers (e.g., OSRAM DALI magic, FEIG NFC).
    private static readonly Guid GuidDevInterfaceHid = new("4D1E55B2-F16F-11CF-88CB-001111000030");

    private readonly Action _onDeviceChangeDebounced;
    private readonly DispatcherTimer _debounceTimer;
    private HwndSource? _hwndSource;
    private IntPtr _comPortNotificationHandle = IntPtr.Zero;
    private IntPtr _hidNotificationHandle = IntPtr.Zero;
    private bool _disposed;

    public UsbDeviceMonitorService(Dispatcher dispatcher, Action onDeviceChangeDebounced, int debounceMs = 700)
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
        _comPortNotificationHandle = RegisterInterfaceNotification(handle, GuidDevInterfaceComPort);
        _hidNotificationHandle = RegisterInterfaceNotification(handle, GuidDevInterfaceHid);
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
        UnregisterInterfaceNotification(ref _comPortNotificationHandle);
        UnregisterInterfaceNotification(ref _hidNotificationHandle);
        _hwndSource?.RemoveHook(WndProc);
        _hwndSource = null;
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WmDeviceChange && !_disposed)
        {
            var eventType = unchecked((int)(wParam.ToInt64() & 0xFFFF));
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

    private static IntPtr RegisterInterfaceNotification(IntPtr windowHandle, Guid classGuid)
    {
        try
        {
            var filter = new DevBroadcastDeviceInterface
            {
                Size = Marshal.SizeOf<DevBroadcastDeviceInterface>(),
                DeviceType = DbtDevTypDeviceInterface,
                Reserved = 0,
                ClassGuid = classGuid,
                Name = 0
            };

            var buffer = Marshal.AllocHGlobal(filter.Size);
            try
            {
                Marshal.StructureToPtr(filter, buffer, fDeleteOld: false);
                return RegisterDeviceNotification(
                    windowHandle,
                    buffer,
                    DeviceNotifyWindowHandle);
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }
        }
        catch
        {
            // Fallback gracefully to standard WM_DEVICECHANGE / DBT_DEVNODES_CHANGED.
            return IntPtr.Zero;
        }
    }

    private static void UnregisterInterfaceNotification(ref IntPtr handle)
    {
        if (handle != IntPtr.Zero)
        {
            try
            {
                UnregisterDeviceNotification(handle);
            }
            catch
            {
                // Ignore teardown errors.
            }
            finally
            {
                handle = IntPtr.Zero;
            }
        }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DevBroadcastDeviceInterface
    {
        public int Size;
        public int DeviceType;
        public int Reserved;
        public Guid ClassGuid;
        public short Name;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr RegisterDeviceNotification(
        IntPtr hRecipient,
        IntPtr notificationFilter,
        int flags);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnregisterDeviceNotification(IntPtr handle);
}
