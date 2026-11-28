using Atlas.Persistence;
using Atlas.Persistence.Discovery;
using Microsoft.EntityFrameworkCore;

namespace Atlas.Api;

internal sealed class DiscoveryRevisionWorker(
    Func<AtlasDataContext> open,
    DiscoveryRevisionLease revision,
    TimeProvider clock,
    IWebHostEnvironment environment,
    ILogger<DiscoveryRevisionWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!environment.IsDevelopment()) return;
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1), clock);
        do
        {
            try
            {
                var startedAt = clock.GetTimestamp();
                await using var db = open();
                db.Database.SetCommandTimeout(2);
                var committed = await db.Set<DiscoveryRevisionRow>().AsNoTracking()
                    .Where(row => row.Id == 1).Select(row => row.PageVersion).SingleAsync(stoppingToken);
                revision.Observe(committed, startedAt);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception error)
            {
                logger.LogDebug("Discovery revision refresh failed ({ErrorType}).", error.GetType().Name);
            }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}
