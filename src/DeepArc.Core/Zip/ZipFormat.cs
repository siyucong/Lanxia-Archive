using static DeepArc.Core.Localization.TextCatalog;
using System.Buffers.Binary;

namespace DeepArc.Core.Zip;

/// <summary>CRC-32 (IEEE 802.3), needed to validate the Info-ZIP Unicode path extra field.</summary>
internal static class Crc32
{
    private static readonly uint[] Table = BuildTable();

    private static uint[] BuildTable()
    {
        var table = new uint[256];
        for (uint i = 0; i < 256; i++)
        {
            uint c = i;
            for (int k = 0; k < 8; k++)
                c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
            table[i] = c;
        }
        return table;
    }

    public static uint Compute(ReadOnlySpan<byte> data)
    {
        uint crc = 0xFFFFFFFFu;
        foreach (byte b in data)
            crc = Table[(crc ^ b) & 0xFF] ^ (crc >> 8);
        return crc ^ 0xFFFFFFFFu;
    }
}

/// <summary>One entry read from the ZIP central directory, with its name left as raw bytes.</summary>
public sealed record ZipRawEntry
{
    public int Index { get; init; }
    public ushort Flags { get; init; }
    public ushort Method { get; init; }
    public uint Crc32 { get; init; }
    public long CompressedSize { get; init; }
    public long UncompressedSize { get; init; }
    public long LocalHeaderOffset { get; init; }
    public byte[] RawName { get; init; } = [];
    public byte[]? ExtraField { get; init; }
    public bool IsDirectory { get; init; }
    public DateTime? LastModified { get; init; }

    /// <summary>General-purpose bit 0: the entry payload is encrypted.</summary>
    public bool IsEncrypted => (Flags & 0x0001) != 0;

    /// <summary>General-purpose bit 11 ("language encoding flag"): name and comment are UTF-8.</summary>
    public bool IsUtf8Flagged => (Flags & 0x0800) != 0;

    /// <summary>Info-ZIP Unicode path extra field, when present and CRC-valid.</summary>
    public string? UnicodePath => ZipExtraFields.GetUnicodePath(ExtraField, RawName);
}

internal static class ZipExtraFields
{
    /// <summary>
    /// Info-ZIP "Unicode Path Extra Field" (id 0x7075) carries a UTF-8 copy of the
    /// name plus a CRC-32 of the original raw name. The CRC lets us confirm the
    /// field really belongs to this entry instead of trusting it blindly.
    /// </summary>
    public static string? GetUnicodePath(byte[]? extra, byte[] rawName)
    {
        if (extra is null || extra.Length < 5) return null;

        int offset = 0;
        while (offset + 4 <= extra.Length)
        {
            ushort id = BinaryPrimitives.ReadUInt16LittleEndian(extra.AsSpan(offset));
            ushort size = BinaryPrimitives.ReadUInt16LittleEndian(extra.AsSpan(offset + 2));
            offset += 4;

            if (offset + size > extra.Length) break;

            if (id == 0x7075 && size >= 5)
            {
                byte version = extra[offset];
                uint nameCrc = BinaryPrimitives.ReadUInt32LittleEndian(extra.AsSpan(offset + 1));

                if (version == 1 && nameCrc == Crc32.Compute(rawName))
                {
                    var utf8 = extra.AsSpan(offset + 5, size - 5);
                    try { return new System.Text.UTF8Encoding(false, true).GetString(utf8); }
                    catch { return null; }
                }
            }

            offset += size;
        }

        return null;
    }

    /// <summary>ZIP64 extended information (id 0x0001): only the fields flagged 0xFFFFFFFF are present.</summary>
    public static (long Uncompressed, long Compressed, long Offset) ReadZip64(
        byte[]? extra, long uncompressed, long compressed, long offset)
    {
        if (extra is null) return (uncompressed, compressed, offset);

        int p = 0;
        while (p + 4 <= extra.Length)
        {
            ushort id = BinaryPrimitives.ReadUInt16LittleEndian(extra.AsSpan(p));
            ushort size = BinaryPrimitives.ReadUInt16LittleEndian(extra.AsSpan(p + 2));
            p += 4;

            if (p + size > extra.Length) break;

            if (id == 0x0001)
            {
                int q = p;
                if (uncompressed == 0xFFFFFFFF && q + 8 <= p + size) { uncompressed = (long)BinaryPrimitives.ReadUInt64LittleEndian(extra.AsSpan(q)); q += 8; }
                if (compressed == 0xFFFFFFFF && q + 8 <= p + size) { compressed = (long)BinaryPrimitives.ReadUInt64LittleEndian(extra.AsSpan(q)); q += 8; }
                if (offset == 0xFFFFFFFF && q + 8 <= p + size) { offset = (long)BinaryPrimitives.ReadUInt64LittleEndian(extra.AsSpan(q)); q += 8; }
                break;
            }

            p += size;
        }

        return (uncompressed, compressed, offset);
    }
}

/// <summary>
/// Minimal, dependency-free ZIP central-directory reader.
///
/// This exists for one reason: we must see the filename <em>bytes</em>, not a
/// string that some engine already decoded using the machine's ANSI code page.
/// Everything above this layer works on decoded text, so this is the only place
/// where the original bytes are still available.
/// </summary>
public static class ZipCentralDirectory
{
    private const uint CentralHeaderSignature = 0x02014B50;
    private const uint EndOfCentralDirectorySignature = 0x06054B50;
    private const uint Zip64LocatorSignature = 0x07064B50;

    public static bool LooksLikeZip(Stream stream)
    {
        if (!stream.CanSeek) return false;
        long pos = stream.Position;
        try
        {
            stream.Position = 0;
            Span<byte> sig = stackalloc byte[4];
            if (stream.Read(sig) != 4) return false;
            // "PK\003\004" local header or "PK\005\006" empty archive.
            return sig[0] == 0x50 && sig[1] == 0x4B &&
                   ((sig[2] == 0x03 && sig[3] == 0x04) || (sig[2] == 0x05 && sig[3] == 0x06));
        }
        finally { stream.Position = pos; }
    }

    public static IReadOnlyList<ZipRawEntry> Read(Stream stream)
    {
        if (!stream.CanSeek)
            throw new ArgumentException("ZIP central directory requires a seekable stream.", nameof(stream));

        long eocdOffset = FindEndOfCentralDirectory(stream);
        if (eocdOffset < 0)
            throw new InvalidDataException(T("MissingEocd"));

        Span<byte> eocd = stackalloc byte[22];
        stream.Position = eocdOffset;
        ReadExactly(stream, eocd);

        long entryCount = BinaryPrimitives.ReadUInt16LittleEndian(eocd[10..]);
        long centralSize = BinaryPrimitives.ReadUInt32LittleEndian(eocd[12..]);
        long centralOffset = BinaryPrimitives.ReadUInt32LittleEndian(eocd[16..]);

        // ZIP64: when the classic fields saturate, the real values live in the locator.
        if (centralOffset == 0xFFFFFFFF || entryCount == 0xFFFF || centralSize == 0xFFFFFFFF)
        {
            if (TryReadZip64End(stream, eocdOffset, out long z64Count, out long z64Size, out long z64Offset))
            {
                entryCount = z64Count;
                centralSize = z64Size;
                centralOffset = z64Offset;
            }
        }

        var entries = new List<ZipRawEntry>((int)Math.Min(entryCount, 4096));
        stream.Position = centralOffset;

        long consumed = 0;
        int index = 0;

        Span<byte> header = stackalloc byte[46];

        while (consumed + 46 <= centralSize && stream.Position + 46 <= stream.Length)
        {
            header.Clear();
            ReadExactly(stream, header);

            if (BinaryPrimitives.ReadUInt32LittleEndian(header) != CentralHeaderSignature)
                break;

            ushort flags = BinaryPrimitives.ReadUInt16LittleEndian(header[8..]);
            ushort method = BinaryPrimitives.ReadUInt16LittleEndian(header[10..]);
            ushort dosTime = BinaryPrimitives.ReadUInt16LittleEndian(header[12..]);
            ushort dosDate = BinaryPrimitives.ReadUInt16LittleEndian(header[14..]);
            uint crc = BinaryPrimitives.ReadUInt32LittleEndian(header[16..]);
            uint compressed = BinaryPrimitives.ReadUInt32LittleEndian(header[20..]);
            uint uncompressed = BinaryPrimitives.ReadUInt32LittleEndian(header[24..]);
            ushort nameLen = BinaryPrimitives.ReadUInt16LittleEndian(header[28..]);
            ushort extraLen = BinaryPrimitives.ReadUInt16LittleEndian(header[30..]);
            ushort commentLen = BinaryPrimitives.ReadUInt16LittleEndian(header[32..]);
            uint externalAttrs = BinaryPrimitives.ReadUInt32LittleEndian(header[38..]);
            uint localOffset = BinaryPrimitives.ReadUInt32LittleEndian(header[42..]);

            var rawName = new byte[nameLen];
            if (nameLen > 0) ReadExactly(stream, rawName);

            byte[]? extra = null;
            if (extraLen > 0)
            {
                extra = new byte[extraLen];
                ReadExactly(stream, extra);
            }

            if (commentLen > 0)
            {
                stream.Seek(commentLen, SeekOrigin.Current);
            }

            var (u64, c64, o64) = ZipExtraFields.ReadZip64(extra, uncompressed, compressed, localOffset);

            // Directory detection. The trailing slash is the near-universal convention;
            // the DOS directory bit (0x10 in the low external-attributes byte) is a
            // useful second signal but is set spuriously by some writers - 7z.dll sets
            // it on regular files when producing an encrypted ZIP - so it only counts
            // when the entry also has no content.
            bool nameSaysDirectory = rawName.Length > 0 && (rawName[^1] == (byte)'/' || rawName[^1] == (byte)'\\');
            bool attributesSayDirectory = (externalAttrs & 0x10) != 0 && uncompressed == 0;
            bool isDirectory = nameSaysDirectory || attributesSayDirectory;

            entries.Add(new ZipRawEntry
            {
                Index = index++,
                Flags = flags,
                Method = method,
                Crc32 = crc,
                CompressedSize = c64,
                UncompressedSize = u64,
                LocalHeaderOffset = o64,
                RawName = rawName,
                ExtraField = extra,
                IsDirectory = isDirectory,
                LastModified = DosDateTime(dosDate, dosTime),
            });

            consumed += 46 + nameLen + extraLen + commentLen;
        }

        return entries;
    }

    private static bool TryReadZip64End(Stream stream, long eocdOffset, out long count, out long size, out long offset)
    {
        count = size = offset = 0;
        long locatorOffset = eocdOffset - 20;
        if (locatorOffset < 0) return false;

        Span<byte> locator = stackalloc byte[20];
        stream.Position = locatorOffset;
        if (stream.Read(locator) != 20) return false;
        if (BinaryPrimitives.ReadUInt32LittleEndian(locator) != Zip64LocatorSignature) return false;

        long z64Offset = (long)BinaryPrimitives.ReadUInt64LittleEndian(locator[8..]);
        if (z64Offset < 0 || z64Offset + 56 > stream.Length) return false;

        Span<byte> z64 = stackalloc byte[56];
        stream.Position = z64Offset;
        if (stream.Read(z64) != 56) return false;

        count = (long)BinaryPrimitives.ReadUInt64LittleEndian(z64[32..]);
        size = (long)BinaryPrimitives.ReadUInt64LittleEndian(z64[40..]);
        offset = (long)BinaryPrimitives.ReadUInt64LittleEndian(z64[48..]);
        return true;
    }

    private static long FindEndOfCentralDirectory(Stream stream)
    {
        const int maxComment = 0xFFFF;
        const int eocdSize = 22;

        long fileLength = stream.Length;
        int searchLength = (int)Math.Min(fileLength, eocdSize + maxComment);
        if (searchLength < eocdSize) return -1;

        var buffer = new byte[searchLength];
        stream.Position = fileLength - searchLength;
        ReadExactly(stream, buffer);

        for (int i = searchLength - eocdSize; i >= 0; i--)
        {
            if (BinaryPrimitives.ReadUInt32LittleEndian(buffer.AsSpan(i)) == EndOfCentralDirectorySignature)
                return fileLength - searchLength + i;
        }

        return -1;
    }

    private static DateTime? DosDateTime(ushort date, ushort time)
    {
        if (date == 0) return null;
        try
        {
            return new DateTime(
                1980 + ((date >> 9) & 0x7F),
                (date >> 5) & 0x0F,
                date & 0x1F,
                (time >> 11) & 0x1F,
                (time >> 5) & 0x3F,
                (time & 0x1F) * 2,
                DateTimeKind.Local);
        }
        catch { return null; }
    }

    private static void ReadExactly(Stream stream, Span<byte> buffer)
    {
        int read = 0;
        while (read < buffer.Length)
        {
            int n = stream.Read(buffer[read..]);
            if (n <= 0) throw new EndOfStreamException(T("ZipTruncated"));
            read += n;
        }
    }

    private static void ReadExactly(Stream stream, byte[] buffer) => ReadExactly(stream, buffer.AsSpan());
}
