#nullable enable
namespace BazaarPlusPlus.Core.Events;

// Published synchronously on the desktop main thread, before replay persistence starts.
public sealed record PvpBattleCaptured(string? RunId, string BattleId, int? Day);
