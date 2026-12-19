#nullable enable

namespace BazaarPlusPlus.Game.NameOverride;

public static class NameOverrideRules
{
    public const string ReplacementName = "Anonymous";

    public static bool TryGetDisplayNameOverride(
        bool enabled,
        string? originalName,
        out string? replacementName
    )
    {
        replacementName = enabled && originalName != ReplacementName ? ReplacementName : null;
        return replacementName != null;
    }

    public static bool TryGetReplacementName(
        bool enabled,
        string? profileUsername,
        string? originalName,
        out string? replacementName
    )
    {
        // A player literally named Anonymous still needs the numeric ID hidden.
        replacementName =
            enabled
            && !string.IsNullOrWhiteSpace(profileUsername)
            && originalName == profileUsername
                ? ReplacementName
                : null;
        return replacementName != null;
    }

    public static bool ShouldRefreshBanner(
        bool isOpponent,
        string? profileUsername,
        string? currentName,
        string? maskedUsername
    ) =>
        !isOpponent
        && !string.IsNullOrWhiteSpace(profileUsername)
        && !string.IsNullOrWhiteSpace(currentName)
        && (
            currentName == profileUsername
            || currentName == ReplacementName
            || currentName == maskedUsername
        );
}
