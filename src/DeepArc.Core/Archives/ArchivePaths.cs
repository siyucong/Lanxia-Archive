using static DeepArc.Core.Localization.TextCatalog;
namespace DeepArc.Core.Archives;

/// <summary>
/// Turns an archive entry name into a path that is safe to write to disk.
///
/// This is a correctness requirement, not a nicety: "zip slip" (CWE-22) is a real,
/// repeatedly-exploited bug class - an entry named <c>..\..\Windows\System32\x.dll</c>
/// must never escape the chosen destination. Windows adds its own traps on top:
/// reserved device names, alternate data streams via ':', trailing dots/spaces,
/// and characters that are illegal in filenames.
/// </summary>
public static class ArchivePaths
{
    private static readonly char[] InvalidChars = ['<', '>', ':', '"', '|', '?', '*'];

    private static readonly HashSet<string> ReservedNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
    };

    /// <summary>
    /// Normalises an entry name to a relative path using '\' separators.
    /// Returns false when the entry must be skipped entirely.
    /// </summary>
    public static bool TryNormalize(string entryName, out string relativePath, out string? warning)
    {
        relativePath = string.Empty;
        warning = null;

        if (string.IsNullOrWhiteSpace(entryName)) return false;

        string name = entryName.Replace('/', '\\').Trim();

        // Absolute paths, drive letters and UNC shares are all rejections.
        if (name.StartsWith('\\') || name.StartsWith('/')) return false;
        if (name.Length >= 2 && name[1] == ':') return false;

        var segments = name.Split('\\', StringSplitOptions.RemoveEmptyEntries);
        var safe = new List<string>(segments.Length);
        bool altered = false;

        foreach (var rawSegment in segments)
        {
            string segment = rawSegment;

            if (segment is "." or "..")
            {
                // Never allow traversal - reject the whole entry rather than
                // silently rewriting it into something the user did not expect.
                if (segment == "..") return false;
                continue;
            }

            // Alternate data stream attempt (e.g. "file.txt:hidden").
            if (segment.Contains(':'))
            {
                segment = segment.Replace(':', '_');
                altered = true;
            }

            foreach (char c in InvalidChars)
            {
                if (segment.Contains(c))
                {
                    segment = segment.Replace(c, '_');
                    altered = true;
                }
            }

            if (segment.Any(c => c < 0x20))
            {
                segment = new string(segment.Select(c => c < 0x20 ? '_' : c).ToArray());
                altered = true;
            }

            // Windows silently drops trailing dots and spaces, which lets an
            // attacker craft a name that resolves somewhere unexpected.
            string trimmed = segment.TrimEnd('.', ' ');
            if (trimmed.Length != segment.Length)
            {
                segment = trimmed.Length == 0 ? "_" : trimmed;
                altered = true;
            }

            string bare = Path.GetFileNameWithoutExtension(segment);
            if (ReservedNames.Contains(bare) || ReservedNames.Contains(segment))
            {
                segment = "_" + segment;
                altered = true;
            }

            if (segment.Length == 0) continue;
            safe.Add(segment);
        }

        if (safe.Count == 0) return false;

        relativePath = string.Join('\\', safe);

        if (altered)
            warning = T("NameSanitized", entryName, relativePath);

        return true;
    }

    /// <summary>
    /// Joins a normalised relative path onto a destination root and verifies the
    /// result really is inside that root.
    /// </summary>
    public static string CombineSafe(string root, string relativePath)
    {
        string rootFull = Path.GetFullPath(root);
        string combined = Path.GetFullPath(Path.Combine(rootFull, relativePath));

        string prefix = rootFull.EndsWith(Path.DirectorySeparatorChar)
            ? rootFull
            : rootFull + Path.DirectorySeparatorChar;

        if (!combined.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(combined, rootFull, StringComparison.OrdinalIgnoreCase))
        {
            throw new IOException(T("OutsideDestination", relativePath));
        }

        return combined;
    }

    /// <summary>Picks a non-colliding path by appending " (2)", " (3)", ...</summary>
    public static string MakeUnique(string path)
    {
        if (!File.Exists(path) && !Directory.Exists(path)) return path;

        string directory = Path.GetDirectoryName(path) ?? string.Empty;
        string stem = Path.GetFileNameWithoutExtension(path);
        string extension = Path.GetExtension(path);

        for (int i = 2; i < 10_000; i++)
        {
            string candidate = Path.Combine(directory, $"{stem} ({i}){extension}");
            if (!File.Exists(candidate) && !Directory.Exists(candidate)) return candidate;
        }

        return path;
    }
}
