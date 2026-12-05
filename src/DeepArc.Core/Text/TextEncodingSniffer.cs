using static DeepArc.Core.Localization.TextCatalog;
using System.Text;

namespace DeepArc.Core.Text;

/// <summary>A guess at the encoding of file <em>contents</em> (as opposed to entry names).</summary>
public sealed record TextSniffResult(string Codec, string DisplayName, string Text, bool Confident);

/// <summary>
/// Detects the encoding of text data inside an archive so the preview pane renders
/// it correctly. Same philosophy as the filename resolver: UTF-8 first because it
/// is self-validating, then a scored vote among the plausible legacy codecs.
/// </summary>
public static class TextEncodingSniffer
{
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);

    public static TextSniffResult Sniff(ReadOnlySpan<byte> bytes)
    {
        EncodingCandidates.EnsureProvider();

        if (bytes.Length == 0)
            return new TextSniffResult("utf-8", "UTF-8", string.Empty, true);

        // Pure ASCII cannot be distinguished from anything - call it UTF-8.
        bool allAscii = true;
        foreach (byte b in bytes)
        {
            if (b >= 0x80) { allAscii = false; break; }
        }
        if (allAscii)
            return new TextSniffResult("utf-8", "ASCII / UTF-8", StrictUtf8.GetString(bytes), true);

        // UTF-8 is self-validating: if every byte sequence is well formed, take it.
        try
        {
            string utf8 = StrictUtf8.GetString(bytes);
            return new TextSniffResult("utf-8", "UTF-8", utf8, true);
        }
        catch (DecoderFallbackException) { /* not UTF-8, keep guessing */ }

        string bestCodec = "gb18030";
        string bestDisplay = T("SimplifiedChinese");
        string bestText = string.Empty;
        double bestScore = double.NegativeInfinity;

        foreach (var candidate in EncodingCandidates.All)
        {
            if (candidate.Name == "utf-8") continue;
            if (!EncodingCandidates.TryGetStrict(candidate.Name, out var encoding)) continue;

            string text;
            try { text = encoding.GetString(bytes); }
            catch (DecoderFallbackException) { continue; }

            double score = NameScorer.Score(text);
            if (score > bestScore)
            {
                bestScore = score;
                bestCodec = candidate.Name;
                bestDisplay = candidate.DisplayName;
                bestText = text;
            }
        }

        if (string.IsNullOrEmpty(bestText))
        {
            // Nothing decoded cleanly: show something rather than nothing.
            bestText = EncodingCandidates.GetLenient("gb18030").GetString(bytes);
            return new TextSniffResult("gb18030", T("FallbackGB"), bestText, false);
        }

        return new TextSniffResult(bestCodec, bestDisplay, bestText, false);
    }

    /// <summary>Heuristic binary test: NUL bytes in the head mean "not text".</summary>
    public static bool LooksBinary(ReadOnlySpan<byte> head)
    {
        foreach (byte b in head)
        {
            if (b == 0) return true;
        }
        return false;
    }
}
