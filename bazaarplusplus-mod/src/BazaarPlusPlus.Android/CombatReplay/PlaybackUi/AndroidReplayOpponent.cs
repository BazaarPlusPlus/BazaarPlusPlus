using BazaarPlusPlus.Android.GameInterop;
using BazaarPlusPlus.Core.Cards;
using BazaarPlusPlus.Core.GameState;
using BazaarPlusPlus.Game.CombatReplay;
using BazaarPlusPlus.Game.PvpBattles;
using BazaarPlusPlus.Infrastructure;
using BazaarPlusPlus.Infrastructure.Logging;
using Il2Cpp;
using Il2CppBazaarGameShared.Domain.Core.Types;
using Il2CppBazaarGameShared.Infra.Messages;
using Il2CppBazaarGameShared.Infra.Messages.GameSimEvents;
using Il2CppBazaarGameShared.TempoNet.Enums;
using Il2CppBazaarGameShared.TempoNet.Models;
using Il2CppTheBazaar;
using Il2CppTheBazaar.AppFramework;

namespace BazaarPlusPlus.Android.CombatReplay.PlaybackUi;

// Ghost payloads use the challenger's perspective, so the recorder is on the Player side
// (ADR-0002).
internal sealed class AndroidReplayOpponent
{
    private EncounterController? _portrait;
    private bool _ownsOpponentIdentity;
    private EHero? _originalMenuHero;
    private EHero? _originalRunHero;

    public async Task EnsureTemporaryPortraitAsync(
        PvpBattleManifest manifest,
        IReplayPlaybackOutcomeSink outcome
    )
    {
        if (_portrait != null)
        {
            _portrait.gameObject.SetActive(true);
            _portrait.ShowCard(true);
            AndroidReplayPlaybackUi.ActiveOpponentPortrait = _portrait;
            return;
        }
        var boardManager = BoardManager.Instance;
        if (boardManager == null)
        {
            outcome.ReportDegradation(ReplayPlaybackReasonCode.OpponentPortraitUnavailable);
            return;
        }
        var opponent = Data.SimPvpOpponent;
        EHero? hero = opponent?.Hero;
        if (hero is null or EHero.Common)
        {
            if (!TryParseHero(manifest.Participants.OpponentHero, out var parsed))
            {
                outcome.ReportDegradation(ReplayPlaybackReasonCode.OpponentPortraitUnavailable);
                return;
            }
            hero = parsed;
        }
        var collection =
            Services.Get<CollectionManager>()
            ?? throw new InvalidOperationException("CollectionManager is unavailable.");
        var loadout = opponent?.PlayerLoadout ?? EmptyLoadout(manifest);
        var useLocalSkin = ReplaySavedStateRules.UseLocalOpponentSkin(
            loadout.accountId,
            manifest.Participants.OpponentAccountId,
            AndroidClientCache.TryGetProfileAccountId(),
            loadout.heroSkinIds?.Length
        );
        var skin = await Il2CppTasks.AwaitAsync(
            useLocalSkin
                ? collection.GetEquippedHeroSkin(hero.Value)
                : collection.GetEquippedHeroSkin(hero.Value, loadout),
            "CollectionManager.GetEquippedHeroSkin"
        );
        if (skin == null)
        {
            outcome.ReportDegradation(ReplayPlaybackReasonCode.OpponentPortraitUnavailable);
            return;
        }
        var anchor = boardManager.GetAnchor(AnchorSide.Opponent, AnchorType.Portrait);
        var portrait = await Il2CppTasks.AwaitAsync(
            BoardBuilder.LoadHeroPortraitAsync(skin, PortraitTier(manifest), anchor, false),
            "BoardBuilder.LoadHeroPortraitAsync"
        );
        if (portrait == null)
        {
            outcome.ReportDegradation(ReplayPlaybackReasonCode.OpponentPortraitUnavailable);
            return;
        }
        Data.CurrentEncounterController?.ShowCard(false);
        portrait.gameObject.name = "ReplayOpponentPortrait";
        portrait.gameObject.SetActive(true);
        portrait.ShowCard(true);
        _portrait = portrait;
        AndroidReplayPlaybackUi.ActiveOpponentPortrait = portrait;
    }

    public void Cleanup(string? battleId)
    {
        if (_ownsOpponentIdentity)
        {
            _ownsOpponentIdentity = false;
            try
            {
                Data.SimPvpOpponent = null;
                CollectionManager.UnregisterOpponentCollectibles();
            }
            catch (Exception ex)
            {
                BppLog.DebugEvent(
                    new BppLogEvent(
                        BppLogFeatureScope.CombatReplay,
                        "combat_replay.playback.cleanup_observed"
                    ),
                    ex,
                    () => [("stage", "opponent_identity")]
                );
            }
        }

        if (_portrait != null)
        {
            try
            {
                UnityEngine.Object.Destroy(_portrait.gameObject);
            }
            catch (Exception exception)
            {
                BppLog.DebugEvent(
                    new BppLogEvent(
                        BppLogFeatureScope.CombatReplay,
                        "combat_replay.playback.cleanup_observed"
                    ),
                    exception,
                    () =>
                        [
                            ("stage", "opponent_portrait"),
                            ("removed_count", 0),
                            ("battle_id", battleId, BppLogCorrelationPolicy.Short),
                        ]
                );
            }
            _portrait = null;
            AndroidReplayPlaybackUi.ActiveOpponentPortrait = null;
        }
        var encounter = Data.CurrentEncounterController;
        if (encounter != null)
        {
            encounter.gameObject.SetActive(true);
            encounter.ShowCard(true);
        }
    }

    internal static EHero? ReplayPlayerHeroOverride { get; private set; }

    internal bool RestoreWarmPortrait { get; set; }

    public EHero? ApplySelectedHeroOverride(PvpBattleManifest manifest)
    {
        RestoreSelectedHeroOverride();
        if (!TryParseHero(manifest?.Participants?.PlayerHero, out var replayHero))
            return null;

        _originalRunHero = Data.Run?.Player?.Hero ?? EHero.Common;
        if (Data.MenuSelection is { } menu && menu.Hero != replayHero)
        {
            _originalMenuHero = menu.Hero;
            menu.SetHero(replayHero, false);
        }
        ReplayPlayerHeroOverride = replayHero;
        return replayHero;
    }

    public void RestoreSelectedHeroOverride()
    {
        var replayHero = ReplayPlayerHeroOverride;
        ReplayPlayerHeroOverride = null;
        var original = _originalRunHero;
        var refresh = RestoreWarmPortrait;
        _originalRunHero = null;
        RestoreWarmPortrait = false;
        var menuHero = _originalMenuHero;
        _originalMenuHero = null;
        try
        {
            if (menuHero is { } saved && Data.MenuSelection is { } menu && menu.Hero == replayHero)
                menu.SetHero(saved, false);
        }
        finally
        {
            if (original is { } hero && Data.Run?.Player is { } player)
            {
                player.Hero = hero;
                if (refresh)
                    _ = RefreshPlayerPortraitAsync();
            }
        }
    }

    internal static async Task RefreshPlayerPortraitAsync()
    {
        try
        {
            var board = BoardManager.Instance;
            if (board != null)
                await Il2CppTasks.AwaitAsync(
                    board.RefreshPlayerPortraitAsync(false),
                    "BoardManager.RefreshPlayerPortraitAsync"
                );
        }
        catch (Exception ex)
        {
            BppLog.DebugEvent(
                new BppLogEvent(
                    BppLogFeatureScope.CombatReplay,
                    "combat_replay.playback.cleanup_observed"
                ),
                ex,
                () => [("stage", "player_portrait")]
            );
        }
    }

    public void EnsureOpponentIdentity(
        PvpBattleManifest manifest,
        NetMessageGameSim spawnMessage,
        IReplayPlaybackOutcomeSink outcome
    )
    {
        var pvpOpponent = spawnMessage?.Data?.CurrentState?.PvpOpponent;
        if (pvpOpponent is null && manifest?.Participants == null)
            return;

        _ownsOpponentIdentity = true;
        if (pvpOpponent is not null)
        {
            Data.ApplySimPvpOpponent(pvpOpponent);
            return;
        }

        CollectionManager.UnregisterOpponentCollectibles();
        if (!TryParseHero(manifest!.Participants.OpponentHero, out var opponentHero))
        {
            outcome.ReportDegradation(ReplayPlaybackReasonCode.OpponentIdentityUnavailable);
            return;
        }
        var participants = manifest.Participants;
        Data.SimPvpOpponent = new SimPvpOpponent(
            participants.OpponentName,
            null,
            null,
            AndroidGameIds.Optional(TryParseRank(participants.OpponentRank)),
            participants.OpponentRating ?? 0,
            AndroidGameIds.Optional<int>(null),
            AndroidGameIds.Optional<uint>(null),
            AndroidGameIds.Optional<int>(null),
            AndroidGameIds.Optional(participants.OpponentLevel),
            AndroidGameIds.Optional<EHero>(opponentHero),
            EmptyLoadout(manifest),
            null
        );
    }

    internal static bool TryParseHero(string? heroId, out EHero hero)
    {
        hero = default;
        if (string.IsNullOrWhiteSpace(heroId))
            return false;
        var trimmed = heroId.Trim();
        if (TheDragonsHeroId.IsAlias(trimmed))
            return AndroidCardFacets.Hero.TryToSource(CardHero.TheDragons, out hero);
        return Enum.TryParse(trimmed, true, out hero)
            && Enum.IsDefined(typeof(EHero), hero)
            && hero != EHero.Common;
    }

    private static ETier PortraitTier(PvpBattleManifest manifest) =>
        !string.IsNullOrWhiteSpace(manifest?.Participants?.OpponentRank)
        && Enum.TryParse(manifest.Participants.OpponentRank.Trim(), true, out ETier tier)
            ? tier
            : ETier.Bronze;

    private static ERank? TryParseRank(string? rank) =>
        !string.IsNullOrWhiteSpace(rank) && Enum.TryParse(rank.Trim(), true, out ERank parsed)
            ? parsed
            : null;

    private static BazaarCollectionLoadout EmptyLoadout(PvpBattleManifest manifest) =>
        new()
        {
            accountId = manifest.Participants.OpponentAccountId ?? string.Empty,
            heroSkinIds = new Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppStringArray(0L),
            cardSkinIds = new Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppStringArray(0L),
        };
}
