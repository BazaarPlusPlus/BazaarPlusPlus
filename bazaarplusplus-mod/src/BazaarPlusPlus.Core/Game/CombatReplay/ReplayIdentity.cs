#nullable enable
using BazaarPlusPlus.Core.GameState;

namespace BazaarPlusPlus.Game.CombatReplay;

// Replay manifests contain enum names from the recording client. Resolve them against
// the playback client's Mono or IL2CPP enums, including builds predating TheDragons.
public static class ReplayIdentity
{
    public static bool TryParseHero<THero>(string? id, THero common, out THero hero)
        where THero : struct, Enum
    {
        hero = default;
        if (string.IsNullOrWhiteSpace(id))
            return false;

        var name = id.Trim();
        var parsed = TheDragonsHeroId.IsAlias(name)
            ? Enum.TryParse(TheDragonsHeroId.CanonicalId, out hero)
                || Enum.TryParse(TheDragonsHeroId.LegacyId, out hero)
            : Enum.TryParse(name, ignoreCase: true, out hero);
        return parsed && Enum.IsDefined(typeof(THero), hero) && !hero.Equals(common);
    }

    public static bool ShouldRestoreMenu<THero>(THero current, THero? replay)
        where THero : struct, Enum => replay.HasValue && current.Equals(replay.Value);

    // OpponentRank also selects the portrait tier. Unknown ranks leave the native rank
    // unset and the portrait falls back to Bronze.
    public static T? ParseRank<T>(string? rank)
        where T : struct, Enum =>
        !string.IsNullOrWhiteSpace(rank) && Enum.TryParse(rank.Trim(), true, out T parsed)
            ? parsed
            : null;
}
