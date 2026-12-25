using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace RemoteDesk;

/// <summary>
/// Loads and renders a custom privacy curtain background (static PNG/JPEG/BMP/WebP or animated GIF)
/// with zero open file locks and full GIF frame disposal/bounds/delay compositing onto a single
/// reusable WriteableBitmap that can be shared across all per-monitor curtain windows.
/// </summary>
[System.Runtime.Versioning.SupportedOSPlatform("windows")]
internal sealed class PrivacyCurtainMedia : IDisposable
{
    private readonly record struct GifFrameInfo(
        int Left,
        int Top,
        int Width,
        int Height,
        int DelayMs,
        byte Disposal);

    private readonly Dispatcher _dispatcher;
    private MemoryStream? _gifStream;
    private GifBitmapDecoder? _gifDecoder;
    private GifFrameInfo[]? _gifFrames;
    private WriteableBitmap? _canvasBitmap;
    private byte[]? _canvasPixels;
    private byte[]? _previousPixels;
    private byte[]? _frameScratch;
    private int _canvasWidth;
    private int _canvasHeight;
    private int _canvasStride;
    private int _currentFrameIndex = -1;
    private DispatcherTimer? _timer;
    private bool _disposed;

    private PrivacyCurtainMedia(Dispatcher dispatcher, ImageSource source, Stretch stretch, string? sha256, string fitMode)
    {
        _dispatcher = dispatcher;
        Source = source;
        Stretch = stretch;
        Sha256 = sha256;
        FitMode = fitMode;
    }

    public ImageSource Source { get; }
    public Stretch Stretch { get; }
    public string? Sha256 { get; }
    public string FitMode { get; }
    public bool IsAnimated => _timer is not null;

    public static PrivacyCurtainMedia? TryLoad(Dispatcher dispatcher, PrivacyBackgroundStoredItem item)
    {
        if (item is null || string.IsNullOrWhiteSpace(item.FilePath) || !File.Exists(item.FilePath))
            return null;

        try
        {
            var bytes = File.ReadAllBytes(item.FilePath);
            if (bytes.Length == 0 || bytes.Length > PrivacyBackgroundConstants.MaxFileSizeBytes)
                return null;

            var fitMode = PrivacyBackgroundStore.NormalizeFitMode(item.Metadata.FitMode);
            var stretch = fitMode == PrivacyBackgroundConstants.FitModeContain
                ? Stretch.Uniform
                : Stretch.UniformToFill;

            if (string.Equals(item.Metadata.MimeType, "image/gif", StringComparison.OrdinalIgnoreCase) ||
                (PrivacyBackgroundStore.TryDetectFormat(bytes, out var detected) && detected.MimeType == "image/gif"))
            {
                return TryCreateGifMedia(dispatcher, bytes, stretch, item.Metadata.Sha256, fitMode);
            }

            return TryCreateStaticMedia(dispatcher, bytes, stretch, item.Metadata.Sha256, fitMode);
        }
        catch
        {
            return null;
        }
    }

    public void Start()
    {
        if (_disposed || _timer is null)
            return;

        if (!_timer.IsEnabled)
            _timer.Start();
    }

    public void Stop()
    {
        if (_timer is not null && _timer.IsEnabled)
            _timer.Stop();
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;

        if (_timer is not null)
        {
            _timer.Stop();
            _timer.Tick -= OnGifTimerTick;
            _timer = null;
        }

        _gifDecoder = null;
        _gifFrames = null;
        _canvasBitmap = null;
        _canvasPixels = null;
        _previousPixels = null;
        _frameScratch = null;

        try { _gifStream?.Dispose(); } catch { }
        _gifStream = null;
    }

    private static PrivacyCurtainMedia? TryCreateStaticMedia(
        Dispatcher dispatcher,
        byte[] bytes,
        Stretch stretch,
        string? sha256,
        string fitMode)
    {
        try
        {
            using var ms = new MemoryStream(bytes, writable: false);
            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
            bitmap.StreamSource = ms;
            bitmap.EndInit();
            bitmap.Freeze();
            return new PrivacyCurtainMedia(dispatcher, bitmap, stretch, sha256, fitMode);
        }
        catch
        {
            // Fallback to generic WIC BitmapDecoder (helpful for some WebP/BMP variants).
            try
            {
                using var ms = new MemoryStream(bytes, writable: false);
                var decoder = BitmapDecoder.Create(ms, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
                if (decoder.Frames.Count == 0)
                    return null;
                var frame = decoder.Frames[0];
                if (frame.CanFreeze)
                    frame.Freeze();
                return new PrivacyCurtainMedia(dispatcher, frame, stretch, sha256, fitMode);
            }
            catch
            {
                return null;
            }
        }
    }

    private static PrivacyCurtainMedia? TryCreateGifMedia(
        Dispatcher dispatcher,
        byte[] bytes,
        Stretch stretch,
        string? sha256,
        string fitMode)
    {
        MemoryStream? ms = null;
        try
        {
            ms = new MemoryStream(bytes, writable: false);
            var decoder = new GifBitmapDecoder(ms, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
            if (decoder.Frames.Count == 0)
            {
                ms.Dispose();
                return null;
            }

            if (decoder.Frames.Count == 1)
            {
                var single = decoder.Frames[0];
                if (single.CanFreeze)
                    single.Freeze();
                ms.Dispose();
                return new PrivacyCurtainMedia(dispatcher, single, stretch, sha256, fitMode);
            }

            var frames = new GifFrameInfo[decoder.Frames.Count];
            var canvasWidth = TryReadMetadataInt(decoder.Metadata as BitmapMetadata, "/logscrdesc/Width");
            var canvasHeight = TryReadMetadataInt(decoder.Metadata as BitmapMetadata, "/logscrdesc/Height");
            var needsRestorePrevious = false;

            for (var i = 0; i < decoder.Frames.Count; i++)
            {
                var frame = decoder.Frames[i];
                var meta = frame.Metadata as BitmapMetadata;
                var left = Math.Max(0, TryReadMetadataInt(meta, "/imgdesc/Left"));
                var top = Math.Max(0, TryReadMetadataInt(meta, "/imgdesc/Top"));
                var delayCs = TryReadMetadataInt(meta, "/grctlext/Delay");
                var delayMs = delayCs <= 1 ? 100 : Math.Clamp(delayCs * 10, 20, 10_000);
                var disposal = (byte)Math.Clamp(TryReadMetadataInt(meta, "/grctlext/Disposal"), 0, 3);
                if (disposal == 3)
                    needsRestorePrevious = true;

                frames[i] = new GifFrameInfo(left, top, frame.PixelWidth, frame.PixelHeight, delayMs, disposal);
                canvasWidth = Math.Max(canvasWidth, left + frame.PixelWidth);
                canvasHeight = Math.Max(canvasHeight, top + frame.PixelHeight);
            }

            if (canvasWidth <= 0 || canvasHeight <= 0)
            {
                ms.Dispose();
                return null;
            }

            var canvasBitmap = new WriteableBitmap(canvasWidth, canvasHeight, 96, 96, PixelFormats.Bgra32, null);
            var media = new PrivacyCurtainMedia(dispatcher, canvasBitmap, stretch, sha256, fitMode)
            {
                _gifStream = ms,
                _gifDecoder = decoder,
                _gifFrames = frames,
                _canvasBitmap = canvasBitmap,
                _canvasWidth = canvasWidth,
                _canvasHeight = canvasHeight,
                _canvasStride = canvasWidth * 4,
                _canvasPixels = new byte[canvasWidth * 4 * canvasHeight],
                _previousPixels = needsRestorePrevious ? new byte[canvasWidth * 4 * canvasHeight] : null,
            };

            media.RenderNextGifFrame();

            var timer = new DispatcherTimer(DispatcherPriority.Render, dispatcher)
            {
                Interval = TimeSpan.FromMilliseconds(frames[0].DelayMs),
            };
            timer.Tick += media.OnGifTimerTick;
            media._timer = timer;
            return media;
        }
        catch
        {
            ms?.Dispose();
            return null;
        }
    }

    private void OnGifTimerTick(object? sender, EventArgs e)
    {
        if (_disposed || _timer is null || _gifFrames is null || _gifFrames.Length == 0)
            return;

        RenderNextGifFrame();
        if (_currentFrameIndex >= 0 && _currentFrameIndex < _gifFrames.Length)
            _timer.Interval = TimeSpan.FromMilliseconds(_gifFrames[_currentFrameIndex].DelayMs);
    }

    private void RenderNextGifFrame()
    {
        if (_disposed || _gifDecoder is null || _gifFrames is null || _canvasBitmap is null || _canvasPixels is null)
            return;

        var frameCount = _gifFrames.Length;
        var prevIndex = _currentFrameIndex;
        var nextIndex = (prevIndex + 1) % frameCount;

        if (nextIndex == 0)
        {
            Array.Clear(_canvasPixels);
        }
        else if (prevIndex >= 0 && prevIndex < frameCount)
        {
            var prev = _gifFrames[prevIndex];
            if (prev.Disposal == 2)
            {
                ClearCanvasRect(prev.Left, prev.Top, prev.Width, prev.Height);
            }
            else if (prev.Disposal == 3 && _previousPixels is not null)
            {
                Buffer.BlockCopy(_previousPixels, 0, _canvasPixels, 0, _canvasPixels.Length);
            }
        }

        var curr = _gifFrames[nextIndex];
        if (curr.Disposal == 3 && _previousPixels is not null)
            Buffer.BlockCopy(_canvasPixels, 0, _previousPixels, 0, _canvasPixels.Length);

        var rawFrame = _gifDecoder.Frames[nextIndex];
        BitmapSource bgraFrame = rawFrame.Format == PixelFormats.Bgra32
            ? rawFrame
            : new FormatConvertedBitmap(rawFrame, PixelFormats.Bgra32, null, 0);

        var frameStride = curr.Width * 4;
        var requiredBytes = frameStride * curr.Height;
        if (_frameScratch is null || _frameScratch.Length < requiredBytes)
            _frameScratch = new byte[requiredBytes];

        bgraFrame.CopyPixels(_frameScratch, frameStride, 0);
        CompositeBgra32(_frameScratch, curr.Left, curr.Top, curr.Width, curr.Height, frameStride);

        _canvasBitmap.WritePixels(
            new Int32Rect(0, 0, _canvasWidth, _canvasHeight),
            _canvasPixels,
            _canvasStride,
            0);

        _currentFrameIndex = nextIndex;
    }

    private void ClearCanvasRect(int left, int top, int width, int height)
    {
        if (_canvasPixels is null)
            return;

        var x0 = Math.Clamp(left, 0, _canvasWidth);
        var y0 = Math.Clamp(top, 0, _canvasHeight);
        var x1 = Math.Clamp(left + width, 0, _canvasWidth);
        var y1 = Math.Clamp(top + height, 0, _canvasHeight);
        var byteWidth = (x1 - x0) * 4;
        if (byteWidth <= 0 || y1 <= y0)
            return;

        for (var y = y0; y < y1; y++)
        {
            Array.Clear(_canvasPixels, y * _canvasStride + x0 * 4, byteWidth);
        }
    }

    private void CompositeBgra32(byte[] src, int left, int top, int width, int height, int srcStride)
    {
        if (_canvasPixels is null)
            return;

        var maxRows = Math.Min(height, _canvasHeight - top);
        var maxCols = Math.Min(width, _canvasWidth - left);
        if (maxRows <= 0 || maxCols <= 0)
            return;

        var startRow = top < 0 ? -top : 0;
        var startCol = left < 0 ? -left : 0;

        for (var row = startRow; row < maxRows; row++)
        {
            var dstRowOffset = (top + row) * _canvasStride + (left + startCol) * 4;
            var srcRowOffset = row * srcStride + startCol * 4;
            for (var col = startCol; col < maxCols; col++)
            {
                var a = src[srcRowOffset + 3];
                if (a == 255)
                {
                    _canvasPixels[dstRowOffset] = src[srcRowOffset];
                    _canvasPixels[dstRowOffset + 1] = src[srcRowOffset + 1];
                    _canvasPixels[dstRowOffset + 2] = src[srcRowOffset + 2];
                    _canvasPixels[dstRowOffset + 3] = 255;
                }
                else if (a > 0)
                {
                    var invA = 255 - a;
                    _canvasPixels[dstRowOffset] = (byte)((src[srcRowOffset] * a + _canvasPixels[dstRowOffset] * invA) / 255);
                    _canvasPixels[dstRowOffset + 1] = (byte)((src[srcRowOffset + 1] * a + _canvasPixels[dstRowOffset + 1] * invA) / 255);
                    _canvasPixels[dstRowOffset + 2] = (byte)((src[srcRowOffset + 2] * a + _canvasPixels[dstRowOffset + 2] * invA) / 255);
                    _canvasPixels[dstRowOffset + 3] = (byte)Math.Min(255, a + (_canvasPixels[dstRowOffset + 3] * invA) / 255);
                }

                dstRowOffset += 4;
                srcRowOffset += 4;
            }
        }
    }

    private static int TryReadMetadataInt(BitmapMetadata? metadata, string query)
    {
        if (metadata is null)
            return 0;

        try
        {
            if (metadata.ContainsQuery(query))
            {
                var value = metadata.GetQuery(query);
                return value switch
                {
                    byte b => b,
                    ushort us => us,
                    short s => s,
                    int i => i,
                    uint ui => (int)ui,
                    _ => Convert.ToInt32(value),
                };
            }
        }
        catch
        {
        }

        return 0;
    }
}
