using BazaarGameShared.Domain.Core.Types;
using BazaarPlusPlus.Game.SkillAnimations;
using Xunit;

public sealed class SkillAnimationTierTests
{
    [Theory]
    [InlineData(ETier.Bronze, false)]
    [InlineData(ETier.Silver, false)]
    [InlineData(ETier.Gold, true)]
    [InlineData(ETier.Diamond, true)]
    [InlineData(ETier.Legendary, true)]
    [InlineData((ETier)999, false)]
    [InlineData(null, false)]
    public void Only_premium_tiers_animate(ETier? tier, bool expected) =>
        Assert.Equal(expected, SkillAnimationTier.Allows(tier));
}
