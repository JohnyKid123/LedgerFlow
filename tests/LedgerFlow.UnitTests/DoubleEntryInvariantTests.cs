using LedgerFlow.Core.Accounting;
using LedgerFlow.Core.Aggregates;
using LedgerFlow.Core.Domain;

namespace LedgerFlow.UnitTests;

public sealed class DoubleEntryInvariantTests
{
    private static readonly DateTimeOffset T0 = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

    [Fact]
    public void BalancedTwoLegEntry_IsAccepted()
    {
        var cash = Open("Cash", AccountType.Asset, allowOverdraft: true);
        var revenue = Open("Revenue", AccountType.Revenue, allowOverdraft: true);
        var legs = new[]
        {
            JournalLeg.Debit(cash.Id, 5000, "USD"),
            JournalLeg.Credit(revenue.Id, 5000, "USD")
        };

        DoubleEntryValidator.ValidatePosting(legs, Dict(cash, revenue), T0);
        var entry = JournalEntry.Post(Guid.NewGuid(), "Sale", legs, T0);

        Assert.Equal(2, entry.Legs.Count);
        Assert.Equal("USD", entry.Currency);
    }

    [Fact]
    public void UnbalancedEntry_IsRejected()
    {
        var cash = Open("Cash", AccountType.Asset, true);
        var revenue = Open("Revenue", AccountType.Revenue, true);
        var legs = new[]
        {
            JournalLeg.Debit(cash.Id, 5000, "USD"),
            JournalLeg.Credit(revenue.Id, 4000, "USD")
        };

        var ex = Assert.Throws<LedgerValidationException>(() =>
            DoubleEntryValidator.ValidatePosting(legs, Dict(cash, revenue), T0));
        Assert.Equal(LedgerErrorCodes.UnbalancedEntry, ex.Code);
    }

    [Fact]
    public void SingleLegEntry_IsRejected()
    {
        var cash = Open("Cash", AccountType.Asset, true);
        var legs = new[] { JournalLeg.Debit(cash.Id, 100, "USD") };

        var ex = Assert.Throws<LedgerValidationException>(() =>
            JournalEntry.Post(Guid.NewGuid(), "Bad", legs, T0));
        Assert.Equal(LedgerErrorCodes.InvalidLegs, ex.Code);
    }

    [Fact]
    public void CrossCurrencyEntry_IsRejected()
    {
        var usd = Open("USD Cash", AccountType.Asset, true, "USD");
        var eur = Open("EUR Cash", AccountType.Asset, true, "EUR");
        var legs = new[]
        {
            JournalLeg.Debit(usd.Id, 100, "USD"),
            JournalLeg.Credit(eur.Id, 100, "EUR")
        };

        var ex = Assert.Throws<LedgerValidationException>(() =>
            DoubleEntryValidator.ValidatePosting(legs, Dict(usd, eur), T0));
        Assert.Equal(LedgerErrorCodes.CrossCurrencyEntry, ex.Code);
    }

    [Fact]
    public void AccountCurrencyMismatch_IsRejected()
    {
        var usdCash = Open("USD Cash", AccountType.Asset, true, "USD");
        var usdRevenue = Open("USD Revenue", AccountType.Revenue, true, "USD");
        var legs = new[]
        {
            JournalLeg.Debit(usdCash.Id, 100, "EUR"),
            JournalLeg.Credit(usdRevenue.Id, 100, "EUR")
        };

        var ex = Assert.Throws<LedgerValidationException>(() =>
            DoubleEntryValidator.ValidatePosting(legs, Dict(usdCash, usdRevenue), T0));
        Assert.Equal(LedgerErrorCodes.CurrencyMismatch, ex.Code);
    }

    [Fact]
    public void FrozenAccount_CannotReceivePosting()
    {
        var cash = Open("Cash", AccountType.Asset, true);
        var revenue = Open("Revenue", AccountType.Revenue, true);
        cash.Freeze("compliance", T0.AddMinutes(1));
        var legs = new[]
        {
            JournalLeg.Debit(cash.Id, 100, "USD"),
            JournalLeg.Credit(revenue.Id, 100, "USD")
        };

        var ex = Assert.Throws<LedgerConflictException>(() =>
            DoubleEntryValidator.ValidatePosting(legs, Dict(cash, revenue), T0.AddMinutes(2)));
        Assert.Equal(LedgerErrorCodes.AccountFrozen, ex.Code);
    }

    [Fact]
    public void OverdraftPolicy_BlocksNegativeAssetBalance()
    {
        var cash = Open("Cash", AccountType.Asset, allowOverdraft: false);
        var expense = Open("Expense", AccountType.Expense, allowOverdraft: true);
        var legs = new[]
        {
            JournalLeg.Debit(expense.Id, 250, "USD"),
            JournalLeg.Credit(cash.Id, 250, "USD")
        };

        var ex = Assert.Throws<LedgerValidationException>(() =>
            DoubleEntryValidator.ValidatePosting(legs, Dict(cash, expense), T0));
        Assert.Equal(LedgerErrorCodes.InsufficientFunds, ex.Code);
    }

    [Fact]
    public void OverdraftPolicy_AllowsNegativeBalanceWhenEnabled()
    {
        var cash = Open("Cash", AccountType.Asset, allowOverdraft: true);
        var expense = Open("Expense", AccountType.Expense, allowOverdraft: true);
        var legs = new[]
        {
            JournalLeg.Debit(expense.Id, 250, "USD"),
            JournalLeg.Credit(cash.Id, 250, "USD")
        };

        DoubleEntryValidator.ValidatePosting(legs, Dict(cash, expense), T0);
    }

    [Fact]
    public void ZeroOrNegativeLegAmount_IsRejected()
    {
        var cash = Open("Cash", AccountType.Asset, true);
        var revenue = Open("Revenue", AccountType.Revenue, true);
        var legs = new[]
        {
            new JournalLeg(cash.Id, EntrySide.Debit, new Money(0, "USD")),
            JournalLeg.Credit(revenue.Id, 0, "USD")
        };

        var ex = Assert.Throws<LedgerValidationException>(() =>
            JournalEntry.Post(Guid.NewGuid(), "Zero", legs, T0));
        Assert.Equal(LedgerErrorCodes.InvalidAmount, ex.Code);
    }

    [Fact]
    public void MultiLegBalancedEntry_IsAccepted()
    {
        var cash = Open("Cash", AccountType.Asset, true);
        var fees = Open("Fees", AccountType.Expense, true);
        var revenue = Open("Revenue", AccountType.Revenue, true);
        var legs = new[]
        {
            JournalLeg.Debit(cash.Id, 9700, "USD"),
            JournalLeg.Debit(fees.Id, 300, "USD"),
            JournalLeg.Credit(revenue.Id, 10000, "USD")
        };

        DoubleEntryValidator.ValidatePosting(legs, Dict(cash, fees, revenue), T0);
    }

    private static Account Open(string name, AccountType type, bool allowOverdraft, string currency = "USD") =>
        Account.Open(Guid.NewGuid(), name, currency, type, allowOverdraft, T0);

    private static Dictionary<Guid, Account> Dict(params Account[] accounts) =>
        accounts.ToDictionary(a => a.Id);
}
