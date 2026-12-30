using System.Buffers.Binary;

namespace BazaarPlusPlus.TestSupport;

// Test-only reader for a single 4:2:0 baseline scan. Use the tables in the file
// and a direct inverse cosine sum, independent of the encoder's transform.
internal sealed class BaselineJpegReader(byte[] bytes)
{
    private readonly Dictionary<int, byte[]> quantizers = new();
    private readonly Dictionary<int, Dictionary<int, int>> tables = new();
    private int offset,
        bits,
        remaining;
    private (byte R, byte G, byte B)[] pixels = [];
    public int Width { get; private set; }
    public int Height { get; private set; }
    public (byte R, byte G, byte B) this[int x, int y] => pixels[y * Width + x];

    public static BaselineJpegReader Decode(byte[] bytes)
    {
        var reader = new BaselineJpegReader(bytes);
        reader.Read();
        return reader;
    }

    private int Word()
    {
        int value = BinaryPrimitives.ReadUInt16BigEndian(bytes.AsSpan(offset));
        offset += 2;
        return value;
    }

    private void Read()
    {
        if (Word() != 0xffd8)
            throw new InvalidDataException();
        while (true)
        {
            int marker = Word();
            int end = offset + Word();
            switch (marker)
            {
                case 0xffdb:
                    while (offset < end)
                    {
                        int id = bytes[offset++];
                        quantizers[id] = bytes[offset..(offset + 64)];
                        offset += 64;
                    }
                    break;
                case 0xffc4:
                    while (offset < end)
                        ReadTable();
                    break;
                case 0xffc0:
                    if (bytes[offset++] != 8)
                        throw new InvalidDataException();
                    Height = Word();
                    Width = Word();
                    if (
                        !bytes
                            .AsSpan(offset, end - offset)
                            .SequenceEqual(new byte[] { 3, 1, 0x22, 0, 2, 0x11, 1, 3, 0x11, 1 })
                    )
                        throw new InvalidDataException();
                    break;
                case 0xffda:
                    if (
                        !bytes
                            .AsSpan(offset, end - offset)
                            .SequenceEqual(new byte[] { 3, 1, 0, 2, 0x11, 3, 0x11, 0, 63, 0 })
                    )
                        throw new InvalidDataException();
                    offset = end;
                    Scan();
                    if (Word() != 0xffd9 || offset != bytes.Length)
                        throw new InvalidDataException();
                    return;
                case 0xffe0:
                    if (!bytes.AsSpan(offset, 5).SequenceEqual("JFIF\0"u8))
                        throw new InvalidDataException();
                    break;
                default:
                    throw new InvalidDataException();
            }
            offset = end;
        }
    }

    private void ReadTable()
    {
        var table = new Dictionary<int, int>();
        tables.Add(bytes[offset++], table);
        var counts = bytes.AsSpan(offset, 16);
        offset += 16;
        int prefix = 1; // Leading one preserves code length.
        foreach (int count in counts)
        {
            prefix *= 2;
            for (int i = 0; i < count; i++)
                table.Add(prefix++, bytes[offset++]);
        }
    }

    private int Bit()
    {
        if (remaining == 0)
        {
            bits = bytes[offset++];
            if (bits == 255 && bytes[offset++] != 0)
                throw new InvalidDataException();
            remaining = 8;
        }
        return (bits >> --remaining) & 1;
    }

    private int Symbol(int id)
    {
        int code = 1;
        for (int i = 0; i < 16; i++)
        {
            code = code * 2 + Bit();
            if (tables[id].TryGetValue(code, out int symbol))
                return symbol;
        }
        throw new InvalidDataException();
    }

    private int Magnitude(int size)
    {
        if (size == 0)
            return 0;
        int value = 0;
        for (int i = 0; i < size; i++)
            value = value * 2 + Bit();
        return value < (1 << (size - 1)) ? value + 1 - (1 << size) : value;
    }

    // csharpier-ignore
    private static readonly int[] Zigzag =
    [
          0,   1,   8,  16,   9,   2,   3,  10,
         17,  24,  32,  25,  18,  11,   4,   5,
         12,  19,  26,  33,  40,  48,  41,  34,
         27,  20,  13,   6,   7,  14,  21,  28,
         35,  42,  49,  56,  57,  50,  43,  36,
         29,  22,  15,  23,  30,  37,  44,  51,
         58,  59,  52,  45,  38,  31,  39,  46,
         53,  60,  61,  54,  47,  55,  62,  63,
    ];

    private static double Basis(int u, int x) =>
        u == 0 ? Math.Sqrt(0.5) : Math.Cos((2 * x + 1) * u * Math.PI / 16);

    private double[] Block(int id, ref int previous)
    {
        var result = new double[64];
        previous += Magnitude(Symbol(id));
        for (int i = 0; i < 64; i++)
        {
            int value = previous;
            if (i != 0)
            {
                int symbol = Symbol(16 + id);
                if (symbol == 0)
                    break;
                i += symbol >> 4;
                value = Magnitude(symbol & 15);
            }
            int pos = Zigzag[i];
            for (int j = 0; j < 64; j++)
                result[j] +=
                    value * quantizers[id][i] * Basis(pos % 8, j % 8) * Basis(pos / 8, j / 8) / 4;
        }
        return result;
    }

    private void Scan()
    {
        pixels = new (byte, byte, byte)[Width * Height];
        int y = 0,
            cb = 0,
            cr = 0;
        static byte Clamp(double value) => (byte)Math.Clamp(Math.Round(value), 0, 255);
        for (int top = 0; top < Height; top += 16)
        for (int left = 0; left < Width; left += 16)
        {
            var luma = new double[4][];
            for (int i = 0; i < 4; i++)
                luma[i] = Block(0, ref y);
            var blue = Block(1, ref cb);
            var red = Block(1, ref cr);
            for (int dy = 0; dy < 16 && top + dy < Height; dy++)
            for (int dx = 0; dx < 16 && left + dx < Width; dx++)
            {
                double level = 128 + luma[dy / 8 * 2 + dx / 8][dy % 8 * 8 + dx % 8];
                int k = dy / 2 * 8 + dx / 2;
                pixels[(top + dy) * Width + left + dx] = (
                    Clamp(level + 1.402 * red[k]),
                    Clamp(level - 0.344136 * blue[k] - 0.714136 * red[k]),
                    Clamp(level + 1.772 * blue[k])
                );
            }
        }
    }
}
