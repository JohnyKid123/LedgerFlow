using LedgerFlow.Core.Domain;
using LedgerFlow.Core.Events;
using LedgerFlow.Core.Projections;
using LedgerFlow.Core.Serialization;
using LedgerFlow.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace LedgerFlow.Infrastructure.EventStore;

public sealed record AppendOnlyEvent(int Version, DomainEvent Event);

public interface IEventStore
{
    Task<int> GetVersionAsync(string streamId, CancellationToken cancellationToken);

    Task<IReadOnlyList<AppendOnlyEvent>> ReadStreamAsync(
        string streamId,
        CancellationToken cancellationToken,
        int? toVersion = null,
        DateTimeOffset? asOf = null);

    Task AppendAsync(
        string streamId,
        int expectedVersion,
        IReadOnlyList<DomainEvent> events,
        CancellationToken cancellationToken);
}

public sealed class EventStore : IEventStore
{
    private readonly LedgerDbContext _db;

    public EventStore(LedgerDbContext db)
    {
        _db = db;
    }

    public async Task<int> GetVersionAsync(string streamId, CancellationToken cancellationToken)
    {
        var version = await _db.Events
            .Where(e => e.StreamId == streamId)
            .Select(e => (int?)e.Version)
            .MaxAsync(cancellationToken);
        return version ?? 0;
    }

    public async Task<IReadOnlyList<AppendOnlyEvent>> ReadStreamAsync(
        string streamId,
        CancellationToken cancellationToken,
        int? toVersion = null,
        DateTimeOffset? asOf = null)
    {
        var query = _db.Events.AsNoTracking().Where(e => e.StreamId == streamId);
        if (toVersion is not null)
        {
            query = query.Where(e => e.Version <= toVersion.Value);
        }

        var rows = await query.OrderBy(e => e.Version).ToListAsync(cancellationToken);
        if (asOf is not null)
        {
            rows = rows.Where(e => e.OccurredAt <= asOf.Value).ToList();
        }

        return rows
            .Select(row => new AppendOnlyEvent(row.Version, EventSerializer.Deserialize(row.EventType, row.Payload)))
            .ToArray();
    }

    public async Task AppendAsync(
        string streamId,
        int expectedVersion,
        IReadOnlyList<DomainEvent> events,
        CancellationToken cancellationToken)
    {
        if (events.Count == 0)
        {
            return;
        }

        var current = await GetVersionAsync(streamId, cancellationToken);
        if (current != expectedVersion)
        {
            throw new LedgerConflictException(
                LedgerErrorCodes.ConcurrencyConflict,
                $"Stream {streamId} is at version {current}; expected {expectedVersion}.");
        }

        var next = expectedVersion;
        foreach (var domainEvent in events)
        {
            next++;
            _db.Events.Add(new StoredEvent
            {
                StreamId = streamId,
                Version = next,
                EventType = domainEvent.EventType,
                Payload = EventSerializer.Serialize(domainEvent),
                OccurredAt = domainEvent.OccurredAt
            });
        }

        try
        {
            await _db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException ex) when (IsUniqueConstraintViolation(ex))
        {
            throw new LedgerConflictException(
                LedgerErrorCodes.ConcurrencyConflict,
                $"Concurrent write detected on stream {streamId} at expected version {expectedVersion}.");
        }
    }

    public static bool IsUniqueConstraintViolation(DbUpdateException exception)
    {
        var message = exception.InnerException?.Message ?? exception.Message;
        return message.Contains("UNIQUE", StringComparison.OrdinalIgnoreCase)
            || message.Contains("unique constraint", StringComparison.OrdinalIgnoreCase)
            || message.Contains("23505", StringComparison.OrdinalIgnoreCase)
            || message.Contains("duplicate key", StringComparison.OrdinalIgnoreCase);
    }
}

public interface ISnapshotStore
{
    Task<AccountSnapshot?> GetAsync(Guid accountId, CancellationToken cancellationToken);

    Task SaveAsync(AccountSnapshot snapshot, CancellationToken cancellationToken);
}

public sealed class SnapshotStore : ISnapshotStore
{
    public const int SnapshotInterval = 5;

    private readonly LedgerDbContext _db;

    public SnapshotStore(LedgerDbContext db)
    {
        _db = db;
    }

    public async Task<AccountSnapshot?> GetAsync(Guid accountId, CancellationToken cancellationToken)
    {
        var streamId = StreamIds.ForAccount(accountId);
        var row = await _db.Snapshots.AsNoTracking()
            .FirstOrDefaultAsync(s => s.StreamId == streamId, cancellationToken);
        if (row is null)
        {
            return null;
        }

        var dto = EventSerializer.DeserializeSnapshot(row.Payload);
        return new AccountSnapshot(
            dto.AccountId,
            dto.Version,
            dto.Name,
            dto.Currency,
            dto.Type,
            dto.Status,
            dto.AllowOverdraft,
            dto.DebitTotalMinor,
            dto.CreditTotalMinor,
            dto.OpenedAt,
            dto.LastEventAt,
            dto.TakenAt);
    }

    public async Task SaveAsync(AccountSnapshot snapshot, CancellationToken cancellationToken)
    {
        var streamId = StreamIds.ForAccount(snapshot.AccountId);
        var existing = await _db.Snapshots.FirstOrDefaultAsync(s => s.StreamId == streamId, cancellationToken);
        var payload = EventSerializer.SerializeSnapshot(new AccountSnapshotDto(
            snapshot.AccountId,
            snapshot.Version,
            snapshot.Name,
            snapshot.Currency,
            snapshot.Type,
            snapshot.Status,
            snapshot.AllowOverdraft,
            snapshot.DebitTotalMinor,
            snapshot.CreditTotalMinor,
            snapshot.OpenedAt,
            snapshot.LastEventAt,
            snapshot.TakenAt));

        if (existing is null)
        {
            _db.Snapshots.Add(new StoredSnapshot
            {
                StreamId = streamId,
                Version = snapshot.Version,
                Payload = payload,
                TakenAt = snapshot.TakenAt
            });
        }
        else if (snapshot.Version >= existing.Version)
        {
            existing.Version = snapshot.Version;
            existing.Payload = payload;
            existing.TakenAt = snapshot.TakenAt;
        }

        await _db.SaveChangesAsync(cancellationToken);
    }
}

public interface IIdempotencyStore
{
    Task<IdempotencyRecord?> GetAsync(string key, CancellationToken cancellationToken);

    Task SaveAsync(IdempotencyRecord record, CancellationToken cancellationToken);
}

public sealed class IdempotencyStore : IIdempotencyStore
{
    private readonly LedgerDbContext _db;

    public IdempotencyStore(LedgerDbContext db)
    {
        _db = db;
    }

    public Task<IdempotencyRecord?> GetAsync(string key, CancellationToken cancellationToken) =>
        _db.IdempotencyKeys.AsNoTracking().FirstOrDefaultAsync(r => r.Key == key, cancellationToken);

    public async Task SaveAsync(IdempotencyRecord record, CancellationToken cancellationToken)
    {
        _db.IdempotencyKeys.Add(record);
        try
        {
            await _db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException ex) when (EventStore.IsUniqueConstraintViolation(ex))
        {
            throw new LedgerConflictException(
                LedgerErrorCodes.IdempotencyConflict,
                $"Idempotency key '{record.Key}' is already in use.");
        }
    }
}
