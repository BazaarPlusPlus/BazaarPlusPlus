#nullable enable
using BazaarPlusPlus.Core.Game.Lobby;
using BazaarPlusPlus.Infrastructure;
using BazaarPlusPlus.Infrastructure.Logging;
using HarmonyLib;
using Il2CppSkinEdit;
using UnityEngine;
using UnityEngine.UI.Extensions;

namespace BazaarPlusPlus.Android.Patches.TemporaryWorkarounds;

/// <summary>
/// Temporary workaround for broken <see cref="UIParticleSystem"/> exhaust VFX on
/// <c>Skin_PYG_17a_UI_Base_P</c> when displayed on the leaderboard podium
/// (<see cref="ESkinPlacement.CareersScreen"/>).
/// Delete this file together with its desktop twin and
/// <see cref="BrokenUiParticleMaterialPolicy"/> once Tempo fixes the prefab.
/// </summary>
[HarmonyPatch(typeof(SkinEditComponent), nameof(SkinEditComponent.SetPlacement))]
internal static class LeaderboardSkinUiParticleWorkaroundPatch
{
    private const string MainTexProperty = "_MainTex";

    [HarmonyPostfix]
    private static void Postfix(SkinEditComponent __instance, ESkinPlacement placement)
    {
        if (
            AndroidPatchHost.Mode == AndroidPatchMode.Disabled
            || placement != ESkinPlacement.CareersScreen
            || __instance == null
        )
        {
            return;
        }

        try
        {
            var careersRoot =
                __instance._activeGameObject
                ?? __instance.transform.Find(nameof(ESkinPlacement.CareersScreen))?.gameObject;
            if (careersRoot == null)
                return;

            var disabledUiParticles = 0;
            var disabledParticleRenderers = 0;
            var uiParticles = careersRoot.GetComponentsInChildren<UIParticleSystem>(
                includeInactive: true
            );

            foreach (var uiParticle in uiParticles)
            {
                if (uiParticle == null || !IsBroken(uiParticle))
                    continue;

                DisableBrokenUiParticle(uiParticle);
                disabledUiParticles++;
                disabledParticleRenderers += DisableBrokenAncestorRenderers(
                    uiParticle.transform.parent,
                    careersRoot.transform
                );
            }

            if (disabledUiParticles > 0)
            {
                BppLog.InfoEvent(
                    new BppLogEvent(
                        BppLogFeatureScope.Lobby,
                        "lobby.leaderboard_skin_vfx.sanitized",
                        storm: ["skin_name"]
                    ),
                    ("skin_name", __instance.gameObject.name),
                    ("disabled_ui_particles", disabledUiParticles),
                    ("disabled_particle_renderers", disabledParticleRenderers)
                );
            }
        }
        catch (Exception exception)
        {
            BppLog.WarnEvent(
                new BppLogEvent(
                    BppLogFeatureScope.Lobby,
                    "lobby.leaderboard_skin_vfx.failed",
                    storm: ["skin_name"]
                ),
                exception,
                ("skin_name", __instance.gameObject.name)
            );
        }
    }

    private static bool IsBroken(UIParticleSystem uiParticle)
    {
        var material = uiParticle.material;
        var hasMaterial = material != null;
        var isDefaultUiMaterial = hasMaterial && material == uiParticle.defaultMaterial;
        var shaderName = hasMaterial && material!.shader != null ? material.shader.name : null;
        var hasMainTex = hasMaterial && material!.HasProperty(MainTexProperty);
        var mainTexture = hasMainTex ? material!.mainTexture : null;
        var hasCustomMainTexture = mainTexture != null && mainTexture != Texture2D.whiteTexture;

        return BrokenUiParticleMaterialPolicy.IsBrokenUiParticleMaterial(
            hasMaterial,
            isDefaultUiMaterial,
            shaderName,
            hasMainTex,
            hasCustomMainTexture
        );
    }

    private static void DisableBrokenUiParticle(UIParticleSystem uiParticle)
    {
        uiParticle.enabled = false;
        var canvasRenderer = uiParticle.GetComponent<CanvasRenderer>();
        if (canvasRenderer != null)
            canvasRenderer.Clear();

        var particleSystem = uiParticle.GetComponent<ParticleSystem>();
        if (particleSystem != null)
        {
            var main = particleSystem.main;
            main.playOnAwake = false;
            particleSystem.Stop(
                withChildren: false,
                ParticleSystemStopBehavior.StopEmittingAndClear
            );
        }
    }

    private static int DisableBrokenAncestorRenderers(Transform? start, Transform boundary)
    {
        var disabled = 0;
        var current = start;
        while (current != null && current != boundary)
        {
            var renderer = current.GetComponent<ParticleSystemRenderer>();
            if (renderer != null && renderer.enabled)
            {
                renderer.enabled = false;
                var particleSystem = current.GetComponent<ParticleSystem>();
                if (particleSystem != null)
                {
                    var main = particleSystem.main;
                    main.playOnAwake = false;
                    particleSystem.Stop(
                        withChildren: false,
                        ParticleSystemStopBehavior.StopEmittingAndClear
                    );
                }
                disabled++;
            }

            current = current.parent;
        }

        return disabled;
    }
}
