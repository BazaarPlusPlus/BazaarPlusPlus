namespace BazaarPlusPlus.Core.Game.Input;

public static class UiToolkitTextFocusSelectionGuard
{
    public static bool ShouldPreserveSelection(
        bool originalHandlesDrag,
        bool isUiToolkitPanelSelected,
        bool hasFocusedEditableTextInput
    ) => originalHandlesDrag || (isUiToolkitPanelSelected && hasFocusedEditableTextInput);
}
