using BazaarPlusPlus.Android.Game;
using BazaarPlusPlus.Game.RunSkillImpact;
using Il2CppBazaarGameShared.Domain.Runs;
using Xunit;
using Section = Il2CppBazaarGameShared.Domain.Targeting.ETargetCardSectionTargetSection;

namespace AndroidHost.Tests;

public sealed class AndroidRunSkillImpactTests
{
    [Theory]
    [InlineData(ERunState.Combat, null, true)]
    [InlineData(ERunState.PVPCombat, null, false)]
    [InlineData(null, "Combat", true)]
    [InlineData(null, "PVPCombat", false)]
    [InlineData(ERunState.Loot, "Combat", null)]
    [InlineData(null, null, null)]
    public void Combat_mode_uses_the_transition_only_when_the_state_is_absent(
        ERunState? state,
        string? transition,
        bool? expectedPve
    ) => Assert.Equal(expectedPve, AndroidRunSkillImpactFeed.CombatMode(state, transition));

    [Theory]
    [InlineData(Section.AbsolutePlayerSkills, RunSkillSectionScope.SelfSkills)]
    [InlineData(Section.SelfBoard, RunSkillSectionScope.SelfBoard)]
    [InlineData(Section.SelfHandAndStash, RunSkillSectionScope.SelfHandAndStash)]
    [InlineData(Section.AbsolutePlayerHandAndStash, RunSkillSectionScope.SelfHandAndStash)]
    [InlineData(Section.SelfHand, RunSkillSectionScope.SelfHand)]
    [InlineData(Section.SelfStash, RunSkillSectionScope.SelfStash)]
    [InlineData(Section.SelectionSet, RunSkillSectionScope.SelectionSet)]
    [InlineData(Section.OpponentSkills, RunSkillSectionScope.Other)]
    [InlineData(Section.OpponentHandAndStash, RunSkillSectionScope.Other)]
    public void Card_count_prerequisites_keep_player_and_opponent_sections_separate(
        Section section,
        RunSkillSectionScope expected
    ) => Assert.Equal(expected, AndroidRunSkillTemplateProvider.Scope(section));
}
