using System.Text;
using DeepArc.Core.Archives;
using DeepArc.Core.Zip;
using Xunit;

namespace DeepArc.Core.Tests;

/// <summary>
/// Tests for the hand-rolled slice-by-8 CRC-32. It is easy to get a table-driven CRC
/// subtly wrong, and a wrong checksum produces archives that fail integrity checking in
/// every other tool while still looking fine to us (our reader does not verify it).
/// </summary>
public sealed class Crc32Tests
{
    [Fact]
    public void Matches_the_standard_check_value()
    {
        // The canonical CRC-32/ISO-HDLC check value for "123456789".
        uint crc = Crc32Slicing.Compute(Encoding.ASCII.GetBytes("123456789"));
        Assert.Equal(0xCBF43926u, crc);
    }

    [Theory]
    [InlineData("")]
    [InlineData("a")]
    [InlineData("hello world")]
    [InlineData("The quick brown fox jumps over the lazy dog")]
    public void Empty_and_short_inputs_are_stable(string input)
    {
        byte[] data = Encoding.ASCII.GetBytes(input);
        uint once = Crc32Slicing.Compute(data);
        uint twice = Crc32Slicing.Compute(data);
        Assert.Equal(once, twice);

        // sanity anchors for the two well-known strings
        if (input == "a") Assert.Equal(0xE8B7BE43u, once);
        if (input == "hello world") Assert.Equal(0x0D4A1185u, once);
    }

    [Fact]
    public void Incremental_appends_equal_a_single_pass()
    {
        // The writer feeds data in 64 KB chunks, so the slice-by-8 path must agree with a
        // one-shot computation regardless of where the chunk boundaries fall - including
        // boundaries that are not a multiple of 8, which is the easy thing to get wrong.
        var random = new Random(12345);
        byte[] data = new byte[100_000];
        random.NextBytes(data);

        uint whole = Crc32Slicing.Compute(data);

        foreach (int chunkSize in new[] { 1, 3, 7, 8, 9, 4096, 65_536 })
        {
            var crc = new Crc32Slicing();
            for (int offset = 0; offset < data.Length; offset += chunkSize)
            {
                int count = Math.Min(chunkSize, data.Length - offset);
                crc.Append(data.AsSpan(offset, count));
            }

            Assert.Equal(whole, crc.Value);
        }
    }

    [Fact]
    public void Archives_we_write_carry_a_crc_that_an_independent_implementation_agrees_with()
    {
        // Read the CRC field straight out of the local file header and compare it with a
        // straightforward bitwise CRC computed independently in the test.
        string directory = Path.Combine(Path.GetTempPath(), "deeparc-crc-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);

        try
        {
            string payload = Path.Combine(directory, "payload.txt");
            byte[] content = Encoding.UTF8.GetBytes("CRC check payload — 中文与日本語も。\n");
            File.WriteAllBytes(payload, content);

            string archivePath = Path.Combine(directory, "crc.zip");
            var service = new ArchiveService();
            service.Compress([payload], archivePath, new CompressOptions { Kind = ArchiveKind.Zip });

            byte[] bytes = File.ReadAllBytes(archivePath);
            Assert.Equal(0x04034B50u, BitConverter.ToUInt32(bytes, 0));   // local header

            uint stored = BitConverter.ToUInt32(bytes, 14);
            uint expected = IndependentCrc32(content);

            Assert.Equal(expected, stored);
        }
        finally
        {
            try { Directory.Delete(directory, recursive: true); } catch { }
        }
    }

    /// <summary>Deliberately naive bitwise CRC-32, written differently from the production one.</summary>
    private static uint IndependentCrc32(byte[] data)
    {
        uint crc = 0xFFFFFFFFu;
        foreach (byte b in data)
        {
            crc ^= b;
            for (int bit = 0; bit < 8; bit++)
                crc = (crc & 1) != 0 ? (crc >> 1) ^ 0xEDB88320u : crc >> 1;
        }
        return crc ^ 0xFFFFFFFFu;
    }
}

/// <summary>
/// The parallel writer must produce byte-identical output to the sequential path; only the
/// speed should differ. Any ordering or buffering mistake shows up here.
/// </summary>
public sealed class ParallelZipWriterTests
{
    private static string BuildTree(int fileCount, int sizeBytes)
    {
        string root = Path.Combine(Path.GetTempPath(), "deeparc-par-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);

        var random = new Random(999);
        for (int i = 0; i < fileCount; i++)
        {
            var data = new byte[sizeBytes];
            random.NextBytes(data);
            File.WriteAllBytes(Path.Combine(root, $"file{i:000}.bin"), data);
        }

        return root;
    }

    [Fact]
    public void Parallel_and_sequential_writes_produce_identical_archives()
    {
        string root = BuildTree(fileCount: 40, sizeBytes: 8192);
        string directory = Path.GetDirectoryName(root)!;

        try
        {
            var sources = Directory.GetFiles(root)
                .OrderBy(f => f, StringComparer.Ordinal)
                .Select(f => ZipSource.FromFile(f, Path.GetFileName(f)))
                .ToList();

            // Fixed timestamps so the two outputs differ only by compression strategy.
            var stamp = new DateTime(2024, 1, 2, 3, 4, 6);
            sources = sources.Select(s => s with { Modified = stamp }).ToList();

            string sequentialPath = Path.Combine(directory, "seq.zip");
            string parallelPath = Path.Combine(directory, "par.zip");

            using (var output = File.Create(sequentialPath))
                ZipWriterEx.Write(output, sources, System.IO.Compression.CompressionLevel.Optimal, maxParallelism: 1);

            using (var output = File.Create(parallelPath))
                ZipWriterEx.Write(output, sources, System.IO.Compression.CompressionLevel.Optimal, maxParallelism: 8);

            byte[] sequential = File.ReadAllBytes(sequentialPath);
            byte[] parallel = File.ReadAllBytes(parallelPath);

            Assert.Equal(sequential.Length, parallel.Length);
            Assert.Equal(sequential, parallel);
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch { }
        }
    }

    [Fact]
    public void Zero_byte_entries_are_stored_rather_than_deflated()
    {
        // Regression test for a bug that 7-Zip found and our own reader did not.
        //
        // .NET's DeflateStream emits nothing at all for empty input, but a valid empty
        // deflate stream is two bytes (03 00). Declaring method 8 with a zero-length
        // payload produced archives that 7-Zip rejected with "Data Error : ..." - and our
        // reader was happy, because inflating zero bytes simply yields zero bytes.
        //
        // An empty entry must therefore be STORED (method 0) with CRC 0.
        string directory = Path.Combine(Path.GetTempPath(), "deeparc-empty-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);

        try
        {
            string empty = Path.Combine(directory, "empty.txt");
            string normal = Path.Combine(directory, "normal.txt");
            File.WriteAllBytes(empty, []);
            File.WriteAllText(normal, new string('x', 5000));

            var sources = new List<ZipSource>
            {
                ZipSource.FromFile(empty, "empty.txt"),
                ZipSource.FromFile(normal, "normal.txt"),
            };

            foreach (int threads in new[] { 1, 8 })
            {
                string archivePath = Path.Combine(directory, $"empty-t{threads}.zip");
                using (var output = File.Create(archivePath))
                    ZipWriterEx.Write(output, sources, System.IO.Compression.CompressionLevel.Optimal, threads);

                byte[] bytes = File.ReadAllBytes(archivePath);

                // first local header belongs to the empty entry
                Assert.Equal(0x04034B50u, BitConverter.ToUInt32(bytes, 0));
                ushort method = BitConverter.ToUInt16(bytes, 8);
                uint crc = BitConverter.ToUInt32(bytes, 14);
                uint compressedSize = BitConverter.ToUInt32(bytes, 18);
                uint uncompressedSize = BitConverter.ToUInt32(bytes, 22);

                Assert.Equal(0, method);              // stored, not deflated
                Assert.Equal(0u, crc);                // CRC-32 of empty input is 0
                Assert.Equal(0u, compressedSize);
                Assert.Equal(0u, uncompressedSize);

                // and it still reads back
                var service = new ArchiveService();
                using var info = service.Open(archivePath);
                var emptyEntry = info.Entries.Single(e => e.Name == "empty.txt");
                Assert.Equal(0, emptyEntry.Size);

                using var stream = info.OpenEntry(emptyEntry.Index);
                Assert.Equal(-1, stream.ReadByte());   // immediately at end of stream
            }
        }
        finally
        {
            try { Directory.Delete(directory, recursive: true); } catch { }
        }
    }

    [Fact]
    public void Parallel_write_round_trips_through_the_reader()
    {
        string root = BuildTree(fileCount: 25, sizeBytes: 4096);

        try
        {
            var sources = Directory.GetFiles(root)
                .OrderBy(f => f, StringComparer.Ordinal)
                .Select(f => ZipSource.FromFile(f, Path.GetFileName(f)))
                .ToList();

            string archivePath = Path.Combine(root, "roundtrip.zip");
            using (var output = File.Create(archivePath))
                ZipWriterEx.Write(output, sources, System.IO.Compression.CompressionLevel.Optimal, maxParallelism: 8);

            var service = new ArchiveService();
            using var info = service.Open(archivePath);

            Assert.Equal(25, info.Entries.Count);

            string destination = Path.Combine(root, "out");
            var report = service.Extract(info, destination);

            Assert.Equal(25, report.Written);
            Assert.Equal(0, report.Failed);

            // spot-check one file's bytes survived the parallel path intact
            string sample = Path.Combine(root, "file000.bin");
            byte[] expected = File.ReadAllBytes(sample);
            byte[] actual = File.ReadAllBytes(Path.Combine(destination, "file000.bin"));
            Assert.Equal(expected, actual);
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch { }
        }
    }
}
