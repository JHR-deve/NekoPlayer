using System.Buffers.Binary;
using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using WinUIMusicPlayer.Helper;

namespace NekoPlayer.Installer;

internal sealed record PayloadDescriptor(
    string ExecutablePath,
    long PayloadOffset,
    long PayloadLength,
    byte[] ExpectedSha256);

internal sealed record PayloadMetadata(
    string VersionTag,
    long TotalUncompressedBytes,
    int EntryCount);

/// <summary>
/// Reads the appended portable ZIP payload and 64-byte integrity footer from the single-file setup executable.
/// Layout: [Installer Stub EXE][NekoPlayer ZIP Payload][Trailer: 16B Magic + 8B Offset + 8B Length + 32B SHA256]
/// </summary>
internal static class PayloadArchive
{
    internal const string TrailerMagic = "NEKOPLAY_PKG_V01";
    internal const int TrailerSize = 64;

    public static bool HasEmbeddedPayload() => TryOpenDescriptor(out _);

    public static bool TryOpenDescriptor(out PayloadDescriptor? descriptor)
    {
        descriptor = null;
        string? exePath = Environment.ProcessPath;
        if (string.IsNullOrEmpty(exePath) || !File.Exists(exePath))
            return false;

        using var fs = new FileStream(exePath, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (fs.Length <= TrailerSize)
            return false;

        fs.Seek(-TrailerSize, SeekOrigin.End);
        Span<byte> trailer = stackalloc byte[TrailerSize];
        fs.ReadExactly(trailer);

        if (!trailer[..16].SequenceEqual(Encoding.ASCII.GetBytes(TrailerMagic)))
            return false;

        long offset = BinaryPrimitives.ReadInt64LittleEndian(trailer.Slice(16, 8));
        long length = BinaryPrimitives.ReadInt64LittleEndian(trailer.Slice(24, 8));
        if (offset <= 0 || length <= 0 || offset + length + TrailerSize != fs.Length)
            return false;

        byte[] sha256 = trailer.Slice(32, 32).ToArray();
        descriptor = new PayloadDescriptor(exePath, offset, length, sha256);
        return true;
    }

    public static PayloadDescriptor RequireDescriptor()
    {
        if (!TryOpenDescriptor(out PayloadDescriptor? descriptor) || descriptor is null)
            throw new InvalidDataException("安装程序缺少内嵌组件包，请重新下载完整安装包。");
        return descriptor;
    }

    public static Stream OpenPayloadStream(PayloadDescriptor descriptor)
    {
        var fs = new FileStream(descriptor.ExecutablePath, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, useAsync: true);
        return new BoundedReadStream(fs, descriptor.PayloadOffset, descriptor.PayloadLength);
    }

    public static PayloadMetadata ReadMetadata(PayloadDescriptor descriptor)
    {
        using var stream = OpenPayloadStream(descriptor);
        using var archive = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: false);
        long totalBytes = 0;
        string? currentSlot = null;

        foreach (var entry in archive.Entries)
        {
            totalBytes += entry.Length;
            if (string.Equals(entry.FullName, PortableUpdateLayout.Current, StringComparison.OrdinalIgnoreCase))
            {
                using var reader = new StreamReader(entry.Open(), Encoding.UTF8);
                currentSlot = reader.ReadToEnd().Trim();
            }
        }

        if (string.IsNullOrWhiteSpace(currentSlot) || !currentSlot.StartsWith('v'))
            throw new InvalidDataException("安装包中缺少有效的版本清单。");

        return new PayloadMetadata(currentSlot, totalBytes, archive.Entries.Count);
    }

    public static async Task VerifyIntegrityAsync(
        PayloadDescriptor descriptor,
        IProgress<double>? progress,
        CancellationToken cancellationToken)
    {
        using var stream = OpenPayloadStream(descriptor);
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        byte[] buffer = new byte[131072];
        long processed = 0;
        int read;
        while ((read = await stream.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
        {
            sha.AppendData(buffer.AsSpan(0, read));
            processed += read;
            if (descriptor.PayloadLength > 0)
                progress?.Report(Math.Clamp(processed * 100.0 / descriptor.PayloadLength, 0, 100));
        }

        byte[] actual = sha.GetHashAndReset();
        if (processed != descriptor.PayloadLength || !actual.AsSpan().SequenceEqual(descriptor.ExpectedSha256))
            throw new InvalidDataException("安装包完整性校验失败（文件可能已损坏或不完整）。");
    }

    /// <summary>Copies only the executable stub (bytes [0 .. PayloadOffset)) as a lightweight Uninstall.exe.</summary>
    public static async Task CopyStubToAsync(
        PayloadDescriptor descriptor,
        string destinationPath,
        CancellationToken cancellationToken)
    {
        string tempPath = destinationPath + ".tmp";
        try
        {
            await using (var src = new FileStream(descriptor.ExecutablePath, FileMode.Open, FileAccess.Read, FileShare.Read, 131072, useAsync: true))
            await using (var dst = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None, 131072, useAsync: true))
            {
                byte[] buffer = new byte[131072];
                long remaining = descriptor.PayloadOffset;
                while (remaining > 0)
                {
                    int toRead = (int)Math.Min(buffer.Length, remaining);
                    int read = await src.ReadAsync(buffer.AsMemory(0, toRead), cancellationToken).ConfigureAwait(false);
                    if (read <= 0)
                        throw new EndOfStreamException("无法读取安装程序引导体。");
                    await dst.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                    remaining -= read;
                }
                await dst.FlushAsync(cancellationToken).ConfigureAwait(false);
            }

            File.Move(tempPath, destinationPath, overwrite: true);
        }
        finally
        {
            if (File.Exists(tempPath))
            {
                try { File.Delete(tempPath); } catch { }
            }
        }
    }

    private sealed class BoundedReadStream : Stream
    {
        private readonly FileStream _inner;
        private readonly long _offset;
        private readonly long _length;
        private long _position;

        public BoundedReadStream(FileStream inner, long offset, long length)
        {
            _inner = inner;
            _offset = offset;
            _length = length;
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

        public override void Flush() { }

        public override int Read(byte[] buffer, int offset, int count)
        {
            long remaining = _length - _position;
            if (remaining <= 0 || count <= 0) return 0;
            int toRead = (int)Math.Min(count, remaining);
            _inner.Position = _offset + _position;
            int read = _inner.Read(buffer, offset, toRead);
            _position += read;
            return read;
        }

        public override int Read(Span<byte> buffer)
        {
            long remaining = _length - _position;
            if (remaining <= 0 || buffer.Length <= 0) return 0;
            int toRead = (int)Math.Min(buffer.Length, remaining);
            _inner.Position = _offset + _position;
            int read = _inner.Read(buffer[..toRead]);
            _position += read;
            return read;
        }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            long remaining = _length - _position;
            if (remaining <= 0 || buffer.Length <= 0) return 0;
            int toRead = (int)Math.Min(buffer.Length, remaining);
            _inner.Position = _offset + _position;
            int read = await _inner.ReadAsync(buffer[..toRead], cancellationToken).ConfigureAwait(false);
            _position += read;
            return read;
        }

        public override long Seek(long offset, SeekOrigin origin)
        {
            long target = origin switch
            {
                SeekOrigin.Begin => offset,
                SeekOrigin.Current => _position + offset,
                SeekOrigin.End => _length + offset,
                _ => throw new ArgumentOutOfRangeException(nameof(origin)),
            };
            if (target < 0)
                throw new IOException("Attempted to seek before beginning of payload stream.");
            _position = Math.Min(target, _length);
            _inner.Position = _offset + _position;
            return _position;
        }

        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing)
                _inner.Dispose();
            base.Dispose(disposing);
        }
    }
}
