#nullable enable
using System.Reflection;
using BazaarGameShared.Domain.Core.Types;
using BazaarGameShared.Infra.Messages;
using BazaarGameShared.Infra.Messages.GameSimEvents;
using BazaarGameShared.TempoNet.Enums;
using BazaarGameShared.TempoNet.Models;
using BazaarPlusPlus.Game.PvpBattles;
using BazaarPlusPlus.GameInterop;
using BazaarPlusPlus.Infrastructure;
using BazaarPlusPlus.Infrastructure.Logging;
using TheBazaar;
using TheBazaar.AppFramework;
using TheBazaar.Assets.Scripts.ScriptableObjectsScripts;
using UnityEngine;

namespace BazaarPlusPlus.Game.CombatReplay.PlaybackUi;

internal sealed class OpponentPortraitController
{
    private readonly Action<UnityEngine.Object> _destroyHandle;
    private EncounterController? _portrait;
    private bool _ownsOpponentIdentity;

    public OpponentPortraitController(Action<UnityEngine.Object> destroyHandle)
    {
        _destroyHandle = destroyHandle ?? throw new ArgumentNullException(nameof(destroyHandle));
    }

    public async Task EnsureTemporaryOpponentPortraitAsync(
        PvpBattleManifest manifest,
        IReplayPlaybackOutcomeSink outcome
    )
    {
        if (_portrait != null)
        {
            HealthBarBinder.ShowHeroPortrait(_portrait);
            PlaybackUiState.ActiveOpponentPortrait = _portrait;
            return;
        }

        var boardManager = Singleton<BoardManager>.Instance;
        if (boardManager == null)
        {
            outcome.ReportDegradation(ReplayPlaybackReasonCode.OpponentPortraitUnavailable);
            return;
        }

        var hero = Data.SimPvpOpponent?.Hero;
        if (!hero.HasValue || hero.Value == EHero.Common)
        {
            if (
                !ReplayIdentity.TryParseHero(
                    manifest.Participants.OpponentHero,
                    EHero.Common,
                    out var parsedHero
                )
            )
            {
                outcome.ReportDegradation(ReplayPlaybackReasonCode.OpponentPortraitUnavailable);
                return;
            }

            hero = parsedHero;
        }

        var collectionManager = Services.Get<CollectionManager>();
        if (collectionManager == null)
            throw new InvalidOperationException("CollectionManager is unavailable.");

        var loadout =
            Data.SimPvpOpponent?.PlayerLoadout
            ?? new BazaarCollectionLoadout
            {
                accountId = manifest.Participants.OpponentAccountId ?? string.Empty,
                heroSkinIds = Array.Empty<string>(),
                cardSkinIds = Array.Empty<string>(),
            };

        var useLocalSkin = ReplaySavedStateRules.UseLocalOpponentSkin(
            loadout.accountId,
            manifest.Participants.OpponentAccountId,
            BppClientCacheBridge.TryGetProfileAccountId(),
            loadout.heroSkinIds?.Length
        );
#pragma warning disable CS0618
        var skinData = useLocalSkin
            ? await collectionManager.GetEquippedHeroSkin(hero.Value)
            : await collectionManager.GetEquippedHeroSkin(hero.Value, loadout);
#pragma warning restore CS0618
        if (skinData == null)
        {
            outcome.ReportDegradation(ReplayPlaybackReasonCode.OpponentPortraitUnavailable);
            return;
        }

        var anchor = boardManager.GetAnchor(AnchorSide.Opponent, AnchorType.Portrait);
        var portraitController = await LoadHeroPortraitAsync(
            skinData,
            ReplayIdentity.ParseRank<ETier>(manifest.Participants.OpponentRank) ?? ETier.Bronze,
            anchor
        );
        if (portraitController == null)
        {
            outcome.ReportDegradation(ReplayPlaybackReasonCode.OpponentPortraitUnavailable);
            return;
        }

        if (Data.CurrentEncounterController != null)
            Data.CurrentEncounterController.ShowCard(show: false);

        portraitController.gameObject.name = "ReplayOpponentPortrait";
        portraitController.LockToSocket();
        if (boardManager.OpponentPortraitSocketController is { } socket && socket != null)
            portraitController.AssignSocketController(socket);
        portraitController.SetupHero();
        portraitController.boardSection = BazaarBattleService.Models.BazaarBoard.ESections.Opponent;
        portraitController.socketOffset = portraitController.mapOffset;
        portraitController.EnableXPBar(false);
        portraitController.SetArtLayerDefault();
        portraitController.transform.SetLocalPositionAndRotation(
            portraitController.socketOffset,
            UnityEngine.Quaternion.identity
        );
        portraitController.transform.localScale = UnityEngine.Vector3.one;
        HealthBarBinder.ShowHeroPortrait(portraitController);
        _portrait = portraitController;
        PlaybackUiState.ActiveOpponentPortrait = _portrait;
    }

    public void Cleanup(string? battleId = null)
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
                _portrait.ClearSocketController();
                _destroyHandle(_portrait.gameObject);
            }
            catch (Exception ex)
            {
                BppLog.DebugEvent(
                    new BppLogEvent(
                        BppLogFeatureScope.CombatReplay,
                        "combat_replay.playback.cleanup_observed"
                    ),
                    ex,
                    () =>
                        [
                            ("stage", "opponent_portrait"),
                            ("removed_count", 0),
                            ("battle_id", battleId, BppLogCorrelationPolicy.Short),
                        ]
                );
            }

            _portrait = null;
            PlaybackUiState.ActiveOpponentPortrait = null;
        }

        if (Data.CurrentEncounterController != null)
        {
            Data.CurrentEncounterController.gameObject.SetActive(true);
            Data.CurrentEncounterController.ShowCard(show: true);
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
            // Older clients update the opponent inline during message injection.
            var apply = typeof(Data).GetMethod("ApplySimPvpOpponent", [typeof(SimPvpOpponent)]);
            if (apply != null)
                apply.Invoke(null, [pvpOpponent]);
            else
            {
                Data.SimPvpOpponent = pvpOpponent;
                Data.UpdateOpponentCollectibles();
            }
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

        var opponentLoadout = new BazaarCollectionLoadout
        {
            accountId = manifest.Participants.OpponentAccountId ?? string.Empty,
            heroSkinIds = Array.Empty<string>(),
            cardSkinIds = Array.Empty<string>(),
        };

        Data.SimPvpOpponent = new SimPvpOpponent(
            manifest.Participants.OpponentName,
            null,
            null,
            ReplayIdentity.ParseRank<ERank>(manifest.Participants.OpponentRank),
            manifest.Participants.OpponentRating ?? 0,
            null,
            null,
            null,
            manifest.Participants.OpponentLevel,
            opponentHero,
            opponentLoadout,
            null
        );
    }

    private static async Task<EncounterController?> LoadHeroPortraitAsync(
        SkinAssetDataSO skinData,
        ETier tier,
        Transform parent
    )
    {
        var boardBuilderType = typeof(BoardBuilder);
        var loadMethod = boardBuilderType.GetMethod(
            "LoadHeroPortraitAsync",
            BindingFlags.Static | BindingFlags.NonPublic
        );
        if (loadMethod == null)
            throw new MissingMethodException(boardBuilderType.FullName, "LoadHeroPortraitAsync");

        var taskObject = loadMethod.Invoke(null, new object?[] { skinData, tier, parent, false });
        if (taskObject is Task<EncounterController> typedTask)
            return await typedTask;

        if (taskObject is not Task task)
            return taskObject as EncounterController;

        await task;
        return task.GetType()
                .GetProperty("Result", BindingFlags.Instance | BindingFlags.Public)
                ?.GetValue(task) as EncounterController;
    }
}
