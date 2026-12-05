using static DeepArc.Core.Localization.TextCatalog;
using System.Text;

namespace DeepArc.Core.Text;

/// <summary>One archive entry's filename exactly as stored, before any decoding.</summary>
public sealed record RawEntryName(byte[] RawBytes, bool FlaggedUtf8, string? UnicodePathExtra);

/// <summary>Archive-wide score for one candidate codec.</summary>
public sealed record CodecScore(string Codec, string DisplayName, double Score);

public sealed class NameEncodingResult
{
    /// <summary>Winning codec name, or null when nothing could be decoded.</summary>
    public string? Codec { get; init; }

    public string DisplayName { get; init; } = T("EncodingUnrecognized");

    /// <summary>True when the codec came from the archive's own metadata (UTF-8 flag / Unicode extra field) or the user.</summary>
    public bool Trusted { get; init; }

    /// <summary>Full ranking, highest score first - useful to offer the user a "did we guess right?" list.</summary>
    public IReadOnlyList<CodecScore> Scores { get; init; } = [];

    public double TopScore => Scores.Count > 0 ? Scores[0].Score : double.NaN;

    public double RunnerUpScore => Scores.Count > 1 ? Scores[1].Score : double.NaN;

    /// <summary>Gap between the best and second-best codec. A small gap means "ask the user".</summary>
    public double Margin => Scores.Count > 1 ? Scores[0].Score - Scores[1].Score : double.PositiveInfinity;

    public bool IsAmbiguous => !Trusted && Scores.Count > 1 && Margin < 1.5;

    public static NameEncodingResult Forced(string codec)
    {
        var c = EncodingCandidates.Find(codec);
        return new NameEncodingResult
        {
            Codec = c?.Name ?? codec,
            DisplayName = c?.DisplayName ?? codec,
            Trusted = true,
        };
    }
}

/// <summary>
/// Decides which code page an archive's filenames use.
///
/// Resolution order (most authoritative first):
///   1. explicit user override
///   2. general-purpose bit 11 (UTF-8 flag) - the ZIP spec's own answer
///   3. Info-ZIP Unicode path extra field (0x7075)
///   4. scored vote across the whole central directory
///
/// Step 4 votes over <em>all</em> names together instead of guessing per name,
/// because a single entry is often only three or four characters - far too short
/// for any detector. All names in one archive share one codec, and pooling them
/// is what turns an unreliable per-name guess into a reliable archive-level one.
/// </summary>
public static class NameEncodingResolver
{
    public static NameEncodingResult Resolve(IReadOnlyList<RawEntryName> names, string? forcedCodec = null)
    {
        EncodingCandidates.EnsureProvider();

        if (!string.IsNullOrWhiteSpace(forcedCodec))
            return NameEncodingResult.Forced(forcedCodec);

        if (names.Count == 0)
            return new NameEncodingResult { Codec = EncodingCandidates.Utf8.Name, DisplayName = EncodingCandidates.Utf8.DisplayName, Trusted = true };

        // Entries that carry their own answer are not evidence about the archive codec.
        var undecided = names
            .Where(n => !n.FlaggedUtf8 && string.IsNullOrEmpty(n.UnicodePathExtra) && n.RawBytes.Length > 0)
            .ToList();

        if (undecided.Count == 0)
        {
            return new NameEncodingResult
            {
                Codec = EncodingCandidates.Utf8.Name,
                DisplayName = EncodingCandidates.Utf8.DisplayName,
                Trusted = true,
            };
        }

        var scores = new List<CodecScore>();
        // Every shortlisted code page maps printable ASCII to the same characters.
        // Each such name scores exactly 1, regardless of length or candidate.
        bool printableAscii = undecided.All(n =>
            n.RawBytes.AsSpan().IndexOfAnyExceptInRange((byte)' ', (byte)'~') < 0);

        foreach (var candidate in EncodingCandidates.All)
        {
            if (!EncodingCandidates.TryGetStrict(candidate.Name, out var enc))
                continue;
            if (printableAscii)
            {
                scores.Add(new CodecScore(candidate.Name, candidate.DisplayName, undecided.Count));
                continue;
            }

            double total = 0;
            bool disqualified = false;

            foreach (var name in undecided)
            {
                string decoded;
                try
                {
                    decoded = enc.GetString(name.RawBytes);
                }
                catch (DecoderFallbackException)
                {
                    // One invalid sequence eliminates the hypothesis outright.
                    disqualified = true;
                    break;
                }

                total += NameScorer.Score(decoded);
            }

            if (!disqualified)
                scores.Add(new CodecScore(candidate.Name, candidate.DisplayName, total));
        }

        if (scores.Count == 0)
            return new NameEncodingResult();

        scores.Sort((a, b) => b.Score.CompareTo(a.Score));
        var winner = scores[0];

        // A pure-ASCII archive is "UTF-8 compatible"; label it as such rather than
        // claiming a legacy codec won a race it did not really contest.
        bool allAscii = printableAscii || undecided.All(n =>
            n.RawBytes.AsSpan().IndexOfAnyInRange((byte)0x80, byte.MaxValue) < 0);

        return new NameEncodingResult
        {
            Codec = winner.Codec,
            DisplayName = allAscii ? "ASCII / UTF-8" : winner.DisplayName,
            Trusted = false,
            Scores = scores,
        };
    }

    /// <summary>Decodes one entry's raw name, honouring per-entry metadata first.</summary>
    public static string Decode(RawEntryName name, NameEncodingResult archiveResult, out string source)
    {
        EncodingCandidates.EnsureProvider();

        if (name.FlaggedUtf8)
        {
            source = T("Utf8Flag");
            return DecodeStrict(name.RawBytes, EncodingCandidates.Utf8.Name);
        }

        if (!string.IsNullOrEmpty(name.UnicodePathExtra))
        {
            source = T("UnicodeField");
            return name.UnicodePathExtra;
        }

        if (archiveResult.Codec is null)
        {
            source = T("FallbackSource");
            return DecodeStrict(name.RawBytes, "gb18030");
        }

        source = archiveResult.Trusted ? T("TrustedEncoding", archiveResult.DisplayName) : archiveResult.DisplayName;
        return DecodeStrict(name.RawBytes, archiveResult.Codec);
    }

    /// <summary>Strict decode with a lossy fallback, so we never silently emit U+FFFD.</summary>
    public static string DecodeStrict(byte[] raw, string codec)
    {
        EncodingCandidates.EnsureProvider();
        if (raw.Length == 0) return string.Empty;

        if (EncodingCandidates.TryGetStrict(codec, out var strict))
        {
            try { return strict.GetString(raw); }
            catch (DecoderFallbackException) { /* fall through to lossy */ }
        }

        try { return EncodingCandidates.GetLenient(codec).GetString(raw); }
        catch { return System.Text.Encoding.UTF8.GetString(raw); }
    }
}
