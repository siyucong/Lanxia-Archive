using static DeepArc.Core.Localization.TextCatalog;
using DeepArc.Core.Text;
using DeepArc.Core.Zip;
using SharpCompress.Archives;
using SharpCompress.Common;
using SharpCompress.Readers;
using SharpSevenZip;

namespace DeepArc.Core.Archives;

/// <summary>
/// ZIP backend. Listing and name decoding are entirely ours; the payload is read
/// natively for stored/deflate entries and handed to 7z.dll only for the exotic
/// cases (encrypted, Deflate64, LZMA, PPMd, bzip2, zstd).
/// </summary>
internal sealed class ZipEngine : IArchiveEngine
{
    private readonly string _path;
    private readonly string? _password;
    private readonly FileStream _stream;
    private SharpSevenZipExtractor? _fallback;

    public ZipEngine(string path, string? password = null)
    {
        _path = path;
        _password = password;
        _stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        RawEntries = ZipCentralDirectory.Read(_stream);
    }

    public IReadOnlyList<ZipRawEntry> RawEntries { get; }

    public Stream OpenEntry(int index)
    {
        var entry = RawEntries[index];

        if (ZipEntryStream.CanReadNatively(entry))
            return ZipEntryStream.Open(_stream, entry);

        // Encrypted or exotic compression method: hand this single entry to 7z.dll.
        // The password must be forwarded, otherwise encrypted entries fail.
        _fallback ??= string.IsNullOrEmpty(_password)
            ? new SharpSevenZipExtractor(_path)
            : new SharpSevenZipExtractor(_path, _password);

        if (_fallback.FilesCount != RawEntries.Count)
            throw new InvalidOperationException(
                T("InconsistentZip", RawEntries.Count, _fallback.FilesCount));

        var buffer = new MemoryStream();
        _fallback.ExtractFile(index, buffer);
        buffer.Position = 0;
        return buffer;
    }

    public void Dispose()
    {
        _fallback?.Dispose();
        _stream.Dispose();
    }
}

/// <summary>
/// SharpCompress backend (MIT, pure managed) for 7z, RAR, TAR, GZip, BZip2, XZ and Zstandard.
/// 7z stores entry names as UTF-16, so those names never suffer code-page damage.
/// </summary>
internal sealed class ManagedEngine : IArchiveEngine
{
    private readonly IArchive _archive;
    private readonly List<IEntry> _entries;

    public ManagedEngine(string path, ReaderOptions options)
    {
        _archive = ArchiveFactory.Open(path, options);
        _entries = _archive.Entries.Cast<IEntry>().ToList();
    }

    /// <summary>Entry metadata as reported by the managed reader, in archive order.</summary>
    public IReadOnlyList<IEntry> Entries => _entries;

    public Stream OpenEntry(int index)
    {
        if (_entries[index] is IArchiveEntry entry)
            return entry.OpenEntryStream();

        throw new NotSupportedException(T("NoEntryStream", index));
    }

    public void Dispose() => _archive.Dispose();
}

/// <summary>
/// 7z.dll backend (via SharpSevenZip, LGPL-3.0). This is the long tail:
/// LZH/LHA (very common in Japanese archives), CAB, ISO, WIM, NSIS, MSI, RPM and friends.
///
/// Caveat: 7z.dll decodes non-UTF-8 names using the machine's ANSI code page and
/// performs no detection, so names from this backend may be mojibake. The UI marks
/// them as untrusted and lets the user override.
/// </summary>
internal sealed class NativeSevenZipEngine : IArchiveEngine
{
    private readonly SharpSevenZipExtractor _extractor;

    public NativeSevenZipEngine(string path, string? password)
    {
        _extractor = string.IsNullOrEmpty(password)
            ? new SharpSevenZipExtractor(path)
            : new SharpSevenZipExtractor(path, password);
    }

    public int Count => (int)_extractor.FilesCount;

    public IReadOnlyList<ArchiveFileInfo> FileData => _extractor.ArchiveFileData;

    public Stream OpenEntry(int index)
    {
        var buffer = new MemoryStream();
        _extractor.ExtractFile(index, buffer);
        buffer.Position = 0;
        return buffer;
    }

    public void Dispose() => _extractor.Dispose();
}
