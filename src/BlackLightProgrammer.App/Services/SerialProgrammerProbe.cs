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
    private const int ProbeTimeoutMs = 320;

    // 3A F0 00 01 F0 E1 0D 0A (PRG-MUL2 CmdVersionProbe)
    private static readonly byte[] PrgMul2VersionProbeFrame =
    [
        0x3A, 0xF0, 0x00, 0x01, 0xF0, 0xE1, 0x0D, 0x0A
    ];

    // 3A 21 00 01 03 25 0D 0A (PRG-MUL2 select 1-10V bus)
    private static readonly byte[] PrgMul2Select1To10Frame =
    [
        0x3A, 0x21, 0x00, 0x01, 0x03, 0x25, 0x0D, 0x0A
    ];

    // 3A 51 00 01 00 52 0D 0A (OneToTenInventronicsHwDx2.SelectBank(0))
    private static readonly byte[] PrgMul2SelectBank0Frame =
    [
        0x3A, 0x51, 0x00, 0x01, 0x00, 0x52, 0x0D, 0x0A
    ];

    // 3A 21 00 01 01 23 0D 0A (PRG-MUL2 normal end online bus)
    private static readonly byte[] PrgMul2EndBusFrame =
    [
        0x3A, 0x21, 0x00, 0x01, 0x01, 0x23, 0x0D, 0x0A
    ];

    // 3A F0 00 01 01 F2 0D 0A (PRG-MUL2 close session)
    private static readonly byte[] PrgMul2CloseFrame =
    [
        0x3A, 0xF0, 0x00, 0x01, 0x01, 0xF2, 0x0D, 0x0A
    ];

    // FE 00 60 00 FD B2 (Sosen V11 read-only status ping -> expects FF 00 60 ...)
    private static readonly byte[] SosenV11StatusFrame =
    [
        0xFE, 0x00, 0x60, 0x00, 0xFD, 0xB2
    ];

    // FE 01 FF 00 18 8D (Sosen legacy read-only device ping -> expects FF 01 FF ...)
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

    public static Task<bool> ProbePrgMul2Dx2AttachedAsync(string portName, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(portName))
        {
            return Task.FromResult(false);
        }

        return Task.Run(() => TryProbePrgMul2(portName.Trim(), ct, out var isDx2) && isDx2, ct);
    }

    private static ProgrammerHardwareKind ProbeComPortBlocking(string portName, CancellationToken ct)
    {
        if (ct.IsCancellationRequested)
        {
            return ProgrammerHardwareKind.Unknown;
        }

        if (TryProbePrgMul2(portName, ct, out var isDx2T4tp))
        {
            return isDx2T4tp
                ? ProgrammerHardwareKind.InventronicsPrgMul2T4tp
                : ProgrammerHardwareKind.InventronicsPrgMul2;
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

    private static bool TryProbePrgMul2(string portName, CancellationToken ct, out bool isDx2T4tp)
    {
        isDx2T4tp = false;
        try
        {
            using var port = new SerialPort(portName, 9600, Parity.None, 8, StopBits.Two)
            {
                ReadTimeout = 80,
                WriteTimeout = 200,
                DtrEnable = false,
                RtsEnable = false
            };

            port.Open();
            port.DiscardInBuffer();
            port.DiscardOutBuffer();
            port.Write(PrgMul2VersionProbeFrame, 0, PrgMul2VersionProbeFrame.Length);

            var response = ReadAvailableBytes(
                port,
                ProbeTimeoutMs,
                ct,
                maxBytes: 64,
                stopOnCrLf: true,
                ignoreEchoFrame: PrgMul2VersionProbeFrame);
            if (!IsValidPrgMul2Response(response))
            {
                return false;
            }

            // Fast (~90 ms) read-only check: select 1-10V bus and test Bank 0 (0x51).
            // If byte[4] == 0x55, a T4TP Dx2 driver (e.g. IT 0-10 series) is currently attached.
            try
            {
                port.DiscardInBuffer();
                port.Write(PrgMul2Select1To10Frame, 0, PrgMul2Select1To10Frame.Length);
                var busResp = ReadAvailableBytes(
                    port,
                    180,
                    ct,
                    maxBytes: 32,
                    stopOnCrLf: true,
                    ignoreEchoFrame: PrgMul2Select1To10Frame);

                if (IsValidPrgMul2AckFrame(busResp, expectedCmd: 0x22))
                {
                    port.DiscardInBuffer();
                    port.Write(PrgMul2SelectBank0Frame, 0, PrgMul2SelectBank0Frame.Length);
                    var bankResp = ReadAvailableBytes(
                        port,
                        180,
                        ct,
                        maxBytes: 32,
                        stopOnCrLf: true,
                        ignoreEchoFrame: PrgMul2SelectBank0Frame);

                    isDx2T4tp = IsValidPrgMul2AckFrame(bankResp, expectedCmd: 0x52);

                    port.Write(PrgMul2EndBusFrame, 0, PrgMul2EndBusFrame.Length);
                    Thread.Sleep(20);
                }
            }
            catch
            {
                // Optional Dx2 hint only; PRG-MUL2 identity is already confirmed.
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
                ReadTimeout = 80,
                WriteTimeout = 200,
                DtrEnable = false,
                RtsEnable = false
            };

            port.Open();

            // Send proven legacy Sosen ping (FE 01 FF 00 18 8D -> FF 01 FF ...) first.
            port.DiscardInBuffer();
            port.DiscardOutBuffer();
            port.Write(SosenPingFrame, 0, SosenPingFrame.Length);

            var legacyResponse = ReadAvailableBytes(port, ProbeTimeoutMs, ct, maxBytes: 128, stopOnCrLf: false);
            if (IsValidSosenResponse(legacyResponse))
            {
                return true;
            }

            if (ct.IsCancellationRequested)
            {
                return false;
            }

            // Fallback to Sosen V11 status ping (FE 00 60 00 FD B2 -> FF 00 60 ...).
            port.DiscardInBuffer();
            port.DiscardOutBuffer();
            port.Write(SosenV11StatusFrame, 0, SosenV11StatusFrame.Length);

            var v11Response = ReadAvailableBytes(port, ProbeTimeoutMs, ct, maxBytes: 128, stopOnCrLf: false);
            return IsValidSosenResponse(v11Response);
        }
        catch
        {
            return false;
        }
    }

    public static bool IsValidPrgMul2AckFrame(ReadOnlySpan<byte> rx, byte expectedCmd)
    {
        if (rx.Length < 8)
        {
            return false;
        }

        for (var i = 0; i <= rx.Length - 8; i++)
        {
            if (rx[i] != 0x3A || rx[i + 1] != expectedCmd || rx[i + 3] != 0x01)
            {
                continue;
            }

            var frame = rx.Slice(i, 8);
            if (frame[6] != 0x0D || frame[7] != 0x0A)
            {
                continue;
            }

            var sum = unchecked((byte)(frame[1] + frame[2] + frame[3] + frame[4]));
            if (sum == frame[5] && frame[4] == 0x55)
            {
                return true;
            }
        }

        return false;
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
            if (rx[i] == 0xFF &&
                ((rx[i + 1] == 0x01 && rx[i + 2] == 0xFF) ||
                 (rx[i + 1] == 0x00 && rx[i + 2] == 0x60)))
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
        bool stopOnCrLf,
        byte[]? ignoreEchoFrame = null)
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
                        // Do not break early if the only bytes received so far are our own half-duplex TX echo!
                        if (ignoreEchoFrame is null ||
                            buffer.Count != ignoreEchoFrame.Length ||
                            !buffer.SequenceEqual(ignoreEchoFrame))
                        {
                            break;
                        }
                    }
                }
            }
            catch (TimeoutException)
            {
                if (lastDataMs >= 0 && sw.ElapsedMilliseconds - lastDataMs >= 50)
                {
                    if (ignoreEchoFrame is null ||
                        buffer.Count != ignoreEchoFrame.Length ||
                        !buffer.SequenceEqual(ignoreEchoFrame))
                    {
                        break;
                    }
                }
            }
        }

        return buffer.ToArray();
    }
}
