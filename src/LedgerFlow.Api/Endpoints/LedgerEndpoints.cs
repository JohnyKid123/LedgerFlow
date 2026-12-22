using LedgerFlow.Api.Contracts;
using LedgerFlow.Api.Metrics;
using LedgerFlow.Core.Domain;
using LedgerFlow.Infrastructure;
using LedgerFlow.Infrastructure.Persistence;
using LedgerFlow.Infrastructure.Services;
using Microsoft.EntityFrameworkCore;

namespace LedgerFlow.Api.Endpoints;

public static class LedgerEndpoints
{
    public static IEndpointRouteBuilder MapLedgerEndpoints(this IEndpointRouteBuilder app)
    {
        var accounts = app.MapGroup("/api/accounts").WithTags("Accounts");
        accounts.MapPost("/", OpenAccount);
        accounts.MapGet("/", ListAccounts);
        accounts.MapGet("/{id:guid}", GetAccount);
        accounts.MapPost("/{id:guid}/freeze", FreezeAccount);
        accounts.MapPost("/{id:guid}/unfreeze", UnfreezeAccount);
        accounts.MapGet("/{id:guid}/events", GetAccountEvents);

        var entries = app.MapGroup("/api/entries").WithTags("Journal");
        entries.MapPost("/", PostEntry);
        entries.MapGet("/{id:guid}", GetEntry);
        entries.MapPost("/{id:guid}/reverse", ReverseEntry);

        app.MapGet("/api/ledger/trial-balance", GetTrialBalance).WithTags("Ledger");
        app.MapGet("/health", GetHealth).WithTags("Operations");
        app.MapGet("/metrics", GetMetrics).WithTags("Operations");
        app.MapGet("/", () => Results.Redirect("/swagger")).ExcludeFromDescription();
        return app;
    }

    private static async Task<IResult> OpenAccount(
        OpenAccountRequest request,
        ILedgerService ledger,
        CancellationToken cancellationToken)
    {
        var account = await ledger.OpenAccountAsync(
            new OpenAccountCommand(request.Name, request.Currency, request.Type, request.AllowOverdraft),
            cancellationToken);
        return Results.Created($"/api/accounts/{account.Id}", account);
    }

    private static async Task<IResult> ListAccounts(ILedgerService ledger, CancellationToken cancellationToken) =>
        Results.Ok(await ledger.ListAccountsAsync(cancellationToken));

    private static async Task<IResult> GetAccount(
        Guid id,
        int? atVersion,
        DateTimeOffset? asOf,
        ILedgerService ledger,
        CancellationToken cancellationToken) =>
        Results.Ok(await ledger.GetAccountAsync(id, atVersion, asOf, cancellationToken));

    private static async Task<IResult> FreezeAccount(
        Guid id,
        FreezeAccountRequest? request,
        ILedgerService ledger,
        CancellationToken cancellationToken) =>
        Results.Ok(await ledger.FreezeAccountAsync(id, new FreezeAccountCommand(request?.Reason), cancellationToken));

    private static async Task<IResult> UnfreezeAccount(
        Guid id,
        ILedgerService ledger,
        CancellationToken cancellationToken) =>
        Results.Ok(await ledger.UnfreezeAccountAsync(id, cancellationToken));

    private static async Task<IResult> GetAccountEvents(
        Guid id,
        ILedgerService ledger,
        CancellationToken cancellationToken) =>
        Results.Ok(await ledger.GetAccountEventsAsync(id, cancellationToken));

    private static async Task<IResult> PostEntry(
        PostJournalRequest request,
        HttpContext httpContext,
        ILedgerService ledger,
        CancellationToken cancellationToken)
    {
        if (request.Legs is null || request.Legs.Count == 0)
        {
            throw new LedgerBadRequestException(LedgerErrorCodes.InvalidLegs, "Journal legs are required.");
        }

        var key = httpContext.Request.Headers["Idempotency-Key"].ToString();
        var legs = request.Legs
            .Select(l => new JournalLeg(l.AccountId, l.Side, new Money(l.AmountMinor, l.Currency)))
            .ToArray();
        var result = await ledger.PostEntryAsync(
            new PostJournalCommand(request.Description, legs, request.ExpectedVersions),
            key,
            cancellationToken);

        if (result.Replayed)
        {
            httpContext.Response.Headers["Idempotent-Replayed"] = "true";
        }

        return Results.Json(result.Value, statusCode: result.Replayed ? StatusCodes.Status200OK : result.StatusCode);
    }

    private static async Task<IResult> GetEntry(
        Guid id,
        ILedgerService ledger,
        CancellationToken cancellationToken) =>
        Results.Ok(await ledger.GetEntryAsync(id, cancellationToken));

    private static async Task<IResult> ReverseEntry(
        Guid id,
        ReverseJournalRequest? request,
        HttpContext httpContext,
        ILedgerService ledger,
        CancellationToken cancellationToken)
    {
        var key = httpContext.Request.Headers["Idempotency-Key"].ToString();
        if (string.IsNullOrWhiteSpace(key))
        {
            key = $"reverse:{id:D}";
        }

        var result = await ledger.ReverseEntryAsync(
            id,
            new ReverseJournalCommand(request?.Reason),
            key,
            cancellationToken);

        if (result.Replayed)
        {
            httpContext.Response.Headers["Idempotent-Replayed"] = "true";
        }

        return Results.Json(result.Value, statusCode: result.Replayed ? StatusCodes.Status200OK : result.StatusCode);
    }

    private static async Task<IResult> GetTrialBalance(ILedgerService ledger, CancellationToken cancellationToken) =>
        Results.Ok(await ledger.GetTrialBalanceAsync(cancellationToken));

    private static async Task<IResult> GetHealth(
        LedgerDbContext db,
        IConfiguration configuration,
        CancellationToken cancellationToken)
    {
        var connectionString = configuration.GetConnectionString("Ledger") ?? DependencyInjection.DefaultSqliteConnection;
        var canConnect = await db.Database.CanConnectAsync(cancellationToken);
        var payload = new
        {
            status = canConnect ? "Healthy" : "Unhealthy",
            database = DependencyInjection.DescribeProvider(connectionString),
            utc = DateTimeOffset.UtcNow
        };
        return canConnect ? Results.Ok(payload) : Results.Json(payload, statusCode: StatusCodes.Status503ServiceUnavailable);
    }

    private static IResult GetMetrics(HttpContext httpContext, LedgerMetrics metrics)
    {
        var accept = httpContext.Request.Headers.Accept.ToString();
        var format = httpContext.Request.Query["format"].ToString();
        var wantsPrometheus =
            string.Equals(format, "prometheus", StringComparison.OrdinalIgnoreCase)
            || accept.Contains("text/plain", StringComparison.OrdinalIgnoreCase)
            || accept.Contains("application/openmetrics-text", StringComparison.OrdinalIgnoreCase);

        if (wantsPrometheus)
        {
            return Results.Text(metrics.ToPrometheus(), "text/plain; version=0.0.4; charset=utf-8");
        }

        return Results.Ok(metrics.Snapshot());
    }
}
