using System.Reflection;
using Architecture.Tests;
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

    [Fact]
    public void Host_uses_single_card_lookups_and_unboxes_game_fields()
    {
        var path = typeof(AndroidRunSkillImpactTests)
            .Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .Single(a => a.Key == "BppAndroidHostAssembly")
            .Value!;
        var host = CompiledAssembly.Load(path);
        var feed = host.Types.Single(t =>
            t.FullName == "BazaarPlusPlus.Android.Game.AndroidRunSkillImpactFeed"
        );
        var observe = feed.Methods.Single(m => m.Name == "ObserveMessage").Instructions.ToList();
        var gate = observe.FindIndex(i => i.TargetMember == "get_EnableRunSkillImpactConfig");
        Assert.True(gate > 0);
        Assert.Contains(observe.Take(gate), i => i.TargetMember == "Reset");
        Assert.Contains(observe.Skip(gate), i => i.TargetMember == "Combat");
        var combat = feed.Methods.Single(m => m.Name == "Combat").Instructions;
        Assert.Contains(combat, i => i.TargetMember == "il2cpp_object_get_class");
        var game = feed.Methods.Single(m => m.Name == "Game").Instructions;
        Assert.Single(game, i => i.TargetMember == "get_Events");
        Assert.Contains(game, i => i.TargetMember == "Classify");
        var classify = feed.Methods.Single(m => m.Name == "Classify").Instructions;
        Assert.Contains(classify, i => i.TargetMember == "il2cpp_object_get_class");
        Assert.Contains(classify, i => i.TargetMember == "TryGetValue");
        Assert.Contains(classify, i => i.TargetMember == "ResolveKind");
        var calls = host
            .Types.SelectMany(t => t.Instructions)
            .Where(i => i.IsMemberAccess)
            .ToArray();
        Assert.Contains(calls, i => i.TargetMember == "GetCardById");
        Assert.DoesNotContain(calls, i => i.TargetMember == "GetCardMap");

        var projections = host
            .Types.Where(t =>
                t.FullName.StartsWith(
                    "BazaarPlusPlus.Android.Game.AndroidRunSkill",
                    StringComparison.Ordinal
                )
            )
            .SelectMany(t => t.Instructions)
            .Where(i => i.IsMemberAccess)
            .ToArray();
        Assert.Contains(projections, i => i.Targets("Il2CppTheBazaar.Data", "ContainsCard"));
        Assert.Contains(projections, i => i.Targets("Il2CppTheBazaar.Data", "GetCard"));
        Assert.Contains(
            projections,
            i => i.Targets("BazaarPlusPlus.Android.GameInterop.AndroidGameIds", "Unboxed")
        );
    }
}
