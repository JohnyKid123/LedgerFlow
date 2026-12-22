using System.Net;
using System.Net.Http.Json;

namespace LedgerFlow.IntegrationTests;

public sealed class AccountLifecycleTests : IClassFixture<LedgerApiFactory>
{
    private readonly HttpClient _client;

    public AccountLifecycleTests(LedgerApiFactory factory)
    {
        _client = factory.CreateClient();
    }

    [Fact]
    public async Task OpenFreezeUnfreeze_AndRejectPostingToFrozenAccount()
    {
        var cash = await OpenAsync("Cash", "Asset", allowOverdraft: true);
        var revenue = await OpenAsync("Revenue", "Revenue", allowOverdraft: true);

        Assert.Equal("Open", cash.Status);
        Assert.Equal(1, cash.Version);
        Assert.Equal(0, cash.BalanceMinor);

        var frozenResponse = await _client.PostAsJsonAsync($"/api/accounts/{cash.Id}/freeze", new { reason = "kyc" });
        Assert.Equal(HttpStatusCode.OK, frozenResponse.StatusCode);
        var frozen = await frozenResponse.ReadAsync<AccountResponse>();
        Assert.Equal("Frozen", frozen.Status);

        var rejected = await PostEntryAsync(
            "Should fail",
            cash.Id,
            revenue.Id,
            1000,
            Guid.NewGuid().ToString("N"));
        Assert.Equal(HttpStatusCode.Conflict, rejected.StatusCode);
        var problem = await rejected.ReadAsync<ProblemResponse>();
        Assert.Equal("account_frozen", problem.Code);

        var unfrozenResponse = await _client.PostAsync($"/api/accounts/{cash.Id}/unfreeze", null);
        Assert.Equal(HttpStatusCode.OK, unfrozenResponse.StatusCode);
        var unfrozen = await unfrozenResponse.ReadAsync<AccountResponse>();
        Assert.Equal("Open", unfrozen.Status);

        var posted = await PostEntryAsync(
            "Now allowed",
            cash.Id,
            revenue.Id,
            1000,
            Guid.NewGuid().ToString("N"));
        Assert.Equal(HttpStatusCode.Created, posted.StatusCode);

        var cashAfter = await (await _client.GetAsync($"/api/accounts/{cash.Id}")).ReadAsync<AccountResponse>();
        Assert.Equal(1000, cashAfter.BalanceMinor);

        var events = await (await _client.GetAsync($"/api/accounts/{cash.Id}/events")).ReadAsync<List<AccountEventResponse>>();
        Assert.Contains(events, e => e.EventType == "AccountOpened");
        Assert.Contains(events, e => e.EventType == "AccountFrozen");
        Assert.Contains(events, e => e.EventType == "AccountUnfrozen");
        Assert.Contains(events, e => e.EventType == "JournalEntryPosted");
    }

    [Fact]
    public async Task GetUnknownAccount_Returns404()
    {
        var response = await _client.GetAsync($"/api/accounts/{Guid.NewGuid()}");
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task ListAccounts_IncludesOpenedAccount()
    {
        var opened = await OpenAsync("Listed Cash", "Asset", true);
        var list = await (await _client.GetAsync("/api/accounts")).ReadAsync<List<AccountResponse>>();
        Assert.Contains(list, a => a.Id == opened.Id);
    }

    private async Task<AccountResponse> OpenAsync(string name, string type, bool allowOverdraft)
    {
        var response = await _client.PostAsJsonAsync("/api/accounts", new
        {
            name,
            currency = "USD",
            type,
            allowOverdraft
        });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return await response.ReadAsync<AccountResponse>();
    }

    private Task<HttpResponseMessage> PostEntryAsync(
        string description,
        Guid debitAccount,
        Guid creditAccount,
        long amount,
        string idempotencyKey)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/entries")
        {
            Content = JsonContent.Create(new
            {
                description,
                legs = new object[]
                {
                    new { accountId = debitAccount, side = "Debit", amountMinor = amount, currency = "USD" },
                    new { accountId = creditAccount, side = "Credit", amountMinor = amount, currency = "USD" }
                }
            })
        };
        request.Headers.Add("Idempotency-Key", idempotencyKey);
        return _client.SendAsync(request);
    }

    private sealed record AccountEventResponse(int Version, string EventType, DateTimeOffset OccurredAt);
}
