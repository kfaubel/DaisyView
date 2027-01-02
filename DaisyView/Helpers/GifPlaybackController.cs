using System;
using System.Collections.Generic;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace DaisyView.Helpers;

/// <summary>
/// Full-compositing GIF playback controller supporting accurate GIF89a disposal semantics,
/// pause/resume, time-accurate progress reporting, and fast forward/backward seeking.
/// </summary>
public sealed class GifPlaybackController : IDisposable
{
    private const int DefaultSnapshotInterval = 25;
    private const long MaxSnapshotMemoryBytes = 32L * 1024 * 1024;
    private static readonly TimeSpan DefaultShortFrameDelay = TimeSpan.FromMilliseconds(100);

    private readonly Stream _stream;
    private readonly bool _ownsStream;
    private readonly GifBitmapDecoder _decoder;
    private readonly FrameMetadata[] _frames;
    private readonly byte[] _canvasBuffer;
    private byte[]? _restorePreviousBuffer;
    private byte[] _framePixelBuffer = Array.Empty<byte>();
    private readonly Dictionary<int, byte[]> _preFrameSnapshots = new();
    private long _snapshotMemoryBytes;
    private readonly int _canvasStride;
    private bool _disposed;

    private TimeSpan _logicalPosition;

    private readonly record struct FrameMetadata(
        int Left,
        int Top,
        int Width,
        int Height,
        TimeSpan Delay,
        byte DisposalMethod,
        TimeSpan StartTime,
        TimeSpan EndTime);

    private GifPlaybackController(Stream stream, bool ownsStream)
    {
        _stream = stream;
        _ownsStream = ownsStream;
        _decoder = new GifBitmapDecoder(
            stream,
            BitmapCreateOptions.PreservePixelFormat,
            BitmapCacheOption.OnDemand);

        if (_decoder.Frames.Count == 0)
            throw new InvalidOperationException("GIF contains no frames.");

        var (logicalWidth, logicalHeight) = ReadLogicalScreenSize(_decoder);
        var frameCount = _decoder.Frames.Count;
        _frames = new FrameMetadata[frameCount];

        var cumulative = TimeSpan.Zero;
        var maxRight = logicalWidth;
        var maxBottom = logicalHeight;

        for (int i = 0; i < frameCount; i++)
        {
            var frame = _decoder.Frames[i];
            var meta = frame.Metadata as BitmapMetadata;
            var left = TryGetMetadataInt(meta, "/imgdesc/Left", 0);
            var top = TryGetMetadataInt(meta, "/imgdesc/Top", 0);
            var width = frame.PixelWidth;
            var height = frame.PixelHeight;
            var delayCentiseconds = TryGetMetadataInt(meta, "/grctlext/Delay", 10);
            var disposal = (byte)Math.Clamp(TryGetMetadataInt(meta, "/grctlext/Disposal", 0), 0, 3);

            var delay = NormalizeDelay(delayCentiseconds);
            var start = cumulative;
            cumulative += delay;

            _frames[i] = new FrameMetadata(left, top, width, height, delay, disposal, start, cumulative);

            if (left + width > maxRight)
                maxRight = left + width;
            if (top + height > maxBottom)
                maxBottom = top + height;
        }

        Width = Math.Max(1, maxRight);
        Height = Math.Max(1, maxBottom);
        TotalDuration = cumulative;
        _canvasStride = Width * 4;
        _canvasBuffer = new byte[_canvasStride * Height];

        Bitmap = new WriteableBitmap(Width, Height, 96, 96, PixelFormats.Bgra32, null);

        CurrentFrameIndex = -1;
        RenderFrameRange(startFrame: 0, targetFrame: 0, resetCanvas: true);
        _logicalPosition = TimeSpan.Zero;
        FlushCanvasToBitmap();
    }

    public static GifPlaybackController LoadFromFile(string filePath)
    {
        using var fileStream = new FileStream(
            filePath,
            FileMode.Open,
            FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete);
        var memoryStream = new MemoryStream((int)Math.Min(fileStream.Length, int.MaxValue));
        fileStream.CopyTo(memoryStream);
        memoryStream.Position = 0;
        try
        {
            return new GifPlaybackController(memoryStream, ownsStream: true);
        }
        catch
        {
            memoryStream.Dispose();
            throw;
        }
    }

    public static GifPlaybackController LoadFromStream(Stream stream, bool ownsStream = false)
    {
        if (stream.CanSeek)
        {
            stream.Position = 0;
        }
        return new GifPlaybackController(stream, ownsStream);
    }

    public WriteableBitmap Bitmap { get; }
    public int Width { get; }
    public int Height { get; }
    public int FrameCount => _frames.Length;
    public bool IsAnimated => _frames.Length > 1;
    public int CurrentFrameIndex { get; private set; }
    public TimeSpan TotalDuration { get; }

    /// <summary>
    /// Current playback timestamp within [0, TotalDuration].
    /// </summary>
    public TimeSpan CurrentPosition => _logicalPosition;

    /// <summary>
    /// Duration of the currently displayed frame.
    /// </summary>
    public TimeSpan CurrentFrameDelay =>
        CurrentFrameIndex >= 0 && CurrentFrameIndex < _frames.Length
            ? _frames[CurrentFrameIndex].Delay
            : DefaultShortFrameDelay;

    /// <summary>
    /// Normalized [0.0, 1.0] progress ratio suitable for the playback progress line.
    /// Uses frame end time so the final frame reaches 100% before looping.
    /// </summary>
    public double ProgressRatio
    {
        get
        {
            if (!IsAnimated || TotalDuration <= TimeSpan.Zero || CurrentFrameIndex < 0)
                return 0.0;

            return PlaybackProgressCalculator.TryCalculateRatio(
                _frames[CurrentFrameIndex].EndTime,
                TotalDuration,
                out var ratio)
                ? ratio
                : 0.0;
        }
    }

    /// <summary>
    /// Advances playback by one frame (wrapping at the end) and returns the new frame's delay.
    /// </summary>
    public TimeSpan AdvanceFrame()
    {
        ThrowIfDisposed();

        if (!IsAnimated)
            return CurrentFrameDelay;

        var nextIndex = (CurrentFrameIndex + 1) % _frames.Length;
        if (nextIndex == 0)
        {
            RenderFrameRange(startFrame: 0, targetFrame: 0, resetCanvas: true);
        }
        else
        {
            RenderFrameRange(startFrame: nextIndex, targetFrame: nextIndex, resetCanvas: false);
        }

        _logicalPosition = _frames[CurrentFrameIndex].StartTime;
        FlushCanvasToBitmap();
        return _frames[CurrentFrameIndex].Delay;
    }

    /// <summary>
    /// Seeks relative to the current logical position by <paramref name="delta"/> (clamped to [0, end]).
    /// Multiple rapid calls accumulate cleanly without drift.
    /// </summary>
    public TimeSpan SeekBy(TimeSpan delta)
    {
        ThrowIfDisposed();

        if (!IsAnimated || TotalDuration <= TimeSpan.Zero)
            return CurrentFrameDelay;

        var maxTarget = TotalDuration > TimeSpan.FromMilliseconds(1)
            ? TotalDuration - TimeSpan.FromMilliseconds(1)
            : TotalDuration;

        var rawTarget = _logicalPosition + delta;
        TimeSpan clamped;
        if (rawTarget <= TimeSpan.Zero)
        {
            clamped = TimeSpan.Zero;
        }
        else if (rawTarget >= maxTarget)
        {
            clamped = maxTarget;
        }
        else
        {
            clamped = rawTarget;
        }

        return SeekTo(clamped);
    }

    /// <summary>
    /// Seeks directly to the frame covering <paramref name="targetPosition"/>.
    /// </summary>
    public TimeSpan SeekTo(TimeSpan targetPosition)
    {
        ThrowIfDisposed();

        if (!IsAnimated || TotalDuration <= TimeSpan.Zero)
            return CurrentFrameDelay;

        var clamped = targetPosition < TimeSpan.Zero
            ? TimeSpan.Zero
            : (targetPosition >= TotalDuration ? TotalDuration - TimeSpan.FromTicks(1) : targetPosition);

        var targetFrame = FindFrameIndexForTime(clamped);
        _logicalPosition = clamped;

        if (targetFrame == CurrentFrameIndex)
            return _frames[CurrentFrameIndex].Delay;

        // Check if we can resume from a closer pre-frame snapshot or directly from CurrentFrameIndex
        var bestSnapshotFrame = FindBestPreFrameSnapshot(targetFrame);

        if (targetFrame > CurrentFrameIndex && CurrentFrameIndex >= 0 && bestSnapshotFrame <= CurrentFrameIndex)
        {
            // Fast forward directly from current canvas state
            RenderFrameRange(startFrame: CurrentFrameIndex + 1, targetFrame: targetFrame, resetCanvas: false);
        }
        else if (bestSnapshotFrame > 0 && _preFrameSnapshots.TryGetValue(bestSnapshotFrame, out var snapshot))
        {
            Buffer.BlockCopy(snapshot, 0, _canvasBuffer, 0, _canvasBuffer.Length);
            CurrentFrameIndex = bestSnapshotFrame - 1;
            RenderFrameRange(startFrame: bestSnapshotFrame, targetFrame: targetFrame, resetCanvas: false, skipPreviousDisposalOnFirst: true);
        }
        else
        {
            RenderFrameRange(startFrame: 0, targetFrame: targetFrame, resetCanvas: true);
        }

        FlushCanvasToBitmap();
        return _frames[CurrentFrameIndex].Delay;
    }

    internal int FindFrameIndexForTime(TimeSpan time)
    {
        if (time <= TimeSpan.Zero)
            return 0;

        int lo = 0;
        int hi = _frames.Length - 1;
        while (lo < hi)
        {
            int mid = lo + ((hi - lo) / 2);
            if (_frames[mid].EndTime <= time)
            {
                lo = mid + 1;
            }
            else
            {
                hi = mid;
            }
        }

        return lo;
    }

    internal static TimeSpan NormalizeDelay(int delayCentiseconds)
    {
        // Standard browser / XamlAnimatedGif convention: 0 or 10ms delays become 100ms
        return delayCentiseconds <= 1
            ? DefaultShortFrameDelay
            : TimeSpan.FromMilliseconds(delayCentiseconds * 10);
    }

    private int FindBestPreFrameSnapshot(int targetFrame)
    {
        int best = -1;
        foreach (var frameIndex in _preFrameSnapshots.Keys)
        {
            if (frameIndex <= targetFrame && frameIndex > best)
            {
                best = frameIndex;
            }
        }

        return best;
    }

    private void RenderFrameRange(
        int startFrame,
        int targetFrame,
        bool resetCanvas,
        bool skipPreviousDisposalOnFirst = false)
    {
        if (resetCanvas)
        {
            Array.Clear(_canvasBuffer, 0, _canvasBuffer.Length);
            CurrentFrameIndex = -1;
        }

        for (int i = startFrame; i <= targetFrame; i++)
        {
            bool applyPrevDisposal = i > 0 && !(i == startFrame && (resetCanvas || skipPreviousDisposalOnFirst));
            if (applyPrevDisposal)
            {
                ApplyDisposal(_frames[i - 1]);
            }

            // Save clean pre-frame snapshot periodically (after previous disposal has been applied)
            if (i > 0 && i % DefaultSnapshotInterval == 0 && !_preFrameSnapshots.ContainsKey(i))
            {
                TrySavePreFrameSnapshot(i);
            }

            var frameInfo = _frames[i];
            if (frameInfo.DisposalMethod == 3)
            {
                _restorePreviousBuffer ??= new byte[_canvasBuffer.Length];
                Buffer.BlockCopy(_canvasBuffer, 0, _restorePreviousBuffer, 0, _canvasBuffer.Length);
            }

            CompositeFrame(i, frameInfo);
            CurrentFrameIndex = i;
        }
    }

    private void TrySavePreFrameSnapshot(int frameIndex)
    {
        if (_snapshotMemoryBytes + _canvasBuffer.Length > MaxSnapshotMemoryBytes)
            return;

        var copy = new byte[_canvasBuffer.Length];
        Buffer.BlockCopy(_canvasBuffer, 0, copy, 0, _canvasBuffer.Length);
        _preFrameSnapshots[frameIndex] = copy;
        _snapshotMemoryBytes += copy.Length;
    }

    private void ApplyDisposal(FrameMetadata previousFrame)
    {
        switch (previousFrame.DisposalMethod)
        {
            case 2: // Restore to background (transparent)
                ClearRect(previousFrame.Left, previousFrame.Top, previousFrame.Width, previousFrame.Height);
                break;
            case 3: // Restore to previous canvas state
                if (_restorePreviousBuffer != null)
                {
                    Buffer.BlockCopy(_restorePreviousBuffer, 0, _canvasBuffer, 0, _canvasBuffer.Length);
                }
                break;
        }
    }

    private void ClearRect(int left, int top, int width, int height)
    {
        int xStart = Math.Max(0, left);
        int yStart = Math.Max(0, top);
        int xEnd = Math.Min(Width, left + width);
        int yEnd = Math.Min(Height, top + height);

        if (xStart >= xEnd || yStart >= yEnd)
            return;

        int clearBytesPerRow = (xEnd - xStart) * 4;
        for (int y = yStart; y < yEnd; y++)
        {
            int rowOffset = (y * _canvasStride) + (xStart * 4);
            Array.Clear(_canvasBuffer, rowOffset, clearBytesPerRow);
        }
    }

    private void CompositeFrame(int frameIndex, FrameMetadata frameInfo)
    {
        var rawFrame = _decoder.Frames[frameIndex];
        BitmapSource bgraFrame = rawFrame.Format == PixelFormats.Bgra32
            ? rawFrame
            : new FormatConvertedBitmap(rawFrame, PixelFormats.Bgra32, null, 0);

        int fw = bgraFrame.PixelWidth;
        int fh = bgraFrame.PixelHeight;
        if (fw <= 0 || fh <= 0)
            return;

        int frameStride = fw * 4;
        int requiredBytes = frameStride * fh;
        if (_framePixelBuffer.Length < requiredBytes)
        {
            _framePixelBuffer = new byte[requiredBytes];
        }

        bgraFrame.CopyPixels(_framePixelBuffer, frameStride, 0);

        int startX = Math.Max(0, -frameInfo.Left);
        int startY = Math.Max(0, -frameInfo.Top);
        int endX = Math.Min(fw, Width - frameInfo.Left);
        int endY = Math.Min(fh, Height - frameInfo.Top);

        for (int y = startY; y < endY; y++)
        {
            int srcRow = y * frameStride;
            int dstRow = (frameInfo.Top + y) * _canvasStride;

            for (int x = startX; x < endX; x++)
            {
                int srcIdx = srcRow + (x * 4);
                byte alpha = _framePixelBuffer[srcIdx + 3];
                if (alpha == 0)
                    continue;

                int dstIdx = dstRow + ((frameInfo.Left + x) * 4);
                _canvasBuffer[dstIdx] = _framePixelBuffer[srcIdx];
                _canvasBuffer[dstIdx + 1] = _framePixelBuffer[srcIdx + 1];
                _canvasBuffer[dstIdx + 2] = _framePixelBuffer[srcIdx + 2];
                _canvasBuffer[dstIdx + 3] = alpha;
            }
        }
    }

    private void FlushCanvasToBitmap()
    {
        Bitmap.WritePixels(new Int32Rect(0, 0, Width, Height), _canvasBuffer, _canvasStride, 0);
    }

    private static (int Width, int Height) ReadLogicalScreenSize(GifBitmapDecoder decoder)
    {
        int width = 0;
        int height = 0;

        if (decoder.Metadata is BitmapMetadata rootMeta)
        {
            width = TryGetMetadataInt(rootMeta, "/logscrdesc/Width", 0);
            height = TryGetMetadataInt(rootMeta, "/logscrdesc/Height", 0);
        }

        if (width <= 0 || height <= 0)
        {
            var firstFrame = decoder.Frames[0];
            if (width <= 0) width = firstFrame.PixelWidth;
            if (height <= 0) height = firstFrame.PixelHeight;
        }

        return (width, height);
    }

    private static int TryGetMetadataInt(BitmapMetadata? metadata, string query, int defaultValue)
    {
        if (metadata == null)
            return defaultValue;

        try
        {
            if (metadata.ContainsQuery(query))
            {
                var value = metadata.GetQuery(query);
                if (value != null)
                {
                    return Convert.ToInt32(value);
                }
            }
        }
        catch
        {
            // Fall back to default value if metadata query is unavailable or malformed.
        }

        return defaultValue;
    }

    private void ThrowIfDisposed()
    {
        if (_disposed)
            throw new ObjectDisposedException(nameof(GifPlaybackController));
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        _preFrameSnapshots.Clear();
        if (_ownsStream)
        {
            _stream.Dispose();
        }
    }
}
