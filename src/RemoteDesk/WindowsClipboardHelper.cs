using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace RemoteDesk;

/// <summary>
/// Reliable Windows clipboard helper with short retries and Win32 native fallback
/// to avoid transient CLIPBRD_E_CANT_OPEN failures when other apps observe the clipboard.
/// </summary>
internal static class WindowsClipboardHelper
{
    private const int DefaultRetryCount = 8;
    private const int DefaultRetryDelayMs = 25;
    private const uint CfUnicodeText = 13;
    private const uint GmemMoveable = 0x0002;

    public static bool TrySetText(string? text) => TrySetText(text, out _);

    public static bool TrySetText(string? text, out string? errorMessage)
    {
        errorMessage = null;
        if (string.IsNullOrEmpty(text))
        {
            errorMessage = "没有可复制的内容。";
            return false;
        }

        // 1. Try WPF Clipboard with short retries.
        for (var attempt = 0; attempt < DefaultRetryCount; attempt++)
        {
            try
            {
                Clipboard.SetDataObject(text, copy: true);
                return true;
            }
            catch (Exception ex) when (ex is ExternalException or COMException)
            {
                if (attempt < DefaultRetryCount - 1)
                    Thread.Sleep(DefaultRetryDelayMs);
            }
        }

        // 2. Fall back to native Win32 OpenClipboard / SetClipboardData(CF_UNICODETEXT).
        if (OperatingSystem.IsWindows() && TrySetTextWin32(text))
            return true;

        errorMessage = "剪贴板正被其他程序占用，请稍后重试。";
        return false;
    }

    public static bool TryGetText(out string? text)
    {
        text = null;

        // 1. Try WPF Clipboard with short retries.
        for (var attempt = 0; attempt < DefaultRetryCount; attempt++)
        {
            try
            {
                if (!Clipboard.ContainsText())
                    break;

                text = Clipboard.GetText();
                return text is not null;
            }
            catch (Exception ex) when (ex is ExternalException or COMException)
            {
                if (attempt < DefaultRetryCount - 1)
                    Thread.Sleep(DefaultRetryDelayMs);
            }
        }

        // 2. Fall back to native Win32 GetClipboardData(CF_UNICODETEXT).
        if (OperatingSystem.IsWindows() && TryGetTextWin32(out text))
            return text is not null;

        return false;
    }

    public static bool TrySetImage(BitmapSource? image)
    {
        if (image is null)
            return false;

        for (var attempt = 0; attempt < DefaultRetryCount; attempt++)
        {
            try
            {
                Clipboard.SetImage(image);
                return true;
            }
            catch (Exception ex) when (ex is ExternalException or COMException)
            {
                if (attempt < DefaultRetryCount - 1)
                    Thread.Sleep(DefaultRetryDelayMs);
            }
        }

        return false;
    }

    public static bool TryGetBitmapBgra32(out byte[]? bgraBytes, out int width, out int height)
    {
        bgraBytes = null;
        width = 0;
        height = 0;

        for (var attempt = 0; attempt < DefaultRetryCount; attempt++)
        {
            try
            {
                BitmapSource? source = null;
                if (Clipboard.ContainsImage())
                {
                    source = Clipboard.GetImage();
                }

                // Some screenshot tools (Snipping Tool / WeChat / browsers) place PNG stream on clipboard.
                if (source is null && Clipboard.ContainsData("PNG"))
                {
                    if (Clipboard.GetData("PNG") is Stream pngStream)
                    {
                        using (pngStream)
                        {
                            var decoder = BitmapDecoder.Create(
                                pngStream,
                                BitmapCreateOptions.PreservePixelFormat,
                                BitmapCacheOption.OnLoad);
                            if (decoder.Frames.Count > 0)
                                source = decoder.Frames[0];
                        }
                    }
                }

                if (source is null)
                    return false;

                return TryConvertBitmapSourceToBgra32(source, out bgraBytes, out width, out height);
            }
            catch (Exception ex) when (ex is ExternalException or COMException)
            {
                if (attempt < DefaultRetryCount - 1)
                    Thread.Sleep(DefaultRetryDelayMs);
            }
            catch
            {
                return false;
            }
        }

        return false;
    }

    public static bool TryLoadImageFileBgra32(
        string filePath,
        out byte[]? bgraBytes,
        out int width,
        out int height,
        out string? errorMessage)
    {
        bgraBytes = null;
        width = 0;
        height = 0;
        errorMessage = null;

        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
        {
            errorMessage = "所选图片文件不存在。";
            return false;
        }

        try
        {
            using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read);
            var decoder = BitmapDecoder.Create(
                fs,
                BitmapCreateOptions.PreservePixelFormat,
                BitmapCacheOption.OnLoad);
            if (decoder.Frames.Count == 0)
            {
                errorMessage = "图片内容为空或格式不受支持。";
                return false;
            }

            if (!TryConvertBitmapSourceToBgra32(decoder.Frames[0], out bgraBytes, out width, out height))
            {
                errorMessage = "无法解析图片像素数据。";
                return false;
            }

            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or FileFormatException)
        {
            errorMessage = $"无法读取图片文件：{ex.Message}";
            return false;
        }
    }

    public static bool TryConvertBitmapSourceToBgra32(
        BitmapSource source,
        out byte[]? bgraBytes,
        out int width,
        out int height)
    {
        bgraBytes = null;
        width = 0;
        height = 0;

        if (source is null || source.PixelWidth <= 0 || source.PixelHeight <= 0)
            return false;

        try
        {
            BitmapSource normalized = source.Format == PixelFormats.Bgra32
                ? source
                : new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0);

            width = normalized.PixelWidth;
            height = normalized.PixelHeight;
            var stride = width * 4;
            var pixels = new byte[checked(stride * height)];
            normalized.CopyPixels(pixels, stride, 0);
            bgraBytes = pixels;
            return true;
        }
        catch
        {
            bgraBytes = null;
            width = 0;
            height = 0;
            return false;
        }
    }

    private static bool TrySetTextWin32(string text)
    {
        for (var attempt = 0; attempt < DefaultRetryCount; attempt++)
        {
            if (!OpenClipboard(IntPtr.Zero))
            {
                if (attempt < DefaultRetryCount - 1)
                    Thread.Sleep(DefaultRetryDelayMs);
                continue;
            }

            try
            {
                if (!EmptyClipboard())
                    continue;

                var byteCount = checked((nuint)((text.Length + 1) * sizeof(char)));
                var hGlobal = GlobalAlloc(GmemMoveable, byteCount);
                if (hGlobal == IntPtr.Zero)
                    return false;

                var lockedPtr = GlobalLock(hGlobal);
                if (lockedPtr == IntPtr.Zero)
                {
                    GlobalFree(hGlobal);
                    return false;
                }

                try
                {
                    var chars = text.ToCharArray();
                    Marshal.Copy(chars, 0, lockedPtr, chars.Length);
                    Marshal.WriteInt16(lockedPtr, chars.Length * sizeof(char), 0);
                }
                finally
                {
                    GlobalUnlock(hGlobal);
                }

                if (SetClipboardData(CfUnicodeText, hGlobal) == IntPtr.Zero)
                {
                    GlobalFree(hGlobal);
                    return false;
                }

                // Ownership of hGlobal now belongs to the OS clipboard.
                return true;
            }
            finally
            {
                CloseClipboard();
            }
        }

        return false;
    }

    private static bool TryGetTextWin32(out string? text)
    {
        text = null;

        for (var attempt = 0; attempt < DefaultRetryCount; attempt++)
        {
            if (!OpenClipboard(IntPtr.Zero))
            {
                if (attempt < DefaultRetryCount - 1)
                    Thread.Sleep(DefaultRetryDelayMs);
                continue;
            }

            try
            {
                if (!IsClipboardFormatAvailable(CfUnicodeText))
                    return false;

                var hData = GetClipboardData(CfUnicodeText);
                if (hData == IntPtr.Zero)
                    return false;

                var lockedPtr = GlobalLock(hData);
                if (lockedPtr == IntPtr.Zero)
                    return false;

                try
                {
                    text = Marshal.PtrToStringUni(lockedPtr);
                    return text is not null;
                }
                finally
                {
                    GlobalUnlock(hData);
                }
            }
            finally
            {
                CloseClipboard();
            }
        }

        return false;
    }

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool OpenClipboard(IntPtr hWndNewOwner);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseClipboard();

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EmptyClipboard();

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetClipboardData(uint uFormat, IntPtr hMem);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr GetClipboardData(uint uFormat);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsClipboardFormatAvailable(uint format);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr GlobalAlloc(uint uFlags, nuint dwBytes);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr GlobalLock(IntPtr hMem);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalUnlock(IntPtr hMem);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr GlobalFree(IntPtr hMem);
}
