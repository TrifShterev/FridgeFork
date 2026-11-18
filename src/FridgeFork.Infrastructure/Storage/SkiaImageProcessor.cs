using FridgeFork.Application.Abstractions.Storage;
using SkiaSharp;

namespace FridgeFork.Infrastructure.Storage;

/// <summary>
/// <see cref="IImageProcessor"/> with SkiaSharp. Order of checks: size (at most 5 MB, read with a hard cap so a lying
/// length cannot make it read more), the file signature (JPEG <c>FF D8 FF</c>, PNG <c>89 50 4E 47 0D 0A 1A 0A</c>, WebP
/// <c>RIFF....WEBP</c>; the file name and the declared content type are ignored) and the decoder's own format, the pixel
/// count before decoding (no decompression bombs), then a decode (scaled down by the codec where it can), the EXIF
/// orientation, a centre crop to a 256 px square and a new lossy WebP. The output is encoded from pixels only, so no
/// metadata of the upload (EXIF incl. GPS, ICC, XMP) survives; only that new image is ever stored.
/// <para>
/// Also <see cref="IScanPhotoProcessor"/>: SnapMyFridge photos get the same checks, are scaled to the configured longest
/// edge and become a JPEG (quality 80) in memory; they are never stored or logged.
/// </para>
/// </summary>
public sealed class SkiaImageProcessor : IImageProcessor, IScanPhotoProcessor
{
    private const int WebpQuality = 80;

    /// <summary>JPEG quality of SnapMyFridge photos.</summary>
    private const int ScanJpegQuality = 80;

    /// <summary>Bounds of the configurable longest edge of a scan photo.</summary>
    private const int MinScanEdge = 256;
    private const int MaxScanEdge = 4096;

    public async Task<ScanPhotoResult> ProcessScanPhotoAsync(Stream upload, int maxEdge, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(upload);
        var bytes = await ReadCappedAsync(upload, ImageLimits.MaxUploadBytes, cancellationToken);
        if (bytes is null)
        {
            return ScanPhotoResult.Rejected(ImageRejection.TooLarge);
        }

        if (bytes.Length == 0)
        {
            return ScanPhotoResult.Rejected(ImageRejection.Empty);
        }

        if (!HasKnownSignature(bytes))
        {
            return ScanPhotoResult.Rejected(ImageRejection.UnsupportedType);
        }

        // Encoded from pixels only: no EXIF, GPS, ICC or XMP of the upload survives. Transparent areas become white.
        var edge = Math.Clamp(maxEdge, MinScanEdge, MaxScanEdge);
        var (jpeg, width, height) = Render(bytes, edge, SKColors.White, SKEncodedImageFormat.Jpeg, ScanJpegQuality);
        return jpeg is null
            ? ScanPhotoResult.Rejected(ImageRejection.Invalid)
            : ScanPhotoResult.Accepted(jpeg, width, height);
    }

    /// <summary>The largest bitmap we decode into (PNG cannot be scaled while decoding): 16 MP, about 64 MB.</summary>
    private const long MaxDecodePixels = 16_000_000;

    public async Task<ImageProcessingResult> ProcessAvatarAsync(Stream upload, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(upload);
        var bytes = await ReadCappedAsync(upload, ImageLimits.MaxUploadBytes, cancellationToken);
        if (bytes is null)
        {
            return ImageProcessingResult.Rejected(ImageRejection.TooLarge);
        }

        if (bytes.Length == 0)
        {
            return ImageProcessingResult.Rejected(ImageRejection.Empty);
        }

        if (!HasKnownSignature(bytes))
        {
            return ImageProcessingResult.Rejected(ImageRejection.UnsupportedType);
        }

        var encoded = Encode(bytes, ImageLimits.AvatarSize);
        return encoded is null
            ? ImageProcessingResult.Rejected(ImageRejection.Invalid)
            : ImageProcessingResult.Accepted(encoded, "image/webp", "webp");
    }

    public async Task<ImageProcessingResult> ProcessRecipePhotoAsync(Stream download, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(download);
        var bytes = await ReadCappedAsync(download, ImageLimits.MaxRecipePhotoBytes, cancellationToken);
        if (bytes is null)
        {
            return ImageProcessingResult.Rejected(ImageRejection.TooLarge);
        }

        if (bytes.Length == 0)
        {
            return ImageProcessingResult.Rejected(ImageRejection.Empty);
        }

        if (!HasKnownSignature(bytes))
        {
            return ImageProcessingResult.Rejected(ImageRejection.UnsupportedType);
        }

        var encoded = EncodeScaled(bytes, ImageLimits.RecipePhotoMaxEdge);
        return encoded is null
            ? ImageProcessingResult.Rejected(ImageRejection.Invalid)
            : ImageProcessingResult.Accepted(encoded, "image/webp", "webp");
    }

    /// <summary>True for a JPEG, PNG or WebP signature.</summary>
    public static bool HasKnownSignature(ReadOnlySpan<byte> bytes) =>
        bytes is [0xFF, 0xD8, 0xFF, ..]
        || bytes is [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, ..]
        || (bytes.Length >= 12
            && bytes[..4].SequenceEqual("RIFF"u8)
            && bytes.Slice(8, 4).SequenceEqual("WEBP"u8));

    /// <summary>The square WebP of <paramref name="size"/> px, or null when the image cannot (or may not) be decoded.</summary>
    private static byte[]? Encode(byte[] bytes, int size)
    {
        using var data = SKData.CreateCopy(bytes);
        using var codec = SKCodec.Create(data);
        if (codec is null || codec.EncodedFormat is not (SKEncodedImageFormat.Jpeg or SKEncodedImageFormat.Png or SKEncodedImageFormat.Webp))
        {
            return null;
        }

        var source = codec.Info;
        if (source.Width <= 0 || source.Height <= 0 || (long)source.Width * source.Height > ImageLimits.MaxPixels)
        {
            return null;
        }

        // Let the codec scale down while decoding (JPEG and WebP can), keeping the short side at least `size`.
        var scale = Math.Min(1f, (float)size / Math.Min(source.Width, source.Height));
        var scaled = codec.GetScaledDimensions(scale);
        if ((long)scaled.Width * scaled.Height > MaxDecodePixels)
        {
            return null;
        }

        var decodeInfo = new SKImageInfo(scaled.Width, scaled.Height, SKColorType.Rgba8888, SKAlphaType.Premul);
        using var decoded = new SKBitmap(decodeInfo);
        var result = codec.GetPixels(decodeInfo, decoded.GetPixels());
        if (result is not (SKCodecResult.Success or SKCodecResult.IncompleteInput))
        {
            return null;
        }

        using var target = new SKBitmap(new SKImageInfo(size, size, SKColorType.Rgba8888, SKAlphaType.Premul));
        using (var canvas = new SKCanvas(target))
        using (var image = SKImage.FromBitmap(decoded))
        {
            canvas.Clear(SKColors.Transparent);

            // Orientation first, then the centre crop of the oriented image, then the scale to `size`.
            var (orientation, width, height) = Orientation(codec.EncodedOrigin, decoded.Width, decoded.Height);
            var side = Math.Min(width, height);
            canvas.Scale((float)size / side);
            canvas.Translate(-(width - side) / 2f, -(height - side) / 2f);
            canvas.Concat(in orientation);
            canvas.DrawImage(image, 0, 0, new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear));
        }

        using var output = SKImage.FromBitmap(target);
        using var webp = output.Encode(SKEncodedImageFormat.Webp, WebpQuality);
        return webp?.ToArray();
    }

    /// <summary>
    /// The WebP of the whole image with its longest edge at most <paramref name="maxEdge"/> px (orientation applied, never
    /// scaled up), or null when the image cannot (or may not) be decoded.
    /// </summary>
    private static byte[]? EncodeScaled(byte[] bytes, int maxEdge)
    {
        return Render(bytes, maxEdge, SKColors.Transparent, SKEncodedImageFormat.Webp, WebpQuality).Content;
    }

    /// <summary>
    /// The whole image, upright, with its longest edge at most <paramref name="maxEdge"/> px (never scaled up), drawn over
    /// <paramref name="background"/> (white for JPEG output, which has no alpha) and encoded as <paramref name="format"/>;
    /// a null content when the image cannot (or may not) be decoded or encoded.
    /// </summary>
    private static (byte[]? Content, int Width, int Height) Render(
        byte[] bytes,
        int maxEdge,
        SKColor background,
        SKEncodedImageFormat format,
        int quality)
    {
        (byte[]? Content, int Width, int Height) none = (null, 0, 0);
        using var data = SKData.CreateCopy(bytes);
        using var codec = SKCodec.Create(data);
        if (codec is null || codec.EncodedFormat is not (SKEncodedImageFormat.Jpeg or SKEncodedImageFormat.Png or SKEncodedImageFormat.Webp))
        {
            return none;
        }

        var source = codec.Info;
        if (source.Width <= 0 || source.Height <= 0 || (long)source.Width * source.Height > ImageLimits.MaxPixels)
        {
            return none;
        }

        // Let the codec scale down while decoding (JPEG and WebP can); it never returns less than the requested size.
        var scale = Math.Min(1f, (float)maxEdge / Math.Max(source.Width, source.Height));
        var scaled = codec.GetScaledDimensions(scale);
        if (scaled.Width <= 0 || scaled.Height <= 0 || (long)scaled.Width * scaled.Height > MaxDecodePixels)
        {
            return none;
        }

        var decodeInfo = new SKImageInfo(scaled.Width, scaled.Height, SKColorType.Rgba8888, SKAlphaType.Premul);
        using var decoded = new SKBitmap(decodeInfo);
        var result = codec.GetPixels(decodeInfo, decoded.GetPixels());
        if (result is not (SKCodecResult.Success or SKCodecResult.IncompleteInput))
        {
            return none;
        }

        var (orientation, width, height) = Orientation(codec.EncodedOrigin, decoded.Width, decoded.Height);
        var factor = Math.Min(1f, (float)maxEdge / Math.Max(width, height));
        var outWidth = Math.Max(1, (int)Math.Round(width * factor));
        var outHeight = Math.Max(1, (int)Math.Round(height * factor));

        using var target = new SKBitmap(new SKImageInfo(outWidth, outHeight, SKColorType.Rgba8888, SKAlphaType.Premul));
        using (var canvas = new SKCanvas(target))
        using (var image = SKImage.FromBitmap(decoded))
        {
            canvas.Clear(background);
            canvas.Scale((float)outWidth / width, (float)outHeight / height);
            canvas.Concat(in orientation);
            canvas.DrawImage(image, 0, 0, new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear));
        }

        using var output = SKImage.FromBitmap(target);
        using var encoded = output.Encode(format, quality);
        return encoded is null ? none : (encoded.ToArray(), outWidth, outHeight);
    }

    /// <summary>
    /// The matrix that maps decoded pixels to the upright image for an EXIF orientation, and the upright size. Source
    /// pixel (x, y) of a <paramref name="w"/> × <paramref name="h"/> bitmap goes to the result of the matrix.
    /// </summary>
    private static (SKMatrix Matrix, int Width, int Height) Orientation(SKEncodedOrigin origin, int w, int h) => origin switch
    {
        SKEncodedOrigin.TopRight => (new SKMatrix(-1, 0, w, 0, 1, 0, 0, 0, 1), w, h),
        SKEncodedOrigin.BottomRight => (new SKMatrix(-1, 0, w, 0, -1, h, 0, 0, 1), w, h),
        SKEncodedOrigin.BottomLeft => (new SKMatrix(1, 0, 0, 0, -1, h, 0, 0, 1), w, h),
        SKEncodedOrigin.LeftTop => (new SKMatrix(0, 1, 0, 1, 0, 0, 0, 0, 1), h, w),
        SKEncodedOrigin.RightTop => (new SKMatrix(0, -1, h, 1, 0, 0, 0, 0, 1), h, w),
        SKEncodedOrigin.RightBottom => (new SKMatrix(0, -1, h, -1, 0, w, 0, 0, 1), h, w),
        SKEncodedOrigin.LeftBottom => (new SKMatrix(0, 1, 0, -1, 0, w, 0, 0, 1), h, w),
        _ => (SKMatrix.Identity, w, h),
    };

    /// <summary>Reads at most <paramref name="max"/> bytes; null when the stream holds more.</summary>
    private static async Task<byte[]?> ReadCappedAsync(Stream stream, long max, CancellationToken cancellationToken)
    {
        using var buffer = new MemoryStream();
        var chunk = new byte[81920];
        long total = 0;
        int read;
        while ((read = await stream.ReadAsync(chunk, cancellationToken)) > 0)
        {
            total += read;
            if (total > max)
            {
                return null;
            }

            buffer.Write(chunk, 0, read);
        }

        return buffer.ToArray();
    }
}
