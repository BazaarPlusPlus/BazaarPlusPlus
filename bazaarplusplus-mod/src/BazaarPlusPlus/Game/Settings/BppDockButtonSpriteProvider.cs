#nullable enable
using BazaarPlusPlus.GameInterop.NativeSkin;
using BazaarPlusPlus.Infrastructure;
using BazaarPlusPlus.Infrastructure.Logging;
using UnityEngine;

namespace BazaarPlusPlus.Game.Settings;

internal static class BppDockButtonSpriteProvider
{
    private static readonly Dictionary<BppDockButtonSpriteId, Sprite?> CachedSprites = [];

    internal static Sprite? Get(
        BppDockButtonSpriteId spriteId = BppDockButtonSpriteId.CollectionPanel
    )
    {
        if (CachedSprites.TryGetValue(spriteId, out var cachedSprite))
            return cachedSprite;

        var spec = Resolve(spriteId);
        var sprite = LoadSprite(spec.ResourceSuffix, spec.SpriteName, spec.ResourceId);
        CachedSprites[spriteId] = sprite;
        return sprite;
    }

    private static (
        string ResourceSuffix,
        string SpriteName,
        SettingsDockSpriteResourceId ResourceId
    ) Resolve(BppDockButtonSpriteId spriteId) =>
        spriteId switch
        {
            BppDockButtonSpriteId.TenWinBuilds => (
                "Resources.DockButtons.ten-win-builds-icon.png",
                "TenWinBuilds",
                SettingsDockSpriteResourceId.TenWinBuildsIcon
            ),
            BppDockButtonSpriteId.ReplayExport => (
                "Resources.DockButtons.replay-export-icon.png",
                "ReplayExport",
                SettingsDockSpriteResourceId.ReplayExportIcon
            ),
            BppDockButtonSpriteId.ReplayRecording => (
                "Resources.DockButtons.replay-recording-icon.png",
                "ReplayRecording",
                SettingsDockSpriteResourceId.ReplayRecordingIcon
            ),
            BppDockButtonSpriteId.ReplayView => (
                "Resources.DockButtons.replay-view-icon.png",
                "ReplayView",
                SettingsDockSpriteResourceId.ReplayViewIcon
            ),
            BppDockButtonSpriteId.ReplayRetry => (
                "Resources.DockButtons.replay-retry-icon.png",
                "ReplayRetry",
                SettingsDockSpriteResourceId.ReplayRetryIcon
            ),
            _ => (
                "Resources.DockButtons.collection-panel-icon.png",
                "CollectionPanel",
                SettingsDockSpriteResourceId.CollectionPanelIcon
            ),
        };

    private static Sprite? LoadSprite(
        string resourceSuffix,
        string spriteName,
        SettingsDockSpriteResourceId resourceId
    )
    {
        var assembly = typeof(BppDockButtonSpriteProvider).Assembly;
        var resourceName = assembly
            .GetManifestResourceNames()
            .FirstOrDefault(name =>
                name.EndsWith(resourceSuffix, StringComparison.OrdinalIgnoreCase)
            );
        if (resourceName == null)
        {
            ReportDegraded(SettingsLogReasonCode.ResourceMissing, resourceId);
            return null;
        }

        using var stream = assembly.GetManifestResourceStream(resourceName);
        if (stream == null)
        {
            ReportDegraded(SettingsLogReasonCode.ResourceStreamUnavailable, resourceId);
            return null;
        }

        var sprite = DesktopNativeSkin.DecodeSprite(
            stream,
            $"BPP_{spriteName}_Texture",
            format: TextureFormat.ARGB32
        );
        if (sprite == null)
        {
            ReportDegraded(SettingsLogReasonCode.ResourceDecodeFailed, resourceId);
            return null;
        }
        sprite.name = $"BPP_{spriteName}_Sprite";
        return sprite;
    }

    private static void ReportDegraded(
        SettingsLogReasonCode reasonCode,
        SettingsDockSpriteResourceId resourceId
    ) =>
        BppLog.WarnEvent(
            new BppLogEvent(
                BppLogFeatureScope.Settings,
                "settings.dock_sprite.degraded",
                storm: ["reason_code"]
            ),
            ("reason_code", reasonCode),
            ("resource_id", resourceId)
        );
}

internal enum BppDockButtonSpriteId
{
    CollectionPanel,
    TenWinBuilds,
    ReplayExport,
    ReplayRecording,
    ReplayView,
    ReplayRetry,
}
