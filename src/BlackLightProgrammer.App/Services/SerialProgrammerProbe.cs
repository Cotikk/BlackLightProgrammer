using System.Diagnostics;
using System.IO.Ports;
using BlackLightProgrammer.Core.Models;

namespace BlackLightProgrammer.App.Services;

/// <summary>
/// Performs fast, read-only Stage 1 hardware identification on serial COM ports:
///   1. Inventronics PRG-MUL2: 9600 8-N-2, 0x3A 0xF0 0x00 0x01 0xF0 0xE1 0x0D 0x0A
///   2. Sosen Programmer:      38400 8-N-1, FE 01 FF 00 18 8D -> expects FF 01 FF ...
/// Never modifies driver memory and closes the port immediately in all code paths.
/// </summary>
public sealed class SerialProgrammerProbe : ISerialPortProbe
{
    private const int ProbeTimeoutMs = 240;

    // 3A F0 00 01 F0 E1 0D 0A (PRG-MUL2 CmdVersionProbe)
    private static readonly byte[] PrgMul2VersionProbeFrame =
    [
        0x3A, 0xF0, 0x00, 0x01, 0xF0, 0xE1, 0x0D, 0x0A
    ];

    // 3A F0 00 01 01 F2 0D 0A (PRG-MUL2 close session)
    private static readonly byte[] PrgMul2CloseFrame =
    [
        0x3A, 0xF0, 0x00, 0x01, 0x01, 0xF2, 0x0D, 0x0A
    ];

    // FE 01 FF 00 18 8D (Sosen read-only device ping, CRC-16/CCITT-FALSE LE)
    private static readonly byte[] SosenPingFrame =
    [
        0xFE, 0x01, 0xFF, 0x00, 0x18, 0x8D
    ];

    public Task<ProgrammerHardwareKind> ProbeComPortAsync(string portName, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(portName))
        {
            return Task.FromResult(ProgrammerHardwareKind.Unknown);
        }

        return Task.Run(() => ProbeComPortBlocking(portName.Trim(), ct), ct);
    }

    private static ProgrammerHardwareKind ProbeComPortBlocking(string portName, CancellationToken ct)
    {
        if (ct.IsCancellationRequested)
        {
            return ProgrammerHardwareKind.Unknown;
        }

        if (TryProbePrgMul2(portName, ct))
        {
            return ProgrammerHardwareKind.InventronicsPrgMul2;
        }

        if (ct.IsCancellationRequested)
        {
            return ProgrammerHardwareKind.Unknown;
        }

        if (TryProbeSosen(portName, ct))
        {
            return ProgrammerHardwareKind.SosenCom;
        }

        return ProgrammerHardwareKind.Unknown;
    }

    private static bool TryProbePrgMul2(string portName, CancellationToken ct)
    {
        try
        {
            using var port = new SerialPort(portName, 9600, Parity.None, 8, StopBits.Two)
            {
                ReadTimeout = 60,
                WriteTimeout = 150,
                DtrEnable = false,
                RtsEnable = false
            };

            port.Open();
            port.DiscardInBuffer();
            port.DiscardOutBuffer();
            port.Write(PrgMul2VersionProbeFrame, 0, PrgMul2VersionProbeFrame.Length);

            var response = ReadAvailableBytes(port, ProbeTimeoutMs, ct, maxBytes: 64, stopOnCrLf: true);
            if (!IsValidPrgMul2Response(response))
            {
                return false;
            }

            try
            {
                port.Write(PrgMul2CloseFrame, 0, PrgMul2CloseFrame.Length);
                Thread.Sleep(25);
            }
            catch
            {
                // Best-effort close frame.
            }

            return true;
        }
        catch
        {
            return false;
        }
    }

    private static bool TryProbeSosen(string portName, CancellationToken ct)
    {
        try
        {
            using var port = new SerialPort(portName, 38400, Parity.None, 8, StopBits.One)
            {
                ReadTimeout = 60,
                WriteTimeout = 150,
                DtrEnable = false,
                RtsEnable = false
            };

            port.Open();
            port.DiscardInBuffer();
            port.DiscardOutBuffer();
            port.Write(SosenPingFrame, 0, SosenPingFrame.Length);

            var response = ReadAvailableBytes(port, ProbeTimeoutMs, ct, maxBytes: 128, stopOnCrLf: false);
            return IsValidSosenResponse(response);
        }
        catch
        {
            return false;
        }
    }

    public static bool IsValidPrgMul2Response(ReadOnlySpan<byte> rx)
    {
        if (rx.Length < 7)
        {
            return false;
        }

        // Skip possible leading echo if half-duplex adapter reflected our 8-byte TX frame.
        var span = rx;
        if (span.Length > PrgMul2VersionProbeFrame.Length &&
            span[..PrgMul2VersionProbeFrame.Length].SequenceEqual(PrgMul2VersionProbeFrame))
        {
            span = span[PrgMul2VersionProbeFrame.Length..];
        }

        if (span.Length < 7 || span.SequenceEqual(PrgMul2VersionProbeFrame))
        {
            return false;
        }

        var startIdx = span.IndexOf((byte)0x3A);
        if (startIdx < 0 || span.Length - startIdx < 7)
        {
            return false;
        }

        span = span[startIdx..];
        var payloadLen = span[3];
        var expectedLen = 7 + payloadLen;
        if (span.Length < expectedLen)
        {
            return false;
        }

        var frame = span[..expectedLen];
        if (frame[^2] != 0x0D || frame[^1] != 0x0A)
        {
            return false;
        }

        byte sum = 0;
        for (var i = 1; i < expectedLen - 3; i++)
        {
            sum = unchecked((byte)(sum + frame[i]));
        }

        return sum == frame[^3];
    }

    public static bool IsValidSosenResponse(ReadOnlySpan<byte> rx)
    {
        if (rx.Length < 6)
        {
            return false;
        }

        for (var i = 0; i <= rx.Length - 6; i++)
        {
            if (rx[i] == 0xFF && rx[i + 1] == 0x01 && rx[i + 2] == 0xFF)
            {
                return true;
            }
        }

        return false;
    }

    private static byte[] ReadAvailableBytes(
        SerialPort port,
        int totalTimeoutMs,
        CancellationToken ct,
        int maxBytes,
        bool stopOnCrLf)
    {
        var buffer = new List<byte>(maxBytes);
        var chunk = new byte[64];
        var sw = Stopwatch.StartNew();
        var lastDataMs = -1L;

        while (sw.ElapsedMilliseconds < totalTimeoutMs && !ct.IsCancellationRequested && buffer.Count < maxBytes)
        {
            try
            {
                var toRead = Math.Min(chunk.Length, maxBytes - buffer.Count);
                var read = port.Read(chunk, 0, toRead);
                if (read > 0)
                {
                    for (var i = 0; i < read; i++)
                    {
                        buffer.Add(chunk[i]);
                    }

                    lastDataMs = sw.ElapsedMilliseconds;
                    if (stopOnCrLf && buffer.Count >= 7 && buffer[^2] == 0x0D && buffer[^1] == 0x0A)
                    {
                        break;
                    }
                }
            }
            catch (TimeoutException)
            {
                if (lastDataMs >= 0 && sw.ElapsedMilliseconds - lastDataMs >= 50)
                {
                    break;
                }
            }
        }

        return buffer.ToArray();
    }
}
