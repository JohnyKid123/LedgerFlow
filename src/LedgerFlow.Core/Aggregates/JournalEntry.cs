using LedgerFlow.Core.Domain;
using LedgerFlow.Core.Events;

namespace LedgerFlow.Core.Aggregates;

public sealed class JournalEntry
{
    private readonly List<DomainEvent> _uncommitted = [];
    private readonly List<JournalLeg> _legs = [];

    private JournalEntry()
    {
        Description = string.Empty;
        Currency = string.Empty;
    }

    public Guid Id { get; private set; }

    public string Description { get; private set; }

    public string Currency { get; private set; }

    public IReadOnlyList<JournalLeg> Legs => _legs;

    public DateTimeOffset PostedAt { get; private set; }

    public Guid? ReversalOf { get; private set; }

    public Guid? ReversedBy { get; private set; }

    public int Version { get; private set; }

    public bool IsReversal => ReversalOf is not null;

    public bool IsReversed => ReversedBy is not null;

    public IReadOnlyList<DomainEvent> UncommittedEvents => _uncommitted;

    public static JournalEntry Post(
        Guid journalEntryId,
        string description,
        IReadOnlyList<JournalLeg> legs,
        DateTimeOffset occurredAt,
        Guid? reversalOf = null)
    {
        if (journalEntryId == Guid.Empty)
        {
            throw new LedgerBadRequestException(LedgerErrorCodes.InvalidLegs, "Journal entry id is required.");
        }

        var trimmed = description?.Trim() ?? string.Empty;
        if (trimmed.Length is < 1 or > 256)
        {
            throw new LedgerValidationException(
                LedgerErrorCodes.InvalidLegs,
                "Journal description must be between 1 and 256 characters.");
        }

        DoubleEntryGuard.EnsureStructurallyValid(legs);

        var entry = new JournalEntry();
        entry.Raise(new JournalEntryPosted(
            Guid.NewGuid(),
            occurredAt,
            journalEntryId,
            trimmed,
            legs.ToArray(),
            reversalOf));
        return entry;
    }

    public static JournalEntry Rehydrate(IEnumerable<DomainEvent> history)
    {
        var entry = new JournalEntry();
        foreach (var domainEvent in history)
        {
            entry.Apply(domainEvent);
            entry.Version++;
        }

        return entry;
    }

    public JournalEntry CreateReversal(Guid reversalEntryId, string? reason, DateTimeOffset occurredAt)
    {
        EnsurePosted();
        if (IsReversed)
        {
            throw new LedgerConflictException(
                LedgerErrorCodes.EntryAlreadyReversed,
                $"Journal entry {Id} has already been reversed by {ReversedBy}.");
        }

        if (IsReversal)
        {
            throw new LedgerConflictException(
                LedgerErrorCodes.CannotReverseReversal,
                $"Journal entry {Id} is itself a reversal and cannot be reversed.");
        }

        var compensating = _legs
            .Select(leg => new JournalLeg(
                leg.AccountId,
                leg.Side == EntrySide.Debit ? EntrySide.Credit : EntrySide.Debit,
                leg.Amount))
            .ToArray();

        var description = string.IsNullOrWhiteSpace(reason)
            ? $"Reversal of {Id:D}"
            : reason.Trim();

        return Post(reversalEntryId, description, compensating, occurredAt, Id);
    }

    public void MarkReversed(Guid reversalEntryId, string reason, DateTimeOffset occurredAt)
    {
        EnsurePosted();
        if (IsReversed)
        {
            throw new LedgerConflictException(
                LedgerErrorCodes.EntryAlreadyReversed,
                $"Journal entry {Id} has already been reversed by {ReversedBy}.");
        }

        Raise(new JournalEntryReversed(Guid.NewGuid(), occurredAt, Id, reversalEntryId, reason));
    }

    public void ClearUncommitted() => _uncommitted.Clear();

    private void Raise(DomainEvent domainEvent)
    {
        Apply(domainEvent);
        Version++;
        _uncommitted.Add(domainEvent);
    }

    private void Apply(DomainEvent domainEvent)
    {
        switch (domainEvent)
        {
            case JournalEntryPosted posted:
                Id = posted.JournalEntryId;
                Description = posted.Description;
                PostedAt = posted.OccurredAt;
                ReversalOf = posted.ReversalOf;
                _legs.Clear();
                _legs.AddRange(posted.Legs);
                Currency = posted.Legs[0].Amount.Currency;
                break;
            case JournalEntryReversed reversed:
                ReversedBy = reversed.ReversalEntryId;
                break;
            default:
                throw new InvalidOperationException($"Unknown journal event {domainEvent.GetType().Name}.");
        }
    }

    private void EnsurePosted()
    {
        if (Id == Guid.Empty)
        {
            throw new InvalidOperationException("Journal entry has not been posted.");
        }
    }
}

internal static class DoubleEntryGuard
{
    public static void EnsureStructurallyValid(IReadOnlyList<JournalLeg> legs)
    {
        if (legs is null || legs.Count < 2)
        {
            throw new LedgerValidationException(
                LedgerErrorCodes.InvalidLegs,
                "A journal entry must contain at least two legs.");
        }

        foreach (var leg in legs)
        {
            if (leg.AccountId == Guid.Empty)
            {
                throw new LedgerValidationException(LedgerErrorCodes.InvalidLegs, "Each leg must reference an account.");
            }

            if (leg.Amount.AmountMinor <= 0)
            {
                throw new LedgerValidationException(
                    LedgerErrorCodes.InvalidAmount,
                    "Each leg amount must be a positive integer in minor units.");
            }

            if (!Enum.IsDefined(leg.Side))
            {
                throw new LedgerValidationException(LedgerErrorCodes.InvalidLegs, "Each leg must be Debit or Credit.");
            }
        }

        var currencies = legs.Select(l => l.Amount.Currency).Distinct(StringComparer.Ordinal).ToArray();
        if (currencies.Length != 1)
        {
            throw new LedgerValidationException(
                LedgerErrorCodes.CrossCurrencyEntry,
                "A journal entry must be denominated in a single currency. Cross-currency postings are rejected.");
        }

        var debits = legs.Where(l => l.Side == EntrySide.Debit).Sum(l => l.Amount.AmountMinor);
        var credits = legs.Where(l => l.Side == EntrySide.Credit).Sum(l => l.Amount.AmountMinor);
        if (debits != credits)
        {
            throw new LedgerValidationException(
                LedgerErrorCodes.UnbalancedEntry,
                $"Double-entry invariant violated: debits {debits} != credits {credits}.");
        }

        if (debits == 0)
        {
            throw new LedgerValidationException(
                LedgerErrorCodes.UnbalancedEntry,
                "A journal entry must move a non-zero amount.");
        }
    }
}
