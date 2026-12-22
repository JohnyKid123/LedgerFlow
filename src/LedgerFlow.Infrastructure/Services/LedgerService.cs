using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using LedgerFlow.Core.Accounting;
using LedgerFlow.Core.Aggregates;
using LedgerFlow.Core.Domain;
using LedgerFlow.Core.Events;
using LedgerFlow.Core.Projections;
using LedgerFlow.Core.Serialization;
using LedgerFlow.Infrastructure.EventStore;
using LedgerFlow.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace LedgerFlow.Infrastructure.Services;

public interface ILedgerService
{
    Task<AccountDto> OpenAccountAsync(OpenAccountCommand command, CancellationToken cancellationToken);

    Task<IReadOnlyList<AccountDto>> ListAccountsAsync(CancellationToken cancellationToken);

    Task<AccountDto> GetAccountAsync(
        Guid accountId,
        int? atVersion,
        DateTimeOffset? asOf,
        CancellationToken cancellationToken);

    Task<AccountDto> FreezeAccountAsync(Guid accountId, FreezeAccountCommand command, CancellationToken cancellationToken);

    Task<AccountDto> UnfreezeAccountAsync(Guid accountId, CancellationToken cancellationToken);

    Task<IReadOnlyList<AccountEventDto>> GetAccountEventsAsync(Guid accountId, CancellationToken cancellationToken);

    Task<IdempotentResult<JournalEntryDto>> PostEntryAsync(
        PostJournalCommand command,
        string idempotencyKey,
        CancellationToken cancellationToken);

    Task<JournalEntryDto> GetEntryAsync(Guid entryId, CancellationToken cancellationToken);

    Task<IdempotentResult<JournalEntryDto>> ReverseEntryAsync(
        Guid entryId,
        ReverseJournalCommand command,
        string idempotencyKey,
        CancellationToken cancellationToken);

    Task<TrialBalanceReport> GetTrialBalanceAsync(CancellationToken cancellationToken);
}

public sealed class LedgerService : ILedgerService
{
    private readonly LedgerDbContext _db;
    private readonly IEventStore _eventStore;
    private readonly ISnapshotStore _snapshots;
    private readonly IIdempotencyStore _idempotency;
    private readonly ILedgerMetrics _metrics;
    private readonly TimeProvider _clock;

    public LedgerService(
        LedgerDbContext db,
        IEventStore eventStore,
        ISnapshotStore snapshots,
        IIdempotencyStore idempotency,
        ILedgerMetrics metrics,
        TimeProvider clock)
    {
        _db = db;
        _eventStore = eventStore;
        _snapshots = snapshots;
        _idempotency = idempotency;
        _metrics = metrics;
        _clock = clock;
    }

    public async Task<AccountDto> OpenAccountAsync(OpenAccountCommand command, CancellationToken cancellationToken)
    {
        var now = _clock.GetUtcNow();
        var account = Account.Open(
            Guid.NewGuid(),
            command.Name,
            command.Currency,
            command.Type,
            command.AllowOverdraft,
            now);

        await using var tx = await BeginTransactionAsync(cancellationToken);
        try
        {
            await _eventStore.AppendAsync(StreamIds.ForAccount(account.Id), 0, account.UncommittedEvents, cancellationToken);
            await UpsertAccountProjectionAsync(account.ToState(), cancellationToken);
            await MaybeSnapshotAsync(account, cancellationToken);
            await tx.CommitAsync(cancellationToken);
        }
        catch
        {
            await tx.RollbackAsync(cancellationToken);
            throw;
        }

        _metrics.AccountOpened();
        return AccountDto.FromState(account.ToState());
    }

    public async Task<IReadOnlyList<AccountDto>> ListAccountsAsync(CancellationToken cancellationToken)
    {
        var rows = await _db.Accounts.AsNoTracking()
            .OrderBy(a => a.Name)
            .ThenBy(a => a.Id)
            .ToListAsync(cancellationToken);
        return rows.Select(ToDto).ToArray();
    }

    public async Task<AccountDto> GetAccountAsync(
        Guid accountId,
        int? atVersion,
        DateTimeOffset? asOf,
        CancellationToken cancellationToken)
    {
        if (atVersion is not null && asOf is not null)
        {
            throw new LedgerBadRequestException(
                LedgerErrorCodes.InvalidPointInTime,
                "Specify either atVersion or asOf, not both.");
        }

        if (atVersion is null && asOf is null)
        {
            var current = await LoadAccountAsync(accountId, cancellationToken);
            return AccountDto.FromState(current.ToState());
        }

        var history = await ReadAccountHistoryAsync(accountId, cancellationToken);
        if (history.Count == 0)
        {
            throw new LedgerNotFoundException(LedgerErrorCodes.AccountNotFound, $"Account {accountId} was not found.");
        }

        var versioned = history.Select(e => new VersionedEvent(e.Version, e.Event)).ToArray();
        AccountState state;
        if (atVersion is not null)
        {
            state = AccountProjector.ReplayToVersion(versioned, atVersion.Value);
        }
        else
        {
            state = AccountProjector.ReplayAsOf(versioned, asOf!.Value);
        }

        return AccountDto.FromState(state, atVersion, asOf);
    }

    public async Task<AccountDto> FreezeAccountAsync(
        Guid accountId,
        FreezeAccountCommand command,
        CancellationToken cancellationToken)
    {
        await using var tx = await BeginTransactionAsync(cancellationToken);
        try
        {
            var account = await LoadAccountAsync(accountId, cancellationToken);
            var expected = account.Version;
            account.Freeze(command.Reason, _clock.GetUtcNow());
            await _eventStore.AppendAsync(
                StreamIds.ForAccount(accountId),
                expected,
                account.UncommittedEvents,
                cancellationToken);
            await UpsertAccountProjectionAsync(account.ToState(), cancellationToken);
            await MaybeSnapshotAsync(account, cancellationToken);
            await tx.CommitAsync(cancellationToken);
            _metrics.AccountFrozen();
            return AccountDto.FromState(account.ToState());
        }
        catch (LedgerConflictException ex) when (ex.Code == LedgerErrorCodes.ConcurrencyConflict)
        {
            await tx.RollbackAsync(cancellationToken);
            _metrics.ConcurrencyConflict();
            throw;
        }
        catch
        {
            await tx.RollbackAsync(cancellationToken);
            throw;
        }
    }

    public async Task<AccountDto> UnfreezeAccountAsync(Guid accountId, CancellationToken cancellationToken)
    {
        await using var tx = await BeginTransactionAsync(cancellationToken);
        try
        {
            var account = await LoadAccountAsync(accountId, cancellationToken);
            var expected = account.Version;
            account.Unfreeze(_clock.GetUtcNow());
            await _eventStore.AppendAsync(
                StreamIds.ForAccount(accountId),
                expected,
                account.UncommittedEvents,
                cancellationToken);
            await UpsertAccountProjectionAsync(account.ToState(), cancellationToken);
            await MaybeSnapshotAsync(account, cancellationToken);
            await tx.CommitAsync(cancellationToken);
            _metrics.AccountUnfrozen();
            return AccountDto.FromState(account.ToState());
        }
        catch (LedgerConflictException ex) when (ex.Code == LedgerErrorCodes.ConcurrencyConflict)
        {
            await tx.RollbackAsync(cancellationToken);
            _metrics.ConcurrencyConflict();
            throw;
        }
        catch
        {
            await tx.RollbackAsync(cancellationToken);
            throw;
        }
    }

    public async Task<IReadOnlyList<AccountEventDto>> GetAccountEventsAsync(
        Guid accountId,
        CancellationToken cancellationToken)
    {
        var history = await ReadAccountHistoryAsync(accountId, cancellationToken);
        if (history.Count == 0)
        {
            throw new LedgerNotFoundException(LedgerErrorCodes.AccountNotFound, $"Account {accountId} was not found.");
        }

        return history
            .Select(e => new AccountEventDto(
                e.Version,
                e.Event.EventType,
                e.Event.OccurredAt,
                JsonSerializer.Deserialize<JsonElement>(EventSerializer.Serialize(e.Event), EventSerializer.Options)))
            .ToArray();
    }

    public async Task<IdempotentResult<JournalEntryDto>> PostEntryAsync(
        PostJournalCommand command,
        string idempotencyKey,
        CancellationToken cancellationToken)
    {
        var key = NormalizeIdempotencyKey(idempotencyKey);
        var hash = HashPayload(command);

        var existing = await _idempotency.GetAsync(key, cancellationToken);
        if (existing is not null)
        {
            return ReplayOrConflict(existing, hash);
        }

        try
        {
            var dto = await PostEntryCoreAsync(command, cancellationToken);
            await PersistIdempotencyAsync(key, hash, StatusCodes.Created, dto, cancellationToken);
            _metrics.JournalPosted();
            return new IdempotentResult<JournalEntryDto>(dto, StatusCodes.Created, false);
        }
        catch (LedgerConflictException ex) when (ex.Code == LedgerErrorCodes.IdempotencyConflict)
        {
            var raced = await _idempotency.GetAsync(key, cancellationToken);
            if (raced is not null)
            {
                return ReplayOrConflict(raced, hash);
            }

            throw;
        }
        catch (LedgerValidationException)
        {
            _metrics.ValidationRejected();
            throw;
        }
        catch (LedgerConflictException ex) when (ex.Code == LedgerErrorCodes.ConcurrencyConflict)
        {
            _metrics.ConcurrencyConflict();
            throw;
        }
    }

    public async Task<JournalEntryDto> GetEntryAsync(Guid entryId, CancellationToken cancellationToken)
    {
        var row = await _db.JournalEntries.AsNoTracking()
            .Include(e => e.Legs)
            .FirstOrDefaultAsync(e => e.Id == entryId, cancellationToken);
        if (row is null)
        {
            throw new LedgerNotFoundException(LedgerErrorCodes.EntryNotFound, $"Journal entry {entryId} was not found.");
        }

        return ToDto(row);
    }

    public async Task<IdempotentResult<JournalEntryDto>> ReverseEntryAsync(
        Guid entryId,
        ReverseJournalCommand command,
        string idempotencyKey,
        CancellationToken cancellationToken)
    {
        var key = NormalizeIdempotencyKey(idempotencyKey);
        var hash = HashPayload(new { entryId, command.Reason });

        var existing = await _idempotency.GetAsync(key, cancellationToken);
        if (existing is not null)
        {
            return ReplayOrConflict(existing, hash);
        }

        try
        {
            var dto = await ReverseEntryCoreAsync(entryId, command, cancellationToken);
            await PersistIdempotencyAsync(key, hash, StatusCodes.Created, dto, cancellationToken);
            _metrics.JournalReversed();
            return new IdempotentResult<JournalEntryDto>(dto, StatusCodes.Created, false);
        }
        catch (LedgerConflictException ex) when (ex.Code == LedgerErrorCodes.IdempotencyConflict)
        {
            var raced = await _idempotency.GetAsync(key, cancellationToken);
            if (raced is not null)
            {
                return ReplayOrConflict(raced, hash);
            }

            throw;
        }
        catch (LedgerValidationException)
        {
            _metrics.ValidationRejected();
            throw;
        }
        catch (LedgerConflictException ex) when (ex.Code == LedgerErrorCodes.ConcurrencyConflict)
        {
            _metrics.ConcurrencyConflict();
            throw;
        }
    }

    public async Task<TrialBalanceReport> GetTrialBalanceAsync(CancellationToken cancellationToken)
    {
        var rows = await _db.Accounts.AsNoTracking().ToListAsync(cancellationToken);
        var states = rows.Select(ToState);
        return TrialBalance.Compute(states, _clock.GetUtcNow());
    }

    private async Task<JournalEntryDto> PostEntryCoreAsync(PostJournalCommand command, CancellationToken cancellationToken)
    {
        await using var tx = await BeginTransactionAsync(cancellationToken);
        try
        {
            var now = _clock.GetUtcNow();
            var accounts = await LoadAccountsForLegsAsync(command.Legs, cancellationToken);
            EnsureExpectedVersions(accounts, command.ExpectedVersions);
            DoubleEntryValidator.ValidatePosting(command.Legs, accounts, now);

            var entry = JournalEntry.Post(Guid.NewGuid(), command.Description, command.Legs, now);
            await AppendJournalAndAccountsAsync(entry, accounts, cancellationToken);
            await tx.CommitAsync(cancellationToken);
            return ToDto(entry);
        }
        catch
        {
            await tx.RollbackAsync(cancellationToken);
            throw;
        }
    }

    private async Task<JournalEntryDto> ReverseEntryCoreAsync(
        Guid entryId,
        ReverseJournalCommand command,
        CancellationToken cancellationToken)
    {
        await using var tx = await BeginTransactionAsync(cancellationToken);
        try
        {
            var original = await LoadJournalAsync(entryId, cancellationToken);
            var now = _clock.GetUtcNow();
            var reversal = original.CreateReversal(Guid.NewGuid(), command.Reason, now);
            var accounts = await LoadAccountsForLegsAsync(reversal.Legs, cancellationToken);
            DoubleEntryValidator.ValidatePosting(reversal.Legs, accounts, now);

            original.MarkReversed(reversal.Id, reversal.Description, now);
            await _eventStore.AppendAsync(
                StreamIds.ForJournal(original.Id),
                original.Version - original.UncommittedEvents.Count,
                original.UncommittedEvents,
                cancellationToken);

            await AppendJournalAndAccountsAsync(reversal, accounts, cancellationToken, original);

            var originalProjection = await _db.JournalEntries.FirstAsync(e => e.Id == original.Id, cancellationToken);
            originalProjection.ReversedBy = reversal.Id;
            originalProjection.Version = original.Version;
            await _db.SaveChangesAsync(cancellationToken);

            await tx.CommitAsync(cancellationToken);
            return ToDto(reversal);
        }
        catch
        {
            await tx.RollbackAsync(cancellationToken);
            throw;
        }
    }

    private async Task AppendJournalAndAccountsAsync(
        JournalEntry entry,
        IReadOnlyDictionary<Guid, Account> accounts,
        CancellationToken cancellationToken,
        JournalEntry? reversedOriginal = null)
    {
        var posted = (JournalEntryPosted)entry.UncommittedEvents[0];
        await _eventStore.AppendAsync(StreamIds.ForJournal(entry.Id), 0, entry.UncommittedEvents, cancellationToken);

        foreach (var account in accounts.Values)
        {
            var expected = account.Version;
            var events = new List<DomainEvent> { posted };
            if (reversedOriginal is not null)
            {
                var reversed = reversedOriginal.UncommittedEvents.OfType<JournalEntryReversed>().Single();
                if (reversedOriginal.Legs.Any(l => l.AccountId == account.Id))
                {
                    events.Insert(0, reversed);
                }
            }

            await _eventStore.AppendAsync(StreamIds.ForAccount(account.Id), expected, events, cancellationToken);
            var history = await ReadAccountHistoryAsync(account.Id, cancellationToken);
            var rebuilt = Account.Rehydrate(history.Select(h => h.Event));
            await UpsertAccountProjectionAsync(rebuilt.ToState() with { Version = history[^1].Version }, cancellationToken);
            await MaybeSnapshotAsync(rebuilt, cancellationToken);
        }

        _db.JournalEntries.Add(new JournalEntryProjection
        {
            Id = entry.Id,
            Description = entry.Description,
            Currency = entry.Currency,
            PostedAt = entry.PostedAt,
            ReversalOf = entry.ReversalOf,
            Version = entry.Version,
            Legs = entry.Legs.Select((leg, index) => new JournalLegProjection
            {
                JournalEntryId = entry.Id,
                Sequence = index,
                AccountId = leg.AccountId,
                Side = leg.Side.ToString(),
                AmountMinor = leg.Amount.AmountMinor,
                Currency = leg.Amount.Currency
            }).ToList()
        });
        await _db.SaveChangesAsync(cancellationToken);
    }

    private async Task<Account> LoadAccountAsync(Guid accountId, CancellationToken cancellationToken)
    {
        var history = await ReadAccountHistoryAsync(accountId, cancellationToken);
        if (history.Count == 0)
        {
            throw new LedgerNotFoundException(LedgerErrorCodes.AccountNotFound, $"Account {accountId} was not found.");
        }

        var snapshot = await _snapshots.GetAsync(accountId, cancellationToken);
        IEnumerable<DomainEvent> events;
        if (snapshot is not null)
        {
            events = history.Where(h => h.Version > snapshot.Version).Select(h => h.Event);
        }
        else
        {
            events = history.Select(h => h.Event);
        }

        var account = Account.Rehydrate(events, snapshot);
        return Account.FromState(account.ToState() with { Version = history[^1].Version });
    }

    private async Task<Dictionary<Guid, Account>> LoadAccountsForLegsAsync(
        IReadOnlyList<JournalLeg> legs,
        CancellationToken cancellationToken)
    {
        var accounts = new Dictionary<Guid, Account>();
        foreach (var accountId in legs.Select(l => l.AccountId).Distinct())
        {
            accounts[accountId] = await LoadAccountAsync(accountId, cancellationToken);
        }

        return accounts;
    }

    private async Task<JournalEntry> LoadJournalAsync(Guid entryId, CancellationToken cancellationToken)
    {
        var history = await _eventStore.ReadStreamAsync(StreamIds.ForJournal(entryId), cancellationToken);
        if (history.Count == 0)
        {
            throw new LedgerNotFoundException(LedgerErrorCodes.EntryNotFound, $"Journal entry {entryId} was not found.");
        }

        return JournalEntry.Rehydrate(history.Select(h => h.Event));
    }

    private async Task<IReadOnlyList<AppendOnlyEvent>> ReadAccountHistoryAsync(
        Guid accountId,
        CancellationToken cancellationToken) =>
        await _eventStore.ReadStreamAsync(StreamIds.ForAccount(accountId), cancellationToken);

    private static void EnsureExpectedVersions(
        IReadOnlyDictionary<Guid, Account> accounts,
        IReadOnlyDictionary<Guid, int>? expectedVersions)
    {
        if (expectedVersions is null || expectedVersions.Count == 0)
        {
            return;
        }

        foreach (var (accountId, expected) in expectedVersions)
        {
            if (!accounts.TryGetValue(accountId, out var account))
            {
                throw new LedgerBadRequestException(
                    LedgerErrorCodes.ConcurrencyConflict,
                    $"expectedVersions includes account {accountId} which is not part of this entry.");
            }

            if (account.Version != expected)
            {
                throw new LedgerConflictException(
                    LedgerErrorCodes.ConcurrencyConflict,
                    $"Account {accountId} is at version {account.Version}; expected {expected}.");
            }
        }
    }

    private async Task UpsertAccountProjectionAsync(AccountState state, CancellationToken cancellationToken)
    {
        var row = await _db.Accounts.FirstOrDefaultAsync(a => a.Id == state.Id, cancellationToken);
        if (row is null)
        {
            _db.Accounts.Add(new AccountProjection
            {
                Id = state.Id,
                Name = state.Name,
                Currency = state.Currency,
                Type = state.Type.ToString(),
                Status = state.Status.ToString(),
                AllowOverdraft = state.AllowOverdraft,
                DebitTotalMinor = state.DebitTotalMinor,
                CreditTotalMinor = state.CreditTotalMinor,
                BalanceMinor = state.BalanceMinor,
                Version = state.Version,
                OpenedAt = state.OpenedAt,
                LastEventAt = state.LastEventAt
            });
        }
        else
        {
            row.Name = state.Name;
            row.Currency = state.Currency;
            row.Type = state.Type.ToString();
            row.Status = state.Status.ToString();
            row.AllowOverdraft = state.AllowOverdraft;
            row.DebitTotalMinor = state.DebitTotalMinor;
            row.CreditTotalMinor = state.CreditTotalMinor;
            row.BalanceMinor = state.BalanceMinor;
            row.Version = state.Version;
            row.OpenedAt = state.OpenedAt;
            row.LastEventAt = state.LastEventAt;
        }

        await _db.SaveChangesAsync(cancellationToken);
    }

    private async Task MaybeSnapshotAsync(Account account, CancellationToken cancellationToken)
    {
        if (account.Version > 0 && account.Version % SnapshotStore.SnapshotInterval == 0)
        {
            await _snapshots.SaveAsync(account.ToSnapshot(_clock.GetUtcNow()), cancellationToken);
        }
    }

    private async Task PersistIdempotencyAsync(
        string key,
        string hash,
        int statusCode,
        JournalEntryDto dto,
        CancellationToken cancellationToken)
    {
        var body = JsonSerializer.Serialize(dto, EventSerializer.Options);
        await _idempotency.SaveAsync(
            new IdempotencyRecord
            {
                Key = key,
                RequestHash = hash,
                StatusCode = statusCode,
                ResponseBody = body,
                CreatedAt = _clock.GetUtcNow()
            },
            cancellationToken);
    }

    private IdempotentResult<JournalEntryDto> ReplayOrConflict(IdempotencyRecord existing, string hash)
    {
        if (!string.Equals(existing.RequestHash, hash, StringComparison.Ordinal))
        {
            throw new LedgerConflictException(
                LedgerErrorCodes.IdempotencyConflict,
                "Idempotency-Key was reused with a different request payload.");
        }

        var dto = JsonSerializer.Deserialize<JournalEntryDto>(existing.ResponseBody, EventSerializer.Options)
            ?? throw new InvalidOperationException("Stored idempotent response could not be deserialized.");
        _metrics.IdempotentReplay();
        return new IdempotentResult<JournalEntryDto>(dto, existing.StatusCode, true);
    }

    private async Task<IDbContextTransaction> BeginTransactionAsync(CancellationToken cancellationToken) =>
        await _db.Database.BeginTransactionAsync(cancellationToken);

    private static string NormalizeIdempotencyKey(string? key)
    {
        var trimmed = key?.Trim() ?? string.Empty;
        if (trimmed.Length is < 1 or > 128)
        {
            throw new LedgerBadRequestException(
                LedgerErrorCodes.MissingIdempotencyKey,
                "Idempotency-Key header is required and must be 1-128 characters.");
        }

        return trimmed;
    }

    private static string HashPayload(object payload)
    {
        var json = JsonSerializer.Serialize(payload, EventSerializer.Options);
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(json));
        return Convert.ToHexString(bytes);
    }

    private static AccountDto ToDto(AccountProjection row) =>
        new(
            row.Id,
            row.Name,
            row.Currency,
            Enum.Parse<AccountType>(row.Type),
            Enum.Parse<AccountStatus>(row.Status),
            row.AllowOverdraft,
            row.BalanceMinor,
            row.DebitTotalMinor,
            row.CreditTotalMinor,
            row.Version,
            row.OpenedAt,
            row.LastEventAt,
            null,
            null);

    private static AccountState ToState(AccountProjection row) =>
        new(
            row.Id,
            row.Name,
            row.Currency,
            Enum.Parse<AccountType>(row.Type),
            Enum.Parse<AccountStatus>(row.Status),
            row.AllowOverdraft,
            row.DebitTotalMinor,
            row.CreditTotalMinor,
            row.Version,
            row.OpenedAt,
            row.LastEventAt);

    private static JournalEntryDto ToDto(JournalEntry entry) =>
        new(
            entry.Id,
            entry.Description,
            entry.Currency,
            entry.PostedAt,
            entry.ReversalOf,
            entry.ReversedBy,
            entry.Version,
            entry.Legs.Select(l => new JournalLegDto(l.AccountId, l.Side, l.Amount.AmountMinor, l.Amount.Currency)).ToArray());

    private static JournalEntryDto ToDto(JournalEntryProjection row) =>
        new(
            row.Id,
            row.Description,
            row.Currency,
            row.PostedAt,
            row.ReversalOf,
            row.ReversedBy,
            row.Version,
            row.Legs.OrderBy(l => l.Sequence)
                .Select(l => new JournalLegDto(l.AccountId, Enum.Parse<EntrySide>(l.Side), l.AmountMinor, l.Currency))
                .ToArray());

    private static class StatusCodes
    {
        public const int Created = 201;
    }
}
