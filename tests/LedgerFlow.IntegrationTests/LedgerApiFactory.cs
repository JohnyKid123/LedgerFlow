using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;

namespace LedgerFlow.IntegrationTests;

public sealed class LedgerApiFactory : WebApplicationFactory<Program>, IAsyncLifetime
{
    private readonly string _dbPath = Path.Combine(Path.GetTempPath(), $"ledgerflow-{Guid.NewGuid():N}.db");

    public static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter() }
    };

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        builder.UseSetting("ConnectionStrings:Ledger", $"Data Source={_dbPath}");
    }

    public Task InitializeAsync() => Task.CompletedTask;

    public new async Task DisposeAsync()
    {
        await base.DisposeAsync();
        TryDelete(_dbPath);
        TryDelete(_dbPath + "-shm");
        TryDelete(_dbPath + "-wal");
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (IOException)
        {
            // Best-effort cleanup of temp SQLite files.
        }
    }
}

public sealed record AccountResponse(
    Guid Id,
    string Name,
    string Currency,
    string Type,
    string Status,
    bool AllowOverdraft,
    long BalanceMinor,
    long DebitTotalMinor,
    long CreditTotalMinor,
    int Version,
    DateTimeOffset OpenedAt,
    DateTimeOffset LastEventAt,
    int? AsOfVersion,
    DateTimeOffset? AsOf);

public sealed record JournalLegResponse(Guid AccountId, string Side, long AmountMinor, string Currency);

public sealed record JournalEntryResponse(
    Guid Id,
    string Description,
    string Currency,
    DateTimeOffset PostedAt,
    Guid? ReversalOf,
    Guid? ReversedBy,
    int Version,
    IReadOnlyList<JournalLegResponse> Legs);

public sealed record TrialBalanceResponse(
    DateTimeOffset GeneratedAt,
    IReadOnlyList<CurrencyTrialBalanceResponse> Currencies,
    bool Balanced);

public sealed record CurrencyTrialBalanceResponse(
    string Currency,
    IReadOnlyList<TrialBalanceLineResponse> Accounts,
    long TotalDebitsMinor,
    long TotalCreditsMinor,
    bool Balanced);

public sealed record TrialBalanceLineResponse(
    Guid AccountId,
    string Name,
    string Type,
    string Currency,
    long DebitMinor,
    long CreditMinor,
    long BalanceMinor);

public sealed record ProblemResponse(int? Status, string? Title, string? Detail, string? Code);

public static class HttpClientJson
{
    public static async Task<T> ReadAsync<T>(this HttpResponseMessage response)
    {
        var value = await response.Content.ReadFromJsonAsync<T>(LedgerApiFactory.JsonOptions);
        Assert.NotNull(value);
        return value;
    }
}
