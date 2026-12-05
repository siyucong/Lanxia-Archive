using static DeepArc.Core.Localization.TextCatalog;
using System.Buffers.Binary;
using System.Text;

namespace DeepArc.Core.Preview;

public enum FileCategory
{
    Unknown,
    Image,
    Video,
    Audio,
    Document,
    Archive,
    Executable,
    Font,
    Database,
    Disk,
    Code,
    Text,
    Certificate,
}

/// <summary>What a file actually is, worked out from its leading bytes rather than its name.</summary>
public sealed record FileTypeInfo(
    string FriendlyName,
    string Extension,
    string MimeType,
    FileCategory Category,
    int? ImageWidth = null,
    int? ImageHeight = null,
    string? Detail = null)
{
    /// <summary>e.g. "PNG 图片 · 1920 × 1080"</summary>
    public string Display
    {
        get
        {
            string text = FriendlyName;
            if (ImageWidth is { } w && ImageHeight is { } h) text += $" · {w} × {h}";
            if (!string.IsNullOrEmpty(Detail)) text += $" · {Detail}";
            return text;
        }
    }

    public static FileTypeInfo Unknown => new(T("UnknownType"), "", "application/octet-stream", FileCategory.Unknown);
}

/// <summary>
/// Identifies a file from its magic bytes.
///
/// Extensions lie: an image can be renamed to .dat, a JPEG can be called .png, and a
/// payload can be given a double extension on purpose. Staring at a hex dump and being
/// told nothing is a bad experience, so anything we can name, we name - and if the bytes
/// say "image" we show the image even when the extension claims otherwise.
/// </summary>
public static class FileTypeDetector
{
    /// <summary>How many leading bytes the caller should supply for a confident answer.</summary>
    public const int RecommendedHeadBytes = 64 * 1024;

    public static FileTypeInfo Detect(ReadOnlySpan<byte> head, string? fileName = null)
    {
        if (head.Length < 2) return FileTypeInfo.Unknown;

        // ---------------------------------------------------------------- images
        if (StartsWith(head, [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]))
        {
            // IHDR width/height are big-endian at offset 16
            if (head.Length >= 24)
                return new FileTypeInfo(T("TypePng"), ".png", "image/png", FileCategory.Image,
                    BinaryPrimitives.ReadInt32BigEndian(head[16..]), BinaryPrimitives.ReadInt32BigEndian(head[20..]));
            return new FileTypeInfo(T("TypePng"), ".png", "image/png", FileCategory.Image);
        }

        if (StartsWith(head, [0xFF, 0xD8, 0xFF]))
        {
            var (w, h) = ReadJpegSize(head);
            return new FileTypeInfo(T("TypeJpeg"), ".jpg", "image/jpeg", FileCategory.Image, w, h);
        }

        if (StartsWith(head, "GIF87a"u8) || StartsWith(head, "GIF89a"u8))
        {
            if (head.Length >= 10)
                return new FileTypeInfo(T("TypeGif"), ".gif", "image/gif", FileCategory.Image,
                    BinaryPrimitives.ReadUInt16LittleEndian(head[6..]), BinaryPrimitives.ReadUInt16LittleEndian(head[8..]));
            return new FileTypeInfo(T("TypeGif"), ".gif", "image/gif", FileCategory.Image);
        }

        if (StartsWith(head, [0x42, 0x4D]) && head.Length >= 26)
        {
            return new FileTypeInfo(T("TypeBmp"), ".bmp", "image/bmp", FileCategory.Image,
                BinaryPrimitives.ReadInt32LittleEndian(head[18..]), BinaryPrimitives.ReadInt32LittleEndian(head[22..]));
        }

        if (StartsWith(head, "RIFF"u8) && head.Length >= 12)
        {
            var fourcc = head[8..12];
            if (Ascii(fourcc) == "WEBP")
            {
                var (w, h) = ReadWebpSize(head);
                return new FileTypeInfo(T("TypeWebp"), ".webp", "image/webp", FileCategory.Image, w, h);
            }
            if (Ascii(fourcc) == "WAVE") return new FileTypeInfo(T("TypeWav"), ".wav", "audio/wav", FileCategory.Audio);
            if (Ascii(fourcc) == "AVI ") return new FileTypeInfo(T("TypeAvi"), ".avi", "video/x-msvideo", FileCategory.Video);
        }

        if (StartsWith(head, [0x49, 0x49, 0x2A, 0x00]) || StartsWith(head, [0x4D, 0x4D, 0x00, 0x2A]))
            return new FileTypeInfo(T("TypeTiff"), ".tif", "image/tiff", FileCategory.Image);

        if (StartsWith(head, [0x00, 0x00, 0x01, 0x00]))
            return new FileTypeInfo(T("TypeIco"), ".ico", "image/x-icon", FileCategory.Image);

        if (StartsWith(head, "8BPS"u8))
            return new FileTypeInfo(T("TypePsd"), ".psd", "image/vnd.adobe.photoshop", FileCategory.Image);

        if (StartsWith(head, [0x00, 0x00, 0x01, 0xBA]) || StartsWith(head, [0x00, 0x00, 0x01, 0xB3]))
            return new FileTypeInfo(T("TypeMpeg"), ".mpg", "video/mpeg", FileCategory.Video);

        // ---------------------------------------------------------------- video / audio
        if (head.Length >= 12 && Ascii(head[4..8]) == "ftyp")
        {
            string brand = Ascii(head[8..12]).Trim();
            return brand switch
            {
                "qt" => new FileTypeInfo(T("TypeMov"), ".mov", "video/quicktime", FileCategory.Video),
                "avif" or "avis" => new FileTypeInfo(T("TypeAvif"), ".avif", "image/avif", FileCategory.Image),
                "heic" or "heix" or "mif1" => new FileTypeInfo(T("TypeHeic"), ".heic", "image/heic", FileCategory.Image),
                "M4A" => new FileTypeInfo(T("TypeM4a"), ".m4a", "audio/mp4", FileCategory.Audio),
                _ => new FileTypeInfo(T("TypeMp4"), ".mp4", "video/mp4", FileCategory.Video, Detail: brand),
            };
        }

        if (StartsWith(head, [0x1A, 0x45, 0xDF, 0xA3]))
            return new FileTypeInfo(T("TypeMkv"), ".mkv", "video/x-matroska", FileCategory.Video);

        if (StartsWith(head, "ID3"u8) || (head[0] == 0xFF && (head[1] & 0xE0) == 0xE0))
            return new FileTypeInfo(T("TypeMp3"), ".mp3", "audio/mpeg", FileCategory.Audio);

        if (StartsWith(head, "fLaC"u8))
            return new FileTypeInfo(T("TypeFlac"), ".flac", "audio/flac", FileCategory.Audio);

        if (StartsWith(head, "OggS"u8))
            return new FileTypeInfo(T("TypeOgg"), ".ogg", "audio/ogg", FileCategory.Audio);

        // ---------------------------------------------------------------- documents
        if (StartsWith(head, "%PDF"u8))
        {
            string version = head.Length >= 8 ? Ascii(head[5..8]) : "";
            return new FileTypeInfo(T("TypePdf"), ".pdf", "application/pdf", FileCategory.Document, Detail: version);
        }

        if (StartsWith(head, [0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1]))
        {
            string ext = NormalizedExtension(fileName);
            return ext switch
            {
                ".doc" => new FileTypeInfo(T("TypeDoc"), ".doc", "application/msword", FileCategory.Document),
                ".xls" => new FileTypeInfo(T("TypeXls"), ".xls", "application/vnd.ms-excel", FileCategory.Document),
                ".ppt" => new FileTypeInfo(T("TypePpt"), ".ppt", "application/vnd.ms-powerpoint", FileCategory.Document),
                ".msi" => new FileTypeInfo(T("TypeMsi"), ".msi", "application/x-msi", FileCategory.Executable),
                _ => new FileTypeInfo(T("TypeOle"), ".doc", "application/x-ole-storage", FileCategory.Document),
            };
        }

        if (StartsWith(head, "{\\rtf"u8))
            return new FileTypeInfo(T("TypeRtf"), ".rtf", "application/rtf", FileCategory.Document);

        // ---------------------------------------------------------------- archives
        if (StartsWith(head, [0x50, 0x4B, 0x03, 0x04]) ||
            StartsWith(head, [0x50, 0x4B, 0x05, 0x06]) ||
            StartsWith(head, [0x50, 0x4B, 0x07, 0x08]))
        {
            // OOXML files are ZIPs; the internal folder name tells them apart.
            if (Contains(head, "word/"u8)) return new FileTypeInfo(T("TypeDocx"), ".docx", "application/vnd.openxmlformats-officedocument.wordprocessingml.document", FileCategory.Document);
            if (Contains(head, "xl/"u8)) return new FileTypeInfo(T("TypeXlsx"), ".xlsx", "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", FileCategory.Document);
            if (Contains(head, "ppt/"u8)) return new FileTypeInfo(T("TypePptx"), ".pptx", "application/vnd.openxmlformats-officedocument.presentationml.presentation", FileCategory.Document);
            if (Contains(head, "META-INF/"u8)) return new FileTypeInfo(T("TypeJar"), ".jar", "application/java-archive", FileCategory.Archive);

            string ext = NormalizedExtension(fileName);
            return ext switch
            {
                ".docx" => new FileTypeInfo(T("TypeDocx"), ".docx", "application/vnd.openxmlformats-officedocument.wordprocessingml.document", FileCategory.Document),
                ".xlsx" => new FileTypeInfo(T("TypeXlsx"), ".xlsx", "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", FileCategory.Document),
                ".pptx" => new FileTypeInfo(T("TypePptx"), ".pptx", "application/vnd.openxmlformats-officedocument.presentationml.presentation", FileCategory.Document),
                ".epub" => new FileTypeInfo(T("TypeEpub"), ".epub", "application/epub+zip", FileCategory.Document),
                _ => new FileTypeInfo(T("TypeZip"), ".zip", "application/zip", FileCategory.Archive),
            };
        }

        if (StartsWith(head, [0x37, 0x7A, 0xBC, 0xAF, 0x27, 0x1C]))
            return new FileTypeInfo(T("Type7z"), ".7z", "application/x-7z-compressed", FileCategory.Archive);
        if (StartsWith(head, [0x52, 0x61, 0x72, 0x21, 0x1A, 0x07]))
            return new FileTypeInfo(T("TypeRar"), ".rar", "application/vnd.rar", FileCategory.Archive);
        if (StartsWith(head, [0x1F, 0x8B]))
            return new FileTypeInfo(T("TypeGzip"), ".gz", "application/gzip", FileCategory.Archive);
        if (StartsWith(head, [0x42, 0x5A, 0x68]))
            return new FileTypeInfo(T("TypeBzip"), ".bz2", "application/x-bzip2", FileCategory.Archive);
        if (StartsWith(head, [0xFD, 0x37, 0x7A, 0x58, 0x5A, 0x00]))
            return new FileTypeInfo(T("TypeXz"), ".xz", "application/x-xz", FileCategory.Archive);
        if (StartsWith(head, [0x28, 0xB5, 0x2F, 0xFD]))
            return new FileTypeInfo(T("TypeZstd"), ".zst", "application/zstd", FileCategory.Archive);
        if (StartsWith(head, [0x4D, 0x53, 0x43, 0x46]))
            return new FileTypeInfo(T("TypeCab"), ".cab", "application/vnd.ms-cab-compressed", FileCategory.Archive);
        if (head.Length >= 6 && head[2] == (byte)'-' && head[3] == (byte)'l' && head[4] == (byte)'h')
            return new FileTypeInfo(T("TypeLzh"), ".lzh", "application/x-lzh-compressed", FileCategory.Archive);
        if (head.Length >= 262 && Ascii(head[257..262]) == "ustar")
            return new FileTypeInfo(T("TypeTar"), ".tar", "application/x-tar", FileCategory.Archive);

        // ---------------------------------------------------------------- executables / code
        if (StartsWith(head, [0x4D, 0x5A]))
            return new FileTypeInfo(T("TypeExe"), ".exe", "application/x-dosexec", FileCategory.Executable);
        if (StartsWith(head, [0x7F, 0x45, 0x4C, 0x46]))
            return new FileTypeInfo(T("TypeElf"), "", "application/x-elf", FileCategory.Executable);
        if (StartsWith(head, [0x4C, 0x00, 0x00, 0x00, 0x01, 0x14, 0x02, 0x00]))
            return new FileTypeInfo(T("TypeLink"), ".lnk", "application/x-ms-shortcut", FileCategory.Executable);
        if (StartsWith(head, [0xCA, 0xFE, 0xBA, 0xBE]))
            return new FileTypeInfo(T("TypeClass"), ".class", "application/java-vm", FileCategory.Executable);
        if (StartsWith(head, [0x00, 0x61, 0x73, 0x6D]))
            return new FileTypeInfo(T("TypeWasm"), ".wasm", "application/wasm", FileCategory.Executable);
        if (StartsWith(head, "ITSF"u8))
            return new FileTypeInfo(T("TypeChm"), ".chm", "application/vnd.ms-htmlhelp", FileCategory.Document);

        // ---------------------------------------------------------------- fonts / databases
        if (StartsWith(head, "SQLite format 3"u8))
            return new FileTypeInfo(T("TypeDb"), ".db", "application/vnd.sqlite3", FileCategory.Database);
        if (StartsWith(head, [0x00, 0x01, 0x00, 0x00, 0x00]) || StartsWith(head, "OTTO"u8))
            return new FileTypeInfo(T("TypeOtf"), ".otf", "font/otf", FileCategory.Font);
        if (StartsWith(head, "wOFF"u8))
            return new FileTypeInfo(T("TypeWoff"), ".woff", "font/woff", FileCategory.Font);
        if (StartsWith(head, "wOF2"u8))
            return new FileTypeInfo(T("TypeWoff2"), ".woff2", "font/woff2", FileCategory.Font);
        if (StartsWith(head, "d8:announce"u8))
            return new FileTypeInfo(T("TypeTorrent"), ".torrent", "application/x-bittorrent", FileCategory.Document);

        // ---------------------------------------------------------------- text-ish
        if (LooksLikeText(head)) return new FileTypeInfo(T("TypeTxt"), ".txt", "text/plain", FileCategory.Text);

        return FileTypeInfo.Unknown;
    }

    /// <summary>True when the bytes say "image", whatever the extension claims.</summary>
    public static bool IsImage(FileTypeInfo type) => type.Category == FileCategory.Image;

    // ------------------------------------------------------------------ helpers

    private static bool LooksLikeText(ReadOnlySpan<byte> head)
    {
        if (head.Length == 0) return false;

        int sample = Math.Min(head.Length, 4096);
        int suspicious = 0;

        for (int i = 0; i < sample; i++)
        {
            byte b = head[i];
            if (b == 0) return false;                                  // NUL means binary
            if (b < 0x09 || (b > 0x0D && b < 0x20)) suspicious++;      // control characters
        }

        return suspicious * 100 / sample < 5;
    }

    private static (int? Width, int? Height) ReadJpegSize(ReadOnlySpan<byte> head)
    {
        // Walk the marker chain to the frame header (SOF0..SOF15, skipping DHT/JPG/DAC).
        int i = 2;
        while (i + 9 < head.Length)
        {
            if (head[i] != 0xFF) { i++; continue; }

            byte marker = head[i + 1];
            if (marker == 0xFF) { i++; continue; }

            // standalone markers carry no length
            if (marker is >= 0xD0 and <= 0xD9) { i += 2; continue; }

            int length = BinaryPrimitives.ReadUInt16BigEndian(head[(i + 2)..]);
            if (length < 2) break;

            bool isFrameHeader = marker is >= 0xC0 and <= 0xCF
                                 && marker != 0xC4 && marker != 0xC8 && marker != 0xCC;

            if (isFrameHeader && i + 9 <= head.Length)
            {
                int height = BinaryPrimitives.ReadUInt16BigEndian(head[(i + 5)..]);
                int width = BinaryPrimitives.ReadUInt16BigEndian(head[(i + 7)..]);
                return (width, height);
            }

            i += 2 + length;
        }

        return (null, null);
    }

    private static (int? Width, int? Height) ReadWebpSize(ReadOnlySpan<byte> head)
    {
        if (head.Length < 30) return (null, null);

        string chunk = Ascii(head[12..16]);

        if (chunk == "VP8 ")
        {
            // lossy: 14-bit dimensions at offset 26
            int w = BinaryPrimitives.ReadUInt16LittleEndian(head[26..]) & 0x3FFF;
            int h = BinaryPrimitives.ReadUInt16LittleEndian(head[28..]) & 0x3FFF;
            return (w, h);
        }

        if (chunk == "VP8L" && head.Length >= 25)
        {
            // lossless: 14 bits each, packed into 4 bytes at offset 21
            uint bits = BinaryPrimitives.ReadUInt32LittleEndian(head[21..]);
            int w = (int)(bits & 0x3FFF) + 1;
            int h = (int)((bits >> 14) & 0x3FFF) + 1;
            return (w, h);
        }

        if (chunk == "VP8X" && head.Length >= 30)
        {
            int w = (head[24] | (head[25] << 8) | (head[26] << 16)) + 1;
            int h = (head[27] | (head[28] << 8) | (head[29] << 16)) + 1;
            return (w, h);
        }

        return (null, null);
    }

    private static string NormalizedExtension(string? fileName)
        => string.IsNullOrEmpty(fileName) ? string.Empty : Path.GetExtension(fileName).ToLowerInvariant();

    private static bool StartsWith(ReadOnlySpan<byte> data, ReadOnlySpan<byte> prefix)
        => data.Length >= prefix.Length && data[..prefix.Length].SequenceEqual(prefix);

    private static bool Contains(ReadOnlySpan<byte> data, ReadOnlySpan<byte> needle)
        => data.IndexOf(needle) >= 0;

    private static string Ascii(ReadOnlySpan<byte> bytes) => Encoding.ASCII.GetString(bytes);
}
