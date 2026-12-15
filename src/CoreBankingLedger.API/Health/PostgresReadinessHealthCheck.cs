using CoreBankingLedger.Infrastructure.Persistence;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace CoreBankingLedger.API.Health;

public sealed class PostgresReadinessHealthCheck : IHealthCheck
{
    public const string CheckName = "postgresql";

    private readonly IServiceProvider _serviceProvider;
    private readonly ILogger<PostgresReadinessHealthCheck> _logger;

    public PostgresReadinessHealthCheck(
        IServiceProvider serviceProvider,
        ILogger<PostgresReadinessHealthCheck> logger)
    {
        ArgumentNullException.ThrowIfNull(serviceProvider);
        ArgumentNullException.ThrowIfNull(logger);

        _serviceProvider = serviceProvider;
        _logger = logger;
    }

    public async Task<HealthCheckResult> CheckHealthAsync(
        HealthCheckContext context,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(context);

        var scopeFactory = _serviceProvider.GetService<IServiceScopeFactory>();
        if (scopeFactory is not null)
        {
            await using var scope = scopeFactory.CreateAsyncScope();
            var scopedDbContext = scope.ServiceProvider.GetService<BankingDbContext>();
            return await CheckDatabaseConnectivityAsync(scopedDbContext, cancellationToken);
        }

        var dbContext = _serviceProvider.GetService<BankingDbContext>();
        return await CheckDatabaseConnectivityAsync(dbContext, cancellationToken);
    }

    private async Task<HealthCheckResult> CheckDatabaseConnectivityAsync(
        BankingDbContext? dbContext,
        CancellationToken cancellationToken)
    {
        if (dbContext is null)
        {
            return HealthCheckResult.Unhealthy("Database is not configured.");
        }

        try
        {
            var canConnect = await dbContext.Database.CanConnectAsync(cancellationToken);
            return canConnect
                ? HealthCheckResult.Healthy("PostgreSQL database is reachable.")
                : HealthCheckResult.Unhealthy("PostgreSQL database is unreachable.");
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "PostgreSQL readiness health check failed.");
            return HealthCheckResult.Unhealthy("PostgreSQL connectivity check failed.");
        }
    }
}
