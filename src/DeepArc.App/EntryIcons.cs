using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using DeepArc.Core.Preview;

namespace DeepArc.App;

internal static class EntryIcons
{
    public static readonly ImageSource Folder = Draw(0x9A5811, 0xFFDA8F,
        "M2,6 H9 L11.5,8.5 H22 V19 Q22,20 21,20 H3 Q2,20 2,19 Z", "M2,11 H22");

    private static readonly ImageSource File = Draw(0x59677B, 0xEEF1F6,
        "M5,2.5 H14.5 L19,7 V21.5 H5 Z", "M14.5,2.5 V7 H19");
    private static readonly ImageSource Text = Draw(0x24599A, 0xE1EEFF,
        "M5,2.5 H14.5 L19,7 V21.5 H5 Z", "M14.5,2.5 V7 H19 M8,11 H16 M8,14 H16 M8,17 H13");
    private static readonly ImageSource Document = Draw(0x9A3936, 0xFBE8E6,
        "M5,2.5 H14.5 L19,7 V21.5 H5 Z", "M14.5,2.5 V7 H19 M8,11 H13 V14 H8 Z M8,17 H16");
    private static readonly ImageSource Image = Draw(0x1C705E, 0xDEF4EA,
        "M3,4 H21 V20 H3 Z", "M3,17 L8.5,11.5 L12.5,15.5 L15.5,12.5 L21,18 M16,8 H16.1");
    private static readonly ImageSource Video = Draw(0x6D43A4, 0xEDE2FC,
        "M2.5,5 H21.5 V19 H2.5 Z", "M6,5 V19 M18,5 V19", "M10,9 L15,12 L10,15 Z");
    private static readonly ImageSource Audio = Draw(0x176680, 0xDDF0F9,
        "M4.5,3.5 H19.5 V20.5 H4.5 Z", "M11,15 V8 L16,7 V13",
        "M11,15 C11,17 7.5,18 7.5,16 C7.5,14 11,13 11,15 Z M16,13 C16,15 12.5,16 12.5,14 C12.5,12 16,11 16,13 Z");
    private static readonly ImageSource Disk = Draw(0x875522, 0xFFEBCB,
        "M4,3 H20 V21 H4 Z", "M11,5 H13 M13,8 H15 M11,11 H13 M13,14 H15 M11,17 H15 V19 H11 Z");
    public static readonly ImageSource Archive = LoadArchiveIcon();
    private static readonly ImageSource Code = Draw(0x235D74, 0xDEF0F4,
        "M3,4 H21 V20 H3 Z", "M9,9 L6.5,12 L9,15 M15,9 L17.5,12 L15,15 M13,8 L11,16");
    private static readonly ImageSource Program = Draw(0x435589, 0xE6EBFF,
        "M3,5 H21 V19 H3 Z", "M3,9 H21 M6,7 H6.1 M9,7 H9.1 M8,13 L10,15 L8,17 M13,17 H17");

    public static ImageSource ForFile(string name, FileCategory category = FileCategory.Unknown)
    {
        if (category == FileCategory.Unknown)
            category = GuessCategory(name);
        else if (category == FileCategory.Text && GuessCategory(name) == FileCategory.Code)
            category = FileCategory.Code;

        return category switch
        {
            FileCategory.Text => Text,
            FileCategory.Document => Document,
            FileCategory.Image => Image,
            FileCategory.Video => Video,
            FileCategory.Audio => Audio,
            FileCategory.Archive => Archive,
            FileCategory.Disk => Disk,
            FileCategory.Code => Code,
            FileCategory.Executable => Program,
            _ => File,
        };
    }

    public static bool IsArchive(string name, FileCategory category) =>
        category == FileCategory.Archive ||
        (category == FileCategory.Unknown && GuessCategory(name) == FileCategory.Archive);

    private static BitmapImage LoadArchiveIcon()
    {
        var image = new BitmapImage(new Uri("pack://application:,,,/Assets/archive.png"));
        image.Freeze();
        return image;
    }

    private static FileCategory GuessCategory(string name) => Path.GetExtension(name).ToLowerInvariant() switch
    {
        ".txt" or ".md" or ".log" or ".csv" or ".ini" or ".srt" => FileCategory.Text,
        ".pdf" or ".doc" or ".docx" or ".xls" or ".xlsx" or ".ppt" or ".pptx" or ".rtf" or ".epub" => FileCategory.Document,
        ".png" or ".jpg" or ".jpeg" or ".gif" or ".bmp" or ".webp" or ".svg" or ".heic" or ".avif" or ".psd" => FileCategory.Image,
        ".mp4" or ".mkv" or ".mov" or ".avi" or ".webm" or ".wmv" or ".m4v" => FileCategory.Video,
        ".mp3" or ".wav" or ".flac" or ".aac" or ".m4a" or ".ogg" or ".opus" => FileCategory.Audio,
        ".zip" or ".zipx" or ".7z" or ".rar" or ".tar" or ".gz" or ".tgz" or ".bz2" or ".tbz" or ".tbz2"
            or ".xz" or ".txz" or ".zst" or ".tzst" or ".cab" or ".lzh" or ".lha" => FileCategory.Archive,
        ".iso" => FileCategory.Disk,
        ".cs" or ".py" or ".js" or ".ts" or ".html" or ".css" or ".json" or ".xml" or ".yaml" or ".yml" => FileCategory.Code,
        ".exe" or ".dll" or ".msi" or ".bat" or ".cmd" => FileCategory.Executable,
        _ => FileCategory.Unknown,
    };

    private static ImageSource Draw(uint stroke, uint fill, string outline, string? detail = null, string? solid = null)
    {
        var ink = Brush(stroke);
        var pen = new Pen(ink, 1.45) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round };
        var drawing = new DrawingGroup();
        drawing.Children.Add(new GeometryDrawing(Brushes.Transparent, null, new RectangleGeometry(new Rect(0, 0, 24, 24))));
        drawing.Children.Add(new GeometryDrawing(Brush(fill), pen, Geometry.Parse(outline)));
        if (detail is not null)
            drawing.Children.Add(new GeometryDrawing(null, pen, Geometry.Parse(detail)));
        if (solid is not null)
            drawing.Children.Add(new GeometryDrawing(ink, null, Geometry.Parse(solid)));

        var image = new DrawingImage(drawing);
        image.Freeze();
        return image;
    }

    private static SolidColorBrush Brush(uint rgb) =>
        new(Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb));
}
