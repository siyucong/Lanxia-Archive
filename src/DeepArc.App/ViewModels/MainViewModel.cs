using static DeepArc.Core.Localization.TextCatalog;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Diagnostics;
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
            _typeText = T("Folder");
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
        ? T("ItemCount", FolderFileCount)
        : Info!.SizeText;

    public string Modified => (IsFolder ? null : Info!.LastModified)?.ToString("yyyy-MM-dd HH:mm") ?? string.Empty;

    public string Encrypted => !IsFolder && Info!.IsEncrypted ? T("Yes") : string.Empty;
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
    private readonly ArchivePathIndex _paths = new();
    private readonly FileRows _rows = new();
    private readonly Lock _archiveIo = new();

    /// <summary>Files and bytes underneath each folder path, for the folder rows.</summary>
    private readonly Dictionary<string, (int Files, long Size)> _folderStats = new(StringComparer.Ordinal);

    /// <summary>Type and icon results per entry index, owned by the UI thread.</summary>
    private const int InspectionCacheLimit = 2048;
    private readonly Dictionary<int, (FileTypeInfo Type, ImageSource? Image)> _inspectionCache = new();
    private readonly Queue<int> _inspectionOrder = new();

    private readonly Dispatcher _dispatcher = Dispatcher.CurrentDispatcher;
    private CancellationTokenSource? _detectionCts;

    /// <summary>Images up to this size get a thumbnail; bigger ones are identified but not decoded.</summary>
    private const long ThumbnailSizeLimit = 8L * 1024 * 1024;

    private const int ThumbnailDecodeSize = 80;

    private EntryRow? _selectedEntry;
    private EncodingChoice _selectedEncoding;
    private LevelChoice _selectedLevel;
    private string _currentPath = string.Empty;
    private string _status = T("Ready");
    private string _archiveName = string.Empty;
    private string _archiveSummary = string.Empty;
    private string _archiveFormat = string.Empty;
    private string _detectedEncoding = "-";
    private string _encodingDetails = string.Empty;
    private string? _previewText;
    private BitmapImage? _previewImage;
    private string _previewHeader = T("Preview");
    private bool _isBusy;
    private double _previewZoom = 1.0;

    public MainViewModel()
    {
        EncodingChoices =
        [
            new(null, T("EncodingAuto")),
            new("utf-8", "UTF-8"),
            new("gb18030", T("SimplifiedChinese")),
            new("big5", T("TraditionalChinese")),
            new("shift_jis", T("EncodingJapanese")),
            new("euc-kr", T("EncodingKorean")),
            new("windows-1252", T("EncodingWestern")),
        ];

        _selectedEncoding = EncodingChoices[0];

        LevelChoices =
        [
            new(1, T("CompressionFast")),
            new(5, T("CompressionNormal")),
            new(9, T("CompressionMax")),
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
    public ObservableCollection<EntryRow> Entries => _rows;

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

    public string ArchiveName
    {
        get => _archiveName;
        private set
        {
            if (Set(ref _archiveName, value)) OnPropertyChanged(nameof(HasArchive));
        }
    }

    public bool HasArchive => ArchiveName.Length > 0;

    public string ArchiveSummary
    {
        get => _archiveSummary;
        private set => Set(ref _archiveSummary, value);
    }

    public string ArchiveFormat
    {
        get => _archiveFormat;
        private set => Set(ref _archiveFormat, value);
    }

    public string DetectedEncoding
    {
        get => _detectedEncoding;
        private set => Set(ref _detectedEncoding, value);
    }

    public string EncodingDetails
    {
        get => _encodingDetails;
        private set => Set(ref _encodingDetails, value);
    }

    public string Status
    {
        get => _status;
        private set => Set(ref _status, value);
    }

    private string PreviewHeader
    {
        get => _previewHeader;
        set
        {
            if (!Set(ref _previewHeader, value)) return;
            OnPropertyChanged(nameof(PreviewTitle));
            OnPropertyChanged(nameof(PreviewMetadata));
        }
    }

    public string PreviewTitle => PreviewHeader.Split('\n', 2)[0];
    public string PreviewMetadata
    {
        get
        {
            int separator = PreviewHeader.IndexOf('\n');
            return separator < 0 ? string.Empty : PreviewHeader[(separator + 1)..];
        }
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

    public string? ArchivePath => _archive?.Path;

    public bool IsWritingArchive { get; private set; }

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
        _detectionCts?.Cancel();
        if (_archive is null)
        {
            Entries.Clear();
            return;
        }

        var folders = new SortedDictionary<string, string>(StringComparer.Ordinal);   // name -> full path
        var files = new List<(string FullPath, string DisplayName, ArchiveEntryInfo Info)>();

        foreach (var (path, entry) in _paths.Under(_currentPath))
        {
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

        var rows = new List<EntryRow>(folders.Count + files.Count);
        foreach (var (name, fullPath) in folders)
        {
            var stats = _folderStats.TryGetValue(fullPath, out var s) ? s : (Files: 0, Size: 0L);
            rows.Add(EntryRow.ForFolder(name, fullPath, stats.Files, stats.Size));
        }

        foreach (var (fullPath, displayName, info) in files.OrderBy(f => f.DisplayName, StringComparer.Ordinal))
            rows.Add(EntryRow.ForEntry(info, fullPath, displayName));

        _rows.ReplaceAll(rows);
        RebuildBreadcrumbs();

        SelectedEntry = Entries.FirstOrDefault(r => !r.IsFolder) ?? Entries.FirstOrDefault();

        BeginInspection();
    }

    private void BeginInspection()
    {
        _detectionCts?.Dispose();
        var cancellation = new CancellationTokenSource();
        _detectionCts = cancellation;

        var pending = new List<EntryRow>();
        foreach (var row in Entries)
        {
            if (row.Info is null || row.IsFolder) continue;
            if (_inspectionCache.TryGetValue(row.Info.Index, out var cached))
                row.ApplyDetection(cached.Type, cached.Image);
            else
                pending.Add(row);
        }
        if (pending.Count == 0) return;

        var token = cancellation.Token;
        var archive = _archive!;
        _ = Task.Run(() =>
        {
            var buffer = new byte[FileTypeDetector.RecommendedHeadBytes];
            var unknownType = FileTypeInfo.Unknown;
            var batch = new List<(EntryRow Row, FileTypeInfo Type, ImageSource? Image)>(32);
            long lastUpdate = Stopwatch.GetTimestamp();

            void ApplyBatch()
            {
                _dispatcher.Invoke(() =>
                {
                    if (token.IsCancellationRequested) return;
                    foreach (var (row, type, image) in batch)
                    {
                        var index = row.Info!.Index;
                        if (_inspectionCache.TryAdd(index, (type, image)))
                        {
                            _inspectionOrder.Enqueue(index);
                            if (_inspectionOrder.Count > InspectionCacheLimit)
                                _inspectionCache.Remove(_inspectionOrder.Dequeue());
                        }
                        row.ApplyDetection(type, image);
                    }
                }, DispatcherPriority.Background);
                batch.Clear();
                lastUpdate = Stopwatch.GetTimestamp();
            }

            foreach (var row in pending)
            {
                if (token.IsCancellationRequested) return;
                var entry = row.Info!;
                var type = unknownType;
                BitmapImage? thumbnail = null;

                try
                {
                    byte[]? imageBytes = null;
                    // Several backends share a seek cursor. Release it before decoding
                    // images or asking the UI dispatcher to apply results.
                    lock (_archiveIo)
                    {
                        if (token.IsCancellationRequested) return;
                        int count;
                        using (var stream = archive.OpenEntry(entry.Index))
                            count = stream.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false);
                        type = PreviewService.DetectType(entry.Name, buffer.AsSpan(0, count));

                        if (type.Category == FileCategory.Image && entry.Size <= ThumbnailSizeLimit)
                        {
                            using var stream = archive.OpenEntry(entry.Index);
                            imageBytes = PreviewService.Create(entry.Name, stream, entry.Size).ImageBytes;
                        }
                    }
                    if (imageBytes is not null)
                        thumbnail = DecodeThumbnail(imageBytes, type.ImageHeight > type.ImageWidth);
                }
                catch
                {
                    // An unreadable entry stays unknown.
                }

                if (token.IsCancellationRequested) return;
                ImageSource? image = thumbnail ?? (EntryIcons.IsArchive(entry.Name, type.Category)
                    ? EntryIcons.Archive
                    : WindowsFileIcons.ForFile(entry.Name, type.Extension));
                batch.Add((row, type, image));
                if (batch.Count == 32 || Stopwatch.GetElapsedTime(lastUpdate).TotalMilliseconds >= 30)
                    ApplyBatch();
            }

            if (batch.Count > 0 && !token.IsCancellationRequested)
                ApplyBatch();
        }, token);
    }

    private sealed class FileRows : ObservableCollection<EntryRow>
    {
        public void ReplaceAll(IEnumerable<EntryRow> rows)
        {
            CheckReentrancy();
            Items.Clear();
            foreach (var row in rows) Items.Add(row);
            OnPropertyChanged(new PropertyChangedEventArgs(nameof(Count)));
            OnPropertyChanged(new PropertyChangedEventArgs("Item[]"));
            OnCollectionChanged(new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Reset));
        }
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
        Breadcrumbs.Add(new BreadcrumbItem(string.IsNullOrEmpty(archiveName) ? T("RootFolder") : archiveName, string.Empty));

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
                Title = T("Open"),
                Filter = T("OpenFilter"),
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
            _detectionCts?.Cancel();
            lock (_archiveIo) _archive?.Dispose();
            _archive = null;
            _paths.Clear();
            _folderStats.Clear();
            _inspectionCache.Clear();
            _inspectionOrder.Clear();
            Entries.Clear();
            ClearPreview();

            _archive = _service.Open(path, _selectedEncoding.Codec, Password);
            _paths.Build(_archive.Entries);
            BuildFolderStats();

            string codec = _archive.Encoding.DisplayName;
            DetectedEncoding = _archive.Encoding.Trusted ? T("TrustedEncoding", codec) : T("GuessedEncoding", codec);

            var scores = _archive.Encoding.Scores;
            string ranking = scores.Count > 1
                ? T("EncodingCandidates") + string.Join(" / ", scores.Take(3).Select(s => $"{s.DisplayName} {s.Score:0.0}"))
                : string.Empty;

            int folderCount = _folderStats.Count;
            ArchiveFormat = _archive.KindDisplay;
            ArchiveSummary = T("FilesCount", _archive.Entries.Count(e => !e.IsDirectory)) +
                             T("FoldersCount", folderCount, _archive.TotalSizeText);
            ArchiveName = Path.GetFileName(path);

            int flagged = _archive.Entries.Count(e => e.RiskNote is not null);
            Status = flagged > 0
                ? T("FlaggedCount", flagged)
                : _archive.Note ?? T("Opened");
            EncodingDetails = T("DetectedEncodingLabel", DetectedEncoding, ranking) +
                              (_archive.Note is { } note ? $"\n{note}" : string.Empty);

            NavigateTo(string.Empty);
        }
        catch (Exception ex)
        {
            Status = T("OpenFailed") + ex.Message;
            ArchiveName = string.Empty;
            DetectedEncoding = "-";
            _paths.Clear();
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
        foreach (var (normalizedPath, entry) in _paths.Under(string.Empty))
        {
            string path = normalizedPath;
            if (entry.IsDirectory) path = path.TrimEnd('/') + "/";

            int files = entry.IsDirectory ? 0 : 1;
            long size = entry.IsDirectory ? 0 : entry.Size;
            int slash = path.LastIndexOf('/');

            while (slash > 0)
            {
                string folder = path[..(slash + 1)];
                var totals = _folderStats.GetValueOrDefault(folder);
                _folderStats[folder] = (totals.Files + files, totals.Size + size);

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
        Status = T("Checking", Path.GetFileName(path));
        try
        {
            bool passed = await Task.Run(() => _service.CheckIntegrity(path, password));
            Status = passed
                ? T("CheckPassed")
                : T("CheckFailed");
        }
        catch (Exception ex)
        {
            Status = T("CheckError") + ex.Message;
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
            Title = T("ExtractDestination"),
            InitialDirectory = Path.GetDirectoryName(_archive.Path),
        };
        if (dialog.ShowDialog() != true) return;

        ExtractTo(dialog.FolderName, filter: null, label: T("All"));
    }

    private void ExtractSelected()
    {
        if (_archive is null || _selectedEntry is null) return;

        var dialog = new OpenFolderDialog
        {
            Title = T("ExtractDestination"),
            InitialDirectory = Path.GetDirectoryName(_archive.Path),
        };
        if (dialog.ShowDialog() != true) return;

        if (_selectedEntry.IsFolder)
        {
            // everything under the selected folder
            string prefix = _selectedEntry.FullPath;
            ExtractTo(dialog.FolderName,
                e => e.Name.Replace('\\', '/').StartsWith(prefix, StringComparison.Ordinal),
                T("FolderLabel", _selectedEntry.Name));
        }
        else
        {
            int index = _selectedEntry.Info!.Index;
            ExtractTo(dialog.FolderName, e => e.Index == index, _selectedEntry.Name);
        }
    }

    private async void ExtractTo(string destination, Func<ArchiveEntryInfo, bool>? filter, string label)
    {
        if (_archive is not { } archive || IsBusy) return;
        IsBusy = true;
        IsWritingArchive = true;

        try
        {
            var progress = new ExtractStatusProgress(new Progress<ExtractProgress>(p =>
                Status = T("ExtractProgress", p.Current, p.Total, p.EntryName)));

            var report = await Task.Run(() =>
            {
                lock (_archiveIo)
                    return _service.Extract(archive, destination, null, progress, default, filter);
            });

            string summary = T("ExtractDone", label, report.Written, report.Skipped, report.Failed, destination);
            if (report.Messages.Count > 0)
                summary += T("ExtractNotes", report.Messages.Count, report.Messages[0]);

            Status = summary;
        }
        catch (Exception ex)
        {
            Status = T("ExtractFailed") + ex.Message;
        }
        finally
        {
            IsWritingArchive = false;
            IsBusy = false;
        }
    }

    private sealed class ExtractStatusProgress(IProgress<ExtractProgress> target) : IProgress<ExtractProgress>
    {
        private long _lastReport;

        public void Report(ExtractProgress update)
        {
            if (_lastReport != 0 && Stopwatch.GetElapsedTime(_lastReport).TotalMilliseconds < 50)
                return;
            _lastReport = Stopwatch.GetTimestamp();
            target.Report(update);
        }
    }

    // -------------------------------------------------------------- compress

    public async void CreateArchive(string? preselectedSource)
    {
        if (IsBusy) return;
        string source;

        if (!string.IsNullOrEmpty(preselectedSource) && (Directory.Exists(preselectedSource) || File.Exists(preselectedSource)))
        {
            source = preselectedSource;
        }
        else
        {
            var picker = new OpenFolderDialog { Title = T("ChooseFolder") };
            if (picker.ShowDialog() != true) return;
            source = picker.FolderName;
        }

        bool isDirectory = Directory.Exists(source);
        string suggested = isDirectory ? Path.GetFileName(source) : Path.GetFileNameWithoutExtension(source);
        if (string.IsNullOrWhiteSpace(suggested)) suggested = "archive";

        var save = new SaveFileDialog
        {
            Title = T("SaveArchive"),
            FileName = suggested + ".zip",
            InitialDirectory = Path.GetDirectoryName(source),
            Filter = T("SaveFilter"),
        };
        if (save.ShowDialog() != true) return;

        IsBusy = true;
        IsWritingArchive = true;
        Status = T("Compressing");

        try
        {
            string destination = save.FileName;
            var options = new CompressOptions
            {
                Kind = Path.GetExtension(destination).Equals(".7z", StringComparison.OrdinalIgnoreCase)
                    ? ArchiveKind.SevenZip
                    : ArchiveKind.Zip,
                Password = string.IsNullOrEmpty(Password) ? null : Password,
                CompressionLevel = SelectedLevel.Level,
            };
            await Task.Run(() => _service.Compress([source], destination, options));

            Status = T("Compressed", destination, ArchiveEntryInfo.FormatSize(new FileInfo(destination).Length));
        }
        catch (Exception ex)
        {
            Status = T("CompressFailed") + ex.Message;
        }
        finally
        {
            IsWritingArchive = false;
            IsBusy = false;
        }
    }

    // --------------------------------------------------------------- preview

    private void ClearPreview()
    {
        PreviewText = null;
        PreviewImage = null;
        PreviewHeader = T("Preview");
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
            PreviewHeader = T("FolderPreviewTitle", _selectedEntry.Name, _selectedEntry.FolderFileCount);
            PreviewText =
                T("FolderPreviewPath", _selectedEntry.FullPath) +
                T("FolderPreviewCount", _selectedEntry.FolderFileCount) +
                T("FolderPreviewSize", ArchiveEntryInfo.FormatSize(_selectedEntry.FolderTotalSize)) +
                T("OpenFolderHint");
            return;
        }

        var info = _selectedEntry.Info!;
        PreviewHeader = _selectedEntry.FullPath;

        try
        {
            PreviewResult result;
            lock (_archiveIo)
            {
                using var stream = _archive.OpenEntry(info.Index);
                result = PreviewService.Create(info.Name, stream, info.Size);
            }

            // Lead the header with what the file actually IS - the extension alone is often
            // wrong, and for a binary it is the only thing that makes the pane meaningful.
            PreviewHeader = $"{_selectedEntry.FullPath}\n" +
                            $"{result.Type.Display}   ·   {ArchiveEntryInfo.FormatSize(info.Size)}" +
                            (string.IsNullOrEmpty(_selectedEntry.Modified) ? string.Empty : $"   ·   {_selectedEntry.Modified}");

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
                    if (result.EncodingName is { } enc) PreviewHeader += T("PreviewEncoding", enc);
                    if (result.Truncated) PreviewHeader += T("PreviewTruncated");
                    break;

                default:
                    PreviewImage = null;
                    PreviewText = result.Message ?? T("NoPreview");
                    break;
            }
        }
        catch (Exception ex)
        {
            PreviewImage = null;
            PreviewText = T("PreviewError") + ex.Message +
                          (info.IsEncrypted && string.IsNullOrEmpty(Password) ? T("EncryptedPreview") : string.Empty);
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
