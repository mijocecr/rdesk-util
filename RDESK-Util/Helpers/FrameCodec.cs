using System;
using SkiaSharp;

namespace RDESK_Util.Helpers;

/// <summary>
/// JPEG encode/decode for the video pipeline. Both directions are CPU heavy
/// (~8 MiB of BGRA per frame at 24 fps) and must run on a worker, never on the
/// Avalonia UI thread where they would starve a loading dialog.
/// </summary>
internal static class FrameCodec
{
    internal const int JpegQuality = 80;

    internal static byte[]? EncodeJpeg(byte[] bgra, int width, int height, int stride)
    {
        if (bgra.Length < stride * height) return null;

        unsafe
        {
            fixed (byte* src = bgra)
            {
                var info = new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Premul);
                using var pixmap = new SKPixmap(info, (IntPtr)src, stride);
                using var image = SKImage.FromPixels(pixmap);
                using var encoded = image.Encode(SKEncodedImageFormat.Jpeg, JpegQuality);
                return encoded?.ToArray();
            }
        }
    }

    internal static byte[]? DecodeBgra(byte[] jpeg, int width, int height, int stride)
    {
        using SKImage? image = SKImage.FromEncodedData(jpeg);
        if (image == null) return null;

        var result = new byte[stride * height];
        unsafe
        {
            fixed (byte* dst = result)
            {
                var info = new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Premul);
                return image.ReadPixels(info, (IntPtr)dst, stride) ? result : null;
            }
        }
    }
}
