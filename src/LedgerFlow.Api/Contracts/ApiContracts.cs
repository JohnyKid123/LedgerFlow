using LedgerFlow.Core.Domain;

namespace LedgerFlow.Api.Contracts;

public sealed record OpenAccountRequest(
    string Name,
    string Currency,
    AccountType Type,
    bool AllowOverdraft = false);

public sealed record FreezeAccountRequest(string? Reason);

public sealed record JournalLegRequest(
    Guid AccountId,
    EntrySide Side,
    long AmountMinor,
    string Currency);

public sealed record PostJournalRequest(
    string Description,
    IReadOnlyList<JournalLegRequest> Legs,
    Dictionary<Guid, int>? ExpectedVersions);

public sealed record ReverseJournalRequest(string? Reason);
