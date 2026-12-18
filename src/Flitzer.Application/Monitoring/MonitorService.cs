using System.Text.Json;
using System.Text.RegularExpressions;
using Flitzer.Domain;
using Microsoft.EntityFrameworkCore;

namespace Flitzer.Application;

/// <summary>Monitors as members see and manage them.</summary>
public partial class MonitorService(
    IAppDb db,
    WorkspaceAccess access,
    Audit audit,
    TimeProvider clock,
    MonitorOptions options,
    ISecretBox secrets,
    IEmailSender email,
    WorkerPresence presence)
{
    public const int PageSize = 50;

    private static readonly string[] Methods = ["GET", "POST", "PUT", "PATCH", "DELETE", "HEAD", "OPTIONS"];
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    [GeneratedRegex("authorization|cookie|secret|passw|token|api[-_]?key|credential|session", RegexOptions.IgnoreCase)]
    private static partial Regex Sensitive();

    [GeneratedRegex(@"^\s*(bearer|basic|token|apikey)?\s*(\{\{[^{}]+\}\}\s*)+$", RegexOptions.IgnoreCase)]
    private static partial Regex Reference();

    [GeneratedRegex(@"^[A-Za-z0-9_.-]{1,100}$")]
    private static partial Regex SecretName();

    public MonitorLimits Limits() => new(
        options.MinIntervalMinutes,
        options.MaxMonitorsPerWorkspace,
        options.MaxRequestsPerRun,
        options.RequestTimeoutSeconds,
        options.RunTimeoutSeconds,
        options.MaxResponseBytes,
        options.RetentionDays,
        options.AlertRepeatMinutes,
        secrets.Available,
        email.Available,
        !string.IsNullOrWhiteSpace(options.RunnerKey),
        presence.LastSeenAt);

    public async Task<List<MonitorResponse>> ListAsync(Guid userId, Guid workspaceId, CancellationToken ct)
    {
        await access.RequireAsync(userId, workspaceId, Permission.ViewWorkspace, ct);
        var monitors = await db.Monitors.Where(m => m.WorkspaceId == workspaceId)
            .OrderBy(m => m.Name).ThenBy(m => m.Id).ToListAsync(ct);
        var responses = new List<MonitorResponse>();
        foreach (var monitor in monitors)
        {
            responses.Add(await ResponseAsync(monitor, ct));
        }

        return responses;
    }

    public async Task<MonitorResponse> GetAsync(Guid userId, Guid workspaceId, Guid monitorId, CancellationToken ct) =>
        await ResponseAsync(await RequireAsync(userId, workspaceId, monitorId, Permission.ViewWorkspace, ct), ct);

    public async Task<MonitorResponse> CreateAsync(
        Guid userId, Guid workspaceId, MonitorRequest request, CancellationToken ct)
    {
        await access.RequireAsync(userId, workspaceId, Permission.ManageMonitors, ct);
        var monitor = new ApiMonitor
        {
            WorkspaceId = workspaceId,
            Name = "",
            CreatedBy = userId,
            CreatedAt = clock.GetUtcNow(),
        };
        await ApplyAsync(monitor, request, ct);
        return await db.InTransactionAsync(async () =>
        {
            // Two creations together must not both fit under the limit.
            await db.LockWorkspaceAsync(workspaceId, ct);
            if (await db.Monitors.CountAsync(m => m.WorkspaceId == workspaceId, ct) >= options.MaxMonitorsPerWorkspace)
            {
                throw new ConflictException("too_many_monitors",
                    $"This server allows {options.MaxMonitorsPerWorkspace} monitors in a workspace.");
            }

            db.Monitors.Add(monitor);
            audit.Add("monitor.created", userId, workspaceId, monitor.Id);
            await db.SaveChangesAsync(ct);
            return await ResponseAsync(monitor, ct);
        }, ct);
    }

    public async Task<MonitorResponse> UpdateAsync(
        Guid userId, Guid workspaceId, Guid monitorId, MonitorRequest request, CancellationToken ct)
    {
        var monitor = await RequireAsync(userId, workspaceId, monitorId, Permission.ManageMonitors, ct);
        await ApplyAsync(monitor, request, ct);
        audit.Add("monitor.updated", userId, workspaceId, monitor.Id);
        await db.SaveChangesAsync(ct);
        return await ResponseAsync(monitor, ct);
    }

    public async Task DeleteAsync(Guid userId, Guid workspaceId, Guid monitorId, CancellationToken ct)
    {
        var monitor = await RequireAsync(userId, workspaceId, monitorId, Permission.ManageMonitors, ct);
        db.Monitors.Remove(monitor);
        audit.Add("monitor.deleted", userId, workspaceId, monitor.Id);
        await db.SaveChangesAsync(ct);
    }

    public async Task<MonitorResponse> PauseAsync(
        Guid userId, Guid workspaceId, Guid monitorId, bool paused, CancellationToken ct)
    {
        var monitor = await RequireAsync(userId, workspaceId, monitorId, Permission.ManageMonitors, ct);
        monitor.Paused = paused;
        monitor.UpdatedAt = clock.GetUtcNow();
        if (!paused)
        {
            monitor.NextRunAt = clock.GetUtcNow();
        }
        else
        {
            await db.Runs.Where(r => r.MonitorId == monitorId && r.Status == RunStatus.Queued
                && r.Trigger == RunTrigger.Schedule).ExecuteDeleteAsync(ct);
        }

        audit.Add(paused ? "monitor.paused" : "monitor.resumed", userId, workspaceId, monitor.Id);
        await db.SaveChangesAsync(ct);
        return await ResponseAsync(monitor, ct);
    }

    /// <summary>Queues a run now. One already waiting or running is returned instead.</summary>
    public async Task<RunSummary> RunNowAsync(Guid userId, Guid workspaceId, Guid monitorId, CancellationToken ct)
    {
        await RequireAsync(userId, workspaceId, monitorId, Permission.ManageMonitors, ct);
        return await db.InTransactionAsync(async () =>
        {
            await db.LockWorkspaceAsync(workspaceId, ct);
            var pending = await db.Runs.FirstOrDefaultAsync(r => r.MonitorId == monitorId
                && (r.Status == RunStatus.Queued || r.Status == RunStatus.Running), ct);
            if (pending is not null)
            {
                return Summary(pending);
            }

            var run = new MonitorRun
            {
                MonitorId = monitorId,
                WorkspaceId = workspaceId,
                Trigger = RunTrigger.Manual,
                QueuedAt = clock.GetUtcNow(),
            };
            db.Runs.Add(run);
            await db.SaveChangesAsync(ct);
            return Summary(run);
        }, ct);
    }

    public async Task<List<RunSummary>> RunsAsync(
        Guid userId, Guid workspaceId, Guid monitorId, Guid? before, CancellationToken ct)
    {
        await RequireAsync(userId, workspaceId, monitorId, Permission.ViewWorkspace, ct);
        // Ids are time-ordered (UUID v7), so they page newest first.
        var runs = await db.Runs.AsNoTracking()
            .Where(r => r.MonitorId == monitorId && (before == null || r.Id.CompareTo(before.Value) < 0))
            .OrderByDescending(r => r.Id).Take(PageSize).ToListAsync(ct);
        return [.. runs.Select(Summary)];
    }

    public async Task<RunDetail> RunAsync(
        Guid userId, Guid workspaceId, Guid monitorId, Guid runId, CancellationToken ct)
    {
        await RequireAsync(userId, workspaceId, monitorId, Permission.ViewWorkspace, ct);
        var run = await db.Runs.AsNoTracking().SingleOrDefaultAsync(r => r.Id == runId && r.MonitorId == monitorId, ct)
            ?? throw new NotFoundException();
        return new RunDetail(Summary(run),
            run.Report is null ? null : JsonSerializer.Deserialize<JsonElement>(run.Report));
    }

    public async Task<MonitorStats> StatsAsync(
        Guid userId, Guid workspaceId, Guid monitorId, int days, CancellationToken ct)
    {
        await RequireAsync(userId, workspaceId, monitorId, Permission.ViewWorkspace, ct);
        return await StatsForAsync(monitorId, Math.Clamp(days, 1, Math.Max(1, options.RetentionDays)), ct);
    }

    public async Task<List<AlertResponse>> AlertsAsync(
        Guid userId, Guid workspaceId, Guid monitorId, CancellationToken ct)
    {
        await RequireAsync(userId, workspaceId, monitorId, Permission.ViewWorkspace, ct);
        return await db.Deliveries.Where(d => d.MonitorId == monitorId)
            .OrderByDescending(d => d.Id).Take(PageSize)
            .Select(d => new AlertResponse(d.CreatedAt, d.Kind, d.UserId, d.SentAt, d.Attempts, d.Error))
            .ToListAsync(ct);
    }

    private async Task<MonitorStats> StatsForAsync(Guid monitorId, int days, CancellationToken ct)
    {
        var since = clock.GetUtcNow().AddDays(-days);
        // A run no worker ever started says nothing about the API.
        var runs = await db.Runs
            .Where(r => r.MonitorId == monitorId && r.QueuedAt >= since && r.FinishedAt != null
                && !(r.Status == RunStatus.Error && r.DurationMs == null))
            .Select(r => new { r.Status, r.ResponseMs })
            .ToListAsync(ct);
        var passed = runs.Count(r => r.Status == RunStatus.Passed);
        var times = runs.Where(r => r.ResponseMs != null).Select(r => r.ResponseMs!.Value).Order().ToList();
        return new MonitorStats(
            days,
            runs.Count,
            passed,
            runs.Count == 0 ? null : Math.Round(passed * 100.0 / runs.Count, 2),
            times.Count == 0 ? null : (int)Math.Round(times.Average()),
            times.Count == 0 ? null : times[(int)Math.Ceiling(times.Count * 0.95) - 1]);
    }

    private async Task<ApiMonitor> RequireAsync(
        Guid userId, Guid workspaceId, Guid monitorId, Permission permission, CancellationToken ct)
    {
        await access.RequireAsync(userId, workspaceId, permission, ct);
        return await db.Monitors.SingleOrDefaultAsync(m => m.Id == monitorId && m.WorkspaceId == workspaceId, ct)
            ?? throw new NotFoundException();
    }

    private static InvalidInputException Invalid(string code, string message) => new(code, message);

    /// <summary>Checks the whole definition, then copies it onto the monitor.</summary>
    private async Task ApplyAsync(ApiMonitor monitor, MonitorRequest request, CancellationToken ct)
    {
        monitor.Name = Text.Required(request.Name, "name");
        if (monitor.Name.Any(char.IsControl))
        {
            throw Invalid("blank", "The name must be one line.");
        }

        if (request.IntervalMinutes < options.MinIntervalMinutes)
        {
            throw Invalid("interval_too_short",
                $"This server runs monitors at most every {options.MinIntervalMinutes} minutes.");
        }

        var members = await db.Seats
            .Where(s => s.WorkspaceId == monitor.WorkspaceId && s.UserId != null)
            .Select(s => s.UserId!.Value).ToListAsync(ct);
        var recipients = (request.AlertUserIds ?? []).Distinct().ToArray();
        if (recipients.Except(members).Any())
        {
            throw Invalid("not_a_member", "Alerts can only be sent to members of the workspace.");
        }

        var previousHosts = monitor.AllowedHosts;
        var hosts = (request.AllowedHosts ?? [])
            .Select(h => h.Trim().TrimEnd('.').ToLowerInvariant()).Where(h => h.Length > 0).Distinct().ToArray();
        if (hosts.Any(h => Uri.CheckHostName(h.Trim('[', ']')) == UriHostNameType.Unknown))
        {
            throw Invalid("invalid_host", "Allowed hosts are plain host names, such as api.example.com.");
        }

        monitor.Kind = request.Kind;
        monitor.IntervalMinutes = request.IntervalMinutes;
        monitor.FailureThreshold = request.FailureThreshold;
        monitor.MaxResponseMs = request.MaxResponseMs;
        monitor.AlertUserIds = recipients;
        monitor.AllowedHosts = hosts;
        monitor.UpdatedAt = clock.GetUtcNow();
        monitor.NextRunAt = clock.GetUtcNow();

        if (request.Kind == MonitorKind.Collection)
        {
            await RequireItemAsync(monitor.WorkspaceId, request.CollectionId,
                [SyncKind.Collection, SyncKind.Folder], "collection", ct);
            if (request.EnvironmentId is not null)
            {
                await RequireItemAsync(monitor.WorkspaceId, request.EnvironmentId,
                    [SyncKind.Environment], "environment", ct);
            }

            (monitor.CollectionId, monitor.EnvironmentId) = (request.CollectionId, request.EnvironmentId);
            (monitor.Url, monitor.Headers, monitor.Body, monitor.ExpectedStatus) = ("", "[]", null, null);
        }
        else
        {
            ApplyRequest(monitor, request);
        }

        ApplySecrets(monitor, request.Secrets, previousHosts);
    }

    private void ApplyRequest(ApiMonitor monitor, MonitorRequest request)
    {
        var method = (request.Method ?? "GET").ToUpperInvariant();
        if (!Methods.Contains(method))
        {
            throw Invalid("invalid_method", "That is not an HTTP method.");
        }

        var url = request.Url?.Trim() ?? "";
        // A variable may stand for the address or part of it; the worker checks the result.
        var probe = Regex.Replace(url, @"\{\{[^{}]+\}\}", "x");
        if (!(url.StartsWith("{{", StringComparison.Ordinal)
                || (Uri.TryCreate(probe, UriKind.Absolute, out var parsed)
                    && parsed.Scheme is "http" or "https" && parsed.UserInfo.Length == 0)))
        {
            throw Invalid("invalid_url", "Enter an http or https address without a user name or password in it.");
        }

        var headers = request.Headers ?? [];
        if (headers.Any(h => Sensitive().IsMatch(h.Name) && !Reference().IsMatch(h.Value)))
        {
            throw Invalid("secret_in_header",
                "Put credentials in the monitor's secrets and refer to them, for example {{token}}.");
        }

        (monitor.CollectionId, monitor.EnvironmentId) = (null, null);
        (monitor.Method, monitor.Url, monitor.Body) = (method, url, request.Body);
        monitor.Headers = JsonSerializer.Serialize(headers, Json);
        monitor.ExpectedStatus = request.ExpectedStatus;
    }

    private void ApplySecrets(ApiMonitor monitor, Dictionary<string, string>? given, string[] previousHosts)
    {
        if (given is null)
        {
            // Otherwise someone who never knew a secret could have it sent to a host of their own.
            if (monitor.SecretNames.Length > 0 && monitor.AllowedHosts.Except(previousHosts).Any())
            {
                throw Invalid("secrets_required", "Enter the secrets again to send them to another host.");
            }
        }
        else if (given.Count == 0)
        {
            (monitor.SecretsCipher, monitor.SecretNames) = (null, []);
        }
        else
        {
            if (!secrets.Available)
            {
                throw Invalid("secrets_unavailable", "This server has no key for storing monitor secrets.");
            }

            if (given.Count > 20 || given.Any(s => !SecretName().IsMatch(s.Key) || s.Value is null or { Length: > 4000 }))
            {
                throw Invalid("invalid_secret", "Up to 20 secrets, named with letters, digits, dots, dashes and underscores.");
            }

            monitor.SecretsCipher = secrets.Seal(JsonSerializer.Serialize(given), monitor.Id.ToByteArray());
            monitor.SecretNames = [.. given.Keys.Order()];
        }

        if (monitor.SecretNames.Length > 0 && monitor.AllowedHosts.Length == 0)
        {
            throw Invalid("hosts_required", "Name the hosts the secrets may be sent to.");
        }
    }

    private async Task RequireItemAsync(
        Guid workspaceId, Guid? itemId, SyncKind[] kinds, string what, CancellationToken ct)
    {
        if (itemId is null || !await db.Items.AnyAsync(
                i => i.WorkspaceId == workspaceId && i.Id == itemId && !i.Deleted && kinds.Contains(i.Kind), ct))
        {
            throw Invalid($"unknown_{what}", $"Choose a shared {what} of this workspace.");
        }
    }

    private async Task<MonitorResponse> ResponseAsync(ApiMonitor m, CancellationToken ct)
    {
        var last = await db.Runs.AsNoTracking().Where(r => r.MonitorId == m.Id)
            .OrderByDescending(r => r.Id).FirstOrDefaultAsync(ct);
        return new MonitorResponse(
            m.Id, m.Name, m.Kind, m.Paused, m.IntervalMinutes, m.NextRunAt, m.CollectionId, m.EnvironmentId,
            m.Method, m.Url, JsonSerializer.Deserialize<List<MonitorHeader>>(m.Headers, Json)!, m.Body,
            m.ExpectedStatus, m.MaxResponseMs, m.FailureThreshold, m.AlertUserIds, m.SecretNames, m.AllowedHosts,
            m.State, last is null ? null : Summary(last), (await StatsForAsync(m.Id, 1, ct)).Uptime);
    }

    internal static RunSummary Summary(MonitorRun r) => new(
        r.Id, r.Status, r.Trigger, r.QueuedAt, r.FinishedAt, r.DurationMs, r.ResponseMs, r.HttpStatus,
        r.Total, r.Failed, r.Error);
}
