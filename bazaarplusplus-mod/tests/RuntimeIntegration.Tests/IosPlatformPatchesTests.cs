#nullable enable
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Loader;
using BazaarPlusPlus;
using BazaarPlusPlus.Core.Config;
using BazaarPlusPlus.Game.CombatReplay;
using BazaarPlusPlus.Game.PvpBattles;
using BazaarPlusPlus.GameInterop.Touch;
using BazaarPlusPlus.Host;
using BazaarPlusPlus.Host.Ios;
using BazaarPlusPlus.Patches.Input;
using BazaarPlusPlus.Patches.Ios;
using BazaarPlusPlus.Patches.Tooltips;
using BazaarPlusPlus.Storage.Paths;
using HarmonyLib;
using HarmonyLib.Public.Patching;
using UnityEngine;
using Xunit;

namespace RuntimeIntegration.Tests;

public abstract class IosPatchTestBase
{
    static IosPatchTestBase()
    {
        var managed = typeof(IosPatchTestBase)
            .Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .Single(attribute => attribute.Key == "BppManagedPath")
            .Value!;
        AssemblyLoadContext.Default.Resolving += (context, name) =>
        {
            var path = Path.Combine(managed, name.Name + ".dll");
            return File.Exists(path) ? context.LoadFromAssemblyPath(path) : null;
        };
    }

    protected static object? InvokeStatic(Type type, string methodName, object?[] args)
    {
        var method = type.GetMethod(
            methodName,
            BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public
        );
        Assert.NotNull(method);
        return method!.Invoke(null, args);
    }
}

public sealed class IosPlatformPatchesTests : IosPatchTestBase
{
    private static readonly Type[] IosPatchTypes =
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
        typeof(IosHapticsButtonPatch),
        typeof(IosHapticsTogglePatch),
        typeof(IosHapticsCardFocusPatch),
        typeof(IosHapticsQuickConfirmPatch),
        typeof(IosHapticsCardLandPatch),
        typeof(IosHapticsCardUpgradeVfxPatch),
        typeof(IosHapticsCardEnchantedPatch),
        typeof(IosHapticsEncounterClickPatch),
        typeof(IosHapticsSkillPurchasePatch),
        typeof(IosHapticsSkillUpdatePatch),
        typeof(IosHapticsCardCarpetPurchasePatch),
        typeof(IosHapticsCardStashPurchasePatch),
        typeof(IosHapticsPortraitAppearPatch),
        typeof(IosHapticsRewardAppearPatch),
        typeof(IosHapticsCardDealPatch),
        typeof(IosHapticsSkillRevealPatch),
        typeof(IosHapticsCombatHitStunPatch),
        typeof(IosHapticsLevelUpPatch),
    ];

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
            var tooltipPrepare = typeof(TouchCardPressPatches).GetMethod(
                "Prepare",
                BindingFlags.NonPublic | BindingFlags.Static
            )!;
            Assert.Equal(mobile, tooltipPrepare.Invoke(null, null));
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
    public void Every_ios_patch_resolves_its_target_methods_on_real_game_assemblies()
    {
        var discovered = typeof(HostPlatformKey)
            .Assembly.GetTypes()
            .Where(type =>
                type.Namespace == "BazaarPlusPlus.Patches.Ios"
                && type.GetCustomAttributes<HarmonyPatch>(inherit: false).Any()
            )
            .OrderBy(type => type.FullName, StringComparer.Ordinal)
            .ToArray();

        Assert.Equal(
            IosPatchTypes.OrderBy(type => type.FullName, StringComparer.Ordinal),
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
    public void Every_ios_patch_is_disabled_on_desktop_and_enabled_only_on_ios()
    {
        HostPlatformKey.ResetForTests();
        try
        {
            Assert.False(HostPlatformKey.IsIos);
            foreach (var patchType in IosPatchTypes)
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

            foreach (var patchType in IosPatchTypes)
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
    public void Steam_deck_detection_resolves_immediately_without_steam()
    {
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
    public void Touch_harmony_patches_resolve_all_target_methods_on_real_game_assemblies()
    {
        Type[] touchPatchTypes =
        [
            typeof(TouchCardPressPatches),
            typeof(TouchCollectionsShelfPatch),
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

        // ScreenFill subscribes to CinemachineCore.CameraUpdatedEvent rather than Harmony-patching
        // CinemachineBrain.LateUpdate so Unity.Cinemachine stays fully AOT-compiled on iOS.
        var cinemachinePatches = typeof(HostPlatformKey)
            .Assembly.GetTypes()
            .Where(type =>
                type.GetCustomAttributes<HarmonyPatch>(inherit: false)
                    .Any(attr => attr.info.declaringType?.FullName?.Contains("Cinemachine") == true)
            )
            .ToArray();
        Assert.Empty(cinemachinePatches);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Ios_settings_patch_restores_alternative_input_toggle_and_binds_preference(
        bool alternative
    )
    {
        var data = AccessTools.Field(typeof(PlayerPreferences), "data");
        var previous = data.GetValue(null);
        var prefs = (PreferencesData)RuntimeHelpers.GetUninitializedObject(typeof(PreferencesData));
        prefs.AlternativeInput = alternative;
        var changes = new UnityEngine.Events.UnityEvent<bool>();
        bool toggle = !alternative,
            sibling = alternative,
            selected = !alternative;
        void Activate()
        {
            Assert.Equal(alternative, toggle);
            Assert.Equal(!alternative, sibling);
            toggle = !alternative;
            sibling = alternative;
        }
        try
        {
            data.SetValue(null, prefs);
            IosSettingsAccountButtonPatch.Bind(
                changes,
                value => sibling = value,
                value => toggle = value,
                Activate,
                value => selected = value
            );
            Assert.Equal(alternative, toggle);
            Assert.Equal(alternative, selected);
            Assert.Equal(!alternative, sibling);
            Assert.Equal(alternative, prefs.AlternativeInput);
            changes.Invoke(!alternative);
            Assert.Equal(!alternative, prefs.AlternativeInput);
            IosSettingsAccountButtonPatch.Detach(changes);
            changes.Invoke(alternative);
            Assert.Equal(!alternative, prefs.AlternativeInput);
        }
        finally
        {
            data.SetValue(null, previous);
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
