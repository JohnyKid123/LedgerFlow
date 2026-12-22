namespace LedgerFlow.Infrastructure.Persistence;

public sealed class StoredEvent
{
    public long Id { get; set; }

    public string StreamId { get; set; } = string.Empty;

    public int Version { get; set; }

    public string EventType { get; set; } = string.Empty;

    public string Payload { get; set; } = string.Empty;

    public DateTimeOffset OccurredAt { get; set; }
}

public sealed class StoredSnapshot
{
    public string StreamId { get; set; } = string.Empty;

    public int Version { get; set; }

    public string Payload { get; set; } = string.Empty;

    public DateTimeOffset TakenAt { get; set; }
}

public sealed class IdempotencyRecord
{
    public string Key { get; set; } = string.Empty;

    public string RequestHash { get; set; } = string.Empty;

    public int StatusCode { get; set; }

    public string ResponseBody { get; set; } = string.Empty;

    public DateTimeOffset CreatedAt { get; set; }
}

public sealed class AccountProjection
{
    public Guid Id { get; set; }

    public string Name { get; set; } = string.Empty;

    public string Currency { get; set; } = string.Empty;

    public string Type { get; set; } = string.Empty;

    public string Status { get; set; } = string.Empty;

    public bool AllowOverdraft { get; set; }

    public long DebitTotalMinor { get; set; }

    public long CreditTotalMinor { get; set; }

    public long BalanceMinor { get; set; }

    public int Version { get; set; }

    public DateTimeOffset OpenedAt { get; set; }

    public DateTimeOffset LastEventAt { get; set; }
}

public sealed class JournalEntryProjection
{
    public Guid Id { get; set; }

    public string Description { get; set; } = string.Empty;

    public string Currency { get; set; } = string.Empty;

    public DateTimeOffset PostedAt { get; set; }

    public Guid? ReversalOf { get; set; }

    public Guid? ReversedBy { get; set; }

    public int Version { get; set; }

    public List<JournalLegProjection> Legs { get; set; } = [];
}

public sealed class JournalLegProjection
{
    public long Id { get; set; }

    public Guid JournalEntryId { get; set; }

    public int Sequence { get; set; }

    public Guid AccountId { get; set; }

    public string Side { get; set; } = string.Empty;

    public long AmountMinor { get; set; }

    public string Currency { get; set; } = string.Empty;
}
