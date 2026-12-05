using System.IO;
using System.Windows;
using System.Windows.Controls;
using DeepArc.Core.Archives;
using Microsoft.Win32;

namespace DeepArc.App;

internal static class ShellCompression
{
    public static bool IsCommand(string arg) =>
        arg is "--compress" or "-c" or "--compress-zip" or "--compress-7z" or "--compress-encrypted";

    public static async Task RunAsync(string command, string selectedPath)
    {
        string source = Path.TrimEndingDirectorySeparator(Path.GetFullPath(selectedPath));
        bool isFolder = Directory.Exists(source);
        if (!isFolder && !File.Exists(source))
            throw new FileNotFoundException("找不到所选文件或文件夹。", source);

        string parent = Path.GetDirectoryName(source)
            ?? throw new InvalidOperationException("请选择磁盘中的文件或文件夹。");
        string stem = isFolder ? Path.GetFileName(source) : Path.GetFileNameWithoutExtension(source);
        if (string.IsNullOrWhiteSpace(stem))
            stem = "archive";

        bool chooseDestination = command is "--compress" or "-c";
        bool encrypted = command == "--compress-encrypted";
        ArchiveKind kind = command == "--compress-zip" ? ArchiveKind.Zip : ArchiveKind.SevenZip;
        string? password = null;
        string destination;

        if (chooseDestination)
        {
            var save = new SaveFileDialog
            {
                Title = "保存压缩包",
                FileName = stem,
                InitialDirectory = parent,
                Filter = "ZIP 压缩包 (*.zip)|*.zip|7-Zip 压缩包 (*.7z)|*.7z",
                AddExtension = true,
                OverwritePrompt = true,
            };
            var owner = new Window
            {
                Title = "DeepArc · 压缩添加到",
                Width = 360,
                SizeToContent = SizeToContent.Height,
                ResizeMode = ResizeMode.NoResize,
                WindowStartupLocation = WindowStartupLocation.CenterScreen,
                Content = new TextBlock { Text = "为压缩包选择名称、位置和格式。", Margin = new Thickness(24) },
            };
            owner.Show();
            try
            {
                if (save.ShowDialog(owner) != true) return;
            }
            finally
            {
                owner.Close();
            }

            destination = save.FileName;
            kind = Path.GetExtension(destination).ToLowerInvariant() switch
            {
                ".zip" => ArchiveKind.Zip,
                ".7z" => ArchiveKind.SevenZip,
                _ => throw new InvalidOperationException("请使用 .zip 或 .7z 扩展名。"),
            };
            if (string.Equals(source, destination, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("请为压缩包选择一个不同于原文件的名称。");
        }
        else
        {
            string extension = kind == ArchiveKind.Zip ? ".zip" : ".7z";
            string suffix = encrypted ? "（加密）" : string.Empty;
            destination = ArchivePaths.MakeUnique(Path.Combine(parent, stem + suffix + extension));

            if (encrypted)
            {
                var dialog = new CompressionPasswordWindow(Path.GetFileName(destination));
                if (dialog.ShowDialog() != true) return;
                password = dialog.Password;
            }
        }

        var options = new CompressOptions { Kind = kind, Password = password, EncryptNames = encrypted };
        var panel = new StackPanel { Margin = new Thickness(22) };
        panel.Children.Add(new TextBlock
        {
            Text = Path.GetFileName(destination),
            TextTrimming = TextTrimming.CharacterEllipsis,
            ToolTip = destination,
            Margin = new Thickness(0, 0, 0, 12),
        });
        panel.Children.Add(new ProgressBar { IsIndeterminate = true, Height = 5 });
        var progress = new Window
        {
            Title = "DeepArc · 正在压缩",
            Width = 380,
            SizeToContent = SizeToContent.Height,
            ResizeMode = ResizeMode.NoResize,
            WindowStartupLocation = WindowStartupLocation.CenterScreen,
            Content = panel,
        };
        bool finished = false;
        progress.Closing += (_, e) => e.Cancel = !finished;
        progress.Show();
        try
        {
            await Task.Run(() => WriteArchive(source, destination, options, chooseDestination));
        }
        finally
        {
            finished = true;
            progress.Close();
        }
    }

    private static void WriteArchive(string source, string destination, CompressOptions options, bool overwrite)
    {
        string scratch = Path.Combine(Path.GetDirectoryName(destination)!, $".deeparc-{Guid.NewGuid():N}.tmp");
        try
        {
            new ArchiveService().Compress([source], scratch, options);
            File.Move(scratch, destination, overwrite);
        }
        finally
        {
            try { File.Delete(scratch); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
}
