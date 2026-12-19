#nullable enable

namespace BazaarPlusPlus.Game.HeroPortraits;

// Keep the native sprite through an actual frame boundary while masks and native renderers activate.
public sealed class PortraitPublicationState
{
    private int? _stagedFrame;

    public void Stage(int frame) => _stagedFrame = frame;

    public bool CanPublish(int frame) => _stagedFrame.HasValue && frame > _stagedFrame.Value;

    public void Hide() => _stagedFrame = null;
}
