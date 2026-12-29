#nullable enable

namespace BazaarPlusPlus.Game.Haptics;

public enum HapticCue
{
    SoftTick = 0,
    ButtonTap = 1,
    EventSelect = 2,
    CardDrop = 3,
    CoinClink = 4,
    Reroll = 5,
    UpgradeSpark = 6,
    SoftReject = 7,
    CombatImpactWin = 8,
    CombatImpactLoss = 9,
    VictoryBanner = 10,
    DefeatBanner = 11,
}

public enum HapticCombatant
{
    Player = 0,
    Opponent = 1,
}

public readonly record struct HapticCardSlot(
    string InstanceId,
    bool IsPlayerOwned,
    int Section,
    int LeftSocketId
);

public readonly record struct HapticCombatResult(
    HapticCombatant Winner,
    HapticCombatant Loser,
    bool IsDraw
);
