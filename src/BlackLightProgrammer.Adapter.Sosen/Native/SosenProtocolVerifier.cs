using System.Globalization;
using System.Text;

namespace BlackLightProgrammer.Adapter.Sosen.Native;

/// <summary>
/// Represents verified Sosen programmer and attached driver identity parsed from
/// handshake RX frames and native <c>NicksV3GetNick</c> slots.
/// </summary>
public sealed record SosenHandshakeIdentity(
    bool IsVerified,
    string? ProtocolFamily,
    string? ProgrammerIdHex,
    string? DriverIdHex,
    IReadOnlyList<string> NickSlots);

/// <summary>
/// Pure protocol helpers for validating Sosen CRC-16/CCITT-FALSE frames,
/// parsing V11/D4/GS programmer handshake responses, and decoding nick buffers.
/// </summary>
public static class SosenProtocolVerifier
{
    private const ushort Crc16CcittFalseInit = 0xFFFF;
    private const ushort Crc16CcittFalsePoly = 0x1021;

    /// <summary>
    /// Computes standard CRC-16/CCITT-FALSE (poly 0x1021, init 0xFFFF, no final XOR).
    /// </summary>
    public static ushort ComputeCrc16CcittFalse(ReadOnlySpan<byte> data)
    {
        ushort crc = Crc16CcittFalseInit;
        foreach (byte b in data)
        {
            crc ^= (ushort)(b << 8);
            for (int bit = 0; bit < 8; bit++)
            {
                crc = (crc & 0x8000) != 0
                    ? (ushort)((crc << 1) ^ Crc16CcittFalsePoly)
                    : (ushort)(crc << 1);
            }
        }

        return crc;
    }

    /// <summary>
    /// Verifies a frame whose trailing 2 bytes store CRC-16/CCITT-FALSE in Little-Endian order (FE/FF frames).
    /// </summary>
    public static bool VerifyCrc16LittleEndian(ReadOnlySpan<byte> frame)
    {
        if (frame.Length < 4)
        {
            return false;
        }

        ushort computed = ComputeCrc16CcittFalse(frame[..^2]);
        ushort expected = (ushort)(frame[^2] | (frame[^1] << 8));
        return computed == expected;
    }

    /// <summary>
    /// Verifies a frame whose trailing 2 bytes store CRC-16/CCITT-FALSE in Big-Endian order (A5/5A frames).
    /// </summary>
    public static bool VerifyCrc16BigEndian(ReadOnlySpan<byte> frame)
    {
        if (frame.Length < 4)
        {
            return false;
        }

        ushort computed = ComputeCrc16CcittFalse(frame[..^2]);
        ushort expected = (ushort)((frame[^2] << 8) | frame[^1]);
        return computed == expected;
    }

    /// <summary>
    /// Attempts to recognize and authenticate a Sosen programmer handshake RX frame.
    /// </summary>
    public static bool TryParseHandshakeRxFrame(ReadOnlySpan<byte> frame, out SosenHandshakeIdentity? identity)
    {
        identity = null;
        if (frame.Length < 6)
        {
            return false;
        }

        // V11 Status block: FF 00 60 60 [96 B payload...] [2 B CRC-16 LE] (102 bytes)
        if (frame.Length >= 102 &&
            frame[0] == 0xFF && frame[1] == 0x00 && frame[2] == 0x60 && frame[3] == 0x60 &&
            VerifyCrc16LittleEndian(frame))
        {
            ReadOnlySpan<byte> progSlice = frame.Slice(4, 8);
            if (!IsAllZero(progSlice))
            {
                string progId = FormatHexCompact(progSlice);
                ReadOnlySpan<byte> drvSlice = frame.Slice(52, 8);
                string? drvId = !IsAllZero(drvSlice) ? FormatHexCompact(drvSlice) : null;
                identity = new SosenHandshakeIdentity(
                    IsVerified: true,
                    ProtocolFamily: "V11-Status (0x60)",
                    ProgrammerIdHex: progId,
                    DriverIdHex: drvId,
                    NickSlots: Array.Empty<string>());
                return true;
            }
        }

        // V11 Probe response: FF 01 FF 20 [32 B payload...] [2 B CRC-16 LE] (38 bytes)
        if (frame.Length >= 38 &&
            frame[0] == 0xFF && frame[1] == 0x01 && frame[2] == 0xFF && frame[3] == 0x20 &&
            VerifyCrc16LittleEndian(frame))
        {
            ReadOnlySpan<byte> progSlice = frame.Slice(4, 8);
            if (!IsAllZero(progSlice))
            {
                identity = new SosenHandshakeIdentity(
                    IsVerified: true,
                    ProtocolFamily: "V11-Probe (0xFF)",
                    ProgrammerIdHex: FormatHexCompact(progSlice),
                    DriverIdHex: null,
                    NickSlots: Array.Empty<string>());
                return true;
            }
        }

        // D4 / DLT645 response: 68 [6 B addr] 68 [ctrl] [len] [payload...] [CS] 16
        if (frame.Length >= 12 &&
            frame[0] == 0x68 && frame[7] == 0x68 && frame[^1] == 0x16 &&
            VerifyDlt645Checksum(frame))
        {
            // Ignore exact broadcast/echo request frame (ctrl == 0x01 only without reply bit 0x80).
            byte ctrl = frame[8];
            if ((ctrl & 0x80) != 0 || ctrl != 0x01)
            {
                identity = new SosenHandshakeIdentity(
                    IsVerified: true,
                    ProtocolFamily: "D4-DLT645",
                    ProgrammerIdHex: FormatHexCompact(frame.Slice(1, 6)),
                    DriverIdHex: null,
                    NickSlots: Array.Empty<string>());
                return true;
            }
        }

        // GS / V10 response: FF 10 ... with valid CRC-16 LE (non-TX query)
        if (frame.Length >= 8 &&
            frame[0] == 0xFF && frame[1] == 0x10 &&
            (frame[2] != 0x10 || frame[3] != 0x11) &&
            VerifyCrc16LittleEndian(frame))
        {
            identity = new SosenHandshakeIdentity(
                IsVerified: true,
                ProtocolFamily: "GS-V10",
                ProgrammerIdHex: FormatHexCompact(frame.Slice(2, Math.Min(8, frame.Length - 4))),
                DriverIdHex: null,
                NickSlots: Array.Empty<string>());
            return true;
        }

        return false;
    }

    /// <summary>
    /// Decodes the 521-byte <c>SosenProgrammerNicksV3GetNick</c> buffer (<c>1 + 4 * 130</c> bytes).
    /// </summary>
    public static IReadOnlyList<string> ParseNickBuffer(ReadOnlySpan<byte> nickBuf521)
    {
        if (nickBuf521.Length < 131)
        {
            return Array.Empty<string>();
        }

        var slots = new List<string>(4);
        const int slotStride = 130;
        const int maxSlots = 4;

        for (int i = 0; i < maxSlots; i++)
        {
            int offset = 1 + (i * slotStride);
            if (offset + slotStride > nickBuf521.Length)
            {
                break;
            }

            byte slotValid = nickBuf521[offset];
            ReadOnlySpan<byte> textBytes = nickBuf521.Slice(offset + 1, slotStride - 1);
            int nullIdx = textBytes.IndexOf((byte)0);
            if (nullIdx >= 0)
            {
                textBytes = textBytes[..nullIdx];
            }

            if (textBytes.IsEmpty)
            {
                continue;
            }

            string decoded = Encoding.ASCII.GetString(textBytes).Trim();
            if (slotValid != 0 && !string.IsNullOrWhiteSpace(decoded))
            {
                slots.Add(decoded);
            }
            else if (!string.IsNullOrWhiteSpace(decoded) && HasPrintableText(decoded))
            {
                slots.Add(decoded);
            }
        }

        return slots;
    }

    /// <summary>
    /// Parses space- or hyphen-delimited hex bytes safely into a raw byte array.
    /// </summary>
    public static bool TryParseHexPayload(string? hexPayload, out byte[] bytes)
    {
        bytes = Array.Empty<byte>();
        if (string.IsNullOrWhiteSpace(hexPayload))
        {
            return false;
        }

        string[] tokens = hexPayload.Split(
            [' ', '-', '\t', '\r', '\n'],
            StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (tokens.Length == 0)
        {
            return false;
        }

        byte[] parsed = new byte[tokens.Length];
        for (int i = 0; i < tokens.Length; i++)
        {
            if (!byte.TryParse(tokens[i], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out parsed[i]))
            {
                return false;
            }
        }

        bytes = parsed;
        return true;
    }

    private static bool VerifyDlt645Checksum(ReadOnlySpan<byte> frame)
    {
        byte sum = 0;
        for (int i = 0; i < frame.Length - 2; i++)
        {
            sum = unchecked((byte)(sum + frame[i]));
        }

        return sum == frame[^2];
    }

    private static bool IsAllZero(ReadOnlySpan<byte> span)
    {
        foreach (byte b in span)
        {
            if (b != 0)
            {
                return false;
            }
        }

        return true;
    }

    private static bool HasPrintableText(string value)
    {
        foreach (char c in value)
        {
            if (c < ' ' || c > '~')
            {
                return false;
            }
        }

        return true;
    }

    private static string FormatHexCompact(ReadOnlySpan<byte> bytes) =>
        BitConverter.ToString(bytes.ToArray()).Replace('-', ' ');
}
