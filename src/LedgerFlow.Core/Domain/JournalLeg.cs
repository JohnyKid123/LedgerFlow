namespace LedgerFlow.Core.Domain;

public sealed record JournalLeg(Guid AccountId, EntrySide Side, Money Amount)
{
    public static JournalLeg Debit(Guid accountId, long amountMinor, string currency) =>
        new(accountId, EntrySide.Debit, new Money(amountMinor, currency));

    public static JournalLeg Credit(Guid accountId, long amountMinor, string currency) =>
        new(accountId, EntrySide.Credit, new Money(amountMinor, currency));
}
