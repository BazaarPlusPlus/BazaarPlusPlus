using BazaarPlusPlus.Android.CombatReplay;
using BazaarPlusPlus.Android.GameInterop;
using BazaarPlusPlus.Android.Host;
using BazaarPlusPlus.Android.Patches;
using BazaarPlusPlus.Game.FullRunReplay;
using BazaarPlusPlus.Game.HistoryPanel.Storage;
using BazaarPlusPlus.Mobile.FullRunReplay;
using Il2Cpp;
using Il2CppTheBazaar;

namespace BazaarPlusPlus.Android.FullRunReplay;

internal sealed class AndroidFullRunReplayRuntime : IDisposable
{
    private readonly HistoryPanelRepository _repository;
    private readonly AndroidFullRunReplayHost _host;
    private readonly FullRunReplaySession _session;
    private readonly TouchFullRunReplayHud _hud;
    private bool _loading;
    private bool _disposed;
    private bool _exiting;

    public AndroidFullRunReplayRuntime(AndroidComposition composition)
    {
        _repository = new HistoryPanelRepository(composition.DatabasePath);
        _host = new AndroidFullRunReplayHost(composition, OnExited, () => _exiting);
        _session = new(_host);
        _hud = new(
            _session,
            ExitAsync,
            AndroidFullRunReplayHost.TryResolveCardName,
            AndroidFullRunReplayHost.TryGetCardWorldPosition,
            _host.UpdateNativeHighlight
        );
    }

    public bool Active => _loading || FullRunReplayGuard.IsActive;

    public Task<bool> StartAsync(string runId)
    {
        using var scope = AndroidMainThread.Host.Enter();
        return StartOnMainThreadAsync(runId);
    }

    private async Task<bool> StartOnMainThreadAsync(string runId)
    {
        if (_disposed || Active || AndroidReplayGuard.IsActive || !AndroidLobbyScene.IsActive())
            return false;
        _loading = true;
        try
        {
            var record = await Task.Run(() => _repository.LoadFullRunReplay(runId));
            return _loading && !_disposed && record != null && await _session.StartAsync(record);
        }
        finally
        {
            _loading = false;
        }
    }

    public void Tick()
    {
        using var scope = AndroidMainThread.Host.Enter();
        if (!FullRunReplayGuard.IsActive)
            return;
        try
        {
            if (!OnSceneChanged())
                _hud.Tick();
        }
        catch (Exception ex)
        {
            AndroidPatchHost.ReportProbeError("full_run_hud", ex);
            TryExit();
        }
    }

    public bool OnSceneChanged()
    {
        if (
            FullRunReplayGuard.IsActive
            && ShouldExitOnSceneLoss(_session.Snapshot.Phase)
            && (AndroidLobbyScene.IsActive() || !SceneLoader.IsSceneLoaded(SceneID.GameScene))
        )
        {
            _host.ClearNativeHighlight();
            return TryExit();
        }
        return false;
    }

    internal static bool ShouldExitOnSceneLoss(FullRunReplayPhase phase) =>
        phase
            is FullRunReplayPhase.Ready
                or FullRunReplayPhase.Faulted
                or FullRunReplayPhase.PlayingPvp;

    private void OnExited()
    {
        _host.ClearNativeHighlight();
        _hud.Dispose();
    }

    public bool TryExit()
    {
        if (!Active)
            return false;
        using var scope = AndroidMainThread.Host.Enter();
        _ = ExitAsync();
        return true;
    }

    private async Task ExitAsync()
    {
        if (_exiting)
            return;
        _loading = false;
        _exiting = true;
        try
        {
            await _session.ExitAsync();
        }
        catch (Exception ex)
        {
            AndroidPatchHost.ReportProbeError("full_run_exit", ex);
        }
        finally
        {
            _exiting = false;
        }
    }

    public void Dispose()
    {
        _disposed = true;
        _host.ClearNativeHighlight();
        TryExit();
        _hud.Dispose();
    }
}
