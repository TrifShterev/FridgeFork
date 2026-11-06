using System.IO.Compression;
using System.Text;
using FridgeFork.Application.Abstractions.Storage;
using FridgeFork.Infrastructure.Storage;
using SkiaSharp;

namespace FridgeFork.Application.Tests.Storage;

/// <summary>
/// The avatar pipeline (SkiaSharp, in memory, no files): file signature instead of name or type, the 5 MB cap, the pixel
/// cap, the EXIF orientation applied and then every piece of metadata dropped, a 256 px square WebP out.
/// The images are generated here; nothing is read from disk.
/// </summary>
public sealed class SkiaImageProcessorTests
{
    private static readonly SkiaImageProcessor Processor = new();

    private static Task<ImageProcessingResult> ProcessAsync(byte[] bytes) =>
        Processor.ProcessAvatarAsync(new MemoryStream(bytes), TestContext.Current.CancellationToken);

    // ---------------------------------------------------------------- image makers

    /// <summary>A <paramref name="width"/> x <paramref name="height"/> picture: the left half red, the right half blue.</summary>
    private static SKBitmap LeftRedRightBlue(int width, int height)
    {
        var bitmap = new SKBitmap(width, height);
        using var canvas = new SKCanvas(bitmap);
        using var red = new SKPaint { Color = SKColors.Red };
        using var blue = new SKPaint { Color = SKColors.Blue };
        canvas.DrawRect(0, 0, width / 2f, height, red);
        canvas.DrawRect(width / 2f, 0, width / 2f, height, blue);
        return bitmap;
    }

    private static byte[] Encode(SKBitmap bitmap, SKEncodedImageFormat format)
    {
        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(format, 95);
        return data.ToArray();
    }

    /// <summary>The JPEG with an EXIF APP1 segment (big-endian TIFF, one IFD0 entry: Orientation) inserted after the SOI marker.</summary>
    private static byte[] WithExifOrientation(byte[] jpeg, ushort orientation)
    {
        byte[] app1 =
        [
            0xFF, 0xE1, 0x00, 0x22,                                  // APP1, length 34
            (byte)'E', (byte)'x', (byte)'i', (byte)'f', 0x00, 0x00,
            (byte)'M', (byte)'M', 0x00, 0x2A, 0x00, 0x00, 0x00, 0x08, // TIFF header, IFD0 at offset 8
            0x00, 0x01,                                               // one entry
            0x01, 0x12, 0x00, 0x03, 0x00, 0x00, 0x00, 0x01, (byte)(orientation >> 8), (byte)orientation, 0x00, 0x00, // Orientation (SHORT)
            0x00, 0x00, 0x00, 0x00,                                   // no next IFD
        ];
        return [.. jpeg.Take(2), .. app1, .. jpeg.Skip(2)];
    }

    /// <summary>A real, tiny-on-disk 1-bit grayscale PNG of the given size (all-zero pixels, so it compresses to a few KB).</summary>
    private static byte[] BlankPng(int width, int height)
    {
        var rowBytes = (width + 7) / 8;
        using var raw = new MemoryStream();
        using (var zlib = new ZLibStream(raw, CompressionLevel.SmallestSize, leaveOpen: true))
        {
            var row = new byte[rowBytes + 1]; // filter byte 0 + zero pixels
            for (var y = 0; y < height; y++)
            {
                zlib.Write(row);
            }
        }

        using var png = new MemoryStream();
        png.Write([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);
        Chunk(png, "IHDR", [.. BigEndian(width), .. BigEndian(height), 1, 0, 0, 0, 0]); // 1 bit, grayscale
        Chunk(png, "IDAT", raw.ToArray());
        Chunk(png, "IEND", []);
        return png.ToArray();
    }

    private static byte[] BigEndian(int value) => [(byte)(value >> 24), (byte)(value >> 16), (byte)(value >> 8), (byte)value];

    private static void Chunk(Stream stream, string type, byte[] data)
    {
        var typeBytes = Encoding.ASCII.GetBytes(type);
        stream.Write(BigEndian(data.Length));
        stream.Write(typeBytes);
        stream.Write(data);
        stream.Write(BigEndian((int)Crc32([.. typeBytes, .. data])));
    }

    private static uint Crc32(byte[] bytes)
    {
        var crc = 0xFFFFFFFFu;
        foreach (var b in bytes)
        {
            crc ^= b;
            for (var bit = 0; bit < 8; bit++)
            {
                crc = (crc & 1) != 0 ? (crc >> 1) ^ 0xEDB88320u : crc >> 1;
            }
        }

        return ~crc;
    }

    private static void ShouldBeA256SquareWebp(ImageProcessingResult result)
    {
        result.Rejection.ShouldBeNull();
        result.ContentType.ShouldBe("image/webp");
        result.Extension.ShouldBe("webp");
        var content = result.Content.ShouldNotBeNull();
        using var data = SKData.CreateCopy(content);
        using var codec = SKCodec.Create(data).ShouldNotBeNull();
        codec.EncodedFormat.ShouldBe(SKEncodedImageFormat.Webp);
        codec.Info.Width.ShouldBe(ImageLimits.AvatarSize);
        codec.Info.Height.ShouldBe(ImageLimits.AvatarSize);
    }

    private static SKColor PixelOf(byte[] webp, int x, int y)
    {
        using var bitmap = SKBitmap.Decode(webp);
        return bitmap.GetPixel(x, y);
    }

    private static bool IsRedish(SKColor c) => c.Red > 200 && c.Green < 70 && c.Blue < 70;

    private static bool IsBluish(SKColor c) => c.Blue > 200 && c.Red < 70 && c.Green < 70;

    // ---------------------------------------------------------------- accepted formats

    [Fact]
    public async Task AJpeg_BecomesA256SquareWebp()
    {
        using var source = LeftRedRightBlue(400, 300);

        ShouldBeA256SquareWebp(await ProcessAsync(Encode(source, SKEncodedImageFormat.Jpeg)));
    }

    [Fact]
    public async Task APng_BecomesA256SquareWebp()
    {
        using var source = LeftRedRightBlue(300, 300);

        ShouldBeA256SquareWebp(await ProcessAsync(Encode(source, SKEncodedImageFormat.Png)));
    }

    [Fact]
    public async Task AWebp_BecomesA256SquareWebp()
    {
        using var source = LeftRedRightBlue(500, 500);

        ShouldBeA256SquareWebp(await ProcessAsync(Encode(source, SKEncodedImageFormat.Webp)));
    }

    [Fact]
    public async Task ATinyImage_IsScaledUpToTheSquare()
    {
        using var source = LeftRedRightBlue(32, 32);

        ShouldBeA256SquareWebp(await ProcessAsync(Encode(source, SKEncodedImageFormat.Png)));
    }

    [Theory]
    [InlineData(600, 200)]   // wide
    [InlineData(200, 600)]   // tall
    public async Task ANonSquareImage_IsCentreCropped_NotStretched(int width, int height)
    {
        using var source = new SKBitmap(width, height);
        using (var canvas = new SKCanvas(source))
        {
            canvas.Clear(SKColors.Blue); // the outer thirds
            using var red = new SKPaint { Color = SKColors.Red };
            var side = Math.Min(width, height);
            canvas.DrawRect((width - side) / 2f, (height - side) / 2f, side, side, red); // the central square
        }

        var result = await ProcessAsync(Encode(source, SKEncodedImageFormat.Png));

        ShouldBeA256SquareWebp(result);
        IsRedish(PixelOf(result.Content!, 5, 5)).ShouldBeTrue("the corner of the crop is still the central red square");
        IsRedish(PixelOf(result.Content!, 250, 250)).ShouldBeTrue();
    }

    [Theory]
    [InlineData(1, 1)]
    [InlineData(2, 2)]
    [InlineData(3, 7)]
    [InlineData(16, 16)]
    [InlineData(255, 255)]
    [InlineData(256, 256)]
    [InlineData(257, 257)]
    public async Task VerySmallAndAroundTheTargetSizes_AreAccepted(int width, int height)
    {
        using var source = LeftRedRightBlue(width, height);

        ShouldBeA256SquareWebp(await ProcessAsync(Encode(source, SKEncodedImageFormat.Png)));
    }

    [Fact]
    public async Task ThePopular1x1PngOfTheBrowserSpecs_IsAccepted()
    {
        var png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==");

        ShouldBeA256SquareWebp(await ProcessAsync(png));
    }

    // ---------------------------------------------------------------- EXIF

    [Fact]
    public async Task AnExifRotatedJpeg_ComesOutUpright_AsA256SquareWebp_WithoutExif()
    {
        // Pixels: left half red, right half blue, 400 x 200. EXIF orientation 6 = "rotate 90 degrees clockwise to display":
        // upright, the red half is on TOP and the blue half at the BOTTOM.
        using var source = LeftRedRightBlue(400, 200);
        var jpeg = WithExifOrientation(Encode(source, SKEncodedImageFormat.Jpeg), orientation: 6);
        Encoding.Latin1.GetString(jpeg).ShouldContain("Exif", Case.Sensitive); // the input really carries EXIF
        using (var data = SKData.CreateCopy(jpeg))
        using (var codec = SKCodec.Create(data).ShouldNotBeNull())
        {
            codec.EncodedOrigin.ShouldBe(SKEncodedOrigin.RightTop); // and Skia reads it
        }

        var result = await ProcessAsync(jpeg);

        ShouldBeA256SquareWebp(result);
        IsRedish(PixelOf(result.Content!, 128, 30)).ShouldBeTrue("the top of the upright image is red");
        IsBluish(PixelOf(result.Content!, 128, 226)).ShouldBeTrue("the bottom of the upright image is blue");

        var text = Encoding.Latin1.GetString(result.Content!);
        text.ShouldNotContain("EXIF", Case.Sensitive);
        text.ShouldNotContain("Exif", Case.Sensitive);
        text.ShouldNotContain("XMP", Case.Sensitive);
        text.ShouldNotContain("ICCP", Case.Sensitive);
        using var output = SKData.CreateCopy(result.Content!);
        using var outputCodec = SKCodec.Create(output).ShouldNotBeNull();
        outputCodec.EncodedOrigin.ShouldBe(SKEncodedOrigin.TopLeft, "the output has no orientation tag left");
    }

    [Fact]
    public async Task WithoutExif_TheImageIsNotRotated()
    {
        using var source = LeftRedRightBlue(200, 200);

        var result = await ProcessAsync(Encode(source, SKEncodedImageFormat.Jpeg));

        IsRedish(PixelOf(result.Content!, 30, 128)).ShouldBeTrue("left stays left");
        IsBluish(PixelOf(result.Content!, 226, 128)).ShouldBeTrue("right stays right");
    }

    // ---------------------------------------------------------------- refusals

    [Fact]
    public async Task AGif_IsUnsupported_WhateverItIsCalled()
    {
        byte[] gif = [.. "GIF89a"u8, 0x01, 0x00, 0x01, 0x00, 0x80, 0x00, 0x00, 0xFF, 0xFF, 0xFF, 0x00, 0x00, 0x00, 0x3B];

        var result = await ProcessAsync(gif);

        result.Rejection.ShouldBe(ImageRejection.UnsupportedType);
        result.Content.ShouldBeNull();
    }

    [Theory]
    [InlineData("<?xml version=\"1.0\"?><svg xmlns=\"http://www.w3.org/2000/svg\"/>")]
    [InlineData("<html><script>alert(1)</script></html>")]
    [InlineData("MZ\u0090\u0000\u0003\u0000\u0000\u0000")]            // a Windows executable
    [InlineData("%PDF-1.7")]
    [InlineData("BM")]                                               // a bitmap
    [InlineData("RIFF\u0000\u0000\u0000\u0000WAVEfmt ")]             // RIFF, but not WEBP
    public async Task OtherFormats_AreUnsupported(string content) =>
        (await ProcessAsync(Encoding.Latin1.GetBytes(content))).Rejection.ShouldBe(ImageRejection.UnsupportedType);

    [Fact]
    public async Task AnEmptyUpload_IsEmpty() =>
        (await ProcessAsync([])).Rejection.ShouldBe(ImageRejection.Empty);

    [Fact]
    public async Task OverFiveMegabytes_IsTooLarge_BeforeAnythingElseIsLooked_At()
    {
        // Not even an image: the size check comes first.
        var bytes = new byte[ImageLimits.MaxUploadBytes + 1];

        (await ProcessAsync(bytes)).Rejection.ShouldBe(ImageRejection.TooLarge);
    }

    [Fact]
    public async Task ExactlyFiveMegabytes_IsNotTooLarge()
    {
        byte[] bytes = [.. new byte[ImageLimits.MaxUploadBytes]];
        bytes[0] = 0xFF;
        bytes[1] = 0xD8;
        bytes[2] = 0xFF; // JPEG signature, garbage after it

        (await ProcessAsync(bytes)).Rejection.ShouldBe(ImageRejection.Invalid);
    }

    [Fact]
    public async Task ALyingStreamLength_CannotMakeItReadMoreThanTheCap()
    {
        await using var endless = new EndlessStream();

        var result = await Processor.ProcessAvatarAsync(endless, TestContext.Current.CancellationToken);

        result.Rejection.ShouldBe(ImageRejection.TooLarge);
        endless.BytesRead.ShouldBeLessThan(ImageLimits.MaxUploadBytes + (1024 * 1024), "the read stops just after the cap");
    }

    [Theory]
    [InlineData(new byte[] { 0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x10, 0x4A, 0x46, 0x49, 0x46, 0x00 })]   // a truncated JPEG
    [InlineData(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0x00, 0x00 })]         // a PNG signature and nothing else
    [InlineData(new byte[] { 0xFF, 0xD8, 0xFF })]
    public async Task ASignatureWithoutAnImage_IsInvalid(byte[] bytes) =>
        (await ProcessAsync(bytes)).Rejection.ShouldBe(ImageRejection.Invalid);

    [Fact]
    public async Task ARiffWebpHeaderWithGarbage_IsInvalid()
    {
        byte[] bytes = [.. "RIFF"u8, 0x10, 0x00, 0x00, 0x00, .. "WEBP"u8, .. "garbage-garbage"u8];

        (await ProcessAsync(bytes)).Rejection.ShouldBe(ImageRejection.Invalid);
    }

    // ---------------------------------------------------------------- the pixel cap

    [Fact]
    public async Task TheGeneratedPng_IsAValidImage_SoTheNextTestsProveThePixelCap()
    {
        var png = BlankPng(1000, 1000);

        png.Length.ShouldBeLessThan(100_000);
        ShouldBeA256SquareWebp(await ProcessAsync(png));
    }

    [Fact]
    public async Task AHeaderClaimingMoreThanFiftyMegapixels_IsInvalid_WithoutDecodingIt()
    {
        var png = BlankPng(8000, 8000); // 64 MP in a few KB: a decompression bomb

        ((long)8000 * 8000).ShouldBeGreaterThan(ImageLimits.MaxPixels);
        ((long)png.Length).ShouldBeLessThan(ImageLimits.MaxUploadBytes);
        (await ProcessAsync(png)).Rejection.ShouldBe(ImageRejection.Invalid);
    }

    [Fact]
    public async Task APngThatIsBigButUnderTheFiftyMegapixelCap_IsStillRefused_BecauseItCannotBeScaledWhileDecoding()
    {
        var png = BlankPng(5000, 5000); // 25 MP

        (await ProcessAsync(png)).Rejection.ShouldBe(ImageRejection.Invalid);
    }

    [Fact]
    public void TheLimits_AreTheDocumentedOnes()
    {
        ImageLimits.MaxUploadBytes.ShouldBe(5 * 1024 * 1024);
        ImageLimits.AvatarSize.ShouldBe(256);
        ImageLimits.MaxPixels.ShouldBe(50_000_000);
    }

    // ---------------------------------------------------------------- the signature gate

    [Theory]
    [InlineData(new byte[] { 0xFF, 0xD8, 0xFF, 0xE0 }, true)]
    [InlineData(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0x00 }, true)]
    [InlineData(new byte[] { 0x89, 0x50, 0x4E, 0x47 }, false)]
    [InlineData(new byte[] { 0x47, 0x49, 0x46, 0x38, 0x39, 0x61 }, false)]
    [InlineData(new byte[] { }, false)]
    public void HasKnownSignature_RecognisesJpegAndPng(byte[] bytes, bool expected) =>
        SkiaImageProcessor.HasKnownSignature(bytes).ShouldBe(expected);

    [Fact]
    public void HasKnownSignature_NeedsBothRiffAndWebp()
    {
        SkiaImageProcessor.HasKnownSignature([.. "RIFF"u8, 1, 2, 3, 4, .. "WEBP"u8]).ShouldBeTrue();
        SkiaImageProcessor.HasKnownSignature([.. "RIFF"u8, 1, 2, 3, 4, .. "WAVE"u8]).ShouldBeFalse();
        SkiaImageProcessor.HasKnownSignature([.. "RIFF"u8, 1, 2, 3, 4, .. "WEB"u8]).ShouldBeFalse();
    }

    /// <summary>A stream that never ends (and reports no length), to prove the read is capped.</summary>
    private sealed class EndlessStream : Stream
    {
        public long BytesRead { get; private set; }

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override int Read(byte[] buffer, int offset, int count)
        {
            Array.Fill(buffer, (byte)0x41, offset, count);
            BytesRead += count;
            return count;
        }

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            buffer.Span.Fill(0x41);
            BytesRead += buffer.Length;
            return ValueTask.FromResult(buffer.Length);
        }

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
