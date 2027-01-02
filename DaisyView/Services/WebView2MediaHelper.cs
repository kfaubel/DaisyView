using System;
using System.IO;
using DaisyView.Constants;
using Microsoft.Web.WebView2.Core;

namespace DaisyView.Services;

/// <summary>
/// Shared WebView2 helpers for local WebM media playback and thumbnail extraction.
/// Uses virtual host mapping for host HTML pages and a WebResourceRequested handler with
/// HTTP Range (206 Partial Content) support for local WebM media files.
/// </summary>
public static class WebView2MediaHelper
{
    public const string HostVirtualHostName = "daisyview-app.local";
    public const string VirtualHostName = "daisyview-media.local";
    public const string BrowserArguments = "--autoplay-policy=no-user-gesture-required";

    /// <summary>
    /// Parsed inclusive HTTP byte range [Start, End] for a resource of a given total length.
    /// </summary>
    public readonly record struct ByteRange(long Start, long End)
    {
        public long Length => (End - Start) + 1;
    }

    /// <summary>
    /// Returns the per-purpose WebView2 user data folder under %LOCALAPPDATA%\DaisyView\WebView2.
    /// </summary>
    public static string GetUserDataFolder(string subfolder)
    {
        var path = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            AppConstants.Paths.AppDataFolderName,
            "WebView2",
            subfolder);
        Directory.CreateDirectory(path);
        return path;
    }

    /// <summary>
    /// Creates CoreWebView2Environment options consistent across viewer and thumbnail instances.
    /// </summary>
    public static CoreWebView2EnvironmentOptions CreateEnvironmentOptions()
    {
        return new CoreWebView2EnvironmentOptions(BrowserArguments);
    }

    /// <summary>
    /// Ensures the local host HTML file exists under %LOCALAPPDATA%\DaisyView\WebView2\Host
    /// and returns the folder path for virtual host mapping.
    /// </summary>
    public static string EnsureHostHtmlFile(string fileName, string htmlContent)
    {
        var hostFolder = GetUserDataFolder("Host");
        var filePath = Path.Combine(hostFolder, fileName);
        if (!File.Exists(filePath) || !string.Equals(File.ReadAllText(filePath), htmlContent, StringComparison.Ordinal))
        {
            File.WriteAllText(filePath, htmlContent);
        }

        return hostFolder;
    }

    /// <summary>
    /// Builds the HTTPS virtual-host URL for a host HTML page.
    /// </summary>
    public static string BuildHostUrl(string fileName)
    {
        return $"https://{HostVirtualHostName}/{Uri.EscapeDataString(fileName)}";
    }

    /// <summary>
    /// Builds a virtual-host HTTPS URL for a local media file.
    /// </summary>
    public static string BuildMediaUrl(string filePath, string? cacheBust = null)
    {
        var fileName = Path.GetFileName(filePath);
        var encodedName = Uri.EscapeDataString(fileName);
        var url = $"https://{VirtualHostName}/{encodedName}";
        if (!string.IsNullOrEmpty(cacheBust))
        {
            url += $"?v={Uri.EscapeDataString(cacheBust)}";
        }

        return url;
    }

    /// <summary>
    /// Parses an HTTP Range header (e.g. "bytes=0-1023", "bytes=1024-", "bytes=-512").
    /// Returns false if missing or invalid/unsatisfiable.
    /// </summary>
    public static bool TryParseByteRange(string? rangeHeader, long totalLength, out ByteRange range)
    {
        range = default;
        if (string.IsNullOrWhiteSpace(rangeHeader) || totalLength <= 0)
            return false;

        var trimmed = rangeHeader.Trim();
        if (!trimmed.StartsWith("bytes=", StringComparison.OrdinalIgnoreCase))
            return false;

        var spec = trimmed["bytes=".Length..].Trim();
        // Only single-range requests are needed for HTML5 video seeking.
        var commaIndex = spec.IndexOf(',');
        if (commaIndex >= 0)
        {
            spec = spec[..commaIndex].Trim();
        }

        var dashIndex = spec.IndexOf('-');
        if (dashIndex < 0)
            return false;

        var startText = spec[..dashIndex].Trim();
        var endText = spec[(dashIndex + 1)..].Trim();

        if (startText.Length == 0 && endText.Length == 0)
            return false;

        long start;
        long end;

        if (startText.Length == 0)
        {
            // Suffix byte range: last N bytes.
            if (!long.TryParse(endText, out var suffixLength) || suffixLength <= 0)
                return false;

            start = Math.Max(0, totalLength - suffixLength);
            end = totalLength - 1;
        }
        else
        {
            if (!long.TryParse(startText, out start) || start < 0 || start >= totalLength)
                return false;

            if (endText.Length == 0)
            {
                end = totalLength - 1;
            }
            else
            {
                if (!long.TryParse(endText, out end) || end < start)
                    return false;

                if (end >= totalLength)
                {
                    end = totalLength - 1;
                }
            }
        }

        range = new ByteRange(start, end);
        return true;
    }

    /// <summary>
    /// Handles a WebView2 WebResourceRequested event for https://daisyview-media.local/* by
    /// streaming the resolved local media file with explicit MIME type and HTTP Range support.
    /// Files are opened with FileShare.ReadWrite | FileShare.Delete to avoid blocking file ops.
    /// </summary>
    public static void HandleMediaWebResourceRequested(
        CoreWebView2WebResourceRequestedEventArgs e,
        CoreWebView2Environment environment,
        Func<Uri, string?> resolveFilePath,
        LoggingService? loggingService = null)
    {
        if (!Uri.TryCreate(e.Request.Uri, UriKind.Absolute, out var uri))
            return;

        if (!string.Equals(uri.Host, VirtualHostName, StringComparison.OrdinalIgnoreCase))
            return;

        if (string.Equals(e.Request.Method, "OPTIONS", StringComparison.OrdinalIgnoreCase))
        {
            e.Response = environment.CreateWebResourceResponse(
                Stream.Null,
                204,
                "No Content",
                "Access-Control-Allow-Origin: *\r\nAccess-Control-Allow-Headers: Range\r\nAccess-Control-Allow-Methods: GET, HEAD, OPTIONS\r\n");
            return;
        }

        var filePath = resolveFilePath(uri);
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
        {
            loggingService?.LogWarning("WebView2 media request 404: {Uri}", e.Request.Uri);
            e.Response = environment.CreateWebResourceResponse(
                Stream.Null,
                404,
                "Not Found",
                "Content-Type: text/plain\r\nAccess-Control-Allow-Origin: *\r\n");
            return;
        }

        try
        {
            var fileInfo = new FileInfo(filePath);
            var totalLength = fileInfo.Length;
            var contentType = GetMimeType(filePath);

            string? rangeHeader = null;
            if (e.Request.Headers.Contains("Range"))
            {
                rangeHeader = e.Request.Headers.GetHeader("Range");
            }

            if (TryParseByteRange(rangeHeader, totalLength, out var range))
            {
                var stream = new SubRangeReadStream(filePath, range.Start, range.Length);
                var headers =
                    $"Content-Type: {contentType}\r\n" +
                    $"Accept-Ranges: bytes\r\n" +
                    $"Content-Range: bytes {range.Start}-{range.End}/{totalLength}\r\n" +
                    $"Content-Length: {range.Length}\r\n" +
                    $"Access-Control-Allow-Origin: *\r\n" +
                    $"Cache-Control: no-store\r\n";

                e.Response = environment.CreateWebResourceResponse(stream, 206, "Partial Content", headers);
            }
            else if (!string.IsNullOrWhiteSpace(rangeHeader))
            {
                var headers =
                    $"Content-Range: bytes */{totalLength}\r\n" +
                    $"Access-Control-Allow-Origin: *\r\n";
                e.Response = environment.CreateWebResourceResponse(Stream.Null, 416, "Range Not Satisfiable", headers);
            }
            else
            {
                var stream = new FileStream(
                    filePath,
                    FileMode.Open,
                    FileAccess.Read,
                    FileShare.ReadWrite | FileShare.Delete);
                var headers =
                    $"Content-Type: {contentType}\r\n" +
                    $"Accept-Ranges: bytes\r\n" +
                    $"Content-Length: {totalLength}\r\n" +
                    $"Access-Control-Allow-Origin: *\r\n" +
                    $"Cache-Control: no-store\r\n";

                e.Response = environment.CreateWebResourceResponse(stream, 200, "OK", headers);
            }
        }
        catch (Exception ex)
        {
            loggingService?.LogError("WebView2 media request failed for {Path}: {Message}", ex, filePath, ex.Message);
            e.Response = environment.CreateWebResourceResponse(
                Stream.Null,
                500,
                "Internal Server Error",
                "Content-Type: text/plain\r\nAccess-Control-Allow-Origin: *\r\n");
        }
    }

    private static string GetMimeType(string filePath)
    {
        var ext = Path.GetExtension(filePath);
        if (ext.Equals(".webm", StringComparison.OrdinalIgnoreCase))
            return "video/webm";
        if (ext.Equals(".mp4", StringComparison.OrdinalIgnoreCase))
            return "video/mp4";

        return "application/octet-stream";
    }

    /// <summary>
    /// Decodes a base64 JPEG/PNG data URL (e.g. from canvas.toDataURL) into raw bytes.
    /// </summary>
    public static byte[]? TryDecodeDataUrlBytes(string? dataUrl)
    {
        if (string.IsNullOrWhiteSpace(dataUrl))
            return null;

        const string base64Marker = ";base64,";
        var markerIndex = dataUrl.IndexOf(base64Marker, StringComparison.OrdinalIgnoreCase);
        if (markerIndex < 0)
            return null;

        var base64Part = dataUrl[(markerIndex + base64Marker.Length)..];
        if (string.IsNullOrWhiteSpace(base64Part))
            return null;

        try
        {
            var bytes = Convert.FromBase64String(base64Part);
            return bytes.Length > 0 ? bytes : null;
        }
        catch (FormatException)
        {
            return null;
        }
    }

    /// <summary>
    /// Builds the reusable HTML host page for fullscreen and floating WebM video playback.
    /// Forwards keyboard, mouse, wheel, and video lifecycle messages to the WPF host via postMessage.
    /// </summary>
    public static string BuildPlayerHtml()
    {
        return """
<!DOCTYPE html>
<html>
<head>
<meta charset="utf-8" />
<style>
  html, body {
    margin: 0;
    padding: 0;
    width: 100%;
    height: 100%;
    background: #000;
    overflow: hidden;
    user-select: none;
  }
  #video {
    width: 100vw;
    height: 100vh;
    object-fit: contain;
    background: #000;
    display: block;
    outline: none;
  }
  .hide-cursor, .hide-cursor * {
    cursor: none !important;
  }
</style>
</head>
<body>
  <video id="video" autoplay loop playsinline preload="auto" crossorigin="anonymous"></video>
  <script>
    (function () {
      const video = document.getElementById('video');
      let activeLoadId = 0;
      let isStopping = false;
      let lastX = -1;
      let lastY = -1;
      let progressRafId = 0;
      let lastProgressSentAt = 0;
      let lastPostedRatio = -1;
      let pendingSeekTarget = null;
      let pendingSeekClearTimer = 0;
      let isPausedRequested = false;

      function post(payload) {
        if (window.chrome && window.chrome.webview) {
          window.chrome.webview.postMessage(payload);
        }
      }

      function clearPendingSeek() {
        pendingSeekTarget = null;
        if (pendingSeekClearTimer) {
          clearTimeout(pendingSeekClearTimer);
          pendingSeekClearTimer = 0;
        }
      }

      function stopProgressLoop() {
        if (progressRafId) {
          cancelAnimationFrame(progressRafId);
          progressRafId = 0;
        }
        lastProgressSentAt = 0;
        lastPostedRatio = -1;
      }

      function postProgressWithTime(currentTime, duration, force) {
        if (isStopping || !video.getAttribute('src')) return;
        if (!Number.isFinite(duration) || duration <= 0) return;
        const safeTime = Number.isFinite(currentTime) ? currentTime : 0;
        const ratio = Math.min(1, Math.max(0, safeTime / duration));
        if (!force && lastPostedRatio >= 0 && Math.abs(ratio - lastPostedRatio) < 0.0005) {
          return;
        }
        lastPostedRatio = ratio;
        post({
          type: 'progress',
          loadId: activeLoadId,
          currentTime: safeTime,
          duration: duration
        });
      }

      function postProgress(force) {
        if (isStopping || !video.getAttribute('src')) return;
        const duration = video.duration;
        if (!Number.isFinite(duration) || duration <= 0) return;
        const currentTime = Number.isFinite(video.currentTime) ? video.currentTime : 0;
        if (pendingSeekTarget !== null) {
          if (!video.seeking && Math.abs(currentTime - pendingSeekTarget) < 0.75) {
            clearPendingSeek();
          } else {
            return;
          }
        }
        postProgressWithTime(currentTime, duration, force);
      }

      function startProgressLoop() {
        if (progressRafId || isStopping || !video.getAttribute('src')) return;
        const loopLoadId = activeLoadId;
        const tick = (now) => {
          if (isStopping || activeLoadId !== loopLoadId || !video.getAttribute('src')) {
            progressRafId = 0;
            return;
          }
          if (!lastProgressSentAt || (now - lastProgressSentAt) >= 33) {
            lastProgressSentAt = now;
            postProgress(false);
          }
          if (!video.paused && !video.ended) {
            progressRafId = requestAnimationFrame(tick);
          } else {
            progressRafId = 0;
          }
        };
        progressRafId = requestAnimationFrame(tick);
      }

      window.addEventListener('error', (e) => {
        post({
          type: 'error',
          loadId: activeLoadId,
          src: video.currentSrc || video.src || '',
          code: -2,
          message: 'JS error: ' + (e.message || String(e.error || e))
        });
      });

      window.addEventListener('unhandledrejection', (e) => {
        post({
          type: 'error',
          loadId: activeLoadId,
          src: video.currentSrc || video.src || '',
          code: -3,
          message: 'Unhandled rejection: ' + (e.reason && e.reason.message ? e.reason.message : String(e.reason))
        });
      });

      video.addEventListener('loadstart', () => {
        if (isStopping || !video.getAttribute('src')) return;
        post({ type: 'debug', loadId: activeLoadId, message: 'loadstart networkState=' + video.networkState + ' readyState=' + video.readyState });
      });

      video.addEventListener('loadedmetadata', () => {
        if (isStopping || !video.getAttribute('src')) return;
        post({
          type: 'opened',
          loadId: activeLoadId,
          src: video.currentSrc || video.src,
          message: video.videoWidth + 'x' + video.videoHeight + ' duration=' + video.duration
        });
        if (isPausedRequested) {
          try { video.pause(); } catch (_) {}
          postProgress(true);
        } else {
          postProgress(true);
          startProgressLoop();
        }
      });

      video.addEventListener('durationchange', () => {
        if (isStopping || !video.getAttribute('src')) return;
        postProgress(true);
      });

      video.addEventListener('playing', () => {
        if (isStopping || !video.getAttribute('src')) return;
        if (isPausedRequested) {
          try { video.pause(); } catch (_) {}
          return;
        }
        post({ type: 'debug', loadId: activeLoadId, message: 'playing' });
        postProgress(false);
        startProgressLoop();
      });

      video.addEventListener('timeupdate', () => {
        if (isStopping || !video.getAttribute('src')) return;
        postProgress(false);
      });

      video.addEventListener('seeked', () => {
        if (isStopping || !video.getAttribute('src')) return;
        if (pendingSeekTarget !== null) {
          const currentTime = Number.isFinite(video.currentTime) ? video.currentTime : 0;
          if (!video.seeking && Math.abs(currentTime - pendingSeekTarget) < 0.75) {
            clearPendingSeek();
            postProgress(true);
          }
          return;
        }
        postProgress(true);
      });

      video.addEventListener('stalled', () => {
        if (isStopping || !video.getAttribute('src')) return;
        post({ type: 'debug', loadId: activeLoadId, message: 'stalled networkState=' + video.networkState + ' readyState=' + video.readyState });
      });

      video.addEventListener('error', () => {
        if (isStopping || !video.getAttribute('src')) return;
        stopProgressLoop();
        const err = video.error;
        post({
          type: 'error',
          loadId: activeLoadId,
          src: video.currentSrc || video.src || '',
          code: err ? err.code : 0,
          message: err ? (err.message || 'HTML5 video error code ' + err.code) : 'Unknown video playback error'
        });
      });

      window.daisyPlayer = {
        load(url, audioEnabled, loadId) {
          try {
            stopProgressLoop();
            clearPendingSeek();
            isPausedRequested = false;
            activeLoadId = loadId;
            isStopping = false;
            video.muted = !audioEnabled;
            video.volume = audioEnabled ? 1.0 : 0.0;
            video.src = url;
            video.load();
            const playPromise = video.play();
            if (playPromise && typeof playPromise.catch === 'function') {
              playPromise.catch((err) => {
                if (isStopping || activeLoadId !== loadId) return;
                if (err && err.name === 'AbortError') return;
                if (err && err.name === 'NotAllowedError') {
                  post({ type: 'debug', loadId: loadId, message: 'autoplay blocked (NotAllowedError)' });
                  return;
                }
                post({
                  type: 'error',
                  loadId: loadId,
                  src: url,
                  code: -1,
                  message: err ? (err.message || String(err)) : 'Playback failed'
                });
              });
            }
            return 'loading';
          } catch (err) {
            post({
              type: 'error',
              loadId: loadId,
              src: url,
              code: -4,
              message: err ? (err.message || String(err)) : 'Load exception'
            });
            return 'error';
          }
        },
        setMuted(muted) {
          video.muted = !!muted;
          video.volume = muted ? 0.0 : 1.0;
        },
        setPaused(paused) {
          if (isStopping || !video.getAttribute('src')) return;
          isPausedRequested = !!paused;
          if (isPausedRequested) {
            stopProgressLoop();
            try {
              video.pause();
            } catch (_) {
            }
            postProgress(true);
          } else {
            const playPromise = video.play();
            if (playPromise && typeof playPromise.catch === 'function') {
              playPromise.catch(() => {});
            }
            startProgressLoop();
          }
        },
        seekBy(deltaSeconds) {
          if (isStopping || !video.getAttribute('src')) return;
          const duration = video.duration;
          if (!Number.isFinite(duration) || duration <= 0) return;
          const baseTime = (pendingSeekTarget !== null)
            ? pendingSeekTarget
            : (Number.isFinite(video.currentTime) ? video.currentTime : 0);
          const maxTime = duration > 0.05 ? duration - 0.05 : duration;
          const target = Math.min(maxTime, Math.max(0, baseTime + deltaSeconds));
          pendingSeekTarget = target;
          if (pendingSeekClearTimer) {
            clearTimeout(pendingSeekClearTimer);
          }
          pendingSeekClearTimer = setTimeout(() => {
            pendingSeekTarget = null;
            pendingSeekClearTimer = 0;
          }, 1000);
          try {
            video.currentTime = target;
          } catch (_) {
          }
          postProgressWithTime(target, duration, true);
        },
        setCursorHidden(hidden) {
          if (hidden) {
            document.documentElement.classList.add('hide-cursor');
          } else {
            document.documentElement.classList.remove('hide-cursor');
          }
        },
        stop() {
          isStopping = true;
          activeLoadId++;
          isPausedRequested = false;
          clearPendingSeek();
          stopProgressLoop();
          try {
            video.pause();
            video.removeAttribute('src');
            video.load();
          } catch (_) {
          }
        }
      };

      document.addEventListener('keydown', (e) => {
        post({
          type: 'keydown',
          key: e.key,
          code: e.code,
          ctrlKey: e.ctrlKey,
          shiftKey: e.shiftKey,
          altKey: e.altKey,
          repeat: !!e.repeat
        });
        e.preventDefault();
      });

      document.addEventListener('mousedown', (e) => {
        post({
          type: 'mousedown',
          button: e.button
        });
        e.preventDefault();
      });

      document.addEventListener('contextmenu', (e) => {
        e.preventDefault();
      });

      document.addEventListener('wheel', (e) => {
        post({
          type: 'wheel',
          deltaY: e.deltaY
        });
        e.preventDefault();
      }, { passive: false });

      document.addEventListener('mousemove', (e) => {
        if (e.clientX === lastX && e.clientY === lastY) return;
        lastX = e.clientX;
        lastY = e.clientY;
        post({
          type: 'mousemove',
          x: e.clientX,
          y: e.clientY
        });
      });
    })();
  </script>
</body>
</html>
""";
    }

    /// <summary>
    /// Builds the hidden HTML host page used by <see cref="WebMThumbnailExtractor"/> to grab
    /// a JPEG frame from a WebM file via HTML5 video and canvas.
    /// Results are posted back via window.chrome.webview.postMessage because ExecuteScriptAsync
    /// does not await JavaScript Promises.
    /// </summary>
    public static string BuildThumbnailHtml()
    {
        return """
<!DOCTYPE html>
<html>
<head><meta charset="utf-8" /></head>
<body style="margin:0;background:#000;">
  <video id="v" muted playsinline preload="auto" crossorigin="anonymous"></video>
  <canvas id="c"></canvas>
  <script>
    (function () {
      function post(payload) {
        if (window.chrome && window.chrome.webview) {
          window.chrome.webview.postMessage(payload);
        }
      }

      window.captureWebMFrame = function (requestId, url, maxSize) {
        const video = document.getElementById('v');
        const canvas = document.getElementById('c');
        const ctx = canvas.getContext('2d');

        const waitForEvent = (target, eventName, errorEvent, timeoutMs) =>
          new Promise((resolve, reject) => {
            let done = false;
            const cleanup = () => {
              target.removeEventListener(eventName, onOk);
              if (errorEvent) target.removeEventListener(errorEvent, onErr);
              clearTimeout(timer);
            };
            const onOk = () => {
              if (done) return;
              done = true;
              cleanup();
              resolve();
            };
            const onErr = () => {
              if (done) return;
              done = true;
              cleanup();
              const err = target.error;
              reject(new Error(err ? (err.message || ('media error ' + err.code)) : 'media error'));
            };
            const timer = setTimeout(() => {
              if (done) return;
              done = true;
              cleanup();
              reject(new Error('timeout waiting for ' + eventName));
            }, timeoutMs);

            target.addEventListener(eventName, onOk, { once: true });
            if (errorEvent) target.addEventListener(errorEvent, onErr, { once: true });
          });

        (async () => {
          try {
            video.muted = true;
            video.src = url;
            const dataReady = waitForEvent(video, 'loadeddata', 'error', 4000);
            video.load();
            await dataReady;

            const duration = video.duration;
            if (Number.isFinite(duration) && duration > 0.25) {
              const targetTime = Math.min(1.0, Math.max(0.1, duration * 0.10));
              const seekReady = waitForEvent(video, 'seeked', 'error', 2000);
              video.currentTime = targetTime;
              try {
                await seekReady;
              } catch (_) {
                // Fall back to the initial decoded frame if seeking times out.
              }
            }

            // Allow Chromium decoder to commit the frame without relying on rAF in a hidden window.
            await new Promise((r) => setTimeout(r, 60));

            const sw = video.videoWidth;
            const sh = video.videoHeight;
            if (!sw || !sh) {
              post({ type: 'captureResult', requestId, ok: false, error: 'Video dimensions are zero' });
              return;
            }

            const scale = Math.min(maxSize / sw, maxSize / sh);
            const w = Math.max(1, Math.round(sw * scale));
            const h = Math.max(1, Math.round(sh * scale));

            canvas.width = w;
            canvas.height = h;
            ctx.drawImage(video, 0, 0, w, h);

            const dataUrl = canvas.toDataURL('image/jpeg', 0.85);
            post({ type: 'captureResult', requestId, ok: true, dataUrl });
          } catch (err) {
            post({
              type: 'captureResult',
              requestId,
              ok: false,
              error: err && err.message ? err.message : String(err)
            });
          } finally {
            try {
              video.pause();
              video.removeAttribute('src');
              video.load();
            } catch (_) {
            }
          }
        })();

        return 'started';
      };
    })();
  </script>
</body>
</html>
""";
    }

    /// <summary>
    /// Read-only stream exposing a bounded byte slice of a local file for HTTP 206 responses.
    /// </summary>
    private sealed class SubRangeReadStream : Stream
    {
        private readonly FileStream _inner;
        private readonly long _start;
        private readonly long _length;
        private long _position;

        public SubRangeReadStream(string filePath, long start, long length)
        {
            _inner = new FileStream(
                filePath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete);
            _start = start;
            _length = length;
            _position = 0;
            _inner.Seek(start, SeekOrigin.Begin);
        }

        public override bool CanRead => true;
        public override bool CanSeek => true;
        public override bool CanWrite => false;
        public override long Length => _length;

        public override long Position
        {
            get => _position;
            set => Seek(value, SeekOrigin.Begin);
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            var remaining = _length - _position;
            if (remaining <= 0)
                return 0;

            var toRead = (int)Math.Min(count, remaining);
            var read = _inner.Read(buffer, offset, toRead);
            _position += read;
            return read;
        }

        public override long Seek(long offset, SeekOrigin origin)
        {
            var target = origin switch
            {
                SeekOrigin.Begin => offset,
                SeekOrigin.Current => _position + offset,
                SeekOrigin.End => _length + offset,
                _ => throw new ArgumentOutOfRangeException(nameof(origin))
            };

            if (target < 0)
                throw new IOException("Cannot seek before the beginning of the stream.");

            _position = Math.Min(target, _length);
            _inner.Seek(_start + _position, SeekOrigin.Begin);
            return _position;
        }

        public override void Flush()
        {
        }

        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _inner.Dispose();
            }

            base.Dispose(disposing);
        }
    }
}
