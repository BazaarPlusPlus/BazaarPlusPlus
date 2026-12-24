#nullable enable
using BazaarGameClient.Domain.Models.Cards;
using BazaarGameShared.Domain.Core.Types;
using BazaarPlusPlus.Core.Events;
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
    private LiveStreamOverlayFeed? _feed;
    private IDisposable? _captureSubscription;

    internal void Initialize(IBppServices services)
    {
        _services = services;
        _writer = new LiveStreamOverlayWriter(
            PathConstants.LiveOverlayState(services.Paths.RequireDataRoot()),
            static () => DateTimeOffset.UtcNow,
            onError: ex => Warn("write_failed", ex)
        );
        _feed = new LiveStreamOverlayFeed(
            _writer,
            Capture,
            static () => CombatReplayRuntime.Instance?.IsSavedReplayPlaybackActive == true
        );
        _captureSubscription = services.EventBus.Subscribe<PvpBattleCaptured>(_feed.OnPvpCaptured);
        Events.CombatEnded.AddListener(OnCombatEnded, this);
        Events.StateChanged.AddListener(OnStateChanged, this);
    }

    private void OnStateChanged(StateChangedEvent change)
    {
        var inPvp = change.CurrentState is PVPCombatState;
        if ((change.PreviousState is PVPCombatState) != inPvp)
            _feed?.SetPvpCombat(inPvp);
    }

    private void OnCombatEnded() => _feed?.SetPvpCombat(false);

    private void Update()
    {
        try
        {
            _feed?.Tick(Time.unscaledTime);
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

    private void OnDestroy()
    {
        Events.StateChanged.RemoveListener(OnStateChanged);
        Events.CombatEnded.RemoveListener(OnCombatEnded);
        _captureSubscription?.Dispose();
        _writer?.Dispose();
    }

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
