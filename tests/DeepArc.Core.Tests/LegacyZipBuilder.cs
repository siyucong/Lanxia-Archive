using System.Text;

namespace DeepArc.Core.Tests;

/// <summary>
/// Builds a real ZIP archive whose entry names are arbitrary raw bytes with the
/// UTF-8 flag explicitly CLEAR - i.e. exactly what a Chinese or Japanese Windows
/// machine produces, and exactly the input that makes 7z.dll produce mojibake.
///
/// Writing it by hand (rather than via System.IO.Compression, which always writes
/// UTF-8) is the only way to get this test input, and it keeps the test
/// self-contained instead of depending on a checked-in binary fixture.
/// </summary>
internal static class LegacyZipBuilder
{
    static LegacyZipBuilder() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

    public static void Write(string path, string codec, params string[] entryNames)
        => Write(path, entryNames.Select(n => (Encoding.GetEncoding(codec).GetBytes(n), n)).ToArray());

    public static void Write(string path, params (byte[] RawName, string Content)[] entries)
    {
        using var stream = new FileStream(path, FileMode.Create, FileAccess.Write);
        using var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true);

        var offsets = new List<(byte[] RawName, uint Crc, uint Size, long Offset)>();

        foreach (var (rawName, content) in entries)
        {
            byte[] data = Encoding.UTF8.GetBytes(content);
            uint crc = Crc32Of(data);

            long offset = stream.Position;
            offsets.Add((rawName, crc, (uint)data.Length, offset));

            writer.Write(0x04034B50u);       // local file header
            writer.Write((ushort)20);        // version needed
            writer.Write((ushort)0x0000);    // flags: UTF-8 bit deliberately NOT set
            writer.Write((ushort)0);         // method: stored
            writer.Write((ushort)0);         // mod time
            writer.Write((ushort)0);         // mod date
            writer.Write(crc);
            writer.Write((uint)data.Length); // compressed size
            writer.Write((uint)data.Length); // uncompressed size
            writer.Write((ushort)rawName.Length);
            writer.Write((ushort)0);         // extra length
            writer.Write(rawName);
            writer.Write(data);
        }

        long centralStart = stream.Position;

        foreach (var (rawName, crc, size, offset) in offsets)
        {
            writer.Write(0x02014B50u);       // central directory header
            writer.Write((ushort)20);        // version made by
            writer.Write((ushort)20);        // version needed
            writer.Write((ushort)0x0000);    // flags
            writer.Write((ushort)0);         // method
            writer.Write((ushort)0);         // mod time
            writer.Write((ushort)0);         // mod date
            writer.Write(crc);
            writer.Write(size);
            writer.Write(size);
            writer.Write((ushort)rawName.Length);
            writer.Write((ushort)0);         // extra length
            writer.Write((ushort)0);         // comment length
            writer.Write((ushort)0);         // disk number start
            writer.Write((ushort)0);         // internal attributes
            writer.Write((uint)0);           // external attributes
            writer.Write((uint)offset);
            writer.Write(rawName);
        }

        long centralSize = stream.Position - centralStart;

        writer.Write(0x06054B50u);           // end of central directory
        writer.Write((ushort)0);
        writer.Write((ushort)0);
        writer.Write((ushort)offsets.Count);
        writer.Write((ushort)offsets.Count);
        writer.Write((uint)centralSize);
        writer.Write((uint)centralStart);
        writer.Write((ushort)0);

        writer.Flush();
    }

    private static uint Crc32Of(byte[] data)
    {
        uint[] table = new uint[256];
        for (uint i = 0; i < 256; i++)
        {
            uint c = i;
            for (int k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
            table[i] = c;
        }

        uint crc = 0xFFFFFFFFu;
        foreach (byte b in data) crc = table[(crc ^ b) & 0xFF] ^ (crc >> 8);
        return crc ^ 0xFFFFFFFFu;
    }
}
