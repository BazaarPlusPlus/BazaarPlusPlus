using Il2CppTheBazaar.UI.Tooltips;

namespace BazaarPlusPlus.Android.Patches;

internal static class PackageMerchantSummaryPatch
{
    internal static void Append(CardTooltipController controller, ref string text)
    {
        if (string.IsNullOrEmpty(text))
            return;

        try
        {
            if (
                AndroidPatchHost.Features?.EncounterPreview?.RenderPackageMerchant(
                    controller.CurrentCard,
                    text
                ) is
                { } passive
            )
                text = passive;
        }
        catch (Exception exception)
        {
            AndroidPatchHost.ReportProbeError("package_merchant_summary", exception);
        }
    }
}
