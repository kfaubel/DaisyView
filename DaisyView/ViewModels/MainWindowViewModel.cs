using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Input;
using System.Windows.Threading;
using DaisyView.Constants;
using DaisyView.Models;
using DaisyView.Services;

namespace DaisyView.ViewModels;

/// <summary>
/// Base class for ViewModels to implement INotifyPropertyChanged
/// </summary>
public class ViewModelBase : System.ComponentModel.INotifyPropertyChanged
{
    public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;

    protected void OnPropertyChanged(string propertyName)
    {
        PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(propertyName));
    }
}

/// <summary>
/// Event args for folder navigation
/// </summary>
public class FolderNavigationEventArgs : EventArgs
{
    public required string FolderPath { get; set; }
}

/// <summary>
/// ViewModel for the main application window
/// Coordinates between the file system tree view and thumbnail view
/// </summary>
public class MainWindowViewModel : ViewModelBase, IDisposable
{
    private const int SessionFolderCacheCapacity = 10;

    private bool _disposed = false;
    private readonly SettingsService _settingsService;
    private readonly LoggingService _loggingService;
    private readonly FileSystemService _fileSystemService;
    private readonly ThumbnailService _thumbnailService;
    private readonly FitsImageService _fitsImageService;
    private bool _isNavigating = false;
    private CancellationTokenSource? _folderLoadCancellationTokenSource;
    private long _navigationGeneration;

    private ObservableCollection<TreeNode> _rootNodes = new();
    private TreeNode? _activeFolder;
    private ObservableCollection<ImageFile> _images = new();
    private ImageFile? _activeImage;
    private bool _randomEnabled;
    private bool _isFavorite;
    private string _thumbnailSize = "Medium";
    private string _thumbnailAspectRatio = AppConstants.ThumbnailAspectRatios.Widescreen16x9;
    private List<string> _favorites = new();
    private bool _audioEnabled = true;
    private int _lastPriorityStartIndex = -1;
    private int _lastPriorityEndIndex = -1;
    private string? _currentFolderPath;
    private List<string> _selectedFolderPaths = new();
    private bool _isMergedFolderView;
    private double _treeViewWidth = 250;
    private string? _favoritesFolderPath;
    private string? _currentViewStateKey;
    private readonly List<string> _navigationHistory = new();
    private bool _isSlideshowOpen;
    private Views.SlideshowWindow? _floatingViewerWindow;
    private readonly DispatcherTimer _fileSystemRefreshTimer;
    private readonly DispatcherTimer _settingsAutoSaveTimer;
    private string? _pendingFileSystemRefreshFolder;
    private bool _pendingMergedFileSystemRefresh;
    private string? _watchedSingleFolderPath;
    private readonly Dictionary<string, List<ImageFile>> _sessionFolderCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly LinkedList<string> _sessionFolderCacheLru = new();
    private readonly object _sessionFolderCacheLock = new();
    private readonly CancellationTokenSource _cacheWarmupCancellationTokenSource = new();

    // Commands
    private ICommand? _navigateToFolderCommand;
    private ICommand? _toggleFavoriteCommand;
    private ICommand? _toggleRandomCommand;
    private ICommand? _markImageCommand;
    private ICommand? _openSlideshowCommand;
    private ICommand? _toggleAudioCommand;
    private ICommand? _expandFolderCommand;
    private ICommand? _selectAllCommand;
    private ICommand? _invertSelectionCommand;

    public event EventHandler<FolderNavigationEventArgs>? FolderNavigated;

    public ObservableCollection<TreeNode> RootNodes
    {
        get => _rootNodes;
        set { _rootNodes = value; OnPropertyChanged(nameof(RootNodes)); }
    }

    public TreeNode? ActiveFolder
    {
        get => _activeFolder;
        set { _activeFolder = value; OnPropertyChanged(nameof(ActiveFolder)); }
    }

    public ObservableCollection<ImageFile> Images
    {
        get => _images;
        set 
        { 
            if (_images != null)
            {
                foreach (var img in _images)
                {
                    img.PropertyChanged -= Image_PropertyChanged;
                }
            }
            _images = value; 
            if (_images != null)
            {
                foreach (var img in _images)
                {
                    img.PropertyChanged += Image_PropertyChanged;
                }
            }
            OnPropertyChanged(nameof(Images));
        }
    }

    private void Image_PropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ImageFile.IsMarked))
        {
            OnPropertyChanged(nameof(MoveButtonEnabled));
            OnPropertyChanged(nameof(MarkedCount));
        }
    }

    /// <summary>
    /// Gets the count of marked/selected images
    /// </summary>
    public int MarkedCount => Images.Count(i => i.IsMarked);

    public ImageFile? ActiveImage
    {
        get => _activeImage;
        set
        {
            _activeImage = value;
            OnPropertyChanged(nameof(ActiveImage));
            if (!string.IsNullOrWhiteSpace(_currentViewStateKey) && value != null)
                _settingsService.SetLastActiveImage(_currentViewStateKey, value.FileName);
        }
    }

    public bool RandomEnabled
    {
        get => _randomEnabled;
        set { _randomEnabled = value; OnPropertyChanged(nameof(RandomEnabled)); }
    }

    public bool IsFavorite
    {
        get => _isFavorite;
        set { _isFavorite = value; OnPropertyChanged(nameof(IsFavorite)); }
    }

    public string ThumbnailSize
    {
        get => _thumbnailSize;
        set { _thumbnailSize = value; OnPropertyChanged(nameof(ThumbnailSize)); OnPropertyChanged(nameof(ThumbnailSizePixels)); OnPropertyChanged(nameof(ThumbnailHeightPixels)); }
    }

    public string ThumbnailAspectRatio
    {
        get => _thumbnailAspectRatio;
        set
        {
            if (_thumbnailAspectRatio != value)
            {
                _thumbnailAspectRatio = value;
                OnPropertyChanged(nameof(ThumbnailAspectRatio));
                OnPropertyChanged(nameof(ThumbnailHeightPixels));
            }
        }
    }

    /// <summary>
    /// Gets the thumbnail size in pixels for binding to UI
    /// </summary>
    public int ThumbnailSizePixels
    {
        get => ThumbnailService.GetThumbnailSizePixels(_thumbnailSize);
    }

    /// <summary>
    /// Gets the thumbnail height in pixels based on the selected aspect ratio
    /// </summary>
    public int ThumbnailHeightPixels
    {
        get
        {
            var (widthUnits, heightUnits) = AppConstants.ThumbnailAspectRatios.GetDimensions(_thumbnailAspectRatio);
            return Math.Max(1, (int)Math.Round((double)ThumbnailSizePixels * heightUnits / widthUnits));
        }
    }

    public List<string> Favorites
    {
        get => _favorites;
        set { _favorites = value; OnPropertyChanged(nameof(Favorites)); }
    }

    public bool MoveButtonEnabled
    {
        get => Images.Any(i => i.IsMarked);
    }

    private bool _hasClipboardContent = false;

    public bool HasClipboardContent
    {
        get => _hasClipboardContent;
        set { _hasClipboardContent = value; OnPropertyChanged(nameof(HasClipboardContent)); }
    }

    /// <summary>
    /// Tracks files that were cut (for move operation) - these should be deleted after successful paste
    /// </summary>
    private List<string> _cutFiles = new();

    /// <summary>
    /// Gets or sets the list of files that were cut and pending deletion after paste
    /// </summary>
    public List<string> CutFiles
    {
        get => _cutFiles;
        set { _cutFiles = value; }
    }

    private string _statusMessage = "";

    public string StatusMessage
    {
        get => _statusMessage;
        set { _statusMessage = value; OnPropertyChanged(nameof(StatusMessage)); }
    }

    public bool AudioEnabled
    {
        get => _audioEnabled;
        set { _audioEnabled = value; OnPropertyChanged(nameof(AudioEnabled)); }
    }

    public bool IsNavigating
    {
        get => _isNavigating;
        set { _isNavigating = value; }
    }

    /// <summary>
    /// Gets whether fullscreen slideshow is currently open.
    /// Used to suppress non-essential UI refresh churn while animated media is playing.
    /// </summary>
    public bool IsSlideshowOpen
    {
        get => _isSlideshowOpen;
        private set => _isSlideshowOpen = value;
    }

    public bool IsMergedFolderView
    {
        get => _isMergedFolderView;
        private set
        {
            if (_isMergedFolderView != value)
            {
                _isMergedFolderView = value;
                OnPropertyChanged(nameof(IsMergedFolderView));
            }
        }
    }

    /// <summary>
    /// Gets or sets the width of the tree view panel
    /// </summary>
    public double TreeViewWidth
    {
        get => _treeViewWidth;
        set
        {
            if (Math.Abs(_treeViewWidth - value) > 0.1)
            {
                _treeViewWidth = value;
                OnPropertyChanged(nameof(TreeViewWidth));
                
                // Save to settings
                try
                {
                    _settingsService.UpdateSetting(s => s.TreeViewWidth = value);
                }
                catch (Exception ex)
                {
                    _loggingService.LogError("Failed to save tree view width", ex);
                }
            }
        }
    }

    // Command Properties
    public ICommand NavigateToFolderCommand => _navigateToFolderCommand ??= new RelayCommand<string>(path => NavigateToFolder(path));
    public ICommand ToggleFavoriteCommand => _toggleFavoriteCommand ??= new RelayCommand(_ => ToggleFavorite(), _ => ActiveFolder != null);
    public ICommand ToggleRandomCommand => _toggleRandomCommand ??= new RelayCommand(_ => ToggleRandom(), _ => (ActiveFolder != null || IsMergedFolderView) && Images.Count > 0);
    public ICommand MarkImageCommand => _markImageCommand ??= new RelayCommand<ImageFile>(MarkImage, img => img != null);
    public ICommand OpenSlideshowCommand => _openSlideshowCommand ??= new RelayCommand(_ => OpenSlideshow(), _ => Images.Count > 0);
    public ICommand ToggleAudioCommand => _toggleAudioCommand ??= new RelayCommand(_ => ToggleAudio());
    public ICommand ExpandFolderCommand => _expandFolderCommand ??= new RelayCommand<TreeNode>(ExpandFolder, node => node != null);
    public ICommand SelectAllCommand => _selectAllCommand ??= new RelayCommand(_ => SelectAll(), _ => Images.Count > 0);
    public ICommand InvertSelectionCommand => _invertSelectionCommand ??= new RelayCommand(_ => InvertSelection(), _ => Images.Count > 0);

    /// <summary>
    /// Gets the settings service for shared access (e.g., window placement saving)
    /// </summary>
    public SettingsService SettingsService => _settingsService;

    public MainWindowViewModel()
    {
        _settingsService = new SettingsService();
        _loggingService = new LoggingService(_settingsService);
        _fileSystemService = new FileSystemService(_loggingService);
        _thumbnailService = new ThumbnailService(_loggingService);
        _fitsImageService = new FitsImageService(_loggingService);
        _fileSystemRefreshTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(300)
        };
        _fileSystemRefreshTimer.Tick += FileSystemRefreshTimer_Tick;
        _settingsAutoSaveTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMinutes(1)
        };
        _settingsAutoSaveTimer.Tick += SettingsAutoSaveTimer_Tick;

        // Subscribe to file system changes to refresh the view when files are added/removed
        _fileSystemService.FileSystemChanged += OnFileSystemChanged;

        LoadRootDrivesSync();
        LoadLastActiveFolder();
        LoadFavorites();
        LoadThumbnailSize();
        LoadTreeViewWidth();
        _settingsAutoSaveTimer.Start();
        _ = WarmFavoriteFolderCachesAsync(_cacheWarmupCancellationTokenSource.Token);
    }

    /// <summary>
    /// Handles file system changes (files added, deleted, renamed in the current folder)
    /// </summary>
    private void OnFileSystemChanged(object? sender, System.IO.FileSystemEventArgs e)
    {
        if (IsSlideshowOpen)
        {
            _loggingService.LogTrace("Skipping file system refresh during slideshow: {ChangeType} - {Path}", e.ChangeType, e.FullPath);
            return;
        }

        _loggingService.LogTrace("File system change detected: {ChangeType} - {Path}", e.ChangeType, e.FullPath);

        if (IsMergedFolderView)
        {
            System.Windows.Application.Current?.Dispatcher.BeginInvoke(() =>
            {
                var changedPath = e.FullPath;
                var isFromSelectedFolder = _selectedFolderPaths.Any(folder =>
                    changedPath.StartsWith(folder, StringComparison.OrdinalIgnoreCase));

                if (isFromSelectedFolder)
                {
                    _pendingMergedFileSystemRefresh = true;
                    _fileSystemRefreshTimer.Stop();
                    _fileSystemRefreshTimer.Start();
                }
            });
            return;
        }

        if (ActiveFolder != null)
        {
            System.Windows.Application.Current?.Dispatcher.BeginInvoke(() =>
            {
                if (IsFileSystemChangeInFolder(e, ActiveFolder.FullPath))
                {
                    _pendingFileSystemRefreshFolder = ActiveFolder.FullPath;
                    _fileSystemRefreshTimer.Stop();
                    _fileSystemRefreshTimer.Start();
                }
            });
        }
    }

    public static bool IsFileSystemChangeInFolder(System.IO.FileSystemEventArgs e, string? folderPath)
    {
        if (e == null || string.IsNullOrWhiteSpace(folderPath))
            return false;

        var parentPath = System.IO.Path.GetDirectoryName(e.FullPath);
        return parentPath != null
            && string.Equals(parentPath.TrimEnd(System.IO.Path.DirectorySeparatorChar),
                folderPath.TrimEnd(System.IO.Path.DirectorySeparatorChar),
                StringComparison.OrdinalIgnoreCase);
    }

    private void FileSystemRefreshTimer_Tick(object? sender, EventArgs e)
    {
        _fileSystemRefreshTimer.Stop();

        if (_pendingMergedFileSystemRefresh)
        {
            _pendingMergedFileSystemRefresh = false;
            var selectedFolders = _selectedFolderPaths.ToList();
            NavigateToFolders(selectedFolders);
            return;
        }

        var folderPath = _pendingFileSystemRefreshFolder;
        _pendingFileSystemRefreshFolder = null;
        if (string.IsNullOrWhiteSpace(folderPath))
            return;

        RefreshCurrentFolderSubfolders();
        NavigateToFolder(folderPath, forceRescan: true);
    }

    private void SettingsAutoSaveTimer_Tick(object? sender, EventArgs e)
    {
        try
        {
            _settingsService.SaveSettings();
            _loggingService.LogTrace("Autosaved application settings snapshot");
        }
        catch (Exception ex)
        {
            _loggingService.LogError("Failed to autosave settings snapshot", ex);
        }
    }

    /// <summary>
    /// Refreshes the subfolders of the current active folder in the tree view
    /// </summary>
    private void RefreshCurrentFolderSubfolders()
    {
        if (ActiveFolder == null)
            return;

        RefreshFolderNodeChildren(ActiveFolder);
    }

    /// <summary>
    /// Reloads the immediate child nodes for a tree node.
    /// </summary>
    public void RefreshFolderNodeChildren(TreeNode? node)
    {
        if (node == null || string.IsNullOrWhiteSpace(node.FullPath) || !_fileSystemService.PathExists(node.FullPath))
            return;

        try
        {
            node.Children.Clear();
            var subfolders = _fileSystemService.GetSubfolders(node.FullPath, node);
            foreach (var subfolder in subfolders)
            {
                node.Children.Add(subfolder);
            }

            _loggingService.LogTrace("Refreshed subfolders for: {FolderPath}", node.FullPath);
        }
        catch (Exception ex)
        {
            _loggingService.LogError("Failed to refresh subfolders for {FolderPath}", ex, node.FullPath);
        }
    }

    /// <summary>
    /// Loads the root drives into the tree view synchronously but with per-drive timeouts
    /// </summary>
    private void LoadRootDrivesSync()
    {
        try
        {
            _loggingService.LogTrace("LoadRootDrives START");
            var drives = _fileSystemService.GetRootDrives();
            RootNodes = new ObservableCollection<TreeNode>(drives);
            _loggingService.LogTrace("Loaded {DriveCount} root drives", drives.Count);
        }
        catch (Exception ex)
        {
            _loggingService.LogError("Failed to load root drives", ex);
            RootNodes = new ObservableCollection<TreeNode>();
        }
    }

    /// <summary>
    /// Loads the last active folder from settings
    /// </summary>
    private void LoadLastActiveFolder()
    {
        _loggingService.LogTrace("LoadLastActiveFolder() START");
        try
        {
            var lastPath = _settingsService.GetLastActiveFolderPath();
            _loggingService.LogTrace("Last active folder from settings: {Path}", lastPath ?? "null");
            
            if (!string.IsNullOrEmpty(lastPath))
            {
                // Check path existence with a timeout to avoid hanging on network drives
                var checkTask = Task.Run(() => _fileSystemService.PathExists(lastPath));
                var pathExists = checkTask.Wait(TimeSpan.FromSeconds(2)) && checkTask.Result;
                
                if (pathExists)
                {
                    _loggingService.LogTrace("Path exists, calling NavigateToFolder");
                    NavigateToFolder(lastPath);
                }
                else
                {
                    _loggingService.LogTrace("Path is unreachable or does not exist, using default");
                }
            }
            else
            {
                _loggingService.LogTrace("Path is null");
            }
        }
        catch (Exception ex)
        {
            _loggingService.LogError("LoadLastActiveFolder exception", ex);
        }
    }

    /// <summary>
    /// Loads favorite folders from settings, removing any that no longer exist
    /// </summary>
    private void LoadFavorites()
    {
        try
        {
            // Clean up any favorites that no longer exist on startup
            var removedCount = _settingsService.CleanupInvalidFavorites();
            if (removedCount > 0)
            {
                _loggingService.LogInfo("Removed {Count} invalid favorite folder(s) that no longer exist", removedCount);
            }
            
            Favorites = new List<string>(_settingsService.GetFavoriteFolders());
        }
        catch (Exception ex)
        {
            _loggingService.LogError("Failed to load favorites", ex);
        }
    }

    private bool TryGetSessionFolderCache(string folderPath, out List<ImageFile> images)
    {
        lock (_sessionFolderCacheLock)
        {
            if (!_sessionFolderCache.TryGetValue(folderPath, out var cachedImages))
            {
                images = new List<ImageFile>();
                return false;
            }

            // Update LRU: move to front since it was just accessed
            if (_sessionFolderCacheLru.Contains(folderPath))
            {
                _sessionFolderCacheLru.Remove(folderPath);
            }
            _sessionFolderCacheLru.AddFirst(folderPath);
            images = cachedImages;
            return true;
        }
    }

    private void StoreSessionFolderCache(string folderPath, List<ImageFile> images)
    {
        lock (_sessionFolderCacheLock)
        {
            _sessionFolderCache[folderPath] = images;
            _sessionFolderCacheLru.Remove(folderPath);
            _sessionFolderCacheLru.AddFirst(folderPath);

            while (_sessionFolderCacheLru.Count > SessionFolderCacheCapacity)
            {
                var evictedFolder = _sessionFolderCacheLru.Last?.Value;
                if (string.IsNullOrWhiteSpace(evictedFolder))
                    break;

                _sessionFolderCacheLru.RemoveLast();
                _sessionFolderCache.Remove(evictedFolder);
                _loggingService.LogTrace("Evicted folder from session cache: {FolderPath}", evictedFolder);
            }
        }
    }

    private async Task WarmFavoriteFolderCachesAsync(CancellationToken cancellationToken)
    {
        try
        {
            // Prioritize startup responsiveness: let active folder load first.
            await Task.Delay(TimeSpan.FromSeconds(2), cancellationToken);

            var favoriteFolders = _settingsService.GetFavoriteFolders()
                .Where(path => !string.IsNullOrWhiteSpace(path))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            foreach (var favoriteFolder in favoriteFolders)
            {
                cancellationToken.ThrowIfCancellationRequested();

                // Skip warm-up if navigation is in progress; don't block user interaction.
                // If user is navigating, cancel cache work and retry later.
                int navigationWaitRetries = 0;
                while (_isNavigating && !_disposed && navigationWaitRetries < 2)
                {
                    await Task.Delay(250, cancellationToken);
                    navigationWaitRetries++;
                }

                // If still navigating after retries, skip this folder and move to next
                if (_isNavigating)
                {
                    _loggingService.LogTrace("Session cache warm-up: skipping {FolderPath}, navigation in progress", favoriteFolder);
                    continue;
                }

                if (!_fileSystemService.PathExists(favoriteFolder))
                    continue;

                if (!TryGetSessionFolderCache(favoriteFolder, out var cachedImages))
                {
                    cachedImages = await _fileSystemService.GetImageFilesAsync(favoriteFolder, false);
                    StoreSessionFolderCache(favoriteFolder, cachedImages);
                    _loggingService.LogInfo(
                        "Session cache warm-up: loaded favorite folder {FolderPath} with {MediaCount} media files",
                        favoriteFolder,
                        cachedImages.Count);
                }

                // Brief interruptibility check before thumbnail preload
                cancellationToken.ThrowIfCancellationRequested();
                if (_isNavigating)
                {
                    _loggingService.LogTrace("Session cache warm-up: cancelled during thumbnail preload for {FolderPath}", favoriteFolder);
                    continue;
                }

                await _thumbnailService.PreloadThumbnailsForImagesAsync(cachedImages, cancellationToken);
                _loggingService.LogTrace(
                    "Session cache warm-up: preloaded thumbnails for favorite folder {FolderPath}",
                    favoriteFolder);
            }
        }
        catch (OperationCanceledException)
        {
            _loggingService.LogTrace("Favorite folder cache warm-up cancelled");
        }
        catch (Exception ex)
        {
            _loggingService.LogWarning("Favorite folder cache warm-up failed: {Message}", ex.Message);
        }
    }

    /// <summary>
    /// Loads the thumbnail size from settings
    /// </summary>
    private void LoadThumbnailSize()
    {
        try
        {
            var settings = _settingsService.GetSettings();
            ThumbnailSize = settings.ThumbnailSize;
            ThumbnailAspectRatio = settings.ThumbnailAspectRatio;
            _thumbnailService.SetThumbnailSize(settings.ThumbnailSize);
        }
        catch (Exception ex)
        {
            _loggingService.LogError("Failed to load thumbnail size", ex);
        }
    }

    /// <summary>
    /// Loads the tree view width from settings
    /// </summary>
    private void LoadTreeViewWidth()
    {
        try
        {
            var settings = _settingsService.GetSettings();
            _treeViewWidth = settings.TreeViewWidth;
            OnPropertyChanged(nameof(TreeViewWidth));
        }
        catch (Exception ex)
        {
            _loggingService.LogError("Failed to load tree view width", ex);
        }
    }

    /// <summary>
    /// Navigates to a specific folder
    /// </summary>
    public void NavigateToFolder(string? folderPath, TreeNode? sourceNode = null, bool addToHistory = true, bool forceRescan = false)
    {
        _loggingService.LogTrace("NavigateToFolder called with: {Path}", folderPath ?? "null");
        if (string.IsNullOrEmpty(folderPath))
        {
            return;
        }

        _folderLoadCancellationTokenSource?.Cancel();
        _folderLoadCancellationTokenSource?.Dispose();
        _folderLoadCancellationTokenSource = new CancellationTokenSource();
        var navigationGeneration = Interlocked.Increment(ref _navigationGeneration);
        _ = NavigateToFolderAsync(
            folderPath,
            sourceNode,
            addToHistory,
            forceRescan,
            navigationGeneration,
            _folderLoadCancellationTokenSource);
    }

    /// <summary>
    /// Cancels the currently running folder load operation
    /// </summary>
    public void CancelFolderLoad()
    {
        _folderLoadCancellationTokenSource?.Cancel();
        _loggingService.LogTrace("Folder load cancellation requested");
    }

    /// <summary>
    /// Navigates to a merged view of multiple folders.
    /// </summary>
    public void NavigateToFolders(List<string> folderPaths)
    {
        if (folderPaths == null || folderPaths.Count == 0)
            return;

        _folderLoadCancellationTokenSource?.Cancel();
        _folderLoadCancellationTokenSource?.Dispose();
        _folderLoadCancellationTokenSource = new CancellationTokenSource();
        var navigationGeneration = Interlocked.Increment(ref _navigationGeneration);
        _ = NavigateToFoldersAsync(folderPaths, navigationGeneration, _folderLoadCancellationTokenSource);
    }

    /// <summary>
    /// Asynchronously navigates to a folder and loads images without blocking the UI
    /// </summary>
    private async Task NavigateToFolderAsync(
        string? folderPath,
        TreeNode? sourceNode,
        bool addToHistory,
        bool forceRescan,
        long navigationGeneration,
        CancellationTokenSource cancellationTokenSource)
    {
        _loggingService.LogTrace("NavigateToFolderAsync START for: {Path}", folderPath);
        
        if (string.IsNullOrEmpty(folderPath))
            return;

        var navigationStopwatch = Stopwatch.StartNew();

        _isNavigating = true;

        try
        {
            if (!_fileSystemService.PathExists(folderPath))
            {
                _loggingService.LogWarning("Attempted to navigate to non-existent folder: {FolderPath}", folderPath);
                return;
            }

            _loggingService.LogUserAction("Navigate to folder", folderPath);

            // Record history before changing path
            if (addToHistory && _currentFolderPath != null && !string.Equals(_currentFolderPath, folderPath, StringComparison.OrdinalIgnoreCase))
            {
                _navigationHistory.Add(_currentFolderPath);
                if (_navigationHistory.Count > 100)
                    _navigationHistory.RemoveAt(0);
            }

            // Track Favorites folder path if we're navigating into/through one
            var dir = new System.IO.DirectoryInfo(folderPath);
            var candidate = dir;
            while (candidate != null)
            {
                if (string.Equals(candidate.Name, "Favorites", StringComparison.OrdinalIgnoreCase))
                {
                    _favoritesFolderPath = candidate.FullName;
                    break;
                }
                candidate = candidate.Parent;
            }

            IsMergedFolderView = false;
            _selectedFolderPaths.Clear();

            // When navigation comes from a tree node click, rescan that branch in-place first
            // so new/missing subdirectories are reflected immediately.
            if (sourceNode != null)
            {
                var refreshStopwatch = Stopwatch.StartNew();
                RefreshFolderNodeChildren(sourceNode);
                _loggingService.LogInfo(
                    "Folder load milestone: source-node refresh for {FolderPath} in {ElapsedMs}ms",
                    sourceNode.FullPath,
                    refreshStopwatch.ElapsedMilliseconds);
            }

            // Cancel thumbnail generation for the previous folder
            _thumbnailService.CancelBackgroundGeneration();

            // Clear images immediately so old tiles disappear and the grid shows blank placeholders
            Images = new ObservableCollection<ImageFile>();
            StatusMessage = "Loading folder contents...";

            // Load images from the new folder asynchronously with progress reporting
            var shouldForceRescan = forceRescan;
            List<ImageFile> images;
            if (!shouldForceRescan && TryGetSessionFolderCache(folderPath, out var cachedImages))
            {
                images = cachedImages;
                StatusMessage = "Loading from in-memory cache...";
                _loggingService.LogInfo(
                    "Folder load milestone: session-cache hit for {FolderPath} in {ElapsedMs}ms ({MediaCount} media files)",
                    folderPath,
                    navigationStopwatch.ElapsedMilliseconds,
                    images.Count);
            }
            else
            {
                var progress = new Progress<(int current, int total, string status)>(p =>
                {
                    if (navigationGeneration == Volatile.Read(ref _navigationGeneration))
                    {
                        StatusMessage = p.status;
                    }
                });

                images = await _fileSystemService.GetImageFilesAsync(
                    folderPath,
                    shouldForceRescan,
                    progress,
                    cancellationTokenSource.Token);
                if (navigationGeneration == Volatile.Read(ref _navigationGeneration)
                    && !cancellationTokenSource.IsCancellationRequested)
                {
                    StoreSessionFolderCache(folderPath, images);
                }
            }

            if (navigationGeneration != Volatile.Read(ref _navigationGeneration)
                || cancellationTokenSource.IsCancellationRequested)
            {
                throw new OperationCanceledException(cancellationTokenSource.Token);
            }
            
            _loggingService.LogInfo(
                "Folder load milestone: list-ready for {FolderPath} in {ElapsedMs}ms ({MediaCount} media files)",
                folderPath,
                navigationStopwatch.ElapsedMilliseconds,
                images.Count);

            StatusMessage = $"Found {images.Count} media file(s). Rendering tiles...";
            Images = new ObservableCollection<ImageFile>(images);
            _currentFolderPath = folderPath;
            _currentViewStateKey = GetFolderViewStateKey(folderPath);

            _loggingService.LogInfo(
                "Folder load milestone: images-bound for {FolderPath} in {ElapsedMs}ms",
                folderPath,
                navigationStopwatch.ElapsedMilliseconds);

            _ = LogFolderUiSettleAsync(folderPath, images.Count, navigationStopwatch);

            // Restore last active image for this folder, or fall back to first image
            var lastActiveFileName = _settingsService.GetLastActiveImage(_currentViewStateKey);
            var restoredImage = lastActiveFileName != null
                ? images.FirstOrDefault(i => string.Equals(i.FileName, lastActiveFileName, StringComparison.OrdinalIgnoreCase))
                : null;

            if (restoredImage != null)
            {
                restoredImage.IsActive = true;
                ActiveImage = restoredImage;
            }
            else if (images.Count > 0)
            {
                images[0].IsActive = true;
                ActiveImage = images[0];
            }
            else
            {
                ActiveImage = null;
            }

            // Update settings
            _settingsService.SetLastActiveFolderPath(folderPath);

            // Watch this folder for changes
            if (!string.IsNullOrWhiteSpace(_watchedSingleFolderPath)
                && !string.Equals(_watchedSingleFolderPath, folderPath, StringComparison.OrdinalIgnoreCase))
            {
                _fileSystemService.UnwatchFolder(_watchedSingleFolderPath);
            }
            _fileSystemService.WatchFolder(folderPath);
            _watchedSingleFolderPath = folderPath;

            // Check if this folder is a favorite
            IsFavorite = _settingsService.IsFavorite(folderPath);

            // Load random order if it was previously enabled.
            var randomOrder = _settingsService.GetRandomOrder(_currentViewStateKey);
            if (randomOrder != null && randomOrder.Count > 0)
            {
                RandomEnabled = true;

                var currentFileNames = images.Select(i => i.FileName).ToList();
                if (!HaveSameItems(randomOrder, currentFileNames, StringComparer.OrdinalIgnoreCase))
                {
                    randomOrder = CreateShuffledOrder(currentFileNames);
                    _settingsService.SaveRandomOrder(_currentViewStateKey, randomOrder);
                }

                ReorderImagesRandomly(randomOrder);

                _loggingService.LogInfo(
                    "Folder load milestone: random-order-applied for {FolderPath} in {ElapsedMs}ms",
                    folderPath,
                    navigationStopwatch.ElapsedMilliseconds);
            }
            else
            {
                RandomEnabled = false;
            }

            var restoredAfterOrdering = lastActiveFileName != null
                ? Images.FirstOrDefault(i => string.Equals(i.FileName, lastActiveFileName, StringComparison.OrdinalIgnoreCase))
                : null;

            if (restoredAfterOrdering != null)
            {
                foreach (var image in Images)
                {
                    image.IsActive = false;
                }

                restoredAfterOrdering.IsActive = true;
                ActiveImage = restoredAfterOrdering;
            }
            else if (Images.Count > 0 && !Images.Any(i => i.IsActive))
            {
                Images[0].IsActive = true;
                ActiveImage = Images[0];
            }

            _lastPriorityStartIndex = -1;
            _lastPriorityEndIndex = -1;

            // Fire navigation event - the view's ViewModel_PropertyChanged handler already
            // called ScheduleVisibleThumbnailPriorityUpdate when Images was assigned above,
            // which will start thumbnail generation with the real visible range after 40 ms.
            FolderNavigated?.Invoke(this, new FolderNavigationEventArgs { FolderPath = folderPath });

            _loggingService.LogInfo(
                "Folder load milestone: folder-navigated event fired for {FolderPath} in {ElapsedMs}ms",
                folderPath,
                navigationStopwatch.ElapsedMilliseconds);
            
            // Expand the tree to show this folder and mark it as active
            // But skip this if we clicked on a shortcut - keep the shortcut selected
            bool isViewingFromShortcut = sourceNode?.IsShortcut == true;
            
            if (!isViewingFromShortcut)
            {
                // Wait for the initial delay, then expand and mark the folder
                await Task.Delay(100);
                await ExpandAndMarkFolderAsync(folderPath);
            }
            else if (sourceNode != null)
            {
                // Keep the shortcut node as the active folder
                ActiveFolder = sourceNode;
            }
            
            // Refresh the subfolders for the active folder to show any new/deleted folders
            RefreshCurrentFolderSubfolders();

            StatusMessage = $"Loaded {Images.Count} media file(s).";

            _loggingService.LogInfo(
                "Folder load completed for {FolderPath} in {ElapsedMs}ms",
                folderPath,
                navigationStopwatch.ElapsedMilliseconds);
        }
        catch (OperationCanceledException)
        {
            _loggingService.LogInfo("Folder load cancelled for {FolderPath}", folderPath);
            StatusMessage = "Folder load cancelled";
        }
        catch (Exception ex)
        {
            _loggingService.LogError("NavigateToFolderAsync exception", ex);
        }
        finally
        {
            if (navigationGeneration == Volatile.Read(ref _navigationGeneration))
            {
                _isNavigating = false;
            }
        }
    }

    /// <summary>
    /// Asynchronously loads and merges media files from multiple folders.
    /// </summary>
    private async Task NavigateToFoldersAsync(
        List<string> folderPaths,
        long navigationGeneration,
        CancellationTokenSource cancellationTokenSource)
    {
        _loggingService.LogTrace("NavigateToFoldersAsync START for {Count} folders", folderPaths.Count);

        var validFolders = folderPaths
            .Where(path => !string.IsNullOrWhiteSpace(path) && _fileSystemService.PathExists(path))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (validFolders.Count == 0)
            return;

        if (validFolders.Count == 1)
        {
            await NavigateToFolderAsync(
                validFolders[0],
                null,
                true,
                false,
                navigationGeneration,
                cancellationTokenSource);
            return;
        }

        _isNavigating = true;
        var mergeStopwatch = Stopwatch.StartNew();

        try
        {
            _thumbnailService.CancelBackgroundGeneration();
            if (!string.IsNullOrWhiteSpace(_watchedSingleFolderPath))
            {
                _fileSystemService.UnwatchFolder(_watchedSingleFolderPath);
                _watchedSingleFolderPath = null;
            }

            // Clear images immediately so old tiles disappear and the grid shows blank placeholders
            Images = new ObservableCollection<ImageFile>();
            StatusMessage = "Loading merged folder contents...";

            var imageTasks = validFolders.Select(async path =>
            {
                if (TryGetSessionFolderCache(path, out var cachedImages))
                {
                    return cachedImages;
                }

                var loadedImages = await _fileSystemService.GetImageFilesAsync(path);
                if (navigationGeneration == Volatile.Read(ref _navigationGeneration)
                    && !cancellationTokenSource.IsCancellationRequested)
                {
                    StoreSessionFolderCache(path, loadedImages);
                }
                return loadedImages;
            }).ToList();
            var folderResults = await Task.WhenAll(imageTasks);
            if (navigationGeneration != Volatile.Read(ref _navigationGeneration)
                || cancellationTokenSource.IsCancellationRequested)
            {
                throw new OperationCanceledException(cancellationTokenSource.Token);
            }

            var totalLoadedImages = folderResults.Sum(images => images.Count);
            _loggingService.LogInfo(
                "Merged folder load milestone: lists-ready in {ElapsedMs}ms ({FolderCount} folders, {MediaCount} media files before dedupe)",
                mergeStopwatch.ElapsedMilliseconds,
                validFolders.Count,
                totalLoadedImages);

            var mergedImages = folderResults
                .SelectMany(images => images)
                .GroupBy(image => image.FilePath, StringComparer.OrdinalIgnoreCase)
                .Select(group => group.First())
                .OrderBy(image => image.DisplayName, StringComparer.OrdinalIgnoreCase)
                .ToList();

            _loggingService.LogInfo(
                "Merged folder load milestone: merge-complete in {ElapsedMs}ms ({MergedCount} unique media files)",
                mergeStopwatch.ElapsedMilliseconds,
                mergedImages.Count);

            Images = new ObservableCollection<ImageFile>(mergedImages);
            _currentFolderPath = null;
            _selectedFolderPaths = validFolders;
            _currentViewStateKey = GetMergedViewStateKey(validFolders);
            IsMergedFolderView = true;
            ActiveFolder = null;
            IsFavorite = false;

            var mergedRandomOrder = _settingsService.GetRandomOrder(_currentViewStateKey);
            if (mergedRandomOrder != null && mergedRandomOrder.Count > 0)
            {
                RandomEnabled = true;

                var currentPaths = mergedImages.Select(i => i.FilePath).ToList();
                if (!HaveSameItems(mergedRandomOrder, currentPaths, StringComparer.OrdinalIgnoreCase))
                {
                    mergedRandomOrder = CreateShuffledOrder(currentPaths);
                    _settingsService.SaveRandomOrder(_currentViewStateKey, mergedRandomOrder);
                }

                ReorderImagesByPath(mergedRandomOrder);
            }
            else
            {
                RandomEnabled = false;
            }

            var lastMergedActiveFileName = _settingsService.GetLastActiveImage(_currentViewStateKey);
            var restoredMergedImage = lastMergedActiveFileName != null
                ? Images.FirstOrDefault(i => string.Equals(i.FileName, lastMergedActiveFileName, StringComparison.OrdinalIgnoreCase))
                : null;

            if (restoredMergedImage != null)
            {
                foreach (var image in Images)
                {
                    image.IsActive = false;
                }

                restoredMergedImage.IsActive = true;
                ActiveImage = restoredMergedImage;
            }
            else if (Images.Count > 0)
            {
                Images[0].IsActive = true;
                ActiveImage = Images[0];
            }
            else
            {
                ActiveImage = null;
            }

            foreach (var folder in validFolders)
            {
                _fileSystemService.WatchFolder(folder);
            }

            _lastPriorityStartIndex = -1;
            _lastPriorityEndIndex = -1;
            StatusMessage = $"Merged {validFolders.Count} folders ({mergedImages.Count} media files). Ctrl+click folders to add/remove.";

            _loggingService.LogInfo(
                "Merged folder load completed in {ElapsedMs}ms ({FolderCount} folders, {MergedCount} media files)",
                mergeStopwatch.ElapsedMilliseconds,
                validFolders.Count,
                mergedImages.Count);
        }
        catch (Exception ex)
        {
            _loggingService.LogError("NavigateToFoldersAsync exception", ex);
        }
        finally
        {
            if (navigationGeneration == Volatile.Read(ref _navigationGeneration))
            {
                _isNavigating = false;
            }
        }
    }

    /// <summary>
    /// Asynchronously expands the tree view to show a folder and marks it as active
    /// </summary>
    private async Task ExpandAndMarkFolderAsync(string folderPath)
    {
        var pathParts = folderPath.Split(new[] { System.IO.Path.DirectorySeparatorChar }, System.StringSplitOptions.RemoveEmptyEntries);
        if (pathParts.Length == 0)
            return;

        // Find the root drive
        var rootDrive = pathParts[0] + System.IO.Path.DirectorySeparatorChar;
        var rootNode = RootNodes.FirstOrDefault(n => n.FullPath.Equals(rootDrive, StringComparison.OrdinalIgnoreCase));
        
        if (rootNode == null)
            return;

        // Expand root and wait for it to load
        await ExpandFolderAsync(rootNode);
        rootNode.IsExpanded = true;
        
        // Traverse down the path, expanding each folder
        var currentPath = rootDrive;
        var currentNode = rootNode;
        TreeNode? targetNode = null;

        for (int i = 1; i < pathParts.Length; i++)
        {
            currentPath = System.IO.Path.Combine(currentPath, pathParts[i]);
            
            // Find the child matching this path segment
            var childNode = currentNode.Children.FirstOrDefault(n => 
                n.FullPath.Equals(currentPath, StringComparison.OrdinalIgnoreCase));

            if (childNode == null)
                break; // Path doesn't exist in tree

            // Expand this folder and wait for it to load before continuing
            await ExpandFolderAsync(childNode);
            childNode.IsExpanded = true; // Explicitly ensure it's expanded
            
            // Keep track of the final target node
            targetNode = childNode;
            currentNode = childNode;
        }
        
        // Only mark the final target folder as active
        if (targetNode != null)
        {
            targetNode.IsActive = true;
            ActiveFolder = targetNode;
        }
    }

    /// <summary>
    /// Asynchronously expands a folder and loads its children
    /// </summary>
    private async Task ExpandFolderAsync(TreeNode? node)
    {
        await ExpandFolderInternalAsync(node);
    }

    /// <summary>
    /// Expands a folder in the tree view and loads its children asynchronously
    /// </summary>
    public async void ExpandFolder(TreeNode? node)
    {
        await ExpandFolderInternalAsync(node);
    }

    /// <summary>
    /// Internal implementation for folder expansion - shared by both async and sync callers
    /// </summary>
    private async Task ExpandFolderInternalAsync(TreeNode? node)
    {
        if (node == null)
            return;

        _loggingService.LogTrace("ExpandFolder called for: {FolderPath}", node.FullPath);

        try
        {
            // Remove placeholder if it exists
            var placeholder = node.Children.FirstOrDefault(c => c.FullPath == "");
            if (placeholder != null)
            {
                _loggingService.LogTrace("Removing placeholder from: {FolderPath}", node.FullPath);
                node.Children.Remove(placeholder);
            }

            if (node.Children.Count == 0)
            {
                // Load children for this node asynchronously
                _loggingService.LogTrace("Loading subfolders for: {FolderPath}", node.FullPath);

                // Run file system operation on background thread
                var subfolders = await Task.Run(() => _fileSystemService.GetSubfolders(node.FullPath, node));

                _loggingService.LogTrace("Got {SubfolderCount} subfolders for: {FolderPath}", subfolders.Count, node.FullPath);

                foreach (var subfolder in subfolders)
                {
                    node.Children.Add(subfolder);
                }

                _loggingService.LogTrace("Expanded folder: {FolderPath}", node.FullPath);
            }

            node.IsExpanded = true;
        }
        catch (Exception ex)
        {
            _loggingService.LogError("Failed to expand folder {FolderPath}", ex, node.FullPath);
        }
    }

    /// <summary>
    /// Toggles the favorite status of the active folder
    /// </summary>
    public void ToggleFavorite()
    {
        if (ActiveFolder == null)
        {
            _loggingService.LogWarning("ToggleFavorite called but ActiveFolder is null");
            return;
        }

        try
        {
            _loggingService.LogInfo("ToggleFavorite: Current IsFavorite={IsFavorite}, Path={Path}", 
                IsFavorite, ActiveFolder.FullPath);
            
            // Toggle the favorite state
            // Note: We manage the state ourselves rather than relying on binding order
            if (IsFavorite)
            {
                // Currently favorite, so remove it
                _settingsService.RemoveFavoriteFolder(ActiveFolder.FullPath);
                _loggingService.LogUserAction("Removed favorite", ActiveFolder.FullPath);
                IsFavorite = false;
            }
            else
            {
                // Not currently favorite, so add it
                _settingsService.AddFavoritFolder(ActiveFolder.FullPath);
                _loggingService.LogUserAction("Added favorite", ActiveFolder.FullPath);
                IsFavorite = true;
            }

            _loggingService.LogInfo("ToggleFavorite: After toggle IsFavorite={IsFavorite}", IsFavorite);
            LoadFavorites();
            _loggingService.LogInfo("ToggleFavorite: Favorites count after LoadFavorites={Count}", 
                Favorites.Count);
        }
        catch (Exception ex)
        {
            _loggingService.LogError("Failed to toggle favorite", ex);
        }
    }

    /// <summary>
    /// Toggles random sort for single-folder and merged-folder views.
    /// </summary>
    public void ToggleRandom()
    {
        if (Images.Count == 0)
            return;

        if (IsMergedFolderView)
        {
            ToggleMergedRandom();
            return;
        }

        if (ActiveFolder == null)
            return;

        try
        {
            _loggingService.LogUserAction("Toggle random sort", $"Current state: {RandomEnabled}, Will be: {!RandomEnabled}");
            _loggingService.LogTrace("Images count before toggle: {Count}", Images.Count);
            _loggingService.LogTrace("Images before toggle: {Images}", string.Join(", ", Images.Select(i => i.FileName)));
            
            RandomEnabled = !RandomEnabled;
            _loggingService.LogTrace("RandomEnabled is now: {RandomEnabled}", RandomEnabled);

            if (RandomEnabled)
            {
                // Create random order using Fisher-Yates shuffle for better randomness
                var fileNames = Images.Select(i => i.FileName).ToList();
                _loggingService.LogTrace("Starting random shuffle with {Count} images", fileNames.Count);
                _loggingService.LogTrace("Before shuffle (first 5): {Order}", string.Join(", ", fileNames.Take(5)));

                var randomOrder = CreateShuffledOrder(fileNames);

                _loggingService.LogTrace("After shuffle (first 5): {Order}", string.Join(", ", randomOrder.Take(5)));
                _loggingService.LogTrace("Full random order: {RandomOrder}", string.Join(", ", randomOrder));
                var viewStateKey = _currentViewStateKey ?? GetFolderViewStateKey(ActiveFolder.FullPath);
                _settingsService.SaveRandomOrder(viewStateKey, randomOrder);
                _loggingService.LogTrace("Calling ReorderImagesRandomly with {Count} items", randomOrder.Count);
                ReorderImagesRandomly(randomOrder);
                _loggingService.LogTrace("After ReorderImagesRandomly, Images: {Images}", string.Join(", ", Images.Select(i => i.FileName)));
                
                // Regenerate thumbnails in the new random order
                var visibleCount = AppConstants.ThumbnailSizes.DefaultVisibleCount;
                _loggingService.LogTrace("Regenerating thumbnails for {Count} images in random order", Images.Count);
                _thumbnailService.GenerateThumbnailsAsync(Images.ToList(), visibleCount);
            }
            else
            {
                // Clear random order
                _loggingService.LogTrace("Disabling random order");
                var viewStateKey = _currentViewStateKey ?? GetFolderViewStateKey(ActiveFolder.FullPath);
                _settingsService.ClearRandomOrder(viewStateKey);

                // Reload images in normal order
                var images = _fileSystemService.GetImageFiles(ActiveFolder.FullPath);
                _loggingService.LogTrace("Reloaded {Count} images in alphabetical order: {Images}", images.Count, string.Join(", ", images.Select(i => i.FileName)));
                Images = new ObservableCollection<ImageFile>(images);
                
                // Generate thumbnails for the reloaded images
                var visibleCount = AppConstants.ThumbnailSizes.DefaultVisibleCount;
                _loggingService.LogTrace("Regenerating thumbnails for {Count} images in alphabetical order", Images.Count);
                _thumbnailService.GenerateThumbnailsAsync(images, visibleCount);
                
                if (images.Count > 0)
                {
                    images[0].IsActive = true;
                    ActiveImage = images[0];
                }
            }
        }
        catch (Exception ex)
        {
            _loggingService.LogError("Failed to toggle random sort", ex);
        }
    }

    private void ToggleMergedRandom()
    {
        try
        {
            RandomEnabled = !RandomEnabled;

            if (RandomEnabled)
            {
                var pathOrder = Images.Select(i => i.FilePath).ToList();
                pathOrder = CreateShuffledOrder(pathOrder);

                if (!string.IsNullOrWhiteSpace(_currentViewStateKey))
                {
                    _settingsService.SaveRandomOrder(_currentViewStateKey, pathOrder);
                }

                ReorderImagesByPath(pathOrder);
                StatusMessage = $"Merged random order enabled ({Images.Count} media files).";
            }
            else
            {
                if (!string.IsNullOrWhiteSpace(_currentViewStateKey))
                {
                    _settingsService.ClearRandomOrder(_currentViewStateKey);
                }

                var orderedImages = Images
                    .OrderBy(i => i.DisplayName, StringComparer.OrdinalIgnoreCase)
                    .ThenBy(i => i.FilePath, StringComparer.OrdinalIgnoreCase)
                    .ToList();

                Images = new ObservableCollection<ImageFile>(orderedImages);
                if (orderedImages.Count > 0)
                {
                    foreach (var image in orderedImages)
                    {
                        image.IsActive = false;
                    }

                    orderedImages[0].IsActive = true;
                    ActiveImage = orderedImages[0];
                }

                StatusMessage = $"Merged random order disabled ({Images.Count} media files).";
            }

            var visibleCount = AppConstants.ThumbnailSizes.DefaultVisibleCount;
            _thumbnailService.GenerateThumbnailsAsync(Images.ToList(), visibleCount);
            _lastPriorityStartIndex = -1;
            _lastPriorityEndIndex = -1;
        }
        catch (Exception ex)
        {
            _loggingService.LogError("Failed to toggle merged random sort", ex);
        }
    }

    private static string GetFolderViewStateKey(string folderPath)
    {
        return $"folder::{folderPath}";
    }

    private static string GetMergedViewStateKey(IEnumerable<string> folderPaths)
    {
        var normalized = folderPaths
            .Where(path => !string.IsNullOrWhiteSpace(path))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(path => path, StringComparer.OrdinalIgnoreCase);

        return "merged::" + string.Join("|", normalized);
    }

    private static List<string> CreateShuffledOrder(List<string> orderedValues)
    {
        var shuffled = orderedValues.ToList();
        for (int i = shuffled.Count - 1; i > 0; i--)
        {
            int randomIndex = Random.Shared.Next(i + 1);
            var temp = shuffled[i];
            shuffled[i] = shuffled[randomIndex];
            shuffled[randomIndex] = temp;
        }

        return shuffled;
    }

    private static bool HaveSameItems(List<string> first, List<string> second, StringComparer comparer)
    {
        if (first.Count != second.Count)
            return false;

        var counts = new Dictionary<string, int>(comparer);
        foreach (var value in first)
        {
            counts.TryGetValue(value, out var currentCount);
            counts[value] = currentCount + 1;
        }

        foreach (var value in second)
        {
            if (!counts.TryGetValue(value, out var currentCount) || currentCount == 0)
                return false;

            counts[value] = currentCount - 1;
        }

        return counts.Values.All(count => count == 0);
    }

    private async Task LogFolderUiSettleAsync(string folderPath, int mediaCount, Stopwatch navigationStopwatch)
    {
        var dispatcher = System.Windows.Application.Current?.Dispatcher;
        if (dispatcher == null)
            return;

        try
        {
            await dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.ContextIdle);
            _loggingService.LogInfo(
                "Folder load milestone: UI settled for {FolderPath} in {ElapsedMs}ms ({MediaCount} media files)",
                folderPath,
                navigationStopwatch.ElapsedMilliseconds,
                mediaCount);
        }
        catch (TaskCanceledException)
        {
            _loggingService.LogTrace("UI settle logging cancelled for {FolderPath}", folderPath);
        }
        catch (Exception ex)
        {
            _loggingService.LogWarning("Unable to log UI settle milestone for {FolderPath}: {Message}", folderPath, ex.Message);
        }
    }
    /// <summary>
    /// Toggles audio playback during slideshow mode
    /// </summary>
    public void ToggleAudio()
    {
        try
        {
            AudioEnabled = !AudioEnabled;
            _loggingService.LogUserAction("Toggle audio", $"Audio is now: {(AudioEnabled ? "enabled" : "disabled")}");
        }
        catch (Exception ex)
        {
            _loggingService.LogError("Failed to toggle audio", ex);
        }
    }

    /// <summary>
    /// Reorders images based on a provided list of file names
    /// </summary>
    private void ReorderImagesRandomly(List<string> fileNameOrder)
    {
        _loggingService.LogTrace("ReorderImagesRandomly called with {Count} items", fileNameOrder.Count);
        _loggingService.LogTrace("Original order: {Order}", string.Join(", ", Images.Select(i => i.FileName)));
        _loggingService.LogTrace("Target order: {Order}", string.Join(", ", fileNameOrder));

        // Create a mapping of filename to image for fast lookup
        var imageMap = Images.ToDictionary(i => i.FileName);
        _loggingService.LogTrace("Created imageMap with {Count} items", imageMap.Count);
        
        // Create new collection in the specified order
        var reorderedImages = new ObservableCollection<ImageFile>();
        foreach (var fileName in fileNameOrder)
        {
            if (imageMap.TryGetValue(fileName, out var image))
            {
                reorderedImages.Add(image);
                _loggingService.LogTrace("Added {FileName} to reordered collection", fileName);
            }
            else
            {
                _loggingService.LogWarning("Image not found for fileName: {FileName}", fileName);
            }
        }

        // Add any images not in the order (shouldn't happen but safety check)
        var missingCount = 0;
        foreach (var image in Images)
        {
            if (!reorderedImages.Contains(image))
            {
                _loggingService.LogWarning("Image not in reordered list, adding: {FileName}", image.FileName);
                reorderedImages.Add(image);
                missingCount++;
            }
        }
        if (missingCount > 0)
        {
            _loggingService.LogWarning("Had to add {MissingCount} missing images to reordered collection", missingCount);
        }

        _loggingService.LogTrace("Reordered images collection: {Order}", string.Join(", ", reorderedImages.Select(i => i.FileName)));
        _loggingService.LogTrace("Final reordered images count: {Count}", reorderedImages.Count);

        // Replace the entire collection to trigger UI refresh
        _loggingService.LogTrace("Replacing Images collection with reordered collection");
        Images = reorderedImages;
        _loggingService.LogTrace("Images collection replaced, new count: {Count}, new order: {Order}", Images.Count, string.Join(", ", Images.Select(i => i.FileName)));
        
        // Update active to first image
        if (Images.Count > 0)
        {
            foreach (var img in Images)
                img.IsActive = false;
            
            Images[0].IsActive = true;
            ActiveImage = Images[0];
            _loggingService.LogTrace("Set first image as active: {FileName}", Images[0].FileName);
        }
    }

    /// <summary>
    /// Reorders images based on a provided list of file paths.
    /// </summary>
    private void ReorderImagesByPath(List<string> filePathOrder)
    {
        var imageMap = Images.ToDictionary(i => i.FilePath, StringComparer.OrdinalIgnoreCase);
        var reorderedImages = new ObservableCollection<ImageFile>();

        foreach (var filePath in filePathOrder)
        {
            if (imageMap.TryGetValue(filePath, out var image))
            {
                reorderedImages.Add(image);
            }
        }

        foreach (var image in Images)
        {
            if (!reorderedImages.Contains(image))
            {
                reorderedImages.Add(image);
            }
        }

        Images = reorderedImages;

        if (Images.Count > 0)
        {
            foreach (var img in Images)
            {
                img.IsActive = false;
            }

            Images[0].IsActive = true;
            ActiveImage = Images[0];
        }
    }

    /// <summary>
    /// Marks or unmarks a specific image
    /// </summary>
    public void MarkImage(ImageFile? image)
    {
        if (image != null)
        {
            image.IsMarked = !image.IsMarked;
            _loggingService.LogUserAction("Toggle image mark", $"File: {image.FileName}, Marked: {image.IsMarked}");
        }
    }

    /// <summary>
    /// Marks/unmarks the active image
    /// </summary>
    public void ToggleImageMark()
    {
        if (ActiveImage != null)
        {
            MarkImage(ActiveImage);
        }
    }

    /// <summary>
    /// Selects (marks) all images in the current folder
    /// </summary>
    public void SelectAll()
    {
        foreach (var image in Images)
        {
            image.IsMarked = true;
        }
        _loggingService.LogUserAction("Select all images", $"Marked {Images.Count} images");
    }

    /// <summary>
    /// Inverts the selection (marks) of all images
    /// </summary>
    public void InvertSelection()
    {
        foreach (var image in Images)
        {
            image.IsMarked = !image.IsMarked;
        }
        _loggingService.LogUserAction("Invert selection", $"Toggled {Images.Count} images");
    }

    /// <summary>
    /// Opens the slideshow view with the current images
    /// </summary>
    public void OpenSlideshow()
    {
        if (Images.Count == 0)
            return;

        try
        {
            IsSlideshowOpen = true;
            var currentIndex = ActiveImage != null ? Images.IndexOf(ActiveImage) : 0;
        var slideshowWindow = new Views.SlideshowWindow(
            Images.ToList(),
            currentIndex,
            AudioEnabled,
            _fitsImageService,
            slot => AddToFavoritesSlot(slot));
        slideshowWindow.Owner = System.Windows.Application.Current.MainWindow;
        slideshowWindow.ShowDialog();

            // Update image states after slideshow closes
            var closedImages = slideshowWindow.GetImages();
            foreach (var image in Images)
            {
                var closedImage = closedImages.FirstOrDefault(i => i.FilePath == image.FilePath);
                if (closedImage != null)
                {
                    image.IsMarked = closedImage.IsMarked;
                }
            }

            // Set the last viewed image as active
            var lastImage = slideshowWindow.GetCurrentImage();
            if (lastImage != null)
            {
                var activeImage = Images.FirstOrDefault(i => i.FilePath == lastImage.FilePath);
                if (activeImage != null)
                {
                    // Clear IsActive on all images first
                    foreach (var image in Images)
                    {
                        image.IsActive = false;
                    }
                    activeImage.IsActive = true;
                    ActiveImage = activeImage;
                }
            }

            _loggingService.LogUserAction("Closed slideshow", $"Last viewed: {ActiveImage?.FileName}");
        }
        catch (Exception ex)
        {
            _loggingService.LogError("Failed to open slideshow", ex);
        }
        finally
        {
            IsSlideshowOpen = false;
        }
    }

    /// <summary>
    /// Opens a movable floating viewer window using slideshow keyboard controls.
    /// </summary>
    public void OpenFloatingViewer()
    {
        if (Images.Count == 0)
            return;

        try
        {
            if (_floatingViewerWindow != null)
            {
                if (_floatingViewerWindow.WindowState == System.Windows.WindowState.Minimized)
                {
                    _floatingViewerWindow.WindowState = System.Windows.WindowState.Normal;
                }

                _floatingViewerWindow.Activate();
                _floatingViewerWindow.Focus();
                return;
            }

            var currentIndex = ActiveImage != null ? Images.IndexOf(ActiveImage) : 0;
            _floatingViewerWindow = new Views.SlideshowWindow(
                Images.ToList(),
                currentIndex,
                AudioEnabled,
                _fitsImageService,
                slot => AddToFavoritesSlot(slot),
                Views.SlideshowWindowMode.FloatingWindow);
            _floatingViewerWindow.Closed += FloatingViewerWindow_Closed;
            _floatingViewerWindow.Show();
            _floatingViewerWindow.Activate();
        }
        catch (Exception ex)
        {
            _loggingService.LogError("Failed to open floating viewer", ex);
        }
    }

    /// <summary>
    /// Toggles the floating viewer window.
    /// </summary>
    public void ToggleFloatingViewer()
    {
        if (_floatingViewerWindow != null)
        {
            _floatingViewerWindow.Close();
            return;
        }

        OpenFloatingViewer();
    }

    private void FloatingViewerWindow_Closed(object? sender, EventArgs e)
    {
        if (_floatingViewerWindow == null)
            return;

        var closedImages = _floatingViewerWindow.GetImages();
        foreach (var image in Images)
        {
            var closedImage = closedImages.FirstOrDefault(i => i.FilePath == image.FilePath);
            if (closedImage != null)
            {
                image.IsMarked = closedImage.IsMarked;
            }
        }

        var lastImage = _floatingViewerWindow.GetCurrentImage();
        if (lastImage != null)
        {
            var activeImage = Images.FirstOrDefault(i => i.FilePath == lastImage.FilePath);
            if (activeImage != null)
            {
                foreach (var image in Images)
                {
                    image.IsActive = false;
                }

                activeImage.IsActive = true;
                ActiveImage = activeImage;
            }
        }

        _floatingViewerWindow.Closed -= FloatingViewerWindow_Closed;
        _floatingViewerWindow = null;
        _loggingService.LogUserAction("Closed floating viewer", $"Last viewed: {ActiveImage?.FileName}");

        var mainWindow = System.Windows.Application.Current?.MainWindow;
        if (mainWindow != null)
        {
            if (mainWindow.WindowState == System.Windows.WindowState.Minimized)
            {
                mainWindow.WindowState = System.Windows.WindowState.Normal;
            }

            if (!mainWindow.IsVisible)
            {
                mainWindow.Show();
            }

            mainWindow.Activate();
        }
    }

    /// <summary>
    /// Changes the thumbnail size and saves the setting
    /// </summary>
    public void SetThumbnailSize(string size)
    {
        ThumbnailSize = size;
        _settingsService.UpdateSetting(s => { s.ThumbnailSize = size; });
        _loggingService.LogUserAction("Changed thumbnail size", size);

        // Regenerate thumbnails with the new size
        if (Images.Count > 0)
        {
            _thumbnailService.CancelBackgroundGeneration();
            _thumbnailService.SetThumbnailSize(size);
            
            // Clear existing thumbnail data and regenerate
            foreach (var image in Images)
            {
                image.ThumbnailGenerated = false;
                image.ThumbnailData = Array.Empty<byte>();
            }

            // Regenerate with new size
            var visibleCount = AppConstants.ThumbnailSizes.DefaultVisibleCount;
            _thumbnailService.GenerateThumbnailsAsync(Images.ToList(), visibleCount);

            _lastPriorityStartIndex = -1;
            _lastPriorityEndIndex = -1;
        }
    }

    /// <summary>
    /// Changes the thumbnail aspect ratio and saves the setting.
    /// </summary>
    public void SetThumbnailAspectRatio(string ratio)
    {
        if (string.IsNullOrWhiteSpace(ratio))
            return;

        if (ratio != AppConstants.ThumbnailAspectRatios.Widescreen16x9
            && ratio != AppConstants.ThumbnailAspectRatios.Standard4x3
            && ratio != AppConstants.ThumbnailAspectRatios.Square1x1)
        {
            return;
        }

        if (ThumbnailAspectRatio == ratio)
            return;

        ThumbnailAspectRatio = ratio;
        _settingsService.UpdateSetting(s => { s.ThumbnailAspectRatio = ratio; });
        _loggingService.LogUserAction("Changed thumbnail aspect ratio", ratio);
        _lastPriorityStartIndex = -1;
        _lastPriorityEndIndex = -1;
    }

    /// <summary>
    /// Reprioritizes thumbnail generation so tiles currently in view are processed first.
    /// </summary>
    public void PrioritizeVisibleThumbnails(int visibleStartIndex, int visibleEndIndex)
    {
        if (Images.Count == 0)
            return;

        var safeStart = Math.Clamp(visibleStartIndex, 0, Images.Count - 1);
        var safeEnd = Math.Clamp(visibleEndIndex, safeStart, Images.Count - 1);

        if (safeStart == _lastPriorityStartIndex && safeEnd == _lastPriorityEndIndex)
            return;

        _lastPriorityStartIndex = safeStart;
        _lastPriorityEndIndex = safeEnd;
        _thumbnailService.GenerateThumbnailsAsync(Images.ToList(), safeStart, safeEnd);
    }

    /// <summary>
    /// Creates a subfolder under the specified parent tree node.
    /// </summary>
    public string CreateSubfolder(TreeNode parentNode, string folderName)
    {
        if (parentNode == null)
            throw new ArgumentNullException(nameof(parentNode));

        if (string.IsNullOrWhiteSpace(folderName))
            throw new ArgumentException("Folder name cannot be empty.", nameof(folderName));

        var trimmedName = folderName.Trim();
        if (trimmedName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            throw new ArgumentException("Folder name contains invalid characters.", nameof(folderName));

        _fileSystemService.CreateFolder(parentNode.FullPath, trimmedName);
        return Path.Combine(parentNode.FullPath, trimmedName);
    }

    /// <summary>
    /// Creates a folder shortcut inside the selected virtual folder.
    /// </summary>
    public string AddFolderToVirtualFolder(string sourceFolderPath, string virtualFolderPath)
    {
        return _fileSystemService.AddFolderShortcut(sourceFolderPath, virtualFolderPath);
    }

    /// <summary>
    /// Removes a folder shortcut represented by a tree node.
    /// </summary>
    public void RemoveShortcut(TreeNode shortcutNode)
    {
        if (shortcutNode == null)
            throw new ArgumentNullException(nameof(shortcutNode));

        if (!shortcutNode.IsShortcut || string.IsNullOrWhiteSpace(shortcutNode.ShortcutFilePath))
            throw new InvalidOperationException("Selected node is not a removable shortcut.");

        _fileSystemService.RemoveFolderShortcut(shortcutNode.ShortcutFilePath);
    }

    /// <summary>
    /// Renames the .lnk file backing a shortcut tree node.
    /// </summary>
    /// <summary>
    /// Adds a shortcut to the active image in the specified Favorites slot folder.
    /// Slot is "1"-"9" or "0". The Favorites folder must have been visited in this session.
    /// </summary>
    public void AddToFavoritesSlot(string slot)
    {
        var activeImagePath = ActiveImage?.FilePath;
        if (string.IsNullOrWhiteSpace(activeImagePath) || !File.Exists(activeImagePath))
        {
            _loggingService.LogTrace("AddToFavoritesSlot: no active image");
            return;
        }

        var favoritesFolderPath = _favoritesFolderPath;
        if (string.IsNullOrWhiteSpace(favoritesFolderPath) || !Directory.Exists(favoritesFolderPath))
        {
            _loggingService.LogTrace("AddToFavoritesSlot: Favorites folder not known or does not exist");
            System.Windows.Application.Current?.Dispatcher.BeginInvoke(() =>
                StatusMessage = "No Favorites folder found. Navigate to a folder named \"Favorites\" first.");
            return;
        }

        try
        {
            var slotFolder = _fileSystemService.EnsureFavoritesSlotFolder(favoritesFolderPath, slot);
            _fileSystemService.AddFileShortcut(activeImagePath, slotFolder);
            _loggingService.LogUserAction("Added to Favorites slot", $"Slot {slot}: {activeImagePath}");

            System.Windows.Application.Current?.Dispatcher.BeginInvoke(() =>
                StatusMessage = $"Added to Favorites slot {slot}: {Path.GetFileName(activeImagePath)}");
        }
        catch (Exception ex)
        {
            _loggingService.LogError("Failed to add to Favorites slot {Slot}", ex, slot);
            System.Windows.Application.Current?.Dispatcher.BeginInvoke(() =>
                StatusMessage = $"Failed to add to Favorites slot {slot}: {ex.Message}");
        }
    }

    /// <summary>
    /// Adds shortcuts for all marked images to Favorites slot "1".
    /// This matches the same slot-based shortcut mechanism used by image favoriting.
    /// Returns true when at least one image was added.
    /// </summary>
    public bool AddMarkedImagesToFavorites()
    {
        if (string.IsNullOrWhiteSpace(_favoritesFolderPath) || !Directory.Exists(_favoritesFolderPath))
        {
            StatusMessage = "No Favorites folder found. Navigate to a folder named \"Favorites\" first.";
            return false;
        }

        var markedFiles = Images
            .Where(i => i.IsMarked)
            .Select(i => i.FilePath)
            .Where(path => !string.IsNullOrWhiteSpace(path) && File.Exists(path))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (markedFiles.Count == 0)
        {
            StatusMessage = "No marked images to add to Favorites.";
            return false;
        }

        const string defaultSlot = "1";
        var slotFolder = _fileSystemService.EnsureFavoritesSlotFolder(_favoritesFolderPath, defaultSlot);

        int addedCount = 0;
        foreach (var filePath in markedFiles)
        {
            try
            {
                _fileSystemService.AddFileShortcut(filePath, slotFolder);
                addedCount++;
            }
            catch (Exception ex)
            {
                _loggingService.LogError("Failed to add marked image to Favorites: {Path}", ex, filePath);
            }
        }

        if (addedCount > 0)
        {
            StatusMessage = $"Added {addedCount} marked image(s) to Favorites slot {defaultSlot}.";
            return true;
        }

        StatusMessage = "No marked images were added to Favorites.";
        return false;
    }

    /// <summary>
    /// Navigates to the previous folder in the session history.
    /// </summary>
    public void NavigateBack()
    {
        if (_navigationHistory.Count > 0)
        {
            var lastPath = _navigationHistory[^1];
            _navigationHistory.RemoveAt(_navigationHistory.Count - 1);
            
            _loggingService.LogUserAction("Navigate back", lastPath);
            NavigateToFolder(lastPath, addToHistory: false);
        }
    }

    /// <summary>
    /// Jumps to the next Favorites subfolder (1, 2, ..., 0).
    /// </summary>
    public void JumpToNextFavoriteFolder()
    {
        if (string.IsNullOrWhiteSpace(_favoritesFolderPath) || !Directory.Exists(_favoritesFolderPath))
        {
            _loggingService.LogTrace("JumpToNextFavoriteFolder: No Favorites folder known");
            return;
        }

        // Slot folder names in defined order
        var slots = new[] { "1", "2", "3", "4", "5", "6", "7", "8", "9", "0" };
        var subfolders = slots
            .Select(s => Path.Combine(_favoritesFolderPath, s))
            .Where(Directory.Exists)
            .ToList();

        if (subfolders.Count == 0)
        {
            _loggingService.LogTrace("JumpToNextFavoriteFolder: No slot subfolders found, jumping to Favorites root");
            NavigateToFolder(_favoritesFolderPath);
            return;
        }

        // Find current position if we are already in or under a slot subfolder
        var currentIndex = subfolders.FindIndex(f => 
            string.Equals(f, _currentFolderPath, StringComparison.OrdinalIgnoreCase) ||
            (_currentFolderPath ?? "").StartsWith(f + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase));
        
        int nextIndex = 0;
        if (currentIndex != -1)
        {
            nextIndex = (currentIndex + 1) % subfolders.Count;
        }
        
        var targetPath = subfolders[nextIndex];
        _loggingService.LogUserAction("Jump to favorite subfolder", targetPath);
        NavigateToFolder(targetPath);
    }

    /// <summary>
    /// Removes a file shortcut (.lnk) from a Favorites slot folder.
    /// </summary>
    public void RemoveFavoriteShortcut(string shortcutFilePath)
    {
        try
        {
            if (File.Exists(shortcutFilePath))
            {
                File.Delete(shortcutFilePath);
                _loggingService.LogUserAction("Removed Favorites shortcut", shortcutFilePath);
            }
        }
        catch (Exception ex)
        {
            _loggingService.LogError("Failed to remove Favorites shortcut {Path}", ex, shortcutFilePath);
            throw;
        }
    }

    public void RenameShortcut(TreeNode shortcutNode, string newName)
    {
        if (shortcutNode == null)
            throw new ArgumentNullException(nameof(shortcutNode));

        if (!shortcutNode.IsShortcut || string.IsNullOrWhiteSpace(shortcutNode.ShortcutFilePath))
            throw new InvalidOperationException("Selected node is not a renameable shortcut.");

        if (string.IsNullOrWhiteSpace(newName))
            throw new ArgumentException("Name cannot be empty.", nameof(newName));

        var trimmed = newName.Trim();
        if (trimmed.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            throw new ArgumentException("Name contains invalid characters.", nameof(newName));

        _fileSystemService.RenameShortcut(shortcutNode.ShortcutFilePath, trimmed);
    }

    // RequestInitialThumbnailGeneration removed: the view's ViewModel_PropertyChanged
    // handler triggers ScheduleVisibleThumbnailPriorityUpdate when the Images collection
    // is assigned, which calls UpdateVisibleThumbnailPriority after 40 ms with the actual
    // on-screen visible range. Starting generation before that point used a hard-coded
    // estimate and caused wasted work plus a cancel/restart cycle.

    /// <summary>
    /// Cleans up resources
    /// </summary>
    public void Dispose()
    {
        Dispose(true);
        GC.SuppressFinalize(this);
    }

    /// <summary>
    /// Protected dispose method for proper disposal pattern
    /// </summary>
    protected virtual void Dispose(bool disposing)
    {
        if (_disposed)
            return;

        if (disposing)
        {
            _fileSystemRefreshTimer.Stop();
            _folderLoadCancellationTokenSource?.Cancel();
            _settingsAutoSaveTimer.Stop();
            _cacheWarmupCancellationTokenSource.Cancel();

            try
            {
                _settingsService.SaveSettings();
                _loggingService.LogTrace("Saved final settings snapshot during shutdown");
            }
            catch (Exception ex)
            {
                _loggingService.LogError("Failed to save final settings snapshot during shutdown", ex);
            }

            // Unsubscribe from file system changes
            _fileSystemService.FileSystemChanged -= OnFileSystemChanged;

            if (_floatingViewerWindow != null)
            {
                _floatingViewerWindow.Closed -= FloatingViewerWindow_Closed;
                _floatingViewerWindow.Close();
                _floatingViewerWindow = null;
            }
            
            // Dispose managed resources
            _fileSystemService.Dispose();
            _thumbnailService.Dispose();
            _cacheWarmupCancellationTokenSource.Dispose();
            
            // Unsubscribe from image property changes
            if (_images != null)
            {
                foreach (var img in _images)
                {
                    img.PropertyChanged -= Image_PropertyChanged;
                }
            }
        }

        _disposed = true;
    }
}
