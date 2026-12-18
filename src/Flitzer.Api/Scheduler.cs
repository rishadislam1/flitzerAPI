using Flitzer.Application;

namespace Flitzer.Api;

/// <summary>
/// Queues due monitors, ends abandoned runs and sends alerts. All of it is kept in the database, so
/// a restart loses nothing and several instances do not queue a run twice.
/// </summary>
public class Scheduler(IServiceScopeFactory scopes, MonitorOptions options, ILogger<Scheduler> logger)
    : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.SchedulerEnabled)
        {
            return;
        }

        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(Math.Max(1, options.SchedulerSeconds)));
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                using var scope = scopes.CreateScope();
                var queue = scope.ServiceProvider.GetRequiredService<RunQueue>();
                await queue.SweepAsync(stoppingToken);
                await queue.QueueDueAsync(stoppingToken);
                await queue.DeliverAsync(stoppingToken);
            }
            catch (Exception failure) when (failure is not OperationCanceledException)
            {
                // The database may be briefly away; the next tick tries again.
                logger.LogError(failure, "The monitoring scheduler failed");
            }
        }
    }
}
