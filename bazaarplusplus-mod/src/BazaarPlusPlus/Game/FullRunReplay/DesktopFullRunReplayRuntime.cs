#nullable enable
using BazaarPlusPlus.Core.Ui;
using BazaarPlusPlus.Game.CombatReplay;
using BazaarPlusPlus.Game.HistoryPanel.Storage;
using BazaarPlusPlus.Infrastructure;
using BazaarPlusPlus.Infrastructure.Logging;
using BazaarPlusPlus.Mobile.FullRunReplay;
using TheBazaar;

namespace BazaarPlusPlus.Game.FullRunReplay;

internal sealed class DesktopFullRunReplayRuntime : FullRunReplayRuntimeController
{
    internal IFullRunReplayHud Hud { get; }
    protected override FullRunReplaySession Session { get; }

    internal DesktopFullRunReplayRuntime(
        string path,
        SavedReplayCatalog catalog,
        ReplayPayloadOperationGate gate,
        bool isMobile,
        Func<TouchRect?> touchClockPanel
    )
        : base(
            new HistoryPanelRepository(path),
            FullRunReplayHighlightCoordinator.Create(DesktopFullRunReplayHighlightAdapter.Instance)
        )
    {
        Session = new(new DesktopFullRunReplayHost(catalog, gate, Lifecycle));
        Hud = isMobile
            ? new TouchFullRunReplayHud(
                Session,
                ExitAsync,
                DesktopFullRunReplayHost.TryResolveCardName,
                DesktopFullRunReplayHighlightAdapter.IsVisible,
                Highlight.UpdateHint,
                new DesktopFullRunReplayStudyInput(),
                touchClockPanel
            )
            : new DesktopFullRunReplayHud(Session, ExitAsync, Highlight.UpdateHint);
    }

    protected override bool InLobby =>
        SceneLoader.ActiveScene == SceneID.HeroSelectScene
        && SceneLoader.IsSceneLoaded(SceneID.HeroSelectScene);

    protected override bool GameSceneLoaded => SceneLoader.IsSceneLoaded(SceneID.GameScene);
    protected override bool SavedReplayAllowsStart =>
        CombatReplayRuntime.Instance?.SavedReplays is { HasSavedReplaySession: false };

    internal Task<bool> StartAsync(string runId) => StartReplayAsync(runId);

    internal void Tick()
    {
        TickReplay();
    }

    protected override void TickHud() => Hud.Tick();

    protected override void DisposeHud() => Hud.Dispose();

    protected override void ReportHudError(Exception error) =>
        BppLog.ErrorEvent(
            new BppLogEvent(BppLogFeatureScope.CombatReplay, "combat_replay.full_run.hud_failed"),
            error
        );

    protected override void ReportExitError(Exception error) =>
        BppLog.ErrorEvent(
            new BppLogEvent(BppLogFeatureScope.CombatReplay, "combat_replay.full_run.exit_failed"),
            error
        );
}
