using System.Diagnostics;
using System.Runtime.CompilerServices;

namespace BazaarPlusPlus.Core.Audio;

/// <summary>
/// Tracks per-loader async leases and shared reference counts for
/// <c>SoundBankLoader</c>. A loader destroyed before <c>Start</c> never acquired a lease
/// and never unloads another loader's bank.
/// </summary>
public sealed class SoundBankLoaderTracker(Action<Exception> logException)
{
    private readonly object _refLock = new();
    private readonly Dictionary<BankPair, int> _activeLoaderRefs = new();
    private readonly ConditionalWeakTable<object, LoaderLease> _leases = new();

    private sealed class LoaderLease
    {
        internal readonly object Sync = new();
        internal BankPair Pair;
        internal bool Registered;
        internal bool Loaded;
        internal bool Destroyed;
    }

    public Task StartAsync(
        object loaderKey,
        BankPair pair,
        Func<BankPair, Task<bool>> loadBankAsync,
        Action<BankPair> unloadBank,
        Action<BankPair, long>? onLoaded = null
    )
    {
        if (loaderKey == null || !pair.IsValid)
            return Task.CompletedTask;

        var lease = _leases.GetOrCreateValue(loaderKey);
        lock (lease.Sync)
        {
            if (lease.Destroyed)
                return Task.CompletedTask;
            lease.Pair = pair;
            if (!lease.Registered)
            {
                lease.Registered = true;
                IncrementRef(pair);
            }
        }

        return LoadCoreAsync(pair, lease, loadBankAsync, unloadBank, onLoaded);
    }

    public void Stop(object? loaderKey, Action<BankPair> unloadBank)
    {
        if (loaderKey == null)
            return;

        // If this loader never called Start (e.g. destroyed between Awake and Start), it owns
        // no lease and must not unload another active loader's bank.
        if (!_leases.TryGetValue(loaderKey, out var lease))
            return;

        bool shouldUnload;
        BankPair pair;
        lock (lease.Sync)
        {
            if (lease.Destroyed)
                return;
            lease.Destroyed = true;
            pair = lease.Pair;
            var remaining = lease.Registered ? DecrementRef(pair) : 0;
            lease.Registered = false;
            shouldUnload = lease.Loaded && remaining == 0;
        }

        if (shouldUnload)
            unloadBank(pair);
    }

    private async Task LoadCoreAsync(
        BankPair pair,
        LoaderLease lease,
        Func<BankPair, Task<bool>> loadBankAsync,
        Action<BankPair> unloadBank,
        Action<BankPair, long>? onLoaded
    )
    {
        var sw = Stopwatch.StartNew();
        try
        {
            var loaded = await loadBankAsync(pair);
            sw.Stop();
            if (!loaded)
                return;

            bool unloadImmediately;
            lock (lease.Sync)
            {
                if (lease.Destroyed)
                {
                    unloadImmediately = GetRefCount(pair) == 0;
                }
                else
                {
                    lease.Loaded = true;
                    unloadImmediately = false;
                }
            }

            if (unloadImmediately)
            {
                unloadBank(pair);
                return;
            }

            onLoaded?.Invoke(pair, sw.ElapsedMilliseconds);
        }
        catch (Exception ex)
        {
            logException(ex);
        }
    }

    private void IncrementRef(BankPair pair)
    {
        lock (_refLock)
        {
            _activeLoaderRefs.TryGetValue(pair, out var count);
            _activeLoaderRefs[pair] = count + 1;
        }
    }

    private int DecrementRef(BankPair pair)
    {
        lock (_refLock)
        {
            if (!_activeLoaderRefs.TryGetValue(pair, out var count) || count <= 1)
            {
                _activeLoaderRefs.Remove(pair);
                return 0;
            }
            _activeLoaderRefs[pair] = count - 1;
            return count - 1;
        }
    }

    private int GetRefCount(BankPair pair)
    {
        lock (_refLock)
            return _activeLoaderRefs.TryGetValue(pair, out var count) ? count : 0;
    }
}
