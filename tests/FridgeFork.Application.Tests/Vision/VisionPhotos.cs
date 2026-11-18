using SkiaSharp;

namespace FridgeFork.Application.Tests.Vision;

/// <summary>
/// Real encoded test photos (SkiaSharp), so the fake's header reader sees a genuine JPEG or PNG. Solid colours keep the
/// files small; <see cref="Distinct"/> varies the colour so two photos never share a fingerprint.
/// </summary>
internal static class VisionPhotos
{
    public static byte[] Jpeg(int width, int height, SKColor? colour = null) =>
        Encode(width, height, colour ?? SKColors.SteelBlue, SKEncodedImageFormat.Jpeg, 90);

    public static byte[] Png(int width, int height, SKColor? colour = null) =>
        Encode(width, height, colour ?? SKColors.SteelBlue, SKEncodedImageFormat.Png, 100);

    /// <summary>A 64 x 64 JPEG whose colour depends on <paramref name="n"/> (a different file for each n).</summary>
    public static byte[] Distinct(int n) =>
        Jpeg(64, 64, new SKColor((byte)(n & 0xFF), (byte)((n >> 8) & 0xFF), (byte)((n * 37) & 0xFF)));

    private static byte[] Encode(int width, int height, SKColor colour, SKEncodedImageFormat format, int quality)
    {
        using var bitmap = new SKBitmap(width, height);
        bitmap.Erase(colour);
        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(format, quality);
        return data.ToArray();
    }
}
