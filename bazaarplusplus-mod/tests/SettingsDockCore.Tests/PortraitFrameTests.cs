using BazaarPlusPlus.Core.Cards;
using BazaarPlusPlus.Core.Ui;
using Xunit;

namespace SettingsDockCore.Tests;

public sealed class PortraitFrameTests
{
    [Theory]
    [InlineData(CardHero.Pygmalien, .50f, .26f, .52f)]
    [InlineData(CardHero.Vanessa, .48f, .30f, .46f)]
    [InlineData(CardHero.Dooley, .50f, .42f, .72f)]
    [InlineData(CardHero.Jules, .53f, .25f, .48f)]
    [InlineData(CardHero.Stelle, .55f, .27f, .46f)]
    [InlineData(CardHero.Mak, .52f, .25f, .46f)]
    [InlineData(CardHero.Karnok, .45f, .37f, .54f)]
    [InlineData(CardHero.TheDragons, .52f, .36f, .62f)]
    public void Both_hosts_resolve_the_same_calibration(CardHero hero, float x, float y, float size)
    {
        var expected = new PortraitFocus(x, y, size);
        Assert.Equal(expected, PortraitFocus.For(hero));
        Assert.Equal(expected, PortraitFocus.For(hero.ToString()));
    }

    [Theory]
    [InlineData("Hero8")]
    [InlineData(" hero8 ")]
    [InlineData("TheDragons")]
    public void Both_dragon_names_frame_both_faces(string id) =>
        Assert.Equal(new PortraitFocus(.52f, .36f, .62f), PortraitFocus.For(id));

    [Fact]
    public void Common_and_unknown_ids_have_no_calibration()
    {
        Assert.Null(PortraitFocus.For(CardHero.Common));
        Assert.Null(PortraitFocus.For("Common"));
        Assert.Null(PortraitFocus.For((CardHero)99));
        Assert.Null(PortraitFocus.For("Unknown"));
        Assert.Null(PortraitFocus.For(null));
    }

    // A 300x160 sprite with asymmetric padding around 200x100 visible pixels.
    // Expected face centres are in sprite pixels from the bottom left.
    [Theory]
    [InlineData(CardHero.Pygmalien, 130, 94, 52)]
    [InlineData(CardHero.Vanessa, 126, 90, 46)]
    [InlineData(CardHero.Dooley, 130, 78, 72)]
    [InlineData(CardHero.Jules, 136, 95, 48)]
    [InlineData(CardHero.Stelle, 140, 93, 46)]
    [InlineData(CardHero.Mak, 134, 95, 46)]
    [InlineData(CardHero.Karnok, 120, 83, 54)]
    [InlineData(CardHero.TheDragons, 134, 84, 62)]
    public void Each_face_square_fills_the_mask_and_lands_at_its_centre(
        CardHero hero,
        float x,
        float y,
        float side
    )
    {
        var fit = PortraitFrame.Fit(
            (300, 160),
            (30, 20, 230, 120),
            (96, 96),
            PortraitFocus.For(hero)
        );
        var scale = 96f / side;
        Assert.Equal(300 * scale, fit.Width, .001f);
        Assert.Equal(160 * scale, fit.Height, .001f);
        Assert.Equal((150 - x) * scale, fit.OffsetX, .001f);
        Assert.Equal((80 - y) * scale, fit.OffsetY, .001f);
        Assert.Equal(0f, fit.OffsetX + (x / 300 - .5f) * fit.Width, .001f);
        Assert.Equal(0f, fit.OffsetY + (y / 160 - .5f) * fit.Height, .001f);
    }

    [Theory]
    [InlineData(92, 150)]
    [InlineData(150, 92)]
    public void Shorter_axis_fits_the_whole_square(float width, float height)
    {
        var fit = PortraitFrame.Fit(
            (300, 160),
            (30, 20, 230, 120),
            (width, height),
            PortraitFocus.For(CardHero.Vanessa)
        );
        Assert.Equal(new PortraitFrame(600, 320, 48, -20), fit);
    }

    [Theory]
    [InlineData(0, 0, 0, 0)]
    [InlineData(300, 200, 0, 0)]
    [InlineData(12, 20, 12, 44)]
    [InlineData(12, 20, 30, 20)]
    public void Missing_or_flat_mesh_uses_the_sprite_rectangle(
        float left,
        float bottom,
        float right,
        float top
    )
    {
        var fit = PortraitFrame.Fit(
            (300, 200),
            (left, bottom, right, top),
            (92, 92),
            PortraitFocus.For(CardHero.Vanessa)
        );
        Assert.Equal(new PortraitFrame(300, 200, 6, -40), fit);
    }

    [Fact]
    public void Encounter_keeps_the_bust_zoom_and_four_percent_headroom()
    {
        var fit = PortraitFrame.Fit((300, 160), (30, 20, 230, 120), (100, 100), null);
        // Width limits the fit to 0.5, then the old 1.4x zoom places the top at Y = 46.
        Assert.Equal(new PortraitFrame(210, 112, 14, 18), fit);
    }

    [Theory]
    [InlineData(0, 160, 96, 96)]
    [InlineData(300, 0, 96, 96)]
    [InlineData(300, 160, 0, 96)]
    [InlineData(300, 160, 96, 0)]
    public void Degenerate_source_or_frame_dimensions_return_empty_frame(
        float sourceWidth,
        float sourceHeight,
        float frameWidth,
        float frameHeight
    ) =>
        Assert.Equal(
            default,
            PortraitFrame.Fit(
                (sourceWidth, sourceHeight),
                (0, 0, sourceWidth, sourceHeight),
                (frameWidth, frameHeight),
                PortraitFocus.For(CardHero.Vanessa)
            )
        );
}
