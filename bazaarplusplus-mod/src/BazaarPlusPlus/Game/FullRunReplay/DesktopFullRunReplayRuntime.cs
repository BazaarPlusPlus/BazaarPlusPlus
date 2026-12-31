#nullable enable
using BazaarPlusPlus.Game.CombatReplay;
using BazaarPlusPlus.Game.HistoryPanel.Storage;
using BazaarPlusPlus.Infrastructure;
using BazaarPlusPlus.Infrastructure.Logging;
using TheBazaar;

namespace BazaarPlusPlus.Game.FullRunReplay;

internal sealed class DesktopFullRunReplayRuntime : FullRunReplayRuntimeController
{
    private readonly DesktopFullRunReplayHud _hud;
    protected override FullRunReplaySession Session { get; }

    internal DesktopFullRunReplayRuntime(
        string path,
        SavedReplayCatalog catalog,
        ReplayPayloadOperationGate gate
    )
        : base(
            new HistoryPanelRepository(path),
            FullRunReplayHighlightCoordinator.Create(DesktopFullRunReplayHighlightAdapter.Instance)
        )
    {
        Session = new(new DesktopFullRunReplayHost(catalog, gate, Lifecycle));
        _hud = new(Session, ExitAsync, Highlight.UpdateHint);
    }

    protected override bool InLobby =>
        SceneLoader.ActiveScene == SceneID.HeroSelectScene
        && SceneLoader.IsSceneLoaded(SceneID.HeroSelectScene);

    protected override bool GameSceneLoaded => SceneLoader.IsSceneLoaded(SceneID.GameScene);
    protected override bool SavedReplayAllowsStart =>
        CombatReplayRuntime.Instance?.SavedReplays is { HasSavedReplaySession: false };

    internal bool DrawerExpanded => _hud.DrawerExpanded;

    internal Task<bool> StartAsync(string runId) => StartReplayAsync(runId);

    internal void Tick()
    {
        TickReplay();
    }

    protected override void TickHud() => _hud.Tick();

    protected override void DisposeHud() => _hud.Dispose();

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
