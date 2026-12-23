using BazaarPlusPlus.Game.HeroPortraits;
using BazaarPlusPlus.Infrastructure.HeroPortraits.Composition;
using Xunit;

namespace PureBehavior.Tests;

public sealed class PortraitPresetTests
{
    [Theory]
    [InlineData(true, false, 0f, 1.4f)]
    [InlineData(false, true, -0.4f, 1f)]
    [InlineData(false, false, -0.4f, 1.4f)]
    public void Side_limits_are_independent(bool left, bool right, float min, float max)
    {
        var preset = PortraitPresets.All.First() with { ClipLeft = left, ClipRight = right };
        var plan = preset.Plan(new PortraitFrameGeometry(0, 0, 1, 1));
        Assert.Equal(min, plan.ExteriorLeft);
        Assert.Equal(max, plan.ExteriorRight);
    }

    [Fact]
    public void Catalog_has_unique_compatible_bindings_and_complete_slot_masks()
    {
        var all = PortraitPresets.All.ToArray();
        Assert.Equal(175, all.Length);
        Assert.Equal(all.Length, all.Select(p => Guid.Parse(p.Id)).Distinct().Count());
        foreach (var p in all)
        {
            Assert.Same(p, PortraitPresets.Find(p.Rig.ToUpperInvariant(), p.Portrait));
            Assert.Null(PortraitPresets.Find(p.Rig, "changed"));
            Assert.True(Guid.TryParseExact(p.Rig, "N", out _));
            Assert.True(Guid.TryParseExact(p.Portrait, "N", out _));
            Assert.True(float.IsFinite(p.X) && float.IsFinite(p.Y));
            Assert.InRange(p.Scale, 0.00001f, 10f);
            Assert.False(string.IsNullOrWhiteSpace(p.Animation));
            Assert.InRange(p.LoopEnd, 0, 30);
            Assert.InRange(p.Parts.Length, 0, p.Slots);
            Assert.Equal(p.Parts.Length, p.Parts.Distinct().Count());
            var plan = p.Plan(new PortraitFrameGeometry(0, 0, 1, 1));
            Assert.Equal(p.Hidden, plan.Hidden);
            Assert.Equal(p.Reveal, plan.Reveal);
            Assert.Empty((p.Hidden ?? []).Intersect(p.Parts));
            Assert.All(
                p.Reveal ?? new(),
                pair =>
                {
                    Assert.Contains(pair.Key, p.Parts);
                    Assert.InRange(pair.Value, 0.001f, 1f);
                }
            );
            Assert.InRange(plan.SideLimit, 0f, 0.5f);
            Assert.Equal(p.SideLimit ?? PortraitFrameGeometry.DefaultSideLimit, plan.SideLimit);
            Assert.InRange(p.BottomLimit, 0f, 0.12f);
            Assert.Equal(-p.BottomLimit, plan.ExteriorBottom);
            Assert.Same(p.Parts, plan.Parts);
        }
        Assert.Null(PortraitPresets.Find(null, null));
    }
}
