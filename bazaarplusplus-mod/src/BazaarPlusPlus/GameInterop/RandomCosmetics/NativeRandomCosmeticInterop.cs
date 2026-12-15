#nullable enable
using System.Collections;
using System.Globalization;
using System.Reflection;
using BazaarGameShared;
using BazaarGameShared.Domain.Core.Types;
using HarmonyLib;
using TheBazaar;
using TheBazaar.AppFramework;

namespace BazaarPlusPlus.GameInterop.RandomCosmetics;

internal static class NativeRandomCosmeticInterop
{
    private const string DisplayItemsMethodName = "GetCollectionDisplayItems";
    private const string LegacyRandomizeMethodName = "GetRandomizedLoadout";
    private const string SdkRandomiseMethodName = "RandomiseLoadout";
    private const string AccountSessionTypeName = "TheBazaar.Auth.AccountSessionCoordinator";
    private const string SdkTypeQualifiedName = "Bazaar.BazaarSdk, Bazaar.Sdk";

    private static readonly FieldInfo? SaleItemHeroesField = typeof(BazaarSaleItem).GetField(
        "Heroes",
        BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic
    );

    private static readonly MethodInfo? LegacyRandomizeMethod = AccessTools.DeclaredMethod(
        typeof(CollectionManager),
        LegacyRandomizeMethodName,
        [typeof(EHero)]
    );

    private static readonly Func<
        CollectionManager,
        BazaarInventoryTypes.ECollectionType,
        bool,
        EHero,
        BazaarSaleItem[]
    >? LegacyDisplayItems = BindLegacyDisplayItems();

    private static readonly Func<
        CollectionManager,
        bool,
        List<BazaarSaleItem>
    >? StagingDisplayItems = BindStagingDisplayItems();

    private static readonly Type? AccountSessionType = typeof(CollectionManager).Assembly.GetType(
        AccountSessionTypeName,
        throwOnError: false
    );

    private static readonly PropertyInfo? AccountSessionAccountIdProperty =
        AccountSessionType?.GetProperty(
            "AccountId",
            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic
        );

    private static readonly FieldInfo? ListRefreshRequestField =
        typeof(CosmeticsListManager).GetField(
            "_refreshRequest",
            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic
        );

    private static readonly Type? BazaarSdkType =
        AccountSessionType
            ?.GetField("_sdk", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
            ?.FieldType
        ?? Type.GetType(SdkTypeQualifiedName, throwOnError: false);

    private static readonly MethodInfo? SdkRandomiseLoadoutMethod = ResolveSdkMethod(
        BazaarSdkType,
        SdkRandomiseMethodName,
        parameterCount: 1
    );

    private static readonly Type? SdkHeroType = SdkRandomiseLoadoutMethod
        ?.GetParameters()[0]
        .ParameterType;

    private static readonly MethodInfo? ToSdkHeroMethod =
        SdkHeroType != null
            ? ResolveStaticMethod(typeof(HeroManager), "ToSdkHero", [typeof(EHero)], SdkHeroType)
            : null;

    private static readonly MethodInfo? ToClientHeroMethod =
        SdkHeroType != null
            ? ResolveStaticMethod(typeof(HeroManager), "ToClientHero", [SdkHeroType], typeof(EHero))
            : null;

    private static readonly MethodInfo? CollectionLoadoutTypeMethod = ResolveStaticMethod(
        typeof(CollectionManager),
        "LoadoutType",
        [typeof(BazaarInventoryTypes.ECollectionType)],
        returnType: null
    );

    private static readonly Type? SdkCollectibleTypeEnum = CollectionLoadoutTypeMethod?.ReturnType;

    private static readonly MethodInfo? AccountSessionListLoadoutCollectiblesMethod =
        SdkHeroType != null && SdkCollectibleTypeEnum != null
            ? AccountSessionType?.GetMethod(
                "ListLoadoutCollectibles",
                BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic,
                null,
                [SdkHeroType, SdkCollectibleTypeEnum],
                null
            )
            : null;

    private static readonly MethodInfo? SdkListApplicableCollectiblesMethod =
        SdkHeroType != null && SdkCollectibleTypeEnum != null
            ? BazaarSdkType?.GetMethod(
                "ListApplicableCollectibles",
                BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic,
                null,
                [SdkHeroType, SdkCollectibleTypeEnum],
                null
            )
            : null;

    private static readonly Type? SdkCollectibleType = ResolveElementType(
        SdkListApplicableCollectiblesMethod?.ReturnType
            ?? AccountSessionListLoadoutCollectiblesMethod?.ReturnType
    );

    private static readonly PropertyInfo? CollectibleIdProperty = SdkCollectibleType?.GetProperty(
        "Id",
        BindingFlags.Instance | BindingFlags.Public
    );

    private static readonly PropertyInfo? CollectibleSourceIdProperty =
        SdkCollectibleType?.GetProperty("SourceId", BindingFlags.Instance | BindingFlags.Public);

    private static readonly MethodInfo? SdkSetCollectibleMethod =
        SdkHeroType != null && CollectibleIdProperty != null
            ? BazaarSdkType?.GetMethod(
                "SetCollectible",
                BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic,
                null,
                [SdkHeroType, CollectibleIdProperty.PropertyType],
                null
            )
            : null;

    private static readonly Type? SdkLoadoutChangedType = BazaarSdkType?.Assembly.GetType(
        "Bazaar.LoadoutChanged",
        throwOnError: false
    );

    private static readonly PropertyInfo? LoadoutChangedLoadoutProperty =
        SdkLoadoutChangedType?.GetProperty("Loadout", BindingFlags.Instance | BindingFlags.Public);

    private static readonly IReadOnlyDictionary<
        BazaarInventoryTypes.ECollectionType,
        PropertyInfo
    > LoadoutSlotProperties = BuildLoadoutSlotProperties(
        LoadoutChangedLoadoutProperty?.PropertyType
    );

    internal static bool UsesSdkLoadout =>
        LegacyRandomizeMethod == null && SdkRandomiseLoadoutMethod != null;

    internal static bool CanReadCollection =>
        LegacyDisplayItems != null || CanReadSdkCollection || StagingDisplayItems != null;

    internal static bool CanReadSdkCollection =>
        AccountSessionType != null
        && AccountSessionAccountIdProperty != null
        && AccountSessionListLoadoutCollectiblesMethod != null
        && ToSdkHeroMethod != null
        && CollectionLoadoutTypeMethod != null
        && CollectibleSourceIdProperty?.PropertyType == typeof(Guid);

    internal static bool CanApplySdkLoadout =>
        SdkRandomiseLoadoutMethod != null
        && SdkListApplicableCollectiblesMethod != null
        && SdkSetCollectibleMethod != null
        && SdkLoadoutChangedType != null
        && LoadoutChangedLoadoutProperty != null
        && CollectibleIdProperty != null
        && CollectibleSourceIdProperty?.PropertyType == typeof(Guid)
        && ToClientHeroMethod != null
        && CollectionLoadoutTypeMethod != null
        && LoadoutSlotProperties.Count == 7;

    internal static MethodBase? ResolveLegacyLoadoutTarget() => LegacyRandomizeMethod;

    internal static MethodBase? ResolveSdkRandomiseLoadoutTarget() => SdkRandomiseLoadoutMethod;

    internal static IReadOnlyList<string> ReadOwnedCosmeticIds(
        CollectionManager collection,
        BazaarInventoryTypes.ECollectionType category,
        EHero hero
    )
    {
        if (ReferenceEquals(collection, null))
            throw new ArgumentNullException(nameof(collection));

        if (LegacyDisplayItems != null)
        {
            if (collection == null)
                throw new ArgumentNullException(nameof(collection));

            return LegacyDisplayItems(collection, category, false, hero)
                .Where(item => !item.IsDefault && !string.IsNullOrWhiteSpace(item.CollectionItemID))
                .Select(item => item.CollectionItemID)
                .ToArray();
        }

        if (CanReadSdkCollection)
            return ReadSdkOwnedCosmeticIds(category, hero);

        if (StagingDisplayItems != null)
        {
            if (collection == null)
                throw new ArgumentNullException(nameof(collection));

            return FilterDisplayItems(StagingDisplayItems(collection, false), category, hero);
        }

        throw new MissingMethodException(nameof(CollectionManager), DisplayItemsMethodName);
    }

    internal static string? TryReadSdkAccountId()
    {
        if (AccountSessionType == null || AccountSessionAccountIdProperty == null)
            return null;

        if (
            !Services._serviceMap.TryGetValue(AccountSessionType, out var session)
            || session == null
        )
            return null;

        return AccountSessionAccountIdProperty.GetValue(session) is long accountId
            ? accountId.ToString(CultureInfo.InvariantCulture)
            : null;
    }

    internal static string? ResolveAccountScope(string? profileAccountId, string? profileUsername)
    {
        if (!string.IsNullOrWhiteSpace(profileAccountId) && !IsEmptyGuid(profileAccountId))
            return profileAccountId;

        var sdkAccountId = TryReadSdkAccountId();
        if (!string.IsNullOrWhiteSpace(sdkAccountId))
            return sdkAccountId;

        return string.IsNullOrWhiteSpace(profileUsername) ? null : profileUsername;
    }

    internal static int? TryReadListRefreshRequest(CosmeticsListManager? list)
    {
        if (ReferenceEquals(list, null) || ListRefreshRequestField == null)
            return null;

        return ListRefreshRequestField.GetValue(list) is int request ? request : null;
    }

    internal static IReadOnlyList<string> FilterDisplayItems(
        IEnumerable<BazaarSaleItem>? items,
        BazaarInventoryTypes.ECollectionType category,
        EHero hero
    )
    {
        if (items == null)
            return Array.Empty<string>();

        var result = new List<string>();
        foreach (var item in items)
        {
            if (
                item.IsDefault
                || item.CollectionType != category
                || string.IsNullOrWhiteSpace(item.CollectionItemID)
                || !MatchesHero(item, hero)
            )
                continue;
            result.Add(item.CollectionItemID);
        }
        return result;
    }

    internal static bool IsLoadoutChanged(object? loadoutResult) =>
        SdkLoadoutChangedType != null
        && loadoutResult != null
        && SdkLoadoutChangedType.IsInstanceOfType(loadoutResult);

    internal static bool ApplySdkLoadout(
        object? sdk,
        object? sdkHero,
        object? loadoutResult,
        IReadOnlyList<BazaarInventoryTypes.ECollectionType> categories,
        Func<
            BazaarInventoryTypes.ECollectionType,
            EHero,
            IReadOnlyList<string>,
            string?
        > pickFromPool,
        Action<Exception> report
    )
    {
        if (
            !CanApplySdkLoadout
            || sdk == null
            || sdkHero == null
            || !IsLoadoutChanged(loadoutResult)
        )
            return false;

        var loadout = LoadoutChangedLoadoutProperty!.GetValue(loadoutResult);
        if (loadout == null)
            return false;

        if (ToClientHeroMethod!.Invoke(null, [sdkHero]) is not EHero clientHero)
            return false;
        if (clientHero == EHero.Common)
            return false;

        var appliedAny = false;
        foreach (var category in categories)
        {
            try
            {
                if (!LoadoutSlotProperties.TryGetValue(category, out var slotProperty))
                    continue;

                var sdkCollectibleType = CollectionLoadoutTypeMethod!.Invoke(null, [category]);
                if (sdkCollectibleType == null || IsUnknownCollectibleType(sdkCollectibleType))
                    continue;

                var applicable =
                    SdkListApplicableCollectiblesMethod!.Invoke(sdk, [sdkHero, sdkCollectibleType])
                    as IEnumerable;
                if (applicable == null)
                    continue;

                var candidates = new List<string>();
                var bySourceId = new Dictionary<string, object>(StringComparer.Ordinal);
                foreach (var collectible in applicable)
                {
                    if (!TryReadSourceId(collectible, out var sourceId))
                        continue;
                    if (bySourceId.TryAdd(sourceId, collectible!))
                        candidates.Add(sourceId);
                }

                if (candidates.Count == 0)
                    continue;

                var pick = pickFromPool(category, clientHero, candidates);
                if (pick == null || !bySourceId.TryGetValue(pick, out var pickedCollectible))
                    continue;

                var currentSlot = slotProperty.GetValue(loadout);
                if (
                    TryReadSourceId(currentSlot, out var currentSourceId)
                    && string.Equals(currentSourceId, pick, StringComparison.Ordinal)
                )
                    continue;

                var collectibleId = CollectibleIdProperty!.GetValue(pickedCollectible);
                if (collectibleId == null)
                    continue;

                var setResult = SdkSetCollectibleMethod!.Invoke(sdk, [sdkHero, collectibleId]);
                if (!IsLoadoutChanged(setResult))
                {
                    report(
                        new InvalidOperationException(
                            $"BazaarSdk.SetCollectible returned {setResult?.GetType().Name ?? "null"} for {category}."
                        )
                    );
                    continue;
                }

                loadout = LoadoutChangedLoadoutProperty!.GetValue(setResult) ?? loadout;
                appliedAny = true;
            }
            catch (Exception ex)
            {
                report(
                    ex is TargetInvocationException tie && tie.InnerException != null
                        ? tie.InnerException
                        : ex
                );
            }
        }

        return appliedAny;
    }

    private static IReadOnlyList<string> ReadSdkOwnedCosmeticIds(
        BazaarInventoryTypes.ECollectionType category,
        EHero hero
    )
    {
        if (
            AccountSessionType == null
            || !Services._serviceMap.TryGetValue(AccountSessionType, out var session)
            || session == null
        )
            return Array.Empty<string>();

        var sdkHero = ToSdkHeroMethod!.Invoke(null, [hero]);
        var sdkCollectibleType = CollectionLoadoutTypeMethod!.Invoke(null, [category]);
        if (
            sdkHero == null
            || sdkCollectibleType == null
            || IsUnknownCollectibleType(sdkCollectibleType)
        )
            return Array.Empty<string>();

        var collectibles =
            AccountSessionListLoadoutCollectiblesMethod!.Invoke(
                session,
                [sdkHero, sdkCollectibleType]
            ) as IEnumerable;
        if (collectibles == null)
            return Array.Empty<string>();

        var result = new List<string>();
        foreach (var collectible in collectibles)
        {
            if (TryReadSourceId(collectible, out var sourceId))
                result.Add(sourceId);
        }
        return result;
    }

    private static bool IsEmptyGuid(string value) =>
        Guid.TryParse(value, out var parsed) && parsed == Guid.Empty;

    private static bool TryReadSourceId(object? collectible, out string sourceId)
    {
        sourceId = string.Empty;
        if (collectible == null || CollectibleSourceIdProperty == null)
            return false;

        if (
            CollectibleSourceIdProperty.GetValue(collectible) is not Guid guid
            || guid == Guid.Empty
        )
            return false;

        sourceId = guid.ToString("N");
        return true;
    }

    private static bool IsUnknownCollectibleType(object value) =>
        string.Equals(value.ToString(), "Unknown", StringComparison.Ordinal);

    private static bool MatchesHero(BazaarSaleItem item, EHero hero)
    {
        if (hero == EHero.Common)
            return true;

        var heroes = SaleItemHeroesField?.GetValue(item) as EHero[];
        if (heroes is { Length: > 0 })
        {
            foreach (var candidate in heroes)
            {
                if (candidate == hero || candidate == EHero.Common)
                    return true;
            }
            return false;
        }

        if (
            item.CollectionType == BazaarInventoryTypes.ECollectionType.HeroSkins
            && item.AssetData
                is TheBazaar.Assets.Scripts.ScriptableObjectsScripts.SkinAssetDataSO skin
        )
            return skin.hero == hero || skin.hero == EHero.Common;

        return true;
    }

    private static Func<
        CollectionManager,
        BazaarInventoryTypes.ECollectionType,
        bool,
        EHero,
        BazaarSaleItem[]
    >? BindLegacyDisplayItems()
    {
        var method = AccessTools.DeclaredMethod(
            typeof(CollectionManager),
            DisplayItemsMethodName,
            [typeof(BazaarInventoryTypes.ECollectionType), typeof(bool), typeof(EHero)]
        );
        return method?.ReturnType == typeof(BazaarSaleItem[])
            ? AccessTools.MethodDelegate<
                Func<
                    CollectionManager,
                    BazaarInventoryTypes.ECollectionType,
                    bool,
                    EHero,
                    BazaarSaleItem[]
                >
            >(method)
            : null;
    }

    private static Func<CollectionManager, bool, List<BazaarSaleItem>>? BindStagingDisplayItems()
    {
        var method = AccessTools.DeclaredMethod(
            typeof(CollectionManager),
            DisplayItemsMethodName,
            [typeof(bool)]
        );
        return method?.ReturnType == typeof(List<BazaarSaleItem>)
            ? AccessTools.MethodDelegate<Func<CollectionManager, bool, List<BazaarSaleItem>>>(
                method
            )
            : null;
    }

    private static MethodInfo? ResolveSdkMethod(Type? sdkType, string name, int parameterCount)
    {
        if (sdkType == null)
            return null;

        return sdkType
            .GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
            .SingleOrDefault(method =>
                method.Name == name && method.GetParameters().Length == parameterCount
            );
    }

    private static MethodInfo? ResolveStaticMethod(
        Type declaringType,
        string name,
        Type[] parameterTypes,
        Type? returnType
    )
    {
        var method = declaringType.GetMethod(
            name,
            BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic,
            null,
            parameterTypes,
            null
        );
        if (method == null)
            return null;
        if (returnType != null && method.ReturnType != returnType)
            return null;
        return method;
    }

    private static Type? ResolveElementType(Type? sequenceType)
    {
        if (sequenceType == null)
            return null;

        if (sequenceType.IsArray)
            return sequenceType.GetElementType();

        if (
            sequenceType.IsGenericType
            && sequenceType.GetGenericTypeDefinition() == typeof(IReadOnlyList<>)
        )
            return sequenceType.GetGenericArguments()[0];

        foreach (var iface in sequenceType.GetInterfaces())
        {
            if (iface.IsGenericType && iface.GetGenericTypeDefinition() == typeof(IEnumerable<>))
                return iface.GetGenericArguments()[0];
        }

        return null;
    }

    private static IReadOnlyDictionary<
        BazaarInventoryTypes.ECollectionType,
        PropertyInfo
    > BuildLoadoutSlotProperties(Type? loadoutType)
    {
        var map = new Dictionary<BazaarInventoryTypes.ECollectionType, PropertyInfo>();
        if (loadoutType == null)
            return map;

        (BazaarInventoryTypes.ECollectionType Category, string PropertyName)[] slots =
        [
            (BazaarInventoryTypes.ECollectionType.Album, "Album"),
            (BazaarInventoryTypes.ECollectionType.Bank, "Bank"),
            (BazaarInventoryTypes.ECollectionType.Boards, "Board"),
            (BazaarInventoryTypes.ECollectionType.CardBacks, "CardBack"),
            (BazaarInventoryTypes.ECollectionType.Carpets, "Carpet"),
            (BazaarInventoryTypes.ECollectionType.HeroSkins, "HeroSkin"),
            (BazaarInventoryTypes.ECollectionType.Stash, "Stash"),
        ];

        foreach (var (category, propertyName) in slots)
        {
            var property = loadoutType.GetProperty(
                propertyName,
                BindingFlags.Instance | BindingFlags.Public
            );
            if (property != null)
                map[category] = property;
        }

        return map;
    }
}
