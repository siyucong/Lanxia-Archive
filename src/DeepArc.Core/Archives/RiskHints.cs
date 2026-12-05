using static DeepArc.Core.Localization.TextCatalog;
namespace DeepArc.Core.Archives;

/// <summary>
/// Cheap, purely static risk observations made while listing an archive.
///
/// Deliberately framed as <em>evidence</em>, never a verdict. There is no signature
/// engine here and no claim of detection - these are the signals that cost nothing
/// to compute and that repeatedly show up in real malicious archives:
///
///   * double extensions          (MITRE ATT&CK T1036.007)
///   * Unicode right-to-left override in a name (MITRE ATT&CK T1036.002)
///   * executables hidden inside an archive
///   * macro-enabled Office / script files
///   * path traversal attempts ("zip slip", CWE-22)
///   * archive bombs - declared expansion ratio far beyond anything legitimate
///
/// Deeper checks (magic-byte sniffing, nesting depth, ClamAV/VirusTotal) belong in
/// the scanner layer and are intentionally not implemented here.
/// </summary>
public static class RiskHints
{
    private static readonly HashSet<string> ExecutableExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".exe", ".dll", ".scr", ".com", ".pif", ".cpl", ".sys", ".ocx", ".msi", ".msp",
    };

    private static readonly HashSet<string> ScriptExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".bat", ".cmd", ".ps1", ".psm1", ".vbs", ".vbe", ".js", ".jse", ".wsf", ".wsh",
        ".hta", ".jar", ".lnk", ".reg", ".chm", ".inf",
    };

    private static readonly HashSet<string> DocumentExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".pdf", ".doc", ".docx", ".xls", ".xlsx", ".ppt", ".pptx", ".txt", ".rtf",
        ".jpg", ".jpeg", ".png", ".gif", ".bmp", ".mp3", ".mp4", ".avi", ".mkv", ".zip", ".rar", ".7z",
    };

    private static readonly HashSet<string> MacroExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".docm", ".xlsm", ".pptm", ".dotm", ".xltm", ".potm",
    };

    /// <summary>Declared expansion ratio above which an entry is worth flagging.</summary>
    private const double SuspiciousRatio = 200.0;

    private static readonly char[] BidiControls = ['\u202A', '\u202B', '\u202C', '\u202D', '\u202E', '\u2066', '\u2067', '\u2068', '\u2069'];

    public static void Annotate(IReadOnlyList<ArchiveEntryInfo> entries)
    {
        foreach (var entry in entries)
        {
            if (entry.IsDirectory) continue;
            entry.RiskNote = Inspect(entry);
        }
    }

    private static string? Inspect(ArchiveEntryInfo entry)
    {
        string name = entry.Name;

        // Right-to-left override: makes "photo_gnp.exe" render as "photo_exe.png".
        if (name.IndexOfAny(BidiControls) >= 0)
            return T("RiskBidi");

        // Path traversal: the extractor will refuse it, but the user should know.
        if (name.Replace('/', '\\').Split('\\').Any(s => s == ".."))
            return T("RiskTraversal");

        string fileName = Path.GetFileName(name);
        string extension = Path.GetExtension(fileName);

        // Double extension: last part executable, an earlier part looks like a document.
        if (ExecutableExtensions.Contains(extension) || ScriptExtensions.Contains(extension))
        {
            string withoutLast = Path.GetFileNameWithoutExtension(fileName);
            string earlier = Path.GetExtension(withoutLast);
            if (DocumentExtensions.Contains(earlier))
                return T("RiskExtension", earlier, extension);

            if (ExecutableExtensions.Contains(extension))
                return T("RiskExecutable");

            return T("RiskScript");
        }

        if (MacroExtensions.Contains(extension))
            return T("RiskOffice");

        // Expansion ratio, using the sizes declared in the archive header.
        if (entry.CompressedSize > 0 && entry.Size > 0)
        {
            double ratio = entry.Size / (double)entry.CompressedSize;
            if (ratio >= SuspiciousRatio)
                return T("RiskRatio", ratio);
        }

        return null;
    }
}
