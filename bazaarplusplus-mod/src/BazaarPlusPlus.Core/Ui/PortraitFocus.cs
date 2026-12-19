#nullable enable
using BazaarPlusPlus.Core.Cards;
using BazaarPlusPlus.Core.GameState;

namespace BazaarPlusPlus.Core.Ui;

// The centre is measured from the top left of the visible art, as fractions of its
// width and height. Size is the square's side as a fraction of that height.
public readonly record struct PortraitFocus(float X, float Y, float Size)
{
    public static PortraitFocus? For(CardHero hero) => For(hero.ToString());

    // Chosen by eye so costumes, ornaments and weapons don't determine the crop.
    public static PortraitFocus? For(string? heroId) =>
        heroId switch
        {
            nameof(CardHero.Pygmalien) => new(.50f, .26f, .52f),
            nameof(CardHero.Vanessa) => new(.48f, .30f, .46f),
            nameof(CardHero.Dooley) => new(.50f, .42f, .72f),
            nameof(CardHero.Jules) => new(.53f, .25f, .48f),
            nameof(CardHero.Stelle) => new(.55f, .27f, .46f),
            nameof(CardHero.Mak) => new(.52f, .25f, .46f),
            // The spear tip is the top of the art.
            nameof(CardHero.Karnok) => new(.45f, .37f, .54f),
            // Keep both faces in the square.
            _ when TheDragonsHeroId.IsAlias(heroId) => new(.52f, .36f, .62f),
            _ => null,
        };

    // Bounds are pixel edges in bottom-left coordinates, so Y counts down from maxY.
    public (float CenterX, float CenterY, float Side) Square(
        float minX,
        float minY,
        float maxX,
        float maxY
    )
    {
        var height = maxY - minY;
        return (minX + (maxX - minX) * X, maxY - height * Y, height * Size);
    }
}
