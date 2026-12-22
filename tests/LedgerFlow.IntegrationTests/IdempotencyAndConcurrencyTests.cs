using System.Net;
using System.Net.Http.Json;

namespace LedgerFlow.IntegrationTests;

public sealed class IdempotencyAndConcurrencyTests : IClassFixture<LedgerApiFactory>
{
    private readonly HttpClient _client;

    public IdempotencyAndConcurrencyTests(LedgerApiFactory factory)
    {
        _client = factory.CreateClient();
    }

    [Fact]
    public async Task ReplayingSameIdempotencyKey_ReturnsOriginalEntryWithoutDoublePosting()
    {
        var cash = await OpenAsync("Cash I");
        var revenue = await OpenAsync("Revenue I", "Revenue");
        var key = Guid.NewGuid().ToString("N");

        var first = await PostAsync(cash.Id, revenue.Id, 1800, key);
        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        var original = await first.ReadAsync<JournalEntryResponse>();

        var second = await PostAsync(cash.Id, revenue.Id, 1800, key);
        Assert.Equal(HttpStatusCode.OK, second.StatusCode);
        Assert.Equal("true", second.Headers.GetValues("Idempotent-Replayed").Single());
        var replayed = await second.ReadAsync<JournalEntryResponse>();
        Assert.Equal(original.Id, replayed.Id);

        var cashAfter = await GetAccountAsync(cash.Id);
        Assert.Equal(1800, cashAfter.BalanceMinor);
    }

    [Fact]
    public async Task ReusingIdempotencyKeyWithDifferentPayload_Returns409()
    {
        var cash = await OpenAsync("Cash I2");
        var revenue = await OpenAsync("Revenue I2", "Revenue");
        var key = Guid.NewGuid().ToString("N");

        var first = await PostAsync(cash.Id, revenue.Id, 500, key);
        Assert.Equal(HttpStatusCode.Created, first.StatusCode);

        var second = await PostAsync(cash.Id, revenue.Id, 700, key);
        Assert.Equal(HttpStatusCode.Conflict, second.StatusCode);
        var problem = await second.ReadAsync<ProblemResponse>();
        Assert.Equal("idempotency_conflict", problem.Code);
    }

    [Fact]
    public async Task ExpectedVersionMismatch_Returns409_AndBalanceStaysExact()
    {
        var cash = await OpenAsync("Cash C");
        var revenue = await OpenAsync("Revenue C", "Revenue");

        var first = await PostAsync(cash.Id, revenue.Id, 1000, Guid.NewGuid().ToString("N"), cash.Version, revenue.Version);
        Assert.Equal(HttpStatusCode.Created, first.StatusCode);

        var stale = await PostAsync(cash.Id, revenue.Id, 1000, Guid.NewGuid().ToString("N"), cash.Version, revenue.Version);
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        var problem = await stale.ReadAsync<ProblemResponse>();
        Assert.Equal("concurrency_conflict", problem.Code);

        var cashAfter = await GetAccountAsync(cash.Id);
        var revenueAfter = await GetAccountAsync(revenue.Id);
        Assert.Equal(1000, cashAfter.BalanceMinor);
        Assert.Equal(1000, revenueAfter.BalanceMinor);
    }

    [Fact]
    public async Task ConcurrentConflictingWrites_PreserveExactLedgerBalance()
    {
        var cash = await OpenAsync("Cash Race");
        var revenue = await OpenAsync("Revenue Race", "Revenue");
        var expectedCash = cash.Version;
        var expectedRevenue = revenue.Version;

        var tasks = Enumerable.Range(0, 8)
            .Select(_ => PostAsync(
                cash.Id,
                revenue.Id,
                250,
                Guid.NewGuid().ToString("N"),
                expectedCash,
                expectedRevenue))
            .ToArray();

        var responses = await Task.WhenAll(tasks);
        var created = responses.Count(r => r.StatusCode == HttpStatusCode.Created);
        var conflicts = responses.Count(r => r.StatusCode == HttpStatusCode.Conflict);

        Assert.Equal(1, created);
        Assert.Equal(7, conflicts);

        var cashAfter = await GetAccountAsync(cash.Id);
        var revenueAfter = await GetAccountAsync(revenue.Id);
        Assert.Equal(250, cashAfter.BalanceMinor);
        Assert.Equal(250, revenueAfter.BalanceMinor);

        var trial = await (await _client.GetAsync("/api/ledger/trial-balance")).ReadAsync<TrialBalanceResponse>();
        Assert.True(trial.Balanced);
    }

    private async Task<AccountResponse> OpenAsync(string name, string type = "Asset")
    {
        var response = await _client.PostAsJsonAsync("/api/accounts", new
        {
            name,
            currency = "USD",
            type,
            allowOverdraft = true
        });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return await response.ReadAsync<AccountResponse>();
    }

    private async Task<AccountResponse> GetAccountAsync(Guid id) =>
        await (await _client.GetAsync($"/api/accounts/{id}")).ReadAsync<AccountResponse>();

    private Task<HttpResponseMessage> PostAsync(
        Guid debitId,
        Guid creditId,
        long amount,
        string key,
        int? expectedDebit = null,
        int? expectedCredit = null)
    {
        Dictionary<string, int>? expected = null;
        if (expectedDebit is not null && expectedCredit is not null)
        {
            expected = new Dictionary<string, int>
            {
                [debitId.ToString()] = expectedDebit.Value,
                [creditId.ToString()] = expectedCredit.Value
            };
        }

        var request = new HttpRequestMessage(HttpMethod.Post, "/api/entries")
        {
            Content = JsonContent.Create(new
            {
                description = "Concurrent post",
                legs = new object[]
                {
                    new { accountId = debitId, side = "Debit", amountMinor = amount, currency = "USD" },
                    new { accountId = creditId, side = "Credit", amountMinor = amount, currency = "USD" }
                },
                expectedVersions = expected
            })
        };
        request.Headers.Add("Idempotency-Key", key);
        return _client.SendAsync(request);
    }
}
