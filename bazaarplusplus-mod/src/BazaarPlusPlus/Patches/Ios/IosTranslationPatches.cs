#pragma warning disable CS0436
#nullable enable
using BazaarPlusPlus.Host.Ios;
using HarmonyLib;
using Networking;
using TheBazaar.AppFramework;
using TheBazaar.DataManagement;
using TheBazaar.Localization;

namespace BazaarPlusPlus.Patches.Ios;

/// <summary>
/// Falls back to bundled <c>StreamingAssets/translations/&lt;locale&gt;.bytes</c> on iOS when the
/// writable CDN translation cache file does not exist yet.
/// </summary>
[HarmonyPatch(typeof(LocalizationService), "GetCdnTranslationPath", typeof(string))]
internal static class IosBundledTranslationFallbackPatch
{
    [HarmonyPrepare]
    private static bool Prepare() => IosDirectLoginConfig.IsEnabled;

    [HarmonyPostfix]
    private static void Postfix(string locale, ref string __result)
    {
        __result = IosTranslationPolicy.ResolveTranslationPath(__result, locale);
    }
}

/// <summary>
/// Limits first-boot translation downloads on iOS to the single active locale instead of fetching
/// all 12 supported locales concurrently (~13 MB).
/// </summary>
[HarmonyPatch(
    typeof(DataDownloader),
    nameof(DataDownloader.DownloadTranslationsAsync),
    typeof(CancellationToken)
)]
internal static class IosActiveLocaleDownloadPatch
{
    [HarmonyPrepare]
    private static bool Prepare() => IosDirectLoginConfig.IsEnabled;

    [HarmonyPrefix]
    private static bool Prefix(CancellationToken cancellationToken, ref Task<bool> __result)
    {
        __result = IosTranslationPolicy.DownloadActiveLocaleAsync(cancellationToken);
        return false;
    }
}

/// <summary>
/// Downloads a newly selected locale on demand on iOS when the player switches language in
/// Settings, while still falling back to bundled translations if offline.
/// </summary>
[HarmonyPatch(
    typeof(LocalizationService),
    nameof(LocalizationService.SetLocaleAsync),
    typeof(string),
    typeof(CancellationToken)
)]
internal static class IosOnDemandLocaleSwitchPatch
{
    private static readonly AsyncLocal<bool> Bypass = new();

    [HarmonyPrepare]
    private static bool Prepare() => IosDirectLoginConfig.IsEnabled;

    [HarmonyPrefix]
    private static bool Prefix(
        LocalizationService __instance,
        string code,
        CancellationToken cancellationToken,
        ref Task __result
    )
    {
        if (Bypass.Value)
            return true;

        var effectiveCode = LocalizationService.ResolveEffectiveLocale(code);
        var supportedLocales = Services.TryGet<ServersHealthService>(out _)?.SupportedLocales;
        if (
            !IosTranslationPolicy.ShouldDownloadOnLocaleSwitch(
                effectiveCode,
                supportedLocales?.Select(locale => locale?.Id),
                out var targetLocale
            )
            || targetLocale == null
        )
            return true;

        __result = IosTranslationPolicy.DownloadThenSetLocaleAsync(
            __instance,
            code,
            targetLocale,
            cancellationToken,
            Bypass
        );
        return false;
    }
}
