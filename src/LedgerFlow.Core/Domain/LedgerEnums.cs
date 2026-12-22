namespace LedgerFlow.Core.Domain;

public enum AccountType
{
    Asset = 1,
    Liability = 2,
    Equity = 3,
    Revenue = 4,
    Expense = 5
}

public enum AccountStatus
{
    Open = 1,
    Frozen = 2
}

public enum EntrySide
{
    Debit = 1,
    Credit = 2
}

public static class AccountTypeExtensions
{
    public static bool IsDebitNormal(this AccountType type) =>
        type is AccountType.Asset or AccountType.Expense;

    public static bool IsCreditNormal(this AccountType type) => !type.IsDebitNormal();
}
