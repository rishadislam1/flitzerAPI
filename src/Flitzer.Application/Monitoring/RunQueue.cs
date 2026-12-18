using System.Text.Json;
using Flitzer.Domain;
using Microsoft.EntityFrameworkCore;

namespace Flitzer.Application;

/// <summary>When a worker last asked for work. Per server instance.</summary>
public class WorkerPresence
{
    public DateTimeOffset? LastSeenAt { get; set; }
}

/// <summary>
/// The queue of runs, kept in the database: the scheduler fills it, workers take from it, and their
/// answers decide the state of the monitor and whether anyone is told.
/// </summary>
public class RunQueue(
    IAppDb db,
    TimeProvider clock,
    MonitorOptions options,
    ISecretBox secrets,
    IEmailSender email,
    WorkerPresence presence)
{
    private const int MaxError = 1000;
    private const int MaxReport = 2_000_000;
    private const int MaxAttempts = 5;

    /// <summary>Queues what is due. Safe to call from several instances at once.</summary>
    public async Task QueueDueAsync(CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var due = await (
            from monitor in db.Monitors.AsNoTracking()
            join workspace in db.Workspaces on monitor.WorkspaceId equals workspace.Id
            where !monitor.Paused && monitor.NextRunAt <= now && workspace.DeletedAt == null
            orderby monitor.NextRunAt
            select new { monitor.Id, monitor.WorkspaceId, monitor.NextRunAt, monitor.IntervalMinutes })
            .Take(200).ToListAsync(ct);
        foreach (var item in due)
        {
            await db.InTransactionAsync(async () =>
            {
                var next = now.AddMinutes(item.IntervalMinutes);
                // Only the instance that moves the time on queues the run.
                var moved = await db.Monitors
                    .Where(m => m.Id == item.Id && m.NextRunAt == item.NextRunAt && !m.Paused)
                    .ExecuteUpdateAsync(s => s.SetProperty(m => m.NextRunAt, next), ct);
                if (moved == 1 && !await db.Runs.AnyAsync(r => r.MonitorId == item.Id
                        && (r.Status == RunStatus.Queued || r.Status == RunStatus.Running), ct))
                {
                    db.Runs.Add(new MonitorRun
                    {
                        MonitorId = item.Id,
                        WorkspaceId = item.WorkspaceId,
                        Trigger = RunTrigger.Schedule,
                        QueuedAt = now,
                    });
                    await db.SaveChangesAsync(ct);
                }

                return moved;
            }, ct);
        }
    }

    /// <summary>Ends runs nobody will finish, and removes history past its time.</summary>
    public async Task SweepAsync(CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        await db.Runs.Where(r => r.Status == RunStatus.Running && r.LeaseUntil < now)
            .ExecuteUpdateAsync(s => s
                .SetProperty(r => r.Status, RunStatus.Error)
                .SetProperty(r => r.FinishedAt, now)
                .SetProperty(r => r.Error, "The worker did not report back."), ct);
        var waitedTooLong = now.AddSeconds(-options.RunTimeoutSeconds * 2);
        await db.Runs.Where(r => r.Status == RunStatus.Queued && r.QueuedAt < waitedTooLong)
            .ExecuteUpdateAsync(s => s
                .SetProperty(r => r.Status, RunStatus.Error)
                .SetProperty(r => r.FinishedAt, now)
                .SetProperty(r => r.Error, "No worker took this run."), ct);

        var expired = now.AddDays(-options.RetentionDays);
        await db.Runs.Where(r => r.QueuedAt < expired).ExecuteDeleteAsync(ct);
        await db.Deliveries.Where(d => d.CreatedAt < expired).ExecuteDeleteAsync(ct);
        var crowded = await db.Runs.GroupBy(r => r.MonitorId)
            .Where(g => g.Count() > options.MaxRunsPerMonitor).Select(g => g.Key).ToListAsync(ct);
        foreach (var monitorId in crowded)
        {
            var oldest = await db.Runs.Where(r => r.MonitorId == monitorId).OrderByDescending(r => r.Id)
                .Skip(options.MaxRunsPerMonitor - 1).Select(r => r.Id).FirstAsync(ct);
            await db.Runs.Where(r => r.MonitorId == monitorId && r.Id.CompareTo(oldest) < 0).ExecuteDeleteAsync(ct);
        }
    }

    /// <summary>The next run for a worker, or null when nothing waits.</summary>
    public async Task<RunnerJob?> ClaimAsync(CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        presence.LastSeenAt = now;
        while (true)
        {
            // The worker gets a little longer than it may take, to report.
            var lease = now.AddSeconds(options.RunTimeoutSeconds + 60);
            if (await db.ClaimRunAsync(now, lease, ct) is not { } runId)
            {
                return null;
            }

            var run = await db.Runs.SingleAsync(r => r.Id == runId, ct);
            var monitor = await db.Monitors.SingleAsync(m => m.Id == run.MonitorId, ct);
            try
            {
                return await JobAsync(run, monitor, ct);
            }
            catch (ConflictException broken)
            {
                await FinishAsync(run, monitor, RunStatus.Error, broken.Message, ct);
                run.DurationMs = 0;
                await db.SaveChangesAsync(ct);
            }
        }
    }

    public async Task CompleteAsync(Guid runId, RunnerResult result, CancellationToken ct)
    {
        presence.LastSeenAt = clock.GetUtcNow();
        await db.InTransactionAsync(async () =>
        {
            var found = await db.Runs.AsNoTracking().SingleOrDefaultAsync(r => r.Id == runId, ct)
                ?? throw new NotFoundException();
            await db.LockWorkspaceAsync(found.WorkspaceId, ct);
            // Read again under the lock: a result is accepted once.
            var run = await db.Runs.SingleAsync(r => r.Id == runId, ct);
            if (run.Status != RunStatus.Running)
            {
                throw new ConflictException("run_finished", "That run is no longer waiting for a result.");
            }

            var monitor = await db.Monitors.SingleAsync(m => m.Id == run.MonitorId, ct);
            var report = result.Report.GetRawText();
            run.Report = report.Length <= MaxReport ? report : null;
            run.DurationMs = result.DurationMs;
            run.ResponseMs = result.ResponseMs;
            run.HttpStatus = result.HttpStatus;
            run.Total = result.Total;
            run.Failed = result.Failed;
            var status = result.Outcome switch
            {
                "passed" => RunStatus.Passed,
                "failed" => RunStatus.Failed,
                _ => RunStatus.Error,
            };
            await FinishAsync(run, monitor, status, result.Error, ct);
            await db.SaveChangesAsync(ct);
            return true;
        }, ct);
    }

    /// <summary>Records the outcome and, when the monitor changes between up and down, the alerts.</summary>
    private async Task FinishAsync(
        MonitorRun run, ApiMonitor monitor, RunStatus status, string? error, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        run.Status = status;
        run.FinishedAt = now;
        run.LeaseUntil = null;
        run.Error = error is { Length: > MaxError } ? error[..MaxError] : error;

        if (status == RunStatus.Passed)
        {
            monitor.ConsecutiveFailures = 0;
            var recovered = monitor.State == MonitorState.Down;
            monitor.State = MonitorState.Up;
            if (recovered)
            {
                await AlertAsync(monitor, run, AlertKind.Recovery, ct);
            }
        }
        else
        {
            monitor.ConsecutiveFailures++;
            if (monitor.ConsecutiveFailures >= monitor.FailureThreshold && monitor.State != MonitorState.Down)
            {
                monitor.State = MonitorState.Down;
                await AlertAsync(monitor, run, AlertKind.Failure, ct);
            }
        }
    }

    private async Task AlertAsync(ApiMonitor monitor, MonitorRun run, AlertKind kind, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        // A recovery always follows a failure that was announced; only failures are spaced out.
        if (kind == AlertKind.Failure && monitor.LastAlertAt > now.AddMinutes(-options.AlertRepeatMinutes))
        {
            return;
        }

        var workspace = await db.Workspaces.Where(w => w.Id == monitor.WorkspaceId).Select(w => w.Name).SingleAsync(ct);
        var subject = kind == AlertKind.Failure ? $"Down: {monitor.Name}" : $"Recovered: {monitor.Name}";
        var body = $"Monitor: {monitor.Name}\nWorkspace: {workspace}\nTime: {now:u}\n"
            + (kind == AlertKind.Failure ? $"Problem: {run.Error ?? "A check failed."}\n" : "The last check passed.\n")
            + "\nOpen Flitzer to see the report.\n";
        foreach (var userId in monitor.AlertUserIds)
        {
            monitor.LastAlertAt = now;
            db.Deliveries.Add(new AlertDelivery
            {
                WorkspaceId = monitor.WorkspaceId,
                MonitorId = monitor.Id,
                UserId = userId,
                Kind = kind,
                Subject = subject,
                Body = body,
                CreatedAt = now,
                NextAttemptAt = now,
            });
        }
    }

    /// <summary>Sends the waiting emails, trying each a few times.</summary>
    public async Task DeliverAsync(CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var waiting = await db.Deliveries.Where(d => d.NextAttemptAt <= now).OrderBy(d => d.Id).Take(50).ToListAsync(ct);
        foreach (var delivery in waiting)
        {
            delivery.Attempts++;
            delivery.NextAttemptAt = null;
            // Someone who has left the workspace hears nothing more about it.
            var address = await (
                from seat in db.Seats
                join user in db.Users on seat.UserId equals user.Id
                where seat.WorkspaceId == delivery.WorkspaceId && user.Id == delivery.UserId
                select user.Email).SingleOrDefaultAsync(ct);
            if (address is null)
            {
                delivery.Error = "Not sent: no longer a member.";
            }
            else if (!email.Available)
            {
                delivery.Error = "Not sent: this server has no email configured.";
            }
            else
            {
                try
                {
                    await email.SendAsync(address, delivery.Subject, delivery.Body, ct);
                    delivery.SentAt = now;
                    delivery.Error = null;
                }
                catch (Exception failure) when (failure is not OperationCanceledException)
                {
                    delivery.Error = "Sending failed.";
                    delivery.NextAttemptAt = delivery.Attempts < MaxAttempts
                        ? now.AddMinutes(Math.Pow(2, delivery.Attempts))
                        : null;
                }
            }

            await db.SaveChangesAsync(ct);
        }
    }

    private async Task<RunnerJob> JobAsync(MonitorRun run, ApiMonitor monitor, CancellationToken ct)
    {
        var values = new Dictionary<string, string>();
        if (monitor.SecretsCipher is not null)
        {
            var opened = secrets.Open(monitor.SecretsCipher, monitor.Id.ToByteArray())
                ?? throw new ConflictException("secrets_unreadable",
                    "The stored secrets cannot be read with this server's keys. Enter them again.");
            values = JsonSerializer.Deserialize<Dictionary<string, string>>(opened)!;
        }

        var limits = new JobLimits(options.RequestTimeoutSeconds * 1000, options.RunTimeoutSeconds * 1000,
            options.MaxRequestsPerRun, options.MaxResponseBytes);
        if (monitor.Kind == MonitorKind.Request)
        {
            var headers = JsonSerializer.Deserialize<List<MonitorHeader>>(
                monitor.Headers, new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
            return new RunnerJob(run.Id, monitor.Kind, limits, monitor.MaxResponseMs, monitor.AllowedHosts, values,
                new JobRequest(monitor.Method, monitor.Url, headers, monitor.Body, monitor.ExpectedStatus),
                [], null, null);
        }

        var shared = await db.Items.AsNoTracking()
            .Where(i => i.WorkspaceId == monitor.WorkspaceId && !i.Deleted).ToListAsync(ct);
        var root = shared.SingleOrDefault(i => i.Id == monitor.CollectionId)
            ?? throw new ConflictException("collection_gone", "The collection no longer exists.");
        var environment = monitor.EnvironmentId is null
            ? null
            : shared.SingleOrDefault(i => i.Id == monitor.EnvironmentId)
                ?? throw new ConflictException("environment_gone", "The environment no longer exists.");

        // The monitored folder and what is inside it; variables come from the collection at the top.
        var children = shared.Where(i => i.ParentId != null).ToLookup(i => i.ParentId!.Value);
        var subtree = new List<SyncItem> { root };
        for (var i = 0; i < subtree.Count && subtree.Count <= 5000; i++)
        {
            subtree.AddRange(children[subtree[i].Id]);
        }

        var top = root;
        for (var depth = 0; depth < 100 && shared.FirstOrDefault(i => i.Id == top.ParentId) is { } parent; depth++)
        {
            top = parent;
        }

        var items = subtree.Select(i => new JobItem(i.Id, i.Kind.ToString().ToLowerInvariant(),
            i.Id == root.Id ? null : i.ParentId, i.Name, i.Position, i.Id == root.Id ? top.Content : i.Content)).ToList();
        return new RunnerJob(run.Id, monitor.Kind, limits, monitor.MaxResponseMs, monitor.AllowedHosts, values,
            null, items, root.Id, environment?.Content);
    }
}
