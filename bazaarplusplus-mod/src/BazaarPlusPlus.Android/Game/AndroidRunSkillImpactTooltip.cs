using BazaarPlusPlus.Android.CombatReplay;
using BazaarPlusPlus.Android.GameInterop;
using BazaarPlusPlus.Android.Patches;
using BazaarPlusPlus.Core.Config;
using BazaarPlusPlus.Core.RunContext;
using BazaarPlusPlus.Game.RunSkillImpact;
using BazaarPlusPlus.Localization;
using BazaarPlusPlus.Mobile;
using BazaarPlusPlus.Mobile.Previews;
using Il2CppBazaarGameShared.Domain.Core.Types;
using Il2CppTheBazaar.Tooltips;
using Il2CppTheBazaar.UI.Tooltips;
using UnityEngine.UI;

namespace BazaarPlusPlus.Android.Game;

internal sealed class AndroidRunSkillImpactTooltip(
    RunSkillImpactModule module,
    BppSettings settings,
    IRunContext runContext
)
{
    private readonly Dictionary<int, float> _floors = new();
    private string? _pending;

    public void Prepare(CardTooltipController controller, CardTooltipData? tooltipData)
    {
        _pending = null;
        if (
            AndroidPatchHost.Mode != AndroidPatchMode.Enabled
            || tooltipData == null
            || controller.IsPositioningSecondaryTooltip
            || !settings.EnableRunSkillImpactConfig.Value
            || !runContext.IsInGameRun
            || AndroidReplayGuard.IsActive
        )
            return;
        var card = tooltipData.CardInstance;
        if (card == null || card.Type != ECardType.Skill)
            return;
        var id = card.InstanceId?.Value;
        var skills = Il2CppTheBazaar.Data.Run?.Player?.Skills;
        if (string.IsNullOrEmpty(id) || skills == null)
            return;
        foreach (var skill in skills)
        {
            if (skill?.InstanceId?.Value != id)
                continue;
            _pending = module.TryFormatSkillTooltip(
                id,
                L.CurrentLanguageCode,
                L.CurrentMode,
                AndroidCardTemplateText.Title
            );
            return;
        }
    }

    public void Clear() => _pending = null;

    public void ApplyToPassive(
        EffectBlockRenderer renderer,
        string nativeText,
        int previewTextPercent
    )
    {
        var passive = renderer._passiveText;
        var label = passive?.textObject;
        if (_floors.Count != 0 && Il2CppUi.IsAlive(label))
        {
            var layout = label.GetComponent<LayoutElement>();
            if (layout != null && _floors.Remove(layout.GetInstanceID(), out var floor))
                layout.minHeight = floor;
        }
        var pending = _pending;
        Clear();
        if (string.IsNullOrEmpty(pending) || passive == null)
            return;
        var wrapped = TouchPreviewTextSize.Wrap(pending, previewTextPercent);
        renderer._passiveParentVisibility?.SetVisible(true);
        renderer._dividerParent?.SetActive(true);
        passive.SetText(
            string.IsNullOrEmpty(nativeText)
                ? wrapped
                : $"{nativeText}\n<size=40%> </size>\n{wrapped}"
        );
        Fit(passive.textObject);
    }

    // TMPTrueHeight leaves paragraph spacing out of the passive block's height.
    private void Fit(TMP_Text? label)
    {
        if (!Il2CppUi.IsAlive(label))
            return;
        var layout = label.GetComponent<LayoutElement>();
        if (layout == null)
            return;
        label.ForceMeshUpdate();
        var id = layout.GetInstanceID();
        if (!_floors.TryGetValue(id, out var floor))
            _floors[id] = floor = layout.minHeight;
        layout.minHeight = Math.Max(floor, label.renderedHeight);
    }
}
