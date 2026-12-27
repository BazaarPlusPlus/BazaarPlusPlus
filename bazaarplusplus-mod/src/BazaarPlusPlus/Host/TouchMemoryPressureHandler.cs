#nullable enable
using System.Reflection;
using BazaarPlusPlus.Game.CollectionPanel;
using BazaarPlusPlus.Host.Ios;
using BazaarPlusPlus.Infrastructure;
using BazaarPlusPlus.Infrastructure.Logging;
using TheBazaar;
using UnityEngine;

namespace BazaarPlusPlus.Host;

/// <summary>
/// Subscribes to <c>Application.lowMemory</c> on mobile/iOS and releases speculative,
/// reconstructable caches immediately while rate-limiting <see cref="Resources.UnloadUnusedAssets"/>
/// outside active combat/replay.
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
    private readonly Func<bool> _releaseHeroBundle;
    private readonly Func<bool> _releaseCollectionCache;
    private readonly Func<bool> _isInCombatOrReplay;
    private readonly Func<float> _now;
    private readonly Action _unloadUnusedAssets;
    private float _nextUnloadAt = float.NegativeInfinity;
    private bool _disposed;

    internal TouchMemoryPressureHandler(IosHeroCardBundlePreloader? heroBundlePreloader)
        : this(
            SubscribeApplicationLowMemory,
            UnsubscribeApplicationLowMemory,
            () => heroBundlePreloader?.ReleaseForMemoryPressure() == true,
            CollectionPanelMount.ReleaseClosedCacheForMemoryPressure,
            static () => MobilePowerSignals.IsPlayingCombatOrReplay(AppState.CurrentState),
            static () => Time.realtimeSinceStartup,
            static () => Resources.UnloadUnusedAssets()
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
        Action unloadUnusedAssets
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
    }

    internal void OnLowMemory()
    {
        if (_disposed)
            return;

        var heroBundleReleased = TryInvoke(_releaseHeroBundle, fallback: false);
        var collectionCacheReleased = TryInvoke(_releaseCollectionCache, fallback: false);
        var inCombatOrReplay = TryInvoke(_isInCombatOrReplay, fallback: true);

        string unloadOutcome;
        if (inCombatOrReplay)
        {
            unloadOutcome = "skipped_combat";
        }
        else
        {
            var now = _now();
            if (now >= _nextUnloadAt)
            {
                _nextUnloadAt = now + UnloadCooldownSeconds;
                try
                {
                    _unloadUnusedAssets();
                    unloadOutcome = "invoked";
                }
                catch (Exception)
                {
                    unloadOutcome = "failed";
                }
            }
            else
            {
                unloadOutcome = "rate_limited";
            }
        }

        BppLog.InfoEvent(
            new BppLogEvent(BppLogFeatureScope.Touch, "touch.memory.low"),
            ("hero_bundle_released", heroBundleReleased),
            ("collection_cache_released", collectionCacheReleased),
            ("unload_unused", unloadOutcome)
        );
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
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
