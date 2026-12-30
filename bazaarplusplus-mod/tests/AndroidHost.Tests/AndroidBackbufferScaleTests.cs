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
        Assert.Equal(1f, AndroidBackbufferPolicy.ComputeScaleRatio(new(0, 0), new(2480, 2248)));
        Assert.Equal(
            1f,
            AndroidBackbufferPolicy.ComputeScaleRatio(new(2480, 2248), new(2480, 2248))
        );
        Assert.Equal(
            0.8f,
            AndroidBackbufferPolicy.ComputeScaleRatio(new(1984, 1798), new(2480, 2248)),
            2
        );
    }

    [Fact]
    public void Slightly_over_budget_display_is_not_skipped_by_readback_tolerance()
    {
        var state = new AndroidBackbufferState();
        var decision = state.Evaluate(1986, 1798, 1986, 1798);
        Assert.True(decision.ShouldApply);
        Assert.True(
            (long)decision.TargetWidth * decision.TargetHeight
                <= AndroidBackbufferPolicy.DefaultMaxBackbufferPixels
        );
    }

    [Fact]
    public void Under_budget_window_shrink_by_two_pixels_is_never_upscaled()
    {
        var state = new AndroidBackbufferState();
        Assert.False(state.Evaluate(2400, 1080, 2400, 1080).ShouldApply);
        var shrunk = state.Evaluate(2398, 1080, 2400, 1080);
        Assert.False(shrunk.ShouldApply);
        Assert.Equal((2398, 1080), (shrunk.TargetWidth, shrunk.TargetHeight));
        Assert.Equal(1f, shrunk.ScaleRatio);
    }

    [Fact]
    public void Unfolded_foldable_scales_restores_cover_and_rescales_even_when_reunfold_keeps_cover_size()
    {
        var state = new AndroidBackbufferState();

        var first = state.Evaluate(2480, 2248, 2480, 2248);
        Assert.True(first.ShouldApply);
        Assert.Equal((1984, 1798), (first.TargetWidth, first.TargetHeight));
        Assert.Equal(1f, first.ScaleRatio);
        Assert.True(state.IsAwaitingConfirmation);

        var settled = state.Evaluate(1984, 1798, 2480, 2248);
        Assert.False(settled.ShouldApply);
        Assert.Equal(0.8f, settled.ScaleRatio, 2);
        Assert.False(state.IsAwaitingConfirmation);
        Assert.True(state.TryGetRestoreSize(1984, 1798, 2480, 2248, out var rw, out var rh));
        Assert.Equal((2480, 2248), (rw, rh));

        var folded = state.Evaluate(1984, 1798, 2480, 1116);
        Assert.True(folded.ShouldApply);
        Assert.Equal((2480, 1116), (folded.TargetWidth, folded.TargetHeight));

        var coverSettled = state.Evaluate(2480, 1116, 2480, 1116);
        Assert.False(coverSettled.ShouldApply);
        Assert.Equal(1f, coverSettled.ScaleRatio);
        Assert.False(state.TryGetRestoreSize(2480, 1116, 2480, 1116, out _, out _));

        // Reunfold while Unity still holds fixed cover C: MUST re-apply T.
        var reunfoldPinned = state.Evaluate(2480, 1116, 2480, 2248);
        Assert.True(reunfoldPinned.ShouldApply);
        Assert.Equal((1984, 1798), (reunfoldPinned.TargetWidth, reunfoldPinned.TargetHeight));
        Assert.Equal((2480, 2248), (reunfoldPinned.NativeWidth, reunfoldPinned.NativeHeight));
    }

    [Fact]
    public void Late_superseded_cover_restore_after_quick_fold_unfold_is_corrected_without_sticking()
    {
        var state = new AndroidBackbufferState();
        // N/N -> T/N -> T/C (requests C) -> T/N (unfolded before C arrived) -> C/N (late C arrives!)
        Assert.True(state.Evaluate(2480, 2248, 2480, 2248).ShouldApply);
        Assert.False(state.Evaluate(1984, 1798, 2480, 2248).ShouldApply);
        var fold = state.Evaluate(1984, 1798, 2480, 1116);
        Assert.True(fold.ShouldApply);
        Assert.Equal((2480, 1116), (fold.TargetWidth, fold.TargetHeight));

        var quickUnfold = state.Evaluate(1984, 1798, 2480, 2248);
        Assert.False(quickUnfold.ShouldApply);
        Assert.Equal(0.8f, quickUnfold.ScaleRatio, 2);

        // Late C arrives on the 3rd tick after quickUnfold -> still corrected to T (full 3-tick window).
        Assert.False(state.Evaluate(1984, 1798, 2480, 2248).ShouldApply); // tick 1
        Assert.False(state.Evaluate(1984, 1798, 2480, 2248).ShouldApply); // tick 2
        var lateCover = state.Evaluate(2480, 1116, 2480, 2248); // tick 3
        Assert.True(lateCover.ShouldApply);
        Assert.Equal((1984, 1798), (lateCover.TargetWidth, lateCover.TargetHeight));
        Assert.Equal((2480, 2248), (lateCover.NativeWidth, lateCover.NativeHeight));

        // After the 3-tick window expires, a real split-screen window matching C is accepted without interference.
        var splitState = new AndroidBackbufferState();
        Assert.True(splitState.Evaluate(2480, 2248, 2480, 2248).ShouldApply);
        Assert.False(splitState.Evaluate(1984, 1798, 2480, 2248).ShouldApply);
        Assert.True(splitState.Evaluate(1984, 1798, 2480, 1116).ShouldApply);
        Assert.False(splitState.Evaluate(1984, 1798, 2480, 2248).ShouldApply);
        Assert.False(splitState.Evaluate(1984, 1798, 2480, 2248).ShouldApply); // tick 1
        Assert.False(splitState.Evaluate(1984, 1798, 2480, 2248).ShouldApply); // tick 2
        Assert.False(splitState.Evaluate(1984, 1798, 2480, 2248).ShouldApply); // tick 3 (window expires)
        var realWindow = splitState.Evaluate(2480, 1116, 2480, 2248); // tick 4
        Assert.False(realWindow.ShouldApply);
        Assert.Equal((2480, 1116), (realWindow.NativeWidth, realWindow.NativeHeight));
    }

    [Fact]
    public void Platform_resized_display_switch_still_corrects_late_unconfirmed_request()
    {
        // Forward: N/N (requests T) -> C/C (platform already resized) -> T/C (late T arrives!) -> C/C.
        var fwd = new AndroidBackbufferState();
        Assert.True(fwd.Evaluate(2480, 2248, 2480, 2248).ShouldApply);
        var folded = fwd.Evaluate(2480, 1116, 2480, 1116);
        Assert.False(folded.ShouldApply);
        Assert.Equal((2480, 1116), (folded.NativeWidth, folded.NativeHeight));

        var lateT = fwd.Evaluate(1984, 1798, 2480, 1116);
        Assert.True(lateT.ShouldApply);
        Assert.Equal((2480, 1116), (lateT.TargetWidth, lateT.TargetHeight));
        Assert.Equal((2480, 1116), (lateT.NativeWidth, lateT.NativeHeight));

        var settledC = fwd.Evaluate(2480, 1116, 2480, 1116);
        Assert.False(settledC.ShouldApply);
        Assert.Equal(1f, settledC.ScaleRatio);

        // Reverse: N/N -> T/N -> T/C (requests C) -> N/N (platform already resized back to N) -> C/N (late C!) -> T/N.
        var rev = new AndroidBackbufferState();
        Assert.True(rev.Evaluate(2480, 2248, 2480, 2248).ShouldApply);
        Assert.False(rev.Evaluate(1984, 1798, 2480, 2248).ShouldApply);
        Assert.True(rev.Evaluate(1984, 1798, 2480, 1116).ShouldApply);
        // Platform resized back to N/N -> requests T (attempt 1 on N) while preserving unconfirmed C.
        var backToN = rev.Evaluate(2480, 2248, 2480, 2248);
        Assert.True(backToN.ShouldApply);
        Assert.Equal((1984, 1798), (backToN.TargetWidth, backToN.TargetHeight));
        // Late C arrives before T -> corrected back to T, keeping N native!
        var lateC = rev.Evaluate(2480, 1116, 2480, 2248);
        Assert.True(lateC.ShouldApply);
        Assert.Equal((1984, 1798), (lateC.TargetWidth, lateC.TargetHeight));
        Assert.Equal((2480, 2248), (lateC.NativeWidth, lateC.NativeHeight));
        var settledT = rev.Evaluate(1984, 1798, 2480, 2248);
        Assert.False(settledT.ShouldApply);
        Assert.Equal(0.8f, settledT.ScaleRatio, 2);
    }

    [Fact]
    public void Tolerant_readback_never_bypasses_reapply_attempt_cap()
    {
        var state = new AndroidBackbufferState();
        // R=1984x1796 is within 2px of T=1984x1798 and <= budget.
        Assert.True(state.Evaluate(2480, 2248, 2480, 2248).ShouldApply); // attempt 1
        Assert.False(state.Evaluate(1984, 1796, 2480, 2248).ShouldApply);
        Assert.True(state.Evaluate(2480, 2248, 2480, 2248).ShouldApply); // attempt 2
        Assert.False(state.Evaluate(1984, 1796, 2480, 2248).ShouldApply);
        Assert.True(state.Evaluate(2480, 2248, 2480, 2248).ShouldApply); // attempt 3
        Assert.False(state.Evaluate(1984, 1796, 2480, 2248).ShouldApply);

        // 4th reset hits cap even though readbacks were R instead of exact T!
        var capped = state.Evaluate(2480, 2248, 2480, 2248);
        Assert.False(capped.ShouldApply);
        Assert.Equal(1f, capped.ScaleRatio);
    }

    [Fact]
    public void Invalid_display_at_startup_or_during_rotation_preserves_baselines_and_refuses_restore()
    {
        // Startup with unavailable Display defers scaling and refuses Dispose restore even after T/0.
        var bootState = new AndroidBackbufferState();
        Assert.False(bootState.Evaluate(2480, 2248, 0, 0).ShouldApply);
        Assert.False(bootState.Evaluate(1984, 1798, 0, 0).ShouldApply);
        Assert.False(bootState.TryGetRestoreSize(1984, 1798, 2480, 1116, out _, out _));
        Assert.False(bootState.TryGetRestoreSize(1984, 1798, 0, 0, out _, out _));

        // Rotation while Display is transiently 0/0 keeps exact 0.80 ratio on the 0/0 tick too!
        var rotState = new AndroidBackbufferState();
        Assert.True(rotState.Evaluate(2480, 2248, 2480, 2248).ShouldApply);
        Assert.False(rotState.Evaluate(1984, 1798, 2480, 2248).ShouldApply);
        var transientMissing = rotState.Evaluate(1798, 1984, 0, 0);
        Assert.False(transientMissing.ShouldApply);
        Assert.Equal(0.8f, transientMissing.ScaleRatio, 2);
        var recovered = rotState.Evaluate(1798, 1984, 2248, 2480);
        Assert.False(recovered.ShouldApply);
        Assert.Equal(0.8f, recovered.ScaleRatio, 2);
        Assert.True(rotState.TryGetRestoreSize(1798, 1984, 2248, 2480, out var rw, out var rh));
        Assert.Equal((2248, 2480), (rw, rh));
    }

    [Fact]
    public void Late_set_resolution_readback_claims_ratio_restore_and_preserves_attempt_budget()
    {
        var state = new AndroidBackbufferState();

        var t1 = state.Evaluate(2480, 2248, 2480, 2248);
        Assert.True(t1.ShouldApply);
        Assert.Equal(1f, t1.ScaleRatio);

        var t2 = state.Evaluate(2480, 2248, 2480, 2248);
        Assert.False(t2.ShouldApply);
        Assert.Equal(1f, t2.ScaleRatio);

        var t3 = state.Evaluate(1984, 1798, 2480, 2248);
        Assert.False(t3.ShouldApply);
        Assert.Equal(0.8f, t3.ScaleRatio, 2);
        Assert.True(state.TryGetRestoreSize(1984, 1798, 2480, 2248, out var rw, out var rh));
        Assert.Equal((2480, 2248), (rw, rh));

        Assert.True(state.Evaluate(2480, 2248, 2480, 2248).ShouldApply); // attempt 2
        Assert.False(state.Evaluate(1984, 1798, 2480, 2248).ShouldApply);
        Assert.True(state.Evaluate(2480, 2248, 2480, 2248).ShouldApply); // attempt 3
        Assert.False(state.Evaluate(1984, 1798, 2480, 2248).ShouldApply);
        Assert.False(state.Evaluate(2480, 2248, 2480, 2248).ShouldApply); // capped
    }

    [Fact]
    public void Windowed_rotation_preserves_window_aspect_and_dispose_checks_current_display()
    {
        var state = new AndroidBackbufferState();

        var w1 = state.Evaluate(2400, 1600, 2480, 2248);
        Assert.True(w1.ShouldApply);
        Assert.Equal((2314, 1542), (w1.TargetWidth, w1.TargetHeight));
        Assert.False(state.Evaluate(2314, 1542, 2480, 2248).ShouldApply);

        var rot = state.Evaluate(1542, 2314, 2248, 2480);
        Assert.False(rot.ShouldApply);
        Assert.Equal((1600, 2400), (rot.NativeWidth, rot.NativeHeight));
        Assert.True(state.TryGetRestoreSize(1542, 2314, 2248, 2480, out var rw, out var rh));
        Assert.Equal((1600, 2400), (rw, rh));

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
    public void Ignored_cover_restore_keeps_cover_native_and_accepts_late_cover_readback()
    {
        var state = new AndroidBackbufferState();
        Assert.True(state.Evaluate(2480, 2248, 2480, 2248).ShouldApply);
        Assert.False(state.Evaluate(1984, 1798, 2480, 2248).ShouldApply);

        var fold1 = state.Evaluate(1984, 1798, 2480, 1116);
        Assert.True(fold1.ShouldApply);
        Assert.Equal((2480, 1116), (fold1.TargetWidth, fold1.TargetHeight));

        var fold2 = state.Evaluate(1984, 1798, 2480, 1116);
        Assert.False(fold2.ShouldApply);
        Assert.Equal((2480, 1116), (fold2.NativeWidth, fold2.NativeHeight));

        var fold3 = state.Evaluate(2480, 1116, 2480, 1116);
        Assert.False(fold3.ShouldApply);
        Assert.Equal(1f, fold3.ScaleRatio);
    }
}
