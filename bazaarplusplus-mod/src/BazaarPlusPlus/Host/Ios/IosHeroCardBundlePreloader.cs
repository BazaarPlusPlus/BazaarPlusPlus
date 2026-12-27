#nullable enable
using BazaarGameShared.Domain.Core.Types;
using BazaarPlusPlus.Core.Events;
using BazaarPlusPlus.Core.Runtime;
using BazaarPlusPlus.GameInterop.Heroes;
using TheBazaar;
using TheBazaar.Utilities;
using UnityEngine.AddressableAssets;
using UnityEngine.AddressableAssets.ResourceLocators;
using UnityEngine.ResourceManagement.AsyncOperations;
using UnityEngine.ResourceManagement.ResourceLocations;
using UnityEngine.ResourceManagement.ResourceProviders;

namespace BazaarPlusPlus.Host.Ios;

/// <summary>
/// Safe, non-blocking iOS hero card AssetBundle preloader. On run entry and whenever hero identity
/// becomes known or changes during a run, locates the single active hero's
/// <c>card_&lt;hero&gt;_assets_all.bundle</c> <see cref="IAssetBundleResource"/> dependency through
/// Addressables and warms only the bundle file handle asynchronously via
/// <c>ProvideResource&lt;IAssetBundleResource&gt;</c> (<c>AssetBundle.LoadFromFileAsync</c>).
/// Never calls <c>LoadAssetsAsync</c> (which would decode all textures into RAM at once), never
/// blocks any frame, always releases mismatched handles before thermal checks, cleans up failed
/// async handles via completion callback, and releases on run exit or stop.
/// </summary>
internal sealed class IosHeroCardBundlePreloader : IBppFeature
{
    private const int ThermalSkipThreshold = 2;
    internal const float MemoryPressureCooldownSeconds = 30f;

    private readonly IBppEventBus _eventBus;
    private readonly Func<bool> _isEnabled;
    private readonly Func<EHero?> _resolveActiveHero;
    private readonly Func<int> _readThermalState;
    private readonly Func<string, string, Action<IDisposable>, IDisposable?> _startPreload;
    private IDisposable? _lifecycleSubscription;
    private IDisposable? _runInitializedSubscription;
    private IDisposable? _messageStreamSubscription;
    private bool _inGameRun;
    private EHero? _activeHero;
    private IDisposable? _activeHandle;
    private readonly Func<float> _now;
    private readonly Func<bool> _lowPower;
    private readonly Func<IEnumerable<object>> _locators;
    private object[]? _blockedCatalog;
    private float _retryAt = float.NegativeInfinity;
    private float _retryDelay = 30f;

    internal IosHeroCardBundlePreloader(IBppEventBus eventBus)
        : this(
            eventBus,
            static () => HostPlatformKey.IsIos,
            ResolveGameActiveHero,
            MobileThermalBridge.GetThermalState,
            StartAddressablesBundlePreload,
            static () => UnityEngine.Time.realtimeSinceStartup,
            static () => MobilePowerSignals.LowPowerMode,
            static () => Addressables.ResourceLocators
        ) { }

    internal IosHeroCardBundlePreloader(
        IBppEventBus eventBus,
        Func<bool> isEnabled,
        Func<EHero?> resolveActiveHero,
        Func<int> readThermalState,
        Func<string, string, Action<IDisposable>, IDisposable?> startPreload,
        Func<float> now,
        Func<bool> lowPower,
        Func<IEnumerable<object>> locators
    )
    {
        _now = now;
        _lowPower = lowPower;
        _locators = locators;
        _eventBus = eventBus ?? throw new ArgumentNullException(nameof(eventBus));
        _isEnabled = isEnabled ?? throw new ArgumentNullException(nameof(isEnabled));
        _resolveActiveHero =
            resolveActiveHero ?? throw new ArgumentNullException(nameof(resolveActiveHero));
        _readThermalState =
            readThermalState ?? throw new ArgumentNullException(nameof(readThermalState));
        _startPreload = startPreload ?? throw new ArgumentNullException(nameof(startPreload));
    }

    public void Start()
    {
        _lifecycleSubscription ??= _eventBus.Subscribe<RunLifecycleChanged>(OnRunLifecycleChanged);
        _runInitializedSubscription ??= _eventBus.Subscribe<RunInitializedObserved>(
            OnRunInitializedObserved
        );
        _messageStreamSubscription ??= _eventBus.Subscribe<RunMessageStreamFrameObserved>(
            OnRunMessageStreamFrameObserved
        );
    }

    public void Stop()
    {
        _lifecycleSubscription?.Dispose();
        _lifecycleSubscription = null;
        _runInitializedSubscription?.Dispose();
        _runInitializedSubscription = null;
        _messageStreamSubscription?.Dispose();
        _messageStreamSubscription = null;
        _inGameRun = false;
        ReleaseActiveHandle();
    }

    internal static bool TryGetHeroCardBundleSpec(
        EHero hero,
        out string label,
        out string bundleToken
    )
    {
        if (hero == EHero.Common)
        {
            label = string.Empty;
            bundleToken = string.Empty;
            return false;
        }

        var canonical = TheDragonsHeroIdentity.ToCanonicalId(hero).ToLowerInvariant();
        if (string.IsNullOrWhiteSpace(canonical))
        {
            label = string.Empty;
            bundleToken = string.Empty;
            return false;
        }

        label = "card_" + canonical;
        bundleToken = label + "_assets_all";
        return true;
    }

    internal static bool TryFindHeroBundleLocation(
        IEnumerable<IResourceLocator>? locators,
        string label,
        string bundleToken,
        out IResourceLocation? bundleLocation
    )
    {
        bundleLocation = null;
        if (
            locators == null
            || string.IsNullOrWhiteSpace(label)
            || string.IsNullOrWhiteSpace(bundleToken)
        )
            return false;

        foreach (var locator in locators)
        {
            if (locator == null || !locator.Locate(label, typeof(object), out var locations))
                continue;
            if (locations == null)
                continue;

            for (var i = 0; i < locations.Count; i++)
            {
                var location = locations[i];
                if (IsMatchingHeroBundle(location, bundleToken))
                {
                    bundleLocation = location;
                    return true;
                }

                if (location == null || !location.HasDependencies || location.Dependencies == null)
                    continue;
                for (var j = 0; j < location.Dependencies.Count; j++)
                {
                    var dependency = location.Dependencies[j];
                    if (IsMatchingHeroBundle(dependency, bundleToken))
                    {
                        bundleLocation = dependency;
                        return true;
                    }
                }
            }
        }

        return false;
    }

    internal static bool IsMatchingHeroBundleId(string? internalId, string bundleToken) =>
        !string.IsNullOrEmpty(internalId)
        && !string.IsNullOrEmpty(bundleToken)
        && internalId.IndexOf(bundleToken, StringComparison.OrdinalIgnoreCase) >= 0;

    private static bool IsMatchingHeroBundle(IResourceLocation? location, string bundleToken) =>
        location != null
        && location.ResourceType == typeof(IAssetBundleResource)
        && IsMatchingHeroBundleId(location.InternalId, bundleToken);

    private void OnRunLifecycleChanged(RunLifecycleChanged changed)
    {
        _inGameRun = changed.IsInGameRun;
        if (!_inGameRun)
        {
            ReleaseActiveHandle();
            return;
        }

        RefreshForActiveHero();
    }

    private void OnRunInitializedObserved(RunInitializedObserved _)
    {
        if (!_inGameRun)
            return;

        RefreshForActiveHero();
    }

    private void OnRunMessageStreamFrameObserved(RunMessageStreamFrameObserved _)
    {
        if (!_inGameRun)
            return;

        RefreshForActiveHero();
    }

    internal void RefreshForActiveHero()
    {
        if (!_isEnabled())
        {
            ReleaseActiveHandle();
            return;
        }

        var hero = _resolveActiveHero();
        if (_activeHero != hero)
        {
            // Release the previous hero even when power limits prevent starting a new load.
            ReleaseActiveHandle();
            _activeHero = hero;
        }
        if (!hero.HasValue || _activeHandle != null || _lowPower())
            return;

        try
        {
            if (_blockedCatalog == null)
            {
                if (_now() < _retryAt)
                    return;
            }
            else if (!_blockedCatalog.SequenceEqual(_locators()))
            {
                // Addressables replaces resource locators on catalog updates. Compare identities
                // without looking up labels or traversing bundle dependencies on every message.
                ResetRetry();
            }
            else if (_now() < _retryAt)
            {
                return;
            }
            if (
                _readThermalState() >= ThermalSkipThreshold
                || !TryGetHeroCardBundleSpec(hero.Value, out var label, out var bundleToken)
            )
                return;

            _blockedCatalog = _locators().ToArray();
            IDisposable? failedDuringStart = null;
            var handle = _startPreload(
                label,
                bundleToken,
                failed =>
                {
                    failedDuringStart = failed;
                    OnPreloadFailed(failed);
                }
            );
            if (failedDuringStart != null)
                BackOff();
            else if (handle == null)
                _retryAt = float.PositiveInfinity; // Missing until hero or catalog changes.
            else
                _activeHandle = handle;
        }
        catch (Exception)
        {
            _blockedCatalog = null;
            BackOff();
        }
    }

    internal bool ReleaseForMemoryPressure()
    {
        var handle = _activeHandle;
        _activeHandle = null;
        _blockedCatalog = null;
        _retryAt = _now() + MemoryPressureCooldownSeconds;
        _retryDelay = 30f;
        if (handle == null)
            return false;
        try
        {
            handle.Dispose();
        }
        catch (Exception) { }
        return true;
    }

    private void BackOff()
    {
        _retryAt = _now() + _retryDelay;
        _retryDelay = Math.Min(120f, _retryDelay * 2);
    }

    private void ResetRetry()
    {
        _blockedCatalog = null;
        _retryAt = float.NegativeInfinity;
        _retryDelay = 30f;
    }

    private void OnPreloadFailed(IDisposable failedHandle)
    {
        if (ReferenceEquals(_activeHandle, failedHandle))
        {
            _activeHandle = null;
            BackOff();
        }

        try
        {
            failedHandle.Dispose();
        }
        catch (Exception) { }
    }

    private void ReleaseActiveHandle()
    {
        ResetRetry();
        var handle = _activeHandle;
        _activeHandle = null;
        _activeHero = null;
        try
        {
            handle?.Dispose();
        }
        catch (Exception) { }
    }

    private static EHero? ResolveGameActiveHero()
    {
        var runHero = Data.Run?.Player?.Hero;
        if (runHero.HasValue && runHero.Value != EHero.Common)
            return runHero.Value;
        var selected = Data.SelectedHero;
        return selected != EHero.Common ? selected : null;
    }

    private static IDisposable? StartAddressablesBundlePreload(
        string label,
        string bundleToken,
        Action<IDisposable> onFailed
    )
    {
        if (
            !TryFindHeroBundleLocation(
                Addressables.ResourceLocators,
                label,
                bundleToken,
                out var bundleLocation
            )
            || bundleLocation == null
        )
            return null;

        var handle = Addressables.ResourceManager.ProvideResource<IAssetBundleResource>(
            bundleLocation
        );
        var lease = new BundleHandleLease(handle, onFailed);
        if (handle.IsDone && handle.Status != AsyncOperationStatus.Succeeded)
            onFailed(lease);
        return lease;
    }

    private sealed class BundleHandleLease : IDisposable
    {
        private readonly AsyncOperationHandle<IAssetBundleResource> _handle;
        private readonly Action<IDisposable> _onFailed;
        private int _disposed;

        internal BundleHandleLease(
            AsyncOperationHandle<IAssetBundleResource> handle,
            Action<IDisposable> onFailed
        )
        {
            _handle = handle;
            _onFailed = onFailed;
            if (!_handle.IsDone)
                _handle.Completed += OnCompleted;
        }

        private void OnCompleted(AsyncOperationHandle<IAssetBundleResource> completed)
        {
            completed.Completed -= OnCompleted;
            if (Volatile.Read(ref _disposed) != 0)
                return;
            if (completed.Status != AsyncOperationStatus.Succeeded)
                _onFailed(this);
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
                return;
            if (_handle.IsValid())
            {
                _handle.Completed -= OnCompleted;
                Addressables.Release(_handle);
            }
        }
    }
}
