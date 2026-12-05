using static DeepArc.Core.Localization.TextCatalog;
using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using DeepArc.Core.Text;
using DeepArc.Core.Zip;
using SharpCompress.Archives;
using SharpCompress.Common;
using SharpCompress.Readers;
using SharpCompress.Writers;
using SharpCompress.Writers.Zip;
using SharpSevenZip;

namespace DeepArc.Core.Archives;

public sealed record ExtractOptions
{
    public bool Overwrite { get; init; } = true;

    /// <summary>Also honour the entry's stored timestamps.</summary>
    public bool RestoreTimestamps { get; init; } = true;
}

public sealed record ExtractProgress(int Current, int Total, string EntryName);

public sealed record ExtractReport(int Written, int Skipped, int Failed, IReadOnlyList<string> Messages);

public sealed record CompressOptions
{
    public ArchiveKind Kind { get; init; } = ArchiveKind.Zip;
    public string? Password { get; init; }
    public int CompressionLevel { get; init; } = 5;
    public bool EncryptNames { get; init; }

    /// <summary>
    /// Worker count for ZIP creation. Null lets the writer use Environment.ProcessorCount.
    /// Set to 1 to force the old sequential path.
    /// </summary>
    public int? MaxParallelism { get; init; }
}

/// <summary>
/// Front door. Detects the container, picks a backend, and assembles an
/// <see cref="ArchiveInfo"/> whose entry names are already correctly decoded.
/// </summary>
public sealed class ArchiveService
{
    /// <summary>Tests the archive with 7z.dll without writing extracted files.</summary>
    public bool CheckIntegrity(string path, string? password = null)
    {
        if (!File.Exists(path)) throw new FileNotFoundException(T("FileMissing"), path);

        using var extractor = string.IsNullOrEmpty(password)
            ? new SharpSevenZipExtractor(path)
            : new SharpSevenZipExtractor(path, password);
        return extractor.Check();
    }

    public ArchiveInfo Open(string path, string? forcedCodec = null, string? password = null)
    {
        if (!File.Exists(path)) throw new FileNotFoundException(T("FileMissing"), path);

        ArchiveKind kind = DetectKind(path);
        var info = kind == ArchiveKind.Zip
            ? OpenZip(path, forcedCodec, password)
            : OpenGeneric(path, kind, forcedCodec, password);

        info.Password = password;
        return info;
    }

    // ---------------------------------------------------------------- ZIP

    private ArchiveInfo OpenZip(string path, string? forcedCodec, string? password)
    {
        var engine = new ZipEngine(path, password);
        try
        {
            var raw = engine.RawEntries;

            var names = raw
                .Select(r => new RawEntryName(r.RawName, r.IsUtf8Flagged, r.UnicodePath))
                .ToList();

            var encoding = NameEncodingResolver.Resolve(names, forcedCodec);

            var entries = new List<ArchiveEntryInfo>(raw.Count);
            foreach (var r in raw)
            {
                var rawName = names[r.Index];
                string decoded = NameEncodingResolver.Decode(rawName, encoding, out string source);

                entries.Add(new ArchiveEntryInfo
                {
                    Index = r.Index,
                    Name = decoded,
                    IsDirectory = r.IsDirectory,
                    Size = r.UncompressedSize,
                    CompressedSize = r.CompressedSize,
                    LastModified = r.LastModified,
                    IsEncrypted = r.IsEncrypted,
                    NameSource = source,
                    NameIsTrustworthy = rawName.FlaggedUtf8 || !string.IsNullOrEmpty(rawName.UnicodePathExtra) || encoding.Trusted,
                });
            }

            RiskHints.Annotate(entries);

            return new ArchiveInfo
            {
                Path = path,
                Kind = ArchiveKind.Zip,
                KindDisplay = "ZIP",
                Encoding = encoding,
                Entries = entries,
                Engine = engine,
                Note = encoding.IsAmbiguous
                    ? T("EncodingUncertain")
                    : null,
            };
        }
        catch
        {
            engine.Dispose();
            throw;
        }
    }

    // ------------------------------------------------- non-ZIP containers

    private ArchiveInfo OpenGeneric(string path, ArchiveKind kind, string? forcedCodec, string? password)
    {
        // 1) Prefer the MIT pure-managed reader.
        try
        {
            var options = new ReaderOptions();
            if (!string.IsNullOrEmpty(password)) options.Password = password;

            var managed = new ManagedEngine(path, options);
            var entries = BuildEntriesFromManaged(managed, out var allTrustworthy);
            RepairStreamEntryNames(entries, path, kind);

            return new ArchiveInfo
            {
                Path = path,
                Kind = kind,
                KindDisplay = FormatKind(kind),
                Encoding = new NameEncodingResult
                {
                    Codec = EncodingCandidates.Utf8.Name,
                    DisplayName = allTrustworthy ? T("EncodingNative") : T("EncodingSystem"),
                    Trusted = allTrustworthy,
                },
                Entries = entries,
                Engine = managed,
                Note = allTrustworthy
                    ? null
                    : T("EncodingSystemNote"),
            };
        }
        catch (Exception managedFailure)
        {
            // 2) Fall back to 7z.dll, which covers LZH, CAB, ISO, WIM and much more.
            try
            {
                var native = new NativeSevenZipEngine(path, password);
                var data = native.FileData;

                var entries = data
                    .OrderBy(d => d.Index)
                    .Select(d => new ArchiveEntryInfo
                    {
                        Index = d.Index,
                        Name = d.FileName ?? string.Empty,
                        IsDirectory = d.IsDirectory,
                        Size = (long)d.Size,
                        CompressedSize = 0,
                        LastModified = d.LastWriteTime,
                        IsEncrypted = d.Encrypted,
                        NameSource = T("EncodingSevenZip"),
                        NameIsTrustworthy = false,
                    })
                    .ToList();

                // The 7z.dll path needs the same stream-name repair as the managed one:
                // 7z.dll also reports "[no name]" for bare bzip2 / xz streams.
                RepairStreamEntryNames(entries, path, kind);
                RiskHints.Annotate(entries);

                return new ArchiveInfo
                {
                    Path = path,
                    Kind = kind,
                    KindDisplay = FormatKind(kind),
                    Encoding = NameEncodingResult.Forced(EncodingCandidates.SystemAnsiCodec()),
                    Entries = entries,
                    Engine = native,
                    Note = T("EncodingSevenZipNote"),
                };
            }
            catch (Exception nativeFailure)
            {
                throw new InvalidDataException(
                    T("ArchiveOpenError", managedFailure.Message, nativeFailure.Message));
            }
        }
    }

    private static List<ArchiveEntryInfo> BuildEntriesFromManaged(ManagedEngine engine, out bool allTrustworthy)
    {
        var entries = new List<ArchiveEntryInfo>();
        allTrustworthy = true;

        // For non-ZIP containers we never see the raw filename bytes, so we can only
        // trust the reader's decoding. A replacement character is the one visible
        // signal that it went wrong; everything else is reported as untrusted.
        int index = 0;
        foreach (var entry in engine.Entries)
        {
            string name = entry.Key ?? string.Empty;
            bool suspicious = name.Contains('\uFFFD');

            entries.Add(new ArchiveEntryInfo
            {
                Index = index++,
                Name = name,
                IsDirectory = entry.IsDirectory,
                Size = entry.Size,
                CompressedSize = entry.CompressedSize,
                LastModified = entry.LastModifiedTime,
                IsEncrypted = entry.IsEncrypted,
                NameSource = T("ReaderDecoded"),
                NameIsTrustworthy = !suspicious,
            });

            if (suspicious) allTrustworthy = false;
        }

        RiskHints.Annotate(entries);
        return entries;
    }

    /// <summary>
    /// Bare compression streams carry no filename and no uncompressed size.
    ///
    /// bzip2 and zstd store nothing at all, and SharpCompress surfaces that as an entry
    /// literally called "[no name]" with size 0 - so extracting "photos.tar.bz2" would
    /// write a file named "[no name]". Every other archiver derives the name from the
    /// container instead (7-Zip turns "photos.tar.bz2" into "photos.tar"), so we do the
    /// same, and mark the size as genuinely unknown rather than showing "0 B".
    /// </summary>
    private static void RepairStreamEntryNames(List<ArchiveEntryInfo> entries, string path, ArchiveKind kind)
    {
        if (kind is not (ArchiveKind.GZip or ArchiveKind.BZip2 or ArchiveKind.Xz or ArchiveKind.Zstd))
            return;

        if (entries.Count != 1) return;

        var entry = entries[0];
        string name = entry.Name.Trim();

        bool hasRealName = name.Length > 0 &&
                           name is not "[no name]" and not "/" and not ".";

        string derived = DeriveStreamEntryName(path);

        entries[0] = new ArchiveEntryInfo
        {
            Index = entry.Index,
            Name = hasRealName ? name : derived,
            IsDirectory = false,
            Size = entry.Size,
            CompressedSize = entry.CompressedSize,
            LastModified = entry.LastModified,
            IsEncrypted = entry.IsEncrypted,
            NameSource = hasRealName ? entry.NameSource : T("InferredFromName"),
            NameIsTrustworthy = hasRealName,
            RiskNote = entry.RiskNote,
            // Trust the size whenever the reader actually produced one (gzip's trailer and
            // xz's index both record it). A zero means "not recorded" for these stream
            // formats, so report it as unknown rather than as a confident "0 B".
            IsSizeKnown = entry.Size > 0,
        };
    }

    /// <summary>
    /// Names the single entry inside a bare compression stream, by removing exactly the
    /// outermost compression layer - the same convention 7-Zip uses.
    /// "photos.tar.bz2" -> "photos.tar" (not "photos"), "data.xz" -> "data",
    /// "archive.tgz" -> "archive.tar".
    /// </summary>
    public static string DeriveStreamEntryName(string archivePath)
    {
        string fileName = Path.GetFileName(archivePath);

        // Shorthand extensions that already imply a tar inside.
        foreach (var (suffix, replacement) in new[]
                 {
                     (".tgz", ".tar"), (".tbz2", ".tar"), (".tbz", ".tar"),
                     (".txz", ".tar"), (".tzst", ".tar"),
                 })
        {
            if (fileName.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
            {
                string stem = fileName[..^suffix.Length];
                return stem.Length > 0 ? stem + replacement : fileName + ".out";
            }
        }

        // Plain single-layer compression: strip one extension only, so a
        // "name.tar.gz" yields "name.tar" rather than "name".
        foreach (var suffix in new[] { ".bz2", ".gz", ".xz", ".zst", ".lzma", ".lz" })
        {
            if (fileName.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
            {
                string stem = fileName[..^suffix.Length];
                if (stem.Length > 0) return stem;
            }
        }

        return fileName + ".out";
    }

    // ------------------------------------------------------------ extract

    public ExtractReport Extract(
        ArchiveInfo info,
        string destination,
        ExtractOptions? options = null,
        IProgress<ExtractProgress>? progress = null,
        CancellationToken cancellationToken = default,
        Func<ArchiveEntryInfo, bool>? filter = null)
    {
        options ??= new ExtractOptions();
        Directory.CreateDirectory(destination);

        var messages = new List<string>();

        // Directory entries first. They carry no data, but they are the only record of a
        // folder that contains no files - skip them and an empty folder is silently lost.
        foreach (var directoryEntry in info.Entries.Where(e => e.IsDirectory))
        {
            if (filter is not null && !filter(directoryEntry)) continue;
            if (!ArchivePaths.TryNormalize(directoryEntry.Name, out string relative, out _)) continue;

            try
            {
                Directory.CreateDirectory(ArchivePaths.CombineSafe(destination, relative));
            }
            catch (Exception ex)
            {
                messages.Add(T("CreateDirectoryFailed", directoryEntry.Name, ex.Message));
            }
        }

        var files = info.Entries.Where(e => !e.IsDirectory).Where(e => filter?.Invoke(e) ?? true).ToList();
        int written = 0, skipped = 0, failed = 0;

        for (int i = 0; i < files.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var entry = files[i];
            progress?.Report(new ExtractProgress(i + 1, files.Count, entry.Name));

            if (!ArchivePaths.TryNormalize(entry.Name, out string relative, out string? warning))
            {
                skipped++;
                messages.Add(T("UnsafePath", entry.Name));
                continue;
            }

            if (warning is not null) messages.Add(warning);

            string target;
            try
            {
                target = ArchivePaths.CombineSafe(destination, relative);
            }
            catch (IOException ex)
            {
                skipped++;
                messages.Add(ex.Message);
                continue;
            }

            if (!options.Overwrite) target = ArchivePaths.MakeUnique(target);

            try
            {
                string? directory = Path.GetDirectoryName(target);
                if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);

                using (var source = info.OpenEntry(entry.Index))
                using (var sink = new FileStream(target, FileMode.Create, FileAccess.Write, FileShare.None))
                {
                    source.CopyTo(sink);
                }

                if (options.RestoreTimestamps && entry.LastModified is { } stamp)
                {
                    try { File.SetLastWriteTime(target, stamp); } catch { /* best effort */ }
                }

                written++;
            }
            catch (Exception ex)
            {
                failed++;
                messages.Add(T("ExtractEntryFailed", entry.Name, ex.Message));
            }
        }

        return new ExtractReport(written, skipped, failed, messages);
    }

    // ----------------------------------------------------------- compress

    public void Compress(IReadOnlyList<string> sources, string destination, CompressOptions? options = null)
    {
        options ??= new CompressOptions();
        var entries = CollectEntries(sources);

        if (!entries.Any(e => !e.IsDirectory))
            throw new InvalidOperationException(T("NoFilesToCompress"));

        switch (options.Kind)
        {
            case ArchiveKind.Zip:
                WriteZip(entries, destination, options);
                break;
            case ArchiveKind.SevenZip:
                WriteSevenZip(entries, destination, options);
                break;
            default:
                throw new NotSupportedException(T("UnsupportedCreate", FormatKind(options.Kind)));
        }
    }

    private static void WriteZip(
        IReadOnlyList<(string FullPath, string EntryPath, bool IsDirectory)> files,
        string destination, CompressOptions options)
    {
        // Encrypted ZIP is written through 7z.dll, which supports WinZip AES-256.
        // SharpCompress' zip writer has no password support in 1.0.
        if (!string.IsNullOrEmpty(options.Password))
        {
            WriteWithSevenZip(files, destination, options, OutArchiveFormat.Zip, options.Password);
            return;
        }

        // Entry names are written as UTF-8 with the language-encoding flag set, so
        // Chinese/Japanese names survive a round trip through our own reader and
        // are read correctly by 7-Zip / WinRAR / Bandizip. Entries are deflated in
        // parallel by ZipWriterEx.
        using var stream = new FileStream(destination, FileMode.Create, FileAccess.Write, FileShare.None);

        // The name CompressionLevel is ambiguous here: SharpSevenZip and
        // System.IO.Compression both define one, so qualify explicitly.
        //
        // The three .NET levels map onto zlib's level 1 / 6 / 9. Previously everything
        // from 1 to 5 collapsed onto Optimal, which made the "fast" setting identical to
        // the standard one - the UI offered a choice that did nothing.
        var level = options.CompressionLevel switch
        {
            <= 0 => System.IO.Compression.CompressionLevel.NoCompression,
            <= 2 => System.IO.Compression.CompressionLevel.Fastest,
            <= 6 => System.IO.Compression.CompressionLevel.Optimal,
            _ => System.IO.Compression.CompressionLevel.SmallestSize,
        };

        var sources = files
            .Select(f => f.IsDirectory
                ? ZipSource.FromDirectory(f.FullPath, f.EntryPath)
                : ZipSource.FromFile(f.FullPath, f.EntryPath))
            .ToList();

        ZipWriterEx.Write(stream, sources, level, options.MaxParallelism);
    }

    private static void WriteSevenZip(
        IReadOnlyList<(string FullPath, string EntryPath, bool IsDirectory)> files,
        string destination, CompressOptions options)
        => WriteWithSevenZip(files, destination, options, OutArchiveFormat.SevenZip, options.Password);

    /// <summary>
    /// Writes through 7z.dll using an explicit entry-name map.
    ///
    /// This matters: 7z.dll's <c>CompressFiles</c> derives names from the source paths
    /// and silently strips the common root, so a folder chosen as "资料" would lose that
    /// level. Supplying the names ourselves keeps ZIP and 7z behaviour identical and
    /// is what makes the round trip in the tests reproducible.
    /// </summary>
    private static void WriteWithSevenZip(
        IReadOnlyList<(string FullPath, string EntryPath, bool IsDirectory)> files,
        string destination,
        CompressOptions options,
        OutArchiveFormat format,
        string? password)
    {
        var compressor = new SharpSevenZipCompressor
        {
            ArchiveFormat = format,
            CompressionLevel = options.CompressionLevel switch
            {
                <= 1 => SharpSevenZip.CompressionLevel.None,
                <= 3 => SharpSevenZip.CompressionLevel.Fast,
                <= 6 => SharpSevenZip.CompressionLevel.Normal,
                <= 8 => SharpSevenZip.CompressionLevel.High,
                _ => SharpSevenZip.CompressionLevel.Ultra,
            },
            // 7z can also encrypt the file names themselves; ZIP cannot.
            EncryptHeaders = format == OutArchiveFormat.SevenZip
                             && options.EncryptNames
                             && !string.IsNullOrEmpty(password),
        };

        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (fullPath, entryPath, isDirectory) in files)
        {
            if (isDirectory) continue;   // 7z.dll records directories itself from the file paths
            map[entryPath.Replace('\\', '/')] = fullPath;
        }

        compressor.CompressFileDictionary(map, destination, password ?? string.Empty);
    }

    private static List<(string FullPath, string EntryPath, bool IsDirectory)> CollectEntries(IReadOnlyList<string> sources)
    {
        var result = new List<(string, string, bool)>();

        foreach (var source in sources)
        {
            if (File.Exists(source))
            {
                result.Add((source, Path.GetFileName(source), false));
                continue;
            }

            if (!Directory.Exists(source)) continue;

            string root = Path.GetFullPath(source).TrimEnd(Path.DirectorySeparatorChar);
            string rootName = Path.GetFileName(root);
            if (string.IsNullOrEmpty(rootName)) rootName = root.TrimEnd(':');   // e.g. "G:\"

            // The root itself, so the top-level folder is recorded explicitly.
            result.Add((root, rootName + "/", true));

            // Every subdirectory - including EMPTY ones, which otherwise vanish from the
            // archive entirely because no file path implies their existence.
            foreach (var directory in Directory.EnumerateDirectories(root, "*", SearchOption.AllDirectories))
            {
                string relative = Path.GetRelativePath(root, directory);
                result.Add((directory, Path.Combine(rootName, relative) + "/", true));
            }

            foreach (var file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
            {
                string relative = Path.GetRelativePath(root, file);
                result.Add((file, Path.Combine(rootName, relative), false));
            }
        }

        return result;
    }

    // ------------------------------------------------------------ detect

    public static ArchiveKind DetectKind(string path)
    {
        Span<byte> head = stackalloc byte[512];
        int read;

        using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
        {
            read = stream.Read(head);
            if (read >= 8 && head[0] == 0x37 && head[1] == 0x7A && head[2] == 0xBC && head[3] == 0xAF && head[4] == 0x27 && head[5] == 0x1C)
                return ArchiveKind.SevenZip;
            if (read >= 8 && head[0] == 0x52 && head[1] == 0x61 && head[2] == 0x72 && head[3] == 0x21 && head[4] == 0x1A && head[5] == 0x07)
                return ArchiveKind.Rar;
            if (read >= 4 && head[0] == 0x50 && head[1] == 0x4B && head[2] == 0x03 && head[3] == 0x04)
                return ArchiveKind.Zip;
            if (read >= 4 && head[0] == 0x50 && head[1] == 0x4B && head[2] == 0x05 && head[3] == 0x06)
                return ArchiveKind.Zip;
            if (read >= 3 && head[0] == 0x1F && head[1] == 0x8B)
                return ArchiveKind.GZip;
            if (read >= 3 && head[0] == 0x42 && head[1] == 0x5A && head[2] == 0x68)
                return ArchiveKind.BZip2;
            if (read >= 6 && head[0] == 0xFD && head[1] == 0x37 && head[2] == 0x7A && head[3] == 0x58 && head[4] == 0x5A && head[5] == 0x00)
                return ArchiveKind.Xz;
            if (read >= 4 && head[0] == 0x28 && head[1] == 0xB5 && head[2] == 0x2F && head[3] == 0xFD)
                return ArchiveKind.Zstd;
            if (read >= 4 && head[0] == 0x4D && head[1] == 0x53 && head[2] == 0x43 && head[3] == 0x46)
                return ArchiveKind.Cab;
            if (read >= 4 && head[0] == 0xED && head[1] == 0xAB && head[2] == 0xEE && head[3] == 0xDB)
                return ArchiveKind.Rpm;
            if (read >= 262 && head[257] == 0x75 && head[258] == 0x73 && head[259] == 0x74 && head[260] == 0x61 && head[261] == 0x72)
                return ArchiveKind.Tar;
            // LHA/LZH: "-lh5-" style method id at offset 2.
            if (read >= 5 && head[2] == (byte)'-' && head[3] == (byte)'l' && head[4] == (byte)'h')
                return ArchiveKind.Lzh;
        }

        if (read >= 7)
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            stream.Seek(0x8001, SeekOrigin.Begin);
            Span<byte> iso = stackalloc byte[5];
            if (stream.Read(iso) == 5 && iso[0] == 0x43 && iso[1] == 0x44 && iso[2] == 0x30 && iso[3] == 0x30 && iso[4] == 0x31)
                return ArchiveKind.Iso;
        }

        // Last resort: ask libarchive-style magic via extension.
        return Path.GetExtension(path).ToLowerInvariant() switch
        {
            ".zip" or ".zipx" => ArchiveKind.Zip,
            ".7z" => ArchiveKind.SevenZip,
            ".rar" => ArchiveKind.Rar,
            ".tar" => ArchiveKind.Tar,
            ".gz" or ".tgz" => ArchiveKind.GZip,
            ".bz2" => ArchiveKind.BZip2,
            ".xz" => ArchiveKind.Xz,
            ".zst" => ArchiveKind.Zstd,
            ".lzh" or ".lha" => ArchiveKind.Lzh,
            ".cab" => ArchiveKind.Cab,
            ".iso" => ArchiveKind.Iso,
            _ => ArchiveKind.Unknown,
        };
    }

    public static string FormatKind(ArchiveKind kind) => kind switch
    {
        ArchiveKind.Zip => "ZIP",
        ArchiveKind.SevenZip => "7-Zip",
        ArchiveKind.Rar => "RAR",
        ArchiveKind.Tar => "TAR",
        ArchiveKind.GZip => "GZip",
        ArchiveKind.BZip2 => "BZip2",
        ArchiveKind.Xz => "XZ",
        ArchiveKind.Zstd => "Zstandard",
        ArchiveKind.Lzh => "LZH/LHA",
        ArchiveKind.Cab => "CAB",
        ArchiveKind.Iso => "ISO",
        ArchiveKind.Rpm => "RPM",
        ArchiveKind.Deb => "DEB",
        _ => T("Unknown"),
    };
}
