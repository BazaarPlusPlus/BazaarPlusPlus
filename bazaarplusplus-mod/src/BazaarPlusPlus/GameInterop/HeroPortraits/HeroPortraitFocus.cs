#nullable enable
using BazaarGameShared.Domain.Core.Types;
using BazaarPlusPlus.Core.Ui;
using BazaarPlusPlus.GameInterop.Heroes;
using UnityEngine;

namespace BazaarPlusPlus.GameInterop.HeroPortraits;

internal static class HeroPortraitFocus
{
    internal static Color Glow(EHero hero) => HeroVisual.Resolve(hero.ToString()).Background;

    internal static PortraitFocus? For(EHero hero) => PortraitFocus.For(hero.ToString());
}
