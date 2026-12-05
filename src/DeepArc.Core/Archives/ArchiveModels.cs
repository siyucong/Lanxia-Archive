using static DeepArc.Core.Localization.TextCatalog;
using DeepArc.Core.Text;

namespace DeepArc.Core.Archives;

public enum ArchiveKind
{
    Zip, SevenZip, Rar, Tar, GZip, BZip2, Xz, Zstd, Lzh, Cab, Iso, Rpm, Deb, Unknown,
}

/// <summary>One entry as presented to the UI, with its name already correctly decoded.</summary>
public sealed class ArchiveEntryInfo
{
    public int Index { get; init; }
    public string Name { get; set; } = string.Empty;
    public bool IsDirectory { get; init; }
    public long Size { get; init; }
    public long CompressedSize { get; init; }
    public DateTime? LastModified { get; init; }
    public bool IsEncrypted { get; init; }

    /// <summary>Where the decoded name came from ("UTF-8 标志位", "Big5", ...). Shown in the UI.</summary>
    public string NameSource { get; set; } = string.Empty;

    /// <summary>False when the name was guessed, so the UI can offer an override.</summary>
    public bool NameIsTrustworthy { get; set; } = true;

    /// <summary>Cheap static risk observation; never presented as a verdict.</summary>
    public string? RiskNote { get; set; }

    /// <summary>
    /// False for bare compression streams (bzip2, xz, zstd): the uncompressed size is
    /// simply not recorded anywhere, so we must not display a confident "0 B".
    /// </summary>
    public bool IsSizeKnown { get; init; } = true;

    public string DisplaySize => IsDirectory ? string.Empty : SizeText;

    /// <summary>Human-readable size, or "未知" when the container does not store it.</summary>
    public string SizeText => IsSizeKnown ? FormatSize(Size) : T("Unknown");

    public static string FormatSize(long bytes)
    {
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        double value = bytes;
        int unit = 0;
        while (value >= 1024 && unit < units.Length - 1) { value /= 1024; unit++; }
        return unit == 0 ? $"{bytes} B" : $"{value:0.##} {units[unit]}";
    }
}

/// <summary>Everything known about an opened archive.</summary>
public sealed class ArchiveInfo : IDisposable
{
    public string Path { get; init; } = string.Empty;
    public ArchiveKind Kind { get; init; }
    public string KindDisplay { get; init; } = string.Empty;
    public NameEncodingResult Encoding { get; init; } = new();
    public IReadOnlyList<ArchiveEntryInfo> Entries { get; init; } = [];
    public string? Note { get; init; }
    public string? Password { get; set; }

    internal IArchiveEngine? Engine { get; init; }

    public bool HasEncryptedEntries => Entries.Any(e => e.IsEncrypted);

    public long TotalUncompressedSize => Entries.Where(e => !e.IsDirectory).Sum(e => e.Size);

    /// <summary>True when at least one entry's size cannot be known before decompressing.</summary>
    public bool HasUnknownSizes => Entries.Any(e => !e.IsDirectory && !e.IsSizeKnown);

    /// <summary>Total size for display, or "未知" when the container does not record it.</summary>
    public string TotalSizeText => HasUnknownSizes
        ? T("Unknown")
        : ArchiveEntryInfo.FormatSize(TotalUncompressedSize);

    public Stream OpenEntry(int index)
    {
        if (Engine is null) throw new InvalidOperationException(T("ArchiveClosed"));
        return Engine.OpenEntry(index);
    }

    public void Dispose() => Engine?.Dispose();
}

/// <summary>Backend that can hand out a single entry's bytes.</summary>
internal interface IArchiveEngine : IDisposable
{
    Stream OpenEntry(int index);
}
