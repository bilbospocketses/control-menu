using System.Buffers.Binary;
using System.IO.Compression;

namespace ControlMenu.Tests.Modules.Imaging;

/// <summary>
/// Makes the source pictures of the tests: plain PNGs, 8 bits, always with an alpha channel.
/// Written here byte by byte, so that a test needs a picture library only when the code it tests
/// does.
/// </summary>
internal static class TestImages
{
    public readonly record struct Color(byte Red, byte Green, byte Blue, byte Alpha = 255)
    {
        public static readonly Color White = new(255, 255, 255);
        public static readonly Color Black = new(0, 0, 0);
        public static readonly Color PureRed = new(255, 0, 0);
        public static readonly Color PureBlue = new(0, 0, 255);
    }

    /// <summary>
    /// A <paramref name="w"/>x<paramref name="h"/> PNG filled with a single semi-transparent
    /// orange, so that HasAlpha-dependent assertions have something to assert against.
    /// </summary>
    public static byte[] CreatePng(int w, int h) => CreatePng(w, h, (_, _) => new Color(0xFF, 0x80, 0x00, 0x80));

    /// <summary>A PNG whose pixels come from <paramref name="pixel"/>, given x and y.</summary>
    public static byte[] CreatePng(int w, int h, Func<int, int, Color> pixel)
    {
        // Each row starts with its filter, 0 for none.
        var rows = new byte[h * (1 + w * 4)];
        var i = 0;
        for (var y = 0; y < h; y++)
        {
            rows[i++] = 0;
            for (var x = 0; x < w; x++)
            {
                var c = pixel(x, y);
                rows[i++] = c.Red;
                rows[i++] = c.Green;
                rows[i++] = c.Blue;
                rows[i++] = c.Alpha;
            }
        }

        var header = new byte[13];
        BinaryPrimitives.WriteInt32BigEndian(header, w);
        BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(4), h);
        header[8] = 8; // bits per channel
        header[9] = 6; // red, green, blue, alpha

        using var packed = new MemoryStream();
        using (var zlib = new ZLibStream(packed, CompressionLevel.Fastest, leaveOpen: true))
            zlib.Write(rows);

        using var png = new MemoryStream();
        png.Write([0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A]);
        WriteChunk(png, "IHDR"u8, header);
        WriteChunk(png, "IDAT"u8, packed.ToArray());
        WriteChunk(png, "IEND"u8, []);
        return png.ToArray();
    }

    private static void WriteChunk(MemoryStream png, ReadOnlySpan<byte> type, byte[] data)
    {
        Span<byte> number = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(number, data.Length);
        png.Write(number);
        png.Write(type);
        png.Write(data);
        BinaryPrimitives.WriteUInt32BigEndian(number, Crc32([.. type, .. data]));
        png.Write(number);
    }

    private static uint Crc32(byte[] bytes)
    {
        var crc = 0xFFFFFFFFu;
        foreach (var b in bytes)
        {
            crc ^= b;
            for (var bit = 0; bit < 8; bit++)
                crc = (crc & 1) != 0 ? (crc >> 1) ^ 0xEDB88320u : crc >> 1;
        }
        return ~crc;
    }
}
