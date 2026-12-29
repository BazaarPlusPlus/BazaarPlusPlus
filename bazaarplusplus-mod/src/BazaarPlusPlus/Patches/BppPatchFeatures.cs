#nullable enable
using BazaarPlusPlus.Game.CollectionPanel;
using BazaarPlusPlus.Game.EncounterPreview;
using BazaarPlusPlus.Game.HistoryPanel;
using BazaarPlusPlus.Game.LegendaryPosition;
using BazaarPlusPlus.Game.PostCombatImpact;
using BazaarPlusPlus.Game.RandomCosmetics;
using BazaarPlusPlus.Game.RunSkillImpact;
using BazaarPlusPlus.Game.Screenshots;
using BazaarPlusPlus.Game.SkillDetails;

namespace BazaarPlusPlus.Patches;

internal sealed class BppPatchFeatures
{
    internal BppPatchFeatures(
        EncounterPreviewModule encounterPreview,
        IEndOfRunCaptureWorkflow endOfRunCaptureWorkflow,
        PostCombatImpactModule postCombatImpact,
        DesktopRunSkillImpactFeed runSkillImpact,
        DesktopRankDisplayService rankDisplay
    )
    {
        EncounterPreview =
            encounterPreview ?? throw new ArgumentNullException(nameof(encounterPreview));
        EndOfRunCaptureWorkflow =
            endOfRunCaptureWorkflow
            ?? throw new ArgumentNullException(nameof(endOfRunCaptureWorkflow));
        RunSkillImpact = runSkillImpact ?? throw new ArgumentNullException(nameof(runSkillImpact));
        PostCombatImpact =
            postCombatImpact ?? throw new ArgumentNullException(nameof(postCombatImpact));
        RankDisplay = rankDisplay ?? throw new ArgumentNullException(nameof(rankDisplay));
    }

    internal HistoryPanelMenuEntry HistoryMenu { get; } = new();
    internal Game.Collections.CollectionOwnershipFilter CollectionOwnership { get; } = new();
    internal CollectionInspectionModule CollectionInspection { get; } = new();
    internal RandomCosmeticPoolService RandomCosmeticPool { get; } = new();
    internal DesktopSkillOverlayLayout SkillOverlayLayout { get; } = new();
    internal GameInterop.HeroPortraits.NativeHeroPortraitCatalog HeroPortraits { get; } = new();
    internal Game.SkillAnimations.SkillAnimationController? SkillAnimation { get; set; }
    internal Game.HeroPortraits.AnimatedHeroPortraitController? PortraitAnimation { get; set; }
    internal Mobile.Previews.TouchEnchantPreview<TheBazaar.Tooltips.CardTooltipData>? TouchEnchantPreview { get; set; }
    internal Action<BazaarGameClient.Domain.Models.Cards.Card?>? BeginTouchUpgradeTooltip { get; set; }
    internal Func<bool>? CanOpenLiveBuildPanelFromMonsterItem { get; set; }

    internal EncounterPreviewModule EncounterPreview { get; }
    internal IEndOfRunCaptureWorkflow EndOfRunCaptureWorkflow { get; }
    internal DesktopRunSkillImpactFeed RunSkillImpact { get; }
    internal PostCombatImpactModule PostCombatImpact { get; }
    internal DesktopRankDisplayService RankDisplay { get; }
}
