#nullable enable
using BazaarPlusPlus.Mobile.Collection;

namespace BazaarPlusPlus.Game.CollectionPanel.Data;

/// <summary>
/// The Mono host's <see cref="ICollectionCardCatalog"/> for the touch Collection (ADR-0025
/// decision 4), over the desktop's <see cref="CollectionCatalog"/>: the open panel steps it at the
/// shared waiting budget. Background slices check the clock after each template.
/// </summary>
internal sealed class DesktopCollectionCardCatalog(CollectionCatalog catalog)
    : ICollectionCardCatalog
{
    private const float WarmFrameBudgetMs = 0.5f;

    public bool IsBuilding =>
        _catalog.WarmupStatus
            is not (
                CollectionCatalogWarmupStatus.Ready
                or CollectionCatalogWarmupStatus.Unavailable
            );

    private readonly CollectionCatalog _catalog =
        catalog ?? throw new ArgumentNullException(nameof(catalog));

    public IReadOnlyList<CollectionCardVm>? Cached =>
        _catalog.TryGetCached(out var built) ? built.Cards : null;

    public CollectionCardCatalogStatus Advance() =>
        _catalog.AdvanceBuild((float)CollectionCardCatalogBudget.WaitingFrameBudgetMs, out _) switch
        {
            CollectionCatalogWarmupStatus.Ready => CollectionCardCatalogStatus.Ready,
            CollectionCatalogWarmupStatus.Unavailable => CollectionCardCatalogStatus.Unavailable,
            _ => CollectionCardCatalogStatus.Building,
        };

    // The desktop catalog builds again by itself once the game swaps its static data; the same
    // data would fail the same way.
    public void RetryIfUnavailable() { }

    /// <summary>Main thread, each frame the panel is closed: a small slice of the build.</summary>
    public void Warm() => _catalog.AdvanceBuild(WarmFrameBudgetMs, out _, minimumTemplates: 1);

    /// <summary>The Chinese mode changed: the labels are built again on the next open.</summary>
    public void InvalidateForLocale() =>
        _catalog.InvalidateCache(CollectionPanelLogReasonCode.LocaleChange);

    /// <summary>Releases speculative closed-panel catalog caches under OS memory pressure.</summary>
    public bool ReleaseForMemoryPressure()
    {
        if (!_catalog.HasCachedOrPendingWork)
            return false;
        _catalog.InvalidateCache(CollectionPanelLogReasonCode.MemoryPressure);
        return true;
    }
}
