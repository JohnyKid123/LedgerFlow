using LedgerFlow.Core.Accounting;
using LedgerFlow.Core.Domain;
using LedgerFlow.Core.Projections;

namespace LedgerFlow.Infrastructure.Services;

public sealed record OpenAccountCommand(
    string Name,
    string Currency,
    AccountType Type,
    bool AllowOverdraft);

public sealed record FreezeAccountCommand(string? Reason);

public sealed record PostJournalCommand(
    string Description,
    IReadOnlyList<JournalLeg> Legs,
    IReadOnlyDictionary<Guid, int>? ExpectedVersions);

public sealed record ReverseJournalCommand(string? Reason);

public sealed record AccountDto(
    Guid Id,
    string Name,
    string Currency,
    AccountType Type,
    AccountStatus Status,
    bool AllowOverdraft,
    long BalanceMinor,
    long DebitTotalMinor,
    long CreditTotalMinor,
    int Version,
    DateTimeOffset OpenedAt,
    DateTimeOffset LastEventAt,
    int? AsOfVersion,
    DateTimeOffset? AsOf)
{
    public static AccountDto FromState(AccountState state, int? asOfVersion = null, DateTimeOffset? asOf = null) =>
        new(
            state.Id,
            state.Name,
            state.Currency,
            state.Type,
            state.Status,
            state.AllowOverdraft,
            state.BalanceMinor,
            state.DebitTotalMinor,
            state.CreditTotalMinor,
            state.Version,
            state.OpenedAt,
            state.LastEventAt,
            asOfVersion,
            asOf);
}

public sealed record JournalLegDto(
    Guid AccountId,
    EntrySide Side,
    long AmountMinor,
    string Currency);

public sealed record JournalEntryDto(
    Guid Id,
    string Description,
    string Currency,
    DateTimeOffset PostedAt,
    Guid? ReversalOf,
    Guid? ReversedBy,
    int Version,
    IReadOnlyList<JournalLegDto> Legs);

public sealed record AccountEventDto(
    int Version,
    string EventType,
    DateTimeOffset OccurredAt,
    object Payload);

public sealed record IdempotentResult<T>(T Value, int StatusCode, bool Replayed);

public interface ILedgerMetrics
{
    void AccountOpened();
    void AccountFrozen();
    void AccountUnfrozen();
    void JournalPosted();
    void JournalReversed();
    void ConcurrencyConflict();
    void IdempotentReplay();
    void ValidationRejected();
}

public sealed class NullLedgerMetrics : ILedgerMetrics
{
    public void AccountOpened() { }
    public void AccountFrozen() { }
    public void AccountUnfrozen() { }
    public void JournalPosted() { }
    public void JournalReversed() { }
    public void ConcurrencyConflict() { }
    public void IdempotentReplay() { }
    public void ValidationRejected() { }
}
