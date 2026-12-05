using System.Text;
using DeepArc.Core.Archives;
using DeepArc.Core.Preview;
using DeepArc.Core.Text;
using Xunit;

namespace DeepArc.Core.Tests;

/// <summary>
/// The encoding tests are the heart of this suite. Each one reproduces an archive
/// produced by a real legacy toolchain (names in the platform code page, UTF-8 flag
/// clear) and asserts that we recover the original filename exactly.
/// </summary>
public sealed class ArchiveEncodingTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "deeparc-tests-" + Guid.NewGuid().ToString("N"));

    public ArchiveEncodingTests() => Directory.CreateDirectory(_directory);

    public void Dispose()
    {
        try { Directory.Delete(_directory, recursive: true); } catch { }
    }

    private string Temp(string name) => Path.Combine(_directory, name);

    [Fact]
    public void Printable_ascii_archive_ties_all_available_codecs()
    {
        var result = NameEncodingResolver.Resolve([
            new("report.txt"u8.ToArray(), false, null),
            new("folder/~notes.csv"u8.ToArray(), false, null),
            new("日本語.txt"u8.ToArray(), true, null),
            new([0xff], false, "内容.txt")
        ]);

        Assert.Equal("ASCII / UTF-8", result.DisplayName);
        Assert.False(result.Trusted);
        Assert.True(result.IsAmbiguous);
        Assert.Equal(6, result.Scores.Count);
        Assert.All(result.Scores, score => Assert.Equal(2d, score.Score));
    }

    [Fact]
    public void Resolves_simplified_chinese_gbk_names()
    {
        string path = Temp("gbk.zip");
        LegacyZipBuilder.Write(path, "gbk",
            "中文测试.txt",
            "文件夹/内容.txt",
            "简体中文.md");

        using var archive = new ArchiveService().Open(path);
        var info = archive;

        Assert.Equal(ArchiveKind.Zip, info.Kind);
        Assert.Equal("gb18030", info.Encoding.Codec);
        Assert.Equal(
            ["中文测试.txt", "文件夹/内容.txt", "简体中文.md"],
            info.Entries.Select(e => e.Name));
    }

    [Fact]
    public void Resolves_japanese_shift_jis_names()
    {
        string path = Temp("sjis.zip");
        LegacyZipBuilder.Write(path, "shift_jis",
            "日本語テスト.txt",
            "フォルダ/中身.txt",
            "テストデータ.csv");

        using var archive = new ArchiveService().Open(path);
        var info = archive;

        Assert.Equal("shift_jis", info.Encoding.Codec);
        Assert.Equal(
            ["日本語テスト.txt", "フォルダ/中身.txt", "テストデータ.csv"],
            info.Entries.Select(e => e.Name));
    }

    [Fact]
    public void Resolves_traditional_chinese_big5_names()
    {
        string path = Temp("big5.zip");
        LegacyZipBuilder.Write(path, "big5", "繁體中文測試.txt");

        using var archive = new ArchiveService().Open(path);
        var info = archive;

        Assert.Equal("big5", info.Encoding.Codec);
        Assert.Equal("繁體中文測試.txt", info.Entries.Single().Name);
    }

    [Fact]
    public void Resolves_utf8_names_even_when_the_flag_is_missing()
    {
        // Real-world case: some tools write UTF-8 bytes but forget bit 11.
        string path = Temp("utf8-noflag.zip");
        LegacyZipBuilder.Write(path, "utf-8", "中文_日本語_mixed.txt");

        using var archive = new ArchiveService().Open(path);
        var info = archive;

        Assert.Equal("utf-8", info.Encoding.Codec);
        Assert.Equal("中文_日本語_mixed.txt", info.Entries.Single().Name);
    }

    [Fact]
    public void User_override_beats_detection()
    {
        string path = Temp("gbk-override.zip");
        LegacyZipBuilder.Write(path, "gbk", "中文测试.txt");

        using var archive = new ArchiveService().Open(path, forcedCodec: "shift_jis");
        var info = archive;

        Assert.True(info.Encoding.Trusted);
        Assert.Equal("shift_jis", info.Encoding.Codec);
        // Decoding GBK bytes as Shift-JIS is wrong, and the result must not silently
        // pretend otherwise - it just has to be deterministic.
        Assert.NotEqual("中文测试.txt", info.Entries.Single().Name);
    }

    [Fact]
    public void Extraction_writes_the_correct_unicode_filenames()
    {
        string path = Temp("extract.zip");
        LegacyZipBuilder.Write(path, "shift_jis", "日本語/テスト.txt");

        var service = new ArchiveService();
        using var info = service.Open(path);
        string destination = Temp("out");

        var report = service.Extract(info, destination);

        Assert.Equal(1, report.Written);
        Assert.Equal(0, report.Failed);
        Assert.True(File.Exists(Path.Combine(destination, "日本語", "テスト.txt")));
    }

    [Fact]
    public void Round_trip_through_our_own_compressor_preserves_cjk_names()
    {
        string source = Path.Combine(_directory, "源文件");
        Directory.CreateDirectory(source);
        File.WriteAllText(Path.Combine(source, "日本語のファイル.txt"), "hello", Encoding.UTF8);

        string archivePath = Temp("roundtrip.zip");
        var service = new ArchiveService();
        service.Compress([source], archivePath, new CompressOptions { Kind = ArchiveKind.Zip });

        using var info = service.Open(archivePath);

        // Our writer must set the UTF-8 flag; our reader must then trust it.
        Assert.True(info.Encoding.Trusted);
        Assert.Contains(info.Entries, e => e.Name.EndsWith("日本語のファイル.txt", StringComparison.Ordinal));
    }
}

public sealed class ArchivePathSafetyTests
{
    [Theory]
    [InlineData("../../evil.txt")]
    [InlineData("..\\..\\evil.txt")]
    [InlineData("/etc/passwd")]
    [InlineData("C:\\Windows\\System32\\evil.dll")]
    [InlineData("\\\\server\\share\\evil.txt")]
    public void Rejects_traversal_and_absolute_paths(string entryName)
    {
        Assert.False(ArchivePaths.TryNormalize(entryName, out _, out _));
    }

    [Theory]
    [InlineData("folder/file.txt", "folder\\file.txt")]
    [InlineData("a/b/c.bin", "a\\b\\c.bin")]
    public void Keeps_ordinary_relative_paths(string entryName, string expected)
    {
        Assert.True(ArchivePaths.TryNormalize(entryName, out string relative, out _));
        Assert.Equal(expected, relative);
    }

    [Fact]
    public void Sanitises_windows_hostile_names()
    {
        Assert.True(ArchivePaths.TryNormalize("bad:name?.txt", out string relative, out string? warning));
        Assert.DoesNotContain(':', relative);
        Assert.NotNull(warning);
    }

    [Fact]
    public void Neutralises_reserved_device_names()
    {
        Assert.True(ArchivePaths.TryNormalize("CON.txt", out string relative, out _));
        Assert.StartsWith("_", relative);
    }

    [Fact]
    public void CombineSafe_refuses_to_escape_the_root()
    {
        string root = Path.Combine(Path.GetTempPath(), "deeparc-root");
        Assert.Throws<IOException>(() => ArchivePaths.CombineSafe(root, "..\\outside.txt"));
    }
}

public sealed class PreviewTests
{
    [Fact]
    public void Detects_gbk_text_content()
    {
        byte[] gbk = Encoding.GetEncoding("gbk").GetBytes("这是一个中文文本文件，用于测试编码识别。");
        using var stream = new MemoryStream(gbk);

        var result = PreviewService.Create("readme.txt", stream, gbk.Length);

        Assert.Equal(PreviewKind.Text, result.Kind);
        Assert.Contains("这是一个中文文本文件", result.Text);
    }

    [Fact]
    public void Detects_utf8_text_content()
    {
        byte[] utf8 = Encoding.UTF8.GetBytes("日本語のテキストです。");
        using var stream = new MemoryStream(utf8);

        var result = PreviewService.Create("note.txt", stream, utf8.Length);

        Assert.Equal(PreviewKind.Text, result.Kind);
        Assert.Equal("日本語のテキストです。", result.Text);
    }

    [Fact]
    public void Falls_back_to_hex_for_binary()
    {
        byte[] binary = [0x4D, 0x5A, 0x00, 0x00, 0x03, 0x00, 0x00, 0x00, 0xFF, 0xFE, 0x01, 0x02];
        using var stream = new MemoryStream(binary);

        var result = PreviewService.Create("payload.bin", stream, binary.Length);

        Assert.Equal(PreviewKind.Hex, result.Kind);
        Assert.Contains("4D 5A 00 00", result.Text);
    }
}

public sealed class RiskHintTests
{
    [Fact]
    public void Flags_double_extension()
    {
        var entries = new List<ArchiveEntryInfo>
        {
            new() { Index = 0, Name = "invoice.pdf.exe", Size = 10, CompressedSize = 10 },
        };

        RiskHints.Annotate(entries);

        Assert.Contains("双扩展名", entries[0].RiskNote);
    }

    [Fact]
    public void Flags_right_to_left_override()
    {
        var entries = new List<ArchiveEntryInfo>
        {
            new() { Index = 0, Name = "photo\u202Egnp.exe", Size = 10, CompressedSize = 10 },
        };

        RiskHints.Annotate(entries);

        Assert.Contains("双向文本", entries[0].RiskNote);
    }

    [Fact]
    public void Flags_archive_bomb_ratio()
    {
        var entries = new List<ArchiveEntryInfo>
        {
            new() { Index = 0, Name = "bomb.bin", Size = 4_000_000_000, CompressedSize = 1_000 },
        };

        RiskHints.Annotate(entries);

        Assert.Contains("压缩比异常", entries[0].RiskNote);
    }

    [Fact]
    public void Leaves_ordinary_files_alone()
    {
        var entries = new List<ArchiveEntryInfo>
        {
            new() { Index = 0, Name = "photos/holiday.jpg", Size = 5_000_000, CompressedSize = 4_800_000 },
        };

        RiskHints.Annotate(entries);

        Assert.Null(entries[0].RiskNote);
    }
}
