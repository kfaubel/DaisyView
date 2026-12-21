using System;
using System.Collections.Generic;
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
using XamlAnimatedGif;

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
    private List<ImageFile> _images = new();
    private int _currentImageIndex;
    private DispatcherTimer? _videoLoopTimer;
    private bool _mediaReadyForLooping = false;
    private DispatcherTimer? _cursorHideTimer;
    private FitsImageService? _fitsImageService;
    private bool _isCursorHidden = false;
    private bool _audioEnabled = true;
    private Point _lastMousePosition = new();
    private Action<string>? _onAddToFavorites;
    private bool _isSkippingUnsupported = false;
    private readonly SlideshowWindowMode _windowMode;

        public SlideshowWindow(
            List<ImageFile> images,
            int activeImageIndex = 0,
            bool audioEnabled = true,
            FitsImageService? fitsImageService = null,
            Action<string>? onAddToFavorites = null,
            SlideshowWindowMode windowMode = SlideshowWindowMode.Fullscreen)
        {
            InitializeComponent();

            _images = images;
            _currentImageIndex = Math.Max(0, activeImageIndex);
            _fitsImageService = fitsImageService;
            _audioEnabled = audioEnabled;
            _onAddToFavorites = onAddToFavorites;
            _windowMode = windowMode;
            ConfigureWindowMode();
            // Setup video looping timer
            _videoLoopTimer = new DispatcherTimer();
            _videoLoopTimer.Interval = AppConstants.Timing.VideoLoopCheckInterval;
            _videoLoopTimer.Tick += VideoLoopTimer_Tick;

            // Setup cursor hide timer
            _cursorHideTimer = new DispatcherTimer();
            _cursorHideTimer.Interval = AppConstants.Timing.CursorHideDelay;
            _cursorHideTimer.Tick += CursorHideTimer_Tick;

            // Ensure cursor is visible initially
            Mouse.OverrideCursor = null;
            _isCursorHidden = false;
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
            ContentRendered += (s, e) => Focus();
            Closed += (s, e) => 
            {
                _videoLoopTimer?.Stop();
                StopGifDisplay();
                _cursorHideTimer?.Stop();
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
            RestartPlaybackFromStart();
        }

        /// <summary>
        /// Handles video looping
        /// </summary>
        private void VideoLoopTimer_Tick(object? sender, EventArgs e)
        {
            try
            {
                if (!_mediaReadyForLooping || VideoDisplay.Source == null)
                    return;

                if (VideoDisplay.NaturalDuration.HasTimeSpan)
                {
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
                VideoDisplay.Position = TimeSpan.Zero;
                VideoDisplay.Play();
            }
            catch
            {
                // Ignore transient playback state issues.
            }
        }

        /// <summary>
        /// Displays the current image or video with its file name at the bottom
        /// </summary>
        private void DisplayCurrentImage()
        {
            if (_images.Count == 0)
                return;

            var currentImage = _images[_currentImageIndex];

            if (!CanDisplayInSlideshow(currentImage))
            {
                SkipUnsupportedAndContinue();
                return;
            }
            
            try
            {
                if (MediaTypeHelper.IsGif(currentImage.FilePath))
                {
                    HandleGifDisplay(currentImage);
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
                return MediaTypeHelper.IsMp4(image.FilePath) || MediaTypeHelper.IsMpeg(image.FilePath);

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

            var fullPath = System.IO.Path.GetFullPath(currentImage.FilePath);
            if (!System.IO.File.Exists(fullPath))
                throw new InvalidOperationException($"GIF file not found: {fullPath}");

            VideoDisplay.Visibility = Visibility.Collapsed;
            VideoNotSupportedOverlay.Visibility = Visibility.Collapsed;
            ImageDisplay.Visibility = Visibility.Collapsed;
            GifDisplay.Visibility = Visibility.Visible;

            // XamlAnimatedGif applies proper frame compositing and loops forever natively
            AnimationBehavior.SetRepeatBehavior(GifDisplay, RepeatBehavior.Forever);
            AnimationBehavior.SetSourceUri(GifDisplay, new Uri(fullPath, UriKind.Absolute));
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
            var position = $"[{_currentImageIndex + 1}/{_images.Count}] ";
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
            VideoDisplay.Visibility = Visibility.Collapsed;
            VideoNotSupportedOverlay.Visibility = Visibility.Collapsed;
            ImageDisplay.Visibility = Visibility.Visible;
            ImageDisplay.Source = null;
            FileNameDisplay.Text = $"Error loading: {currentImage.DisplayName} - {ex.Message}";
            FileNameDisplay.Foreground = System.Windows.Media.Brushes.Yellow;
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
                VideoDisplay.Volume = _audioEnabled ? 1.0 : 0.0;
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

        if (_images.Count <= 1)
            return;

        _isSkippingUnsupported = true;
        try
        {
            var startIndex = _currentImageIndex;
            do
            {
                _currentImageIndex = (_currentImageIndex + 1) % _images.Count;
                var candidate = _images[_currentImageIndex];

                if (CanDisplayInSlideshow(candidate))
                {
                    DisplayCurrentImage();
                    return;
                }
            }
            while (_currentImageIndex != startIndex);
        }
        finally
        {
            _isSkippingUnsupported = false;
        }
    }

    /// <summary>
    /// Stops XamlAnimatedGif playback and hides the GIF display element.
    /// </summary>
    private void StopGifDisplay()
    {
        AnimationBehavior.SetSourceUri(GifDisplay, null);
        GifDisplay.Visibility = Visibility.Collapsed;
    }

    /// <summary>
    /// Moves to the next image, wrapping to the first image if at the end
    /// </summary>
    private void ShowNextImage()
    {
        if (_images.Count == 0)
            return;

        _currentImageIndex = (_currentImageIndex + 1) % _images.Count;
        DisplayCurrentImage();
    }

    /// <summary>
    /// Moves to the previous image, wrapping to the last image if at the beginning
    /// </summary>
    private void ShowPreviousImage()
    {
        if (_images.Count == 0)
            return;

        _currentImageIndex = (_currentImageIndex - 1 + _images.Count) % _images.Count;
        DisplayCurrentImage();
    }

    /// <summary>
    /// Marks/unmarks the current image
    /// </summary>
    private void MarkCurrentImage()
    {
        if (_images.Count > 0)
        {
            _images[_currentImageIndex].IsMarked = !_images[_currentImageIndex].IsMarked;
            DisplayCurrentImage(); // Refresh to update color

            if (_images[_currentImageIndex].IsMarked)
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
    /// Toggles audio on/off for video playback
    /// </summary>
    private void ToggleAudio()
    {
        _audioEnabled = !_audioEnabled;
        VideoDisplay.Volume = _audioEnabled ? 1.0 : 0.0;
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
                ToggleAudio();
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
        if (_currentImageIndex >= 0 && _currentImageIndex < _images.Count)
            return _images[_currentImageIndex];
        return null;
    }

    /// <summary>
    /// Gets all images in their current order
    /// </summary>
    public List<ImageFile> GetImages()
    {
        return _images;
    }

    /// <summary>
    /// Handles mouse movement - shows cursor and resets hide timer
    /// </summary>
    private void SlideshowWindow_MouseMove(object sender, MouseEventArgs e)
    {
        // Only respond to actual mouse movement, not UI focus events
        Point currentPosition = e.GetPosition(this);
        if (currentPosition == _lastMousePosition)
            return;

        _lastMousePosition = currentPosition;

        // Show cursor if it was hidden
        if (_isCursorHidden)
        {
            Mouse.OverrideCursor = null;
            _isCursorHidden = false;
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
