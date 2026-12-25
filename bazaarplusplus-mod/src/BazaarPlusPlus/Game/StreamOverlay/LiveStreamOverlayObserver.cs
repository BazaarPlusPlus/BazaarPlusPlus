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
    private IDisposable? _messages;
    private readonly List<LiveStreamOverlayCard> _cards = new(10);
    private readonly List<KeyValuePair<string, int>> _attributes = new(13);
    private static readonly Dictionary<ECardAttributeType, string> AttributeNames = Enum.GetValues(
            typeof(ECardAttributeType)
        )
        .Cast<ECardAttributeType>()
        .Distinct()
        .Where(a => LiveStreamOverlayAttributeFilter.IsDisplayed(EnumNames.Get(a)))
        .ToDictionary(a => a, a => EnumNames.Get(a));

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
            static () => CombatReplayRuntime.Instance?.IsSavedReplayPlaybackActive == true,
            () => services.RunContext.IsInGameRun
        );
        _messages = services.EventBus.Subscribe<RunMessageStreamFrameObserved>(_ =>
            _feed.Invalidate()
        );
        _captureSubscription = services.EventBus.Subscribe<PvpBattleCaptured>(_feed.OnPvpCaptured);
        Events.CombatEnded.AddListener(OnCombatEnded, this);
        Events.StateChanged.AddListener(OnStateChanged, this);
    }

    private void OnStateChanged(StateChangedEvent change)
    {
        _feed?.Invalidate();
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
        var count = 0;
        if (Data.Run?.Player != null)
        {
            foreach (var card in Data.GetCards<Card>(ECombatantId.Player, EInventorySection.Stash))
            {
                if (card?.Type != ECardType.Item)
                    continue;
                if (count == _cards.Count)
                    _cards.Add(CaptureCard(card, null));
                else
                    _cards[count] = CaptureCard(card, _cards[count]);
                count++;
            }
        }

        if (_cards.Count > count)
            _cards.RemoveRange(count, _cards.Count - count);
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
            StashCards = _cards,
        };
    }

    private LiveStreamOverlayCard CaptureCard(Card card, LiveStreamOverlayCard? previous)
    {
        var id = card.InstanceId.ToString();
        var name = card.Template?.InternalName;
        var size = card.Size switch
        {
            ECardSize.Medium => 2,
            ECardSize.Large => 3,
            _ => 1,
        };
        var slot = (int?)DesktopCardFacets.CapturedSocket(card.LeftSocketId);
        var tier = EnumNames.Get(card.Tier);
        var enchant = card.GetEnchantment() is { } value ? EnumNames.Get(value) : null;
        if (enchant == "None")
            enchant = null;
        CollectAttributes(card.Attributes, _attributes);

        if (
            previous != null
            && previous.InstanceId == id
            && previous.Name == name
            && previous.Size == size
            && previous.Slot == slot
            && previous.Tier == tier
            && previous.Enchant == enchant
            && Guid.TryParse(previous.TemplateId, out var template)
            && template == card.TemplateId
            && MatchesAttributes(previous.Attributes, _attributes)
        )
            return previous;
        return new(id, card.TemplateId.ToString(), name, size, slot, tier, enchant, _attributes);
    }

    internal static void CollectAttributes(
        Dictionary<ECardAttributeType, int>? attributes,
        List<KeyValuePair<string, int>> target
    )
    {
        target.Clear();
        if (attributes == null)
            return;
        foreach (var pair in attributes)
        {
            if (!AttributeNames.TryGetValue(pair.Key, out var key))
                continue;
            if (
                pair.Value > 0
                || (
                    pair.Key == ECardAttributeType.Ammo
                    && attributes.TryGetValue(ECardAttributeType.AmmoMax, out var max)
                    && max > 0
                )
            )
                target.Add(new(key, pair.Value));
        }
    }

    private static bool MatchesAttributes(
        IReadOnlyDictionary<string, int> published,
        List<KeyValuePair<string, int>> current
    )
    {
        if (published.Count != current.Count)
            return false;
        foreach (var pair in current)
            if (!published.TryGetValue(pair.Key, out var old) || old != pair.Value)
                return false;
        return true;
    }

    private void OnDestroy()
    {
        Events.StateChanged.RemoveListener(OnStateChanged);
        Events.CombatEnded.RemoveListener(OnCombatEnded);
        _messages?.Dispose();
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
