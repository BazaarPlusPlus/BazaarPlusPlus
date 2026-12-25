using System.Reflection;
using BazaarPlusPlus.Infrastructure;
using BazaarPlusPlus.Infrastructure.Logging;
using UnityEngine;
using UnityEngine.Rendering;

namespace BazaarPlusPlus.Host.Ios;

internal static class IosQualityProbe
{
    private static readonly string[] QualityProperties =
    [
        "antiAliasing",
        "shadows",
        "shadowCascades",
        "shadowDistance",
        "shadowResolution",
        "vSyncCount",
        "globalTextureMipmapLimit",
    ];

    internal static readonly string[] UrpProperties =
    [
        "renderScale",
        "msaaSampleCount",
        "supportsHDR",
        "supportsCameraOpaqueTexture",
        "supportsCameraDepthTexture",
        "shadowDistance",
        "shadowCascadeCount",
        "mainLightShadowmapResolution",
        "supportsSoftShadows",
        "additionalLightsRenderingMode",
    ];

    internal static bool Logged { get; private set; }

    internal static string FormatQuality() =>
        Format(typeof(QualitySettings), null, QualityProperties);

    internal static string FormatUrp(RenderPipelineAsset asset) =>
        Format(asset.GetType(), asset, UrpProperties);

    internal static void TryLog(
        RenderPipelineAsset? asset,
        string? initialQuality = null,
        string? initialUrp = null
    )
    {
        if (Logged || asset == null)
            return;
        Logged = true;
        try
        {
            var currentQuality = FormatQuality();
            var currentUrp = FormatUrp(asset);
            BppLog.InfoEvent(
                new BppLogEvent(BppLogFeatureScope.Touch, "touch.ios.quality"),
                ("screen", $"{Screen.width}x{Screen.height}"),
                ("qualityLevel", QualitySettings.GetQualityLevel()),
                ("quality", initialQuality ?? currentQuality),
                ("urp", initialUrp ?? currentUrp),
                ("appliedQuality", currentQuality),
                ("appliedUrp", currentUrp)
            );
        }
        catch (Exception exception)
        {
            BppLog.WarnEvent(
                new BppLogEvent(BppLogFeatureScope.Touch, "touch.ios.quality_failed"),
                exception
            );
        }
    }

    internal static string Format(Type type, object? instance, params string[] names)
    {
        var flags =
            BindingFlags.Public | (instance == null ? BindingFlags.Static : BindingFlags.Instance);
        return string.Join(
            " ",
            names.Select(name =>
            {
                try
                {
                    var value = type.GetProperty(name, flags)?.GetValue(instance);
                    return FormattableString.Invariant($"{name}={value ?? "unavailable"}");
                }
                catch (Exception)
                {
                    return name + "=unavailable";
                }
            })
        );
    }
}
