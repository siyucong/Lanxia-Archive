using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using DeepArc.Core.Archives;
using DeepArc.Core.Preview;
using DeepArc.Core.Text;
using Microsoft.Win32;

namespace DeepArc.App.ViewModels;

/// <summary>
/// One row in the file list. Either a real archive entry, or a folder that exists only as a
/// path prefix in the archive (archives written by some tools carry no directory entries).
/// </summary>
public sealed class EntryRow : ViewModelBase
{
    private ImageSource _rowImage;
    private string _typeText = "…";
    private string _typeDetail = string.Empty;

    private EntryRow(string displayName, string fullPath, bool isFolder)
    {
        Name = displayName;
        FullPath = fullPath;
        IsFolder = isFolder;
        _rowImage = isFolder ? WindowsFileIcons.Folder ?? EntryIcons.Folder : EntryIcons.ForFile(displayName);

        if (isFolder)
        {
            _typeText = "文件夹";
            TypeKnown = true;
        }
    }

    public static EntryRow ForEntry(ArchiveEntryInfo info, string fullPath, string displayName)
        => new(displayName, fullPath, info.IsDirectory) { Info = info };

    public static EntryRow ForFolder(string displayName, string folderPath, int fileCount, long totalSize)
        => new(displayName, folderPath, true) { FolderFileCount = fileCount, FolderTotalSize = totalSize };

    /// <summary>Null for a folder that has no directory entry of its own in the archive.</summary>
    public ArchiveEntryInfo? Info { get; private init; }

    public string Name { get; }
    public string FullPath { get; }
    public bool IsFolder { get; }

    /// <summary>Folder names get a trailing slash so the list reads like a path browser.</summary>
    public string DisplayName => IsFolder ? Name + "/" : Name;

    public int FolderFileCount { get; private init; }
    public long FolderTotalSize { get; private init; }

    public bool IsDirectory => IsFolder;

    public ImageSource RowImage => _rowImage;

    /// <summary>Friendly file type worked out from the leading bytes, e.g. "PNG 图片".</summary>
    public string TypeText
    {
        get => _typeText;
        private set
        {
            // TypeDisplay is what the column binds to, and it is derived from both TypeText
            // and TypeDetail. Notifying only from the TypeDetail setter meant any file whose
            // detail stayed empty (every non-image) kept showing the placeholder forever.
            if (Set(ref _typeText, value)) OnPropertyChanged(nameof(TypeDisplay));
        }
    }

    /// <summary>Extra detail, e.g. "1920 × 1080".</summary>
    public string TypeDetail
    {
        get => _typeDetail;
        private set
        {
            if (Set(ref _typeDetail, value)) OnPropertyChanged(nameof(TypeDisplay));
        }
    }

    public string TypeDisplay => string.IsNullOrEmpty(TypeDetail) ? TypeText : $"{TypeText}  {TypeDetail}";

    public bool TypeKnown { get; private set; }

    /// <summary>Called on the UI thread once the background pass has identified the file.</summary>
    internal void ApplyDetection(FileTypeInfo type, ImageSource? image)
    {
        TypeText = type.FriendlyName;
        TypeDetail = type.ImageWidth is { } w && type.ImageHeight is { } h ? $"{w}×{h}" : string.Empty;
        TypeKnown = true;

        Set(ref _rowImage, image ?? EntryIcons.ForFile(Name, type.Category), nameof(RowImage));
    }

    /// <summary>Size column: a folder reports how many files are underneath it.</summary>
    public string Size => IsFolder
        ? $"{FolderFileCount} 个项目"
        : Info!.SizeText;

    public string Modified => (IsFolder ? null : Info!.LastModified)?.ToString("yyyy-MM-dd HH:mm") ?? string.Empty;

    public string Encrypted => !IsFolder && Info!.IsEncrypted ? "是" : string.Empty;
    public string NameSource => IsFolder ? string.Empty : Info!.NameSource;
    public bool NameGuessed => !IsFolder && !Info!.NameIsTrustworthy;
    public string Risk => IsFolder ? string.Empty : Info!.RiskNote ?? string.Empty;
    public bool HasRisk => !IsFolder && Info!.RiskNote is not null;
}

public sealed record EncodingChoice(string? Codec, string Display);

/// <summary>
/// Compression effort. On a 20-thread machine the wall-clock difference between these is
/// large while the size difference is only a few percent, so it is worth exposing.
/// </summary>
public sealed record LevelChoice(int Level, string Display);

/// <summary>
/// One clickable segment of the path bar. The property is deliberately NOT called "Path":
/// inside a DataTemplate, "{Binding Path}" collides with the markup extension's own Path
/// property and silently binds to the wrong thing.
/// </summary>
public sealed record BreadcrumbItem(string Label, string FolderPath);

public sealed class MainViewModel : ViewModelBase
{
    private readonly ArchiveService _service = new();

    private ArchiveInfo? _archive;
    private IReadOnlyList<ArchiveEntryInfo> _allEntries = [];

    /// <summary>Files and bytes underneath each folder path, for the folder rows.</summary>
    private readonly Dictionary<string, (int Files, long Size)> _folderStats = new(StringComparer.Ordinal);

    /// <summary>Type and icon results per entry index, owned by the UI thread.</summary>
    private readonly Dictionary<int, (FileTypeInfo Type, ImageSource? Image)> _inspectionCache = new();

    private readonly Dispatcher _dispatcher = Dispatcher.CurrentDispatcher;
    private CancellationTokenSource? _detectionCts;

    /// <summary>Images up to this size get a thumbnail; bigger ones are identified but not decoded.</summary>
    private const long ThumbnailSizeLimit = 8L * 1024 * 1024;

    private const int ThumbnailDecodeSize = 80;

    private EntryRow? _selectedEntry;
    private EncodingChoice _selectedEncoding;
    private LevelChoice _selectedLevel;
    private string _currentPath = string.Empty;
    private string _status = "就绪。打开一个压缩包，或把文件拖进窗口。";
    private string _archiveHeader = "未打开文件";
    private string _detectedEncoding = "-";
    private string? _previewText;
    private BitmapImage? _previewImage;
    private string _previewHeader = "选择左侧的一个文件以预览";
    private bool _isBusy;
    private double _previewZoom = 1.0;

    public MainViewModel()
    {
        EncodingChoices =
        [
            new(null, "自动识别"),
            new("utf-8", "UTF-8"),
            new("gb18030", "简体中文 (GB18030/GBK)"),
            new("big5", "繁體中文 (Big5)"),
            new("shift_jis", "日本語 (Shift-JIS)"),
            new("euc-kr", "한국어 (EUC-KR)"),
            new("windows-1252", "西欧 (Windows-1252)"),
        ];

        _selectedEncoding = EncodingChoices[0];

        LevelChoices =
        [
            new(1, "快速（体积略大）"),
            new(5, "标准"),
            new(9, "最大压缩（较慢）"),
        ];

        _selectedLevel = LevelChoices[1];

        OpenCommand = new RelayCommand(() => OpenArchive(null), () => !IsBusy);
        ExtractCommand = new RelayCommand(ExtractArchive, () => _archive is not null && !IsBusy);
        CheckArchiveCommand = new RelayCommand(CheckArchive, () => _archive is not null && !IsBusy);
        CompressCommand = new RelayCommand(() => CreateArchive(null), () => !IsBusy);
        ExtractSelectedCommand = new RelayCommand(ExtractSelected, () => _selectedEntry is not null && !IsBusy);
        GoUpCommand = new RelayCommand(GoUp, () => CanGoUp && !IsBusy);
        OpenSelectedCommand = new RelayCommand(ActivateSelected, () => _selectedEntry is not null && !IsBusy);
        NavigateCommand = new RelayCommand(p => NavigateTo(p as string ?? string.Empty));

        ZoomInCommand = new RelayCommand(() => PreviewZoom *= 1.25, () => HasPreviewImage);
        ZoomOutCommand = new RelayCommand(() => PreviewZoom /= 1.25, () => HasPreviewImage);
        ZoomFitCommand = new RelayCommand(() => PreviewZoom = 1.0, () => HasPreviewImage);
        ZoomActualCommand = new RelayCommand(() => PreviewZoom = 2.0, () => HasPreviewImage);
    }

    /// <summary>Rows of the folder currently being viewed - not the whole archive.</summary>
    public ObservableCollection<EntryRow> Entries { get; } = [];

    public ObservableCollection<BreadcrumbItem> Breadcrumbs { get; } = [];

    public ObservableCollection<EncodingChoice> EncodingChoices { get; }

    public ObservableCollection<LevelChoice> LevelChoices { get; }

    public RelayCommand OpenCommand { get; }
    public RelayCommand ExtractCommand { get; }
    public RelayCommand CheckArchiveCommand { get; }
    public RelayCommand CompressCommand { get; }
    public RelayCommand ExtractSelectedCommand { get; }
    public RelayCommand GoUpCommand { get; }

    /// <summary>Enter the selected folder, or preview the selected file.</summary>
    public RelayCommand OpenSelectedCommand { get; }

    /// <summary>Jump to a breadcrumb segment; the parameter is the folder path.</summary>
    public RelayCommand NavigateCommand { get; }

    /// <summary>Set by the view; PasswordBox cannot be data-bound.</summary>
    public string? Password { get; set; }

    public EntryRow? SelectedEntry
    {
        get => _selectedEntry;
        set
        {
            if (!Set(ref _selectedEntry, value)) return;
            ExtractSelectedCommand.RaiseCanExecuteChanged();
            OpenSelectedCommand.RaiseCanExecuteChanged();
            UpdatePreview();
        }
    }

    public LevelChoice SelectedLevel
    {
        get => _selectedLevel;
        set => Set(ref _selectedLevel, value);
    }

    public EncodingChoice SelectedEncoding
    {
        get => _selectedEncoding;
        set
        {
            if (!Set(ref _selectedEncoding, value)) return;
            // Re-decoding needs only the central directory, so this is instant.
            if (_archive is not null && !IsBusy) Reload(_archive.Path);
        }
    }

    public string CurrentPath
    {
        get => _currentPath;
        private set
        {
            if (!Set(ref _currentPath, value)) return;
            OnPropertyChanged(nameof(CanGoUp));
            OnPropertyChanged(nameof(LocationText));
            GoUpCommand.RaiseCanExecuteChanged();
        }
    }

    public bool CanGoUp => _currentPath.Length > 0;

    public string LocationText => _archive is null
        ? string.Empty
        : "/" + _currentPath.TrimEnd('/');

    public string ArchiveHeader
    {
        get => _archiveHeader;
        private set => Set(ref _archiveHeader, value);
    }

    public string DetectedEncoding
    {
        get => _detectedEncoding;
        private set => Set(ref _detectedEncoding, value);
    }

    public string Status
    {
        get => _status;
        private set => Set(ref _status, value);
    }

    public string PreviewHeader
    {
        get => _previewHeader;
        private set => Set(ref _previewHeader, value);
    }

    public string? PreviewText
    {
        get => _previewText;
        private set
        {
            if (!Set(ref _previewText, value)) return;
            OnPropertyChanged(nameof(HasPreviewText));
        }
    }

    public BitmapImage? PreviewImage
    {
        get => _previewImage;
        private set
        {
            if (!Set(ref _previewImage, value)) return;
            OnPropertyChanged(nameof(HasPreviewImage));
            // a new image starts fitted
            PreviewZoom = 1.0;
            ZoomInCommand.RaiseCanExecuteChanged();
            ZoomOutCommand.RaiseCanExecuteChanged();
            ZoomFitCommand.RaiseCanExecuteChanged();
            ZoomActualCommand.RaiseCanExecuteChanged();
        }
    }

    public bool HasPreviewText => !string.IsNullOrEmpty(PreviewText);
    public bool HasPreviewImage => PreviewImage is not null;

    /// <summary>Image zoom factor: 1 = fit the pane, 2 = twice that, and so on.</summary>
    public double PreviewZoom
    {
        get => _previewZoom;
        set
        {
            double clamped = Math.Clamp(value, 0.1, 8.0);
            if (Set(ref _previewZoom, clamped))
            {
                OnPropertyChanged(nameof(PreviewZoomPercent));
                OnPropertyChanged(nameof(PreviewFitsWindow));
            }
        }
    }

    public string PreviewZoomPercent => $"{PreviewZoom * 100:0}%";

    public bool PreviewFitsWindow => PreviewZoom <= 1.0;

    public RelayCommand ZoomInCommand { get; }
    public RelayCommand ZoomOutCommand { get; }
    public RelayCommand ZoomFitCommand { get; }
    public RelayCommand ZoomActualCommand { get; }

    public bool IsIdle => !IsBusy;

    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (!Set(ref _isBusy, value)) return;
            OnPropertyChanged(nameof(IsIdle));
            OpenCommand.RaiseCanExecuteChanged();
            ExtractCommand.RaiseCanExecuteChanged();
            CheckArchiveCommand.RaiseCanExecuteChanged();
            CompressCommand.RaiseCanExecuteChanged();
            ExtractSelectedCommand.RaiseCanExecuteChanged();
            GoUpCommand.RaiseCanExecuteChanged();
            OpenSelectedCommand.RaiseCanExecuteChanged();
        }
    }

    // ------------------------------------------------------------ navigation

    /// <summary>
    /// Rebuilds the list to show only the children of <see cref="CurrentPath"/>: subfolders
    /// first, then files. The archive itself stays flat internally - a folder here is just a
    /// path prefix, whether or not the archive recorded a directory entry for it.
    /// </summary>
    private void RebuildList()
    {
        Entries.Clear();

        if (_archive is null) return;

        var folders = new SortedDictionary<string, string>(StringComparer.Ordinal);   // name -> full path
        var files = new List<(string FullPath, string DisplayName, ArchiveEntryInfo Info)>();

        foreach (var entry in _allEntries)
        {
            string path = entry.Name.Replace('\\', '/');
            if (path.Length == 0) continue;
            if (!path.StartsWith(_currentPath, StringComparison.Ordinal)) continue;

            string rest = path[_currentPath.Length..];
            if (rest.Length == 0) continue;

            bool directory = entry.IsDirectory;
            string trimmed = rest.TrimEnd('/');
            if (trimmed.Length == 0) continue;

            int slash = trimmed.IndexOf('/');

            if (slash < 0 && !directory)
            {
                // a file directly inside the current folder
                files.Add((path, trimmed, entry));
                continue;
            }

            // Either a directory entry, or a file deeper down: the first segment is a subfolder.
            string segment = slash < 0 ? trimmed : trimmed[..slash];
            folders.TryAdd(segment, _currentPath + segment + "/");
        }

        foreach (var (name, fullPath) in folders)
        {
            var stats = _folderStats.TryGetValue(fullPath, out var s) ? s : (Files: 0, Size: 0L);
            Entries.Add(EntryRow.ForFolder(name, fullPath, stats.Files, stats.Size));
        }

        foreach (var (fullPath, displayName, info) in files.OrderBy(f => f.DisplayName, StringComparer.Ordinal))
            Entries.Add(EntryRow.ForEntry(info, fullPath, displayName));

        RebuildBreadcrumbs();

        SelectedEntry = Entries.FirstOrDefault(r => !r.IsFolder) ?? Entries.FirstOrDefault();

        BeginInspection();
    }

    /// <summary>
    /// Identifies every file in the current folder and decodes thumbnails for the images.
    ///
    /// Deliberately SERIAL: the archive engines hand out streams over one shared underlying
    /// file handle (ZipEngine seeks a single FileStream), so concurrent OpenEntry calls would
    /// seek each other's position and read the wrong bytes. Type detection is a 64 KB read
    /// per entry, which is fast enough to do one at a time.
    /// </summary>
    private void BeginInspection()
    {
        _detectionCts?.Cancel();
        var cts = new CancellationTokenSource();
        _detectionCts = cts;

        var rows = Entries.Where(r => !r.IsFolder && r.Info is not null).ToList();
        if (rows.Count == 0) return;

        // Anything already identified is applied immediately, without touching the archive.
        foreach (var row in rows)
        {
            if (_inspectionCache.TryGetValue(row.Info!.Index, out var cached))
                row.ApplyDetection(cached.Type, cached.Image);
        }

        var pending = rows.Where(r => !r.TypeKnown).ToList();
        if (pending.Count == 0) return;

        var token = cts.Token;

        Task.Run(() =>
        {
            foreach (var row in pending)
            {
                if (token.IsCancellationRequested || _archive is null) return;

                var entry = row.Info!;
                FileTypeInfo type = FileTypeInfo.Unknown;
                BitmapImage? thumbnail = null;

                try
                {
                    byte[] head;
                    using (var stream = _archive.OpenEntry(entry.Index))
                        head = ReadHead(stream, FileTypeDetector.RecommendedHeadBytes);

                    type = PreviewService.DetectType(entry.Name, head);

                    if (type.Category == FileCategory.Image && entry.Size <= ThumbnailSizeLimit)
                    {
                        using var stream = _archive.OpenEntry(entry.Index);
                        var preview = PreviewService.Create(entry.Name, stream, entry.Size);
                        if (preview.ImageBytes is { } bytes)
                            thumbnail = DecodeThumbnail(bytes, type.ImageHeight > type.ImageWidth);
                    }
                }
                catch
                {
                    // an unreadable entry simply stays "未知格式"
                }

                if (token.IsCancellationRequested) return;

                ImageSource? image = thumbnail;
                image ??= EntryIcons.IsArchive(entry.Name, type.Category)
                    ? EntryIcons.Archive
                    : WindowsFileIcons.ForFile(entry.Name, type.Extension);
                _dispatcher.Invoke(() =>
                {
                    if (!token.IsCancellationRequested)
                    {
                        _inspectionCache[entry.Index] = (type, image);
                        row.ApplyDetection(type, image);
                    }
                }, DispatcherPriority.Background);
            }
        }, token);
    }

    private static byte[] ReadHead(Stream stream, int maxBytes)
    {
        var buffer = new byte[maxBytes];
        int total = 0;

        while (total < maxBytes)
        {
            int read = stream.Read(buffer, total, maxBytes - total);
            if (read <= 0) break;
            total += read;
        }

        if (total == buffer.Length) return buffer;
        return buffer[..total];
    }

    /// <summary>Decodes a small, frozen thumbnail that can safely cross threads.</summary>
    private static BitmapImage? DecodeThumbnail(byte[] bytes, bool isPortrait)
    {
        try
        {
            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            if (isPortrait)
                bitmap.DecodePixelHeight = ThumbnailDecodeSize;
            else
                bitmap.DecodePixelWidth = ThumbnailDecodeSize;
            using var stream = new MemoryStream(bytes);
            bitmap.StreamSource = stream;
            bitmap.EndInit();
            bitmap.Freeze();
            return bitmap;
        }
        catch
        {
            return null;   // unsupported codec (e.g. HEIC without the OS extension)
        }
    }

    private void RebuildBreadcrumbs()
    {
        Breadcrumbs.Clear();

        string archiveName = _archive is null ? string.Empty : Path.GetFileName(_archive.Path);
        Breadcrumbs.Add(new BreadcrumbItem(string.IsNullOrEmpty(archiveName) ? "根目录" : archiveName, string.Empty));

        if (_currentPath.Length == 0) return;

        string accumulated = string.Empty;
        foreach (var segment in _currentPath.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            accumulated += segment + "/";
            Breadcrumbs.Add(new BreadcrumbItem(segment, accumulated));
        }
    }

    public void NavigateTo(string path)
    {
        CurrentPath = path.Length == 0 ? string.Empty : (path.EndsWith('/') ? path : path + "/");
        RebuildList();
    }

    private void GoUp()
    {
        if (!CanGoUp) return;

        string trimmed = _currentPath.TrimEnd('/');
        int slash = trimmed.LastIndexOf('/');
        NavigateTo(slash < 0 ? string.Empty : trimmed[..(slash + 1)]);
    }

    /// <summary>Double-click behaviour: step into a folder, or preview a file.</summary>
    public void ActivateSelected()
    {
        if (_selectedEntry is null) return;

        if (_selectedEntry.IsFolder)
            NavigateTo(_selectedEntry.FullPath);
        else
            UpdatePreview();
    }

    // ------------------------------------------------------------------ open

    public void OpenArchive() => OpenArchive(null);

    public void OpenArchive(string? path)
    {
        if (IsBusy) return;

        if (string.IsNullOrEmpty(path))
        {
            var dialog = new OpenFileDialog
            {
                Title = "打开压缩包",
                Filter = "压缩包|*.zip;*.zipx;*.7z;*.rar;*.tar;*.gz;*.tgz;*.bz2;*.tbz2;*.xz;*.txz;*.zst;*.lzh;*.lha;*.cab;*.iso|所有文件|*.*",
            };
            if (dialog.ShowDialog() != true) return;
            path = dialog.FileName;
        }

        Reload(path);
    }

    private void Reload(string path)
    {
        IsBusy = true;
        try
        {
            _archive?.Dispose();
            _archive = null;
            _allEntries = [];
            _folderStats.Clear();
            _inspectionCache.Clear();
            _detectionCts?.Cancel();
            Entries.Clear();
            ClearPreview();

            _archive = _service.Open(path, _selectedEncoding.Codec, Password);
            _allEntries = _archive.Entries;
            BuildFolderStats();

            string codec = _archive.Encoding.DisplayName;
            DetectedEncoding = _archive.Encoding.Trusted ? $"{codec} (可信)" : $"{codec} (推断)";

            var scores = _archive.Encoding.Scores;
            string ranking = scores.Count > 1
                ? "  候选: " + string.Join(" / ", scores.Take(3).Select(s => $"{s.DisplayName} {s.Score:0.0}"))
                : string.Empty;

            int folderCount = _folderStats.Count;
            ArchiveHeader = $"{Path.GetFileName(path)}   [{_archive.KindDisplay}]   " +
                            $"{_archive.Entries.Count(e => !e.IsDirectory)} 个文件, " +
                            $"{folderCount} 个文件夹, " +
                            $"{_archive.TotalSizeText}";

            int flagged = _archive.Entries.Count(e => e.RiskNote is not null);
            string risk = flagged > 0 ? $"   ⚠ {flagged} 个条目有可疑特征" : string.Empty;

            Status = $"{_archive.KindDisplay} · 文件名编码: {DetectedEncoding}{ranking}{risk}" +
                     (_archive.Note is { } note ? $"   ({note})" : string.Empty);

            NavigateTo(string.Empty);
        }
        catch (Exception ex)
        {
            Status = "打开失败: " + ex.Message;
            ArchiveHeader = "未打开文件";
            DetectedEncoding = "-";
            _allEntries = [];
            Entries.Clear();
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>
    /// Precomputes, for every folder path, how many files and bytes are underneath it - so a
    /// folder row can say "12 个项目" without walking the whole archive on every repaint.
    /// </summary>
    private void BuildFolderStats()
    {
        foreach (var entry in _allEntries)
        {
            if (entry.IsDirectory) continue;

            string path = entry.Name.Replace('\\', '/');
            int slash = path.LastIndexOf('/');

            while (slash > 0)
            {
                string folder = path[..(slash + 1)];
                _folderStats[folder] = _folderStats.TryGetValue(folder, out var s)
                    ? (s.Files + 1, s.Size + entry.Size)
                    : (1, entry.Size);

                slash = path.LastIndexOf('/', slash - 1);
            }
        }
    }

    private async void CheckArchive()
    {
        if (_archive is null || IsBusy) return;

        string path = _archive.Path;
        string? password = Password;
        IsBusy = true;
        Status = $"正在检查 {Path.GetFileName(path)} 的完整性…";
        try
        {
            bool passed = await Task.Run(() => _service.CheckIntegrity(path, password));
            Status = passed
                ? "完整性检查通过。"
                : "完整性检查未通过。压缩包可能损坏，或需要正确的密码。";
        }
        catch (Exception ex)
        {
            Status = "无法完成完整性检查：" + ex.Message;
        }
        finally
        {
            IsBusy = false;
        }
    }

    // --------------------------------------------------------------- extract

    private void ExtractArchive()
    {
        if (_archive is null) return;

        var dialog = new OpenFolderDialog
        {
            Title = "选择解压目标文件夹",
            InitialDirectory = Path.GetDirectoryName(_archive.Path),
        };
        if (dialog.ShowDialog() != true) return;

        ExtractTo(dialog.FolderName, filter: null, label: "全部");
    }

    private void ExtractSelected()
    {
        if (_archive is null || _selectedEntry is null) return;

        var dialog = new OpenFolderDialog
        {
            Title = "选择解压目标文件夹",
            InitialDirectory = Path.GetDirectoryName(_archive.Path),
        };
        if (dialog.ShowDialog() != true) return;

        if (_selectedEntry.IsFolder)
        {
            // everything under the selected folder
            string prefix = _selectedEntry.FullPath;
            ExtractTo(dialog.FolderName,
                e => e.Name.Replace('\\', '/').StartsWith(prefix, StringComparison.Ordinal),
                $"文件夹 {_selectedEntry.Name}");
        }
        else
        {
            int index = _selectedEntry.Info!.Index;
            ExtractTo(dialog.FolderName, e => e.Index == index, _selectedEntry.Name);
        }
    }

    private void ExtractTo(string destination, Func<ArchiveEntryInfo, bool>? filter, string label)
    {
        if (_archive is null) return;
        IsBusy = true;

        try
        {
            var progress = new Progress<ExtractProgress>(p =>
                Status = $"正在解压 {p.Current}/{p.Total}: {p.EntryName}");

            var report = _service.Extract(_archive, destination, null, progress, default, filter);

            string summary = $"解压 {label} 完成: 写入 {report.Written}, 跳过 {report.Skipped}, 失败 {report.Failed}  →  {destination}";
            if (report.Messages.Count > 0)
                summary += $"   (另有 {report.Messages.Count} 条提示: {report.Messages[0]})";

            Status = summary;
        }
        catch (Exception ex)
        {
            Status = "解压失败: " + ex.Message;
        }
        finally
        {
            IsBusy = false;
        }
    }

    // -------------------------------------------------------------- compress

    public void CreateArchive(string? preselectedSource)
    {
        string source;

        if (!string.IsNullOrEmpty(preselectedSource) && (Directory.Exists(preselectedSource) || File.Exists(preselectedSource)))
        {
            source = preselectedSource;
        }
        else
        {
            var picker = new OpenFolderDialog { Title = "选择要压缩的文件夹" };
            if (picker.ShowDialog() != true) return;
            source = picker.FolderName;
        }

        bool isDirectory = Directory.Exists(source);
        string suggested = isDirectory ? Path.GetFileName(source) : Path.GetFileNameWithoutExtension(source);
        if (string.IsNullOrWhiteSpace(suggested)) suggested = "archive";

        var save = new SaveFileDialog
        {
            Title = "保存压缩包",
            FileName = suggested + ".zip",
            InitialDirectory = Path.GetDirectoryName(source),
            Filter = "ZIP 压缩包|*.zip|7-Zip 压缩包|*.7z",
        };
        if (save.ShowDialog() != true) return;

        IsBusy = true;
        Status = "正在压缩…";

        try
        {
            var kind = Path.GetExtension(save.FileName).Equals(".7z", StringComparison.OrdinalIgnoreCase)
                ? ArchiveKind.SevenZip
                : ArchiveKind.Zip;

            _service.Compress([source], save.FileName, new CompressOptions
            {
                Kind = kind,
                Password = string.IsNullOrEmpty(Password) ? null : Password,
                CompressionLevel = SelectedLevel.Level,
            });

            Status = $"压缩完成: {save.FileName}   ({ArchiveEntryInfo.FormatSize(new FileInfo(save.FileName).Length)})";
        }
        catch (Exception ex)
        {
            Status = "压缩失败: " + ex.Message;
        }
        finally
        {
            IsBusy = false;
        }
    }

    // --------------------------------------------------------------- preview

    private void ClearPreview()
    {
        PreviewText = null;
        PreviewImage = null;
        PreviewHeader = "选择左侧的一个文件以预览";
    }

    private void UpdatePreview()
    {
        if (_archive is null || _selectedEntry is null)
        {
            ClearPreview();
            return;
        }

        // A folder has no bytes to show, so report what is inside it instead of clearing
        // the pane - that was the old behaviour and it made folders look broken.
        if (_selectedEntry.IsFolder)
        {
            PreviewImage = null;
            PreviewHeader = $"{_selectedEntry.Name}/   (文件夹)";
            PreviewText =
                $"文件夹: {_selectedEntry.FullPath}\n" +
                $"文件数: {_selectedEntry.FolderFileCount}\n" +
                $"总大小: {ArchiveEntryInfo.FormatSize(_selectedEntry.FolderTotalSize)}\n\n" +
                "双击进入该文件夹。";
            return;
        }

        var info = _selectedEntry.Info!;

        try
        {
            using var stream = _archive.OpenEntry(info.Index);
            var result = PreviewService.Create(info.Name, stream, info.Size);

            // Lead the header with what the file actually IS - the extension alone is often
            // wrong, and for a binary it is the only thing that makes the pane meaningful.
            PreviewHeader = $"{_selectedEntry.FullPath}\n" +
                            $"{result.Type.Display}   ·   {ArchiveEntryInfo.FormatSize(info.Size)}";

            switch (result.Kind)
            {
                case PreviewKind.Image:
                    PreviewImage = ToBitmap(result.ImageBytes!);
                    PreviewText = null;
                    break;

                case PreviewKind.Text:
                case PreviewKind.Hex:
                    PreviewImage = null;
                    PreviewText = result.Text ?? string.Empty;
                    if (result.EncodingName is { } enc) PreviewHeader += $"   ·   编码: {enc}";
                    if (result.Truncated) PreviewHeader += "   ·   已截断显示";
                    break;

                default:
                    PreviewImage = null;
                    PreviewText = result.Message ?? "无可预览内容。";
                    break;
            }
        }
        catch (Exception ex)
        {
            PreviewImage = null;
            PreviewText = "无法预览: " + ex.Message +
                          (info.IsEncrypted && string.IsNullOrEmpty(Password) ? "\n\n该条目已加密，请先在工具栏填写密码。" : string.Empty);
        }
    }

    private static BitmapImage ToBitmap(byte[] bytes)
    {
        var bitmap = new BitmapImage();
        bitmap.BeginInit();
        bitmap.CacheOption = BitmapCacheOption.OnLoad;
        bitmap.CreateOptions = BitmapCreateOptions.PreservePixelFormat;
        bitmap.DecodePixelWidth = 1200;
        bitmap.StreamSource = new MemoryStream(bytes);
        bitmap.EndInit();
        bitmap.Freeze();
        return bitmap;
    }
}
