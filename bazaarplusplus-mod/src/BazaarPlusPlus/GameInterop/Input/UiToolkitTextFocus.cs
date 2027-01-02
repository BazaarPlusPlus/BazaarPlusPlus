#nullable enable
using UnityEngine.UIElements;

namespace BazaarPlusPlus.GameInterop.Input;

internal static class UiToolkitTextFocus
{
    internal static bool HasEditableField(FocusController? controller, VisualElement? root = null)
    {
        var focused =
            controller?.GetLeafFocusedElement() as VisualElement
            ?? controller?.focusedElement as VisualElement;
        var field = focused as TextField ?? focused?.GetFirstAncestorOfType<TextField>();
        if (field is not { isReadOnly: false, enabledInHierarchy: true })
            return false;

        for (VisualElement? current = field; current != null; current = current.parent)
        {
            if (
                current.style.display.value == DisplayStyle.None
                || current.resolvedStyle.display == DisplayStyle.None
            )
                return false;
            if (current == root)
                return true;
        }

        return root == null;
    }
}
