using System.Globalization;
using static DeepArc.Core.Localization.TextCatalog;
using System.Text;
using DeepArc.Core.Archives;
using DeepArc.Core.Text;

namespace DeepArc.Cli;

/// <summary>
/// Minimal command line front end, mirroring the three 7-Zip verbs people actually use:
/// list, extract, create. Its main purpose here is to make the engine testable and
/// scriptable - the GUI cannot be driven from a test or a batch file.
/// </summary>
internal static class Program
{
    private static int Main(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;
        UseLanguage(MatchLanguage(CultureInfo.CurrentUICulture));
        if (args is ["--lang", ..])
        {
            if (args.Length < 2 || args[1] is not ("zh-CN" or "en-US" or "ja-JP"))
                return Fail(T("CliLanguageUsage"));
            UseLanguage(args[1]);
            args = args[2..];
        }
        EncodingCandidates.EnsureProvider();

        if (args.Length == 0 || args[0] is "-h" or "--help" or "help")
        {
            PrintHelp();
            return args.Length == 0 ? 2 : 0;
        }

        try
        {
            return args[0].ToLowerInvariant() switch
            {
                "l" or "list" => List(args),
                "x" or "extract" => Extract(args),
                "t" or "test" => Test(args),
                "a" or "create" => Create(args),
                _ => Fail(T("CliUnknownVerb", args[0])),
            };
        }
        catch (Exception ex)
        {
            return Fail(ex.Message);
        }
    }

    private static void PrintHelp() => Console.WriteLine(T("CliHelp"));

    private static int List(string[] args)
    {
        if (args.Length < 2) return Fail(T("CliListUsage"));
        var (path, encoding, password) = ParseCommon(args, 1);

        var service = new ArchiveService();
        using var info = service.Open(path, encoding, password);

        Console.WriteLine(T("CliFile", info.Path));
        Console.WriteLine(T("CliFormat", info.KindDisplay));
        Console.WriteLine(T("CliEncoding", info.Encoding.DisplayName) +
                          (info.Encoding.Trusted ? T("CliTrusted") : T("CliEstimated")));
        if (info.Encoding.Scores.Count > 1)
            Console.WriteLine(T("CliCandidates") + string.Join("  ", info.Encoding.Scores.Take(4)
                .Select(s => $"{s.DisplayName}={s.Score:0.0}")));
        if (info.Note is { } note) Console.WriteLine(T("CliNote", note));
        Console.WriteLine();

        Console.WriteLine($"  {T("Size"),12}  {T("Modified"),-16}  {T("CliNameSource"),-24}  {T("Name")}");
        foreach (var e in info.Entries)
        {
            string size = e.IsDirectory ? T("CliDirectory") : e.SizeText;
            string risk = e.RiskNote is null ? string.Empty : $"   ⚠ {e.RiskNote}";
            string encrypted = e.IsEncrypted ? T("CliEncrypted") : string.Empty;
            Console.WriteLine($"{size,12}  {e.LastModified?.ToString("yyyy-MM-dd HH:mm") ?? "-",-16}  " +
                              $"{e.NameSource,-24}  {e.Name}{encrypted}{risk}");
        }

        Console.WriteLine();
        int fileCount = info.Entries.Count(e => !e.IsDirectory);
        int folderCount = info.Entries.Count(e => e.IsDirectory);
        Console.WriteLine(T("CliSummary", fileCount, folderCount, info.TotalSizeText));
        return 0;
    }

    private static int Extract(string[] args)
    {
        if (args.Length < 3) return Fail(T("CliExtractUsage"));
        string path = args[1];
        string destination = args[2];
        var (_, encoding, password) = ParseCommon(args, 3);

        var service = new ArchiveService();
        using var info = service.Open(path, encoding, password);

        Console.WriteLine(T("CliExtractEncoding", info.KindDisplay, info.Encoding.DisplayName));

        var report = service.Extract(info, destination, null,
            new Progress<ExtractProgress>(p => Console.WriteLine($"  [{p.Current}/{p.Total}] {p.EntryName}")));

        Console.WriteLine(T("CliExtractReport", report.Written, report.Skipped, report.Failed));
        foreach (var m in report.Messages.Take(10)) Console.WriteLine("  " + m);

        return report.Failed > 0 ? 1 : 0;
    }

    private static int Test(string[] args)
    {
        if (args.Length != 2 && (args.Length != 4 || args[2] != "--password"))
            return Fail(T("CliTestUsage"));

        var service = new ArchiveService();
        if (service.CheckIntegrity(args[1], args.Length == 4 ? args[3] : null))
        {
            Console.WriteLine(T("CheckPassed"));
            return 0;
        }

        Console.Error.WriteLine(T("CheckFailed"));
        return 1;
    }

    private static int Create(string[] args)
    {
        if (args.Length < 3) return Fail(T("CliCreateUsage"));

        string output = args[1];
        var sources = new List<string>();
        string? password = null;
        int level = 5;
        int threads = 0;

        // The output format is resolved from the extension and anything unknown is
        // REJECTED. It must never silently fall back to ZIP: writing ZIP bytes into a
        // file named "x.tar.gz" produces an archive that every other tool misreads,
        // which is far worse than an error message.
        ArchiveKind kind = ResolveKindFromExtension(output);

        for (int i = 2; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--password":
                    if (++i >= args.Length) return Fail(T("CliMissingPassword"));
                    password = args[i];
                    break;
                case "--level":
                    if (++i >= args.Length || !int.TryParse(args[i], out level)) return Fail(T("CliLevel"));
                    break;
                case "--threads":
                    if (++i >= args.Length || !int.TryParse(args[i], out threads)) return Fail(T("CliThreads"));
                    break;
                case "--format":
                    if (++i >= args.Length) return Fail(T("CliMissingFormat"));
                    kind = args[i].ToLowerInvariant() switch
                    {
                        "zip" => ArchiveKind.Zip,
                        "7z" or "7zip" => ArchiveKind.SevenZip,
                        var other => throw new NotSupportedException(T("CliFormatUnsupported", other)),
                    };
                    break;
                default:
                    sources.Add(args[i]);
                    break;
            }
        }

        if (sources.Count == 0) return Fail(T("CliNoInput"));

        // Catch a --format that contradicts the file extension, which would produce a
        // mislabelled archive.
        ArchiveKind fromExtension = ResolveKindFromExtension(output);
        if (fromExtension != kind)
            return Fail(T("CliConflict", ArchiveService.FormatKind(fromExtension), ArchiveService.FormatKind(kind)));

        var service = new ArchiveService();
        service.Compress(sources, output, new CompressOptions
        {
            Kind = kind,
            Password = password,
            CompressionLevel = level,
            MaxParallelism = threads > 0 ? threads : null,
        });

        var size = new FileInfo(output).Length;
        Console.WriteLine(T("CliCreated", output, ArchiveEntryInfo.FormatSize(size)) +
                          (password is null ? string.Empty : T("CliEncryptedOutput")));
        return 0;
    }

    /// <summary>
    /// Maps an output filename to the archive format DeepArc can actually write.
    /// Only ZIP and 7-Zip are supported for creation; everything else is refused.
    /// </summary>
    private static ArchiveKind ResolveKindFromExtension(string output)
    {
        string name = Path.GetFileName(output).ToLowerInvariant();

        if (name.EndsWith(".zip", StringComparison.Ordinal)) return ArchiveKind.Zip;
        if (name.EndsWith(".7z", StringComparison.Ordinal)) return ArchiveKind.SevenZip;

        throw new NotSupportedException(
            T("CliUnsupportedExtension", Path.GetExtension(output)));
    }

    private static (string Path, string? Encoding, string? Password) ParseCommon(string[] args, int start)    {
        string path = args[1];
        string? encoding = null;
        string? password = null;

        for (int i = start; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--encoding":
                    if (++i >= args.Length) throw new ArgumentException(T("CliMissingEncoding"));
                    encoding = args[i];
                    break;
                case "--password":
                    if (++i >= args.Length) throw new ArgumentException(T("CliMissingPassword"));
                    password = args[i];
                    break;
            }
        }

        return (path, encoding, password);
    }

    private static int Fail(string message)
    {
        Console.Error.WriteLine(T("CliError") + message);
        return 2;
    }
}
