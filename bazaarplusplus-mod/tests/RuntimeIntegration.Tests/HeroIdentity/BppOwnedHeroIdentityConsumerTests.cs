using BazaarGameShared.Domain.Core.Types;
using BazaarPlusPlus.Game.CombatReplay;
using BazaarPlusPlus.GameInterop.Heroes;
using Xunit;

namespace HeroIdentity.Tests;

public sealed class BppOwnedHeroIdentityConsumerTests
{
    private enum LegacyHero
    {
        Common,
        Vanessa,
    }

    [Fact]
    public void Portrait_tier_accepts_recorded_rank_names_and_leaves_unknown_ranks_unset()
    {
        Assert.Equal(ETier.Bronze, ReplayIdentity.ParseRank<ETier>(" bronze "));
        Assert.Null(ReplayIdentity.ParseRank<ETier>("UnknownRank"));
        Assert.Null(ReplayIdentity.ParseRank<ETier>(null));
    }

    [Theory]
    [InlineData("Hero8")]
    [InlineData("TheDragons")]
    public void Replay_manifest_aliases_resolve_to_current_runtime_hero(string heroId)
    {
        Assert.True(ReplayIdentity.TryParseHero(heroId, EHero.Common, out var hero));
        Assert.True(TheDragonsHeroIdentity.IsTheDragons(hero));
    }

    [Fact]
    public void Replay_manifest_alias_degrades_when_runtime_exposes_neither_name()
    {
        Assert.False(ReplayIdentity.TryParseHero("TheDragons", LegacyHero.Common, out _));
    }

    [Fact]
    public void Replay_manifest_preserves_existing_case_insensitive_non_alias_parsing()
    {
        Assert.True(ReplayIdentity.TryParseHero("vanessa", EHero.Common, out var hero));
        Assert.Equal(EHero.Vanessa, hero);
        Assert.False(ReplayIdentity.TryParseHero("UnknownHero", EHero.Common, out _));
    }
}
