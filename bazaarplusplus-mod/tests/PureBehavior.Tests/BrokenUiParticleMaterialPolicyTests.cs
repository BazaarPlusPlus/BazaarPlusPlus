#nullable enable
using BazaarPlusPlus.Core.Game.Lobby;
using Xunit;

namespace PureBehavior.Tests;

public sealed class BrokenUiParticleMaterialPolicyTests
{
    [Fact]
    public void Missing_or_default_ui_material_is_broken()
    {
        Assert.True(
            BrokenUiParticleMaterialPolicy.IsBrokenUiParticleMaterial(
                hasMaterial: false,
                isDefaultUiMaterial: false,
                shaderName: null,
                hasMainTexProperty: false,
                hasCustomMainTexture: false
            )
        );
        Assert.True(
            BrokenUiParticleMaterialPolicy.IsBrokenUiParticleMaterial(
                hasMaterial: true,
                isDefaultUiMaterial: true,
                shaderName: "UI/Default",
                hasMainTexProperty: true,
                hasCustomMainTexture: false
            )
        );
    }

    [Theory]
    [InlineData("Universal Render Pipeline/Particles/Unlit", false, false)]
    [InlineData("Universal Render Pipeline/Particles/Unlit", true, true)]
    [InlineData("Particles/Standard Unlit", true, true)]
    [InlineData("Hidden/InternalErrorShader", true, true)]
    [InlineData("", true, true)]
    [InlineData(null, true, true)]
    public void Non_ui_particle_or_missing_shader_is_broken(
        string? shaderName,
        bool hasMainTexProperty,
        bool hasCustomMainTexture
    )
    {
        Assert.True(
            BrokenUiParticleMaterialPolicy.IsBrokenUiParticleMaterial(
                hasMaterial: true,
                isDefaultUiMaterial: false,
                shaderName: shaderName,
                hasMainTexProperty: hasMainTexProperty,
                hasCustomMainTexture: hasCustomMainTexture
            )
        );
    }

    [Fact]
    public void Ui_shader_without_custom_main_texture_is_broken()
    {
        Assert.True(
            BrokenUiParticleMaterialPolicy.IsBrokenUiParticleMaterial(
                hasMaterial: true,
                isDefaultUiMaterial: false,
                shaderName: "UI Extensions/Particles/Additive",
                hasMainTexProperty: true,
                hasCustomMainTexture: false
            )
        );
    }

    [Fact]
    public void Valid_ui_particle_material_is_preserved_so_workaround_auto_disables_after_upstream_fix()
    {
        Assert.False(
            BrokenUiParticleMaterialPolicy.IsBrokenUiParticleMaterial(
                hasMaterial: true,
                isDefaultUiMaterial: false,
                shaderName: "UI Extensions/Particles/Additive",
                hasMainTexProperty: true,
                hasCustomMainTexture: true
            )
        );
    }
}
