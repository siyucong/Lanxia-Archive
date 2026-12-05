using System.Text;
using DeepArc.Core.Archives;
using Xunit;

namespace DeepArc.Core.Tests;

/// <summary>
/// Decides whether 7z.dll can be used to CREATE zips.
///
/// Our own writer exists only because SharpCompress did not set general-purpose bit 11 for
/// CJK names. 7z.dll's own Zip handler is faster and compresses better than .NET's
/// DeflateStream, so if it sets the flag correctly we can hand ZIP creation to it and keep
/// our writer as a fallback.
///
/// The research notes said 7-Zip "writes CodePage 437 by default but uses UTF-8 and the
/// language encoding flag when writing entries that cannot be encoded as CodePage 437".
/// This test checks that claim against the real DLL rather than trusting the note.
/// </summary>
public sealed class SevenZipZipWriterProbe
{
    private static string MakeSource()
    {
        string root = Path.Combine(Path.GetTempPath(), "deeparc-probe-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(root, "日本語資料"));
        Directory.CreateDirectory(Path.Combine(root, "简体资料"));

        var utf8 = new UTF8Encoding(false);
        File.WriteAllText(Path.Combine(root, "日本語資料", "日本語のファイル.txt"), new string('あ', 500), utf8);
        File.WriteAllText(Path.Combine(root, "日本語資料", "テストデータ.csv"), "a,b,c\n1,2,3\n", utf8);
        File.WriteAllText(Path.Combine(root, "简体资料", "中文测试.txt"), new string('中', 500), utf8);
        File.WriteAllText(Path.Combine(root, "简体资料", "繁體測試.md"), "# 繁體\n", utf8);
        File.WriteAllText(Path.Combine(root, "ascii-only.txt"), "plain ascii\n", utf8);

        return root;
    }

    [Fact]
    public void Report_what_7z_dll_produces_for_cjk_names()
    {
        string root = MakeSource();

        try
        {
            var files = Directory.GetFiles(root, "*", SearchOption.AllDirectories)
                .OrderBy(f => f, StringComparer.Ordinal)
                .ToList();

            var map = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var f in files)
            {
                string rel = Path.GetRelativePath(root, f).Replace('\\', '/');
                map[rel] = f;
            }

            string archivePath = Path.Combine(root, "by7zdll.zip");
            var compressor = new SharpSevenZip.SharpSevenZipCompressor
            {
                ArchiveFormat = SharpSevenZip.OutArchiveFormat.Zip,
            };
            compressor.CompressFileDictionary(map, archivePath, string.Empty);

            // ---- inspect bit 11 straight out of the central directory ----
            byte[] bytes = File.ReadAllBytes(archivePath);
            var flagReport = new List<string>();
            int index = 0;

            while (true)
            {
                index = FindCentralHeader(bytes, index);
                if (index < 0) break;

                ushort flags = BitConverter.ToUInt16(bytes, index + 8);
                int nameLen = BitConverter.ToUInt16(bytes, index + 28);
                byte[] rawName = bytes[(index + 46)..(index + 46 + nameLen)];
                bool utf8Flag = (flags & 0x0800) != 0;
                bool nonAscii = rawName.Any(b => b >= 0x80);

                flagReport.Add($"utf8flag={utf8Flag,-5} nonAscii={nonAscii,-5} raw={Encoding.Latin1.GetString(rawName)}");
                index += 4;
            }

            // ---- and what our reader makes of it ----
            var service = new ArchiveService();
            using var info = service.Open(archivePath);
            var names = info.Entries.Select(e => e.Name).OrderBy(n => n, StringComparer.Ordinal).ToList();

            string[] expected =
            [
                "ascii-only.txt",
                "日本語資料/テストデータ.csv",
                "日本語資料/日本語のファイル.txt",
                "简体资料/中文测试.txt",
                "简体资料/繁體測試.md",
            ];

            var report = new StringBuilder();
            report.AppendLine("7z.dll ZIP 中央目录标志位:");
            foreach (var line in flagReport) report.AppendLine("  " + line);
            report.AppendLine("我们读出的名字:");
            foreach (var n in names) report.AppendLine("  " + n);
            report.AppendLine("编码判定: " + info.Encoding.DisplayName + " trusted=" + info.Encoding.Trusted);

            // 7z.dll DOES write the names in bytes our resolver can recover - so the archive
            // is readable here. But it writes them in the machine's ANSI code page (GBK on
            // this box) and leaves general-purpose bit 11 CLEAR, which means the archive is
            // not portable: on a Japanese or Traditional-Chinese Windows the same bytes
            // decode to mojibake.
            //
            // That is exactly the failure this project exists to fix, so ZIP creation must
            // stay with our own writer even though 7z.dll's deflate is faster and smaller.
            // These assertions pin the finding down so nobody "optimises" it away later.
            bool namesOk = names.SequenceEqual(expected.OrderBy(n => n, StringComparer.Ordinal));
            report.AppendLine("名字全部正确: " + namesOk);

            Assert.True(namesOk, "our reader should still recover the names\n" + report);

            // the actual reason we cannot use 7z.dll for zip creation:
            Assert.All(flagReport, line =>
                Assert.Contains("utf8flag=False", line));

            // and the flag really is missing for the non-ASCII entries, not just unused
            Assert.Contains(flagReport, line => line.Contains("utf8flag=False") && line.Contains("nonAscii=True"));
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch { }
        }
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
