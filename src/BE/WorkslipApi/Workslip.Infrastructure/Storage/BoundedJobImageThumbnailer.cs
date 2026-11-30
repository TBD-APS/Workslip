using SkiaSharp;
using Workslip.Application.Images;

namespace Workslip.Infrastructure.Storage;

public sealed class BoundedJobImageThumbnailer : IJobImageThumbnailer
{
    internal const int MaxEdge = 8_192;
    internal const long MaxPixels = 24_000_000;
    internal const int ThumbnailEdge = 320;
    internal const int ThumbnailMaxBytes = 128 * 1024;

    public Task<byte[]?> CreateAsync(Stream content, string contentType, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var thumbnail = Create(content, contentType);
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(thumbnail);
    }

    private static byte[]? Create(Stream content, string contentType)
    {
        using var stream = new SKManagedStream(content, disposeManagedStream: false);
        using var codec = SKCodec.Create(stream);
        if (codec is null || !MatchesFormat(codec.EncodedFormat, contentType))
        {
            return null;
        }

        var width = codec.Info.Width;
        var height = codec.Info.Height;
        if (width < 1 || height < 1 || width > MaxEdge || height > MaxEdge || (long)width * height > MaxPixels)
        {
            return null;
        }

        // Decode only the first frame, with a fixed four-byte pixel layout.
        var info = new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Premul);
        using var decoded = new SKBitmap(info);
        var pixels = decoded.GetPixels();
        if (pixels == IntPtr.Zero || codec.GetPixels(info, pixels) != SKCodecResult.Success)
        {
            return null;
        }

        var ratio = Math.Min(1d, (double)ThumbnailEdge / Math.Max(width, height));
        var w = Math.Max(1, (int)Math.Round(width * ratio));
        var h = Math.Max(1, (int)Math.Round(height * ratio));
        var origin = codec.EncodedOrigin;
        var swapsAxes = origin is SKEncodedOrigin.LeftTop or SKEncodedOrigin.RightTop
            or SKEncodedOrigin.RightBottom or SKEncodedOrigin.LeftBottom;
        using var surface = SKSurface.Create(new SKImageInfo(
            swapsAxes ? h : w, swapsAxes ? w : h, SKColorType.Rgba8888, SKAlphaType.Opaque));
        if (surface is null)
        {
            return null;
        }

        decoded.SetImmutable();
        using var source = SKImage.FromBitmap(decoded);
        var canvas = surface.Canvas;
        canvas.Clear(SKColors.White);
        var transform = Orientation(origin, w, h);
        canvas.Concat(in transform);
        canvas.DrawImage(source, new SKRect(0, 0, w, h), new SKSamplingOptions(SKFilterMode.Linear));

        // Rendering to a new surface also strips source metadata from the derivative.
        using var image = surface.Snapshot();
        foreach (var quality in new[] { 80, 60, 40, 20 })
        {
            using var encoded = image.Encode(SKEncodedImageFormat.Jpeg, quality);
            if (encoded is not null && encoded.Size <= ThumbnailMaxBytes)
            {
                return encoded.ToArray();
            }
        }

        return null;
    }

    private static bool MatchesFormat(SKEncodedImageFormat format, string contentType) => contentType switch
    {
        "image/jpeg" => format == SKEncodedImageFormat.Jpeg,
        "image/png" => format == SKEncodedImageFormat.Png,
        "image/webp" => format == SKEncodedImageFormat.Webp,
        _ => false
    };

    private static SKMatrix Orientation(SKEncodedOrigin origin, int w, int h) => origin switch
    {
        SKEncodedOrigin.TopRight => new(-1, 0, w, 0, 1, 0, 0, 0, 1),
        SKEncodedOrigin.BottomRight => new(-1, 0, w, 0, -1, h, 0, 0, 1),
        SKEncodedOrigin.BottomLeft => new(1, 0, 0, 0, -1, h, 0, 0, 1),
        SKEncodedOrigin.LeftTop => new(0, 1, 0, 1, 0, 0, 0, 0, 1),
        SKEncodedOrigin.RightTop => new(0, -1, h, 1, 0, 0, 0, 0, 1),
        SKEncodedOrigin.RightBottom => new(0, -1, h, -1, 0, w, 0, 0, 1),
        SKEncodedOrigin.LeftBottom => new(0, 1, 0, -1, 0, w, 0, 0, 1),
        _ => SKMatrix.Identity
    };
}
