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
    [InlineData(3, 1)]
    [InlineData(4, 2)]
    [InlineData(6, 4)]
    public void ReadsAllFiltersAcrossSplitIdat(byte type, int channels)
    {
        // Each row is [0, 1, 2] repeated per channel. The previous row is identical,
        // so Paeth chooses above and Average predicts one less for nonzero samples.
        using var rows = new MemoryStream();
        foreach (byte filter in new byte[] { 0, 1, 2, 3, 4 })
        {
            rows.WriteByte(filter);
            for (byte x = 0; x < 3; x++)
            for (int c = 0; c < channels; c++)
                rows.WriteByte(
                    filter switch
                    {
                        0 => x,
                        1 or 3 when x > 0 => 1,
                        _ => 0,
                    }
                );
        }
        File.WriteAllBytes(path, Png(3, 5, type, rows.ToArray()));
        var result = ScreenshotPng.Read(path);
        byte[] line = type == 3 ? [255, 0, 0, 0, 255, 0, 0, 0, 255] : [0, 0, 0, 1, 1, 1, 2, 2, 2];
        Assert.Equal(Enumerable.Repeat(line, 5).SelectMany(x => x), result.Pixels);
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
        ScreenshotPngWriter.WriteOpaquePngAtomically(path, new byte[2001 * 37 * 4], 2001, 37);
        var result = await new BundleScreenshotEncoder().EncodeAsync(path, 123, default);
        Assert.NotNull(result);
        var decoded = BaselineJpegReader.Decode(result.Bytes.ToArray());
        Assert.Equal((1920, 36), (decoded.Width, decoded.Height));
        Assert.Equal(123, result.CapturedAtMs);
        Assert.Equal(90, result.Quality);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            new BundleScreenshotEncoder().EncodeAsync(path, 0, new CancellationToken(true))
        );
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
        Chunk("IDAT", bytes[..3]);
        Chunk("IDAT", bytes[3..]);
        Chunk("IEND", []);
        return file.ToArray();
    }
}
