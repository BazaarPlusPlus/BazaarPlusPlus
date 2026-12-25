using System.Diagnostics;
using BazaarPlusPlus.Core.Config;
using BazaarPlusPlus.Core.Events;
using BazaarPlusPlus.Core.RunContext;
using BazaarPlusPlus.Core.Runtime;
using BazaarPlusPlus.Infrastructure;
using BazaarPlusPlus.Infrastructure.Logging;
using BazaarPlusPlus.Localization;
using Newtonsoft.Json;

namespace BazaarPlusPlus.Game.RunSkillImpact;

public sealed class RunSkillImpactModule(
    IBppEventBus eventBus,
    BppSettings config,
    IRunContext runContext,
    IRunSkillTemplateProvider templates,
    string? stateDirectory = null,
    Func<long>? timestamp = null
) : IBppFeature, IDisposable
{
    private readonly object _gate = new();
    private readonly RunSkillImpactStateStore? _store = string.IsNullOrWhiteSpace(stateDirectory)
        ? null
        : new(stateDirectory!);
    private readonly Queue<(string? Message, Action<RunSkillImpactTracker> Replay)> _early = new();
    private IDisposable? _initialized;
    private IDisposable? _lifecycle;
    private RunSkillImpactTracker? _tracker;
    private string? _runId;
    private volatile bool _dirty;
    private long _due;
    private readonly Func<long> _timestamp = timestamp ?? Stopwatch.GetTimestamp;
    private Task<bool> _tail = Task.FromResult(true);
    private Task<bool>? _lastSave;

    public void Dispose() => Stop();

    // Hosts pump this on the Unity thread. The worker never touches live tracker collections.
    public void Tick()
    {
        if (!_dirty || _timestamp() < Volatile.Read(ref _due))
            return;
        lock (_gate)
            if (_dirty && _timestamp() >= _due)
                QueueSnapshot();
    }

    public void Start()
    {
        lock (_gate)
        {
            if (_initialized != null)
                return;
            _initialized = eventBus.Subscribe<RunInitializedObserved>(e =>
            {
                lock (_gate)
                    Begin(e.RunId);
            });
            _lifecycle = eventBus.Subscribe<RunLifecycleChanged>(Changed);
            if (runContext.IsInGameRun)
                Begin(runContext.CurrentServerRunId);
        }
    }

    public void Stop()
    {
        lock (_gate)
        {
            _initialized?.Dispose();
            _initialized = null;
            _lifecycle?.Dispose();
            _lifecycle = null;
            Flush();
            Reset();
        }
    }

    private void Changed(RunLifecycleChanged e)
    {
        lock (_gate)
        {
            if (e.IsInGameRun)
            {
                Begin(runContext.CurrentServerRunId);
                return;
            }
            if (e.LastRunExitKind == RunExitKind.Interrupted)
                Flush();
            else if ((_runId ?? runContext.CurrentServerRunId) is { } run)
                DeletePersistedRun(run);
            Reset();
        }
    }

    private void Reset()
    {
        _early.Clear();
        _runId = null;
        _tracker = null;
        _lastSave = null;
        _dirty = false;
    }

    private void Begin(string? id)
    {
        if (string.IsNullOrWhiteSpace(id) || id == _runId)
            return;
        QueueSnapshot();
        _lastSave = null;
        _runId = id;
        RunSkillImpactPersistedState? restored = null;
        // A just-interrupted run may still be saving, or completion may be deleting it.
        // On timeout prefer a fresh tracker to reading a stale file mid-replacement.
        if (_store != null && _tail.Wait(500))
        {
            Access(() => _store.TryLoad(id!, out restored), "load");
            if (restored == null)
                Queue(() => _store.PruneExcept(id), "prune");
        }
        _tracker = new(templates, restored);
        _dirty = false;
        while (_early.Count > 0)
        {
            var frame = _early.Dequeue();
            Apply(frame.Message, frame.Replay);
        }
    }

    public void ObserveGameStateSync(RunSkillGameStateSyncInput sync) =>
        Observe(
            string.IsNullOrEmpty(sync.MessageId) ? null : "sync:" + sync.MessageId,
            t => t.ObserveGameStateSync(sync)
        );

    public void ObserveGameSim(RunSkillGameSimInput sim) =>
        Observe(
            string.IsNullOrEmpty(sim.MessageId) ? null : "sim:" + sim.MessageId,
            t => t.ObserveGameSim(sim)
        );

    public void ObserveCombatSim(RunSkillCombatSimInput combat) =>
        Observe(
            string.IsNullOrEmpty(combat.MessageId) ? null : "combat:" + combat.MessageId,
            t => t.ObserveCombatSim(combat)
        );

    private void Observe(string? message, Action<RunSkillImpactTracker> replay)
    {
        lock (_gate)
        {
            if (_tracker == null && runContext.IsInGameRun)
                Begin(runContext.CurrentServerRunId);
            if (_tracker == null)
            {
                if (_early.Count >= 256)
                    _early.Dequeue();
                _early.Enqueue((message, replay));
                return;
            }
            Apply(message, replay);
        }
    }

    private void Apply(string? message, Action<RunSkillImpactTracker> replay)
    {
        var ids = _tracker!.State.MessageIds;
        if (!string.IsNullOrEmpty(message))
        {
            if (ids.Contains(message!))
                return;
            if (ids.Count >= 64)
                ids.RemoveAt(0);
            ids.Add(message!);
        }
        replay(_tracker);
        if (_store != null)
        {
            Volatile.Write(ref _due, _timestamp() + 3 * Stopwatch.Frequency);
            _dirty = true;
        }
    }

    private void Queue(Action action, string operation)
    {
        _tail = _tail.ContinueWith(_ => Access(action, operation), TaskScheduler.Default);
    }

    private void QueueSnapshot()
    {
        if (_store == null || _tracker == null || _runId is not { } id)
            return;
        if (!_dirty && _lastSave is not { IsCompletedSuccessfully: true, Result: false })
            return;
        var state = _tracker.State.Snapshot();
        Queue(() => _store.Save(id, state), "save");
        _lastSave = _tail;
        _dirty = false;
    }

    public void Flush()
    {
        lock (_gate)
        {
            QueueSnapshot();
            _tail.Wait(500);
        }
    }

    public void DeletePersistedRun(string runId)
    {
        lock (_gate)
        {
            if (_store == null)
                return;
            if (runId == _runId)
            {
                _dirty = false;
                _lastSave = null;
            }
            Queue(() => _store.Delete(runId), "delete");
        }
    }

    private static bool Access(Action action, string operation)
    {
        try
        {
            action();
            return true;
        }
        catch (Exception ex)
            when (ex
                    is IOException
                        or UnauthorizedAccessException
                        or JsonException
                        or NotSupportedException
                        or ArgumentException
            )
        {
            var failure =
                operation == "save"
                    ? new BppLogEvent(
                        BppLogFeatureScope.RunSkillImpact,
                        "run_skill_impact.state.save_failed",
                        storm: ["reason_code"]
                    )
                    : new BppLogEvent(
                        BppLogFeatureScope.RunSkillImpact,
                        "run_skill_impact.state.access_failed",
                        storm: ["reason_code"]
                    );
            BppLog.WarnEvent(failure, ex, ("reason_code", operation + "_failed"));
            return false;
        }
    }

    public RunSkillImpactRecord? TryGetRecord(string skillInstanceId)
    {
        lock (_gate)
            return _tracker?.TryGetRecord(skillInstanceId);
    }

    public string? TryFormatSkillTooltip(
        string skillInstanceId,
        string languageCode,
        BppChineseLocaleMode chineseMode,
        Func<Guid, string?>? localizeCardTitle = null
    )
    {
        if (!config.EnableRunSkillImpactConfig.Value || !runContext.IsInGameRun)
            return null;
        return RunSkillImpactFormatter.Format(
            TryGetRecord(skillInstanceId),
            languageCode,
            chineseMode,
            localizeCardTitle
        );
    }
}
