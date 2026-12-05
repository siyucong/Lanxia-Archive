using System.Text;
using DeepArc.Core.Archives;
using Xunit;

namespace DeepArc.Core.Tests;

/// <summary>
/// ZIP archives should carry explicit directory entries (names ending in "/"), not just the
/// files. Without them:
///   * the folder list in any tool is empty - folders are only implied by file paths, which
///     made our own UI show every file flattened into one list;
///   * an EMPTY folder disappears from the archive completely.
/// </summary>
public sealed class DirectoryEntryTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "deeparc-dirs-" + Guid.NewGuid().ToString("N"));

    public DirectoryEntryTests() => Directory.CreateDirectory(_directory);

    public void Dispose()
    {
        try { Directory.Delete(_directory, recursive: true); } catch { }
    }

    private string BuildTree()
    {
        string root = Path.Combine(_directory, "資料");
        Directory.CreateDirectory(Path.Combine(root, "子文件夾", "更深一層"));
        Directory.CreateDirectory(Path.Combine(root, "另一目錄"));
        Directory.CreateDirectory(Path.Combine(root, "空文件夾"));          // deliberately empty

        var utf8 = new UTF8Encoding(false);
        File.WriteAllText(Path.Combine(root, "根文件.txt"), "root", utf8);
        File.WriteAllText(Path.Combine(root, "子文件夾", "中層.txt"), "mid", utf8);
        File.WriteAllText(Path.Combine(root, "子文件夾", "更深一層", "深層.txt"), "deep", utf8);
        File.WriteAllText(Path.Combine(root, "另一目錄", "其他.txt"), "other", utf8);

        return root;
    }

    [Fact]
    public void Zip_contains_directory_entries()
    {
        string root = BuildTree();
        string archivePath = Path.Combine(_directory, "dirs.zip");

        var service = new ArchiveService();
        service.Compress([root], archivePath, new CompressOptions { Kind = ArchiveKind.Zip });

        using var info = service.Open(archivePath);

        var folders = info.Entries.Where(e => e.IsDirectory).Select(e => e.Name.Replace('\\', '/')).ToList();

        Assert.Contains("資料/", folders);
        Assert.Contains("資料/子文件夾/", folders);
        Assert.Contains("資料/子文件夾/更深一層/", folders);
        Assert.Contains("資料/另一目錄/", folders);
        // the whole point: an empty folder has no file to imply it
        Assert.Contains("資料/空文件夾/", folders);

        Assert.Equal(4, info.Entries.Count(e => !e.IsDirectory));
    }

    [Fact]
    public void Empty_folder_survives_extraction()
    {
        string root = BuildTree();
        string archivePath = Path.Combine(_directory, "empty-folder.zip");

        var service = new ArchiveService();
        service.Compress([root], archivePath, new CompressOptions { Kind = ArchiveKind.Zip });

        using var info = service.Open(archivePath);
        string destination = Path.Combine(_directory, "out");
        var report = service.Extract(info, destination);

        Assert.Equal(4, report.Written);
        Assert.True(Directory.Exists(Path.Combine(destination, "資料", "空文件夾")),
            "the empty folder should have been recreated");
        Assert.Empty(Directory.GetFileSystemEntries(Path.Combine(destination, "資料", "空文件夾")));
    }

    [Fact]
    public void Directory_entries_are_marked_with_the_dos_directory_attribute()
    {
        // Tools other than ours (Explorer, 7-Zip) rely on the 0x10 attribute in the low byte
        // of the external attributes as well as the trailing slash.
        string root = BuildTree();
        string archivePath = Path.Combine(_directory, "attrs.zip");

        var service = new ArchiveService();
        service.Compress([root], archivePath, new CompressOptions { Kind = ArchiveKind.Zip });

        byte[] bytes = File.ReadAllBytes(archivePath);
        int index = 0;
        int directories = 0;

        while ((index = FindCentralHeader(bytes, index)) >= 0)
        {
            int nameLen = BitConverter.ToUInt16(bytes, index + 28);
            byte[] name = bytes[(index + 46)..(index + 46 + nameLen)];
            uint externalAttributes = BitConverter.ToUInt32(bytes, index + 38);

            bool nameSaysDirectory = name.Length > 0 && name[^1] == (byte)'/';
            bool attributeSaysDirectory = (externalAttributes & 0x10) != 0;

            Assert.Equal(nameSaysDirectory, attributeSaysDirectory);
            if (nameSaysDirectory) directories++;

            index += 4;
        }

        Assert.Equal(5, directories);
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

    [Fact]
    public void Sequential_and_parallel_writes_agree_with_directory_entries()
    {
        string root = BuildTree();

        var sources = new List<Zip.ZipSource>
        {
            Zip.ZipSource.FromDirectory(root, "資料"),
            Zip.ZipSource.FromFile(Path.Combine(root, "根文件.txt"), "資料/根文件.txt"),
            Zip.ZipSource.FromDirectory(Path.Combine(root, "空文件夾"), "資料/空文件夾"),
        };

        var stamp = new DateTime(2024, 5, 6, 7, 8, 10);
        sources = sources.Select(s => s with { Modified = stamp }).ToList();

        string a = Path.Combine(_directory, "seq.zip");
        string b = Path.Combine(_directory, "par.zip");

        using (var output = File.Create(a))
            Zip.ZipWriterEx.Write(output, sources, System.IO.Compression.CompressionLevel.Optimal, 1);
        using (var output = File.Create(b))
            Zip.ZipWriterEx.Write(output, sources, System.IO.Compression.CompressionLevel.Optimal, 8);

        Assert.Equal(File.ReadAllBytes(a), File.ReadAllBytes(b));
    }
}
