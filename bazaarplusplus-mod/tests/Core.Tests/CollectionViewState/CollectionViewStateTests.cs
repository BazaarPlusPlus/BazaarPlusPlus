#nullable enable
using BazaarPlusPlus.Core.Cards;
using BazaarPlusPlus.Core.GameState;
using BazaarPlusPlus.Game.CollectionPanel;
using BazaarPlusPlus.Game.CollectionPanel.Data;
using BazaarPlusPlus.Game.CollectionPanel.Sources;
using BazaarPlusPlus.Game.CollectionPanel.Ui;
using BazaarPlusPlus.Game.Supporters;
using BazaarPlusPlus.Localization;
using BazaarPlusPlus.Tests;
using Xunit;

namespace CollectionViewStates.Tests;

// L is process-global. Each test installs it, and the assembly runs these tests serially.
public sealed class CollectionViewStateTests
{
    private readonly Guid vanessaTemplateId;
    private readonly CollectionSourceEntry vanessaSource;
    private readonly CollectionSourceEntry commonSource;
    private readonly DictionarySourceCatalog catalog;

    private readonly DictionarySourceCatalog vanessaOnlyDefaultMerchantCatalog;
    private readonly FakeGridPort grid;
    private readonly FakeDayTier dayTiers;
    private readonly RecordingHeroPreferenceStore prefs;

    public CollectionViewStateTests()
    {
        L.Install(() => "en", () => BppChineseLocaleMode.Mainland);

        vanessaTemplateId = Guid.NewGuid();
        vanessaSource = Source(
            "merchant:vanessa-only",
            CollectionSourceKind.Merchant,
            availableHeroes: new[] { CardHero.Vanessa },
            sourceTemplateIds: new[] { vanessaTemplateId }
        );
        commonSource = Source(
            "merchant:common-all",
            CollectionSourceKind.Merchant,
            availableHeroes: Array.Empty<CardHero>()
        );
        catalog = new DictionarySourceCatalog(vanessaSource, commonSource);

        vanessaOnlyDefaultMerchantCatalog = new DictionarySourceCatalog(
            Source(
                CollectionPanelSelectionState.DefaultMerchantSourceKey,
                CollectionSourceKind.Merchant,
                availableHeroes: new[] { CardHero.Vanessa }
            )
        );
        grid = new FakeGridPort();
        dayTiers = new FakeDayTier { Day = 5 };
        prefs = new RecordingHeroPreferenceStore();
    }

    private CollectionViewState CreateState() => new(grid, catalog, dayTiers, prefs);

    [Fact]
    public void AtlasSkillProgressRefreshesWithoutChangingTheSelectedTab()
    {
        var state = CreateState();
        var skill = Card("Opening", CardTier.Silver, CardType.Skill);
        var item = Card("Anchor", CardTier.Bronze);
        state.AcceptCatalog([skill, item]);
        state.SetActiveTab(CollectionTabKind.Skills);
        state.SetStamps(new Dictionary<Guid, int> { [skill.Id] = 0, [item.Id] = 0 });
        state.CycleStamps();
        Assert.Equal(skill.Id, Assert.Single(grid.LastPublishedCards).Id);
        state.SetStamps(new Dictionary<Guid, int> { [skill.Id] = 3, [item.Id] = 0 });
        Assert.Equal(CollectionTabKind.Skills, state.RefreshStamps().Model.ActiveTab);
        Assert.Empty(grid.LastPublishedCards);
        state.SetActiveTab(CollectionTabKind.Items);
        Assert.Equal(item.Id, Assert.Single(grid.LastPublishedCards).Id);
    }

    [Fact]
    public void AtlasFiltersRespectTierBoundariesAndIgnoreUnknownCards()
    {
        var state = CreateState();
        var cards = new[] { "none", "bronze", "silver", "gold", "diamond", "legendary", "unknown" }
            .Select(name => Card(name, CardTier.Bronze))
            .ToArray();
        var stamps = new Dictionary<Guid, int>
        {
            [cards[0].Id] = 0,
            [cards[1].Id] = 1,
            [cards[2].Id] = 2,
            [cards[3].Id] = 3,
            [cards[4].Id] = 4,
            [cards[5].Id] = 5,
        };
        state.AcceptCatalog(cards);
        Assert.Null(state.CycleStamps());
        state.SetStamps(stamps);
        string[] Names() =>
            grid.LastPublishedCards.Select(c => c.DisplayName).OrderBy(n => n).ToArray();
        state.CycleStamps();
        Assert.Equal(new[] { "none" }, Names());
        state.CycleStamps();
        Assert.Equal(new[] { "bronze", "none", "silver" }, Names());
        state.CycleStamps();
        Assert.Equal(new[] { "bronze", "gold", "none", "silver" }, Names());
        state.CycleStamps();
        Assert.Equal(7, Names().Length);
        state.CycleStamps();
        state.ResetFilters();
        Assert.Equal(7, Names().Length);
        state.CycleStamps();
        state.SetStamps(null);
        Assert.Null(state.RefreshStamps().Model.StampFilter);
        Assert.Equal(7, Names().Length);
    }

    [Fact]
    public void DisposeResetsPendingSearchAndLoadingAfterLocalizationShutdown()
    {
        var state = CreateState();
        state.BeginCatalogLoad();
        state.ToggleSearch();
        state.SetSearchQuery("hook");
        try
        {
            L.Reset();
            state.ResetForDispose();
        }
        finally
        {
            L.Install(() => "en", () => BppChineseLocaleMode.Mainland);
        }
        var model = state.Rebuild().Model;
        Assert.False(model.IsLoading);
        Assert.True(model.SearchExpanded);
        Assert.Equal("", model.SearchQuery);
        Assert.Null(state.TickSearch(1, false));
    }

    [Fact]
    public void Text_resolve_throws_when_L_is_not_installed()
    {
        try
        {
            L.Reset();
            Assert.Throws<InvalidOperationException>(() => CollectionPanelText.Title());
        }
        finally
        {
            LocalizationTestBootstrap.Install();
        }
    }

    [Fact]
    public void Toggle_hero_prunes_before_query_saves_and_resets_scroll()
    {
        grid.Reset();
        prefs.Reset();
        var state = CreateState();
        var cards = new[]
        {
            Card("Vanessa Item", CardTier.Bronze, heroes: new[] { CardHero.Vanessa }),
            Card("Dooley Item", CardTier.Bronze, heroes: new[] { CardHero.Dooley }),
        };
        state.AcceptCatalog(cards);
        // Select Vanessa first because normalization clears the Vanessa-only source under Common.
        state.ToggleHero(CardHero.Vanessa);
        prefs.Reset();
        state.ToggleSource(vanessaSource.SourceKey);
        AssertEqual(
            vanessaSource.SourceKey,
            state.Rebuild().Model.SelectedSourceKey,
            "Precondition: Vanessa-only source should be selected."
        );

        var publishesBefore = grid.PublishCount;
        var outcome = state.ToggleHero(CardHero.Dooley);
        AssertTrue(outcome != null, "ToggleHero must produce a render outcome.");
        AssertTrue(outcome!.ResetScroll, "ToggleHero must request list scroll reset.");
        AssertTrue(outcome.ResetControlsScroll, "ToggleHero must request controls scroll reset.");
        AssertTrue(prefs.SaveCount == 1, "ToggleHero must Save the effective hero preference.");
        AssertEqual(
            CardHero.Dooley,
            prefs.LastSaved,
            "ToggleHero Save must receive the effective hero."
        );
        AssertTrue(
            grid.PublishCount > publishesBefore,
            "ToggleHero must run the query (Publish) after filter mutation."
        );
        AssertEqual(
            null,
            outcome.Model.SelectedSourceKey,
            "Prune must clear a source invisible for the new hero before the query runs."
        );
        AssertEqual(
            1,
            grid.LastPublishedCards.Count,
            "After prune, query must apply the new hero filter without the pruned source."
        );
        AssertEqual(
            "Dooley Item",
            grid.LastPublishedCards[0].DisplayName,
            "Prune-before-query must leave only the new-hero matches."
        );
    }

    [Fact]
    public void Normalization_write_back()
    {
        grid.Reset();
        prefs.Reset();
        var state = CreateState();
        var cards = new[]
        {
            Card(
                "Tagged",
                CardTier.Bronze,
                tags: new[] { CardTag.Weapon },
                heroes: new[] { CardHero.Vanessa }
            ),
            Card("Untagged", CardTier.Bronze, heroes: new[] { CardHero.Vanessa }),
        };
        state.AcceptCatalog(cards);
        state.ToggleTag(CardTag.Weapon);
        state.ToggleTag(CardTag.Tool); // not present in catalog facets after acceptance
        var outcome = state.ToggleTier(CardTier.Bronze);
        AssertTrue(outcome != null, "ToggleTier must render.");
        AssertTrue(
            outcome!.Model.SelectedTags.Contains(CardTag.Weapon),
            "Normalization must retain available tags."
        );
        AssertFalse(
            outcome.Model.SelectedTags.Contains(CardTag.Tool),
            "Normalization must drop tags absent from facet availability."
        );
    }

    [Fact]
    public void Available_sources_follow_the_effective_hero()
    {
        grid.Reset();
        prefs.Reset();
        var state = CreateState();
        state.AcceptCatalog(
            new[]
            {
                Card("Item", CardTier.Bronze, heroes: new[] { CardHero.Vanessa, CardHero.Dooley }),
            }
        );
        AssertEqual(
            "merchant:common-all",
            string.Join("|", state.Rebuild().Model.AvailableSources.Select(s => s.SourceKey)),
            "The neutral hero should list only the sources available to Common."
        );

        state.ToggleHero(CardHero.Vanessa);
        AssertEqual(
            "merchant:common-all|merchant:vanessa-only",
            string.Join("|", state.Rebuild().Model.AvailableSources.Select(s => s.SourceKey)),
            "Changing the effective hero must change the available sources."
        );
    }

    [Fact]
    public void Pending_search_is_cancelled_by_a_confirmed_state_change()
    {
        grid.Reset();
        prefs.Reset();
        var state = CreateState();
        state.AcceptCatalog(
            new[] { Card("Sword", CardTier.Bronze, heroes: new[] { CardHero.Vanessa }) }
        );
        state.SetSearchQuery("sw");
        state.ToggleTier(CardTier.Silver);
        AssertTrue(
            state.TickSearch(1f, isComposing: false) == null,
            "A confirmed filter change must cancel the pending search debounce."
        );
    }

    [Fact]
    public void Same_value_no_op_keeps_pending_search_and_scroll()
    {
        grid.Reset();
        prefs.Reset();
        var state = CreateState();
        state.AcceptCatalog(
            new[] { Card("Sword", CardTier.Bronze, heroes: new[] { CardHero.Vanessa }) }
        );
        state.SetSearchQuery("pending");
        var publishesBefore = grid.PublishCount;

        var noopTab = state.SetActiveTab(CollectionTabKind.Items);
        AssertTrue(noopTab == null, "SetActiveTab same tab must return null (no-op).");
        AssertEqual(publishesBefore, grid.PublishCount, "Same-value no-op must not Publish/query.");

        var noopSort = state.SetSortPriority(CollectionSortPriority.Quality);
        AssertTrue(noopSort == null, "SetSortPriority same value must return null (no-op).");

        state.SetSearchQuery("pending");
        AssertTrue(
            state.TickSearch(1f, isComposing: false) != null,
            "Same-value no-ops and an unchanged search string must preserve the pending search."
        );
    }

    [Fact]
    public void Accept_catalog_after_an_open_normalizes_and_prunes_without_saving()
    {
        var acceptCards = new[]
        {
            Card("Only Vanessa", CardTier.Bronze, heroes: new[] { CardHero.Vanessa }),
        };

        grid.Reset();
        prefs.Reset();
        var state = CreateState();
        var opened = state.Open(
            CollectionOpenFacts.InRun(
                CardHero.Vanessa,
                7,
                Encounter(current: vanessaTemplateId),
                cachedCatalog: null,
                new[]
                {
                    new BPPSupporterSample { Name = "pat", Tier = 1 },
                }
            )
        );
        AssertEqual(7, opened.Render.Model.DayFilterValue, "Open must stamp the run day.");
        AssertEqual(
            7,
            state.Rebuild().Model.DayFilterValue,
            "The stamped run day holds until the first catalog query."
        );
        AssertEqual(
            "pat",
            opened.Render.Model.Supporters.Single().Name,
            "Open must carry the supporters into the model."
        );

        var outcome = state.AcceptCatalog(acceptCards);
        AssertEqual(
            (int?)5,
            outcome.Model.DayFilterValue,
            "The first catalog query re-reads the run day from the day-tier port."
        );
        AssertEqual(
            0,
            prefs.SaveCount,
            "AcceptCatalog must not write hero preference (normalize path)."
        );
        AssertTrue(outcome.Model.AvailableTags != null, "AcceptCatalog must recompute facets.");
        AssertTrue(
            outcome.Model.AvailableHeroes.Contains(CardHero.Vanessa),
            "AcceptCatalog must expose available heroes from the accepted catalog."
        );
        AssertEqual(
            vanessaSource.SourceKey,
            outcome.Model.SelectedSourceKey,
            "Visible source must survive AcceptCatalog prune."
        );

        grid.Reset();
        prefs.Reset();
        prefs.Stored = "Common";
        state = new CollectionViewState(grid, vanessaOnlyDefaultMerchantCatalog, dayTiers, prefs);
        opened = state.Open(
            CollectionOpenFacts.OutOfRun(cachedCatalog: null, Array.Empty<BPPSupporterSample>())
        );
        AssertEqual(null, opened.Selection.SelectedHero, "A remembered Common opens with no hero.");
        AssertEqual(
            CollectionPanelSelectionState.DefaultMerchantSourceKey,
            opened.Render.Model.SelectedSourceKey,
            "Open must not prune while the catalog is loading."
        );
        outcome = state.AcceptCatalog(acceptCards);
        AssertEqual(
            0,
            prefs.SaveCount,
            "AcceptCatalog prune path must still write zero preferences."
        );
        AssertEqual(
            null,
            outcome.Model.SelectedSourceKey,
            "AcceptCatalog must prune sources invisible for the effective hero."
        );
    }

    [Fact]
    public void Open_out_of_a_run_loads_the_remembered_hero_against_its_readiness()
    {
        var cards = new[] { Card("Mak Item", CardTier.Bronze, heroes: new[] { CardHero.Mak }) };

        grid.Reset();
        prefs.Reset();
        prefs.Stored = "Mak";
        var state = CreateState();
        var publishesBefore = grid.PublishCount;
        var opened = state.Open(
            CollectionOpenFacts.OutOfRun(cards, Array.Empty<BPPSupporterSample>())
        );
        AssertEqual(1, prefs.LoadCount, "An out-of-run open must load the remembered hero once.");
        AssertEqual(
            (CollectionCatalogReadiness?)CollectionCatalogReadiness.Accepted,
            prefs.LastLoadReadiness,
            "A cached catalog makes the preference load see Accepted readiness."
        );
        AssertEqual((CardHero?)CardHero.Mak, opened.Selection.SelectedHero, "Remembered Mak.");
        AssertEqual(0, prefs.SaveCount, "Open must never save the hero preference.");
        AssertEqual(publishesBefore, grid.PublishCount, "Open must not publish.");
        AssertTrue(opened.HeroPreferenceFailure == null, "A loading store reports no failure.");
        AssertTrue(opened.Render.ResetScroll, "Open must reset the list scroll.");
        AssertTrue(opened.Render.ResetControlsScroll, "Open must reset the controls scroll.");

        var accepted = state.AcceptCatalog(cards);
        AssertEqual(publishesBefore + 1, grid.PublishCount, "The accept must run the first query.");
        AssertEqual(
            "Mak Item",
            grid.LastPublishedCards.Single().DisplayName,
            "The accept of the cached list must publish the remembered hero's cards."
        );
        AssertEqual(
            (CardHero?)CardHero.Mak,
            accepted.Model.SelectedHero,
            "The accept of the cached list must keep the remembered hero."
        );
        AssertTrue(
            accepted.Model.AvailableHeroes.Contains(CardHero.Mak),
            "The accept of the cached list must keep the open's available heroes."
        );
        AssertEqual(0, prefs.SaveCount, "The accept of the cached list must not save.");
    }

    [Fact]
    public void Accepted_catalog_sorts_names_in_the_culture_order()
    {
        var names = new[] { "beta", "Delta", "alpha", "Gamma", "Älpha", "charlie", "Bravo" };
        // "alpha", "ALPHA" and "Alpha" compare equal ignoring case and share one rank; their sizes
        // differ, so the facet orders them and the expected sequence has no tie.
        CollectionCardVm[] BuildCards() =>
            names
                .Select(name => Card(name, CardTier.Bronze))
                .Append(Card("ALPHA", CardTier.Bronze, size: CardSize.Large))
                .Append(Card("Alpha", CardTier.Bronze, size: CardSize.Small))
                .ToArray();
        var expected = new[] { "Alpha" }
            .Concat(names.OrderBy(name => name, StringComparer.CurrentCultureIgnoreCase))
            .Append("ALPHA")
            .ToArray();
        grid.Reset();
        prefs.Reset();
        var state = CreateState();
        state.AcceptCatalog(BuildCards());
        AssertTrue(
            grid.LastPublishedCards.Select(card => card.DisplayName).SequenceEqual(expected),
            "The accepted catalog's ranked name order must match the culture comparison."
        );
        var unranked = CollectionFilterEngine.Apply(BuildCards(), new CollectionFilterState());
        AssertTrue(
            unranked.Select(card => card.DisplayName).SequenceEqual(expected),
            "An unranked list must sort names in the same culture order."
        );
    }

    [Fact]
    public void Accepted_list_state_wins_over_the_cached_open_list()
    {
        var cachedCards = new[]
        {
            Card("Old Tool", CardTier.Bronze, tags: new[] { CardTag.Tool }),
            Card("Old Vanessa", CardTier.Bronze, heroes: new[] { CardHero.Vanessa }),
        };
        var rebuiltCards = new[]
        {
            Card(
                "zeta Weapon",
                CardTier.Bronze,
                tags: new[] { CardTag.Weapon },
                heroes: new[] { CardHero.Vanessa }
            ),
            Card(
                "Alpha Weapon",
                CardTier.Bronze,
                tags: new[] { CardTag.Weapon },
                heroes: new[] { CardHero.Vanessa }
            ),
            Card("Dragon Item", CardTier.Bronze, heroes: new[] { CardHero.TheDragons }),
        };
        grid.Reset();
        prefs.Reset();
        var state = CreateState();
        var opened = state.Open(
            CollectionOpenFacts.OutOfRun(cachedCards, Array.Empty<BPPSupporterSample>())
        );
        AssertFalse(
            opened.Render.Model.AvailableHeroes.Contains(CardHero.TheDragons),
            "Precondition: the cached list has no Dragons cards."
        );
        AssertEqual(
            (CardHero?)CardHero.Vanessa,
            opened.Selection.SelectedHero,
            "Precondition: an out-of-run open without a remembered hero picks Vanessa."
        );
        var accepted = state.AcceptCatalog(rebuiltCards);
        AssertTrue(
            accepted.Model.AvailableHeroes.Contains(CardHero.TheDragons),
            "A different accepted list must recompute the available heroes."
        );
        AssertTrue(
            accepted.Model.AvailableTags.Contains(CardTag.Weapon)
                && !accepted.Model.AvailableTags.Contains(CardTag.Tool),
            "A different accepted list must recompute the facets."
        );
        AssertTrue(
            grid.LastPublishedCards.Select(card => card.DisplayName)
                .SequenceEqual(new[] { "Alpha Weapon", "zeta Weapon" }),
            "A different accepted list must be queried and sorted by its own names."
        );
    }

    [Fact]
    public void Stored_the_dragons_is_known_but_unavailable_without_dragons_cards()
    {
        var noDragons = new[]
        {
            Card("Vanessa Item", CardTier.Bronze, heroes: new[] { CardHero.Vanessa }),
        };
        grid.Reset();
        prefs.Reset();
        prefs.Stored = "TheDragons";
        var state = CreateState();
        var opened = state.Open(
            CollectionOpenFacts.OutOfRun(noDragons, Array.Empty<BPPSupporterSample>())
        );
        AssertEqual(
            (CollectionCatalogReadiness?)CollectionCatalogReadiness.Accepted,
            prefs.LastLoadReadiness,
            "The cached catalog must be accepted before the preference load."
        );
        AssertFalse(
            prefs.LastLoadHeroes!.Contains(CardHero.TheDragons),
            "The preference load must see the accepted roster, which lacks The Dragons."
        );
        AssertEqual(
            null,
            opened.Selection.SelectedHero,
            "A known-but-unavailable remembered hero opens with no hero."
        );

        grid.Reset();
        prefs.Reset();
        prefs.Stored = "TheDragons";
        state = CreateState();
        opened = state.Open(
            CollectionOpenFacts.OutOfRun(cachedCatalog: null, Array.Empty<BPPSupporterSample>())
        );
        AssertEqual(
            (CollectionCatalogReadiness?)CollectionCatalogReadiness.Loading,
            prefs.LastLoadReadiness,
            "No cached catalog makes the preference load see Loading readiness."
        );
        AssertEqual(
            (CardHero?)CardHero.TheDragons,
            opened.Render.Model.SelectedHero,
            "Open while loading keeps a known concrete remembered hero."
        );
        var accepted = state.AcceptCatalog(noDragons);
        AssertEqual(
            null,
            accepted.Model.SelectedHero,
            "The accepted roster normalizes an unavailable hero away."
        );
        AssertEqual(0, prefs.SaveCount, "Normalizing on accept must not save the preference.");
    }

    [Fact]
    public void Throwing_preference_store_opens_on_the_default_hero()
    {
        grid.Reset();
        prefs.Reset();
        prefs.ThrowOnLoad = true;
        var opened = CreateState()
            .Open(
                CollectionOpenFacts.OutOfRun(cachedCatalog: null, Array.Empty<BPPSupporterSample>())
            );
        AssertTrue(
            opened.HeroPreferenceFailure is InvalidOperationException,
            "Open must report the store's exception instead of throwing it."
        );
        AssertEqual(
            (CardHero?)CollectionPanelSelectionState.DefaultHero,
            opened.Selection.SelectedHero,
            "A failed preference load counts as absent and opens on the default hero."
        );
        AssertTrue(opened.Render.Model != null, "Open must still render after a failed load.");
    }

    [Fact]
    public void Open_in_a_run()
    {
        grid.Reset();
        prefs.Reset();
        prefs.Stored = "Mak";
        var opened = CreateState()
            .Open(
                CollectionOpenFacts.InRun(
                    CardHero.Dooley,
                    3,
                    EncounterIdsSnapshot.Empty,
                    cachedCatalog: null,
                    Array.Empty<BPPSupporterSample>()
                )
            );
        AssertEqual(0, prefs.LoadCount, "An in-run open must not load the remembered hero.");
        AssertEqual(
            new CollectionPanelSelectionState(
                CardHero.Dooley,
                CollectionPanelSelectionState.DefaultMerchantSourceKey,
                CollectionSourceKind.Merchant
            ),
            opened.Selection,
            "Without encounter ids (the Android host) a run opens on its hero and the default merchant."
        );
        AssertEqual(
            0,
            opened.Render.Model.EncounteredMerchantSourceKeys.Count,
            "Without encounter ids no merchant is marked encountered."
        );
    }

    [Fact]
    public void Open_in_a_run_trims_and_dedupes_encountered_merchants()
    {
        var aId = Guid.NewGuid();
        var bId = Guid.NewGuid();
        var cId = Guid.NewGuid();
        var merchantsCatalog = new DictionarySourceCatalog(
            Source("merchant:a", CollectionSourceKind.Merchant, sourceTemplateIds: new[] { aId }),
            Source(" merchant:a ", CollectionSourceKind.Merchant, sourceTemplateIds: new[] { bId }),
            Source("merchant:c", CollectionSourceKind.Merchant, sourceTemplateIds: new[] { cId })
        );
        grid.Reset();
        prefs.Reset();
        var opened = new CollectionViewState(grid, merchantsCatalog, dayTiers, prefs).Open(
            CollectionOpenFacts.InRun(
                CardHero.Vanessa,
                2,
                Encounter(choices: new[] { aId, bId, cId, aId }),
                cachedCatalog: null,
                Array.Empty<BPPSupporterSample>()
            )
        );
        var encountered = opened.Render.Model.EncounteredMerchantSourceKeys;
        AssertEqual(2, encountered.Count, "Each encountered merchant key must appear once.");
        AssertTrue(
            encountered.Contains("merchant:a") && encountered.Contains("merchant:c"),
            "Encountered merchant keys must be trimmed."
        );
    }

    [Fact]
    public void Open_resets_the_search_lifecycle()
    {
        grid.Reset();
        prefs.Reset();
        var state = CreateState();
        state.AcceptCatalog(
            new[] { Card("Sword", CardTier.Bronze, heroes: new[] { CardHero.Vanessa }) }
        );
        AssertFalse(state.ToggleSearch().Model.SearchExpanded, "Precondition: search collapsed.");
        state.SetSearchQuery("sw");
        var opened = state.Open(
            CollectionOpenFacts.OutOfRun(cachedCatalog: null, Array.Empty<BPPSupporterSample>())
        );
        AssertTrue(
            opened.Render.Model.SearchExpanded,
            "Open must return the search to its default expanded state."
        );
        AssertEqual(string.Empty, opened.Render.Model.SearchQuery, "Open must clear the query.");
        AssertTrue(
            state.TickSearch(1f, isComposing: false) == null,
            "Open must cancel a pending search debounce."
        );
    }

    [Fact]
    public void Cached_open_prunes_a_source_the_resolved_hero_cannot_see()
    {
        grid.Reset();
        prefs.Reset();
        var opened = CreateState()
            .Open(
                CollectionOpenFacts.OutOfRun(
                    new[] { Card("Item", CardTier.Bronze, heroes: new[] { CardHero.Vanessa }) },
                    Array.Empty<BPPSupporterSample>()
                )
            );
        AssertEqual(
            CollectionPanelSelectionState.DefaultMerchantSourceKey,
            opened.Selection.SelectedSourceKey,
            "Selection is the resolved open selection, before the prune."
        );
        AssertEqual(
            null,
            opened.Render.Model.SelectedSourceKey,
            "A cached open must prune an invisible source."
        );
    }

    [Fact]
    public void Close()
    {
        grid.Reset();
        prefs.Reset();
        var state = CreateState();
        state.Open(
            CollectionOpenFacts.OutOfRun(cachedCatalog: null, Array.Empty<BPPSupporterSample>())
        );
        state.BeginCatalogLoad();
        state.ToggleSearch();
        state.SetSearchQuery("sw");
        var publishesBefore = grid.PublishCount;
        var closed = state.Close();
        AssertTrue(
            closed.Model.IsLoading,
            "Close renders the loading state the panel closes with."
        );
        AssertTrue(
            closed.Model.SearchExpanded && closed.Model.SearchQuery.Length == 0,
            "Close must reset the search to its default expanded, empty state."
        );
        AssertTrue(
            state.TickSearch(1f, isComposing: false) == null,
            "Close must cancel a pending search debounce."
        );
        AssertFalse(closed.ResetScroll || closed.ResetControlsScroll, "Close resets no scroll.");
        AssertFalse(state.Rebuild().Model.IsLoading, "Close must clear the loading flag.");
        AssertEqual(publishesBefore, grid.PublishCount, "Close must not publish.");
        AssertEqual(
            CollectionCatalogReadiness.Loading,
            state.CatalogReadiness,
            "Close must leave catalog readiness alone."
        );

        AssertFalse(state.Close().Model.IsLoading, "A second Close is harmless.");

        var cards = new[] { Card("Sword", CardTier.Bronze, heroes: new[] { CardHero.Vanessa }) };
        state.Open(CollectionOpenFacts.OutOfRun(cards, Array.Empty<BPPSupporterSample>()));
        AssertEqual(
            1,
            state.AcceptCatalog(cards).Model.VisibleCount,
            "A reopen after Close renders the accepted cards."
        );
    }

    [Fact]
    public void Open_rejects_null_facts()
    {
        var state = CreateState();
        AssertThrows<ArgumentNullException>(() => state.Open(null!), "Open(null) must throw.");
        AssertThrows<ArgumentNullException>(
            () => CollectionOpenFacts.OutOfRun(null, null!),
            "OutOfRun must reject null supporters."
        );
        AssertThrows<ArgumentNullException>(
            () =>
                CollectionOpenFacts.InRun(
                    CardHero.Vanessa,
                    1,
                    EncounterIdsSnapshot.Empty,
                    null,
                    null!
                ),
            "InRun must reject null supporters."
        );
    }

    [Fact]
    public void Open_selection_over_a_built_source_catalog()
    {
        var ailaId1 = Guid.Parse("11111111-1111-1111-1111-111111111111");
        var ailaId2 = Guid.Parse("22222222-2222-2222-2222-222222222222");
        var globalMerchantId = Guid.Parse("33333333-3333-3333-3333-333333333333");
        var pygTrainerId = Guid.Parse("44444444-4444-4444-4444-444444444444");
        var collisionId = Guid.Parse("55555555-5555-5555-5555-555555555555");
        var entries = CollectionSourceCatalog.Build(
            $$"""
            {
              "schemaVersion": 1,
              "groups": [
                "generalist",
                "all-hero",
                "tag-type-specialist",
                "trainer"
              ],
              "entries": [
                {
                  "name": "Aila",
                  "kind": "Merchant",
                  "group": "tag-type-specialist",
                  "order": 0,
                  "availableHeroes": ["Vanessa"],
                  "description": "Sells Crit items",
                  "portraitTemplateId": "{{ailaId1}}",
                  "sourceTemplateIds": ["{{ailaId1}}", "{{ailaId2}}"],
                  "offerSegments": [{ "key": "normal", "kind": "Normal", "rule": { "heroMode": "SelectedHero", "hiddenTagsAny": ["Crit", "CritReference"] } }]
                },
                {
                  "name": "Aila",
                  "kind": "Merchant",
                  "group": "tag-type-specialist",
                  "order": 1,
                  "availableHeroes": ["Dooley"],
                  "description": "Sells Crit items",
                  "portraitTemplateId": "{{collisionId}}",
                  "sourceTemplateIds": ["{{collisionId}}"],
                  "offerSegments": [{ "key": "normal", "kind": "Normal", "rule": { "heroMode": "SelectedHero", "hiddenTagsAny": ["Crit", "CritReference"] } }]
                },
                {
                  "name": "Nufu",
                  "kind": "Merchant",
                  "group": "generalist",
                  "order": 0,
                  "availableHeroes": [],
                  "description": "Sells common items",
                  "portraitTemplateId": "{{globalMerchantId}}",
                  "sourceTemplateIds": ["{{globalMerchantId}}"],
                  "offerSegments": [{ "key": "normal", "kind": "Normal", "rule": { "heroMode": "SelectedHero" } }]
                },
                {
                  "name": "Professor Riggs",
                  "kind": "Trainer",
                  "group": "trainer",
                  "order": 0,
                  "availableHeroes": ["Pygmalien"],
                  "description": "Teaches skills",
                  "portraitTemplateId": "{{pygTrainerId}}",
                  "sourceTemplateIds": ["{{pygTrainerId}}"],
                  "offerSegments": [{ "key": "normal", "kind": "Normal", "rule": { "heroMode": "SelectedHero" } }]
                },
                {
                  "name": "Nufu",
                  "kind": "Merchant",
                  "group": "all-hero",
                  "order": 0,
                  "availableHeroes": [],
                  "description": "Second collision entry",
                  "portraitTemplateId": "66666666-6666-6666-6666-666666666666",
                  "sourceTemplateIds": ["66666666-6666-6666-6666-666666666666"],
                  "offerSegments": [{ "key": "normal", "kind": "Normal", "rule": { "heroMode": "AllHeroes" } }]
                }
              ]
            }
            """,
            _ => true
        );
        AssertEqual(5, entries.Count, "Precondition: the built catalog keeps all five entries.");
        var index = new CollectionSourceIndex(entries);
        var noDragonsCards = new[]
        {
            Card("Vanessa Item", CardTier.Bronze, heroes: new[] { CardHero.Vanessa }),
        };
        var dooleyAila = entries.Single(entry =>
            entry.Kind == CollectionSourceKind.Merchant
            && entry.Name == "Aila"
            && entry.AvailableHeroes.Contains(CardHero.Dooley)
        );
        var pygTrainer = entries.Single(entry =>
            entry.Kind == CollectionSourceKind.Trainer && entry.Name == "Professor Riggs"
        );
        var globalNufu = entries.First(entry =>
            entry.Kind == CollectionSourceKind.Merchant
            && entry.Name == "Nufu"
            && entry.OfferSegments[0].Rule.HeroMode == CollectionSourceHeroMode.SelectedHero
        );

        CollectionOpenOutcome OpenOn(CollectionOpenFacts facts, string? stored = null)
        {
            grid.Reset();
            prefs.Reset();
            prefs.Stored = stored;
            return new CollectionViewState(grid, index, dayTiers, prefs).Open(facts);
        }

        static CollectionOpenFacts OutOfRun(IReadOnlyList<CollectionCardVm>? cached = null) =>
            CollectionOpenFacts.OutOfRun(cached, Array.Empty<BPPSupporterSample>());

        static CollectionOpenFacts InRun(CardHero hero, EncounterIdsSnapshot encounter) =>
            CollectionOpenFacts.InRun(
                hero,
                1,
                encounter,
                cachedCatalog: null,
                Array.Empty<BPPSupporterSample>()
            );

        static CollectionPanelSelectionState Merchant(CardHero? hero, string sourceKey) =>
            new(hero, sourceKey, CollectionSourceKind.Merchant);

        AssertEqual(
            CollectionPanelSelectionState.Default,
            OpenOn(OutOfRun()).Selection,
            "Opening outside an in-game run should fall back to VAN + Jay Jay."
        );
        AssertEqual(
            (CardHero?)CardHero.TheDragons,
            OpenOn(OutOfRun(), stored: "TheDragons").Selection.SelectedHero,
            "Opening while the catalog loads should preserve a known concrete preference until an accepted roster can normalize it."
        );
        AssertEqual(
            Merchant(CardHero.Mak, CollectionPanelSelectionState.DefaultMerchantSourceKey),
            OpenOn(OutOfRun(noDragonsCards), stored: "Mak").Selection,
            "Opening outside a run should use the remembered explicit CollectionPanel hero."
        );
        AssertEqual(
            Merchant(null, CollectionPanelSelectionState.DefaultMerchantSourceKey),
            OpenOn(OutOfRun(noDragonsCards), stored: "Common").Selection,
            "Opening outside a run should preserve Common as a remembered hero."
        );
        AssertEqual(
            Merchant(null, CollectionPanelSelectionState.DefaultMerchantSourceKey),
            OpenOn(OutOfRun(noDragonsCards), stored: "TheDragons").Selection,
            "A known-but-unavailable preference should fall back to neutral for only the current session."
        );
        AssertEqual(
            CollectionPanelSelectionState.Default,
            OpenOn(OutOfRun(noDragonsCards), stored: "NotARealHero").Selection,
            "An invalid preference should behave like an absent first-open preference after deletion."
        );
        AssertEqual(
            Merchant(CardHero.Dooley, dooleyAila.SourceKey),
            OpenOn(
                InRun(CardHero.Dooley, Encounter(current: dooleyAila.SourceTemplateIds[0]))
            ).Selection,
            "Opening during a run should select the current concrete hero and merchant source."
        );
        var inRunWithRemembered = OpenOn(
            InRun(CardHero.Dooley, Encounter(current: dooleyAila.SourceTemplateIds[0])),
            stored: "Mak"
        );
        AssertEqual(
            Merchant(CardHero.Dooley, dooleyAila.SourceKey),
            inRunWithRemembered.Selection,
            "Opening during a run should keep the current run hero and source over a remembered hero."
        );
        AssertEqual(0, prefs.LoadCount, "Opening during a run must not load the remembered hero.");
        var atTrainer = OpenOn(InRun(CardHero.Pygmalien, Encounter(current: pygTrainerId)));
        AssertEqual(
            new CollectionPanelSelectionState(
                CardHero.Pygmalien,
                pygTrainer.SourceKey,
                CollectionSourceKind.Trainer
            ),
            atTrainer.Selection,
            "Opening during a run at a trainer should select the trainer source."
        );
        AssertEqual(
            CollectionTabKind.Skills,
            atTrainer.Render.Model.ActiveTab,
            "Opening during a run at a trainer should open the Skill tab."
        );
        AssertEqual(
            Merchant(CardHero.Vanessa, globalNufu.SourceKey),
            OpenOn(
                InRun(
                    CardHero.Vanessa,
                    Encounter(choices: new[] { globalMerchantId, pygTrainerId })
                )
            ).Selection,
            "Opening on the choice screen should select the first matching source in SelectionSet order."
        );
        AssertEqual(
            new CollectionPanelSelectionState(
                CardHero.Pygmalien,
                pygTrainer.SourceKey,
                CollectionSourceKind.Trainer
            ),
            OpenOn(
                InRun(
                    CardHero.Pygmalien,
                    Encounter(choices: new[] { pygTrainerId, globalMerchantId })
                )
            ).Selection,
            "Opening on a trainer choice should select the trainer source when it is the first visible match."
        );
        AssertEqual(
            Merchant(CardHero.Vanessa, CollectionPanelSelectionState.DefaultMerchantSourceKey),
            OpenOn(InRun(CardHero.Vanessa, Encounter(current: pygTrainerId))).Selection,
            "Opening during a run without a usable source should keep the run hero and fall back to Jay Jay."
        );
        AssertEqual(
            CollectionPanelSelectionState.Default,
            OpenOn(
                InRun(CardHero.Common, Encounter(current: dooleyAila.SourceTemplateIds[0]))
            ).Selection,
            "Opening during a run without a concrete hero should fall back to VAN + Jay Jay."
        );
    }

    [Fact]
    public void Tick_search_fires_after_debounce()
    {
        grid.Reset();
        prefs.Reset();
        var state = CreateState();
        state.AcceptCatalog(
            new[] { Card("Sword", CardTier.Bronze, heroes: new[] { CardHero.Vanessa }) }
        );
        state.SetSearchQuery("sw");
        AssertTrue(
            state.TickSearch(0.05f, isComposing: false) == null,
            "Debounce not elapsed yet."
        );
        var fired = state.TickSearch(0.20f, isComposing: false);
        AssertTrue(fired != null, "TickSearch must render once debounce elapses.");
        AssertTrue(fired!.ResetScroll, "Search refresh must reset list scroll.");
    }

    [Fact]
    public void Sources_are_flat_and_retain_roster_order_selection_and_encounter_state()
    {
        var jayId = Guid.NewGuid();
        var valpakId = Guid.NewGuid();
        var weaponsId = Guid.NewGuid();
        var jay = Source(
            "merchant:jay",
            CollectionSourceKind.Merchant,
            sourceTemplateIds: new[] { jayId }
        );
        var valpak = Source(
            "merchant:valpak",
            CollectionSourceKind.Merchant,
            sourceTemplateIds: new[] { valpakId }
        );
        var weapons = Source(
            "merchant:weapons",
            CollectionSourceKind.Merchant,
            sourceTemplateIds: new[] { weaponsId },
            tagsAny: new[] { CardTag.Weapon }
        );
        var sourceCatalog = new DictionarySourceCatalog(jay, valpak, weapons);
        var cards = new[]
        {
            Card(
                "Sword",
                CardTier.Bronze,
                tags: new[] { CardTag.Weapon },
                heroes: new[] { CardHero.Vanessa }
            ),
            Card("Map", CardTier.Bronze, heroes: new[] { CardHero.Vanessa }),
        };
        var supporters = Array.Empty<BPPSupporterSample>();
        var state = new CollectionViewState(grid, sourceCatalog, dayTiers, prefs);

        state.Open(CollectionOpenFacts.OutOfRun(cachedCatalog: null, supporters));
        var opened = state.AcceptCatalog(cards).Model;
        AssertEqual(
            "merchant:jay|merchant:valpak|merchant:weapons",
            string.Join("|", opened.AvailableSources.Select(source => source.SourceKey)),
            "AvailableSources keeps every source in roster order."
        );

        var picked = state.ToggleSource(valpak.SourceKey)!.Model;
        AssertEqual(
            valpak.SourceKey,
            picked.SelectedSourceKey,
            "Selecting a source keeps that source's own key."
        );
        AssertEqual(
            2,
            grid.LastPublishedCards.Count,
            "Selecting a source resolves its offer pool against the catalog."
        );

        var weaponsOnly = state.ToggleSource(weapons.SourceKey)!.Model;
        AssertEqual(
            weapons.SourceKey,
            weaponsOnly.SelectedSourceKey,
            "Switching sources keeps the newly selected source's own key."
        );
        AssertEqual(
            1,
            grid.LastPublishedCards.Count,
            "Switching to the weapon source narrows the result to weapon cards."
        );

        var cleared = state.ToggleSource(weapons.SourceKey)!.Model;
        AssertEqual(
            null,
            cleared.SelectedSourceKey,
            "Toggling the selected source again clears source selection."
        );

        var inRunState = new CollectionViewState(grid, sourceCatalog, dayTiers, prefs);
        inRunState.Open(
            CollectionOpenFacts.InRun(
                CardHero.Vanessa,
                3,
                Encounter(current: weaponsId, choices: new[] { valpakId }),
                cards,
                supporters
            )
        );
        var inRun = inRunState.AcceptCatalog(cards).Model;
        AssertEqual(
            weapons.SourceKey,
            inRun.SelectedSourceKey,
            "The current encounter remains the selected source."
        );
        AssertTrue(
            inRun.EncounteredMerchantSourceKeys.Contains(valpak.SourceKey),
            "A source encountered in the run remains marked by its own key."
        );
    }

    [Fact]
    public void ReleaseHiddenCatalog_ClearsCatalogGridAndSupportersAndReloadsCleanly()
    {
        var port = new TouchCollectionGridPort { ViewportWidth = 1200f };
        var valpakId = Guid.NewGuid();
        var valpak = Source(
            "merchant:valpak",
            CollectionSourceKind.Merchant,
            sourceTemplateIds: new[] { valpakId }
        );
        var sourceCatalog = new DictionarySourceCatalog(valpak);
        var initialCards = new[]
        {
            Card("Anchor", CardTier.Bronze, heroes: new[] { CardHero.Vanessa }),
            Card("Cutlass", CardTier.Silver, heroes: new[] { CardHero.Vanessa }),
        };
        var reloadedCards = new[]
        {
            Card("Crow's Nest", CardTier.Gold, heroes: new[] { CardHero.Vanessa }),
            Card("Harpoon", CardTier.Bronze, heroes: new[] { CardHero.Vanessa }),
            Card("Trebuchet", CardTier.Silver, heroes: new[] { CardHero.Vanessa }),
        };
        var supporter = new BPPSupporterSample { Name = "Tester", Tier = 1 };
        var state = new CollectionViewState(port, sourceCatalog, dayTiers, prefs);

        state.Open(
            CollectionOpenFacts.InRun(
                CardHero.Vanessa,
                2,
                Encounter(choices: new[] { valpakId }),
                initialCards,
                new[] { supporter }
            )
        );
        var beforeModel = state.AcceptCatalog(initialCards).Model;
        AssertEqual(2, state.CatalogCardCount, "Catalog is populated before release.");
        AssertEqual(2, port.Visible.Count, "Grid port holds visible cards before release.");
        AssertEqual(2, port.Layout.Count, "Grid layout holds card slots before release.");
        AssertEqual(1, beforeModel.Supporters.Count, "Supporters are populated before release.");
        AssertEqual(
            1,
            beforeModel.EncounteredMerchantSourceKeys.Count,
            "Encountered merchant keys are populated before release."
        );

        state.Close();
        state.ReleaseHiddenCatalog();

        AssertEqual(
            0,
            state.CatalogCardCount,
            "ReleaseHiddenCatalog drops retained catalog cards."
        );
        AssertEqual(
            CollectionCatalogReadiness.Loading,
            state.CatalogReadiness,
            "ReleaseHiddenCatalog resets readiness to Loading."
        );
        AssertEqual(0, port.Visible.Count, "ReleaseHiddenCatalog clears grid port visible cards.");
        AssertEqual(0, port.Layout.Count, "ReleaseHiddenCatalog clears grid layout slots.");
        var clearedModel = state.Rebuild().Model;
        AssertEqual(0, clearedModel.Supporters.Count, "ReleaseHiddenCatalog drops supporters.");
        AssertEqual(
            0,
            clearedModel.EncounteredMerchantSourceKeys.Count,
            "ReleaseHiddenCatalog clears encountered merchant keys."
        );

        var reopened = state.Open(
            CollectionOpenFacts.OutOfRun(cachedCatalog: null, Array.Empty<BPPSupporterSample>())
        );
        AssertEqual(0, reopened.Render.Model.VisibleCount, "Reopen starts empty while reloading.");
        var reloaded = state.AcceptCatalog(reloadedCards).Model;
        AssertEqual(
            3,
            state.CatalogCardCount,
            "Reopen accepts fresh catalog cleanly after release."
        );
        AssertEqual(3, port.Visible.Count, "Grid port repopulates fresh cards after reload.");
        AssertEqual(3, reloaded.VisibleCount, "Reopen renders fresh visible count.");
    }

    private static CollectionCardVm Card(
        string name,
        CardTier tier,
        CardType type = CardType.Item,
        CardSize size = CardSize.Medium,
        bool isPackage = false,
        IReadOnlyCollection<CardTag>? tags = null,
        IReadOnlyCollection<CardHiddenTag>? hiddenTags = null,
        IReadOnlyCollection<CardHero>? heroes = null
    ) =>
        new()
        {
            Id = Guid.NewGuid(),
            Type = type,
            Size = size,
            StartingTier = tier,
            Tags = tags ?? Array.Empty<CardTag>(),
            HiddenTags = hiddenTags ?? Array.Empty<CardHiddenTag>(),
            DisplayName = name,
            InternalName = name,
            Heroes = heroes ?? new[] { CardHero.Common },
            IsPackage = isPackage,
            SearchText = name,
        };

    private static CollectionSourceEntry Source(
        string sourceKey,
        CollectionSourceKind kind,
        IReadOnlyList<CardHero>? availableHeroes = null,
        IReadOnlyList<Guid>? sourceTemplateIds = null,
        IReadOnlyList<CardTag>? tagsAny = null
    ) =>
        new(
            sourceKey,
            kind,
            sourceKey,
            availableHeroes ?? Array.Empty<CardHero>(),
            string.Empty,
            Guid.NewGuid(),
            sourceTemplateIds ?? Array.Empty<Guid>(),
            new[]
            {
                new CollectionSourceOfferSegment(
                    "all",
                    CollectionSourceOfferSegmentKind.Normal,
                    string.Empty,
                    new CollectionSourceOfferRule(
                        CollectionSourceHeroMode.AllHeroes,
                        null,
                        null,
                        Array.Empty<CardSize>(),
                        tagsAny ?? Array.Empty<CardTag>(),
                        Array.Empty<CardTag>(),
                        Array.Empty<CardHiddenTag>(),
                        false,
                        Array.Empty<CardEnchantment>(),
                        Array.Empty<CardTag>(),
                        Array.Empty<CardHiddenTag>()
                    )
                ),
            },
            "test",
            0,
            0
        );

    private static void AssertEqual<T>(T expected, T actual, string message)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
            Assert.Fail($"{message} Expected {expected}, got {actual}.");
    }

    private static void AssertTrue(bool condition, string message)
    {
        if (!condition)
            Assert.Fail(message);
    }

    private static void AssertFalse(bool condition, string message) =>
        AssertTrue(!condition, message);

    private static void AssertThrows<TException>(Action action, string message)
        where TException : Exception
    {
        try
        {
            action();
        }
        catch (TException)
        {
            return;
        }
        Assert.Fail(message);
    }

    private static EncounterIdsSnapshot Encounter(
        Guid? current = null,
        IReadOnlyList<Guid>? choices = null
    ) =>
        new()
        {
            CurrentEncounterTemplateId = current,
            ChoiceSelectionEntryIds = Array.Empty<string>(),
            ChoiceSelectionTemplateIds = choices ?? Array.Empty<Guid>(),
        };
}

internal sealed class DictionarySourceCatalog : ICollectionSourceCatalog
{
    private readonly Dictionary<string, CollectionSourceEntry> _bySourceKey = new(
        StringComparer.Ordinal
    );

    private readonly List<CollectionSourceEntry> _entries = new();

    public DictionarySourceCatalog(params CollectionSourceEntry[] entries)
    {
        foreach (var entry in entries)
        {
            _bySourceKey[entry.SourceKey] = entry;
            _entries.Add(entry);
        }
    }

    public IReadOnlyList<CollectionSourceEntry> Entries => _entries;

    public bool TryGetBySourceKey(string sourceKey, out CollectionSourceEntry? entry) =>
        _bySourceKey.TryGetValue(sourceKey, out entry);

    public IEnumerable<CollectionSourceEntry> For(CollectionSourceKind kind, CardHero effectiveHero)
    {
        foreach (var entry in _entries)
        {
            if (entry.Kind != kind)
                continue;
            if (!entry.IsVisibleForHero(effectiveHero))
                continue;
            yield return entry;
        }
    }
}

internal sealed class FakeGridPort : ICollectionGridPort
{
    public bool Unavailable { get; set; }
    public int PublishCount { get; private set; }
    public IReadOnlyList<CollectionCardVm> LastPublishedCards { get; private set; } =
        Array.Empty<CollectionCardVm>();
    private CollectionGridProjection _last = CollectionGridProjection.Empty;
    private bool _hasPublished;

    public void Reset()
    {
        Unavailable = false;
        PublishCount = 0;
        LastPublishedCards = Array.Empty<CollectionCardVm>();
        _last = CollectionGridProjection.Empty;
        _hasPublished = false;
    }

    public CollectionGridProjection? Publish(
        IReadOnlyList<CollectionCardVm> cards,
        CollectionTabKind activeTab
    )
    {
        PublishCount++;
        if (Unavailable)
            return null;

        LastPublishedCards = cards;
        _last = new CollectionGridProjection(cards.Count, cards.Count * 10f);
        _hasPublished = true;
        return _last;
    }

    public CollectionGridProjection Current =>
        !_hasPublished || Unavailable ? CollectionGridProjection.Empty : _last;
}

internal sealed class FakeDayTier : ICollectionDayTierSource
{
    public int? Day { get; set; } = 1;

    public CollectionDayTiers Resolve() =>
        Day.HasValue
            ? new CollectionDayTiers(Day, CardTier.Diamond)
            : new CollectionDayTiers(null, null);
}

internal sealed class RecordingHeroPreferenceStore : ICollectionPanelHeroPreferenceStore
{
    public int SaveCount { get; private set; }
    public CardHero? LastSaved { get; private set; }

    public string? Stored { get; set; }
    public bool ThrowOnLoad { get; set; }
    public int LoadCount { get; private set; }
    public CollectionCatalogReadiness? LastLoadReadiness { get; private set; }
    public IReadOnlyCollection<CardHero>? LastLoadHeroes { get; private set; }

    public void Reset()
    {
        SaveCount = 0;
        LastSaved = null;
        Stored = null;
        ThrowOnLoad = false;
        LoadCount = 0;
        LastLoadReadiness = null;
        LastLoadHeroes = null;
    }

    public void Flush() { }

    public CollectionPanelHeroPreferenceLoadResult Load(
        CollectionCatalogReadiness catalogReadiness,
        IReadOnlyCollection<CardHero> availableHeroes
    )
    {
        LoadCount++;
        LastLoadReadiness = catalogReadiness;
        LastLoadHeroes = availableHeroes;
        if (ThrowOnLoad)
            throw new InvalidOperationException("Preference store unavailable.");
        return CollectionPanelHeroPreference.ResolveStored(
            hasStoredValue: Stored != null,
            raw: Stored,
            catalogReadiness,
            availableHeroes
        );
    }

    public void Save(CardHero hero)
    {
        SaveCount++;
        LastSaved = hero;
    }
}
