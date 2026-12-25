using System.Net;
using System.Net.Http.Headers;
using BazaarPlusPlus.Infrastructure.RemoteEmbeddedCatalog;
using Xunit;

namespace RemoteEmbeddedCatalog.Tests;

public sealed class RemoteEmbeddedCatalogTests
{
    [Fact]
    public async Task WarmAsync_PublishesFreshCacheWithoutReadingFallbacksOrSchedulingRemote()
    {
        var now = new DateTime(2026, 7, 18, 12, 0, 0, DateTimeKind.Utc);
        var parser = new TextParser();
        var embedded = new EmbeddedSource("embedded");
        var cache = new CacheSource(new CatalogCacheDocument("cache", now.AddHours(-1)));
        var remote = new RemoteSource("remote");
        var scheduler = new RecordingScheduler();
        using var catalog = new RemoteEmbeddedCatalog<string>(
            parser,
            embedded,
            cache,
            remote,
            new FixedClock(now),
            scheduler,
            new RecordingObserver<string>(),
            TimeSpan.FromHours(20)
        );

        await catalog.WarmAsync();

        Assert.True(catalog.TryGet(out var snapshot));
        Assert.Equal("CACHE", snapshot.Value);
        Assert.Equal(CatalogSource.Cache, snapshot.Source);
        Assert.False(snapshot.IsStale);
        Assert.Equal(0, embedded.ReadCount);
        Assert.Equal(0, remote.DownloadCount);
        Assert.Empty(scheduler.Queued);
    }

    [Fact]
    public async Task WarmAsync_PublishesStaleCacheThenRefreshesFromRemoteInBackground()
    {
        var now = new DateTime(2026, 7, 18, 12, 0, 0, DateTimeKind.Utc);
        var cache = new CacheSource(new CatalogCacheDocument("cache", now.AddHours(-21)));
        var remote = new RemoteSource("remote");
        var scheduler = new RecordingScheduler();
        using var catalog = new RemoteEmbeddedCatalog<string>(
            new TextParser(),
            new EmbeddedSource("embedded"),
            cache,
            remote,
            new FixedClock(now),
            scheduler,
            new RecordingObserver<string>(),
            TimeSpan.FromHours(20)
        );

        await catalog.WarmAsync();

        Assert.True(catalog.TryGet(out var stale));
        Assert.Equal("CACHE", stale.Value);
        Assert.True(stale.IsStale);
        Assert.Single(scheduler.Queued);
        Assert.Equal(0, remote.DownloadCount);

        await scheduler.Queued[0]();

        Assert.True(catalog.TryGet(out var refreshed));
        Assert.Equal("REMOTE", refreshed.Value);
        Assert.Equal(CatalogSource.Remote, refreshed.Source);
        Assert.False(refreshed.IsStale);
        Assert.Equal(["remote"], cache.Writes);
    }

    [Fact]
    public async Task WarmAsync_UsesEmbeddedWhenCacheIsMissingAndSchedulesRemote()
    {
        var now = new DateTime(2026, 7, 18, 12, 0, 0, DateTimeKind.Utc);
        var embedded = new EmbeddedSource("embedded");
        var scheduler = new RecordingScheduler();
        using var catalog = new RemoteEmbeddedCatalog<string>(
            new TextParser(),
            embedded,
            new CacheSource(null),
            new RemoteSource("remote"),
            new FixedClock(now),
            scheduler,
            new RecordingObserver<string>(),
            TimeSpan.FromHours(20)
        );

        await catalog.WarmAsync();

        Assert.True(catalog.TryGet(out var snapshot));
        Assert.Equal("EMBEDDED", snapshot.Value);
        Assert.Equal(CatalogSource.Embedded, snapshot.Source);
        Assert.Equal(CatalogIssueKind.CacheMissing, snapshot.Issue?.Kind);
        Assert.Equal(1, embedded.ReadCount);
        Assert.Single(scheduler.Queued);
    }

    [Fact]
    public async Task WarmAsync_ColdStartQueuesRemoteAndPublishesRecovery()
    {
        var scheduler = new RecordingScheduler();
        using var catalog = new RemoteEmbeddedCatalog<string>(
            new TextParser(),
            new EmbeddedSource(null),
            new CacheSource(null),
            new RemoteSource("remote"),
            new FixedClock(new DateTime(2026, 7, 18, 12, 0, 0, DateTimeKind.Utc)),
            scheduler,
            new RecordingObserver<string>(),
            TimeSpan.FromHours(20)
        );

        await catalog.WarmAsync();

        Assert.False(catalog.TryGet(out _));
        Assert.Single(scheduler.Queued);

        await scheduler.Queued[0]();

        Assert.True(catalog.TryGet(out var recovered));
        Assert.Equal("REMOTE", recovered.Value);
        Assert.Equal(CatalogSource.Remote, recovered.Source);
    }

    [Fact]
    public async Task WarmAsync_ColdRefreshAlreadyQueuedDoesNotStartAnotherWarmFlight()
    {
        var cache = new CountingCacheSource();
        var embedded = new EmbeddedSource(null);
        var scheduler = new RecordingScheduler();
        using var catalog = new RemoteEmbeddedCatalog<string>(
            new TextParser(),
            embedded,
            cache,
            new RemoteSource("remote"),
            new FixedClock(new DateTime(2026, 7, 18, 12, 0, 0, DateTimeKind.Utc)),
            scheduler,
            new RecordingObserver<string>(),
            TimeSpan.FromHours(20)
        );

        await catalog.WarmAsync();
        await catalog.WarmAsync();

        Assert.Equal(1, cache.ReadCount);
        Assert.Equal(1, embedded.ReadCount);
        Assert.Single(scheduler.Queued);
    }

    [Fact]
    public async Task WarmAsync_CanceledBeforeBackgroundHandoffCannotStartRemoteRefresh()
    {
        using var cancellation = new CancellationTokenSource();
        var embedded = new BlockingEmbeddedSource();
        var remote = new RemoteSource("remote");
        var scheduler = new RecordingScheduler();
        using var catalog = new RemoteEmbeddedCatalog<string>(
            new TextParser(),
            embedded,
            new CacheSource(null),
            remote,
            new FixedClock(new DateTime(2026, 7, 18, 12, 0, 0, DateTimeKind.Utc)),
            scheduler,
            new CancelOnQueuedObserver<string>(cancellation),
            TimeSpan.FromHours(20)
        );

        var warm = catalog.WarmAsync(cancellation.Token).AsTask();
        embedded.CompleteRead(null);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => warm);
        await scheduler.Enqueued.WaitAsync(TimeSpan.FromSeconds(1));
        await Assert.Single(scheduler.Queued)();

        Assert.Equal(0, remote.DownloadCount);
        Assert.False(catalog.TryGet(out _));
    }

    [Fact]
    public async Task WarmAsync_CoalescesConcurrentCallers()
    {
        var now = new DateTime(2026, 7, 18, 12, 0, 0, DateTimeKind.Utc);
        var cache = new BlockingCacheSource();
        using var catalog = new RemoteEmbeddedCatalog<string>(
            new TextParser(),
            new EmbeddedSource("embedded"),
            cache,
            new RemoteSource("remote"),
            new FixedClock(now),
            new RecordingScheduler(),
            new RecordingObserver<string>(),
            TimeSpan.FromHours(20)
        );

        var first = catalog.WarmAsync().AsTask();
        var second = catalog.WarmAsync().AsTask();

        Assert.Equal(1, cache.ReadCount);
        cache.CompleteRead(new CatalogCacheDocument("cache", now));
        await Task.WhenAll(first, second);

        Assert.True(catalog.TryGet(out var snapshot));
        Assert.Equal("CACHE", snapshot.Value);
    }

    [Fact]
    public async Task RefreshAsync_CoalescesConcurrentCallers()
    {
        var remote = new BlockingRemoteSource();
        using var catalog = new RemoteEmbeddedCatalog<string>(
            new TextParser(),
            new EmbeddedSource(null),
            new CacheSource(null),
            remote,
            new FixedClock(new DateTime(2026, 7, 18, 12, 0, 0, DateTimeKind.Utc)),
            new RecordingScheduler(),
            new RecordingObserver<string>(),
            TimeSpan.FromHours(20)
        );

        var first = catalog.RefreshAsync().AsTask();
        var second = catalog.RefreshAsync().AsTask();

        Assert.Equal(1, remote.DownloadCount);
        remote.CompleteDownload("remote");

        Assert.True((await first).Succeeded);
        Assert.True((await second).Succeeded);
    }

    [Fact]
    public async Task RefreshAsync_CanceledStarterDoesNotCancelAnActiveWaiter()
    {
        var remote = new BlockingRemoteSource();
        using var catalog = new RemoteEmbeddedCatalog<string>(
            new TextParser(),
            new EmbeddedSource(null),
            new CacheSource(null),
            remote,
            new FixedClock(new DateTime(2026, 7, 18, 12, 0, 0, DateTimeKind.Utc)),
            new RecordingScheduler(),
            new RecordingObserver<string>(),
            TimeSpan.FromHours(20)
        );
        using var firstCancellation = new CancellationTokenSource();

        var first = catalog.RefreshAsync(firstCancellation.Token).AsTask();
        var second = catalog.RefreshAsync().AsTask();
        firstCancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first);
        remote.CompleteDownload("remote");
        Assert.True((await second).Succeeded);
        Assert.Equal(1, remote.DownloadCount);
        Assert.True(catalog.TryGet(out var snapshot));
        Assert.Equal("REMOTE", snapshot.Value);
    }

    [Fact]
    public async Task WarmAsync_DoesNotOverwriteRemotePublishedByConcurrentRefresh()
    {
        var now = new DateTime(2026, 7, 18, 12, 0, 0, DateTimeKind.Utc);
        var cache = new BlockingCacheSource();
        using var catalog = new RemoteEmbeddedCatalog<string>(
            new TextParser(),
            new EmbeddedSource("embedded"),
            cache,
            new RemoteSource("remote"),
            new FixedClock(now),
            new RecordingScheduler(),
            new RecordingObserver<string>(),
            TimeSpan.FromHours(20)
        );

        var warm = catalog.WarmAsync().AsTask();
        Assert.True((await catalog.RefreshAsync()).Succeeded);
        cache.CompleteRead(new CatalogCacheDocument("old-cache", now));
        await warm;

        Assert.True(catalog.TryGet(out var snapshot));
        Assert.Equal("REMOTE", snapshot.Value);
        Assert.Equal(CatalogSource.Remote, snapshot.Source);
    }

    [Fact]
    public async Task WarmAsync_InvalidCacheFallsBackToEmbedded()
    {
        var now = new DateTime(2026, 7, 18, 12, 0, 0, DateTimeKind.Utc);
        using var catalog = new RemoteEmbeddedCatalog<string>(
            new RejectingParser("bad"),
            new EmbeddedSource("embedded"),
            new CacheSource(new CatalogCacheDocument("bad", now)),
            new RemoteSource("remote"),
            new FixedClock(now),
            new RecordingScheduler(),
            new RecordingObserver<string>(),
            TimeSpan.FromHours(20)
        );

        await catalog.WarmAsync();

        Assert.True(catalog.TryGet(out var snapshot));
        Assert.Equal("EMBEDDED", snapshot.Value);
        Assert.Equal(CatalogIssueKind.CacheInvalid, snapshot.Issue?.Kind);
    }

    [Fact]
    public async Task RefreshAsync_CacheWriteFailureStillPublishesDegradedRemoteSnapshot()
    {
        using var catalog = new RemoteEmbeddedCatalog<string>(
            new TextParser(),
            new EmbeddedSource(null),
            new ThrowingWriteCache(),
            new RemoteSource("remote"),
            new FixedClock(new DateTime(2026, 7, 18, 12, 0, 0, DateTimeKind.Utc)),
            new RecordingScheduler(),
            new RecordingObserver<string>(),
            TimeSpan.FromHours(20)
        );

        var result = await catalog.RefreshAsync();

        Assert.True(result.Succeeded);
        Assert.Equal(CatalogRefreshOutcome.PublishedDegraded, result.Outcome);
        Assert.Equal(CatalogIssueKind.CacheWriteFailed, result.Issue?.Kind);
        Assert.True(catalog.TryGet(out var snapshot));
        Assert.Equal("REMOTE", snapshot.Value);
    }

    [Fact]
    public async Task RefreshAsync_DownloadFailurePreservesLastKnownGoodSnapshot()
    {
        var now = new DateTime(2026, 7, 18, 12, 0, 0, DateTimeKind.Utc);
        using var catalog = new RemoteEmbeddedCatalog<string>(
            new TextParser(),
            new EmbeddedSource(null),
            new CacheSource(new CatalogCacheDocument("cache", now)),
            new ThrowingRemoteSource(),
            new FixedClock(now),
            new RecordingScheduler(),
            new RecordingObserver<string>(),
            TimeSpan.FromHours(20)
        );
        await catalog.WarmAsync();

        var result = await catalog.RefreshAsync();

        Assert.False(result.Succeeded);
        Assert.Equal(CatalogIssueKind.RemoteDownloadFailed, result.Issue?.Kind);
        Assert.True(catalog.TryGet(out var snapshot));
        Assert.Equal("CACHE", snapshot.Value);
        Assert.Equal(CatalogSource.Cache, snapshot.Source);
    }

    [Fact]
    public async Task RefreshAsync_InvalidRemotePreservesLastKnownGoodSnapshot()
    {
        var now = new DateTime(2026, 7, 18, 12, 0, 0, DateTimeKind.Utc);
        using var catalog = new RemoteEmbeddedCatalog<string>(
            new RejectingParser("bad"),
            new EmbeddedSource(null),
            new CacheSource(new CatalogCacheDocument("cache", now)),
            new RemoteSource("bad"),
            new FixedClock(now),
            new RecordingScheduler(),
            new RecordingObserver<string>(),
            TimeSpan.FromHours(20)
        );
        await catalog.WarmAsync();

        var result = await catalog.RefreshAsync();

        Assert.False(result.Succeeded);
        Assert.Equal(CatalogIssueKind.RemoteInvalid, result.Issue?.Kind);
        Assert.True(catalog.TryGet(out var snapshot));
        Assert.Equal("CACHE", snapshot.Value);
        Assert.Equal(CatalogSource.Cache, snapshot.Source);
    }

    [Fact]
    public async Task WarmAsync_ColdRefreshFailureRearmsLaterWarmUp()
    {
        var scheduler = new RecordingScheduler();
        using var catalog = new RemoteEmbeddedCatalog<string>(
            new TextParser(),
            new EmbeddedSource(null),
            new CacheSource(null),
            new RemoteSource(null),
            new FixedClock(new DateTime(2026, 7, 18, 12, 0, 0, DateTimeKind.Utc)),
            scheduler,
            new RecordingObserver<string>(),
            TimeSpan.FromHours(20)
        );

        await catalog.WarmAsync();
        await Assert.Single(scheduler.Queued)();
        await catalog.WarmAsync();

        Assert.Equal(2, scheduler.Queued.Count);
        Assert.False(catalog.TryGet(out _));
    }

    [Fact]
    public async Task WarmAsync_ImmediateColdRefreshFailureDoesNotRaceRearm()
    {
        var scheduler = new ImmediateScheduler();
        using var catalog = new RemoteEmbeddedCatalog<string>(
            new TextParser(),
            new EmbeddedSource(null),
            new CacheSource(null),
            new RemoteSource(null),
            new FixedClock(new DateTime(2026, 7, 18, 12, 0, 0, DateTimeKind.Utc)),
            scheduler,
            new RecordingObserver<string>(),
            TimeSpan.FromHours(20)
        );

        await catalog.WarmAsync();
        await catalog.WarmAsync();

        Assert.Equal(2, scheduler.QueueCount);
        Assert.False(catalog.TryGet(out _));
    }

    [Fact]
    public async Task WarmAsync_QueueFailureDoesNotBrickColdStart()
    {
        var scheduler = new ThrowingScheduler();
        using var catalog = new RemoteEmbeddedCatalog<string>(
            new TextParser(),
            new EmbeddedSource(null),
            new CacheSource(null),
            new RemoteSource("remote"),
            new FixedClock(new DateTime(2026, 7, 18, 12, 0, 0, DateTimeKind.Utc)),
            scheduler,
            new RecordingObserver<string>(),
            TimeSpan.FromHours(20)
        );

        await catalog.WarmAsync();
        await catalog.WarmAsync();

        Assert.Equal(2, scheduler.QueueCount);
        Assert.False(catalog.TryGet(out _));
    }

    [Fact]
    public async Task RefreshAsync_CancellationBeforePublishLeavesSnapshotUnchanged()
    {
        var now = new DateTime(2026, 7, 18, 12, 0, 0, DateTimeKind.Utc);
        var remote = new BlockingRemoteSource();
        using var catalog = new RemoteEmbeddedCatalog<string>(
            new TextParser(),
            new EmbeddedSource(null),
            new CacheSource(new CatalogCacheDocument("cache", now)),
            remote,
            new FixedClock(now),
            new RecordingScheduler(),
            new RecordingObserver<string>(),
            TimeSpan.FromHours(20)
        );
        using var cancellation = new CancellationTokenSource();
        await catalog.WarmAsync();

        var refresh = catalog.RefreshAsync(cancellation.Token).AsTask();
        cancellation.Cancel();
        remote.CompleteDownload("remote");

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => refresh);
        Assert.True(catalog.TryGet(out var snapshot));
        Assert.Equal("CACHE", snapshot.Value);
        Assert.Equal(CatalogSource.Cache, snapshot.Source);
    }

    [Fact]
    public async Task RefreshAsync_AbandonedFlightCannotOverwriteItsReplacement()
    {
        var now = new DateTime(2026, 7, 18, 12, 0, 0, DateTimeKind.Utc);
        var remote = new SequencedBlockingRemoteSource();
        using var catalog = new RemoteEmbeddedCatalog<string>(
            new TextParser(),
            new EmbeddedSource(null),
            new CacheSource(new CatalogCacheDocument("cache", now)),
            remote,
            new FixedClock(now),
            new RecordingScheduler(),
            new RecordingObserver<string>(),
            TimeSpan.FromHours(20)
        );
        using var cancellation = new CancellationTokenSource();
        await catalog.WarmAsync();

        var abandoned = catalog.RefreshAsync(cancellation.Token).AsTask();
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => abandoned);

        var replacement = catalog.RefreshAsync().AsTask();
        remote.CompleteDownload(1, "new");
        Assert.True((await replacement).Succeeded);
        remote.CompleteDownload(0, "old");

        Assert.True(catalog.TryGet(out var snapshot));
        Assert.Equal("NEW", snapshot.Value);
        Assert.Equal(CatalogSource.Remote, snapshot.Source);
    }

    [Fact]
    public async Task Dispose_PreventsLateRemotePublish()
    {
        var remote = new BlockingRemoteSource();
        var catalog = new RemoteEmbeddedCatalog<string>(
            new TextParser(),
            new EmbeddedSource(null),
            new CacheSource(null),
            remote,
            new FixedClock(new DateTime(2026, 7, 18, 12, 0, 0, DateTimeKind.Utc)),
            new RecordingScheduler(),
            new RecordingObserver<string>(),
            TimeSpan.FromHours(20)
        );

        var refresh = catalog.RefreshAsync().AsTask();
        catalog.Dispose();
        remote.CompleteDownload("remote");

        Assert.False((await refresh).Succeeded);
        Assert.False(catalog.TryGet(out _));
    }

    [Fact]
    public async Task Dispose_CancelsTheInFlightRemoteSource()
    {
        var remote = new CancellationAwareRemoteSource();
        var catalog = new RemoteEmbeddedCatalog<string>(
            new TextParser(),
            new EmbeddedSource(null),
            new CacheSource(null),
            remote,
            new FixedClock(new DateTime(2026, 7, 18, 12, 0, 0, DateTimeKind.Utc)),
            new RecordingScheduler(),
            new RecordingObserver<string>(),
            TimeSpan.FromHours(20)
        );

        var refresh = catalog.RefreshAsync().AsTask();
        await remote.Started;
        catalog.Dispose();

        await remote.Canceled.WaitAsync(TimeSpan.FromSeconds(1));
        Assert.False((await refresh).Succeeded);
        Assert.False(catalog.TryGet(out _));
    }

    [Fact]
    public async Task RefreshAsync_UnexpectedClockFailureCompletesWithTypedResult()
    {
        using var catalog = new RemoteEmbeddedCatalog<string>(
            new TextParser(),
            new EmbeddedSource(null),
            new CacheSource(null),
            new RemoteSource("remote"),
            new ThrowingClock(),
            new RecordingScheduler(),
            new RecordingObserver<string>(),
            TimeSpan.FromHours(20)
        );

        var result = await catalog.RefreshAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(1));

        Assert.False(result.Succeeded);
        Assert.Equal(CatalogIssueKind.Unexpected, result.Issue?.Kind);
        Assert.IsType<InvalidOperationException>(result.Issue?.Exception);
        Assert.False(catalog.TryGet(out _));
    }

    [Fact]
    public async Task TryGet_DoesNotWaitForFeatureObserver()
    {
        var observer = new BlockingRefreshObserver<string>();
        using var catalog = new RemoteEmbeddedCatalog<string>(
            new TextParser(),
            new EmbeddedSource(null),
            new CacheSource(null),
            new RemoteSource("remote"),
            new FixedClock(new DateTime(2026, 7, 18, 12, 0, 0, DateTimeKind.Utc)),
            new RecordingScheduler(),
            observer,
            TimeSpan.FromHours(20)
        );

        var refresh = Task.Run(async () => await catalog.RefreshAsync());
        try
        {
            await observer.Entered.WaitAsync(TimeSpan.FromSeconds(5));
            var lookup = await Task.Run(() =>
                {
                    var found = catalog.TryGet(out var snapshot);
                    return (found, snapshot);
                })
                .WaitAsync(TimeSpan.FromSeconds(5));
            Assert.True(lookup.found);
            Assert.Equal("REMOTE", lookup.snapshot.Value);
        }
        finally
        {
            observer.Release();
        }
        Assert.True((await refresh.WaitAsync(TimeSpan.FromSeconds(5))).Succeeded);
    }

    [Fact]
    public async Task Conditional_refresh_sends_if_none_match_and_handles_304_without_reparsing()
    {
        var now = new DateTime(2026, 4, 1, 12, 0, 0, DateTimeKind.Utc);
        var clock = new FixedClock(now);
        var parser = new CountingParser();
        var cache = new ETagCacheSource(
            new CatalogCacheDocument("cached-v1", now.AddHours(-25), "\"etag-1\"")
        );
        var remote = new ConditionalRemoteSource(_ =>
            RemoteCatalogDownloadResult.Unchanged("\"etag-1\"")
        );
        var scheduler = new ImmediateScheduler();
        var observer = new RecordingObserver<string>();

        using var catalog = new RemoteEmbeddedCatalog<string>(
            parser,
            new EmbeddedSource("embedded"),
            cache,
            remote,
            clock,
            scheduler,
            observer,
            TimeSpan.FromHours(24)
        );

        await catalog.WarmAsync();

        Assert.Equal(["\"etag-1\""], remote.ReceivedIfNoneMatch);
        Assert.Equal(1, parser.ParseCount);
        Assert.Empty(cache.Writes);
        Assert.Equal(1, cache.TouchCount);
        Assert.Equal("\"etag-1\"", cache.LastTouchedETag);
        Assert.Equal(now, cache.LastTouchedUtc);
        Assert.True(catalog.TryGet(out var snapshot));
        Assert.Equal("CACHED-V1", snapshot.Value);
        Assert.Equal(CatalogSource.Cache, snapshot.Source);
        Assert.False(snapshot.IsStale);
        Assert.Null(snapshot.Issue);
    }

    [Fact]
    public async Task Conditional_refresh_on_200_persists_new_etag_and_reuses_it_on_subsequent_refresh()
    {
        var now = new DateTime(2026, 4, 1, 12, 0, 0, DateTimeKind.Utc);
        var clock = new MutableClock(now);
        var parser = new CountingParser();
        var cache = new ETagCacheSource(null);
        var call = 0;
        var remote = new ConditionalRemoteSource(ifNoneMatch =>
        {
            call++;
            return call == 1
                ? RemoteCatalogDownloadResult.Modified("remote-v2", "\"etag-2\"")
                : RemoteCatalogDownloadResult.Unchanged("\"etag-2\"");
        });
        var scheduler = new ImmediateScheduler();
        var observer = new RecordingObserver<string>();

        using var catalog = new RemoteEmbeddedCatalog<string>(
            parser,
            new EmbeddedSource("embedded"),
            cache,
            remote,
            clock,
            scheduler,
            observer,
            TimeSpan.FromHours(24)
        );

        await catalog.WarmAsync();
        Assert.Equal([null], remote.ReceivedIfNoneMatch);
        Assert.Equal([("remote-v2", "\"etag-2\"")], cache.Writes);

        clock.Advance(TimeSpan.FromHours(25));
        var second = await catalog.RefreshAsync();
        Assert.True(second.Succeeded);
        Assert.Equal([null, "\"etag-2\""], remote.ReceivedIfNoneMatch);
        Assert.Equal(2, parser.ParseCount); // embedded + remote-v2; 304 did not re-parse
        Assert.Equal(1, cache.TouchCount);
    }

    [Fact]
    public async Task Http_remote_source_and_file_catalog_cache_roundtrip_etag_and_304()
    {
        var tempDir = Path.Combine(
            Path.GetTempPath(),
            "bpp-etag-test-" + Guid.NewGuid().ToString("N")
        );
        Directory.CreateDirectory(tempDir);
        try
        {
            var cachePath = Path.Combine(tempDir, "catalog.json");
            var cache = new FileCatalogCache(cachePath);
            await cache.WriteAsync("{\"version\":1}", "W/\"abc123\"", CancellationToken.None);

            var read = await cache.ReadAsync(CancellationToken.None);
            Assert.True(read.HasValue);
            Assert.Equal("{\"version\":1}", read!.Value.Document);
            Assert.Equal("W/\"abc123\"", read.Value.ETag);

            var touchedUtc = new DateTime(2026, 4, 2, 0, 0, 0, DateTimeKind.Utc);
            await cache.TouchAsync("W/\"abc123\"", touchedUtc, CancellationToken.None);
            var afterTouch = await cache.ReadAsync(CancellationToken.None);
            Assert.Equal(touchedUtc, afterTouch!.Value.LastWriteUtc);
            Assert.Equal("{\"version\":1}", afterTouch.Value.Document);

            var observedHeaders = new List<string?>();
            var handler = new StubHttpHandler(request =>
            {
                var ifNoneMatch = request.Headers.TryGetValues("If-None-Match", out var values)
                    ? string.Join(",", values)
                    : null;
                observedHeaders.Add(ifNoneMatch);
                if (ifNoneMatch == "W/\"abc123\"")
                {
                    var notModified = new HttpResponseMessage(HttpStatusCode.NotModified);
                    notModified.Headers.ETag = new EntityTagHeaderValue("\"abc123\"", isWeak: true);
                    return notModified;
                }

                var ok = new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("{\"version\":2}"),
                };
                ok.Headers.ETag = new EntityTagHeaderValue("\"def456\"");
                return ok;
            });

            using var client = new HttpClient(handler);
            var source = new HttpRemoteCatalogSource(
                client,
                "https://example.invalid/catalog.json"
            );

            var notModResult = await source.DownloadAsync("W/\"abc123\"", CancellationToken.None);
            Assert.True(notModResult.NotModified);
            Assert.Null(notModResult.Document);
            Assert.Equal("W/\"abc123\"", notModResult.ETag);

            var modResult = await source.DownloadAsync("\"old\"", CancellationToken.None);
            Assert.False(modResult.NotModified);
            Assert.Equal("{\"version\":2}", modResult.Document);
            Assert.Equal("\"def456\"", modResult.ETag);

            Assert.Equal(["W/\"abc123\"", "\"old\""], observedHeaders);
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task Cache_write_failure_clears_conditional_etag_so_next_refresh_performs_full_fetch()
    {
        var now = new DateTime(2026, 4, 1, 12, 0, 0, DateTimeKind.Utc);
        var clock = new MutableClock(now);
        var parser = new CountingParser();
        var cache = new ETagCacheSource(
            new CatalogCacheDocument("cached-v1", now.AddHours(-1), "\"etag-1\"")
        )
        {
            ThrowOnWrite = true,
        };
        var call = 0;
        var remote = new ConditionalRemoteSource(_ =>
        {
            call++;
            return call == 1
                ? RemoteCatalogDownloadResult.Modified("remote-v2", "\"etag-2\"")
                : RemoteCatalogDownloadResult.Modified("remote-v2", "\"etag-2\"");
        });
        var scheduler = new ImmediateScheduler();
        var observer = new RecordingObserver<string>();

        using var catalog = new RemoteEmbeddedCatalog<string>(
            parser,
            new EmbeddedSource("embedded"),
            cache,
            remote,
            clock,
            scheduler,
            observer,
            TimeSpan.FromHours(24)
        );

        await catalog.WarmAsync();

        // First refresh sends "etag-1", gets 200 ("remote-v2", "etag-2"), but disk write fails.
        var first = await catalog.RefreshAsync();
        Assert.Equal(CatalogRefreshOutcome.PublishedDegraded, first.Outcome);
        Assert.Equal(["\"etag-1\""], remote.ReceivedIfNoneMatch);

        // Next refresh MUST NOT send "etag-2" (never reached disk) or "etag-1" (stale); it must do a full fetch.
        cache.ThrowOnWrite = false;
        var second = await catalog.RefreshAsync();
        Assert.Equal(CatalogRefreshOutcome.Published, second.Outcome);
        Assert.Equal(["\"etag-1\"", null], remote.ReceivedIfNoneMatch);
        Assert.Equal([("remote-v2", "\"etag-2\"")], cache.Writes);
        Assert.Equal(0, cache.TouchCount);
    }

    [Fact]
    public async Task Runtime_cache_file_deletion_disables_if_none_match_and_refetches_full_payload()
    {
        var tempDir = Path.Combine(
            Path.GetTempPath(),
            "bpp-etag-delete-" + Guid.NewGuid().ToString("N")
        );
        Directory.CreateDirectory(tempDir);
        try
        {
            var cachePath = Path.Combine(tempDir, "catalog.json");
            var cache = new FileCatalogCache(cachePath);
            await cache.WriteAsync("cached-v1", "\"etag-1\"", CancellationToken.None);

            var now = new DateTime(2026, 4, 1, 12, 0, 0, DateTimeKind.Utc);
            var clock = new MutableClock(now);
            var parser = new CountingParser();
            var remote = new ConditionalRemoteSource(ifNoneMatch =>
                ifNoneMatch == "\"etag-1\""
                    ? RemoteCatalogDownloadResult.Unchanged("\"etag-1\"")
                    : RemoteCatalogDownloadResult.Modified("remote-v1", "\"etag-1\"")
            );

            using var catalog = new RemoteEmbeddedCatalog<string>(
                parser,
                new EmbeddedSource("embedded"),
                cache,
                remote,
                clock,
                new ImmediateScheduler(),
                new RecordingObserver<string>(),
                TimeSpan.FromHours(24)
            );

            await catalog.WarmAsync();

            // Simulate user/OS deleting the cache file at runtime
            File.Delete(cachePath);
            Assert.False(File.Exists(cachePath));

            // Refresh must detect missing disk file, send NO If-None-Match, and repopulate disk
            var refreshed = await catalog.RefreshAsync();
            Assert.Equal(CatalogRefreshOutcome.Published, refreshed.Outcome);
            Assert.Equal([null], remote.ReceivedIfNoneMatch);
            Assert.True(File.Exists(cachePath));
            var disk = await cache.ReadAsync(CancellationToken.None);
            Assert.Equal("remote-v1", disk!.Value.Document);
            Assert.Equal("\"etag-1\"", disk.Value.ETag);
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    private sealed class MutableClock(DateTime utcNow) : ICatalogClock
    {
        public DateTime UtcNow { get; private set; } = utcNow;

        public void Advance(TimeSpan delta) => UtcNow = UtcNow.Add(delta);
    }

    private sealed class CountingParser : ICatalogParser<string>
    {
        public int ParseCount { get; private set; }

        public CatalogParseResult<string> Parse(string document, CatalogSource source)
        {
            ParseCount++;
            return CatalogParseResult<string>.Success(document.ToUpperInvariant());
        }
    }

    private sealed class ETagCacheSource(CatalogCacheDocument? initial) : IETagLocalCatalogCache
    {
        public List<(string Document, string? ETag)> Writes { get; } = [];
        public int TouchCount { get; private set; }
        public string? LastTouchedETag { get; private set; }
        public DateTime? LastTouchedUtc { get; private set; }
        public bool ExistsOnDisk { get; set; } = initial.HasValue;
        public bool ThrowOnWrite { get; set; }

        public ValueTask<bool> ExistsAsync(CancellationToken cancellationToken) =>
            ValueTask.FromResult(ExistsOnDisk);

        public ValueTask<CatalogCacheDocument?> ReadAsync(CancellationToken cancellationToken) =>
            ValueTask.FromResult(initial);

        public ValueTask WriteAsync(string document, CancellationToken cancellationToken) =>
            WriteAsync(document, eTag: null, cancellationToken);

        public ValueTask WriteAsync(
            string document,
            string? eTag,
            CancellationToken cancellationToken
        )
        {
            if (ThrowOnWrite)
                return ValueTask.FromException(new IOException("simulated disk write failure"));
            Writes.Add((document, eTag));
            ExistsOnDisk = true;
            return ValueTask.CompletedTask;
        }

        public ValueTask TouchAsync(
            string? eTag,
            DateTime utcNow,
            CancellationToken cancellationToken
        )
        {
            TouchCount++;
            LastTouchedETag = eTag;
            LastTouchedUtc = utcNow;
            return ValueTask.CompletedTask;
        }
    }

    private sealed class ConditionalRemoteSource(
        Func<string?, RemoteCatalogDownloadResult> responder
    ) : IConditionalRemoteCatalogSource
    {
        public List<string?> ReceivedIfNoneMatch { get; } = [];

        public ValueTask<string?> DownloadAsync(CancellationToken cancellationToken) =>
            ValueTask.FromResult(responder(null).Document);

        public ValueTask<RemoteCatalogDownloadResult> DownloadAsync(
            string? ifNoneMatch,
            CancellationToken cancellationToken
        )
        {
            ReceivedIfNoneMatch.Add(ifNoneMatch);
            return ValueTask.FromResult(responder(ifNoneMatch));
        }
    }

    private sealed class StubHttpHandler(Func<HttpRequestMessage, HttpResponseMessage> handler)
        : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken
        ) => Task.FromResult(handler(request));
    }

    private sealed class TextParser : ICatalogParser<string>
    {
        public CatalogParseResult<string> Parse(string document, CatalogSource source) =>
            CatalogParseResult<string>.Success(document.ToUpperInvariant());
    }

    private sealed class RejectingParser(string rejectedDocument) : ICatalogParser<string>
    {
        public CatalogParseResult<string> Parse(string document, CatalogSource source) =>
            document == rejectedDocument
                ? CatalogParseResult<string>.Failure("rejected")
                : CatalogParseResult<string>.Success(document.ToUpperInvariant());
    }

    private sealed class EmbeddedSource(string? document) : IEmbeddedCatalogSource
    {
        public int ReadCount { get; private set; }

        public ValueTask<string?> ReadAsync(CancellationToken cancellationToken)
        {
            ReadCount++;
            return ValueTask.FromResult(document);
        }
    }

    private sealed class BlockingEmbeddedSource : IEmbeddedCatalogSource
    {
        private readonly TaskCompletionSource<string?> _read = new(
            TaskCreationOptions.RunContinuationsAsynchronously
        );

        public ValueTask<string?> ReadAsync(CancellationToken cancellationToken) => new(_read.Task);

        internal void CompleteRead(string? document) => _read.SetResult(document);
    }

    private sealed class CacheSource(CatalogCacheDocument? document) : ILocalCatalogCache
    {
        public List<string> Writes { get; } = [];

        public ValueTask<CatalogCacheDocument?> ReadAsync(CancellationToken cancellationToken) =>
            ValueTask.FromResult(document);

        public ValueTask WriteAsync(string document, CancellationToken cancellationToken)
        {
            Writes.Add(document);
            return ValueTask.CompletedTask;
        }
    }

    private sealed class CountingCacheSource : ILocalCatalogCache
    {
        public int ReadCount { get; private set; }

        public ValueTask<CatalogCacheDocument?> ReadAsync(CancellationToken cancellationToken)
        {
            ReadCount++;
            return ValueTask.FromResult<CatalogCacheDocument?>(null);
        }

        public ValueTask WriteAsync(string document, CancellationToken cancellationToken) =>
            ValueTask.CompletedTask;
    }

    private sealed class BlockingCacheSource : ILocalCatalogCache
    {
        private readonly TaskCompletionSource<CatalogCacheDocument?> _read = new(
            TaskCreationOptions.RunContinuationsAsynchronously
        );

        public int ReadCount { get; private set; }

        public ValueTask<CatalogCacheDocument?> ReadAsync(CancellationToken cancellationToken)
        {
            ReadCount++;
            return new ValueTask<CatalogCacheDocument?>(_read.Task);
        }

        public ValueTask WriteAsync(string document, CancellationToken cancellationToken) =>
            ValueTask.CompletedTask;

        public void CompleteRead(CatalogCacheDocument? document) => _read.SetResult(document);
    }

    private sealed class ThrowingWriteCache : ILocalCatalogCache
    {
        public ValueTask<CatalogCacheDocument?> ReadAsync(CancellationToken cancellationToken) =>
            ValueTask.FromResult<CatalogCacheDocument?>(null);

        public ValueTask WriteAsync(string document, CancellationToken cancellationToken) =>
            ValueTask.FromException(new IOException("cache write failed"));
    }

    private sealed class RemoteSource(string? document) : IRemoteCatalogSource
    {
        public int DownloadCount { get; private set; }

        public ValueTask<string?> DownloadAsync(CancellationToken cancellationToken)
        {
            DownloadCount++;
            return ValueTask.FromResult(document);
        }
    }

    private sealed class ThrowingRemoteSource : IRemoteCatalogSource
    {
        public ValueTask<string?> DownloadAsync(CancellationToken cancellationToken) =>
            ValueTask.FromException<string?>(new HttpRequestException("download failed"));
    }

    private sealed class BlockingRemoteSource : IRemoteCatalogSource
    {
        private readonly TaskCompletionSource<string?> _download = new(
            TaskCreationOptions.RunContinuationsAsynchronously
        );

        public int DownloadCount { get; private set; }

        public ValueTask<string?> DownloadAsync(CancellationToken cancellationToken)
        {
            DownloadCount++;
            return new ValueTask<string?>(_download.Task);
        }

        public void CompleteDownload(string? document) => _download.SetResult(document);
    }

    private sealed class SequencedBlockingRemoteSource : IRemoteCatalogSource
    {
        private readonly List<TaskCompletionSource<string?>> _downloads = [];

        public ValueTask<string?> DownloadAsync(CancellationToken cancellationToken)
        {
            // Deliberately ignore cancellation and run continuations inline: completing a download
            // returns only after the catalog has had a chance to publish it.
            var download = new TaskCompletionSource<string?>();
            _downloads.Add(download);
            return new ValueTask<string?>(download.Task);
        }

        internal void CompleteDownload(int index, string document) =>
            _downloads[index].SetResult(document);
    }

    private sealed class CancellationAwareRemoteSource : IRemoteCatalogSource
    {
        private readonly TaskCompletionSource<string?> _download = new(
            TaskCreationOptions.RunContinuationsAsynchronously
        );
        private readonly TaskCompletionSource<bool> _started = new(
            TaskCreationOptions.RunContinuationsAsynchronously
        );
        private readonly TaskCompletionSource<bool> _canceled = new(
            TaskCreationOptions.RunContinuationsAsynchronously
        );

        internal Task Started => _started.Task;
        internal Task Canceled => _canceled.Task;

        public ValueTask<string?> DownloadAsync(CancellationToken cancellationToken)
        {
            _started.TrySetResult(true);
            cancellationToken.Register(() =>
            {
                _canceled.TrySetResult(true);
                _download.TrySetCanceled(cancellationToken);
            });
            return new ValueTask<string?>(_download.Task);
        }
    }

    private sealed class FixedClock(DateTime utcNow) : ICatalogClock
    {
        public DateTime UtcNow => utcNow;
    }

    private sealed class ThrowingClock : ICatalogClock
    {
        public DateTime UtcNow => throw new InvalidOperationException("clock failed");
    }

    private sealed class RecordingScheduler : ICatalogRefreshScheduler
    {
        private readonly TaskCompletionSource<bool> _enqueued = new(
            TaskCreationOptions.RunContinuationsAsynchronously
        );

        public List<Func<Task>> Queued { get; } = [];

        internal Task Enqueued => _enqueued.Task;

        public void Queue(Func<Task> refresh)
        {
            Queued.Add(refresh);
            _enqueued.TrySetResult(true);
        }
    }

    private sealed class ThrowingScheduler : ICatalogRefreshScheduler
    {
        public int QueueCount { get; private set; }

        public void Queue(Func<Task> refresh)
        {
            QueueCount++;
            throw new InvalidOperationException("queue failed");
        }
    }

    private sealed class ImmediateScheduler : ICatalogRefreshScheduler
    {
        public int QueueCount { get; private set; }

        public void Queue(Func<Task> refresh)
        {
            QueueCount++;
            refresh().GetAwaiter().GetResult();
        }
    }

    private sealed class RecordingObserver<TSnapshot> : IRemoteEmbeddedCatalogObserver<TSnapshot>
    {
        public void OnWarmStarted() { }

        public void OnInitialLoad(CatalogInitialLoadResult<TSnapshot> result) { }

        public void OnRefreshQueued(CatalogIssue reason) { }

        public void OnRefreshCompleted(
            CatalogRefreshTrigger trigger,
            CatalogRefreshResult<TSnapshot> result
        ) { }
    }

    private sealed class BlockingRefreshObserver<TSnapshot>
        : IRemoteEmbeddedCatalogObserver<TSnapshot>
    {
        private readonly TaskCompletionSource<bool> _entered = new(
            TaskCreationOptions.RunContinuationsAsynchronously
        );
        private readonly TaskCompletionSource<bool> _release = new(
            TaskCreationOptions.RunContinuationsAsynchronously
        );

        internal Task Entered => _entered.Task;

        internal void Release() => _release.TrySetResult(true);

        public void OnWarmStarted() { }

        public void OnInitialLoad(CatalogInitialLoadResult<TSnapshot> result) { }

        public void OnRefreshQueued(CatalogIssue reason) { }

        public void OnRefreshCompleted(
            CatalogRefreshTrigger trigger,
            CatalogRefreshResult<TSnapshot> result
        )
        {
            _entered.TrySetResult(true);
            _release.Task.GetAwaiter().GetResult();
        }
    }

    private sealed class CancelOnQueuedObserver<TSnapshot>(CancellationTokenSource cancellation)
        : IRemoteEmbeddedCatalogObserver<TSnapshot>
    {
        public void OnWarmStarted() { }

        public void OnInitialLoad(CatalogInitialLoadResult<TSnapshot> result) { }

        public void OnRefreshQueued(CatalogIssue reason) => cancellation.Cancel();

        public void OnRefreshCompleted(
            CatalogRefreshTrigger trigger,
            CatalogRefreshResult<TSnapshot> result
        ) { }
    }
}
