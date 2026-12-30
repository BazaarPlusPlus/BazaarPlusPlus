using Xunit;

namespace Architecture.Tests;

public sealed class IosCompositionTests
{
    private static void AssertSkippedWhenTrue(
        IEnumerable<IlInstruction> instructions,
        string source
    )
    {
        var guard = instructions
            .SkipWhile(op => (op.TargetMember ?? op.OpCode) != source)
            .Skip(1)
            .Select(op => op.OpCode)
            .ToArray();
        // Release branches directly. Debug stores the negated condition in a local first.
        Assert.True(
            guard is ["brtrue.s" or "brtrue", ..]
                || (
                    guard is ["ldc.i4.0", "ceq", ..]
                    && guard.Any(op => op is "brfalse.s" or "brfalse")
                ),
            string.Join(" ", guard)
        );
    }

    [Fact]
    public void Mobile_skips_impact_registration_and_projection_but_publishes_combat_events()
    {
        foreach (var build in CompiledArtifacts.Builds)
        {
            var register = build
                .Type("BazaarPlusPlus.DesktopComposition")
                .Instructions.SkipWhile(op =>
                    op.TargetMember != "_combatStatusBarModule" || op.OpCode != "ldfld"
                )
                .TakeWhile(op => op.TargetMember != "_postCombatImpactModule")
                .ToArray();
            AssertSkippedWhenTrue(register, "get_IsMobile");

            var prefix = build
                .Type("BazaarPlusPlus.Patches.Combat.CombatSimPatch")
                .Methods.Single(m => m.Name == "Prefix")
                .Instructions;
            var projection = prefix
                .SkipWhile(op => op.TargetMember != "Publish")
                .TakeWhile(op => op.TargetMember != "ObserveCombatSimulation")
                .ToArray();
            AssertSkippedWhenTrue(projection, "get_IsMobile");
            Assert.Contains(prefix, op => op.TargetMember == "ObserveCombatSimulation");
        }
    }

    [Fact]
    public void Touch_card_rental_resets_pooled_preview_state_before_setup_and_on_return()
    {
        const string preview = "TheBazaar.UI.CardPreviewBase";
        const string setup = "BazaarPlusPlus.GameInterop.Cards.NativeCardSetUp";
        const string backend = "BazaarPlusPlus.GameInterop.Touch.TouchCardRentalBackend";
        const string board = "BazaarPlusPlus.GameInterop.MonsterBoardPreview.NativeBoardCardRental";

        static bool CallsReset(IlInstruction op) =>
            op.OpCode == "call" && op.Targets(setup, "ResetForReuse");
        static bool CallsSetUp(IlInstruction op) =>
            op.OpCode is "call" or "callvirt" && op.Targets(preview, "SetUp");

        foreach (var build in CompiledArtifacts.Builds)
        {
            var reset = build
                .Type(setup)
                .Methods.Single(m => m.Name == "ResetForReuse")
                .Instructions;
            Assert.Contains(
                reset,
                op => op.OpCode == "stfld" && op.Targets(preview, "_clientCard")
            );
            Assert.Contains(
                reset,
                op => op.OpCode is "stfld" or "ldflda" && op.Targets(preview, "_enchantmentType")
            );

            var methods = build.Type(backend).Methods;
            var begin = methods.Single(m => m.Name == "BeginSetUp").Instructions;
            Assert.Contains(begin, CallsSetUp);
            Assert.Contains(begin.TakeWhile(op => !CallsSetUp(op)), CallsReset);
            foreach (var name in new[] { "Park", "Detach" })
                Assert.Contains(methods.Single(m => m.Name == name).Instructions, CallsReset);

            Assert.DoesNotContain(
                build
                    .Types.Where(type => type.FullName is not (backend or board))
                    .SelectMany(type => type.Methods),
                method => method.Instructions.Any(CallsSetUp)
            );
        }
    }

    [Theory]
    [InlineData("TryReadShown")]
    [InlineData("Release")]
    public void Touch_tooltip_releases_upgrade_visual_before_replacing_or_clearing_the_card(
        string method
    )
    {
        const string host = "BazaarPlusPlus.Game.Tooltips.TouchTooltipPreviewHost";
        foreach (var build in CompiledArtifacts.Builds)
        {
            var calls = build.Type(host).Methods.Single(m => m.Name == method).Instructions;
            var beforeChange = calls
                .TakeWhile(op => !(op.OpCode == "stfld" && op.Targets(host, "_cardInstance")))
                .ToList();
            var release = Assert.Single(
                beforeChange,
                op =>
                    op.Targets(
                        "BazaarPlusPlus.Game.Tooltips.UpgradePreviewCardLatch",
                        "ReleaseStale"
                    )
            );
            var argument = beforeChange.TakeWhile(op => op != release).LastOrDefault();
            Assert.Equal(
                method == "TryReadShown",
                argument?.TargetMember is "get_CardInstance" or "CardInstance"
            );
            if (method == "TryReadShown")
                Assert.DoesNotContain(
                    calls,
                    op => op.Targets("BazaarPlusPlus.Game.Tooltips.TouchUpgradePreview", "End")
                );
        }
    }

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
            AssertSkippedWhenTrue(calls.TakeWhile(op => op.TargetMember != "Resume"), "ldarg.1");
            Assert.Contains(
                calls
                    .SkipWhile(op => op.TargetMember != "Resume")
                    .TakeWhile(op => op.TargetMember != "FlushPendingWrites"),
                op => op.OpCode is "ret" or "br.s" or "br"
            );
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
    public void Touch_graphics_never_changes_input_resolution()
    {
        foreach (var build in CompiledArtifacts.Builds)
        {
            foreach (
                var type in new[]
                {
                    "BazaarPlusPlus.Host.TouchGraphics",
                    "BazaarPlusPlus.Host.UnityTouchGraphicsHost",
                }
            )
                Assert.DoesNotContain(
                    build.Type(type).Instructions,
                    op => op.Targets("UnityEngine.Screen", "SetResolution")
                );
        }
    }

    [Fact]
    public void Scanned_assemblies_never_reference_legacy_unity_input()
    {
        foreach (var build in CompiledArtifacts.Builds)
        {
            var violations = build
                .Types.SelectMany(type => type.Methods)
                .SelectMany(method =>
                    method
                        .Instructions.Where(op =>
                            op.TargetType?.FullName == "UnityEngine.Input"
                            || op.MentionedTypes.Any(t => t.FullName == "UnityEngine.Input")
                        )
                        .Select(op => $"{method} -> {op}")
                )
                .ToArray();
            Assert.True(
                violations.Length == 0,
                $"{build.Configuration} references legacy UnityEngine.Input:\n  "
                    + string.Join("\n  ", violations)
            );
        }
    }
}
