using BazaarPlusPlus.Game.CombatReplay;
using Xunit;

namespace SavedReplayPlayback.Tests;

public sealed class ReplaySavedStateRulesTests
{
    [Theory]
    [InlineData(" Ghost ", null, "ghOST ", null, true)]
    [InlineData(" Ghost ", null, "ghOST ", 0, true)]
    [InlineData(null, " 123 ", "123", 0, true)]
    [InlineData(" ", "LOCAL", " local", null, true)]
    [InlineData("local", "local", "local", 1, false)]
    [InlineData("other", "local", "local", 0, false)]
    [InlineData(null, "other", "local", null, false)]
    [InlineData(null, null, "local", 0, false)]
    [InlineData("local", null, null, null, false)]
    [InlineData(" ", " ", " ", 0, false)]
    public void Local_skin_requires_a_matching_account_and_no_recorded_skins(
        string? loadoutId,
        string? manifestId,
        string? localId,
        int? skinCount,
        bool expected
    ) =>
        Assert.Equal(
            expected,
            ReplaySavedStateRules.UseLocalOpponentSkin(loadoutId, manifestId, localId, skinCount)
        );
}
