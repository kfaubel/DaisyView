using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using DaisyView.Constants;
using DaisyView.Helpers;
using DaisyView.Models;
using DaisyView.Services;
using DaisyView.ViewModels;
using Microsoft.Web.WebView2.Core;

namespace DaisyView.Views;

public enum SlideshowWindowMode
{
    Fullscreen,
    FloatingWindow
}

/// <summary>
/// Full-screen slideshow view for viewing images
/// Displays images stretched to maintain aspect ratio on a black background
/// Supports keyboard (arrows, spacebar, ESC, F11) and mouse (buttons, wheel) navigation
/// </summary>
public partial class SlideshowWindow : Window
{
    private readonly SlideshowSession _session;
    private DispatcherTimer? _videoLoopTimer;
    private DispatcherTimer? _playbackProgressTimer;
    private DispatcherTimer? _gifFrameTimer;
    private bool _mediaReadyForLooping = false;
    private GifPlaybackController? _gifController;
    private readonly PlaybackSeekAccumulator _videoSeekAccumulator = new();
    private bool _isPlaybackPaused;
    private DispatcherTimer? _cursorHideTimer;
    private FitsImageService? _fitsImageService;
    private LoggingService? _loggingService;
    private bool _isCursorHidden = false;
    private Point _lastMousePosition = new();
    private Action<string>? _onAddToFavorites;
    private Action<bool>? _onAudioChanged;
    private bool _isSkippingUnsupported = false;
    private readonly SlideshowWindowMode _windowMode;
    private readonly TaskCompletionSource<bool> _windowLoadedTcs =
        new(TaskCreationOptions.RunContinuationsAsynchronously);
    private bool _webMInitialized;
    private bool _webMInitFailed;
    private bool _isWebMActive;
    private bool _isClosing;
    private int _webMLoadGeneration;
    private CoreWebView2Environment? _webMEnvironment;
    private readonly Dictionary<string, string> _webMMediaPaths = new(StringComparer.OrdinalIgnoreCase);
    private Task<bool>? _webMInitTask;

    private sealed class WebMessagePayload
    {
        public string? Type { get; set; }
        public string? Key { get; set; }
        public string? Code { get; set; }
        public bool CtrlKey { get; set; }
        public bool ShiftKey { get; set; }
        public bool AltKey { get; set; }
        public bool Repeat { get; set; }
        public int Button { get; set; }
        public double DeltaY { get; set; }
        public double X { get; set; }
        public double Y { get; set; }
        public int LoadId { get; set; }
        public string? Src { get; set; }
        public string? Message { get; set; }
        public double CurrentTime { get; set; }
        public double Duration { get; set; }
    }

        public SlideshowWindow(
            List<ImageFile> images,
            int activeImageIndex = 0,
            bool audioEnabled = true,
            FitsImageService? fitsImageService = null,
            Action<string>? onAddToFavorites = null,
            SlideshowWindowMode windowMode = SlideshowWindowMode.Fullscreen,
            LoggingService? loggingService = null,
            Action<bool>? onAudioChanged = null)
        {
            InitializeComponent();

            _session = new SlideshowSession(
                images,
                activeImageIndex,
                audioEnabled);
            _fitsImageService = fitsImageService;
            _loggingService = loggingService;
            _onAddToFavorites = onAddToFavorites;
            _onAudioChanged = onAudioChanged;
            _windowMode = windowMode;
            ConfigureWindowMode();
            // Setup video looping timer
            _videoLoopTimer = new DispatcherTimer();
            _videoLoopTimer.Interval = AppConstants.Timing.VideoLoopCheckInterval;
            _videoLoopTimer.Tick += VideoLoopTimer_Tick;

            // Setup playback progress update timer for MediaElement videos
            _playbackProgressTimer = new DispatcherTimer();
            _playbackProgressTimer.Interval = AppConstants.Timing.PlaybackProgressUpdateInterval;
            _playbackProgressTimer.Tick += PlaybackProgressTimer_Tick;

            // Setup frame timer for animated GIF playback
            _gifFrameTimer = new DispatcherTimer();
            _gifFrameTimer.Tick += GifFrameTimer_Tick;

            // Setup cursor hide timer
            _cursorHideTimer = new DispatcherTimer();
            _cursorHideTimer.Interval = AppConstants.Timing.CursorHideDelay;
            _cursorHideTimer.Tick += CursorHideTimer_Tick;

            // Ensure cursor is visible initially
            Mouse.OverrideCursor = null;
            _isCursorHidden = false;
            UpdateAudioStatusDisplay();
            SetFileNamePanelVisible(true, immediate: true);

            // Wire up MediaElement error handling
            VideoDisplay.MediaFailed += VideoDisplay_MediaFailed;
            VideoDisplay.MediaEnded += VideoDisplay_MediaEnded;

            // Display first image
            DisplayCurrentImage();

            // Wire up events
            PreviewKeyDown += SlideshowWindow_PreviewKeyDown;
            MouseDown += SlideshowWindow_MouseDown;
            MouseWheel += SlideshowWindow_MouseWheel;
            MouseMove += SlideshowWindow_MouseMove;
            Loaded += (s, e) => _windowLoadedTcs.TrySetResult(true);
            ContentRendered += (s, e) => Focus();
            Closed += (s, e) => 
            {
                _isClosing = true;
                _windowLoadedTcs.TrySetResult(false);
                _webMLoadGeneration++;
                _videoLoopTimer?.Stop();
                _playbackProgressTimer?.Stop();
                _gifFrameTimer?.Stop();
                StopGifDisplay();
                StopWebMDisplay();
                ResetPlaybackProgress();
                _cursorHideTimer?.Stop();
                if (_webMInitialized && WebMDisplay.CoreWebView2 != null)
                {
                    WebMDisplay.CoreWebView2.WebMessageReceived -= WebMDisplay_WebMessageReceived;
                    WebMDisplay.CoreWebView2.WebResourceRequested -= WebMDisplay_WebResourceRequested;
                }
                _webMMediaPaths.Clear();
                WebMDisplay.Dispose();
                // Restore cursor visibility when closing slideshow
                Mouse.OverrideCursor = null;
                SetFileNamePanelVisible(true, immediate: true);
            };
        }

    private void ConfigureWindowMode()
    {
        if (_windowMode == SlideshowWindowMode.FloatingWindow)
        {
            Title = "DaisyView - Floating Viewer";
            WindowStyle = WindowStyle.SingleBorderWindow;
            WindowState = WindowState.Normal;
            ResizeMode = ResizeMode.CanResize;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            Width = 1100;
            Height = 750;
            Topmost = false;
            return;
        }

        Title = "DaisyView - Slideshow";
        WindowStyle = WindowStyle.None;
        WindowState = WindowState.Maximized;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.Manual;
    }

        /// <summary>
        /// Handles MediaElement playback errors
        /// </summary>
        /// <summary>
        /// Handles MediaElement playback errors
        /// </summary>
        private void VideoDisplay_MediaFailed(object? sender, System.Windows.ExceptionRoutedEventArgs e)
        {
            _videoLoopTimer?.Stop();
            _mediaReadyForLooping = false;
            ResetPlaybackProgress();
            SkipUnsupportedAndContinue();
        }

        /// <summary>
        /// Handles MediaElement when file is opened and ready to play
        /// </summary>
        private void VideoDisplay_MediaOpened(object? sender, RoutedEventArgs e)
        {
            try
            {
                // File is loaded and ready, start playback
                _mediaReadyForLooping = true;
                _videoLoopTimer?.Start();

                if (VideoDisplay.NaturalDuration.HasTimeSpan
                    && PlaybackProgressCalculator.TryCalculateRatio(
                        VideoDisplay.Position,
                        VideoDisplay.NaturalDuration.TimeSpan,
                        out var initialRatio))
                {
                    SetPlaybackProgress(initialRatio);
                    _playbackProgressTimer?.Start();
                }
                else
                {
                    ResetPlaybackProgress();
                }

                VideoDisplay.Play();
            }
            catch (Exception ex)
            {
                FileNameDisplay.Text = $"Playback error: {ex.Message}";
                FileNameDisplay.Foreground = System.Windows.Media.Brushes.Yellow;
            }
        }

        /// <summary>
        /// Handles end of media playback and restarts from the beginning.
        /// </summary>
        private void VideoDisplay_MediaEnded(object? sender, RoutedEventArgs e)
        {
            if (_isPlaybackPaused)
                return;

            RestartPlaybackFromStart();
        }

        /// <summary>
        /// Handles video looping
        /// </summary>
        private void VideoLoopTimer_Tick(object? sender, EventArgs e)
        {
            try
            {
                if (_isPlaybackPaused || !_mediaReadyForLooping || VideoDisplay.Source == null)
                    return;

                if (VideoDisplay.NaturalDuration.HasTimeSpan)
                {
                    if (_videoSeekAccumulator.IsSeekInFlight(VideoDisplay.Position, _isPlaybackPaused, DateTime.UtcNow))
                        return;

                    // Check if video has reached end
                    if (VideoDisplay.Position >= VideoDisplay.NaturalDuration.TimeSpan - AppConstants.Timing.VideoLoopCheckInterval)
                    {
                        RestartPlaybackFromStart();
                        return;
                    }
                }
            }
            catch
            {
                // Silently handle any timing issues
            }
        }

        /// <summary>
        /// Restarts playback from the beginning.
        /// </summary>
        private void RestartPlaybackFromStart()
        {
            try
            {
                _videoSeekAccumulator.Reset();
                VideoDisplay.Position = TimeSpan.Zero;
                if (VideoDisplay.NaturalDuration.HasTimeSpan && VideoDisplay.NaturalDuration.TimeSpan > TimeSpan.Zero)
                {
                    SetPlaybackProgress(0.0);
                }
                VideoDisplay.Play();
            }
            catch
            {
                // Ignore transient playback state issues.
            }
        }

        /// <summary>
        /// Periodically updates the bottom progress line for MediaElement videos.
        /// </summary>
        private void PlaybackProgressTimer_Tick(object? sender, EventArgs e)
        {
            try
            {
                if (_isClosing || !_mediaReadyForLooping || VideoDisplay.Source == null || !VideoDisplay.NaturalDuration.HasTimeSpan)
                    return;

                var displayPosition = _videoSeekAccumulator.GetDisplayPosition(
                    VideoDisplay.Position,
                    _isPlaybackPaused,
                    DateTime.UtcNow);

                if (PlaybackProgressCalculator.TryCalculateRatio(
                    displayPosition,
                    VideoDisplay.NaturalDuration.TimeSpan,
                    out var ratio))
                {
                    SetPlaybackProgress(ratio);
                }
            }
            catch
            {
                // Ignore transient timing issues.
            }
        }

        private void ResetPlaybackProgress()
        {
            _playbackProgressTimer?.Stop();
            _videoSeekAccumulator.Reset();
            SetPausedIndicatorVisible(false);
            if (PlaybackProgressScale != null)
            {
                PlaybackProgressScale.ScaleX = 0.0;
            }
            if (PlaybackProgressBar != null)
            {
                PlaybackProgressBar.Visibility = Visibility.Collapsed;
            }
        }

        private void SetPausedIndicatorVisible(bool paused)
        {
            _isPlaybackPaused = paused;
            if (PausedStatusBorder != null)
            {
                PausedStatusBorder.Visibility = paused ? Visibility.Visible : Visibility.Collapsed;
            }
        }

        private bool CanControlAnimatedPlayback()
        {
            if (_isClosing)
                return false;

            if (_gifController != null && _gifController.IsAnimated && GifDisplay.Visibility == Visibility.Visible)
                return true;

            if (_mediaReadyForLooping && VideoDisplay.Visibility == Visibility.Visible && VideoDisplay.Source != null)
                return true;

            if (_isWebMActive && WebMDisplay.Visibility == Visibility.Visible && _webMInitialized && WebMDisplay.CoreWebView2 != null)
                return true;

            return false;
        }

        private void TogglePlaybackPause()
        {
            if (!CanControlAnimatedPlayback())
                return;

            var nextPaused = !_isPlaybackPaused;
            SetPausedIndicatorVisible(nextPaused);

            if (_gifController != null && _gifController.IsAnimated && GifDisplay.Visibility == Visibility.Visible)
            {
                if (nextPaused)
                {
                    _gifFrameTimer?.Stop();
                }
                else if (_gifFrameTimer != null)
                {
                    _gifFrameTimer.Interval = _gifController.CurrentFrameDelay;
                    _gifFrameTimer.Start();
                }
                return;
            }

            if (_mediaReadyForLooping && VideoDisplay.Visibility == Visibility.Visible && VideoDisplay.Source != null)
            {
                try
                {
                    if (nextPaused)
                    {
                        _videoLoopTimer?.Stop();
                        _playbackProgressTimer?.Stop();
                        VideoDisplay.Pause();
                    }
                    else
                    {
                        VideoDisplay.Play();
                        _videoLoopTimer?.Start();
                        _playbackProgressTimer?.Start();
                    }
                }
                catch
                {
                    // Ignore transient MediaElement state errors.
                }
                return;
            }

            if (_isWebMActive && WebMDisplay.Visibility == Visibility.Visible && _webMInitialized && WebMDisplay.CoreWebView2 != null)
            {
                var pausedLiteral = nextPaused ? "true" : "false";
                _ = WebMDisplay.CoreWebView2.ExecuteScriptAsync(
                    $"window.daisyPlayer && window.daisyPlayer.setPaused({pausedLiteral});");
            }
        }

        private void SeekPlaybackBy(TimeSpan delta)
        {
            if (!CanControlAnimatedPlayback())
                return;

            if (_gifController != null && _gifController.IsAnimated && GifDisplay.Visibility == Visibility.Visible)
            {
                var nextDelay = _gifController.SeekBy(delta);
                SetPlaybackProgress(_gifController.ProgressRatio);

                if (!_isPlaybackPaused && _gifFrameTimer != null)
                {
                    _gifFrameTimer.Stop();
                    _gifFrameTimer.Interval = nextDelay;
                    _gifFrameTimer.Start();
                }
                return;
            }

            if (_mediaReadyForLooping && VideoDisplay.Visibility == Visibility.Visible && VideoDisplay.Source != null)
            {
                try
                {
                    if (!VideoDisplay.NaturalDuration.HasTimeSpan)
                        return;

                    var duration = VideoDisplay.NaturalDuration.TimeSpan;
                    var target = _videoSeekAccumulator.Accumulate(
                        VideoDisplay.Position,
                        duration,
                        delta,
                        _isPlaybackPaused,
                        DateTime.UtcNow);

                    VideoDisplay.Position = target;
                    if (PlaybackProgressCalculator.TryCalculateRatio(target, duration, out var ratio))
                    {
                        SetPlaybackProgress(ratio);
                    }
                }
                catch
                {
                    // Ignore transient MediaElement seek errors.
                }
                return;
            }

            if (_isWebMActive && WebMDisplay.Visibility == Visibility.Visible && _webMInitialized && WebMDisplay.CoreWebView2 != null)
            {
                var secondsLiteral = delta.TotalSeconds.ToString("R", CultureInfo.InvariantCulture);
                _ = WebMDisplay.CoreWebView2.ExecuteScriptAsync(
                    $"window.daisyPlayer && window.daisyPlayer.seekBy({secondsLiteral});");
            }
        }

        private void SetPlaybackProgress(double ratio)
        {
            if (_isClosing || PlaybackProgressBar == null || PlaybackProgressScale == null)
                return;

            PlaybackProgressScale.ScaleX = Math.Clamp(ratio, 0.0, 1.0);
            if (PlaybackProgressBar.Visibility != Visibility.Visible)
            {
                PlaybackProgressBar.Visibility = Visibility.Visible;
            }
        }

        /// <summary>
        /// Displays the current image or video with its file name at the bottom
        /// </summary>
        private void DisplayCurrentImage()
        {
            if (_session.Images.Count == 0)
                return;

            var currentImage = _session.CurrentImage;
            if (currentImage == null)
                return;

            if (!CanDisplayInSlideshow(currentImage))
            {
                SkipUnsupportedAndContinue();
                return;
            }
            
            try
            {
                _loggingService?.LogInfo(
                    "Displaying slideshow item {Index}/{Count}: {Path}",
                    _session.CurrentIndex + 1,
                    _session.Images.Count,
                    currentImage.FilePath);

                if (MediaTypeHelper.IsGif(currentImage.FilePath))
                {
                    HandleGifDisplay(currentImage);
                }
                else if (MediaTypeHelper.IsWebM(currentImage.FilePath))
                {
                    HandleWebMDisplay(currentImage);
                }
                else if (ShouldPlayAsVideo(currentImage))
                {
                    if (!HandleVideoDisplay(currentImage))
                    {
                        SkipUnsupportedAndContinue();
                        return;
                    }
                }
                else
                {
                    HandleStaticImageDisplay(currentImage);
                }
                
                UpdateFileNameDisplay(currentImage);
            }
            catch (Exception ex)
            {
                HandleDisplayError(currentImage, ex);
            }
        }

        /// <summary>
        /// Determines if the file should be played as a video (including GIFs)
        /// </summary>
        private static bool ShouldPlayAsVideo(ImageFile image)
        {
            return image.IsVideo;
        }

        /// <summary>
        /// Determines if the file can be displayed in slideshow mode.
        /// Non-MP4 videos are treated as unsupported and skipped silently.
        /// </summary>
        private static bool CanDisplayInSlideshow(ImageFile image)
        {
            if (MediaTypeHelper.IsGif(image.FilePath))
                return true;

            if (image.IsVideo)
                return MediaTypeHelper.IsMp4(image.FilePath)
                    || MediaTypeHelper.IsMpeg(image.FilePath)
                    || MediaTypeHelper.IsWebM(image.FilePath);

            return true;
        }

        /// <summary>
        /// Handles video file display
        /// </summary>
        private bool HandleVideoDisplay(ImageFile currentImage)
        {
            return PlayVideo(currentImage.FilePath);
        }

        /// <summary>
        /// Displays and animates a GIF using frame metadata for reliable looping.
        /// </summary>
        private void HandleGifDisplay(ImageFile currentImage)
        {
            _videoLoopTimer?.Stop();
            _mediaReadyForLooping = false;
            VideoDisplay.Stop();
            VideoDisplay.Source = null;
            StopWebMDisplay();
            StopGifDisplay();
            ResetPlaybackProgress();

            var fullPath = System.IO.Path.GetFullPath(currentImage.FilePath);
            if (!System.IO.File.Exists(fullPath))
                throw new InvalidOperationException($"GIF file not found: {fullPath}");

            VideoDisplay.Visibility = Visibility.Collapsed;
            VideoNotSupportedOverlay.Visibility = Visibility.Collapsed;
            ImageDisplay.Visibility = Visibility.Collapsed;
            GifDisplay.Visibility = Visibility.Visible;

            _gifController = GifPlaybackController.LoadFromFile(fullPath);
            GifDisplay.Source = _gifController.Bitmap;

            if (_gifController.IsAnimated && _gifFrameTimer != null)
            {
                SetPlaybackProgress(_gifController.ProgressRatio);
                _gifFrameTimer.Interval = _gifController.CurrentFrameDelay;
                _gifFrameTimer.Start();
            }
        }

        /// <summary>
        /// Displays a static image
        /// </summary>
        private void HandleStaticImageDisplay(ImageFile currentImage)
        {
            _videoLoopTimer?.Stop();
            _mediaReadyForLooping = false;
            VideoDisplay.Stop();
            VideoDisplay.Source = null;
            StopGifDisplay();
            StopWebMDisplay();
            ResetPlaybackProgress();

            System.Windows.Media.Imaging.BitmapSource? imageSource = null;

            // Check if this is a FITS file
            if (MediaTypeHelper.IsFitsFile(currentImage.FilePath))
            {
                imageSource = _fitsImageService?.LoadFitsImage(currentImage.FilePath);
            }
            else
            {
                var bitmap = new System.Windows.Media.Imaging.BitmapImage();
                bitmap.BeginInit();
                bitmap.UriSource = new Uri(System.IO.Path.GetFullPath(currentImage.FilePath), UriKind.Absolute);
                bitmap.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
                bitmap.EndInit();
                bitmap.Freeze();
                imageSource = bitmap;
            }

            VideoDisplay.Visibility = Visibility.Collapsed;
            VideoNotSupportedOverlay.Visibility = Visibility.Collapsed;
            ImageDisplay.Visibility = Visibility.Visible;
            ImageDisplay.Source = imageSource;
        }

        /// <summary>
        /// Updates the file name display with position and appropriate color
        /// </summary>
        private void UpdateFileNameDisplay(ImageFile currentImage)
        {
            var position = $"[{_session.CurrentIndex + 1}/{_session.Images.Count}] ";
            FileNameDisplay.Text = position + currentImage.DisplayName;
            FileNameDisplay.Foreground = currentImage.IsMarked
                ? System.Windows.Media.Brushes.Red
                : System.Windows.Media.Brushes.White;
        }

        /// <summary>
        /// Handles display errors by showing error message
        /// </summary>
        private void HandleDisplayError(ImageFile currentImage, Exception ex)
        {
            _videoLoopTimer?.Stop();
            _mediaReadyForLooping = false;
            VideoDisplay.Stop();
            VideoDisplay.Source = null;
            StopGifDisplay();
            StopWebMDisplay();
            ResetPlaybackProgress();
            VideoDisplay.Visibility = Visibility.Collapsed;
            VideoNotSupportedOverlay.Visibility = Visibility.Collapsed;
            ImageDisplay.Visibility = Visibility.Visible;
            ImageDisplay.Source = null;
            FileNameDisplay.Text = $"Error loading: {currentImage.DisplayName} - {ex.Message}";
            FileNameDisplay.Foreground = System.Windows.Media.Brushes.Yellow;
        }

        /// <summary>
        /// Displays a WebM video using WebView2 (HTML5 video).
        /// On error, logs the failure, shows a black screen, and waits for manual navigation.
        /// </summary>
        private void HandleWebMDisplay(ImageFile currentImage)
        {
            _videoLoopTimer?.Stop();
            _mediaReadyForLooping = false;
            VideoDisplay.Stop();
            VideoDisplay.Source = null;
            StopGifDisplay();
            ResetPlaybackProgress();

            VideoDisplay.Visibility = Visibility.Collapsed;
            VideoNotSupportedOverlay.Visibility = Visibility.Collapsed;
            ImageDisplay.Visibility = Visibility.Collapsed;
            ImageDisplay.Source = null;

            var loadId = ++_webMLoadGeneration;
            _ = LoadWebMAsync(currentImage, loadId);
        }

        private async Task LoadWebMAsync(ImageFile currentImage, int loadId)
        {
            try
            {
                if (!File.Exists(currentImage.FilePath))
                {
                    ShowBlackScreenForWebMError(currentImage, loadId, "WebM file does not exist");
                    return;
                }

                var fileInfo = new FileInfo(currentImage.FilePath);
                if (fileInfo.Length == 0)
                {
                    ShowBlackScreenForWebMError(currentImage, loadId, "WebM file is empty (0 bytes)");
                    return;
                }

                // Make the black WebView2 surface visible before initializing so WPF arranges
                // a non-zero HWND before EnsureCoreWebView2Async runs.
                _isWebMActive = true;
                WebMDisplay.Visibility = Visibility.Visible;

                _loggingService?.LogInfo(
                    "Loading WebM via WebView2 (loadId={LoadId}): {Path} ({Bytes} bytes)",
                    loadId,
                    currentImage.FilePath,
                    fileInfo.Length);

                var ready = await EnsureWebMInitializedAsync();
                if (_isClosing || loadId != _webMLoadGeneration)
                    return;

                if (!ready || WebMDisplay.CoreWebView2 == null)
                {
                    ShowBlackScreenForWebMError(currentImage, loadId, "WebView2 could not be initialized for WebM playback");
                    return;
                }

                var fullPath = Path.GetFullPath(currentImage.FilePath);
                var mediaKey = $"viewer-{loadId}.webm";
                _webMMediaPaths.Clear();
                _webMMediaPaths[mediaKey] = fullPath;

                var mediaUrl = $"https://{WebView2MediaHelper.VirtualHostName}/{mediaKey}";
                var urlJson = JsonSerializer.Serialize(mediaUrl);
                var audioLiteral = _session.AudioEnabled ? "true" : "false";
                var cursorLiteral = _isCursorHidden ? "true" : "false";

                WebMDisplay.Visibility = Visibility.Visible;
                WebMDisplay.Focus();

                var scriptResult = await WebMDisplay.CoreWebView2.ExecuteScriptAsync(
                    $"window.daisyPlayer.setCursorHidden({cursorLiteral});" +
                    $"window.daisyPlayer.load({urlJson}, {audioLiteral}, {loadId});");
                _loggingService?.LogInfo(
                    "Invoked daisyPlayer.load (loadId={LoadId}, url={Url}, audio={Audio}) -> {Result}",
                    loadId,
                    mediaUrl,
                    _session.AudioEnabled,
                    scriptResult);
            }
            catch (Exception ex)
            {
                ShowBlackScreenForWebMError(currentImage, loadId, ex.Message, ex);
            }
        }

        private Task<bool> EnsureWebMInitializedAsync()
        {
            if (_webMInitialized && WebMDisplay.CoreWebView2 != null)
                return Task.FromResult(true);

            if (_webMInitFailed)
                return Task.FromResult(false);

            _webMInitTask ??= InitializeWebMCoreAsync();
            return _webMInitTask;
        }

        private async Task<bool> InitializeWebMCoreAsync()
        {
            var initWatch = System.Diagnostics.Stopwatch.StartNew();
            try
            {
                // Ensure the parent Window HWND exists before calling EnsureCoreWebView2Async,
                // since DisplayCurrentImage() may run in the constructor before Show/ShowDialog.
                var loaded = await _windowLoadedTcs.Task;
                if (!loaded || _isClosing)
                    return false;

                _loggingService?.LogInfo("Initializing WebView2 viewer for WebM playback...");

                var userDataFolder = WebView2MediaHelper.GetUserDataFolder("Viewer");
                var options = WebView2MediaHelper.CreateEnvironmentOptions();
                _webMEnvironment = await CoreWebView2Environment.CreateAsync(null, userDataFolder, options);

                if (_isClosing)
                    return false;

                await WebMDisplay.EnsureCoreWebView2Async(_webMEnvironment);
                if (_isClosing || WebMDisplay.CoreWebView2 == null)
                    return false;

                var core = WebMDisplay.CoreWebView2;
                core.Settings.AreDefaultContextMenusEnabled = false;
                core.Settings.AreDevToolsEnabled = false;
                core.Settings.IsStatusBarEnabled = false;
                core.Settings.IsZoomControlEnabled = false;
                core.AddWebResourceRequestedFilter(
                    $"https://{WebView2MediaHelper.VirtualHostName}/*",
                    CoreWebView2WebResourceContext.All);
                core.WebResourceRequested += WebMDisplay_WebResourceRequested;
                core.WebMessageReceived += WebMDisplay_WebMessageReceived;

                var navCompleted = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                void OnNavigationCompleted(object? sender, CoreWebView2NavigationCompletedEventArgs e)
                {
                    core.NavigationCompleted -= OnNavigationCompleted;
                    if (!e.IsSuccess)
                    {
                        _loggingService?.LogError(
                            "WebView2 player navigation failed: {Status}",
                            null,
                            e.WebErrorStatus);
                    }
                    navCompleted.TrySetResult(e.IsSuccess);
                }

                core.NavigationCompleted += OnNavigationCompleted;
                var hostFolder = WebView2MediaHelper.EnsureHostHtmlFile(
                    "player.html",
                    WebView2MediaHelper.BuildPlayerHtml());
                core.SetVirtualHostNameToFolderMapping(
                    WebView2MediaHelper.HostVirtualHostName,
                    hostFolder,
                    CoreWebView2HostResourceAccessKind.Allow);
                core.Navigate(WebView2MediaHelper.BuildHostUrl("player.html"));

                var success = await navCompleted.Task;
                if (!success)
                {
                    _webMInitFailed = true;
                    _loggingService?.LogError("WebView2 player host page failed to load for WebM playback.");
                    return false;
                }

                _webMInitialized = true;
                _loggingService?.LogInfo(
                    "WebView2 viewer initialized in {ElapsedMs}ms",
                    initWatch.ElapsedMilliseconds);
                return true;
            }
            catch (Exception ex)
            {
                _webMInitFailed = true;
                _loggingService?.LogError("Failed to initialize WebView2 for WebM playback", ex);
                return false;
            }
        }

        private void StopWebMDisplay()
        {
            _webMLoadGeneration++;
            _isWebMActive = false;
            WebMDisplay.Visibility = Visibility.Collapsed;
            ResetPlaybackProgress();

            if (_webMInitialized && !_isClosing && WebMDisplay.CoreWebView2 != null)
            {
                _ = WebMDisplay.CoreWebView2.ExecuteScriptAsync("window.daisyPlayer && window.daisyPlayer.stop();");
            }
        }

        private void ShowBlackScreenForWebMError(
            ImageFile currentImage,
            int loadId,
            string reason,
            Exception? exception = null)
        {
            if (_isClosing || loadId != _webMLoadGeneration)
                return;

            _loggingService?.LogError(
                "WebM playback failed for {Path}: {Reason}",
                exception,
                currentImage.FilePath,
                reason);

            _isWebMActive = false;
            WebMDisplay.Visibility = Visibility.Collapsed;
            VideoDisplay.Visibility = Visibility.Collapsed;
            GifDisplay.Visibility = Visibility.Collapsed;
            ImageDisplay.Visibility = Visibility.Collapsed;
            ImageDisplay.Source = null;
            VideoNotSupportedOverlay.Visibility = Visibility.Collapsed;
            ResetPlaybackProgress();

            if (_webMInitialized && WebMDisplay.CoreWebView2 != null)
            {
                _ = WebMDisplay.CoreWebView2.ExecuteScriptAsync("window.daisyPlayer && window.daisyPlayer.stop();");
            }

            UpdateFileNameDisplay(currentImage);
            Focus();
        }

        private void WebMDisplay_WebResourceRequested(object? sender, CoreWebView2WebResourceRequestedEventArgs e)
        {
            if (_webMEnvironment == null)
                return;

            WebView2MediaHelper.HandleMediaWebResourceRequested(
                e,
                _webMEnvironment,
                uri =>
                {
                    var key = uri.AbsolutePath.TrimStart('/');
                    return _webMMediaPaths.TryGetValue(key, out var path) ? path : null;
                },
                _loggingService);
        }

        private void WebMDisplay_WebMessageReceived(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
        {
            if (_isClosing)
                return;

            WebMessagePayload? payload;
            try
            {
                payload = JsonSerializer.Deserialize<WebMessagePayload>(
                    e.WebMessageAsJson,
                    new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
            }
            catch
            {
                return;
            }

            if (payload == null || string.IsNullOrEmpty(payload.Type))
                return;

            switch (payload.Type)
            {
                case "opened":
                    if (payload.LoadId == _webMLoadGeneration)
                    {
                        _loggingService?.LogInfo(
                            "WebM playback opened: {Source} ({Details})",
                            payload.Src ?? "(unknown)",
                            payload.Message ?? string.Empty);
                    }
                    break;
                case "progress":
                    if (_isWebMActive
                        && payload.LoadId == _webMLoadGeneration
                        && PlaybackProgressCalculator.TryCalculateRatio(payload.CurrentTime, payload.Duration, out var ratio))
                    {
                        SetPlaybackProgress(ratio);
                    }
                    break;
                case "debug":
                    if (payload.LoadId == _webMLoadGeneration)
                    {
                        _loggingService?.LogInfo(
                            "WebM player state (loadId={LoadId}): {Message}",
                            payload.LoadId,
                            payload.Message ?? string.Empty);
                    }
                    break;
                case "error":
                    if (payload.LoadId == _webMLoadGeneration && _session.CurrentImage != null)
                    {
                        ShowBlackScreenForWebMError(
                            _session.CurrentImage,
                            payload.LoadId,
                            payload.Message ?? "WebM media playback error");
                    }
                    break;
                case "keydown":
                    HandleWebMKeyDown(payload);
                    break;
                case "mousedown":
                    if (payload.Button == 0)
                        ShowPreviousImage();
                    else if (payload.Button == 2)
                        ShowNextImage();
                    else if (payload.Button == 1)
                        Close();
                    break;
                case "wheel":
                    if (payload.DeltaY < 0)
                        ShowPreviousImage();
                    else if (payload.DeltaY > 0)
                        ShowNextImage();
                    break;
                case "mousemove":
                    HandleMouseActivity(new Point(payload.X, payload.Y));
                    break;
            }
        }

        private void HandleWebMKeyDown(WebMessagePayload payload)
        {
            if (_windowMode == SlideshowWindowMode.FloatingWindow
                && (payload.Code == "BracketRight" || payload.Key == "]")
                && ((payload.CtrlKey && payload.ShiftKey) || (payload.CtrlKey && payload.AltKey)))
            {
                Close();
                return;
            }

            switch (payload.Key)
            {
                case "ArrowRight":
                    ShowNextImage();
                    break;
                case "ArrowLeft":
                    ShowPreviousImage();
                    break;
                case " ":
                    MarkCurrentImage();
                    break;
                case "m":
                case "M":
                    if (!payload.CtrlKey && !payload.AltKey)
                        ToggleAudio();
                    break;
                case "p":
                case "P":
                    if (!payload.CtrlKey && !payload.AltKey && !payload.Repeat)
                        TogglePlaybackPause();
                    break;
                case "s":
                case "S":
                    if (!payload.CtrlKey && !payload.AltKey)
                        SeekPlaybackBy(AppConstants.Timing.PlaybackSeekStep);
                    break;
                case "b":
                case "B":
                    if (!payload.CtrlKey && !payload.AltKey)
                        SeekPlaybackBy(-AppConstants.Timing.PlaybackSeekStep);
                    break;
                case "Escape":
                case "F11":
                    Close();
                    break;
                case "1": case "2": case "3": case "4": case "5":
                case "6": case "7": case "8": case "9": case "0":
                    _onAddToFavorites?.Invoke(payload.Key);
                    break;
            }
        }

        private void UpdateWebMCursorVisibility(bool hidden)
        {
            if (_webMInitialized && !_isClosing && _isWebMActive && WebMDisplay.CoreWebView2 != null)
            {
                var hiddenLiteral = hidden ? "true" : "false";
                _ = WebMDisplay.CoreWebView2.ExecuteScriptAsync(
                    $"window.daisyPlayer && window.daisyPlayer.setCursorHidden({hiddenLiteral});");
            }
        }

        /// <summary>
        /// Displays a video by playing it in the MediaElement
        /// </summary>
        private bool PlayVideo(string videoPath)
        {
            try
            {
                // Fully stop and clear the previous video
                _videoLoopTimer?.Stop();
                _mediaReadyForLooping = false;
                VideoDisplay.Stop();
                VideoDisplay.Source = null;
                StopGifDisplay();
                StopWebMDisplay();
                ResetPlaybackProgress();
                
                // Ensure we have a valid file path
                if (!System.IO.File.Exists(videoPath))
                {
                    return false;
                }

                // Verify file size to ensure it's a valid file
                var fileInfo = new System.IO.FileInfo(videoPath);
                if (fileInfo.Length == 0)
                {
                    return false;
                }

                // Create proper file:// URI for MediaElement
                var fullPath = System.IO.Path.GetFullPath(videoPath);
                var fileUri = new Uri(fullPath, UriKind.Absolute);

                // Hide overlay before setting source
                ImageDisplay.Visibility = Visibility.Collapsed;
                VideoNotSupportedOverlay.Visibility = Visibility.Collapsed;
                VideoDisplay.Visibility = Visibility.Visible;
                
                // Set source - MediaElement will handle loading asynchronously
                // The MediaOpened event will fire when the file is ready to play
                VideoDisplay.Source = fileUri;
                VideoDisplay.Volume = _session.AudioEnabled ? 1.0 : 0.0;
                VideoDisplay.IsMuted = !_session.AudioEnabled;
                return true;
            }
            catch
            {
                return false;
            }
        }

    /// <summary>
    /// Silently advances to the next displayable file.
    /// </summary>
    private void SkipUnsupportedAndContinue()
    {
        if (_isSkippingUnsupported)
            return;

        if (_session.Images.Count <= 1)
            return;

        _isSkippingUnsupported = true;
        try
        {
            var startIndex = _session.CurrentIndex;
            do
            {
                _session.Next();
                var candidate = _session.CurrentImage;
                if (candidate == null)
                    return;

                if (CanDisplayInSlideshow(candidate))
                {
                    DisplayCurrentImage();
                    return;
                }
            }
            while (_session.CurrentIndex != startIndex);
        }
        finally
        {
            _isSkippingUnsupported = false;
        }
    }

    /// <summary>
    /// Stops GIF playback and releases the active GIF controller.
    /// </summary>
    private void StopGifDisplay()
    {
        _gifFrameTimer?.Stop();
        GifDisplay.Source = null;
        _gifController?.Dispose();
        _gifController = null;
        GifDisplay.Visibility = Visibility.Collapsed;
    }

    private void GifFrameTimer_Tick(object? sender, EventArgs e)
    {
        if (_isClosing || _isPlaybackPaused || _gifController == null || !_gifController.IsAnimated)
        {
            _gifFrameTimer?.Stop();
            return;
        }

        try
        {
            var nextDelay = _gifController.AdvanceFrame();
            SetPlaybackProgress(_gifController.ProgressRatio);
            if (_gifFrameTimer != null)
            {
                _gifFrameTimer.Interval = nextDelay;
            }
        }
        catch
        {
            _gifFrameTimer?.Stop();
        }
    }

    /// <summary>
    /// Moves to the next image, wrapping to the first image if at the end
    /// </summary>
    private void ShowNextImage()
    {
        if (_session.Images.Count == 0)
            return;

        _session.Next();
        DisplayCurrentImage();
    }

    /// <summary>
    /// Moves to the previous image, wrapping to the last image if at the beginning
    /// </summary>
    private void ShowPreviousImage()
    {
        if (_session.Images.Count == 0)
            return;

        _session.Previous();
        DisplayCurrentImage();
    }

    /// <summary>
    /// Marks/unmarks the current image
    /// </summary>
    private void MarkCurrentImage()
    {
        if (_session.Images.Count > 0 && _session.CurrentImage != null)
        {
            _session.MarkCurrent();
            UpdateFileNameDisplay(_session.CurrentImage);

            if (_session.CurrentImage.IsMarked)
            {
                ShowFileNameTemporarily();
            }
        }
    }

    /// <summary>
    /// Shows the filename panel and reuses the existing inactivity timer to hide it again.
    /// </summary>
    private void ShowFileNameTemporarily()
    {
        SetFileNamePanelVisible(true);
        _cursorHideTimer?.Stop();
        _cursorHideTimer?.Start();
    }

    /// <summary>
    /// Updates the audio status indicator in the bottom bar.
    /// </summary>
    private void UpdateAudioStatusDisplay()
    {
        if (AudioStatusDisplay == null)
            return;

        if (_session.AudioEnabled)
        {
            AudioStatusDisplay.Text = "🔊";
            AudioStatusDisplay.Foreground = System.Windows.Media.Brushes.Gold;
            AudioStatusDisplay.ToolTip = "Audio on (press M to mute)";
        }
        else
        {
            AudioStatusDisplay.Text = "🔇 Muted";
            AudioStatusDisplay.Foreground = System.Windows.Media.Brushes.Gray;
            AudioStatusDisplay.ToolTip = "Audio muted (press M to unmute)";
        }
    }

    private void AudioStatusDisplay_MouseDown(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        if (e.ChangedButton == MouseButton.Left)
        {
            ToggleAudio();
        }
    }

    private void ApplyAudioState(bool showIndicator)
    {
        VideoDisplay.Volume = _session.AudioEnabled ? 1.0 : 0.0;
        VideoDisplay.IsMuted = !_session.AudioEnabled;
        if (_webMInitialized && !_isClosing && WebMDisplay.CoreWebView2 != null)
        {
            var mutedLiteral = _session.AudioEnabled ? "false" : "true";
            _ = WebMDisplay.CoreWebView2.ExecuteScriptAsync(
                $"window.daisyPlayer && window.daisyPlayer.setMuted({mutedLiteral});");
        }

        UpdateAudioStatusDisplay();
        if (showIndicator)
        {
            ShowFileNameTemporarily();
        }
    }

    /// <summary>
    /// Synchronizes audio state from the main window without firing the change callback.
    /// </summary>
    public void SetAudioEnabled(bool enabled)
    {
        if (_session.AudioEnabled == enabled)
            return;

        _session.SetAudioEnabled(enabled);
        ApplyAudioState(showIndicator: true);
    }

    /// <summary>
    /// Toggles audio on/off for video playback
    /// </summary>
    private void ToggleAudio()
    {
        _session.ToggleAudio();
        ApplyAudioState(showIndicator: true);
        _loggingService?.LogInfo("Viewer audio toggled: {State}", _session.AudioEnabled ? "enabled" : "muted");
        _onAudioChanged?.Invoke(_session.AudioEnabled);
    }

    /// <summary>
    /// Handles keyboard input (arrows, spacebar, ESC, F11)
    /// </summary>
    /// </summary>
    private void SlideshowWindow_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        e.Handled = true;
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        var modifiers = Keyboard.Modifiers;
        if (_windowMode == SlideshowWindowMode.FloatingWindow
            && key == Key.Oem6
            && (modifiers == (ModifierKeys.Control | ModifierKeys.Shift)
                || modifiers == (ModifierKeys.Control | ModifierKeys.Alt)))
        {
            Close();
            return;
        }

        switch (key)
        {
            case Key.Right:
                ShowNextImage();
                break;
            case Key.Left:
                ShowPreviousImage();
                break;
            case Key.Space:
                MarkCurrentImage();
                break;
            case Key.M:
                if (modifiers == ModifierKeys.None || modifiers == ModifierKeys.Shift)
                    ToggleAudio();
                else
                    e.Handled = false;
                break;
            case Key.P:
                if (modifiers == ModifierKeys.None || modifiers == ModifierKeys.Shift)
                {
                    if (!e.IsRepeat)
                        TogglePlaybackPause();
                }
                else
                {
                    e.Handled = false;
                }
                break;
            case Key.S:
                if (modifiers == ModifierKeys.None || modifiers == ModifierKeys.Shift)
                    SeekPlaybackBy(AppConstants.Timing.PlaybackSeekStep);
                else
                    e.Handled = false;
                break;
            case Key.B:
                if (modifiers == ModifierKeys.None || modifiers == ModifierKeys.Shift)
                    SeekPlaybackBy(-AppConstants.Timing.PlaybackSeekStep);
                else
                    e.Handled = false;
                break;
            case Key.Escape:
            case Key.F11:
                Close();
                break;
            case Key.D1: case Key.NumPad1: _onAddToFavorites?.Invoke("1"); break;
            case Key.D2: case Key.NumPad2: _onAddToFavorites?.Invoke("2"); break;
            case Key.D3: case Key.NumPad3: _onAddToFavorites?.Invoke("3"); break;
            case Key.D4: case Key.NumPad4: _onAddToFavorites?.Invoke("4"); break;
            case Key.D5: case Key.NumPad5: _onAddToFavorites?.Invoke("5"); break;
            case Key.D6: case Key.NumPad6: _onAddToFavorites?.Invoke("6"); break;
            case Key.D7: case Key.NumPad7: _onAddToFavorites?.Invoke("7"); break;
            case Key.D8: case Key.NumPad8: _onAddToFavorites?.Invoke("8"); break;
            case Key.D9: case Key.NumPad9: _onAddToFavorites?.Invoke("9"); break;
            case Key.D0: case Key.NumPad0: _onAddToFavorites?.Invoke("0"); break;
            default:
                e.Handled = false;
                break;
        }
    }

    /// <summary>
    /// Handles mouse button clicks (left: previous, right: next, middle: exit)
    /// </summary>
    private void SlideshowWindow_MouseDown(object sender, MouseButtonEventArgs e)
    {
        switch (e.LeftButton)
        {
            case MouseButtonState.Pressed:
                ShowPreviousImage();
                e.Handled = true;
                break;
        }
        
        if (e.RightButton == MouseButtonState.Pressed)
        {
            ShowNextImage();
            e.Handled = true;
        }
        
        if (e.MiddleButton == MouseButtonState.Pressed)
        {
            Close();
            e.Handled = true;
        }
    }

    /// <summary>
    /// Handles mouse wheel (up: previous, down: next)
    /// </summary>
    private void SlideshowWindow_MouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (e.Delta > 0)
            ShowPreviousImage();
        else
            ShowNextImage();

        e.Handled = true;
    }

    /// <summary>
    /// Gets the currently displayed image
    /// </summary>
    public ImageFile? GetCurrentImage()
    {
        return _session.CurrentImage;
    }

    /// <summary>
    /// Gets all images in their current order
    /// </summary>
    public List<ImageFile> GetImages()
    {
        return _session.Images;
    }

    /// <summary>
    /// Handles mouse movement - shows cursor and resets hide timer
    /// </summary>
    private void SlideshowWindow_MouseMove(object sender, MouseEventArgs e)
    {
        // Only respond to actual mouse movement, not UI focus events
        HandleMouseActivity(e.GetPosition(this));
    }

    private void HandleMouseActivity(Point currentPosition)
    {
        if (currentPosition == _lastMousePosition)
            return;

        _lastMousePosition = currentPosition;

        // Show cursor if it was hidden
        if (_isCursorHidden)
        {
            Mouse.OverrideCursor = null;
            _isCursorHidden = false;
            UpdateWebMCursorVisibility(false);
            SetFileNamePanelVisible(true);
        }

        // Restart the hide timer
        _cursorHideTimer?.Stop();
        _cursorHideTimer?.Start();
    }

    /// <summary>
    /// Handles cursor hide timer - hides cursor after 2 seconds of inactivity
    /// </summary>
    private void CursorHideTimer_Tick(object? sender, EventArgs e)
    {
        _cursorHideTimer?.Stop();
        Mouse.OverrideCursor = Cursors.None;
        _isCursorHidden = true;
        UpdateWebMCursorVisibility(true);
        SetFileNamePanelVisible(false);
    }

    /// <summary>
    /// Fades the filename panel in or out to match cursor visibility.
    /// </summary>
    private void SetFileNamePanelVisible(bool visible, bool immediate = false)
    {
        if (FileNamePanel == null)
            return;

        FileNamePanel.BeginAnimation(UIElement.OpacityProperty, null);

        if (immediate)
        {
            FileNamePanel.Opacity = visible ? 1.0 : 0.0;
            return;
        }

        var fade = new DoubleAnimation
        {
            To = visible ? 1.0 : 0.0,
            Duration = TimeSpan.FromMilliseconds(180),
            FillBehavior = FillBehavior.HoldEnd
        };

        FileNamePanel.BeginAnimation(UIElement.OpacityProperty, fade);
    }
}
