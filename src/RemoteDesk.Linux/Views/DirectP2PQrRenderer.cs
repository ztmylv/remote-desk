using System.Diagnostics;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Platform.Storage;

namespace RemoteDesk.Linux.Views;

internal static class DirectP2PQrRenderer
{
    private static readonly string[] ImageMimeFormats =
    [
        "image/png",
        "image/x-png",
        "PNG",
        "image/jpeg",
        "image/jpg",
        "image/bmp",
        "image/webp",
        "Bitmap",
    ];

    public static WriteableBitmap RenderQrToBitmap(
        string content,
        int targetPixelSize = 320,
        int quietZone = DirectP2PQrHelper.DefaultQuietZone)
    {
        var buffer = DirectP2PQrHelper.RenderQrBgra32(content, targetPixelSize, quietZone);
        var bitmap = new WriteableBitmap(
            new PixelSize(buffer.Width, buffer.Height),
            new Vector(96, 96),
            PixelFormat.Bgra8888,
            AlphaFormat.Premul);

        using var fb = bitmap.Lock();
        if (fb.RowBytes == buffer.Stride)
        {
            Marshal.Copy(buffer.Pixels, 0, fb.Address, buffer.Pixels.Length);
        }
        else
        {
            var copyRowBytes = Math.Min(fb.RowBytes, buffer.Stride);
            for (var y = 0; y < buffer.Height; y++)
            {
                var srcOffset = y * buffer.Stride;
                var dstPtr = IntPtr.Add(fb.Address, y * fb.RowBytes);
                Marshal.Copy(buffer.Pixels, srcOffset, dstPtr, copyRowBytes);
            }
        }

        return bitmap;
    }

    public static bool TryDecodeQrFromImageFile(string filePath, out string? qrText, out string? error)
    {
        qrText = null;
        error = null;

        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
        {
            error = "所选图片文件不存在。";
            return false;
        }

        try
        {
            using var stream = File.OpenRead(filePath);
            return TryDecodeQrFromImageStream(stream, out qrText, out error);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            error = $"无法读取图片文件：{ex.Message}";
            return false;
        }
    }

    public static bool TryDecodeQrFromImageStream(Stream stream, out string? qrText, out string? error)
    {
        qrText = null;
        error = null;

        try
        {
            using var bitmap = WriteableBitmap.Decode(stream);
            return TryDecodeQrFromWriteableBitmap(bitmap, out qrText, out error);
        }
        catch (Exception ex)
        {
            error = $"无法解析图片内容：{ex.Message}";
            return false;
        }
    }

    public static bool TryDecodeQrFromWriteableBitmap(WriteableBitmap bitmap, out string? qrText, out string? error)
    {
        qrText = null;
        error = null;

        try
        {
            using var fb = bitmap.Lock();
            var width = fb.Size.Width;
            var height = fb.Size.Height;
            var stride = fb.RowBytes;
            if (width <= 0 || height <= 0 || stride <= 0)
            {
                error = "图片尺寸无效。";
                return false;
            }

            var bytes = new byte[checked(stride * height)];
            Marshal.Copy(fb.Address, bytes, 0, bytes.Length);

            var decoded = fb.Format == PixelFormat.Rgba8888
                ? DirectP2PQrHelper.DecodeQrFromRgba32(bytes, width, height, stride)
                : DirectP2PQrHelper.DecodeQrFromBgra32(bytes, width, height, stride);

            if (string.IsNullOrWhiteSpace(decoded))
            {
                error = "未在图片中识别到有效的二维码，请确认二维码清晰完整。";
                return false;
            }

            qrText = decoded.Trim();
            return true;
        }
        catch (Exception ex)
        {
            error = $"识别二维码失败：{ex.Message}";
            return false;
        }
    }

    public static async Task<(bool Ok, string? Content, string? Error)> TryDecodeQrFromClipboardAsync(TopLevel topLevel)
    {
        try
        {
            var clipboard = topLevel.Clipboard;
            if (clipboard is not null)
            {
                string[] formats;
                try
                {
                    formats = await clipboard.GetFormatsAsync();
                }
                catch
                {
                    formats = [];
                }

                foreach (var preferred in ImageMimeFormats)
                {
                    var matchedFormat = formats.FirstOrDefault(f =>
                        string.Equals(f, preferred, StringComparison.OrdinalIgnoreCase));
                    if (matchedFormat is null)
                        continue;

                    object? data = null;
                    try
                    {
                        data = await clipboard.GetDataAsync(matchedFormat);
                    }
                    catch
                    {
                    }

                    if (TryExtractImageStream(data, out var imageStream) && imageStream is not null)
                    {
                        using (imageStream)
                        {
                            if (TryDecodeQrFromImageStream(imageStream, out var decoded, out var err))
                                return (true, decoded, null);
                            return (false, null, err ?? "剪贴板图片中未识别到二维码。");
                        }
                    }
                }

                if (formats.Any(f => string.Equals(f, DataFormats.Files, StringComparison.OrdinalIgnoreCase)))
                {
                    try
                    {
                        var filesObj = await clipboard.GetDataAsync(DataFormats.Files);
                        if (filesObj is IEnumerable<IStorageItem> storageItems)
                        {
                            var filePath = storageItems
                                .Select(i => i.TryGetLocalPath())
                                .FirstOrDefault(p => !string.IsNullOrWhiteSpace(p) && File.Exists(p));
                            if (!string.IsNullOrWhiteSpace(filePath))
                            {
                                if (TryDecodeQrFromImageFile(filePath, out var decoded, out var err))
                                    return (true, decoded, null);
                                return (false, null, err ?? "剪贴板图片文件中未识别到二维码。");
                            }
                        }
                    }
                    catch
                    {
                    }
                }
            }

            if (OperatingSystem.IsLinux())
            {
                var linuxPng = await TryReadLinuxClipboardPngAsync();
                if (linuxPng is { Length: > 0 })
                {
                    using var ms = new MemoryStream(linuxPng, writable: false);
                    if (TryDecodeQrFromImageStream(ms, out var decoded, out var err))
                        return (true, decoded, null);
                    return (false, null, err ?? "剪贴板图片中未识别到二维码。");
                }
            }

            if (clipboard is not null)
            {
                try
                {
                    var text = await clipboard.GetTextAsync();
                    if (!string.IsNullOrWhiteSpace(text) &&
                        text.Trim().StartsWith("remotedesk://", StringComparison.OrdinalIgnoreCase))
                    {
                        return (true, text.Trim(), null);
                    }
                }
                catch
                {
                }
            }

            return (false, null, "剪贴板中没有图片，请先截图或复制二维码图片。");
        }
        catch (Exception ex)
        {
            return (false, null, $"读取剪贴板图片失败：{ex.Message}");
        }
    }

    private static bool TryExtractImageStream(object? data, out Stream? stream)
    {
        stream = null;
        if (data is byte[] bytes && bytes.Length > 0)
        {
            stream = new MemoryStream(bytes, writable: false);
            return true;
        }

        if (data is Stream s && s.CanRead)
        {
            var ms = new MemoryStream();
            if (s.CanSeek)
                s.Position = 0;
            s.CopyTo(ms);
            ms.Position = 0;
            stream = ms;
            return ms.Length > 0;
        }

        if (data is Bitmap bmp)
        {
            var ms = new MemoryStream();
            bmp.Save(ms);
            ms.Position = 0;
            stream = ms;
            return ms.Length > 0;
        }

        return false;
    }

    private static async Task<byte[]?> TryReadLinuxClipboardPngAsync()
    {
        var isWayland = !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("WAYLAND_DISPLAY"));
        if (isWayland)
        {
            var data = await RunClipboardCommandAsync("wl-paste", ["--no-newline", "--type", "image/png"]);
            if (data is { Length: > 0 })
                return data;
        }

        var xclipData = await RunClipboardCommandAsync("xclip", ["-selection", "clipboard", "-t", "image/png", "-o"]);
        if (xclipData is { Length: > 0 })
            return xclipData;

        if (!isWayland)
        {
            var wlData = await RunClipboardCommandAsync("wl-paste", ["--no-newline", "--type", "image/png"]);
            if (wlData is { Length: > 0 })
                return wlData;
        }

        return null;
    }

    private static async Task<byte[]?> RunClipboardCommandAsync(string fileName, string[] args)
    {
        try
        {
            var psi = new ProcessStartInfo(fileName)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            foreach (var arg in args)
                psi.ArgumentList.Add(arg);

            using var proc = Process.Start(psi);
            if (proc is null)
                return null;

            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            using var ms = new MemoryStream();
            var copyTask = proc.StandardOutput.BaseStream.CopyToAsync(ms, cts.Token);
            await Task.WhenAll(copyTask, proc.WaitForExitAsync(cts.Token));
            return proc.ExitCode == 0 && ms.Length > 0 ? ms.ToArray() : null;
        }
        catch
        {
            return null;
        }
    }
}
