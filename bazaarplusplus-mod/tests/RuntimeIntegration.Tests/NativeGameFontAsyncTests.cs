#nullable enable
using BazaarPlusPlus.GameInterop.Fonts;
using Xunit;

namespace RuntimeIntegration.Tests;

public sealed class NativeGameFontAsyncTests
{
    private sealed class FakeHandle(object key, bool completeOnSubscribe = false)
    {
        public object Key { get; } = key;
        public bool IsDone { get; private set; }
        public bool Succeeded { get; private set; }
        public string? Result { get; private set; }
        public int ReleaseCount { get; set; }
        public int WaitCount { get; private set; }
        public string? SyncResultOnWait { get; set; }
        public bool SyncSucceedOnWait { get; set; } = true;
        private readonly List<Action<FakeHandle>> _callbacks = new();

        public void Subscribe(Action<FakeHandle> cb)
        {
            _callbacks.Add(cb);
            if (completeOnSubscribe)
                Complete(true, SyncResultOnWait ?? $"sync-{Key}");
        }

        public string? WaitForCompletion()
        {
            WaitCount++;
            if (!IsDone)
                Complete(SyncSucceedOnWait, SyncResultOnWait ?? $"waited-{Key}");
            return Result;
        }

        public void Complete(bool succeeded, string? font)
        {
            IsDone = true;
            Succeeded = succeeded;
            Result = font;
            foreach (var cb in _callbacks.ToArray())
                cb(this);
        }
    }

    [Fact]
    public void Deduplicates_in_flight_keys_assembles_ordered_chain_and_releases_once_on_reset()
    {
        var started = new List<FakeHandle>();
        var prepared = new List<string>();
        var finishedNotifications = 0;

        var loader = new NativeGameFontAsyncLoader<string, FakeHandle>(
            startLoad: key =>
            {
                var h = new FakeHandle(key);
                started.Add(h);
                return h;
            },
            subscribeCompleted: static (h, cb) => h.Subscribe(cb),
            isDone: static h => h.IsDone,
            waitForCompletion: static h => h.WaitForCompletion(),
            readResult: static h => (h.Succeeded, h.Result),
            releaseHandle: static h => h.ReleaseCount++,
            prepareFont: font => prepared.Add(font),
            onAnyFinished: () => finishedNotifications++
        );

        var keys = new object[] { "k1", "k2" };

        var r1 = loader.Resolve(keys, blockIfPending: false);
        Assert.Equal(NativeGameFontAsyncState.Pending, r1.State);
        Assert.True(loader.HasPending);
        Assert.Equal(2, started.Count);
        Assert.All(started, h => Assert.Equal(0, h.ReleaseCount));

        // Second resolve while in-flight reuses the exact same handles (deduplicated).
        var r2 = loader.Resolve(keys, blockIfPending: false);
        Assert.Equal(NativeGameFontAsyncState.Pending, r2.State);
        Assert.Equal(2, started.Count);

        // Complete out of order (k2 then k1); chain must preserve original order [font1, font2].
        started[1].Complete(true, "font2");
        Assert.Equal(NativeGameFontAsyncState.Pending, loader.Resolve(keys, false).State);
        started[0].Complete(true, "font1");

        var r3 = loader.Resolve(keys, blockIfPending: false);
        Assert.Equal(NativeGameFontAsyncState.Ready, r3.State);
        Assert.False(loader.HasPending);
        Assert.Equal(new[] { "font1", "font2" }, r3.Fonts);
        Assert.Equal(new[] { "font2", "font1" }, prepared);
        Assert.Equal(2, finishedNotifications);

        loader.Reset();
        Assert.All(started, h => Assert.Equal(1, h.ReleaseCount));
    }

    [Fact]
    public void Failed_load_releases_handle_once_enforces_cooldown_and_notifies_waiters()
    {
        var now = 10f;
        var handles = new List<FakeHandle>();
        var finishedNotifications = 0;

        var loader = new NativeGameFontAsyncLoader<string, FakeHandle>(
            startLoad: key =>
            {
                var h = new FakeHandle(key);
                handles.Add(h);
                return h;
            },
            subscribeCompleted: static (h, cb) => h.Subscribe(cb),
            isDone: static h => h.IsDone,
            waitForCompletion: static h => h.WaitForCompletion(),
            readResult: static h => (h.Succeeded, h.Result),
            releaseHandle: static h => h.ReleaseCount++,
            getNow: () => now,
            retryCooldownSeconds: 30f,
            onAnyFinished: () => finishedNotifications++
        );

        var sans = new object[] { "sans" };
        var serif = new object[] { "serif" };
        Assert.Equal(NativeGameFontAsyncState.Pending, loader.Resolve(sans, false).State);
        Assert.Equal(NativeGameFontAsyncState.Pending, loader.Resolve(serif, false).State);

        // Sans succeeds first while Serif is still pending; then Serif (last pending key) FAILS.
        handles[0].Complete(true, "sans-font");
        Assert.Equal(1, finishedNotifications);
        handles[1].Complete(false, null);

        // Failure MUST still notify so queued redraws can fall back to ready Sans font.
        Assert.Equal(2, finishedNotifications);
        Assert.Equal(1, handles[1].ReleaseCount);
        Assert.False(loader.HasPending);

        // Within 30s cooldown, resolving Serif must NOT start a new load (no retry storm).
        now = 25f;
        Assert.Equal(NativeGameFontAsyncState.Failed, loader.Resolve(serif, false).State);
        Assert.Equal(2, handles.Count);

        // After 30s cooldown, retry starts a fresh handle and succeeds.
        now = 41f;
        Assert.Equal(NativeGameFontAsyncState.Pending, loader.Resolve(serif, false).State);
        Assert.Equal(3, handles.Count);
        handles[2].Complete(true, "serif-font");
        var ready = loader.Resolve(serif, false);
        Assert.Equal(NativeGameFontAsyncState.Ready, ready.State);
        Assert.Equal(new[] { "serif-font" }, ready.Fonts);
    }

    [Fact]
    public void Blocking_resolve_completes_already_in_flight_handle_without_duplicate_load()
    {
        var handles = new List<FakeHandle>();
        var loader = new NativeGameFontAsyncLoader<string, FakeHandle>(
            startLoad: key =>
            {
                var h = new FakeHandle(key) { SyncResultOnWait = "ready-font" };
                handles.Add(h);
                return h;
            },
            subscribeCompleted: static (h, cb) => h.Subscribe(cb),
            isDone: static h => h.IsDone,
            waitForCompletion: static h => h.WaitForCompletion(),
            readResult: static h => (h.Succeeded, h.Result),
            releaseHandle: static h => h.ReleaseCount++
        );

        var keys = new object[] { "k1" };
        Assert.Equal(
            NativeGameFontAsyncState.Pending,
            loader.Resolve(keys, blockIfPending: false).State
        );
        Assert.Single(handles);

        // Demand path (e.g. first tap before boot warmup finished) waits on the SAME handle.
        var ready = loader.Resolve(keys, blockIfPending: true);
        Assert.Equal(NativeGameFontAsyncState.Ready, ready.State);
        Assert.Equal(new[] { "ready-font" }, ready.Fonts);
        Assert.Single(handles);
        Assert.Equal(1, handles[0].WaitCount);
        Assert.Equal(0, handles[0].ReleaseCount);

        loader.Reset();
        Assert.Equal(1, handles[0].ReleaseCount);
    }

    [Fact]
    public void Synchronous_subscribe_completion_returns_ready_immediately()
    {
        var loader = new NativeGameFontAsyncLoader<string, FakeHandle>(
            startLoad: key => new FakeHandle(key, completeOnSubscribe: true),
            subscribeCompleted: static (h, cb) => h.Subscribe(cb),
            isDone: static h => h.IsDone,
            waitForCompletion: static h => h.WaitForCompletion(),
            readResult: static h => (h.Succeeded, h.Result),
            releaseHandle: static h => h.ReleaseCount++
        );

        var res = loader.Resolve(new object[] { "k1" }, blockIfPending: false);
        Assert.Equal(NativeGameFontAsyncState.Ready, res.State);
        Assert.Equal(new[] { "sync-k1" }, res.Fonts);
        Assert.False(loader.HasPending);
    }

    [Fact]
    public void Late_callback_after_reset_does_not_mutate_new_generation_or_double_release()
    {
        var handles = new List<FakeHandle>();
        var finishedNotifications = 0;
        var loader = new NativeGameFontAsyncLoader<string, FakeHandle>(
            startLoad: key =>
            {
                var h = new FakeHandle(key);
                handles.Add(h);
                return h;
            },
            subscribeCompleted: static (h, cb) => h.Subscribe(cb),
            isDone: static h => h.IsDone,
            waitForCompletion: static h => h.WaitForCompletion(),
            readResult: static h => (h.Succeeded, h.Result),
            releaseHandle: static h => h.ReleaseCount++,
            onAnyFinished: () => finishedNotifications++
        );

        var keys = new object[] { "k1" };
        Assert.Equal(NativeGameFontAsyncState.Pending, loader.Resolve(keys, false).State);
        var staleHandle = handles[0];

        loader.Reset();
        Assert.Equal(1, staleHandle.ReleaseCount);
        Assert.False(loader.HasPending);

        staleHandle.Complete(true, "stale-font");
        Assert.Equal(1, staleHandle.ReleaseCount);
        Assert.Equal(0, finishedNotifications);
        Assert.False(loader.TryGetLoaded("k1", out _));

        Assert.Equal(NativeGameFontAsyncState.Pending, loader.Resolve(keys, false).State);
        handles[1].Complete(true, "fresh-font");
        var ready = loader.Resolve(keys, false);
        Assert.Equal(NativeGameFontAsyncState.Ready, ready.State);
        Assert.Equal(new[] { "fresh-font" }, ready.Fonts);
        Assert.Equal(1, finishedNotifications);
    }

    [Fact]
    public void Dead_cached_font_is_evicted_via_is_font_alive_predicate()
    {
        var alive = true;
        var handles = new List<FakeHandle>();
        var loader = new NativeGameFontAsyncLoader<string, FakeHandle>(
            startLoad: key =>
            {
                var h = new FakeHandle(key) { SyncResultOnWait = $"font-{handles.Count}" };
                handles.Add(h);
                return h;
            },
            subscribeCompleted: static (h, cb) => h.Subscribe(cb),
            isDone: static h => h.IsDone,
            waitForCompletion: static h => h.WaitForCompletion(),
            readResult: static h => (h.Succeeded, h.Result),
            releaseHandle: static h => h.ReleaseCount++,
            isFontAlive: _ => alive
        );

        var r1 = loader.Resolve(new object[] { "k1" }, blockIfPending: true);
        Assert.Equal(NativeGameFontAsyncState.Ready, r1.State);
        Assert.True(loader.TryGetLoaded("k1", out _));

        alive = false;
        Assert.False(loader.TryGetLoaded("k1", out _));
        alive = true;
        Assert.Equal("font-1", Assert.Single(loader.Resolve(["k1"], true).Fonts));
        Assert.Equal(2, handles.Count);
        loader.Reset();
        Assert.All(handles, h => Assert.Equal(1, h.ReleaseCount));
    }

    [Theory]
    [InlineData("start")]
    [InlineData("subscribe")]
    [InlineData("wait")]
    [InlineData("prepare")]
    public void LoadExceptionsReleaseHandlesAndAllowRetry(string stage)
    {
        bool fail = true;
        var handles = new List<FakeHandle>();
        void Probe(string step)
        {
            if (fail && step == stage)
                throw new IOException(stage);
        }
        var loader = new NativeGameFontAsyncLoader<string, FakeHandle>(
            key =>
            {
                Probe("start");
                var h = new FakeHandle(key);
                handles.Add(h);
                return h;
            },
            (h, cb) =>
            {
                Probe("subscribe");
                h.Subscribe(cb);
            },
            h => h.IsDone,
            h =>
            {
                Probe("wait");
                return h.WaitForCompletion();
            },
            h => (h.Succeeded, h.Result),
            h => h.ReleaseCount++,
            retryCooldownSeconds: 0,
            prepareFont: _ => Probe("prepare")
        );
        var result = loader.Resolve(["key"], stage != "subscribe");
        Assert.Equal(NativeGameFontAsyncState.Failed, result.State);
        Assert.Equal(stage, result.FirstException?.Message);
        Assert.False(loader.HasPending);
        Assert.All(handles, h => Assert.Equal(1, h.ReleaseCount));
        fail = false;
        Assert.Equal(NativeGameFontAsyncState.Ready, loader.Resolve(["key"], true).State);
        loader.Reset();
        Assert.All(handles, h => Assert.Equal(1, h.ReleaseCount));
    }

    [Fact]
    public void Polling_or_blocking_completion_of_subscribed_handle_still_notifies_waiters()
    {
        var handles = new List<FakeHandle>();
        var finishedNotifications = 0;
        var loader = new NativeGameFontAsyncLoader<string, FakeHandle>(
            startLoad: key =>
            {
                var h = new FakeHandle(key) { SyncResultOnWait = $"font-{key}" };
                handles.Add(h);
                return h;
            },
            subscribeCompleted: static (h, cb) => h.Subscribe(cb),
            isDone: static h => h.IsDone,
            waitForCompletion: static h => h.WaitForCompletion(),
            readResult: static h => (h.Succeeded, h.Result),
            releaseHandle: static h => h.ReleaseCount++,
            onAnyFinished: () => finishedNotifications++
        );

        var keys = new object[] { "k1" };
        Assert.Equal(
            NativeGameFontAsyncState.Pending,
            loader.Resolve(keys, blockIfPending: false).State
        );
        Assert.Equal(0, finishedNotifications);

        // Blocking demand completes the already-subscribed handle; earlier waiters MUST still be notified once.
        var ready = loader.Resolve(keys, blockIfPending: true);
        Assert.Equal(NativeGameFontAsyncState.Ready, ready.State);
        Assert.Equal(1, finishedNotifications);

        // A late callback from the same handle must not double-notify.
        handles[0].Complete(true, "font-k1");
        Assert.Equal(1, finishedNotifications);
    }
}
