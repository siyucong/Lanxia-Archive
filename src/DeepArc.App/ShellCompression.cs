using static DeepArc.Core.Localization.TextCatalog;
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
            throw new FileNotFoundException(T("MissingSelected"), source);

        string parent = Path.GetDirectoryName(source)
            ?? throw new InvalidOperationException(T("SelectOnDisk"));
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
                Title = T("SaveArchive"),
                FileName = stem,
                InitialDirectory = parent,
                Filter = T("ShellSaveFilter"),
                AddExtension = true,
                OverwritePrompt = true,
            };
            var owner = new Window
            {
                Title = T("ShellDestination"),
                Width = 360,
                SizeToContent = SizeToContent.Height,
                ResizeMode = ResizeMode.NoResize,
                WindowStartupLocation = WindowStartupLocation.CenterScreen,
                Content = new TextBlock { Text = T("ShellDestinationHint"), Margin = new Thickness(24) },
            };
            Appearance.Attach(owner);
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
                _ => throw new InvalidOperationException(T("ShellExtension")),
            };
            if (string.Equals(source, destination, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException(T("ShellDifferentName"));
        }
        else
        {
            string extension = kind == ArchiveKind.Zip ? ".zip" : ".7z";
            string suffix = encrypted ? T("EncryptedSuffix") : string.Empty;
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
            Title = T("ShellProgress"),
            Width = 380,
            SizeToContent = SizeToContent.Height,
            ResizeMode = ResizeMode.NoResize,
            WindowStartupLocation = WindowStartupLocation.CenterScreen,
            Content = panel,
        };
        Appearance.Attach(progress);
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
