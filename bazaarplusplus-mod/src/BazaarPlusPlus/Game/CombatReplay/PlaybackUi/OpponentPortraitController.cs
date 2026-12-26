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
    private Action? _restoreSelection;
    private EHero? _originalRunHero;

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
            _portrait.gameObject.SetActive(true);
            _portrait.ShowCard(show: true);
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
                !CombatReplayHeroIdentity.TryParse(
                    manifest.Participants.OpponentHero,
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
            ResolvePortraitTier(manifest),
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
        portraitController.gameObject.SetActive(true);
        portraitController.ShowCard(show: true);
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

    internal static EHero? ReplayPlayerHeroOverride { get; private set; }

    internal bool RestoreWarmPortrait { get; set; }

    public EHero? ApplySelectedHeroOverride(PvpBattleManifest manifest) =>
        ApplyRunHeroOverride(manifest?.Participants?.PlayerHero);

    internal EHero? ApplyRunHeroOverride(string? hero)
    {
        RestoreSelectedHeroOverride();
        if (!CombatReplayHeroIdentity.TryParse(hero, out var replayHero))
            return null;

        _originalRunHero = Data.Run?.Player?.Hero ?? EHero.Common;
        OverrideSelection(
            typeof(Data),
            typeof(Data).Assembly.GetType("TheBazaar.ClientCache"),
            replayHero
        );
        ReplayPlayerHeroOverride = replayHero;
        return replayHero;
    }

    internal void OverrideSelection(Type data, Type? clientCache, EHero replayHero)
    {
        const BindingFlags flags =
            BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
        var menu = data.GetField("MenuSelection", flags);
        // Modern RunConfig.SetSelectedHero broadcasts HeroChanged even while the lobby is live.
        _restoreSelection =
            menu != null
                ? OverrideHero(menu.GetValue(null), true, replayHero)
                : OverrideHero(
                    clientCache?.GetField("RunConfig", flags)?.GetValue(null),
                    false,
                    replayHero
                );
    }

    public void RestoreSelectedHeroOverride()
    {
        ReplayPlayerHeroOverride = null;
        var original = _originalRunHero;
        var refresh = RestoreWarmPortrait;
        _originalRunHero = null;
        RestoreWarmPortrait = false;
        var restore = _restoreSelection;
        _restoreSelection = null;
        try
        {
            restore?.Invoke();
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
            var board = Singleton<BoardManager>.Instance;
            if (board == null)
                return;
            var refresh = typeof(BoardManager).GetMethod(
                "RefreshPlayerPortraitAsync",
                BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic,
                null,
                [typeof(bool)],
                null
            );
            if (refresh?.Invoke(board, [false]) is Task task)
                await task;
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
            !CombatReplayHeroIdentity.TryParse(
                manifest!.Participants.OpponentHero,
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
            TryParseRank(manifest.Participants.OpponentRank),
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

    private static ETier ResolvePortraitTier(PvpBattleManifest manifest)
    {
        if (
            !string.IsNullOrWhiteSpace(manifest?.Participants?.OpponentRank)
            && Enum.TryParse(manifest.Participants.OpponentRank.Trim(), true, out ETier tier)
        )
            return tier;

        return ETier.Bronze;
    }

    private static Action? OverrideHero(object? target, bool menu, EHero replayHero)
    {
        if (
            target?.GetType().GetProperty("Hero")?.GetValue(target) is not EHero original
            || original == replayHero
        )
            return null;

        var setter = menu
            ? target.GetType().GetMethod("SetHero", [typeof(EHero), typeof(bool)])
            : target.GetType().GetMethod("SetSelectedHero", [typeof(EHero)]);
        if (setter == null)
            return null;

        void Set(EHero hero) => setter.Invoke(target, menu ? [hero, false] : [hero]);
        Set(replayHero);
        return () =>
        {
            if (
                target.GetType().GetProperty("Hero")?.GetValue(target) is EHero current
                && current == replayHero
            )
                Set(original);
        };
    }

    private static ERank? TryParseRank(string? rank)
    {
        if (!string.IsNullOrWhiteSpace(rank) && Enum.TryParse(rank.Trim(), true, out ERank parsed))
            return parsed;

        return null;
    }
}
