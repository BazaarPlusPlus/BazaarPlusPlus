using Xunit;

namespace Architecture.Tests;

public sealed class IosCompositionTests
{
    [Theory]
    [InlineData("LegendaryPosition.LegendaryPositionUiRefresh", "Invoke")]
    [InlineData("NameOverride.NameOverrideUiRefresh", "SetHeroName")]
    public void Banner_refresh_checks_opponents_in_one_pass_before_writing(
        string type,
        string write
    )
    {
        foreach (var build in CompiledArtifacts.Builds)
        {
            var calls = build
                .Type("BazaarPlusPlus.Game." + type)
                .Methods.Single(m => m.Name == "TryRefreshVisibleHeroBanners")
                .Instructions.ToArray();
            var check = Array.FindIndex(calls, i => i.TargetMember == "IsOpponentBanner");
            Assert.Contains(
                calls.Take(check),
                i => i.Targets("BazaarPlusPlus.Game.LegendaryPosition.BannerRefreshPass", ".ctor")
            );
            Assert.True(Array.FindIndex(calls, i => i.TargetMember == write) > check);
        }
    }

    [Fact]
    public void Ios_configures_traces_and_lobby_uses_destroy_aware_caches()
    {
        foreach (var build in CompiledArtifacts.Builds)
        {
            var start = build
                .Type("BazaarPlusPlus.Host.Ios.IosEntry")
                .Methods.Single(m => m.Name == "Start")
                .Instructions.ToArray();
            Assert.Contains(
                start,
                i => i.Targets("UnityEngine.Application", "SetStackTraceLogType")
            );
            Assert.Contains(start, i => i.TargetMember == "ConfigureStackTraces");
            var plaque = build.Type(
                "BazaarPlusPlus.Game.LegendaryPosition.MainMenuRankPlaqueController"
            );
            var banner = plaque
                .Methods.Single(m => m.Name == "FindMainMenuHeroBanner")
                .Instructions;
            var guard = banner.TakeWhile(i => i.TargetMember != "FindFirstObjectByType").ToArray();
            Assert.Contains(guard, i => i.TargetMember == "_menu" && i.OpCode == "ldfld");
            Assert.Contains(guard, i => i.Targets("UnityEngine.Object", "op_Equality"));
            Assert.Contains(banner, i => i.TargetMember == "_menu" && i.OpCode == "stfld");
            var scan = build
                .Type("BazaarPlusPlus.Game.Settings.BppDockButtonScreenLayout")
                .Methods.Single(m => m.Name == "FindSceneButtons")
                .Instructions;
            Assert.Single(scan, i => i.TargetMember == "FindObjectsByType");
        }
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
            Assert.Contains(register, op => op.TargetMember == "get_IsMobile");

            var prefix = build
                .Type("BazaarPlusPlus.Patches.Combat.CombatSimPatch")
                .Methods.Single(m => m.Name == "Prefix")
                .Instructions;
            var projection = prefix
                .SkipWhile(op => op.TargetMember != "Publish")
                .TakeWhile(op => op.TargetMember != "ObserveCombatSimulation")
                .ToArray();
            Assert.Contains(projection, op => op.TargetMember == "get_IsMobile");
            Assert.Contains(prefix, op => op.TargetMember == "ObserveCombatSimulation");
        }
    }

    [Fact]
    public void Rank_roster_uses_click_and_hover_and_dismisses_over_other_touch_surfaces()
    {
        foreach (var build in CompiledArtifacts.Builds)
        {
            var plaque = build.Type(
                "BazaarPlusPlus.Game.LegendaryPosition.MainMenuRankPlaqueController"
            );
            var attach = plaque.Methods.Single(m => m.Name == "TryBuildPlaque").Instructions;
            Assert.Contains(attach, op => op.TargetMember == "get_IsMobile");
            Assert.Contains(attach, op => op.TargetMember == "OnPlaqueTapped");
            Assert.Contains(attach, op => op.TargetMember == "add_Changed");
            Assert.Contains(plaque.Methods, m => m.Name == "OnPointerClick");
            Assert.Contains(plaque.Instructions, op => op.TargetMember == "RandomHeroModeChanged");
            var tick = plaque.Methods.Single(m => m.Name == "LateUpdate").Instructions;
            Assert.DoesNotContain(tick, op => op.TargetMember == "RequestKitArt");
            Assert.Contains(tick, op => op.TargetMember == "TryRefreshVisibleHeroBanners");
            Assert.Contains(tick, op => op.TargetMember == "PressedOutside");
            var blocked = plaque.Methods.Single(m => m.Name == "TouchBlocked").Instructions;
            Assert.Contains(blocked, op => op.TargetMember == "get_HasPopup");
            Assert.Contains(blocked, op => op.TargetMember == "get_OpenPanelId");
        }
    }

    [Fact]
    public void Touch_choices_replace_language_picker_fonts_on_clone_and_locale_refresh()
    {
        const string section = "BazaarPlusPlus.Game.Settings.BppNativeSettingsSectionController";
        foreach (var build in CompiledArtifacts.Builds)
        {
            var methods = build.Type(section).Methods;
            foreach (var name in new[] { "ConfigureRow", "ApplyRow" })
            {
                var calls = methods.Single(m => m.Name == name).Instructions;
                Assert.Contains(calls, op => op.TargetMember == "get_IsMobile");
                Assert.Contains(calls, op => op.Targets(section, "ApplyChoiceFont"));
            }

            var font = methods.Single(m => m.Name == "ApplyChoiceFont").Instructions;
            Assert.Contains(font, op => op.TargetMember == "_loadedSansPrimary");
            Assert.Contains(font, op => op.TargetMember == "get_captionText");
            Assert.Contains(font, op => op.TargetMember == "get_itemText");
            Assert.Contains(font, op => op.TargetMember == "GetComponentsInChildren");
            Assert.Contains(font, op => op.Targets(section, "ApplyFont"));
            var clone = methods.Single(m => m.Name == "ConfigureRow").Instructions;
            Assert.Contains(clone, op => op.TargetMember == "set_enableAutoSizing");
            Assert.Contains(clone, op => op.TargetMember == "set_textWrappingMode");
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
            Assert.Contains(
                mount,
                op => op.Targets("BazaarPlusPlus.Host.TouchMemoryPressureHandler", "Dispose")
            );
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
            var coordinator = build.Type("BazaarPlusPlus.Host.TouchGraphics").Instructions;
            foreach (
                var method in new[]
                {
                    "ReadFrameInput",
                    "ApplyFrameRate",
                    "ApplyQualityAndScale",
                    "RestoreOnDispose",
                }
            )
                Assert.Contains(
                    coordinator,
                    op => op.Targets("BazaarPlusPlus.Host.ITouchGraphicsHost", method)
                );
            Assert.DoesNotContain(
                coordinator,
                op => op.Targets("UnityEngine.Screen", "SetResolution")
            );
            var graphics = build.Type("BazaarPlusPlus.Host.UnityTouchGraphicsHost").Instructions;
            Assert.Contains(
                graphics,
                op => op.Targets("UnityEngine.Application", "set_targetFrameRate")
            );
            Assert.Contains(graphics, op => op.TargetMember == "set_RenderScale");
            const string signals = "BazaarPlusPlus.Host.MobilePowerSignals";
            Assert.Contains(graphics, op => op.Targets(signals, "Update"));
            Assert.Contains(graphics, op => op.Targets(signals, "Reset"));
            Assert.Contains(
                graphics,
                op => op.Targets("BazaarPlusPlus.Host.Ios.IosQualityOverrides", "Apply")
            );
            Assert.Contains(
                graphics,
                op => op.TargetMember == "DynamicScaleResolution" && op.OpCode == "stfld"
            );
            Assert.DoesNotContain(
                graphics,
                op => op.Targets("UnityEngine.Screen", "SetResolution")
            );
            var hasInput = build
                .Type("BazaarPlusPlus.Host.UnityTouchGraphicsHost")
                .Methods.Single(m => m.Name == "HasInput")
                .Instructions;
            Assert.True(
                hasInput.Count(op => op.TargetMember == "get_wasPressedThisFrame") >= 3,
                "Expected wasPressedThisFrame on Keyboard, Touchscreen primaryTouch, and Pointer."
            );
            Assert.Contains(hasInput, op => op.TargetMember == "get_touches");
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

    [Fact]
    public void Mobile_haptics_mounts_with_touch_hud_and_suspends_on_pause_and_focus_loss()
    {
        foreach (var build in CompiledArtifacts.Builds)
        {
            var composition = build.Type("BazaarPlusPlus.DesktopComposition");
            Assert.Contains(
                composition.Instructions,
                op =>
                    op.Targets(
                        "BazaarPlusPlus.Game.Haptics.HapticFeedbackSettingsDockEntry",
                        "Create"
                    )
            );
            Assert.Contains(
                composition.Methods.Single(m => m.Name == "OnApplicationPause").Instructions,
                op =>
                    op.Targets(
                        "BazaarPlusPlus.Game.Haptics.MobileHapticsObserver",
                        "OnAppSuspended"
                    )
            );
            Assert.Contains(
                composition.Methods.Single(m => m.Name == "OnApplicationFocus").Instructions,
                op =>
                    op.Targets(
                        "BazaarPlusPlus.Game.Haptics.MobileHapticsObserver",
                        "OnAppSuspended"
                    )
            );
            var observer = build.Type("BazaarPlusPlus.Game.Haptics.MobileHapticsObserver");
            Assert.Contains(
                observer.Methods.Single(m => m.Name == "OnDestroy").Instructions,
                op => op.Targets("BazaarPlusPlus.Game.Haptics.MobileHapticsObserver", "Unsubscribe")
            );
        }
    }
}
