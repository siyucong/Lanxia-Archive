using static DeepArc.Core.Localization.TextCatalog;
using System.IO.Compression;

namespace DeepArc.Core.Zip;

/// <summary>
/// Opens one ZIP entry's payload directly, without going through an archive engine,
/// so that the entry name stays ours to decide.
///
/// Handled natively: stored (method 0) and deflate (method 8) - which is the
/// overwhelming majority of real-world archives. Anything else (encrypted entries,
/// Deflate64, LZMA, PPMd, bzip2, zstd, ...) is reported as unsupported here and the
/// caller falls back to 7z.dll.
/// </summary>
public static class ZipEntryStream
{
    public static bool CanReadNatively(ZipRawEntry entry) =>
        !entry.IsEncrypted && (entry.Method == 0 || entry.Method == 8);

    public static Stream Open(Stream baseStream, ZipRawEntry entry)
    {
        if (!baseStream.CanSeek)
            throw new ArgumentException(T("SeekInput"), nameof(baseStream));

        if (!CanReadNatively(entry))
            throw new NotSupportedException(T("ZipEntryUnsupported", entry.Index, entry.Method, entry.IsEncrypted));

        baseStream.Position = entry.LocalHeaderOffset;

        Span<byte> local = stackalloc byte[30];
        ReadExactly(baseStream, local);

        if (local[0] != 0x50 || local[1] != 0x4B || local[2] != 0x03 || local[3] != 0x04)
            throw new InvalidDataException(T("ZipLocalSignature", entry.Index));

        ushort nameLen = BitConverter.ToUInt16(local[26..]);
        ushort extraLen = BitConverter.ToUInt16(local[28..]);

        long dataStart = entry.LocalHeaderOffset + 30 + nameLen + extraLen;
        long dataLength = entry.CompressedSize;

        if (dataStart + dataLength > baseStream.Length)
            throw new InvalidDataException(T("ZipPastEnd", entry.Index));

        var raw = new SubStream(baseStream, dataStart, dataLength);

        return entry.Method switch
        {
            0 => raw,
            8 => new DeflateStream(raw, CompressionMode.Decompress, leaveOpen: false),
            _ => throw new NotSupportedException(T("ZipMethod", entry.Method)),
        };
    }

    private static void ReadExactly(Stream stream, Span<byte> buffer)
    {
        int read = 0;
        while (read < buffer.Length)
        {
            int n = stream.Read(buffer[read..]);
            if (n <= 0) throw new EndOfStreamException(T("ZipLocalTruncated"));
            read += n;
        }
    }
}

/// <summary>A seekable, read-only window onto a region of another stream.</summary>
internal sealed class SubStream : Stream
{
    private readonly Stream _base;
    private readonly long _start;
    private readonly long _length;
    private long _position;

    public SubStream(Stream baseStream, long start, long length)
    {
        _base = baseStream;
        _start = start;
        _length = length;
    }

    public override bool CanRead => true;
    public override bool CanSeek => true;
    public override bool CanWrite => false;
    public override long Length => _length;

    public override long Position
    {
        get => _position;
        set
        {
            if (value < 0 || value > _length) throw new ArgumentOutOfRangeException(nameof(value));
            _position = value;
        }
    }

    public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

    public override int Read(Span<byte> buffer)
    {
        long remaining = _length - _position;
        if (remaining <= 0) return 0;

        int toRead = (int)Math.Min(buffer.Length, remaining);
        if (toRead <= 0) return 0;

        _base.Position = _start + _position;
        int read = _base.Read(buffer[..toRead]);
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

        if (target < 0 || target > _length) throw new IOException(T("SeekOutside"));
        _position = target;
        return _position;
    }

    public override void Flush() { }
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}
