using System.Buffers.Binary;
using System.Text;
using DeepArc.Core.Preview;
using Xunit;

namespace DeepArc.Core.Tests;

/// <summary>
/// Tests for byte-level file type identification.
///
/// The point of this code is that extensions lie, so the important cases are the ones where
/// the name and the content disagree - and the dimensions, which are the difference between
/// "PNG 图片" and something the user can actually act on.
/// </summary>
public sealed class FileTypeDetectorTests
{
    private static byte[] Png(int width, int height)
    {
        var data = new byte[32];
        byte[] signature = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];
        signature.CopyTo(data, 0);

        BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(8), 13);          // IHDR length
        Encoding.ASCII.GetBytes("IHDR").CopyTo(data, 12);
        BinaryPrimitives.WriteInt32BigEndian(data.AsSpan(16), width);
        BinaryPrimitives.WriteInt32BigEndian(data.AsSpan(20), height);

        return data;
    }

    /// <summary>JPEG: SOI, an APP0 segment, then an SOF0 frame header carrying the size.</summary>
    private static byte[] Jpeg(int width, int height)
    {
        var data = new List<byte> { 0xFF, 0xD8 };

        // APP0, length 16 (length includes the two length bytes)
        data.AddRange([0xFF, 0xE0, 0x00, 0x10]);
        data.AddRange(Encoding.ASCII.GetBytes("JFIF\0"));
        data.AddRange(new byte[9]);

        // SOF0, length 17
        data.AddRange([0xFF, 0xC0, 0x00, 0x11, 0x08]);
        data.Add((byte)(height >> 8)); data.Add((byte)(height & 0xFF));
        data.Add((byte)(width >> 8)); data.Add((byte)(width & 0xFF));
        data.AddRange(new byte[8]);

        return [.. data];
    }

    [Fact]
    public void Reads_png_dimensions()
    {
        var type = FileTypeDetector.Detect(Png(1920, 1080), "photo.png");

        Assert.Equal("PNG 图片", type.FriendlyName);
        Assert.Equal(FileCategory.Image, type.Category);
        Assert.Equal(1920, type.ImageWidth);
        Assert.Equal(1080, type.ImageHeight);
        Assert.Contains("1920 × 1080", type.Display);
    }

    [Fact]
    public void Reads_jpeg_dimensions_by_walking_the_marker_chain()
    {
        var type = FileTypeDetector.Detect(Jpeg(800, 600), "photo.jpg");

        Assert.Equal("JPEG 图片", type.FriendlyName);
        Assert.Equal(800, type.ImageWidth);
        Assert.Equal(600, type.ImageHeight);
    }

    [Fact]
    public void Reads_gif_dimensions()
    {
        var data = new byte[16];
        Encoding.ASCII.GetBytes("GIF89a").CopyTo(data, 0);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(6), 320);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(8), 240);

        var type = FileTypeDetector.Detect(data, "anim.gif");

        Assert.Equal("GIF 动图/图片", type.FriendlyName);
        Assert.Equal(320, type.ImageWidth);
        Assert.Equal(240, type.ImageHeight);
    }

    [Theory]
    [InlineData(new byte[] { 0x50, 0x4B, 0x03, 0x04, 0x14, 0x00 }, "a.zip", "ZIP 压缩包")]
    [InlineData(new byte[] { 0x25, 0x50, 0x44, 0x46, 0x2D, 0x31 }, "a.pdf", "PDF 文档")]
    [InlineData(new byte[] { 0x4D, 0x5A, 0x90, 0x00 }, "a.exe", "Windows 可执行文件")]
    [InlineData(new byte[] { 0x37, 0x7A, 0xBC, 0xAF, 0x27, 0x1C }, "a.7z", "7-Zip 压缩包")]
    [InlineData(new byte[] { 0x52, 0x61, 0x72, 0x21, 0x1A, 0x07 }, "a.rar", "RAR 压缩包")]
    [InlineData(new byte[] { 0x1F, 0x8B, 0x08 }, "a.gz", "GZip 压缩流")]
    [InlineData(new byte[] { 0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1 }, "a.doc", "Word 文档 (旧版)")]
    [InlineData(new byte[] { 0x7F, 0x45, 0x4C, 0x46 }, "a.bin", "Linux 可执行文件")]
    [InlineData(new byte[] { 0x42, 0x4D, 0x00, 0x00, 0x00, 0x00,
                             0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00,
                             0x00, 0x00, 0x00, 0x00,
                             0x40, 0x01, 0x00, 0x00, 0xF0, 0x00, 0x00, 0x00 }, "a.bmp", "BMP 位图")]
    public void Identifies_common_container_formats(byte[] head, string fileName, string expected)
    {
        var type = FileTypeDetector.Detect(head, fileName);
        Assert.Equal(expected, type.FriendlyName);
    }

    [Fact]
    public void Distinguishes_ooxml_from_plain_zip()
    {
        // .docx is a ZIP whose entries live under word/ - that is how we tell them apart,
        // since the first bytes are identical.
        var docx = new List<byte> { 0x50, 0x4B, 0x03, 0x04 };
        docx.AddRange(Encoding.ASCII.GetBytes("[Content_Types].xml"));
        docx.AddRange(new byte[20]);
        docx.AddRange(Encoding.ASCII.GetBytes("word/document.xml"));

        var type = FileTypeDetector.Detect([.. docx], "report.zip");

        Assert.Equal("Word 文档 (.docx)", type.FriendlyName);
        Assert.Equal(FileCategory.Document, type.Category);
    }

    [Fact]
    public void Recognises_text_and_binary()
    {
        Assert.Equal(FileCategory.Text, FileTypeDetector.Detect(Encoding.UTF8.GetBytes("hello\nworld\n"), "a.log").Category);

        byte[] binary = [0x00, 0x01, 0x02, 0x03, 0xFF, 0xFE, 0x00, 0x10];
        Assert.Equal(FileCategory.Unknown, FileTypeDetector.Detect(binary, "a.bin").Category);
    }

    [Fact]
    public void Formats_the_display_string_for_the_ui()
    {
        var type = FileTypeDetector.Detect(Png(640, 480), "x.png");
        Assert.Equal("PNG 图片 · 640 × 480", type.Display);

        var zip = FileTypeDetector.Detect([0x50, 0x4B, 0x03, 0x04], "x.zip");
        Assert.Equal("ZIP 压缩包", zip.Display);
    }
}

public sealed class PreviewByContentTests
{
    private static byte[] Png(int width, int height)
    {
        var data = new byte[64];
        byte[] signature = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];
        signature.CopyTo(data, 0);
        BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(8), 13);
        Encoding.ASCII.GetBytes("IHDR").CopyTo(data, 12);
        BinaryPrimitives.WriteInt32BigEndian(data.AsSpan(16), width);
        BinaryPrimitives.WriteInt32BigEndian(data.AsSpan(20), height);
        return data;
    }

    [Fact]
    public void An_image_renamed_to_dat_still_previews_as_an_image()
    {
        // This is the whole reason detection is byte-based: the old code keyed off the
        // extension, so a renamed photo fell through to a hex dump.
        byte[] png = Png(120, 90);
        using var stream = new MemoryStream(png);

        var result = PreviewService.Create("mystery.dat", stream, png.Length);

        Assert.Equal(PreviewKind.Image, result.Kind);
        Assert.Equal("PNG 图片", result.Type.FriendlyName);
        Assert.Equal(120, result.Type.ImageWidth);
    }

    [Fact]
    public void A_binary_leads_with_its_identified_type_before_the_hex()
    {
        byte[] exe = [0x4D, 0x5A, 0x90, 0x00, 0x03, 0x00, 0x00, 0x00, 0x04, 0x00, 0xFF, 0xFE];
        using var stream = new MemoryStream(exe);

        var result = PreviewService.Create("payload.bin", stream, exe.Length);

        Assert.Equal(PreviewKind.Hex, result.Kind);
        Assert.Equal("Windows 可执行文件", result.Type.FriendlyName);

        // the hex is evidence; the identification comes first
        Assert.StartsWith("文件类型: Windows 可执行文件", result.Text);
        Assert.Contains("4D 5A 90 00", result.Text);
    }

    [Fact]
    public void Text_is_still_detected_as_text()
    {
        byte[] text = Encoding.UTF8.GetBytes("普通的文本内容\n第二行\n");
        using var stream = new MemoryStream(text);

        var result = PreviewService.Create("readme.dat", stream, text.Length);

        Assert.Equal(PreviewKind.Text, result.Kind);
        Assert.Contains("普通的文本内容", result.Text);
    }
}
