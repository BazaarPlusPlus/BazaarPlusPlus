using Xunit;

namespace Architecture.Tests;

public sealed class IosCompositionTests
{
    [Fact]
    public void Pause_reaches_persistence_and_resume_restarts_discovery()
    {
        foreach (var build in CompiledArtifacts.Builds)
        {
            var chain = new[]
            {
                "BazaarPlusPlus.Host.Ios.IosPlugin",
                "BazaarPlusPlus.Host.DesktopHostRuntime",
                "BazaarPlusPlus.DesktopComposition",
            };
            var methods = chain
                .Select(type =>
                    build.Type(type).Methods.Single(m => m.Name == "OnApplicationPause")
                )
                .ToArray();
            for (var i = 0; i < methods.Length - 1; ++i)
                Assert.Contains(
                    methods[i].Instructions,
                    op => op.Targets(chain[i + 1], "OnApplicationPause")
                );
            var calls = methods[^1].Instructions;
            Assert.Contains(
                calls,
                op =>
                    op.Targets("BazaarPlusPlus.Game.BundlePipeline.BundleSealCoordinator", "Resume")
            );
            Assert.Equal(
                new[] { "FlushPendingWrites", "Flush", "Pause" },
                calls
                    .Where(op =>
                        op.Targets(
                            "BazaarPlusPlus.Game.RunLogging.RunLoggingModule",
                            "FlushPendingWrites"
                        )
                        || op.Targets(
                            "BazaarPlusPlus.Game.RunSkillImpact.RunSkillImpactModule",
                            "Flush"
                        )
                        || op.Targets(
                            "BazaarPlusPlus.Game.BundlePipeline.BundleSealCoordinator",
                            "Pause"
                        )
                    )
                    .Select(op => op.TargetMember)
            );
        }
    }

    [Fact]
    public void Touch_hud_drives_subtitles_and_urp_without_changing_input_resolution()
    {
        foreach (var build in CompiledArtifacts.Builds)
        {
            var composition = build.Type("BazaarPlusPlus.DesktopComposition").Instructions;
            Assert.Contains(
                composition,
                op => op.Targets("BazaarPlusPlus.DesktopComposition", "get_SettingsTarget")
            );
            Assert.Contains(
                composition,
                op => op.Targets("BazaarPlusPlus.DesktopComposition", "get_BundlePlatform")
            );
            var mount = build.Type("BazaarPlusPlus.Host.TouchHudMount").Instructions;
            Assert.Contains(
                mount,
                op => op.Targets("BazaarPlusPlus.Host.TouchVoicePlayback", "Tick")
            );
            Assert.Contains(mount, op => op.Targets("BazaarPlusPlus.Host.TouchGraphics", "Tick"));
            var playback = build.Type("BazaarPlusPlus.Host.TouchVoicePlayback").Instructions;
            Assert.Contains(
                playback,
                op => op.Targets("BazaarPlusPlus.Mobile.Hud.TouchVoiceSubtitle", "Show")
            );
            Assert.Contains(
                playback,
                op =>
                    op.Targets(
                        "BazaarPlusPlus.Game.VoiceSubtitles.VoiceLineDisplay",
                        "ProcessQueuedShows"
                    )
            );
            var graphics = build.Type("BazaarPlusPlus.Host.TouchGraphics").Instructions;
            Assert.Contains(
                graphics,
                op => op.Targets("UnityEngine.Application", "set_targetFrameRate")
            );
            Assert.Contains(graphics, op => op.TargetMember == "set_RenderScale");
            Assert.DoesNotContain(
                graphics,
                op => op.Targets("UnityEngine.Screen", "SetResolution")
            );
        }
    }
}
