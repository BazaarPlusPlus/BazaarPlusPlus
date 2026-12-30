#nullable enable
using BazaarPlusPlus.Android.Game;
using Xunit;

namespace AndroidHost.Tests;

public sealed class AndroidBackbufferScaleTests
{
    [Theory]
    [InlineData(2400, 1080, 2400, 1080)]
    [InlineData(2480, 1116, 2480, 1116)]
    [InlineData(1920, 1080, 1920, 1080)]
    [InlineData(2341, 1081, 2341, 1081)]
    public void Standard_phones_and_cover_screens_stay_at_native_resolution(
        int nativeW,
        int nativeH,
        int expectedW,
        int expectedH
    )
    {
        var (targetW, targetH) = AndroidBackbufferPolicy.ComputeTargetSize(nativeW, nativeH);
        Assert.Equal((expectedW, expectedH), (targetW, targetH));
    }

    [Theory]
    [InlineData(2480, 2248, 1984, 1798)]
    [InlineData(3120, 1440, 2780, 1284)]
    [InlineData(2960, 1848, 2390, 1492)]
    [InlineData(2176, 1812, 2070, 1724)]
    public void High_pixel_displays_cap_strictly_within_budget_with_even_dimensions(
        int nativeW,
        int nativeH,
        int expectedW,
        int expectedH
    )
    {
        var (targetW, targetH) = AndroidBackbufferPolicy.ComputeTargetSize(nativeW, nativeH);
        Assert.Equal((expectedW, expectedH), (targetW, targetH));
        Assert.Equal(0, targetW % 2);
        Assert.Equal(0, targetH % 2);
        Assert.True((long)targetW * targetH <= AndroidBackbufferPolicy.DefaultMaxBackbufferPixels);
        Assert.True(
            (long)targetW * targetH >= AndroidBackbufferPolicy.DefaultMaxBackbufferPixels * 0.99
        );
        var nativeAspect = (double)nativeW / nativeH;
        var targetAspect = (double)targetW / targetH;
        Assert.True(Math.Abs(targetAspect - nativeAspect) / nativeAspect < 0.005);
    }

    [Fact]
    public void Guard_cases_handle_zero_negative_and_tiny_budgets_without_throwing()
    {
        Assert.Equal((0, 0), AndroidBackbufferPolicy.ComputeTargetSize(0, 0));
        Assert.Equal((0, 1080), AndroidBackbufferPolicy.ComputeTargetSize(-10, 1080));
        Assert.Equal((2480, 2248), AndroidBackbufferPolicy.ComputeTargetSize(2480, 2248, 0));
        var (tinyW, tinyH) = AndroidBackbufferPolicy.ComputeTargetSize(4000, 1000, 4);
        Assert.Equal((2, 2), (tinyW, tinyH));
        Assert.Equal(1f, AndroidBackbufferPolicy.ComputeScaleRatio(0, 0, 2480, 2248));
        Assert.Equal(1f, AndroidBackbufferPolicy.ComputeScaleRatio(2480, 2248, 2480, 2248));
        Assert.Equal(0.8f, AndroidBackbufferPolicy.ComputeScaleRatio(1984, 1798, 2480, 2248), 2);
    }

    [Fact]
    public void Unfolded_foldable_scales_once_settles_and_restores_native_on_fold_and_dispose()
    {
        var state = new AndroidBackbufferState();

        // First tick on unfolded N6: apply 80% (1984x1798).
        var first = state.Evaluate(2480, 2248, 2480, 2248);
        Assert.True(first.ShouldApply);
        Assert.Equal((1984, 1798), (first.TargetWidth, first.TargetHeight));
        Assert.Equal(0.8f, first.ScaleRatio, 2);

        // Next tick after SetResolution settles: no-op, ratio stays 0.80.
        var settled = state.Evaluate(1984, 1798, 2480, 2248);
        Assert.False(settled.ShouldApply);
        Assert.Equal(0.8f, settled.ScaleRatio, 2);
        Assert.True(state.TryGetRestoreSize(1984, 1798, out var rw, out var rh));
        Assert.Equal((2480, 2248), (rw, rh));

        // Fold to cover screen (2480x1116 <= 3.57M) while surface is still pinned to 1984x1798:
        // policy restores native cover screen resolution cleanly.
        var folded = state.Evaluate(1984, 1798, 2480, 1116);
        Assert.True(folded.ShouldApply);
        Assert.Equal((2480, 1116), (folded.TargetWidth, folded.TargetHeight));
        Assert.Equal(1f, folded.ScaleRatio);

        // Cover screen settles at native; Dispose does not touch SetResolution.
        var coverSettled = state.Evaluate(2480, 1116, 2480, 1116);
        Assert.False(coverSettled.ShouldApply);
        Assert.Equal(1f, coverSettled.ScaleRatio);
        Assert.False(state.TryGetRestoreSize(2480, 1116, out _, out _));

        // Unfold back to 2480x2248: scales back to 1984x1798.
        var unfoldedAgain = state.Evaluate(2480, 2248, 2480, 2248);
        Assert.True(unfoldedAgain.ShouldApply);
        Assert.Equal((1984, 1798), (unfoldedAgain.TargetWidth, unfoldedAgain.TargetHeight));
    }

    [Fact]
    public void Rotation_preserves_scaled_ratio_without_redundant_resize()
    {
        var state = new AndroidBackbufferState();
        Assert.True(state.Evaluate(2480, 2248, 2480, 2248).ShouldApply);
        Assert.False(state.Evaluate(1984, 1798, 2480, 2248).ShouldApply);

        // 90-degree rotation rotates our 1984x1798 buffer to 1798x1984 on 2248x2480 display.
        var rotated = state.Evaluate(1798, 1984, 2248, 2480);
        Assert.False(rotated.ShouldApply);
        Assert.Equal(0.8f, rotated.ScaleRatio, 2);
        Assert.True(state.TryGetRestoreSize(1798, 1984, out var rw, out var rh));
        Assert.Equal((2248, 2480), (rw, rh));
    }

    [Fact]
    public void Split_screen_and_insets_preserve_window_aspect_and_never_upscale()
    {
        var state = new AndroidBackbufferState();

        // Split-screen half of N6 (1240x2248 = 2.79M <= 3.57M) stays untouched.
        var split = state.Evaluate(1240, 2248, 2480, 2248);
        Assert.False(split.ShouldApply);
        Assert.Equal((1240, 2248), (split.TargetWidth, split.TargetHeight));
        Assert.Equal(1f, split.ScaleRatio);
        Assert.False(state.TryGetRestoreSize(1240, 2248, out _, out _));

        // Window with cutout/bar inset (2400x2200 on 2480x2248 display) preserves exact 2400:2200 window aspect.
        var insetState = new AndroidBackbufferState();
        var inset = insetState.Evaluate(2400, 2200, 2480, 2248);
        Assert.True(inset.ShouldApply);
        Assert.Equal((2400, 2200), (inset.NativeWidth, inset.NativeHeight));
        Assert.True(
            (long)inset.TargetWidth * inset.TargetHeight
                <= AndroidBackbufferPolicy.DefaultMaxBackbufferPixels
        );
        Assert.True(
            Math.Abs((double)inset.TargetWidth / inset.TargetHeight - 2400.0 / 2200.0) < 0.01
        );
    }

    [Fact]
    public void Ignored_set_resolution_self_heals_ratio_without_retrying_forever()
    {
        var state = new AndroidBackbufferState();
        var first = state.Evaluate(2480, 2248, 2480, 2248);
        Assert.True(first.ShouldApply);
        Assert.Equal(0.8f, first.ScaleRatio, 2);

        // ROM ignored SetResolution: next tick still reports native 2480x2248.
        var ignored = state.Evaluate(2480, 2248, 2480, 2248);
        Assert.False(ignored.ShouldApply);
        Assert.Equal(1f, ignored.ScaleRatio);

        // Subsequent ticks also stay quiet without retry spam.
        var third = state.Evaluate(2480, 2248, 2480, 2248);
        Assert.False(third.ShouldApply);
        Assert.Equal(1f, third.ScaleRatio);
    }

    [Fact]
    public void External_reset_after_successful_apply_reapplies_up_to_cap()
    {
        var state = new AndroidBackbufferState();
        Assert.True(state.Evaluate(2480, 2248, 2480, 2248).ShouldApply);
        Assert.False(state.Evaluate(1984, 1798, 2480, 2248).ShouldApply);

        // External reset #1 after resume -> reapplies cleanly (attempt 2).
        Assert.True(state.Evaluate(2480, 2248, 2480, 2248).ShouldApply);
        Assert.False(state.Evaluate(1984, 1798, 2480, 2248).ShouldApply);

        // External reset #2 -> reapplies cleanly (attempt 3 == MaxReapplyAttempts).
        Assert.True(state.Evaluate(2480, 2248, 2480, 2248).ShouldApply);
        Assert.False(state.Evaluate(1984, 1798, 2480, 2248).ShouldApply);

        // External reset #3 hits retry cap -> yields gracefully at ratio 1.0 instead of ping-ponging.
        var capped = state.Evaluate(2480, 2248, 2480, 2248);
        Assert.False(capped.ShouldApply);
        Assert.Equal(1f, capped.ScaleRatio);
    }
}
