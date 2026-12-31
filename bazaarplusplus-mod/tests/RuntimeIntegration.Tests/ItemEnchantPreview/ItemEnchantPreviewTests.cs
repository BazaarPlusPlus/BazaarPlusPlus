using BazaarGameClient.Domain.Models.Cards;
using BazaarGameClient.Domain.Tooltips;
using BazaarGameShared.Domain.Cards;
using BazaarGameShared.Domain.Cards.Enchantments;
using BazaarGameShared.Domain.Cards.Item;
using BazaarGameShared.Domain.Core.Types;
using BazaarGameShared.Domain.Effect;
using BazaarGameShared.Domain.Effect.Actions;
using BazaarGameShared.Domain.Targeting;
using BazaarGameShared.Domain.Values;
using BazaarGameShared.Domain.Values.ReferenceValues;
using BazaarPlusPlus.Game.ItemEnchantPreview;
using BazaarPlusPlus.Game.ItemEnchantPreview.Preview;
using BazaarPlusPlus.Game.Tooltips;
using BazaarPlusPlus.GameInterop.Cards;
using BazaarPlusPlus.Patches.Tooltips;
using TheBazaar.Tooltips;
using Xunit;

namespace ItemEnchantPreview.Tests;

public sealed class ItemEnchantPreviewTests
{
    [Fact]
    public void Upgrade_preview_transition_follows_the_mode_change()
    {
        Assert(
            TooltipPreviewContentRefresh.ResolveUpgradePreviewTransition(
                canUpgrade: false,
                TooltipPreviewMode.Upgrade,
                TooltipPreviewMode.Normal
            ) == TooltipUpgradePreviewTransition.Exit,
            "Leaving upgrade mode must clear the controller preview even if the card can no longer upgrade."
        );
        Assert(
            TooltipPreviewContentRefresh.ResolveUpgradePreviewTransition(
                canUpgrade: false,
                TooltipPreviewMode.Normal,
                TooltipPreviewMode.Upgrade
            ) == TooltipUpgradePreviewTransition.None,
            "A card that cannot upgrade must not enter upgrade preview."
        );
        Assert(
            TooltipPreviewContentRefresh.ResolveUpgradePreviewTransition(
                canUpgrade: true,
                TooltipPreviewMode.Enchant,
                TooltipPreviewMode.Upgrade
            ) == TooltipUpgradePreviewTransition.Enter,
            "An upgradeable card should enter upgrade preview when Shift takes priority."
        );
        Assert(
            TooltipPreviewContentRefresh.ResolveUpgradePreviewTransition(
                canUpgrade: true,
                TooltipPreviewMode.Upgrade,
                TooltipPreviewMode.Upgrade
            ) == TooltipUpgradePreviewTransition.None,
            "An unchanged mode must not replay the preview transition."
        );
    }

    [Fact]
    public void Upgrade_preview_refreshes_only_for_the_card_under_the_cursor()
    {
        Assert(
            UpgradeTooltipScheduler.ShouldRefreshUpgradePreview(
                controllerStillOwnsCard: true,
                isCursorOverCard: true,
                previewActive: true
            ),
            "An active upgrade preview should refresh while the cursor still owns the same card."
        );
        Assert(
            !UpgradeTooltipScheduler.ShouldRefreshUpgradePreview(
                controllerStillOwnsCard: true,
                isCursorOverCard: false,
                previewActive: true
            ),
            "Toggle mode must not refresh a tooltip after the cursor has left the card."
        );
        Assert(
            !UpgradeTooltipScheduler.ShouldRefreshUpgradePreview(
                controllerStillOwnsCard: false,
                isCursorOverCard: true,
                previewActive: true
            ),
            "A recycled controller must not refresh the card that originally scheduled the coroutine."
        );
        Assert(
            !UpgradeTooltipScheduler.ShouldRefreshUpgradePreview(
                controllerStillOwnsCard: true,
                isCursorOverCard: true,
                previewActive: false
            ),
            "A disabled upgrade preview must stop a pending hover refresh."
        );
    }

    [Fact]
    public void Upgrade_preview_latch_releases_when_the_cursor_leaves_or_preview_ends()
    {
        Assert(
            UpgradePreviewCardLatch.ShouldReleaseLatch(
                isCursorOverCard: false,
                previewActive: true
            ),
            "Toggle mode must release the upgrade visual once the cursor leaves the card that entered it."
        );
        Assert(
            UpgradePreviewCardLatch.ShouldReleaseLatch(
                isCursorOverCard: true,
                previewActive: false
            ),
            "Deactivating upgrade preview must release every latched card visual."
        );
        Assert(
            !UpgradePreviewCardLatch.ShouldReleaseLatch(
                isCursorOverCard: true,
                previewActive: true
            ),
            "The card under the cursor keeps its upgrade visual while preview stays active."
        );
    }

    [Fact]
    public void Direct_touch_switch_keeps_only_the_incoming_cards_upgrade_until_close()
    {
        var previous = new ItemCard { Type = ECardType.Item };
        var incoming = new ItemCard { Type = ECardType.Item };
        var latched = new[] { previous, incoming };
        var released = latched.Where(card =>
            UpgradePreviewCardLatch.ShouldReleaseLatch(
                isCursorOverCard: ReferenceEquals(card, previous),
                previewActive: false,
                controllerCard: card,
                keepCard: incoming
            )
        );
        Assert(
            ReferenceEquals(released.Single(), previous),
            "A direct switch must preserve the incoming preview even before the cursor moves."
        );
        Assert(
            UpgradePreviewCardLatch.ShouldReleaseLatch(
                isCursorOverCard: true,
                previewActive: false,
                controllerCard: incoming
            ),
            "Closing the tooltip must release the incoming card too."
        );
    }

    [Fact]
    public void Candidate_selection_excludes_the_current_enchantment_and_honours_a_restriction()
    {
        var candidates = ItemEnchantPreviewCandidateSelector.SelectCandidates(
            currentEnchantment: EEnchantmentType.Heavy,
            allEnchantments: [EEnchantmentType.Heavy, EEnchantmentType.Icy, EEnchantmentType.Turbo]
        );

        Assert(
            candidates.SequenceEqual([EEnchantmentType.Icy, EEnchantmentType.Turbo]),
            "Candidate selection should dedupe inputs and exclude the current enchantment."
        );

        var restrictedToOffered = ItemEnchantPreviewCandidateSelector.SelectCandidates(
            currentEnchantment: EEnchantmentType.Heavy,
            allEnchantments: [EEnchantmentType.Heavy, EEnchantmentType.Icy, EEnchantmentType.Turbo],
            restrictToEnchantmentNames: ["icy"]
        );

        Assert(
            restrictedToOffered.SequenceEqual([EEnchantmentType.Icy]),
            "A pedestal restriction should keep only the offered enchant type(s), matched case-insensitively."
        );

        var emptyRestriction = ItemEnchantPreviewCandidateSelector.SelectCandidates(
            currentEnchantment: EEnchantmentType.Heavy,
            allEnchantments: [EEnchantmentType.Heavy, EEnchantmentType.Icy, EEnchantmentType.Turbo],
            restrictToEnchantmentNames: []
        );

        Assert(
            emptyRestriction.SequenceEqual([EEnchantmentType.Icy, EEnchantmentType.Turbo]),
            "An empty restriction (manual Ctrl / Always / empty random pool) should keep the full candidate list."
        );
    }

    [Fact]
    public void Eligibility_needs_an_owned_item_out_of_combat()
    {
        Assert(
            ItemEnchantPreviewEligibility.IsEligible(
                ECardType.Item,
                EInventorySection.Hand,
                isInCombat: false
            ),
            "Items in hand should be eligible for enchant previews."
        );

        Assert(
            !ItemEnchantPreviewEligibility.IsEligible(
                ECardType.Item,
                section: null,
                isInCombat: false
            ),
            "Items outside hand or stash should not be eligible."
        );

        Assert(
            !ItemEnchantPreviewEligibility.IsEligible(
                ECardType.Item,
                EInventorySection.Hand,
                isInCombat: true
            ),
            "Combat state should suppress enchant previews."
        );
    }

    [Fact]
    public void Recap_tooltips_suppress_the_enchant_preview_section()
    {
        Assert(
            !BppTooltipSectionRenderPatch.CanRenderEnchantPreview(
                isInCombat: false,
                isRecapViewOpen: true
            ),
            "Recap tooltips should suppress the appended enchant preview section."
        );
        Assert(
            BppTooltipSectionRenderPatch.CanRenderEnchantPreview(
                isInCombat: false,
                isRecapViewOpen: false
            ),
            "Ordinary out-of-combat tooltips should retain enchant previews."
        );
    }

    [Fact]
    public void Opponent_board_items_are_eligible()
    {
        var opponentBoardItem = new ItemCard { Type = ECardType.Item, Section = null };

        Assert(
            ItemEnchantPreviewEligibility.IsEligible(opponentBoardItem, isInCombat: false),
            "Opponent-board items without inventory ownership should still be eligible for enchant previews."
        );
    }

    [Fact]
    public void Snapshot_overlays_the_preview_enchantment_on_the_item()
    {
        var (_, snapshot) = Snapshot();

        Assert(
            snapshot.CurrentEnchantment == EEnchantmentType.Heavy,
            "Snapshot should retain the source card's current enchantment."
        );

        Assert(
            snapshot.PreviewEnchantment == EEnchantmentType.Icy,
            "Snapshot should track the target preview enchantment."
        );

        Assert(
            snapshot.PreviewAttributes[ECardAttributeType.DamageAmount] == 15,
            "Preview attributes should override the item's base attributes."
        );

        Assert(
            snapshot.PreviewAttributes[ECardAttributeType.Cooldown] == 4000,
            "Preview attributes should preserve unchanged item attributes."
        );

        Assert(
            snapshot.PreviewAttributes[ECardAttributeType.FreezeAmount] == 2000,
            "Preview attributes should include attributes introduced by the preview enchantment."
        );
    }

    [Fact]
    public void Preview_clone_leaves_the_source_card_alone()
    {
        var (itemCard, snapshot) = Snapshot();
        var previewCard = ItemEnchantPreviewCardCloneFactory.Create(itemCard, snapshot);
        previewCard.Attributes[ECardAttributeType.DamageAmount] = 42;

        Assert(
            previewCard.Enchantment == EEnchantmentType.Icy,
            "Preview clone should expose the target enchantment."
        );

        Assert(
            itemCard.Enchantment == EEnchantmentType.Heavy,
            "Preview clone should not mutate the source card's enchantment."
        );

        Assert(
            itemCard.Attributes[ECardAttributeType.DamageAmount] == 10,
            "Preview clone should not share attribute state with the source card."
        );
    }

    [Fact]
    public void Every_game_enchantment_uses_its_native_label_color()
    {
        var nativeColors = new Dictionary<EEnchantmentType, string>
        {
            [EEnchantmentType.Deadly] = "F4523C",
            [EEnchantmentType.Ethereal] = "2177E2",
            [EEnchantmentType.Fiery] = "FB943E",
            [EEnchantmentType.Golden] = "F5D021",
            [EEnchantmentType.Heavy] = "CDA06E",
            [EEnchantmentType.Icy] = "3EC8F8",
            [EEnchantmentType.Mystical] = "FF6DFA",
            [EEnchantmentType.Obsidian] = "B44177",
            [EEnchantmentType.Radiant] = "A5FF82",
            [EEnchantmentType.Restorative] = "8FE930",
            [EEnchantmentType.Shielded] = "F5D021",
            [EEnchantmentType.Shiny] = "FFFFFF",
            [EEnchantmentType.Tiny] = "F09FFF",
            [EEnchantmentType.Toxic] = "0EBE4E",
            [EEnchantmentType.Turbo] = "00EAC2",
            [EEnchantmentType.Mossy] = "8FE930",
        };
        var previewColors = Enum.GetValues<EEnchantmentType>()
            .ToDictionary(type => type, ItemEnchantPreviewFormatting.GetEnchantmentColorHex);
        Xunit.Assert.Equal(nativeColors, previewColors);
    }

    [Fact]
    public void Quest_only_tooltips_use_their_own_section_layout()
    {
        var questSectionLayout = BppTooltipSectionRenderPatch.ResolveSectionLayout(
            passiveText: "",
            questGroupCount: 1
        );
        Assert(
            questSectionLayout.SectionKey
                == BppTooltipSectionRenderPatch.EnchantAfterQuestSectionKey,
            "Quest-only tooltips should use their own cached section layout."
        );
        Assert(
            questSectionLayout.Style.SectionTopPaddingScale == 0f,
            "Quest rows already provide the native section seam, so the enchant clone must not add top padding."
        );
        Assert(
            questSectionLayout.Style.SourceBottomPaddingScale == 0f
                && questSectionLayout.Style.QuestGroupBottomPaddingScale == 0f,
            "Quest-only tooltips should remove the two host bottom paddings that stack below the last quest row."
        );
    }

    [Fact]
    public void Passive_text_keeps_the_native_section_spacing()
    {
        var passiveTextSectionLayout = BppTooltipSectionRenderPatch.ResolveSectionLayout(
            passiveText: "Passive effect",
            questGroupCount: 1
        );
        Assert(
            passiveTextSectionLayout.SectionKey
                == BppTooltipSectionRenderPatch.EnchantWithNativeSectionKey
                && passiveTextSectionLayout.Style.SectionTopPaddingScale == 1f
                && passiveTextSectionLayout.Style.SourceBottomPaddingScale == 0.5f
                && passiveTextSectionLayout.Style.QuestGroupBottomPaddingScale == null,
            "Passive text should retain its existing native-content spacing even when quest rows also exist."
        );
    }

    [Fact]
    public void Enchant_preview_sits_one_step_above_the_tooltip_clone() =>
        Assert(
            ItemEnchantPreviewTooltipLayerPolicy.ElevatedSortingOrder(150) == 151,
            "Enchant preview elevation should sit one step above the tooltip clone's own sorting order, not an absolute layer."
        );

    [Fact]
    public void Formatted_segments_carry_the_label_and_the_body()
    {
        var segment = Segment();

        Assert(
            segment.Text.Contains("Icy") && segment.Text.Contains("Freeze for 2 seconds"),
            "Formatted segments should contain both the enchantment label and rendered body text."
        );
        Assert(
            !segment.Text.Contains("·") && !segment.Text.Contains(" "),
            "Formatted enchantment previews should not reserve bullet or indentation space."
        );
    }

    [Fact]
    public void English_wrapped_lines_use_the_shared_line_height()
    {
        var englishLineHeightSegment = ItemEnchantPreviewFormatting.CreateSegment(
            EEnchantmentType.Icy,
            "<line-height=1.6em>Freeze for 2 seconds</line-height>"
        );

        Assert(
            englishLineHeightSegment.Text.Contains("<line-height=1.9em>")
                && !englishLineHeightSegment.Text.Contains("<line-height=1.6em>")
                && !englishLineHeightSegment.Text.Contains("<line-height=2.1em>"),
            "English enchant preview wrapped lines should use the shared line height."
        );
    }

    [Fact]
    public void Section_text_separates_entries_and_keeps_their_paragraphs()
    {
        var segment = Segment();
        var sectionText = ItemEnchantPreviewFormatting.BuildSectionText(
            new[]
            {
                segment,
                new TooltipSegment("<size=55%>second\r\n\r\nthird</size>", null, null, -1),
            }
        );
        Assert(
            sectionText
                == $"{segment.Text}<size=55%><line-height=2.1em>\n</line-height></size><size=55%>second\n\nthird</size>"
                && !sectionText.EndsWith("\n", StringComparison.Ordinal),
            "Section text should separate entries without flattening an entry's paragraphs or list lines."
        );
    }

    [Fact]
    public void Cache_keys_change_with_the_attributes_and_the_language()
    {
        var (_, snapshot) = Snapshot();
        var key1 = ItemEnchantPreviewCache.CreateKey(snapshot, "en");

        var changedSnapshot = new ItemEnchantPreviewSnapshot
        {
            CurrentEnchantment = snapshot.CurrentEnchantment,
            PreviewEnchantment = snapshot.PreviewEnchantment,
            PreviewAttributes = new Dictionary<ECardAttributeType, int>(snapshot.PreviewAttributes)
            {
                [ECardAttributeType.DamageAmount] = 99,
            },
        };

        var key2 = ItemEnchantPreviewCache.CreateKey(changedSnapshot, "en");

        Assert(key1 != key2, "Cache keys must change when preview-relevant attributes change.");
        Assert(
            key1 != ItemEnchantPreviewCache.CreateKey(snapshot, "zh-Hans"),
            "Cache keys must change with the game language, which switches live."
        );
    }

    public static TheoryData<string> PedestalEnchantmentNames =>
        new(BazaarPlusPlus.Core.GameState.PedestalEnchantCatalog.EnchantmentTypeNames);

    [Theory]
    [MemberData(nameof(PedestalEnchantmentNames))]
    public void Pedestal_catalog_enchantments_are_game_enum_members(string name) =>
        Assert(
            Enum.TryParse<EEnchantmentType>(name, ignoreCase: false, out _),
            $"The pedestal catalog's enchantment '{name}' must be an EEnchantmentType member."
        );

    [Fact]
    public void Board_cards_keep_their_saved_values_over_the_set_up()
    {
        var savedAbility = new TCardAbility
        {
            Id = "saved",
            Action = new TActionCardModifyAttribute
            {
                AttributeType = ECardAttributeType.BurnApplyAmount,
                Target = new TTargetCardSelf(),
                Value = new TReferenceValueCardAttribute
                {
                    AttributeType = ECardAttributeType.Custom_1,
                    Target = new TTargetCardSelf(),
                },
            },
        };
        var savedTemplate = new TCardItem
        {
            Id = Guid.NewGuid(),
            Type = ECardType.Item,
            StartingTier = ETier.Bronze,
            Abilities = new Dictionary<string, TCardAbility> { [savedAbility.Id] = savedAbility },
            Enchantments = new Dictionary<EEnchantmentType, TEnchantment>
            {
                [EEnchantmentType.Fiery] = new TEnchantment
                {
                    Attributes = new Dictionary<ECardAttributeType, int>
                    {
                        [ECardAttributeType.Custom_1] = 7,
                    },
                },
            },
            Tiers = new Dictionary<ETier, TCardTier>
            {
                [ETier.Bronze] = new TCardTier
                {
                    Attributes = new Dictionary<ECardAttributeType, int>
                    {
                        [ECardAttributeType.Custom_1] = 5,
                        [ECardAttributeType.Custom_2] = 6,
                    },
                },
            },
        };
        var boardInstance = new TCardInstanceItem
        {
            TemplateId = savedTemplate.Id,
            TemplateVersion = string.Empty,
            InstanceId = "saved",
            Tier = ETier.Bronze,
            EnchantmentType = EEnchantmentType.Fiery,
            Attributes = new Dictionary<ECardAttributeType, int>
            {
                [ECardAttributeType.Custom_1] = 25,
            },
        };
        var boardValues = boardInstance.Attributes!;
        var boardCard = new ItemCard { Template = savedTemplate, Type = ECardType.Item };

        // Model the native set-up mutating the instance dictionary before the card takes a new one.
        void BoardSetUp(Dictionary<ECardAttributeType, int> instanceValues)
        {
            boardCard.Attributes = instanceValues;
            foreach (var pair in savedTemplate.Tiers[ETier.Bronze].Attributes)
                boardCard.Attributes[pair.Key] = pair.Value;
            var attributes = TheBazaar.CardExtensions.BuildAttributeDictionaryForTier(
                boardCard,
                savedTemplate,
                ETier.Bronze
            );
            TheBazaar.CardExtensions.ApplyPreviewEnchantment(
                savedTemplate,
                boardCard,
                attributes,
                EEnchantmentType.Fiery
            );
            boardCard.Attributes = attributes;
        }
        var boardKept = NativeCardSetUp.Keep(boardInstance);
        BoardSetUp(boardValues);
        var boardWrote = boardKept.WriteOver(boardCard.Attributes);
        Assert(
            boardWrote,
            "A card with saved values reports the write, so its gems are drawn again."
        );
        Assert(
            boardCard.Attributes[ECardAttributeType.Custom_1] == 25,
            "A board card's saved value wins over everything the set-up wrote."
        );
        Assert(
            boardCard.Attributes[ECardAttributeType.Custom_2] == 6,
            "A board card keeps the template's value for what it did not save."
        );
        Assert(
            boardValues.Count == 1 && boardValues[ECardAttributeType.Custom_1] == 25,
            "The instance keeps its saved values, so rendering the same instance again shows them."
        );
        var boardToken = TooltipComponentAbility.Create(
            new TooltipContext(boardCard, savedTemplate, new ValueContext(null!, boardCard)),
            savedAbility.Id,
            null,
            0
        );
        Assert(
            boardToken?.Resolve() == 25f,
            "The board card's tooltip must resolve the saved value."
        );
        var templateBoardInstance = new TCardInstanceItem
        {
            TemplateId = savedTemplate.Id,
            TemplateVersion = string.Empty,
            InstanceId = "template",
            Tier = ETier.Bronze,
            EnchantmentType = EEnchantmentType.Fiery,
            Attributes = new Dictionary<ECardAttributeType, int>(),
        };
        var templateBoardKept = NativeCardSetUp.Keep(templateBoardInstance);
        BoardSetUp(templateBoardInstance.Attributes!);
        Assert(
            !templateBoardKept.WriteOver(boardCard.Attributes)
                && boardCard.Attributes[ECardAttributeType.Custom_1] == 7,
            "A board card with no saved values keeps what the set-up wrote."
        );
    }

    private static (ItemCard ItemCard, ItemEnchantPreviewSnapshot Snapshot) Snapshot()
    {
        var itemCard = new ItemCard
        {
            Type = ECardType.Item,
            Section = EInventorySection.Hand,
            Enchantment = EEnchantmentType.Heavy,
            Attributes =
            {
                [ECardAttributeType.DamageAmount] = 10,
                [ECardAttributeType.Cooldown] = 4000,
            },
        };

        var previewTemplate = new TEnchantment
        {
            Attributes =
            {
                [ECardAttributeType.DamageAmount] = 15,
                [ECardAttributeType.FreezeAmount] = 2000,
            },
        };

        var snapshot = ItemEnchantPreviewSnapshotFactory.Create(
            itemCard,
            EEnchantmentType.Icy,
            previewTemplate
        );
        return (itemCard, snapshot);
    }

    private static TooltipSegment Segment() =>
        ItemEnchantPreviewFormatting.CreateSegment(EEnchantmentType.Icy, "Freeze for 2 seconds");

    private static void Assert(bool condition, string message) =>
        Xunit.Assert.True(condition, message);
}
