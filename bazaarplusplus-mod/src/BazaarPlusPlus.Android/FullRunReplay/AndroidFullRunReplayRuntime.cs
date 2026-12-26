using BazaarPlusPlus.Android.CombatReplay;
using BazaarPlusPlus.Android.GameInterop;
using BazaarPlusPlus.Android.Host;
using BazaarPlusPlus.Android.Patches;
using BazaarPlusPlus.Game.FullRunReplay;
using BazaarPlusPlus.Game.HistoryPanel.Storage;
using BazaarPlusPlus.Mobile.FullRunReplay;

namespace BazaarPlusPlus.Android.FullRunReplay;

internal sealed class AndroidFullRunReplayRuntime : IDisposable
{
    private readonly HistoryPanelRepository _repository;
    private readonly FullRunReplaySession _session;
    private readonly TouchFullRunReplayHud _hud;
    private bool _loading;
    private bool _disposed;

    public AndroidFullRunReplayRuntime(AndroidComposition composition)
    {
        _repository = new HistoryPanelRepository(composition.DatabasePath);
        _session = new(new AndroidFullRunReplayHost(composition, OnExited));
        _hud = new(
            _session,
            AndroidFullRunReplayHost.TryResolveCardName,
            AndroidFullRunReplayHost.TryGetCardWorldPosition
        );
    }

    public bool Active => _loading || FullRunReplayGuard.IsActive;

    public async Task<bool> StartAsync(string runId)
    {
        using var scope = AndroidMainThread.Host.Enter();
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
            _hud.Tick();
        }
        catch (Exception ex)
        {
            AndroidPatchHost.ReportProbeError("full_run_hud", ex);
            TryExit();
        }
    }

    private void OnExited() => _hud.Dispose();

    public bool TryExit()
    {
        if (!Active)
            return false;
        _loading = false;
        _ = ExitAsync();
        return true;
    }

    private async Task ExitAsync()
    {
        using var scope = AndroidMainThread.Host.Enter();
        try
        {
            await _session.ExitAsync();
        }
        catch (Exception ex)
        {
            AndroidPatchHost.ReportProbeError("full_run_exit", ex);
        }
    }

    public void Dispose()
    {
        _disposed = true;
        TryExit();
        _hud.Dispose();
    }
}
