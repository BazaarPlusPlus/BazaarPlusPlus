using BazaarPlusPlus.Android.GameInterop;
using BazaarPlusPlus.Android.Host;
using BazaarPlusPlus.Game.EncounterPreview;
using BazaarPlusPlus.Mobile.Previews;
using Il2CppTheBazaar.UI.Tooltips;

namespace BazaarPlusPlus.Android.Patches;

internal static class EncounterPreviewPatch
{
    internal static void Append(CardTooltipController controller, ref string text)
    {
        if (string.IsNullOrEmpty(text))
            return;

        try
        {
            var features = AndroidPatchHost.Features;
            var content =
                Encounter(controller, text)
                ?? features?.AggregateItemPreview?.Render(controller.CurrentCard);
            if (!string.IsNullOrWhiteSpace(content))
                text += "\n" + TouchPreviewTextSize.Wrap(content, PreviewTextPercent(features));
        }
        catch (Exception exception)
        {
            AndroidPatchHost.ReportProbeError("encounter_preview", exception);
        }
    }

    internal static int PreviewTextPercent(AndroidInteractionFeatures? features) =>
        features?.PreviewTextSize.Value ?? TouchPreviewTextSize.DefaultPercent;

    private static string? Encounter(CardTooltipController controller, string text)
    {
        var card = controller.CurrentCard;
        if (
            AndroidPatchHost.Features?.EncounterPreview is not { } preview
            || card == null
            || !Guid.TryParse(card.TemplateId.ToString(), out var id)
            || !AndroidCardFacets.Type.TryToFacet(card.Type, out var type)
        )
            return null;
        var result = preview.Module.ResolveCard(new EncounterCardPreviewQuery(id, type, text));
        return result.Availability == EncounterPreviewAvailability.Available
            ? result.Content
            : null;
    }
}
