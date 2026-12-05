using System.Text;
using DeepArc.Core.Archives;
using Xunit;

namespace DeepArc.Core.Tests;

/// <summary>
/// Integration tests for the non-ZIP paths: the managed reader, the 7z.dll fallback
/// and password-protected archives. These are the parts that delegate to a third
/// party, so they are the ones most likely to break on a dependency upgrade.
/// </summary>
public sealed class FormatTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "deeparc-formats-" + Guid.NewGuid().ToString("N"));
    private readonly ArchiveService _service = new();

    public FormatTests() => Directory.CreateDirectory(_directory);

    public void Dispose()
    {
        try { Directory.Delete(_directory, recursive: true); } catch { }
    }

    private string SeedSources()
    {
        string source = Path.Combine(_directory, "资料");
        Directory.CreateDirectory(Path.Combine(source, "子目录"));
        File.WriteAllText(Path.Combine(source, "中文说明.txt"), "简体中文内容", new UTF8Encoding(false));
        File.WriteAllText(Path.Combine(source, "子目录", "日本語.txt"), "日本語の内容", new UTF8Encoding(false));
        return source;
    }

    [Theory]
    [InlineData(ArchiveKind.Zip, ".zip")]
    [InlineData(ArchiveKind.SevenZip, ".7z")]
    public void Integrity_check_passes_for_valid_archives(ArchiveKind kind, string extension)
    {
        string archivePath = Path.Combine(_directory, "valid" + extension);
        _service.Compress([SeedSources()], archivePath, new CompressOptions { Kind = kind });

        Assert.True(_service.CheckIntegrity(archivePath));
    }

    [Fact]
    public void Integrity_check_rejects_a_zip_with_corrupted_file_data()
    {
        string source = Path.Combine(_directory, "entry.txt");
        string archivePath = Path.Combine(_directory, "corrupted.zip");
        const string content = "The stored entry is still readable after corruption.";
        File.WriteAllText(source, content);
        _service.Compress([source], archivePath, new CompressOptions { CompressionLevel = 0 });

        byte[] bytes = File.ReadAllBytes(archivePath);
        int offset = bytes.AsSpan().IndexOf(Encoding.UTF8.GetBytes(content));
        Assert.True(offset >= 0);
        bytes[offset] ^= 1;
        File.WriteAllBytes(archivePath, bytes);

        using var archive = _service.Open(archivePath);
        Assert.Single(archive.Entries);
        Assert.False(_service.CheckIntegrity(archivePath));
    }

    [Fact]
    public void Integrity_check_requires_the_correct_password_for_an_encrypted_zip()
    {
        string archivePath = Path.Combine(_directory, "encrypted.zip");
        const string password = "correct horse";
        _service.Compress([SeedSources()], archivePath, new CompressOptions { Password = password });

        Assert.True(_service.CheckIntegrity(archivePath, password));
        Assert.False(_service.CheckIntegrity(archivePath, "wrong password"));
    }

    [Fact]
    public void SevenZip_round_trip_preserves_names_and_content()
    {
        string source = SeedSources();
        string archivePath = Path.Combine(_directory, "test.7z");

        _service.Compress([source], archivePath, new CompressOptions { Kind = ArchiveKind.SevenZip });

        Assert.True(File.Exists(archivePath));
        Assert.Equal(ArchiveKind.SevenZip, ArchiveService.DetectKind(archivePath));

        using var info = _service.Open(archivePath);
        Assert.Equal(2, info.Entries.Count(e => !e.IsDirectory));
        Assert.Contains(info.Entries, e => e.Name.EndsWith("中文说明.txt", StringComparison.Ordinal));
        Assert.Contains(info.Entries, e => e.Name.EndsWith("日本語.txt", StringComparison.Ordinal));

        string destination = Path.Combine(_directory, "out7z");
        var report = _service.Extract(info, destination);

        Assert.Equal(2, report.Written);
        Assert.Equal(0, report.Failed);
        Assert.Equal("日本語の内容", File.ReadAllText(Path.Combine(destination, "资料", "子目录", "日本語.txt")));
    }

    [Fact]
    public void Zip_round_trip_preserves_names_and_content()
    {
        string source = SeedSources();
        string archivePath = Path.Combine(_directory, "test.zip");

        _service.Compress([source], archivePath, new CompressOptions { Kind = ArchiveKind.Zip });

        using var info = _service.Open(archivePath);
        string destination = Path.Combine(_directory, "outzip");
        var report = _service.Extract(info, destination);

        Assert.Equal(2, report.Written);
        Assert.Equal("简体中文内容", File.ReadAllText(Path.Combine(destination, "资料", "中文说明.txt")));
    }

    [Fact]
    public void Our_zip_writer_sets_the_utf8_flag()
    {
        string source = SeedSources();
        string archivePath = Path.Combine(_directory, "utf8flag.zip");

        _service.Compress([source], archivePath, new CompressOptions { Kind = ArchiveKind.Zip });

        // Read bit 11 straight out of the central directory - no heuristics involved.
        byte[] bytes = File.ReadAllBytes(archivePath);
        int index = 0;
        int flagged = 0, total = 0;

        while ((index = FindCentralHeader(bytes, index)) >= 0)
        {
            ushort flags = BitConverter.ToUInt16(bytes, index + 8);
            if ((flags & 0x0800) != 0) flagged++;
            total++;
            index += 4;
        }

        Assert.True(total >= 2, $"expected at least 2 central-directory entries, found {total}");
        Assert.Equal(total, flagged);
    }

    [Fact]
    public void Encrypted_zip_can_be_listed_and_extracted_with_the_password()
    {
        string source = SeedSources();
        string archivePath = Path.Combine(_directory, "secret.zip");

        _service.Compress([source], archivePath, new CompressOptions
        {
            Kind = ArchiveKind.Zip,
            Password = "correct horse",
        });

        using var info = _service.Open(archivePath, password: "correct horse");

        string dump = string.Join(" | ", info.Entries.Select(e =>
            $"name='{e.Name}' dir={e.IsDirectory} enc={e.IsEncrypted} size={e.Size} packed={e.CompressedSize} src={e.NameSource}"));

        Assert.True(info.HasEncryptedEntries, "no entry reported as encrypted. " + dump);
        Assert.True(info.Entries.Count(e => !e.IsDirectory) == 2, "expected 2 files. " + dump);

        string destination = Path.Combine(_directory, "outsecret");
        var report = _service.Extract(info, destination);

        Assert.True(report.Written == 2, $"written={report.Written} skipped={report.Skipped} failed={report.Failed} :: " +
                                         string.Join(" ;; ", report.Messages));
        Assert.Equal(0, report.Failed);
    }

    private static int FindCentralHeader(byte[] data, int start)
    {
        for (int i = start; i <= data.Length - 4; i++)
        {
            if (data[i] == 0x50 && data[i + 1] == 0x4B && data[i + 2] == 0x01 && data[i + 3] == 0x02)
                return i;
        }
        return -1;
    }
}

/// <summary>
/// Bare compression streams store neither a filename nor an uncompressed size.
/// Regression tests for the bugs that caused: extraction used to write a file called
/// literally "[no name]", and the size column reported a confident "0 B".
/// </summary>
public sealed class StreamEntryNameTests
{
    [Theory]
    [InlineData("photos.tar.bz2", "photos.tar")]
    [InlineData("photos.tar.gz", "photos.tar")]
    [InlineData("photos.tar.xz", "photos.tar")]
    [InlineData("photos.tar.zst", "photos.tar")]
    [InlineData("archive.tgz", "archive.tar")]
    [InlineData("archive.tbz2", "archive.tar")]
    [InlineData("data.xz", "data")]
    [InlineData("backup.bz2", "backup")]
    [InlineData("noextension", "noextension.out")]
    [InlineData(@"C:\some\dir\report.tar.bz2", "report.tar")]
    public void Derives_the_output_name_from_the_container(string input, string expected)
        => Assert.Equal(expected, ArchiveService.DeriveStreamEntryName(input));

    [Fact]
    public void Bzip2_archive_reports_a_derived_name_and_an_unknown_size()
    {
        // Build a real .tar.bz2 so the test exercises the actual 7-Zip-independent path.
        string directory = Path.Combine(Path.GetTempPath(), "deeparc-stream-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);

        try
        {
            string inner = Path.Combine(directory, "payload.tar");
            File.WriteAllBytes(inner, new byte[4096]);

            string archivePath = Path.Combine(directory, "payload.tar.bz2");
            CreateBZip2(inner, archivePath);

            var service = new ArchiveService();
            using var info = service.Open(archivePath);

            var entry = info.Entries.Single();
            Assert.Equal("payload.tar", entry.Name);
            Assert.False(entry.IsSizeKnown);
            Assert.Equal("未知", entry.SizeText);

            // And extraction must write a file with that derived name, not "[no name]".
            string destination = Path.Combine(directory, "out");
            var report = service.Extract(info, destination);

            Assert.Equal(1, report.Written);
            Assert.True(File.Exists(Path.Combine(destination, "payload.tar")),
                "expected payload.tar, got: " + string.Join(", ", Directory.GetFiles(destination).Select(Path.GetFileName)));
        }
        finally
        {
            try { Directory.Delete(directory, recursive: true); } catch { }
        }
    }

    /// <summary>Wraps a file in bzip2 through 7z.dll, so the test needs no external CLI.</summary>
    private static void CreateBZip2(string sourcePath, string destinationPath)
    {
        var compressor = new SharpSevenZip.SharpSevenZipCompressor
        {
            ArchiveFormat = SharpSevenZip.OutArchiveFormat.BZip2,
        };
        compressor.CompressFiles(destinationPath, sourcePath);
    }
}
