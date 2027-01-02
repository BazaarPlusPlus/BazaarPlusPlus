using System.Reflection;
using System.Security.Cryptography;
using BazaarPlusPlus.Android.Collection;
using BazaarPlusPlus.Android.CombatReplay;
using BazaarPlusPlus.Android.FullRunReplay;
using BazaarPlusPlus.Android.GameInterop;
using BazaarPlusPlus.Android.GameInterop.CardRental;
using BazaarPlusPlus.Android.Lobby;
using BazaarPlusPlus.Android.Patches;
using BazaarPlusPlus.Android.Settings;
using BazaarPlusPlus.Core.Config;
using BazaarPlusPlus.Core.RunContext;
using BazaarPlusPlus.Core.Runtime;
using BazaarPlusPlus.Core.Ui;
using BazaarPlusPlus.Game.CombatReplay;
using BazaarPlusPlus.Game.HistoryPanel.Ghost;
using BazaarPlusPlus.Game.Lobby;
using BazaarPlusPlus.Game.OverlayPanels;
using BazaarPlusPlus.Game.Upload;
using BazaarPlusPlus.Infrastructure;
using BazaarPlusPlus.Infrastructure.Integrity;
using BazaarPlusPlus.Infrastructure.Logging;
using BazaarPlusPlus.Localization;
using BazaarPlusPlus.Mobile;
using BazaarPlusPlus.Mobile.History;
using BazaarPlusPlus.Mobile.Hud;
using BazaarPlusPlus.Mobile.NativeAdjustment;
using BazaarPlusPlus.Mobile.Previews;
using BazaarPlusPlus.Storage.Paths;
using HarmonyLib;
using Il2CppTheBazaar.Tooltips;
using MelonLoader;
using MelonLoader.Utils;
using UnityEngine;

[assembly: HarmonyDontPatchAll]

namespace BazaarPlusPlus.Android.Host;

internal sealed class AndroidHostRuntime
{
    private const string SettingsFileName = "BazaarPlusPlus.cfg";
    private const string MainMenuSceneName = "MainMenuScene";
    private const int MaxShaderChunks = 2;

    // Force a summary after scene loads so device runs can verify hooks for the scene they waited
    // for.
    private const long SummaryIntervalMs = 60_000;
    private const long SceneSummaryDelayMs = 15_000;
    private long _nextSummaryAt;
    private bool _summaryForced;
    private BppLogField[]? _lastSummary;
    private readonly Action _tickTouchUi;
    private readonly Action _flushHaptics;
    private readonly Action _tickBackbufferScale;
    private Action? _tickFrameStats;
    private AndroidFrameStats? _frameStats;
    private readonly AndroidInteractionLifecycle _interaction;
    private AndroidComposition? _composition;
    private AndroidTouchUi? _touchUi;
    private Game.AndroidCombatStatus? _combatStatus;
    private Game.Haptics.AndroidHapticsObserver? _haptics;
    private AndroidVersionCheck? _versionCheck;
    private AndroidUpdatePrompt? _updatePrompt;
    private AndroidFullRunReplayRuntime? _fullRunReplay;
    private AndroidCombatReplayRuntime? _replayRuntime;
    private Game.AndroidPowerGovernor? _power;
    internal bool ShouldDeferBackgroundWork => _power?.ShouldDeferBackgroundWork == true;
    private Game.AndroidFrameRatePriority? _frameRate;
    private Game.AndroidBackbufferScale? _backbufferScale;
    private Game.AndroidRenderScale? _renderScale;
    private Game.Screenshots.AndroidEndOfRunCapture? _endOfRunCapture;
    private TouchHistoryEntry? _historyPanel;
    private TouchGhostLobbyNoticeSource? _ghostLobbyNotice;
    private AndroidGhostPushObserver? _ghostPushObserver;
    private AndroidOverlayPanels? _overlayPanels;
    private readonly AndroidCardTemplateIndex _templates = new();
    private readonly AndroidJitWarmup _warmup = new(AndroidJitWarmup.Paths);
    private bool _mainThreadBound;
    private AndroidDevLogin? _devLogin;
    private int _labelRevision;
    private AndroidGameAdaptation _labelAdaptation;

    public AndroidHostRuntime()
    {
        // Cached once: a lambda over this would allocate a delegate every frame.
        _flushHaptics = () => _haptics?.FlushFrame();
        _tickBackbufferScale = () => _backbufferScale?.Tick(Time.unscaledTime);
        _tickTouchUi = () =>
        {
            _touchUi?.Tick();
            Guarded("haptics_flush", _flushHaptics);
            // The game re-docks the card column on every layout pass; this keeps it where the
            // player asked for when the native detours are not the last writer of the frame.
            TooltipPositionPatch.Tick();
        };
        _interaction = new AndroidInteractionLifecycle(
            new AndroidInteractionOperations
            {
                BindMainThread = BindMainThread,
                Pump = () => AndroidMainThread.Host.Tick(),
                DevLogin = () => _devLogin?.Tick(),
                Record = () => _composition?.Tick(Time.unscaledTime, ShouldDeferBackgroundWork),
                Replay = () =>
                {
                    _replayRuntime?.Tick();
                    _fullRunReplay?.Tick();
                },
                Panels = () => _overlayPanels?.Frame(Time.unscaledDeltaTime),
                Power = () =>
                    _power?.Tick(
                        Time.unscaledTime,
                        _overlayPanels?.OpenPanelId != null,
                        _fullRunReplay?.Active == true
                            || _replayRuntime?.SavedReplays
                                is { IsReplayStartInProgress: true }
                                    or { IsSavedReplayPlaybackActive: true },
                        _combatStatus?.State
                            is { IsCombatPlaybackActive: true }
                                or { IsCombatPaused: true }
                    ),
                Wake = () => _power?.Wake(),
                MountTouch = () => _touchUi?.EnsureMounted(),
                Touch = _tickTouchUi,
                Quest = () => AndroidPatchHost.Features?.QuestPreview.Tick(),
                Encounter = () => AndroidPatchHost.Features?.EncounterPreview.Tick(),
                HeroPortraits = () => AndroidPatchHost.Features?.HeroPortraits.Tick(),
                RankDisplay = () => AndroidPatchHost.Features?.RankDisplay?.Tick(),
                LateCollectionOwnership = () =>
                    AndroidPatchHost.Features?.CollectionOwnership.Layout(),
                LateTooltip = TooltipPositionPatch.LateTick,
                LateHeroPortraits = () => AndroidPatchHost.Features?.HeroPortraits.LateTick(),
                LatePower = () =>
                    _power?.LateTick(
                        Time.unscaledTime,
                        _overlayPanels?.OpenPanelId != null,
                        _fullRunReplay?.Active == true
                            || _replayRuntime?.SavedReplays
                                is { IsReplayStartInProgress: true }
                                    or { IsSavedReplayPlaybackActive: true },
                        _combatStatus?.State
                            is { IsCombatPlaybackActive: true }
                                or { IsCombatPaused: true }
                    ),
                SceneHeroPortraits = () => AndroidPatchHost.Features?.HeroPortraits.OnSceneLoaded(),
                EndOfRun = () => AndroidPatchHost.Features?.EndOfRunCapture?.Tick(),
                FrameRate = () => _frameRate?.Tick(Time.unscaledTime),
                RenderScale = () =>
                {
                    Guarded("backbuffer_scale", _tickBackbufferScale);
                    _renderScale?.Tick(Time.unscaledTime);
                },
                Font = AndroidGameFont.Tick,
                Settings = () => AndroidNativeSettingsSection.Tick(Time.unscaledTime),
                Rental = AndroidCardRental.Tick,
                Version = () => _versionCheck?.Tick(),
                Prompt = () => _updatePrompt?.Tick(),
                RefreshLabel = RefreshVersionLabel,
                Warmup = () => _warmup.Tick(),
                ReleaseUpgrade = () => AndroidUpgradePreview.Release("scene_changed"),
                ResetCombat = () =>
                {
                    _combatStatus?.Reset();
                    _haptics?.OnContextInterrupted();
                    AndroidPatchHost.Features?.QuestPreview.Dispose();
                },
                ScenePanels = () => _overlayPanels?.SceneLoaded(),
                BeginVersion = () => _versionCheck?.Begin(),
                PauseTouch = () =>
                {
                    _touchUi?.OnAppPaused();
                    _haptics?.OnAppSuspended();
                    Guarded(
                        "app_lifecycle:pause_release_cards",
                        static () => AndroidCardRental.ReleaseIdlePool("app_paused")
                    );
                },
                PauseRecord = () => _composition?.Pause(),
                ResumeRecord = () => _composition?.Resume(),
                RetireFeatures = RetireInteractionFeatures,
                StopTouch = StopTouch,
                StopHistory = StopHistory,
                StopReplay = StopReplay,
                StopPanels = StopPanels,
                StopFont = AndroidGameFont.Dispose,
                StopPump = AndroidMainThread.Host.Stop,
                StopRecord = StopRecordChain,
                Guarded = Guarded,
            }
        );
    }

    public void Initialize(HarmonyLib.Harmony harmony, MelonLogger.Instance logger, string version)
    {
        AndroidMainThread.Host.Capture();
        _devLogin = AndroidDevLogin.Create(harmony);
        MobilePlatform.Install(new AndroidMobilePlatform(() => _overlayPanels));
        BppLog.Install(new MelonLogSink(logger));
        var settings = OpenSettings();
        var mode = ReadPatchMode(settings);
        Guarded(
            "frame_stats_start",
            () =>
            {
                _frameStats = AndroidFrameStats.Create(settings);
                // Cached once, as the constructor's delegates are.
                _tickFrameStats = _frameStats == null ? null : _frameStats.Tick;
            }
        );
        BppLog.InfoEvent(
            new BppLogEvent(BppLogFeatureScope.Android, "android.plugin.loaded"),
            ("version", version),
            ("mode", mode),
            ("sha256", AssemblySha256()),
            ("game_version", Application.version)
        );
        LogPathProbe();
        var isPreview = LogBuildChannelProbe();
        var launch = AndroidLaunch.Read(MelonEnvironment.UserDataDirectory, version);
        _composition = StartRecordChain(
            isPreview,
            settings,
            endOfRunCapture: mode == AndroidPatchMode.Enabled
        );
        _overlayPanels = new AndroidOverlayPanels(
            static () => Il2CppTheBazaar.Data.IsInCombat,
            AndroidCardRental.ReleaseAll,
            static () => Time.frameCount,
            new WalkthroughControl(AndroidPaths.DataRoot(MelonEnvironment.MelonBaseDirectory))
        );
        AndroidPatchHost.OverlayPanels = _overlayPanels;
        AndroidPatchHost.Install(harmony, mode, version, _composition);
        if (mode == AndroidPatchMode.Enabled)
        {
            Guarded(
                "shader_chunk_limit",
                () =>
                {
                    var before = Shader.maximumChunksOverride;
                    if (before <= 0 || before > MaxShaderChunks)
                        Shader.maximumChunksOverride = MaxShaderChunks;
                    BppLog.InfoEvent(
                        new BppLogEvent(
                            BppLogFeatureScope.Android,
                            "android.graphics.shader_chunks"
                        ),
                        ("before", before),
                        ("after", Shader.maximumChunksOverride)
                    );
                }
            );
            Guarded(
                "stack_trace_policy",
                () =>
                {
                    Application.SetStackTraceLogType(LogType.Log, StackTraceLogType.None);
                    Application.SetStackTraceLogType(LogType.Warning, StackTraceLogType.None);
                }
            );
            StartInteraction(settings, launch);
        }
        var integrity = new EnvironmentIntegrityMonitor(
            AndroidIntegrity.Create(harmony.Id, version, _devLogin != null)
        );
        if (_composition != null)
            _composition.Integrity = integrity;
        _nextSummaryAt = Environment.TickCount64 + SummaryIntervalMs;
    }

    public void Frame()
    {
        if (_tickFrameStats != null)
            Guarded("frame_stats", _tickFrameStats);
        _interaction.Frame();
        if (_ghostPushObserver != null)
            Guarded("ghost_push", () => _ghostPushObserver?.Tick(Time.unscaledTime));
        LogHooksSummary();
    }

    /// <summary>
    /// LateUpdate. A tooltip position override only sticks when it is the last write of the frame,
    /// so the dock runs again here after the game's own Update has placed the column.
    /// </summary>
    public void LateFrame() => _interaction.LateFrame();

    private void RefreshVersionLabel()
    {
        var revision = MainMenuVersionUpdateState.Current.Revision;
        var adaptation = _versionCheck?.Adaptation ?? AndroidGameAdaptation.Unknown;
        if (revision != _labelRevision || adaptation != _labelAdaptation)
        {
            _labelRevision = revision;
            _labelAdaptation = adaptation;
            VersionLabelPatch.RefreshCurrent();
        }
    }

    private void LogHooksSummary()
    {
        if (Environment.TickCount64 < _nextSummaryAt)
            return;
        _nextSummaryAt = Environment.TickCount64 + SummaryIntervalMs;
        BppLogField[] summary = [.. AndroidPatchHost.Summary(), .. InteractionSummary()];
        if (!_summaryForced && SameSummary(summary, _lastSummary))
            return;
        _summaryForced = false;
        _lastSummary = summary;
        BppLog.InfoEvent(
            new BppLogEvent(BppLogFeatureScope.Android, "android.hooks.summary"),
            summary
        );
    }

    private static bool SameSummary(BppLogField[] summary, BppLogField[]? last)
    {
        if (last == null || last.Length != summary.Length)
            return false;
        for (var i = 0; i < summary.Length; i++)
            if (summary[i].Name != last[i].Name || !Equals(summary[i].Value, last[i].Value))
                return false;
        return true;
    }

    private BppLogField[] InteractionSummary() =>
        [
            .. _historyPanel?.Summary() ?? [],
            ("replay_starts", _replayRuntime?.Starts ?? 0),
            ("replay_start_failures", _replayRuntime?.StartFailures ?? 0),
            ("replay_exits", _replayRuntime?.ExitsHandled ?? 0),
            ("replay_menu_returns", _replayRuntime?.MenuReturns ?? 0),
            ("replay_session", _replayRuntime?.SavedReplays.HasSavedReplaySession ?? false),
            ("payload_leases_held", _replayRuntime?.SavedReplays.HoldsPayloadLease == true ? 1 : 0),
            ("main_thread_pending", AndroidMainThread.Host.PendingCallbacks),
            ("main_thread_waits", AndroidMainThread.Host.PendingWaits),
            ("main_thread_failures", AndroidMainThread.Host.CallbackFailures),
            .. _touchUi?.Summary() ?? [],
            .. AndroidNativeSettingsSection.Summary(),
            .. _endOfRunCapture?.Summary() ?? [],
            .. AndroidPatchHost.Features?.HeroPortraits.Summary() ?? [],
        ];

    private void BindMainThread()
    {
        if (_mainThreadBound)
            return;
        _mainThreadBound = true;
        AndroidAppLifecycle.PauseChanged = OnPauseChanged;
        AndroidAppLifecycle.FocusChanged = OnFocusChanged;
        AndroidAppLifecycle.Mount();
        var initializedOn = AndroidMainThread.Host.Capture();
        BppLog.InfoEvent(
            new BppLogEvent(BppLogFeatureScope.Android, "android.main_thread.bound"),
            ("thread_id", Environment.CurrentManagedThreadId),
            ("same_as_initialize", initializedOn == Environment.CurrentManagedThreadId)
        );
    }

    private void OnPauseChanged(bool paused)
    {
        _frameStats?.Discard();
        if (!paused)
            _ghostLobbyNotice?.NotifyAppResumed();
        _interaction.PauseChanged(paused);
    }

    private void OnFocusChanged(bool focused)
    {
        if (focused)
            _ghostLobbyNotice?.NotifyAppResumed();
        else
        {
            _touchUi?.OnAppFocusLost();
            _haptics?.OnAppSuspended();
        }
    }

    public void Stop() => _interaction.Stop();

    private void RetireInteractionFeatures()
    {
        AndroidAppLifecycle.PauseChanged = null;
        AndroidAppLifecycle.FocusChanged = null;
        var features = AndroidPatchHost.Features;
        AndroidPatchHost.Retire();
        AndroidSoundtrackWindowController.Reset();
        AndroidChineseTranslationCatalog.Reset();
        TooltipPositionPatch.Reset();
        _overlayPanels?.SetTooltipPreview(null);
        features?.CollectionOwnership.Reset();
        features?.HeroPortraits.Dispose();
        features?.RankDisplay?.Dispose();
        features?.QuestPreview.Dispose();
        _endOfRunCapture?.Dispose();
        _endOfRunCapture = null;
        _combatStatus?.Dispose();
        _combatStatus = null;
        _haptics?.Dispose();
        _haptics = null;
        _updatePrompt = null;
        _versionCheck?.Dispose();
        _versionCheck = null;
        StopGraphics();
    }

    private void StopGraphics()
    {
        Guarded("power_stop", () => _power?.Dispose());
        _power = null;
        Guarded("frame_rate_stop", () => _frameRate?.Dispose());
        _frameRate = null;
        Guarded("render_scale_stop", () => _renderScale?.Dispose());
        _renderScale = null;
        Guarded("backbuffer_scale_stop", () => _backbufferScale?.Dispose());
        _backbufferScale = null;
    }

    private void StopTouch()
    {
        _touchUi?.Dispose();
        _touchUi = null;
    }

    private void StopHistory()
    {
        if (_historyPanel != null && _ghostLobbyNotice != null)
            _historyPanel.PanelShown -= _ghostLobbyNotice.NotifyHistoryOpened;
        _ghostLobbyNotice?.Dispose();
        _ghostLobbyNotice = null;
        _ghostPushObserver?.Dispose();
        _ghostPushObserver = null;
        _historyPanel?.Dispose();
        _historyPanel = null;
    }

    private void StopReplay()
    {
        if (_overlayPanels != null)
        {
            _overlayPanels.ExitFullRunReplay = null;
            _overlayPanels.NativeBackOpen = null;
            _overlayPanels.CollapseReplayDrawer = null;
        }
        _fullRunReplay?.Dispose();
        _fullRunReplay = null;
        _replayRuntime?.Dispose();
        _replayRuntime = null;
    }

    private void StopPanels()
    {
        AndroidPatchHost.OverlayPanels = null;
        _overlayPanels = null;
    }

    private void StartInteraction(IniSettingsStore? settings, AndroidLaunch launch)
    {
        if (settings == null || _overlayPanels is not { } panels)
            return;
        Game.AndroidQuestPreview? questPreview = null;
        Game.AndroidRankDisplay? rankDisplay = null;
        _interaction.Start(
            () =>
            {
                var shared =
                    _composition?.Settings ?? new BppSettings(settings, SettingsPlatform.Mobile);
                var android = new AndroidSettings(settings);
                var upgradePreview = TouchUpgradePreviewSetting.Bind(settings);
                var previewTextSize = TouchPreviewTextSize.Bind(settings);
                var tooltipPosition = TouchTooltipPosition.Bind(settings);
                var power = new Game.AndroidPowerGovernor(
                    () => android.KeepScreenAwake.Value,
                    () => _touchUi?.LowMemory(),
                    () => android.FrameRateMode.Value,
                    () => AndroidCardRental.ReleaseIdlePool("low_memory"),
                    static () => AndroidNativeHud.HasPopup
                );
                _power = power;
                Guarded("power_start", power.Start);
                _frameRate = new Game.AndroidFrameRatePriority(android, power);
                _backbufferScale ??= new Game.AndroidBackbufferScale();
                _renderScale = new Game.AndroidRenderScale(
                    () => android.RenderScale.Value,
                    () => power.BatterySaver,
                    () => power.ThermalRenderScaleCap
                );
                var tooltipPreviewHost = new AndroidTooltipPreviewHost();
                var previewSwitches = new TouchPreviewSwitches(tooltipPreviewHost);
                questPreview = new Game.AndroidQuestPreview(shared);
                var aggregateItemPreview = new Game.AndroidAggregateItemPreview(shared);
                var encounterPreview = new Game.AndroidEncounterPreview(shared);
                var combatStatus = new Game.AndroidCombatStatus(shared);
                rankDisplay = new Game.AndroidRankDisplay(shared);
                _combatStatus = combatStatus;
                Guarded(
                    "haptics_start",
                    () =>
                        _haptics = new Game.Haptics.AndroidHapticsObserver(
                            shared,
                            new AndroidHapticsSink(),
                            () =>
                                _replayRuntime?.SavedReplays
                                    is { IsReplayStartInProgress: true }
                                        or { IsSavedReplayPlaybackActive: true }
                        )
                );
                L.Install(
                    ReadGameLanguageCode,
                    () => ChineseScriptConverter.NormalizeMode(shared.ChineseLocaleModeConfig.Value)
                );
                AndroidUpgradePreview.IsEnabled = () => upgradePreview.Value;
                var enchantPreview = new TouchEnchantPreview<CardTooltipData>(
                    new AndroidEnchantPreviewHost(),
                    () => shared.EnchantPreviewModeConfig.Value,
                    static () =>
                        AndroidChoicePedestals.Read() is { IsSuccess: true } outcome
                            ? outcome.Snapshot
                            : null
                );
                var screenFill = new TouchScreenFill(new AndroidScreenFillHost());
                var melonBase = MelonEnvironment.MelonBaseDirectory;
                var devManifest = AndroidVersionCheck.DevManifest(
                    android.DevReleaseManifestPort.Value
                );
                var versionCheck = new AndroidVersionCheck(
                    AndroidPaths.InstallRoot(melonBase),
                    AndroidPaths.DataRoot(melonBase),
                    launch.Game,
                    launch.RuntimeDigest,
                    devManifest
                );
                _versionCheck = versionCheck;
                _updatePrompt = new AndroidUpdatePrompt(
                    versionCheck,
                    AndroidPaths.DataRoot(melonBase),
                    OpenAppDownload,
                    () => panels.OpenPanelId != null
                );
                if (devManifest != null)
                    BppLog.WarnEvent(
                        new BppLogEvent(
                            BppLogFeatureScope.Android,
                            "android.version_check.dev_manifest"
                        ),
                        ("manifest", devManifest)
                    );
                StartHistory();
                var runContext = _composition?.RunContext ?? new RunContextStore();
                var gameState = new AndroidGameStateProbe();
                _touchUi = new AndroidTouchUi(
                    panels,
                    _historyPanel == null ? null : source => _historyPanel?.Open(source),
                    _composition?.LiveBuild,
                    _composition?.Supporters,
                    new AndroidCollectionCatalog(
                        Path.Combine(AndroidPaths.DataRoot(melonBase), "CollectionCatalog")
                    ),
                    new TouchCombatClockData(
                        combatStatus.State,
                        () => shared.EnableCombatStatusBarConfig.Value,
                        runContext,
                        gameState,
                        combatStatus.TogglePause,
                        MonsterDetailLayout.CoversClock
                    ),
                    previewSwitches,
                    screenFill,
                    new Game.AndroidVoiceSubtitles(
                        shared,
                        AndroidPaths.DataRoot(melonBase),
                        runContext
                    ),
                    _composition == null ? null : () => shared.ShowNetworkLatencyConfig.Value,
                    _ghostLobbyNotice
                );
                AndroidSettingsDock.Install(
                    shared,
                    new AndroidSettingsDockSettings(
                        upgradePreview,
                        previewTextSize,
                        android.FrameRatePriority,
                        android.FrameRateMode,
                        android.KeepScreenAwake,
                        android.RenderScale,
                        tooltipPosition
                    ),
                    new AndroidSettingsDockHooks(
                        ReleaseUpgradePreview: AndroidUpgradePreview.Release,
                        TooltipPositionChanged: TooltipPositionPatch.Refresh,
                        HistoryAvailable: () =>
                            _historyPanel != null && !Il2CppTheBazaar.Data.IsInCombat,
                        OpenHistory: () => _historyPanel?.Open("settings"),
                        GameUpdateStatus: () => versionCheck.GameUpdateStatus,
                        OpenGameUpdate: () =>
                        {
                            if (versionCheck.Update is { } update)
                                OpenAppDownload(update);
                        },
                        RefreshNameOverride: () =>
                            Guarded(
                                "name_override_refresh",
                                Game.AndroidNameOverride.TryRefreshVisibleHeroBanners
                            ),
                        RefreshRankDisplay: () =>
                            Guarded("rank_display_refresh", () => rankDisplay?.RequestRefresh()),
                        RefreshPreviews: () =>
                            Guarded("preview_settings_refresh", RefreshNativePreview),
                        ChineseLocaleModeChanged: () =>
                            Guarded(
                                "locale_settings_refresh",
                                () =>
                                {
                                    _historyPanel?.RefreshLocalization();
                                    AndroidPatchHost.Features?.CollectionOwnership.Localize();
                                }
                            ),
                        HapticFeedbackChanged: enabled =>
                            Guarded("haptics_toggle", () => _haptics?.OnSettingsToggled(enabled)),
                        HapticFeedbackAvailable: () => _haptics?.IsAvailable == true,
                        GhostPushUiState: () =>
                            _ghostPushObserver?.ReadUiState() ?? GhostPushUiState.Unavailable,
                        ToggleGhostPush: enabled =>
                            Guarded("ghost_push_toggle", () => _ghostPushObserver?.Toggle(enabled))
                    )
                );
                panels.SetTooltipPreview(previewSwitches.Collapse);
                if (_composition is { } record)
                    _endOfRunCapture = new Game.Screenshots.AndroidEndOfRunCapture(
                        record.Services,
                        () => shared.BazaarDbUploadEnabled.Value,
                        AndroidComposition.DatabaseOptions
                    );
                AndroidPatchHost.Publish(
                    new AndroidInteractionFeatures(
                        tooltipPreviewHost,
                        previewSwitches,
                        enchantPreview,
                        screenFill,
                        encounterPreview,
                        new Game.HeroPortraits.AndroidAnimatedHeroPortraitController(shared),
                        previewTextSize,
                        shared.EnableBilingualItemNamesConfig,
                        aggregateItemPreview,
                        _composition == null
                            ? null
                            : new Game.AndroidRunSkillImpactTooltip(
                                _composition.RunSkillImpact,
                                shared,
                                runContext
                            ),
                        questPreview,
                        combatStatus,
                        versionCheck,
                        _updatePrompt,
                        _endOfRunCapture,
                        tooltipPosition,
                        shared.EnableNameOverrideConfig,
                        rankDisplay
                    )
                );
            },
            () =>
            {
                panels.SetTooltipPreview(null);
                _touchUi?.Dispose();
                _touchUi = null;
                if (_historyPanel != null && _ghostLobbyNotice != null)
                    _historyPanel.PanelShown -= _ghostLobbyNotice.NotifyHistoryOpened;
                _ghostLobbyNotice?.Dispose();
                _ghostLobbyNotice = null;
                _ghostPushObserver?.Dispose();
                _ghostPushObserver = null;
                _historyPanel?.Dispose();
                _historyPanel = null;
                StopReplay();
                questPreview?.Dispose();
                rankDisplay?.Dispose();
                _endOfRunCapture?.Dispose();
                _endOfRunCapture = null;
                _combatStatus?.Dispose();
                _combatStatus = null;
                _haptics?.Dispose();
                _haptics = null;
                _versionCheck?.Dispose();
                _versionCheck = null;
                _updatePrompt = null;
                StopGraphics();
            },
            exception =>
            {
                BppLog.ErrorEvent(
                    new BppLogEvent(BppLogFeatureScope.Android, "android.interaction.start_failed"),
                    exception
                );
            }
        );
    }

    private void StartHistory()
    {
        var composition = _composition;
        if (composition == null)
            return;
        _interaction.StartHistory(
            () =>
            {
                var runtime = new AndroidCombatReplayRuntime(
                    composition.Services,
                    composition.RunLifecycle,
                    composition.ReplayGate,
                    new SavedReplayCatalog(composition.Battles, composition.Replays)
                );
                _replayRuntime = runtime;
                runtime.Start();
                _fullRunReplay = new AndroidFullRunReplayRuntime(
                    composition,
                    () => _touchUi?.ClockPanel
                );
                _overlayPanels!.ExitFullRunReplay = _fullRunReplay.TryExit;
                _overlayPanels.NativeBackOpen = () =>
                    _fullRunReplay.Active
                    && (AndroidNativeHud.IsInspectingCard || AndroidNativeHud.HasPopup);
                _overlayPanels.CollapseReplayDrawer = _fullRunReplay.TryCollapseDrawer;
                var dependencies = composition.CreateHistoryDependencies(
                    () => _replayRuntime?.SavedReplays,
                    _templates.Contains,
                    _fullRunReplay.StartAsync
                );
                _historyPanel = new TouchHistoryEntry(
                    new TouchHistoryData(
                        dependencies,
                        () => _replayRuntime?.SavedReplays,
                        AndroidLobbyScene.IsActive,
                        _templates,
                        composition.Supporters
                    )
                );
                if (dependencies.GhostSyncService != null)
                {
                    Guarded(
                        "ghost_push_start",
                        () =>
                            _ghostPushObserver = new AndroidGhostPushObserver(
                                new AndroidGhostPushBridge(),
                                dependencies.GhostSyncService,
                                composition.RunContext,
                                () => _replayRuntime?.SavedReplays,
                                () => _fullRunReplay?.Active == true,
                                AndroidLobbyScene.IsActive,
                                composition.CombatReplayDirectory,
                                () => _historyPanel?.Close("ghost_replay"),
                                id => _historyPanel?.TrackImportedGhostBattle(id)
                            )
                    );

                    if (UploadPumpBootstrap.CanActivate(composition.Services.GameBuild.Channel))
                    {
                        Guarded(
                            "ghost_lobby_notice_start",
                            () =>
                            {
                                var gameStateProbe = new AndroidGameStateProbe();
                                var notice = new TouchGhostLobbyNoticeSource(
                                    dependencies.GhostSyncService,
                                    new GhostLobbyNoticeStore(
                                        PathConstants.GhostLobbyNoticeState(
                                            composition.Services.Paths.RequireDataRoot()
                                        )
                                    ),
                                    AndroidHistoryPorts.ProfileAccountId,
                                    () => _replayRuntime?.SavedReplays,
                                    composition.CombatReplayDirectory,
                                    () =>
                                    {
                                        var inGameRun =
                                            composition.RunContext.IsInGameRun
                                            || IsAndroidInGameRunOrSpectating(gameStateProbe);
                                        var accountId = AndroidHistoryPorts
                                            .ProfileAccountId()
                                            ?.Trim();
                                        var native = ReadAndroidNativeHudFailClosed();
                                        var hasNativeObstruction =
                                            native.HasPopup
                                            || native.IsInspectingCard
                                            || native.IsEndOfRun
                                            || native.IsChangingScene
                                            || native.IsCoveredByTransition;
                                        return new GhostLobbyNoticeLaunchReadiness(
                                            IsInGameRun: inGameRun,
                                            IsLobbyActive: IsAndroidLobbyActiveWithoutTransition(),
                                            HasSavedReplaySession: _replayRuntime?.SavedReplays
                                                is { HasSavedReplaySession: true },
                                            IsFullRunReplayActive: _fullRunReplay?.Active == true,
                                            AccountId: string.IsNullOrEmpty(accountId)
                                                ? null
                                                : accountId,
                                            HasOpenPanel: _overlayPanels?.OpenPanelId != null,
                                            HasNativeObstruction: hasNativeObstruction
                                        );
                                    },
                                    isSafeInLobby: () =>
                                        IsAndroidLobbyActiveWithoutTransition()
                                        && !composition.RunContext.IsInGameRun
                                        && !IsAndroidInGameRunOrSpectating(gameStateProbe),
                                    isReplaySessionActive: () =>
                                        _replayRuntime?.SavedReplays
                                            is { HasSavedReplaySession: true },
                                    readNativeHudFailClosed: ReadAndroidNativeHudFailClosed,
                                    openGhostSection: () =>
                                        _historyPanel?.OpenGhostSection("ghost_lobby_notice")
                                        == true,
                                    onBattleImported: id =>
                                        _historyPanel?.TrackImportedGhostBattle(id),
                                    beforeReplay: () => _historyPanel?.Close("ghost_replay")
                                );
                                _ghostLobbyNotice = notice;
                                _historyPanel.PanelShown += notice.NotifyHistoryOpened;
                            }
                        );
                    }
                }
                BppLog.InfoEvent(
                    new BppLogEvent(BppLogFeatureScope.Android, "android.history.composed")
                );
            },
            () =>
            {
                if (_historyPanel != null && _ghostLobbyNotice != null)
                    _historyPanel.PanelShown -= _ghostLobbyNotice.NotifyHistoryOpened;
                _ghostLobbyNotice?.Dispose();
                _ghostLobbyNotice = null;
                _ghostPushObserver?.Dispose();
                _ghostPushObserver = null;
                _historyPanel?.Dispose();
                _historyPanel = null;
                StopReplay();
            },
            exception =>
                BppLog.ErrorEvent(
                    new BppLogEvent(BppLogFeatureScope.Android, "android.history.start_failed"),
                    exception
                )
        );
    }

    private static bool IsAndroidLobbyActiveWithoutTransition()
    {
        try
        {
            return AndroidLobbyScene.IsActive() && !Il2Cpp.SceneLoader.IsTransitioning;
        }
        catch
        {
            return false;
        }
    }

    private static bool IsAndroidInGameRunOrSpectating(AndroidGameStateProbe probe)
    {
        try
        {
            return probe.ComputeIsInGameRun() || AndroidGameStateProbe.IsSpectatingOrFailClosed();
        }
        catch
        {
            return true;
        }
    }

    private static NativeHudState ReadAndroidNativeHudFailClosed()
    {
        var hasPopup = true;
        var inspecting = true;
        var endOfRun = true;
        var changingScene = true;
        var covered = true;
        try
        {
            hasPopup = AndroidNativeHud.HasPopup;
        }
        catch { }
        try
        {
            // Read raw card inspection directly without the left-docked tooltip exemption used for run shortcuts.
            inspecting = AndroidNativeHud.IsInspectingCard;
        }
        catch { }
        try
        {
            endOfRun =
                Il2CppTheBazaar.AppState.CurrentState is { } state
                && Il2CppTheBazaar.DataExtensions.IsEndOfRunState(state);
        }
        catch { }
        try
        {
            var loading =
                Il2CppTheBazaar.Data.LoadingScreenController?.TryCast<Il2CppTheBazaar.LoadingScreenController>();
            changingScene =
                Il2Cpp.SceneLoader.IsTransitioning
                || (loading != null && loading.isActiveAndEnabled && loading.FadeAlpha < 1f);
        }
        catch { }
        try
        {
            covered =
                Il2Cpp.SearchOpponentTransition.IsInTransition
                || Il2CppTheBazaar.Data.NewDayTransitionController?.IsActive == true;
        }
        catch { }
        return new NativeHudState(hasPopup, inspecting, endOfRun, changingScene, covered);
    }

    private static void OpenAppDownload(AndroidUpdate update)
    {
        if (update.App is not { } app)
            return;
        BppLog.InfoEvent(
            new BppLogEvent(BppLogFeatureScope.Android, "android.ui.app_download_opened"),
            ("published_game_version", update.PublishedGameVersion),
            ("size", app.Size)
        );
        Application.OpenURL(app.Url.ToString());
    }

    private static string ReadGameLanguageCode()
    {
        try
        {
            return Il2Cpp.PlayerPreferences.Data?.LanguageCode ?? string.Empty;
        }
        catch
        {
            return string.Empty;
        }
    }

    private void StopRecordChain()
    {
        var composition = _composition;
        _composition = null;
        composition?.Stop();
    }

    private static AndroidComposition? StartRecordChain(
        bool? isPreview,
        IniSettingsStore? settings,
        bool endOfRunCapture
    )
    {
        try
        {
            if (settings == null)
                throw new InvalidOperationException("The settings file could not be read.");
            var location = Assembly.GetExecutingAssembly().Location;
            if (!string.IsNullOrEmpty(location))
                BppPluginVersion.Initialize(
                    Path.Combine(Path.GetDirectoryName(location)!, "BazaarPlusPlus.dll")
                );
            var gameBuild = GameBuildInfoResolver.Resolve(Application.version ?? "", isPreview);
            var dataRoot = AndroidPaths.DataRoot(MelonEnvironment.MelonBaseDirectory);
            var composition = new AndroidComposition(
                dataRoot,
                gameBuild,
                settings,
                endOfRunCapture
            );
            composition.Start(Time.unscaledTime);
            BppLog.InfoEvent(
                new BppLogEvent(BppLogFeatureScope.Android, "android.record_chain.started"),
                ("data_root", dataRoot),
                ("database_path", composition.DatabasePath),
                ("journal_mode", AndroidComposition.DatabaseOptions.JournalMode),
                ("build_channel", gameBuild.Channel),
                ("mod_version", BppPluginVersion.Current)
            );
            return composition;
        }
        catch (Exception exception)
        {
            BppLog.ErrorEvent(
                new BppLogEvent(BppLogFeatureScope.Android, "android.record_chain.start_failed"),
                exception
            );
            return null;
        }
    }

    public void SceneLoaded(int buildIndex, string sceneName)
    {
        BppLog.InfoEvent(
            new BppLogEvent(BppLogFeatureScope.Android, "android.scene.loaded"),
            ("index", buildIndex),
            ("name", sceneName)
        );
        _summaryForced = true;
        _nextSummaryAt = Math.Min(_nextSummaryAt, Environment.TickCount64 + SceneSummaryDelayMs);
        _interaction.SceneLoaded(sceneName == MainMenuSceneName);
        _fullRunReplay?.OnSceneChanged();
    }

    private static void RefreshNativePreview()
    {
        AndroidPatchHost.Features?.QuestPreview.Tick();
        var controller = Il2CppTheBazaar.Data.TooltipParentComponent?.CardTooltipController;
        var tooltip =
            controller?.CurrentTooltipData?.TryCast<Il2CppTheBazaar.Tooltips.CardTooltipData>();
        if (controller == null || tooltip == null)
            return;
        controller.ApplyPreviewTooltip(tooltip);
        if (!controller.isLocked)
            controller._legendRenderer?.OnTooltipShown();
    }

    private static void Guarded(string probe, Action step)
    {
        try
        {
            step();
        }
        catch (Exception exception)
        {
            AndroidPatchHost.ReportProbeError(probe, exception);
        }
    }

    private static IniSettingsStore? OpenSettings()
    {
        var path = Path.Combine(MelonEnvironment.UserDataDirectory, SettingsFileName);
        try
        {
            return IniSettingsStore.Open(path);
        }
        catch (Exception exception)
        {
            BppLog.ErrorEvent(
                new BppLogEvent(BppLogFeatureScope.Android, "android.settings.load_failed"),
                exception,
                ("path", path)
            );
            return null;
        }
    }

    private static AndroidPatchMode ReadPatchMode(IniSettingsStore? settings)
    {
        try
        {
            return settings
                    ?.Bind(
                        "Android",
                        "PatchMode",
                        AndroidPatchMode.Enabled,
                        "Enabled installs every hook; Observe installs them but changes nothing; "
                            + "Disabled installs none. Read at startup."
                    )
                    .Value ?? AndroidPatchMode.Enabled;
        }
        catch (Exception exception)
        {
            BppLog.ErrorEvent(
                new BppLogEvent(BppLogFeatureScope.Android, "android.settings.load_failed"),
                exception
            );
            return AndroidPatchMode.Enabled;
        }
    }

    private static string AssemblySha256()
    {
        try
        {
            var location = Assembly.GetExecutingAssembly().Location;
            if (string.IsNullOrEmpty(location))
                return "unknown";
            using var stream = File.OpenRead(location);
            return Convert.ToHexStringLower(SHA256.HashData(stream));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return "unknown";
        }
    }

    private static void LogPathProbe()
    {
        try
        {
            var melonBase = MelonEnvironment.MelonBaseDirectory;
            BppLog.InfoEvent(
                new BppLogEvent(BppLogFeatureScope.Android, "android.paths.probe"),
                ("melon_base", melonBase),
                ("data_root", AndroidPaths.DataRoot(melonBase)),
                ("persistent_data_path", Application.persistentDataPath)
            );
        }
        catch (Exception exception)
        {
            BppLog.ErrorEvent(
                new BppLogEvent(BppLogFeatureScope.Android, "android.paths.probe_failed"),
                exception
            );
        }
    }

    internal static bool? IsPreviewEnvironment(string? environment) =>
        environment switch
        {
            "Production" => false,
            "Staging" or "Ptr" => true,
            _ => null,
        };

    private static bool? LogBuildChannelProbe()
    {
        try
        {
            var method = AccessTools.Method(
                typeof(Il2CppTheBazaar.Config),
                "GetSdkEnvironment",
                Type.EmptyTypes
            );
            if (method != null)
            {
                var environment = method.Invoke(null, null)?.ToString();
                BppLog.InfoEvent(
                    new BppLogEvent(BppLogFeatureScope.Android, "android.build_channel.probe"),
                    ("game_version", Application.version),
                    ("sdk_environment", environment)
                );
                return IsPreviewEnvironment(environment);
            }

            var serverOption = AccessTools.Inner(typeof(Il2CppTheBazaar.Config), "ServerOption");
            BppLog.InfoEvent(
                new BppLogEvent(BppLogFeatureScope.Android, "android.build_channel.probe"),
                ("game_version", Application.version),
                ("server_option", serverOption != null ? "found" : "missing")
            );
            return serverOption != null;
        }
        catch (Exception exception)
        {
            BppLog.ErrorEvent(
                new BppLogEvent(BppLogFeatureScope.Android, "android.build_channel.probe_failed"),
                exception
            );
            return null;
        }
    }
}
