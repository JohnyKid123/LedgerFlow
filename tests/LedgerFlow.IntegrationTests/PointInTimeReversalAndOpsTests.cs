using System.Net;
using System.Net.Http.Json;

namespace LedgerFlow.IntegrationTests;

public sealed class PointInTimeReversalAndOpsTests : IClassFixture<LedgerApiFactory>
{
    private readonly HttpClient _client;

    public PointInTimeReversalAndOpsTests(LedgerApiFactory factory)
    {
        _client = factory.CreateClient();
    }

    [Fact]
    public async Task PointInTimeQueries_ReturnHistoricalBalances()
    {
        var cash = await OpenAsync("Cash PIT");
        var revenue = await OpenAsync("Revenue PIT", "Revenue");
        var openedAt = cash.OpenedAt;

        await Task.Delay(20);
        var first = await PostAsync(cash.Id, revenue.Id, 4000);
        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        var afterFirst = await GetAccountAsync(cash.Id);

        await Task.Delay(20);
        var second = await PostAsync(cash.Id, revenue.Id, 1500);
        Assert.Equal(HttpStatusCode.Created, second.StatusCode);

        var atOpen = await (await _client.GetAsync($"/api/accounts/{cash.Id}?atVersion=1")).ReadAsync<AccountResponse>();
        Assert.Equal(0, atOpen.BalanceMinor);
        Assert.Equal(1, atOpen.Version);

        var atFirstPost = await (await _client.GetAsync($"/api/accounts/{cash.Id}?atVersion={afterFirst.Version}"))
            .ReadAsync<AccountResponse>();
        Assert.Equal(4000, atFirstPost.BalanceMinor);

        var current = await GetAccountAsync(cash.Id);
        Assert.Equal(5500, current.BalanceMinor);

        var asOfOpen = await (await _client.GetAsync($"/api/accounts/{cash.Id}?asOf={Uri.EscapeDataString(openedAt.ToString("O"))}"))
            .ReadAsync<AccountResponse>();
        Assert.Equal(0, asOfOpen.BalanceMinor);

        var asOfFirst = await (await _client.GetAsync(
                $"/api/accounts/{cash.Id}?asOf={Uri.EscapeDataString(afterFirst.LastEventAt.ToString("O"))}"))
            .ReadAsync<AccountResponse>();
        Assert.Equal(4000, asOfFirst.BalanceMinor);
    }

    [Fact]
    public async Task Reversal_CreatesCompensatingEntry_AndZerosNetEffect()
    {
        var cash = await OpenAsync("Cash REV");
        var revenue = await OpenAsync("Revenue REV", "Revenue");
        var posted = await PostAsync(cash.Id, revenue.Id, 3200);
        var original = await posted.ReadAsync<JournalEntryResponse>();

        var reverseRequest = new HttpRequestMessage(HttpMethod.Post, $"/api/entries/{original.Id}/reverse")
        {
            Content = JsonContent.Create(new { reason = "duplicate invoice" })
        };
        reverseRequest.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString("N"));
        var reverseResponse = await _client.SendAsync(reverseRequest);
        Assert.Equal(HttpStatusCode.Created, reverseResponse.StatusCode);
        var reversal = await reverseResponse.ReadAsync<JournalEntryResponse>();

        Assert.Equal(original.Id, reversal.ReversalOf);
        Assert.Equal("Credit", reversal.Legs.Single(l => l.AccountId == cash.Id).Side);
        Assert.Equal("Debit", reversal.Legs.Single(l => l.AccountId == revenue.Id).Side);

        var originalAfter = await (await _client.GetAsync($"/api/entries/{original.Id}")).ReadAsync<JournalEntryResponse>();
        Assert.Equal(reversal.Id, originalAfter.ReversedBy);

        var cashAfter = await GetAccountAsync(cash.Id);
        var revenueAfter = await GetAccountAsync(revenue.Id);
        Assert.Equal(0, cashAfter.BalanceMinor);
        Assert.Equal(0, revenueAfter.BalanceMinor);
        Assert.Equal(3200, cashAfter.DebitTotalMinor);
        Assert.Equal(3200, cashAfter.CreditTotalMinor);

        var second = new HttpRequestMessage(HttpMethod.Post, $"/api/entries/{original.Id}/reverse")
        {
            Content = JsonContent.Create(new { reason = "again" })
        };
        second.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString("N"));
        var secondResponse = await _client.SendAsync(second);
        Assert.Equal(HttpStatusCode.Conflict, secondResponse.StatusCode);
    }

    [Fact]
    public async Task TrialBalance_Health_And_Metrics_AreExposed()
    {
        var cash = await OpenAsync("Cash TB");
        var revenue = await OpenAsync("Revenue TB", "Revenue");
        var posted = await PostAsync(cash.Id, revenue.Id, 8800);
        Assert.Equal(HttpStatusCode.Created, posted.StatusCode);

        var trialResponse = await _client.GetAsync("/api/ledger/trial-balance");
        Assert.Equal(HttpStatusCode.OK, trialResponse.StatusCode);
        var trial = await trialResponse.ReadAsync<TrialBalanceResponse>();
        Assert.True(trial.Balanced);
        var usd = Assert.Single(trial.Currencies, c => c.Currency == "USD");
        Assert.Equal(usd.TotalDebitsMinor, usd.TotalCreditsMinor);
        Assert.True(usd.TotalDebitsMinor >= 8800);

        var health = await _client.GetAsync("/health");
        Assert.Equal(HttpStatusCode.OK, health.StatusCode);
        var healthBody = await health.Content.ReadAsStringAsync();
        Assert.Contains("Healthy", healthBody, StringComparison.OrdinalIgnoreCase);

        var metricsJson = await _client.GetAsync("/metrics");
        Assert.Equal(HttpStatusCode.OK, metricsJson.StatusCode);
        var json = await metricsJson.Content.ReadAsStringAsync();
        Assert.Contains("journalsPosted", json, StringComparison.OrdinalIgnoreCase);

        var prometheusRequest = new HttpRequestMessage(HttpMethod.Get, "/metrics?format=prometheus");
        var prometheus = await _client.SendAsync(prometheusRequest);
        Assert.Equal(HttpStatusCode.OK, prometheus.StatusCode);
        var text = await prometheus.Content.ReadAsStringAsync();
        Assert.Contains("ledgerflow_journal_entries_posted_total", text);
        Assert.Contains("# TYPE", text);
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

    private Task<HttpResponseMessage> PostAsync(Guid debitId, Guid creditId, long amount)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/entries")
        {
            Content = JsonContent.Create(new
            {
                description = "PIT post",
                legs = new object[]
                {
                    new { accountId = debitId, side = "Debit", amountMinor = amount, currency = "USD" },
                    new { accountId = creditId, side = "Credit", amountMinor = amount, currency = "USD" }
                }
            })
        };
        request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString("N"));
        return _client.SendAsync(request);
    }
}
