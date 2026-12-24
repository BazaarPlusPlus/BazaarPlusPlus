#nullable enable
using BazaarGameClient.Domain.Models.Cards;
using BazaarGameShared.Domain.Core.Types;
using BazaarPlusPlus.Core.Runtime;
using BazaarPlusPlus.Game.CombatReplay;
using BazaarPlusPlus.GameInterop.Cards;
using BazaarPlusPlus.Infrastructure;
using BazaarPlusPlus.Infrastructure.Logging;
using BazaarPlusPlus.Storage.Paths;
using TheBazaar;
using UnityEngine;

namespace BazaarPlusPlus.Game.StreamOverlay;

internal sealed class LiveStreamOverlayObserver : MonoBehaviour
{
    private IBppServices _services = null!;
    private LiveStreamOverlayWriter? _writer;
    private float _nextPoll;

    internal void Initialize(IBppServices services)
    {
        _services = services;
        _writer = new LiveStreamOverlayWriter(
            PathConstants.LiveOverlayState(services.Paths.RequireDataRoot()),
            static () => DateTimeOffset.UtcNow,
            onError: ex => Warn("write_failed", ex)
        );
    }

    private void Update()
    {
        if (_writer == null)
            return;

        try
        {
            if (
                CombatReplayRuntime.Instance?.IsSavedReplayPlaybackActive == true
                || AppState.CurrentState is ReplayState
            )
                return;

            var now = Time.unscaledTime;
            if (now >= _nextPoll)
            {
                _nextPoll = now + 0.25f;
                _writer.Observe(Capture());
            }
            _writer.FlushIfDue();
        }
        catch (Exception ex)
        {
            Warn("capture_failed", ex);
        }
    }

    private LiveStreamOverlaySnapshot Capture()
    {
        var context = _services.RunContext;
        if (!context.IsInGameRun)
            return LiveStreamOverlaySnapshot.Inactive;

        var probe = _services.RunSnapshot;
        var basics = probe.TryGetRunBasics(out var run) ? run : null;
        var stats = probe.TryGetPlayerStats(out var player) ? player : null;
        var rank = probe.TryGetRankSnapshot(basics?.Hero, out var standing) ? standing : null;
        var container = Data.Run?.Player?.Stash?.Container;
        var cards = new List<LiveStreamOverlayCard>();
        if (Data.Run?.Player != null)
        {
            foreach (var card in Data.GetCards<Card>(ECombatantId.Player, EInventorySection.Stash))
            {
                if (card?.Type == ECardType.Item)
                    cards.Add(CaptureCard(card));
            }
        }

        return new LiveStreamOverlaySnapshot
        {
            RunId = context.CurrentServerRunId,
            Hero = basics?.Hero,
            GameMode = basics?.GameMode,
            Day = basics?.Day,
            Hour = basics?.Hour,
            Victories = basics?.Victories,
            Losses = basics?.Losses,
            Prestige = stats?.Prestige,
            Level = stats?.Level,
            Gold = stats?.Gold,
            Income = stats?.Income,
            PlayerRank = rank?.Rank,
            PlayerRating = rank?.Rating,
            UnlockedStashSocketsMask =
                container == null ? 0x3FF : (int)(container.UnlockedSockets & 0x3FF),
            StashCards = cards,
        };
    }

    private static LiveStreamOverlayCard CaptureCard(Card card) =>
        new(
            card.InstanceId.ToString(),
            card.TemplateId.ToString(),
            card.Template?.InternalName,
            card.Size switch
            {
                ECardSize.Medium => 2,
                ECardSize.Large => 3,
                _ => 1,
            },
            (int?)DesktopCardFacets.CapturedSocket(card.LeftSocketId),
            card.Tier.ToString(),
            card.GetEnchantment()?.ToString(),
            card.Attributes?.Select(pair => new KeyValuePair<string, int>(
                pair.Key.ToString(),
                pair.Value
            ))
        );

    private void OnDestroy() => _writer?.MarkInactive();

    private static void Warn(string reason, Exception ex) =>
        BppLog.WarnEvent(
            new BppLogEvent(
                BppLogFeatureScope.RunLogging,
                "run_logging.live_overlay.degraded",
                storm: ["reason_code"]
            ),
            ex,
            ("reason_code", reason)
        );
}
