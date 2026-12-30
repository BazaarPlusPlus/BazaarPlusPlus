using System.Buffers.Binary;
using System.IO.Compression;

namespace BazaarPlusPlus.Game.Screenshots;

internal sealed record RgbImage(int Width, int Height, byte[] Pixels);

internal static class ScreenshotPng
{
    private static readonly byte[] Signature = [137, 80, 78, 71, 13, 10, 26, 10];
    private const uint Header = 0x49484452,
        Palette = 0x504C5445,
        Data = 0x49444154,
        End = 0x49454E44;
    private const int MaxFileBytes = 256 * 1024 * 1024;

    public static void Write(Stream output, byte[] rgba, int width, int height)
    {
        if (width <= 0)
            throw new ArgumentOutOfRangeException(nameof(width));
        if (height <= 0)
            throw new ArgumentOutOfRangeException(nameof(height));
        if (rgba.Length < checked(width * height * 4))
            throw new ArgumentException("Incomplete framebuffer.", nameof(rgba));
        output.Write(Signature);
        Span<byte> header = stackalloc byte[13];
        header.Clear();
        BinaryPrimitives.WriteInt32BigEndian(header, width);
        BinaryPrimitives.WriteInt32BigEndian(header[4..], height);
        header[8] = 8;
        header[9] = 2;
        WriteChunk(output, Header, header);

        using var compressed = new MemoryStream();
        compressed.WriteByte(0x78);
        compressed.WriteByte(0x9c);
        var adler = new Adler32();
        using (var deflate = new DeflateStream(compressed, CompressionLevel.Optimal, true))
        {
            var row = new byte[1 + width * 3];
            row[0] = 1; // Sub
            for (int y = 0; y < height; y++)
            {
                int src = y * width * 4;
                for (int x = 0; x < width; x++, src += 4)
                for (int c = 0; c < 3; c++)
                    row[1 + x * 3 + c] = unchecked(
                        (byte)(rgba[src + c] - (x == 0 ? 0 : rgba[src + c - 4]))
                    );
                adler.Update(row);
                deflate.Write(row, 0, row.Length);
            }
        }
        WriteUInt(compressed, adler.Value);
        WriteChunk(output, Data, compressed.GetBuffer().AsSpan(0, (int)compressed.Length));
        WriteChunk(output, End, default);
    }

    public static RgbImage Read(string path, CancellationToken token = default)
    {
        using var file = File.OpenRead(path);
        if (file.Length > MaxFileBytes)
            throw new InvalidDataException();
        var prefix = new byte[8];
        Fill(file, prefix);
        if (!prefix.AsSpan().SequenceEqual(Signature))
            throw new InvalidDataException();
        byte[]? header = null,
            palette = null;
        using var data = new MemoryStream();
        var crcBytes = new byte[4];
        while (true)
        {
            token.ThrowIfCancellationRequested();
            Fill(file, prefix);
            int length = BinaryPrimitives.ReadInt32BigEndian(prefix);
            uint type = BinaryPrimitives.ReadUInt32BigEndian(prefix.AsSpan(4));
            if (
                length < 0
                || length > file.Length - file.Position - 4
                || (header == null && type != Header)
            )
                throw new InvalidDataException();
            if ((type & 0x20000000) != 0) // ancillary chunk
            {
                file.Seek(length + 4L, SeekOrigin.Current);
                continue;
            }
            Span<byte> chunk;
            switch (type)
            {
                case Header when header == null && length == 13:
                    chunk = header = new byte[length];
                    break;
                case Palette
                    when data.Length == 0
                        && palette == null
                        && length is > 0 and <= 768
                        && length % 3 == 0:
                    chunk = palette = new byte[length];
                    break;
                case Data:
                    int offset = (int)data.Length;
                    data.SetLength(offset + length);
                    chunk = data.GetBuffer().AsSpan(offset, length);
                    break;
                case End when length == 0 && file.Position + 4 == file.Length:
                    chunk = default;
                    break;
                default:
                    throw new InvalidDataException();
            }
            Fill(file, chunk);
            Fill(file, crcBytes);
            if (Crc(prefix.AsSpan(4), chunk) != BinaryPrimitives.ReadUInt32BigEndian(crcBytes))
                throw new InvalidDataException();
            if (type == End)
                return Decode(header!, palette, data.GetBuffer(), (int)data.Length, token);
        }
    }

    private static RgbImage Decode(
        byte[] header,
        byte[]? palette,
        byte[] data,
        int length,
        CancellationToken token
    )
    {
        int width = BinaryPrimitives.ReadInt32BigEndian(header);
        int height = BinaryPrimitives.ReadInt32BigEndian(header.AsSpan(4));
        if (
            width is <= 0 or > 16384
            || height is <= 0 or > 16384
            || width * height > 64_000_000
            || header[8] != 8
            || header[10] != 0
            || header[11] != 0
            || header[12] != 0
        )
            throw new InvalidDataException();
        int channels = header[9] switch
        {
            0 => 1,
            2 => 3,
            3 when palette != null => 1,
            4 => 2,
            6 => 4,
            _ => throw new InvalidDataException(),
        };
        // RFC 1950: DEFLATE, at most a 32 KiB window, no preset dictionary.
        if (
            length < 8
            || (data[0] & 15) != 8
            || data[0] > 0x78
            || (data[1] & 32) != 0
            || (data[0] * 256 + data[1]) % 31 != 0
        )
            throw new InvalidDataException();
        using var compressed = new MemoryStream(data, 2, length - 6);
        using var inflate = new DeflateStream(compressed, CompressionMode.Decompress);
        var adler = new Adler32();
        var pixels = new byte[width * height * 3];
        // Never inflate more than two rows into scratch space, even for a corrupt stream.
        var row = new byte[1 + width * channels];
        var previous = new byte[row.Length];
        int dst = 0;
        for (int y = 0; y < height; y++)
        {
            token.ThrowIfCancellationRequested();
            Fill(inflate, row);
            adler.Update(row);
            for (int i = 1; i < row.Length; i++)
            {
                int left = i > channels ? row[i - channels] : 0;
                int above = previous[i];
                int predictor = row[0] switch
                {
                    0 => 0,
                    1 => left,
                    2 => above,
                    3 => (left + above) / 2,
                    4 => Paeth(left, above, i > channels ? previous[i - channels] : 0),
                    _ => throw new InvalidDataException(),
                };
                row[i] = unchecked((byte)(row[i] + predictor));
            }
            for (int i = 1; i < row.Length; i += channels)
            {
                if (header[9] == 3)
                {
                    int index = row[i] * 3;
                    if (index >= palette!.Length)
                        throw new InvalidDataException();
                    palette.AsSpan(index, 3).CopyTo(pixels.AsSpan(dst));
                }
                else
                {
                    pixels[dst] = row[i];
                    pixels[dst + 1] = channels < 3 ? row[i] : row[i + 1];
                    pixels[dst + 2] = channels < 3 ? row[i] : row[i + 2];
                }
                dst += 3;
            }
            (row, previous) = (previous, row);
        }
        if (
            inflate.ReadByte() != -1
            || adler.Value != BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(length - 4))
        )
            throw new InvalidDataException();
        return new(width, height, pixels);
    }

    private static int Paeth(int a, int b, int c)
    {
        int da = Math.Abs(b - c),
            db = Math.Abs(a - c),
            dc = Math.Abs(a + b - 2 * c);
        return da <= db && da <= dc ? a
            : db <= dc ? b
            : c;
    }

    private static void Fill(Stream stream, Span<byte> bytes)
    {
        while (!bytes.IsEmpty)
        {
            int read = stream.Read(bytes);
            if (read == 0)
                throw new EndOfStreamException();
            bytes = bytes[read..];
        }
    }

    private static void WriteChunk(Stream stream, uint type, ReadOnlySpan<byte> data)
    {
        WriteUInt(stream, (uint)data.Length);
        Span<byte> name = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(name, type);
        stream.Write(name);
        stream.Write(data);
        WriteUInt(stream, Crc(name, data));
    }

    private static void WriteUInt(Stream stream, uint value)
    {
        Span<byte> bytes = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(bytes, value);
        stream.Write(bytes);
    }

    private static readonly uint[] CrcTable = Enumerable
        .Range(0, 256)
        .Select(i =>
        {
            uint n = (uint)i;
            for (int bit = 0; bit < 8; bit++)
                n = (n >> 1) ^ ((n & 1) == 0 ? 0 : 0xedb88320u);
            return n;
        })
        .ToArray();

    private static uint Crc(ReadOnlySpan<byte> name, ReadOnlySpan<byte> data)
    {
        uint crc = uint.MaxValue;
        foreach (byte b in name)
            crc = CrcTable[(crc ^ b) & 255] ^ (crc >> 8);
        foreach (byte b in data)
            crc = CrcTable[(crc ^ b) & 255] ^ (crc >> 8);
        return ~crc;
    }

    private sealed class Adler32
    {
        private uint a = 1,
            b;
        public uint Value => (b << 16) | a;

        public void Update(ReadOnlySpan<byte> bytes)
        {
            foreach (byte value in bytes)
            {
                a = (a + value) % 65521;
                b = (b + a) % 65521;
            }
        }
    }
}
