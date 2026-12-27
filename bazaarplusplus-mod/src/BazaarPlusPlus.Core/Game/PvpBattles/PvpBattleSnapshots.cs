#nullable enable
namespace BazaarPlusPlus.Game.PvpBattles;

public sealed class PvpBattleSnapshots
{
    // Full-run playback already has the live run. These opening values stay in memory.
    internal IReadOnlyDictionary<string, int>? PlayerAttributes { get; init; }
    internal int? PlayerUnlockedHandSockets { get; init; }
    internal int? PlayerUnlockedStashSockets { get; init; }

    public PvpBattleCardSetCapture PlayerHand { get; set; } = new();

    public PvpBattleCardSetCapture PlayerSkills { get; set; } = new();

    public PvpBattleCardSetCapture OpponentHand { get; set; } = new();

    public PvpBattleCardSetCapture OpponentSkills { get; set; } = new();
}
