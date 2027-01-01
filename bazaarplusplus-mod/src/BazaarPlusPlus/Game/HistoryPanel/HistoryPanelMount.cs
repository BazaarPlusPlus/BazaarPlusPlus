#nullable enable
using BazaarPlusPlus.Core.Events;
using BazaarPlusPlus.Core.Runtime;
using BazaarPlusPlus.Game.CombatReplay;
using BazaarPlusPlus.Game.HistoryPanel.Ghost;
using BazaarPlusPlus.Game.OverlayPanels;
using BazaarPlusPlus.Game.Supporters;
using BazaarPlusPlus.Game.Upload;
using BazaarPlusPlus.GameInterop.Touch;
using BazaarPlusPlus.Host;
using BazaarPlusPlus.Host.Desktop;
using BazaarPlusPlus.Host.Ios;
using BazaarPlusPlus.Infrastructure;
using BazaarPlusPlus.Infrastructure.Logging;
using BazaarPlusPlus.Mobile.History;
using BazaarPlusPlus.ModApi.Clients;
using BazaarPlusPlus.Storage.Paths;
using TheBazaar;
using UnityEngine;

namespace BazaarPlusPlus.Game.HistoryPanel;

internal sealed class HistoryPanelMount : IBppMountable
{
    private static TouchHistoryEntry? _touch;
    private static IGhostPushHostObserver? _pushObserver;

    private readonly Func<CombatReplayRuntime?> _combatReplayRuntime;
    private readonly Func<ModApiSession?> _modApiSession;
    private readonly Func<BazaarDbLinkClient?> _accountLinkClient;
    private readonly Func<DesktopOverlayPanels?> _overlayHost;
    private IDisposable? _localeChangedSubscription;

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
            return;
        }

        var panel = host.AddComponent<HistoryPanel>();
        panel.Configure(dependencies);
        panel.AttachToOverlayHost(overlayHost);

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
        }
    }

    private static bool LobbyActive() =>
        SceneLoader.IsSceneLoaded(SceneID.HeroSelectScene)
        && SceneLoader.ActiveScene == SceneID.HeroSelectScene;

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
        _touch?.Dispose();
        _touch = null;

        _pushObserver = null;
        var pushObserver = host.GetComponent<GhostPushDeepLinkObserver>();
        if (pushObserver != null)
            UnityEngine.Object.DestroyImmediate(pushObserver);

        var desktopPushObserver = host.GetComponent<DesktopGhostPushObserver>();
        if (desktopPushObserver != null)
            UnityEngine.Object.DestroyImmediate(desktopPushObserver);

        var panel = host.GetComponent<HistoryPanel>();
        if (panel != null)
            UnityEngine.Object.DestroyImmediate(panel);
    }
}
