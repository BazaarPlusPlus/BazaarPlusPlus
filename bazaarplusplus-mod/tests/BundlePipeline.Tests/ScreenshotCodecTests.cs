using System.Buffers.Binary;
using System.IO.Compression;
using BazaarPlusPlus.Game.BundlePipeline;
using BazaarPlusPlus.Game.Screenshots;
using BazaarPlusPlus.ModApi.Bundle;
using BazaarPlusPlus.TestSupport;
using Xunit;

public sealed class ScreenshotCodecTests : IDisposable
{
    private readonly string path = Path.GetTempFileName();

    public void Dispose() => File.Delete(path);

    [Fact]
    public void OddFramebufferDropsAlphaAndRejectsIncompletePixels()
    {
        byte[] rgba = new byte[7 * 5 * 4];
        new Random(42).NextBytes(rgba);
        ScreenshotPngWriter.WriteOpaquePngAtomically(path, rgba, 7, 5);
        var result = ScreenshotPng.Read(path);
        Assert.Equal((7, 5), (result.Width, result.Height));
        Assert.Equal(rgba.Where((_, i) => i % 4 != 3), result.Pixels);
        using var output = new MemoryStream();
        Assert.Throws<ArgumentOutOfRangeException>(() => ScreenshotPng.Write(output, rgba, 0, 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => ScreenshotPng.Write(output, rgba, 1, -1));
        Assert.Throws<ArgumentException>(() => ScreenshotPng.Write(output, rgba[..^1], 7, 5));
    }

    [Theory]
    [InlineData(0, 1)]
    [InlineData(2, 3)]
    [InlineData(4, 2)]
    [InlineData(6, 4)]
    public void ReadsAllFiltersAcrossSplitIdat(byte type, int channels)
    {
        // Precomputed filtered rows. The last row uses left, above and upper-left predictors.
        byte[][] planes =
        [
            Convert.FromHexString("25ef97cd765bb528789e9f54a2c6f3ace2258bf2483bfcc7c0"),
            Convert.FromHexString("07852f932015e61e8251fff6ff161ff229ec76e5822b041caa"),
            Convert.FromHexString("aacf561101ebe30face6ed86c7e8e2cf3f55a0e6f5a9ef2b6d"),
            Convert.FromHexString("7c6ecadb7192d0f0cef073a4c3b4afc1a8ab3143fe7374255b"),
        ];
        byte[][] deltas =
        [
            Convert.FromHexString("25ef97cd765b5a735026449f7a4e555d626316339c8fd7cbce"),
            Convert.FromHexString("07852f932015d13864cfea10e194ce733558f59b9002181834"),
            Convert.FromHexString("aacf561101ebf82c9d3a02a3b83cfc5995d20225266a463ccd"),
            Convert.FromHexString("7c6ecadb71923e20de22e1d4d3e6bf88f6f682d33d7501f42a"),
        ];
        using var rows = new MemoryStream();
        using var expected = new MemoryStream();
        for (byte filter = 0; filter < 5; filter++)
        {
            rows.WriteByte(filter);
            for (int x = 0; x < 5; x++)
            {
                int i = filter * 5 + x;
                for (int c = 0; c < channels; c++)
                    rows.WriteByte(deltas[c][i]);
                for (int c = 0; c < 3; c++)
                    expected.WriteByte(planes[channels < 3 ? 0 : c][i]);
            }
        }
        File.WriteAllBytes(path, Png(5, 5, type, rows.ToArray()));
        Assert.Equal(expected.ToArray(), ScreenshotPng.Read(path).Pixels);
    }

    [Fact]
    public void PaletteIndicesExpandToRgb()
    {
        File.WriteAllBytes(path, Png(3, 1, 3, [0, 2, 0, 1]));
        Assert.Equal(
            new byte[] { 0, 0, 255, 255, 0, 0, 0, 255, 0 },
            ScreenshotPng.Read(path).Pixels
        );
    }

    [Fact]
    public async Task RejectsInvalidScreenshots()
    {
        var valid = Png(1, 1, 0, [0, 42]);
        var corrupt = (byte[])valid.Clone();
        corrupt[29] ^= 1;
        foreach (
            byte[] invalid in new byte[][]
            {
                [],
                [255, 216, 255, 217],
                valid[..^1],
                valid[..36],
                corrupt,
                Png(16385, 1, 0, [0, 1]),
                Png(10000, 10000, 0, [0, 1]),
                Png(1, 1, 0, [5, 42]),
                Png(1, 1, 3, [0, 3]),
                Png(1, 1, 0, [0]),
                Png(1, 1, 0, new byte[10000]),
                Png(1, 1, 1, [0, 0]),
            }
        )
        {
            File.WriteAllBytes(path, invalid);
            Assert.Null(await new BundleScreenshotEncoder().EncodeAsync(path, 0, default));
        }
        File.Delete(path);
        Assert.Null(await new BundleScreenshotEncoder().EncodeAsync(path, 0, default));
    }

    [Fact]
    public async Task ResizesOddEdgesAndPreservesCaptureTime()
    {
        ScreenshotPngWriter.WriteOpaquePngAtomically(path, Pattern(2001, 37, 4), 2001, 37);
        var result = await new BundleScreenshotEncoder().EncodeAsync(path, 123, default);
        Assert.NotNull(result);
        var decoded = BaselineJpegReader.Decode(result.Bytes.ToArray());
        Assert.Equal((1920, 36), (decoded.Width, decoded.Height));
        CheckPattern(decoded.Width, decoded.Height, (x, y) => decoded[x, y]);
        Assert.Equal(123, result.CapturedAtMs);
        Assert.Equal(90, result.Quality);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            new BundleScreenshotEncoder().EncodeAsync(path, 0, new CancellationToken(true))
        );
    }

    private static byte[] Pattern(int w, int h, int channels)
    {
        var pixels = new byte[w * h * channels];
        for (int y = 0; y < h; y++)
        for (int x = 0; x < w; x++)
        {
            int i = (y * w + x) * channels;
            pixels[i] = (byte)(x < w / 2 ? 0 : 255);
            pixels[i + 1] = (byte)(y < h / 2 ? 48 : 192);
            pixels[i + 2] = (byte)(32 + 192 * x / w);
        }
        return pixels;
    }

    private static void CheckPattern(int w, int h, Func<int, int, (byte R, byte G, byte B)> pixel)
    {
        foreach (int y in new[] { h / 4, 3 * h / 4 })
        {
            int last = -1;
            foreach (int x in new[] { w / 8, w / 4, 3 * w / 8, 5 * w / 8, 3 * w / 4, 7 * w / 8 })
            {
                var samples =
                    from dx in Enumerable.Range(-2, 5)
                    from dy in Enumerable.Range(-2, 5)
                    select pixel(x + dx, y + dy);
                var block = samples.ToArray();
                Assert.InRange(
                    Math.Abs(block.Average(p => (double)p.R) - (x < w / 2 ? 0 : 255)),
                    0,
                    8
                );
                Assert.InRange(
                    Math.Abs(block.Average(p => (double)p.G) - (y < h / 2 ? 48 : 192)),
                    0,
                    8
                );
                Assert.InRange(
                    Math.Abs(block.Average(p => (double)p.B) - (32 + 192 * x / w)),
                    0,
                    8
                );
                Assert.True(pixel(x, y).B > last);
                last = pixel(x, y).B;
            }
        }
    }

    [Fact]
    public void BicubicFitPreservesFieldsAndClampsBothSidesOfStep()
    {
        var image = BicubicResize.Fit(
            new RgbImage(2560, 1440, Pattern(2560, 1440, 3)),
            1920,
            default
        );
        Assert.Equal((1920, 1080), (image.Width, image.Height));
        CheckPattern(
            1920,
            1080,
            (x, y) =>
            {
                int i = 3 * (y * 1920 + x);
                return (image.Pixels[i], image.Pixels[i + 1], image.Pixels[i + 2]);
            }
        );
        for (int x = 0; x < 1920; x++)
        {
            Assert.Equal(48, image.Pixels[x * 3 + 1]);
            if (Math.Abs(x - 959.5) > 1)
                Assert.Equal(x < 960 ? 0 : 255, image.Pixels[x * 3]);
        }
    }

    [Fact]
    public async Task NoisyImageRetriesQualityBeforeShrinking()
    {
        var rgba = new byte[1440 * 960 * 4];
        new Random(123).NextBytes(rgba);
        ScreenshotPngWriter.WriteOpaquePngAtomically(path, rgba, 1440, 960);
        var result = await new BundleScreenshotEncoder().EncodeAsync(path, 0, default);
        Assert.NotNull(result);
        Assert.Equal((1440, 960), (result.Width, result.Height));
        Assert.True(result.Quality < 90);
        Assert.InRange(result.Bytes.Length, 1, BundleLimitsV6.MaxScreenshotBytes);
    }

    // Independent fixture writer using the test runtime's zlib framing.
    private static byte[] Png(int width, int height, byte type, byte[] rows)
    {
        using var file = new MemoryStream();
        file.Write([137, 80, 78, 71, 13, 10, 26, 10]);
        void Chunk(string name, byte[] data)
        {
            Span<byte> word = stackalloc byte[4];
            BinaryPrimitives.WriteInt32BigEndian(word, data.Length);
            file.Write(word);
            uint crc = uint.MaxValue;
            foreach (byte b in System.Text.Encoding.ASCII.GetBytes(name).Concat(data))
            {
                file.WriteByte(b);
                crc ^= b;
                for (int bit = 0; bit < 8; bit++)
                    crc = (crc >> 1) ^ ((crc & 1) == 1 ? 0xedb88320u : 0);
            }
            BinaryPrimitives.WriteUInt32BigEndian(word, ~crc);
            file.Write(word);
        }
        byte[] header = new byte[13];
        BinaryPrimitives.WriteInt32BigEndian(header, width);
        BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(4), height);
        header[8] = 8;
        header[9] = type;
        Chunk("IHDR", header);
        if (type == 3)
            Chunk("PLTE", [255, 0, 0, 0, 255, 0, 0, 0, 255]);
        using var compressed = new MemoryStream();
        using (var zlib = new ZLibStream(compressed, CompressionMode.Compress, true))
            zlib.Write(rows);
        var bytes = compressed.ToArray();
        Chunk("tEXt", "Title\0Test"u8.ToArray());
        Chunk("IDAT", bytes[..3]);
        Chunk("IDAT", bytes[3..]);
        Chunk("IEND", []);
        return file.ToArray();
    }
}
