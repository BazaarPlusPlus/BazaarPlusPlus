#nullable enable

namespace BazaarPlusPlus.Game.Haptics;

public interface IHapticFeedbackSink
{
    bool IsAvailable { get; }

    void Prepare(HapticCue cue);

    void Trigger(HapticCue cue, float intensityScale = 1f, float sharpnessBias = 0f);
}
