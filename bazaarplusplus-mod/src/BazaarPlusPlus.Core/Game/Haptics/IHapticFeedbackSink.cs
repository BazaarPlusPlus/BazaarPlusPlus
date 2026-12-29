#nullable enable

namespace BazaarPlusPlus.Game.Haptics;

public interface IHapticFeedbackSink
{
    bool IsAvailable { get; }

    void Prepare(HapticCue cue);

    void Trigger(HapticCue cue);
}
