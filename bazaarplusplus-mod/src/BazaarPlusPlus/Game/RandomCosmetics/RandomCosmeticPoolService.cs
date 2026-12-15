#nullable enable
using BazaarGameShared;
using BazaarGameShared.Domain.Core.Types;
using BazaarGameShared.TempoNet.Models;
using BazaarPlusPlus.GameInterop;
using BazaarPlusPlus.GameInterop.RandomCosmetics;
using BazaarPlusPlus.Infrastructure;
using BazaarPlusPlus.Infrastructure.Logging;
using TheBazaar;
using TheBazaar.AppFramework;
using UnityEngine;

namespace BazaarPlusPlus.Game.RandomCosmetics;

internal enum RandomCosmeticPoolOperation
{
    ApplyLoadout,
    KeepRandomize,
    EditPool,
    RefreshList,
    ShowPool,
    LoadPool,
}

// The game's per-hero Randomize preference is authoritative because the category UI can reset the toggle.
internal sealed class RandomCosmeticPoolService
{
    // The categories CollectionManager.GetRandomizedLoadout and BazaarSdk.RandomiseLoadout draw.
    // Neither sets a toy, and the loadout has no toy category.
    private static readonly BazaarInventoryTypes.ECollectionType[] PoolCategories =
    [
        BazaarInventoryTypes.ECollectionType.HeroSkins,
        BazaarInventoryTypes.ECollectionType.Boards,
        BazaarInventoryTypes.ECollectionType.Carpets,
        BazaarInventoryTypes.ECollectionType.CardBacks,
        BazaarInventoryTypes.ECollectionType.Album,
        BazaarInventoryTypes.ECollectionType.Stash,
        BazaarInventoryTypes.ECollectionType.Bank,
    ];

    private readonly Dictionary<string, IReadOnlyList<string>?> _saved = new(
        StringComparer.Ordinal
    );
    private readonly Func<
        BazaarInventoryTypes.ECollectionType,
        EHero,
        IReadOnlyList<string>?
    >? _excludedOverride;
    private readonly Func<int, int> _nextRandom;

    public RandomCosmeticPoolService()
    {
        var random = new System.Random();
        _nextRandom = random.Next;
    }

    internal RandomCosmeticPoolService(
        Func<BazaarInventoryTypes.ECollectionType, EHero, IReadOnlyList<string>?> excludedOverride,
        Func<int, int> nextRandom
    )
    {
        _excludedOverride =
            excludedOverride ?? throw new ArgumentNullException(nameof(excludedOverride));
        _nextRandom = nextRandom ?? throw new ArgumentNullException(nameof(nextRandom));
    }

    private static bool IsPoolCategory(BazaarInventoryTypes.ECollectionType category) =>
        Array.IndexOf(PoolCategories, category) >= 0;

    // Opening a category resets the native toggle, so move it off silently before that assignment can change the preference.
    internal bool HoldRandomize(CosmeticsPanelController panel)
    {
        var toggle = panel._randomizeToggle;
        if (toggle == null || !toggle.isOn)
            return false;
        toggle.SetIsOnWithoutNotify(false);
        return true;
    }

    internal void ReleaseRandomize(CosmeticsPanelController panel) =>
        panel._randomizeToggle?.SetIsOnWithoutNotify(true);

    // On staging, turning Randomize on clears _lastSelectedType and emits LoadoutTypeChanged(Invalid),
    // which closes the cosmetic list even when LoadoutPopupController.OnRandomizeToggled is skipped.
    internal BazaarInventoryTypes.ECollectionType HoldSelectedCategory(
        CosmeticsPanelController panel
    )
    {
        var selected = panel._lastSelectedType;
        if (selected == BazaarInventoryTypes.ECollectionType.Invalid)
            return BazaarInventoryTypes.ECollectionType.Invalid;
        panel._lastSelectedType = BazaarInventoryTypes.ECollectionType.Invalid;
        return selected;
    }

    internal void ReleaseSelectedCategory(
        CosmeticsPanelController panel,
        BazaarInventoryTypes.ECollectionType selected
    )
    {
        if (selected != BazaarInventoryTypes.ECollectionType.Invalid)
            panel._lastSelectedType = selected;
    }

    internal void RefreshPanel(CosmeticsPanelController panel) =>
        RefreshList(panel._cosmeticsListManager);

    // The Profile skin list reuses the loadout list type but must keep its native click behavior.
    internal bool EditPool(CosmeticsListManager list, EquipableItem item)
    {
        var category = item.itemData.CollectionType;
        var collection = Services.Get<CollectionManager>();
        if (
            collection == null
            || !IsPoolCategory(category)
            || !IsLoadoutList(list)
            || !collection.GetRandomizeLoadout(item.hero)
        )
            return false;

        if (!item.itemData.IsDefault)
            Toggle(collection, category, item.hero, item.itemData.CollectionItemID);
        RefreshList(list);
        return true;
    }

    internal void RefreshList(CosmeticsListManager? list)
    {
        var collection = Services.Get<CollectionManager>();
        if (
            list == null
            || collection == null
            || list._cosmeticsContent == null
            || !IsLoadoutList(list)
        )
            return;

        var pools =
            new Dictionary<(BazaarInventoryTypes.ECollectionType, EHero), RandomCosmeticPool>();
        foreach (var item in list._cosmeticsContent.GetComponentsInChildren<CosmeticItem>(true))
        {
            var cosmetic = item._equipableItem;
            var category = cosmetic.itemData.CollectionType;
            if (!IsPoolCategory(category))
                continue;

            var key = (category, cosmetic.hero);
            if (!pools.TryGetValue(key, out var pool))
                pools[key] = pool = Resolve(collection, category, cosmetic.hero);
            var poolMode = collection.GetRandomizeLoadout(cosmetic.hero);
            var state =
                item.GetComponent<RandomCosmeticPoolItem>()
                ?? item.gameObject.AddComponent<RandomCosmeticPoolItem>();
            state.Set(
                poolMode,
                !cosmetic.itemData.IsDefault && pool.Contains(cosmetic.itemData.CollectionItemID)
            );
            item.SetEquipState(poolMode ? state.IsMember : item == list._lastEquippedItem);
        }
    }

    // Staging FetchCosmetics awaits GetLoadoutChoices asynchronously, so items are populated via
    // CosmeticItem.SetData after FetchCosmetics's Harmony postfix has already run.
    internal void RefreshItem(CosmeticItem? item, bool isEquipped)
    {
        if (item == null || !IsLoadoutList(item))
            return;

        var cosmetic = item._equipableItem;
        var category = cosmetic.itemData.CollectionType;
        if (!IsPoolCategory(category))
            return;

        if (!Services.TryGet<CollectionManager>(out var collection) || collection == null)
            return;

        var poolMode = collection.GetRandomizeLoadout(cosmetic.hero);
        var pool = Resolve(collection, category, cosmetic.hero);
        var existingState = item.GetComponent<RandomCosmeticPoolItem>();
        var wasPoolMode = existingState != null && existingState.PoolMode;
        var state = existingState ?? item.gameObject.AddComponent<RandomCosmeticPoolItem>();
        state.Set(
            poolMode,
            !cosmetic.itemData.IsDefault && pool.Contains(cosmetic.itemData.CollectionItemID)
        );
        if (poolMode || wasPoolMode)
            item.SetEquipState(poolMode ? state.IsMember : isEquipped);
    }

    internal void ResolveSelected(CosmeticItem item, ref bool selected)
    {
        var state = item.GetComponent<RandomCosmeticPoolItem>();
        if (state != null && state.PoolMode)
            selected = state.IsMember;
    }

    // Native hover drops every other item's selected look until pointer exit, which hides pool membership.
    internal bool KeepPoolLook(CosmeticButtonBase button, CosmeticButtonBase hovered) =>
        button is CosmeticItem
        && button != hovered
        && button.GetComponent<RandomCosmeticPoolItem>() is { PoolMode: true, IsMember: true };

    private static bool IsLoadoutList(Component component) =>
        component.GetComponentInParent<LoadoutPopupController>(includeInactive: true) != null;

    internal RandomCosmeticPool Resolve(
        CollectionManager collection,
        BazaarInventoryTypes.ECollectionType category,
        EHero hero
    )
    {
        return RandomCosmeticPool.Create(
            NativeRandomCosmeticInterop.ReadOwnedCosmeticIds(collection, category, hero),
            Load(category, hero)
        );
    }

    internal bool CanReadCollection => NativeRandomCosmeticInterop.CanReadCollection;

    internal bool Toggle(
        CollectionManager collection,
        BazaarInventoryTypes.ECollectionType category,
        EHero hero,
        string? cosmeticId
    )
    {
        var next = Resolve(collection, category, hero).Toggle(cosmeticId);
        if (next == null)
            return false;

        var key = Key(category, hero);
        if (next.Count == 0)
            PlayerPrefs.DeleteKey(key);
        else
            PlayerPrefs.SetString(key, RandomCosmeticPoolPrefs.Serialize(next));
        PlayerPrefs.Save();
        _saved[key] = next.Count == 0 ? null : next;
        return true;
    }

    internal void ApplyTo(CollectionManager collection, EHero hero, EquipLoadoutRequest request)
    {
        foreach (var category in PoolCategories)
        {
            try
            {
                var pick = Resolve(collection, category, hero).Pick(_nextRandom);
                if (pick != null)
                    Assign(request, category, pick);
            }
            catch (Exception ex)
            {
                Report(RandomCosmeticPoolOperation.ApplyLoadout, ex);
            }
        }
    }

    internal bool ApplyToSdk(object? sdk, object? sdkHero, object? loadoutResult) =>
        NativeRandomCosmeticInterop.ApplySdkLoadout(
            sdk,
            sdkHero,
            loadoutResult,
            PoolCategories,
            (category, hero, candidates) =>
                RandomCosmeticPool.Create(candidates, Load(category, hero)).Pick(_nextRandom),
            ex => Report(RandomCosmeticPoolOperation.ApplyLoadout, ex)
        );

    internal void Report(RandomCosmeticPoolOperation operation, Exception exception) =>
        BppLog.WarnEvent(
            new BppLogEvent(
                BppLogFeatureScope.Lobby,
                "lobby.random_cosmetic_pool.degraded",
                storm: ["operation"]
            ),
            exception,
            ("operation", operation)
        );

    private IReadOnlyList<string>? Load(BazaarInventoryTypes.ECollectionType category, EHero hero)
    {
        if (_excludedOverride != null)
            return _excludedOverride(category, hero);

        var key = Key(category, hero);
        if (_saved.TryGetValue(key, out var cached))
            return cached;

        var raw = PlayerPrefs.HasKey(key) ? PlayerPrefs.GetString(key, string.Empty) : null;
        var saved = RandomCosmeticPoolPrefs.TryParse(raw);
        if (raw != null && saved == null)
            Report(
                RandomCosmeticPoolOperation.LoadPool,
                new FormatException("The saved Random Cosmetic Pool is unreadable.")
            );
        _saved[key] = saved;
        return saved;
    }

    private static string Key(BazaarInventoryTypes.ECollectionType category, EHero hero) =>
        RandomCosmeticPoolPrefs.BuildKey(category.ToString(), hero.ToString(), AccountScope());

    private static string? AccountScope()
    {
        var accountId = BppClientCacheBridge.TryGetProfileAccountId();
        return string.IsNullOrWhiteSpace(accountId)
            ? BppClientCacheBridge.TryGetProfileUsername()
            : accountId;
    }

    private static void Assign(
        EquipLoadoutRequest request,
        BazaarInventoryTypes.ECollectionType category,
        string cosmeticId
    )
    {
        switch (category)
        {
            case BazaarInventoryTypes.ECollectionType.HeroSkins:
                request.heroSkinId = cosmeticId;
                break;
            case BazaarInventoryTypes.ECollectionType.Boards:
                request.boardId = cosmeticId;
                break;
            case BazaarInventoryTypes.ECollectionType.Carpets:
                request.carpetId = cosmeticId;
                break;
            case BazaarInventoryTypes.ECollectionType.CardBacks:
                request.cardBackId = cosmeticId;
                break;
            case BazaarInventoryTypes.ECollectionType.Album:
                request.albumId = cosmeticId;
                break;
            case BazaarInventoryTypes.ECollectionType.Stash:
                request.stashId = cosmeticId;
                break;
            case BazaarInventoryTypes.ECollectionType.Bank:
                request.bankId = cosmeticId;
                break;
        }
    }
}
