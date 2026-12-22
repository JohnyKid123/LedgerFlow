using LedgerFlow.Core.Domain;
using LedgerFlow.Core.Events;
using LedgerFlow.Core.Projections;

namespace LedgerFlow.Core.Aggregates;

public sealed class Account
{
    private readonly List<DomainEvent> _uncommitted = [];

    private Account()
    {
        Name = string.Empty;
        Currency = string.Empty;
    }

    public Guid Id { get; private set; }

    public string Name { get; private set; }

    public string Currency { get; private set; }

    public AccountType Type { get; private set; }

    public AccountStatus Status { get; private set; }

    public bool AllowOverdraft { get; private set; }

    public long DebitTotalMinor { get; private set; }

    public long CreditTotalMinor { get; private set; }

    public int Version { get; private set; }

    public DateTimeOffset OpenedAt { get; private set; }

    public DateTimeOffset LastEventAt { get; private set; }

    public IReadOnlyList<DomainEvent> UncommittedEvents => _uncommitted;

    public long BalanceMinor => Type.IsDebitNormal()
        ? DebitTotalMinor - CreditTotalMinor
        : CreditTotalMinor - DebitTotalMinor;

    public bool IsFrozen => Status == AccountStatus.Frozen;

    public static Account Open(
        Guid accountId,
        string name,
        string currency,
        AccountType type,
        bool allowOverdraft,
        DateTimeOffset occurredAt)
    {
        if (accountId == Guid.Empty)
        {
            throw new LedgerBadRequestException(LedgerErrorCodes.InvalidAccountName, "Account id is required.");
        }

        var trimmed = name?.Trim() ?? string.Empty;
        if (trimmed.Length is < 1 or > 128)
        {
            throw new LedgerValidationException(
                LedgerErrorCodes.InvalidAccountName,
                "Account name must be between 1 and 128 characters.");
        }

        if (!Enum.IsDefined(type))
        {
            throw new LedgerValidationException(LedgerErrorCodes.InvalidLegs, $"Unknown account type '{type}'.");
        }

        var account = new Account();
        account.Raise(new AccountOpened(
            Guid.NewGuid(),
            occurredAt,
            accountId,
            trimmed,
            CurrencyCatalog.Normalize(currency),
            type,
            allowOverdraft));
        return account;
    }

    public static Account Rehydrate(IEnumerable<DomainEvent> history, AccountSnapshot? snapshot = null)
    {
        var account = new Account();
        if (snapshot is not null)
        {
            account.Restore(snapshot);
        }

        foreach (var domainEvent in history)
        {
            account.Apply(domainEvent);
            account.Version++;
        }

        return account;
    }

    public static Account FromState(AccountState state)
    {
        var account = new Account();
        account.Restore(AccountSnapshot.FromState(state, state.LastEventAt));
        return account;
    }

    public void Freeze(string? reason, DateTimeOffset occurredAt)
    {
        EnsureOpened();
        if (IsFrozen)
        {
            throw new LedgerConflictException(
                LedgerErrorCodes.AccountAlreadyFrozen,
                $"Account {Id} is already frozen.");
        }

        var trimmed = string.IsNullOrWhiteSpace(reason) ? "Frozen by operator" : reason.Trim();
        Raise(new AccountFrozen(Guid.NewGuid(), occurredAt, Id, trimmed));
    }

    public void Unfreeze(DateTimeOffset occurredAt)
    {
        EnsureOpened();
        if (!IsFrozen)
        {
            throw new LedgerConflictException(
                LedgerErrorCodes.AccountNotFrozen,
                $"Account {Id} is not frozen.");
        }

        Raise(new AccountUnfrozen(Guid.NewGuid(), occurredAt, Id));
    }

    public void EnsureCanPost()
    {
        EnsureOpened();
        if (IsFrozen)
        {
            throw new LedgerConflictException(
                LedgerErrorCodes.AccountFrozen,
                $"Account {Id} is frozen and cannot accept journal postings.");
        }
    }

    public void ApplyPostedEntry(JournalEntryPosted posted)
    {
        Apply(posted);
        Version++;
    }

    public void ClearUncommitted() => _uncommitted.Clear();

    public AccountState ToState() =>
        new(
            Id,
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

    public AccountSnapshot ToSnapshot(DateTimeOffset takenAt) =>
        AccountSnapshot.FromState(ToState(), takenAt);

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
            case AccountOpened opened:
                Apply(opened);
                break;
            case AccountFrozen:
                Status = AccountStatus.Frozen;
                LastEventAt = domainEvent.OccurredAt;
                break;
            case AccountUnfrozen:
                Status = AccountStatus.Open;
                LastEventAt = domainEvent.OccurredAt;
                break;
            case JournalEntryPosted posted:
                Apply(posted);
                break;
            case JournalEntryReversed reversed:
                LastEventAt = reversed.OccurredAt;
                break;
            default:
                throw new InvalidOperationException($"Unknown event type {domainEvent.GetType().Name}.");
        }
    }

    private void Apply(AccountOpened opened)
    {
        Id = opened.AccountId;
        Name = opened.Name;
        Currency = opened.Currency;
        Type = opened.Type;
        AllowOverdraft = opened.AllowOverdraft;
        Status = AccountStatus.Open;
        DebitTotalMinor = 0;
        CreditTotalMinor = 0;
        OpenedAt = opened.OccurredAt;
        LastEventAt = opened.OccurredAt;
    }

    private void Apply(JournalEntryPosted posted)
    {
        foreach (var leg in posted.Legs.Where(l => l.AccountId == Id))
        {
            if (!string.Equals(leg.Amount.Currency, Currency, StringComparison.Ordinal))
            {
                throw new LedgerValidationException(
                    LedgerErrorCodes.CurrencyMismatch,
                    $"Account {Id} is denominated in {Currency} but received {leg.Amount.Currency}.");
            }

            if (leg.Amount.AmountMinor <= 0)
            {
                throw new LedgerValidationException(
                    LedgerErrorCodes.InvalidAmount,
                    "Journal legs must use a positive minor-unit amount.");
            }

            if (leg.Side == EntrySide.Debit)
            {
                DebitTotalMinor = checked(DebitTotalMinor + leg.Amount.AmountMinor);
            }
            else
            {
                CreditTotalMinor = checked(CreditTotalMinor + leg.Amount.AmountMinor);
            }
        }

        if (!AllowOverdraft && BalanceMinor < 0)
        {
            throw new LedgerValidationException(
                LedgerErrorCodes.InsufficientFunds,
                $"Account {Id} would overdraft: balance {BalanceMinor} {Currency} minor units.");
        }

        LastEventAt = posted.OccurredAt;
    }

    private void Restore(AccountSnapshot snapshot)
    {
        Id = snapshot.AccountId;
        Name = snapshot.Name;
        Currency = snapshot.Currency;
        Type = snapshot.Type;
        Status = snapshot.Status;
        AllowOverdraft = snapshot.AllowOverdraft;
        DebitTotalMinor = snapshot.DebitTotalMinor;
        CreditTotalMinor = snapshot.CreditTotalMinor;
        Version = snapshot.Version;
        OpenedAt = snapshot.OpenedAt;
        LastEventAt = snapshot.LastEventAt;
    }

    private void EnsureOpened()
    {
        if (Id == Guid.Empty)
        {
            throw new InvalidOperationException("Account has not been opened.");
        }
    }
}
