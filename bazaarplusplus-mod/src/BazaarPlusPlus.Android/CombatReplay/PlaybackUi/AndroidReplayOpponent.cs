using BazaarPlusPlus.Android.GameInterop;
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

    public async Task EnsureTemporaryPortraitAsync(
        PvpBattleManifest manifest,
        IReplayPlaybackOutcomeSink outcome
    )
    {
        if (_portrait is { WasCollected: false } && _portrait != null)
        {
            AndroidReplayPlaybackUi.ShowHeroPortrait(_portrait);
            AndroidReplayPlaybackUi.ActiveOpponentPortrait = _portrait;
            return;
        }
        var boardManager = BoardManager.Instance;
        if (boardManager is not { WasCollected: false } || boardManager == null)
        {
            outcome.ReportDegradation(ReplayPlaybackReasonCode.OpponentPortraitUnavailable);
            return;
        }
        var opponent = Data.SimPvpOpponent;
        EHero? hero = opponent?.Hero;
        if (hero is null or EHero.Common)
        {
            if (
                !ReplayIdentity.TryParseHero(
                    manifest.Participants.OpponentHero,
                    EHero.Common,
                    out var parsed
                )
            )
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
        if (skin is not { WasCollected: false } || skin == null)
        {
            outcome.ReportDegradation(ReplayPlaybackReasonCode.OpponentPortraitUnavailable);
            return;
        }
        var anchor = boardManager.GetAnchor(AnchorSide.Opponent, AnchorType.Portrait);
        var portrait = await Il2CppTasks.AwaitAsync(
            BoardBuilder.LoadHeroPortraitAsync(
                skin,
                ReplayIdentity.ParseRank<ETier>(manifest.Participants.OpponentRank) ?? ETier.Bronze,
                anchor,
                false
            ),
            "BoardBuilder.LoadHeroPortraitAsync"
        );
        if (portrait is not { WasCollected: false } || portrait == null)
        {
            outcome.ReportDegradation(ReplayPlaybackReasonCode.OpponentPortraitUnavailable);
            return;
        }
        if (
            Data.CurrentEncounterController is { WasCollected: false } encounter
            && encounter != null
        )
            encounter.ShowCard(false);
        portrait.gameObject.name = "ReplayOpponentPortrait";
        portrait.LockToSocket();
        if (boardManager.OpponentPortraitSocketController is { } socket && socket != null)
            portrait.AssignSocketController(socket);
        portrait.SetupHero();
        portrait.boardSection = Il2CppBazaarBattleService.Models.BazaarBoard.ESections.Opponent;
        portrait.socketOffset = portrait.mapOffset;
        portrait.EnableXPBar(false);
        portrait.SetArtLayerDefault();
        portrait.transform.SetLocalPositionAndRotation(
            portrait.socketOffset,
            UnityEngine.Quaternion.identity
        );
        portrait.transform.localScale = UnityEngine.Vector3.one;
        AndroidReplayPlaybackUi.ShowHeroPortrait(portrait);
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

        var portrait = _portrait;
        _portrait = null;
        AndroidReplayPlaybackUi.ActiveOpponentPortrait = null;
        if (portrait is { WasCollected: false } && portrait != null)
        {
            try
            {
                portrait.ClearSocketController();
                UnityEngine.Object.Destroy(portrait.gameObject);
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
        }
        var encounter = Data.CurrentEncounterController;
        if (encounter is { WasCollected: false } && encounter != null)
        {
            encounter.gameObject.SetActive(true);
            encounter.ShowCard(true);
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
        if (
            !ReplayIdentity.TryParseHero(
                manifest!.Participants.OpponentHero,
                EHero.Common,
                out var opponentHero
            )
        )
        {
            outcome.ReportDegradation(ReplayPlaybackReasonCode.OpponentIdentityUnavailable);
            return;
        }
        var participants = manifest.Participants;
        Data.SimPvpOpponent = new SimPvpOpponent(
            participants.OpponentName,
            null,
            null,
            AndroidGameIds.Optional(ReplayIdentity.ParseRank<ERank>(participants.OpponentRank)),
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

    private static BazaarCollectionLoadout EmptyLoadout(PvpBattleManifest manifest) =>
        new()
        {
            accountId = manifest.Participants.OpponentAccountId ?? string.Empty,
            heroSkinIds = new Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppStringArray(0L),
            cardSkinIds = new Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppStringArray(0L),
        };
}
