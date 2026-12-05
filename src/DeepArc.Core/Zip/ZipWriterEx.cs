using static DeepArc.Core.Localization.TextCatalog;
using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;

namespace DeepArc.Core.Zip;

/// <summary>One entry to place into a ZIP: a file to read, or a directory to record.</summary>
public sealed record ZipSource(string EntryPath, string SourcePath, DateTime? Modified, bool IsDirectory = false)
{
    public static ZipSource FromFile(string sourcePath, string? entryPath = null)
        => new(entryPath ?? Path.GetFileName(sourcePath), sourcePath, File.GetLastWriteTime(sourcePath));

    /// <summary>
    /// A directory entry. Real ZIP archives carry these with a trailing slash, which is how
    /// every tool (including Explorer) knows a folder exists - and the only way an EMPTY
    /// folder survives a round trip. Without them a folder is merely implied by the paths of
    /// the files inside it, and an empty one disappears entirely.
    /// </summary>
    public static ZipSource FromDirectory(string directoryPath, string entryPath)
        => new(entryPath.TrimEnd('/', '\\') + "/", directoryPath, Directory.GetLastWriteTime(directoryPath), true);
}

/// <summary>
/// ZIP writer that guarantees spec-compliant UTF-8 entry names, and compresses entries
/// across multiple cores.
///
/// Why not use an existing writer: measured on this codebase, SharpCompress 1.0's
/// ZipWriter stored a Japanese filename WITHOUT setting general-purpose bit 11, so the
/// archive round-trips through our own reader only by luck of the heuristic and is
/// misread by other tools. Since "CJK names must survive" is the whole point of this
/// project, the writer is owned here as well.
///
/// Behaviour:
///   * names are always UTF-8, with bit 11 (the "language encoding flag") set whenever the
///     name contains a non-ASCII character - what the ZIP spec mandates and what 7-Zip,
///     WinRAR, Bandizip and our reader all honour
///   * ZIP entries are independent, so they are deflated in parallel and written back in
///     the original order
///   * CRC-32 uses a slice-by-8 table (Crc32Slicing) rather than a byte-at-a-time loop
///
/// Known limits:
///   * no ZIP64 - a single entry, or the whole archive, must stay below 4 GB; larger
///     inputs raise a clear error instead of producing a corrupt file
///   * one *entry* is still deflated by one thread; only distinct entries run in parallel,
///     so a single huge file gets no speed-up
/// </summary>
public static class ZipWriterEx
{
    private const uint LocalSignature = 0x04034B50;
    private const uint CentralSignature = 0x02014B50;
    private const uint EndSignature = 0x06054B50;
    private const uint MaxClassic = 0xFFFFFFFF;

    /// <summary>Entries larger than this are streamed out rather than buffered in memory.</summary>
    private const long BufferThreshold = 16L * 1024 * 1024;

    private const long MaxMemoryBudget = 256L * 1024 * 1024;
    private const long BytesPerWorker = 8L * 1024 * 1024;

    private sealed record CentralRecord(
        byte[] NameBytes, ushort Flags, ushort Method, uint Crc,
        long CompressedSize, long UncompressedSize, long LocalOffset, DateTime Modified,
        uint ExternalAttributes);

    /// <summary>
    /// Result of compressing one entry: the bytes plus what the ZIP headers need.
    /// <paramref name="Buffer"/> may be larger than <paramref name="Length"/> - it is the
    /// MemoryStream's backing array handed over without a copy, so only the first
    /// <paramref name="Length"/> bytes are meaningful.
    /// </summary>
    private sealed record CompressResult(byte[] Buffer, int Length, uint Crc, long Uncompressed, ushort Method);

    /// <summary>Metadata known before compression, paired with the compression work itself.</summary>
    private sealed record PendingEntry(
        byte[] NameBytes, ushort Flags, ushort Method, DateTime Modified,
        long UncompressedHint, bool IsDirectory, Task<CompressResult> Work);

    public static void Write(
        Stream output,
        IReadOnlyList<ZipSource> entries,
        CompressionLevel level = CompressionLevel.Optimal,
        int? maxParallelism = null)
    {
        if (!output.CanSeek)
            throw new ArgumentException(T("SeekOutput"), nameof(output));

        int parallelism = Math.Clamp(maxParallelism ?? Environment.ProcessorCount, 1, 32);
        long memoryBudget = Math.Min(MaxMemoryBudget, Math.Max(BytesPerWorker, parallelism * BytesPerWorker));

        var records = new List<CentralRecord>();
        var window = new Queue<PendingEntry>();
        long inFlightBytes = 0;

        Span<byte> patch = stackalloc byte[12];

        foreach (var source in entries)
        {
            string normalized = source.EntryPath.Replace('\\', '/');
            byte[] nameBytes = Encoding.UTF8.GetBytes(normalized);
            ushort flags = normalized.Any(c => c > 0x7F) ? (ushort)0x0800 : (ushort)0x0000;
            ushort method = level == CompressionLevel.NoCompression ? (ushort)0 : (ushort)8;
            DateTime modified = source.Modified ?? DateTime.Now;

            long length;
            try { length = source.IsDirectory ? 0 : new FileInfo(source.SourcePath).Length; }
            catch { length = 0; }

            // Directory entries carry no data; queue them as already-finished work so the
            // ordering guarantees of the window still apply to them.
            if (source.IsDirectory)
            {
                while (window.Count >= parallelism) DrainOne();

                window.Enqueue(new PendingEntry(
                    nameBytes, flags, 0, modified, 0, true,
                    Task.FromResult(new CompressResult([], 0, 0, 0, 0))));
                continue;
            }

            // Large entries, or single-core mode: keep memory flat by streaming the entry
            // straight into the archive. Only the buffered path can run in parallel.
            if (parallelism == 1 || length > BufferThreshold)
            {
                DrainAll();
                WriteStreamedEntry(output, source, nameBytes, flags, method, modified, level, records, patch);
                continue;
            }

            while (window.Count > 0 &&
                   (inFlightBytes + length > memoryBudget || window.Count >= parallelism))
            {
                DrainOne();
            }

            inFlightBytes += length;
            var captured = source;
            window.Enqueue(new PendingEntry(
                nameBytes, flags, method, modified, length, false,
                Task.Run(() => CompressEntry(captured.SourcePath, level))));
        }

        DrainAll();
        WriteCentralDirectory(output, records);

        void DrainOne()
        {
            if (window.Count == 0) return;
            var pending = window.Dequeue();
            inFlightBytes -= pending.UncompressedHint;

            var result = pending.Work.GetAwaiter().GetResult();

            long headerOffset = output.Position;
            var (dosDate, dosTime) = ToDosDateTime(pending.Modified);

            // A directory entry is a name ending in "/" with no payload. The DOS directory
            // attribute (0x10) in the low byte of the external attributes is what makes the
            // folder show up as a folder in Explorer and 7-Zip; the trailing slash alone is
            // enough for most readers, but both is the convention.
            if (pending.IsDirectory)
            {
                WriteLocalHeader(output, pending.Flags, 0, pending.NameBytes.Length,
                                 dosDate, dosTime, 0, 0, 0);
                output.Write(pending.NameBytes);

                records.Add(new CentralRecord(
                    pending.NameBytes, pending.Flags, 0, 0, 0, 0,
                    headerOffset, pending.Modified, ExternalAttributes: 0x10));
                return;
            }

            // Sizes are known before writing, so the local header is correct first time:
            // no placeholder and no second seek per entry.
            // result.Method is the method actually used, which can differ from the one
            // requested: an empty entry is stored even when deflate was asked for.
            WriteLocalHeader(output, pending.Flags, result.Method, pending.NameBytes.Length,
                             dosDate, dosTime, result.Crc, result.Length, result.Uncompressed);
            output.Write(pending.NameBytes);

            long dataOffset = output.Position;
            output.Write(result.Buffer, 0, result.Length);
            long compressedSize = output.Position - dataOffset;

            if (compressedSize > MaxClassic || result.Uncompressed > MaxClassic)
                throw new NotSupportedException(T("Zip64Entry"));

            records.Add(new CentralRecord(
                pending.NameBytes, pending.Flags, result.Method, result.Crc,
                compressedSize, result.Uncompressed, headerOffset, pending.Modified,
                ExternalAttributes: 0));
        }

        void DrainAll()
        {
            while (window.Count > 0) DrainOne();
        }
    }

    // -------------------------------------------------------------- compression

    /// <summary>Deflates one file entirely into memory. Safe to call from several threads.</summary>
    private static CompressResult CompressEntry(string sourcePath, CompressionLevel level)
    {
        using var input = new FileStream(sourcePath, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16);

        bool store = level == CompressionLevel.NoCompression;

        // An empty entry must be STORED, never deflated.
        //
        // .NET's DeflateStream emits nothing at all for zero input, but a valid empty
        // deflate stream is two bytes (03 00). Declaring method 8 with a zero-length
        // payload produces an archive that 7-Zip rejects with "Data Error" - and our own
        // reader never notices, because inflating zero bytes simply yields zero bytes.
        // CRC-32 of empty input is 0.
        if (input.Length == 0)
            return new CompressResult([], 0, 0, 0, 0);

        // Pre-size the output buffer. Without this, MemoryStream doubles its array roughly
        // nine times per entry; across thousands of entries that allocation churn was
        // dominating the parallel run and capping the speed-up at about 2x.
        // 1% headroom covers deflate's worst case (stored blocks add a few bytes per 64 KB).
        int capacity = (int)Math.Min(input.Length + (input.Length / 100) + 1024, int.MaxValue);
        var buffer = new MemoryStream(capacity);

        try
        {
            Stream sink = store ? buffer : new DeflateStream(buffer, level, leaveOpen: true);

            var crc = new Crc32Slicing();
            long uncompressed = 0;

            // One shared buffer per worker round rather than a fresh 64 KB array per entry.
            byte[] chunk = System.Buffers.ArrayPool<byte>.Shared.Rent(1 << 16);

            try
            {
                int read;
                while ((read = input.Read(chunk, 0, chunk.Length)) > 0)
                {
                    crc.Append(chunk.AsSpan(0, read));
                    sink.Write(chunk, 0, read);
                    uncompressed += read;
                }
            }
            finally
            {
                System.Buffers.ArrayPool<byte>.Shared.Return(chunk);
            }

            if (!store) sink.Dispose();   // flush the final deflate block

            int length = (int)buffer.Length;

            // Belt and braces: if deflate produced nothing, store it instead.
            if (length == 0)
                return new CompressResult([], 0, crc.Value, uncompressed, 0);

            // GetBuffer() hands back the backing array without copying; `length` bounds it.
            return new CompressResult(
                buffer.GetBuffer(), length, crc.Value, uncompressed, store ? (ushort)0 : (ushort)8);
        }
        finally
        {
            buffer.Dispose();
        }
    }

    /// <summary>Streams one entry directly into the archive (used for large files and single-core mode).</summary>
    private static void WriteStreamedEntry(
        Stream output, ZipSource source, byte[] nameBytes, ushort flags, ushort method,
        DateTime modified, CompressionLevel level, List<CentralRecord> records, Span<byte> patch)
    {
        var (dosDate, dosTime) = ToDosDateTime(modified);
        var crc = new Crc32Slicing();
        long uncompressed = 0;

        using var input = new FileStream(source.SourcePath, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16);

        // Empty entries are stored, never deflated - a zero-length deflate stream is
        // invalid and 7-Zip rejects the archive with "Data Error". The file length has to
        // be known before the local header is written, so the stream is opened first.
        bool store = method == 0 || input.Length == 0;
        ushort actualMethod = store ? (ushort)0 : (ushort)8;

        long headerOffset = output.Position;
        WriteLocalHeader(output, flags, actualMethod, nameBytes.Length, dosDate, dosTime, 0, 0, 0);
        output.Write(nameBytes);

        long dataOffset = output.Position;

        {
            Stream sink = store ? output : new DeflateStream(output, level, leaveOpen: true);
            var chunk = new byte[1 << 16];

            int read;
            while ((read = input.Read(chunk, 0, chunk.Length)) > 0)
            {
                crc.Append(chunk.AsSpan(0, read));
                sink.Write(chunk, 0, read);
                uncompressed += read;
            }

            if (!store) sink.Dispose();
        }

        long compressedSize = output.Position - dataOffset;
        if (compressedSize > MaxClassic || uncompressed > MaxClassic)
            throw new NotSupportedException(T("Zip64EntryPath", source.EntryPath));

        uint crcValue = crc.Value;
        long resume = output.Position;
        output.Position = headerOffset + 14;
        patch.Clear();
        BinaryPrimitives.WriteUInt32LittleEndian(patch[..4], crcValue);
        BinaryPrimitives.WriteUInt32LittleEndian(patch[4..8], (uint)compressedSize);
        BinaryPrimitives.WriteUInt32LittleEndian(patch[8..12], (uint)uncompressed);
        output.Write(patch);
        output.Position = resume;

        records.Add(new CentralRecord(
            nameBytes, flags, actualMethod, crcValue, compressedSize, uncompressed,
            headerOffset, modified, ExternalAttributes: 0));
    }

    // -------------------------------------------------------------- ZIP layout

    private static void WriteLocalHeader(
        Stream output, ushort flags, ushort method, int nameLength,
        ushort dosDate, ushort dosTime, uint crc, long compressedSize, long uncompressedSize)
    {
        Span<byte> header = stackalloc byte[30];
        BinaryPrimitives.WriteUInt32LittleEndian(header, LocalSignature);
        BinaryPrimitives.WriteUInt16LittleEndian(header[4..], 20);   // version needed
        BinaryPrimitives.WriteUInt16LittleEndian(header[6..], flags);
        BinaryPrimitives.WriteUInt16LittleEndian(header[8..], method);
        BinaryPrimitives.WriteUInt16LittleEndian(header[10..], dosTime);
        BinaryPrimitives.WriteUInt16LittleEndian(header[12..], dosDate);
        BinaryPrimitives.WriteUInt32LittleEndian(header[14..], crc);
        BinaryPrimitives.WriteUInt32LittleEndian(header[18..], (uint)compressedSize);
        BinaryPrimitives.WriteUInt32LittleEndian(header[22..], (uint)uncompressedSize);
        BinaryPrimitives.WriteUInt16LittleEndian(header[26..], (ushort)nameLength);
        BinaryPrimitives.WriteUInt16LittleEndian(header[28..], 0);   // extra length
        output.Write(header);
    }

    private static void WriteCentralDirectory(Stream output, List<CentralRecord> records)
    {
        long centralStart = output.Position;

        // Allocated once: a stackalloc inside the loop would grow the stack per entry and
        // can overflow on a very large archive (CA2014).
        Span<byte> header = stackalloc byte[46];

        foreach (var r in records)
        {
            var (dosDate, dosTime) = ToDosDateTime(r.Modified);

            header.Clear();
            BinaryPrimitives.WriteUInt32LittleEndian(header, CentralSignature);
            BinaryPrimitives.WriteUInt16LittleEndian(header[4..], 20);   // version made by
            BinaryPrimitives.WriteUInt16LittleEndian(header[6..], 20);   // version needed
            BinaryPrimitives.WriteUInt16LittleEndian(header[8..], r.Flags);
            BinaryPrimitives.WriteUInt16LittleEndian(header[10..], r.Method);
            BinaryPrimitives.WriteUInt16LittleEndian(header[12..], dosTime);
            BinaryPrimitives.WriteUInt16LittleEndian(header[14..], dosDate);
            BinaryPrimitives.WriteUInt32LittleEndian(header[16..], r.Crc);
            BinaryPrimitives.WriteUInt32LittleEndian(header[20..], (uint)r.CompressedSize);
            BinaryPrimitives.WriteUInt32LittleEndian(header[24..], (uint)r.UncompressedSize);
            BinaryPrimitives.WriteUInt16LittleEndian(header[28..], (ushort)r.NameBytes.Length);
            BinaryPrimitives.WriteUInt16LittleEndian(header[30..], 0);   // extra
            BinaryPrimitives.WriteUInt16LittleEndian(header[32..], 0);   // comment
            BinaryPrimitives.WriteUInt16LittleEndian(header[34..], 0);   // disk start
            BinaryPrimitives.WriteUInt16LittleEndian(header[36..], 0);   // internal attrs
            BinaryPrimitives.WriteUInt32LittleEndian(header[38..], r.ExternalAttributes);   // external attrs
            BinaryPrimitives.WriteUInt32LittleEndian(header[42..], (uint)r.LocalOffset);
            output.Write(header);
            output.Write(r.NameBytes);
        }

        long centralSize = output.Position - centralStart;

        if (records.Count > ushort.MaxValue || centralSize > MaxClassic || centralStart > MaxClassic)
            throw new NotSupportedException(T("Zip64Archive"));

        Span<byte> end = stackalloc byte[22];
        BinaryPrimitives.WriteUInt32LittleEndian(end, EndSignature);
        BinaryPrimitives.WriteUInt16LittleEndian(end[4..], 0);            // this disk
        BinaryPrimitives.WriteUInt16LittleEndian(end[6..], 0);            // disk with central dir
        BinaryPrimitives.WriteUInt16LittleEndian(end[8..], (ushort)records.Count);
        BinaryPrimitives.WriteUInt16LittleEndian(end[10..], (ushort)records.Count);
        BinaryPrimitives.WriteUInt32LittleEndian(end[12..], (uint)centralSize);
        BinaryPrimitives.WriteUInt32LittleEndian(end[16..], (uint)centralStart);
        BinaryPrimitives.WriteUInt16LittleEndian(end[20..], 0);           // comment length
        output.Write(end);
    }

    private static (ushort DosDate, ushort DosTime) ToDosDateTime(DateTime value)
    {
        if (value.Year < 1980) value = new DateTime(1980, 1, 1);
        if (value.Year > 2107) value = new DateTime(2107, 12, 31);

        ushort date = (ushort)(((value.Year - 1980) << 9) | (value.Month << 5) | value.Day);
        ushort time = (ushort)((value.Hour << 11) | (value.Minute << 5) | (value.Second / 2));
        return (date, time);
    }
}
