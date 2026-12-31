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
    Task<IReadOnlyList<FullRunReplaySimEvent>?> TryPlayPedestalAsync(string targetInstanceId);
    bool TrySelectItem(string instanceId, FullRunReplayItemRole role);
    void PlayPickup(FullRunReplayItemRole role);
    Task PlaySaleAsync();
    void SubscribeUpgrades(Action<string, bool> onUpgradeObserved);
    Task AnimateMoveAsync();
    Task WaitForAnimationsAsync();
    void Land(FullRunReplayItemRole role);
    Task UpgradeAsync(string id);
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

    public static Task<FullRunReplayActionCoordinator> BeforeAsync(
        FullRunReplayStep step,
        byte[] bytes,
        Func<string, bool> containsCard,
        IReadOnlyList<FullRunReplaySimEvent> events,
        IFullRunReplayActionHost host
    )
    {
        var first = step.Messages.FirstOrDefault(f =>
            f.Metadata.MessageKind == FullRunMessageKind.GameSim
        );
        return BeginAsync(
            new(
                step.Kind,
                step.TargetInstanceId,
                ReferenceEquals(first?.Bytes, bytes),
                step.Kind == CommitToPedestal
                    && step.TargetInstanceId is { } target
                    && containsCard(target)
            ),
            events,
            host
        );
    }

    public static async Task<FullRunReplayActionCoordinator> BeginAsync(
        FullRunReplayStepContext step,
        IReadOnlyList<FullRunReplaySimEvent> events,
        IFullRunReplayActionHost host
    )
    {
        try
        {
            if (step.IsFirstGameSimMessage)
                host.PlayButton(step.Kind);
            if (
                step.Kind == CommitToPedestal
                && step.TargetInstanceId is { } target
                && step.ContainsTargetCard
                && events.Any(e =>
                    e.Kind is CardUpgraded or CardEnchanted && e.InstanceId == target
                )
                && events.Any(e => e.Kind == StateTransitioned)
            )
                events = await host.TryPlayPedestalAsync(target) ?? events;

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
                purchaseId != null
                && host.TrySelectItem(purchaseId, FullRunReplayItemRole.Purchase);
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
        catch
        {
            host.Restore();
            throw;
        }
    }

    private void ObserveUpgrade(string id, bool defer)
    {
        if (defer)
            _skippedUpgrades.Add(id);
    }

    public async Task FinishAsync()
    {
        if (_landRole == FullRunReplayItemRole.Move)
            await _host.AnimateMoveAsync();
        if (_wait)
            await WaitForEffectAsync(_host.WaitForAnimationsAsync);
        if (_landRole is { } role)
            _host.Land(role);
        foreach (var id in _skippedUpgrades)
            await _host.UpgradeAsync(id);
    }

    private static async Task WaitForEffectAsync(Func<Task> wait)
    {
        try
        {
            await wait();
        }
        catch (TimeoutException)
        { /* An interrupted animation cannot block the next choice. */
        }
    }

    public static async Task DropAsync(
        Func<bool> alive,
        Action show,
        Action drop,
        Func<Task> nextFrame,
        Func<bool> consume,
        Func<Task> wait
    )
    {
        show();
        await nextFrame();
        if (!alive())
            return;
        drop();
        await nextFrame();
        if (alive() && consume())
            await WaitForEffectAsync(wait);
    }

    public static async Task DispatchAsync(
        FullRunReplayActionCoordinator? action,
        Func<Task> dispatch
    )
    {
        try
        {
            await dispatch();
            if (action != null)
                await action.FinishAsync();
        }
        finally
        {
            action?.Restore();
        }
    }

    // The native 0.3 s MoveAsync owns the root transform. Lift the rig independently.
    public static (float Lift, float Scale) Motion(float progress, bool selling)
    {
        var arc = 4 * progress * (1 - progress);
        return selling
            ? (1.6f * progress + .4f * arc, 1 - .65f * progress * progress)
            : (.42f * arc, 1 + .07f * arc);
    }

    public void Restore() => _host.Restore();
}
