using System.IO.Ports;
using BlackLightProgrammer.Core.Models;

namespace BlackLightProgrammer.Adapter.MultiProg.Protocol;

public interface IMultiProgTransport : IDisposable
{
    bool IsOpen { get; }

    string PortName { get; }

    void Open();

    void DiscardInBuffer();

    void Write(ReadOnlySpan<byte> buffer);

    int ReadByteWithTimeout(int timeoutMs);
}

public sealed class SerialPortMultiProgTransport : IMultiProgTransport
{
    private readonly SerialPort _serialPort;

    public SerialPortMultiProgTransport(string portName, int baudRate = 9600)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(portName);
        PortName = portName.Trim();

        _serialPort = new SerialPort(PortName, baudRate, Parity.None, 8, StopBits.Two)
        {
            ReadTimeout = 3300,
            WriteTimeout = 3300,
            DtrEnable = true,
            RtsEnable = true
        };
    }

    public bool IsOpen => _serialPort.IsOpen;

    public string PortName { get; }

    public void Open()
    {
        if (!_serialPort.IsOpen)
        {
            _serialPort.Open();
        }
    }

    public void DiscardInBuffer()
    {
        if (_serialPort.IsOpen)
        {
            _serialPort.DiscardInBuffer();
        }
    }

    public void Write(ReadOnlySpan<byte> buffer)
    {
        var arr = buffer.ToArray();
        _serialPort.Write(arr, 0, arr.Length);
    }

    public int ReadByteWithTimeout(int timeoutMs)
    {
        _serialPort.ReadTimeout = Math.Max(50, timeoutMs);
        return _serialPort.ReadByte();
    }

    public void Dispose()
    {
        if (_serialPort.IsOpen)
        {
            try
            {
                _serialPort.Close();
            }
            catch
            {
                // Best-effort serial close.
            }
        }

        _serialPort.Dispose();
    }

    public static IReadOnlyList<DevicePortInfo> DiscoverSerialPorts()
    {
        var portNames = SerialPort.GetPortNames()
            .Where(p => !string.IsNullOrWhiteSpace(p))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(p => p, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        return portNames
            .Select(p => new DevicePortInfo(
                PortId: p,
                DisplayName: $"{p} (Inventronics PRG-MUL2)",
                Kind: TransportKind.SerialCom,
                VidPid: null,
                HardwareDescription: "Serial COM Port (9600 8-N-2)",
                SuggestedBrandId: "multiprog"))
            .ToArray();
    }
}
