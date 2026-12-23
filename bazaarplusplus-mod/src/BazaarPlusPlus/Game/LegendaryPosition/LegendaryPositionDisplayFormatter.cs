#nullable enable
using System.Globalization;
using BazaarPlusPlus.Core.Config;
using BazaarPlusPlus.GameInterop;

namespace BazaarPlusPlus.Game.LegendaryPosition;

internal static class LegendaryPositionDisplayFormatter
{
    private static BppSettings? _config;

    public static void Install(BppSettings config) =>
        _config = config ?? throw new ArgumentNullException(nameof(config));

    public static void Reset() => _config = null;

    private static BppSettings Config =>
        _config
        ?? throw new InvalidOperationException(
            "LegendaryPositionDisplayFormatter.Install must be called at startup."
        );

    internal static string Format(string? currentText, int? fallbackPosition)
    {
        var mode = Config.LegendaryPositionDisplayModeConfig.Value;

        return mode switch
        {
            LegendaryPositionDisplayMode.Blank => string.Empty,
            LegendaryPositionDisplayMode.Fixed999999 => "999999",
            LegendaryPositionDisplayMode.PositionWithRating => FormatPositionWithRating(
                currentText,
                fallbackPosition
            ),
            _ => currentText
                ?? fallbackPosition?.ToString(CultureInfo.CurrentCulture)
                ?? string.Empty,
        };
    }

    private static string FormatPositionWithRating(string? currentText, int? fallbackPosition)
    {
        var position = ResolvePosition(fallbackPosition);
        BppClientCacheBridge.TryGetPlayerRankSnapshot(out _, out var peakRating, out _);
        if (!position.HasValue || !peakRating.HasValue)
            return currentText
                ?? fallbackPosition?.ToString(CultureInfo.CurrentCulture)
                ?? string.Empty;

        return $"#{position.Value} | {peakRating.Value}";
    }

    private static int? ResolvePosition(int? fallbackPosition)
    {
        return
            BppClientCacheBridge.TryGetPlayerLeaderboardPosition(out var cachedPosition)
            && cachedPosition.HasValue
            ? cachedPosition
            : fallbackPosition;
    }
}
