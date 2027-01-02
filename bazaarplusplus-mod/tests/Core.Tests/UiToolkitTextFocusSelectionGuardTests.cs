using BazaarPlusPlus.Core.Game.Input;
using Xunit;

public sealed class UiToolkitTextFocusSelectionGuardTests
{
    [Theory]
    [InlineData(false, false, false, false)]
    [InlineData(false, false, true, false)]
    [InlineData(false, true, false, false)] // Button, read-only or hidden field
    [InlineData(false, true, true, true)]
    [InlineData(true, false, false, true)] // Native drag handler or no selection
    [InlineData(true, false, true, true)]
    [InlineData(true, true, false, true)]
    [InlineData(true, true, true, true)]
    public void Preserves_native_decision_or_editable_panel_focus(
        bool native,
        bool panel,
        bool editable,
        bool expected
    ) =>
        Assert.Equal(
            expected,
            UiToolkitTextFocusSelectionGuard.ShouldPreserveSelection(native, panel, editable)
        );
}
