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
        using var module = Mono.Cecil.ModuleDefinition.ReadModule(HostPath);
        var body = module.GetType(type).Methods.Single(m => m.Name == method).Body.Instructions;
        var lastSprite = body.Last(op =>
            op.Operand
                is Mono.Cecil.MethodReference
                {
                    Name: "Create",
                    DeclaringType.FullName: "UnityEngine.Sprite"
                }
        );
        var apply = body.Last(op =>
            op.Operand
                is Mono.Cecil.MethodReference
                {
                    Name: "Apply",
                    DeclaringType.FullName: "UnityEngine.Texture2D"
                }
        );
        var target = (Mono.Cecil.MethodReference)apply.Operand;
        Assert.Equal(
            new[] { "System.Boolean", "System.Boolean" },
            target.Parameters.Select(p => p.ParameterType.FullName)
        );
        Assert.True(apply.Offset > lastSprite.Offset);
        Assert.Equal(Mono.Cecil.Cil.Code.Ldc_I4_1, apply.Previous.OpCode.Code);
    }
}
