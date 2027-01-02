#nullable enable
using BazaarPlusPlus.Core.Events;
using BazaarPlusPlus.Core.Runtime;
using BazaarPlusPlus.Game.CombatReplay;
using BazaarPlusPlus.Game.FullRunReplay;
using BazaarPlusPlus.Game.HistoryPanel.Ghost;
using BazaarPlusPlus.Game.OverlayPanels;
using BazaarPlusPlus.Game.Supporters;
using BazaarPlusPlus.Game.Upload;
using BazaarPlusPlus.GameInterop;
using BazaarPlusPlus.GameInterop.Touch;
using BazaarPlusPlus.Host;
using BazaarPlusPlus.Host.Desktop;
using BazaarPlusPlus.Host.Ios;
using BazaarPlusPlus.Infrastructure;
using BazaarPlusPlus.Infrastructure.Logging;
using BazaarPlusPlus.Mobile.History;
using BazaarPlusPlus.Mobile.Hud;
using BazaarPlusPlus.ModApi.Clients;
using BazaarPlusPlus.Patches;
using BazaarPlusPlus.Storage.Paths;
using TheBazaar;
using UnityEngine;

namespace BazaarPlusPlus.Game.HistoryPanel;

internal sealed class HistoryPanelMount : IBppMountable
{
    private static TouchHistoryEntry? _touch;
    private static TouchGhostLobbyNoticeSource? _touchLobbyNotice;
    private static IGhostPushHostObserver? _pushObserver;

    private readonly Func<CombatReplayRuntime?> _combatReplayRuntime;
    private readonly Func<ModApiSession?> _modApiSession;
    private readonly Func<BazaarDbLinkClient?> _accountLinkClient;
    private readonly Func<DesktopOverlayPanels?> _overlayHost;
    private IDisposable? _localeChangedSubscription;
    private HistoryPanel? _desktopPanel;
    private DesktopGhostLobbyNoticeHud? _desktopLobbyNotice;

    public HistoryPanelMount(
        Func<CombatReplayRuntime?> combatReplayRuntime,
        Func<ModApiSession?> modApiSession,
        Func<BazaarDbLinkClient?> accountLinkClient,
        Func<DesktopOverlayPanels?> overlayHost
    )
    {
        _combatReplayRuntime = combatReplayRuntime;
        _modApiSession = modApiSession;
        _accountLinkClient = accountLinkClient;
        _overlayHost = overlayHost;
    }

    internal static TouchGhostLobbyNoticeSource? TouchLobbyNotice => _touchLobbyNotice;

    internal static bool TryOpenTouchPanel(string source)
    {
        if (_touch == null)
            return false;
        _touch.Open(source);
        return true;
    }

    internal static void RefreshTouchLocalization() => _touch?.RefreshLocalization();

    internal static GhostPushUiState GetGhostPushUiState() =>
        _pushObserver != null ? _pushObserver.ReadUiState() : GhostPushUiState.Unavailable;

    internal static bool TryToggleGhostPush(bool enable) =>
        _pushObserver != null && _pushObserver.Toggle(enable);

    public void Mount(GameObject host, IBppServices services)
    {
        var combatReplayRuntime = _combatReplayRuntime();
        var overlayHost = _overlayHost();
        var modApiSession = _modApiSession();
        if (combatReplayRuntime == null)
        {
            LogMissingDependency(HistoryPanelMountDependency.CombatReplayRuntime);
            return;
        }

        if (overlayHost == null)
        {
            LogMissingDependency(HistoryPanelMountDependency.OverlayPanelHost);
            return;
        }

        var dataRoot = services.Paths.RequireDataRoot();
        var dependencies = HistoryPanelFactory.Create(
            services.RunContext,
            modApiSession,
            () => combatReplayRuntime,
            PathConstants.RunLogDatabase(dataRoot),
            PathConstants.CombatReplays(dataRoot),
            PathConstants.CombatReplayVideos(dataRoot),
            _accountLinkClient(),
            () =>
                HistoryPanelDecisions.ResolveAccountLinkGate(
                    services.Config.BazaarDbUploadEnabled.Value,
                    services.GameBuild.Channel
                ),
            combatReplayRuntime.FullRunReplays is { } fullRun ? fullRun.StartAsync : null
        );
        _localeChangedSubscription = services.EventBus.Subscribe<ChineseLocaleModeChanged>(_ =>
            HistoryPanel.RefreshLocalization()
        );
        if (TouchPlatform.IsMobile)
        {
            if (dependencies.GhostSyncService != null && modApiSession != null)
            {
                var pushObserver = host.AddComponent<GhostPushDeepLinkObserver>();
                pushObserver.Initialize(
                    new IosGhostPushBridge(),
                    dependencies.GhostSyncService,
                    modApiSession,
                    services.RunContext,
                    () => CombatReplayRuntime.Instance?.SavedReplays,
                    LobbyActive,
                    PathConstants.CombatReplays(dataRoot),
                    () => _overlayHost()?.CloseOpenPanel(),
                    onBattleImported: id => _touch?.TrackImportedGhostBattle(id)
                );
                _pushObserver = pushObserver;
            }
            _touch = new TouchHistoryEntry(
                new TouchHistoryData(
                    dependencies,
                    () => CombatReplayRuntime.Instance?.SavedReplays,
                    LobbyActive,
                    DesktopHistoryCardTemplates.Instance,
                    new DesktopSupporterRotation()
                )
            );
            if (
                dependencies.GhostSyncService != null
                && UploadPumpBootstrap.CanActivate(services.GameBuild.Channel)
            )
            {
                var gameStateProbe = new GameStateProbe();
                _touchLobbyNotice = new TouchGhostLobbyNoticeSource(
                    dependencies.GhostSyncService,
                    new GhostLobbyNoticeStore(PathConstants.GhostLobbyNoticeState(dataRoot)),
                    BppClientCacheBridge.TryGetProfileAccountId,
                    () => CombatReplayRuntime.Instance?.SavedReplays,
                    PathConstants.CombatReplays(dataRoot),
                    () =>
                    {
                        var inGameRun =
                            services.RunContext.IsInGameRun
                            || IsLiveInGameRunOrSpectating(gameStateProbe);
                        var accountId = BppClientCacheBridge.TryGetProfileAccountId()?.Trim();
                        var native = DesktopGhostLobbyNoticeHud.ReadNativeHudFailClosed();
                        var screenshotSuppressed = IsTouchScreenshotSuppressed();
                        var hasNativeObstruction =
                            screenshotSuppressed
                            || native.HasPopup
                            || native.IsInspectingCard
                            || native.IsEndOfRun
                            || native.IsChangingScene
                            || native.IsCoveredByTransition;
                        return new GhostLobbyNoticeLaunchReadiness(
                            IsInGameRun: inGameRun,
                            IsLobbyActive: LobbyActiveWithoutTransition(),
                            HasSavedReplaySession: CombatReplayRuntime.Instance?.SavedReplays
                                is { HasSavedReplaySession: true },
                            IsFullRunReplayActive: FullRunReplayGuard.IsActive,
                            AccountId: string.IsNullOrEmpty(accountId) ? null : accountId,
                            HasOpenPanel: _overlayHost()?.OpenPanelId != null,
                            HasNativeObstruction: hasNativeObstruction
                        );
                    },
                    isSafeInLobby: () =>
                        LobbyActiveWithoutTransition()
                        && !services.RunContext.IsInGameRun
                        && !IsLiveInGameRunOrSpectating(gameStateProbe),
                    isReplaySessionActive: () =>
                        CombatReplayRuntime.Instance?.SavedReplays
                            is { HasSavedReplaySession: true },
                    readNativeHudFailClosed: DesktopGhostLobbyNoticeHud.ReadNativeHudFailClosed,
                    openGhostSection: () => _touch?.OpenGhostSection("ghost_lobby_notice") == true,
                    isScreenshotSuppressed: IsTouchScreenshotSuppressed,
                    onBattleImported: id => _touch?.TrackImportedGhostBattle(id),
                    beforeReplay: () => _overlayHost()?.CloseOpenPanel(),
                    onBadgeChanged: badge =>
                    {
                        if (BppPatchHost.TryGetFeatures(out var features))
                            features!.HistoryMenu.SetUnreadBadge(badge);
                    }
                );
                _touch.PanelShown += _touchLobbyNotice.NotifyHistoryOpened;
            }
            return;
        }

        var panel = host.AddComponent<HistoryPanel>();
        panel.Configure(dependencies);
        panel.AttachToOverlayHost(overlayHost);
        _desktopPanel = panel;

        if (
            dependencies.GhostSyncService != null
            && UploadPumpBootstrap.CanActivate(services.GameBuild.Channel)
        )
        {
            var desktopPush = host.AddComponent<DesktopGhostPushObserver>();
            desktopPush.Initialize(
                new DesktopGhostPushBridge(),
                dependencies.GhostSyncService,
                services.RunContext,
                () => CombatReplayRuntime.Instance?.SavedReplays,
                LobbyActive,
                PathConstants.CombatReplays(dataRoot),
                () => _overlayHost()?.CloseOpenPanel(),
                onBattleImported: id => panel.TrackImportedGhostBattle(id),
                gameRootPath: BepInEx.Paths.GameRootPath
            );
            _pushObserver = desktopPush;

            var lobbyNotice = host.AddComponent<DesktopGhostLobbyNoticeHud>();
            lobbyNotice.Initialize(
                dependencies.GhostSyncService,
                new GhostLobbyNoticeStore(PathConstants.GhostLobbyNoticeState(dataRoot)),
                services.RunContext,
                () => CombatReplayRuntime.Instance?.SavedReplays,
                LobbyActive,
                PathConstants.CombatReplays(dataRoot),
                _overlayHost,
                openGhostSection: () => panel.OpenGhostSectionFromLobbyNotice(),
                onBattleImported: id => panel.TrackImportedGhostBattle(id)
            );
            panel.PanelShown += lobbyNotice.NotifyHistoryOpened;
            _desktopLobbyNotice = lobbyNotice;
        }
    }

    private static bool LobbyActive() =>
        SceneLoader.IsSceneLoaded(SceneID.HeroSelectScene)
        && SceneLoader.ActiveScene == SceneID.HeroSelectScene;

    private static bool LobbyActiveWithoutTransition()
    {
        try
        {
            return LobbyActive() && !SceneLoader.IsTransitioning;
        }
        catch
        {
            return false;
        }
    }

    private static bool IsLiveInGameRunOrSpectating(GameStateProbe probe)
    {
        try
        {
            return probe.ComputeIsInGameRun() || TournamentSpectateState.IsSpectatingOrFailClosed();
        }
        catch
        {
            return true;
        }
    }

    private static bool IsTouchScreenshotSuppressed()
    {
        try
        {
            return !TouchShortcutSuppression.Shown();
        }
        catch
        {
            return true;
        }
    }

    private static void LogMissingDependency(HistoryPanelMountDependency dependency)
    {
        BppLog.ErrorEvent(
            new BppLogEvent(BppLogFeatureScope.HistoryPanel, "history_panel.mount.failed"),
            ("dependency", dependency),
            ("reason_code", HistoryPanelMountReasonCode.DependencyUnavailable)
        );
    }

    public void Unmount(GameObject host)
    {
        _localeChangedSubscription?.Dispose();
        _localeChangedSubscription = null;
        if (_touch != null && _touchLobbyNotice != null)
            _touch.PanelShown -= _touchLobbyNotice.NotifyHistoryOpened;
        _touchLobbyNotice?.Dispose();
        _touchLobbyNotice = null;
        _touch?.Dispose();
        _touch = null;

        if (_desktopPanel != null && _desktopLobbyNotice != null)
            _desktopPanel.PanelShown -= _desktopLobbyNotice.NotifyHistoryOpened;
        _desktopPanel = null;
        _desktopLobbyNotice = null;

        _pushObserver = null;
        var pushObserver = host.GetComponent<GhostPushDeepLinkObserver>();
        if (pushObserver != null)
            UnityEngine.Object.DestroyImmediate(pushObserver);

        var desktopPushObserver = host.GetComponent<DesktopGhostPushObserver>();
        if (desktopPushObserver != null)
            UnityEngine.Object.DestroyImmediate(desktopPushObserver);

        var lobbyNotice = host.GetComponent<DesktopGhostLobbyNoticeHud>();
        if (lobbyNotice != null)
            UnityEngine.Object.DestroyImmediate(lobbyNotice);

        var panel = host.GetComponent<HistoryPanel>();
        if (panel != null)
            UnityEngine.Object.DestroyImmediate(panel);
    }
}
