using System.IO.Compression;

namespace FridgeFork.Application.Translation.Ai.Routing.Testing;

/// <summary>
/// A small synthetic "fridge" picture (flat coloured shapes on shelves) drawn in code and encoded as a PNG. It contains no
/// photo of a person or a home. It proves that the model accepts image input and answers in the strict schema; it is not a
/// recognition-quality test.
/// </summary>
public static class AiCanaryImage
{
    public const string ContentType = "image/png";
    private const int Width = 240;
    private const int Height = 160;

    private static readonly Lazy<byte[]> Png = new(Build);

    public static ReadOnlyMemory<byte> Bytes => Png.Value;

    private static byte[] Build()
    {
        var pixels = new byte[Width * Height * 3];
        Fill(pixels, 0, 0, Width, Height, (232, 240, 244));

        // Three shelves.
        foreach (var y in new[] { 52, 104, 154 })
        {
            Fill(pixels, 6, y, Width - 12, 4, (150, 160, 168));
        }

        // Top shelf: a milk carton and an egg box.
        Fill(pixels, 20, 10, 30, 42, (250, 250, 250));
        Fill(pixels, 20, 10, 30, 12, (70, 120, 200));
        Fill(pixels, 70, 34, 56, 18, (222, 200, 160));

        // Middle shelf: a cucumber, a lemon and a tomato.
        Fill(pixels, 20, 84, 70, 18, (60, 140, 70));
        Ellipse(pixels, 120, 90, 18, 12, (245, 220, 60));
        Ellipse(pixels, 168, 88, 14, 14, (210, 50, 40));

        // Bottom shelf: a carrot bunch and a green pepper.
        Fill(pixels, 24, 128, 60, 10, (235, 130, 40));
        Fill(pixels, 24, 138, 50, 10, (235, 130, 40));
        Ellipse(pixels, 130, 134, 14, 16, (70, 160, 60));

        return Encode(pixels);
    }

    private static void Fill(byte[] pixels, int x0, int y0, int w, int h, (int R, int G, int B) color)
    {
        for (var y = Math.Max(0, y0); y < Math.Min(Height, y0 + h); y++)
        {
            for (var x = Math.Max(0, x0); x < Math.Min(Width, x0 + w); x++)
            {
                Set(pixels, x, y, color);
            }
        }
    }

    private static void Ellipse(byte[] pixels, int cx, int cy, int rx, int ry, (int R, int G, int B) color)
    {
        for (var y = cy - ry; y <= cy + ry; y++)
        {
            for (var x = cx - rx; x <= cx + rx; x++)
            {
                var dx = (x - cx) / (double)rx;
                var dy = (y - cy) / (double)ry;
                if (dx * dx + dy * dy <= 1d && x is >= 0 and < Width && y is >= 0 and < Height)
                {
                    Set(pixels, x, y, color);
                }
            }
        }
    }

    private static void Set(byte[] pixels, int x, int y, (int R, int G, int B) color)
    {
        var index = ((y * Width) + x) * 3;
        pixels[index] = (byte)color.R;
        pixels[index + 1] = (byte)color.G;
        pixels[index + 2] = (byte)color.B;
    }

    private static byte[] Encode(byte[] pixels)
    {
        using var raw = new MemoryStream();
        for (var y = 0; y < Height; y++)
        {
            raw.WriteByte(0); // filter: none
            raw.Write(pixels, y * Width * 3, Width * 3);
        }

        byte[] compressed;
        using (var buffer = new MemoryStream())
        {
            using (var zlib = new ZLibStream(buffer, CompressionLevel.Optimal, leaveOpen: true))
            {
                zlib.Write(raw.GetBuffer(), 0, (int)raw.Length);
            }

            compressed = buffer.ToArray();
        }

        using var png = new MemoryStream();
        png.Write([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);

        var header = new byte[13];
        WriteInt(header, 0, Width);
        WriteInt(header, 4, Height);
        header[8] = 8; // bit depth
        header[9] = 2; // colour type: RGB
        WriteChunk(png, "IHDR"u8, header);
        WriteChunk(png, "IDAT"u8, compressed);
        WriteChunk(png, "IEND"u8, []);
        return png.ToArray();
    }

    private static void WriteChunk(Stream stream, ReadOnlySpan<byte> type, byte[] data)
    {
        var length = new byte[4];
        WriteInt(length, 0, data.Length);
        stream.Write(length);
        stream.Write(type);
        stream.Write(data);

        var crc = Crc32(type, data);
        var crcBytes = new byte[4];
        WriteInt(crcBytes, 0, unchecked((int)crc));
        stream.Write(crcBytes);
    }

    private static void WriteInt(byte[] target, int offset, int value)
    {
        target[offset] = (byte)(value >> 24);
        target[offset + 1] = (byte)(value >> 16);
        target[offset + 2] = (byte)(value >> 8);
        target[offset + 3] = (byte)value;
    }

    private static uint Crc32(ReadOnlySpan<byte> type, byte[] data)
    {
        var crc = 0xFFFFFFFFu;
        foreach (var b in type)
        {
            crc = Step(crc, b);
        }

        foreach (var b in data)
        {
            crc = Step(crc, b);
        }

        return crc ^ 0xFFFFFFFFu;
    }

    private static uint Step(uint crc, byte b)
    {
        crc ^= b;
        for (var bit = 0; bit < 8; bit++)
        {
            crc = (crc & 1) != 0 ? (crc >> 1) ^ 0xEDB88320u : crc >> 1;
        }

        return crc;
    }
}
