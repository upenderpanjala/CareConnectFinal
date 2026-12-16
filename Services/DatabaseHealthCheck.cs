using CareConnect.Data;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace CareConnect.Services
{
    /// <summary>Ready check: the CareConnect database answers within 5 seconds.</summary>
    public class DatabaseHealthCheck : IHealthCheck
    {
        private readonly IServiceScopeFactory _scopes;
        public DatabaseHealthCheck(IServiceScopeFactory scopes) { _scopes = scopes; }

        public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
        {
            try
            {
                using var scope = _scopes.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                cts.CancelAfter(TimeSpan.FromSeconds(5));
                return await db.Database.CanConnectAsync(cts.Token)
                    ? HealthCheckResult.Healthy("Database reachable.")
                    : HealthCheckResult.Unhealthy("Database not reachable.");
            }
            catch (Exception)
            {
                return HealthCheckResult.Unhealthy("Database not reachable.");
            }
        }
    }
}
