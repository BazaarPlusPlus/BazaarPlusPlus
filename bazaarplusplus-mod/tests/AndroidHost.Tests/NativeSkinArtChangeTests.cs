using BazaarPlusPlus.Mobile.Ui;
using Xunit;

namespace AndroidHost.Tests;

public sealed class NativeSkinArtChangeTests
{
    [Fact]
    public void NativeSkinArtChangeDoesNotRebuildWhenOptionalTagFrameIsAbsent()
    {
        var button = new FakeSprite();
        var frame = new FakeSprite();
        var selected = new FakeSprite();
        var tagFrame = new FakeSprite();
        static bool Alive(FakeSprite? s) => s is { Alive: true };
        static bool Same(FakeSprite a, FakeSprite b) => ReferenceEquals(a, b);

        // Optional TagFrame absent at build time and still absent: ZERO rebuilds.
        Assert.False(NativeSkinArtChange.HasLostBuiltSprite(button, selected, frame, null, Alive));
        Assert.False(
            NativeSkinArtChange.NeedsRebuild(
                button,
                selected,
                frame,
                null,
                button,
                selected,
                frame,
                null,
                Alive,
                Same
            )
        );

        // TagFrame later becomes available: rebuild once to adopt it.
        Assert.True(
            NativeSkinArtChange.NeedsRebuild(
                button,
                selected,
                frame,
                null,
                button,
                selected,
                frame,
                tagFrame,
                Alive,
                Same
            )
        );

        // Once built with TagFrame, identical sprites do not rebuild.
        Assert.False(
            NativeSkinArtChange.NeedsRebuild(
                button,
                selected,
                frame,
                tagFrame,
                button,
                selected,
                frame,
                tagFrame,
                Alive,
                Same
            )
        );

        // If a sprite used by the canvas is collected/destroyed, detect immediately.
        frame.Alive = false;
        Assert.True(
            NativeSkinArtChange.HasLostBuiltSprite(button, selected, frame, tagFrame, Alive)
        );
        Assert.True(
            NativeSkinArtChange.NeedsRebuild(
                button,
                selected,
                frame,
                tagFrame,
                button,
                selected,
                new FakeSprite(),
                tagFrame,
                Alive,
                Same
            )
        );
    }

    private sealed class FakeSprite
    {
        public bool Alive { get; set; } = true;
    }
}
