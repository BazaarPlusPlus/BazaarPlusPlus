#nullable enable
using BazaarPlusPlus.Infrastructure;
using Newtonsoft.Json;

namespace BazaarPlusPlus.Game.StreamOverlay;

// Driven by the desktop main thread. Only successful replacements advance the published state.
public sealed class LiveStreamOverlayWriter(
    string filePath,
    Func<DateTimeOffset> clock,
    TimeSpan? debounce = null,
    Action<Exception>? onError = null
) : IDisposable
{
    private readonly TimeSpan _debounce = debounce ?? TimeSpan.FromMilliseconds(200);
    private LiveStreamOverlaySnapshot? _scheduled;
    private Task<bool> _write = Task.FromResult(true);
    private (LiveStreamOverlaySnapshot Snapshot, DateTimeOffset Due)? _pending;

    public Task<bool> PendingWrite => _write;

    public void Observe(LiveStreamOverlaySnapshot snapshot, bool immediate = false)
    {
        if (!snapshot.InRun)
            snapshot = LiveStreamOverlaySnapshot.Inactive;
        if (
            snapshot.SameContent(_scheduled)
            && (!immediate || _write.IsCompleted)
            && (!_write.IsCompleted || _write.Result)
        )
        {
            _pending = null;
            return;
        }
        if (!immediate && snapshot.SameContent(_pending?.Snapshot))
            return;

        var now = clock();
        if (
            immediate
            || !snapshot.InRun
            || _scheduled?.InRun != true
            || _debounce <= TimeSpan.Zero
            || (_write.IsCompleted && !_write.Result)
        )
            Schedule(snapshot, now, immediate);
        else
            _pending = (snapshot, now + _debounce);
    }

    public void FlushIfDue()
    {
        if (_pending is not { } pending)
            return;
        var now = clock();
        if (now >= pending.Due)
            Schedule(pending.Snapshot, now, false);
    }

    public void MarkInactive() => Observe(LiveStreamOverlaySnapshot.Inactive);

    public void Dispose() => Observe(LiveStreamOverlaySnapshot.Inactive, immediate: true);

    private void Schedule(LiveStreamOverlaySnapshot snapshot, DateTimeOffset now, bool immediate)
    {
        _pending = null;
        _scheduled = snapshot;
        // Capture dispatch must not return until the mask is on disk. Sharing the same
        // FIFO means an older stash edit can never overwrite that mask afterwards.
        _write = _write.ContinueWith(
            _ => Publish(snapshot, now),
            CancellationToken.None,
            immediate ? TaskContinuationOptions.ExecuteSynchronously : TaskContinuationOptions.None,
            TaskScheduler.Default
        );
        if (immediate)
            _write.GetAwaiter().GetResult();
    }

    private bool Publish(LiveStreamOverlaySnapshot snapshot, DateTimeOffset now)
    {
        try
        {
            var json = JsonConvert.SerializeObject(
                snapshot with
                {
                    UpdatedAtMs = now.ToUnixTimeMilliseconds(),
                }
            );
            AtomicFileWriter.Write(
                filePath,
                filePath + ".tmp",
                temp => File.WriteAllText(temp, json)
            );
            return true;
        }
        catch (Exception ex)
            when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            onError?.Invoke(ex);
            return false;
        }
    }
}
