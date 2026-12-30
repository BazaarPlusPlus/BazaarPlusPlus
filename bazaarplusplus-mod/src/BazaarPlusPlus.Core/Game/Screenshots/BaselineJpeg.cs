using static BazaarPlusPlus.Game.Screenshots.JpegTables;

namespace BazaarPlusPlus.Game.Screenshots;

// One interleaved baseline scan, 4:2:0. Each MCU covers 16x16 pixels.
internal sealed class BaselineJpeg(Stream output)
{
    private static readonly Huffman Luminance = new(LumaDc, LumaAc);
    private static readonly Huffman Chrominance = new(ChromaDc, ChromaAc);
    private int pending,
        count;

    public static void Write(Stream output, RgbImage image, int quality, CancellationToken token)
    {
        var encoder = new BaselineJpeg(output);
        int scale = quality < 50 ? 5000 / quality : 200 - 2 * quality;
        byte[] Scale(byte[] table) =>
            table.Select(q => (byte)Math.Clamp((q * scale + 50) / 100, 1, 255)).ToArray();
        var y = Scale(Luma);
        var c = Scale(Chroma);
        encoder.Headers(image, y, c);
        encoder.Scan(image, y, c, token);
        encoder.Bits(127, 7); // Pad the final byte with ones.
        encoder.Word(0xffd9);
    }

    private void Word(int value)
    {
        output.WriteByte((byte)(value >> 8));
        output.WriteByte((byte)value);
    }

    private void Segment(int marker, byte[] data)
    {
        Word(marker);
        Word(data.Length + 2);
        output.Write(data, 0, data.Length);
    }

    private void Headers(RgbImage image, byte[] y, byte[] c)
    {
        Word(0xffd8);
        Segment(0xffe0, [74, 70, 73, 70, 0, 1, 1, 0, 0, 1, 0, 1, 0, 0]);
        Segment(0xffdb, [0, .. Zigzag.Select(i => y[i]), 1, .. Zigzag.Select(i => c[i])]);
        Segment(
            0xffc0,
            [
                8,
                (byte)(image.Height >> 8),
                (byte)image.Height,
                (byte)(image.Width >> 8),
                (byte)image.Width,
                3,
                1,
                0x22,
                0,
                2,
                0x11,
                1,
                3,
                0x11,
                1,
            ]
        );
        Segment(0xffc4, [0, .. LumaDc, 0x10, .. LumaAc, 1, .. ChromaDc, 0x11, .. ChromaAc]);
        Segment(0xffda, [3, 1, 0, 2, 0x11, 3, 0x11, 0, 63, 0]);
    }

    private void Scan(RgbImage image, byte[] luma, byte[] chroma, CancellationToken token)
    {
        Span<float> y = stackalloc float[64];
        Span<float> cb = stackalloc float[64];
        Span<float> cr = stackalloc float[64];
        int lastY = 0,
            lastCb = 0,
            lastCr = 0;
        for (int top = 0; top < image.Height; top += 16)
        {
            token.ThrowIfCancellationRequested();
            for (int left = 0; left < image.Width; left += 16)
            {
                cb.Clear();
                cr.Clear();
                for (int block = 0; block < 4; block++)
                {
                    for (int i = 0; i < 64; i++)
                    {
                        int dx = (block % 2) * 8 + i % 8,
                            dy = (block / 2) * 8 + i / 8;
                        int src =
                            3
                            * (
                                Math.Min(top + dy, image.Height - 1) * image.Width
                                + Math.Min(left + dx, image.Width - 1)
                            );
                        int r = image.Pixels[src],
                            g = image.Pixels[src + 1],
                            b = image.Pixels[src + 2];
                        float brightness = 0.299f * r + 0.587f * g + 0.114f * b;
                        y[i] = brightness - 128;
                        // Average chroma over 2x2 samples, already centered at zero.
                        int index = dy / 2 * 8 + dx / 2;
                        cb[index] += (b - brightness) * (0.564334f / 4);
                        cr[index] += (r - brightness) * (0.713267f / 4);
                    }
                    lastY = Block(y, lastY, luma, Luminance);
                }
                lastCb = Block(cb, lastCb, chroma, Chrominance);
                lastCr = Block(cr, lastCr, chroma, Chrominance);
            }
        }
    }

    private static readonly float[] Basis = Enumerable
        .Range(0, 64)
        .Select(i =>
        {
            int frequency = i / 8,
                sample = i % 8;
            return (float)(
                (frequency == 0 ? Math.Sqrt(0.125) : 0.5)
                * Math.Cos((2 * sample + 1) * frequency * Math.PI / 16)
            );
        })
        .ToArray();

    // Transform rows and transpose so the second pass transforms columns.
    private static void Dct(ReadOnlySpan<float> input, Span<float> result)
    {
        for (int row = 0; row < 8; row++)
        for (int u = 0; u < 8; u++)
        {
            float sum = 0;
            for (int x = 0; x < 8; x++)
                sum += input[row * 8 + x] * Basis[u * 8 + x];
            result[u * 8 + row] = sum;
        }
    }

    private int Block(Span<float> values, int previous, byte[] quantizers, Huffman table)
    {
        Span<float> temp = stackalloc float[64];
        Dct(values, temp);
        Dct(temp, values);
        int dc = (int)Math.Round(values[0] / quantizers[0]);
        Coefficient(table.Dc, 0, dc - previous);
        int zeros = 0;
        for (int i = 1; i < 64; i++)
        {
            int index = Zigzag[i];
            int ac = (int)Math.Round(values[index] / quantizers[index]);
            if (ac == 0)
            {
                zeros++;
                continue;
            }
            while (zeros >= 16)
            {
                Symbol(table.Ac[0xf0]);
                zeros -= 16;
            }
            Coefficient(table.Ac, zeros, ac);
            zeros = 0;
        }
        if (zeros != 0)
            Symbol(table.Ac[0]);
        return dc;
    }

    private readonly record struct Code(int Value, int Length);

    private sealed class Huffman(byte[] dc, byte[] ac)
    {
        public readonly Code[] Dc = Build(dc);
        public readonly Code[] Ac = Build(ac);

        private static Code[] Build(byte[] definition)
        {
            var codes = new Code[256];
            int value = 0,
                next = 16;
            for (int length = 1; length <= 16; length++)
            {
                for (int i = 0; i < definition[length - 1]; i++)
                    codes[definition[next++]] = new(value++, length);
                value <<= 1;
            }
            return codes;
        }
    }

    private void Symbol(Code code) => Bits(code.Value, code.Length);

    private void Coefficient(Code[] codes, int run, int value)
    {
        int size = 0;
        for (int n = Math.Abs(value); n != 0; n >>= 1)
            size++;
        Symbol(codes[run * 16 + size]);
        Bits(value < 0 ? value + (1 << size) - 1 : value, size);
    }

    private void Bits(int value, int length)
    {
        pending = (pending << length) | value;
        count += length;
        while (count >= 8)
        {
            count -= 8;
            byte b = (byte)(pending >> count);
            output.WriteByte(b);
            if (b == 255)
                output.WriteByte(0);
        }
    }
}
