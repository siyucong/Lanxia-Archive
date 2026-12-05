using System.Globalization;
using DeepArc.Core.Localization;
using DeepArc.Core.Preview;
using DeepArc.Core.Text;
using Xunit;

namespace DeepArc.Core.Tests;

public sealed class LocalizationTests
{
    [Theory]
    [InlineData("zh-CN", "打开压缩包", "文本文件", "西欧")]
    [InlineData("en-US", "Open archive", "Text file", "Western European")]
    [InlineData("ja-JP", "書庫を開く", "テキストファイル", "西欧言語")]
    public void Localizes_controls_file_types_and_filename_codecs(string language, string open, string fileType, string codec)
    {
        var previous = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(language);
            Assert.Equal(open, TextCatalog.T("Open"));
            Assert.Equal(fileType, PreviewService.DetectType("test.txt", "Content."u8).FriendlyName);
            Assert.Contains(codec, EncodingCandidates.Find("windows-1252")!.DisplayName, StringComparison.Ordinal);
        }
        finally
        {
            CultureInfo.CurrentUICulture = previous;
        }
    }
}
