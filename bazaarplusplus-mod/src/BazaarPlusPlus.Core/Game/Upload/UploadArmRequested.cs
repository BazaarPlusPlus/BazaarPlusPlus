#nullable enable
namespace BazaarPlusPlus.Game.Upload;

public sealed class UploadArmRequested
{
    // Automatic bundle seals use the default. A manual flush may bypass power deferral.
    public bool ExplicitFlush { get; init; }
}
