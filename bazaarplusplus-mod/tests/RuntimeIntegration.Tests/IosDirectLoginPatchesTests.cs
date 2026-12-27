#nullable enable
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Loader;
using BazaarGameShared.Domain.Core.Types;
using BazaarPlusPlus;
using BazaarPlusPlus.Core.Config;
using BazaarPlusPlus.Core.Events;
using BazaarPlusPlus.Game.CombatReplay;
using BazaarPlusPlus.Game.PvpBattles;
using BazaarPlusPlus.GameInterop.Touch;
using BazaarPlusPlus.Host;
using BazaarPlusPlus.Host.Ios;
using BazaarPlusPlus.Patches.Input;
using BazaarPlusPlus.Patches.Ios;
using BazaarPlusPlus.Patches.ScreenFill;
using BazaarPlusPlus.Patches.Tooltips;
using BazaarPlusPlus.Storage.Paths;
using HarmonyLib;
using HarmonyLib.Public.Patching;
using UnityEngine;
using Xunit;

namespace RuntimeIntegration.Tests;

public sealed class IosDirectLoginPatchesTests
{
    private static readonly Type[] IosDirectLoginPatchTypes =
    [
        typeof(IosSkipSteamInitializePlatformPatch),
        typeof(IosSkipSteamInitializePatch),
        typeof(IosDirectStorefrontPatch),
        typeof(IosClientPlatformOverridePatch),
        typeof(IosNotSteamBuildPatch),
        typeof(IosDirectAutoLoginPatch),
        typeof(IosDirectLoginStatesPatch),
        typeof(IosAccountOptionsFallbackPatch),
        typeof(IosSideloadAccountSessionPatch),
        typeof(IosSkipSteamDeckDetectionPatch),
        typeof(IosSettingsAccountButtonPatch),
        typeof(IosDemoPopupWebUrlPatch),
        typeof(IosMobilePerformancePolicyPatch),
        typeof(IosMobileThermalBridgePatch),
        typeof(IosThermalBridgePatch),
        typeof(IosDisableCinematicsPatch),
        typeof(IosSkipTrailersPatch),
        typeof(IosBundledTranslationFallbackPatch),
        typeof(IosActiveLocaleDownloadPatch),
        typeof(IosOnDemandLocaleSwitchPatch),
        typeof(IosFmodSoundManagerPatches),
        typeof(IosSoundBankLoaderAsyncPatch),
        typeof(IosSoundMenuMusicSweepPatch),
    ];

    static IosDirectLoginPatchesTests()
    {
        var managed = typeof(IosDirectLoginPatchesTests)
            .Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .Single(attribute => attribute.Key == "BppManagedPath")
            .Value!;
        AssemblyLoadContext.Default.Resolving += (context, name) =>
        {
            var path = Path.Combine(managed, name.Name + ".dll");
            return File.Exists(path) ? context.LoadFromAssemblyPath(path) : null;
        };
    }

    [Theory]
    [InlineData(false, SettingsPlatform.Desktop, "desktop")]
    [InlineData(true, SettingsPlatform.Mobile, "ios")]
    public void Mono_host_selects_defaults_bundle_platform_and_desktop_patches(
        bool mobile,
        SettingsPlatform settings,
        string platform
    )
    {
        var cache = typeof(TouchPlatform).GetField(
            "_isMobile",
            BindingFlags.NonPublic | BindingFlags.Static
        )!;
        var previous = cache.GetValue(null);
        try
        {
            cache.SetValue(null, mobile);
            HostPlatformKey.ResetForTests();
            if (mobile)
                HostPlatformKey.UseIos();
            Assert.Equal(settings, DesktopComposition.SettingsTarget);
            Assert.Equal(
                mobile
                    ? PvpOpeningKinds.PvpCombat
                    : PvpOpeningKinds.PvpCombat | PvpOpeningKinds.MonsterCombat,
                CombatReplayRuntime.CaptureOpenings
            );
            Assert.Equal(platform, DesktopComposition.BundlePlatform);
            var desktopPatches = typeof(DesktopComposition)
                .Assembly.GetTypes()
                .Where(t =>
                    t.Namespace == "BazaarPlusPlus.Patches.PostCombatImpact"
                    || t.Name.StartsWith("DesktopSkill", StringComparison.Ordinal)
                    || t.Name.StartsWith("FullscreenResolution", StringComparison.Ordinal)
                    || t.Name.StartsWith("CurrentReplayRecording", StringComparison.Ordinal)
                    || t.Name == "BppTooltipSectionRenderPatch"
                )
                .Where(t => t.IsDefined(typeof(HarmonyPatch), false))
                .ToArray();
            Assert.Equal(25, desktopPatches.Length);
            foreach (var patch in desktopPatches)
            {
                var prepare = patch.GetMethod(
                    "Prepare",
                    BindingFlags.NonPublic | BindingFlags.Static
                );
                Assert.True(
                    prepare?.IsDefined(typeof(HarmonyPrepare), false) == true,
                    patch.FullName
                );
                Assert.Equal(!mobile, prepare!.Invoke(null, null));
            }
        }
        finally
        {
            cache.SetValue(null, previous);
            HostPlatformKey.ResetForTests();
        }
    }

    [Fact]
    public void Every_ios_direct_login_patch_resolves_its_target_methods_on_real_game_assemblies()
    {
        var discovered = typeof(IosDirectLoginConfig)
            .Assembly.GetTypes()
            .Where(type =>
                type.Namespace == "BazaarPlusPlus.Patches.Ios"
                && type.GetCustomAttributes<HarmonyPatch>(inherit: false).Any()
            )
            .OrderBy(type => type.FullName, StringComparer.Ordinal)
            .ToArray();

        Assert.Equal(
            IosDirectLoginPatchTypes.OrderBy(type => type.FullName, StringComparer.Ordinal),
            discovered
        );

        foreach (var patchType in discovered)
        {
            var targets = ResolveTargetMethods(patchType);
            Assert.True(
                targets.Count > 0,
                $"{patchType.FullName} resolved zero target methods against the managed snapshot."
            );
            Assert.All(targets, method => Assert.NotNull(method));
        }
    }

    [Fact]
    public void Every_ios_direct_login_patch_is_disabled_on_desktop_and_enabled_only_on_ios()
    {
        HostPlatformKey.ResetForTests();
        try
        {
            Assert.False(HostPlatformKey.IsIos);
            Assert.False(IosDirectLoginConfig.IsEnabled);
            foreach (var patchType in IosDirectLoginPatchTypes)
            {
                var prepare = patchType.GetMethod(
                    "Prepare",
                    BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public
                );
                Assert.NotNull(prepare);
                Assert.False(
                    (bool)prepare!.Invoke(null, null)!,
                    $"{patchType.FullName}.Prepare() must be false on Desktop."
                );
            }

            HostPlatformKey.UseIos();
            Assert.True(HostPlatformKey.IsIos);
            Assert.Equal(HostPlatformKey.Ios, HostPlatformKey.Current);
            Assert.True(IosDirectLoginConfig.IsEnabled);

            foreach (var patchType in IosDirectLoginPatchTypes)
            {
                var prepare = patchType.GetMethod(
                    "Prepare",
                    BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public
                )!;
                Assert.True(
                    (bool)prepare.Invoke(null, null)!,
                    $"{patchType.FullName}.Prepare() must be true on iOS."
                );
            }
        }
        finally
        {
            HostPlatformKey.ResetForTests();
        }
    }

    [Fact]
    public void Direct_login_prefixes_return_expected_direct_macos_and_sideload_values()
    {
        // 1. SteamModule.InitializePlatform / Initialize -> CompletedTask, skip original
        var initPlatformArgs = new object?[] { null };
        var initPlatformProceed = (bool)
            InvokeStatic(typeof(IosSkipSteamInitializePlatformPatch), "Prefix", initPlatformArgs)!;
        Assert.False(initPlatformProceed);
        Assert.Same(Task.CompletedTask, initPlatformArgs[0]);

        var initArgs = new object?[] { null };
        var initProceed = (bool)
            InvokeStatic(typeof(IosSkipSteamInitializePatch), "Prefix", initArgs)!;
        Assert.False(initProceed);
        Assert.Same(Task.CompletedTask, initArgs[0]);

        // 2. Config.GetSdkStorefront -> Storefront.Direct
        var sdkDomain = Assembly.Load("Bazaar.Sdk.Domain");
        var storefrontType = sdkDomain.GetType("Bazaar.Storefront", throwOnError: true)!;
        var directStorefront = Enum.Parse(storefrontType, "Direct");
        var storefrontArgs = new object?[] { Activator.CreateInstance(storefrontType) };
        Assert.False(
            (bool)InvokeStatic(typeof(IosDirectStorefrontPatch), "Prefix", storefrontArgs)!
        );
        Assert.Equal(directStorefront, storefrontArgs[0]);

        // 3. ClientPlatforms.Current -> ClientPlatform.Macos (default) and configurable
        var clientPlatformType = sdkDomain.GetType("Bazaar.ClientPlatform", throwOnError: true)!;
        var macosPlatform = Enum.Parse(clientPlatformType, "Macos");
        var platformArgs = new object?[] { Activator.CreateInstance(clientPlatformType) };
        Assert.False(
            (bool)InvokeStatic(typeof(IosClientPlatformOverridePatch), "Prefix", platformArgs)!
        );
        Assert.Equal(macosPlatform, platformArgs[0]);

        // 4. AppLoader.IsSteamBuild -> false
        var isSteamArgs = new object?[] { true };
        Assert.False((bool)InvokeStatic(typeof(IosNotSteamBuildPatch), "Prefix", isSteamArgs)!);
        Assert.Equal(false, isSteamArgs[0]);

        // 5. AccountSessionCoordinator.IsSideload -> true
        var sideloadArgs = new object?[] { false };
        Assert.False(
            (bool)InvokeStatic(typeof(IosSideloadAccountSessionPatch), "Prefix", sideloadArgs)!
        );
        Assert.Equal(true, sideloadArgs[0]);

        // 6. InputSchemeTracker.DetectSteamDeck -> sets _steamDeckResolved = true and skips loop
        var runtime = Assembly.Load("TheBazaarRuntime");
        var trackerType = runtime.GetType(
            "TheBazaar.Inputs.InputSchemeTracker",
            throwOnError: true
        )!;
        var tracker = Activator.CreateInstance(trackerType)!;
        var resolvedField = trackerType.GetField(
            "_steamDeckResolved",
            BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public
        )!;
        Assert.Equal(false, resolvedField.GetValue(tracker));
        Assert.False(
            (bool)InvokeStatic(typeof(IosSkipSteamDeckDetectionPatch), "Prefix", [tracker])!
        );
        Assert.Equal(true, resolvedField.GetValue(tracker));
    }

    [Fact]
    public void Account_options_fallback_handles_missing_view_without_throwing()
    {
        var runtime = Assembly.Load("TheBazaarRuntime");
        var optionsStateType = runtime.GetType(
            "Managers.Login.AccountOptionsState",
            throwOnError: true
        )!;
        var state = RuntimeHelpers.GetUninitializedObject(optionsStateType);

        var onEnterProceed = (bool)
            InvokeStatic(typeof(IosAccountOptionsFallbackPatch), "OnEnterPrefix", [state])!;
        var onExitProceed = (bool)
            InvokeStatic(typeof(IosAccountOptionsFallbackPatch), "OnExitPrefix", [state])!;

        Assert.False(onEnterProceed);
        Assert.False(onExitProceed);
    }

    [Fact]
    public void Touch_harmony_patches_resolve_all_target_methods_on_real_game_assemblies()
    {
        Type[] touchPatchTypes =
        [
            typeof(TouchCardPressPatches),
            typeof(TouchCardPressFallbackPatches),
            typeof(TouchCollectionsShelfPatch),
            typeof(TouchScreenFillCameraPatch),
            typeof(TouchEnchantPreviewPatches),
        ];

        foreach (var patchType in touchPatchTypes)
        {
            var targets = ResolveTargetMethods(patchType);
            Assert.True(
                targets.Count > 0,
                $"{patchType.FullName} resolved zero target methods against the managed snapshot."
            );
        }
    }

    [Fact]
    public void Touch_card_press_fallback_disables_itself_when_native_mobile_press_is_present()
    {
        Assert.True(TouchCardPress.HasNativeMobilePress());
        Assert.False(TouchCardPress.HasNativeMobilePress(typeof(LegacyEmptyCardControllerStub)));

        var cache = typeof(TouchPlatform).GetField(
            "_isMobile",
            BindingFlags.NonPublic | BindingFlags.Static
        )!;
        var previous = cache.GetValue(null);
        try
        {
            cache.SetValue(null, true);
            var tooltipPrepare = typeof(TouchCardPressPatches).GetMethod(
                "Prepare",
                BindingFlags.NonPublic | BindingFlags.Static
            )!;
            var fallbackPrepare = typeof(TouchCardPressFallbackPatches).GetMethod(
                "Prepare",
                BindingFlags.NonPublic | BindingFlags.Static
            )!;
            Assert.True((bool)tooltipPrepare.Invoke(null, null)!);
            Assert.False((bool)fallbackPrepare.Invoke(null, null)!);
        }
        finally
        {
            cache.SetValue(null, previous);
        }
    }

    [Fact]
    public void Ios_settings_patch_restores_alternative_input_toggle_and_binds_preference()
    {
        var runtime = Assembly.Load("TheBazaarRuntime");
        var optionsType = runtime.GetType("OptionsDialogController", throwOnError: true)!;
        var altField = optionsType.GetField(
            "AlternativeInputToggle",
            BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public
        );
        Assert.NotNull(altField);

        var prefsType = runtime.GetType("PreferencesData", throwOnError: true)!;
        var altProp = prefsType.GetProperty(
            "AlternativeInput",
            BindingFlags.Instance | BindingFlags.Public
        );
        Assert.NotNull(altProp);
        Assert.NotNull(altProp!.GetSetMethod());

        var stubOptions = RuntimeHelpers.GetUninitializedObject(optionsType);
        InvokeStatic(
            typeof(IosSettingsAccountButtonPatch),
            "RestoreAlternativeInputToggle",
            [stubOptions]
        );
        InvokeStatic(
            typeof(IosSettingsAccountButtonPatch),
            "DetachAlternativeInputToggle",
            [stubOptions]
        );
    }

    private sealed class LegacyEmptyCardControllerStub
    {
        public void OnPointerUp(object? eventData) { }
    }

    [Fact]
    public void Ios_entry_and_interpreter_method_patcher_match_runtime_contract()
    {
        // RuntimeInitializeOnLoads.json invokes BazaarPlusPlus.Host.Ios.IosEntry.Start
        var start = typeof(IosEntry).GetMethod(
            "Start",
            BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public
        );
        Assert.NotNull(start);
        Assert.Empty(start!.GetParameters());
        var loadAttr = start.GetCustomAttribute<RuntimeInitializeOnLoadMethodAttribute>();
        Assert.NotNull(loadAttr);
        Assert.Equal(RuntimeInitializeLoadType.BeforeSceneLoad, loadAttr!.loadType);

        // InterpreterMethodPatcher hooks Harmony's MethodPatcher and redirects via __Internal
        Assert.True(typeof(MethodPatcher).IsAssignableFrom(typeof(InterpreterMethodPatcher)));
        var install = typeof(InterpreterMethodPatcher).GetMethod(
            nameof(InterpreterMethodPatcher.Install),
            BindingFlags.Static | BindingFlags.Public
        );
        Assert.NotNull(install);
        var redirect = typeof(InterpreterMethodPatcher).GetMethod(
            "mono_interp_redirect_method",
            BindingFlags.Static | BindingFlags.NonPublic
        );
        Assert.NotNull(redirect);
        var dllImport = redirect!.GetCustomAttribute<DllImportAttribute>();
        Assert.NotNull(dllImport);
        Assert.Equal("__Internal", dllImport!.Value);
        Assert.Equal(
            [typeof(IntPtr), typeof(IntPtr)],
            redirect.GetParameters().Select(p => p.ParameterType)
        );

        // IosPathProvider places DataRoot under persistentDataPath
        var provider = new IosPathProvider("/var/mobile/Documents");
        Assert.Equal(
            Path.Combine("/var/mobile/Documents", PathConstants.DataRootDirectoryName),
            provider.DataRootDirectoryPath
        );

        // MonoHostOptions supports disabling self-update for the iOS host
        var options = new MonoHostOptions(
            new UnityLogSink(),
            () => throw new NotImplementedException(),
            provider,
            "/tmp/BazaarPlusPlus.dll",
            selfUpdate: false
        );
        Assert.False(options.SelfUpdate);
        Assert.Equal("/tmp/BazaarPlusPlus.dll", options.PluginAssemblyPath);
    }

    [Fact]
    public void Ios_performance_and_cinematics_patches_return_expected_values()
    {
        try
        {
            // MobilePerformancePolicy.IsActiveOnCurrentPlatform -> true
            var policyArgs = new object?[] { false };
            Assert.False(
                (bool)InvokeStatic(typeof(IosMobilePerformancePolicyPatch), "Prefix", policyArgs)!
            );
            Assert.Equal(true, policyArgs[0]);

            // MobileThermalBridge & IosThermalBridge delegate to IosNativeThermalReader
            IosNativeThermalReader.ThermalStateOverride = () => 2;
            IosNativeThermalReader.LowPowerModeOverride = () => 1;

            var mobileThermalArgs = new object?[] { -1 };
            Assert.False(
                (bool)
                    InvokeStatic(typeof(IosMobileThermalBridgePatch), "Prefix", mobileThermalArgs)!
            );
            Assert.Equal(2, mobileThermalArgs[0]);

            var iosThermalArgs = new object?[] { -1 };
            Assert.False(
                (bool)
                    InvokeStatic(
                        typeof(IosThermalBridgePatch),
                        "GetThermalStatePrefix",
                        iosThermalArgs
                    )!
            );
            Assert.Equal(2, iosThermalArgs[0]);

            var iosLowPowerArgs = new object?[] { -1 };
            Assert.False(
                (bool)
                    InvokeStatic(
                        typeof(IosThermalBridgePatch),
                        "GetLowPowerModePrefix",
                        iosLowPowerArgs
                    )!
            );
            Assert.Equal(1, iosLowPowerArgs[0]);

            // Config.DisableCinematics -> true
            var cinematicsArgs = new object?[] { false };
            Assert.False(
                (bool)InvokeStatic(typeof(IosDisableCinematicsPatch), "Prefix", cinematicsArgs)!
            );
            Assert.Equal(true, cinematicsArgs[0]);

            // TrailerComponent guards
            Assert.False(
                (bool)InvokeStatic(typeof(IosSkipTrailersPatch), "CheckForTrailersPrefix", [])!
            );
            var shouldShowArgs = new object?[] { true };
            Assert.False(
                (bool)
                    InvokeStatic(
                        typeof(IosSkipTrailersPatch),
                        "ShouldShowTrailerForHeroPrefix",
                        shouldShowArgs
                    )!
            );
            Assert.Equal(false, shouldShowArgs[0]);

            var runtime = Assembly.Load("TheBazaarRuntime");
            var trailerType = runtime.GetType("TheBazaar.TrailerComponent", throwOnError: true)!;
            var trailer = RuntimeHelpers.GetUninitializedObject(trailerType);
            var startVideoArgs = new object?[] { trailer, null };
            Assert.False(
                (bool)
                    InvokeStatic(
                        typeof(IosSkipTrailersPatch),
                        "StartRunVideoPrefix",
                        startVideoArgs
                    )!
            );
            Assert.Same(Task.CompletedTask, startVideoArgs[1]);
        }
        finally
        {
            IosNativeThermalReader.ThermalStateOverride = null;
            IosNativeThermalReader.LowPowerModeOverride = null;
        }
    }

    [Fact]
    public void Ios_translation_policy_falls_back_to_streaming_assets_and_selects_active_locale_only()
    {
        var tempRoot = Path.Combine(
            Path.GetTempPath(),
            "bpp-ios-trans-" + Guid.NewGuid().ToString("N")
        );
        var cacheDir = Path.Combine(tempRoot, "cache");
        var streamingDir = Path.Combine(tempRoot, "StreamingAssets");
        var bundledDir = Path.Combine(streamingDir, "translations");
        Directory.CreateDirectory(cacheDir);
        Directory.CreateDirectory(bundledDir);
        try
        {
            var cdnPath = Path.Combine(cacheDir, "zh-CN.bytes");
            var bundledPath = Path.Combine(bundledDir, "zh-CN.bytes");
            File.WriteAllText(bundledPath, "bundled-zh");

            // Missing cache -> falls back to StreamingAssets/translations/zh-CN.bytes
            Assert.Equal(
                bundledPath,
                IosTranslationPolicy.ResolveTranslationPath(cdnPath, "zh-CN", streamingDir)
            );

            // Present cache -> CDN cache takes precedence over bundled fallback
            File.WriteAllText(cdnPath, "cdn-zh");
            Assert.Equal(
                cdnPath,
                IosTranslationPolicy.ResolveTranslationPath(cdnPath, "zh-CN", streamingDir)
            );

            // Missing both -> keeps original CDN path
            var missingCdnPath = Path.Combine(cacheDir, "fr-FR.bytes");
            Assert.Equal(
                missingCdnPath,
                IosTranslationPolicy.ResolveTranslationPath(missingCdnPath, "fr-FR", streamingDir)
            );

            // Active locale selection downloads only the matching supported locale
            string[] supported = ["de-DE", "zh-CN", "ko-KR"];
            Assert.Equal(
                "zh-CN",
                IosTranslationPolicy.SelectLocaleIdToDownload("zh-cn", supported)
            );
            Assert.Null(IosTranslationPolicy.SelectLocaleIdToDownload("en-US", supported));
            Assert.Null(IosTranslationPolicy.SelectLocaleIdToDownload("zh-CN", null));

            // Session tracking prevents redundant boot re-checks on SetLocaleAsync
            IosTranslationPolicy.ResetForTests();
            Assert.False(IosTranslationPolicy.IsCheckedInSession("zh-CN"));
            IosTranslationPolicy.MarkCheckedInSession("zh-CN");
            Assert.True(IosTranslationPolicy.IsCheckedInSession("zh-cn"));
            Assert.False(
                IosTranslationPolicy.ShouldDownloadOnLocaleSwitch(
                    "zh-CN",
                    supported,
                    out _,
                    cacheDir,
                    streamingDir
                )
            );

            // Failed/timed-out boot download records boot attempt without marking succeeded:
            // SetLocaleAsync skips 110s retry when local bundled bytes exist, while an explicit
            // switch to another locale still downloads on demand.
            IosTranslationPolicy.ResetForTests();
            var emptyCacheDir = Path.Combine(tempRoot, "empty-cache");
            Directory.CreateDirectory(emptyCacheDir);
            IosTranslationPolicy.MarkBootAttempted("zh-CN");
            Assert.False(IosTranslationPolicy.IsCheckedInSession("zh-CN"));
            Assert.True(IosTranslationPolicy.IsBootAttempted("zh-cn"));
            Assert.False(
                IosTranslationPolicy.ShouldDownloadOnLocaleSwitch(
                    "zh-CN",
                    supported,
                    out var skippedLocale,
                    emptyCacheDir,
                    streamingDir
                )
            );
            Assert.Null(skippedLocale);

            // Explicit switch to a different locale (de-DE) still triggers on-demand download
            Assert.True(
                IosTranslationPolicy.ShouldDownloadOnLocaleSwitch(
                    "de-DE",
                    supported,
                    out var switchedLocale,
                    emptyCacheDir,
                    streamingDir
                )
            );
            Assert.Equal("de-DE", switchedLocale);

            // Boot-attempted locale with NO local file (neither cache nor bundled) still downloads
            IosTranslationPolicy.MarkBootAttempted("ko-KR");
            Assert.True(
                IosTranslationPolicy.ShouldDownloadOnLocaleSwitch(
                    "ko-KR",
                    supported,
                    out var missingLocalLocale,
                    emptyCacheDir,
                    streamingDir
                )
            );
            Assert.Equal("ko-KR", missingLocalLocale);
        }
        finally
        {
            IosTranslationPolicy.ResetForTests();
            if (Directory.Exists(tempRoot))
                Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    public void Ios_hero_card_bundle_preloader_warms_single_active_hero_and_respects_thermal_and_lifecycle()
    {
        Assert.False(
            IosHeroCardBundlePreloader.TryGetHeroCardBundleSpec(EHero.Common, out _, out _)
        );
        Assert.True(
            IosHeroCardBundlePreloader.TryGetHeroCardBundleSpec(
                EHero.Vanessa,
                out var vanessaLabel,
                out var vanessaToken
            )
        );
        Assert.Equal("card_vanessa", vanessaLabel);
        Assert.Equal("card_vanessa_assets_all", vanessaToken);

        Assert.True(
            IosHeroCardBundlePreloader.TryGetHeroCardBundleSpec(
                EHero.Hero8,
                out var dragonsLabel,
                out var dragonsToken
            )
        );
        Assert.Equal("card_thedragons", dragonsLabel);
        Assert.Equal("card_thedragons_assets_all", dragonsToken);

        // Bundle matching accepts only the active hero's bundle token
        Assert.True(
            IosHeroCardBundlePreloader.IsMatchingHeroBundleId(
                "StandaloneOSX/card_vanessa_assets_all.bundle",
                vanessaToken
            )
        );
        Assert.False(
            IosHeroCardBundlePreloader.IsMatchingHeroBundleId(
                "StandaloneOSX/card_dooley_assets_all.bundle",
                vanessaToken
            )
        );

        // Lifecycle, late hero resolution, deduplication, thermal-safe release, failure cleanup
        var bus = new InMemoryBppEventBus();
        var enabled = true;
        EHero? hero = null;
        var thermal = 0;
        var started =
            new List<(
                string Label,
                string Token,
                TrackingLease Lease,
                Action<IDisposable> OnFailed
            )>();
        var now = 0f;
        var preloader = new IosHeroCardBundlePreloader(
            bus,
            () => enabled,
            () => hero,
            () => thermal,
            (label, token, onFailed) =>
            {
                var lease = new TrackingLease();
                started.Add((label, token, lease, onFailed));
                return lease;
            },
            () => now,
            () => false,
            () => []
        );
        preloader.Start();

        // Enter run before hero identity is populated -> no preload yet
        bus.Publish(new RunLifecycleChanged { IsInGameRun = true });
        Assert.Empty(started);

        // Hero identity arrives on message stream -> starts Vanessa preload
        hero = EHero.Vanessa;
        bus.Publish(new RunMessageStreamFrameObserved());
        Assert.Single(started);
        Assert.Equal("card_vanessa", started[0].Label);
        Assert.False(started[0].Lease.Disposed);

        // Duplicate frame/notification for same hero -> deduplicated
        bus.Publish(new RunMessageStreamFrameObserved());
        bus.Publish(new RunLifecycleChanged { IsInGameRun = true });
        Assert.Single(started);

        // Switch hero under Serious thermal state (>= 2) -> releases Vanessa FIRST and skips new load
        thermal = 2;
        hero = EHero.Mak;
        bus.Publish(new RunMessageStreamFrameObserved());
        Assert.Single(started);
        Assert.True(started[0].Lease.Disposed);

        // Once cooled below threshold, next run update starts Mak preload
        thermal = 0;
        bus.Publish(new RunMessageStreamFrameObserved());
        Assert.Equal(2, started.Count);
        Assert.Equal("card_mak", started[1].Label);
        Assert.False(started[1].Lease.Disposed);

        // Async failure callback disposes failed handle and clears state so a later retry can run
        started[1].OnFailed(started[1].Lease);
        Assert.True(started[1].Lease.Disposed);
        bus.Publish(new RunInitializedObserved());
        Assert.Equal(2, started.Count);
        now = 30f;
        bus.Publish(new RunInitializedObserved());
        Assert.Equal(3, started.Count);
        Assert.Equal("card_mak", started[2].Label);
        Assert.False(started[2].Lease.Disposed);

        // Exit run -> releases Mak handle
        bus.Publish(new RunLifecycleChanged { IsInGameRun = false });
        Assert.True(started[2].Lease.Disposed);

        // Non-iOS -> skips preload
        enabled = false;
        hero = EHero.Dooley;
        bus.Publish(new RunLifecycleChanged { IsInGameRun = true });
        Assert.Equal(3, started.Count);

        preloader.Stop();
    }

    [Fact]
    public void Preloader_defers_low_power_caches_misses_and_bounds_failure_retries()
    {
        var hero = EHero.Mak;
        var lowPower = true;
        var locator = new object();
        var now = 0f;
        var attempts = 0;
        var missing = true;
        var preloader = new IosHeroCardBundlePreloader(
            new InMemoryBppEventBus(),
            () => true,
            () => hero,
            () => 0,
            (_, _, fail) =>
            {
                attempts++;
                if (missing)
                    return null;
                var lease = new TrackingLease();
                fail(lease);
                return lease;
            },
            () => now,
            () => lowPower,
            () => [locator]
        );
        preloader.RefreshForActiveHero();
        Assert.Equal(0, attempts);
        lowPower = false;
        preloader.RefreshForActiveHero();
        now = 500;
        preloader.RefreshForActiveHero();
        Assert.Equal(1, attempts);
        hero = EHero.Vanessa;
        preloader.RefreshForActiveHero();
        Assert.Equal(2, attempts);
        missing = false;
        locator = new object();
        preloader.RefreshForActiveHero();
        Assert.Equal(3, attempts);
        foreach (var delay in new[] { 30, 60, 120, 120 })
        {
            var previous = attempts;
            now += delay - 1;
            preloader.RefreshForActiveHero();
            Assert.Equal(previous, attempts);
            now++;
            preloader.RefreshForActiveHero();
            Assert.Equal(previous + 1, attempts);
        }
        hero = EHero.Mak;
        preloader.RefreshForActiveHero();
        Assert.Equal(8, attempts);
        now += 30;
        preloader.RefreshForActiveHero();
        Assert.Equal(9, attempts);
        locator = new object();
        preloader.RefreshForActiveHero();
        Assert.Equal(10, attempts);
    }

    [Fact]
    public void Preloader_backs_off_when_locators_throw_before_catalog_is_recorded()
    {
        var now = 0f;
        var locatorCalls = 0;
        var throwFromLocators = true;
        var started = 0;
        var preloader = new IosHeroCardBundlePreloader(
            new InMemoryBppEventBus(),
            () => true,
            () => EHero.Vanessa,
            () => 0,
            (_, _, _) =>
            {
                started++;
                return new TrackingLease();
            },
            () => now,
            () => false,
            () =>
            {
                locatorCalls++;
                if (throwFromLocators)
                    throw new InvalidOperationException("catalog not ready");
                return [new object()];
            }
        );

        // Initial throw backs off for 30s without re-invoking _locators() on every message
        preloader.RefreshForActiveHero();
        Assert.Equal(1, locatorCalls);
        now = 10f;
        preloader.RefreshForActiveHero();
        now = 29f;
        preloader.RefreshForActiveHero();
        Assert.Equal(1, locatorCalls);

        // Retry at 30s throws again and backs off for 60s
        now = 30f;
        preloader.RefreshForActiveHero();
        Assert.Equal(2, locatorCalls);
        now = 89f;
        preloader.RefreshForActiveHero();
        Assert.Equal(2, locatorCalls);

        // Retry at 90s succeeds cleanly
        throwFromLocators = false;
        now = 90f;
        preloader.RefreshForActiveHero();
        Assert.Equal(3, locatorCalls);
        Assert.Equal(1, started);
    }

    [Fact]
    public void Preloader_release_for_memory_pressure_disposes_lease_without_breaking_next_hero_preload()
    {
        var hero = EHero.Vanessa;
        var now = 10f;
        var leases = new List<(string Label, TrackingLease Lease)>();
        var preloader = new IosHeroCardBundlePreloader(
            new InMemoryBppEventBus(),
            () => true,
            () => hero,
            () => 0,
            (label, _, _) =>
            {
                var lease = new TrackingLease();
                leases.Add((label, lease));
                return lease;
            },
            () => now,
            () => false,
            () => [new object()]
        );

        preloader.RefreshForActiveHero();
        Assert.Single(leases);
        Assert.False(leases[0].Lease.Disposed);

        // Memory pressure releases active handle immediately and avoids immediate same-hero thrash
        Assert.True(preloader.ReleaseForMemoryPressure());
        Assert.True(leases[0].Lease.Disposed);
        Assert.False(preloader.ReleaseForMemoryPressure());

        now = 15f;
        preloader.RefreshForActiveHero();
        Assert.Single(leases);

        // Switching to the next hero preloads immediately without waiting for cooldown
        hero = EHero.Mak;
        preloader.RefreshForActiveHero();
        Assert.Equal(2, leases.Count);
        Assert.Equal("card_mak", leases[1].Label);
        Assert.False(leases[1].Lease.Disposed);
    }

    [Fact]
    public void Ios_fmod_bank_policy_protects_core_banks_and_maintains_two_track_sliding_window()
    {
        // 1. Built-in & manager-configured core/master/common/menu/SFX/UI banks are always protected
        Assert.True(IosFmodBankPolicy.IsProtectedBank(null));
        Assert.True(IosFmodBankPolicy.IsProtectedBank(""));
        Assert.True(IosFmodBankPolicy.IsProtectedBank("   "));
        Assert.True(IosFmodBankPolicy.IsProtectedBank("Master"));
        Assert.True(IosFmodBankPolicy.IsProtectedBank("Master.strings"));
        Assert.True(IosFmodBankPolicy.IsProtectedBank("Master.assets"));
        Assert.True(IosFmodBankPolicy.IsProtectedBank("Common"));
        Assert.True(IosFmodBankPolicy.IsProtectedBank("Common.assets"));
        Assert.True(IosFmodBankPolicy.IsProtectedBank("Menu"));
        Assert.True(IosFmodBankPolicy.IsProtectedBank("Menu.assets"));
        Assert.True(IosFmodBankPolicy.IsProtectedBank("SFX"));
        Assert.True(IosFmodBankPolicy.IsProtectedBank("UI"));
        Assert.True(
            IosFmodBankPolicy.IsProtectedBank("CustomCoreBank", ["CustomCoreBank", "OtherCore"])
        );
        Assert.False(IosFmodBankPolicy.IsProtectedBank("Music_Vanessa_01_AtTheHelm"));
        Assert.False(IosFmodBankPolicy.IsProtectedBank("Music_Vanessa_01_AtTheHelm.assets"));

        // 2. Multi-track album sliding window: Track 0 -> Track 1 -> wrap-around Track 3 -> Track 0
        IosFmodBankPolicy.BankPair[] album =
        [
            new("Music_Van_01", "Music_Van_01.assets"),
            new("Music_Van_02", "Music_Van_02.assets"),
            new("Music_Van_03", "Music_Van_03.assets"),
            new("Music_Van_04", "Music_Van_04.assets"),
        ];

        IosFmodBankPolicy.LoadedBankSnapshot[] coreAndNonMusic =
        [
            new("Master.strings", IosFmodBankPolicy.BankCategory.Master),
            new("Master", IosFmodBankPolicy.BankCategory.Master),
            new("Master.assets", IosFmodBankPolicy.BankCategory.Master),
            new("Common", IosFmodBankPolicy.BankCategory.Sfx),
            new("Common.assets", IosFmodBankPolicy.BankCategory.Sfx),
            new("BoardIce", IosFmodBankPolicy.BankCategory.Sfx),
            new("BoardIce.assets", IosFmodBankPolicy.BankCategory.Sfx),
            new("VO_Heroes_Vanessa.assets", IosFmodBankPolicy.BankCategory.Vo),
        ];

        // On Track 0 with only Track 0 loaded: keep {0, 1}, unload nothing, preload Track 1
        var plan0 = IosFmodBankPolicy.PlanMusicWindow(
            album,
            activeTrackIndex: 0,
            [
                .. coreAndNonMusic,
                new("Music_Van_01", IosFmodBankPolicy.BankCategory.Music),
                new("Music_Van_01.assets", IosFmodBankPolicy.BankCategory.Music),
            ]
        );
        Assert.Equal(0, plan0.ActiveTrackIndex);
        Assert.Equal(1, plan0.NextTrackIndex);
        Assert.Empty(plan0.InactiveTrackPairsToUnload);
        Assert.Empty(plan0.OrphanedMusicBanksToUnload);
        Assert.Equal(album[1], plan0.NextTrackToPreload);

        // Transition to Track 1 (Tracks 0 & 1 loaded + an orphan from a previous board):
        // keeps {1, 2}, unloads Track 0 pair + old board orphan, preloads Track 2, preserves all core/SFX/VO
        var plan1 = IosFmodBankPolicy.PlanMusicWindow(
            album,
            activeTrackIndex: 1,
            [
                .. coreAndNonMusic,
                new("Music_Van_01", IosFmodBankPolicy.BankCategory.Music),
                new("Music_Van_01.assets", IosFmodBankPolicy.BankCategory.Music),
                new("Music_Van_02", IosFmodBankPolicy.BankCategory.Music),
                new("Music_Van_02.assets", IosFmodBankPolicy.BankCategory.Music),
                new("Music_OldBoard_01.assets", IosFmodBankPolicy.BankCategory.Music),
            ]
        );
        Assert.Equal(1, plan1.ActiveTrackIndex);
        Assert.Equal(2, plan1.NextTrackIndex);
        Assert.Equal([album[0]], plan1.InactiveTrackPairsToUnload);
        Assert.Equal(["Music_OldBoard_01.assets"], plan1.OrphanedMusicBanksToUnload);
        Assert.Equal(album[2], plan1.NextTrackToPreload);

        // Wrap-around on last track (Track 3): next track is Track 0, Track 2 is unloaded
        var planWrap = IosFmodBankPolicy.PlanMusicWindow(
            album,
            activeTrackIndex: 3,
            [
                .. coreAndNonMusic,
                new("Music_Van_03", IosFmodBankPolicy.BankCategory.Music),
                new("Music_Van_03.assets", IosFmodBankPolicy.BankCategory.Music),
                new("Music_Van_04", IosFmodBankPolicy.BankCategory.Music),
                new("Music_Van_04.assets", IosFmodBankPolicy.BankCategory.Music),
            ]
        );
        Assert.Equal(0, planWrap.NextTrackIndex);
        Assert.Equal([album[2]], planWrap.InactiveTrackPairsToUnload);
        Assert.Equal(album[0], planWrap.NextTrackToPreload);

        // 3. Single-track and two-track soundtracks never unload active or next track
        var singlePlan = IosFmodBankPolicy.PlanMusicWindow(
            [album[0]],
            activeTrackIndex: 0,
            [
                .. coreAndNonMusic,
                new("Music_Van_01", IosFmodBankPolicy.BankCategory.Music),
                new("Music_Van_01.assets", IosFmodBankPolicy.BankCategory.Music),
            ]
        );
        Assert.Null(singlePlan.NextTrackIndex);
        Assert.Null(singlePlan.NextTrackToPreload);
        Assert.Empty(singlePlan.InactiveTrackPairsToUnload);

        var twoTrackPlan = IosFmodBankPolicy.PlanMusicWindow(
            [album[0], album[1]],
            activeTrackIndex: 1,
            [
                .. coreAndNonMusic,
                new("Music_Van_01", IosFmodBankPolicy.BankCategory.Music),
                new("Music_Van_01.assets", IosFmodBankPolicy.BankCategory.Music),
                new("Music_Van_02", IosFmodBankPolicy.BankCategory.Music),
                new("Music_Van_02.assets", IosFmodBankPolicy.BankCategory.Music),
            ]
        );
        Assert.Equal(0, twoTrackPlan.NextTrackIndex);
        Assert.Null(twoTrackPlan.NextTrackToPreload);
        Assert.Empty(twoTrackPlan.InactiveTrackPairsToUnload);

        // 4. Edge cases:
        //    - Duplicate consecutive banks (real 1.0.13639 Music_Soundtrack_Ice_SO repeats Music_Ice_05_Desolation)
        //    - Synthetic trailing-whitespace bank name (defensive coverage for SoundManager's trailing-space warning path;
        //      shipped Mak asset-bank string is 36 bytes without trailing space)
        IosFmodBankPolicy.BankPair[] iceTracks =
        [
            new("Music_Ice_04_Auroras", "Music_Ice_04_Auroras.assets"),
            new("Music_Ice_05_Desolation", "Music_Ice_05_Desolation.assets"),
            new("Music_Ice_05_Desolation", "Music_Ice_05_Desolation.assets"),
            new("Music_Synthetic_Trailing", "Music_Synthetic_Trailing.assets "),
        ];
        var dupPlan = IosFmodBankPolicy.PlanMusicWindow(
            iceTracks,
            activeTrackIndex: 1,
            [
                new("Music_Ice_04_Auroras", IosFmodBankPolicy.BankCategory.Music),
                new("Music_Ice_04_Auroras.assets", IosFmodBankPolicy.BankCategory.Music),
                new("Music_Ice_05_Desolation", IosFmodBankPolicy.BankCategory.Music),
                new("Music_Ice_05_Desolation.assets", IosFmodBankPolicy.BankCategory.Music),
            ]
        );
        Assert.Equal([iceTracks[0]], dupPlan.InactiveTrackPairsToUnload);
        Assert.Null(dupPlan.NextTrackToPreload); // track 2 shares loaded bank with track 1
        Assert.DoesNotContain("Music_Ice_05_Desolation", dupPlan.OrphanedMusicBanksToUnload);

        var trailingSpacePlan = IosFmodBankPolicy.PlanMusicWindow(
            iceTracks,
            activeTrackIndex: 2,
            [
                new("Music_Ice_05_Desolation", IosFmodBankPolicy.BankCategory.Music),
                new("Music_Ice_05_Desolation.assets", IosFmodBankPolicy.BankCategory.Music),
            ]
        );
        Assert.Equal(iceTracks[3], trailingSpacePlan.NextTrackToPreload);

        // 5. Full music sweep (on UnloadSoundTrack / return to Main Menu) unloads ONLY non-protected Music banks
        var swept = IosFmodBankPolicy.SelectMusicBanksForFullSweep([
            .. coreAndNonMusic,
            new("Master", IosFmodBankPolicy.BankCategory.Music),
            new("Menu.assets", IosFmodBankPolicy.BankCategory.Music),
            new("Music_Van_01", IosFmodBankPolicy.BankCategory.Music),
            new("Music_Van_01.assets", IosFmodBankPolicy.BankCategory.Music),
            new("Music_Van_02.assets", IosFmodBankPolicy.BankCategory.Music),
        ]);
        Assert.Equal(["Music_Van_01", "Music_Van_01.assets", "Music_Van_02.assets"], swept);

        // 6. Null / empty / out-of-range inputs are safe and never throw
        var nullPlan = IosFmodBankPolicy.PlanMusicWindow(null, -1, null);
        Assert.Equal(-1, nullPlan.ActiveTrackIndex);
        Assert.Empty(nullPlan.InactiveTrackPairsToUnload);
        Assert.Empty(nullPlan.OrphanedMusicBanksToUnload);
        Assert.Null(nullPlan.NextTrackToPreload);
        Assert.Empty(IosFmodBankPolicy.SelectMusicBanksForFullSweep(null));
    }

    [Fact]
    public void Ios_vo_bank_lru_capacity_evicts_inactive_banks_while_protecting_in_use_vo()
    {
        var runtime = Assembly.Load("TheBazaarRuntime");
        var lruType = runtime.GetType("VOBankLru", throwOnError: true)!;
        var lru = Activator.CreateInstance(
            lruType,
            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic,
            null,
            [IosFmodBankPolicy.IosVoBankCacheCapacity],
            null
        )!;
        var touch = lruType.GetMethod("Touch", BindingFlags.Instance | BindingFlags.Public)!;
        var takeEvictions = lruType.GetMethod(
            "TakeEvictions",
            BindingFlags.Instance | BindingFlags.Public
        )!;
        var contains = lruType.GetMethod("Contains", BindingFlags.Instance | BindingFlags.Public)!;
        var countProp = lruType.GetProperty("Count", BindingFlags.Instance | BindingFlags.Public)!;

        touch.Invoke(lru, ["VO_Heroes_Vanessa"]); // Player hero (always in use)
        touch.Invoke(lru, ["VO_Heroes_Pyg"]); // Old opponent 1
        touch.Invoke(lru, ["VO_Heroes_Mak"]); // Old opponent 2
        touch.Invoke(lru, ["VO_Heroes_Karnok"]); // Active opponent (in use)

        Predicate<string> inUse = name => name is "VO_Heroes_Vanessa" or "VO_Heroes_Karnok";
        var evicted = (List<string>)takeEvictions.Invoke(lru, [inUse])!;
        Assert.Equal(["VO_Heroes_Pyg"], evicted);
        Assert.Equal(IosFmodBankPolicy.IosVoBankCacheCapacity, (int)countProp.GetValue(lru)!);
        Assert.True((bool)contains.Invoke(lru, ["VO_Heroes_Vanessa"])!);
        Assert.True((bool)contains.Invoke(lru, ["VO_Heroes_Karnok"])!);
    }

    [Fact]
    public async Task Ios_fmod_pending_music_pair_excludes_in_flight_from_sweeps_and_reconciles_halves_independently()
    {
        var ownership = new IosFmodBankPolicy.MusicBankOwnershipState();
        var loaded = new Dictionary<string, IosFmodBankPolicy.BankCategory>(StringComparer.Ordinal)
        {
            ["Master"] = IosFmodBankPolicy.BankCategory.Master,
            ["Common"] = IosFmodBankPolicy.BankCategory.Sfx,
            ["Music_Old_01"] = IosFmodBankPolicy.BankCategory.Music,
            ["Music_Old_01.assets"] = IosFmodBankPolicy.BankCategory.Music,
        };
        var pairB = new IosFmodBankPolicy.BankPair("Music_B_01", "Music_B_01.assets");

        List<IosFmodBankPolicy.LoadedBankSnapshot> Snapshot() =>
            loaded
                .Select(kvp => new IosFmodBankPolicy.LoadedBankSnapshot(kvp.Key, kvp.Value))
                .ToList();

        // Scenario A: Cancellation between B.assets registration and B metadata completion.
        var session1 = ownership.BeginSoundtrackSession();
        var assetRegistered = new TaskCompletionSource<bool>();
        var allowMetadataComplete = new TaskCompletionSource<bool>();
        var played = 0;

        var load1 = IosFmodBankPolicy.RunSoundtrackLoadCoreAsync(
            ownership,
            session1,
            CancellationToken.None,
            loadPlaylistAsync: () => Task.FromResult<string?>("Soundtrack_B"),
            releasePlaylistHandle: () => { },
            getInitialTrackPair: _ => pairB,
            activatePlaylist: _ => { },
            loadInitialBankPairAsync: async pair =>
            {
                loaded[pair.AssetBank] = IosFmodBankPolicy.BankCategory.Music;
                assetRegistered.SetResult(true);
                await allowMetadataComplete.Task;
                loaded[pair.MetadataBank] = IosFmodBankPolicy.BankCategory.Music;
                return true;
            },
            reconcileStalePair: pair =>
            {
                var toUnload = IosFmodBankPolicy.SelectHalfBanksToUnloadOnReconcile(
                    pair,
                    Snapshot(),
                    activeKeepBanks: null,
                    pendingMusicBanks: ownership.SnapshotPendingMusicBanks()
                );
                foreach (var name in toUnload)
                    loaded.Remove(name);
            },
            playInitialTrack: (_, _, _) => played++
        );

        await assetRegistered.Task;

        // UnloadSoundTrack runs mid-flight: invalidates session and sweeps residual music banks.
        // B.assets MUST NOT be swept mid-flight while B is pending; Music_Old_01 IS swept.
        ownership.InvalidateSoundtrackSession();
        var sweptMidFlight = IosFmodBankPolicy.SelectMusicBanksForFullSweep(
            Snapshot(),
            pendingMusicBanks: ownership.SnapshotPendingMusicBanks()
        );
        Assert.Equal(["Music_Old_01", "Music_Old_01.assets"], sweptMidFlight);
        foreach (var name in sweptMidFlight)
            loaded.Remove(name);
        Assert.True(loaded.ContainsKey(pairB.AssetBank));

        // Now B metadata finishes -> stale completion reconciles BOTH halves independently -> zero leak!
        allowMetadataComplete.SetResult(true);
        Assert.False(await load1);
        Assert.Equal(0, played);
        Assert.False(loaded.ContainsKey(pairB.MetadataBank));
        Assert.False(loaded.ContainsKey(pairB.AssetBank));
        Assert.True(loaded.ContainsKey("Master"));
        Assert.True(loaded.ContainsKey("Common"));

        // Verify single-half reconcile even if only metadata half is present in Banks (e.g. external partial state)
        loaded[pairB.MetadataBank] = IosFmodBankPolicy.BankCategory.Music;
        var singleHalf = IosFmodBankPolicy.SelectHalfBanksToUnloadOnReconcile(
            pairB,
            Snapshot(),
            activeKeepBanks: null,
            pendingMusicBanks: ownership.SnapshotPendingMusicBanks()
        );
        Assert.Equal([pairB.MetadataBank], singleHalf);
        loaded.Remove(pairB.MetadataBank);

        // Scenario B: Immediate same-bank reload during an in-flight load.
        // Load 1 starts for pairB -> invalidated -> Load 2 starts for the SAME pairB while Load 1 is in-flight.
        var session2 = ownership.BeginSoundtrackSession();
        var load2Gate = new TaskCompletionSource<bool>();
        var load2Started = new TaskCompletionSource<bool>();
        var load3Gate = new TaskCompletionSource<bool>();

        var firstInFlight = IosFmodBankPolicy.RunSoundtrackLoadCoreAsync(
            ownership,
            session2,
            CancellationToken.None,
            loadPlaylistAsync: () => Task.FromResult<string?>("Soundtrack_B_Old"),
            releasePlaylistHandle: () => { },
            getInitialTrackPair: _ => pairB,
            activatePlaylist: _ => { },
            loadInitialBankPairAsync: async pair =>
            {
                loaded[pair.AssetBank] = IosFmodBankPolicy.BankCategory.Music;
                load2Started.SetResult(true);
                await load2Gate.Task;
                loaded[pair.MetadataBank] = IosFmodBankPolicy.BankCategory.Music;
                return true;
            },
            reconcileStalePair: pair =>
            {
                var toUnload = IosFmodBankPolicy.SelectHalfBanksToUnloadOnReconcile(
                    pair,
                    Snapshot(),
                    activeKeepBanks: null,
                    pendingMusicBanks: ownership.SnapshotPendingMusicBanks()
                );
                foreach (var name in toUnload)
                    loaded.Remove(name);
            },
            playInitialTrack: (_, _, _) => played++
        );

        await load2Started.Task;

        // Replacement soundtrack immediately starts for the SAME pairB before firstInFlight finishes.
        var session3 = ownership.BeginSoundtrackSession();
        var replacementLoad = IosFmodBankPolicy.RunSoundtrackLoadCoreAsync(
            ownership,
            session3,
            CancellationToken.None,
            loadPlaylistAsync: () => Task.FromResult<string?>("Soundtrack_B_New"),
            releasePlaylistHandle: () => { },
            getInitialTrackPair: _ => pairB,
            activatePlaylist: _ => { },
            loadInitialBankPairAsync: async pair =>
            {
                await load3Gate.Task;
                loaded[pair.AssetBank] = IosFmodBankPolicy.BankCategory.Music;
                loaded[pair.MetadataBank] = IosFmodBankPolicy.BankCategory.Music;
                return true;
            },
            reconcileStalePair: pair =>
            {
                var toUnload = IosFmodBankPolicy.SelectHalfBanksToUnloadOnReconcile(
                    pair,
                    Snapshot(),
                    activeKeepBanks: null,
                    pendingMusicBanks: ownership.SnapshotPendingMusicBanks()
                );
                foreach (var name in toUnload)
                    loaded.Remove(name);
            },
            playInitialTrack: (_, _, _) => played++
        );

        // First load completes while replacementLoad still holds pending ref for pairB -> MUST NOT unload!
        load2Gate.SetResult(true);
        Assert.False(await firstInFlight);
        Assert.True(loaded.ContainsKey(pairB.MetadataBank));
        Assert.True(loaded.ContainsKey(pairB.AssetBank));

        // Replacement load finishes -> plays cleanly with both halves intact!
        load3Gate.SetResult(true);
        Assert.True(await replacementLoad);
        Assert.Equal(1, played);
        Assert.True(loaded.ContainsKey(pairB.MetadataBank));
        Assert.True(loaded.ContainsKey(pairB.AssetBank));
    }

    [Fact]
    public async Task Ios_tutorial_vo_coordinator_coalesces_overlapping_loads_and_preserves_reclaimed_pair()
    {
        var coordinator = new IosFmodBankPolicy.TutorialVoCoordinator();
        var tutorialPair = new IosFmodBankPolicy.BankPair("Tutorial", "Tutorial.assets");
        var isLoaded = false;
        var loadStarts = 0;
        var unloads = 0;
        var loadGate = new TaskCompletionSource<bool>();

        // 1. Overlapping LoadTutorialVO calls (PreloadCoreTutorial + PreloadSecondaryTutorial):
        //    must coalesce to a single load and NEVER unload while still claimed.
        var first = coordinator.RequestLoadAsync(
            tutorialPair,
            _ => isLoaded,
            async _ =>
            {
                loadStarts++;
                var ok = await loadGate.Task;
                isLoaded = ok;
                return ok;
            },
            _ =>
            {
                unloads++;
                isLoaded = false;
            }
        );
        var second = coordinator.RequestLoadAsync(
            tutorialPair,
            _ => isLoaded,
            _ =>
            {
                loadStarts++;
                return Task.FromResult(true);
            },
            _ =>
            {
                unloads++;
                isLoaded = false;
            }
        );

        Assert.Equal(1, loadStarts);
        Assert.Same(first, second);

        // 2. Unload -> reclaim same pair while the in-flight load is still running:
        //    must NOT unload mid-flight and completion must keep the reclaimed pair loaded!
        coordinator.Unload(
            tutorialPair,
            _ =>
            {
                unloads++;
                isLoaded = false;
            }
        );
        Assert.Equal(0, unloads);
        Assert.Null(coordinator.ClaimedPair);

        var third = coordinator.RequestLoadAsync(
            tutorialPair,
            _ => isLoaded,
            _ =>
            {
                loadStarts++;
                return Task.FromResult(true);
            },
            _ =>
            {
                unloads++;
                isLoaded = false;
            }
        );
        Assert.Equal(1, loadStarts);
        Assert.Equal(tutorialPair, coordinator.ClaimedPair);

        loadGate.SetResult(true);
        Assert.True(await first);
        Assert.True(await third);
        Assert.True(isLoaded);
        Assert.Equal(0, unloads);

        // 3. Unload after completion reconciles immediately; unload while in-flight without reclaim
        //    unloads upon completion.
        coordinator.Unload(
            tutorialPair,
            _ =>
            {
                unloads++;
                isLoaded = false;
            }
        );
        Assert.Equal(1, unloads);
        Assert.False(isLoaded);

        var secondGate = new TaskCompletionSource<bool>();
        var cancelledLoad = coordinator.RequestLoadAsync(
            tutorialPair,
            _ => isLoaded,
            async _ =>
            {
                var ok = await secondGate.Task;
                isLoaded = ok;
                return ok;
            },
            _ =>
            {
                unloads++;
                isLoaded = false;
            }
        );
        coordinator.Unload(
            tutorialPair,
            _ =>
            {
                unloads++;
                isLoaded = false;
            }
        );
        Assert.Equal(1, unloads); // deferred until in-flight load settles

        secondGate.SetResult(true);
        Assert.False(await cancelledLoad);
        Assert.Equal(2, unloads);
        Assert.False(isLoaded);
    }

    [Fact]
    public async Task Ios_fmod_next_track_preload_falls_forward_bounded_to_one_playlist_traversal()
    {
        IosFmodBankPolicy.BankPair[] album =
        [
            new("Music_T0", "Music_T0.assets"),
            new("Music_T1", "Music_T1.assets"),
            new("Music_T2", "Music_T2.assets"),
            new("Music_T3", "Music_T3.assets"),
        ];
        IosFmodBankPolicy.LoadedBankSnapshot[] loaded =
        [
            new("Music_T0", IosFmodBankPolicy.BankCategory.Music),
            new("Music_T0.assets", IosFmodBankPolicy.BankCategory.Music),
        ];

        var candidates = IosFmodBankPolicy.BuildPreloadCandidateOrder(album, 0, loaded);
        Assert.Equal(3, candidates.Count);
        Assert.Equal([1, 2, 3], candidates.Select(c => c.TrackIndex).ToArray());

        // Track 1 fails -> falls forward to Track 2 -> succeeds and records preloaded pair
        var ownership = new IosFmodBankPolicy.MusicBankOwnershipState();
        var (session, windowGen) = ownership.BeginMusicWindow();
        var attempts = new List<string>();
        var reconciled = new List<string>();

        var chosen = await IosFmodBankPolicy.PreloadNextTrackWithFallbackCoreAsync(
            ownership,
            session,
            windowGen,
            candidates,
            isWindowStillValid: () => true,
            loadBankPairAsync: pair =>
            {
                attempts.Add(pair.MetadataBank);
                return Task.FromResult(pair.MetadataBank == "Music_T2");
            },
            reconcileStaleOrFailedPair: pair => reconciled.Add(pair.MetadataBank)
        );

        Assert.NotNull(chosen);
        Assert.Equal(2, chosen!.Value.TrackIndex);
        Assert.Equal(["Music_T1", "Music_T2"], attempts);
        Assert.Equal(["Music_T1"], reconciled);
        Assert.Equal(album[2], ownership.GetPreloadedTrackPair());

        // All candidates fail -> stops after exactly one bounded traversal (never infinite loops)
        var ownership2 = new IosFmodBankPolicy.MusicBankOwnershipState();
        var (session2, windowGen2) = ownership2.BeginMusicWindow();
        var allFailAttempts = new List<string>();
        var noneChosen = await IosFmodBankPolicy.PreloadNextTrackWithFallbackCoreAsync(
            ownership2,
            session2,
            windowGen2,
            candidates,
            isWindowStillValid: () => true,
            loadBankPairAsync: pair =>
            {
                allFailAttempts.Add(pair.MetadataBank);
                return Task.FromResult(false);
            },
            reconcileStaleOrFailedPair: _ => { }
        );
        Assert.Null(noneChosen);
        Assert.Equal(["Music_T1", "Music_T2", "Music_T3"], allFailAttempts);
    }

    [Fact]
    public async Task Ios_sound_bank_loader_without_lease_never_unloads_another_active_loaders_bank()
    {
        var tracker = new IosFmodBankPolicy.SoundBankLoaderTracker();
        var pair = new IosFmodBankPolicy.BankPair("PropSfx", "PropSfx.assets");
        var activeLoader = new object();
        var neverStartedLoader = new object();
        var unloaded = new List<IosFmodBankPolicy.BankPair>();

        await tracker.StartAsync(
            activeLoader,
            pair,
            _ => Task.FromResult(true),
            p => unloaded.Add(p)
        );

        // Loader destroyed between Awake and Start (no lease): must return immediately without unloading.
        tracker.Stop(neverStartedLoader, p => unloaded.Add(p));
        Assert.Empty(unloaded);

        // Destroying the active lease holder unloads the bank exactly once.
        tracker.Stop(activeLoader, p => unloaded.Add(p));
        Assert.Equal([pair], unloaded);
    }

    [Fact]
    public async Task Ios_menu_entry_during_pending_playlist_load_cancels_and_never_starts_gameplay_music()
    {
        var ownership = new IosFmodBankPolicy.MusicBankOwnershipState();
        var session = ownership.BeginSoundtrackSession();
        using var cts = new CancellationTokenSource();
        var playlistGate = new TaskCompletionSource<string?>();
        var playlistReleased = 0;
        var playlistActivated = 0;
        var initialBankLoads = 0;
        var tracksPlayed = 0;

        var pendingSoundtrack = IosFmodBankPolicy.RunSoundtrackLoadCoreAsync(
            ownership,
            session,
            cts.Token,
            loadPlaylistAsync: () =>
            {
                ownership.RegisterPlaylistHandle(session);
                return playlistGate.Task;
            },
            releasePlaylistHandle: () => playlistReleased++,
            getInitialTrackPair: _ => new IosFmodBankPolicy.BankPair("Music_T0", "Music_T0.assets"),
            activatePlaylist: _ => playlistActivated++,
            loadInitialBankPairAsync: _ =>
            {
                initialBankLoads++;
                return Task.FromResult(true);
            },
            reconcileStalePair: _ => { },
            playInitialTrack: (_, _, _) => tracksPlayed++
        );

        // Player returns to Main Menu while Addressables.LoadAssetAsync<SoundtrackSO> is still pending:
        // StartMenuAudio invalidates session, cancels _soundtrackLoadCts, and claims/releases the handle once.
        ownership.InvalidateSoundtrackSession();
        cts.Cancel();
        if (ownership.TryClaimAnyPlaylistHandleRelease())
            playlistReleased++;

        // Addressables load later completes with a valid SoundtrackSO result:
        // stale continuation must NOT double-release or start gameplay music.
        playlistGate.SetResult("Soundtrack_Vanessa");

        Assert.False(await pendingSoundtrack);
        Assert.Equal(1, playlistReleased);
        Assert.Equal(0, playlistActivated);
        Assert.Equal(0, initialBankLoads);
        Assert.Equal(0, tracksPlayed);
    }

    [Fact]
    public async Task Ios_stale_playlist_continuation_never_double_releases_or_releases_replacement_same_handle()
    {
        // Models Addressables returning the same shared operation identity/version when the same
        // SoundtrackSO is reloaded immediately after UnloadSoundTrack().
        const string sharedOperationId = "op:Music_Soundtrack_Vanessa_SO:v1";
        var ownership = new IosFmodBankPolicy.MusicBankOwnershipState();
        string? managerPlaylistHandle = null;
        var totalAcquisitions = 0;
        var totalReleases = 0;
        var liveHandleRefCount = 0;

        void AcquireSharedHandle(int sessionId)
        {
            managerPlaylistHandle = sharedOperationId;
            totalAcquisitions++;
            liveHandleRefCount++;
            ownership.RegisterPlaylistHandle(sessionId);
        }

        void ManagerReleasePlaylistHandle()
        {
            if (managerPlaylistHandle == null)
                return;
            managerPlaylistHandle = null;
            totalReleases++;
            liveHandleRefCount--;
        }

        // Session 1 starts loading Vanessa playlist and blocks on Addressables task.
        var session1 = ownership.BeginSoundtrackSession();
        using var cts1 = new CancellationTokenSource();
        var session1Gate = new TaskCompletionSource<string?>();
        var session1Played = 0;

        var load1 = IosFmodBankPolicy.RunSoundtrackLoadCoreAsync(
            ownership,
            session1,
            cts1.Token,
            loadPlaylistAsync: () =>
            {
                AcquireSharedHandle(session1);
                return session1Gate.Task;
            },
            releasePlaylistHandle: ManagerReleasePlaylistHandle,
            getInitialTrackPair: _ => new IosFmodBankPolicy.BankPair("Music_V0", "Music_V0.assets"),
            activatePlaylist: _ => { },
            loadInitialBankPairAsync: _ => Task.FromResult(true),
            reconcileStalePair: _ => { },
            playInitialTrack: (_, _, _) => session1Played++
        );

        Assert.Equal(1, totalAcquisitions);
        Assert.Equal(1, liveHandleRefCount);

        // UnloadSoundTrack() runs: releases Session 1's handle synchronously, then Postfix marks
        // the handle relinquished and invalidates Session 1.
        cts1.Cancel();
        ManagerReleasePlaylistHandle();
        ownership.MarkPlaylistHandleRelinquished();
        ownership.InvalidateSoundtrackSession();
        Assert.Equal(1, totalReleases);
        Assert.Equal(0, liveHandleRefCount);

        // Immediate reload of the SAME playlist (Session 2) acquires the SAME shared operation id!
        var session2 = ownership.BeginSoundtrackSession();
        using var cts2 = new CancellationTokenSource();
        var session2Gate = new TaskCompletionSource<string?>();
        var session2Played = 0;

        var load2 = IosFmodBankPolicy.RunSoundtrackLoadCoreAsync(
            ownership,
            session2,
            cts2.Token,
            loadPlaylistAsync: () =>
            {
                AcquireSharedHandle(session2);
                return session2Gate.Task;
            },
            releasePlaylistHandle: ManagerReleasePlaylistHandle,
            getInitialTrackPair: _ => new IosFmodBankPolicy.BankPair("Music_V0", "Music_V0.assets"),
            activatePlaylist: _ => { },
            loadInitialBankPairAsync: _ => Task.FromResult(true),
            reconcileStalePair: _ => { },
            playInitialTrack: (_, _, _) => session2Played++
        );

        Assert.Equal(2, totalAcquisitions);
        Assert.Equal(1, liveHandleRefCount);
        Assert.Equal(sharedOperationId, managerPlaylistHandle);

        // Session 1's stale continuation now settles (cancelled/result):
        // even though managerPlaylistHandle still equals sharedOperationId, Session 1 MUST NOT
        // release Session 2's handle or double-release its own already-relinquished handle.
        session1Gate.SetCanceled();
        Assert.False(await load1);
        Assert.Equal(0, session1Played);
        Assert.Equal(1, totalReleases);
        Assert.Equal(1, liveHandleRefCount);
        Assert.Equal(sharedOperationId, managerPlaylistHandle);

        // Session 2 completes and plays normally.
        session2Gate.SetResult("Soundtrack_Vanessa");
        Assert.True(await load2);
        Assert.Equal(1, session2Played);
        Assert.Equal(1, liveHandleRefCount);

        // Final UnloadSoundTrack releases Session 2's handle once: exact 1:1 release per acquisition.
        ManagerReleasePlaylistHandle();
        ownership.MarkPlaylistHandleRelinquished();
        ownership.InvalidateSoundtrackSession();
        Assert.Equal(totalAcquisitions, totalReleases);
        Assert.Equal(0, liveHandleRefCount);
    }

    private sealed class TrackingLease : IDisposable
    {
        public bool Disposed { get; private set; }

        public void Dispose() => Disposed = true;
    }

    private static object? InvokeStatic(Type type, string methodName, object?[] args)
    {
        var method = type.GetMethod(
            methodName,
            BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public
        );
        Assert.NotNull(method);
        return method!.Invoke(null, args);
    }

    private static List<MethodBase> ResolveTargetMethods(Type patchType)
    {
        var classPatch = patchType.GetCustomAttribute<HarmonyPatch>(inherit: false);
        var methods = patchType.GetMethods(
            BindingFlags.Static
                | BindingFlags.NonPublic
                | BindingFlags.Public
                | BindingFlags.DeclaredOnly
        );
        var resolved = new List<MethodBase>();
        var seen = new HashSet<MethodBase>();

        foreach (var method in methods)
        {
            var isHook =
                method.GetCustomAttribute<HarmonyPrefix>() != null
                || method.GetCustomAttribute<HarmonyPostfix>() != null
                || method.GetCustomAttribute<HarmonyFinalizer>() != null
                || method.GetCustomAttribute<HarmonyTranspiler>() != null;
            if (!isHook)
                continue;

            var methodPatch = method.GetCustomAttribute<HarmonyPatch>(inherit: false);
            var targetType = methodPatch?.info.declaringType ?? classPatch?.info.declaringType;
            var targetName = methodPatch?.info.methodName ?? classPatch?.info.methodName;
            var targetKind =
                methodPatch?.info.methodType ?? classPatch?.info.methodType ?? MethodType.Normal;
            var targetArgs = methodPatch?.info.argumentTypes ?? classPatch?.info.argumentTypes;

            Assert.NotNull(targetType);
            Assert.False(
                string.IsNullOrEmpty(targetName),
                $"{patchType.FullName}.{method.Name} has no target method name."
            );

            MethodBase? target = targetKind switch
            {
                MethodType.Getter => AccessTools.PropertyGetter(targetType, targetName),
                MethodType.Setter => AccessTools.PropertySetter(targetType, targetName),
                _ => targetArgs != null
                    ? AccessTools.Method(targetType, targetName, targetArgs)
                    : AccessTools.Method(targetType, targetName),
            };
            Assert.True(
                target != null,
                $"Could not resolve {targetType!.FullName}.{targetName} ({targetKind}) for {patchType.FullName}.{method.Name}."
            );
            if (seen.Add(target!))
                resolved.Add(target!);
        }

        return resolved;
    }
}
