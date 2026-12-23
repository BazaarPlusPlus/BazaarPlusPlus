using BazaarPlusPlus.Infrastructure;
using BazaarPlusPlus.Infrastructure.Logging;
using UnityEngine;

namespace BazaarPlusPlus.Android.GameInterop.HeroPortraits;

internal static class AndroidPortraitTexture
{
    // Check before any cached setup can hide the native sprite.
    internal static bool CanCapture(Sprite sprite)
    {
        if (!PortraitObject.Alive(sprite) || !PortraitObject.Alive(sprite.texture))
            return false;
        if (sprite.packed)
        {
            BppLog.WarnEvent(
                new BppLogEvent(
                    BppLogFeatureScope.Android,
                    "android.hero_portrait.sprite_packed",
                    storm: ["sprite", "reason_code"]
                ),
                ("sprite", sprite.name),
                ("reason_code", "packed_sprite")
            );
            return false;
        }
        return true;
    }
}
