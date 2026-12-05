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
                _ => Fail($"未知命令: {args[0]}"),
            };
        }
        catch (Exception ex)
        {
            return Fail(ex.Message);
        }
    }

    private static void PrintHelp()
    {
        Console.WriteLine("""
            darc - DeepArc 命令行

              darc l <压缩包> [--encoding <编码>] [--password <密码>]
                  列出条目与识别出的文件名编码

              darc x <压缩包> <目标目录> [--encoding <编码>] [--password <密码>]
                  解压（文件名编码自动识别，可用 --encoding 覆盖）

              darc t <压缩包> [--password <密码>]
                  检查压缩包完整性，无需解压到磁盘

              darc a <输出包> <输入...> [--format zip|7z] [--password <密码>] [--level 0-9] [--threads N]
                  创建压缩包（ZIP 时条目会并行压缩；--threads 1 可强制单线程）

            编码取值: utf-8 | gb18030 | big5 | shift_jis | euc-kr | windows-1252
            """);
    }

    private static int List(string[] args)
    {
        if (args.Length < 2) return Fail("用法: darc l <压缩包>");
        var (path, encoding, password) = ParseCommon(args, 1);

        var service = new ArchiveService();
        using var info = service.Open(path, encoding, password);

        Console.WriteLine($"文件: {info.Path}");
        Console.WriteLine($"格式: {info.KindDisplay}");
        Console.WriteLine($"文件名编码: {info.Encoding.DisplayName}" +
                          (info.Encoding.Trusted ? " (来自压缩包自身标记)" : " (推断)"));
        if (info.Encoding.Scores.Count > 1)
            Console.WriteLine("候选: " + string.Join("  ", info.Encoding.Scores.Take(4)
                .Select(s => $"{s.DisplayName}={s.Score:0.0}")));
        if (info.Note is { } note) Console.WriteLine($"提示: {note}");
        Console.WriteLine();

        Console.WriteLine($"{"大小",12}  {"修改时间",-16}  {"名称来源",-24}  名称");
        foreach (var e in info.Entries)
        {
            string size = e.IsDirectory ? "<目录>" : e.SizeText;
            string risk = e.RiskNote is null ? string.Empty : $"   ⚠ {e.RiskNote}";
            Console.WriteLine($"{size,12}  {e.LastModified?.ToString("yyyy-MM-dd HH:mm") ?? "-",-16}  " +
                              $"{e.NameSource,-24}  {e.Name}{(e.IsEncrypted ? "  [加密]" : string.Empty)}{risk}");
        }

        Console.WriteLine();
        int fileCount = info.Entries.Count(e => !e.IsDirectory);
        int folderCount = info.Entries.Count(e => e.IsDirectory);
        Console.WriteLine($"共 {fileCount} 个文件, {folderCount} 个文件夹, 解压后 {info.TotalSizeText}");
        return 0;
    }

    private static int Extract(string[] args)
    {
        if (args.Length < 3) return Fail("用法: darc x <压缩包> <目标目录>");
        string path = args[1];
        string destination = args[2];
        var (_, encoding, password) = ParseCommon(args, 3);

        var service = new ArchiveService();
        using var info = service.Open(path, encoding, password);

        Console.WriteLine($"格式 {info.KindDisplay} · 文件名编码 {info.Encoding.DisplayName}");

        var report = service.Extract(info, destination, null,
            new Progress<ExtractProgress>(p => Console.WriteLine($"  [{p.Current}/{p.Total}] {p.EntryName}")));

        Console.WriteLine($"写入 {report.Written}, 跳过 {report.Skipped}, 失败 {report.Failed}");
        foreach (var m in report.Messages.Take(10)) Console.WriteLine("  " + m);

        return report.Failed > 0 ? 1 : 0;
    }

    private static int Test(string[] args)
    {
        if (args.Length != 2 && (args.Length != 4 || args[2] != "--password"))
            return Fail("用法: darc t <压缩包> [--password <密码>]");

        var service = new ArchiveService();
        if (service.CheckIntegrity(args[1], args.Length == 4 ? args[3] : null))
        {
            Console.WriteLine("完整性检查通过。");
            return 0;
        }

        Console.Error.WriteLine("完整性检查未通过。压缩包可能损坏，或需要正确的密码。");
        return 1;
    }

    private static int Create(string[] args)
    {
        if (args.Length < 3) return Fail("用法: darc a <输出包> <输入...> [--format zip|7z] [--password <密码>]");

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
                    if (++i >= args.Length) return Fail("--password 缺少值");
                    password = args[i];
                    break;
                case "--level":
                    if (++i >= args.Length || !int.TryParse(args[i], out level)) return Fail("--level 需要 0-9");
                    break;
                case "--threads":
                    if (++i >= args.Length || !int.TryParse(args[i], out threads)) return Fail("--threads 需要一个整数");
                    break;
                case "--format":
                    if (++i >= args.Length) return Fail("--format 缺少值");
                    kind = args[i].ToLowerInvariant() switch
                    {
                        "zip" => ArchiveKind.Zip,
                        "7z" or "7zip" => ArchiveKind.SevenZip,
                        var other => throw new NotSupportedException($"不支持的格式: {other}"),
                    };
                    break;
                default:
                    sources.Add(args[i]);
                    break;
            }
        }

        if (sources.Count == 0) return Fail("没有输入文件");

        // Catch a --format that contradicts the file extension, which would produce a
        // mislabelled archive.
        ArchiveKind fromExtension = ResolveKindFromExtension(output);
        if (fromExtension != kind)
            return Fail($"输出扩展名表示 {ArchiveService.FormatKind(fromExtension)}，" +
                        $"但 --format 指定了 {ArchiveService.FormatKind(kind)}。请统一二者。");

        var service = new ArchiveService();
        service.Compress(sources, output, new CompressOptions
        {
            Kind = kind,
            Password = password,
            CompressionLevel = level,
            MaxParallelism = threads > 0 ? threads : null,
        });

        var size = new FileInfo(output).Length;
        Console.WriteLine($"已创建 {output}  ({ArchiveEntryInfo.FormatSize(size)})" +
                          (password is null ? string.Empty : "  [已加密]"));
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
            $"不支持创建 '{Path.GetExtension(output)}' 格式。DeepArc 目前只能创建 ZIP 和 7-Zip 压缩包" +
            "（tar / gzip / bzip2 / xz 等格式只能读取，不能创建）。");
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
                    if (++i >= args.Length) throw new ArgumentException("--encoding 缺少值");
                    encoding = args[i];
                    break;
                case "--password":
                    if (++i >= args.Length) throw new ArgumentException("--password 缺少值");
                    password = args[i];
                    break;
            }
        }

        return (path, encoding, password);
    }

    private static int Fail(string message)
    {
        Console.Error.WriteLine("错误: " + message);
        return 2;
    }
}
