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
    private readonly Func<string, string?> _readPref;
    private readonly Action<string, string?> _writePref;
    private readonly Func<int, int> _nextRandom;
    private ItemRefreshPoolCache? _itemRefreshCache;

    public RandomCosmeticPoolService()
    {
        var random = new System.Random();
        _nextRandom = random.Next;
        _readPref = key =>
            PlayerPrefs.HasKey(key) ? PlayerPrefs.GetString(key, string.Empty) : null;
        _writePref = (key, value) =>
        {
            if (value == null)
                PlayerPrefs.DeleteKey(key);
            else
                PlayerPrefs.SetString(key, value);
            PlayerPrefs.Save();
        };
    }

    internal RandomCosmeticPoolService(
        Func<string, string?> readPref,
        Action<string, string?> writePref,
        Func<int, int> nextRandom
    )
    {
        _readPref = readPref ?? throw new ArgumentNullException(nameof(readPref));
        _writePref = writePref ?? throw new ArgumentNullException(nameof(writePref));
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

        return ExecutePoolEdit(() =>
        {
            if (!item.itemData.IsDefault)
                Toggle(collection, category, item.hero, item.itemData.CollectionItemID);
            RefreshList(list);
        });
    }

    // Once a click is identified as a Pool Mode edit, failures must never fall back to native equip.
    internal bool ExecutePoolEdit(Action applyEdit)
    {
        try
        {
            applyEdit();
        }
        catch (Exception ex)
        {
            Report(RandomCosmeticPoolOperation.EditPool, ex);
        }
        return true;
    }

    internal void RefreshList(CosmeticsListManager? list)
    {
        _itemRefreshCache = null;
        var collection = Services.Get<CollectionManager>();
        if (
            list == null
            || collection == null
            || list._cosmeticsContent == null
            || !IsLoadoutList(list)
        )
            return;

        var memberSets =
            new Dictionary<(BazaarInventoryTypes.ECollectionType, EHero), HashSet<string>>();
        foreach (var item in list._cosmeticsContent.GetComponentsInChildren<CosmeticItem>(true))
        {
            var cosmetic = item._equipableItem;
            var category = cosmetic.itemData.CollectionType;
            if (!IsPoolCategory(category))
                continue;

            var poolMode = collection.GetRandomizeLoadout(cosmetic.hero);
            var isMember = false;
            if (poolMode && !cosmetic.itemData.IsDefault)
            {
                var key = (category, cosmetic.hero);
                if (!memberSets.TryGetValue(key, out var members))
                {
                    members = new HashSet<string>(
                        Resolve(collection, category, cosmetic.hero).Members,
                        StringComparer.Ordinal
                    );
                    memberSets[key] = members;
                }
                isMember =
                    cosmetic.itemData.CollectionItemID != null
                    && members.Contains(cosmetic.itemData.CollectionItemID);
            }

            var state =
                item.GetComponent<RandomCosmeticPoolItem>()
                ?? item.gameObject.AddComponent<RandomCosmeticPoolItem>();
            state.Set(poolMode, isMember);
            item.SetEquipState(poolMode ? state.IsMember : item == list._lastEquippedItem);
        }
    }

    // Staging FetchCosmetics awaits GetLoadoutChoices asynchronously, so items are populated via
    // CosmeticItem.SetData after FetchCosmetics's Harmony postfix has already run.
    internal void RefreshItem(CosmeticItem? item, bool isEquipped)
    {
        if (!NativeRandomCosmeticInterop.UsesSdkLoadout || item == null || !IsLoadoutList(item))
            return;

        var cosmetic = item._equipableItem;
        var category = cosmetic.itemData.CollectionType;
        if (!IsPoolCategory(category))
            return;

        if (!Services.TryGet<CollectionManager>(out var collection) || collection == null)
            return;

        var poolMode = collection.GetRandomizeLoadout(cosmetic.hero);
        var existingState = item.GetComponent<RandomCosmeticPoolItem>();
        var list = poolMode
            ? item.GetComponentInParent<CosmeticsListManager>(includeInactive: true)
            : null;
        var decision = DecideItemRefresh(
            usesSdkLoadout: true,
            isPoolCategory: true,
            poolMode,
            wasPoolMode: existingState != null && existingState.PoolMode,
            hasExistingState: existingState != null,
            isDefault: cosmetic.itemData.IsDefault,
            isEquipped,
            () =>
            {
                var members = ResolveCachedItemRefreshMembers(
                    list,
                    collection,
                    category,
                    cosmetic.hero
                );
                return cosmetic.itemData.CollectionItemID != null
                    && members.Contains(cosmetic.itemData.CollectionItemID);
            }
        );

        if (!decision.ShouldTouchState)
            return;

        var state = existingState ?? item.gameObject.AddComponent<RandomCosmeticPoolItem>();
        state.Set(decision.NextPoolMode, decision.NextIsMember);
        if (decision.ShouldSetEquipState)
            item.SetEquipState(decision.NextEquipState);
    }

    internal static ItemRefreshDecision DecideItemRefresh(
        bool usesSdkLoadout,
        bool isPoolCategory,
        bool poolMode,
        bool wasPoolMode,
        bool hasExistingState,
        bool isDefault,
        bool isEquipped,
        Func<bool> isMemberInPool
    )
    {
        if (!usesSdkLoadout || !isPoolCategory)
            return default;

        if (!poolMode)
        {
            return hasExistingState
                ? new ItemRefreshDecision(
                    shouldTouchState: true,
                    nextPoolMode: false,
                    nextIsMember: false,
                    shouldSetEquipState: wasPoolMode,
                    nextEquipState: isEquipped
                )
                : default;
        }

        var isMember = !isDefault && isMemberInPool();
        return new ItemRefreshDecision(
            shouldTouchState: true,
            nextPoolMode: true,
            nextIsMember: isMember,
            shouldSetEquipState: true,
            nextEquipState: isMember
        );
    }

    internal HashSet<string> ResolveCachedMembers(
        object? listIdentity,
        int? refreshRequest,
        BazaarInventoryTypes.ECollectionType category,
        EHero hero,
        string? accountScope,
        Func<IReadOnlyList<string>> resolveMembers
    )
    {
        if (
            listIdentity != null
            && refreshRequest.HasValue
            && _itemRefreshCache is { } cached
            && ReferenceEquals(cached.ListIdentity, listIdentity)
            && cached.RefreshRequest == refreshRequest.Value
            && cached.Category == category
            && cached.Hero == hero
            && string.Equals(cached.AccountScope, accountScope, StringComparison.Ordinal)
        )
            return cached.Members;

        var members = new HashSet<string>(resolveMembers(), StringComparer.Ordinal);
        if (listIdentity != null && refreshRequest.HasValue)
            _itemRefreshCache = new ItemRefreshPoolCache(
                listIdentity,
                refreshRequest.Value,
                category,
                hero,
                accountScope,
                members
            );
        return members;
    }

    private HashSet<string> ResolveCachedItemRefreshMembers(
        CosmeticsListManager? list,
        CollectionManager collection,
        BazaarInventoryTypes.ECollectionType category,
        EHero hero
    ) =>
        ResolveCachedMembers(
            list,
            NativeRandomCosmeticInterop.TryReadListRefreshRequest(list),
            category,
            hero,
            AccountScope(),
            () => Resolve(collection, category, hero).Members
        );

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
        _writePref(key, next.Count == 0 ? null : RandomCosmeticPoolPrefs.Serialize(next));
        _saved[key] = next.Count == 0 ? null : next;
        _itemRefreshCache = null;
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
        var key = Key(category, hero);
        if (_saved.TryGetValue(key, out var cached))
            return cached;

        var raw = _readPref(key);
        var saved = RandomCosmeticPoolPrefs.TryParse(raw);
        if (raw != null && saved == null)
            Report(
                RandomCosmeticPoolOperation.LoadPool,
                new FormatException("The saved Random Cosmetic Pool is unreadable.")
            );
        _saved[key] = saved;
        return saved;
    }

    internal static string Key(BazaarInventoryTypes.ECollectionType category, EHero hero) =>
        RandomCosmeticPoolPrefs.BuildKey(category.ToString(), hero.ToString(), AccountScope());

    internal static string? AccountScope() =>
        NativeRandomCosmeticInterop.ResolveAccountScope(
            BppClientCacheBridge.TryGetProfileAccountId(),
            BppClientCacheBridge.TryGetProfileUsername()
        );

    internal readonly struct ItemRefreshDecision(
        bool shouldTouchState,
        bool nextPoolMode,
        bool nextIsMember,
        bool shouldSetEquipState,
        bool nextEquipState
    )
    {
        public bool ShouldTouchState { get; } = shouldTouchState;
        public bool NextPoolMode { get; } = nextPoolMode;
        public bool NextIsMember { get; } = nextIsMember;
        public bool ShouldSetEquipState { get; } = shouldSetEquipState;
        public bool NextEquipState { get; } = nextEquipState;
    }

    private sealed record ItemRefreshPoolCache(
        object ListIdentity,
        int RefreshRequest,
        BazaarInventoryTypes.ECollectionType Category,
        EHero Hero,
        string? AccountScope,
        HashSet<string> Members
    );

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
