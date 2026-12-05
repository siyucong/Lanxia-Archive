using static DeepArc.Core.Localization.TextCatalog;
using System.Text;
using DeepArc.Core.Archives;
using DeepArc.Core.Text;

namespace DeepArc.Core.Preview;

public enum PreviewKind
{
    None,
    Image,
    Text,
    Hex,
    TooLarge,
    Error,
}

public sealed record PreviewResult
{
    public PreviewKind Kind { get; init; } = PreviewKind.None;

    /// <summary>What the file actually is, worked out from its bytes.</summary>
    public FileTypeInfo Type { get; init; } = FileTypeInfo.Unknown;

    public byte[]? ImageBytes { get; init; }
    public string? Text { get; init; }
    public string? EncodingName { get; init; }
    public string? Message { get; init; }
    public bool Truncated { get; init; }
    public long TotalBytes { get; init; }

    public static PreviewResult Error(string message) => new() { Kind = PreviewKind.Error, Message = message };

    public static PreviewResult None(string message, FileTypeInfo? type = null)
        => new() { Kind = PreviewKind.None, Message = message, Type = type ?? FileTypeInfo.Unknown };
}

/// <summary>
/// Produces a preview straight from an entry stream, without extracting the whole archive.
///
/// What to show is decided by the file's BYTES, not its name: the leading bytes are read
/// once and handed to <see cref="FileTypeDetector"/>. A JPEG someone renamed to .dat still
/// previews as an image, and a binary says what it is before showing any hex - staring at a
/// hex dump with no explanation is not a preview.
/// </summary>
public static class PreviewService
{
    /// <summary>One head read serves both type detection and the preview itself.</summary>
    private const int HeadBytes = FileTypeDetector.RecommendedHeadBytes;

    private const int MaxImageBytes = 32 * 1024 * 1024;
    private const int HexBytes = 2048;

    private static readonly HashSet<string> ImageExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".png", ".jpg", ".jpeg", ".gif", ".bmp", ".webp", ".tif", ".tiff", ".ico", ".avif", ".heic", ".heif",
    };

    private static readonly HashSet<string> TextExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".txt", ".md", ".markdown", ".log", ".csv", ".tsv", ".json", ".xml", ".yml", ".yaml",
        ".ini", ".cfg", ".conf", ".toml", ".html", ".htm", ".css", ".js", ".ts", ".py", ".cs",
        ".c", ".h", ".cpp", ".hpp", ".java", ".go", ".rs", ".rb", ".php", ".sh", ".bat", ".cmd",
        ".ps1", ".sql", ".srt", ".ass", ".vtt", ".nfo", ".cue", ".m3u", ".pls", ".tex", ".diff", ".patch",
    };

    public static PreviewResult Create(string entryName, Stream content, long declaredSize)
    {
        byte[] head;
        try
        {
            head = ReadUpTo(content, HeadBytes);
        }
        catch (Exception ex)
        {
            return PreviewResult.Error(ex.Message);
        }

        FileTypeInfo type;
        try
        {
            type = FileTypeDetector.Detect(head, entryName);
        }
        catch
        {
            type = FileTypeInfo.Unknown;
        }

        try
        {
            string extension = Path.GetExtension(entryName);

            // Trust the bytes first, the extension second - a renamed image still previews.
            if (type.Category == FileCategory.Image || ImageExtensions.Contains(extension))
                return CreateImage(content, head, declaredSize, type);

            if (type.Category == FileCategory.Text || TextExtensions.Contains(extension))
                return CreateText(head, declaredSize, type);

            return CreateHex(head, declaredSize, type);
        }
        catch (Exception ex)
        {
            return PreviewResult.Error(ex.Message) with { Type = type };
        }
    }

    /// <summary>Cheap type-only check, used to decide whether a thumbnail is worth loading.</summary>
    public static FileTypeInfo DetectType(string entryName, byte[] head) => DetectType(entryName, head.AsSpan());

    public static FileTypeInfo DetectType(string entryName, ReadOnlySpan<byte> head)
    {
        try { return FileTypeDetector.Detect(head, entryName); }
        catch { return FileTypeInfo.Unknown; }
    }

    private static PreviewResult CreateImage(Stream content, byte[] head, long declaredSize, FileTypeInfo type)
    {
        if (declaredSize > MaxImageBytes)
            return new PreviewResult
            {
                Kind = PreviewKind.TooLarge,
                Type = type,
                TotalBytes = declaredSize,
                Message = T("LargeImage", ArchiveEntryInfo.FormatSize(declaredSize)),
            };

        // The head has already been consumed, so stitch it back together with the rest.
        using var buffer = new MemoryStream(head.Length + 4096);
        buffer.Write(head);
        content.CopyTo(buffer);

        return new PreviewResult
        {
            Kind = PreviewKind.Image,
            Type = type,
            ImageBytes = buffer.ToArray(),
            TotalBytes = declaredSize,
        };
    }

    private static PreviewResult CreateText(byte[] head, long declaredSize, FileTypeInfo type)
    {
        bool truncated = declaredSize > head.Length;

        // UTF-16 needs its byte-order mark to be recognised at all.
        if (head.Length >= 2 && head[0] == 0xFF && head[1] == 0xFE)
        {
            return new PreviewResult
            {
                Kind = PreviewKind.Text,
                Type = type,
                Text = Encoding.Unicode.GetString(head, 2, head.Length - 2),
                EncodingName = "UTF-16 LE",
                Truncated = truncated,
                TotalBytes = declaredSize,
            };
        }

        if (head.Length >= 2 && head[0] == 0xFE && head[1] == 0xFF)
        {
            return new PreviewResult
            {
                Kind = PreviewKind.Text,
                Type = type,
                Text = Encoding.BigEndianUnicode.GetString(head, 2, head.Length - 2),
                EncodingName = "UTF-16 BE",
                Truncated = truncated,
                TotalBytes = declaredSize,
            };
        }

        var sniff = TextEncodingSniffer.Sniff(head);

        return new PreviewResult
        {
            Kind = PreviewKind.Text,
            Type = type,
            Text = sniff.Text,
            EncodingName = sniff.Confident ? sniff.DisplayName : T("EncodingDetected", sniff.DisplayName),
            Truncated = truncated,
            TotalBytes = declaredSize,
        };
    }

    private static PreviewResult CreateHex(byte[] head, long declaredSize, FileTypeInfo type)
    {
        int shown = Math.Min(head.Length, HexBytes);

        var builder = new StringBuilder(shown * 4 + 512);

        // Lead with the identification: the hex below is evidence, not the message.
        builder.AppendLine(T("DetectType", type.Display));
        if (!string.IsNullOrEmpty(type.MimeType) && type.MimeType != "application/octet-stream")
            builder.AppendLine($"MIME: {type.MimeType}");
        builder.AppendLine(T("DetectSize", ArchiveEntryInfo.FormatSize(declaredSize)) +
                           (declaredSize > shown ? T("DetectFirstBytes", shown) : string.Empty));
        builder.AppendLine();
        builder.AppendLine(T("HexHeader"));
        builder.AppendLine();

        for (int offset = 0; offset < shown; offset += 16)
        {
            builder.Append(offset.ToString("X8")).Append("  ");

            for (int i = 0; i < 16; i++)
            {
                if (i == 8) builder.Append(' ');
                builder.Append(offset + i < shown ? head[offset + i].ToString("X2") : "  ");
                builder.Append(' ');
            }

            builder.Append(' ');

            for (int i = 0; i < 16 && offset + i < shown; i++)
            {
                byte b = head[offset + i];
                builder.Append(b >= 0x20 && b < 0x7F ? (char)b : '.');
            }

            builder.AppendLine();
        }

        return new PreviewResult
        {
            Kind = PreviewKind.Hex,
            Type = type,
            Text = builder.ToString(),
            Truncated = declaredSize > shown,
            TotalBytes = declaredSize,
        };
    }

    private static byte[] ReadUpTo(Stream stream, int maxBytes)
    {
        var buffer = new byte[maxBytes];
        int total = 0;

        while (total < maxBytes)
        {
            int read = stream.Read(buffer, total, maxBytes - total);
            if (read <= 0) break;
            total += read;
        }

        if (total == buffer.Length) return buffer;
        var result = new byte[total];
        Array.Copy(buffer, result, total);
        return result;
    }
}
