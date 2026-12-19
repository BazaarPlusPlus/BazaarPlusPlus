using Il2CppSpine;

namespace BazaarPlusPlus.Android.Game.HeroPortraits;

internal sealed record AndroidPortraitBreakoutSampling(float[] Times, HashSet<int> StrictSlots)
{
    internal static AndroidPortraitBreakoutSampling? Create(
        Il2CppSpine.Animation animation,
        float poseTime
    )
    {
        var times = new SortedSet<float> { 0, poseTime, animation.Duration };
        for (var i = 1; i < 32; i++)
            times.Add(animation.Duration * i / 32);

        var timelines = animation.Timelines;
        var items = timelines.Items;
        // Renderer-wide order changes get sample budget before individual attachment changes.
        for (var index = 0; index < timelines.Count; index++)
        {
            var timeline = items[index]?.TryCast<DrawOrderTimeline>();
            if (timeline == null)
                continue;
            var drawOrders = timeline.DrawOrders;
            var frames = timeline.Frames;
            var orders = new HashSet<string>(StringComparer.Ordinal);
            for (var i = 0; i < timeline.FrameCount; i++)
            {
                var order = drawOrders[i];
                var key = order == null ? "setup" : string.Join(",", order.ToArray());
                if (orders.Add(key))
                    AddBoundary(times, frames[i]);
                if (times.Count > 64)
                    return null;
            }
        }

        var strict = new HashSet<int>();
        for (var index = 0; index < timelines.Count; index++)
        {
            var timeline = items[index]?.TryCast<AttachmentTimeline>();
            if (timeline == null)
                continue;
            var names = timeline.AttachmentNames;
            var frames = timeline.Frames;
            var proposed = new SortedSet<float>(times);
            var transitions = new HashSet<(bool Initial, string? Before, string? After)>();
            for (var i = 0; i < timeline.FrameCount; i++)
            {
                var before = i == 0 ? null : names[i - 1];
                var after = names[i];
                // Sample each transition once even when the flipbook repeats many times.
                if (transitions.Add((i == 0, before, after)))
                    AddBoundary(proposed, frames[i]);
                if (proposed.Count > 64)
                    break;
            }
            if (proposed.Count > 64)
                strict.Add(timeline.SlotIndex);
            else
                times = proposed;
        }
        return new AndroidPortraitBreakoutSampling(times.ToArray(), strict);
    }

    internal bool Allows(string? part)
    {
        if (StrictSlots.Count == 0)
            return true;
        var separator = part?.IndexOf(':') ?? -1;
        return separator > 0
            && int.TryParse(part!.Substring(0, separator), out var slot)
            && !StrictSlots.Contains(slot);
    }

    private static void AddBoundary(SortedSet<float> times, float time)
    {
        times.Add(time);
        times.Add(Math.Max(0, time - 0.001f));
    }
}
