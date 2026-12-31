#pragma warning disable CS0436
#nullable enable
using BazaarPlusPlus.Core.Config;
using BazaarPlusPlus.Core.Runtime;
using BazaarPlusPlus.Game.CollectionPanel.Data;
using BazaarPlusPlus.Game.CombatReplay;
using BazaarPlusPlus.Game.EncounterPreview;
using BazaarPlusPlus.Game.Input;
using BazaarPlusPlus.Game.Settings;
using BazaarPlusPlus.Game.Supporters;
using BazaarPlusPlus.Game.Tooltips;
using BazaarPlusPlus.GameInterop;
using BazaarPlusPlus.GameInterop.Fonts;
using BazaarPlusPlus.GameInterop.Localization;
using BazaarPlusPlus.GameInterop.Tooltips;
using BazaarPlusPlus.Infrastructure;
using BazaarPlusPlus.Infrastructure.Integrity;
using BazaarPlusPlus.Infrastructure.Logging;
using BazaarPlusPlus.Localization;
using BazaarPlusPlus.ModApi;
using BazaarPlusPlus.ModApi.Clients;
using BazaarPlusPlus.ModApi.Http;
using BazaarPlusPlus.Patches;
using BazaarPlusPlus.Patches.RandomCosmetics;
using BazaarPlusPlus.Patches.Tooltips;
using BazaarPlusPlus.Storage.Paths;
using BazaarPlusPlus.Storage.Sqlite;
using HarmonyLib;
using UnityEngine;

namespace BazaarPlusPlus.Host;

/// <summary>
/// What a Mono host adapter (the BepInEx desktop plugin, the iOS port) supplies to
/// <see cref="DesktopHostRuntime"/>.
/// </summary>
internal sealed class MonoHostOptions
{
    public MonoHostOptions(
        IBppLogSink logSink,
        Func<IBppSettingsStore> openSettings,
        IPathProvider paths,
        string pluginAssemblyPath,
        bool selfUpdate = true
    )
    {
        LogSink = logSink ?? throw new ArgumentNullException(nameof(logSink));
        OpenSettings = openSettings ?? throw new ArgumentNullException(nameof(openSettings));
        Paths = paths ?? throw new ArgumentNullException(nameof(paths));
        PluginAssemblyPath = pluginAssemblyPath ?? string.Empty;
        SelfUpdate = selfUpdate;
    }

    public IBppLogSink LogSink { get; }

    /// <summary>Opened after logging is installed, so a broken settings file is logged.</summary>
    public Func<IBppSettingsStore> OpenSettings { get; }

    /// <summary>Resolved by the host before it starts.</summary>
    public IPathProvider Paths { get; }

    /// <summary>The mod assembly; its <c>.version</c> sidecar names the Product Release.</summary>
    public string PluginAssemblyPath { get; }

    /// <summary>Whether the main menu checks for and stages updates; false where the mod ships inside the App.</summary>
    public bool SelfUpdate { get; }
}

internal sealed class DesktopHostRuntime
{
    private readonly MonoBehaviour _owner;
    private readonly MonoHostOptions _options;
    private readonly Harmony _harmony = new Harmony(MyPluginInfo.PLUGIN_GUID);
    private DesktopComposition? _composition;
    private ModApiSession? _modApiSession;
    private BazaarDbLinkClient? _bazaarDbLinkClient;
    private bool _patchesApplied;
    private bool _teardownStarted;

    // Captured at startup because teardown releases the database after the
    // composition that owns the path provider is already disposed.
    private string? _runLogDatabasePath;

    // Install logging before opening settings so a broken settings file is reported.
    // The assembly's .version sidecar supplies the Product Release.
    public DesktopHostRuntime(MonoBehaviour owner, MonoHostOptions options)
    {
        _owner = owner ?? throw new ArgumentNullException(nameof(owner));
        _options = options ?? throw new ArgumentNullException(nameof(options));
    }

    public void Start()
    {
        BppLog.Install(_options.LogSink);
        NativeGameTypography.InitializeForCurrentThread();
        var phase = PluginInitializationPhase.PluginVersion;
        try
        {
            BppPluginVersion.Initialize(_options.PluginAssemblyPath);

            var settingsStore = _options.OpenSettings();

            phase = PluginInitializationPhase.Composition;
            var gameBuild = GameBuildProbe.Resolve();
            IClientAttestationSigner signer = HostPlatformKey.IsIos
                ? new Ios.IosAttestationSigner()
                : new OptionalNativeAttestationSigner(
                    Path.GetDirectoryName(_options.PluginAssemblyPath)
                );
            _composition = new DesktopComposition(
                settingsStore,
                gameBuild,
                _options.Paths,
                signer,
                _options.SelfUpdate
            );

            var services = _composition.Services;
            var dataRoot = services.Paths.DataRootDirectoryPath;
            _runLogDatabasePath = string.IsNullOrWhiteSpace(dataRoot)
                ? null
                : PathConstants.RunLogDatabase(dataRoot!);
            BppPatchHost.Install(services, _composition.PatchFeatures);

            if (gameBuild.DetectionWarning != null)
            {
                BppLog.WarnEvent(
                    new BppLogEvent(
                        BppLogFeatureScope.Plugin,
                        "plugin.game_build.degraded",
                        storm: ["reason_code"]
                    ),
                    ("game_build", gameBuild.RawVersion),
                    ("build_channel", gameBuild.Channel),
                    (
                        "reason_code",
                        string.IsNullOrWhiteSpace(gameBuild.RawVersion)
                            ? PluginLogReasonCode.VersionUnreadable
                            : PluginLogReasonCode.DetectionSignalsDisagree
                    )
                );
            }

            phase = PluginInitializationPhase.StaticUtilities;
            InstallStaticUtilities(services, _composition.SettingsDockRegistry);

            phase = PluginInitializationPhase.HarmonyPatches;
            ApplyHarmonyPatches();
            _composition.Integrity = new EnvironmentIntegrityMonitor(
                HostPlatformKey.IsIos ? MonoIntegrity.Ios() : MonoIntegrity.Desktop()
            );
            NativeTooltipSuppression.CapturePatchCapabilities();
            RandomCosmeticPoolPatchCapabilities.Capture();

            phase = PluginInitializationPhase.ReplayRuntime;
            // Construct the replay runtime before composition starts because RunLifecycle and
            // other features read it through CombatReplayModule.
            var combatReplayRuntime = _owner.gameObject.AddComponent<CombatReplayRuntime>();
            combatReplayRuntime.Initialize(
                services,
                _composition.RunLifecycle,
                _composition.PvpBattleCatalog,
                () =>
                    _owner.gameObject.GetComponent<Game.CombatReplay.Video.CombatReplayVideoRecorder>(),
                _composition.ReadTouchClockPanel
            );
            _composition.AttachCombatReplayRuntime(combatReplayRuntime);

            phase = PluginInitializationPhase.Features;
            _composition.Start();

            phase = PluginInitializationPhase.OnlineServices;
            BuildOnlineServices(signer);
            _composition.AttachModApiSession(_modApiSession);
            _composition.AttachAccountLinkClient(_bazaarDbLinkClient);

            phase = PluginInitializationPhase.Mountables;
            _composition.Mountables.MountAll(_owner.gameObject, services);
            BppLog.InfoEvent(
                new BppLogEvent(BppLogFeatureScope.Plugin, "plugin.initialization.succeeded"),
                ("plugin_version", MyPluginInfo.PLUGIN_VERSION),
                ("game_build", gameBuild.RawVersion),
                ("build_channel", gameBuild.Channel)
            );
        }
        catch (Exception ex)
        {
            BppLog.ErrorEvent(
                new BppLogEvent(BppLogFeatureScope.Plugin, "plugin.initialization.failed"),
                ex,
                ("phase", phase),
                ("reason_code", PluginLogReasonCode.InitializationException)
            );
            CleanupFailedInitialization();
            throw;
        }
    }

    public void Tick() => _composition?.Tick();

    public void OnApplicationPause(bool paused)
    {
        if (!_teardownStarted)
            _composition?.OnApplicationPause(paused);
    }

    public void OnApplicationFocus(bool focused)
    {
        if (!_teardownStarted)
            _composition?.OnApplicationFocus(focused);
    }

    public void Stop()
    {
        if (_teardownStarted)
            return;
        _teardownStarted = true;

        var failures = new PluginTeardownAccumulator();
        RunTeardownSteps(failures);
        failures.Run(PluginTeardownStep.ResetPatchHost, BppPatchHost.Reset);
        if (failures.FailedStepCount > 0)
        {
            BppLog.WarnEvent(
                new BppLogEvent(
                    BppLogFeatureScope.Plugin,
                    "plugin.shutdown.degraded",
                    storm: ["reason_code"]
                ),
                failures.FirstException!,
                ("failed_step_count", failures.FailedStepCount),
                ("first_failed_step", failures.FirstFailedStep),
                ("reason_code", PluginLogReasonCode.TeardownStepFailed)
            );
        }
        BppLog.Flush();
    }

    // Unpatch before resetting static catalogs so game callbacks cannot rebuild UI against
    // torn-down services, even when a teardown step throws.
    private void RunTeardownSteps(PluginTeardownAccumulator failures)
    {
        failures.Run(PluginTeardownStep.UnpatchHarmony, UnpatchHarmony);
        failures.Run(
            PluginTeardownStep.UnmountComponents,
            () => _composition?.Mountables.UnmountAll(_owner.gameObject)
        );
        failures.Run(
            PluginTeardownStep.DisposeComposition,
            () =>
            {
                _composition?.Dispose();
                _composition = null;
            }
        );
        failures.Run(
            PluginTeardownStep.DestroyCombatReplayRuntime,
            DestroyComponentIfPresent<CombatReplayRuntime>
        );
        failures.Run(PluginTeardownStep.DisposeOnlineServices, DisposeOnlineServices);
        // After every writer is gone, so the checkpoint can reclaim the whole WAL.
        failures.Run(
            PluginTeardownStep.ReleaseRunLogDatabase,
            () => SqliteShutdown.ReleaseRunLogDatabase(_runLogDatabasePath)
        );
        failures.Run(PluginTeardownStep.UninstallStaticUtilities, UninstallStaticUtilities);
    }

    private static void InstallStaticUtilities(
        IBppServices services,
        SettingsDockEntryRegistry settingsDockRegistry
    )
    {
        var config = services.Config;
        L.Install(
            ReadGameLanguageCode,
            () => ChineseScriptConverter.NormalizeMode(config.ChineseLocaleModeConfig.Value)
        );
        var attributeUnitLocalizer = BppTooltipText.TryLocalizeKeyword;
        CollectionAbilityPlaceholders.AttributeUnitLocalizer = attributeUnitLocalizer;
        EncounterPreviewLocalization.AttributeUnitLocalizer = attributeUnitLocalizer;
        EncounterPreviewLocalization.TextLocalizer = EncounterPreviewGameText.Localize;
        BppSettingsDockCatalog.Install(services.Config, settingsDockRegistry);
        BPPSupporterCatalog.Install(services.Config);
        BppHotkeyService.Install(services.Config);
    }

    private static string ReadGameLanguageCode()
    {
        try
        {
            return PlayerPreferences.Data.LanguageCode ?? string.Empty;
        }
        catch
        {
            return string.Empty;
        }
    }

    private static void UninstallStaticUtilities()
    {
        L.Reset();
        CollectionAbilityPlaceholders.AttributeUnitLocalizer = null;
        EncounterPreviewLocalization.AttributeUnitLocalizer = null;
        EncounterPreviewLocalization.TextLocalizer = null;
        BppSettingsDockCatalog.Reset();
        NativeSettingsLogState.Reset();
        BPPSupporterCatalog.Reset();
        BppHotkeyService.Reset();
        TooltipEncounterProbeReader.Reset();
        BppTooltipSectionRenderPatch.ResetEncounterHealth();
        ChineseTranslationCatalog.Reset();
        NativeGameTypography.Reset();
    }

    private void BuildOnlineServices(IClientAttestationSigner signer)
    {
        // BazaarDB linking uses bazaardb.gg independently of the Mod API. The shorter timeout
        // keeps a hung redemption from stalling the link card for the HttpClient default.
        var linkHttpClient = BppHttpClientFactory.Create(
            productVersion: BppPluginVersion.Current,
            platformKey: HostPlatformKey.Current,
            userAgentSuffix: "BazaarDbLink",
            timeout: TimeSpan.FromSeconds(30)
        );
        _bazaarDbLinkClient = new BazaarDbLinkClient(
            linkHttpClient,
            new Uri(BazaarDbLinkClient.DefaultRedeemEndpoint)
        );

        _modApiSession =
            ModApiSession.TryCreate(
                ModApiUploadDefaults.ApiBaseUrl,
                BppPluginVersion.Current,
                HostPlatformKey.Current,
                "OnlineClient",
                TimeSpan.FromSeconds(ModApiUploadDefaults.RequestTimeoutSeconds),
                attestationSigner: signer
            )
            ?? throw new InvalidOperationException(
                $"Mod API base URL '{ModApiUploadDefaults.ApiBaseUrl}' is not an absolute URL."
            );
    }

    private void ApplyHarmonyPatches()
    {
        // PatchAll aborts on the first bad target. Apply classes independently so only the affected
        // feature degrades, and mark the attempt first so teardown unpatches partial installs.
        _patchesApplied = true;
        ApplyPatchClasses(
            AccessTools.GetTypesFromAssembly(typeof(DesktopHostRuntime).Assembly),
            type => _harmony.CreateClassProcessor(type).Patch()
        );
    }

    internal static void ApplyPatchClasses(IEnumerable<Type> types, Action<Type> patch)
    {
        var failedClasses = 0;
        Exception? firstException = null;
        string? firstFailedType = null;
        foreach (var type in types)
        {
            try
            {
                patch(type);
            }
            catch (Exception ex)
            {
                failedClasses++;
                firstException ??= ex;
                firstFailedType ??= type.FullName ?? type.Name;
                BppLog.DebugEvent(
                    new BppLogEvent(BppLogFeatureScope.Plugin, "plugin.patch.apply_failed"),
                    ex,
                    () =>
                        [
                            ("patch_type", type.FullName ?? type.Name),
                            ("reason_code", PluginLogReasonCode.PatchClassException),
                        ]
                );
            }
        }

        if (failedClasses > 0)
            BppLog.WarnEvent(
                new BppLogEvent(
                    BppLogFeatureScope.Plugin,
                    "plugin.patches.degraded",
                    storm: ["reason_code"]
                ),
                firstException!,
                ("first_failed_patch", firstFailedType),
                ("failed_patch_count", failedClasses),
                ("reason_code", PluginLogReasonCode.PatchClassesFailed)
            );
    }

    private void CleanupFailedInitialization()
    {
        Stop();
    }

    private void DisposeOnlineServices()
    {
        _bazaarDbLinkClient?.Dispose();
        _bazaarDbLinkClient = null;
        _modApiSession?.Dispose();
        _modApiSession = null;
    }

    private void UnpatchHarmony()
    {
        if (!_patchesApplied)
            return;

        _harmony.UnpatchSelf();
        NativeTooltipSuppression.ClearPatchCapabilities();
        RandomCosmeticPoolPatchCapabilities.Clear();
        _patchesApplied = false;
    }

    private void DestroyComponentIfPresent<T>()
        where T : Component
    {
        var component = _owner.GetComponent<T>();
        if (component != null)
            UnityEngine.Object.DestroyImmediate(component);
    }
}
