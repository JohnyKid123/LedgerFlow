using LedgerFlow.Core.Aggregates;
using LedgerFlow.Core.Domain;
using LedgerFlow.Core.Events;

namespace LedgerFlow.Core.Accounting;

public static class DoubleEntryValidator
{
    public static void ValidatePosting(
        IReadOnlyList<JournalLeg> legs,
        IReadOnlyDictionary<Guid, Account> accounts,
        DateTimeOffset occurredAt)
    {
        DoubleEntryGuard.EnsureStructurallyValid(legs);

        var currency = legs[0].Amount.Currency;
        foreach (var accountId in legs.Select(l => l.AccountId).Distinct())
        {
            if (!accounts.TryGetValue(accountId, out var account))
            {
                throw new LedgerNotFoundException(
                    LedgerErrorCodes.AccountNotFound,
                    $"Account {accountId} was not found.");
            }

            account.EnsureCanPost();

            if (!string.Equals(account.Currency, currency, StringComparison.Ordinal))
            {
                throw new LedgerValidationException(
                    LedgerErrorCodes.CurrencyMismatch,
                    $"Account {accountId} is denominated in {account.Currency}; entry currency is {currency}.");
            }
        }

        var preview = new JournalEntryPosted(
            Guid.NewGuid(),
            occurredAt,
            Guid.NewGuid(),
            "preview",
            legs,
            null);

        foreach (var account in accounts.Values)
        {
            var clone = Account.FromState(account.ToState());
            clone.ApplyPostedEntry(preview);
        }
    }

    public static IReadOnlyList<JournalLeg> BuildCompensatingLegs(IReadOnlyList<JournalLeg> original) =>
        original
            .Select(leg => new JournalLeg(
                leg.AccountId,
                leg.Side == EntrySide.Debit ? EntrySide.Credit : EntrySide.Debit,
                leg.Amount))
            .ToArray();
}
