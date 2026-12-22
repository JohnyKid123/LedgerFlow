using System.Text.Json.Serialization;
using LedgerFlow.Api.Endpoints;
using LedgerFlow.Api.Metrics;
using LedgerFlow.Api.Middleware;
using LedgerFlow.Infrastructure;
using LedgerFlow.Infrastructure.Persistence;
using LedgerFlow.Infrastructure.Services;
using Microsoft.EntityFrameworkCore;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddLedgerFlowInfrastructure(builder.Configuration);
builder.Services.AddSingleton<LedgerMetrics>();
builder.Services.AddSingleton<ILedgerMetrics>(sp => sp.GetRequiredService<LedgerMetrics>());
builder.Services.AddExceptionHandler<LedgerExceptionHandler>();
builder.Services.AddProblemDetails();
builder.Services.ConfigureHttpJsonOptions(options =>
{
    options.SerializerOptions.Converters.Add(new JsonStringEnumConverter());
    options.SerializerOptions.PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.CamelCase;
});
builder.Services.AddOpenApi();
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(options =>
{
    options.SwaggerDoc("v1", new()
    {
        Title = "LedgerFlow API",
        Version = "v1",
        Description = "Event-sourced double-entry ledger with optimistic concurrency, idempotent posting, and point-in-time balances."
    });
});

var app = builder.Build();

app.UseExceptionHandler();
app.UseSwagger();
app.UseSwaggerUI(options =>
{
    options.SwaggerEndpoint("/swagger/v1/swagger.json", "LedgerFlow v1");
    options.RoutePrefix = "swagger";
});
app.MapOpenApi();
app.MapLedgerEndpoints();

await using (var scope = app.Services.CreateAsyncScope())
{
    var db = scope.ServiceProvider.GetRequiredService<LedgerDbContext>();
    await db.Database.EnsureCreatedAsync();
    if (!DependencyInjection.IsPostgres(app.Configuration.GetConnectionString("Ledger") ?? DependencyInjection.DefaultSqliteConnection))
    {
        await db.Database.ExecuteSqlRawAsync("PRAGMA journal_mode=WAL;");
        await db.Database.ExecuteSqlRawAsync("PRAGMA busy_timeout=5000;");
        await db.Database.ExecuteSqlRawAsync("PRAGMA foreign_keys=ON;");
    }
}

app.Run();

public partial class Program;
