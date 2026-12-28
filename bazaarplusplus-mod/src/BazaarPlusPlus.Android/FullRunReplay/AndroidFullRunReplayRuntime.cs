using BazaarPlusPlus.Android.CombatReplay;
using BazaarPlusPlus.Android.GameInterop;
using BazaarPlusPlus.Android.Host;
using BazaarPlusPlus.Android.Patches;
using BazaarPlusPlus.Core.Ui;
using BazaarPlusPlus.Game.FullRunReplay;
using BazaarPlusPlus.Game.HistoryPanel.Storage;
using BazaarPlusPlus.Mobile.FullRunReplay;
using Il2Cpp;
using Il2CppTheBazaar;
using Il2CppTheBazaar.Game.Cards;

namespace BazaarPlusPlus.Android.FullRunReplay;

internal sealed class AndroidFullRunReplayRuntime : FullRunReplayRuntimeController
{
    private readonly TouchFullRunReplayHud _hud;
    protected override FullRunReplaySession Session { get; }

    public AndroidFullRunReplayRuntime(AndroidComposition composition, Func<TouchRect?> clockPanel)
        : base(
            new HistoryPanelRepository(composition.DatabasePath),
            new FullRunReplayHighlightCoordinator<
                UnityEngine.Component,
                EncounterCardVFXController,
                CardVFXController
            >(AndroidFullRunReplayHighlightAdapter.Instance)
        )
    {
        Session = new(new AndroidFullRunReplayHost(composition, this));
        _hud = new(
            Session,
            ExitAsync,
            AndroidFullRunReplayHost.TryResolveCardName,
            AndroidFullRunReplayHighlightAdapter.TryGetTargetWorldPosition,
            Highlight.UpdateHint,
            clockPanel
        );
    }

    protected override bool ReserveWhileLoading => true;
    protected override bool ClearHighlightOnSceneLoss => true;
    protected override bool InLobby => AndroidLobbyScene.IsActive();
    protected override bool GameSceneLoaded => SceneLoader.IsSceneLoaded(SceneID.GameScene);
    protected override bool SavedReplayAllowsStart => !AndroidReplayGuard.IsActive;

    public Task<bool> StartAsync(string runId)
    {
        using var scope = AndroidMainThread.Host.Enter();
        return StartReplayAsync(runId);
    }

    public void Tick()
    {
        using var scope = AndroidMainThread.Host.Enter();
        TickReplay();
    }

    public bool OnSceneChanged()
    {
        using var scope = AndroidMainThread.Host.Enter();
        return ExitIfSceneLost();
    }

    public bool TryExit()
    {
        if (!Active)
            return false;
        using var scope = AndroidMainThread.Host.Enter();
        _ = ExitAsync();
        return true;
    }

    protected override void TickHud() => _hud.Tick();

    protected override void DisposeHud() => _hud.Dispose();

    protected override void ReportHudError(Exception error) =>
        AndroidPatchHost.ReportProbeError("full_run_hud", error);

    protected override void ReportExitError(Exception error) =>
        AndroidPatchHost.ReportProbeError("full_run_exit", error);

    public override void Dispose()
    {
        using var scope = AndroidMainThread.Host.Enter();
        base.Dispose();
    }
}
