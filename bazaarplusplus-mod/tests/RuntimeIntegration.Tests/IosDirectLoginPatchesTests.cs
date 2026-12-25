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
            }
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
