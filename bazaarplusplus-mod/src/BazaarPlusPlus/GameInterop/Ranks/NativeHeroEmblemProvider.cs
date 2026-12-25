#nullable enable
using BazaarGameShared.Domain.Core.Types;
using BazaarPlusPlus.Core.GameState;
using BazaarPlusPlus.GameInterop.AssetLoading;
using BazaarPlusPlus.Infrastructure;
using BazaarPlusPlus.Infrastructure.Logging;
using TheBazaar;
using TheBazaar.AppFramework;
using UnityEngine;

namespace BazaarPlusPlus.GameInterop.Ranks;

// Loads each hero's native golden metal emblem via HeroManager.GetHeroMetalImage in Global scope.
internal sealed class NativeHeroEmblemProvider
{
    private readonly Dictionary<EHero, Sprite> _emblems = new();
    private readonly Dictionary<EHero, Task<Sprite?>> _inFlight = new();
    private readonly Dictionary<EHero, float> _retryAt = new();

    internal static bool TryParseHero(string? heroId, out EHero hero)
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

    internal Sprite? Get(string? heroId) => TryParseHero(heroId, out var hero) ? Get(hero) : null;

    internal Sprite? Get(EHero hero)
    {
        if (hero == EHero.Common)
            return null;
        if (_emblems.TryGetValue(hero, out var cached) && cached != null)
            return cached;
        Request(hero);
        return null;
    }

    internal void Request(string? heroId)
    {
        if (TryParseHero(heroId, out var hero))
            Request(hero);
    }

    internal void Request(EHero hero)
    {
        if (hero == EHero.Common)
            return;
        if (_emblems.TryGetValue(hero, out var cached) && cached != null)
            return;
        if (_inFlight.ContainsKey(hero))
            return;
        if (_retryAt.TryGetValue(hero, out var nextTry) && Time.unscaledTime < nextTry)
            return;
        if (
            !Services.TryGet<HeroManager>(out var heroManager)
            || heroManager == null
            || !Services.TryGet<AssetLoader>(out var loader)
            || loader == null
        )
            return;
        if (!heroManager.GetHeroMetalImage(hero, out var reference) || reference == null)
        {
            _retryAt[hero] = Time.unscaledTime + 5f;
            return;
        }

        _retryAt[hero] = Time.unscaledTime + 5f;
        _inFlight[hero] = NativeGlobalAssetLoader.LoadSpriteByReferenceAsync(loader, reference);
    }

    internal bool Tick()
    {
        if (_inFlight.Count == 0)
            return false;
        var changed = false;
        List<EHero>? finished = null;
        foreach (var pair in _inFlight)
        {
            if (!pair.Value.IsCompleted)
                continue;
            finished ??= new List<EHero>();
            finished.Add(pair.Key);
            if (pair.Value.Status == TaskStatus.RanToCompletion && pair.Value.Result != null)
            {
                _emblems[pair.Key] = pair.Value.Result;
                changed = true;
            }
            else if (pair.Value.Exception is { } error)
            {
                BppLog.WarnEvent(
                    new BppLogEvent(
                        BppLogFeatureScope.Lobby,
                        "lobby.hero_emblem.load_failed",
                        storm: []
                    ),
                    error.GetBaseException(),
                    ("hero", pair.Key)
                );
            }
        }
        if (finished != null)
        {
            foreach (var hero in finished)
                _inFlight.Remove(hero);
        }
        return changed;
    }
}
