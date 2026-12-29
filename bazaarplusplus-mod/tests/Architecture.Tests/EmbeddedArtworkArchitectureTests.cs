#nullable enable
using System.Buffers.Binary;
using System.Reflection;
using System.Reflection.Emit;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using BazaarPlusPlus.TestSupport;
using Xunit;

namespace Architecture.Tests;

public sealed class EmbeddedArtworkArchitectureTests
{
    private static readonly byte[] PngSignature = { 137, 80, 78, 71, 13, 10, 26, 10 };
    private static readonly byte[] ApplyBoolBoolSignature = { 0x20, 0x02, 0x01, 0x02, 0x02 };
    private static readonly uint[] CrcTable = BuildCrcTable();
    private static readonly IReadOnlyDictionary<ushort, OpCode> OpCodesByValue = BuildOpCodes();

    [Fact]
    public void Embedded_mod_icons_stay_within_gpu_texture_dimension_budgets()
    {
        var resourcesRoot = Path.Combine(TestInputs.RepoRoot, "src", "BazaarPlusPlus", "Resources");
        var pngs = Directory
            .EnumerateFiles(resourcesRoot, "*.png", SearchOption.AllDirectories)
            .OrderBy(path => path, StringComparer.Ordinal)
            .ToArray();
        Assert.NotEmpty(pngs);

        var seen = new HashSet<string>(StringComparer.Ordinal);
        var violations = new List<string>();
        foreach (var path in pngs)
        {
            var relative = Path.GetRelativePath(resourcesRoot, path).Replace('\\', '/');
            seen.Add(relative);
            var (width, height) = ValidatePngAndReadDimensions(path);
            var maxSide =
                relative.StartsWith("DockButtons/", StringComparison.Ordinal)
                || relative.StartsWith("NetworkLatency/", StringComparison.Ordinal)
                || string.Equals(
                    relative,
                    "HistoryPanel/history-menu.png",
                    StringComparison.Ordinal
                )
                    ? 256
                    : 512;
            if (width <= 0 || height <= 0 || width > maxSide || height > maxSide)
                violations.Add($"{relative}: {width}x{height} outside 1..{maxSide}");
        }

        Assert.Contains("DockButtons/ten-win-builds-icon.png", seen);
        Assert.Contains("HistoryPanel/history-menu.png", seen);
        Assert.True(
            violations.Count == 0,
            "Oversized or invalid embedded PNG icons:\n  " + string.Join("\n  ", violations)
        );
    }

    [Fact]
    public void Decoded_icon_textures_drop_cpu_pixels_after_sprite_creation()
    {
        const string typeName = "BazaarPlusPlus.GameInterop.NativeSkin.DesktopNativeSkin";
        const string methodName = "DecodeSprite";
        foreach (var build in CompiledArtifacts.Builds)
        {
            var loaders = build
                .Types.SelectMany(type => type.Methods)
                .Where(method => method.Instructions.Any(op => op.TargetMember == "LoadImage"))
                .Select(method => (method.DeclaringType, method.Name))
                .ToArray();
            Assert.Contains((typeName, methodName), loaders);
            Assert.All(
                loaders,
                loader =>
                    Assert.True(
                        loader == (typeName, methodName)
                            || loader
                                == ("BazaarPlusPlus.Mobile.Ui.TouchEmbeddedArtwork", "LoadAtlas"),
                        loader.ToString()
                    )
            );
            var ops = DecodeMethodIl(
                Path.Combine(build.Directory, CompiledArtifacts.MainAssembly + ".dll"),
                typeName,
                methodName
            );

            var lastSprite = ops.FindLastIndex(op =>
                op.IsCall && op.Target == "UnityEngine.Sprite::Create"
            );
            Assert.True(
                lastSprite >= 0,
                $"[{build.Configuration}] {typeName}.{methodName} cuts no sprite"
            );

            var postSpriteApplies = Enumerable
                .Range(lastSprite + 1, ops.Count - lastSprite - 1)
                .Where(index =>
                    ops[index].IsCall && ops[index].Target == "UnityEngine.Texture2D::Apply"
                )
                .ToArray();
            Assert.NotEmpty(postSpriteApplies);

            var lastApply = postSpriteApplies[^1];
            Assert.True(
                ops[lastApply].SignatureMatchesBoolBool,
                $"[{build.Configuration}] {typeName}.{methodName} post-sprite Apply must call Texture2D.Apply(bool, bool)"
            );
            Assert.True(
                lastApply >= 2
                    && ops[lastApply - 2].IntConst == 0
                    && ops[lastApply - 1].IntConst == 1,
                $"[{build.Configuration}] {typeName}.{methodName} post-sprite Apply must pass (false, true)"
            );
        }
    }

    private sealed record DecodedOp(
        bool IsCall,
        string? Target,
        bool SignatureMatchesBoolBool,
        int? IntConst
    );

    private static List<DecodedOp> DecodeMethodIl(
        string assemblyPath,
        string fullTypeName,
        string methodName
    )
    {
        using var stream = File.OpenRead(assemblyPath);
        using var pe = new PEReader(stream);
        var md = pe.GetMetadataReader();
        foreach (var handle in md.TypeDefinitions)
        {
            var td = md.GetTypeDefinition(handle);
            var ns = md.GetString(td.Namespace);
            var name = md.GetString(td.Name);
            var full = ns.Length == 0 ? name : ns + "." + name;
            if (!string.Equals(full, fullTypeName, StringComparison.Ordinal))
                continue;
            foreach (var mh in td.GetMethods())
            {
                var method = md.GetMethodDefinition(mh);
                if (!string.Equals(md.GetString(method.Name), methodName, StringComparison.Ordinal))
                    continue;
                var reader = pe.GetMethodBody(method.RelativeVirtualAddress).GetILReader();
                var ops = new List<DecodedOp>();
                while (reader.RemainingBytes > 0)
                {
                    ushort code = reader.ReadByte();
                    if (code == 0xFE)
                        code = (ushort)(0xFE00 | reader.ReadByte());
                    var op = OpCodesByValue[code];
                    int? intConst = code switch
                    {
                        0x16 => 0,
                        0x17 => 1,
                        _ => null,
                    };
                    string? target = null;
                    var isCall = op == OpCodes.Call || op == OpCodes.Callvirt;
                    var sigBoolBool = false;

                    switch (op.OperandType)
                    {
                        case OperandType.InlineNone:
                            break;
                        case OperandType.ShortInlineI:
                            var sb = reader.ReadSByte();
                            if (op == OpCodes.Ldc_I4_S)
                                intConst = sb;
                            break;
                        case OperandType.ShortInlineBrTarget:
                        case OperandType.ShortInlineVar:
                            reader.Offset += 1;
                            break;
                        case OperandType.InlineVar:
                            reader.Offset += 2;
                            break;
                        case OperandType.InlineI:
                            var iv = reader.ReadInt32();
                            if (op == OpCodes.Ldc_I4)
                                intConst = iv;
                            break;
                        case OperandType.InlineBrTarget:
                        case OperandType.ShortInlineR:
                        case OperandType.InlineSig:
                        case OperandType.InlineString:
                        case OperandType.InlineField:
                        case OperandType.InlineTok:
                        case OperandType.InlineType:
                            reader.Offset += 4;
                            break;
                        case OperandType.InlineMethod:
                            var token = reader.ReadInt32();
                            (target, sigBoolBool) = ResolveMethodTarget(md, token);
                            break;
                        case OperandType.InlineI8:
                        case OperandType.InlineR:
                            reader.Offset += 8;
                            break;
                        case OperandType.InlineSwitch:
                            var count = reader.ReadInt32();
                            reader.Offset += 4 * count;
                            break;
                        default:
                            throw new InvalidOperationException(
                                $"Unhandled IL operand {op.OperandType}"
                            );
                    }
                    ops.Add(new DecodedOp(isCall, target, sigBoolBool, intConst));
                }
                return ops;
            }
        }
        throw new InvalidOperationException($"Missing method {fullTypeName}.{methodName}");
    }

    private static (string? Target, bool SigBoolBool) ResolveMethodTarget(
        MetadataReader md,
        int token
    )
    {
        var entity = MetadataTokens.EntityHandle(token);
        if (entity.Kind != HandleKind.MemberReference)
            return (null, false);
        var mr = md.GetMemberReference((MemberReferenceHandle)entity);
        if (mr.Parent.Kind != HandleKind.TypeReference)
            return (null, false);
        var tr = md.GetTypeReference((TypeReferenceHandle)mr.Parent);
        var ns = md.GetString(tr.Namespace);
        var tn = md.GetString(tr.Name);
        var typeFull = ns.Length == 0 ? tn : ns + "." + tn;
        var sig = md.GetBlobBytes(mr.Signature);
        return (
            $"{typeFull}::{md.GetString(mr.Name)}",
            sig.AsSpan().SequenceEqual(ApplyBoolBoolSignature)
        );
    }

    private static (int Width, int Height) ValidatePngAndReadDimensions(string path)
    {
        using var stream = File.OpenRead(path);
        using var buffer = new MemoryStream();
        stream.CopyTo(buffer);
        var bytes = buffer.ToArray();
        Assert.True(
            bytes.Length >= 33 && bytes.AsSpan(0, 8).SequenceEqual(PngSignature),
            $"Invalid PNG: {path}"
        );
        var offset = 8;
        var width = 0;
        var height = 0;
        var sawIhdr = false;
        var sawIdat = false;
        var sawIend = false;
        while (offset + 12 <= bytes.Length)
        {
            var length = BinaryPrimitives.ReadInt32BigEndian(bytes.AsSpan(offset, 4));
            Assert.True(
                length >= 0 && offset + 12 + length <= bytes.Length,
                $"Truncated PNG chunk in {path}"
            );
            var typeSpan = bytes.AsSpan(offset + 4, 4);
            var dataSpan = bytes.AsSpan(offset + 8, length);
            var storedCrc = BinaryPrimitives.ReadUInt32BigEndian(
                bytes.AsSpan(offset + 8 + length, 4)
            );
            var computedCrc = ComputeCrc32(bytes.AsSpan(offset + 4, 4 + length));
            Assert.Equal(storedCrc, computedCrc);

            if (typeSpan.SequenceEqual("IHDR"u8))
            {
                Assert.True(!sawIhdr && length == 13, $"Malformed IHDR in {path}");
                sawIhdr = true;
                width = BinaryPrimitives.ReadInt32BigEndian(dataSpan[0..4]);
                height = BinaryPrimitives.ReadInt32BigEndian(dataSpan[4..8]);
            }
            else if (typeSpan.SequenceEqual("IDAT"u8))
            {
                sawIdat = true;
            }
            else if (typeSpan.SequenceEqual("IEND"u8))
            {
                Assert.Equal(0, length);
                sawIend = true;
                offset += 12 + length;
                break;
            }
            offset += 12 + length;
        }
        Assert.True(
            sawIhdr && sawIdat && sawIend && offset == bytes.Length,
            $"Incomplete PNG stream: {path}"
        );
        return (width, height);
    }

    private static uint[] BuildCrcTable()
    {
        var table = new uint[256];
        for (uint n = 0; n < 256; n++)
        {
            var c = n;
            for (var k = 0; k < 8; k++)
                c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
            table[n] = c;
        }
        return table;
    }

    private static uint ComputeCrc32(ReadOnlySpan<byte> data)
    {
        var crc = 0xFFFFFFFFu;
        foreach (var b in data)
            crc = CrcTable[(crc ^ b) & 0xFF] ^ (crc >> 8);
        return crc ^ 0xFFFFFFFFu;
    }

    private static IReadOnlyDictionary<ushort, OpCode> BuildOpCodes()
    {
        var map = new Dictionary<ushort, OpCode>();
        foreach (var field in typeof(OpCodes).GetFields(BindingFlags.Public | BindingFlags.Static))
        {
            if (field.GetValue(null) is OpCode op)
                map[unchecked((ushort)op.Value)] = op;
        }
        return map;
    }
}
