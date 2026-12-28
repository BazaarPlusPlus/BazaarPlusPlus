#nullable enable
using BazaarPlusPlus.Game.PvpBattles;

namespace BazaarPlusPlus.Game.CombatReplay;

// The worker releases its lease reference even if the Host stops pumping. Transfer the owner's reference to playback so the gate stays held.
internal sealed class PendingSavedReplayRead
{
    private IDisposable? _owner;
    private readonly IDisposable _worker;

    public PendingSavedReplayRead(IDisposable lease)
    {
        var shared = new SharedLease(lease);
        _owner = new Reference(shared);
        _worker = new Reference(shared);
    }

    public bool Interrupted { get; set; }

    public IDisposable TakeOwnerLease() =>
        Interlocked.Exchange(ref _owner, null)
        ?? throw new InvalidOperationException("The read no longer owns its playback lease.");

    public void ReleaseOwner() => Interlocked.Exchange(ref _owner, null)?.Dispose();

    public Task<ReadResult<object?>> LoadAsync(SavedReplayCatalog catalog, string battleId) =>
        LoadAsync<object?>(catalog, battleId, decode: null);

    public Task<ReadResult<TDecoded>> LoadAsync<TDecoded>(
        SavedReplayCatalog catalog,
        string battleId,
        Func<PvpReplayPayload, TDecoded>? decode
    )
    {
        try
        {
            // Do not pass a cancellation token: the worker must run its lease-release finally.
            return Task.Run(() =>
            {
                try
                {
                    var manifest = catalog.LoadBattle(battleId);
                    var payload = manifest == null ? null : catalog.LoadPayload(manifest);
                    var decoded = payload != null && decode != null ? decode(payload) : default;
                    return new ReadResult<TDecoded>(manifest, payload, decoded, null);
                }
                catch (Exception exception)
                {
                    // A stopped host can discard the continuation. Keep faults observed.
                    return new ReadResult<TDecoded>(null, null, default, exception);
                }
                finally
                {
                    _worker.Dispose();
                }
            });
        }
        catch
        {
            _worker.Dispose();
            throw;
        }
    }

    private sealed class SharedLease(IDisposable lease)
    {
        private int _references = 2;

        public void Release()
        {
            if (Interlocked.Decrement(ref _references) == 0)
                lease.Dispose();
        }
    }

    private sealed class Reference(SharedLease shared) : IDisposable
    {
        private SharedLease? _shared = shared;

        public void Dispose() => Interlocked.Exchange(ref _shared, null)?.Release();
    }

    internal sealed record ReadResult<TDecoded>(
        PvpBattleManifest? Manifest,
        PvpReplayPayload? Payload,
        TDecoded? Decoded,
        Exception? Exception
    );
}
