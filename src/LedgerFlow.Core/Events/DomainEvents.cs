using LedgerFlow.Core.Domain;

namespace LedgerFlow.Core.Events;

public abstract record DomainEvent(Guid EventId, DateTimeOffset OccurredAt)
{
    public abstract string EventType { get; }
}

public sealed record AccountOpened(
    Guid EventId,
    DateTimeOffset OccurredAt,
    Guid AccountId,
    string Name,
    string Currency,
    AccountType Type,
    bool AllowOverdraft) : DomainEvent(EventId, OccurredAt)
{
    public override string EventType => nameof(AccountOpened);
}

public sealed record AccountFrozen(
    Guid EventId,
    DateTimeOffset OccurredAt,
    Guid AccountId,
    string Reason) : DomainEvent(EventId, OccurredAt)
{
    public override string EventType => nameof(AccountFrozen);
}

public sealed record AccountUnfrozen(
    Guid EventId,
    DateTimeOffset OccurredAt,
    Guid AccountId) : DomainEvent(EventId, OccurredAt)
{
    public override string EventType => nameof(AccountUnfrozen);
}

public sealed record JournalEntryPosted(
    Guid EventId,
    DateTimeOffset OccurredAt,
    Guid JournalEntryId,
    string Description,
    IReadOnlyList<JournalLeg> Legs,
    Guid? ReversalOf) : DomainEvent(EventId, OccurredAt)
{
    public override string EventType => nameof(JournalEntryPosted);
}

public sealed record JournalEntryReversed(
    Guid EventId,
    DateTimeOffset OccurredAt,
    Guid JournalEntryId,
    Guid ReversalEntryId,
    string Reason) : DomainEvent(EventId, OccurredAt)
{
    public override string EventType => nameof(JournalEntryReversed);
}

public static class StreamIds
{
    public static string ForAccount(Guid accountId) => $"account:{accountId:D}";

    public static string ForJournal(Guid journalEntryId) => $"journal:{journalEntryId:D}";
}
