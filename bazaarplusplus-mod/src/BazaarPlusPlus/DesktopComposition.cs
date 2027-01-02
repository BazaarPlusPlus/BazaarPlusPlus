#nullable enable
using BazaarPlusPlus.Core.Config;
using BazaarPlusPlus.Core.Events;
using BazaarPlusPlus.Core.Runtime;
using BazaarPlusPlus.Core.Ui;
using BazaarPlusPlus.Game.BilingualItemNames;
using BazaarPlusPlus.Game.BundlePipeline;
using BazaarPlusPlus.Game.ChineseTranslations;
using BazaarPlusPlus.Game.CollectionPanel;
using BazaarPlusPlus.Game.CombatReplay;
using BazaarPlusPlus.Game.CombatReplay.Video;
using BazaarPlusPlus.Game.CombatStatusBar;
using BazaarPlusPlus.Game.CosmeticNames;
using BazaarPlusPlus.Game.DetailedPreview;
using BazaarPlusPlus.Game.EncounterPreview;
using BazaarPlusPlus.Game.GraphicsUpscaling;
using BazaarPlusPlus.Game.Haptics;
using BazaarPlusPlus.Game.HeroPortraits;
using BazaarPlusPlus.Game.HistoryPanel;
using BazaarPlusPlus.Game.HistoryPanel.Ghost;
using BazaarPlusPlus.Game.Input;
using BazaarPlusPlus.Game.ItemEnchantPreview;
using BazaarPlusPlus.Game.LegendaryPosition;
using BazaarPlusPlus.Game.LiveBuildPanel;
using BazaarPlusPlus.Game.LiveBuildPanel.Recommendations;
using BazaarPlusPlus.Game.Lobby;
using BazaarPlusPlus.Game.MusicNotes;
using BazaarPlusPlus.Game.NameOverride;
using BazaarPlusPlus.Game.NetworkLatency;
using BazaarPlusPlus.Game.OverlayPanels;
using BazaarPlusPlus.Game.PostCombatImpact;
using BazaarPlusPlus.Game.PvpBattles.Persistence;
using BazaarPlusPlus.Game.RunLifecycle;
using BazaarPlusPlus.Game.RunLogging;
using BazaarPlusPlus.Game.RunSkillImpact;
using BazaarPlusPlus.Game.Screenshots;
using BazaarPlusPlus.Game.Settings;
using BazaarPlusPlus.Game.SkillAnimations;
using BazaarPlusPlus.Game.StreamOverlay;
using BazaarPlusPlus.Game.Supporters;
using BazaarPlusPlus.Game.Tooltips;
using BazaarPlusPlus.Game.VoiceSubtitles;
using BazaarPlusPlus.GameInterop;
using BazaarPlusPlus.GameInterop.CardPreview;
using BazaarPlusPlus.GameInterop.DayTiers;
using BazaarPlusPlus.GameInterop.Encounter;
using BazaarPlusPlus.GameInterop.RunLifecycle;
using BazaarPlusPlus.GameInterop.RunSnapshot;
using BazaarPlusPlus.GameInterop.StaticCards;
using BazaarPlusPlus.GameInterop.Tooltips;
using BazaarPlusPlus.GameInterop.Touch;
using BazaarPlusPlus.GameInterop.VoiceSubtitles;
using BazaarPlusPlus.Host;
using BazaarPlusPlus.Host.Ios;
using BazaarPlusPlus.Infrastructure;
using BazaarPlusPlus.Infrastructure.Integrity;
using BazaarPlusPlus.Infrastructure.RemoteEmbeddedCatalog;
using BazaarPlusPlus.Mobile;
using BazaarPlusPlus.Mobile.Previews;
using BazaarPlusPlus.ModApi;
using BazaarPlusPlus.ModApi.Clients;
using BazaarPlusPlus.Patches;
using BazaarPlusPlus.Patches.PostCombatImpact;
using BazaarPlusPlus.Patches.Tooltips;
using BazaarPlusPlus.Storage.Paths;
using BazaarPlusPlus.Storage.RunLog;
using BazaarPlusPlus.Storage.RunLog.Replication;
using BazaarPlusPlus.Storage.Sqlite;

namespace BazaarPlusPlus;

internal sealed class DesktopComposition : IDisposable
{
    internal EnvironmentIntegrityMonitor? Integrity { get; set; }

    private readonly CoreComposition _core;
    private readonly BppStaticCardMapProvider _staticCardMapProvider = new();
    private readonly GameDataDayTierResolver _dayTierResolver = new GameDataDayTierResolver(
        new GameDataDayTierSource()
    );
    private readonly IBppServices _services;
    private readonly BppMountableRegistry _mountables = new();
    private readonly SettingsDockEntryRegistry _settingsDockRegistry = new();
    private readonly RunLifecycleModule _runLifecycle;
    private readonly CombatReplayModule _combatReplayModule;
    private readonly CombatStatusBarModule _combatStatusBarModule;
    private readonly PostCombatImpactModule _postCombatImpactModule;
    private readonly RunSkillImpactModule _runSkillImpactModule;
    private readonly RunLoggingModule _runLoggingModule;
    private readonly BundleSealCoordinator _bundleSealCoordinator;
    private readonly EncounterPreviewPlanPublisher _encounterPreviewPlans;
    private readonly INativeCardPreviewHost _nativeCardPreviewHost;
    private readonly EndOfRunCaptureWorkflow _endOfRunCaptureWorkflow;
    private readonly TouchHudMount? _touchHudMount;
    private MobileHapticsObserver? _mobileHaptics;
    private readonly BppPatchFeatures _patchFeatures;
    private readonly VoiceSubtitlesModule _voiceSubtitlesModule;
    private readonly VoiceSubtitlesInteropModule _voiceSubtitlesInteropModule;
    private readonly SupporterCatalogModule _supporterCatalogModule;
    private readonly IRemoteEmbeddedCatalog<TenWinBuildCorpus> _buildRecommendationCatalog;
    private readonly BuildRecommendationRepository _buildRecommendationRepository;
    private readonly IClientAttestationSigner _attestationSigner;
    private ModApiSession? _modApiSessionRef;
    private BazaarDbLinkClient? _accountLinkClientRef;
    private PvpBattleCatalog? _pvpBattleCatalog;

    internal static SettingsPlatform SettingsTarget =>
        TouchPlatform.IsMobile ? SettingsPlatform.Mobile : SettingsPlatform.Desktop;
    internal static string BundlePlatform => HostPlatformKey.IsIos ? "ios" : "desktop";

    public IBppServices Services => _services;

    public TouchRect? ReadTouchClockPanel() => _touchHudMount?.ClockPanel;

    public RunLifecycleModule RunLifecycle => _runLifecycle;

    public IPvpBattleCatalog PvpBattleCatalog =>
        _pvpBattleCatalog ??= new PvpBattleCatalog(
            new PvpBattleSqliteStore(
                PathConstants.RunLogDatabase(_services.Paths.RequireDataRoot()),
                SqliteOpenOptions.Default
            )
        );

    public BppMountableRegistry Mountables => _mountables;
    public SettingsDockEntryRegistry SettingsDockRegistry => _settingsDockRegistry;
    public BppPatchFeatures PatchFeatures => _patchFeatures;

    public DesktopComposition(
        IBppSettingsStore settingsStore,
        GameBuildInfo gameBuild,
        IPathProvider paths,
        IClientAttestationSigner attestationSigner,
        bool selfUpdate = true
    )
    {
        if (settingsStore == null)
            throw new ArgumentNullException(nameof(settingsStore));
        if (gameBuild == null)
            throw new ArgumentNullException(nameof(gameBuild));

        if (paths == null)
            throw new ArgumentNullException(nameof(paths));
        _attestationSigner = attestationSigner;
        _core = new CoreComposition(
            settingsStore,
            paths,
            new GameStateProbe(),
            new EncounterStateProbe(),
            new RunSnapshotProbe(),
            gameBuild,
            SettingsTarget
        );
        _services = _core.Services;
        var eventBus = _services.EventBus;

        _runLifecycle = new RunLifecycleModule(
            eventBus,
            _services.GameStateProbe,
            _services.RunContext,
            new GameRunLifecycleSource()
        );
        _combatReplayModule = new CombatReplayModule(eventBus);
        _combatStatusBarModule = new CombatStatusBarModule(eventBus);
        _postCombatImpactModule = new PostCombatImpactModule(_staticCardMapProvider);
        _voiceSubtitlesModule = new VoiceSubtitlesModule(_services.Paths.RequireDataRoot());
        _voiceSubtitlesInteropModule = new VoiceSubtitlesInteropModule();
        var dataRoot = _services.Paths.RequireDataRoot();
        var skillTemplates = new DesktopRunSkillTemplateProvider();
        _runSkillImpactModule = new RunSkillImpactModule(
            eventBus,
            _services.Config,
            _services.RunContext,
            skillTemplates,
            PathConstants.RunSkillImpact(dataRoot)
        );
        _supporterCatalogModule = new SupporterCatalogModule(
            () => _services.Config.UseFixedSupporterListConfig.Value,
            observer => SupporterCatalogFactory.Create(dataRoot, observer),
            () => DateTime.UtcNow,
            SupporterCatalogSettings.BuildCacheFilePath(dataRoot)
        );
        _nativeCardPreviewHost = new NativeCardPreviewHost(new NativeTooltipDataFactoryAdapter());
        _buildRecommendationCatalog = TenWinBuildCatalogFactory.Create(
            _services.Paths.RequireDataRoot()
        );
        _buildRecommendationRepository = new BuildRecommendationRepository(
            _buildRecommendationCatalog,
            StaticDataCardSizeSource.Resolve
        );
        var encounterPreviewCachePath = System.IO.Path.Combine(
            _services.Paths.RequireDataRoot(),
            "EncounterPreview",
            "preview-plans.json"
        );
        _encounterPreviewPlans = new EncounterPreviewPlanPublisher(
            _services,
            _staticCardMapProvider,
            _dayTierResolver,
            encounterPreviewCachePath,
            TryResolveEncounterPreviewSeedPath()
        );
        _endOfRunCaptureWorkflow = new EndOfRunCaptureWorkflow(_services);
        _patchFeatures = new BppPatchFeatures(
            new EncounterPreviewModule(_services.Config, _encounterPreviewPlans.Reads),
            _endOfRunCaptureWorkflow,
            _postCombatImpactModule,
            new DesktopRunSkillImpactFeed(
                _runSkillImpactModule,
                skillTemplates,
                _services.Config,
                _services.RunContext
            ),
            new DesktopRankDisplayService(_services.Config)
        );
        var battleCatalog = PvpBattleCatalog;
        var gameDataCache = GameBuildProbe.GameDataCacheDirectory();
        _runLoggingModule = new RunLoggingModule(
            eventBus,
            _services.RunContext,
            _services.RunSnapshot,
            _services.GameBuild.Channel.ToString(),
            () =>
                new QueuedRunLogStore(
                    new RunLogStore(_services.Paths),
                    new RunLogStoreLoggerBridge()
                ),
            battleCatalog.AttachToRun,
            () => _combatReplayModule.Runtime?.HasPendingPersistence == true,
            static () => DateTimeOffset.UtcNow,
            PathConstants.RunLogDatabase(_services.Paths.RequireDataRoot()),
            playerAccountIdResolver: BppClientCacheBridge.TryGetProfileAccountId,
            bundleScreenshotRequestedResolver: () => _services.Config.BazaarDbUploadEnabled.Value,
            modVersionResolver: () => BppPluginVersion.Current,
            subscribeRankRefreshed: BppClientCacheBridge.SubscribeRankRefreshed,
            gameDataEtagResolver: () => GameDataManifest.ReadGameDataEtag(gameDataCache)
        );
        _bundleSealCoordinator = DesktopBundleSealCoordinator.Create(
            _services,
            bundlerVersion: BppPluginVersion.Current,
            platform: BundlePlatform,
            readEnvironmentIntegrity: () => Integrity?.EvaluateAction("bundle_seal").Report
        );

        _core.Register(_runLifecycle);
        _core.Register(_combatReplayModule);
        _core.Register(_combatStatusBarModule);
        if (!TouchPlatform.IsMobile)
            _core.Register(_postCombatImpactModule);
        _core.Register(_runSkillImpactModule);
        _core.Register(_voiceSubtitlesInteropModule);
        _core.Register(_voiceSubtitlesModule);
        _core.Register(_supporterCatalogModule);
        _core.Register(_runLoggingModule);
        _core.Register(_bundleSealCoordinator);
        IosHeroCardBundlePreloader? heroBundlePreloader = null;
        if (HostPlatformKey.IsIos)
        {
            heroBundlePreloader = new IosHeroCardBundlePreloader(eventBus);
            _core.Register(heroBundlePreloader);
        }

        _settingsDockRegistry.Register(BazaarDbBundleSettingsDockEntry.Create());
        _settingsDockRegistry.Register(FixedSupporterListSettingsDockEntry.Create());
        VoiceSubtitlesSettingsDockEntry.RegisterAll(_settingsDockRegistry);
        _settingsDockRegistry.Register(
            ChineseLocaleModeSettingsDockEntry.Create(() =>
            {
                eventBus.Publish(new ChineseLocaleModeChanged());
                _patchFeatures.CollectionOwnership.Localize();
            })
        );
        _settingsDockRegistry.Register(ChineseTranslationSettingsDockEntry.Create());
        _settingsDockRegistry.Register(BilingualItemNamesSettingsDockEntry.Create());
        _settingsDockRegistry.Register(CosmeticNamesSettingsDockEntry.Create());
        PanelButtonSettingsDockEntries.RegisterAll(_settingsDockRegistry);
        _settingsDockRegistry.Register(NetworkLatencySettingsDockEntry.Create());
        _settingsDockRegistry.Register(
            CombatStatusBarSettingsDockEntry.Create(
                CombatStatusBar.State.OnVisibilitySettingChanged
            )
        );
        _settingsDockRegistry.Register(new EndOfRunScreenshotSettingsDockEntry());
        _settingsDockRegistry.Register(ItemEnchantPreviewSettingsDockEntry.Create());
        _settingsDockRegistry.Register(
            RunSkillImpactSettingsDockEntry.Create(enabled =>
            {
                if (!enabled)
                    RunSkillImpactTooltipPatch.ClearPooledPresentation();
            })
        );
        var overlayPanelHostMount = new OverlayPanelHostMount();
        if (TouchPlatform.IsMobile)
        {
            // Before any touch surface builds Mobile UI (ADR-0025).
            MobilePlatform.Install(new TouchMobilePlatform(() => overlayPanelHostMount.Host));
            var upgradePreview = TouchUpgradePreviewSetting.Bind(settingsStore);
            TouchUpgradePreview.Bind(
                upgradePreview,
                static () => !MobilePlatform.Port.PlayState().PreviewsUpgrade
            );
            TouchEnchantPreviewHost.Preview =
                new TouchEnchantPreview<TheBazaar.Tooltips.CardTooltipData>(
                    new TouchEnchantPreviewHost(),
                    () => _services.Config.EnchantPreviewModeConfig.Value,
                    () => TooltipEncounterProbeReader.ReadChoice(_services.EncounterState)
                );
            _patchFeatures.TouchEnchantPreview = TouchEnchantPreviewHost.Preview;
            _patchFeatures.BeginTouchUpgradeTooltip = TouchUpgradePreview.BeginTooltip;
            _settingsDockRegistry.Register(
                HistoryPanelHotkeyDockEntry.Create(resolveHotkeyDisplay: null)
            );
            _settingsDockRegistry.Register(
                new GhostPushSettingsDockEntry(
                    HistoryPanelMount.GetGhostPushUiState,
                    enabled => HistoryPanelMount.TryToggleGhostPush(enabled)
                )
            );
            _settingsDockRegistry.Register(TouchUpgradePreviewSetting.DockEntry(upgradePreview));
            _settingsDockRegistry.Register(
                HapticFeedbackSettingsDockEntry.Create(
                    enabled => _mobileHaptics?.OnSettingsToggled(enabled),
                    () => _mobileHaptics == null || _mobileHaptics.IsAvailable
                )
            );
        }
        else
        {
            _settingsDockRegistry.Register(HistoryPanelHotkeyDockEntry.Create());
            _settingsDockRegistry.Register(
                new GhostPushSettingsDockEntry(
                    HistoryPanelMount.GetGhostPushUiState,
                    enabled => HistoryPanelMount.TryToggleGhostPush(enabled)
                )
            );
            _settingsDockRegistry.Register(UpgradePreviewActivationSettingsDockEntry.Create());
        }
        _settingsDockRegistry.Register(
            DetailedPreviewSettingsDockEntry.Create(enabled =>
            {
                if (enabled)
                    return;
                EncounterEventTooltipPatch.ClearPooledPresentation();
                HeroLevelRewardsTooltipPatch.ClearPooledPresentation();
                QuestRewardPreviewTooltipPatch.ClearPooledPresentation();
                AggregateItemMissingTypesTooltipPatch.ClearPooledPresentation();
            })
        );
        _settingsDockRegistry.Register(
            LegendaryPositionSettingsDockEntry.Create(_ =>
                LegendaryPositionUiRefresh.TryRefreshVisibleDisplays()
            )
        );
        _settingsDockRegistry.Register(
            NameOverrideSettingsDockEntry.Create(_ =>
                NameOverrideUiRefresh.TryRefreshVisibleHeroBanners()
            )
        );
        if (
            UnityEngine.Application.platform
            is UnityEngine.RuntimePlatform.OSXPlayer
                or UnityEngine.RuntimePlatform.WindowsPlayer
        )
            GraphicsUpscalingSettingsDockEntry.RegisterAll(_settingsDockRegistry);
        _settingsDockRegistry.Register(AnimatedHeroPortraitsSettingsDockEntry.Create());
        TouchGraphicsSettings? graphics = null;
        if (TouchPlatform.IsMobile)
        {
            graphics = new TouchGraphicsSettings(settingsStore);
            graphics.Register(_settingsDockRegistry);
        }
        else
        {
            _settingsDockRegistry.Register(AtlasStampSettingsDockEntry.CreateEntry());
            _settingsDockRegistry.Register(ClassicHeroSelectionSettingsDockEntry.Create());
            _settingsDockRegistry.Register(AnimatedSkillsSettingsDockEntry.Create());
            _mountables.Register(
                new ComponentMount<SkillAnimationController>(
                    (controller, services) =>
                    {
                        controller.Initialize(services.Config);
                        _patchFeatures.SkillAnimation = controller;
                    }
                )
            );
        }

        _mountables.Register(
            new UploadPumpMount(
                () => Integrity?.LatestReport.ToCompactHeaderValue(),
                _attestationSigner
            )
        );
        if (!TouchPlatform.IsMobile)
        {
            _mountables.Register(
                new ComponentMount<LiveStreamOverlayObserver>(
                    (observer, services) => observer.Initialize(services)
                )
            );
            _mountables.Register(
                new ComponentMount<ClassicHeroSelectionController>(
                    (controller, services) => controller.Initialize(services.Config)
                )
            );
        }
        _mountables.Register(
            new ComponentMount<MainMenuRankPlaqueController>(
                (controller, services) => controller.Initialize(services.Config)
            )
        );
        if (
            UnityEngine.Application.platform
            is UnityEngine.RuntimePlatform.OSXPlayer
                or UnityEngine.RuntimePlatform.WindowsPlayer
        )
        {
            _mountables.Register(
                new ComponentMount<GraphicsUpscalingController>(
                    (controller, services) => controller.Initialize(services.Config)
                )
            );
        }
        _mountables.Register(
            new ComponentMount<EncounterPreviewStaticDataObserver>(
                (observer, _) => observer.Initialize(_encounterPreviewPlans)
            )
        );
        // The overlay host must mount before every Main Overlay Panel mount below: panels
        // register their lifecycle with it through the accessor.
        _mountables.Register(overlayPanelHostMount);
        _mountables.Register(
            new CollectionPanelMount(
                () => overlayPanelHostMount.Host,
                _staticCardMapProvider,
                _nativeCardPreviewHost,
                _dayTierResolver,
                _patchFeatures.CollectionInspection
            )
        );
        if (!TouchPlatform.IsMobile)
        {
            _mountables.Register(
                new ComponentMount<CombatReplayVideoRecorder>((c, s) => c.Initialize(s))
            );
        }
        _mountables.Register(new ComponentMount<CombatStatusBar>((c, s) => c.Initialize(s)));
        if (!TouchPlatform.IsMobile)
            _mountables.Register(new ComponentMount<NativeMusicNotePreviewController>());
        _mountables.Register(
            new ComponentMount<AnimatedHeroPortraitController>(
                (controller, services) =>
                {
                    _patchFeatures.PortraitAnimation = controller;
                    controller.Initialize(services.Config, _patchFeatures.HeroPortraits);
                }
            )
        );
        if (!TouchPlatform.IsMobile)
        {
            var pairedTooltipHost = new NativePairedTooltipHost();
            _mountables.Register(
                new ComponentMount<PostCombatImpactController>(
                    (c, _) =>
                        c.Initialize(
                            _postCombatImpactModule,
                            new NativePostCombatImpactTooltipView(
                                _nativeCardPreviewHost,
                                pairedTooltipHost
                            )
                        )
                )
            );
        }
        _mountables.Register(
            new ComponentMount<EndOfRunCaptureDriver>(
                (driver, services) => driver.Initialize(_endOfRunCaptureWorkflow, services)
            )
        );
        if (selfUpdate)
            _mountables.Register(
                new ComponentMount<MainMenuVersionCheckController>(
                    (c, services) => c.Initialize(services)
                )
            );
        _mountables.Register(
            new HistoryPanelMount(
                combatReplayRuntime: () => _combatReplayModule.Runtime,
                modApiSession: () => _modApiSessionRef,
                accountLinkClient: () => _accountLinkClientRef,
                overlayHost: () => overlayPanelHostMount.Host
            )
        );
#if DEBUG
        _mountables.Register(new Game.KitGallery.KitGalleryMount(() => overlayPanelHostMount.Host));
#endif
        _mountables.Register(
            new LiveBuildPanelMount(
                () => overlayPanelHostMount.Host,
                _buildRecommendationRepository,
                predicate => _patchFeatures.CanOpenLiveBuildPanelFromMonsterItem = predicate
            )
        );
        if (graphics != null)
        {
            _touchHudMount = new TouchHudMount(
                graphics,
                _voiceSubtitlesModule,
                heroBundlePreloader
            );
            _mountables.Register(_touchHudMount);
            _mountables.Register(
                new ComponentMount<MobileHapticsObserver>(
                    (observer, services) =>
                    {
                        observer.Initialize(services.Config, new IosHapticsSink());
                        _mobileHaptics = observer;
                    }
                )
            );
        }
        else
            _mountables.Register(
                new ComponentMount<DesktopNetworkLatencyHud>(
                    (hud, services) => hud.Initialize(services, () => overlayPanelHostMount.Host)
                )
            );
        _mountables.Register(
            new ComponentMount<CosmeticNameOverlayObserver>(
                (observer, services) => observer.Initialize(services.Config)
            )
        );
        if (!TouchPlatform.IsMobile)
        {
            _mountables.Register(new ComponentMount<VoiceLineDisplayDispatcher>());
            _mountables.Register(new ComponentMount<VersionLabelScanner>());
            _mountables.Register(
                new ComponentMount<TooltipModifierRefreshController>(
                    (c, s) => c.Initialize(s.Config, s.EncounterState, _nativeCardPreviewHost)
                )
            );
        }
    }

    public void AttachCombatReplayRuntime(CombatReplayRuntime runtime) =>
        _combatReplayModule.AttachRuntime(runtime);

    public void AttachModApiSession(ModApiSession? session) => _modApiSessionRef = session;

    public void AttachAccountLinkClient(BazaarDbLinkClient? client) =>
        _accountLinkClientRef = client;

    public void Start() => _core.Start();

    public void Tick()
    {
        if (_services.Config.EnableAtlasStampsConfig is { } stamps)
            AtlasStampTracker.Tick(stamps.Value);
        _runSkillImpactModule.Tick();
    }

    public void OnApplicationPause(bool paused)
    {
        if (!paused)
        {
            _bundleSealCoordinator.Resume();
            return;
        }

        _touchHudMount?.OnAppSuspended();
        _mobileHaptics?.OnAppSuspended();
        _runLoggingModule.FlushPendingWrites(TimeSpan.FromMilliseconds(500));
        _runSkillImpactModule.Flush();
        _bundleSealCoordinator.Pause();
    }

    public void OnApplicationFocus(bool focused)
    {
        if (focused)
        {
            _touchHudMount?.OnAppResumed();
            return;
        }
        _touchHudMount?.OnAppSuspended();
        _mobileHaptics?.OnAppSuspended();
    }

    private static string? TryResolveEncounterPreviewSeedPath()
    {
        try
        {
            var streamingAssets = UnityEngine.Application.streamingAssetsPath;
            return string.IsNullOrWhiteSpace(streamingAssets)
                ? null
                : System.IO.Path.Combine(streamingAssets, "bpp-preview-plans.json");
        }
        catch (Exception)
        {
            return null;
        }
    }

    public void Dispose()
    {
        AtlasStampTracker.Reset();
        _core.Stop();
        _endOfRunCaptureWorkflow.Dispose();
        _encounterPreviewPlans.Dispose();
        _buildRecommendationCatalog.Dispose();
    }
}
