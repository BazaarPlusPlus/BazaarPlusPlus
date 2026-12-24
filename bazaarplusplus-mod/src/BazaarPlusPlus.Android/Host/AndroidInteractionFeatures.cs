using BazaarPlusPlus.Android.GameInterop;
using BazaarPlusPlus.Android.Lobby;
using BazaarPlusPlus.Core.Config;
using BazaarPlusPlus.Mobile.NativeAdjustment;
using BazaarPlusPlus.Mobile.Previews;
using Il2CppTheBazaar.Tooltips;

namespace BazaarPlusPlus.Android.Host;

internal sealed record AndroidInteractionFeatures(
    AndroidTooltipPreviewHost TooltipPreviewHost,
    TouchPreviewSwitches PreviewSwitches,
    TouchEnchantPreview<CardTooltipData> EnchantPreview,
    TouchScreenFill ScreenFill,
    Game.AndroidEncounterPreview EncounterPreview,
    Game.HeroPortraits.AndroidAnimatedHeroPortraitController HeroPortraits,
    ISetting<int> PreviewTextSize,
    ISetting<bool> BilingualItemNames,
    Game.AndroidAggregateItemPreview AggregateItemPreview,
    Game.AndroidRunSkillImpactTooltip? RunSkillImpactTooltip,
    Game.AndroidQuestPreview QuestPreview,
    Game.AndroidCombatStatus CombatStatus,
    AndroidVersionCheck VersionCheck,
    AndroidUpdatePrompt UpdatePrompt,
    Game.Screenshots.AndroidEndOfRunCapture? EndOfRunCapture,
    ISetting<TooltipPositionPreset> TooltipPosition,
    ISetting<bool> EnableNameOverride,
    Game.AndroidRankDisplay? RankDisplay = null
)
{
    internal Game.Collections.CollectionOwnershipFilter CollectionOwnership { get; } = new();
}
