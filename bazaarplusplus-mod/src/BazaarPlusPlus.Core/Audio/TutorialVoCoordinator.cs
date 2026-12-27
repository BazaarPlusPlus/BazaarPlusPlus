using System.Diagnostics;

namespace BazaarPlusPlus.Core.Audio;

/// <summary>
/// Coalesces overlapping <c>SoundManager.LoadTutorialVO</c> calls for the same bank pair
/// and ensures a stale continuation only unloads when no active claim exists for that pair.
/// </summary>
public sealed class TutorialVoCoordinator(Action<Exception> logException)
{
    private readonly object _sync = new();
    private readonly Dictionary<BankPair, Task<bool>> _inFlightLoads = new();
    private BankPair? _claimedPair;

    public Task<bool> RequestLoadAsync(
        BankPair pair,
        Func<BankPair, bool> isAlreadyLoaded,
        Func<BankPair, Task<bool>> loadBankAsync,
        Action<BankPair> reconcileUnload,
        Action<BankPair, long>? onLoaded = null
    )
    {
        if (!pair.IsValid)
            return Task.FromResult(false);

        Task<bool>? existingTask;
        bool alreadyLoaded = false;
        lock (_sync)
        {
            _claimedPair = pair;
            if (_inFlightLoads.TryGetValue(pair, out existingTask))
                return existingTask;

            if (isAlreadyLoaded(pair))
                alreadyLoaded = true;
        }

        if (alreadyLoaded)
            return Task.FromResult(true);

        var tcs = new TaskCompletionSource<bool>(
            TaskCreationOptions.RunContinuationsAsynchronously
        );
        lock (_sync)
        {
            if (_inFlightLoads.TryGetValue(pair, out existingTask))
                return existingTask;
            _inFlightLoads[pair] = tcs.Task;
        }

        _ = RunLoadCoreAsync(pair, loadBankAsync, reconcileUnload, onLoaded, tcs);
        return tcs.Task;
    }

    public void Unload(BankPair pair, Action<BankPair> reconcileUnload)
    {
        if (!pair.IsValid)
            return;

        bool inFlight;
        lock (_sync)
        {
            if (_claimedPair.HasValue && _claimedPair.Value == pair)
                _claimedPair = null;
            inFlight = _inFlightLoads.ContainsKey(pair);
        }

        // If a load for this pair is currently in flight, let its completion reconcile once
        // LoadBankAsync settles instead of racing mid-pair registration.
        if (!inFlight)
            reconcileUnload(pair);
    }

    private async Task RunLoadCoreAsync(
        BankPair pair,
        Func<BankPair, Task<bool>> loadBankAsync,
        Action<BankPair> reconcileUnload,
        Action<BankPair, long>? onLoaded,
        TaskCompletionSource<bool> completion
    )
    {
        var sw = Stopwatch.StartNew();
        var loaded = false;
        try
        {
            loaded = await loadBankAsync(pair);
            sw.Stop();
        }
        catch (Exception ex)
        {
            sw.Stop();
            logException(ex);
        }
        finally
        {
            bool stillClaimed;
            lock (_sync)
            {
                if (
                    _inFlightLoads.TryGetValue(pair, out var activeTask)
                    && ReferenceEquals(activeTask, completion.Task)
                )
                    _inFlightLoads.Remove(pair);

                stillClaimed = _claimedPair.HasValue && _claimedPair.Value == pair;
            }

            if (!stillClaimed)
            {
                // Reconcile even on partial/failed loads in case one half registered before
                // cancellation or failure.
                reconcileUnload(pair);
            }
            else if (loaded)
            {
                onLoaded?.Invoke(pair, sw.ElapsedMilliseconds);
            }

            completion.TrySetResult(loaded && stillClaimed);
        }
    }
}
