using ZXing;
using ZXing.Common;
using ZXing.Multi.QrCode;
using ZXing.QrCode;
using ZXing.QrCode.Internal;

namespace RemoteDesk;

internal sealed record DirectP2PQrPixelBuffer(
    byte[] Pixels,
    int Width,
    int Height,
    int Stride);

internal static class DirectP2PQrHelper
{
    public const int DefaultQuietZone = 2;
    public const int DefaultPixelSize = 280;

    /// <summary>
    /// Generates a boolean QR module matrix indexed as [row, col] (true = dark module, false = light module).
    /// </summary>
    public static bool[,] GenerateQrMatrix(string content, int quietZone = DefaultQuietZone)
    {
        if (string.IsNullOrWhiteSpace(content))
            throw new ArgumentException("二维码内容不能为空。", nameof(content));

        var effectiveQuietZone = Math.Clamp(quietZone, 0, 16);
        var hints = new Dictionary<EncodeHintType, object>
        {
            [EncodeHintType.CHARACTER_SET] = "UTF-8",
            [EncodeHintType.ERROR_CORRECTION] = ErrorCorrectionLevel.M,
            [EncodeHintType.MARGIN] = effectiveQuietZone,
        };

        var writer = new QRCodeWriter();
        var bitMatrix = writer.encode(content, BarcodeFormat.QR_CODE, 0, 0, hints);
        var width = bitMatrix.Width;
        var height = bitMatrix.Height;
        var result = new bool[height, width];

        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                result[y, x] = bitMatrix[x, y];
            }
        }

        return result;
    }

    /// <summary>
    /// Renders QR code content into a crisp integer-scaled 32bpp BGRA pixel buffer (WPF / Avalonia WriteableBitmap ready).
    /// </summary>
    public static DirectP2PQrPixelBuffer RenderQrBgra32(
        string content,
        int targetPixelSize = DefaultPixelSize,
        int quietZone = DefaultQuietZone,
        byte darkR = 0,
        byte darkG = 0,
        byte darkB = 0,
        byte lightR = 255,
        byte lightG = 255,
        byte lightB = 255)
    {
        var matrix = GenerateQrMatrix(content, quietZone);
        var moduleCount = Math.Max(matrix.GetLength(0), matrix.GetLength(1));
        var scale = Math.Max(1, targetPixelSize / Math.Max(1, moduleCount));
        return RenderMatrixToPixels(matrix, scale, isBgra: true, darkR, darkG, darkB, lightR, lightG, lightB);
    }

    /// <summary>
    /// Renders QR code content into a crisp integer-scaled 32bpp RGBA pixel buffer.
    /// </summary>
    public static DirectP2PQrPixelBuffer RenderQrRgba32(
        string content,
        int targetPixelSize = DefaultPixelSize,
        int quietZone = DefaultQuietZone,
        byte darkR = 0,
        byte darkG = 0,
        byte darkB = 0,
        byte lightR = 255,
        byte lightG = 255,
        byte lightB = 255)
    {
        var matrix = GenerateQrMatrix(content, quietZone);
        var moduleCount = Math.Max(matrix.GetLength(0), matrix.GetLength(1));
        var scale = Math.Max(1, targetPixelSize / Math.Max(1, moduleCount));
        return RenderMatrixToPixels(matrix, scale, isBgra: false, darkR, darkG, darkB, lightR, lightG, lightB);
    }

    public static DirectP2PQrPixelBuffer RenderMatrixToBgra32(
        bool[,] matrix,
        int modulePixels = 8,
        byte darkR = 0,
        byte darkG = 0,
        byte darkB = 0,
        byte lightR = 255,
        byte lightG = 255,
        byte lightB = 255) =>
        RenderMatrixToPixels(matrix, Math.Max(1, modulePixels), isBgra: true, darkR, darkG, darkB, lightR, lightG, lightB);

    public static DirectP2PQrPixelBuffer RenderMatrixToRgba32(
        bool[,] matrix,
        int modulePixels = 8,
        byte darkR = 0,
        byte darkG = 0,
        byte darkB = 0,
        byte lightR = 255,
        byte lightG = 255,
        byte lightB = 255) =>
        RenderMatrixToPixels(matrix, Math.Max(1, modulePixels), isBgra: false, darkR, darkG, darkB, lightR, lightG, lightB);

    /// <summary>
    /// Decodes a QR code string from a 32bpp RGBA pixel buffer. Returns null if no QR code is found.
    /// </summary>
    public static string? DecodeQrFromRgba32(byte[] rgba, int width, int height, int stride = 0) =>
        DecodeQrFrom32Bpp(rgba, width, height, stride, isBgra: false);

    /// <summary>
    /// Decodes a QR code string from a 32bpp BGRA pixel buffer. Returns null if no QR code is found.
    /// </summary>
    public static string? DecodeQrFromBgra32(byte[] bgra, int width, int height, int stride = 0) =>
        DecodeQrFrom32Bpp(bgra, width, height, stride, isBgra: true);

    private static DirectP2PQrPixelBuffer RenderMatrixToPixels(
        bool[,] matrix,
        int modulePixels,
        bool isBgra,
        byte darkR,
        byte darkG,
        byte darkB,
        byte lightR,
        byte lightG,
        byte lightB)
    {
        ArgumentNullException.ThrowIfNull(matrix);

        var rows = matrix.GetLength(0);
        var cols = matrix.GetLength(1);
        if (rows <= 0 || cols <= 0)
            throw new ArgumentException("二维码矩阵不能为空。", nameof(matrix));

        var width = cols * modulePixels;
        var height = rows * modulePixels;
        var stride = width * 4;
        var pixels = new byte[height * stride];

        var dark0 = isBgra ? darkB : darkR;
        var dark1 = darkG;
        var dark2 = isBgra ? darkR : darkB;

        var light0 = isBgra ? lightB : lightR;
        var light1 = lightG;
        var light2 = isBgra ? lightR : lightB;

        for (var my = 0; my < rows; my++)
        {
            var baseY = my * modulePixels;
            for (var mx = 0; mx < cols; mx++)
            {
                var isDark = matrix[my, mx];
                var c0 = isDark ? dark0 : light0;
                var c1 = isDark ? dark1 : light1;
                var c2 = isDark ? dark2 : light2;

                var baseX = mx * modulePixels;
                for (var dy = 0; dy < modulePixels; dy++)
                {
                    var rowOffset = (baseY + dy) * stride + baseX * 4;
                    for (var dx = 0; dx < modulePixels; dx++)
                    {
                        var idx = rowOffset + dx * 4;
                        pixels[idx] = c0;
                        pixels[idx + 1] = c1;
                        pixels[idx + 2] = c2;
                        pixels[idx + 3] = 255;
                    }
                }
            }
        }

        return new DirectP2PQrPixelBuffer(pixels, width, height, stride);
    }

    private static string? DecodeQrFrom32Bpp(byte[] pixels, int width, int height, int stride, bool isBgra)
    {
        if (pixels is null || width <= 0 || height <= 0)
            return null;

        var minStride = checked(width * 4);
        var effectiveStride = stride <= 0 ? minStride : stride;
        if (effectiveStride < minStride)
            return null;

        var requiredBytes = (long)(height - 1) * effectiveStride + minStride;
        if (pixels.Length < requiredBytes)
            return null;

        // Convert 32bpp RGBA/BGRA to 8-bit grayscale, alpha-composited onto a white background
        // so transparent QR PNGs remain readable.
        var gray = new byte[checked(width * height)];
        for (var y = 0; y < height; y++)
        {
            var srcRow = y * effectiveStride;
            var dstRow = y * width;
            for (var x = 0; x < width; x++)
            {
                var srcIdx = srcRow + x * 4;
                byte r, g, b, a;
                if (isBgra)
                {
                    b = pixels[srcIdx];
                    g = pixels[srcIdx + 1];
                    r = pixels[srcIdx + 2];
                    a = pixels[srcIdx + 3];
                }
                else
                {
                    r = pixels[srcIdx];
                    g = pixels[srcIdx + 1];
                    b = pixels[srcIdx + 2];
                    a = pixels[srcIdx + 3];
                }

                if (a < 255)
                {
                    var invA = 255 - a;
                    r = (byte)((r * a + 255 * invA) / 255);
                    g = (byte)((g * a + 255 * invA) / 255);
                    b = (byte)((b * a + 255 * invA) / 255);
                }

                gray[dstRow + x] = (byte)((r * 77 + g * 150 + b * 29) >> 8);
            }
        }

        var luminance = new RGBLuminanceSource(gray, width, height, RGBLuminanceSource.BitmapFormat.Gray8);
        return TryDecodeLuminance(luminance);
    }

    private static string? TryDecodeLuminance(LuminanceSource source)
    {
        var hints = new Dictionary<DecodeHintType, object>
        {
            [DecodeHintType.TRY_HARDER] = true,
            [DecodeHintType.POSSIBLE_FORMATS] = new List<BarcodeFormat> { BarcodeFormat.QR_CODE },
            [DecodeHintType.CHARACTER_SET] = "UTF-8",
        };

        var reader = new QRCodeReader();

        var decoded = TrySingleDecode(reader, new BinaryBitmap(new HybridBinarizer(source)), hints);
        if (decoded is not null)
            return decoded;

        decoded = TrySingleDecode(reader, new BinaryBitmap(new GlobalHistogramBinarizer(source)), hints);
        if (decoded is not null)
            return decoded;

        // Handle inverted (light-on-dark) QR codes.
        var inverted = source.invert();
        decoded = TrySingleDecode(reader, new BinaryBitmap(new HybridBinarizer(inverted)), hints);
        if (decoded is not null)
            return decoded;

        // Fallback to multi-QR detector for cluttered desktop screenshots containing UI chrome.
        try
        {
            var multiReader = new QRCodeMultiReader();
            var multiResults = multiReader.decodeMultiple(new BinaryBitmap(new HybridBinarizer(source)), hints);
            if (multiResults is not null)
            {
                foreach (var item in multiResults)
                {
                    if (!string.IsNullOrWhiteSpace(item?.Text))
                        return item.Text;
                }
            }
        }
        catch
        {
            // Ignore decode failures and return null.
        }

        return null;
    }

    private static string? TrySingleDecode(QRCodeReader reader, BinaryBitmap bitmap, IDictionary<DecodeHintType, object> hints)
    {
        try
        {
            reader.reset();
            var result = reader.decode(bitmap, hints);
            return string.IsNullOrWhiteSpace(result?.Text) ? null : result.Text;
        }
        catch
        {
            return null;
        }
    }
}
