using BazaarPlusPlus.Android.Game.HeroPortraits;
using BazaarPlusPlus.Android.GameInterop;
using BazaarPlusPlus.Android.GameInterop.HeroPortraits;
using BazaarPlusPlus.Android.Host;
using HarmonyLib;
using Il2Cpp;
using Il2CppTheBazaar.Assets.Scripts.ScriptableObjectsScripts;
using Il2CppTheBazaar.Utilities;
using UnityEngine;
using GameTasks = Il2CppSystem.Threading.Tasks;

namespace BazaarPlusPlus.Android.Patches;

// A native task must stay in the game's hands. Only observe its completion through
// the host pump. The disposal token fences observers if the host stops before completion.
internal static class HeroPortraitHooks
{
    internal static AndroidAnimatedHeroPortraitController? Current =>
        AndroidPatchHost.Mode == AndroidPatchMode.Enabled
            ? AndroidPatchHost.Features?.HeroPortraits
            : null;

    internal static AndroidHeroPortraitSkin? Capture(SkinAssetDataSO instance)
    {
        try
        {
            return Current != null && instance is not null && !instance.WasCollected
                ? AndroidHeroPortraitSkin.Capture(instance)
                : null;
        }
        catch (Exception ex)
        {
            AndroidPatchHost.ReportProbeError("hero_portrait_skin", ex);
            return null;
        }
    }

    internal static async Task RecordAsync<T>(
        GameTasks.Task<T> task,
        AndroidHeroPortraitSkin? skin,
        Func<T, Sprite?> read
    )
    {
        if (skin == null || Current is not { } controller)
            return;
        try
        {
            using var scope = AndroidMainThread.Host.Enter();
            var token = controller.DisposedToken;
            var result = await Il2CppTasks.AwaitAsync(
                task,
                "hero portrait",
                cancellationToken: token
            );
            if (!token.IsCancellationRequested)
                controller.Catalog.Record(skin, read(result));
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            AndroidPatchHost.ReportProbeError("hero_portrait_record", ex);
        }
    }
}

[HarmonyPatch(typeof(SkinAssetDataSO), nameof(SkinAssetDataSO.GenerateEncounterData))]
internal static class HeroPortraitGeneratedPatch
{
    [HarmonyPrefix]
    private static void Prefix(SkinAssetDataSO __instance, out AndroidHeroPortraitSkin? __state) =>
        __state = HeroPortraitHooks.Capture(__instance);

    [HarmonyPostfix]
    private static void Postfix(
        AndroidHeroPortraitSkin? __state,
        GameTasks.Task<EncounterAssetDataSO> __result
    ) =>
        _ = HeroPortraitHooks.RecordAsync(
            __result,
            __state,
            static data => PortraitObject.Alive(data) ? data.portraitTextureReference : null
        );
}

[HarmonyPatch(typeof(SkinAssetDataSO), nameof(SkinAssetDataSO.LoadPortraitSpriteAsync))]
internal static class HeroPortraitSpriteLoadedPatch
{
    [HarmonyPrefix]
    private static void Prefix(SkinAssetDataSO __instance, out AndroidHeroPortraitSkin? __state) =>
        __state = HeroPortraitHooks.Capture(__instance);

    [HarmonyPostfix]
    private static void Postfix(
        AndroidHeroPortraitSkin? __state,
        GameTasks.Task<Sprite> __result
    ) => _ = HeroPortraitHooks.RecordAsync(__result, __state, static sprite => sprite);
}

[HarmonyPatch(typeof(EncounterController), nameof(EncounterController.SetupEncounterController))]
internal static class HeroPortraitControllerObservedPatch
{
    [HarmonyPrefix]
    private static void Prefix(
        EncounterController __instance,
        EncounterAssetDataSO encounterData,
        out long __state
    )
    {
        __state = 0;
        try
        {
            if (HeroPortraitHooks.Current is { } controller)
            {
                using var scope = AndroidMainThread.Host.Enter();
                __state = controller.BeforeSetup(__instance, encounterData);
            }
        }
        catch (Exception ex)
        {
            AndroidPatchHost.ReportProbeError("hero_portrait_before_setup", ex);
        }
    }

    [HarmonyPostfix]
    private static void Postfix(
        EncounterController __instance,
        long __state,
        GameTasks.Task __result
    )
    {
        if (HeroPortraitHooks.Current is { } controller)
            _ = ObserveAsync(controller, __instance, __state, __result);
    }

    private static async Task ObserveAsync(
        AndroidAnimatedHeroPortraitController controller,
        EncounterController encounter,
        long generation,
        GameTasks.Task task
    )
    {
        try
        {
            using var scope = AndroidMainThread.Host.Enter();
            var token = controller.DisposedToken;
            controller.Catalog.Observe(encounter);
            try
            {
                await Il2CppTasks.AwaitAsync(task, "hero portrait setup", cancellationToken: token);
            }
            finally
            {
                if (!token.IsCancellationRequested && generation != 0)
                    controller.SetupFinished(encounter, generation);
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            AndroidPatchHost.ReportProbeError("hero_portrait_setup", ex);
        }
    }
}

[HarmonyPatch(typeof(PortraitApplyHelper), nameof(PortraitApplyHelper.ApplyToSpriteRenderer))]
internal static class HeroPortraitAppliedPatch
{
    [HarmonyPostfix]
    private static void Postfix(SpriteRenderer portraitRenderer)
    {
        try
        {
            HeroPortraitHooks.Current?.PortraitApplied(portraitRenderer);
        }
        catch (Exception ex)
        {
            AndroidPatchHost.ReportProbeError("hero_portrait_applied", ex);
        }
    }
}
