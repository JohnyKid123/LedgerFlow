using LedgerFlow.Infrastructure.EventStore;
using LedgerFlow.Infrastructure.Persistence;
using LedgerFlow.Infrastructure.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace LedgerFlow.Infrastructure;

public static class DependencyInjection
{
    public const string DefaultSqliteConnection = "Data Source=ledgerflow.db";

    public static IServiceCollection AddLedgerFlowInfrastructure(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        var connectionString = configuration.GetConnectionString("Ledger") ?? DefaultSqliteConnection;
        var usePostgres = IsPostgres(connectionString);

        services.AddDbContext<LedgerDbContext>(options =>
        {
            if (usePostgres)
            {
                options.UseNpgsql(connectionString);
            }
            else
            {
                options.UseSqlite(connectionString);
            }
        });

        services.AddSingleton(TimeProvider.System);
        services.AddScoped<IEventStore, EventStore.EventStore>();
        services.AddScoped<ISnapshotStore, SnapshotStore>();
        services.AddScoped<IIdempotencyStore, IdempotencyStore>();
        services.AddScoped<ILedgerService, LedgerService>();
        services.AddSingleton<ILedgerMetrics, NullLedgerMetrics>();
        return services;
    }

    public static bool IsPostgres(string connectionString) =>
        connectionString.Contains("Host=", StringComparison.OrdinalIgnoreCase)
        || connectionString.Contains("Server=", StringComparison.OrdinalIgnoreCase)
        || connectionString.Contains("Username=", StringComparison.OrdinalIgnoreCase);

    public static string DescribeProvider(string connectionString) =>
        IsPostgres(connectionString) ? "postgresql" : "sqlite";
}
