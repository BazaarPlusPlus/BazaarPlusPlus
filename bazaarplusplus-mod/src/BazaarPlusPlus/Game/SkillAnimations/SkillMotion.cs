#nullable enable
using System.IO.Compression;
using System.Text;

namespace BazaarPlusPlus.Game.SkillAnimations;

// Keep the index and shared noise
// textures in memory, decode per-skill masks only on demand.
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

    internal IEnumerable<string> Names => _offsets.Keys;

    internal byte[] Texture(int index) => _textures[index];

    internal SkillMotion Load(string name)
    {
        if (!_offsets.TryGetValue(name, out long position))
            return new SkillMotion();
        using var input = Open();
        input.BaseStream.Position = position;
        using var block = Inflate(input);
        return new SkillMotion(block, _side);
    }
}

// The workbench packs the distortion plane separately. PremiumCard expects it in
// MainTex.a and uses all four channels of a second, linear texture for FX.
internal sealed class SkillMotion
{
    internal readonly int Side;
    internal readonly byte[] Mask;
    internal readonly Layer? Distortion;
    internal readonly Layer[] Layers;

    // New skills without a preset get a soft, diagonal glint.
    internal SkillMotion()
    {
        Side = 2;
        Mask = new byte[16];
        for (int i = 0; i < Mask.Length; i += 4)
            Mask[i] = 255;
        Layers = [new Layer()];
    }

    internal SkillMotion(BinaryReader reader, int side)
    {
        Side = side;
        Distortion = new Layer(reader, true, side);
        int count = reader.ReadInt32();
        if (count is < 1 or > 4)
            throw new InvalidDataException();
        Layers = new Layer[count];
        Mask = new byte[side * side * 4];
        for (int i = 0; i < count; i++)
        {
            var layer = Layers[i] = new Layer(reader, false, side);
            for (int p = 0; p < layer.Plane.Length; p++)
                Mask[p * 4 + i] = layer.Plane[p];
        }
    }

    internal static bool MatchesDistortionProbe(byte[] pixels, byte[] rgb, byte[] alpha)
    {
        if (pixels.Length != rgb.Length || pixels.Length != alpha.Length * 4)
            return false;
        for (int i = 0; i < rgb.Length; i++)
            if (Math.Abs(pixels[i] - (i % 4 == 3 ? alpha[i / 4] : rgb[i])) > 2)
                return false;
        return true;
    }

    // CaptureAsync returns a private RGBA copy, never the game's texture.
    internal void SetDistortionAlpha(byte[] pixels, int width, int height)
    {
        var plane = Distortion!.Plane;
        for (int y = 0; y < height; y++)
        for (int x = 0; x < width; x++)
        {
            float u = Math.Clamp((x + 0.5f) * Side / width - 0.5f, 0, Side - 1);
            float v = Math.Clamp((y + 0.5f) * Side / height - 0.5f, 0, Side - 1);
            int a = (int)v * Side + (int)u;
            int b = (int)u == Side - 1 ? a : a + 1;
            int row = (int)v == Side - 1 ? 0 : Side;
            float fx = u - (int)u,
                fy = v - (int)v;
            pixels[(y * width + x) * 4 + 3] = (byte)
                MathF.Round(
                    (plane[a] * (1 - fx) + plane[b] * fx) * (1 - fy)
                        + (plane[a + row] * (1 - fx) + plane[b + row] * fx) * fy
                );
        }
    }

    internal sealed class Layer
    {
        internal readonly int Texture = -1,
            Mode = 1;
        internal readonly float Sx = 1,
            Sy = 1,
            Tx,
            Ty,
            Cx,
            Cy,
            Kx = 1,
            Ky = 1,
            Ox,
            Oy,
            Angle,
            Dx = 0.25f,
            Dy,
            R = 1,
            G = 1,
            B = 1,
            Strength = 0.12f,
            FlowStrength;
        internal readonly bool Centered;
        internal readonly byte[] Plane = Array.Empty<byte>();
        internal readonly byte[]? Flow;

        internal Layer() { }

        internal Layer(BinaryReader reader, bool distortion, int side)
        {
            float F() => reader.ReadSingle();
            Texture = reader.ReadInt32();
            Mode = distortion ? 1 : reader.ReadInt32();
            Sx = F();
            Sy = F();
            Tx = F();
            Ty = F();
            if (!distortion)
            {
                Cx = F();
                Cy = F();
                Kx = F();
                Ky = F();
                Ox = F();
                Oy = F();
                Angle = F();
            }
            Dx = F();
            Dy = F();
            if (!distortion)
            {
                R = F();
                G = F();
                B = F();
            }
            Strength = F();
            Centered = distortion && F() != 0;
            Plane = reader.ReadBytes(side * side);
            for (int i = 0; i < Plane.Length; i++)
                Plane[i] = (byte)MathF.Round(Plane[i] * Plane[i] * (255f / (31 * 31)));
            if (Mode == 3)
            {
                FlowStrength = F();
                Flow = SkillMotionLibrary.ReadChannels(reader, side, 2);
            }
        }
    }
}
