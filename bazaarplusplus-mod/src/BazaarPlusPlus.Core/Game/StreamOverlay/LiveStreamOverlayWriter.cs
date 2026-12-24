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
    private string? _publishedSignature;
    private bool? _inRun;
    private (LiveStreamOverlaySnapshot Snapshot, string Signature, DateTimeOffset Due)? _pending;

    public void Observe(LiveStreamOverlaySnapshot snapshot, bool immediate = false)
    {
        if (!snapshot.InRun)
        {
            MarkInactive();
            return;
        }

        // The timestamp is assigned only at publication, so equal content has equal JSON.
        var signature = JsonConvert.SerializeObject(snapshot);
        if (signature == _publishedSignature)
        {
            _pending = null;
            return;
        }
        if (!immediate && signature == _pending?.Signature)
            return;

        var now = clock();
        if (immediate || _inRun != true || _debounce <= TimeSpan.Zero)
            Publish(snapshot, signature, now);
        else
            _pending = (snapshot, signature, now + _debounce);
    }

    public void FlushIfDue()
    {
        if (_pending is not { } pending)
            return;
        var now = clock();
        if (now >= pending.Due)
            Publish(pending.Snapshot, pending.Signature, now);
    }

    public void MarkInactive()
    {
        _pending = null;
        if (_inRun != false)
        {
            var inactive = LiveStreamOverlaySnapshot.Inactive;
            Publish(inactive, JsonConvert.SerializeObject(inactive), clock());
        }
    }

    public void Dispose() => MarkInactive();

    private void Publish(LiveStreamOverlaySnapshot snapshot, string signature, DateTimeOffset now)
    {
        _pending = null;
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
            _publishedSignature = signature;
            _inRun = snapshot.InRun;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            onError?.Invoke(ex);
        }
    }
}
