using BazaarPlusPlus.Core.Cards;
using BazaarPlusPlus.Core.Cards.CardRental;
using BazaarPlusPlus.Core.Cards.ItemBoards;
using Xunit;

namespace SettingsDockCore.Tests;

public sealed class CardRentalCoreTests
{
    private static readonly Guid Small = Guid.Parse("00000000-0000-0000-0000-000000000001");
    private static readonly Guid Medium = Guid.Parse("00000000-0000-0000-0000-000000000002");
    private static readonly Guid Missing = Guid.Parse("00000000-0000-0000-0000-0000000000ff");

    [Fact]
    public void A_board_card_rents_at_its_recorded_size_and_a_smaller_one_is_tiny()
    {
        var subject = CardRentalSubject.Of(
            new BppItemBoardCard
            {
                TemplateId = Medium,
                Tier = CardTier.Gold,
                Size = CardSize.Small,
            }
        );

        Assert.Equal(CardSize.Small, subject.ShownSize(CardSize.Medium));
        Assert.True(subject.IsTinyOn(CardSize.Medium));
        Assert.False(subject.IsTinyOn(CardSize.Small));
        Assert.True(subject.OnBoard);
    }

    [Fact]
    public void A_subject_with_no_recorded_size_shows_its_template_at_full_size()
    {
        var subject = new CardRentalSubject(Medium, CardTier.Bronze);

        Assert.Equal(CardSize.Medium, subject.ShownSize(CardSize.Medium));
        Assert.False(subject.IsTinyOn(CardSize.Medium));
        Assert.False(subject.OnBoard);
    }

    [Fact]
    public void A_rent_becomes_ready_after_instantiate_and_setup_and_its_return_pools_the_card()
    {
        var backend = new FakeBackend();
        var rental = new CardRentalCore<FakeCard, string>(backend);

        var lease = rental.Rent(new(Small, CardTier.Bronze), "grid");
        Assert.Equal(CardRentalLeaseState.Pending, lease.State);
        backend.CompleteAll();
        rental.Tick();
        Assert.Equal(CardRentalLeaseState.Pending, lease.State);
        backend.CompleteAll();
        rental.Tick();

        Assert.Equal(CardRentalLeaseState.Ready, lease.State);
        Assert.Equal("grid", lease.Card!.Parent);
        rental.Return(lease);
        Assert.Equal(CardRentalLeaseState.Released, lease.State);
        Assert.Null(lease.Card);
        Assert.Equal(1, rental.Pooled);
        Assert.Equal(0, rental.ActiveLeases);
        Assert.True(rental.IsBalanced);
    }

    [Fact]
    public void A_second_rent_of_the_same_kind_reuses_the_pooled_card()
    {
        var backend = new FakeBackend();
        var rental = new CardRentalCore<FakeCard, string>(backend);
        var first = RentReady(rental, backend, new(Small, CardTier.Bronze));
        var card = first.Card;
        rental.Return(first);

        var second = rental.Rent(new(Small, CardTier.Gold), "grid");
        backend.CompleteAll();
        rental.Tick();

        Assert.Equal(CardRentalLeaseState.Ready, second.State);
        Assert.Same(card, second.Card);
        Assert.Equal(CardTier.Gold, second.Card!.SetUpTier);
        Assert.Equal(1, rental.Instantiated);
        Assert.Equal(1, rental.PoolHits);
        Assert.True(rental.IsBalanced);
    }

    [Fact]
    public void A_full_pool_destroys_what_it_cannot_hold()
    {
        var backend = new FakeBackend();
        var rental = new CardRentalCore<FakeCard, string>(backend, maxPooledPerKind: 1);
        var leases = Enumerable
            .Range(0, 3)
            .Select(_ => rental.Rent(new(Small, CardTier.Bronze), "grid"))
            .ToArray();
        backend.CompleteAll();
        rental.Tick();
        backend.CompleteAll();
        rental.Tick();

        foreach (var lease in leases)
            rental.Return(lease);

        Assert.Equal(1, rental.Pooled);
        Assert.Equal(2, rental.Destroyed);
        Assert.True(rental.IsBalanced);
    }

    [Fact]
    public void Release_all_destroys_held_and_pooled_cards_and_an_in_flight_one_when_it_arrives()
    {
        var backend = new FakeBackend();
        var rental = new CardRentalCore<FakeCard, string>(backend);
        var held = RentReady(rental, backend, new(Small, CardTier.Bronze));
        var pooled = RentReady(rental, backend, new(Small, CardTier.Bronze));
        rental.Return(pooled);
        var inFlight = rental.Rent(new(Medium, CardTier.Bronze), "grid");

        Assert.Equal(2, rental.ReleaseAll());
        Assert.Equal(CardRentalLeaseState.Released, held.State);
        Assert.Equal(CardRentalLeaseState.Released, inFlight.State);
        Assert.Equal(0, rental.Pooled);
        Assert.Equal(2, rental.Destroyed);

        backend.CompleteAll();
        rental.Tick();

        Assert.Equal(3, rental.Instantiated);
        Assert.Equal(3, rental.Destroyed);
        Assert.Equal(0, rental.ActiveLeases);
        Assert.Equal(0, backend.Alive);
        Assert.True(rental.IsBalanced);
    }

    [Fact]
    public void A_card_returned_during_its_setup_leaves_the_view_so_a_view_destroyed_meanwhile_cannot_take_it()
    {
        var backend = new FakeBackend();
        var rental = new CardRentalCore<FakeCard, string>(backend);
        var lease = rental.Rent(new(Small, CardTier.Bronze), "old_view");
        backend.CompleteAll();
        rental.Tick(); // instantiated, now setting up under the old view
        Assert.NotNull(backend.CardUnder("old_view"));

        rental.Return(lease); // a relayout returns the view's cards ...
        backend.DestroyParent("old_view"); // ... and destroys the view before the setup ends
        backend.CompleteAll();
        rental.Tick();

        Assert.Equal(CardRentalLeaseState.Released, lease.State);
        Assert.Equal(0, rental.Lost);
        Assert.Equal(1, rental.Pooled);
        Assert.Equal(0, rental.ActiveLeases);
        Assert.True(rental.IsBalanced);
    }

    [Fact]
    public void A_release_all_during_a_setup_detaches_the_card_and_destroys_it_on_arrival()
    {
        var backend = new FakeBackend();
        var rental = new CardRentalCore<FakeCard, string>(backend);
        rental.Rent(new(Small, CardTier.Bronze), "old_view");
        backend.CompleteAll();
        rental.Tick();

        rental.ReleaseAll();
        backend.DestroyParent("old_view");
        backend.CompleteAll();
        rental.Tick();

        Assert.Equal(0, rental.Lost);
        Assert.Equal(1, rental.Destroyed);
        Assert.Equal(0, backend.Alive);
        Assert.True(rental.IsBalanced);
    }

    [Fact]
    public void Pooling_resumes_after_a_release_all_while_its_in_flight_card_is_still_destroyed()
    {
        var backend = new FakeBackend();
        var rental = new CardRentalCore<FakeCard, string>(backend);
        var before = rental.Rent(new(Small, CardTier.Bronze), "grid");
        backend.CompleteAll();
        rental.Tick(); // `before` is now setting up
        rental.ReleaseAll();
        var after = rental.Rent(new(Medium, CardTier.Bronze), "grid");
        backend.CompleteAll();
        rental.Tick(); // `before`'s setup ends: destroyed; `after` instantiated, setting up
        rental.Return(after); // returned during its setup

        backend.CompleteAll();
        rental.Tick();

        Assert.Equal(CardRentalLeaseState.Released, before.State);
        Assert.Equal(1, rental.Destroyed);
        Assert.Equal(1, rental.Pooled);
        Assert.True(rental.IsBalanced);
    }

    [Fact]
    public void A_missing_template_fails_the_lease_without_an_instance()
    {
        var backend = new FakeBackend();
        var rental = new CardRentalCore<FakeCard, string>(backend);

        var lease = rental.Rent(new(Missing, CardTier.Bronze), "grid");

        Assert.Equal(CardRentalLeaseState.Failed, lease.State);
        Assert.Equal("template_missing", lease.FailureReason);
        Assert.Equal(1, rental.Failed);
        Assert.Equal(0, rental.ActiveLeases);
        Assert.True(rental.IsBalanced);
    }

    [Fact]
    public void A_failed_setup_destroys_its_card_and_a_throwing_instantiate_fails_the_lease()
    {
        var backend = new FakeBackend { FailSetUps = true };
        var rental = new CardRentalCore<FakeCard, string>(backend);
        var lease = rental.Rent(new(Small, CardTier.Bronze), "grid");
        backend.CompleteAll();
        rental.Tick();
        backend.CompleteAll();
        rental.Tick();

        Assert.Equal(CardRentalLeaseState.Failed, lease.State);
        Assert.Equal(1, rental.Destroyed);

        backend.ThrowOnInstantiate = true;
        var thrown = rental.Rent(new(Small, CardTier.Bronze), "grid");
        Assert.Equal(CardRentalLeaseState.Failed, thrown.State);
        Assert.StartsWith("instantiate_threw:", thrown.FailureReason);
        Assert.Equal(2, rental.Failed);
        Assert.True(rental.IsBalanced);
    }

    [Fact]
    public void A_card_the_game_destroyed_counts_as_lost_and_is_never_reused()
    {
        var backend = new FakeBackend();
        var rental = new CardRentalCore<FakeCard, string>(backend);
        var lease = RentReady(rental, backend, new(Small, CardTier.Bronze));
        rental.Return(lease);
        backend.KillAll();

        var next = rental.Rent(new(Small, CardTier.Bronze), "grid");
        backend.CompleteAll();
        rental.Tick();
        backend.CompleteAll();
        rental.Tick();

        Assert.Equal(CardRentalLeaseState.Ready, next.State);
        Assert.Equal(1, rental.Lost);
        Assert.Equal(0, rental.PoolHits);
        Assert.True(rental.IsBalanced);
    }

    [Fact]
    public void A_saved_cards_values_reach_its_setup()
    {
        var backend = new FakeBackend();
        var rental = new CardRentalCore<FakeCard, string>(backend);
        var saved = new Dictionary<string, int> { ["DamageAmount"] = 20, ["BurnApplyAmount"] = 20 };
        var lease = RentReady(rental, backend, new(Small, CardTier.Gold, null, saved));
        Assert.Same(saved, lease.Card!.SetUpAttributes);
        Assert.True(rental.IsBalanced);
    }

    [Fact]
    public void Two_copies_of_one_card_with_different_values_each_hold_their_own_instance()
    {
        var backend = new FakeBackend();
        var rental = new CardRentalCore<FakeCard, string>(backend);
        var low = new Dictionary<string, int> { ["PoisonApplyAmount"] = 3 };
        var high = new Dictionary<string, int> { ["PoisonApplyAmount"] = 6 };

        var first = RentReady(rental, backend, new(Small, CardTier.Silver, null, low));
        var second = RentReady(rental, backend, new(Small, CardTier.Silver, null, high));

        Assert.NotSame(first.Card, second.Card);
        Assert.Same(low, first.Card!.SetUpAttributes);
        Assert.Same(high, second.Card!.SetUpAttributes);

        rental.Return(second);
        var template = RentReady(rental, backend, new(Small, CardTier.Silver));
        Assert.Null(template.Card!.SetUpAttributes);
        Assert.Equal(1, rental.PoolHits);
        Assert.True(rental.IsBalanced);
    }

    [Fact]
    public void The_attributes_key_ignores_order_and_tells_values_apart()
    {
        var key = CardRentalSubject.AttributesKey(
            new Dictionary<string, int> { ["HealAmount"] = 5, ["DamageAmount"] = -2 }
        );

        Assert.Equal("DamageAmount=-2,HealAmount=5", key);
        Assert.Equal(
            key,
            CardRentalSubject.AttributesKey(
                new Dictionary<string, int> { ["DamageAmount"] = -2, ["HealAmount"] = 5 }
            )
        );
        Assert.NotEqual(
            key,
            CardRentalSubject.AttributesKey(
                new Dictionary<string, int> { ["DamageAmount"] = -2, ["HealAmount"] = 6 }
            )
        );
        Assert.Equal(string.Empty, CardRentalSubject.AttributesKey(null));
        Assert.Equal(string.Empty, CardRentalSubject.AttributesKey(new Dictionary<string, int>()));
    }

    [Fact]
    public void ReleaseIdlePool_destroys_parked_cards_without_disturbing_active_leases()
    {
        var backend = new FakeBackend();
        var rental = new CardRentalCore<FakeCard, string>(backend);

        var first = RentReady(rental, backend, new(Small, CardTier.Bronze));
        var second = RentReady(rental, backend, new(Small, CardTier.Silver));
        rental.Return(first);

        Assert.Equal(1, rental.Pooled);
        Assert.Equal(1, rental.ActiveLeases);
        Assert.Equal(1, rental.Held);

        var destroyed = rental.ReleaseIdlePool();

        Assert.Equal(1, destroyed);
        Assert.Equal(0, rental.Pooled);
        Assert.Equal(1, rental.Destroyed);
        Assert.Equal(1, rental.ActiveLeases);
        Assert.Equal(1, rental.Held);
        Assert.Equal(CardRentalLeaseState.Ready, second.State);
        Assert.True(second.Card!.Alive);
        Assert.Equal(1, backend.Alive);
        Assert.True(rental.IsBalanced);

        Assert.Equal(0, rental.ReleaseIdlePool());

        rental.Return(second);
        Assert.Equal(1, rental.Pooled);
        Assert.Equal(1, rental.ReleaseIdlePool());
        Assert.Equal(0, rental.Pooled);
        Assert.Equal(2, rental.Destroyed);
        Assert.Equal(0, backend.Alive);
        Assert.True(rental.IsBalanced);
    }

    [Fact]
    public void ReleaseIdlePool_accounts_for_externally_destroyed_parked_cards()
    {
        var backend = new FakeBackend();
        var rental = new CardRentalCore<FakeCard, string>(backend);

        var alive = RentReady(rental, backend, new(Small, CardTier.Bronze));
        var dead = RentReady(rental, backend, new(Medium, CardTier.Silver));
        rental.Return(alive);
        rental.Return(dead);
        backend.KillKind("medium");

        Assert.Equal(1, rental.ReleaseIdlePool());
        Assert.Equal(0, rental.Pooled);
        Assert.Equal(1, rental.Lost);
        Assert.Equal(1, rental.Destroyed);
        Assert.Equal(0, backend.Alive);
        Assert.True(rental.IsBalanced);
    }

    [Fact]
    public void ReleaseIdlePool_destroys_in_flight_released_instantiate_and_setup_leases_on_arrival()
    {
        var backend = new FakeBackend();
        var rental = new CardRentalCore<FakeCard, string>(backend);

        // 1. Live lease stays untouched.
        var live = RentReady(rental, backend, new(Small, CardTier.Bronze));
        // 2. Advance inSetUp past Instantiate into SetUp, then release while SetUp is still in flight.
        var inSetUp = rental.Rent(new(Small, CardTier.Gold), "grid");
        backend.CompleteAll();
        rental.Tick();
        Assert.Equal(CardRentalLeaseState.Pending, inSetUp.State);
        rental.Return(inSetUp);
        // 3. Start inInstantiate AFTER inSetUp settled Instantiate, then release while Instantiate is still in flight.
        var inInstantiate = rental.Rent(new(Medium, CardTier.Silver), "grid");
        rental.Return(inInstantiate);

        Assert.Equal(0, rental.Pooled);
        Assert.Equal(3, rental.ActiveLeases);
        Assert.True(rental.HasLiveLeases);
        Assert.Equal(0, rental.ReleaseIdlePool());

        // Settle both in-flight operations: neither should park back into _pool.
        backend.CompleteAll();
        rental.Tick();
        backend.CompleteAll();
        rental.Tick();

        Assert.Equal(0, rental.Pooled);
        Assert.Equal(1, rental.ActiveLeases);
        Assert.True(rental.HasLiveLeases);
        Assert.Equal(CardRentalLeaseState.Ready, live.State);
        Assert.True(live.Card!.Alive);
        Assert.Equal(2, rental.Destroyed);
        Assert.True(rental.IsBalanced);

        // With only an in-flight Released lease remaining, ActiveLeases > 0 but HasLiveLeases is false.
        rental.Return(live);
        Assert.Equal(1, rental.ReleaseIdlePool());
        var releasedOnly = rental.Rent(new(Medium, CardTier.Bronze), "grid");
        rental.Return(releasedOnly);
        Assert.Equal(1, rental.ActiveLeases);
        Assert.False(rental.HasLiveLeases);
        Assert.Equal(0, rental.ReleaseIdlePool());
        backend.CompleteAll();
        rental.Tick();
        Assert.Equal(0, rental.ActiveLeases);
        Assert.Equal(0, rental.Pooled);
        Assert.Equal(0, backend.Alive);
        Assert.True(rental.IsBalanced);
    }

    [Fact]
    public void ReleaseIdlePool_handles_backend_destroy_throw_and_reentrant_return()
    {
        var backend = new FakeBackend();
        var rental = new CardRentalCore<FakeCard, string>(backend);

        var pooled = RentReady(rental, backend, new(Small, CardTier.Bronze));
        var active = RentReady(rental, backend, new(Medium, CardTier.Silver));
        rental.Return(pooled);

        backend.ThrowOnDestroy = true;
        backend.OnDestroy = _ =>
        {
            if (active.State == CardRentalLeaseState.Ready)
                rental.Return(active);
        };

        var destroyed = rental.ReleaseIdlePool();

        Assert.Equal(1, destroyed);
        // Reentrantly returned card entered the fresh pool rather than being dropped by Clear().
        Assert.Equal(1, rental.Pooled);
        Assert.Equal(0, rental.ActiveLeases);
        Assert.True(rental.IsBalanced);
    }

    [Fact]
    public void ReleaseIdlePool_preserves_unreturned_pending_lease_across_repeated_pauses()
    {
        var backend = new FakeBackend();
        var rental = new CardRentalCore<FakeCard, string>(backend);

        var pending = rental.Rent(new(Small, CardTier.Bronze), "grid");
        Assert.Equal(CardRentalLeaseState.Pending, pending.State);
        Assert.True(rental.HasLiveLeases);

        Assert.Equal(0, rental.ReleaseIdlePool());
        Assert.Equal(0, rental.ReleaseIdlePool());
        Assert.Equal(0, rental.Destroyed);
        Assert.Equal(1, rental.ActiveLeases);
        Assert.True(rental.HasLiveLeases);

        for (var step = 0; step < 4 && pending.State == CardRentalLeaseState.Pending; step++)
        {
            backend.CompleteAll();
            rental.Tick();
        }
        Assert.Equal(CardRentalLeaseState.Ready, pending.State);
        Assert.True(pending.Card!.Alive);
        Assert.True(rental.IsBalanced);
    }

    private static CardRentalLease<FakeCard> RentReady(
        CardRentalCore<FakeCard, string> rental,
        FakeBackend backend,
        CardRentalSubject subject
    )
    {
        var lease = rental.Rent(subject, "grid");
        for (var step = 0; step < 4 && lease.State == CardRentalLeaseState.Pending; step++)
        {
            backend.CompleteAll();
            rental.Tick();
        }
        Assert.Equal(CardRentalLeaseState.Ready, lease.State);
        return lease;
    }

    private sealed class FakeCard(string kind)
    {
        public string Kind { get; } = kind;
        public bool Alive { get; set; } = true;
        public string? Parent { get; set; }
        public CardTier? SetUpTier { get; set; }
        public IReadOnlyDictionary<string, int>? SetUpAttributes { get; set; }
    }

    private sealed class Operation
    {
        public bool Done { get; set; }
        public CardRentalSubject Subject { get; init; }
    }

    private sealed class FakeBackend : ICardRentalBackend<FakeCard, string>
    {
        private readonly List<Operation> _operations = new();
        private readonly List<FakeCard> _cards = new();

        public bool FailSetUps { get; set; }
        public bool ThrowOnInstantiate { get; set; }
        public bool ThrowOnDestroy { get; set; }
        public Action<FakeCard>? OnDestroy { get; set; }
        public int Alive => _cards.Count(card => card.Alive);

        public void CompleteAll()
        {
            foreach (var operation in _operations)
                operation.Done = true;
        }

        public void KillAll()
        {
            foreach (var card in _cards)
                card.Alive = false;
        }

        public void KillKind(string kind)
        {
            foreach (var card in _cards)
                if (card.Kind == kind)
                    card.Alive = false;
        }

        public string? ResolveKind(CardRentalSubject subject, out string? failureReason)
        {
            failureReason = null;
            if (subject.TemplateId == Small)
                return "small";
            if (subject.TemplateId == Medium)
                return "medium";
            failureReason = "template_missing";
            return null;
        }

        public object BeginInstantiate(CardRentalSubject subject, string kind)
        {
            if (ThrowOnInstantiate)
                throw new InvalidOperationException("loader missing");
            var operation = new Operation { Subject = subject };
            _operations.Add(operation);
            return operation;
        }

        public bool TryCompleteInstantiate(
            object operation,
            out FakeCard? card,
            out string? failureReason
        )
        {
            card = null;
            failureReason = null;
            var op = (Operation)operation;
            if (!op.Done)
                return false;
            _operations.Remove(op);
            card = new FakeCard(ResolveKind(op.Subject, out _)!);
            _cards.Add(card);
            return true;
        }

        public object BeginSetUp(FakeCard card, CardRentalSubject subject, string parent)
        {
            card.Parent = parent;
            var operation = new Operation { Subject = subject };
            _operations.Add(operation);
            return operation;
        }

        public bool TryCompleteSetUp(object operation, FakeCard card, out string? failureReason)
        {
            failureReason = null;
            var op = (Operation)operation;
            if (!op.Done)
                return false;
            _operations.Remove(op);
            if (FailSetUps)
            {
                failureReason = "setup_faulted";
                return true;
            }
            card.SetUpTier = op.Subject.Tier;
            card.SetUpAttributes = op.Subject.Attributes;
            return true;
        }

        public void Park(FakeCard card) => card.Parent = "pool";

        public void Detach(FakeCard card) => card.Parent = "pool";

        // Model Unity destroying a view and every card still parented to it.
        public void DestroyParent(string parent)
        {
            foreach (var card in _cards)
                if (card.Parent == parent)
                    card.Alive = false;
        }

        public FakeCard? CardUnder(string parent) =>
            _cards.FirstOrDefault(card => card.Parent == parent);

        public void Destroy(FakeCard card)
        {
            OnDestroy?.Invoke(card);
            if (ThrowOnDestroy)
                throw new InvalidOperationException("destroy failed");
            card.Alive = false;
        }

        public bool IsAlive(FakeCard card) => card.Alive;
    }
}
