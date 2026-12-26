#nullable enable
using BazaarPlusPlus.Game.CombatReplay;
using BazaarPlusPlus.Game.HistoryPanel.Storage;
using BazaarPlusPlus.Infrastructure;
using BazaarPlusPlus.Infrastructure.Logging;
using TheBazaar;

namespace BazaarPlusPlus.Game.FullRunReplay;

internal sealed class DesktopFullRunReplayRuntime : IDisposable
{
    private readonly HistoryPanelRepository _repository;
    private readonly DesktopFullRunReplayHost _host;
    private readonly FullRunReplaySession _session;
    private readonly DesktopFullRunReplayHud _hud;
    private bool _loading;
    private bool _disposed;
    private bool _exiting;

    internal DesktopFullRunReplayRuntime(
        string path,
        SavedReplayCatalog catalog,
        ReplayPayloadOperationGate gate
    )
    {
        _repository = new HistoryPanelRepository(path);
        _host = new DesktopFullRunReplayHost(catalog, gate, OnExited, () => _exiting);
        _session = new(_host);
        _hud = new(_session, ExitAsync, _host.UpdateNativeHighlight);
    }

    private static bool InLobby =>
        SceneLoader.ActiveScene == SceneID.HeroSelectScene
        && SceneLoader.IsSceneLoaded(SceneID.HeroSelectScene);

    private bool CanStart =>
        !_disposed
        && !_exiting
        && !FullRunReplayGuard.IsActive
        && CombatReplayRuntime.Instance?.SavedReplays is { HasSavedReplaySession: false }
        && InLobby;

    internal async Task<bool> StartAsync(string runId)
    {
        if (_loading || !CanStart)
            return false;
        _loading = true;
        try
        {
            var record = await Task.Run(() => _repository.LoadFullRunReplay(runId));
            return record != null && CanStart && await _session.StartAsync(record);
        }
        finally
        {
            _loading = false;
        }
    }

    internal void Tick()
    {
        if (_disposed || _exiting || !FullRunReplayGuard.IsActive)
            return;
        try
        {
            if (
                _session.Snapshot.Phase
                    is FullRunReplayPhase.Ready
                        or FullRunReplayPhase.Faulted
                        or FullRunReplayPhase.PlayingPvp
                && (InLobby || !SceneLoader.IsSceneLoaded(SceneID.GameScene))
            )
                _ = ExitAsync();
            else
                _hud.Tick();
        }
        catch (Exception ex)
        {
            BppLog.ErrorEvent(
                new BppLogEvent(
                    BppLogFeatureScope.CombatReplay,
                    "combat_replay.full_run.hud_failed"
                ),
                ex
            );
            _ = ExitAsync();
        }
    }

    private void OnExited()
    {
        _host.ClearNativeHighlight();
        _hud.Dispose();
    }

    private async Task ExitAsync()
    {
        if (_exiting)
            return;
        _exiting = true;
        try
        {
            await _session.ExitAsync();
        }
        catch (Exception ex)
        {
            BppLog.ErrorEvent(
                new BppLogEvent(
                    BppLogFeatureScope.CombatReplay,
                    "combat_replay.full_run.exit_failed"
                ),
                ex
            );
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
        if (FullRunReplayGuard.IsActive)
            _ = ExitAsync();
        _hud.Dispose();
    }
}
