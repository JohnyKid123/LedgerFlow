using LedgerFlow.Core.Aggregates;
using LedgerFlow.Core.Domain;
using LedgerFlow.Core.Events;
using LedgerFlow.Core.Projections;
using LedgerFlow.Core.Serialization;

namespace LedgerFlow.UnitTests;

public sealed class ReplayAndSnapshotTests
{
    private static readonly DateTimeOffset T0 = new(2026, 3, 1, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Replay_ReconstructsBalanceFromPostedEntries()
    {
        var cashId = Guid.NewGuid();
        var revenueId = Guid.NewGuid();
        var history = CashHistory(cashId, revenueId);

        var state = AccountProjector.Replay(history);

        Assert.Equal(7500, state.BalanceMinor);
        Assert.Equal(7500, state.DebitTotalMinor);
        Assert.Equal(0, state.CreditTotalMinor);
        Assert.Equal(3, state.Version);
        Assert.Equal(AccountStatus.Open, state.Status);
    }

    [Fact]
    public void ReplayToVersion_ReturnsPointInTimeBalance()
    {
        var cashId = Guid.NewGuid();
        var revenueId = Guid.NewGuid();
        var history = CashHistory(cashId, revenueId);

        var atOpen = AccountProjector.ReplayToVersion(history, 1);
        var afterFirst = AccountProjector.ReplayToVersion(history, 2);
        var afterSecond = AccountProjector.ReplayToVersion(history, 3);

        Assert.Equal(0, atOpen.BalanceMinor);
        Assert.Equal(5000, afterFirst.BalanceMinor);
        Assert.Equal(7500, afterSecond.BalanceMinor);
    }

    [Fact]
    public void ReplayAsOf_UsesEventTimestamps()
    {
        var cashId = Guid.NewGuid();
        var revenueId = Guid.NewGuid();
        var history = CashHistory(cashId, revenueId);

        var beforeSecondPost = AccountProjector.ReplayAsOf(history, T0.AddMinutes(90));
        var afterSecondPost = AccountProjector.ReplayAsOf(history, T0.AddHours(3));

        Assert.Equal(5000, beforeSecondPost.BalanceMinor);
        Assert.Equal(7500, afterSecondPost.BalanceMinor);
    }

    [Fact]
    public void SnapshotPlusTail_EqualsFullReplay()
    {
        var cashId = Guid.NewGuid();
        var revenueId = Guid.NewGuid();
        var history = CashHistory(cashId, revenueId);
        var atVersion2 = AccountProjector.ReplayToVersion(history, 2);
        var snapshot = AccountSnapshot.FromState(atVersion2, T0.AddHours(2));

        var fromSnapshot = AccountProjector.Replay(history, snapshot);
        var full = AccountProjector.Replay(history);

        Assert.Equal(full.BalanceMinor, fromSnapshot.BalanceMinor);
        Assert.Equal(full.DebitTotalMinor, fromSnapshot.DebitTotalMinor);
        Assert.Equal(full.CreditTotalMinor, fromSnapshot.CreditTotalMinor);
        Assert.Equal(full.Version, fromSnapshot.Version);
        Assert.Equal(full.Status, fromSnapshot.Status);
    }

    [Fact]
    public void FreezeAndUnfreeze_AreReflectedInReplay()
    {
        var accountId = Guid.NewGuid();
        var opened = new AccountOpened(Guid.NewGuid(), T0, accountId, "Cash", "USD", AccountType.Asset, false);
        var frozen = new AccountFrozen(Guid.NewGuid(), T0.AddMinutes(1), accountId, "review");
        var unfrozen = new AccountUnfrozen(Guid.NewGuid(), T0.AddMinutes(2), accountId);
        var history = new[]
        {
            new VersionedEvent(1, opened),
            new VersionedEvent(2, frozen),
            new VersionedEvent(3, unfrozen)
        };

        Assert.Equal(AccountStatus.Frozen, AccountProjector.ReplayToVersion(history, 2).Status);
        Assert.Equal(AccountStatus.Open, AccountProjector.ReplayToVersion(history, 3).Status);
    }

    [Fact]
    public void Reversal_RestoresPriorBalance()
    {
        var cash = Account.Open(Guid.NewGuid(), "Cash", "USD", AccountType.Asset, true, T0);
        var revenue = Account.Open(Guid.NewGuid(), "Revenue", "USD", AccountType.Revenue, true, T0);
        var legs = new[]
        {
            JournalLeg.Debit(cash.Id, 2000, "USD"),
            JournalLeg.Credit(revenue.Id, 2000, "USD")
        };
        var entry = JournalEntry.Post(Guid.NewGuid(), "Sale", legs, T0.AddMinutes(1));
        cash.ApplyPostedEntry((JournalEntryPosted)entry.UncommittedEvents[0]);
        Assert.Equal(2000, cash.BalanceMinor);

        var reversal = entry.CreateReversal(Guid.NewGuid(), "chargeback", T0.AddMinutes(2));
        cash.ApplyPostedEntry((JournalEntryPosted)reversal.UncommittedEvents[0]);

        Assert.Equal(0, cash.BalanceMinor);
        Assert.Equal(2000, cash.DebitTotalMinor);
        Assert.Equal(2000, cash.CreditTotalMinor);
        Assert.True(reversal.IsReversal);
    }

    [Fact]
    public void CannotReverseTwice_OrReverseAReversal()
    {
        var cash = Guid.NewGuid();
        var revenue = Guid.NewGuid();
        var entry = JournalEntry.Post(
            Guid.NewGuid(),
            "Sale",
            [JournalLeg.Debit(cash, 100, "USD"), JournalLeg.Credit(revenue, 100, "USD")],
            T0);
        var reversal = entry.CreateReversal(Guid.NewGuid(), "fix", T0.AddMinutes(1));
        entry.MarkReversed(reversal.Id, "fix", T0.AddMinutes(1));

        var twice = Assert.Throws<LedgerConflictException>(() =>
            entry.CreateReversal(Guid.NewGuid(), "again", T0.AddMinutes(2)));
        Assert.Equal(LedgerErrorCodes.EntryAlreadyReversed, twice.Code);

        var ofReversal = Assert.Throws<LedgerConflictException>(() =>
            reversal.CreateReversal(Guid.NewGuid(), "nope", T0.AddMinutes(3)));
        Assert.Equal(LedgerErrorCodes.CannotReverseReversal, ofReversal.Code);
    }

    [Fact]
    public void EventSerializer_RoundTripsPostedEntry()
    {
        var posted = new JournalEntryPosted(
            Guid.NewGuid(),
            T0,
            Guid.NewGuid(),
            "Sale",
            [JournalLeg.Debit(Guid.NewGuid(), 150, "USD"), JournalLeg.Credit(Guid.NewGuid(), 150, "USD")],
            null);

        var json = EventSerializer.Serialize(posted);
        var restored = Assert.IsType<JournalEntryPosted>(EventSerializer.Deserialize(posted.EventType, json));

        Assert.Equal(posted.JournalEntryId, restored.JournalEntryId);
        Assert.Equal(150, restored.Legs[0].Amount.AmountMinor);
        Assert.Equal("USD", restored.Legs[0].Amount.Currency);
    }

    [Fact]
    public void TrialBalance_DebitsEqualCredits_AfterBalancedPosting()
    {
        var cash = Account.Open(Guid.NewGuid(), "Cash", "USD", AccountType.Asset, true, T0);
        var revenue = Account.Open(Guid.NewGuid(), "Revenue", "USD", AccountType.Revenue, true, T0);
        var posted = new JournalEntryPosted(
            Guid.NewGuid(),
            T0.AddMinutes(1),
            Guid.NewGuid(),
            "Sale",
            [JournalLeg.Debit(cash.Id, 4200, "USD"), JournalLeg.Credit(revenue.Id, 4200, "USD")],
            null);
        cash.ApplyPostedEntry(posted);
        revenue.ApplyPostedEntry(posted);

        var report = LedgerFlow.Core.Accounting.TrialBalance.Compute([cash.ToState(), revenue.ToState()], T0.AddHours(1));

        Assert.True(report.Balanced);
        var usd = Assert.Single(report.Currencies);
        Assert.Equal(4200, usd.TotalDebitsMinor);
        Assert.Equal(4200, usd.TotalCreditsMinor);
    }

    [Fact]
    public void Freeze_WhenAlreadyFrozen_Conflicts()
    {
        var account = Account.Open(Guid.NewGuid(), "Cash", "USD", AccountType.Asset, false, T0);
        account.Freeze("first", T0.AddMinutes(1));
        var ex = Assert.Throws<LedgerConflictException>(() => account.Freeze("second", T0.AddMinutes(2)));
        Assert.Equal(LedgerErrorCodes.AccountAlreadyFrozen, ex.Code);
    }

    [Fact]
    public void Unfreeze_WhenOpen_Conflicts()
    {
        var account = Account.Open(Guid.NewGuid(), "Cash", "USD", AccountType.Asset, false, T0);
        var ex = Assert.Throws<LedgerConflictException>(() => account.Unfreeze(T0.AddMinutes(1)));
        Assert.Equal(LedgerErrorCodes.AccountNotFrozen, ex.Code);
    }

    private static VersionedEvent[] CashHistory(Guid cashId, Guid revenueId)
    {
        var opened = new AccountOpened(Guid.NewGuid(), T0, cashId, "Cash", "USD", AccountType.Asset, true);
        var first = new JournalEntryPosted(
            Guid.NewGuid(),
            T0.AddHours(1),
            Guid.NewGuid(),
            "Invoice 1",
            [JournalLeg.Debit(cashId, 5000, "USD"), JournalLeg.Credit(revenueId, 5000, "USD")],
            null);
        var second = new JournalEntryPosted(
            Guid.NewGuid(),
            T0.AddHours(2),
            Guid.NewGuid(),
            "Invoice 2",
            [JournalLeg.Debit(cashId, 2500, "USD"), JournalLeg.Credit(revenueId, 2500, "USD")],
            null);
        return
        [
            new VersionedEvent(1, opened),
            new VersionedEvent(2, first),
            new VersionedEvent(3, second)
        ];
    }
}
