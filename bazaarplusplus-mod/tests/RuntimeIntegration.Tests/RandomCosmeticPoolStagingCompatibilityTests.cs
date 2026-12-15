#nullable enable
using System.Collections;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using BazaarGameShared;
using BazaarGameShared.Domain.Core.Types;
using BazaarPlusPlus;
using BazaarPlusPlus.Game.RandomCosmetics;
using BazaarPlusPlus.GameInterop.RandomCosmetics;
using BazaarPlusPlus.Patches.RandomCosmetics;
using HarmonyLib;
using Xunit;

namespace RuntimeIntegration.Tests;

public sealed class RandomCosmeticPoolStagingCompatibilityTests
{
    static RandomCosmeticPoolStagingCompatibilityTests()
    {
        var managed = typeof(RandomCosmeticPoolStagingCompatibilityTests)
            .Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .Single(attribute => attribute.Key == "BppManagedPath")
            .Value!;
        AssemblyLoadContext.Default.Resolving += (context, name) =>
        {
            var path = Path.Combine(managed, name.Name + ".dll");
            return File.Exists(path) ? context.LoadFromAssemblyPath(path) : null;
        };
    }

    [Fact]
    public void RandomCosmeticPoolPatchCapabilities_supports_loaded_runtime_and_requires_every_patch()
    {
        var runtime = Assembly.Load("TheBazaarRuntime");
        var hasLegacyRandomize =
            runtime
                .GetType("TheBazaar.CollectionManager", throwOnError: true)!
                .GetMethod(
                    "GetRandomizedLoadout",
                    BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic,
                    binder: null,
                    [typeof(EHero)],
                    modifiers: null
                ) != null;

        Assert.True(RandomCosmeticPoolPatchCapabilities.CanSupportLoadedRuntime());
        Assert.True(NativeRandomCosmeticInterop.CanReadCollection);
        Assert.Equal(!hasLegacyRandomize, NativeRandomCosmeticInterop.UsesSdkLoadout);
        Assert.Equal(hasLegacyRandomize, RandomCosmeticPoolLoadoutPatch.Prepare());
        Assert.Equal(!hasLegacyRandomize, RandomCosmeticPoolSdkLoadoutPatch.Prepare());
        if (NativeRandomCosmeticInterop.UsesSdkLoadout)
        {
            Assert.True(NativeRandomCosmeticInterop.CanApplySdkLoadout);
            Assert.True(NativeRandomCosmeticInterop.CanReadSdkCollection);
        }

        var expectedEntries = BuildExpectedPatchEntries(runtime);
        Assert.True(
            RandomCosmeticPoolPatchCapabilities.Probe(
                CreatePatchLookup(expectedEntries),
                canReadCollection: true
            )
        );
        Assert.False(
            RandomCosmeticPoolPatchCapabilities.Probe(
                CreatePatchLookup(expectedEntries),
                canReadCollection: false
            )
        );

        for (var i = 0; i < expectedEntries.Count; i++)
        {
            var reduced = expectedEntries.Where((_, index) => index != i).ToList();
            Assert.False(
                RandomCosmeticPoolPatchCapabilities.Probe(
                    CreatePatchLookup(reduced),
                    canReadCollection: true
                )
            );
        }
    }

    [Fact]
    public void RandomCosmeticPoolService_hold_and_release_selected_category_preserves_open_category()
    {
        var runtime = Assembly.Load("TheBazaarRuntime");
        var panelType = runtime.GetType("TheBazaar.CosmeticsPanelController", throwOnError: true)!;
        var lastSelectedField = panelType.GetField(
            "_lastSelectedType",
            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic
        )!;
        var panel = RuntimeHelpers.GetUninitializedObject(panelType);
        var service = new RandomCosmeticPoolService((_, _) => null, _ => 0);

        var hold = typeof(RandomCosmeticPoolService).GetMethod(
            "HoldSelectedCategory",
            BindingFlags.Instance | BindingFlags.NonPublic
        )!;
        var release = typeof(RandomCosmeticPoolService).GetMethod(
            "ReleaseSelectedCategory",
            BindingFlags.Instance | BindingFlags.NonPublic
        )!;

        lastSelectedField.SetValue(panel, BazaarInventoryTypes.ECollectionType.Boards);
        var held = (BazaarInventoryTypes.ECollectionType)hold.Invoke(service, [panel])!;
        Assert.Equal(BazaarInventoryTypes.ECollectionType.Boards, held);
        Assert.Equal(
            BazaarInventoryTypes.ECollectionType.Invalid,
            (BazaarInventoryTypes.ECollectionType)lastSelectedField.GetValue(panel)!
        );

        release.Invoke(service, [panel, held]);
        Assert.Equal(
            BazaarInventoryTypes.ECollectionType.Boards,
            (BazaarInventoryTypes.ECollectionType)lastSelectedField.GetValue(panel)!
        );

        lastSelectedField.SetValue(panel, BazaarInventoryTypes.ECollectionType.Invalid);
        var heldInvalid = (BazaarInventoryTypes.ECollectionType)hold.Invoke(service, [panel])!;
        Assert.Equal(BazaarInventoryTypes.ECollectionType.Invalid, heldInvalid);
        release.Invoke(service, [panel, heldInvalid]);
        Assert.Equal(
            BazaarInventoryTypes.ECollectionType.Invalid,
            (BazaarInventoryTypes.ECollectionType)lastSelectedField.GetValue(panel)!
        );
    }

    [Fact]
    public void NativeRandomCosmeticInterop_FilterDisplayItems_filters_category_hero_and_default()
    {
        var runtime = Assembly.Load("TheBazaarRuntime");
        var saleItemType = runtime.GetType("BazaarSaleItem", throwOnError: true)!;
        var collectionTypeField = saleItemType.GetField("CollectionType")!;
        var idField = saleItemType.GetField("CollectionItemID")!;
        var isDefaultField = saleItemType.GetField("IsDefault")!;
        var heroesField = saleItemType.GetField("Heroes");

        object MakeSaleItem(
            BazaarInventoryTypes.ECollectionType category,
            string id,
            bool isDefault = false,
            EHero[]? heroes = null
        )
        {
            var item = Activator.CreateInstance(saleItemType)!;
            collectionTypeField.SetValue(item, category);
            idField.SetValue(item, id);
            isDefaultField.SetValue(item, isDefault);
            if (heroesField != null && heroes != null)
                heroesField.SetValue(item, heroes);
            return item;
        }

        var items = Array.CreateInstance(saleItemType, 6);
        items.SetValue(
            MakeSaleItem(
                BazaarInventoryTypes.ECollectionType.HeroSkins,
                "skin-vanessa",
                false,
                [EHero.Vanessa]
            ),
            0
        );
        items.SetValue(
            MakeSaleItem(
                BazaarInventoryTypes.ECollectionType.HeroSkins,
                "skin-pyg",
                false,
                [EHero.Pygmalien]
            ),
            1
        );
        items.SetValue(
            MakeSaleItem(
                BazaarInventoryTypes.ECollectionType.HeroSkins,
                "skin-shared",
                false,
                null
            ),
            2
        );
        items.SetValue(
            MakeSaleItem(
                BazaarInventoryTypes.ECollectionType.HeroSkins,
                "default",
                true,
                [EHero.Vanessa]
            ),
            3
        );
        items.SetValue(
            MakeSaleItem(
                BazaarInventoryTypes.ECollectionType.HeroSkins,
                "   ",
                false,
                [EHero.Vanessa]
            ),
            4
        );
        items.SetValue(
            MakeSaleItem(BazaarInventoryTypes.ECollectionType.Boards, "board-1", false, null),
            5
        );

        var filterMethod = typeof(NativeRandomCosmeticInterop).GetMethod(
            "FilterDisplayItems",
            BindingFlags.Static | BindingFlags.NonPublic
        )!;
        var vanessaSkins =
            (IReadOnlyList<string>)
                filterMethod.Invoke(
                    null,
                    [items, BazaarInventoryTypes.ECollectionType.HeroSkins, EHero.Vanessa]
                )!;
        var boards =
            (IReadOnlyList<string>)
                filterMethod.Invoke(
                    null,
                    [items, BazaarInventoryTypes.ECollectionType.Boards, EHero.Vanessa]
                )!;

        Assert.Equal(["board-1"], boards);
        if (heroesField != null)
        {
            Assert.Equal(["skin-vanessa", "skin-shared"], vanessaSkins);
            var allSkins =
                (IReadOnlyList<string>)
                    filterMethod.Invoke(
                        null,
                        [items, BazaarInventoryTypes.ECollectionType.HeroSkins, EHero.Common]
                    )!;
            Assert.Equal(["skin-vanessa", "skin-pyg", "skin-shared"], allSkins);
        }
        else
        {
            Assert.Equal(["skin-vanessa", "skin-pyg", "skin-shared"], vanessaSkins);
        }
    }

    [Fact]
    public void Staging_BazaarSdk_RandomiseLoadout_applies_pool_exclusions_and_updates_result()
    {
        if (!NativeRandomCosmeticInterop.CanApplySdkLoadout)
            return;

        var fixture = CreateSdkFixture(seed: 1);
        var vanessa = fixture.GetSdkHero("Vanessa");
        var theDragons = fixture.GetSdkHero("TheDragons");

        // 1. Without exclusions, vanilla loadout stands and SetCollectible is never invoked.
        var noExclusions = new RandomCosmeticPoolService((_, _) => null, _ => 0);
        fixture.PlayerChangedCount = 0;
        var vanillaResult = fixture.RandomiseLoadout(vanessa);
        Assert.Equal(1, fixture.PlayerChangedCount);
        var vanillaBoard = fixture.ReadLoadoutSlotSourceId(vanessa, "Board");
        var vanillaSkin = fixture.ReadLoadoutSlotSourceId(vanessa, "HeroSkin");

        Assert.False(noExclusions.ApplyToSdk(fixture.Sdk, vanessa, vanillaResult));
        Assert.Equal(1, fixture.PlayerChangedCount);
        Assert.Equal(vanillaBoard, fixture.ReadLoadoutSlotSourceId(vanessa, "Board"));
        Assert.Equal(vanillaSkin, fixture.ReadLoadoutSlotSourceId(vanessa, "HeroSkin"));

        // 2. With exclusions on Boards (keep only boardKeep) and HeroSkins (keep only vanessaSkinKeep),
        //    ApplyToSdk overrides both slots on PlayerHero.Loadout while leaving unexcluded slots untouched.
        var excludedBoards = new[] { fixture.BoardExcludedA, fixture.BoardExcludedB };
        var excludedVanessaSkins = new[] { fixture.VanessaSkinExcluded };
        var excludedDragonsSkins = new[] { fixture.DragonsSkinExcluded };
        var withExclusions = new RandomCosmeticPoolService(
            (category, hero) =>
                (category, hero) switch
                {
                    (BazaarInventoryTypes.ECollectionType.Boards, EHero.Vanessa) => excludedBoards,
                    (BazaarInventoryTypes.ECollectionType.HeroSkins, EHero.Vanessa) =>
                        excludedVanessaSkins,
                    (BazaarInventoryTypes.ECollectionType.HeroSkins, EHero.Hero8) =>
                        excludedDragonsSkins,
                    _ => null,
                },
            _ => 0
        );

        var appliedAnyAtLeastOnce = false;
        for (var attempt = 0; attempt < 8; attempt++)
        {
            var rawResult = fixture.RandomiseLoadout(vanessa);
            var vanillaCarpet = fixture.ReadLoadoutSlotSourceId(vanessa, "Carpet");
            var vanillaCardBack = fixture.ReadLoadoutSlotSourceId(vanessa, "CardBack");
            var vanillaAlbum = fixture.ReadLoadoutSlotSourceId(vanessa, "Album");
            var vanillaStash = fixture.ReadLoadoutSlotSourceId(vanessa, "Stash");
            var vanillaBank = fixture.ReadLoadoutSlotSourceId(vanessa, "Bank");

            var applied = withExclusions.ApplyToSdk(fixture.Sdk, vanessa, rawResult);
            appliedAnyAtLeastOnce |= applied;

            Assert.Equal(fixture.BoardKeep, fixture.ReadLoadoutSlotSourceId(vanessa, "Board"));
            Assert.Equal(
                fixture.VanessaSkinKeep,
                fixture.ReadLoadoutSlotSourceId(vanessa, "HeroSkin")
            );
            Assert.Equal(vanillaCarpet, fixture.ReadLoadoutSlotSourceId(vanessa, "Carpet"));
            Assert.Equal(vanillaCardBack, fixture.ReadLoadoutSlotSourceId(vanessa, "CardBack"));
            Assert.Equal(vanillaAlbum, fixture.ReadLoadoutSlotSourceId(vanessa, "Album"));
            Assert.Equal(vanillaStash, fixture.ReadLoadoutSlotSourceId(vanessa, "Stash"));
            Assert.Equal(vanillaBank, fixture.ReadLoadoutSlotSourceId(vanessa, "Bank"));
            Assert.True(fixture.HasUnconfirmedLoadout(vanessa));
        }

        Assert.True(appliedAnyAtLeastOnce);

        // 3. Hero.TheDragons maps through HeroManager.ToClientHero to EHero.Hero8.
        for (var attempt = 0; attempt < 4; attempt++)
        {
            var dragonsResult = fixture.RandomiseLoadout(theDragons);
            withExclusions.ApplyToSdk(fixture.Sdk, theDragons, dragonsResult);
            Assert.Equal(
                fixture.DragonsSkinKeep,
                fixture.ReadLoadoutSlotSourceId(theDragons, "HeroSkin")
            );
        }

        // 4. Non-LoadoutChanged results (e.g., LoadoutUnavailable) are ignored safely.
        var unavailableType = fixture.SdkAssembly.GetType(
            "Bazaar.LoadoutUnavailable",
            throwOnError: true
        )!;
        var unavailable = Activator.CreateInstance(unavailableType);
        Assert.False(withExclusions.ApplyToSdk(fixture.Sdk, vanessa, unavailable));
    }

    [Fact]
    public void Staging_ReadOwnedCosmeticIds_reads_from_AccountSessionCoordinator_when_registered()
    {
        if (!NativeRandomCosmeticInterop.CanReadSdkCollection)
            return;

        var runtime = Assembly.Load("TheBazaarRuntime");
        var servicesType = runtime.GetType("TheBazaar.AppFramework.Services", throwOnError: true)!;
        var sessionType = runtime.GetType(
            "TheBazaar.Auth.AccountSessionCoordinator",
            throwOnError: true
        )!;
        var collectionManagerType = runtime.GetType(
            "TheBazaar.CollectionManager",
            throwOnError: true
        )!;
        var serviceMap =
            (Dictionary<Type, object>)
                servicesType
                    .GetField("_serviceMap", BindingFlags.Static | BindingFlags.Public)!
                    .GetValue(null)!;

        var fixture = CreateSdkFixture(seed: 2);
        var session = RuntimeHelpers.GetUninitializedObject(sessionType);
        sessionType
            .GetField("_sdk", BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(session, fixture.Sdk);
        var collectionManager = RuntimeHelpers.GetUninitializedObject(collectionManagerType);

        var hadExisting = serviceMap.TryGetValue(sessionType, out var existing);
        serviceMap[sessionType] = session;
        try
        {
            var readOwned = typeof(NativeRandomCosmeticInterop).GetMethod(
                "ReadOwnedCosmeticIds",
                BindingFlags.Static | BindingFlags.NonPublic
            )!;
            var boards =
                (IReadOnlyList<string>)
                    readOwned.Invoke(
                        null,
                        [
                            collectionManager,
                            BazaarInventoryTypes.ECollectionType.Boards,
                            EHero.Vanessa,
                        ]
                    )!;
            var vanessaSkins =
                (IReadOnlyList<string>)
                    readOwned.Invoke(
                        null,
                        [
                            collectionManager,
                            BazaarInventoryTypes.ECollectionType.HeroSkins,
                            EHero.Vanessa,
                        ]
                    )!;
            var dragonsSkins =
                (IReadOnlyList<string>)
                    readOwned.Invoke(
                        null,
                        [
                            collectionManager,
                            BazaarInventoryTypes.ECollectionType.HeroSkins,
                            EHero.Hero8,
                        ]
                    )!;

            Assert.Equal(
                [fixture.BoardExcludedA, fixture.BoardExcludedB, fixture.BoardKeep],
                boards
            );
            Assert.Equal([fixture.VanessaSkinExcluded, fixture.VanessaSkinKeep], vanessaSkins);
            Assert.Equal([fixture.DragonsSkinExcluded, fixture.DragonsSkinKeep], dragonsSkins);
        }
        finally
        {
            if (hadExisting && existing != null)
                serviceMap[sessionType] = existing;
            else
                serviceMap.Remove(sessionType);
        }
    }

    [Fact]
    public void RandomCosmeticPool_patch_signatures_bind_cleanly_to_loaded_runtime_targets()
    {
        var runtime = Assembly.Load("TheBazaarRuntime");
        var itemType = runtime.GetType("TheBazaar.CosmeticItem", throwOnError: true)!;
        var setDataTarget = AccessTools.DeclaredMethod(itemType, "SetData")!;
        Assert.NotNull(setDataTarget);
        Assert.Contains(
            setDataTarget.GetParameters(),
            p => p.Name == "isEquipped" && p.ParameterType == typeof(bool)
        );

        var setDataPostfix = typeof(RandomCosmeticPoolItemDataPatch)
            .GetMethods(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)
            .Single(m => m.GetCustomAttribute<HarmonyPostfix>() != null);
        var setDataParams = setDataPostfix.GetParameters();
        Assert.Equal(2, setDataParams.Length);
        Assert.Equal("__instance", setDataParams[0].Name);
        Assert.Equal(itemType, setDataParams[0].ParameterType);
        Assert.Equal("isEquipped", setDataParams[1].Name);
        Assert.Equal(typeof(bool), setDataParams[1].ParameterType);

        var sdkPatchType = typeof(RandomCosmeticPoolSdkLoadoutPatch);
        Assert.NotNull(sdkPatchType.GetCustomAttribute<HarmonyPatch>());
        Assert.NotNull(
            sdkPatchType
                .GetMethods(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)
                .SingleOrDefault(m => m.GetCustomAttribute<HarmonyPrepare>() != null)
        );
        var sdkPostfix = sdkPatchType
            .GetMethods(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)
            .Single(m => m.GetCustomAttribute<HarmonyPostfix>() != null);
        var sdkParams = sdkPostfix.GetParameters();
        Assert.Equal(3, sdkParams.Length);
        // Non-ref object parameters guarantee verifiable HarmonyX & Harmony2 IL across reference/enum types.
        Assert.Equal("__instance", sdkParams[0].Name);
        Assert.Equal(typeof(object), sdkParams[0].ParameterType);
        Assert.Equal("hero", sdkParams[1].Name);
        Assert.Equal(typeof(object), sdkParams[1].ParameterType);
        Assert.Equal("__result", sdkParams[2].Name);
        Assert.Equal(typeof(object), sdkParams[2].ParameterType);

        if (NativeRandomCosmeticInterop.UsesSdkLoadout)
        {
            var target = Assert.IsAssignableFrom<MethodInfo>(
                RandomCosmeticPoolSdkLoadoutPatch.TargetMethod()
            );
            Assert.Equal("RandomiseLoadout", target.Name);
            var targetParams = target.GetParameters();
            Assert.Single(targetParams);
            Assert.Equal("hero", targetParams[0].Name);
            Assert.False(target.ReturnType.IsValueType);
            Assert.NotEqual(typeof(void), target.ReturnType);
        }
    }

    private static List<PatchEntry> BuildExpectedPatchEntries(Assembly runtime)
    {
        var panelType = runtime.GetType("TheBazaar.CosmeticsPanelController", throwOnError: true)!;
        var popupType = runtime.GetType("TheBazaar.LoadoutPopupController", throwOnError: true)!;
        var listType = runtime.GetType("TheBazaar.CosmeticsListManager", throwOnError: true)!;
        var itemType = runtime.GetType("TheBazaar.CosmeticItem", throwOnError: true)!;
        var buttonBaseType = runtime.GetType("TheBazaar.CosmeticButtonBase", throwOnError: true)!;

        var entries = new List<PatchEntry>
        {
            NativeRandomCosmeticInterop.UsesSdkLoadout
                ? new PatchEntry(
                    RandomCosmeticPoolSdkLoadoutPatch.TargetMethod()!,
                    typeof(RandomCosmeticPoolSdkLoadoutPatch),
                    PatchKind.Postfix
                )
                : new PatchEntry(
                    RandomCosmeticPoolLoadoutPatch.TargetMethod()!,
                    typeof(RandomCosmeticPoolLoadoutPatch),
                    PatchKind.Postfix
                ),
            new(
                AccessTools.DeclaredMethod(panelType, "OnCosmeticPressed")!,
                typeof(RandomCosmeticPoolCategoryPatch),
                PatchKind.Prefix
            ),
            new(
                AccessTools.DeclaredMethod(panelType, "OnCosmeticPressed")!,
                typeof(RandomCosmeticPoolCategoryPatch),
                PatchKind.Finalizer
            ),
            new(
                AccessTools.DeclaredMethod(popupType, "OnRandomizeToggled")!,
                typeof(RandomCosmeticPoolKeepListPatch),
                PatchKind.Prefix
            ),
            new(
                AccessTools.DeclaredMethod(panelType, "OnRandomizeToggleChanged")!,
                typeof(RandomCosmeticPoolTogglePatch),
                PatchKind.Prefix
            ),
            new(
                AccessTools.DeclaredMethod(panelType, "OnRandomizeToggleChanged")!,
                typeof(RandomCosmeticPoolTogglePatch),
                PatchKind.Postfix
            ),
            new(
                AccessTools.DeclaredMethod(panelType, "OnRandomizeToggleChanged")!,
                typeof(RandomCosmeticPoolTogglePatch),
                PatchKind.Finalizer
            ),
            new(
                AccessTools.DeclaredMethod(panelType, "HandleButtonDimming")!,
                typeof(RandomCosmeticPoolDimmingPatch),
                PatchKind.Prefix
            ),
            new(
                AccessTools.DeclaredMethod(listType, "EquipItem")!,
                typeof(RandomCosmeticPoolClickPatch),
                PatchKind.Prefix
            ),
            new(
                AccessTools.DeclaredMethod(listType, "FetchCosmetics")!,
                typeof(RandomCosmeticPoolListPatch),
                PatchKind.Postfix
            ),
            new(
                AccessTools.DeclaredMethod(itemType, "SetData")!,
                typeof(RandomCosmeticPoolItemDataPatch),
                PatchKind.Postfix
            ),
            new(
                AccessTools.DeclaredMethod(itemType, "SetEquipState")!,
                typeof(RandomCosmeticPoolSelectedPatch),
                PatchKind.Prefix
            ),
            new(
                AccessTools.DeclaredMethod(buttonBaseType, "HandleButtonHovered")!,
                typeof(RandomCosmeticPoolHoverPatch),
                PatchKind.Prefix
            ),
        };
        return entries;
    }

    private static Func<MethodBase, HarmonyLib.Patches?> CreatePatchLookup(
        IEnumerable<PatchEntry> entries
    )
    {
        var byMethod = new Dictionary<MethodBase, HarmonyLib.Patches>();
        foreach (var group in entries.GroupBy(entry => entry.Original))
        {
            var prefixes = group
                .Where(e => e.Kind == PatchKind.Prefix)
                .Select(CreatePatch)
                .ToArray();
            var postfixes = group
                .Where(e => e.Kind == PatchKind.Postfix)
                .Select(CreatePatch)
                .ToArray();
            var finalizers = group
                .Where(e => e.Kind == PatchKind.Finalizer)
                .Select(CreatePatch)
                .ToArray();
            byMethod[group.Key] = new HarmonyLib.Patches(prefixes, postfixes, [], finalizers, []);
        }

        return method => byMethod.TryGetValue(method, out var info) ? info : null;
    }

    private static Patch CreatePatch(PatchEntry entry)
    {
        var methodName = entry.Kind switch
        {
            PatchKind.Prefix => "Prefix",
            PatchKind.Postfix => "Postfix",
            PatchKind.Finalizer => "Finalizer",
            _ => throw new ArgumentOutOfRangeException(),
        };
        var patchMethod = entry.PatchClass.GetMethod(
            methodName,
            BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic
        )!;
        return new Patch(
            patchMethod,
            index: 0,
            owner: BppPluginMetadata.Guid,
            priority: 400,
            before: [],
            after: [],
            debug: false
        );
    }

    private static SdkFixture CreateSdkFixture(int seed)
    {
        var sdkAssembly = Assembly.Load("Bazaar.Sdk");
        var domainAssembly = Assembly.Load("Bazaar.Sdk.Domain");
        var jsonAssembly = Assembly.Load("Bazaar.Sdk.Infra.Json");

        var sdkType = sdkAssembly.GetType("Bazaar.BazaarSdk", throwOnError: true)!;
        var callbacksType = sdkAssembly.GetType("Bazaar.SdkCallbacks", throwOnError: true)!;
        var playerType = domainAssembly.GetType("Bazaar.Player", throwOnError: true)!;
        var heroEnum = domainAssembly.GetType("Bazaar.Hero", throwOnError: true)!;
        var collectibleTypeEnum = domainAssembly.GetType(
            "Bazaar.CollectibleType",
            throwOnError: true
        )!;
        var collectibleIdType = domainAssembly.GetType("Bazaar.CollectibleId", throwOnError: true)!;
        var rarityEnum = domainAssembly.GetType("Bazaar.Rarity", throwOnError: true)!;
        var grantSourceEnum = domainAssembly.GetType("Bazaar.GrantSource", throwOnError: true)!;
        var collectibleType = domainAssembly.GetType("Bazaar.Collectible", throwOnError: true)!;
        var playerCollectibleType = domainAssembly.GetType(
            "Bazaar.PlayerCollectible",
            throwOnError: true
        )!;
        var playerHeroType = domainAssembly.GetType("Bazaar.PlayerHero", throwOnError: true)!;
        var playerTitleType = domainAssembly.GetType("Bazaar.PlayerTitle", throwOnError: true)!;
        var loadoutType = domainAssembly.GetType("Bazaar.Loadout", throwOnError: true)!;
        var collectibleStoreType = jsonAssembly.GetType(
            "Bazaar.CollectibleStore",
            throwOnError: true
        )!;
        var playerCollectibleStoreType = domainAssembly.GetType(
            "Bazaar.PlayerCollectibleStore",
            throwOnError: true
        )!;

        var sdk = RuntimeHelpers.GetUninitializedObject(sdkType);
        var fixture = new SdkFixture(sdkAssembly, domainAssembly, sdk);

        var callbacks = Activator.CreateInstance(callbacksType)!;
        callbacksType
            .GetProperty("PlayerChanged", BindingFlags.Instance | BindingFlags.Public)!
            .SetValue(callbacks, new Action(() => fixture.PlayerChangedCount++));

        var operationField = sdkType.GetField(
            "_operation",
            BindingFlags.Instance | BindingFlags.NonPublic
        )!;
        operationField.SetValue(sdk, Activator.CreateInstance(operationField.FieldType)!);
        sdkType
            .GetField("_callbacks", BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(sdk, callbacks);
        sdkType
            .GetField("_random", BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(sdk, new Random(seed));

        var player = Activator.CreateInstance(playerType, nonPublic: true)!;
        sdkType
            .GetField("<Player>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(sdk, player);

        short nextId = 1;
        var defaultRarity = Enum.GetValues(rarityEnum).GetValue(0)!;
        var defaultGrant = Enum.GetValues(grantSourceEnum).GetValue(0)!;
        var allCollectibles = new List<object>();

        object AddCollectible(
            string typeName,
            string name,
            string? applicableHeroName,
            out string hexId
        )
        {
            var sourceGuid = Guid.NewGuid();
            hexId = sourceGuid.ToString("N");
            var id = Activator.CreateInstance(collectibleIdType, nextId++)!;
            var typeValue = Enum.Parse(collectibleTypeEnum, typeName);
            object? heroValue =
                applicableHeroName == null ? null : Enum.Parse(heroEnum, applicableHeroName);
            var collectible = Activator.CreateInstance(
                collectibleType,
                [id, sourceGuid, typeValue, name, defaultRarity, heroValue, false]
            )!;
            allCollectibles.Add(collectible);
            return collectible;
        }

        AddCollectible("Board", "Board A", null, out var boardExcludedA);
        AddCollectible("Board", "Board B", null, out var boardExcludedB);
        AddCollectible("Board", "Board Keep", null, out var boardKeep);
        AddCollectible("HeroSkin", "Vanessa Excluded", "Vanessa", out var vanessaSkinExcluded);
        AddCollectible("HeroSkin", "Vanessa Keep", "Vanessa", out var vanessaSkinKeep);
        AddCollectible("HeroSkin", "Dragons Excluded", "TheDragons", out var dragonsSkinExcluded);
        AddCollectible("HeroSkin", "Dragons Keep", "TheDragons", out var dragonsSkinKeep);
        AddCollectible("Carpet", "Carpet 1", null, out _);
        AddCollectible("Carpet", "Carpet 2", null, out _);
        AddCollectible("CardBack", "CardBack 1", null, out _);
        AddCollectible("CardBack", "CardBack 2", null, out _);
        AddCollectible("Album", "Album 1", null, out _);
        AddCollectible("Album", "Album 2", null, out _);
        AddCollectible("Stash", "Stash 1", null, out _);
        AddCollectible("Stash", "Stash 2", null, out _);
        AddCollectible("Bank", "Bank 1", null, out _);
        AddCollectible("Bank", "Bank 2", null, out _);

        fixture.BoardExcludedA = boardExcludedA;
        fixture.BoardExcludedB = boardExcludedB;
        fixture.BoardKeep = boardKeep;
        fixture.VanessaSkinExcluded = vanessaSkinExcluded;
        fixture.VanessaSkinKeep = vanessaSkinKeep;
        fixture.DragonsSkinExcluded = dragonsSkinExcluded;
        fixture.DragonsSkinKeep = dragonsSkinKeep;

        var collectibleArray = Array.CreateInstance(collectibleType, allCollectibles.Count);
        for (var i = 0; i < allCollectibles.Count; i++)
            collectibleArray.SetValue(allCollectibles[i], i);

        var collectibleStore = Activator.CreateInstance(collectibleStoreType, [collectibleArray])!;
        sdkType
            .GetField("_collectibleStore", BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(sdk, collectibleStore);

        var ownedList = (IList)
            Activator.CreateInstance(typeof(List<>).MakeGenericType(playerCollectibleType))!;
        foreach (var collectible in allCollectibles)
        {
            var pc = Activator.CreateInstance(
                playerCollectibleType,
                [collectible, defaultGrant, DateTimeOffset.UtcNow]
            )!;
            ownedList.Add(pc);
        }

        var emptyLoadout = Activator.CreateInstance(
            loadoutType,
            [null, null, null, null, null, null, null]
        )!;
        var playerHeroCtor = playerHeroType.GetConstructor(
            BindingFlags.Instance | BindingFlags.NonPublic,
            binder: null,
            [heroEnum, loadoutType],
            modifiers: null
        )!;
        var heroesList = (IList)
            Activator.CreateInstance(typeof(List<>).MakeGenericType(playerHeroType))!;
        heroesList.Add(playerHeroCtor.Invoke([Enum.Parse(heroEnum, "Vanessa"), emptyLoadout]));
        heroesList.Add(playerHeroCtor.Invoke([Enum.Parse(heroEnum, "TheDragons"), emptyLoadout]));

        var titlesList = (IList)
            Activator.CreateInstance(typeof(List<>).MakeGenericType(playerTitleType))!;

        var syncOwned = sdkType.GetMethod(
            "SyncOwned",
            BindingFlags.Instance | BindingFlags.NonPublic
        )!;
        syncOwned.Invoke(sdk, [heroesList, ownedList, titlesList]);

        Assert.NotNull(
            sdkType
                .GetField(
                    "_playerCollectibleStore",
                    BindingFlags.Instance | BindingFlags.NonPublic
                )!
                .GetValue(sdk)
        );
        Assert.Equal(
            playerCollectibleStoreType,
            sdkType
                .GetField(
                    "_playerCollectibleStore",
                    BindingFlags.Instance | BindingFlags.NonPublic
                )!
                .FieldType
        );

        return fixture;
    }

    private enum PatchKind
    {
        Prefix,
        Postfix,
        Finalizer,
    }

    private sealed record PatchEntry(MethodBase Original, Type PatchClass, PatchKind Kind);

    private sealed class SdkFixture(Assembly sdkAssembly, Assembly domainAssembly, object sdk)
    {
        private readonly Type _heroEnum = domainAssembly.GetType(
            "Bazaar.Hero",
            throwOnError: true
        )!;
        private readonly MethodInfo _randomise = sdk.GetType()
            .GetMethod("RandomiseLoadout", BindingFlags.Instance | BindingFlags.Public)!;
        private readonly PropertyInfo _playerProp = sdk.GetType()
            .GetProperty("Player", BindingFlags.Instance | BindingFlags.Public)!;

        public Assembly SdkAssembly { get; } = sdkAssembly;
        public object Sdk { get; } = sdk;
        public int PlayerChangedCount { get; set; }
        public string BoardExcludedA { get; set; } = string.Empty;
        public string BoardExcludedB { get; set; } = string.Empty;
        public string BoardKeep { get; set; } = string.Empty;
        public string VanessaSkinExcluded { get; set; } = string.Empty;
        public string VanessaSkinKeep { get; set; } = string.Empty;
        public string DragonsSkinExcluded { get; set; } = string.Empty;
        public string DragonsSkinKeep { get; set; } = string.Empty;

        public object GetSdkHero(string name) => Enum.Parse(_heroEnum, name);

        public object? RandomiseLoadout(object sdkHero) => _randomise.Invoke(Sdk, [sdkHero]);

        public string? ReadLoadoutSlotSourceId(object sdkHero, string slotName)
        {
            var player = _playerProp.GetValue(Sdk)!;
            var playerHero = player
                .GetType()
                .GetMethod("GetHero", BindingFlags.Instance | BindingFlags.Public)!
                .Invoke(player, [sdkHero])!;
            var loadout = playerHero
                .GetType()
                .GetProperty("Loadout", BindingFlags.Instance | BindingFlags.Public)!
                .GetValue(playerHero)!;
            return ReadSlotSourceId(loadout, slotName);
        }

        public bool HasUnconfirmedLoadout(object sdkHero)
        {
            var player = _playerProp.GetValue(Sdk)!;
            var playerHero = player
                .GetType()
                .GetMethod("GetHero", BindingFlags.Instance | BindingFlags.Public)!
                .Invoke(player, [sdkHero])!;
            return (bool)
                playerHero
                    .GetType()
                    .GetProperty(
                        "HasUnconfirmedLoadout",
                        BindingFlags.Instance | BindingFlags.Public
                    )!
                    .GetValue(playerHero)!;
        }

        public string? ReadResultSlotSourceId(object? loadoutResult, string slotName)
        {
            Assert.NotNull(loadoutResult);
            var loadout = loadoutResult!
                .GetType()
                .GetProperty("Loadout", BindingFlags.Instance | BindingFlags.Public)!
                .GetValue(loadoutResult)!;
            return ReadSlotSourceId(loadout, slotName);
        }

        private static string? ReadSlotSourceId(object loadout, string slotName)
        {
            var collectible = loadout
                .GetType()
                .GetProperty(slotName, BindingFlags.Instance | BindingFlags.Public)!
                .GetValue(loadout);
            if (collectible == null)
                return null;
            var sourceId = (Guid)
                collectible
                    .GetType()
                    .GetProperty("SourceId", BindingFlags.Instance | BindingFlags.Public)!
                    .GetValue(collectible)!;
            return sourceId.ToString("N");
        }
    }
}
