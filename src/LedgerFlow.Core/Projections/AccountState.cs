using LedgerFlow.Core.Domain;

namespace LedgerFlow.Core.Projections;

public sealed record AccountState(
    Guid Id,
    string Name,
    string Currency,
    AccountType Type,
    AccountStatus Status,
    bool AllowOverdraft,
    long DebitTotalMinor,
    long CreditTotalMinor,
    int Version,
    DateTimeOffset OpenedAt,
    DateTimeOffset LastEventAt)
{
    public long BalanceMinor => Type.IsDebitNormal()
        ? DebitTotalMinor - CreditTotalMinor
        : CreditTotalMinor - DebitTotalMinor;

    public Money Balance => new(BalanceMinor, Currency);

    public bool IsFrozen => Status == AccountStatus.Frozen;
}

public sealed record AccountSnapshot(
    Guid AccountId,
    int Version,
    string Name,
    string Currency,
    AccountType Type,
    AccountStatus Status,
    bool AllowOverdraft,
    long DebitTotalMinor,
    long CreditTotalMinor,
    DateTimeOffset OpenedAt,
    DateTimeOffset LastEventAt,
    DateTimeOffset TakenAt)
{
    public static AccountSnapshot FromState(AccountState state, DateTimeOffset takenAt) =>
        new(
            state.Id,
            state.Version,
            state.Name,
            state.Currency,
            state.Type,
            state.Status,
            state.AllowOverdraft,
            state.DebitTotalMinor,
            state.CreditTotalMinor,
            state.OpenedAt,
            state.LastEventAt,
            takenAt);

    public AccountState ToState() =>
        new(
            AccountId,
            Name,
            Currency,
            Type,
            Status,
            AllowOverdraft,
            DebitTotalMinor,
            CreditTotalMinor,
            Version,
            OpenedAt,
            LastEventAt);
}
