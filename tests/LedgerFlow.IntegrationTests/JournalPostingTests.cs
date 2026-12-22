using System.Net;
using System.Net.Http.Json;

namespace LedgerFlow.IntegrationTests;

public sealed class JournalPostingTests : IClassFixture<LedgerApiFactory>
{
    private readonly HttpClient _client;

    public JournalPostingTests(LedgerApiFactory factory)
    {
        _client = factory.CreateClient();
    }

    [Fact]
    public async Task BalancedEntry_UpdatesBothAccounts()
    {
        var cash = await OpenAsync("Cash", "USD", "Asset");
        var revenue = await OpenAsync("Revenue", "USD", "Revenue");

        var response = await PostAsync("Invoice", cash.Id, "USD", revenue.Id, "USD", 2500, 2500);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var entry = await response.ReadAsync<JournalEntryResponse>();
        Assert.Equal(2, entry.Legs.Count);

        var fetched = await (await _client.GetAsync($"/api/entries/{entry.Id}")).ReadAsync<JournalEntryResponse>();
        Assert.Equal(entry.Id, fetched.Id);

        var cashAfter = await GetAccountAsync(cash.Id);
        var revenueAfter = await GetAccountAsync(revenue.Id);
        Assert.Equal(2500, cashAfter.BalanceMinor);
        Assert.Equal(2500, revenueAfter.BalanceMinor);
    }

    [Fact]
    public async Task UnbalancedEntry_Returns422()
    {
        var cash = await OpenAsync("Cash U", "USD", "Asset");
        var revenue = await OpenAsync("Revenue U", "USD", "Revenue");

        var response = await PostAsync("Unbalanced", cash.Id, "USD", revenue.Id, "USD", 2500, 2000);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        var problem = await response.ReadAsync<ProblemResponse>();
        Assert.Equal("unbalanced_entry", problem.Code);
    }

    [Fact]
    public async Task CrossCurrencyEntry_Returns422()
    {
        var usd = await OpenAsync("USD Cash", "USD", "Asset");
        var eur = await OpenAsync("EUR Cash", "EUR", "Asset");

        var response = await PostAsync("FX", usd.Id, "USD", eur.Id, "EUR", 1000, 1000);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        var problem = await response.ReadAsync<ProblemResponse>();
        Assert.Equal("cross_currency_entry", problem.Code);
    }

    [Fact]
    public async Task CurrencyMismatchAgainstAccount_Returns422()
    {
        var cash = await OpenAsync("USD Only", "USD", "Asset");
        var revenue = await OpenAsync("USD Revenue", "USD", "Revenue");

        var response = await PostAsync("Wrong ccy", cash.Id, "EUR", revenue.Id, "EUR", 1000, 1000);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        var problem = await response.ReadAsync<ProblemResponse>();
        Assert.Equal("currency_mismatch", problem.Code);
    }

    [Fact]
    public async Task MissingIdempotencyKey_Returns400()
    {
        var cash = await OpenAsync("Cash K", "USD", "Asset");
        var revenue = await OpenAsync("Revenue K", "USD", "Revenue");
        var response = await _client.PostAsJsonAsync("/api/entries", new
        {
            description = "No key",
            legs = new object[]
            {
                new { accountId = cash.Id, side = "Debit", amountMinor = 100, currency = "USD" },
                new { accountId = revenue.Id, side = "Credit", amountMinor = 100, currency = "USD" }
            }
        });
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    private async Task<AccountResponse> OpenAsync(string name, string currency, string type)
    {
        var response = await _client.PostAsJsonAsync("/api/accounts", new
        {
            name,
            currency,
            type,
            allowOverdraft = true
        });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return await response.ReadAsync<AccountResponse>();
    }

    private async Task<AccountResponse> GetAccountAsync(Guid id) =>
        await (await _client.GetAsync($"/api/accounts/{id}")).ReadAsync<AccountResponse>();

    private Task<HttpResponseMessage> PostAsync(
        string description,
        Guid debitId,
        string debitCurrency,
        Guid creditId,
        string creditCurrency,
        long debitAmount,
        long creditAmount)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/entries")
        {
            Content = JsonContent.Create(new
            {
                description,
                legs = new object[]
                {
                    new { accountId = debitId, side = "Debit", amountMinor = debitAmount, currency = debitCurrency },
                    new { accountId = creditId, side = "Credit", amountMinor = creditAmount, currency = creditCurrency }
                }
            })
        };
        request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString("N"));
        return _client.SendAsync(request);
    }
}
