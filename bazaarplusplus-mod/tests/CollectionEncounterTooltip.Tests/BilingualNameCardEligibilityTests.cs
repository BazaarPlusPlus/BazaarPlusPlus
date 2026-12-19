using BazaarGameShared.Domain.Core.Types;
using BazaarPlusPlus.Game.BilingualItemNames;
using Xunit;

namespace EncounterTooltip.Tests;

public sealed class BilingualNameCardEligibilityTests
{
    [Fact]
    public void Supports_existing_item_and_event_names()
    {
        Assert.True(DesktopBilingualNameCardEligibility.IsSupported(ECardType.Item));
        Assert.True(DesktopBilingualNameCardEligibility.IsSupported(ECardType.EventEncounter));
    }

    [Fact]
    public void Supports_skill_and_reward_names()
    {
        Assert.True(DesktopBilingualNameCardEligibility.IsSupported(ECardType.Skill));
        Assert.True(DesktopBilingualNameCardEligibility.IsSupported(ECardType.EncounterStep));
    }

    [Fact]
    public void Supports_monster_and_pedestal_names()
    {
        Assert.True(DesktopBilingualNameCardEligibility.IsSupported(ECardType.CombatEncounter));
        Assert.True(DesktopBilingualNameCardEligibility.IsSupported(ECardType.PedestalEncounter));
    }

    [Fact]
    public void Leaves_unrequested_card_types_unchanged()
    {
        Assert.False(DesktopBilingualNameCardEligibility.IsSupported(ECardType.PvpEncounter));
        Assert.False(DesktopBilingualNameCardEligibility.IsSupported(ECardType.SocketEffect));
        Assert.False(DesktopBilingualNameCardEligibility.IsSupported(ECardType.PlayerEffect));
    }
}
