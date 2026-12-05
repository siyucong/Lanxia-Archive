using System.Collections.Concurrent;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace DeepArc.App;

internal static class WindowsFileIcons
{
    private const uint DirectoryAttribute = 0x10;
    private const uint NormalFileAttribute = 0x80;
    private const uint UseFileAttributes = 0x10;
    private const uint Icon = 0x100;
    private const int ChangedApartmentMode = unchecked((int)0x80010106);
    private static readonly ConcurrentDictionary<string, Lazy<ImageSource?>> Icons = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Lazy<ImageSource?> FolderIcon = new(() => Load("Folder", DirectoryAttribute));

    public static ImageSource? Folder => FolderIcon.Value;

    public static ImageSource? ForFile(string name, string detectedExtension)
    {
        string extension = Path.GetExtension(name);
        if (extension.Length == 0)
            extension = detectedExtension;
        if (extension.Length > 24 || extension.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            return null;

        if (Icons.TryGetValue(extension, out var cached))
            return cached.Value;
        if (Icons.Count >= 256)
            return null;

        return Icons.GetOrAdd(extension, static ext =>
            new Lazy<ImageSource?>(() => Load("File" + ext, NormalFileAttribute))).Value;
    }

    private static ImageSource? Load(string placeholder, uint attributes)
    {
        int initialized = CoInitializeEx(IntPtr.Zero, 0);
        if (initialized < 0 && initialized != ChangedApartmentMode)
            return null;

        var info = new ShellFileInfo();
        try
        {
            IntPtr result = SHGetFileInfoW(placeholder, attributes, out info,
                (uint)Marshal.SizeOf<ShellFileInfo>(), Icon | UseFileAttributes);
            if (result == IntPtr.Zero || info.IconHandle == IntPtr.Zero)
                return null;

            var image = Imaging.CreateBitmapSourceFromHIcon(info.IconHandle, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            image.Freeze();
            return image;
        }
        catch (COMException)
        {
            return null;
        }
        finally
        {
            if (info.IconHandle != IntPtr.Zero)
                DestroyIcon(info.IconHandle);
            if (initialized >= 0)
                CoUninitialize();
        }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ShellFileInfo
    {
        public IntPtr IconHandle;
        public int IconIndex;
        public uint Attributes;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string DisplayName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)] public string TypeName;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern IntPtr SHGetFileInfoW(string path, uint attributes, out ShellFileInfo info, uint size, uint flags);

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyIcon(IntPtr icon);

    [DllImport("ole32.dll", ExactSpelling = true)]
    private static extern int CoInitializeEx(IntPtr reserved, uint mode);

    [DllImport("ole32.dll", ExactSpelling = true)]
    private static extern void CoUninitialize();
}
