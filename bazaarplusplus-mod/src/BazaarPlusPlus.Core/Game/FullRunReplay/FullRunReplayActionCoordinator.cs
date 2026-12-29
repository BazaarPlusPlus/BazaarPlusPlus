using static BazaarPlusPlus.Game.FullRunReplay.FullRunReplaySimEventKind;
using static BazaarPlusPlus.Game.FullRunReplay.FullRunReplayStepKind;

namespace BazaarPlusPlus.Game.FullRunReplay;

public enum FullRunReplaySimEventKind
{
    CardFused,
    CardUpgraded,
    CardPurchased,
    CardMoved,
    CardSold,
    CardDisposed,
    CardEnchanted,
    StateTransitioned,
}

public readonly record struct FullRunReplaySimEvent(
    FullRunReplaySimEventKind Kind,
    string? InstanceId
);

public enum FullRunReplayItemRole
{
    Purchase,
    Move,
    Sale,
}

public readonly record struct FullRunReplayStepContext(
    FullRunReplayStepKind Kind,
    string? TargetInstanceId,
    bool IsFirstGameSimMessage,
    bool ContainsTargetCard
);

public interface IFullRunReplayActionHost
{
    void PlayButton(FullRunReplayStepKind kind);
    Task TryPlayPedestalAsync(string targetInstanceId);
    bool TrySelectItem(string instanceId, FullRunReplayItemRole role);
    void PlayPickup(FullRunReplayItemRole role);
    Task PlaySaleAsync();
    void SubscribeUpgrades(Action<string, bool> onUpgradeObserved);
    Task FinishPresentationAsync(
        bool animateMove,
        bool waitForAnimations,
        FullRunReplayItemRole? landRole,
        IReadOnlyList<string> skippedUpgradeIds
    );
    void Restore();
}

public sealed class FullRunReplayActionCoordinator
{
    private readonly IFullRunReplayActionHost _host;
    private readonly List<string> _skippedUpgrades = new();
    private readonly FullRunReplayItemRole? _landRole;
    private readonly bool _wait;

    private FullRunReplayActionCoordinator(
        IFullRunReplayActionHost host,
        FullRunReplayItemRole? landRole,
        bool wait
    )
    {
        _host = host;
        _landRole = landRole;
        _wait = wait;
    }

    public static async Task<FullRunReplayActionCoordinator> BeginAsync(
        FullRunReplayStepContext step,
        IReadOnlyList<FullRunReplaySimEvent> events,
        IFullRunReplayActionHost host
    )
    {
        if (step.IsFirstGameSimMessage)
            host.PlayButton(step.Kind);
        if (
            step.Kind == CommitToPedestal
            && step.TargetInstanceId is { } target
            && step.ContainsTargetCard
            && events.Any(e => e.Kind is CardUpgraded or CardEnchanted && e.InstanceId == target)
            && events.Any(e => e.Kind == StateTransitioned)
        )
            await host.TryPlayPedestalAsync(target);

        bool fusion = false,
            upgrades = false,
            move = false,
            sale = false;
        string? purchaseId = null;
        foreach (var (kind, id) in events)
        {
            switch (kind)
            {
                case CardFused:
                    fusion = true;
                    break;
                case CardUpgraded:
                    upgrades = true;
                    break;
                case CardPurchased when step.Kind == SelectItem:
                    purchaseId = id;
                    break;
                // Swaps may list the displaced card first. Keep it if the dragged card is unavailable.
                case CardMoved
                    when step.Kind == MoveItem
                        && id != null
                        && (!move || id == step.TargetInstanceId):
                    move = host.TrySelectItem(id, FullRunReplayItemRole.Move) || move;
                    break;
                case CardSold when step.Kind == SellCard && id != null:
                case CardDisposed
                    when step.Kind == SellCard
                        && !sale
                        && id != null
                        && id == step.TargetInstanceId:
                    sale = host.TrySelectItem(id, FullRunReplayItemRole.Sale);
                    break;
            }
        }
        // Latch only the last purchase, so earlier shop items never need restoring.
        var purchase =
            purchaseId != null && host.TrySelectItem(purchaseId, FullRunReplayItemRole.Purchase);
        FullRunReplayItemRole? landRole =
            move ? FullRunReplayItemRole.Move
            : purchase ? FullRunReplayItemRole.Purchase
            : null;
        if ((sale ? FullRunReplayItemRole.Sale : landRole) is { } pickup)
            host.PlayPickup(pickup);
        if (sale)
            await host.PlaySaleAsync();
        var action = new FullRunReplayActionCoordinator(
            host,
            landRole,
            purchase || fusion || upgrades
        );
        if (upgrades)
            host.SubscribeUpgrades(action.ObserveUpgrade);
        return action;
    }

    private void ObserveUpgrade(string id, bool defer)
    {
        if (defer)
            _skippedUpgrades.Add(id);
    }

    public Task FinishAsync() =>
        _host.FinishPresentationAsync(
            _landRole == FullRunReplayItemRole.Move,
            _wait,
            _landRole,
            _skippedUpgrades
        );

    public void Restore() => _host.Restore();
}
