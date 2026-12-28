#nullable enable
namespace BazaarPlusPlus.GameInterop.Fonts;

internal enum NativeGameFontAsyncState
{
    Pending,
    Ready,
    Failed,
}

/// <summary>
/// Deduplicates non-blocking fallback font loads by runtime key, enforces a per-key retry cooldown
/// after failures, supports completing an already in-flight handle synchronously when a caller
/// requires an immediate result, tracks generation across <c>Reset()</c> so late completions are
/// released without mutating state, and ensures each handle is released at most once.
/// </summary>
internal sealed class NativeGameFontAsyncLoader<TFont, THandle>
    where TFont : class
{
    internal const float DefaultRetryCooldownSeconds = 30f;

    private readonly Func<object, THandle> _startLoad;
    private readonly Action<THandle, Action<THandle>> _subscribeCompleted;
    private readonly Func<THandle, bool> _isDone;
    private readonly Func<THandle, TFont?> _waitForCompletion;
    private readonly Func<THandle, (bool Succeeded, TFont? Font)> _readResult;
    private readonly Action<THandle> _releaseHandle;
    private readonly Func<TFont, bool> _isFontAlive;
    private readonly Func<float> _getNow;
    private readonly float _retryCooldownSeconds;
    private readonly Action<TFont>? _prepareFont;
    private readonly Action? _onAnyFinished;

    private readonly Dictionary<object, TFont> _loaded = new();
    private readonly Dictionary<object, PendingEntry> _pending = new();
    private readonly Dictionary<object, FailedEntry> _failed = new();
    private readonly List<THandle> _retainedHandles = new();
    private int _generation;

    internal NativeGameFontAsyncLoader(
        Func<object, THandle> startLoad,
        Action<THandle, Action<THandle>> subscribeCompleted,
        Func<THandle, bool> isDone,
        Func<THandle, TFont?> waitForCompletion,
        Func<THandle, (bool Succeeded, TFont? Font)> readResult,
        Action<THandle> releaseHandle,
        Func<TFont, bool>? isFontAlive = null,
        Func<float>? getNow = null,
        float retryCooldownSeconds = DefaultRetryCooldownSeconds,
        Action<TFont>? prepareFont = null,
        Action? onAnyFinished = null
    )
    {
        _startLoad = startLoad ?? throw new ArgumentNullException(nameof(startLoad));
        _subscribeCompleted =
            subscribeCompleted ?? throw new ArgumentNullException(nameof(subscribeCompleted));
        _isDone = isDone ?? throw new ArgumentNullException(nameof(isDone));
        _waitForCompletion =
            waitForCompletion ?? throw new ArgumentNullException(nameof(waitForCompletion));
        _readResult = readResult ?? throw new ArgumentNullException(nameof(readResult));
        _releaseHandle = releaseHandle ?? throw new ArgumentNullException(nameof(releaseHandle));
        _isFontAlive = isFontAlive ?? (static _ => true);
        _getNow = getNow ?? (static () => 0f);
        _retryCooldownSeconds = Math.Max(0f, retryCooldownSeconds);
        _prepareFont = prepareFont;
        _onAnyFinished = onAnyFinished;
    }

    internal bool HasPending => _pending.Count > 0;

    internal bool TryGetLoaded(object key, out TFont font)
    {
        if (_loaded.TryGetValue(key, out var cached) && _isFontAlive(cached))
        {
            font = cached;
            return true;
        }
        _loaded.Remove(key);
        font = null!;
        return false;
    }

    internal (NativeGameFontAsyncState State, TFont[] Fonts, Exception? FirstException) Resolve(
        IReadOnlyList<object> runtimeKeys,
        bool blockIfPending
    )
    {
        if (runtimeKeys.Count == 0)
            return (NativeGameFontAsyncState.Failed, Array.Empty<TFont>(), null);

        var now = _getNow();

        for (var i = 0; i < runtimeKeys.Count; i++)
        {
            var key = runtimeKeys[i];
            if (TryGetLoaded(key, out _))
                continue;

            if (_pending.TryGetValue(key, out var pending))
            {
                if (blockIfPending && !_isDone(pending.Handle))
                {
                    WaitAndComplete(pending, notify: pending.Subscribed);
                }
                else if (_isDone(pending.Handle))
                {
                    CompleteEntry(pending, notify: pending.Subscribed);
                }
                continue;
            }

            if (_failed.TryGetValue(key, out var failed))
            {
                if (now < failed.RetryAt)
                    continue;
                _failed.Remove(key);
            }

            StartKey(key, blockIfPending, now);
        }

        // Summarize from authoritative post-start dictionaries so synchronous Completed callbacks
        // or per-key exceptions cannot leave stale pending flags.
        var anyPending = false;
        var anyFailed = false;
        Exception? firstException = null;
        var ordered = new List<TFont>(runtimeKeys.Count);

        for (var i = 0; i < runtimeKeys.Count; i++)
        {
            var key = runtimeKeys[i];
            if (TryGetLoaded(key, out var loaded))
            {
                ordered.Add(loaded);
            }
            else if (_pending.ContainsKey(key))
            {
                anyPending = true;
            }
            else
            {
                anyFailed = true;
                if (_failed.TryGetValue(key, out var failed) && failed.Exception != null)
                    firstException ??= failed.Exception;
            }
        }

        if (anyPending)
            return (NativeGameFontAsyncState.Pending, Array.Empty<TFont>(), null);
        if (anyFailed || ordered.Count != runtimeKeys.Count)
            return (NativeGameFontAsyncState.Failed, Array.Empty<TFont>(), firstException);
        return (NativeGameFontAsyncState.Ready, ordered.ToArray(), null);
    }

    internal void Reset()
    {
        _generation++;

        foreach (var entry in _pending.Values)
            ReleaseOnce(entry);
        _pending.Clear();

        foreach (var handle in _retainedHandles)
            _releaseHandle(handle);
        _retainedHandles.Clear();

        _loaded.Clear();
        _failed.Clear();
    }

    private void StartKey(object key, bool blockIfPending, float now)
    {
        THandle handle;
        try
        {
            handle = _startLoad(key);
        }
        catch (Exception ex)
        {
            _failed[key] = new FailedEntry(ex, now + _retryCooldownSeconds);
            return;
        }

        var entry = new PendingEntry(key, handle, _generation);
        _pending[key] = entry;

        if (blockIfPending)
        {
            WaitAndComplete(entry, notify: false);
            return;
        }

        if (_isDone(handle))
        {
            CompleteEntry(entry, notify: false);
            return;
        }

        try
        {
            entry.Subscribed = true;
            _subscribeCompleted(handle, _ => CompleteEntry(entry, notify: true));
        }
        catch (Exception ex)
        {
            if (_pending.TryGetValue(key, out var current) && ReferenceEquals(current, entry))
                _pending.Remove(key);
            entry.Completed = true;
            ReleaseOnce(entry);
            _failed[key] = new FailedEntry(ex, now + _retryCooldownSeconds);
        }
    }

    private void WaitAndComplete(PendingEntry entry, bool notify)
    {
        try
        {
            if (!_isDone(entry.Handle))
                _ = _waitForCompletion(entry.Handle);
        }
        catch (Exception ex)
        {
            if (!entry.Completed)
            {
                entry.Completed = true;
                if (
                    entry.Generation == _generation
                    && _pending.TryGetValue(entry.Key, out var current)
                    && ReferenceEquals(current, entry)
                )
                {
                    _pending.Remove(entry.Key);
                    _failed[entry.Key] = new FailedEntry(ex, _getNow() + _retryCooldownSeconds);
                }
                ReleaseOnce(entry);
                if (notify)
                    _onAnyFinished?.Invoke();
            }
            return;
        }

        CompleteEntry(entry, notify);
    }

    private void CompleteEntry(PendingEntry entry, bool notify)
    {
        if (entry.Completed)
            return;
        entry.Completed = true;

        if (entry.Generation != _generation)
        {
            ReleaseOnce(entry);
            return;
        }

        if (_pending.TryGetValue(entry.Key, out var current) && ReferenceEquals(current, entry))
        {
            _pending.Remove(entry.Key);
        }
        else
        {
            // Superseded entry for the same key; release its handle without mutating newer state.
            ReleaseOnce(entry);
            return;
        }

        try
        {
            var (succeeded, font) = _readResult(entry.Handle);
            if (!succeeded || font == null || !_isFontAlive(font))
            {
                ReleaseOnce(entry);
                _failed[entry.Key] = new FailedEntry(null, _getNow() + _retryCooldownSeconds);
            }
            else
            {
                _prepareFont?.Invoke(font);
                _loaded[entry.Key] = font;
                _retainedHandles.Add(entry.Handle);
                entry.Released = true;
            }
        }
        catch (Exception ex)
        {
            ReleaseOnce(entry);
            _failed[entry.Key] = new FailedEntry(ex, _getNow() + _retryCooldownSeconds);
        }

        if (notify)
            _onAnyFinished?.Invoke();
    }

    private void ReleaseOnce(PendingEntry entry)
    {
        if (entry.Released)
            return;
        entry.Released = true;
        _releaseHandle(entry.Handle);
    }

    private readonly record struct FailedEntry(Exception? Exception, float RetryAt);

    private sealed class PendingEntry(object key, THandle handle, int generation)
    {
        internal object Key { get; } = key;
        internal THandle Handle { get; } = handle;
        internal int Generation { get; } = generation;
        internal bool Subscribed { get; set; }
        internal bool Completed { get; set; }
        internal bool Released { get; set; }
    }
}
