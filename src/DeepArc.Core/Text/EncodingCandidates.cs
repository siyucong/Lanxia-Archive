using static DeepArc.Core.Localization.TextCatalog;
using System.Text;

namespace DeepArc.Core.Text;

/// <summary>One candidate legacy codec for archive entry names.</summary>
public sealed record EncodingCandidate(string Name, string DisplayName, string Family);

/// <summary>
/// The codec shortlist used when an archive does not declare UTF-8.
///
/// Deliberately narrow: a wide list makes scoring ambiguous, because greedy
/// multi-byte codecs (GB18030 above all) will "successfully" decode almost any
/// byte pair. Keeping the list to the encodings that actually appear in real
/// Chinese / Japanese / Korean / Western archives makes the vote reliable.
/// </summary>
public static class EncodingCandidates
{
    public static readonly EncodingCandidate Utf8 = new("utf-8", "UTF-8", "Unicode");

    public static IReadOnlyList<EncodingCandidate> All =>
    [
        Utf8,
        new("gb18030", T("SimplifiedChinese"), "Chinese"),
        new("big5", T("TraditionalChinese"), "Chinese"),
        new("shift_jis", T("EncodingJapanese"), "Japanese"),
        new("euc-kr", T("EncodingKorean"), "Korean"),
        new("windows-1252", T("EncodingWestern"), "Western"),
    ];

    private static readonly Dictionary<string, Encoding> StrictCache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<string, Encoding> LenientCache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Lock Gate = new();
    private static bool _providerRegistered;

    /// <summary>Registers the legacy code-page provider (932/936/950/949) once per process.</summary>
    public static void EnsureProvider()
    {
        if (_providerRegistered) return;
        lock (Gate)
        {
            if (_providerRegistered) return;
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
            _providerRegistered = true;
        }
    }

    public static EncodingCandidate? Find(string? name) =>
        name is null ? null : All.FirstOrDefault(c => string.Equals(c.Name, name, StringComparison.OrdinalIgnoreCase));

    /// <summary>An encoding that throws on any invalid byte sequence - the hypothesis filter.</summary>
    public static bool TryGetStrict(string name, out Encoding encoding)
    {
        EnsureProvider();
        lock (Gate)
        {
            if (StrictCache.TryGetValue(name, out encoding!)) return true;
            try
            {
                encoding = Encoding.GetEncoding(name, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
                StrictCache[name] = encoding;
                return true;
            }
            catch
            {
                encoding = null!;
                return false;
            }
        }
    }

    /// <summary>A lossy encoding for display when strict decoding is impossible.</summary>
    public static Encoding GetLenient(string name)
    {
        EnsureProvider();
        lock (Gate)
        {
            if (LenientCache.TryGetValue(name, out var enc)) return enc;
            enc = Encoding.GetEncoding(name, EncoderFallback.ReplacementFallback, DecoderFallback.ReplacementFallback);
            LenientCache[name] = enc;
            return enc;
        }
    }

    /// <summary>The code page Windows itself would use on this machine (what 7z.dll implicitly applies).</summary>
    public static string SystemAnsiCodec()
    {
        try
        {
            int cp = Encoding.Default.CodePage;
            return cp switch
            {
                936 => "gb18030",
                54936 => "gb18030",
                950 => "big5",
                932 => "shift_jis",
                949 => "euc-kr",
                1252 => "windows-1252",
                _ => "windows-1252",
            };
        }
        catch
        {
            return "windows-1252";
        }
    }
}
