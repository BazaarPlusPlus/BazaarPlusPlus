namespace BazaarPlusPlus.Core.Audio;

public static class FmodBankPolicy
{
    private static readonly HashSet<string> BuiltInProtectedBanks = new(
        StringComparer.OrdinalIgnoreCase
    )
    {
        "Master",
        "Master.strings",
        "Master.assets",
        "Common",
        "Common.assets",
        "Menu",
        "Menu.assets",
        "SFX",
        "SFX.assets",
        "UI",
        "UI.assets",
    };

    public static bool IsProtectedBank(
        string? bankName,
        IReadOnlyCollection<string>? additionalProtectedBanks = null
    )
    {
        if (string.IsNullOrWhiteSpace(bankName))
            return true;

        var trimmed = bankName!.Trim();
        if (BuiltInProtectedBanks.Contains(trimmed))
            return true;

        if (additionalProtectedBanks != null)
        {
            foreach (var protectedName in additionalProtectedBanks)
            {
                if (
                    !string.IsNullOrWhiteSpace(protectedName)
                    && (
                        string.Equals(bankName, protectedName, StringComparison.OrdinalIgnoreCase)
                        || string.Equals(
                            trimmed,
                            protectedName.Trim(),
                            StringComparison.OrdinalIgnoreCase
                        )
                    )
                )
                    return true;
            }
        }

        return false;
    }

    public static IReadOnlyList<string> SelectMusicBanksForFullSweep(
        IEnumerable<string>? musicBanks,
        IReadOnlyCollection<string>? additionalProtectedBanks = null,
        IReadOnlyCollection<string>? pendingMusicBanks = null
    )
    {
        if (musicBanks == null)
            return Array.Empty<string>();
        var seen =
            pendingMusicBanks == null
                ? new HashSet<string>(StringComparer.Ordinal)
                : new HashSet<string>(pendingMusicBanks, StringComparer.Ordinal);
        var result = new List<string>();
        foreach (var bank in musicBanks)
            if (seen.Add(bank) && !IsProtectedBank(bank, additionalProtectedBanks))
                result.Add(bank);
        return result;
    }
}
