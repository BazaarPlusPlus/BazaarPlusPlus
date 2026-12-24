using BazaarPlusPlus.Core.GameState;
using BazaarPlusPlus.Game.HistoryPanel;
using BazaarPlusPlus.Infrastructure;
using BazaarPlusPlus.Infrastructure.Logging;
using Il2Cpp;
using Il2CppBazaarGameShared.Domain.Core.Types;
using Il2CppBazaarGameShared.TempoNet.Enums;
using Il2CppTheBazaar;
using Il2CppTheBazaar.AppFramework;
using UnityEngine;

namespace BazaarPlusPlus.Android.GameInterop;

internal static class AndroidRankArt
{
    private const string RankBadges = "Assets/ScriptableObjects/Rank/RankBadge.asset";
    private static readonly AsyncLoadCache<ERank, Sprite> Ranks = new(LoadRank);
    private static readonly AsyncLoadCache<RunOutcomeTier, Sprite> Trophies = new(LoadTrophy);
    private static readonly AsyncLoadCache<EHero, Sprite> HeroEmblems = new(LoadHeroEmblem);

    public static Task<Sprite?>? Rank(string? rank) =>
        Enum.TryParse<ERank>(rank?.Trim(), true, out var value)
        && Enum.IsDefined(typeof(ERank), value)
            ? Ranks.GetOrLoadAsync(value)
            : null;

    public static Task<Sprite?>? Trophy(RunOutcomeTier tier) =>
        tier == RunOutcomeTier.Misfortune ? null : Trophies.GetOrLoadAsync(tier);

    public static Task<Sprite?>? HeroEmblem(string? heroId) =>
        TryParseHero(heroId, out var hero) ? HeroEmblems.GetOrLoadAsync(hero) : null;

    private static bool TryParseHero(string? heroId, out EHero hero)
    {
        hero = EHero.Common;
        if (string.IsNullOrWhiteSpace(heroId))
            return false;
        var canonical = RankSnapshot.SdkHeroName(heroId);
        if (
            string.Equals(
                canonical,
                TheDragonsHeroId.CanonicalId,
                StringComparison.OrdinalIgnoreCase
            )
        )
        {
            hero = EHero.Hero8;
            return true;
        }
        if (
            Enum.TryParse<EHero>(canonical ?? heroId!.Trim(), true, out var parsed)
            && Enum.IsDefined(typeof(EHero), parsed)
            && parsed != EHero.Common
        )
        {
            hero = parsed;
            return true;
        }
        return false;
    }

    private static async Task<AsyncLoadResult<Sprite>> LoadRank(ERank rank)
    {
        try
        {
            if (!Services.TryGet<AssetLoader>(out var loader) || loader == null)
                return new(null, false);
            var source = await Il2CppTasks.AwaitAsync(
                loader.LoadAssetAsyncByAddress<RankBadgeSO>(
                    RankBadges,
                    new Il2CppSystem.Nullable<AssetScope>(AssetScope.Global)
                ),
                "rank badges"
            );
            if (source == null)
                return new(null, true);
            var sprite = await Il2CppTasks.AwaitAsync(
                loader.LoadAssetAsyncByReference<Sprite>(
                    source.GetRankBadge(rank),
                    new Il2CppSystem.Nullable<AssetScope>(AssetScope.Global)
                ),
                "rank badge"
            );
            return new(sprite, true);
        }
        catch (Exception exception)
        {
            Failed(rank.ToString(), exception);
            return new(null, true);
        }
    }

    private static async Task<AsyncLoadResult<Sprite>> LoadTrophy(RunOutcomeTier tier)
    {
        try
        {
            if (!Services.TryGet<AssetLoader>(out var loader) || loader == null)
                return new(null, false);
            var sprite = await Il2CppTasks.AwaitAsync(
                loader.LoadAssetAsyncByAddress<Sprite>(
                    $"Trophy_{tier}_TUI",
                    new Il2CppSystem.Nullable<AssetScope>(AssetScope.Global)
                ),
                "run trophy"
            );
            return new(sprite, true);
        }
        catch (Exception exception)
        {
            Failed(tier.ToString(), exception);
            return new(null, true);
        }
    }

    private static async Task<AsyncLoadResult<Sprite>> LoadHeroEmblem(EHero hero)
    {
        try
        {
            if (
                !Services.TryGet<HeroManager>(out var heroManager)
                || heroManager == null
                || !Services.TryGet<AssetLoader>(out var loader)
                || loader == null
            )
                return new(null, false);
            if (!heroManager.GetHeroMetalImage(hero, out var reference) || reference == null)
                return new(null, false);
            var sprite = await Il2CppTasks.AwaitAsync(
                loader.LoadSpriteAsyncByReference(
                    reference,
                    new Il2CppSystem.Nullable<AssetScope>(AssetScope.Global)
                ),
                "hero emblem"
            );
            return new(sprite, sprite != null);
        }
        catch (Exception exception)
        {
            Failed(hero.ToString(), exception);
            return new(null, true);
        }
    }

    private static void Failed(string key, Exception exception) =>
        BppLog.WarnEvent(
            new BppLogEvent(BppLogFeatureScope.Android, "android.history.rank_art_failed"),
            ("key", key),
            ("exception", exception.Message)
        );
}
