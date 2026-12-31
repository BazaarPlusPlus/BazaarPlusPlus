using BazaarPlusPlus.Game.FullRunReplay;
using Xunit;
using static BazaarPlusPlus.Game.FullRunReplay.FullRunReplayItemRole;
using static BazaarPlusPlus.Game.FullRunReplay.FullRunReplaySimEventKind;
using static BazaarPlusPlus.Game.FullRunReplay.FullRunReplayStepKind;

public sealed class FullRunReplayActionTests
{
    [Theory]
    [InlineData(CardUpgraded, true, true, "target", true)]
    [InlineData(CardEnchanted, true, true, "target", true)]
    [InlineData(CardUpgraded, false, true, "target", false)]
    [InlineData(CardUpgraded, true, false, "target", false)]
    [InlineData(CardEnchanted, true, true, "other", false)]
    [InlineData(CardMoved, true, true, "target", false)]
    public async Task PedestalRequiresTargetEffectCardAndTransition(
        FullRunReplaySimEventKind effect,
        bool contains,
        bool transition,
        string id,
        bool expected
    )
    {
        var host = new FakeReplayActionHost();
        List<FullRunReplaySimEvent> events = [new(effect, id)];
        if (transition)
            events.Add(new(StateTransitioned, null));

        var action = await FullRunReplayActionCoordinator.BeginAsync(
            new(CommitToPedestal, "target", true, contains),
            events,
            host
        );
        Assert.Equal("button CommitToPedestal", host.Calls.First());
        Assert.Equal(expected, host.Calls.Contains("drop target"));
        if (expected)
            Assert.Null(host.Upgrade);
        await action.FinishAsync();
    }

    [Theory]
    [InlineData("target", "target")]
    [InlineData("missing", "other")]
    public async Task SwapKeepsFirstAvailableItemUntilDraggedItemResolves(
        string target,
        string selected
    )
    {
        var host = new FakeReplayActionHost();
        var action = await FullRunReplayActionCoordinator.BeginAsync(
            new(MoveItem, target, false, false),
            [
                new(CardPurchased, "shop"),
                new(CardMoved, "other"),
                new(CardMoved, target),
                new(CardMoved, "later"),
                new(CardSold, "sold"),
            ],
            host
        );
        await action.FinishAsync();
        action.Restore();
        Assert.Equal(
            new[]
            {
                "select Move other",
                $"select Move {target}",
                $"pickup Move {selected}",
                "move",
                "land Move",
                "restore",
            },
            host.Calls
        );
        Assert.Equal((true, false, (FullRunReplayItemRole?)Move), host.Finish);
    }

    [Theory]
    [InlineData(false, "target")]
    [InlineData(true, "sold")]
    public async Task SaleWinsOverMatchingDisposalAndIgnoresOtherRemovals(
        bool sold,
        string selected
    )
    {
        var host = new FakeReplayActionHost();
        List<FullRunReplaySimEvent> events =
        [
            new(CardDisposed, "other"),
            new(CardDisposed, "target"),
        ];
        if (sold)
            events.Add(new(CardSold, "sold"));
        events.Add(new(CardDisposed, "target"));
        var action = await FullRunReplayActionCoordinator.BeginAsync(
            new(SellCard, "target", false, false),
            events,
            host
        );
        Assert.DoesNotContain("select Sale other", host.Calls);
        Assert.Equal(new[] { $"pickup Sale {selected}", "sell" }, host.Calls.TakeLast(2));
        await action.FinishAsync();
        Assert.Equal((false, false, (FullRunReplayItemRole?)null), host.Finish);
    }

    [Fact]
    public async Task LastPurchaseLatchesAndLandsAfterWaiting()
    {
        var host = new FakeReplayActionHost();
        var action = await FullRunReplayActionCoordinator.BeginAsync(
            new(SelectItem, null, false, false),
            [new(CardPurchased, "first"), new(CardMoved, "other"), new(CardPurchased, "last")],
            host
        );
        await action.FinishAsync();
        Assert.Equal(
            new[] { "select Purchase last", "pickup Purchase last", "wait", "land Purchase" },
            host.Calls
        );
        Assert.Equal((false, true, (FullRunReplayItemRole?)Purchase), host.Finish);
    }

    [Fact]
    public async Task OnlyDeferredUpgradesSurviveDispatchInObservedOrder()
    {
        var host = new FakeReplayActionHost();
        var action = await FullRunReplayActionCoordinator.BeginAsync(
            new(Reroll, null, true, false),
            [new(CardUpgraded, "a"), new(CardUpgraded, "b")],
            host
        );
        Assert.Equal(new[] { "button Reroll", "subscribe" }, host.Calls);
        host.Upgrade!("a", true);
        host.Upgrade("a", false);
        host.Upgrade("b", true);
        await action.FinishAsync();
        Assert.Equal(new[] { "a", "b" }, host.Deferred);
        Assert.Equal((false, true, (FullRunReplayItemRole?)null), host.Finish);
        action.Restore();
        Assert.Null(host.Upgrade);
    }

    [Theory]
    [InlineData(CardFused, true)]
    [InlineData(CardPurchased, false)]
    [InlineData(CardEnchanted, false)]
    public async Task LaterMessagesSkipButtonAndOnlyFusionWaitsWithoutUpgradeOrPurchase(
        FullRunReplaySimEventKind kind,
        bool wait
    )
    {
        var host = new FakeReplayActionHost();
        var action = await FullRunReplayActionCoordinator.BeginAsync(
            new(Reroll, null, false, false),
            [new(kind, "id")],
            host
        );
        await action.FinishAsync();
        Assert.Equal(wait ? new[] { "wait" } : Array.Empty<string>(), host.Calls);
        Assert.Equal((false, wait, (FullRunReplayItemRole?)null), host.Finish);
    }

    [Fact]
    public async Task FailedSaleRestoresBeforeReturning()
    {
        var host = new FakeReplayActionHost { FailSale = true };
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            FullRunReplayActionCoordinator.BeginAsync(
                new(SellCard, "dust", false, false),
                [new(CardSold, "dust")],
                host
            )
        );
        Assert.Equal(["select Sale dust", "pickup Sale dust", "sell", "restore"], host.Calls);
    }

    private sealed class FakeReplayActionHost : IFullRunReplayActionHost
    {
        public readonly List<string> Calls = new();
        private string? _item;
        public bool FailSale;
        public Action<string, bool>? Upgrade;
        public (bool, bool, FullRunReplayItemRole?) Finish;
        public List<string> Deferred = [];

        public void PlayButton(FullRunReplayStepKind kind) => Calls.Add($"button {kind}");

        public Task<IReadOnlyList<FullRunReplaySimEvent>?> TryPlayPedestalAsync(
            string targetInstanceId
        )
        {
            Calls.Add($"drop {targetInstanceId}");
            return Task.FromResult<IReadOnlyList<FullRunReplaySimEvent>?>([]);
        }

        public bool TrySelectItem(string instanceId, FullRunReplayItemRole role)
        {
            Calls.Add($"select {role} {instanceId}");
            if (instanceId == "missing")
                return false;
            _item = instanceId;
            return true;
        }

        public void PlayPickup(FullRunReplayItemRole role) => Calls.Add($"pickup {role} {_item}");

        public Task PlaySaleAsync()
        {
            Calls.Add("sell");
            if (FailSale)
                throw new InvalidOperationException();
            return Task.CompletedTask;
        }

        public void SubscribeUpgrades(Action<string, bool> onUpgradeObserved)
        {
            Calls.Add("subscribe");
            Upgrade = onUpgradeObserved;
        }

        public Task AnimateMoveAsync()
        {
            Calls.Add("move");
            Finish.Item1 = true;
            return Task.CompletedTask;
        }

        public Task WaitForAnimationsAsync()
        {
            Calls.Add("wait");
            Finish.Item2 = true;
            return Task.CompletedTask;
        }

        public void Land(FullRunReplayItemRole role)
        {
            Calls.Add($"land {role}");
            Finish.Item3 = role;
        }

        public Task UpgradeAsync(string id)
        {
            Deferred.Add(id);
            return Task.CompletedTask;
        }

        public void Restore()
        {
            Calls.Add("restore");
            Upgrade = null;
        }
    }
}
