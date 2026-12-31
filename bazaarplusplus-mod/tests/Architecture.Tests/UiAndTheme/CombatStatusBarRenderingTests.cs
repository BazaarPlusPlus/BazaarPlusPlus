using Xunit;

namespace Architecture.Tests;

public sealed class CombatStatusBarRenderingTests
{
    [Theory]
    [InlineData("BazaarPlusPlus.Game.FullRunReplay.DesktopFullRunReplayHud")]
    [InlineData("BazaarPlusPlus.Mobile.FullRunReplay.TouchFullRunReplayHud")]
    [InlineData("BazaarPlusPlus.Mobile.FullRunReplay.FullRunReplayCard")]
    public void Replay_action_labels_never_project_world_targets(string type)
    {
        foreach (var build in CompiledArtifacts.Builds)
            Assert.DoesNotContain(
                build.Type(type).Instructions,
                op =>
                    op.Targets("UnityEngine.Camera", "WorldToScreenPoint")
                    || op.Targets("UnityEngine.RectTransformUtility", "WorldToScreenPoint")
            );
    }

    [Fact]
    public void Controls_render_above_the_scene_without_using_portrait_depth_or_sorting()
    {
        foreach (var build in CompiledArtifacts.Builds)
        {
            var controls = build.Type("BazaarPlusPlus.Game.CombatStatusBar.CombatStatusBar");
            Assert.DoesNotContain(
                controls.Instructions,
                instruction =>
                    instruction.Targets("UnityEngine.Renderer", "get_sortingOrder")
                    || instruction.Targets("UnityEngine.Renderer", "get_bounds")
            );
        }
    }
}
