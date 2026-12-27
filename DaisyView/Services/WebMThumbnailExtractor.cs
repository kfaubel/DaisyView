using System;
using System.Collections.Concurrent;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Interop;
using Microsoft.Web.WebView2.Core;

namespace DaisyView.Services;

/// <summary>
/// Extracts JPEG thumbnail frames from WebM videos using a lazy, single hidden WebView2
/// instance hosted on a dedicated STA thread.
/// Uses postMessage for async capture results and WebResourceRequested for HTTP Range streaming.
/// </summary>
public sealed class WebMThumbnailExtractor : IDisposable
{
    private static readonly TimeSpan ExtractionTimeout = TimeSpan.FromSeconds(8);
    private readonly LoggingService _loggingService;
    private readonly SemaphoreSlim _extractLock = new(1, 1);
    private readonly object _hostInitLock = new();
    private readonly ConcurrentDictionary<string, string> _mediaPaths = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, TaskCompletionSource<FrameCaptureResponse>> _pendingCaptures =
        new(StringComparer.OrdinalIgnoreCase);

    private Thread? _staThread;
    private System.Windows.Threading.Dispatcher? _dispatcher;
    private HwndSource? _hwndSource;
    private CoreWebView2Environment? _environment;
    private CoreWebView2Controller? _controller;
    private CoreWebView2? _coreWebView2;
    private long _requestCounter;
    private bool _initFailed;
    private bool _disposed;

    private sealed class FrameCaptureResponse
    {
        public string? Type { get; set; }
        public string? RequestId { get; set; }
        public bool Ok { get; set; }
        public string? DataUrl { get; set; }
        public string? Error { get; set; }
    }

    public WebMThumbnailExtractor(LoggingService loggingService)
    {
        _loggingService = loggingService;
    }

    /// <summary>
    /// Attempts to capture a JPEG thumbnail frame from the specified WebM file.
    /// Returns null if extraction fails or WebView2 is unavailable.
    /// </summary>
    public byte[]? TryExtractThumbnailBytes(string videoPath, int thumbnailSize)
    {
        if (_disposed || _initFailed || string.IsNullOrWhiteSpace(videoPath))
            return null;

        if (!File.Exists(videoPath))
            return null;

        if (!_extractLock.Wait(ExtractionTimeout))
        {
            _loggingService.LogTrace("WebM thumbnail extractor busy; skipping {Path}", videoPath);
            return null;
        }

        try
        {
            if (_disposed || _initFailed)
                return null;

            var dispatcher = EnsureStaThread();
            if (dispatcher == null)
                return null;

            var task = ExtractOnStaAsync(dispatcher, videoPath, thumbnailSize);
            if (!task.Wait(ExtractionTimeout))
            {
                _loggingService.LogWarning("WebM thumbnail extraction timed out for {Path}", videoPath);
                return null;
            }

            return task.GetAwaiter().GetResult();
        }
        catch (Exception ex)
        {
            _loggingService.LogWarning(
                "WebM thumbnail extraction failed for {Path}: {Message}",
                videoPath,
                ex.Message);
            return null;
        }
        finally
        {
            _extractLock.Release();
        }
    }

    private System.Windows.Threading.Dispatcher? EnsureStaThread()
    {
        lock (_hostInitLock)
        {
            if (_disposed || _initFailed)
                return null;

            if (_dispatcher != null)
                return _dispatcher;

            using var readySignal = new ManualResetEventSlim(false);
            System.Windows.Threading.Dispatcher? createdDispatcher = null;

            _staThread = new Thread(() =>
            {
                createdDispatcher = System.Windows.Threading.Dispatcher.CurrentDispatcher;
                readySignal.Set();
                System.Windows.Threading.Dispatcher.Run();
            })
            {
                IsBackground = true,
                Name = "DaisyView.WebMThumbnailExtractor"
            };
            _staThread.SetApartmentState(ApartmentState.STA);
            _staThread.Start();

            if (!readySignal.Wait(TimeSpan.FromSeconds(5)) || createdDispatcher == null)
            {
                _initFailed = true;
                return null;
            }

            _dispatcher = createdDispatcher;
            return _dispatcher;
        }
    }

    private async Task<byte[]?> ExtractOnStaAsync(
        System.Windows.Threading.Dispatcher dispatcher,
        string videoPath,
        int thumbnailSize)
    {
        var requestId = Interlocked.Increment(ref _requestCounter).ToString();
        var resultTcs = new TaskCompletionSource<FrameCaptureResponse>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pendingCaptures[requestId] = resultTcs;

        var fullPath = Path.GetFullPath(videoPath);
        var mediaKey = $"thumb-{requestId}.webm";
        _mediaPaths[mediaKey] = fullPath;

        try
        {
            var startTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

            _ = dispatcher.BeginInvoke(new Action(async () =>
            {
                try
                {
                    if (_disposed || _initFailed)
                    {
                        startTcs.TrySetResult(false);
                        return;
                    }

                    var ready = await EnsureWebViewInitializedAsync();
                    if (!ready || _coreWebView2 == null)
                    {
                        startTcs.TrySetResult(false);
                        return;
                    }

                    var mediaUrl = $"https://{WebView2MediaHelper.VirtualHostName}/{mediaKey}";
                    var reqIdJson = JsonSerializer.Serialize(requestId);
                    var urlJson = JsonSerializer.Serialize(mediaUrl);
                    var script = $"window.captureWebMFrame({reqIdJson}, {urlJson}, {thumbnailSize});";
                    await _coreWebView2.ExecuteScriptAsync(script);
                    startTcs.TrySetResult(true);
                }
                catch (Exception ex)
                {
                    _loggingService.LogWarning(
                        "WebM thumbnail STA extraction error for {Path}: {Message}",
                        videoPath,
                        ex.Message);
                    startTcs.TrySetResult(false);
                }
            }));

            var started = await startTcs.Task;
            if (!started)
                return null;

            using var timeoutCts = new CancellationTokenSource(ExtractionTimeout);
            using var reg = timeoutCts.Token.Register(() => resultTcs.TrySetCanceled());

            var response = await resultTcs.Task;
            if (response.Ok && !string.IsNullOrEmpty(response.DataUrl))
            {
                var bytes = WebView2MediaHelper.TryDecodeDataUrlBytes(response.DataUrl);
                _loggingService.LogTrace(
                    "WebM thumbnail frame captured for {Path}: {ByteCount} bytes",
                    videoPath,
                    bytes?.Length ?? 0);
                return bytes;
            }

            _loggingService.LogTrace(
                "WebM thumbnail frame capture failed for {Path}: {Error}",
                videoPath,
                response.Error ?? "unknown error");
            return null;
        }
        catch (OperationCanceledException)
        {
            _loggingService.LogWarning("WebM thumbnail frame capture timed out for {Path}", videoPath);
            return null;
        }
        finally
        {
            _pendingCaptures.TryRemove(requestId, out _);
            _mediaPaths.TryRemove(mediaKey, out _);
        }
    }

    private async Task<bool> EnsureWebViewInitializedAsync()
    {
        if (_coreWebView2 != null)
            return true;

        if (_initFailed || _disposed)
            return false;

        try
        {
            var parameters = new HwndSourceParameters("DaisyViewWebMThumbnailHost")
            {
                Width = 320,
                Height = 240,
                WindowStyle = 0,
                ExtendedWindowStyle = 0x00000080 | 0x08000000 // WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE
            };
            _hwndSource = new HwndSource(parameters);

            var userDataFolder = WebView2MediaHelper.GetUserDataFolder("Thumbnails");
            var options = WebView2MediaHelper.CreateEnvironmentOptions();
            _environment = await CoreWebView2Environment.CreateAsync(null, userDataFolder, options);

            _controller = await _environment.CreateCoreWebView2ControllerAsync(_hwndSource.Handle);
            _controller.Bounds = new System.Drawing.Rectangle(0, 0, 320, 240);
            _controller.IsVisible = true;

            _coreWebView2 = _controller.CoreWebView2;
            _coreWebView2.IsMuted = true;
            _coreWebView2.Settings.AreDefaultContextMenusEnabled = false;
            _coreWebView2.Settings.AreDevToolsEnabled = false;
            _coreWebView2.Settings.IsStatusBarEnabled = false;
            _coreWebView2.Settings.IsZoomControlEnabled = false;

            _coreWebView2.AddWebResourceRequestedFilter(
                $"https://{WebView2MediaHelper.VirtualHostName}/*",
                CoreWebView2WebResourceContext.All);
            _coreWebView2.WebResourceRequested += CoreWebView2_WebResourceRequested;
            _coreWebView2.WebMessageReceived += CoreWebView2_WebMessageReceived;

            var navCompleted = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            void OnNavigationCompleted(object? sender, CoreWebView2NavigationCompletedEventArgs e)
            {
                _coreWebView2.NavigationCompleted -= OnNavigationCompleted;
                navCompleted.TrySetResult(e.IsSuccess);
            }

            _coreWebView2.NavigationCompleted += OnNavigationCompleted;
            var hostFolder = WebView2MediaHelper.EnsureHostHtmlFile(
                "thumbnail.html",
                WebView2MediaHelper.BuildThumbnailHtml());
            _coreWebView2.SetVirtualHostNameToFolderMapping(
                WebView2MediaHelper.HostVirtualHostName,
                hostFolder,
                CoreWebView2HostResourceAccessKind.Allow);
            _coreWebView2.Navigate(WebView2MediaHelper.BuildHostUrl("thumbnail.html"));

            var success = await navCompleted.Task;
            if (!success)
            {
                _initFailed = true;
                _loggingService.LogWarning("WebM thumbnail WebView2 host page failed to load.");
                return false;
            }

            _loggingService.LogInfo("WebM thumbnail WebView2 extractor initialized.");
            return true;
        }
        catch (Exception ex)
        {
            _initFailed = true;
            _loggingService.LogError("Failed to initialize WebView2 for WebM thumbnail extraction", ex);
            return false;
        }
    }

    private void CoreWebView2_WebResourceRequested(object? sender, CoreWebView2WebResourceRequestedEventArgs e)
    {
        if (_environment == null)
            return;

        WebView2MediaHelper.HandleMediaWebResourceRequested(
            e,
            _environment,
            uri =>
            {
                var key = uri.AbsolutePath.TrimStart('/');
                return _mediaPaths.TryGetValue(key, out var path) ? path : null;
            },
            _loggingService);
    }

    private void CoreWebView2_WebMessageReceived(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        try
        {
            var response = JsonSerializer.Deserialize<FrameCaptureResponse>(
                e.WebMessageAsJson,
                new JsonSerializerOptions { PropertyNameCaseInsensitive = true });

            if (response != null
                && string.Equals(response.Type, "captureResult", StringComparison.Ordinal)
                && !string.IsNullOrEmpty(response.RequestId)
                && _pendingCaptures.TryGetValue(response.RequestId, out var tcs))
            {
                tcs.TrySetResult(response);
            }
        }
        catch (Exception ex)
        {
            _loggingService.LogTrace("Failed to parse WebM thumbnail web message: {Message}", ex.Message);
        }
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;

        foreach (var kvp in _pendingCaptures)
        {
            kvp.Value.TrySetCanceled();
        }
        _pendingCaptures.Clear();
        _mediaPaths.Clear();

        var dispatcher = _dispatcher;
        if (dispatcher != null && !dispatcher.HasShutdownStarted)
        {
            try
            {
                dispatcher.Invoke(() =>
                {
                    if (_coreWebView2 != null)
                    {
                        _coreWebView2.WebResourceRequested -= CoreWebView2_WebResourceRequested;
                        _coreWebView2.WebMessageReceived -= CoreWebView2_WebMessageReceived;
                    }
                    _controller?.Close();
                    _controller = null;
                    _coreWebView2 = null;
                    _environment = null;
                    _hwndSource?.Dispose();
                    _hwndSource = null;
                });
                dispatcher.BeginInvokeShutdown(System.Windows.Threading.DispatcherPriority.Background);
            }
            catch
            {
            }
        }

        _extractLock.Dispose();
    }
}
