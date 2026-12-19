using System.Diagnostics.CodeAnalysis;
using BazaarPlusPlus.Android.Game.HeroPortraits;
using Il2Cpp;
using UnityEngine;
using Object = UnityEngine.Object;

namespace BazaarPlusPlus.Android.GameInterop.HeroPortraits;

internal static class PortraitObject
{
    internal static bool Alive([NotNullWhen(true)] Object? obj) =>
        obj is not null && !obj.WasCollected && obj != null;

    internal static void Destroy(Object? obj)
    {
        if (Alive(obj))
            Object.Destroy(obj);
    }

    internal static bool Same(Object? a, Object? b) =>
        Alive(a) && Alive(b) && a.GetInstanceID() == b.GetInstanceID();
}

// Record actual sprite/skin pairs (including opponents' unowned cosmetics) even
// when disabled so enabling the setting mid-encounter can discover both heroes.
internal sealed class AndroidHeroPortraitCatalog
{
    private readonly PortraitIndex<(Sprite Sprite, AndroidHeroPortraitSkin Skin)> _skins = new(
        entry =>
            PortraitObject.Alive(entry.Sprite) && entry.Skin.CharacterPrefab?.WasCollected != true
    );
    private readonly PortraitIndex<EncounterController> _encounters = new(PortraitObject.Alive);

    internal void Record(AndroidHeroPortraitSkin skin, Sprite? sprite)
    {
        if (PortraitObject.Alive(sprite))
            _skins.Set(sprite.GetInstanceID(), (sprite, skin));
    }

    internal void Observe(EncounterController encounter)
    {
        if (PortraitObject.Alive(encounter))
            _encounters.Set(encounter.GetInstanceID(), encounter);
    }

    internal bool TryResolve(Sprite sprite, [NotNullWhen(true)] out AndroidHeroPortraitSkin? skin)
    {
        skin = null;
        if (!PortraitObject.Alive(sprite) || !_skins.TryGet(sprite.GetInstanceID(), out var entry))
            return false;
        skin = entry.Skin;
        return !skin.NativeAnimated && skin.CharacterPrefab?.RuntimeKeyIsValid() == true;
    }

    internal static SpriteRenderer? Renderer(EncounterController? encounter)
    {
        var portrait = PortraitObject.Alive(encounter) ? encounter.Portrait : null;
        return PortraitObject.Alive(portrait) ? portrait.GetComponent<SpriteRenderer>() : null;
    }

    internal void Prune()
    {
        _skins.Prune();
        _encounters.Prune();
    }

    internal IEnumerable<EncounterController> Encounters => _encounters.Values;

    internal void Clear()
    {
        _skins.Clear();
        _encounters.Clear();
    }
}
