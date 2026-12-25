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

    internal IosHeroCardBundlePreloader(IBppEventBus eventBus)
        : this(
            eventBus,
            static () => HostPlatformKey.IsIos,
            ResolveGameActiveHero,
            MobileThermalBridge.GetThermalState,
            StartAddressablesBundlePreload
        ) { }

    internal IosHeroCardBundlePreloader(
        IBppEventBus eventBus,
        Func<bool> isEnabled,
        Func<EHero?> resolveActiveHero,
        Func<int> readThermalState,
        Func<string, string, Action<IDisposable>, IDisposable?> startPreload
    )
    {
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
        if (
            !hero.HasValue
            || !TryGetHeroCardBundleSpec(hero.Value, out var label, out var bundleToken)
        )
        {
            ReleaseActiveHandle();
            return;
        }

        if (_activeHero == hero.Value && _activeHandle != null)
            return;

        // Release any stale handle for a different hero BEFORE checking thermal state so a hero
        // switch under Serious/Critical thermals never keeps the old hero's bundle pinned.
        ReleaseActiveHandle();

        if (_readThermalState() >= ThermalSkipThreshold)
            return;

        try
        {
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
            if (handle != null && !ReferenceEquals(handle, failedDuringStart))
            {
                _activeHero = hero.Value;
                _activeHandle = handle;
            }
        }
        catch (Exception)
        {
            ReleaseActiveHandle();
        }
    }

    private void OnPreloadFailed(IDisposable failedHandle)
    {
        if (ReferenceEquals(_activeHandle, failedHandle))
        {
            _activeHandle = null;
            _activeHero = null;
        }

        try
        {
            failedHandle.Dispose();
        }
        catch (Exception) { }
    }

    private void ReleaseActiveHandle()
    {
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
        if (handle.IsDone && handle.Status != AsyncOperationStatus.Succeeded)
        {
            if (handle.IsValid())
                Addressables.Release(handle);
            return null;
        }

        return new BundleHandleLease(handle, onFailed);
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
