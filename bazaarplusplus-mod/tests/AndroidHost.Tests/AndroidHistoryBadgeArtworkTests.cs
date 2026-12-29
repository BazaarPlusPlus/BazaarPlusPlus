#nullable enable
using System.Reflection;
using Architecture.Tests;
using Xunit;

namespace AndroidHost.Tests;

// Non-additive scene loads unload the runtime badge atlas unless both its sprites and texture opt out.
public sealed class AndroidHistoryBadgeArtworkTests
{
    private const string Artwork = "BazaarPlusPlus.Mobile.Ui.TouchEmbeddedArtwork";

    private static readonly string HostPath = typeof(AndroidHistoryBadgeArtworkTests)
        .Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
        .Single(attribute => attribute.Key == "BppAndroidHostAssembly")
        .Value!;
    private static readonly Lazy<CompiledAssembly> Host = new(() =>
        CompiledAssembly.Load(HostPath)
    );

    [Fact]
    public void Historys_badge_artwork_survives_a_scene_loads_asset_unload()
    {
        var loader = Assert.Single(
            Host.Value.Types.Where(type =>
                    type.FullName.StartsWith("BazaarPlusPlus.Mobile.", StringComparison.Ordinal)
                )
                .SelectMany(type => type.Methods),
            method => method.Instructions.Any(op => op.TargetMember == "LoadImage")
        );
        Assert.Equal(Artwork, loader.DeclaringType);
        Assert.Equal("LoadAtlas", loader.Name);

        using var module = Mono.Cecil.ModuleDefinition.ReadModule(HostPath);
        var body = module
            .GetType(Artwork)
            .Methods.Single(method => method.Name == loader.Name)
            .Body.Instructions;
        var pins = body.Where(op =>
                op.Operand is Mono.Cecil.MethodReference { Name: "set_hideFlags" }
            )
            .ToArray();
        Assert.Equal(2, pins.Length);
        const int dontUnloadUnusedAsset = 32;
        Assert.All(
            pins,
            pin => Assert.Equal(dontUnloadUnusedAsset, Convert.ToInt32(pin.Previous.Operand))
        );
        var firstSprite = body.First(op =>
            op.Operand
                is Mono.Cecil.MethodReference
                {
                    Name: "Create",
                    DeclaringType.FullName: "UnityEngine.Sprite"
                }
        );
        Assert.True(pins[0].Offset < firstSprite.Offset && pins[1].Offset > firstSprite.Offset);
    }

    // Cut sprites before dropping the CPU texture copy because their meshes read those pixels.
    [Theory]
    [InlineData(Artwork, "LoadAtlas")]
    [InlineData("BazaarPlusPlus.Mobile.Hud.TouchHudIcons", "GpuOnlySprite")]
    public void Decoded_artwork_drops_its_cpu_pixels_once_its_sprites_exist(
        string type,
        string method
    )
    {
        var instructions = Host
            .Value.Types.Single(candidate => candidate.FullName == type)
            .Methods.Single(candidate =>
                candidate.Name == method && candidate.DeclaringType == type
            )
            .Instructions.ToList();

        var lastSprite = instructions.FindLastIndex(op =>
            op.Targets("UnityEngine.Sprite", "Create")
        );
        var apply = instructions.FindLastIndex(op => op.Targets("UnityEngine.Texture2D", "Apply"));

        Assert.True(lastSprite >= 0, $"{type}.{method} cuts no sprite");
        Assert.True(
            apply > lastSprite,
            $"{type}.{method} must apply its texture after its last sprite is cut"
        );
    }
}
