using BazaarPlusPlus.Game.FullRunReplay;
using BazaarPlusPlus.Mobile.Ui;
using UnityEngine;

namespace BazaarPlusPlus.Mobile.FullRunReplay;

// Both hosts compile this view. Stretch the fill inside the rim so resizing the dock
// preserves the fraction, including when the track uses a sprite-less Image.
internal sealed class FullRunProgressBar
{
    private const float Duration = .16f;
    private readonly RectTransform _fill;
    private float _from;
    private float _target = -1;
    private float _elapsed;

    public FullRunProgressBar(
        RectTransform track,
        float unit,
        float hitPadding,
        FullRunReplayHudSnapshot snapshot,
        FullRunReplayTransport transport,
        Action<RectTransform, Action<float, bool>> bind
    )
    {
        RectTransform Layer(string name, RectTransform parent, float inset, Color tint)
        {
            var pad = Vector2.one * (unit * inset);
            var layer = UiKit.Rect(name, parent, Vector2.zero, Vector2.one, pad, -pad);
            UiKit.Fill(layer, tint, false);
            return layer;
        }

        var hit = UiKit.Rect(
            "Scrub",
            track,
            Vector2.zero,
            Vector2.one,
            new(0, -hitPadding * unit),
            new(0, hitPadding * unit)
        );
        UiKit.HitArea(hit);
        bind(hit, transport.Scrub);
        var rim = Layer("Rim", track, 0, InGameTheme.RuleStrong);
        var well = Layer("Well", rim, 1, InGameTheme.Panel);
        _fill = Layer("Fill", well, 0, InGameTheme.ChipActive);
        var glint = Layer("Highlight", _fill, 0, InGameTheme.AccentBright);
        glint.anchorMin = new Vector2(0, .55f);
        void TickMark(int index, bool combat)
        {
            var x = ReplayTrack.Position(index, snapshot.TotalSteps);
            var half = unit * (combat ? 1.2f : .55f);
            var extra = unit * (combat ? 3 : 1);
            var tick = UiKit.Rect(
                combat ? "Combat" : "Day",
                track,
                new(x, 0),
                new(x, 1),
                new(-half, -extra),
                new(half, extra)
            );
            UiKit.Fill(
                tick,
                combat
                    ? InGameTheme.AccentBright
                    : InGameTheme.WithAlpha(InGameTheme.InkBright, .64f),
                false
            );
        }
        foreach (var day in snapshot.DaySegments)
            TickMark(day.StartStepIndex, false);
        foreach (var index in snapshot.CombatStepIndices)
            TickMark(index, true);
    }

    public void Set(float fraction)
    {
        if (fraction == _target)
            return;
        _from = _target < 0 ? fraction : _fill.anchorMax.x;
        _target = fraction;
        _elapsed = _from == _target ? Duration : 0;
        _fill.anchorMax = new Vector2(_from, 1);
    }

    public void Tick()
    {
        if (_elapsed >= Duration)
            return;
        _elapsed = Mathf.Min(Duration, _elapsed + Time.unscaledDeltaTime);
        _fill.anchorMax = new Vector2(Mathf.SmoothStep(_from, _target, _elapsed / Duration), 1);
    }
}
