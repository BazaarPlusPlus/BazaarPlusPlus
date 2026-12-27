#nullable enable
using BazaarGameShared.Domain.Core.Types;
using BazaarPlusPlus.Core.Events;
using BazaarPlusPlus.Host.Ios;
using Xunit;

namespace RuntimeIntegration.Tests;

public sealed class IosPreloaderTests : IosPatchTestBase
{
    [Fact]
    public void Ios_hero_card_bundle_preloader_warms_single_active_hero_and_respects_thermal_and_lifecycle()
    {
        Assert.False(
            IosHeroCardBundlePreloader.TryGetHeroCardBundleSpec(EHero.Common, out _, out _)
        );
        Assert.True(
            IosHeroCardBundlePreloader.TryGetHeroCardBundleSpec(
                EHero.Vanessa,
                out var vanessaLabel,
                out var vanessaToken
            )
        );
        Assert.Equal("card_vanessa", vanessaLabel);
        Assert.Equal("card_vanessa_assets_all", vanessaToken);

        Assert.True(
            IosHeroCardBundlePreloader.TryGetHeroCardBundleSpec(
                EHero.Hero8,
                out var dragonsLabel,
                out var dragonsToken
            )
        );
        Assert.Equal("card_thedragons", dragonsLabel);
        Assert.Equal("card_thedragons_assets_all", dragonsToken);

        // Bundle matching accepts only the active hero's bundle token
        Assert.True(
            IosHeroCardBundlePreloader.IsMatchingHeroBundleId(
                "StandaloneOSX/card_vanessa_assets_all.bundle",
                vanessaToken
            )
        );
        Assert.False(
            IosHeroCardBundlePreloader.IsMatchingHeroBundleId(
                "StandaloneOSX/card_dooley_assets_all.bundle",
                vanessaToken
            )
        );

        // Lifecycle, late hero resolution, deduplication, thermal-safe release, failure cleanup
        var bus = new InMemoryBppEventBus();
        var enabled = true;
        EHero? hero = null;
        var thermal = 0;
        var started =
            new List<(
                string Label,
                string Token,
                TrackingLease Lease,
                Action<IDisposable> OnFailed
            )>();
        var now = 0f;
        var preloader = new IosHeroCardBundlePreloader(
            bus,
            () => enabled,
            () => hero,
            () => thermal,
            (label, token, onFailed) =>
            {
                var lease = new TrackingLease();
                started.Add((label, token, lease, onFailed));
                return lease;
            },
            () => now,
            () => false,
            () => []
        );
        preloader.Start();

        // Enter run before hero identity is populated -> no preload yet
        bus.Publish(new RunLifecycleChanged { IsInGameRun = true });
        Assert.Empty(started);

        // Hero identity arrives on message stream -> starts Vanessa preload
        hero = EHero.Vanessa;
        bus.Publish(new RunMessageStreamFrameObserved());
        Assert.Single(started);
        Assert.Equal("card_vanessa", started[0].Label);
        Assert.False(started[0].Lease.Disposed);

        // Duplicate frame/notification for same hero -> deduplicated
        bus.Publish(new RunMessageStreamFrameObserved());
        bus.Publish(new RunLifecycleChanged { IsInGameRun = true });
        Assert.Single(started);

        // Switch hero under Serious thermal state (>= 2) -> releases Vanessa FIRST and skips new load
        thermal = 2;
        hero = EHero.Mak;
        bus.Publish(new RunMessageStreamFrameObserved());
        Assert.Single(started);
        Assert.True(started[0].Lease.Disposed);

        // Once cooled below threshold, next run update starts Mak preload
        thermal = 0;
        bus.Publish(new RunMessageStreamFrameObserved());
        Assert.Equal(2, started.Count);
        Assert.Equal("card_mak", started[1].Label);
        Assert.False(started[1].Lease.Disposed);

        // Async failure callback disposes failed handle and clears state so a later retry can run
        started[1].OnFailed(started[1].Lease);
        Assert.True(started[1].Lease.Disposed);
        bus.Publish(new RunInitializedObserved());
        Assert.Equal(2, started.Count);
        now = 30f;
        bus.Publish(new RunInitializedObserved());
        Assert.Equal(3, started.Count);
        Assert.Equal("card_mak", started[2].Label);
        Assert.False(started[2].Lease.Disposed);

        // Exit run -> releases Mak handle
        bus.Publish(new RunLifecycleChanged { IsInGameRun = false });
        Assert.True(started[2].Lease.Disposed);

        // Non-iOS -> skips preload
        enabled = false;
        hero = EHero.Dooley;
        bus.Publish(new RunLifecycleChanged { IsInGameRun = true });
        Assert.Equal(3, started.Count);

        preloader.Stop();
    }

    [Fact]
    public void Preloader_defers_low_power_caches_misses_and_bounds_failure_retries()
    {
        var hero = EHero.Mak;
        var lowPower = true;
        var locator = new object();
        var now = 0f;
        var attempts = 0;
        var missing = true;
        var preloader = new IosHeroCardBundlePreloader(
            new InMemoryBppEventBus(),
            () => true,
            () => hero,
            () => 0,
            (_, _, fail) =>
            {
                attempts++;
                if (missing)
                    return null;
                var lease = new TrackingLease();
                fail(lease);
                return lease;
            },
            () => now,
            () => lowPower,
            () => [locator]
        );
        preloader.RefreshForActiveHero();
        Assert.Equal(0, attempts);
        lowPower = false;
        preloader.RefreshForActiveHero();
        now = 500;
        preloader.RefreshForActiveHero();
        Assert.Equal(1, attempts);
        hero = EHero.Vanessa;
        preloader.RefreshForActiveHero();
        Assert.Equal(2, attempts);
        missing = false;
        locator = new object();
        preloader.RefreshForActiveHero();
        Assert.Equal(3, attempts);
        foreach (var delay in new[] { 30, 60, 120, 120 })
        {
            var previous = attempts;
            now += delay - 1;
            preloader.RefreshForActiveHero();
            Assert.Equal(previous, attempts);
            now++;
            preloader.RefreshForActiveHero();
            Assert.Equal(previous + 1, attempts);
        }
        hero = EHero.Mak;
        preloader.RefreshForActiveHero();
        Assert.Equal(8, attempts);
        now += 30;
        preloader.RefreshForActiveHero();
        Assert.Equal(9, attempts);
        locator = new object();
        preloader.RefreshForActiveHero();
        Assert.Equal(10, attempts);
    }

    [Fact]
    public void Preloader_backs_off_when_locators_throw_before_catalog_is_recorded()
    {
        var now = 0f;
        var locatorCalls = 0;
        var throwFromLocators = true;
        var started = 0;
        var preloader = new IosHeroCardBundlePreloader(
            new InMemoryBppEventBus(),
            () => true,
            () => EHero.Vanessa,
            () => 0,
            (_, _, _) =>
            {
                started++;
                return new TrackingLease();
            },
            () => now,
            () => false,
            () =>
            {
                locatorCalls++;
                if (throwFromLocators)
                    throw new InvalidOperationException("catalog not ready");
                return [new object()];
            }
        );

        // Initial throw backs off for 30s without re-invoking _locators() on every message
        preloader.RefreshForActiveHero();
        Assert.Equal(1, locatorCalls);
        now = 10f;
        preloader.RefreshForActiveHero();
        now = 29f;
        preloader.RefreshForActiveHero();
        Assert.Equal(1, locatorCalls);

        // Retry at 30s throws again and backs off for 60s
        now = 30f;
        preloader.RefreshForActiveHero();
        Assert.Equal(2, locatorCalls);
        now = 89f;
        preloader.RefreshForActiveHero();
        Assert.Equal(2, locatorCalls);

        // Retry at 90s succeeds cleanly
        throwFromLocators = false;
        now = 90f;
        preloader.RefreshForActiveHero();
        Assert.Equal(3, locatorCalls);
        Assert.Equal(1, started);
    }

    [Fact]
    public void Preloader_release_for_memory_pressure_disposes_lease_without_breaking_next_hero_preload()
    {
        var hero = EHero.Vanessa;
        var now = 10f;
        var leases = new List<(string Label, TrackingLease Lease)>();
        var preloader = new IosHeroCardBundlePreloader(
            new InMemoryBppEventBus(),
            () => true,
            () => hero,
            () => 0,
            (label, _, _) =>
            {
                var lease = new TrackingLease();
                leases.Add((label, lease));
                return lease;
            },
            () => now,
            () => false,
            () => [new object()]
        );

        preloader.RefreshForActiveHero();
        Assert.Single(leases);
        Assert.False(leases[0].Lease.Disposed);

        // Memory pressure releases active handle immediately and avoids immediate same-hero thrash
        Assert.True(preloader.ReleaseForMemoryPressure());
        Assert.True(leases[0].Lease.Disposed);
        Assert.False(preloader.ReleaseForMemoryPressure());

        now = 15f;
        preloader.RefreshForActiveHero();
        Assert.Single(leases);

        // Switching to the next hero preloads immediately without waiting for cooldown
        hero = EHero.Mak;
        preloader.RefreshForActiveHero();
        Assert.Equal(2, leases.Count);
        Assert.Equal("card_mak", leases[1].Label);
        Assert.False(leases[1].Lease.Disposed);
    }

    private sealed class TrackingLease : IDisposable
    {
        public bool Disposed { get; private set; }

        public void Dispose() => Disposed = true;
    }
}
