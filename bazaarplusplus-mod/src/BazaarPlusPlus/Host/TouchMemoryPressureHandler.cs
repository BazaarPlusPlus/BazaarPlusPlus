#nullable enable
using System.Reflection;
using BazaarPlusPlus.Core.Events;
using BazaarPlusPlus.Game.CollectionPanel;
using BazaarPlusPlus.Host.Ios;
using BazaarPlusPlus.Infrastructure;
using BazaarPlusPlus.Infrastructure.Logging;
using TheBazaar;
using UnityEngine;

namespace BazaarPlusPlus.Host;

/// <summary>
/// Subscribes to <c>Application.lowMemory</c> (and optionally <see cref="RunLifecycleChanged"/>) on
/// mobile/iOS and releases speculative, reconstructable caches immediately while rate-limiting
/// <see cref="Resources.UnloadUnusedAssets"/> outside active combat/replay.
/// </summary>
internal sealed class TouchMemoryPressureHandler : IDisposable
{
    internal const float UnloadCooldownSeconds = 30f;

    // Krafs.Publicizer exposes both the event and backing field for Application.lowMemory, making
    // C# +=/-= ambiguous (CS0229); invoke the event accessors through EventInfo instead.
    private static readonly EventInfo? LowMemoryEvent = typeof(Application).GetEvent(
        "lowMemory",
        BindingFlags.Public | BindingFlags.Static
    );

    private readonly Action<Application.LowMemoryCallback> _unsubscribe;
    private readonly Application.LowMemoryCallback _callback;
    private readonly IDisposable? _runLifecycleSubscription;
    private readonly Func<bool> _releaseHeroBundle;
    private readonly Func<bool> _releaseCollectionCache;
    private readonly Func<bool> _isInCombatOrReplay;
    private readonly Func<float> _now;
    private readonly Action _unloadUnusedAssets;
    private float _nextUnloadAt = float.NegativeInfinity;
    private bool _wasInGameRun;
    private bool _disposed;

    internal TouchMemoryPressureHandler(
        IosHeroCardBundlePreloader? heroBundlePreloader,
        IBppEventBus? eventBus = null
    )
        : this(
            SubscribeApplicationLowMemory,
            UnsubscribeApplicationLowMemory,
            () => heroBundlePreloader?.ReleaseForMemoryPressure() == true,
            CollectionPanelMount.ReleaseClosedCacheForMemoryPressure,
            static () => MobilePowerSignals.IsPlayingCombatOrReplay(AppState.CurrentState),
            static () => Time.realtimeSinceStartup,
            static () => Resources.UnloadUnusedAssets(),
            eventBus
        ) { }

    internal static void SubscribeApplicationLowMemory(Application.LowMemoryCallback handler) =>
        LowMemoryEvent?.AddEventHandler(null, handler);

    internal static void UnsubscribeApplicationLowMemory(Application.LowMemoryCallback handler) =>
        LowMemoryEvent?.RemoveEventHandler(null, handler);

    internal TouchMemoryPressureHandler(
        Action<Application.LowMemoryCallback> subscribe,
        Action<Application.LowMemoryCallback> unsubscribe,
        Func<bool> releaseHeroBundle,
        Func<bool> releaseCollectionCache,
        Func<bool> isInCombatOrReplay,
        Func<float> now,
        Action unloadUnusedAssets,
        IBppEventBus? eventBus = null
    )
    {
        if (subscribe == null)
            throw new ArgumentNullException(nameof(subscribe));
        _unsubscribe = unsubscribe ?? throw new ArgumentNullException(nameof(unsubscribe));
        _releaseHeroBundle =
            releaseHeroBundle ?? throw new ArgumentNullException(nameof(releaseHeroBundle));
        _releaseCollectionCache =
            releaseCollectionCache
            ?? throw new ArgumentNullException(nameof(releaseCollectionCache));
        _isInCombatOrReplay =
            isInCombatOrReplay ?? throw new ArgumentNullException(nameof(isInCombatOrReplay));
        _now = now ?? throw new ArgumentNullException(nameof(now));
        _unloadUnusedAssets =
            unloadUnusedAssets ?? throw new ArgumentNullException(nameof(unloadUnusedAssets));
        _callback = OnLowMemory;
        subscribe(_callback);
        _runLifecycleSubscription = eventBus?.Subscribe<RunLifecycleChanged>(OnRunLifecycleChanged);
    }

    internal void OnRunLifecycleChanged(RunLifecycleChanged changed)
    {
        if (_disposed || changed == null)
            return;

        if (changed.IsInGameRun)
        {
            _wasInGameRun = true;
            return;
        }

        if (!_wasInGameRun)
            return;

        _wasInGameRun = false;
        var collectionCacheReleased = TryInvoke(_releaseCollectionCache, fallback: false);
        var unloadOutcome = TryUnloadUnusedAssets();

        BppLog.InfoEvent(
            new BppLogEvent(BppLogFeatureScope.Touch, "touch.memory.run_exit"),
            ("collection_cache_released", collectionCacheReleased),
            ("unload_unused", unloadOutcome)
        );
    }

    internal void OnLowMemory()
    {
        if (_disposed)
            return;

        var heroBundleReleased = TryInvoke(_releaseHeroBundle, fallback: false);
        var collectionCacheReleased = TryInvoke(_releaseCollectionCache, fallback: false);
        var unloadOutcome = TryUnloadUnusedAssets();

        BppLog.InfoEvent(
            new BppLogEvent(BppLogFeatureScope.Touch, "touch.memory.low"),
            ("hero_bundle_released", heroBundleReleased),
            ("collection_cache_released", collectionCacheReleased),
            ("unload_unused", unloadOutcome)
        );
    }

    private string TryUnloadUnusedAssets()
    {
        var inCombatOrReplay = TryInvoke(_isInCombatOrReplay, fallback: true);
        if (inCombatOrReplay)
            return "skipped_combat";

        var now = _now();
        if (now < _nextUnloadAt)
            return "rate_limited";

        _nextUnloadAt = now + UnloadCooldownSeconds;
        try
        {
            _unloadUnusedAssets();
            return "invoked";
        }
        catch (Exception)
        {
            return "failed";
        }
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        try
        {
            _runLifecycleSubscription?.Dispose();
        }
        catch (Exception) { }
        try
        {
            _unsubscribe(_callback);
        }
        catch (Exception) { }
    }

    private static bool TryInvoke(Func<bool> action, bool fallback)
    {
        try
        {
            return action();
        }
        catch (Exception)
        {
            return fallback;
        }
    }
}
