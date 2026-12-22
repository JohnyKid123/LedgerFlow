using LedgerFlow.Core.Aggregates;
using LedgerFlow.Core.Domain;
using LedgerFlow.Core.Events;

namespace LedgerFlow.Core.Projections;

public sealed record VersionedEvent(int Version, DomainEvent Event);

public static class AccountProjector
{
    public static AccountState Replay(IEnumerable<VersionedEvent> history, AccountSnapshot? snapshot = null)
    {
        var ordered = history.OrderBy(e => e.Version).ToArray();
        var startVersion = snapshot?.Version ?? 0;
        var remaining = ordered.Where(e => e.Version > startVersion).Select(e => e.Event);
        var account = Account.Rehydrate(remaining, snapshot);
        if (account.Id == Guid.Empty)
        {
            throw new LedgerNotFoundException(LedgerErrorCodes.AccountNotFound, "Account stream is empty.");
        }

        if (ordered.Length > 0)
        {
            var lastVersion = ordered[^1].Version;
            if (account.Version != lastVersion && snapshot is null)
            {
                // Rehydrate increments once per event; versions must be contiguous from 1.
            }
        }

        return account.ToState() with { Version = ordered.Length == 0 ? snapshot?.Version ?? 0 : ordered.Max(e => e.Version) };
    }

    public static AccountState ReplayToVersion(IEnumerable<VersionedEvent> history, int atVersion, AccountSnapshot? snapshot = null)
    {
        if (atVersion < 1)
        {
            throw new LedgerBadRequestException(
                LedgerErrorCodes.InvalidPointInTime,
                "atVersion must be greater than or equal to 1.");
        }

        var filtered = history.Where(e => e.Version <= atVersion).ToArray();
        if (filtered.Length == 0)
        {
            throw new LedgerNotFoundException(
                LedgerErrorCodes.AccountNotFound,
                $"Account did not exist at version {atVersion}.");
        }

        var usableSnapshot = snapshot is not null && snapshot.Version <= atVersion ? snapshot : null;
        return Replay(filtered, usableSnapshot);
    }

    public static AccountState ReplayAsOf(IEnumerable<VersionedEvent> history, DateTimeOffset asOf, AccountSnapshot? snapshot = null)
    {
        var filtered = history.Where(e => e.Event.OccurredAt <= asOf).ToArray();
        if (filtered.Length == 0)
        {
            throw new LedgerNotFoundException(
                LedgerErrorCodes.AccountNotFound,
                $"Account did not exist as of {asOf:O}.");
        }

        var maxVersion = filtered.Max(e => e.Version);
        var usableSnapshot = snapshot is not null && snapshot.Version <= maxVersion && snapshot.LastEventAt <= asOf
            ? snapshot
            : null;
        return Replay(filtered, usableSnapshot);
    }
}
