using System;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Threading;

namespace BlackLightProgrammer.Setup.Services;

public sealed class SfxOverlayInfo
{
    public SfxOverlayInfo(long payloadOffset, long payloadLength)
    {
        PayloadOffset = payloadOffset;
        PayloadLength = payloadLength;
    }

    public long PayloadOffset { get; }
    public long PayloadLength { get; }
}

public sealed class ExtractionProgress
{
    public ExtractionProgress(int currentFile, int totalFiles, string relativePath)
    {
        CurrentFile = currentFile;
        TotalFiles = totalFiles;
        RelativePath = relativePath;
    }

    public int CurrentFile { get; }
    public int TotalFiles { get; }
    public string RelativePath { get; }
}

/// <summary>
/// Manages PE-overlay self-extracting payloads with an 8-byte signature ("BLPSFX01")
/// and 24-byte trailer so the stub can double as Offline SFX Setup, Online Web-Setup, and Uninstall.exe.
/// </summary>
public static class SfxPayloadService
{
    public const string MagicSignature = "BLPSFX01";
    public const int TrailerSizeBytes = 24; // 8-byte ASCII magic + 8-byte offset + 8-byte length

    public static bool TryInspectOverlay(string exePath, out SfxOverlayInfo? overlayInfo)
    {
        overlayInfo = null;
        if (string.IsNullOrWhiteSpace(exePath) || !File.Exists(exePath))
        {
            return false;
        }

        var fileInfo = new FileInfo(exePath);
        if (fileInfo.Length < TrailerSizeBytes + 32)
        {
            return false;
        }

        using var fs = new FileStream(exePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        fs.Seek(-TrailerSizeBytes, SeekOrigin.End);

        using var br = new BinaryReader(fs, Encoding.ASCII, leaveOpen: true);
        var magicBytes = br.ReadBytes(8);
        if (magicBytes.Length != 8 || Encoding.ASCII.GetString(magicBytes) != MagicSignature)
        {
            return false;
        }

        var payloadOffset = br.ReadInt64();
        var payloadLength = br.ReadInt64();
        if (payloadOffset <= 0 ||
            payloadLength <= 22 ||
            payloadOffset + payloadLength + TrailerSizeBytes != fileInfo.Length)
        {
            return false;
        }

        fs.Seek(payloadOffset, SeekOrigin.Begin);
        var pk0 = fs.ReadByte();
        var pk1 = fs.ReadByte();
        if (pk0 != 0x50 || pk1 != 0x4B) // ZIP "PK" signature
        {
            return false;
        }

        overlayInfo = new SfxOverlayInfo(payloadOffset, payloadLength);
        return true;
    }

    public static void AppendOverlay(string stubExePath, string zipPath, string outputExePath)
    {
        if (string.IsNullOrWhiteSpace(stubExePath) || !File.Exists(stubExePath))
        {
            throw new FileNotFoundException("Setup stub executable not found.", stubExePath);
        }

        if (string.IsNullOrWhiteSpace(zipPath) || !File.Exists(zipPath))
        {
            throw new FileNotFoundException("Payload ZIP archive not found.", zipPath);
        }

        var outputDir = Path.GetDirectoryName(Path.GetFullPath(outputExePath));
        if (!string.IsNullOrEmpty(outputDir) && !Directory.Exists(outputDir))
        {
            Directory.CreateDirectory(outputDir);
        }

        var stubInfo = new FileInfo(stubExePath);
        var zipInfo = new FileInfo(zipPath);

        long effectiveStubLength = TryInspectOverlay(stubExePath, out var existingOverlay) && existingOverlay != null
            ? existingOverlay.PayloadOffset
            : stubInfo.Length;

        using var outFs = new FileStream(outputExePath, FileMode.Create, FileAccess.Write, FileShare.None, 81920);
        using (var stubFs = new FileStream(stubExePath, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            CopyExactBytes(stubFs, outFs, effectiveStubLength);
        }

        using (var zipFs = new FileStream(zipPath, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            zipFs.CopyTo(outFs, 81920);
        }

        using (var bw = new BinaryWriter(outFs, Encoding.ASCII, leaveOpen: true))
        {
            bw.Write(Encoding.ASCII.GetBytes(MagicSignature));
            bw.Write(effectiveStubLength);
            bw.Write(zipInfo.Length);
        }
    }

    public static void ExtractStubExecutable(string sourceExePath, string destinationStubPath)
    {
        var destDir = Path.GetDirectoryName(Path.GetFullPath(destinationStubPath));
        if (!string.IsNullOrEmpty(destDir) && !Directory.Exists(destDir))
        {
            Directory.CreateDirectory(destDir);
        }

        if (TryInspectOverlay(sourceExePath, out var overlay) && overlay != null)
        {
            using var srcFs = new FileStream(sourceExePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var dstFs = new FileStream(destinationStubPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920);
            CopyExactBytes(srcFs, dstFs, overlay.PayloadOffset);
            return;
        }

        File.Copy(sourceExePath, destinationStubPath, overwrite: true);
    }

    public static ZipArchive OpenEmbeddedZipArchive(string exePath, SfxOverlayInfo overlay)
    {
        if (overlay == null)
        {
            throw new ArgumentNullException(nameof(overlay));
        }

        var fs = new FileStream(exePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        try
        {
            var subStream = new BoundedSubStream(fs, overlay.PayloadOffset, overlay.PayloadLength, ownsParent: true);
            return new ZipArchive(subStream, ZipArchiveMode.Read, leaveOpen: false);
        }
        catch
        {
            fs.Dispose();
            throw;
        }
    }

    public static void ExtractZipArchiveSafely(
        ZipArchive archive,
        string targetDirectory,
        IProgress<ExtractionProgress>? progress,
        CancellationToken ct,
        Action<string>? onNewFileCreated = null)
    {
        if (archive == null)
        {
            throw new ArgumentNullException(nameof(archive));
        }

        var fullRoot = Path.GetFullPath(targetDirectory);
        if (!Directory.Exists(fullRoot))
        {
            Directory.CreateDirectory(fullRoot);
        }

        var fullRootPrefix = fullRoot.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                             + Path.DirectorySeparatorChar;

        var fileEntries = new System.Collections.Generic.List<ZipArchiveEntry>();
        foreach (var entry in archive.Entries)
        {
            if (!string.IsNullOrEmpty(entry.Name))
            {
                fileEntries.Add(entry);
            }
        }

        var total = fileEntries.Count;
        var current = 0;
        var ensuredDirs = new System.Collections.Generic.HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var entry in fileEntries)
        {
            ct.ThrowIfCancellationRequested();

            var normalizedRel = entry.FullName.Replace('/', Path.DirectorySeparatorChar);
            var destinationPath = Path.GetFullPath(Path.Combine(fullRoot, normalizedRel));
            if (!destinationPath.StartsWith(fullRootPrefix, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException($"ZIP entry '{entry.FullName}' escapes target directory.");
            }

            var parentDir = Path.GetDirectoryName(destinationPath);
            if (!string.IsNullOrEmpty(parentDir) && ensuredDirs.Add(parentDir!) && !Directory.Exists(parentDir))
            {
                Directory.CreateDirectory(parentDir);
            }

            var existedBefore = File.Exists(destinationPath);
            var bufferSize = (int)Math.Min(262144L, Math.Max(4096L, entry.Length));
            using (var entryStream = entry.Open())
            using (var destStream = new FileStream(destinationPath, FileMode.Create, FileAccess.Write, FileShare.None, bufferSize))
            {
                entryStream.CopyTo(destStream, bufferSize);
            }

            if (!existedBefore)
            {
                onNewFileCreated?.Invoke(destinationPath);
            }

            current++;
            if (current == 1 || current == total || current % 25 == 0)
            {
                progress?.Report(new ExtractionProgress(current, total, entry.FullName));
            }
        }
    }

    private static void CopyExactBytes(Stream source, Stream destination, long byteCount)
    {
        var buffer = new byte[81920];
        long remaining = byteCount;
        while (remaining > 0)
        {
            var toRead = (int)Math.Min(buffer.Length, remaining);
            var read = source.Read(buffer, 0, toRead);
            if (read <= 0)
            {
                throw new EndOfStreamException("Unexpected end of file while reading SFX stream.");
            }

            destination.Write(buffer, 0, read);
            remaining -= read;
        }
    }

    private sealed class BoundedSubStream : Stream
    {
        private readonly Stream _inner;
        private readonly long _offset;
        private readonly long _length;
        private readonly bool _ownsParent;
        private long _position;

        public BoundedSubStream(Stream inner, long offset, long length, bool ownsParent)
        {
            _inner = inner;
            _offset = offset;
            _length = length;
            _ownsParent = ownsParent;
            _inner.Seek(_offset, SeekOrigin.Begin);
        }

        public override bool CanRead => true;
        public override bool CanSeek => true;
        public override bool CanWrite => false;
        public override long Length => _length;

        public override long Position
        {
            get => _position;
            set => Seek(value, SeekOrigin.Begin);
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            var remaining = _length - _position;
            if (remaining <= 0)
            {
                return 0;
            }

            var toRead = (int)Math.Min(count, remaining);
            _inner.Position = _offset + _position;
            var read = _inner.Read(buffer, offset, toRead);
            _position += read;
            return read;
        }

        public override long Seek(long offset, SeekOrigin origin)
        {
            var target = origin switch
            {
                SeekOrigin.Begin => offset,
                SeekOrigin.Current => _position + offset,
                SeekOrigin.End => _length + offset,
                _ => throw new ArgumentOutOfRangeException(nameof(origin))
            };

            if (target < 0 || target > _length)
            {
                throw new ArgumentOutOfRangeException(nameof(offset));
            }

            _position = target;
            return _position;
        }

        public override void Flush() { }
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing && _ownsParent)
            {
                _inner.Dispose();
            }

            base.Dispose(disposing);
        }
    }
}
