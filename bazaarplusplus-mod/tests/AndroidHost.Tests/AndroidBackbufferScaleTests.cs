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
    public void Guard_cases_handle_zero_negative_narrow_and_tiny_budgets_without_throwing()
    {
        Assert.Equal((0, 0), AndroidBackbufferPolicy.ComputeTargetSize(0, 0));
        Assert.Equal((0, 1080), AndroidBackbufferPolicy.ComputeTargetSize(-10, 1080));
        Assert.Equal((2480, 2248), AndroidBackbufferPolicy.ComputeTargetSize(2480, 2248, 0));
        Assert.Equal((2, 2), AndroidBackbufferPolicy.ComputeTargetSize(4000, 1000, 4));
        Assert.Equal((1, 4), AndroidBackbufferPolicy.ComputeTargetSize(1, 8, 4));
        Assert.Equal((2, 2), AndroidBackbufferPolicy.ComputeTargetSize(100, 100, 1));
        Assert.Equal(1f, AndroidBackbufferPolicy.ComputeScaleRatio(0, 0, 2480, 2248));
        Assert.Equal(1f, AndroidBackbufferPolicy.ComputeScaleRatio(2480, 2248, 2480, 2248));
        Assert.Equal(0.8f, AndroidBackbufferPolicy.ComputeScaleRatio(1984, 1798, 2480, 2248), 2);
    }

    [Fact]
    public void Slightly_over_budget_display_is_not_skipped_by_readback_tolerance()
    {
        var state = new AndroidBackbufferState();
        // 1986 * 1798 = 3,570,828 > 3,570,000 even though target 1984x1796 is within 2px per axis.
        var decision = state.Evaluate(1986, 1798, 1986, 1798);
        Assert.True(decision.ShouldApply);
        Assert.True(
            (long)decision.TargetWidth * decision.TargetHeight
                <= AndroidBackbufferPolicy.DefaultMaxBackbufferPixels
        );
    }

    [Fact]
    public void Unfolded_foldable_scales_restores_cover_and_rescales_even_when_reunfold_keeps_cover_size()
    {
        var state = new AndroidBackbufferState();

        // N/N -> request T; ratio stays 1.0 until Screen actually reads back T.
        var first = state.Evaluate(2480, 2248, 2480, 2248);
        Assert.True(first.ShouldApply);
        Assert.Equal((1984, 1798), (first.TargetWidth, first.TargetHeight));
        Assert.Equal(1f, first.ScaleRatio);
        Assert.True(state.IsAwaitingConfirmation);

        // T/N -> settles at 0.80 and Dispose restores N.
        var settled = state.Evaluate(1984, 1798, 2480, 2248);
        Assert.False(settled.ShouldApply);
        Assert.Equal(0.8f, settled.ScaleRatio, 2);
        Assert.False(state.IsAwaitingConfirmation);
        Assert.True(state.TryGetRestoreSize(1984, 1798, 2480, 2248, out var rw, out var rh));
        Assert.Equal((2480, 2248), (rw, rh));

        // T/C -> fold to cover while pinned to T: restores native cover C.
        var folded = state.Evaluate(1984, 1798, 2480, 1116);
        Assert.True(folded.ShouldApply);
        Assert.Equal((2480, 1116), (folded.TargetWidth, folded.TargetHeight));

        // C/C -> settles on cover at ratio 1.0; Dispose does not touch cover.
        var coverSettled = state.Evaluate(2480, 1116, 2480, 1116);
        Assert.False(coverSettled.ShouldApply);
        Assert.Equal(1f, coverSettled.ScaleRatio);
        Assert.False(state.TryGetRestoreSize(2480, 1116, 2480, 1116, out _, out _));

        // C/N -> unfold back to N while Unity still holds our fixed cover size C: MUST re-apply T!
        var reunfoldPinned = state.Evaluate(2480, 1116, 2480, 2248);
        Assert.True(reunfoldPinned.ShouldApply);
        Assert.Equal((1984, 1798), (reunfoldPinned.TargetWidth, reunfoldPinned.TargetHeight));
        Assert.Equal((2480, 2248), (reunfoldPinned.NativeWidth, reunfoldPinned.NativeHeight));
    }

    [Fact]
    public void Ignored_cover_restore_keeps_cover_native_and_accepts_late_cover_readback()
    {
        var state = new AndroidBackbufferState();
        Assert.True(state.Evaluate(2480, 2248, 2480, 2248).ShouldApply);
        Assert.False(state.Evaluate(1984, 1798, 2480, 2248).ShouldApply);

        // Fold T/C -> requests C.
        var fold1 = state.Evaluate(1984, 1798, 2480, 1116);
        Assert.True(fold1.ShouldApply);
        Assert.Equal((2480, 1116), (fold1.TargetWidth, fold1.TargetHeight));

        // Second T/C while cover restore has not applied yet -> does NOT treat T as cover native or spam.
        var fold2 = state.Evaluate(1984, 1798, 2480, 1116);
        Assert.False(fold2.ShouldApply);
        Assert.Equal((2480, 1116), (fold2.NativeWidth, fold2.NativeHeight));

        // Late C/C readback settles cleanly at ratio 1.0.
        var fold3 = state.Evaluate(2480, 1116, 2480, 1116);
        Assert.False(fold3.ShouldApply);
        Assert.Equal(1f, fold3.ScaleRatio);
    }

    [Fact]
    public void Late_set_resolution_readback_claims_ratio_restore_and_preserves_attempt_budget()
    {
        var state = new AndroidBackbufferState();

        // Tick 1: N/N requests T (attempt 1), live ratio remains 1.0.
        var t1 = state.Evaluate(2480, 2248, 2480, 2248);
        Assert.True(t1.ShouldApply);
        Assert.Equal(1f, t1.ScaleRatio);

        // Tick 2: still N/N before async resize finishes -> pauses retries, keeps ratio 1.0.
        var t2 = state.Evaluate(2480, 2248, 2480, 2248);
        Assert.False(t2.ShouldApply);
        Assert.Equal(1f, t2.ScaleRatio);

        // Tick 3: T/N finally arrives -> claims T with ratio 0.80 and Dispose restore to N.
        var t3 = state.Evaluate(1984, 1798, 2480, 2248);
        Assert.False(t3.ShouldApply);
        Assert.Equal(0.8f, t3.ScaleRatio, 2);
        Assert.True(state.TryGetRestoreSize(1984, 1798, 2480, 2248, out var rw, out var rh));
        Assert.Equal((2480, 2248), (rw, rh));

        // Missing Display.main for one tick does not lose native baseline or ratio.
        var missingDisplay = state.Evaluate(1984, 1798, 0, 0);
        Assert.False(missingDisplay.ShouldApply);
        Assert.Equal(0.8f, missingDisplay.ScaleRatio, 2);
        Assert.Equal((2480, 2248), (missingDisplay.NativeWidth, missingDisplay.NativeHeight));

        // External resets still honor MaxReapplyAttempts=3 (attempt 1 already spent above).
        Assert.True(state.Evaluate(2480, 2248, 2480, 2248).ShouldApply); // attempt 2
        Assert.False(state.Evaluate(1984, 1798, 2480, 2248).ShouldApply);
        Assert.True(state.Evaluate(2480, 2248, 2480, 2248).ShouldApply); // attempt 3
        Assert.False(state.Evaluate(1984, 1798, 2480, 2248).ShouldApply);
        Assert.False(state.Evaluate(2480, 2248, 2480, 2248).ShouldApply); // capped!
    }

    [Fact]
    public void Windowed_rotation_preserves_window_aspect_and_dispose_checks_current_display()
    {
        var state = new AndroidBackbufferState();

        // Inset/windowed 2400x1600 (3.84M > 3.57M) on 2480x2248 display -> scales to 2314x1542.
        var w1 = state.Evaluate(2400, 1600, 2480, 2248);
        Assert.True(w1.ShouldApply);
        Assert.Equal((2314, 1542), (w1.TargetWidth, w1.TargetHeight));
        Assert.False(state.Evaluate(2314, 1542, 2480, 2248).ShouldApply);

        // Rotate 90 deg -> surface is 1542x2314 on 2248x2480 display: keeps 1600x2400 native, NOT 2248x2480!
        var rot = state.Evaluate(1542, 2314, 2248, 2480);
        Assert.False(rot.ShouldApply);
        Assert.Equal((1600, 2400), (rot.NativeWidth, rot.NativeHeight));
        Assert.True(state.TryGetRestoreSize(1542, 2314, 2248, 2480, out var rw, out var rh));
        Assert.Equal((1600, 2400), (rw, rh));

        // If phone folds (2480x1116) or Display is unavailable right before Dispose, refuse stale restore.
        Assert.False(state.TryGetRestoreSize(1542, 2314, 2480, 1116, out _, out _));
        Assert.False(state.TryGetRestoreSize(1542, 2314, 0, 0, out _, out _));
    }

    [Fact]
    public void Split_screen_preserves_window_and_never_upscales()
    {
        var state = new AndroidBackbufferState();
        var split = state.Evaluate(1240, 2248, 2480, 2248);
        Assert.False(split.ShouldApply);
        Assert.Equal((1240, 2248), (split.TargetWidth, split.TargetHeight));
        Assert.Equal(1f, split.ScaleRatio);
        Assert.False(state.TryGetRestoreSize(1240, 2248, 2480, 2248, out _, out _));
    }

    [Fact]
    public void Permanently_ignored_set_resolution_stays_quiet_at_ratio_one()
    {
        var state = new AndroidBackbufferState();
        Assert.True(state.Evaluate(2480, 2248, 2480, 2248).ShouldApply);
        var ignored = state.Evaluate(2480, 2248, 2480, 2248);
        Assert.False(ignored.ShouldApply);
        Assert.Equal(1f, ignored.ScaleRatio);
        var third = state.Evaluate(2480, 2248, 2480, 2248);
        Assert.False(third.ShouldApply);
        Assert.Equal(1f, third.ScaleRatio);
    }
}
