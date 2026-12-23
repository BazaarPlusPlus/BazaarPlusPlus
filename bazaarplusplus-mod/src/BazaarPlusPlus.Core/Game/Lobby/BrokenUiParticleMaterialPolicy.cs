#nullable enable

namespace BazaarPlusPlus.Core.Game.Lobby;

/// <summary>
/// Temporary workaround policy for vanilla hero skin UI particle systems rendered in
/// <c>ESkinPlacement.CareersScreen</c> (used by <c>LeaderboardPodiumView</c>).
///
/// As of Patch 21, <c>Skin_PYG_17a_UI_Base_P</c> (<c>Skin_PYG_17a_VFX</c>) attaches
/// <c>UIParticleSystem</c> nodes with 3D URP particle materials (<c>Universal Render Pipeline/Particles/Unlit</c>,
/// which expose <c>_BaseMap</c> rather than <c>_MainTex</c>) and an unassigned <c>smoke</c> material,
/// rendering giant opaque dark-green/black squares behind Pygmalien on the leaderboard podium.
///
/// Removal: delete this file, <c>BrokenUiParticleMaterialPolicyTests.cs</c>, and both
/// <c>LeaderboardSkinUiParticleWorkaroundPatch.cs</c> files once Tempo fixes or removes the broken
/// UI particle VFX on <c>Skin_PYG_17a_UI_Base_P</c>. Because the check is capability-based, it
/// automatically becomes a no-op as soon as the prefab uses valid UI particle materials.
/// </summary>
public static class BrokenUiParticleMaterialPolicy
{
    private const string UrpParticlesShaderPrefix = "Universal Render Pipeline/Particles/";
    private const string BuiltinParticlesShaderPrefix = "Particles/";
    private const string ErrorShaderName = "Hidden/InternalErrorShader";

    public static bool IsBrokenUiParticleMaterial(
        bool hasMaterial,
        bool isDefaultUiMaterial,
        string? shaderName,
        bool hasMainTexProperty,
        bool hasCustomMainTexture
    )
    {
        if (!hasMaterial || isDefaultUiMaterial)
            return true;

        if (!hasMainTexProperty || !hasCustomMainTexture)
            return true;

        if (string.IsNullOrWhiteSpace(shaderName))
            return true;

        return shaderName.StartsWith(UrpParticlesShaderPrefix, StringComparison.OrdinalIgnoreCase)
            || shaderName.StartsWith(
                BuiltinParticlesShaderPrefix,
                StringComparison.OrdinalIgnoreCase
            )
            || string.Equals(shaderName, ErrorShaderName, StringComparison.OrdinalIgnoreCase);
    }
}
