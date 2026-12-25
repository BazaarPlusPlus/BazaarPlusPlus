using BazaarGameShared.Domain.Cards;
using BazaarGameShared.Domain.Cards.Encounter.Event;
using BazaarGameShared.Domain.Cards.Item;
using BazaarGameShared.Domain.Cards.Skill;
using BazaarGameShared.Domain.Core;
using BazaarGameShared.Domain.Core.Types;
using BazaarGameShared.Domain.Durations;
using BazaarGameShared.Domain.Effect;
using BazaarGameShared.Domain.Effect.Actions;
using BazaarGameShared.Domain.Effect.AuraActions;
using BazaarGameShared.Domain.Effect.Trigger;
using BazaarGameShared.Domain.Prerequisites;
using BazaarGameShared.Domain.Prerequisites.Conditionals;
using BazaarGameShared.Domain.Runs;
using BazaarGameShared.Domain.Spawning.SpawnFilters;
using BazaarGameShared.Domain.Spawning.SpawnFilters.Constraints;
using BazaarGameShared.Domain.Spawning.SpawnGroups;
using BazaarGameShared.Domain.Spawning.SpawningContexts;
using BazaarGameShared.Domain.Targeting;
using BazaarGameShared.Domain.Values;
using BazaarGameShared.Domain.Values.ReferenceValues;
using BazaarGameShared.Infra.Messages;
using BazaarGameShared.Infra.Messages.CombatSimEvents;
using BazaarGameShared.Infra.Messages.GameSimEvents;
using BazaarGameShared.Infra.Messages.Shared;
using BazaarPlusPlus.Core.Cards;
using BazaarPlusPlus.Core.Config;
using BazaarPlusPlus.Core.Events;
using BazaarPlusPlus.Core.RunContext;
using BazaarPlusPlus.Game.RunSkillImpact;
using BazaarPlusPlus.Host;
using Xunit;
using ActionSpec = BazaarPlusPlus.Game.RunSkillImpact.RunSkillAbilityActionSpec;
using AuraSpec = BazaarPlusPlus.Game.RunSkillImpact.RunSkillAuraActionSpec;

namespace RuntimeIntegration.Tests;

public sealed class DesktopRunSkillImpactTests
{
    private static DesktopRunSkillTemplateProvider Provider(params TCardBase[] templates) =>
        new(() => templates, (_, id) => templates.SingleOrDefault(t => t.Id == id));

    private static TCardSkill Skill(TCardAbility ability, params TCardAura[] auras) =>
        new()
        {
            Id = Guid.NewGuid(),
            StartingTier = ETier.Silver,
            Tiers =
            {
                [ETier.Silver] = new()
                {
                    AbilityIds = [ability.Id],
                    AuraIds = auras.Select(a => a.Id).ToHashSet(),
                    Attributes = { [ECardAttributeType.Custom_0] = 4 },
                },
            },
            Abilities = { [ability.Id] = ability },
            Auras = auras.ToDictionary(a => a.Id),
        };

    [Fact]
    public void Skill_preserves_tiers_triggers_and_nested_permanent_actions_only()
    {
        var gain = new TActionPlayerModifyAttribute
        {
            AttributeType = EPlayerAttributeType.HealthMax,
            Operation = EAttributeModifierOperation.Add,
            Value = new TReferenceValueCardAttribute
            {
                Target = new TTargetCardSelf(),
                AttributeType = ECardAttributeType.Custom_0,
                Modifier = new()
                {
                    ModifyMode = EValueModifierMode.Multiply,
                    Value = new TFixedValue { Value = 2 },
                },
            },
        };
        var discount = new TActionCardModifyAttribute
        {
            AttributeType = ECardAttributeType.BuyPrice,
            Operation = EAttributeModifierOperation.Subtract,
            Value = TFixedValue.One,
        };
        var card = Skill(
            new TCardAbility
            {
                Id = "effect",
                WorksIn = EEffectWorksIn.OutOfCombatOnly,
                Trigger = new TTriggerOr
                {
                    Triggers =
                    [
                        new TTriggerOnCardPurchased(),
                        new TTriggerOnFightEnded
                        {
                            CombatType = ECombatType.PVE,
                            CombatOutcome = EVictoryCondition.Lose,
                        },
                    ],
                },
                Action = new TActionAnd
                {
                    Actions =
                    [
                        gain,
                        gain with
                        {
                            Duration = new TCombatDuration(),
                        },
                        new TActionAnd
                        {
                            Actions =
                            [
                                gain with
                                {
                                    Target = new TTargetPlayerRelative
                                    {
                                        TargetMode = ETargetPlayerRelativeTargetMode.Opponent,
                                    },
                                },
                                new TActionCardUpgrade { TargetCount = TFixedValue.One },
                                discount,
                                discount with
                                {
                                    Duration = new TCombatDuration(),
                                },
                            ],
                        },
                    ],
                },
                Prerequisites =
                [
                    new TPrerequisiteRun
                    {
                        Conditions = new TRunConditionalCurrentDay
                        {
                            CurrentDay = 3,
                            ComparisonOperator = EComparisonOperator.GreaterThanOrEqual,
                        },
                    },
                    new TPrerequisiteCardCount
                    {
                        Subject = new TTargetCardTriggerSource
                        {
                            Conditions = new TCardConditionalTier { Tiers = [ETier.Gold] },
                        },
                        Amount = 1,
                    },
                    new TPrerequisiteCardCount
                    {
                        Subject = new TTargetCardSection
                        {
                            TargetSection = ETargetCardSectionTargetSection.AbsolutePlayerSkills,
                        },
                        Amount = 2,
                        Comparison = EComparisonOperator.LessThan,
                    },
                ],
            }
        );
        var provider = Provider(card);
        var skill = provider.GetSkillTemplate(card.Id)!;
        Assert.Equal(CardTier.Silver, skill.StartingTier);
        Assert.Equal(4, skill.GetTierAttribute("Custom_0", CardTier.Silver));
        var ability = Assert.Single(skill.GetActiveAbilities(CardTier.Silver));
        Assert.Equal(RunSkillEffectWorksIn.OutOfCombatOnly, ability.WorksIn);
        var triggers = Assert.IsType<RunSkillTriggerSpec.Or>(ability.Trigger).Children;
        Assert.Equal(new RunSkillTriggerSpec.CardPurchased(TargetSelfOnly: true), triggers[0]);
        Assert.Equal(new RunSkillTriggerSpec.FightEnded("PVE", "Loss"), triggers[1]);
        Assert.Equal(
            new RunDayPrerequisite(RunSkillComparisonOp.GreaterThanOrEqual, 3),
            ability.DayPrerequisite
        );
        Assert.Equal(
            CardTier.Gold,
            Assert.Single(ability.TriggerSourceTierPrerequisite!.AllowedTiers)
        );
        Assert.Equal(
            new RunSkillCardCountPrerequisite(
                RunSkillSectionScope.SelfSkills,
                null,
                RunSkillComparisonOp.LessThan,
                2
            ),
            ability.CardCountPrerequisite
        );
        var modify = Assert.IsType<ActionSpec.PermanentPlayerAttributeModify>(ability.Actions[0]);
        Assert.True(modify.TargetsPlayer);
        Assert.Equal("HealthMax", modify.AttributeType);
        Assert.Equal(
            new RunSkillValueSpec.SelfCardAttribute(
                "Custom_0",
                new(RunSkillValueModifierMode.Multiply, 2, true)
            ),
            modify.Value
        );
        Assert.IsType<ActionSpec.Other>(ability.Actions[1]);
        Assert.False(
            Assert
                .IsType<ActionSpec.PermanentPlayerAttributeModify>(ability.Actions[2])
                .TargetsPlayer
        );
        Assert.Equal(
            new ActionSpec.CardUpgrade(new RunSkillValueSpec.Fixed(1)),
            ability.Actions[3]
        );
        Assert.Equal(
            new ActionSpec.CardBuyPriceModify(
                RunSkillAttributeOp.Subtract,
                new RunSkillValueSpec.Fixed(1)
            ),
            ability.Actions[4]
        );
        Assert.IsType<ActionSpec.Other>(ability.Actions[5]);
        Assert.Equal(
            "HealthMax",
            provider.ResolveEffectAttributeType(
                card.Id,
                "effect",
                EActionCommandType.PlayerModifyAttribute
            )
        );
        Assert.Equal(
            "BuyPrice",
            provider.ResolveEffectAttributeType(
                card.Id,
                "effect",
                EActionCommandType.CardModifyAttribute
            )
        );
    }

    [Fact]
    public void Aura_scope_target_and_attribute_are_independent_of_economy_eligibility()
    {
        var income = new TCardAura
        {
            Id = "income",
            Action = new TAuraActionPlayerModifyAttribute
            {
                AttributeType = EPlayerAttributeType.Income,
                Value = TFixedValue.One,
            },
        };
        var sell = new TCardAura
        {
            Id = "sell",
            WorksIn = EEffectWorksIn.CombatOnly,
            Action = new TAuraActionCardModifyAttribute
            {
                AttributeType = ECardAttributeType.SellPrice,
                Target = new TTargetCardSection
                {
                    Conditions = new TCardConditionalTag { Tags = [ECardTag.Potion] },
                },
                Operation = EAttributeModifierOperation.Add,
                Value = TFixedValue.One,
            },
        };
        var card = Skill(
            new TCardAbility { Id = "noop", Action = new TActionAnd() },
            income,
            sell,
            new TCardAura
            {
                Id = "max",
                Action = new TAuraActionPlayerModifyAttribute
                {
                    AttributeType = EPlayerAttributeType.HealthMax,
                },
            },
            new TCardAura
            {
                Id = "reroll",
                Action = new TAuraActionPlayerModifyAttribute
                {
                    AttributeType = EPlayerAttributeType.RerollCostModifier,
                    Target = new TTargetPlayerAbsolute
                    {
                        TargetMode = ETargetPlayerAbsoluteTargetMode.Encounter,
                    },
                },
            },
            new TCardAura
            {
                Id = "buy",
                Action = new TAuraActionCardModifyAttribute
                {
                    AttributeType = ECardAttributeType.BuyPrice,
                    Operation = EAttributeModifierOperation.Multiply,
                },
            }
        );
        var provider = Provider(card);
        var auras = provider
            .GetSkillTemplate(card.Id)!
            .GetActiveAuras(CardTier.Silver)
            .ToDictionary(a => a.Id);
        Assert.Equal(RunSkillEffectWorksIn.Anywhere, auras["income"].WorksIn);
        Assert.Equal(
            new AuraSpec.IncomeAura(new RunSkillValueSpec.Fixed(1), true),
            auras["income"].Action
        );
        Assert.Equal(RunSkillEffectWorksIn.CombatOnly, auras["sell"].WorksIn);
        var sale = Assert.IsType<AuraSpec.SellPriceAura>(auras["sell"].Action);
        Assert.Contains(
            CardTag.Potion,
            Assert.IsType<RunSkillCardCondition.Tag>(sale.TargetCondition).Tags
        );
        Assert.IsType<AuraSpec.Other>(auras["max"].Action);
        Assert.False(Assert.IsType<AuraSpec.RerollCostAura>(auras["reroll"].Action).TargetsPlayer);
        Assert.Equal(
            RunSkillAttributeOp.Multiply,
            Assert.IsType<AuraSpec.BuyPriceAura>(auras["buy"].Action).Operation
        );
        Assert.Equal("HealthMax", provider.ResolveAuraAttributeType(card.Id, "max"));
        Assert.Equal("SellPrice", provider.ResolveAuraAttributeType(card.Id, "sell"));
    }

    [Fact]
    public void Catalog_projects_active_item_and_encounter_spawn_competitors_and_refreshes_with_manager()
    {
        var spawn = new TCardAbility
        {
            Id = "spawn",
            Trigger = new TTriggerOnDayStarted(),
            Action = new TActionAnd
            {
                Actions =
                [
                    new TActionGameSpawnCards
                    {
                        SpawnContext = new TSpawnContextQuery
                        {
                            Groups =
                            [
                                new TSpawnGroup
                                {
                                    Filters =
                                    [
                                        new TSpawnFilterQuery
                                        {
                                            Constraints = new ConstraintTag
                                            {
                                                Tags = [ECardTag.Potion],
                                            },
                                        },
                                    ],
                                },
                            ],
                            Limit = TFixedValue.One,
                        },
                    },
                ],
            },
        };
        var item = new TCardItem
        {
            Id = Guid.NewGuid(),
            Size = ECardSize.Large,
            Tags = [ECardTag.Weapon],
            Heroes = [EHero.Vanessa],
            HiddenTags = [EHiddenTag.Package],
            InternalName = "Item",
            Tiers =
            {
                [ETier.Bronze] = new()
                {
                    Attributes = { [ECardAttributeType.BuyPrice] = 7 },
                    AbilityIds = ["spawn"],
                },
            },
            Abilities = { ["spawn"] = spawn, ["inactive"] = spawn with { Id = "inactive" } },
        };
        var encounter = new TCardEncounterEvent
        {
            Id = Guid.NewGuid(),
            Abilities = { ["spawn"] = spawn },
            SelectionContext = new()
            {
                Rules = new()
                {
                    RerollRules = new RerollRules
                    {
                        TotalAllowedRerolls = 3,
                        StartingCost = 2,
                        CostIncrease = 1,
                        CostMax = 4,
                    },
                },
            },
        };
        var manager = new object();
        var provider = new DesktopRunSkillTemplateProvider(
            () => manager,
            (_, id) => id == item.Id ? item : encounter
        );
        var catalog = provider.GetCardInfo(item.Id)!;
        Assert.Same(catalog, provider.GetCardInfo(item.Id));
        Assert.Equal(7, catalog.ExplicitBuyPrices![CardTier.Bronze]);
        Assert.Equal("Item", catalog.EnglishTitle);
        Assert.Equal(CardSize.Large, catalog.Size);
        Assert.Contains(CardHero.Vanessa, catalog.Heroes);
        Assert.Contains(CardTag.Weapon, catalog.Tags);
        Assert.Contains("Package", catalog.HiddenTags);
        var shop = provider.GetCardInfo(encounter.Id)!;
        Assert.Equal(new RunRerollRules(3, 1, 2, 4), shop.EncounterRerollRules);
        foreach (var info in new[] { catalog, shop })
        {
            var action = Assert.IsType<ActionSpec.SpawnCards>(
                Assert.Single(Assert.Single(info.SpawnAbilities!).Actions)
            );
            Assert.True(action.TargetsPlayer);
            Assert.Equal(new RunSkillValueSpec.Fixed(1), action.SpawnContext.Limit);
            Assert.Equal(
                RunSkillSpawnCategory.Potion,
                action.SpawnContext.Infer(provider).InferredCategory
            );
        }
        manager = new object();
        Assert.NotSame(catalog, provider.GetCardInfo(item.Id));
    }

    [Fact]
    public void Feed_separates_gold_from_health_even_before_the_item_spawn_is_dispatched()
    {
        var skill = Skill(
            new TCardAbility
            {
                Id = "gain",
                Action = new TActionPlayerModifyAttribute
                {
                    AttributeType = EPlayerAttributeType.HealthMax,
                    Operation = EAttributeModifierOperation.Add,
                    Value = new TReferenceValueAttributeChange(),
                },
            }
        );
        var item = new TCardItem
        {
            Id = Guid.NewGuid(),
            Abilities =
            {
                ["gain"] = new TCardAbility
                {
                    Id = "gain",
                    Action = new TActionAnd
                    {
                        Actions =
                        [
                            new TActionPlayerModifyAttribute
                            {
                                AttributeType = EPlayerAttributeType.Gold,
                            },
                        ],
                    },
                },
            },
            Auras =
            {
                ["crit"] = new TCardAura
                {
                    Id = "crit",
                    Action = new TAuraActionCardModifyAttribute
                    {
                        AttributeType = ECardAttributeType.CritChance,
                    },
                },
            },
        };
        var provider = Provider(skill, item);
        var config = new BppSettings(
            IniSettingsStore.Open(Path.Combine(Path.GetTempPath(), Path.GetRandomFileName()))
        );
        var run = new RunContextStore { IsInGameRun = true, CurrentServerRunId = "run" };
        var module = new RunSkillImpactModule(new InMemoryBppEventBus(), config, run, provider);
        var feed = new DesktopRunSkillImpactFeed(module, provider, config, run);
        module.Start();
        var sync = feed.ProjectSnapshot(
            new GameStateSnapshotDTO
            {
                Cards =
                [
                    new CardSnapshotDTO
                    {
                        InstanceId = "s",
                        TemplateId = skill.Id,
                        Type = ECardType.Skill,
                        Owner = ECombatantId.Player,
                        Tier = ETier.Silver,
                    },
                ],
                Player = { Attributes = { [EPlayerAttributeType.HealthMax] = 100 } },
            },
            "sync"
        );
        Assert.True(Assert.Single(sync.Cards).IsEquipped);
        module.ObserveGameStateSync(sync);
        GameSimEventEffectExecuted Gain(string source) =>
            new()
            {
                Source = new InstanceId(source),
                EffectId = "gain",
                ActionType = EActionCommandType.PlayerModifyAttribute,
                Target = new EffectTargetPlayer { Target = ECombatantId.Player },
            };
        var sim = feed.ProjectGameSim(
            new GameSim
            {
                Events =
                [
                    Gain("i"),
                    Gain("s"),
                    new GameSimEventCardSpawned(
                        "i",
                        item.Id.ToString(),
                        ECardType.Item,
                        ECombatantId.Player,
                        EInventorySection.Hand,
                        null
                    ),
                ],
                Cards =
                {
                    ["i"] = new()
                    {
                        Attributes =
                        {
                            [ECardAttributeType.BuyPrice] = new()
                            {
                                DeltaType = EAttributeDeltaType.Delete,
                            },
                        },
                    },
                },
                Player = { Attributes = { [EPlayerAttributeType.HealthMax] = 107 } },
                CurrentState = new() { StateName = ERunState.PVPCombat, RerollCost = 2 },
            },
            "sim",
            true
        );
        Assert.True(sim.IsRerollCommandResponse);
        Assert.Equal(2, sim.DisplayedRerollCost);
        Assert.Equal(
            "Gold",
            Assert.IsType<RunSkillEffectExecutedEvent>(sim.Events[0]).AttributeType
        );
        Assert.Equal(
            RunSkillAttributeDeltaKind.Delete,
            Assert.Single(Assert.Single(sim.Cards!).Attributes!).Kind
        );
        module.ObserveGameSim(sim);
        Assert.Equal(
            7,
            module.TryGetRecord("s")!.Total(RunSkillImpactKind.PermanentAttribute, "HealthMax")
        );

        var combat = new CombatSim { Winner = ECombatantId.Opponent };
        var frame = Assert.Single(combat.Frames);
        frame.PlayerUpdates = new()
        {
            Attributes =
            {
                [EPlayerAttributeType.HealthMax] = new()
                {
                    AttributeType = EPlayerAttributeType.HealthMax,
                    PreviousValue = 107,
                    CurrentValue = 112,
                },
            },
        };
        frame.Events =
        [
            new CombatSimEventEffectExecuted
            {
                Source = new InstanceId("s"),
                EffectId = "gain",
                ActionType = EActionCommandType.PlayerModifyAttribute,
                Target = new EffectTargetPlayer { Target = ECombatantId.Player },
            },
            new CombatSimEventEffectAuraExecuted
            {
                Source = new InstanceId("i"),
                EffectId = "crit",
                AppliedTo =
                [
                    new EffectTargetPlayer { Target = ECombatantId.Opponent },
                    new EffectTargetCard { Target = new InstanceId("i") },
                ],
            },
        ];
        var projected = feed.ProjectCombat(combat, "combat");
        Assert.False(projected.IsPve);
        Assert.False(projected.PlayerWon);
        var aura = Assert.Single(Assert.Single(projected.Frames).AuraExecutions!);
        Assert.Equal("CritChance", aura.AttributeType);
        Assert.Equal(RunSkillEffectTarget.Card("i"), Assert.Single(aura.AppliedTo));
        module.ObserveCombatSim(projected);
        Assert.Equal(
            12,
            module.TryGetRecord("s")!.Total(RunSkillImpactKind.PermanentAttribute, "HealthMax")
        );
        module.Stop();
    }

    [Fact]
    public void Feed_skips_malformed_template_ids_and_nulls_conflicting_player_attributes()
    {
        var item = new TCardItem
        {
            Id = Guid.NewGuid(),
            Abilities =
            {
                ["dual"] = new TCardAbility
                {
                    Id = "dual",
                    Action = new TActionAnd
                    {
                        Actions =
                        [
                            new TActionPlayerModifyAttribute
                            {
                                AttributeType = EPlayerAttributeType.Gold,
                            },
                            new TActionPlayerModifyAttribute
                            {
                                AttributeType = EPlayerAttributeType.HealthMax,
                            },
                        ],
                    },
                },
            },
        };
        var provider = Provider(item);
        Assert.Null(
            provider.ResolveEffectAttributeType(
                item.Id,
                "dual",
                EActionCommandType.PlayerModifyAttribute
            )
        );
        var config = new BppSettings(
            IniSettingsStore.Open(Path.Combine(Path.GetTempPath(), Path.GetRandomFileName()))
        );
        var run = new RunContextStore { IsInGameRun = true, CurrentServerRunId = "run" };
        var module = new RunSkillImpactModule(new InMemoryBppEventBus(), config, run, provider);
        var feed = new DesktopRunSkillImpactFeed(module, provider, config, run);
        var sim = feed.ProjectGameSim(
            new GameSim
            {
                Events =
                [
                    new GameSimEventCardSpawned(
                        "bad",
                        "not-a-guid",
                        ECardType.Item,
                        ECombatantId.Player,
                        EInventorySection.Hand,
                        null
                    ),
                    new GameSimEventCardSpawned(
                        "good",
                        item.Id.ToString(),
                        ECardType.Item,
                        ECombatantId.Player,
                        EInventorySection.Hand,
                        null
                    ),
                ],
            },
            "sim-malformed",
            false
        );
        var spawned = Assert.IsType<RunSkillCardSpawnedEvent>(Assert.Single(sim.Events));
        Assert.Equal("good", spawned.InstanceId);
        Assert.Equal(item.Id, spawned.TemplateId);
    }

    [Fact]
    public void ObserveReceivedMessage_short_circuits_on_ios_when_disabled_but_resets_runs_and_preserves_desktop_midrun_toggle()
    {
        var skill = Skill(
            new TCardAbility
            {
                Id = "gain",
                Action = new TActionPlayerModifyAttribute
                {
                    AttributeType = EPlayerAttributeType.HealthMax,
                    Operation = EAttributeModifierOperation.Add,
                    Value = new TReferenceValueAttributeChange(),
                },
            }
        );
        var skillId = skill.Id;
        var provider = Provider(skill);
        var configPath = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());
        try
        {
            var snapshot = new GameStateSnapshotDTO
            {
                Run = new() { Day = 1, Hour = 1 },
                Player = new() { Attributes = { [EPlayerAttributeType.HealthMax] = 200 } },
                Cards =
                [
                    new()
                    {
                        InstanceId = "s1",
                        TemplateId = skillId,
                        Type = ECardType.Skill,
                        Owner = ECombatantId.Player,
                        Tier = ETier.Silver,
                        Size = ECardSize.Small,
                    },
                ],
                CurrentState = new() { StateName = ERunState.PVPCombat },
            };

            var combat = new CombatSim { Winner = ECombatantId.Player };
            var activeFrame = Assert.Single(combat.Frames);
            activeFrame.Events =
            [
                new CombatSimEventEffectExecuted
                {
                    Source = new InstanceId("s1"),
                    EffectId = "gain",
                    ActionType = EActionCommandType.PlayerModifyAttribute,
                    Target = new EffectTargetPlayer { Target = ECombatantId.Player },
                },
            ];
            activeFrame.PlayerUpdates = new()
            {
                Attributes =
                {
                    [EPlayerAttributeType.HealthMax] = new()
                    {
                        AttributeType = EPlayerAttributeType.HealthMax,
                        PreviousValue = 200,
                        CurrentValue = 215,
                    },
                },
            };
            combat.Frames.Insert(0, null!);

            // 1. Desktop: disabled -> new run -> snapshot -> re-enable mid-run -> combat still works
            HostPlatformKey.ResetForTests();
            var desktopConfig = new BppSettings(
                IniSettingsStore.Open(configPath),
                SettingsPlatform.Desktop
            );
            desktopConfig.EnableRunSkillImpactConfig.Value = false;
            var desktopRun = new RunContextStore
            {
                IsInGameRun = true,
                CurrentServerRunId = "run-desktop",
            };
            var desktopModule = new RunSkillImpactModule(
                new InMemoryBppEventBus(),
                desktopConfig,
                desktopRun,
                provider
            );
            desktopModule.Start();
            var desktopFeed = new DesktopRunSkillImpactFeed(
                desktopModule,
                provider,
                desktopConfig,
                desktopRun
            );

            desktopFeed.ObserveReceivedMessage(
                new NetMessageRunInitialized(
                    "run-desktop",
                    string.Empty,
                    string.Empty,
                    string.Empty
                ),
                isRerollCommandResponse: false
            );
            desktopFeed.ObserveReceivedMessage(
                new NetMessageGameStateSync(snapshot) { MessageId = "desktop-sync" },
                isRerollCommandResponse: false
            );
            // Re-enable mid-run after snapshot was observed while disabled
            desktopConfig.EnableRunSkillImpactConfig.Value = true;
            desktopFeed.ObserveReceivedMessage(
                new NetMessageCombatSim(combat) { MessageId = "desktop-combat" },
                isRerollCommandResponse: false
            );
            Assert.Equal(
                15,
                desktopModule
                    .TryGetRecord("s1")!
                    .Total(RunSkillImpactKind.PermanentAttribute, "HealthMax")
            );
            desktopModule.Stop();

            // 2. iOS: disabled short-circuits snapshot & combat projection, while NetMessageRunInitialized still resets
            HostPlatformKey.UseIos();
            var iosConfig = new BppSettings(
                IniSettingsStore.Open(configPath),
                SettingsPlatform.Mobile
            );
            iosConfig.EnableRunSkillImpactConfig.Value = true;
            var iosRun = new RunContextStore { IsInGameRun = true, CurrentServerRunId = "run-ios" };
            var iosModule = new RunSkillImpactModule(
                new InMemoryBppEventBus(),
                iosConfig,
                iosRun,
                provider
            );
            iosModule.Start();
            var iosFeed = new DesktopRunSkillImpactFeed(iosModule, provider, iosConfig, iosRun);

            // Seed prior run state while enabled (PvP combat), then disable and start a new run
            iosFeed.ObserveReceivedMessage(
                new NetMessageGameStateSync(snapshot) { MessageId = "ios-prev-sync" },
                isRerollCommandResponse: false
            );
            iosConfig.EnableRunSkillImpactConfig.Value = false;
            iosFeed.ObserveReceivedMessage(
                new NetMessageRunInitialized("run-ios", string.Empty, string.Empty, string.Empty),
                isRerollCommandResponse: false
            );
            // Reset() ran even while disabled -> ProjectCombat falls back to default IsPve == true
            Assert.True(iosFeed.ProjectCombat(new CombatSim(), "ios-after-reset").IsPve);

            // Disabled iOS feed skips snapshot and combat observation completely
            var freshModule = new RunSkillImpactModule(
                new InMemoryBppEventBus(),
                iosConfig,
                iosRun,
                provider
            );
            freshModule.Start();
            var freshIosFeed = new DesktopRunSkillImpactFeed(
                freshModule,
                provider,
                iosConfig,
                iosRun
            );
            freshIosFeed.ObserveReceivedMessage(
                new NetMessageGameStateSync(snapshot) { MessageId = "ios-off-sync" },
                isRerollCommandResponse: false
            );
            freshIosFeed.ObserveReceivedMessage(
                new NetMessageCombatSim(combat) { MessageId = "ios-off-combat" },
                isRerollCommandResponse: false
            );
            Assert.Null(freshModule.TryGetRecord("s1"));

            // Re-enabling processes messages and projects non-null combat frames accurately
            iosConfig.EnableRunSkillImpactConfig.Value = true;
            freshIosFeed.ObserveReceivedMessage(
                new NetMessageGameStateSync(snapshot) { MessageId = "ios-on-sync" },
                isRerollCommandResponse: false
            );
            freshIosFeed.ObserveReceivedMessage(
                new NetMessageCombatSim(combat) { MessageId = "ios-on-combat" },
                isRerollCommandResponse: false
            );
            Assert.Equal(
                15,
                freshModule
                    .TryGetRecord("s1")!
                    .Total(RunSkillImpactKind.PermanentAttribute, "HealthMax")
            );
            freshModule.Stop();
            iosModule.Stop();
        }
        finally
        {
            HostPlatformKey.ResetForTests();
            if (File.Exists(configPath))
                File.Delete(configPath);
        }
    }
}
