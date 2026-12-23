using BazaarPlusPlus.Infrastructure.HeroPortraits.Composition;
using Newtonsoft.Json;

namespace BazaarPlusPlus.Game.HeroPortraits;

// Skin IDs are collection metadata. Both hosts have the two Addressables GUIDs at render time.
public sealed record PortraitPreset(
    string Id,
    string Rig,
    string Portrait,
    string Animation,
    float Scale,
    float X,
    float Y,
    int Slots,
    string[] Parts,
    float LoopEnd = 0,
    float BottomLimit = 0,
    string[]? Hidden = null,
    Dictionary<string, float>? Reveal = null,
    bool ClipLeft = false,
    bool ClipRight = false,
    float? SideLimit = null
)
{
    public IEnumerable<string> ReferencedSlots =>
        Parts.Concat(Hidden ?? []).Concat(Reveal?.Keys.AsEnumerable() ?? []);

    public PortraitComposition Composition => new(Scale, X, Y);

    // The studio selects entire slots, including attachment swaps during the idle loop.
    public PortraitSlotPlan Plan(PortraitFrameGeometry frame) =>
        new(
            frame,
            LoopEnd,
            Parts,
            BottomLimit,
            Hidden,
            Reveal,
            ClipLeft,
            ClipRight,
            SideLimit ?? PortraitFrameGeometry.DefaultSideLimit
        );
}

public sealed record PortraitSlotPlan(
    PortraitFrameGeometry Frame,
    float LoopEnd,
    string[] Parts,
    float BottomLimit = 0,
    string[]? Hidden = null,
    Dictionary<string, float>? Reveal = null,
    bool ClipLeft = false,
    bool ClipRight = false,
    float SideLimit = PortraitFrameGeometry.DefaultSideLimit
)
{
    public float ExteriorLeft => ClipLeft ? Frame.Left : Frame.Left - Frame.Width * SideLimit;
    public float ExteriorRight => ClipRight ? Frame.Right : Frame.Right + Frame.Width * SideLimit;

    // Only selected foreground slots can cross the sill, measured in opening heights.
    public float ExteriorBottom => Frame.Bottom - Frame.Height * BottomLimit;
}

public static class PortraitPresets
{
    private static readonly Dictionary<string, PortraitPreset> Index = Load();

    public static IEnumerable<PortraitPreset> All => Index.Values;

    public static PortraitPreset? Find(string? rig, string? portrait)
    {
        if (rig == null || !Index.TryGetValue(rig, out var preset))
            return null;
        return string.Equals(preset.Portrait, portrait, StringComparison.OrdinalIgnoreCase)
            ? preset
            : null;
    }

    private static Dictionary<string, PortraitPreset> Load()
    {
        using var stream = typeof(PortraitPresets).Assembly.GetManifestResourceStream(
            "PortraitPresets.json"
        );
        using var reader = new StreamReader(stream!);
        return JsonConvert
            .DeserializeObject<PortraitPreset[]>(reader.ReadToEnd())!
            .ToDictionary(p => p.Rig, StringComparer.OrdinalIgnoreCase);
    }
}
