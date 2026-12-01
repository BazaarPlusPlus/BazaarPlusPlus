#nullable enable
using BazaarGameClient.Domain.Models.Cards;
using BazaarGameShared;
using BazaarGameShared.Domain.Cards;
using BazaarGameShared.Domain.Core.Types;
using BazaarGameShared.Infra.Messages;
using BazaarGameShared.Infra.Messages.GameSimEvents;
using BazaarPlusPlus.GameInterop;
using BazaarPlusPlus.GameInterop.Cards;
using BazaarPlusPlus.GameInterop.Heroes;
using BazaarPlusPlus.GameInterop.StaticCards;
using MessagePack;
using TheBazaar;

namespace BazaarPlusPlus.Game.PvpBattles;

internal sealed class DesktopPvpBattleReads : IPvpBattleReads<INetMessage>
{
    public PvpBattleSignal Classify(INetMessage message) =>
        message switch
        {
            NetMessageGameSim gameSim => PvpBattleSignal.GameSim(
                gameSim.Data?.CurrentState?.StateName.ToString()
            ),
            NetMessageCombatSim combatSim => PvpBattleSignal.CombatSim(
                combatSim.Data.Winner.ToString(),
                combatSim.Data.Loser.ToString()
            ),
            _ => PvpBattleSignal.Other,
        };

    public string? OpeningText(INetMessage opening, PvpOpeningText field)
    {
        var data = AsGameSim(opening).Data;
        if (field == PvpOpeningText.EncounterId)
            return data.CurrentState?.CurrentEncounterId;
        var opponent = Opponent(data);
        return field switch
        {
            PvpOpeningText.OpponentName => opponent?.Name,
            PvpOpeningText.OpponentHero => (
                opponent != null ? opponent.Hero : Data.Run?.Opponent?.Hero
            )
                is { } hero
                ? TheDragonsHeroIdentity.ToCanonicalId(hero)
                : null,
            PvpOpeningText.OpponentRank => opponent?.Rank?.ToString(),
            PvpOpeningText.OpponentAccountId => opponent?.PlayerLoadout?.accountId,
            _ => throw new ArgumentOutOfRangeException(nameof(field), field, null),
        };
    }

    public int? OpeningNumber(INetMessage opening, PvpOpeningNumber field)
    {
        var data = AsGameSim(opening).Data;
        switch (field)
        {
            case PvpOpeningNumber.Day:
                return data.Run is { } dayRun ? unchecked((int)dayRun.Day) : null;
            case PvpOpeningNumber.Hour:
                return data.Run is { } hourRun ? unchecked((int)hourRun.Hour) : null;
        }
        if (Opponent(data) is not { } opponent)
            return null;
        return field switch
        {
            PvpOpeningNumber.OpponentRating => opponent.Rating,
            PvpOpeningNumber.OpponentLevel => opponent.Level,
            PvpOpeningNumber.OpponentPrestige => opponent.Prestige,
            PvpOpeningNumber.OpponentVictories => unchecked((int)opponent.Victories),
            _ => throw new ArgumentOutOfRangeException(nameof(field), field, null),
        };
    }

    public IReadOnlyList<PvpBattleCardSnapshot> OpponentBoard(
        INetMessage opening,
        PvpSnapshotSection section
    ) =>
        section == PvpSnapshotSection.Hand
            ? OpeningHand(AsGameSim(opening), ECombatantId.Opponent)
            : OpponentSkills(AsGameSim(opening));

    public string? PlayerText(PvpPlayerText field) =>
        field switch
        {
            PvpPlayerText.Hero => Data.Run?.Player is { } player
                ? TheDragonsHeroIdentity.ToCanonicalId(player.Hero)
                : null,
            PvpPlayerText.Name => BppClientCacheBridge.TryGetProfileUsername(),
            PvpPlayerText.AccountId => BppClientCacheBridge.TryGetProfileAccountId(),
            _ => throw new ArgumentOutOfRangeException(nameof(field), field, null),
        };

    public int? PlayerNumber(PvpPlayerNumber field) =>
        field switch
        {
            PvpPlayerNumber.Level => Attribute(EPlayerAttributeType.Level),
            PvpPlayerNumber.Prestige => Attribute(EPlayerAttributeType.Prestige),
            PvpPlayerNumber.Income => Attribute(EPlayerAttributeType.Income),
            PvpPlayerNumber.Gold => Attribute(EPlayerAttributeType.Gold),
            PvpPlayerNumber.Victories => Data.Run is { } run ? unchecked((int)run.Victories) : null,
            _ => throw new ArgumentOutOfRangeException(nameof(field), field, null),
        };

    public IReadOnlyList<PvpBattleCardSnapshot> PlayerBoard(PvpSnapshotSection section) =>
        section == PvpSnapshotSection.Hand
            ? Data.GetCards<Card>(ECombatantId.Player, EInventorySection.Hand)
                .Where(card => card != null)
                .Select(CreateSnapshot)
                .ToList()
            : Data.Run?.Player?.Skills?.Where(skill => skill != null)
                .Select(CreateSkillSnapshot)
                .ToList()
                ?? [];

    // Each message is serialized as its concrete type, so the bytes carry no union header and
    // the replay loader reads them back the same way.
    public PvpReplayPart KeepReplayPart(PvpReplayStage stage, INetMessage message, string battleId)
    {
        if (stage == PvpReplayStage.Combat)
        {
            var combat = (NetMessageCombatSim)message;
            return PvpReplayPart.Deferred(() => Serialize(combat));
        }
        var gameSim = AsGameSim(message);
        return PvpReplayPart.Deferred(() => Serialize(gameSim));
    }

    public IReadOnlyList<PvpBattleCardSnapshot>? PlayerStash() =>
        Data.GetCards<Card>(ECombatantId.Player, EInventorySection.Stash)
            .Where(card => card != null)
            .Select(CreateSnapshot)
            .ToList();

    public int? PlayerUnlockedHandSockets() =>
        Data.Run?.Player?.Hand?.Container is { } container
            ? (int)(container.UnlockedSockets & 0x3FF)
            : null;

    public int? PlayerUnlockedStashSockets() =>
        Data.Run?.Player?.Stash?.Container is { } container
            ? (int)(container.UnlockedSockets & 0x3FF)
            : null;

    // A copy: the live dictionary moves on through the combat, and the window keeps this one.
    public IReadOnlyDictionary<string, int>? PlayerAttributes(INetMessage opening)
    {
        var live = Data.Run?.Player?.Attributes;
        if (live == null)
            return null;
        var attributes = live.ToDictionary(entry => entry.Key.ToString(), entry => entry.Value);
        var changes = AsGameSim(opening).Data?.Player?.Attributes;
        if (changes != null)
            foreach (var change in changes)
                attributes[change.Key.ToString()] = change.Value;
        return attributes;
    }

    private static byte[] Serialize<T>(T message) =>
        MessagePackSerializer.Serialize(message, MessagePackConfig.Options);

    private static NetMessageGameSim AsGameSim(INetMessage message) => (NetMessageGameSim)message;

    private static SimPvpOpponent? Opponent(GameSim data) =>
        data.CurrentState?.PvpOpponent ?? Data.SimPvpOpponent;

    private static int? Attribute(EPlayerAttributeType attribute) =>
        Data.Run?.Player?.GetAttributeValue(attribute);

    private static List<PvpBattleCardSnapshot> OpeningHand(
        NetMessageGameSim message,
        ECombatantId combatantId
    ) =>
        message
            .Data.Events.OfType<GameSimEventCardSpawned>()
            .Where(evt => evt.CombatantId == combatantId)
            .Where(evt => evt.Section == EInventorySection.Hand)
            .OrderBy(evt => evt.Socket ?? EContainerSocketId.Socket_0)
            .Select(entry =>
                CreateOpeningSnapshot(
                    entry.InstanceId,
                    message.Data.Cards.TryGetValue(entry.InstanceId, out var cardUpdate)
                        ? cardUpdate
                        : null,
                    entry,
                    handSpawnSocket: entry.Socket
                )
            )
            .ToList();

    private static List<PvpBattleCardSnapshot> OpponentSkills(NetMessageGameSim message)
    {
        var spawnedCards = message
            .Data.Events.OfType<GameSimEventCardSpawned>()
            .ToDictionary(evt => evt.InstanceId, StringComparer.Ordinal);
        return message
            .Data.Events.OfType<GameSimEventPlayerSkillEquipped>()
            .Where(evt => evt.Owner == ECombatantId.Opponent)
            .Select(evt =>
            {
                message.Data.Cards.TryGetValue(evt.InstanceId, out var cardUpdate);
                return CreateOpeningSnapshot(
                    evt.InstanceId,
                    cardUpdate,
                    spawnedCards.TryGetValue(evt.InstanceId, out var spawnedCard)
                        ? spawnedCard
                        : null,
                    fallbackType: ECardType.Skill
                );
            })
            .ToList();
    }

    private static PvpBattleCardSnapshot CreateSnapshot(Card card)
    {
        var template = card.Template ?? TryGetCardTemplateSafe(card.TemplateId);
        var activeEnchantment = card is ItemCard item ? item.Enchantment : null;
        var hiddenTags =
            card.HiddenTags == null && template == null
                ? null
                : DesktopEffectiveCardTags
                    .Read(card.Tags, card.HiddenTags, template, activeEnchantment)
                    .HiddenTagNames();
        return new PvpBattleCardSnapshot
        {
            InstanceId = card.InstanceId.ToString(),
            TemplateId = card.TemplateId.ToString(),
            Type = DesktopCardFacets.CapturedType(card.Type),
            Size = DesktopCardFacets.CapturedSize(card.Size),
            Section = DesktopCardFacets.CapturedSection(card.Section),
            Socket = DesktopCardFacets.CapturedSocket(card.LeftSocketId),
            Name = card.Template?.InternalName,
            Tier = card.Tier.ToString(),
            Enchant = card.GetEnchantment().ToString(),
            Tags = card.Tags?.Select(tag => tag.ToString()).ToList() ?? new List<string>(),
            HiddenTags = hiddenTags,
            Attributes =
                card.Attributes?.ToDictionary(entry => entry.Key.ToString(), entry => entry.Value)
                ?? new Dictionary<string, int>(),
        };
    }

    private static PvpBattleCardSnapshot CreateSkillSnapshot(SkillCard skill)
    {
        var snapshot = CreateSnapshot(skill);
        snapshot.Name = skill.Template?.Localization?.Title?.Text ?? skill.Template?.InternalName;
        return snapshot;
    }

    private static PvpBattleCardSnapshot CreateOpeningSnapshot(
        string instanceId,
        SimUpdateCard? cardUpdate,
        GameSimEventCardSpawned? spawnedCard,
        ECardType? fallbackType = null,
        EContainerSocketId? handSpawnSocket = null
    )
    {
        var existingCard = TryGetExistingCardSafe(instanceId);
        var existingSkill = existingCard as SkillCard;
        var templateId =
            spawnedCard?.TemplateId ?? existingCard?.TemplateId.ToString() ?? string.Empty;
        var template = existingCard?.Template ?? TryGetCardTemplateSafe(templateId);
        var activeEnchantment = cardUpdate?.Enchantment ?? (existingCard as ItemCard)?.Enchantment;
        var runtimeHiddenTags = cardUpdate?.HiddenTags ?? existingCard?.HiddenTags;
        var hiddenTags =
            runtimeHiddenTags == null && template == null
                ? null
                : DesktopEffectiveCardTags
                    .Read(
                        cardUpdate?.Tags ?? existingCard?.Tags,
                        runtimeHiddenTags,
                        template,
                        activeEnchantment
                    )
                    .HiddenTagNames();
        var attributes =
            cardUpdate?.Attributes?.ToDictionary(
                entry => entry.Key.ToString(),
                entry => entry.Value.Value
            )
            ?? new Dictionary<string, int>();

        return new PvpBattleCardSnapshot
        {
            InstanceId = instanceId,
            TemplateId = templateId,
            Type = DesktopCardFacets.CapturedType(
                spawnedCard?.Type ?? existingCard?.Type ?? fallbackType ?? ECardType.Item
            ),
            Size = DesktopCardFacets.CapturedSize(cardUpdate?.Size ?? existingCard?.Size),
            Section = DesktopCardFacets.CapturedSection(
                cardUpdate?.Placement?.Section ?? existingCard?.Section
            ),
            Socket = DesktopCardFacets.CapturedSocket(
                handSpawnSocket ?? cardUpdate?.Placement?.Socket ?? existingCard?.LeftSocketId
            ),
            Name =
                existingSkill?.Template?.Localization?.Title?.Text
                ?? existingCard?.Template?.InternalName,
            Tier = cardUpdate?.Tier?.ToString() ?? existingCard?.Tier.ToString(),
            Enchant =
                cardUpdate?.Enchantment?.ToString() ?? existingCard?.GetEnchantment().ToString(),
            Tags =
                cardUpdate?.Tags?.Select(tag => tag.ToString()).ToList()
                ?? existingCard?.Tags?.Select(tag => tag.ToString()).ToList()
                ?? new List<string>(),
            HiddenTags = hiddenTags,
            Attributes =
                attributes.Count > 0
                    ? attributes
                    : existingCard?.Attributes?.ToDictionary(
                        entry => entry.Key.ToString(),
                        entry => entry.Value
                    )
                        ?? new Dictionary<string, int>(),
        };
    }

    // The client's card cache is a fallback for the opening message: a lookup that throws, as it
    // does outside a run, leaves the message's own fields.
    private static Card? TryGetExistingCardSafe(string instanceId)
    {
        try
        {
            return Data.GetCard(instanceId);
        }
        catch
        {
            return null;
        }
    }

    // Static-data lookup is fallible on degraded and test paths (MEMORY.md).
    private static ITCard? TryGetCardTemplateSafe(string templateId) =>
        Guid.TryParse(templateId, out var id) ? TryGetCardTemplateSafe(id) : null;

    private static ITCard? TryGetCardTemplateSafe(Guid templateId)
    {
        if (templateId == Guid.Empty)
            return null;
        try
        {
            return BppStaticDataAccess.GetCardTemplate(
                BppStaticDataAccess.TryGetReadyManagerObject(),
                templateId
            );
        }
        catch
        {
            return null;
        }
    }
}
