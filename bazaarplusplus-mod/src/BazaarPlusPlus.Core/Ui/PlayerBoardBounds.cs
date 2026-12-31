namespace BazaarPlusPlus.Core.Ui;

// Projected socket bounds in screen pixels, bottom-left origin.
public readonly record struct PlayerBoardBounds(float Left, float Bottom, float Right, float Top)
{
    public float Width => Right - Left;
    public float Height => Top - Bottom;
    public bool IsValid =>
        float.IsFinite(Left)
        && float.IsFinite(Bottom)
        && float.IsFinite(Right)
        && float.IsFinite(Top)
        && Right > Left
        && Top > Bottom;
}
