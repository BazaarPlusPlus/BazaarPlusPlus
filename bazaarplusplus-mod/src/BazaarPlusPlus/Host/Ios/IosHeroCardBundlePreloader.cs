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
/// Safe, non-blocking iOS hero card AssetBundle preloader. On run entry, locates the single
/// active hero's <c>card_&lt;hero&gt;_assets_all.bundle</c> <see cref="IAssetBundleResource"/>
/// dependency through Addressables and warms only the bundle file handle asynchronously via
/// <c>ProvideResource&lt;IAssetBundleResource&gt;</c> (<c>AssetBundle.LoadFromFileAsync</c>).
/// Never calls <c>LoadAssetsAsync</c> (which would decode all textures into RAM at once), never
/// blocks any frame, skips when thermal state is Serious or Critical, and releases the handle on
/// run exit or hero switch.
/// </summary>
internal sealed class IosHeroCardBundlePreloader : IBppFeature
{
    private const int ThermalSkipThreshold = 2;

    private readonly IBppEventBus _eventBus;
    private readonly Func<bool> _isEnabled;
    private readonly Func<EHero?> _resolveActiveHero;
    private readonly Func<int> _readThermalState;
    private readonly Func<string, string, IDisposable?> _startPreload;
    private IDisposable? _subscription;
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
        Func<string, string, IDisposable?> startPreload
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
        _subscription ??= _eventBus.Subscribe<RunLifecycleChanged>(OnRunLifecycleChanged);
    }

    public void Stop()
    {
        _subscription?.Dispose();
        _subscription = null;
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
        if (!changed.IsInGameRun)
        {
            ReleaseActiveHandle();
            return;
        }

        if (!_isEnabled())
            return;

        if (_readThermalState() >= ThermalSkipThreshold)
            return;

        var hero = _resolveActiveHero();
        if (
            !hero.HasValue
            || !TryGetHeroCardBundleSpec(hero.Value, out var label, out var bundleToken)
        )
            return;

        if (_activeHero == hero.Value && _activeHandle != null)
            return;

        ReleaseActiveHandle();
        try
        {
            var handle = _startPreload(label, bundleToken);
            if (handle != null)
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

    private static IDisposable? StartAddressablesBundlePreload(string label, string bundleToken)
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
        return new BundleHandleLease(handle);
    }

    private sealed class BundleHandleLease(AsyncOperationHandle<IAssetBundleResource> handle)
        : IDisposable
    {
        private bool _disposed;

        public void Dispose()
        {
            if (_disposed)
                return;
            _disposed = true;
            if (handle.IsValid())
                Addressables.Release(handle);
        }
    }
}
