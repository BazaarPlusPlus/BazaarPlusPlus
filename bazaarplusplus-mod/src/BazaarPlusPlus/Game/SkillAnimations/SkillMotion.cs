#nullable enable
using System.IO.Compression;
using System.Text;

namespace BazaarPlusPlus.Game.SkillAnimations;

// Keep the index and shared noise
// textures in memory, decompress per-skill planes only while they are visible.
internal sealed class SkillMotionLibrary
{
    private readonly Dictionary<string, long> _offsets = new(StringComparer.Ordinal);
    private readonly byte[][] _textures;
    private readonly int _side;

    private static BinaryReader Open() =>
        new(
            typeof(SkillMotionLibrary).Assembly.GetManifestResourceStream(
                "BazaarPlusPlus.SkillMotions"
            )!
        );

    internal SkillMotionLibrary()
    {
        using var input = Open();
        _side = input.ReadInt32();
        if (_side < 2 || _side > 512)
            throw new InvalidDataException();
        _textures = new byte[input.ReadInt32()][];
        for (int i = 0; i < _textures.Length; i++)
        {
            using var block = Inflate(input);
            _textures[i] = ReadChannels(block, 128, 3);
        }
        int count = input.ReadInt32();
        for (int i = 0; i < count; i++)
        {
            string key = Encoding.UTF8.GetString(input.ReadBytes(input.ReadInt32()));
            _offsets.Add(key, input.BaseStream.Position);
            input.BaseStream.Seek(input.ReadInt32(), SeekOrigin.Current);
        }
    }

    internal static byte[] ReadChannels(BinaryReader reader, int side, int channels)
    {
        int count = side * side;
        var data = new byte[count * channels];
        var deltas = reader.ReadBytes(data.Length);
        for (int c = 0; c < channels; c++)
        for (int p = 0; p < count; p++)
        {
            int i = p * channels + c;
            data[i] = unchecked(
                (byte)(deltas[c * count + p] + (p % side == 0 ? 0 : data[i - channels]))
            );
        }
        return data;
    }

    private static BinaryReader Inflate(BinaryReader reader) =>
        new(
            new DeflateStream(
                new MemoryStream(reader.ReadBytes(reader.ReadInt32())),
                CompressionMode.Decompress
            )
        );

    internal SkillMotion Load(string name, byte[] art, int width, int height)
    {
        if (!_offsets.TryGetValue(name, out long position))
            return new SkillMotion(art, width, height);
        using var input = Open();
        input.BaseStream.Position = position;
        using var block = Inflate(input);
        return new SkillMotion(block, _textures, art, _side, width, height);
    }
}

internal sealed class SkillMotion
{
    internal readonly int Width,
        Height;
    private readonly byte[] _art;
    internal readonly byte[] Frame;
    private readonly Layer? _distortion;
    private readonly Layer[] _layers;
    private readonly bool _centered;
    private static readonly float[] Linear = Enumerable
        .Range(0, 256)
        .Select(i => MathF.Pow(i / 255f, 2.2f))
        .ToArray();
    private static readonly byte[] Gamma = Enumerable
        .Range(0, 65536)
        .Select(i => (byte)MathF.Round(255 * MathF.Pow(i / 65535f, 1 / 2.2f)))
        .ToArray();

    // Skills added after the workbench export still get a moving highlight.
    internal SkillMotion(byte[] art, int width, int height)
    {
        if (width <= 0 || height <= 0 || art.Length != checked(width * height * 4))
            throw new ArgumentException("Invalid RGBA dimensions", nameof(art));
        Width = width;
        Height = height;
        Frame = new byte[art.Length];
        _art = art;
        _layers = Array.Empty<Layer>();
    }

    internal SkillMotion(
        BinaryReader reader,
        byte[][] textures,
        byte[] art,
        int side,
        int width,
        int height
    )
        : this(art, width, height)
    {
        _distortion = new Layer(reader, textures, true, side, width, height);
        _centered = _distortion.Centered;
        _layers = new Layer[reader.ReadInt32()];
        for (int i = 0; i < _layers.Length; i++)
            _layers[i] = new Layer(reader, textures, false, side, width, height);
    }

    // Bake all time-independent coordinates, including the workbench's
    // swapped polar axes and the two-channel flow maps, once per icon.
    private sealed class Layer
    {
        internal readonly byte[] Texture;
        internal readonly bool Centered;
        internal readonly float R,
            G,
            B;
        internal readonly List<Sample> Samples = new();
        private readonly float _dx,
            _dy;
        private readonly bool _spin;

        internal Layer(
            BinaryReader reader,
            byte[][] textures,
            bool distortion,
            int side,
            int width,
            int height
        )
        {
            Texture = textures[reader.ReadInt32()];
            int mode = distortion ? 1 : reader.ReadInt32();
            float F() => reader.ReadSingle();
            float sx = F(),
                sy = F(),
                tx = F(),
                ty = F();
            float cx = 0,
                cy = 0,
                kx = 1,
                ky = 1,
                ox = 0,
                oy = 0,
                angle = 0;
            if (!distortion)
            {
                cx = F();
                cy = F();
                kx = F();
                ky = F();
                ox = F();
                oy = F();
                angle = F();
            }
            _dx = F();
            _dy = F();
            _spin = mode == 2;
            if (!distortion)
            {
                R = F();
                G = F();
                B = F();
            }
            float strength = F() / 255f;
            if (distortion)
            {
                Centered = F() != 0;
                strength *= 0.1f;
            }
            var mask = reader.ReadBytes(side * side);
            // Undo the square-root quantization before interpolating soft mask edges.
            for (int i = 0; i < mask.Length; i++)
                mask[i] = (byte)MathF.Round(mask[i] * mask[i] * (255f / (31 * 31)));
            float flow = mode == 3 ? F() / 255f : 0;
            var field =
                mode == 3 ? SkillMotionLibrary.ReadChannels(reader, side, 2) : Array.Empty<byte>();
            float sin = MathF.Sin(angle),
                cos = MathF.Cos(angle);
            for (int p = 0; p < width * height; p++)
            {
                float x0 = Math.Clamp((p % width + 0.5f) * side / width - 0.5f, 0, side - 1);
                float y0 = Math.Clamp((p / width + 0.5f) * side / height - 0.5f, 0, side - 1);
                int left = (int)x0 + (int)y0 * side,
                    right = left + ((int)x0 == side - 1 ? 0 : 1),
                    row = (int)y0 == side - 1 ? 0 : side;
                float fx = x0 - (int)x0,
                    fy = y0 - (int)y0;
                float SamplePlane(byte[] data, int stride, int channel)
                {
                    int a = left * stride + channel,
                        b = right * stride + channel,
                        dy = row * stride;
                    return (data[a] * (1 - fx) + data[b] * fx) * (1 - fy)
                        + (data[a + dy] * (1 - fx) + data[b + dy] * fx) * fy;
                }
                float weight = SamplePlane(mask, 1, 0);
                if (weight < 0.5f || strength == 0)
                    continue;
                float u = (p % width + 0.5f) / width * sx + tx,
                    v = (p / width + 0.5f) / height * sy + ty;
                if (mode == 3)
                {
                    u = SamplePlane(field, 2, 0) * flow * kx + ox;
                    v = SamplePlane(field, 2, 1) * flow * ky + oy;
                }
                else if (!distortion)
                {
                    u -= 0.5f;
                    v -= 0.5f;
                    if (mode == 0)
                    {
                        float x = 2 * (-u * sin + v * cos - cy),
                            y = 2 * (u * cos + v * sin - cx);
                        u = MathF.Sqrt(x * x + y * y);
                        v = MathF.Atan2(x, y) / MathF.PI;
                    }
                    else
                    {
                        u -= cx;
                        v -= cy;
                    }
                    u = u * kx + ox;
                    v = v * ky + oy;
                    if (!_spin)
                        Rotate(ref u, ref v, sin, cos);
                }
                Samples.Add(new Sample(p, u, v, weight * strength));
            }
        }

        private static void Rotate(ref float u, ref float v, float s, float c)
        {
            float x = u - 0.5f,
                y = v - 0.5f;
            u = x * c + y * s + 0.5f;
            v = -x * s + y * c + 0.5f;
        }

        internal void Advance(float time)
        {
            float x = time * _dx,
                y = time * _dy;
            float s = _spin ? MathF.Sin(x) : 0,
                c = _spin ? MathF.Cos(x) : 0;
            for (int i = 0; i < Samples.Count; i++)
            {
                var sample = Samples[i];
                float u = sample.U,
                    v = sample.V;
                if (_spin)
                    Rotate(ref u, ref v, s, c);
                else
                {
                    u += x;
                    v += y;
                }
                sample.Index =
                    (((int)MathF.Floor(v * 128) & 127) * 128 + ((int)MathF.Floor(u * 128) & 127))
                    * 3;
                Samples[i] = sample;
            }
        }
    }

    private struct Sample(int pixel, float u, float v, float weight)
    {
        internal readonly int Pixel = pixel;
        internal readonly float U = u,
            V = v,
            Weight = weight;
        internal int Index;
    }

    private static byte Encode(float value) => Gamma[(int)(Math.Clamp(value, 0, 1) * 65535)];

    internal void Render(float time)
    {
        Buffer.BlockCopy(_art, 0, Frame, 0, Frame.Length);
        if (_distortion == null)
        {
            RenderHighlight(time);
            return;
        }
        _distortion.Advance(time);
        var noise = _distortion.Texture;
        foreach (var point in _distortion.Samples)
        {
            int p = point.Pixel;
            float scale = point.Weight * (_centered ? 2 : 1) / 255f,
                bias = _centered ? point.Weight : 0;
            float x = Math.Clamp(
                p % Width + (noise[point.Index + 1] * scale - bias) * Width,
                0,
                Width - 1
            );
            float y = Math.Clamp(
                p / Width + (noise[point.Index] * scale - bias) * Height,
                0,
                Height - 1
            );
            int a = ((int)y * Width + (int)x) * 4,
                b = a + ((int)x == Width - 1 ? 0 : 4),
                row = (int)y == Height - 1 ? 0 : Width * 4;
            float fx = x - (int)x,
                fy = y - (int)y;
            for (int k = 0; k < 3; k++, a++, b++)
                Frame[4 * p + k] = (byte)(
                    (_art[a] * (1 - fx) + _art[b] * fx) * (1 - fy)
                    + (_art[a + row] * (1 - fx) + _art[b + row] * fx) * fy
                    + 0.5f
                );
        }
        foreach (var layer in _layers)
        {
            layer.Advance(time);
            foreach (var point in layer.Samples)
            {
                int p = point.Pixel * 4,
                    i = point.Index;
                Frame[p] = Encode(
                    Linear[Frame[p]] + Linear[layer.Texture[i]] * layer.R * point.Weight
                );
                Frame[p + 1] = Encode(
                    Linear[Frame[p + 1]] + Linear[layer.Texture[i + 1]] * layer.G * point.Weight
                );
                Frame[p + 2] = Encode(
                    Linear[Frame[p + 2]] + Linear[layer.Texture[i + 2]] * layer.B * point.Weight
                );
            }
        }
    }

    private void RenderHighlight(float time)
    {
        // The band passes diagonally across the illustration. Screen blending
        // preserves whites, and a luminance weight keeps shadows dark.
        float center = 0.7f + 0.93f * MathF.Sin(time * 1.12f);
        for (int p = 0; p < Width * Height; p++)
        {
            float distance =
                ((p % Width) / (float)Width + 0.4f * (p / Width) / Height - center) * 4;
            if (MathF.Abs(distance) >= 1)
                continue;
            int i = p * 4;
            float luminance = (_art[i] + 2 * _art[i + 1] + _art[i + 2]) / 1020f;
            float weight = (1 - distance * distance);
            float shine = weight * weight * (0.04f + 0.32f * luminance);
            for (int c = i; c < i + 3; c++)
                Frame[c] = (byte)(_art[c] + (255 - _art[c]) * shine + 0.5f);
        }
    }
}
