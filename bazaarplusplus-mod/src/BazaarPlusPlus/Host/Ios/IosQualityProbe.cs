using System.Reflection;
using BazaarPlusPlus.Infrastructure;
using BazaarPlusPlus.Infrastructure.Logging;
using UnityEngine;
using UnityEngine.Rendering;

namespace BazaarPlusPlus.Host.Ios;

internal static class IosQualityProbe
{
    internal static bool Logged { get; private set; }

    internal static void TryLog(RenderPipelineAsset? asset)
    {
        if (Logged || asset == null)
            return;
        Logged = true;
        try
        {
            BppLog.InfoEvent(
                new BppLogEvent(BppLogFeatureScope.Touch, "touch.ios.quality"),
                ("screen", $"{Screen.width}x{Screen.height}"),
                ("qualityLevel", QualitySettings.GetQualityLevel()),
                (
                    "quality",
                    Format(
                        typeof(QualitySettings),
                        null,
                        "antiAliasing",
                        "shadowCascades",
                        "shadowDistance",
                        "shadowResolution",
                        "vSyncCount",
                        "globalTextureMipmapLimit"
                    )
                ),
                (
                    "urp",
                    Format(
                        asset.GetType(),
                        asset,
                        "renderScale",
                        "msaaSampleCount",
                        "supportsHDR",
                        "supportsCameraOpaqueTexture",
                        "supportsCameraDepthTexture",
                        "shadowDistance",
                        "shadowCascadeCount",
                        "mainLightShadowmapResolution",
                        "additionalLightsRenderingMode"
                    )
                )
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
